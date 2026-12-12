namespace Bannister.Services;

public interface IAgentBatchFilePlatform
{
    bool SupportsImageFolder { get; }
    bool CanOpenLastSavedFolder { get; }
    Task<IReadOnlyList<AgentBatchInputFile>> PickImagesAsync();
    Task<IReadOnlyList<AgentBatchInputFile>> PickImageFolderAsync();
    Task<string?> SaveFileAsync(string sourcePath, string suggestedName);
    Task<string?> SaveToDefaultFolderAsync(string sourcePath, string suggestedName);
    Task ShareFileAsync(string path, string title);
    Task OpenLastSavedFolderAsync();
}
