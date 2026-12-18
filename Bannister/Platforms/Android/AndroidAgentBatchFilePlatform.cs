using CommunityToolkit.Maui.Storage;
using Bannister.Services;
using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Provider;
using System.Security.Cryptography;
using Uri = Android.Net.Uri;

namespace Bannister.Platforms.Android;

public class AndroidAgentBatchFilePlatform : IAgentBatchFilePlatform
{
    private const int PickForDeletionRequest = 7711;
    private const int DeleteMediaRequest = 7712;
    private const int PickSourceTreeRequest = 7713;
    private const string SourceTreeKey = "grid_cut_source_tree";
    private const string FolderMime = "vnd.android.document/directory";
    private static readonly object RequestLock = new();
    private static TaskCompletionSource<(Result Result, Intent? Data)>? _pickResult;
    private static TaskCompletionSource<Result>? _deleteResult;
    private static TaskCompletionSource<(Result Result, Intent? Data)>? _treeResult;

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
            else if (requestCode == PickSourceTreeRequest)
            {
                _treeResult?.TrySetResult((resultCode, data));
                _treeResult = null;
            }
        }
    }

    public bool SupportsImageFolder => false;
    public bool CanOpenLastSavedFolder => false;
    public bool CanOpenSavedFileLocation => false;

    public Task<GridSourceFolder?> GetGridSourceFolderAsync()
    {
        string value = Preferences.Default.Get(SourceTreeKey, "");
        if (string.IsNullOrWhiteSpace(value)) return Task.FromResult<GridSourceFolder?>(null);
        var uri = Uri.Parse(value);
        if (uri == null || !HasTreeGrant(uri))
            throw new GridSourceFolderAccessException("Source folder access was revoked. Choose the folder again.");
        try
        {
            var root = DocumentsContract.BuildDocumentUriUsingTree(uri, DocumentsContract.GetTreeDocumentId(uri));
            using var cursor = Resolver.Query(root, ["_display_name"], null, null, null);
            if (cursor?.MoveToFirst() != true)
                throw new GridSourceFolderAccessException("Source folder is unavailable. Choose it again.");
            return Task.FromResult<GridSourceFolder?>(new(cursor.GetString(0) ?? "Source folder", value));
        }
        catch (GridSourceFolderAccessException) { throw; }
        catch (Exception ex) { throw new GridSourceFolderAccessException("Source folder is unavailable. Choose it again: " + ex.Message); }
    }

    public async Task<GridSourceFolder?> ChooseGridSourceFolderAsync()
    {
        var activity = Platform.CurrentActivity as MainActivity
            ?? throw new InvalidOperationException("Android folder picker is unavailable.");
        TaskCompletionSource<(Result Result, Intent? Data)> completion;
        lock (RequestLock)
        {
            if (_treeResult != null) throw new InvalidOperationException("A folder picker is already open.");
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _treeResult = completion;
        }
        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var intent = new Intent(Intent.ActionOpenDocumentTree);
                intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission |
                    ActivityFlags.GrantPersistableUriPermission | ActivityFlags.GrantPrefixUriPermission);
                activity.StartActivityForResult(intent, PickSourceTreeRequest);
            });
            var (result, data) = await completion.Task;
            if (result != Result.Ok || data?.Data is not { } uri) return null;
            var grants = data.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            Resolver.TakePersistableUriPermission(uri, grants);
            if (!HasTreeGrant(uri))
                throw new GridSourceFolderAccessException("Read and write access is needed. Choose a folder that allows both.");
            Preferences.Default.Set(SourceTreeKey, uri.ToString());
            return await GetGridSourceFolderAsync();
        }
        finally
        {
            lock (RequestLock)
                if (ReferenceEquals(_treeResult, completion)) _treeResult = null;
        }
    }

    public Task<IReadOnlyList<GridCuttingSource>> LoadGridSourceFolderAsync(GridSourceFolder folder)
    {
        var tree = RequireTree(folder.Id);
        var rootId = DocumentsContract.GetTreeDocumentId(tree);
        var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, rootId);
        var files = new List<(GridCuttingSource Source, long Modified)>();
        try
        {
            using var cursor = Resolver.Query(children,
                ["document_id", "_display_name", "mime_type", "last_modified"], null, null, null);
            if (cursor == null) throw new IOException("Folder listing is unavailable.");
            while (cursor.MoveToNext())
            {
                string name = cursor.GetString(1) ?? "";
                if (cursor.GetString(2) == FolderMime ||
                    !new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)) continue;
                string id = cursor.GetString(0) ?? "";
                var doc = DocumentsContract.BuildDocumentUriUsingTree(tree, id);
                var captured = doc;
                var source = new GridCuttingSource(name,
                    () => Task.FromResult<Stream>(Resolver.OpenInputStream(captured)
                        ?? throw new IOException($"Cannot open {name}.")),
                    ContentUri: doc.ToString(), SourceFolderId: folder.Id);
                files.Add((source, cursor.IsNull(3) ? 0 : cursor.GetLong(3)));
            }
        }
        catch (Exception ex) when (ex is not GridSourceFolderAccessException)
        { throw new GridSourceFolderAccessException("Source folder cannot be read. Choose it again: " + ex.Message); }
        return Task.FromResult<IReadOnlyList<GridCuttingSource>>(files
            .OrderBy(file => file.Modified).ThenBy(file => file.Source.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.Source).ToList());
    }

    public async Task<GridSourceActionResult> ProcessGridSourceAsync(GridCuttingSource source,
        GridSourceAfterCrop action)
    {
        if (action == GridSourceAfterCrop.Keep)
            return new(source, GridSourceActionStatus.Kept);
        try
        {
            var tree = RequireTree(source.SourceFolderId ?? "");
            var rootId = DocumentsContract.GetTreeDocumentId(tree);
            var root = DocumentsContract.BuildDocumentUriUsingTree(tree, rootId);
            var document = Uri.Parse(source.ContentUri ?? "") ?? throw new IOException("Source document is missing.");
            if (action == GridSourceAfterCrop.Delete)
            {
                if (!DocumentsContract.DeleteDocument(Resolver, document)) throw new IOException("The folder provider refused deletion.");
                return new(source, GridSourceActionStatus.Deleted);
            }
            var targetFolder = GetOrCreateCroppedFolder(tree, root, rootId);
            string name = UniqueName(tree, DocumentsContract.GetDocumentId(targetFolder), source.Name);
            // A provider may support direct moves. If it does not, copy and verify before deletion.
            if (Build.VERSION.SdkInt >= BuildVersionCodes.N && name == source.Name)
            {
                try
                {
                    var moved = DocumentsContract.MoveDocument(Resolver, document, root, targetFolder);
                    if (moved != null) return new(source, GridSourceActionStatus.Moved, "cropped/" + name);
                }
                catch (Exception) { /* The provider did not move it; use verified copy. */ }
            }
            string mime = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg"
            };
            var copy = DocumentsContract.CreateDocument(Resolver, targetFolder, mime, name)
                ?? throw new IOException("The folder provider could not create the destination.");
            try
            {
                await using (var input = Resolver.OpenInputStream(document) ?? throw new IOException("Source cannot be read."))
                await using (var output = Resolver.OpenOutputStream(copy, "w") ?? throw new IOException("Destination cannot be written."))
                    await input.CopyToAsync(output);
                byte[] oldHash, newHash;
                await using (var input = Resolver.OpenInputStream(document) ?? throw new IOException("Source cannot be verified."))
                    oldHash = await SHA256.HashDataAsync(input);
                await using (var input = Resolver.OpenInputStream(copy) ?? throw new IOException("Destination cannot be verified."))
                    newHash = await SHA256.HashDataAsync(input);
                if (!oldHash.SequenceEqual(newHash)) throw new IOException("Copied file did not match the source.");
                if (!DocumentsContract.DeleteDocument(Resolver, document))
                    throw new IOException("Copy verified, but the provider refused to delete the original.");
                return new(source, GridSourceActionStatus.Moved, "cropped/" + name);
            }
            catch
            {
                try { DocumentsContract.DeleteDocument(Resolver, copy); } catch { /* Keep original. */ }
                throw;
            }
        }
        catch (Exception ex) { return new(source, GridSourceActionStatus.Failed, ex.Message); }
    }

    private static ContentResolver Resolver => global::Android.App.Application.Context.ContentResolver
        ?? throw new IOException("Android content resolver is unavailable.");

    private static bool HasTreeGrant(Uri uri) => Resolver.PersistedUriPermissions?.Any(grant =>
        grant.Uri?.ToString() == uri.ToString() && grant.IsReadPermission && grant.IsWritePermission) == true;

    private static Uri RequireTree(string value)
    {
        var uri = Uri.Parse(value);
        if (uri == null || !HasTreeGrant(uri))
            throw new GridSourceFolderAccessException("Source folder access was revoked. Choose the folder again.");
        return uri;
    }

    private static Uri GetOrCreateCroppedFolder(Uri tree, Uri root, string rootId)
    {
        using var cursor = Resolver.Query(DocumentsContract.BuildChildDocumentsUriUsingTree(tree, rootId),
            ["document_id", "_display_name", "mime_type"], null, null, null);
        if (cursor != null) while (cursor.MoveToNext())
            if (string.Equals(cursor.GetString(1), "cropped", StringComparison.OrdinalIgnoreCase) && cursor.GetString(2) == FolderMime)
                return DocumentsContract.BuildDocumentUriUsingTree(tree, cursor.GetString(0) ?? "");
        return DocumentsContract.CreateDocument(Resolver, root, FolderMime, "cropped")
            ?? throw new IOException("Could not create the cropped folder.");
    }

    private static string UniqueName(Uri tree, string folderId, string name)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cursor = Resolver.Query(DocumentsContract.BuildChildDocumentsUriUsingTree(tree, folderId),
            ["_display_name"], null, null, null);
        if (cursor != null) while (cursor.MoveToNext()) names.Add(cursor.GetString(0) ?? "");
        string result = name;
        for (int i = 2; names.Contains(result); i++)
            result = $"{Path.GetFileNameWithoutExtension(name)}_{i}{Path.GetExtension(name)}";
        return result;
    }

    public async Task<IReadOnlyList<AgentBatchInputFile>> PickImagesAsync()
    {
        var files = await FilePicker.Default.PickMultipleAsync(new PickOptions
        {
            PickerTitle = "Add batch images",
            FileTypes = FilePickerFileType.Images
        });
        return files?.Select(ToInput).ToList() ?? [];
    }

    public async Task<AgentBatchInputFile?> PickSingleImageAsync()
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Choose batch image",
            FileTypes = FilePickerFileType.Images
        });
        return file == null ? null : ToInput(file);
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

    public Task<string> SaveToDownloadsAsync(string sourcePath, string suggestedName, string mimeType) =>
        MediaStoreHelper.SaveToDownloadsAsync(global::Android.App.Application.Context,
            sourcePath, suggestedName, mimeType);

    public Task ShareFileAsync(string path, string title) => Share.Default.RequestAsync(
        new ShareFileRequest { Title = title, File = new ShareFile(path) });

    public Task OpenLastSavedFolderAsync() => Task.CompletedTask;

    public Task OpenSavedFileLocationAsync(string savedFile) => Task.CompletedTask;

    private static AgentBatchInputFile ToInput(FileResult file) =>
        new(file.FileName, file.OpenReadAsync);
}
