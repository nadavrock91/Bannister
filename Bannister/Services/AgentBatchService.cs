using System.IO.Compression;
using System.Text;
using Bannister.Models;

namespace Bannister.Services;

public sealed record AgentBatchInputFile(string FileName, Func<Task<Stream>> OpenReadAsync,
    string? OriginalPath = null);
public sealed record AgentBatchExport(string ZipPath, string Message, int ImageCount, int PromptCount, int TargetPerImage);
public class AgentBatchService : IAgentBatchStore
{
    internal const string PreviousDefaultInstructionTemplate =
        "For each image in the zip, work down the prompts.csv sheet in file-and-row order and generate {settings} using each row's prompt. Skip prompts that are moderated or fail, and stop when you reach {target} successful generations per image. Refer to every item by its file and row. Never include: {do-nots}. After each image, report what was generated and what was blocked. If you stop before finishing, end with RESUME AT <file> row <n> and continue from there when I say continue.";
    public const string DefaultInstructionTemplate =
        "For each start_file in the zip, work down the prompts.csv sheet in start_file-and-row order and generate {settings} using each row's prompt. {images} Skip prompts that are moderated or fail, and stop when you reach {target} successful generations per prompt set. Refer to every item by its start_file and row. Never include: {do-nots}. After each prompt set, report what was generated and what was blocked. If you stop before finishing, end with RESUME AT <start_file> row <n> and continue from there when I say continue.";

    internal const string StorageFolder = "AgentBatches";
    private readonly DatabaseService _db;
    private bool _initialized;

    public AgentBatchService(DatabaseService db) => _db = db;
    public bool IsReadOnly => _db.IsReadOnly;
    public bool IsDeviceLocalStore => false;
    public bool CanEdit(AgentBatch batch) => !_db.IsReadOnly;
    public bool CanCopyToDevice(AgentBatch batch) => false;
    public string GetImagePath(AgentBatchImage image) => ResolvePath(image.RelativePath);
    public bool ImageFileExists(AgentBatchImage image) =>
        image.RelativePath.Length > 0 && File.Exists(GetImagePath(image));
    public string GetStripImagePath(AgentBatchImage image) => ResolvePath(image.StripRelativePath);
    public bool StripImageFileExists(AgentBatchImage image) =>
        !string.IsNullOrWhiteSpace(image.StripRelativePath) && File.Exists(GetStripImagePath(image));

    private void EnsureWritable()
    {
        if (!_db.IsReadOnly) return;
        ReadOnlyModeNotifier.ShowBlockedWriteMessage();
        throw new ReadOnlyDatabaseException("Agent batches are read-only on secondary devices.");
    }

    private async Task InitAsync()
    {
        if (_initialized) return;
        if (!_db.IsReadOnly)
        {
            await _db.EnsureTableAsync<AgentBatch>();
            await _db.EnsureTableAsync<AgentBatchImage>();
            await _db.EnsureTableAsync<AgentBatchPromptRow>();
            await _db.EnsureTableAsync<AgentBatchPreference>();
            await ResetLegacyInstructionTemplatesAsync();
        }
        _initialized = true;
    }

    public async Task<List<AgentBatch>> GetBatchesAsync(string username, string contextKey, bool archived = false)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        try
        {
            return await conn.Table<AgentBatch>()
                .Where(batch => batch.Username == username && batch.ContextKey == contextKey && batch.IsArchived == archived)
                .OrderByDescending(batch => batch.CreatedAt)
                .ToListAsync();
        }
        catch (SQLite.SQLiteException ex) when (
            _db.IsReadOnly && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
    }

    public async Task<AgentBatch> CreateBatchAsync(
        string username, string contextKey, string name, string settings, int target)
    {
        EnsureWritable();
        await InitAsync();
        var batch = new AgentBatch
        {
            Username = username,
            ContextKey = contextKey,
            StorageKey = Guid.NewGuid().ToString("N"),
            Name = name.Trim(),
            Settings = settings.Trim(),
            TargetPerImage = Math.Max(1, target),
            InstructionTemplate = await GetRememberedTemplateAsync(username, contextKey),
            CreatedAt = DateTime.UtcNow
        };
        var conn = await _db.GetConnectionAsync();
        await conn.InsertAsync(batch);
        return batch;
    }

    public async Task UpdateBatchAsync(AgentBatch batch)
    {
        EnsureWritable();
        await InitAsync();
        batch.Name = batch.Name.Trim();
        batch.Settings = batch.Settings.Trim();
        batch.InstructionTemplate = batch.InstructionTemplate.ReplaceLineEndings("\n").Trim();
        batch.TargetPerImage = Math.Max(1, batch.TargetPerImage);
        var conn = await _db.GetConnectionAsync();
        await conn.UpdateAsync(batch);
        await RememberTemplateAsync(batch.Username, batch.ContextKey, batch.InstructionTemplate);
    }

    public async Task ArchiveAsync(AgentBatch batch)
    {
        batch.IsArchived = true;
        await UpdateBatchAsync(batch);
    }

    public async Task<AgentBatch> DuplicateAsync(AgentBatch source)
    {
        EnsureWritable();
        var copy = await CreateBatchAsync(source.Username, source.ContextKey,
            source.Name + " copy", source.Settings, source.TargetPerImage);
        copy.InstructionTemplate = source.InstructionTemplate;
        await UpdateBatchAsync(copy);
        var images = await GetImagesAsync(source.Id);
        var conn = await _db.GetConnectionAsync();
        foreach (var image in images)
        {
            await conn.InsertAsync(new AgentBatchImage
            {
                BatchId = copy.Id,
                SafeName = image.SafeName,
                OriginalFileName = image.OriginalFileName,
                RelativePath = "",
                StripRelativePath = "",
                StripOriginalFileName = image.StripOriginalFileName,
                SortOrder = image.SortOrder,
                PromptsText = image.PromptsText
            });
        }
        await RebuildRowsAsync(copy.Id);
        return copy;
    }

    public Task<AgentBatch> CopyToDeviceAsync(AgentBatch source) =>
        throw new NotSupportedException("The primary database store does not create device-local batches.");

    public Task<List<AgentBatchImage>> GetImagesAsync(AgentBatch batch) => GetImagesAsync(batch.Id);

    public async Task<List<AgentBatchImage>> GetImagesAsync(int batchId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        try
        {
            return await conn.Table<AgentBatchImage>()
                .Where(image => image.BatchId == batchId)
                .OrderBy(image => image.SortOrder)
                .ThenBy(image => image.Id)
                .ToListAsync();
        }
        catch (SQLite.SQLiteException ex) when (
            _db.IsReadOnly && (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
    }

    public async Task AddFilesAsync(AgentBatch batch, IReadOnlyList<AgentBatchInputFile> files)
    {
        EnsureWritable();
        await EnsureStorageKeyAsync(batch);
        var images = await GetImagesAsync(batch.Id);
        var used = images.Select(image => image.SafeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var conn = await _db.GetConnectionAsync();
        int sortOrder = images.Count == 0 ? 0 : images.Max(image => image.SortOrder) + 1;
        foreach (var input in files)
        {
            var missing = images.FirstOrDefault(image =>
                image.RelativePath.Length == 0 &&
                string.Equals(image.OriginalFileName, input.FileName, StringComparison.OrdinalIgnoreCase));
            if (missing != null)
            {
                string restoredRelativePath = $"{StorageFolder}/{batch.StorageKey}/{missing.SafeName}";
                string restoredFullPath = ResolvePath(restoredRelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(restoredFullPath)!);
                await using Stream restoredSource = await input.OpenReadAsync();
                await using Stream restoredDestination = File.Create(restoredFullPath);
                await restoredSource.CopyToAsync(restoredDestination);
                missing.RelativePath = restoredRelativePath;
                await conn.UpdateAsync(missing);
                continue;
            }
            string safeName = UniqueSafeFileName(input.FileName, used);
            used.Add(safeName);
            string relativePath = $"{StorageFolder}/{batch.StorageKey}/{safeName}";
            string fullPath = ResolvePath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await using Stream source = await input.OpenReadAsync();
            await using Stream destination = File.Create(fullPath);
            await source.CopyToAsync(destination);
            await conn.InsertAsync(new AgentBatchImage
            {
                BatchId = batch.Id,
                SafeName = safeName,
                OriginalFileName = input.FileName,
                RelativePath = relativePath,
                SortOrder = sortOrder++
            });
        }
    }

    public async Task UpdateImageAsync(AgentBatchImage image)
    {
        EnsureWritable();
        string extension = Path.GetExtension(image.SafeName);
        if (extension.Length == 0) extension = Path.GetExtension(image.OriginalFileName);
        string requested = SafeFileName(image.SafeName, extension);
        var siblings = await GetImagesAsync(image.BatchId);
        var used = siblings.Where(candidate => candidate.Id != image.Id)
            .Select(candidate => candidate.SafeName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        image.SafeName = UniqueSafeFileName(requested, used);
        image.PromptsText = image.PromptsText.ReplaceLineEndings("\n").Trim();
        var conn = await _db.GetConnectionAsync();
        await conn.UpdateAsync(image);
        await RebuildRowsAsync(image.BatchId);
    }

    public Task UpdateImageAsync(AgentBatch batch, AgentBatchImage image) => UpdateImageAsync(image);

    public async Task SetStripImageAsync(AgentBatch batch, AgentBatchImage image, AgentBatchInputFile? input)
    {
        EnsureWritable();
        await EnsureStorageKeyAsync(batch);
        string oldPath = GetStripImagePath(image);
        string newRelativePath = "";
        if (input != null)
        {
            string extension = Path.GetExtension(input.FileName);
            if (string.IsNullOrWhiteSpace(extension)) extension = ".img";
            string name = $"strip-{image.Id}-{Guid.NewGuid():N}{extension}";
            newRelativePath = $"{StorageFolder}/{batch.StorageKey}/{name}";
            string destination = ResolvePath(newRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using Stream source = await input.OpenReadAsync();
            await using Stream output = File.Create(destination);
            await source.CopyToAsync(output);
        }
        image.StripRelativePath = newRelativePath;
        image.StripOriginalFileName = input?.FileName ?? "";
        try { await UpdateImageAsync(image); }
        catch
        {
            if (newRelativePath.Length > 0) File.Delete(ResolvePath(newRelativePath));
            throw;
        }
        if (oldPath.Length > 0 && File.Exists(oldPath)) File.Delete(oldPath);
    }

    public async Task MoveImageAsync(AgentBatchImage image, int direction)
    {
        EnsureWritable();
        var images = await GetImagesAsync(image.BatchId);
        int index = images.FindIndex(candidate => candidate.Id == image.Id);
        int otherIndex = index + direction;
        if (index < 0 || otherIndex < 0 || otherIndex >= images.Count) return;
        (images[index].SortOrder, images[otherIndex].SortOrder) =
            (images[otherIndex].SortOrder, images[index].SortOrder);
        var conn = await _db.GetConnectionAsync();
        await conn.UpdateAsync(images[index]);
        await conn.UpdateAsync(images[otherIndex]);
    }

    public Task MoveImageAsync(AgentBatch batch, AgentBatchImage image, int direction) =>
        MoveImageAsync(image, direction);

    public async Task RemoveImageAsync(AgentBatchImage image)
    {
        EnsureWritable();
        string path = ResolvePath(image.RelativePath);
        string root = Path.GetFullPath(Path.Combine(FileSystem.AppDataDirectory, StorageFolder));
        string fullPath = Path.GetFullPath(path);
        if (image.RelativePath.Length > 0 && fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
            File.Delete(fullPath);
        string stripPath = GetStripImagePath(image);
        if (!string.IsNullOrWhiteSpace(image.StripRelativePath) &&
            Path.GetFullPath(stripPath).StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(stripPath))
            File.Delete(stripPath);
        var conn = await _db.GetConnectionAsync();
        var rows = await conn.Table<AgentBatchPromptRow>()
            .Where(row => row.BatchImageId == image.Id)
            .ToListAsync();
        foreach (var row in rows) await conn.DeleteAsync(row);
        await conn.DeleteAsync(image);
    }

    public Task RemoveImageAsync(AgentBatch batch, AgentBatchImage image) => RemoveImageAsync(image);

    public async Task RebuildRowsAsync(int batchId)
    {
        EnsureWritable();
        var images = await GetImagesAsync(batchId);
        var conn = await _db.GetConnectionAsync();
        var existing = await conn.Table<AgentBatchPromptRow>()
            .Where(row => row.BatchId == batchId)
            .ToListAsync();
        foreach (var row in existing) await conn.DeleteAsync(row);
        foreach (var image in images)
        {
            var prompts = ParsePromptItems(image.PromptsText);
            for (int index = 0; index < prompts.Count; index++)
            {
                await conn.InsertAsync(new AgentBatchPromptRow
                {
                    BatchId = batchId,
                    BatchImageId = image.Id,
                    FileName = image.SafeName,
                    RowNumber = index + 1,
                    Title = prompts[index].Title,
                    Hook = prompts[index].Hook,
                    Prompt = prompts[index].Prompt
                });
            }
        }
    }

    public async Task<List<AgentBatchPromptRow>> GetRowsAsync(int batchId)
    {
        if (!_db.IsReadOnly)
            await RebuildRowsAsync(batchId);
        var images = await GetImagesAsync(batchId);
        var imageOrder = images.Select((image, index) => (image.Id, index))
            .ToDictionary(item => item.Id, item => item.index);
        var conn = await _db.GetConnectionAsync();
        List<AgentBatchPromptRow> rows;
        try
        {
            rows = await conn.Table<AgentBatchPromptRow>()
                .Where(row => row.BatchId == batchId)
                .ToListAsync();
        }
        catch (SQLite.SQLiteException ex) when (
            _db.IsReadOnly && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
        return rows.OrderBy(row => imageOrder.GetValueOrDefault(row.BatchImageId, int.MaxValue))
            .ThenBy(row => row.RowNumber)
            .ToList();
    }

    public Task<List<AgentBatchPromptRow>> GetRowsAsync(AgentBatch batch) => GetRowsAsync(batch.Id);

    public async Task<AgentBatchExport> ExportAsync(AgentBatch batch, IReadOnlyList<string> doNots)
    {
        EnsureWritable();
        await EnsureStorageKeyAsync(batch);
        await UpdateBatchAsync(batch);
        var images = await GetImagesAsync(batch.Id);
        var rows = await GetRowsAsync(batch.Id);
        return WriteExport(batch, images, rows, doNots);
    }

    private async Task<string> GetRememberedTemplateAsync(string username, string contextKey)
    {
        var conn = await _db.GetConnectionAsync();
        var preference = await conn.Table<AgentBatchPreference>()
            .Where(item => item.Username == username && item.ContextKey == contextKey)
            .FirstOrDefaultAsync();
        return string.IsNullOrWhiteSpace(preference?.InstructionTemplate)
            ? DefaultInstructionTemplate
            : preference.InstructionTemplate;
    }

    private async Task ResetLegacyInstructionTemplatesAsync()
    {
        var conn = await _db.GetConnectionAsync();
        var preferences = await conn.Table<AgentBatchPreference>().ToListAsync();
        foreach (var preference in preferences.Where(item =>
                     IsLegacyInstructionTemplate(item.InstructionTemplate)))
        {
            preference.InstructionTemplate = DefaultInstructionTemplate;
            await conn.UpdateAsync(preference);
        }

        var batches = await conn.Table<AgentBatch>().ToListAsync();
        foreach (var batch in batches.Where(item =>
                     IsLegacyInstructionTemplate(item.InstructionTemplate)))
        {
            batch.InstructionTemplate = DefaultInstructionTemplate;
            await conn.UpdateAsync(batch);
        }
    }

    private static bool IsLegacyInstructionTemplate(string template) =>
        string.Equals(template, PreviousDefaultInstructionTemplate, StringComparison.Ordinal) ||
        (template ?? "").Contains("return prompts.csv", StringComparison.OrdinalIgnoreCase) ||
        (template ?? "").Contains("status column filled", StringComparison.OrdinalIgnoreCase);

    private async Task RememberTemplateAsync(string username, string contextKey, string template)
    {
        var conn = await _db.GetConnectionAsync();
        var preference = await conn.Table<AgentBatchPreference>()
            .Where(item => item.Username == username && item.ContextKey == contextKey)
            .FirstOrDefaultAsync();
        if (preference == null)
            await conn.InsertAsync(new AgentBatchPreference { Username = username, ContextKey = contextKey, InstructionTemplate = template });
        else
        {
            preference.InstructionTemplate = template;
            await conn.UpdateAsync(preference);
        }
    }

    private async Task EnsureStorageKeyAsync(AgentBatch batch)
    {
        if (!string.IsNullOrWhiteSpace(batch.StorageKey)) return;
        batch.StorageKey = Guid.NewGuid().ToString("N");
        var conn = await _db.GetConnectionAsync();
        await conn.UpdateAsync(batch);
    }

    public static List<PromptListItem> ParsePromptItems(string text) =>
        PromptListTextParser.ParseStored((text ?? "").ReplaceLineEndings("\n")).ToList();

    public static string ResolvePath(string relativePath) =>
        string.IsNullOrWhiteSpace(relativePath) ? "" :
        Path.IsPathRooted(relativePath) ? relativePath :
        Path.Combine(FileSystem.AppDataDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));

    internal static AgentBatchExport WriteExport(
        AgentBatch batch,
        IReadOnlyList<AgentBatchImage> images,
        IReadOnlyList<AgentBatchPromptRow> rows,
        IReadOnlyList<string> doNots)
    {
        string folder = Path.Combine(FileSystem.AppDataDirectory, StorageFolder, batch.StorageKey);
        Directory.CreateDirectory(folder);
        string zipName = SafeFileName(batch.Name, ".zip");
        string zipPath = Path.Combine(folder, zipName);
        if (File.Exists(zipPath)) File.Delete(zipPath);
        string message = FillInstruction(batch, images, doNots);
        var exportNames = images.ToDictionary(image => image.Id, image =>
        {
            string stem = Path.GetFileNameWithoutExtension(image.SafeName) + "-" + image.Id;
            string start = stem + "_start" + Path.GetExtension(image.SafeName);
            string strip = string.IsNullOrWhiteSpace(image.StripRelativePath) ? "" :
                stem + "_strip" + Path.GetExtension(image.StripRelativePath);
            return (start, strip);
        });
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var image in images)
            {
                string sourcePath = ResolvePath(image.RelativePath);
                if (image.RelativePath.Length > 0 && File.Exists(sourcePath))
                    archive.CreateEntryFromFile(sourcePath, exportNames[image.Id].start, CompressionLevel.Optimal);
                string stripPath = ResolvePath(image.StripRelativePath);
                if (!string.IsNullOrWhiteSpace(image.StripRelativePath) && File.Exists(stripPath))
                    archive.CreateEntryFromFile(stripPath, exportNames[image.Id].strip, CompressionLevel.Optimal);
            }
            WriteTextEntry(archive, "prompts.csv", BuildCsv(rows, exportNames));
            WriteTextEntry(archive, "message.txt", message);
        }
        return new(zipPath, message, images.Count, rows.Count, batch.TargetPerImage);
    }

    private static string FillInstruction(AgentBatch batch, IReadOnlyList<AgentBatchImage> images,
        IReadOnlyList<string> doNots)
    {
        var normalizedDoNots = doNots.Select(item => item.ReplaceLineEndings(" ").Trim())
            .Where(item => item.Length > 0)
            .ToList();
        string exclusions = normalizedDoNots.Count == 0
            ? "nothing additional"
            : string.Join("; ", normalizedDoNots);
        return batch.InstructionTemplate
            .Replace("{images}", images.Any(image => !string.IsNullOrWhiteSpace(image.StripRelativePath))
                ? "For paired rows, start_file is the exact first frame and primary visual authority. Read strip_file left to right as the sequence of events. Ignore numbers, borders, labels, and text in the strip; they are not part of the scene. Rows with an empty strip_file use only the start frame."
                : "Use start_file as the image reference for each prompt row.", StringComparison.OrdinalIgnoreCase)
            .Replace("{settings}", batch.Settings, StringComparison.OrdinalIgnoreCase)
            .Replace("{target}", batch.TargetPerImage.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{do-nots}", exclusions, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildCsv(IEnumerable<AgentBatchPromptRow> rows,
        IReadOnlyDictionary<int, (string start, string strip)> exportNames)
    {
        var text = new StringBuilder("start_file,strip_file,row,title,prompt\r\n");
        foreach (var row in rows)
        {
            var names = exportNames.GetValueOrDefault(row.BatchImageId);
            text.Append(Csv(names.start ?? "")).Append(',').Append(Csv(names.strip ?? ""))
                .Append(',').Append(row.RowNumber).Append(',')
                .Append(Csv(row.Title)).Append(',').Append(Csv(row.Prompt)).Append("\r\n");
        }
        return text.ToString();
    }

    private static string Csv(string value) => $"\"{(value ?? "").Replace("\"", "\"\"")}\"";

    private static void WriteTextEntry(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    internal static string UniqueSafeFileName(string original, HashSet<string> used)
    {
        string extension = Path.GetExtension(original).ToLowerInvariant();
        string candidate = SafeFileName(Path.GetFileNameWithoutExtension(original), extension);
        string stem = Path.GetFileNameWithoutExtension(candidate);
        int suffix = 2;
        while (used.Contains(candidate)) candidate = $"{stem}-{suffix++}{extension}";
        return candidate;
    }

    internal static string SafeFileName(string value, string extension)
    {
        string ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : Path.GetExtension(value).ToLowerInvariant();
        string stemSource = Path.GetFileNameWithoutExtension(value);
        var stem = new string(stemSource.ToLowerInvariant().Select(character =>
            char.IsLetterOrDigit(character) ? character : '-').ToArray());
        while (stem.Contains("--", StringComparison.Ordinal)) stem = stem.Replace("--", "-", StringComparison.Ordinal);
        stem = stem.Trim('-');
        if (stem.Length == 0) stem = "image";
        if (stem.Length > 40) stem = stem[..40].TrimEnd('-');
        return stem + ext;
    }
}
