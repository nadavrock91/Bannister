using System.Diagnostics;
using CommunityToolkit.Maui.Storage;
using Bannister.Services;

namespace Bannister.Platforms.Windows;

public class WindowsAgentBatchFilePlatform : IAgentBatchFilePlatform
{
    private const string LastFolderKey = "agent_batch_last_export_folder";
    private static readonly HashSet<string> ImageExtensions =
        [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif"];

    public bool SupportsImageFolder => true;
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

    public async Task<IReadOnlyList<GridCuttingSource>> PickDeletableImagesAsync() =>
        (await PickImagesAsync()).Select(file => new GridCuttingSource(
            file.FileName, file.OpenReadAsync, file.OriginalPath)).ToList();

    public Task<IReadOnlyList<GridSourceDeleteResult>> DeletePickedImagesAsync(
        IReadOnlyList<GridCuttingSource> sources) =>
        Task.FromResult<IReadOnlyList<GridSourceDeleteResult>>(
            sources.Select(source => new GridSourceDeleteResult(source,
                GridSourceDeleteStatus.NotPossible,
                "Windows sources are deleted immediately by the cutter after saving.")).ToList());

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
