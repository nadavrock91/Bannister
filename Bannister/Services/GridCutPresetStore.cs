using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bannister.Services;

public sealed class GridCutPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Grid";
    public int W { get; set; }
    public int H { get; set; }
    public int Rows { get; set; }
    public int Columns { get; set; }
    public int Margin { get; set; }
    public int Gutter { get; set; }
    public bool RowsAreStrips { get; set; }
    public string AspectRatio { get; set; } = "9:16";
    public string MigrationKey { get; set; } = "";
}

public sealed class GridCutPresetStore(CropPresetService legacy)
{
    private const string DefaultColumnsKey = "grid_cut_default_columns";
    private const string DefaultRowsKey = "grid_cut_default_rows";

    public (int Columns, int Rows) GetDefaultGridSize() =>
        (Math.Clamp(Preferences.Default.Get(DefaultColumnsKey, 4), 1, 30),
         Math.Clamp(Preferences.Default.Get(DefaultRowsKey, 4), 1, 30));

    public void SetDefaultGridSize(int columns, int rows)
    {
        Preferences.Default.Set(DefaultColumnsKey, Math.Clamp(columns, 1, 30));
        Preferences.Default.Set(DefaultRowsKey, Math.Clamp(rows, 1, 30));
    }

    public sealed class Catalog
    {
        public List<GridCutPreset> Presets { get; set; } = [];
        public List<string> DeletedMigrationKeys { get; set; } = [];
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string PathFor(string username)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(username.ToLowerInvariant())));
        return Path.Combine(FileSystem.AppDataDirectory, "GridCutPresets", id + ".json");
    }

    private static async Task<Catalog> ReadAsync(string path)
    {
        if (!File.Exists(path) && File.Exists(path + ".tmp")) File.Move(path + ".tmp", path);
        if (!File.Exists(path)) return new Catalog();
        return JsonSerializer.Deserialize<Catalog>(await File.ReadAllTextAsync(path), Json) ?? new Catalog();
    }

    private static async Task WriteAsync(string path, Catalog catalog)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(catalog, Json), Encoding.UTF8);
        File.Move(temp, path, true);
    }

    public async Task<List<GridCutPreset>> GetPresetsAsync(string username,
        IReadOnlyList<GridCutPreset>? imports = null)
    {
        await _gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            bool changed = false;
            var legacyPresets = await legacy.GetPresetsAsync(username);
            var incoming = legacyPresets.Select(item => new GridCutPreset
            {
                Name = item.Name, W = item.W, H = item.H,
                MigrationKey = $"cropdb:{item.Id}"
            }).Concat(imports ?? []);
            foreach (var item in incoming)
            {
                if (catalog.DeletedMigrationKeys.Contains(item.MigrationKey) ||
                    catalog.Presets.Any(existing => existing.MigrationKey == item.MigrationKey)) continue;
                catalog.Presets.Add(item);
                changed = true;
            }
            if (changed) await WriteAsync(path, catalog);
            return catalog.Presets.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        finally { _gate.Release(); }
    }

    public async Task UpsertPresetAsync(string username, GridCutPreset preset)
    {
        await _gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            var existing = catalog.Presets.FirstOrDefault(item =>
                item.Name.Equals(preset.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (existing == null) catalog.Presets.Add(preset);
            else
            {
                existing.W = preset.W; existing.H = preset.H;
                existing.Rows = preset.Rows; existing.Columns = preset.Columns;
                existing.Margin = preset.Margin; existing.Gutter = preset.Gutter;
                existing.RowsAreStrips = preset.RowsAreStrips;
                existing.AspectRatio = preset.AspectRatio;
            }
            await WriteAsync(path, catalog);
        }
        finally { _gate.Release(); }
    }

    public async Task DeletePresetAsync(string username, string id)
    {
        await _gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            var item = catalog.Presets.FirstOrDefault(preset => preset.Id == id);
            if (item == null) return;
            catalog.Presets.Remove(item);
            if (item.MigrationKey.Length > 0 && !catalog.DeletedMigrationKeys.Contains(item.MigrationKey))
                catalog.DeletedMigrationKeys.Add(item.MigrationKey);
            await WriteAsync(path, catalog);
        }
        finally { _gate.Release(); }
    }
}
