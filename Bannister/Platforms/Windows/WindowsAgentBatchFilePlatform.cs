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
                    () => Task.FromResult<Stream>(File.OpenRead(captured)));
            }).ToList();
    }

    public async Task<AgentBatchInputFile?> PickCsvAsync()
    {
        var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            [DevicePlatform.WinUI] = [".csv"]
        });
        var file = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Pick returned prompts.csv",
            FileTypes = types
        });
        return file == null ? null : ToInput(file);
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
        new(file.FileName, file.OpenReadAsync);
}
