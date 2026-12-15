using Android.Content;
using Android.Media;
using Android.OS;
using Android.Provider;
using Uri = Android.Net.Uri;

namespace Bannister.Platforms.Android;

public static class MediaStoreHelper
{
    public static async Task<string> SaveToDownloadsAsync(Context context, string sourcePath,
        string suggestedName, string mimeType)
    {
        var resolver = context.ContentResolver
            ?? throw new InvalidOperationException("ContentResolver unavailable.");
        string name = System.IO.Path.GetFileName(suggestedName);
        string stem = System.IO.Path.GetFileNameWithoutExtension(name);
        string extension = System.IO.Path.GetExtension(name);
        if (Build.VERSION.SdkInt < BuildVersionCodes.Q)
        {
            var status = await Permissions.RequestAsync<Permissions.StorageWrite>();
            if (status != PermissionStatus.Granted)
                throw new UnauthorizedAccessException("Storage permission is needed to save to Downloads.");
            string folder = global::Android.OS.Environment
                .GetExternalStoragePublicDirectory(global::Android.OS.Environment.DirectoryDownloads)!
                .AbsolutePath;
            System.IO.Directory.CreateDirectory(folder);
            for (int suffix = 1; ; suffix++)
            {
                string target = System.IO.Path.Combine(folder,
                    suffix == 1 ? name : $"{stem} ({suffix}){extension}");
                System.IO.FileStream output;
                try { output = new System.IO.FileStream(target, System.IO.FileMode.CreateNew); }
                catch (IOException) when (System.IO.File.Exists(target)) { continue; }
                try
                {
                    using var input = System.IO.File.OpenRead(sourcePath);
                    using (output)
                    await input.CopyToAsync(output);
                    MediaScannerConnection.ScanFile(context, [target], [mimeType], null);
                    return target;
                }
                catch
                {
                    output.Dispose();
                    System.IO.File.Delete(target);
                    throw;
                }
            }
        }

        var collection = MediaStore.Downloads.ExternalContentUri
            ?? throw new IOException("Downloads collection is unavailable.");
        for (int suffix = 1; ; suffix++)
        {
            string candidate = suffix == 1 ? name : $"{stem} ({suffix}){extension}";
            using (var existing = resolver.Query(collection, ["_id"],
                $"{MediaStore.IMediaColumns.DisplayName} = ? AND {MediaStore.IMediaColumns.RelativePath} = ?",
                [candidate, global::Android.OS.Environment.DirectoryDownloads + "/"], null))
            {
                if (existing?.MoveToFirst() == true) continue;
            }
            var values = new ContentValues();
            values.Put(MediaStore.IMediaColumns.DisplayName, candidate);
            values.Put(MediaStore.IMediaColumns.MimeType, mimeType);
            values.Put(MediaStore.IMediaColumns.RelativePath,
                global::Android.OS.Environment.DirectoryDownloads + "/");
            values.Put(MediaStore.IMediaColumns.IsPending, 1);
            Uri? uri = resolver.Insert(collection, values);
            if (uri == null) throw new IOException("Could not create a Downloads entry.");
            try
            {
                await using (var input = System.IO.File.OpenRead(sourcePath))
                await using (var output = resolver.OpenOutputStream(uri)
                    ?? throw new IOException("Could not write the Downloads entry."))
                    await input.CopyToAsync(output);
                var published = new ContentValues();
                published.Put(MediaStore.IMediaColumns.IsPending, 0);
                resolver.Update(uri, published, null, null);
                return uri.ToString()!;
            }
            catch
            {
                resolver.Delete(uri, null, null);
                throw;
            }
        }
    }

    /// <summary>
    /// Saves PNG bytes to the device gallery (Pictures/BannisterCrops).
    /// Returns the number of files saved, throws on failure.
    /// </summary>
    public static int SavePanelsToGallery(
        Context context,
        IReadOnlyList<(string FileName, byte[] Bytes)> panels)
    {
        int saved = 0;
        foreach (var (fileName, bytes) in panels)
        {
            var values = new ContentValues();
            values.Put(MediaStore.IMediaColumns.DisplayName, fileName);
            values.Put(MediaStore.IMediaColumns.MimeType, "image/png");
            values.Put(MediaStore.IMediaColumns.RelativePath,
                "Pictures/BannisterCrops");

            var resolver = context.ContentResolver
                ?? throw new InvalidOperationException("ContentResolver unavailable.");

            Uri? uri = null;
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            {
                uri = resolver.Insert(
                    MediaStore.Images.Media.ExternalContentUri!, values);
            }
            else
            {
                // Android 9 and below — write to file then insert
                var dir = System.IO.Path.Combine(
                    global::Android.OS.Environment
                        .GetExternalStoragePublicDirectory(
                            global::Android.OS.Environment.DirectoryPictures)!
                        .AbsolutePath,
                    "BannisterCrops");
                System.IO.Directory.CreateDirectory(dir);
                var path = System.IO.Path.Combine(dir, fileName);
                System.IO.File.WriteAllBytes(path, bytes);
                values.Put(MediaStore.IMediaColumns.Data, path);
                uri = resolver.Insert(
                    MediaStore.Images.Media.ExternalContentUri!, values);
                saved++;
                continue;
            }

            if (uri == null)
                throw new InvalidOperationException(
                    $"MediaStore could not create entry for {fileName}.");

            using var stream = resolver.OpenOutputStream(uri)
                ?? throw new InvalidOperationException(
                    $"Could not open output stream for {fileName}.");
            stream.Write(bytes, 0, bytes.Length);
            saved++;
        }
        return saved;
    }
}
