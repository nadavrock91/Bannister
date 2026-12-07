using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bannister.Models;

namespace Bannister.Services;

public sealed record AgentBatchInputFile(string FileName, Func<Task<Stream>> OpenReadAsync);
public sealed record AgentBatchExport(string ZipPath, string Message, int ImageCount, int PromptCount, int TargetPerImage);
public sealed record AgentPromptStatistics(string Title, string Prompt, string PromptHash, int Tried, int Done, int Moderated, int Failed, bool IsModerationProne)
{
    public double ModerationRate => Tried == 0 ? 0 : Moderated * 100d / Tried;
}

public class AgentBatchService
{
    public const string DefaultInstructionTemplate =
        "For each image in the zip, in prompts.csv file-and-row order: generate {settings} using that row's prompt, skipping any that are moderated or fail, until {target} per image. Refer to every item by its file and row. Never include: {do-nots}. After each image, list what was generated and what was blocked. If you stop before finishing, end with RESUME AT <file> row <n> and continue from there when I say continue. At the end, return prompts.csv with the status column filled in (done / moderated / failed).";

    private const string StorageFolder = "AgentBatches";
    private readonly DatabaseService _db;
    private bool _initialized;

    public AgentBatchService(DatabaseService db) => _db = db;

    private async Task InitAsync()
    {
        if (_initialized) return;
        if (!_db.IsReadOnly)
        {
            await _db.EnsureTableAsync<AgentBatch>();
            await _db.EnsureTableAsync<AgentBatchImage>();
            await _db.EnsureTableAsync<AgentBatchPromptRow>();
            await _db.EnsureTableAsync<AgentPromptProfile>();
            await _db.EnsureTableAsync<AgentBatchPreference>();
        }
        _initialized = true;
    }

    public async Task<List<AgentBatch>> GetBatchesAsync(string username, string contextKey, bool archived = false)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<AgentBatch>()
            .Where(batch => batch.Username == username && batch.ContextKey == contextKey && batch.IsArchived == archived)
            .OrderByDescending(batch => batch.CreatedAt)
            .ToListAsync();
    }

    public async Task<AgentBatch> CreateBatchAsync(
        string username, string contextKey, string name, string settings, int target)
    {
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
                SortOrder = image.SortOrder,
                PromptsText = image.PromptsText
            });
        }
        await RebuildRowsAsync(copy.Id);
        return copy;
    }

    public async Task<List<AgentBatchImage>> GetImagesAsync(int batchId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<AgentBatchImage>()
            .Where(image => image.BatchId == batchId)
            .OrderBy(image => image.SortOrder)
            .ThenBy(image => image.Id)
            .ToListAsync();
    }

    public async Task AddFilesAsync(AgentBatch batch, IReadOnlyList<AgentBatchInputFile> files)
    {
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

    public async Task MoveImageAsync(AgentBatchImage image, int direction)
    {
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

    public async Task RemoveImageAsync(AgentBatchImage image)
    {
        string path = ResolvePath(image.RelativePath);
        string root = Path.GetFullPath(Path.Combine(FileSystem.AppDataDirectory, StorageFolder));
        string fullPath = Path.GetFullPath(path);
        if (image.RelativePath.Length > 0 && fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
            File.Delete(fullPath);
        var conn = await _db.GetConnectionAsync();
        var rows = await conn.Table<AgentBatchPromptRow>()
            .Where(row => row.BatchImageId == image.Id)
            .ToListAsync();
        foreach (var row in rows) await conn.DeleteAsync(row);
        await conn.DeleteAsync(image);
    }

    public async Task RebuildRowsAsync(int batchId)
    {
        var images = await GetImagesAsync(batchId);
        var conn = await _db.GetConnectionAsync();
        var existing = await conn.Table<AgentBatchPromptRow>()
            .Where(row => row.BatchId == batchId)
            .ToListAsync();
        var statusByKey = existing.ToDictionary(
            row => $"{row.BatchImageId}:{row.RowNumber}:{row.PromptHash}",
            row => row.Status,
            StringComparer.Ordinal);
        foreach (var row in existing) await conn.DeleteAsync(row);
        foreach (var image in images)
        {
            var prompts = ParsePromptItems(image.PromptsText);
            for (int index = 0; index < prompts.Count; index++)
            {
                string hash = PromptHash(prompts[index].Prompt);
                string key = $"{image.Id}:{index + 1}:{hash}";
                await conn.InsertAsync(new AgentBatchPromptRow
                {
                    BatchId = batchId,
                    BatchImageId = image.Id,
                    FileName = image.SafeName,
                    RowNumber = index + 1,
                    Title = prompts[index].Title,
                    Hook = prompts[index].Hook,
                    Prompt = prompts[index].Prompt,
                    PromptHash = hash,
                    Status = statusByKey.GetValueOrDefault(key, "")
                });
            }
        }
    }

    public async Task<List<AgentBatchPromptRow>> GetRowsAsync(int batchId)
    {
        await RebuildRowsAsync(batchId);
        var images = await GetImagesAsync(batchId);
        var imageOrder = images.Select((image, index) => (image.Id, index))
            .ToDictionary(item => item.Id, item => item.index);
        var conn = await _db.GetConnectionAsync();
        var rows = await conn.Table<AgentBatchPromptRow>()
            .Where(row => row.BatchId == batchId)
            .ToListAsync();
        return rows.OrderBy(row => imageOrder.GetValueOrDefault(row.BatchImageId, int.MaxValue))
            .ThenBy(row => row.RowNumber)
            .ToList();
    }

    public async Task ApplyStatusesAsync(int batchId, IReadOnlyList<(string File, int Row, string Prompt, string Status)> results)
    {
        var rows = await GetRowsAsync(batchId);
        var conn = await _db.GetConnectionAsync();
        foreach (var result in results)
        {
            var row = rows.FirstOrDefault(candidate =>
                string.Equals(candidate.FileName, result.File, StringComparison.OrdinalIgnoreCase) &&
                candidate.RowNumber == result.Row);
            if (row == null) continue;
            row.Prompt = result.Prompt.Trim();
            row.PromptHash = PromptHash(row.Prompt);
            row.Status = NormalizeStatus(result.Status);
            await conn.UpdateAsync(row);
        }
    }

    public async Task<AgentBatchExport> ExportAsync(AgentBatch batch, IReadOnlyList<string> doNots)
    {
        await EnsureStorageKeyAsync(batch);
        await UpdateBatchAsync(batch);
        var images = await GetImagesAsync(batch.Id);
        var rows = await GetRowsAsync(batch.Id);
        string folder = Path.Combine(FileSystem.AppDataDirectory, StorageFolder, batch.StorageKey);
        Directory.CreateDirectory(folder);
        string zipName = SafeFileName(batch.Name, ".zip");
        string zipPath = Path.Combine(folder, zipName);
        if (File.Exists(zipPath)) File.Delete(zipPath);
        string message = FillInstruction(batch, doNots);
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var image in images)
            {
                string sourcePath = ResolvePath(image.RelativePath);
                if (image.RelativePath.Length > 0 && File.Exists(sourcePath))
                    archive.CreateEntryFromFile(sourcePath, image.SafeName, CompressionLevel.Optimal);
            }
            WriteTextEntry(archive, "prompts.csv", BuildCsv(rows));
            WriteTextEntry(archive, "message.txt", message);
        }
        return new(zipPath, message, images.Count, rows.Count, batch.TargetPerImage);
    }

    public async Task<List<AgentPromptStatistics>> GetStatisticsAsync(string username, string contextKey)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var batches = await conn.Table<AgentBatch>()
            .Where(batch => batch.Username == username && batch.ContextKey == contextKey)
            .ToListAsync();
        var batchIds = batches.Select(batch => batch.Id).ToHashSet();
        var rows = (await conn.Table<AgentBatchPromptRow>().ToListAsync())
            .Where(row => batchIds.Contains(row.BatchId))
            .ToList();
        var profiles = await conn.Table<AgentPromptProfile>()
            .Where(profile => profile.Username == username && profile.ContextKey == contextKey)
            .ToListAsync();
        var flagged = profiles.Where(profile => profile.IsModerationProne)
            .Select(profile => profile.PromptHash).ToHashSet(StringComparer.Ordinal);
        return rows.GroupBy(row => row.PromptHash, StringComparer.Ordinal)
            .Select(group => new AgentPromptStatistics(
                group.Select(row => row.Title).FirstOrDefault(title => !string.IsNullOrWhiteSpace(title)) ?? "",
                group.First().Prompt,
                group.Key,
                group.Count(row => row.Status.Length > 0),
                group.Count(row => row.Status == "done"),
                group.Count(row => row.Status == "moderated"),
                group.Count(row => row.Status == "failed"),
                flagged.Contains(group.Key)))
            .OrderByDescending(stat => stat.ModerationRate)
            .ThenByDescending(stat => stat.Tried)
            .ToList();
    }

    public async Task SetModerationProneAsync(string username, string contextKey, string prompt, bool flagged)
    {
        await InitAsync();
        string hash = PromptHash(prompt);
        var conn = await _db.GetConnectionAsync();
        var profile = await conn.Table<AgentPromptProfile>()
            .Where(item => item.Username == username && item.ContextKey == contextKey && item.PromptHash == hash)
            .FirstOrDefaultAsync();
        if (profile == null)
        {
            profile = new AgentPromptProfile
            {
                Username = username,
                ContextKey = contextKey,
                PromptHash = hash,
                Prompt = prompt,
                IsModerationProne = flagged,
                UpdatedAt = DateTime.UtcNow
            };
            await conn.InsertAsync(profile);
        }
        else
        {
            profile.IsModerationProne = flagged;
            profile.UpdatedAt = DateTime.UtcNow;
            await conn.UpdateAsync(profile);
        }
    }

    public async Task<HashSet<string>> GetFlaggedHashesAsync(string username, string contextKey)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var profiles = await conn.Table<AgentPromptProfile>()
            .Where(item => item.Username == username && item.ContextKey == contextKey && item.IsModerationProne)
            .ToListAsync();
        return profiles.Select(item => item.PromptHash).ToHashSet(StringComparer.Ordinal);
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

    public static List<string> ParsePromptLines(string text) =>
        ParsePromptItems(text).Select(item => item.Prompt).ToList();

    public static string PromptHash(string prompt) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes((prompt ?? "").ReplaceLineEndings("\n").Trim())));

    public static string ResolvePath(string relativePath) =>
        string.IsNullOrWhiteSpace(relativePath) ? "" :
        Path.IsPathRooted(relativePath) ? relativePath :
        Path.Combine(FileSystem.AppDataDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public static string NormalizeStatus(string status)
    {
        string normalized = (status ?? "").ReplaceLineEndings(" ").Trim().ToLowerInvariant();
        return normalized is "done" or "moderated" or "failed" ? normalized : "";
    }

    private static string FillInstruction(AgentBatch batch, IReadOnlyList<string> doNots)
    {
        var normalizedDoNots = doNots.Select(item => item.ReplaceLineEndings(" ").Trim())
            .Where(item => item.Length > 0)
            .ToList();
        string exclusions = normalizedDoNots.Count == 0
            ? "nothing additional"
            : string.Join("; ", normalizedDoNots);
        return batch.InstructionTemplate
            .Replace("{settings}", batch.Settings, StringComparison.OrdinalIgnoreCase)
            .Replace("{target}", batch.TargetPerImage.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{do-nots}", exclusions, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildCsv(IEnumerable<AgentBatchPromptRow> rows)
    {
        var text = new StringBuilder("file,row,title,prompt,status\r\n");
        foreach (var row in rows)
            text.Append(Csv(row.FileName)).Append(',').Append(row.RowNumber).Append(',')
                .Append(Csv(row.Title)).Append(',').Append(Csv(row.Prompt)).Append(',')
                .Append(Csv("")).Append("\r\n");
        return text.ToString();
    }

    private static string Csv(string value) => $"\"{(value ?? "").Replace("\"", "\"\"")}\"";

    private static void WriteTextEntry(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static string UniqueSafeFileName(string original, HashSet<string> used)
    {
        string extension = Path.GetExtension(original).ToLowerInvariant();
        string candidate = SafeFileName(Path.GetFileNameWithoutExtension(original), extension);
        string stem = Path.GetFileNameWithoutExtension(candidate);
        int suffix = 2;
        while (used.Contains(candidate)) candidate = $"{stem}-{suffix++}{extension}";
        return candidate;
    }

    private static string SafeFileName(string value, string extension)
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
