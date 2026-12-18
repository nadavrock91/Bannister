using System.Diagnostics;
using System.Runtime.InteropServices;
using CommunityToolkit.Maui.Storage;
using Bannister.Services;

namespace Bannister.Platforms.Windows;

public class WindowsAgentBatchFilePlatform : IAgentBatchFilePlatform
{
    private const string LastFolderKey = "agent_batch_last_export_folder";
    private const string GridSourceFolderKey = "grid_cut_source_folder";
    private static readonly HashSet<string> ImageExtensions =
        [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];

    public bool SupportsImageFolder => true;
    public bool CanOpenSavedFileLocation => true;
    public bool CanOpenLastSavedFolder
    {
        get
        {
            string folder = Preferences.Default.Get(LastFolderKey, "");
            return folder.Length > 0 && Directory.Exists(folder);
        }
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

    public async Task<IReadOnlyList<GridCuttingSource>> PickDeletableImagesAsync() =>
        (await PickImagesAsync()).Select(file => new GridCuttingSource(
            file.FileName, file.OpenReadAsync, file.OriginalPath)).ToList();

    public Task<IReadOnlyList<GridSourceDeleteResult>> DeletePickedImagesAsync(
        IReadOnlyList<GridCuttingSource> sources) =>
        Task.FromResult<IReadOnlyList<GridSourceDeleteResult>>(
            sources.Select(source => new GridSourceDeleteResult(source,
                GridSourceDeleteStatus.NotPossible,
                "Windows sources are deleted immediately by the cutter after saving.")).ToList());

    public Task<GridSourceFolder?> GetGridSourceFolderAsync()
    {
        string path = Preferences.Default.Get(GridSourceFolderKey, "");
        return Task.FromResult<GridSourceFolder?>(Directory.Exists(path)
            ? new GridSourceFolder(Path.GetFileName(path), path) : null);
    }

    public async Task<GridSourceFolder?> ChooseGridSourceFolderAsync()
    {
        var selected = await FolderPicker.Default.PickAsync(CancellationToken.None);
        if (!selected.IsSuccessful || !Directory.Exists(selected.Folder.Path)) return null;
        string path = selected.Folder.Path;
        Preferences.Default.Set(GridSourceFolderKey, path);
        return new GridSourceFolder(Path.GetFileName(path), path);
    }

    public Task<IReadOnlyList<GridCuttingSource>> LoadGridSourceFolderAsync(GridSourceFolder folder)
    {
        if (!Directory.Exists(folder.Id)) throw new GridSourceFolderAccessException("The source folder is unavailable. Choose it again.");
        IReadOnlyList<GridCuttingSource> sources = Directory.EnumerateFiles(folder.Id, "*", SearchOption.TopDirectoryOnly)
            .Where(path => new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .OrderBy(File.GetLastWriteTimeUtc).ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Select(path => new GridCuttingSource(Path.GetFileName(path),
                () => Task.FromResult<Stream>(File.OpenRead(path)), path, SourceFolderId: folder.Id)).ToList();
        return Task.FromResult(sources);
    }

    public Task<GridSourceActionResult> ProcessGridSourceAsync(GridCuttingSource source, GridSourceAfterCrop action)
    {
        if (action == GridSourceAfterCrop.Keep)
            return Task.FromResult(new GridSourceActionResult(source, GridSourceActionStatus.Kept));
        try
        {
            if (source.OriginalPath is not { } path || source.SourceFolderId is not { } folder ||
                !File.Exists(path) || !Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Source is no longer in the selected folder.");
            if (action == GridSourceAfterCrop.Delete)
            {
                File.Delete(path);
                return Task.FromResult(new GridSourceActionResult(source, GridSourceActionStatus.Deleted));
            }
            string targetFolder = Path.Combine(folder, "cropped");
            Directory.CreateDirectory(targetFolder);
            string target = Path.Combine(targetFolder, source.Name);
            for (int i = 2; File.Exists(target); i++)
                target = Path.Combine(targetFolder, $"{Path.GetFileNameWithoutExtension(source.Name)}_{i}{Path.GetExtension(source.Name)}");
            File.Move(path, target);
            return Task.FromResult(new GridSourceActionResult(source, GridSourceActionStatus.Moved, target));
        }
        catch (Exception ex) { return Task.FromResult(new GridSourceActionResult(source, GridSourceActionStatus.Failed, ex.Message)); }
    }

    public async Task<IReadOnlyList<AgentBatchInputFile>> PickImageFolderAsync()
    {
        var result = await FolderPicker.Default.PickAsync(CancellationToken.None);
        if (!result.IsSuccessful || !Directory.Exists(result.Folder.Path)) return [];
        return Directory.EnumerateFiles(result.Folder.Path, "*", SearchOption.TopDirectoryOnly)
            .Where(path => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .Select(path =>
            {
                string captured = path;
                return new AgentBatchInputFile(Path.GetFileName(captured),
                    () => Task.FromResult<Stream>(File.OpenRead(captured)), captured);
            }).ToList();
    }

    public async Task<string?> SaveFileAsync(string sourcePath, string suggestedName)
    {
        await using var stream = File.OpenRead(sourcePath);
        var result = await FileSaver.Default.SaveAsync(suggestedName, stream, CancellationToken.None);
        if (!result.IsSuccessful || string.IsNullOrWhiteSpace(result.FilePath)) return null;
        string? folder = Path.GetDirectoryName(result.FilePath);
        if (!string.IsNullOrWhiteSpace(folder)) Preferences.Default.Set(LastFolderKey, folder);
        return result.FilePath;
    }

    public Task<string?> SaveToDefaultFolderAsync(string sourcePath, string suggestedName)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Bannister Exports");
        Directory.CreateDirectory(folder);
        string baseName = Path.GetFileNameWithoutExtension(suggestedName);
        string extension = Path.GetExtension(suggestedName);
        string target = Path.Combine(folder, suggestedName);
        for (int suffix = 2; File.Exists(target); suffix++)
            target = Path.Combine(folder, $"{baseName}_{suffix}{extension}");
        File.Copy(sourcePath, target);
        Preferences.Default.Set(LastFolderKey, folder);
        return Task.FromResult<string?>(target);
    }

    public Task ShareFileAsync(string path, string title) => Share.Default.RequestAsync(
        new ShareFileRequest { Title = title, File = new ShareFile(path) });

    public Task<string> SaveToDownloadsAsync(string sourcePath, string suggestedName, string mimeType)
    {
        Guid downloadsId = new("374DE290-123F-4565-9164-39C4925E467B");
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref downloadsId, 0, IntPtr.Zero, out var folderPointer));
        string folder;
        try { folder = Marshal.PtrToStringUni(folderPointer) ?? throw new IOException("Downloads folder is unavailable."); }
        finally { Marshal.FreeCoTaskMem(folderPointer); }
        Directory.CreateDirectory(folder);
        string name = Path.GetFileName(suggestedName);
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        for (int suffix = 1; ; suffix++)
        {
            string target = Path.Combine(folder, suffix == 1 ? name : $"{stem} ({suffix}){extension}");
            try
            {
                File.Copy(sourcePath, target, overwrite: false);
                return Task.FromResult(target);
            }
            catch (IOException) when (File.Exists(target)) { }
        }
    }

    public Task OpenSavedFileLocationAsync(string savedFile)
    {
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            ArgumentList = { "/select,", savedFile },
            UseShellExecute = true
        });
        return Task.CompletedTask;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath([In] ref Guid rfid, uint dwFlags,
        IntPtr hToken, out IntPtr ppszPath);

    public Task OpenLastSavedFolderAsync()
    {
        string folder = Preferences.Default.Get(LastFolderKey, "");
        if (folder.Length > 0 && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    private static AgentBatchInputFile ToInput(FileResult file) =>
        new(file.FileName, file.OpenReadAsync, file.FullPath);
}
