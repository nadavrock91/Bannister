using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bannister.Models;

namespace Bannister.Services;

/// <summary>
/// Secondary-device store. Main-device batches are exposed read-only from the downloaded
/// snapshot; editable batches live entirely under AppData/AgentBatches as JSON and images.
/// </summary>
public sealed class LocalAgentBatchStore : IAgentBatchStore
{
    private const string DocumentName = "batch.json";
    private const string TemplatePreferencePrefix = "agent_batch_local_template_";
    private readonly AgentBatchService _database;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public LocalAgentBatchStore(AgentBatchService database) => _database = database;

    public bool IsDeviceLocalStore => true;
    public bool CanEdit(AgentBatch batch) => batch.IsDeviceLocal;
    public bool CanCopyToDevice(AgentBatch batch) => !batch.IsDeviceLocal;
    public string GetImagePath(AgentBatchImage image) => AgentBatchService.ResolvePath(image.RelativePath);
    public bool ImageFileExists(AgentBatchImage image) =>
        image.RelativePath.Length > 0 && File.Exists(GetImagePath(image));
    public string GetStripImagePath(AgentBatchImage image) => AgentBatchService.ResolvePath(image.StripRelativePath);
    public bool StripImageFileExists(AgentBatchImage image) =>
        !string.IsNullOrWhiteSpace(image.StripRelativePath) && File.Exists(GetStripImagePath(image));

    public async Task<List<AgentBatch>> GetBatchesAsync(
        string username,
        string contextKey,
        bool archived = false)
    {
        var databaseBatches = await _database.GetBatchesAsync(username, contextKey, archived);
        foreach (var batch in databaseBatches) batch.IsDeviceLocal = false;

        await _gate.WaitAsync();
        try
        {
            var localBatches = new List<AgentBatch>();
            foreach (string path in EnumerateDocumentPaths())
            {
                var document = await LoadDocumentAtPathAsync(path);
                if (document == null) continue;
                if (!string.Equals(document.Batch.Username, username, StringComparison.Ordinal) ||
                    !string.Equals(document.Batch.ContextKey, contextKey, StringComparison.Ordinal) ||
                    document.Batch.IsArchived != archived)
                    continue;
                MarkLocal(document);
                localBatches.Add(document.Batch);
            }
            return databaseBatches.Concat(localBatches)
                .OrderByDescending(batch => batch.CreatedAt)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentBatch> CreateBatchAsync(
        string username,
        string contextKey,
        string name,
        string settings,
        int target)
    {
        var storageKey = Guid.NewGuid().ToString("N");
        var batch = new AgentBatch
        {
            Id = LocalId(storageKey),
            Username = username,
            ContextKey = contextKey,
            StorageKey = storageKey,
            Name = name.Trim(),
            Settings = settings.Trim(),
            TargetPerImage = Math.Max(1, target),
            InstructionTemplate = GetRememberedTemplate(username, contextKey),
            CreatedAt = DateTime.UtcNow,
            IsDeviceLocal = true
        };
        await SaveDocumentAsync(new LocalAgentBatchDocument { Batch = batch });
        return batch;
    }

    public async Task UpdateBatchAsync(AgentBatch batch)
    {
        EnsureLocal(batch);
        await _gate.WaitAsync();
        try
        {
            var document = await LoadDocumentAsync(batch.StorageKey) ??
                throw new InvalidOperationException("The device-local batch could not be found.");
            batch.Name = batch.Name.Trim();
            batch.Settings = batch.Settings.Trim();
            batch.InstructionTemplate = batch.InstructionTemplate.ReplaceLineEndings("\n").Trim();
            batch.TargetPerImage = Math.Max(1, batch.TargetPerImage);
            batch.IsDeviceLocal = true;
            document.Batch = batch;
            await SaveDocumentCoreAsync(document);
            RememberTemplate(batch.Username, batch.ContextKey, batch.InstructionTemplate);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ArchiveAsync(AgentBatch batch)
    {
        EnsureLocal(batch);
        batch.IsArchived = true;
        await UpdateBatchAsync(batch);
    }

    public async Task<AgentBatch> DuplicateAsync(AgentBatch source)
    {
        if (!source.IsDeviceLocal)
            return await CopyDatabaseBatchAsync(source, " copy");

        await _gate.WaitAsync();
        try
        {
            var sourceDocument = await LoadDocumentAsync(source.StorageKey) ??
                throw new InvalidOperationException("The device-local batch could not be found.");
            return await CloneDocumentCoreAsync(sourceDocument, " copy");
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<AgentBatch> CopyToDeviceAsync(AgentBatch source) =>
        source.IsDeviceLocal ? Task.FromResult(source) : CopyDatabaseBatchAsync(source, "");

    public async Task<List<AgentBatchImage>> GetImagesAsync(AgentBatch batch)
    {
        if (!batch.IsDeviceLocal)
            return await _database.GetImagesAsync(batch);

        await _gate.WaitAsync();
        try
        {
            var document = await LoadDocumentAsync(batch.StorageKey);
            if (document == null) return [];
            MarkLocal(document);
            return document.Images.OrderBy(image => image.SortOrder).ThenBy(image => image.Id).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AddFilesAsync(AgentBatch batch, IReadOnlyList<AgentBatchInputFile> files)
    {
        EnsureLocal(batch);
        if (files.Count == 0) return;
        await _gate.WaitAsync();
        try
        {
            var document = await LoadDocumentAsync(batch.StorageKey) ??
                throw new InvalidOperationException("The device-local batch could not be found.");
            var used = document.Images.Select(image => image.SafeName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            int sortOrder = document.Images.Count == 0 ? 0 : document.Images.Max(image => image.SortOrder) + 1;
            int nextId = document.Images.Count == 0 ? 1 : document.Images.Max(image => image.Id) + 1;
            foreach (var input in files)
            {
                var missing = document.Images.FirstOrDefault(image =>
                    image.RelativePath.Length == 0 &&
                    string.Equals(image.OriginalFileName, input.FileName, StringComparison.OrdinalIgnoreCase));
                if (missing != null)
                {
                    missing.RelativePath = await CopyInputFileAsync(batch.StorageKey, missing.SafeName, input);
                    continue;
                }

                string safeName = AgentBatchService.UniqueSafeFileName(input.FileName, used);
                used.Add(safeName);
                string relativePath = await CopyInputFileAsync(batch.StorageKey, safeName, input);
                document.Images.Add(new AgentBatchImage
                {
                    Id = nextId++,
                    BatchId = batch.Id,
                    SafeName = safeName,
                    OriginalFileName = input.FileName,
                    RelativePath = relativePath,
                    SortOrder = sortOrder++,
                    IsDeviceLocal = true
                });
            }
            await SaveDocumentCoreAsync(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpdateImageAsync(AgentBatch batch, AgentBatchImage image)
    {
        EnsureLocal(batch);
        await _gate.WaitAsync();
        try
        {
            var document = await LoadDocumentAsync(batch.StorageKey) ??
                throw new InvalidOperationException("The device-local batch could not be found.");
            var stored = document.Images.FirstOrDefault(item => item.Id == image.Id) ??
                throw new InvalidOperationException("The device-local batch image could not be found.");
            string extension = Path.GetExtension(image.SafeName);
            if (extension.Length == 0) extension = Path.GetExtension(image.OriginalFileName);
            var used = document.Images.Where(item => item.Id != image.Id)
                .Select(item => item.SafeName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            image.SafeName = AgentBatchService.UniqueSafeFileName(
                AgentBatchService.SafeFileName(image.SafeName, extension), used);
            image.PromptsText = image.PromptsText.ReplaceLineEndings("\n").Trim();
            image.IsDeviceLocal = true;
            CopyImageValues(image, stored);
            await SaveDocumentCoreAsync(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetStripImageAsync(AgentBatch batch, AgentBatchImage image, AgentBatchInputFile? input)
    {
        EnsureLocal(batch);
        await _gate.WaitAsync();
        try
        {
            var document = await LoadDocumentAsync(batch.StorageKey) ??
                throw new InvalidOperationException("The device-local batch could not be found.");
            var stored = document.Images.FirstOrDefault(item => item.Id == image.Id) ??
                throw new InvalidOperationException("The device-local batch image could not be found.");
            string previous = stored.StripRelativePath;
            string relativePath = "";
            if (input != null)
            {
                string extension = Path.GetExtension(input.FileName);
                if (string.IsNullOrWhiteSpace(extension)) extension = ".img";
                string name = $"strip-{image.Id}-{Guid.NewGuid():N}{extension}";
                relativePath = await CopyInputFileAsync(batch.StorageKey, name, input);
            }
            stored.StripRelativePath = relativePath;
            stored.StripOriginalFileName = input?.FileName ?? "";
            try { await SaveDocumentCoreAsync(document); }
            catch
            {
                DeleteLocalImageFile(batch.StorageKey, relativePath);
                throw;
            }
            image.StripRelativePath = relativePath;
            image.StripOriginalFileName = stored.StripOriginalFileName;
            DeleteLocalImageFile(batch.StorageKey, previous);
        }
        finally { _gate.Release(); }
    }

    public async Task MoveImageAsync(AgentBatch batch, AgentBatchImage image, int direction)
    {
        EnsureLocal(batch);
        await _gate.WaitAsync();
        try
        {
            var document = await LoadDocumentAsync(batch.StorageKey) ??
                throw new InvalidOperationException("The device-local batch could not be found.");
            var images = document.Images.OrderBy(item => item.SortOrder).ThenBy(item => item.Id).ToList();
            int index = images.FindIndex(item => item.Id == image.Id);
            int otherIndex = index + direction;
            if (index < 0 || otherIndex < 0 || otherIndex >= images.Count) return;
            (images[index].SortOrder, images[otherIndex].SortOrder) =
                (images[otherIndex].SortOrder, images[index].SortOrder);
            await SaveDocumentCoreAsync(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveImageAsync(AgentBatch batch, AgentBatchImage image)
    {
        EnsureLocal(batch);
        await _gate.WaitAsync();
        try
        {
            var document = await LoadDocumentAsync(batch.StorageKey) ??
                throw new InvalidOperationException("The device-local batch could not be found.");
            var stored = document.Images.FirstOrDefault(item => item.Id == image.Id);
            if (stored == null) return;
            DeleteLocalImageFile(batch.StorageKey, stored.RelativePath);
            DeleteLocalImageFile(batch.StorageKey, stored.StripRelativePath);
            document.Images.Remove(stored);
            await SaveDocumentCoreAsync(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<AgentBatchPromptRow>> GetRowsAsync(AgentBatch batch)
    {
        if (!batch.IsDeviceLocal)
            return await _database.GetRowsAsync(batch);
        return BuildRows(batch, await GetImagesAsync(batch));
    }

    public async Task<AgentBatchExport> ExportAsync(AgentBatch batch, IReadOnlyList<string> doNots)
    {
        EnsureLocal(batch);
        var images = await GetImagesAsync(batch);
        var rows = BuildRows(batch, images);
        return AgentBatchService.WriteExport(batch, images, rows, doNots);
    }

    private async Task<AgentBatch> CopyDatabaseBatchAsync(AgentBatch source, string nameSuffix)
    {
        var sourceImages = await _database.GetImagesAsync(source);
        await _gate.WaitAsync();
        try
        {
            var sourceDocument = new LocalAgentBatchDocument
            {
                Batch = source,
                Images = sourceImages
            };
            return await CloneDocumentCoreAsync(sourceDocument, nameSuffix);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<AgentBatch> CloneDocumentCoreAsync(LocalAgentBatchDocument source, string nameSuffix)
    {
        string storageKey = Guid.NewGuid().ToString("N");
        var batch = new AgentBatch
        {
            Id = LocalId(storageKey),
            Username = source.Batch.Username,
            ContextKey = source.Batch.ContextKey,
            StorageKey = storageKey,
            Name = source.Batch.Name + nameSuffix,
            CreatedAt = DateTime.UtcNow,
            TargetPerImage = source.Batch.TargetPerImage,
            Settings = source.Batch.Settings,
            InstructionTemplate = source.Batch.InstructionTemplate,
            IsArchived = false,
            IsDeviceLocal = true
        };
        var document = new LocalAgentBatchDocument { Batch = batch };
        int nextId = 1;
        foreach (var sourceImage in source.Images.OrderBy(image => image.SortOrder).ThenBy(image => image.Id))
        {
            string relativePath = "";
            string sourcePath = AgentBatchService.ResolvePath(sourceImage.RelativePath);
            if (sourceImage.RelativePath.Length > 0 && File.Exists(sourcePath))
            {
                relativePath = RelativeImagePath(storageKey, sourceImage.SafeName);
                string destination = AgentBatchService.ResolvePath(relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(sourcePath, destination, overwrite: true);
            }
            string stripRelativePath = "";
            string sourceStripPath = AgentBatchService.ResolvePath(sourceImage.StripRelativePath);
            if (!string.IsNullOrWhiteSpace(sourceImage.StripRelativePath) && File.Exists(sourceStripPath))
            {
                string stripName = $"strip-{nextId}-{Guid.NewGuid():N}{Path.GetExtension(sourceStripPath)}";
                stripRelativePath = RelativeImagePath(storageKey, stripName);
                string destination = AgentBatchService.ResolvePath(stripRelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(sourceStripPath, destination, overwrite: true);
            }
            document.Images.Add(new AgentBatchImage
            {
                Id = nextId++,
                BatchId = batch.Id,
                SafeName = sourceImage.SafeName,
                OriginalFileName = sourceImage.OriginalFileName,
                RelativePath = relativePath,
                StripRelativePath = stripRelativePath,
                StripOriginalFileName = sourceImage.StripOriginalFileName,
                SortOrder = sourceImage.SortOrder,
                PromptsText = sourceImage.PromptsText,
                IsDeviceLocal = true
            });
        }
        await SaveDocumentCoreAsync(document);
        return batch;
    }

    private async Task<string> CopyInputFileAsync(
        string storageKey,
        string safeName,
        AgentBatchInputFile input)
    {
        string relativePath = RelativeImagePath(storageKey, safeName);
        string destinationPath = AgentBatchService.ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        await using Stream source = await input.OpenReadAsync();
        await using Stream destination = File.Create(destinationPath);
        await source.CopyToAsync(destination);
        return relativePath;
    }

    private async Task SaveDocumentAsync(LocalAgentBatchDocument document)
    {
        await _gate.WaitAsync();
        try
        {
            await SaveDocumentCoreAsync(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task SaveDocumentCoreAsync(LocalAgentBatchDocument document)
    {
        MarkLocal(document);
        string folder = BatchFolder(document.Batch.StorageKey);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, DocumentName);
        string temporaryPath = path + ".tmp";
        string json = JsonSerializer.Serialize(document, JsonOptions);
        await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false));
        File.Move(temporaryPath, path, overwrite: true);
    }

    private static Task<LocalAgentBatchDocument?> LoadDocumentAsync(string storageKey) =>
        LoadDocumentAtPathAsync(Path.Combine(BatchFolder(storageKey), DocumentName));

    private static async Task<LocalAgentBatchDocument?> LoadDocumentAtPathAsync(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string json = await File.ReadAllTextAsync(path);
            var document = JsonSerializer.Deserialize<LocalAgentBatchDocument>(json, JsonOptions);
            if (document == null || string.IsNullOrWhiteSpace(document.Batch.StorageKey)) return null;
            if (document.Batch.InstructionTemplate == AgentBatchService.PreviousDefaultInstructionTemplate)
                document.Batch.InstructionTemplate = AgentBatchService.DefaultInstructionTemplate;
            MarkLocal(document);
            return document;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateDocumentPaths()
    {
        string root = RootFolder();
        return Directory.Exists(root)
            ? Directory.EnumerateFiles(root, DocumentName, SearchOption.AllDirectories)
            : [];
    }

    private static List<AgentBatchPromptRow> BuildRows(
        AgentBatch batch,
        IEnumerable<AgentBatchImage> images)
    {
        var rows = new List<AgentBatchPromptRow>();
        int id = 1;
        foreach (var image in images.OrderBy(item => item.SortOrder).ThenBy(item => item.Id))
        {
            var prompts = AgentBatchService.ParsePromptItems(image.PromptsText);
            for (int index = 0; index < prompts.Count; index++)
            {
                rows.Add(new AgentBatchPromptRow
                {
                    Id = id++,
                    BatchId = batch.Id,
                    BatchImageId = image.Id,
                    FileName = image.SafeName,
                    RowNumber = index + 1,
                    Title = prompts[index].Title,
                    Hook = prompts[index].Hook,
                    Prompt = prompts[index].Prompt
                });
            }
        }
        return rows;
    }

    private static void CopyImageValues(AgentBatchImage source, AgentBatchImage destination)
    {
        destination.SafeName = source.SafeName;
        destination.OriginalFileName = source.OriginalFileName;
        destination.RelativePath = source.RelativePath;
        destination.StripRelativePath = source.StripRelativePath;
        destination.StripOriginalFileName = source.StripOriginalFileName;
        destination.SortOrder = source.SortOrder;
        destination.PromptsText = source.PromptsText;
        destination.IsDeviceLocal = true;
    }

    private static void MarkLocal(LocalAgentBatchDocument document)
    {
        document.Batch.IsDeviceLocal = true;
        foreach (var image in document.Images)
        {
            image.BatchId = document.Batch.Id;
            image.IsDeviceLocal = true;
        }
    }

    private static void EnsureLocal(AgentBatch batch)
    {
        if (!batch.IsDeviceLocal)
            throw new InvalidOperationException("Copy this main-device batch to this device before editing it.");
    }

    private static int LocalId(string storageKey)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(storageKey));
        int value = BitConverter.ToInt32(hash, 0) & int.MaxValue;
        return value == 0 ? 1 : -value;
    }

    private static string RootFolder() =>
        Path.Combine(FileSystem.AppDataDirectory, AgentBatchService.StorageFolder);

    private static string BatchFolder(string storageKey) =>
        Path.Combine(RootFolder(), storageKey);

    private static string RelativeImagePath(string storageKey, string safeName) =>
        $"{AgentBatchService.StorageFolder}/{storageKey}/{safeName}";

    private static void DeleteLocalImageFile(string storageKey, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return;
        string root = Path.GetFullPath(BatchFolder(storageKey)) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(AgentBatchService.ResolvePath(relativePath));
        if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            File.Delete(path);
    }

    private static string GetRememberedTemplate(string username, string contextKey)
    {
        string template = Preferences.Default.Get(TemplatePreferenceKey(username, contextKey), "");
        return string.IsNullOrWhiteSpace(template) ||
            template == AgentBatchService.PreviousDefaultInstructionTemplate
            ? AgentBatchService.DefaultInstructionTemplate : template;
    }

    private static void RememberTemplate(string username, string contextKey, string template) =>
        Preferences.Default.Set(TemplatePreferenceKey(username, contextKey), template);

    private static string TemplatePreferenceKey(string username, string contextKey)
    {
        string identity = $"{username}\n{contextKey}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        return TemplatePreferencePrefix + hash;
    }

    private sealed class LocalAgentBatchDocument
    {
        public AgentBatch Batch { get; set; } = new();
        public List<AgentBatchImage> Images { get; set; } = [];
    }
}
