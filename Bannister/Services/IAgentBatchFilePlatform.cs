namespace Bannister.Services;

public interface IAgentBatchFilePlatform
{
    bool SupportsImageFolder { get; }
    bool CanOpenLastSavedFolder { get; }
    bool CanOpenSavedFileLocation { get; }
    Task<AgentBatchInputFile?> PickSingleImageAsync();
    Task<IReadOnlyList<AgentBatchInputFile>> PickImagesAsync();
    Task<IReadOnlyList<GridCuttingSource>> PickDeletableImagesAsync();
    Task<IReadOnlyList<GridSourceDeleteResult>> DeletePickedImagesAsync(
        IReadOnlyList<GridCuttingSource> sources);
    Task<GridSourceFolder?> GetGridSourceFolderAsync();
    Task<GridSourceFolder?> ChooseGridSourceFolderAsync();
    Task<IReadOnlyList<GridCuttingSource>> LoadGridSourceFolderAsync(GridSourceFolder folder);
    Task<GridSourceActionResult> ProcessGridSourceAsync(GridCuttingSource source,
        GridSourceAfterCrop action);
    Task<IReadOnlyList<AgentBatchInputFile>> PickImageFolderAsync();
    Task<string?> SaveFileAsync(string sourcePath, string suggestedName);
    Task<string?> SaveToDefaultFolderAsync(string sourcePath, string suggestedName);
    Task<string> SaveToDownloadsAsync(string sourcePath, string suggestedName, string mimeType);
    Task ShareFileAsync(string path, string title);
    Task OpenLastSavedFolderAsync();
    Task OpenSavedFileLocationAsync(string savedFile);
}
