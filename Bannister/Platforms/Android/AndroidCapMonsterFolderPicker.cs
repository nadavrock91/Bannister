using Android.App;
using Android.Content;
using Android.Provider;
using Bannister.Services;
using Uri = Android.Net.Uri;

namespace Bannister.Platforms.Android;

internal static class AndroidCapMonsterFolderPicker
{
    private const int RequestCode = 7720;
    private static readonly object Gate = new();
    private static TaskCompletionSource<(Result Result, Intent? Data)>? _pending;

    public static void CompleteActivityResult(int requestCode, Result result, Intent? data)
    {
        if (requestCode != RequestCode) return;
        lock (Gate)
        {
            _pending?.TrySetResult((result, data));
            _pending = null;
        }
    }

    public static async Task<IReadOnlyList<AgentBatchInputFile>> PickAsync()
    {
        var activity = Platform.CurrentActivity as MainActivity
            ?? throw new InvalidOperationException("Android folder picker is unavailable.");
        TaskCompletionSource<(Result Result, Intent? Data)> completion;
        lock (Gate)
        {
            if (_pending != null) throw new InvalidOperationException("A folder picker is already open.");
            _pending = completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var intent = new Intent(Intent.ActionOpenDocumentTree);
                intent.AddFlags(ActivityFlags.GrantReadUriPermission);
                activity.StartActivityForResult(intent, RequestCode);
            });
            var (result, data) = await completion.Task;
            if (result != Result.Ok || data?.Data is not { } tree) return [];
            var resolver = global::Android.App.Application.Context.ContentResolver
                ?? throw new IOException("Android content resolver is unavailable.");
            string rootId = DocumentsContract.GetTreeDocumentId(tree);
            var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, rootId);
            var files = new List<AgentBatchInputFile>();
            using var cursor = resolver.Query(children,
                ["document_id", "_display_name", "mime_type"], null, null, null);
            if (cursor == null) throw new IOException("The selected folder cannot be read.");
            while (cursor.MoveToNext())
            {
                if (cursor.GetString(2) == "vnd.android.document/directory") continue;
                string name = cursor.GetString(1) ?? "";
                string id = cursor.GetString(0) ?? "";
                var document = DocumentsContract.BuildDocumentUriUsingTree(tree, id);
                var captured = document;
                files.Add(new AgentBatchInputFile(name,
                    () => Task.FromResult<Stream>(resolver.OpenInputStream(captured)
                        ?? throw new IOException($"Cannot open {name}."))));
            }
            return files;
        }
        finally
        {
            lock (Gate)
                if (ReferenceEquals(_pending, completion)) _pending = null;
        }
    }
}
