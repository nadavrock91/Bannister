using System.Text.Json;
using Bannister.Models;

namespace Bannister.Services;

public class OpeningClipPromptGenerationService
{
    private readonly DatabaseService _db;
    private bool _initialized;

    public OpeningClipPromptGenerationService(DatabaseService db) => _db = db;

    private async Task InitAsync()
    {
        if (_initialized) return;
        if (!_db.IsReadOnly)
            await _db.EnsureTableAsync<OpeningClipPromptGeneration>();
        _initialized = true;
    }

    public async Task<int?> SaveAsync(
        string username,
        int? imageSessionItemId,
        IReadOnlyList<string> titles,
        IReadOnlyList<string> hooks,
        IReadOnlyList<string> prompts)
    {
        if (_db.IsReadOnly)
        {
            ReadOnlyModeNotifier.ShowBlockedWriteMessage();
            return null;
        }
        await InitAsync();
        var generation = new OpeningClipPromptGeneration
        {
            Username = username,
            ImageSessionItemId = imageSessionItemId,
            Name = imageSessionItemId.HasValue
                ? $"Generated {DateTime.Now:g} · image {imageSessionItemId.Value}"
                : $"Generated {DateTime.Now:g}",
            TitlesJson = JsonSerializer.Serialize(titles),
            HooksJson = JsonSerializer.Serialize(hooks),
            PromptsJson = JsonSerializer.Serialize(prompts),
            CreatedAt = DateTime.UtcNow
        };
        var conn = await _db.GetConnectionAsync();
        await conn.InsertAsync(generation);
        return generation.Id;
    }

    public async Task<List<OpeningClipPromptGeneration>> GetAllAsync(string username)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        try
        {
            return await conn.Table<OpeningClipPromptGeneration>()
                .Where(item => item.Username == username)
                .OrderByDescending(item => item.CreatedAt)
                .ToListAsync();
        }
        catch (SQLite.SQLiteException ex) when (
            _db.IsReadOnly && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
    }

    public static List<string> ReadPrompts(OpeningClipPromptGeneration generation)
    {
        try { return JsonSerializer.Deserialize<List<string>>(generation.PromptsJson) ?? []; }
        catch { return []; }
    }

    public static List<PromptListItem> ReadPromptItems(OpeningClipPromptGeneration generation)
    {
        static List<string> Read(string json)
        {
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
            catch { return []; }
        }

        var prompts = Read(generation.PromptsJson);
        var titles = Read(generation.TitlesJson);
        var hooks = Read(generation.HooksJson);
        return prompts.Select((prompt, index) => new PromptListItem(
            prompt,
            index < titles.Count ? titles[index] : "",
            index < hooks.Count ? hooks[index] : ""))
            .Select(PromptListTextParser.WithoutDoNotMetadata)
            .Where(item => item.Prompt.Length > 0).ToList();
    }
}
