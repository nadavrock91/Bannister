using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bannister.Models;
using SkiaSharp;

namespace Bannister.Services;

public sealed class CapMonsterService
{
    private static readonly Lazy<byte[]> BlackImage = new(() =>
    {
        using var bitmap = new SKBitmap(512, 512);
        bitmap.Erase(SKColors.Black);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    });
    public static ImageSource BlackFallback() =>
        ImageSource.FromStream(() => new MemoryStream(BlackImage.Value, writable: false));
    private static readonly ConcurrentDictionary<string, Task<byte[]?>> ImageCache = new();
    public const string DefaultSetId = "default";
    private static readonly string Root = Path.Combine(FileSystem.AppDataDirectory, "CapMonsters");
    private static readonly string SettingsPath = Path.Combine(Root, "selection.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"];

    public sealed class MonsterSet
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public Dictionary<int, string> Levels { get; set; } = [];
    }

    public sealed class Selection
    {
        public string GlobalSetId { get; set; } = DefaultSetId;
        public Dictionary<string, string> GameOverrides { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed record MonsterProgress(int Level, int IntoLevel, int Needed,
        long LostExp, bool LeveledUp);

    public static MonsterProgress Progress(CapLossTotals after, int awardedBlocked = 0,
        int awardedAdded = 0)
    {
        int level = Math.Max(0, after.UncappedLevel - after.CurrentLevel);
        int lostExp = (int)Math.Min(int.MaxValue, after.TotalLost);
        int nextUncappedLevel = after.CurrentLevel + level + 1;
        int nextThreshold = nextUncappedLevel <= ExpEngine.MaxLevel
            ? ExpEngine.TotalExpAtLevelStart(nextUncappedLevel)
            : ExpEngine.TotalExpAtLevelStart(ExpEngine.MaxLevel) +
              ExpEngine.ExpSpanForLevel(ExpEngine.MaxLevel);
        int needed = Math.Max(1, nextThreshold - after.EffectiveExp);
        int into = Math.Clamp(lostExp, 0, needed);
        int beforeEffective = Math.Max(0, after.EffectiveExp - Math.Max(0, awardedAdded));
        long beforeLost = Math.Max(0, after.TotalLost - Math.Max(0, awardedBlocked));
        int beforeWouldHave = (int)Math.Min(int.MaxValue, (long)beforeEffective + beforeLost);
        int previousLevel = Math.Max(0, ExpEngine.GetLevelFromTotalExp(beforeWouldHave) -
            ExpEngine.GetLevelFromTotalExp(beforeEffective));
        return new(level, into, needed, after.TotalLost, level > previousLevel);
    }

    public string GetOverride(string gameId) =>
        ReadSelection().GameOverrides.GetValueOrDefault(gameId, "");

    public string GetSelectedSetId(string? gameId = null)
    {
        var choice = ReadSelection();
        string id = !string.IsNullOrWhiteSpace(gameId) &&
            choice.GameOverrides.TryGetValue(gameId, out var gameSet)
            ? gameSet : choice.GlobalSetId;
        return id == DefaultSetId || File.Exists(ManifestPath(id)) ? id : DefaultSetId;
    }

    public void SetSelectedSetId(string? gameId, string? setId)
    {
        var selection = ReadSelection();
        if (string.IsNullOrWhiteSpace(gameId)) selection.GlobalSetId = setId ?? DefaultSetId;
        else if (string.IsNullOrWhiteSpace(setId)) selection.GameOverrides.Remove(gameId);
        else selection.GameOverrides[gameId] = setId;
        SaveJson(SettingsPath, selection);
    }

    public IReadOnlyList<MonsterSet> GetSets()
    {
        var sets = new List<MonsterSet>
        {
            new() { Id = DefaultSetId, Name = "Default cap monster",
                Levels = Enumerable.Range(1, 100).ToDictionary(level => level,
                    level => $"cap_monster/level_{level:000}.webp") }
        };
        if (!Directory.Exists(Root)) return sets;
        foreach (string file in Directory.EnumerateFiles(Root, "manifest.json", SearchOption.AllDirectories))
            try
            {
                var set = JsonSerializer.Deserialize<MonsterSet>(File.ReadAllText(file));
                if (set != null && set.Id != DefaultSetId)
                    sets.Add(set);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Monster manifest skipped: {ex}"); }
        return sets.OrderBy(set => set.Id == DefaultSetId ? 0 : 1)
            .ThenBy(set => set.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public MonsterSet? GetSet(string id) => GetSets().FirstOrDefault(set => set.Id == id);

    public void RenameSet(MonsterSet set, string name)
    {
        if (set.Id == DefaultSetId || string.IsNullOrWhiteSpace(name)) return;
        set.Name = name.Trim();
        SaveJson(ManifestPath(set.Id), set);
    }

    public MonsterSet CreateSet(string name)
    {
        var set = new MonsterSet { Id = Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(name) ? "My cap monster" : name.Trim() };
        SaveJson(ManifestPath(set.Id), set);
        return set;
    }

    public async Task CopyLevelAsync(MonsterSet set, int level, FileResult picked)
    {
        if (set.Id == DefaultSetId || level is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(level));
        await using var input = await picked.OpenReadAsync();
        string file = await SaveScaledImageAsync(input, Path.Combine(Root, set.Id), level);
        ImageCache.TryRemove(set.Id + "/" + file, out _);
        set.Levels[level] = file;
        SaveJson(ManifestPath(set.Id), set);
    }

    public async Task<ImageSource?> GetImageAsync(string? gameId, int level)
    {
        return await GetImageForSetAsync(GetSelectedSetId(gameId), level);
    }

    public async Task<ImageSource?> GetImageForSetAsync(string id, int level)
    {
        return await GetImageForSetAsync(GetSet(id), level);
    }

    public async Task<ImageSource?> GetImageForSetAsync(MonsterSet? set, int level)
    {
        if (set == null) return BlackFallback();
        int imageLevel = Math.Clamp(level, 1, 100);
        foreach (int candidate in set.Levels.Keys.Where(key => key <= imageLevel)
            .OrderByDescending(key => key))
        {
            var source = await GetExactImageAsync(set, candidate);
            if (source != null) return source;
        }
        return BlackFallback();
    }

    public async Task<bool> HasExactImageAsync(MonsterSet set, int level) =>
        await GetExactImageAsync(set, level) != null;

    private async Task<ImageSource?> GetExactImageAsync(MonsterSet set, int level)
    {
        if (!set.Levels.TryGetValue(level, out string? file)) return null;
        byte[]? bytes = await ImageCache.GetOrAdd(set.Id + "/" + file,
            _ => ReadValidImageBytesAsync(set.Id, file));
        return bytes == null ? null : ImageSource.FromStream(
            () => new MemoryStream(bytes, writable: false));
    }

    private static async Task<byte[]?> ReadValidImageBytesAsync(string setId, string file)
    {
        try
        {
            byte[] bytes;
            if (setId == DefaultSetId)
            {
                await using var input = await FileSystem.OpenAppPackageFileAsync(file);
                using var buffer = new MemoryStream();
                await input.CopyToAsync(buffer);
                bytes = buffer.ToArray();
            }
            else bytes = await File.ReadAllBytesAsync(Path.Combine(Root, setId, file));
            using var decoded = SKBitmap.Decode(bytes);
            return decoded == null ? null : bytes;
        }
        catch (Exception) { return null; }
    }

    public async Task<MonsterSet?> ImportFolderAsync()
    {
        IReadOnlyList<AgentBatchInputFile> files;
#if ANDROID
        files = await Bannister.Platforms.Android.AndroidCapMonsterFolderPicker.PickAsync();
#else
        var result = await CommunityToolkit.Maui.Storage.FolderPicker.Default.PickAsync(
            CancellationToken.None);
        if (!result.IsSuccessful) return null;
        string folder = result.Folder.Path;
        files = Directory.EnumerateFiles(folder).Where(path =>
                Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Select(path => new AgentBatchInputFile(Path.GetFileName(path),
                () => Task.FromResult<Stream>(File.OpenRead(path)), path)).ToList();
#endif
        files = files.Where(file => Extensions.Contains(Path.GetExtension(file.FileName),
                StringComparer.OrdinalIgnoreCase))
            .OrderBy(file => file.FileName, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) throw new InvalidOperationException("Choose a folder with image files.");
        string id = Guid.NewGuid().ToString("N");
        string folderName = Path.GetFileName(Path.GetDirectoryName(files[0].OriginalPath ?? "") ?? "");
        var set = new MonsterSet { Id = id,
            Name = string.IsNullOrWhiteSpace(folderName) ? $"Monster set {DateTime.Now:yyyy-MM-dd HH:mm}" : folderName };
        string destination = Path.Combine(Root, id);
        Directory.CreateDirectory(destination);
        bool hasNumbers = files.Any(file => FindLevel(file.FileName) is > 0 and <= 100);
        int ordinal = 0;
        foreach (var file in files)
        {
            int level = hasNumbers ? FindLevel(file.FileName) : ++ordinal;
            if (level is < 1 or > 100 || set.Levels.ContainsKey(level)) continue;
            await using var input = await file.OpenReadAsync();
            set.Levels[level] = await SaveScaledImageAsync(input, destination, level);
        }
        if (set.Levels.Count == 0) throw new InvalidOperationException("No numbered monster images were found.");
        SaveJson(ManifestPath(id), set);
        return set;
    }

    private static async Task<string> SaveScaledImageAsync(Stream input, string destination, int level)
    {
        using var bitmap = SKBitmap.Decode(input)
            ?? throw new InvalidOperationException("The selected image could not be decoded.");
        float ratio = Math.Min(1f, 512f / Math.Max(bitmap.Width, bitmap.Height));
        using var scaled = ratio < 1f
            ? bitmap.Resize(new SKImageInfo(Math.Max(1, (int)(bitmap.Width * ratio)),
                Math.Max(1, (int)(bitmap.Height * ratio))), SKFilterQuality.Medium)
            : bitmap.Copy();
        if (scaled == null) throw new InvalidOperationException("The selected image could not be resized.");
        using var image = SKImage.FromBitmap(scaled);
        using var webp = image.Encode(SKEncodedImageFormat.Webp, 80);
        using var encoded = webp == null ? image.Encode(SKEncodedImageFormat.Png, 90) : null;
        var data = webp ?? encoded ?? throw new InvalidOperationException("The image could not be encoded.");
        Directory.CreateDirectory(destination);
        string name = $"level_{level:000}.{(webp == null ? "png" : "webp")}";
        await using var output = File.Create(Path.Combine(destination, name));
        data.SaveTo(output);
        return name;
    }

    private static int FindLevel(string fileName)
    {
        var match = Regex.Match(Path.GetFileNameWithoutExtension(fileName), @"(?<!\d)(\d{1,3})(?!\d)");
        return match.Success && int.TryParse(match.Groups[1].Value, out int value) ? value : 0;
    }

    private static string ManifestPath(string id) => Path.Combine(Root, id, "manifest.json");

    private static Selection ReadSelection()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<Selection>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Monster selection reset: {ex}"); }
        return new();
    }

    private static void SaveJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, JsonOptions));
        File.Move(temporary, path, true);
    }
}
