using CommunityToolkit.Maui.Storage;
using Bannister.Services;

namespace Bannister.Platforms.Android;

public class AndroidAgentBatchFilePlatform : IAgentBatchFilePlatform
{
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

    public Task<IReadOnlyList<AgentBatchInputFile>> PickImageFolderAsync() =>
        Task.FromResult<IReadOnlyList<AgentBatchInputFile>>([]);

    public async Task<AgentBatchInputFile?> PickCsvAsync()
    {
        var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            [DevicePlatform.Android] = ["text/csv", "text/comma-separated-values", "text/plain"]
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
        return result.IsSuccessful ? result.FilePath : null;
    }

    public Task ShareFileAsync(string path, string title) => Share.Default.RequestAsync(
        new ShareFileRequest { Title = title, File = new ShareFile(path) });

    public Task OpenLastSavedFolderAsync() => Task.CompletedTask;

    private static AgentBatchInputFile ToInput(FileResult file) =>
        new(file.FileName, file.OpenReadAsync);
}
