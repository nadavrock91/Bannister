namespace Bannister.Services;

public interface IAgentBatchFilePlatform
{
    bool SupportsImageFolder { get; }
    bool CanOpenLastSavedFolder { get; }
    Task<IReadOnlyList<AgentBatchInputFile>> PickImagesAsync();
    Task<IReadOnlyList<AgentBatchInputFile>> PickImageFolderAsync();
    Task<AgentBatchInputFile?> PickCsvAsync();
    Task<string?> SaveFileAsync(string sourcePath, string suggestedName);
    Task ShareFileAsync(string path, string title);
    Task OpenLastSavedFolderAsync();
}
