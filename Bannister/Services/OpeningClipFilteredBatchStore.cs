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

    private static async Task<List<OpeningClipFilteredBatch>> ReadAsync(string path) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<List<OpeningClipFilteredBatch>>(
                await File.ReadAllTextAsync(path), Json) ?? []
            : [];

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
            batches.RemoveAll(batch => batch.Id == id);
            await WriteAsync(path, batches);
        }
        finally { Gate.Release(); }
    }

    public async Task ClearAsync(string username)
    {
        await Gate.WaitAsync();
        try { await WriteAsync(PathFor(username), []); }
        finally { Gate.Release(); }
    }
}
