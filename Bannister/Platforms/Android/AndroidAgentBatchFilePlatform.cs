using CommunityToolkit.Maui.Storage;
using Bannister.Services;
using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Provider;
using Uri = Android.Net.Uri;

namespace Bannister.Platforms.Android;

public class AndroidAgentBatchFilePlatform : IAgentBatchFilePlatform
{
    private const int PickForDeletionRequest = 7711;
    private const int DeleteMediaRequest = 7712;
    private static readonly object RequestLock = new();
    private static TaskCompletionSource<(Result Result, Intent? Data)>? _pickResult;
    private static TaskCompletionSource<Result>? _deleteResult;

    public static void CompleteActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        lock (RequestLock)
        {
            if (requestCode == PickForDeletionRequest)
            {
                _pickResult?.TrySetResult((resultCode, data));
                _pickResult = null;
            }
            else if (requestCode == DeleteMediaRequest)
            {
                _deleteResult?.TrySetResult(resultCode);
                _deleteResult = null;
            }
        }
    }

    public bool SupportsImageFolder => false;
    public bool CanOpenLastSavedFolder => false;

    public async Task<IReadOnlyList<AgentBatchInputFile>> PickImagesAsync()
    {
        var files = await FilePicker.Default.PickMultipleAsync(new PickOptions
        {
            PickerTitle = "Add batch images",
            FileTypes = FilePickerFileType.Images
        });
        return files?.Select(ToInput).ToList() ?? [];
    }

    public async Task<IReadOnlyList<GridCuttingSource>> PickDeletableImagesAsync()
    {
        var activity = Platform.CurrentActivity as MainActivity
            ?? throw new InvalidOperationException("Android file picker is not available.");
        TaskCompletionSource<(Result Result, Intent? Data)> completion;
        lock (RequestLock)
        {
            if (_pickResult != null) throw new InvalidOperationException("An image picker is already open.");
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pickResult = completion;
        }
        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var intent = new Intent(Intent.ActionOpenDocument);
                intent.AddCategory(Intent.CategoryOpenable);
                intent.SetType("image/*");
                intent.PutExtra(Intent.ExtraAllowMultiple, true);
                activity.StartActivityForResult(intent, PickForDeletionRequest);
            });
            var (result, data) = await completion.Task;
            if (result != Result.Ok || data == null) return [];

            var context = global::Android.App.Application.Context;
            var resolver = context.ContentResolver
                ?? throw new InvalidOperationException("Android content resolver is unavailable.");
            var uris = new List<Uri>();
            if (data.ClipData is { } clips)
            {
                for (int i = 0; i < clips.ItemCount; i++)
                    if (clips.GetItemAt(i)?.Uri is { } uri) uris.Add(uri);
            }
            else if (data.Data is { } uri) uris.Add(uri);

            var sources = new List<GridCuttingSource>();
            foreach (var uri in uris.DistinctBy(item => item.ToString()))
            {
                try
                {
                    var grants = data.Flags & (ActivityFlags.GrantReadUriPermission |
                        ActivityFlags.GrantWriteUriPermission);
                    if (grants != 0) resolver.TakePersistableUriPermission(uri, grants);
                }
                catch { /* The selection's session grant still permits reading. */ }
                string name = uri.LastPathSegment ?? "grid image";
                try
                {
                    using var cursor = resolver.Query(uri, [OpenableColumns.DisplayName], null, null, null);
                    if (cursor?.MoveToFirst() == true) name = cursor.GetString(0) ?? name;
                }
                catch { /* Keep the provider URI's name if metadata is unavailable. */ }
                var captured = uri;
                sources.Add(new GridCuttingSource(name,
                    () => Task.FromResult<Stream>(resolver.OpenInputStream(captured)
                        ?? throw new IOException($"Cannot open {name}.")),
                    ContentUri: captured.ToString()));
            }
            return sources;
        }
        finally
        {
            lock (RequestLock)
                if (ReferenceEquals(_pickResult, completion)) _pickResult = null;
        }
    }

    public async Task<IReadOnlyList<GridSourceDeleteResult>> DeletePickedImagesAsync(
        IReadOnlyList<GridCuttingSource> sources)
    {
        var context = global::Android.App.Application.Context;
        var resolver = context.ContentResolver
            ?? throw new InvalidOperationException("Android content resolver is unavailable.");
        var results = new List<GridSourceDeleteResult>();
        var candidates = new List<(GridCuttingSource Source, Uri Document, Uri Media)>();
        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source.ContentUri) ||
                Uri.Parse(source.ContentUri) is not { } document)
            {
                results.Add(new(source, GridSourceDeleteStatus.NotPossible,
                    "no original document URI was retained"));
                continue;
            }
            if (Build.VERSION.SdkInt < BuildVersionCodes.R)
            {
                candidates.Add((source, document, document));
                continue;
            }
            try
            {
                Uri? media = MediaStore.GetMediaUri(context, document);
                if (media == null || media.Authority != "media" ||
                    !long.TryParse(media.LastPathSegment, out _))
                    throw new InvalidOperationException("the provider does not expose a MediaStore image item");
                candidates.Add((source, document, media));
            }
            catch (Exception ex)
            {
                results.Add(new(source, GridSourceDeleteStatus.NotPossible, ex.Message));
            }
        }
        if (candidates.Count == 0) return results;

        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            if (candidates.Count > 2000)
            {
                foreach (var item in candidates.Skip(2000))
                    results.Add(new(item.Source, GridSourceDeleteStatus.NotPossible,
                        "more than 2000 images require another deletion request"));
                candidates = candidates.Take(2000).ToList();
            }
            Result consent;
            try
            {
                var request = MediaStore.CreateDeleteRequest(resolver,
                    candidates.Select(item => item.Media).ToArray());
                var activity = Platform.CurrentActivity as MainActivity
                    ?? throw new InvalidOperationException("Android activity is unavailable.");
                TaskCompletionSource<Result> completion;
                lock (RequestLock)
                {
                    if (_deleteResult != null) throw new InvalidOperationException("A deletion request is already open.");
                    completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _deleteResult = completion;
                }
                try
                {
                    await MainThread.InvokeOnMainThreadAsync(() =>
                        activity.StartIntentSenderForResult(request.IntentSender,
                            DeleteMediaRequest, null, 0, 0, 0));
                    consent = await completion.Task;
                }
                finally
                {
                    lock (RequestLock)
                        if (ReferenceEquals(_deleteResult, completion)) _deleteResult = null;
                }
            }
            catch (Exception ex)
            {
                results.AddRange(candidates.Select(item => new GridSourceDeleteResult(
                    item.Source, GridSourceDeleteStatus.NotPossible, ex.Message)));
                return results;
            }
            foreach (var item in candidates)
            {
                if (consent != Result.Ok)
                    results.Add(new(item.Source, GridSourceDeleteStatus.Declined));
                else
                    results.Add(VerifyDeleted(resolver, item.Source, item.Media));
            }
            return results;
        }

        // Android 5–10 has no MediaStore batch-delete request. Confirm once in-app,
        // then use each document provider's delete permission where supported.
        bool approved = await MainThread.InvokeOnMainThreadAsync(() =>
            Shell.Current.DisplayAlert("Delete source images",
                $"Delete {candidates.Count} source images whose panels were saved?",
                "Delete", "Keep"));
        foreach (var item in candidates)
        {
            if (!approved)
            {
                results.Add(new(item.Source, GridSourceDeleteStatus.Declined));
                continue;
            }
            try
            {
                bool deleted = DocumentsContract.DeleteDocument(resolver, item.Document);
                results.Add(new(item.Source, deleted ? GridSourceDeleteStatus.Deleted :
                    GridSourceDeleteStatus.NotPossible,
                    deleted ? "" : "the document provider did not delete it"));
            }
            catch (Exception ex)
            {
                results.Add(new(item.Source, GridSourceDeleteStatus.NotPossible, ex.Message));
            }
        }
        return results;
    }

    private static GridSourceDeleteResult VerifyDeleted(ContentResolver resolver,
        GridCuttingSource source, Uri media)
    {
        try
        {
            using var cursor = resolver.Query(media, ["_id"], null, null, null);
            if (cursor != null && !cursor.MoveToFirst())
                return new(source, GridSourceDeleteStatus.Deleted);
            return new(source, GridSourceDeleteStatus.NotPossible,
                cursor == null ? "deletion could not be verified" : "the image still exists");
        }
        catch (Exception ex)
        {
            return new(source, GridSourceDeleteStatus.NotPossible,
                "deletion could not be verified: " + ex.Message);
        }
    }

    public Task<IReadOnlyList<AgentBatchInputFile>> PickImageFolderAsync() =>
        Task.FromResult<IReadOnlyList<AgentBatchInputFile>>([]);

    public async Task<string?> SaveFileAsync(string sourcePath, string suggestedName)
    {
        await using var stream = File.OpenRead(sourcePath);
        var result = await FileSaver.Default.SaveAsync(suggestedName, stream, CancellationToken.None);
        return result.IsSuccessful ? result.FilePath : null;
    }

    public Task<string?> SaveToDefaultFolderAsync(string sourcePath, string suggestedName) =>
        Task.FromResult<string?>(null);

    public Task ShareFileAsync(string path, string title) => Share.Default.RequestAsync(
        new ShareFileRequest { Title = title, File = new ShareFile(path) });

    public Task OpenLastSavedFolderAsync() => Task.CompletedTask;

    private static AgentBatchInputFile ToInput(FileResult file) =>
        new(file.FileName, file.OpenReadAsync);
}
