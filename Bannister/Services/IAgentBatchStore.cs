using Bannister.Models;

namespace Bannister.Services;

public interface IAgentBatchStore
{
    bool IsDeviceLocalStore { get; }
    bool CanEdit(AgentBatch batch);
    bool CanCopyToDevice(AgentBatch batch);
    string GetImagePath(AgentBatchImage image);
    bool ImageFileExists(AgentBatchImage image);
    string GetStripImagePath(AgentBatchImage image);
    bool StripImageFileExists(AgentBatchImage image);

    Task<List<AgentBatch>> GetBatchesAsync(string username, string contextKey, bool archived = false);
    Task<AgentBatch> CreateBatchAsync(string username, string contextKey, string name, string settings, int target);
    Task UpdateBatchAsync(AgentBatch batch);
    Task ArchiveAsync(AgentBatch batch);
    Task<AgentBatch> DuplicateAsync(AgentBatch source);
    Task<AgentBatch> CopyToDeviceAsync(AgentBatch source);
    Task<List<AgentBatchImage>> GetImagesAsync(AgentBatch batch);
    Task AddFilesAsync(AgentBatch batch, IReadOnlyList<AgentBatchInputFile> files);
    Task UpdateImageAsync(AgentBatch batch, AgentBatchImage image);
    Task SetStripImageAsync(AgentBatch batch, AgentBatchImage image, AgentBatchInputFile? input);
    Task MoveImageAsync(AgentBatch batch, AgentBatchImage image, int direction);
    Task RemoveImageAsync(AgentBatch batch, AgentBatchImage image);
    Task<List<AgentBatchPromptRow>> GetRowsAsync(AgentBatch batch);
    Task<AgentBatchExport> ExportAsync(AgentBatch batch, IReadOnlyList<string> doNots);
}

public sealed class AgentBatchStoreSelector
{
    private readonly DeviceModeService _deviceMode;
    private readonly AgentBatchService _database;
    private readonly LocalAgentBatchStore _local;

    public AgentBatchStoreSelector(
        DeviceModeService deviceMode,
        AgentBatchService database,
        LocalAgentBatchStore local)
    {
        _deviceMode = deviceMode;
        _database = database;
        _local = local;
    }

    public IAgentBatchStore Current => _deviceMode.IsReadOnly ? _local : _database;
}
