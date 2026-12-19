using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Bannister.Models;
using SkiaSharp;

namespace Bannister.Services;

public sealed class StoryStripProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "";
    public string Name { get; set; } = "Untitled story";
    public string Notes { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string ActiveRoundId { get; set; } = "";
    public string ActiveStripId { get; set; } = "";
    public string ReviewFilter { get; set; } = "Unreviewed";
    public int ReviewPage { get; set; } = 1;
    public int ReviewPageSize { get; set; } = 24;
    public string ReviewTargetStripId { get; set; } = "";
    public int ReviewTargetPosition { get; set; } = -1;
    public bool ReviewCandidatesOnly { get; set; }
    public bool ReviewFolderInitialized { get; set; }
    public string ActiveView { get; set; } = "Grid";
    public int SelectedSlot { get; set; } = -1;
    public string LastPresetId { get; set; } = "";
    public bool AlsoSaveCroppedPanels { get; set; } = true;
    public bool IncludeStartFrameInStrip { get; set; }
    public StoryGridPreset? LastGridConfiguration { get; set; }
    public string GridConcept { get; set; } = "";
    public string MainCharacterDescription { get; set; } = "";
    public string GridAspectRatio { get; set; } = "9:16";
    public string MakeGridPrompt { get; set; } = StoryStripPromptTemplates.MakeGrid;
    public string NextPrompt { get; set; } = StoryStripPromptTemplates.NextEvents;
    public string AlternativePrompt { get; set; } = StoryStripPromptTemplates.Alternatives;
    public string FinalPrompt { get; set; } = StoryStripPromptTemplates.FinalVideo;
    public string ReferencePattern { get; set; } = "Beat{00}";
    public int LastPanelWidth { get; set; } = 520;
    public List<StoryGridPreset> Presets { get; set; } = [];
    public List<StoryQuotaPreset> QuotaPresets { get; set; } = [];
    public List<StoryRound> Rounds { get; set; } = [];
    public List<StoryGrid> Grids { get; set; } = [];
    public List<StoryFrame> Frames { get; set; } = [];
    public List<StoryStrip> Strips { get; set; } = [];
}

public sealed class StoryGridPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Grid";
    public int Rows { get; set; } = 4;
    public int Columns { get; set; } = 4;
    public int Margin { get; set; }
    public int Gutter { get; set; }
    public bool RowsAreStrips { get; set; }
    public string AspectRatio { get; set; } = "9:16";
}

public sealed class StoryQuotaPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Quota";
    public int GridsBeforeStart { get; set; } = 20;
    public int TotalFrames { get; set; } = 8;
    public int AttemptsPerFrame { get; set; } = 5;
}

public static class StoryStripPromptTemplates
{
    public const string VideoPrompt = """
        Use the first attached image as the exact starting frame and the primary visual authority for the entire video.

        The second attached image is a storyboard strip of rough conceptual references, read left to right: each panel is a successive visual milestone in chronological order, and the last panel represents the intended ending. Ignore any numbers, labels, borders or text in the strip; they are not part of the scene.

        Use these references to understand the intended events, actions, transformations, outcomes, compositions, character positioning, interactions and relative scale. Each panel represents a significant visual development that should occur during the video, not an exact frame that must be reproduced.

        Do not copy the panels' character designs, textures, lighting, environmental inconsistencies or artistic styles. Recreate the situations they depict using the character identities, visual designs, environment and cinematic style established by the first image, while allowing intentional transformations and environmental changes required by the events.

        Progress through all panels in order. The final frame should approximate the outcome of the last panel rather than reproduce it exactly.

        Connect all milestones naturally through the physical sequence of events below, maintaining continuous motion, character consistency, spatial continuity and clear cause and consequence. Do not skip any depicted event, crossfade between panels, morph into the panels themselves or change visual styles.

        Sequence of events:
        {sequence}
        """;
    public const string FinalVideo = "Generate the video in chronological order using these numbered frames as the visual story reference. Preserve character, location and style continuity.";
    public const string LegacyNextEvents = "Create a grid of possible next events after the numbered story frames. Keep characters, setting and visual continuity consistent. Explore distinct plausible developments.";
    public const string LegacyAlternatives = "Create a grid of alternatives for the missing position between the numbered preceding and following frames. Preserve continuity while exploring different visual beats.";
    public const string MakeGrid = "{concept}. Create a single {aspect} image containing {panelCount} separate panels in an exact {columns}-column by {rows}-row grid, equal-size panels, thin uniform white borders. {panelDirection} Keep the same main character design in every panel: {character}. Cinematic realistic, high detail. No text, no numbers, no captions.";
    public const string NextEvents = "The attached image shows the story so far, frames in order. Create a single {aspect} image containing {panelCount} separate panels in an exact {columns}-column by {rows}-row grid, equal-size panels, thin uniform white borders. Each panel shows a different possible NEXT moment that directly follows the last frame — something surprising that escalates the story. Prioritize variety of ideas over small changes. Keep the exact same main character design, setting and lighting in every panel. Cinematic realistic, high detail. No text, no numbers.";
    public const string Alternatives = "The attached image shows the story frames before and after a marked missing position, in order. Create a single {aspect} image containing {panelCount} separate panels in an exact {columns}-column by {rows}-row grid, equal-size panels, thin uniform white borders. Each panel shows a different possibility for the missing marked position that fits between the frames before and after it — something surprising that escalates the story. Prioritize variety of ideas over small changes. Keep the exact same main character design, setting and lighting in every panel. Cinematic realistic, high detail. No text, no numbers.";

    public static string Current(string? value, bool alternative) => value switch
    {
        null or "" => alternative ? Alternatives : NextEvents,
        LegacyNextEvents => NextEvents,
        LegacyAlternatives => Alternatives,
        _ => value
    };

}

public sealed class StoryRound
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Round";
    public string TargetStripId { get; set; } = "";
    public int TargetPosition { get; set; } = -1;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class StoryGrid
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string RoundId { get; set; } = "";
    public string TargetStripId { get; set; } = "";
    public int TargetPosition { get; set; } = -1;
    public string OriginalName { get; set; } = "";
    public string ImageFile { get; set; } = "";
    public StoryGridPreset Configuration { get; set; } = new();
    public int Width { get; set; }
    public int Height { get; set; }
    public double AspectRatio { get; set; }
    public List<int> ColEdges { get; set; } = [];
    public List<int> RowEdges { get; set; } = [];
    public int StripsPerImage { get; set; }
    public int FramesPerStrip { get; set; }
    public string GeneratedWith { get; set; } = "";
    public DateTime ImportedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class StoryFrame
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string RoundId { get; set; } = "";
    public string GridId { get; set; } = "";
    public string TargetStripId { get; set; } = "";
    public int TargetPosition { get; set; } = -1;
    public List<string> CandidateTargets { get; set; } = [];
    public bool IsCandidateCopy { get; set; }
    public string CandidateSourceFrameId { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string ImageFile { get; set; } = "";
    public string ThumbnailFile { get; set; } = "";
    public string FullResolutionFile { get; set; } = "";
    public int Row { get; set; }
    public int Column { get; set; }
    public int StripIndex { get; set; } = -1;
    public int FrameIndex { get; set; } = -1;
    public string Review { get; set; } = "Unreviewed";
    public DateTime ImportedUtc { get; set; }
}

public sealed class StoryStrip
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Story";
    public string Notes { get; set; } = "";
    public string DerivedFromStripId { get; set; } = "";
    public string GeneratedFromGridId { get; set; } = "";
    public List<string?> Slots { get; set; } = [];
    public List<string> SlotCaptions { get; set; } = [];
    public List<int> SlotAttempts { get; set; } = [];
    public string QuotaPresetId { get; set; } = "";
    public bool HasQuotaChoice { get; set; }
    public int StartGridCount { get; set; }
    public int CurrentFrameAttempts { get; set; }
    public Dictionary<int, int> FrameGridAttempts { get; set; } = [];
    public int FrameQuotaExtra { get; set; }
    public int? ImportTargetPosition { get; set; }
    public bool BlockPlacingUntilQuota { get; set; }
    public string StartImageFile { get; set; } = "";

    public string CaptionAt(int index) => index < SlotCaptions.Count ? SlotCaptions[index] : "";
    public int AttemptsAt(int index) => index < SlotAttempts.Count ? SlotAttempts[index] : 0;
    public void SetAttempts(int index, int attempts)
    {
        while (SlotAttempts.Count < Slots.Count) SlotAttempts.Add(0);
        SlotAttempts[index] = Math.Max(0, attempts);
    }
    public void SetCaption(int index, string caption)
    {
        while (SlotCaptions.Count < Slots.Count) SlotCaptions.Add("");
        SlotCaptions[index] = caption.ReplaceLineEndings(" ").Trim();
    }
    public void InsertSlot(int index, string? frameId)
    {
        while (SlotCaptions.Count < Slots.Count) SlotCaptions.Add("");
        while (SlotAttempts.Count < Slots.Count) SlotAttempts.Add(0);
        Slots.Insert(index, frameId);
        SlotCaptions.Insert(index, "");
        SlotAttempts.Insert(index, 0);
    }
    public void RemoveSlot(int index)
    {
        Slots.RemoveAt(index);
        if (index < SlotCaptions.Count) SlotCaptions.RemoveAt(index);
        if (index < SlotAttempts.Count) SlotAttempts.RemoveAt(index);
    }
    public void SwapSlots(int first, int second)
    {
        while (SlotCaptions.Count < Slots.Count) SlotCaptions.Add("");
        while (SlotAttempts.Count < Slots.Count) SlotAttempts.Add(0);
        (Slots[first], Slots[second]) = (Slots[second], Slots[first]);
        (SlotCaptions[first], SlotCaptions[second]) = (SlotCaptions[second], SlotCaptions[first]);
        (SlotAttempts[first], SlotAttempts[second]) = (SlotAttempts[second], SlotAttempts[first]);
    }
}

public sealed class StoryStripStore
{
    public const int GlobalCandidatePosition = -2;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static string Root => Path.Combine(FileSystem.AppDataDirectory, "StoryStrips");
    private static string Folder(string id) => Path.Combine(Root, id);
    private static string Document(string id) => Path.Combine(Folder(id), "project.json");
    private sealed class QuotaCatalog
    {
        public QuotaCatalog() { }
        public List<StoryQuotaPreset> Presets { get; set; } = [];
        public HashSet<string> DeletedIds { get; set; } = [];
        public string LastPresetId { get; set; } = "";
        public bool LastBlockPlacing { get; set; }
    }

    private static string CatalogKey(string username) => "story_quota_catalog_v1_" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(username.ToLowerInvariant())));

    private static QuotaCatalog ReadQuotaCatalog(string username)
    {
        try
        {
            return JsonSerializer.Deserialize<QuotaCatalog>(
                Preferences.Default.Get(CatalogKey(username), ""), Json) ?? new();
        }
        catch (JsonException) { return new(); }
    }

    private static void WriteQuotaCatalog(string username, QuotaCatalog catalog) =>
        Preferences.Default.Set(CatalogKey(username), JsonSerializer.Serialize(catalog, Json));

    private static StoryQuotaPreset CopyQuotaPreset(StoryQuotaPreset item) => new()
    {
        Id = item.Id, Name = item.Name, GridsBeforeStart = item.GridsBeforeStart,
        TotalFrames = item.TotalFrames, AttemptsPerFrame = item.AttemptsPerFrame
    };

    private static void ApplyQuotaCatalog(StoryStripProject project)
    {
        var catalog = ReadQuotaCatalog(project.Username);
        bool changed = false;
        foreach (var preset in project.QuotaPresets)
        {
            if (catalog.DeletedIds.Contains(preset.Id) ||
                catalog.Presets.Any(item => item.Id == preset.Id)) continue;
            catalog.Presets.Add(CopyQuotaPreset(preset));
            changed = true;
        }
        if (changed) WriteQuotaCatalog(project.Username, catalog);
        project.QuotaPresets = catalog.Presets.Select(CopyQuotaPreset).ToList();
        foreach (var strip in project.Strips.Where(item => catalog.DeletedIds.Contains(item.QuotaPresetId)))
        {
            strip.QuotaPresetId = "";
            strip.HasQuotaChoice = true;
        }
    }

    public void SaveQuotaPreset(StoryStripProject project, StoryQuotaPreset preset)
    {
        var catalog = ReadQuotaCatalog(project.Username);
        catalog.DeletedIds.Remove(preset.Id);
        int index = catalog.Presets.FindIndex(item => item.Id == preset.Id);
        if (index < 0) catalog.Presets.Add(CopyQuotaPreset(preset));
        else catalog.Presets[index] = CopyQuotaPreset(preset);
        WriteQuotaCatalog(project.Username, catalog);
    }

    public void DeleteQuotaPreset(StoryStripProject project, string presetId)
    {
        var catalog = ReadQuotaCatalog(project.Username);
        catalog.Presets.RemoveAll(item => item.Id == presetId);
        catalog.DeletedIds.Add(presetId);
        if (catalog.LastPresetId == presetId) catalog.LastPresetId = "";
        WriteQuotaCatalog(project.Username, catalog);
    }

    public (string PresetId, bool BlockPlacing) LastQuotaChoice(string username)
    {
        var catalog = ReadQuotaCatalog(username);
        string id = catalog.Presets.Any(item => item.Id == catalog.LastPresetId)
            ? catalog.LastPresetId : "";
        return (id, catalog.LastBlockPlacing);
    }

    public void RememberQuotaChoice(StoryStripProject project, StoryStrip strip)
    {
        var catalog = ReadQuotaCatalog(project.Username);
        catalog.LastPresetId = catalog.Presets.Any(item => item.Id == strip.QuotaPresetId)
            ? strip.QuotaPresetId : "";
        catalog.LastBlockPlacing = strip.BlockPlacingUntilQuota;
        strip.HasQuotaChoice = true;
        WriteQuotaCatalog(project.Username, catalog);
    }

    public bool ApplyLastQuotaChoice(StoryStripProject project, StoryStrip strip)
    {
        if (strip.HasQuotaChoice || strip.QuotaPresetId.Length > 0) return false;
        var (id, block) = LastQuotaChoice(project.Username);
        strip.QuotaPresetId = project.QuotaPresets.Any(item => item.Id == id) ? id : "";
        if (!strip.BlockPlacingUntilQuota) strip.BlockPlacingUntilQuota = block;
        strip.HasQuotaChoice = true;
        return true;
    }

    public StoryStrip NewStripWithLastQuotaChoice(StoryStripProject project, string name)
    {
        var (id, block) = LastQuotaChoice(project.Username);
        return new StoryStrip { Name = name,
            QuotaPresetId = project.QuotaPresets.Any(item => item.Id == id) ? id : "",
            BlockPlacingUntilQuota = block, HasQuotaChoice = true };
    }
    public string ImagePath(StoryStripProject project, string relative) => Path.Combine(Folder(project.Id), relative);

    private StoryFrame CreateCandidateCopy(StoryStripProject project, StoryFrame source,
        string stripId, int position)
    {
        string key = $"{stripId}:{position}";
        string sourceId = source.IsCandidateCopy ? source.CandidateSourceFrameId : source.Id;
        var existing = project.Frames.FirstOrDefault(frame => frame.IsCandidateCopy &&
            frame.CandidateSourceFrameId == sourceId && frame.CandidateTargets.Contains(key));
        if (existing != null) return existing;
        var copy = new StoryFrame
        {
            IsCandidateCopy = true, CandidateSourceFrameId = sourceId,
            CandidateTargets = [key], TargetStripId = stripId,
            TargetPosition = position == GlobalCandidatePosition ? source.TargetPosition : position,
            RoundId = source.RoundId, GridId = source.GridId,
            SourceName = source.SourceName.Length > 0 ? source.SourceName :
                project.Grids.FirstOrDefault(grid => grid.Id == source.GridId)?.OriginalName ?? "",
            Row = source.Row, Column = source.Column, ImportedUtc = DateTime.UtcNow,
            Review = "Candidate"
        };
        string candidateFolder = Path.Combine(Folder(project.Id), "candidates");
        Directory.CreateDirectory(candidateFolder);
        string CopyFile(string relative, string suffix)
        {
            string original = ImagePath(project, relative);
            if (!File.Exists(original)) throw new FileNotFoundException("Candidate source image is missing.", original);
            string extension = Path.GetExtension(relative);
            if (extension.Length == 0) extension = ".png";
            string destination = $"candidates/{copy.Id}_{suffix}{extension}";
            File.Copy(original, ImagePath(project, destination));
            return destination;
        }
        copy.ImageFile = CopyFile(source.ImageFile, "image");
        copy.ThumbnailFile = source.ThumbnailFile.Length > 0 &&
            File.Exists(ImagePath(project, source.ThumbnailFile))
            ? CopyFile(source.ThumbnailFile, "thumb") : copy.ImageFile;
        if (source.FullResolutionFile.Length > 0 &&
            File.Exists(ImagePath(project, source.FullResolutionFile)))
            copy.FullResolutionFile = CopyFile(source.FullResolutionFile, "full");
        project.Frames.Add(copy);
        if (!source.IsCandidateCopy && !source.CandidateTargets.Contains(key))
            source.CandidateTargets.Add(key);
        return copy;
    }

    public async Task AddCandidateAsync(StoryStripProject project, StoryFrame source,
        string stripId, int position)
    {
        CreateCandidateCopy(project, source, stripId, position);
        await SaveAsync(project);
    }

    public async Task RemoveCandidateAsync(StoryStripProject project, StoryFrame frame,
        string stripId, int position)
    {
        string key = $"{stripId}:{position}";
        string sourceId = frame.IsCandidateCopy ? frame.CandidateSourceFrameId : frame.Id;
        project.Frames.FirstOrDefault(item => item.Id == sourceId)?.CandidateTargets.Remove(key);
        var copies = project.Frames.Where(item => item.IsCandidateCopy &&
            item.CandidateSourceFrameId == sourceId && item.CandidateTargets.Contains(key)).ToList();
        var obsoleteFiles = new List<string>();
        foreach (var copy in copies)
        {
            copy.CandidateTargets.Remove(key);
            if (project.Strips.Any(strip => strip.Slots.Contains(copy.Id)))
            {
                copy.IsCandidateCopy = false;
                continue;
            }
            project.Frames.Remove(copy);
            obsoleteFiles.AddRange(new[] { copy.ImageFile, copy.ThumbnailFile, copy.FullResolutionFile }
                .Where(path => path.StartsWith("candidates/", StringComparison.Ordinal) && path.Length > 0));
        }
        await SaveAsync(project);
        foreach (string relative in obsoleteFiles.Distinct())
        {
            string path = ImagePath(project, relative);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    public async Task EnsureCandidateCopiesAsync(StoryStripProject project)
    {
        bool changed = false;
        foreach (var source in project.Frames.Where(frame => !frame.IsCandidateCopy).ToList())
            foreach (string key in source.CandidateTargets.ToList())
            {
                int separator = key.LastIndexOf(':');
                if (separator <= 0 || !int.TryParse(key[(separator + 1)..], out int position)) continue;
                string stripId = key[..separator];
                if (project.Frames.Any(frame => frame.IsCandidateCopy &&
                    frame.CandidateSourceFrameId == source.Id && frame.CandidateTargets.Contains(key))) continue;
                if (source.ImageFile.Length == 0 || !File.Exists(ImagePath(project, source.ImageFile))) continue;
                CreateCandidateCopy(project, source, stripId, position);
                changed = true;
            }
        if (changed) await SaveAsync(project);
    }

    public async Task<List<StoryStripProject>> ListAsync(string username)
    {
        if (!Directory.Exists(Root)) return [];
        var result = new List<StoryStripProject>();
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var project = await ReadAtAsync(Path.Combine(dir, "project.json"));
            if (project?.Username == username)
            {
                ApplyQuotaCatalog(project);
                result.Add(project);
            }
        }
        foreach (var project in result) ApplyQuotaCatalog(project);
        return result.OrderByDescending(p => p.UpdatedUtc).ToList();
    }

    public async Task<StoryStripProject?> LoadAsync(string id)
    {
        var project = await ReadAtAsync(Document(id));
        if (project != null) ApplyQuotaCatalog(project);
        return project;
    }

    public async Task<StoryStripProject> CreateAsync(string username, string name)
    {
        var project = new StoryStripProject { Username = username, Name = name.Trim() };
        var round = new StoryRound { Name = "Round 1" };
        var catalog = ReadQuotaCatalog(username);
        project.QuotaPresets = catalog.Presets.Select(CopyQuotaPreset).ToList();
        var strip = NewStripWithLastQuotaChoice(project, "Story A");
        project.Rounds.Add(round); project.Strips.Add(strip);
        project.ActiveRoundId = round.Id; project.ActiveStripId = strip.Id;
        project.Presets.Add(new StoryGridPreset { Name = "4 × 4 frames" });
        project.Presets.Add(new StoryGridPreset { Name = "4 strips × 4 frames", RowsAreStrips = true });
        project.LastPresetId = project.Presets[0].Id;
        project.LastGridConfiguration = ClonePreset(project.Presets[0]);
        await SaveAsync(project);
        return project;
    }

    public async Task SaveAsync(StoryStripProject project)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Folder(project.Id));
            project.UpdatedUtc = DateTime.UtcNow;
            string path = Document(project.Id);
            string temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(project, Json), Encoding.UTF8);
            File.Move(temp, path, overwrite: true);
        }
        finally { _gate.Release(); }
    }

    private static async Task<StoryStripProject?> ReadAtAsync(string path)
    {
        if (!File.Exists(path) && File.Exists(path + ".tmp"))
            File.Move(path + ".tmp", path);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<StoryStripProject>(await File.ReadAllTextAsync(path), Json); }
        catch (JsonException) { return null; }
    }

    public async Task<StoryStripProject> DuplicateAsync(StoryStripProject source)
    {
        string newId = Guid.NewGuid().ToString("N");
        string sourceDir = Folder(source.Id), targetDir = Folder(newId);
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDir, file);
            if (relative is "project.json" or "project.json.tmp") continue;
            string target = Path.Combine(targetDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var copy = JsonSerializer.Deserialize<StoryStripProject>(JsonSerializer.Serialize(source, Json), Json)!;
        copy.Id = newId; copy.Name += " copy";
        copy.CreatedUtc = DateTime.UtcNow;
        await SaveAsync(copy);
        return copy;
    }

    public Task DeleteAsync(StoryStripProject project)
    {
        string path = Path.GetFullPath(Folder(project.Id));
        if (!path.StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Project path is outside StoryStrips.");
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        return Task.CompletedTask;
    }

    public async Task ImportCutAsync(StoryStripProject project, StoryRound round,
        GridCuttingResult output, StoryGridPreset configuration, string generatedWith,
        string targetStripId, int targetPosition)
    {
        string mediaDir = Path.Combine(Folder(project.Id), "media");
        Directory.CreateDirectory(mediaDir);
        using var bitmap = SKBitmap.Decode(output.OriginalBytes) ??
            throw new InvalidOperationException("Could not decode the source grid.");
        var grid = new StoryGrid
        {
            RoundId = round.Id, OriginalName = output.Source.Name,
            TargetStripId = targetStripId, TargetPosition = targetPosition,
            Configuration = ClonePreset(configuration),
            Width = bitmap.Width, Height = bitmap.Height,
            AspectRatio = (double)bitmap.Width / bitmap.Height,
            StripsPerImage = configuration.RowsAreStrips ? output.Geometry.Rows : 0,
            FramesPerStrip = configuration.RowsAreStrips ? output.Geometry.Cols : 0,
            GeneratedWith = generatedWith.ReplaceLineEndings("\n").Trim(),
            ColEdges = [.. output.Geometry.ColEdges],
            RowEdges = [.. output.Geometry.RowEdges]
        };
        grid.ImageFile = "media/" + grid.Id + "_original" + SafeExtension(output.Source.Name);
        await File.WriteAllBytesAsync(ImagePath(project, grid.ImageFile), output.OriginalBytes);
        var rowFrames = new Dictionary<int, List<string?>>();
        foreach (var panel in output.Panels.OrderBy(panel => panel.Row).ThenBy(panel => panel.Column))
        {
            var frame = new StoryFrame
            {
                RoundId = round.Id, GridId = grid.Id,
                TargetStripId = targetStripId, TargetPosition = targetPosition,
                ImportedUtc = grid.ImportedUtc,
                Row = panel.Row, Column = panel.Column,
                StripIndex = configuration.RowsAreStrips ? panel.Row : -1,
                FrameIndex = configuration.RowsAreStrips ? panel.Column : -1,
                ImageFile = "media/" + Guid.NewGuid().ToString("N") + ".png",
                ThumbnailFile = "media/" + Guid.NewGuid().ToString("N") + "_thumb.png"
            };
            await File.WriteAllBytesAsync(ImagePath(project, frame.ImageFile), panel.Bytes);
            using var crop = SKBitmap.Decode(panel.Bytes) ??
                throw new InvalidOperationException("Could not decode a cropped panel.");
            int thumbW = Math.Min(240, crop.Width);
            int thumbH = Math.Max(1, (int)Math.Round((double)crop.Height * thumbW / crop.Width));
            using var thumb = crop.Resize(new SKImageInfo(thumbW, thumbH), SKFilterQuality.Medium) ?? crop.Copy();
            await WritePngAsync(ImagePath(project, frame.ThumbnailFile), thumb);
            project.Frames.Add(frame);
            if (!rowFrames.TryGetValue(panel.Row, out var slots)) rowFrames[panel.Row] = slots = [];
            slots.Add(frame.Id);
        }
        project.Grids.Add(grid);
        if (configuration.RowsAreStrips)
            foreach (var pair in rowFrames.OrderBy(item => item.Key))
            {
                var strip = NewStripWithLastQuotaChoice(project,
                    round.Name + " · " + output.Source.Name + " · row " + (pair.Key + 1));
                strip.GeneratedFromGridId = grid.Id;
                strip.Slots = pair.Value;
                project.Strips.Add(strip);
            }
        await SaveAsync(project);
    }

    public async Task AttachFullResolutionAsync(StoryStripProject project, StoryFrame frame, AgentBatchInputFile input)
    {
        string relative = $"media/{frame.Id}_full{SafeExtension(input.FileName)}";
        await using var source = await input.OpenReadAsync();
        await using (var target = File.Create(ImagePath(project, relative))) await source.CopyToAsync(target);
        frame.FullResolutionFile = relative;
        await SaveAsync(project);
    }

    public async Task<StoryFrame> AddStartFrameAsync(StoryStripProject project, StoryStrip strip,
        AgentBatchInputFile input)
    {
        Directory.CreateDirectory(Path.Combine(Folder(project.Id), "media"));
        var round = new StoryRound { Name = $"{strip.Name} · start frame",
            TargetStripId = strip.Id, TargetPosition = 0 };
        var frame = new StoryFrame
        {
            RoundId = round.Id, Review = "Winner", ImportedUtc = DateTime.UtcNow,
            ImageFile = $"media/{Guid.NewGuid():N}{SafeExtension(input.FileName)}",
            ThumbnailFile = $"media/{Guid.NewGuid():N}_thumb.png"
        };
        await using (var source = await input.OpenReadAsync())
        await using (var target = File.Create(ImagePath(project, frame.ImageFile)))
            await source.CopyToAsync(target);
        using var original = SKBitmap.Decode(ImagePath(project, frame.ImageFile)) ??
            throw new InvalidOperationException("Could not decode the start frame.");
        int width = Math.Min(240, original.Width);
        int height = Math.Max(1, (int)Math.Round((double)original.Height * width / original.Width));
        using var thumb = original.Resize(new SKImageInfo(width, height), SKFilterQuality.Medium) ?? original.Copy();
        await WritePngAsync(ImagePath(project, frame.ThumbnailFile), thumb);
        frame.FullResolutionFile = frame.ImageFile;
        project.Rounds.Add(round);
        project.Frames.Add(frame);
        await SaveAsync(project);
        return frame;
    }

    public async Task<string> BuildNumberedImageAsync(StoryStripProject project,
        IReadOnlyList<StoryFrame?> frames, int panelWidth, bool singleRow, int missingPosition = -1)
    {
        if (frames.Count == 0) throw new InvalidOperationException("This strip has no frames to export.");
        panelWidth = Math.Clamp(panelWidth, 160, 1200);
        int columns = singleRow ? frames.Count : Math.Min(4, frames.Count);
        int cellH = (int)(panelWidth * 0.75) + 40;
        if ((long)panelWidth * columns > 16000 || (long)cellH * Math.Ceiling((double)frames.Count / columns) > 16000)
            throw new InvalidOperationException("Storyboard image is too large. Choose wrapped rows or a smaller panel width.");
        using var bitmap = new SKBitmap(panelWidth * columns, cellH * (int)Math.Ceiling((double)frames.Count / columns));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(AppColors.Get(ThemeKey.CardBackground).ToUint()));
        using var paint = new SKPaint { Color = new SKColor(AppColors.Get(ThemeKey.CardText1).ToUint()),
            TextSize = 24, IsAntialias = true };
        for (int i = 0; i < frames.Count; i++)
        {
            int x = i % columns * panelWidth, y = i / columns * cellH;
            if (i == missingPosition) canvas.DrawText($"{i + 1}. MISSING", x + 8, y + 30, paint);
            else
            {
                canvas.DrawText($"{i + 1}", x + 8, y + 30, paint);
                var frame = frames[i];
                if (frame == null) continue;
                using var source = SKBitmap.Decode(ImagePath(project, frame.ImageFile));
                if (source == null) continue;
                float contentHeight = cellH - 40;
                float scale = Math.Min((float)panelWidth / source.Width, contentHeight / source.Height);
                float drawnW = source.Width * scale, drawnH = source.Height * scale;
                var destination = new SKRect(x + (panelWidth - drawnW) / 2,
                    y + 40 + (contentHeight - drawnH) / 2,
                    x + (panelWidth + drawnW) / 2,
                    y + 40 + (contentHeight + drawnH) / 2);
                canvas.DrawBitmap(source, destination);
            }
        }
        string output = Path.Combine(FileSystem.CacheDirectory, $"story_{Guid.NewGuid():N}.png");
        await WritePngAsync(output, bitmap);
        return output;
    }

    public async Task<string> FullResolutionPngAsync(StoryStripProject project, StoryFrame frame)
    {
        string relative = frame.FullResolutionFile.Length > 0 ? frame.FullResolutionFile : frame.ImageFile;
        using var bitmap = SKBitmap.Decode(ImagePath(project, relative)) ??
            throw new InvalidOperationException("Could not decode the start frame.");
        string output = Path.Combine(FileSystem.CacheDirectory, $"story_start_{Guid.NewGuid():N}.png");
        await WritePngAsync(output, bitmap);
        return output;
    }

    public async Task<string> PackageAsync(string name, IReadOnlyList<(string Source, string Name)> files, string prompt)
    {
        string output = Path.Combine(FileSystem.CacheDirectory, $"{SafeName(name)}_{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(output, ZipArchiveMode.Create);
        foreach (var (source, fileName) in files)
        {
            var entry = archive.CreateEntry(SafeName(fileName));
            await using var target = entry.Open();
            await using var input = File.OpenRead(source);
            await input.CopyToAsync(target);
        }
        var promptEntry = archive.CreateEntry("prompt.txt");
        await using (var stream = promptEntry.Open())
        await using (var writer = new StreamWriter(stream)) await writer.WriteAsync(prompt.ReplaceLineEndings("\n"));
        return output;
    }

    public async Task<string> PromptTextFileAsync(StoryStripProject project, string name, string prompt)
    {
        string path = Path.Combine(FileSystem.CacheDirectory, $"{SafeName(project.Name)}_{project.Id}_{SafeName(name)}.txt");
        await File.WriteAllTextAsync(path, prompt.ReplaceLineEndings("\n"), Encoding.UTF8);
        return path;
    }

    private static async Task WritePngAsync(string path, SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(path, data.ToArray());
    }
    private static StoryGridPreset ClonePreset(StoryGridPreset p) => new()
    { Name = p.Name, Rows = p.Rows, Columns = p.Columns, Margin = p.Margin,
        Gutter = p.Gutter, RowsAreStrips = p.RowsAreStrips, AspectRatio = p.AspectRatio };
    private static string SafeExtension(string name) => Path.GetExtension(name).ToLowerInvariant() is var ext &&
        ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" ? ext : ".png";
    private static string SafeName(string name) => string.Concat(name.Select(c =>
        Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
