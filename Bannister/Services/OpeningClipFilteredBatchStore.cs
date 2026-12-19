using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bannister.Models;

namespace Bannister.Services;

public sealed class OpeningClipFilteredBatch
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<PromptListItem> Items { get; set; } = [];
    public string? ImageFileName { get; set; }
    public string? OriginalImageFileName { get; set; }
    public string? StripImageFileName { get; set; }
    public string? OriginalStripImageFileName { get; set; }
}

// Device-local files work on primary and read-only secondary devices alike.
public sealed class OpeningClipFilteredBatchStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { WriteIndented = true };

    private static string PathFor(string username)
    {
        string key = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(username.ToLowerInvariant())));
        return Path.Combine(FileSystem.AppDataDirectory, "OpeningClipFilteredBatches", key + ".json");
    }

    private static string ImageFolderFor(string username) =>
        Path.Combine(Path.GetDirectoryName(PathFor(username))!,
            Path.GetFileNameWithoutExtension(PathFor(username)) + "_images");

    public string? GetImagePath(string username, OpeningClipFilteredBatch batch)
    {
        if (string.IsNullOrWhiteSpace(batch.ImageFileName) ||
            Path.GetFileName(batch.ImageFileName) != batch.ImageFileName) return null;
        string path = Path.Combine(ImageFolderFor(username), batch.ImageFileName);
        return File.Exists(path) ? path : null;
    }

    public string? GetStripImagePath(string username, OpeningClipFilteredBatch batch)
    {
        if (string.IsNullOrWhiteSpace(batch.StripImageFileName) ||
            Path.GetFileName(batch.StripImageFileName) != batch.StripImageFileName) return null;
        string path = Path.Combine(ImageFolderFor(username), batch.StripImageFileName);
        return File.Exists(path) ? path : null;
    }

    public async Task SetImageAsync(string username, string id, AgentBatchInputFile input)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var batches = await ReadAsync(path);
            var batch = batches.FirstOrDefault(item => item.Id == id) ??
                throw new InvalidOperationException("The filtered batch was not found.");
            string folder = ImageFolderFor(username);
            Directory.CreateDirectory(folder);
            string extension = Path.GetExtension(input.FileName);
            if (extension.Length == 0 || extension.Length > 10) extension = ".img";
            string fileName = $"{batch.Id}_{Guid.NewGuid():N}{extension}";
            string destination = Path.Combine(folder, fileName);
            await using (var source = await input.OpenReadAsync())
            await using (var output = File.Create(destination))
                await source.CopyToAsync(output);
            string? previous = GetImagePath(username, batch);
            batch.ImageFileName = fileName;
            batch.OriginalImageFileName = input.FileName;
            try { await WriteAsync(path, batches); }
            catch { File.Delete(destination); throw; }
            if (previous != null) File.Delete(previous);
        }
        finally { Gate.Release(); }
    }

    public async Task RemoveImageAsync(string username, string id)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var batches = await ReadAsync(path);
            var batch = batches.FirstOrDefault(item => item.Id == id);
            if (batch == null) return;
            string? previous = GetImagePath(username, batch);
            batch.ImageFileName = null;
            batch.OriginalImageFileName = null;
            await WriteAsync(path, batches);
            if (previous != null) File.Delete(previous);
        }
        finally { Gate.Release(); }
    }

    public async Task SetStripImageAsync(string username, string id, AgentBatchInputFile input)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var batches = await ReadAsync(path);
            var batch = batches.FirstOrDefault(item => item.Id == id) ??
                throw new InvalidOperationException("The filtered batch was not found.");
            string folder = ImageFolderFor(username);
            Directory.CreateDirectory(folder);
            string extension = Path.GetExtension(input.FileName);
            if (extension.Length == 0 || extension.Length > 10) extension = ".img";
            string fileName = $"{batch.Id}_strip_{Guid.NewGuid():N}{extension}";
            string destination = Path.Combine(folder, fileName);
            await using (var source = await input.OpenReadAsync())
            await using (var output = File.Create(destination))
                await source.CopyToAsync(output);
            string? previous = GetStripImagePath(username, batch);
            batch.StripImageFileName = fileName;
            batch.OriginalStripImageFileName = input.FileName;
            try { await WriteAsync(path, batches); }
            catch { File.Delete(destination); throw; }
            if (previous != null) File.Delete(previous);
        }
        finally { Gate.Release(); }
    }

    public async Task RemoveStripImageAsync(string username, string id)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var batches = await ReadAsync(path);
            var batch = batches.FirstOrDefault(item => item.Id == id);
            if (batch == null) return;
            string? previous = GetStripImagePath(username, batch);
            batch.StripImageFileName = null;
            batch.OriginalStripImageFileName = null;
            await WriteAsync(path, batches);
            if (previous != null) File.Delete(previous);
        }
        finally { Gate.Release(); }
    }

    private static async Task<List<OpeningClipFilteredBatch>> ReadAsync(string path)
    {
        if (!File.Exists(path)) return [];
        var batches = JsonSerializer.Deserialize<List<OpeningClipFilteredBatch>>(
            await File.ReadAllTextAsync(path), Json) ?? [];
        foreach (var batch in batches)
            batch.Items = batch.Items.Select(PromptListTextParser.WithoutDoNotMetadata)
                .Where(item => item.Prompt.Length > 0).ToList();
        return batches;
    }

    private static async Task WriteAsync(string path, List<OpeningClipFilteredBatch> batches)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(batches, Json), Encoding.UTF8);
        File.Move(temp, path, true);
    }

    public async Task<List<OpeningClipFilteredBatch>> GetAsync(string username)
    {
        await Gate.WaitAsync();
        try { return await ReadAsync(PathFor(username)); }
        finally { Gate.Release(); }
    }

    public async Task AddAsync(string username, IReadOnlyList<PromptListItem> items)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var batches = await ReadAsync(path);
            batches.Add(new OpeningClipFilteredBatch { Items = items.ToList() });
            await WriteAsync(path, batches);
        }
        finally { Gate.Release(); }
    }

    public async Task DeleteAsync(string username, string id)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var batches = await ReadAsync(path);
            var removed = batches.Where(batch => batch.Id == id)
                .SelectMany(batch => new[] { GetImagePath(username, batch), GetStripImagePath(username, batch) })
                .Where(value => value != null).ToList();
            batches.RemoveAll(batch => batch.Id == id);
            await WriteAsync(path, batches);
            foreach (string? image in removed) File.Delete(image!);
        }
        finally { Gate.Release(); }
    }

    public async Task ClearAsync(string username)
    {
        await Gate.WaitAsync();
        try
        {
            var batches = await ReadAsync(PathFor(username));
            var images = batches.SelectMany(batch => new[] { GetImagePath(username, batch), GetStripImagePath(username, batch) })
                .Where(value => value != null).ToList();
            await WriteAsync(PathFor(username), []);
            foreach (string? image in images) File.Delete(image!);
        }
        finally { Gate.Release(); }
    }
}
