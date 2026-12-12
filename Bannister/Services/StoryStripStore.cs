using System.IO.Compression;
using System.Text;
using System.Text.Json;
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
    public string ActiveView { get; set; } = "Grid";
    public int SelectedSlot { get; set; } = -1;
    public string LastPresetId { get; set; } = "";
    public StoryGridPreset? LastGridConfiguration { get; set; }
    public string GridConcept { get; set; } = "";
    public string MainCharacterDescription { get; set; } = "";
    public string GridAspectRatio { get; set; } = "9:16";
    public string MakeGridPrompt { get; set; } = StoryStripPromptTemplates.MakeGrid;
    public string NextPrompt { get; set; } = StoryStripPromptTemplates.NextEvents;
    public string AlternativePrompt { get; set; } = StoryStripPromptTemplates.Alternatives;
    public string FinalPrompt { get; set; } = "Generate the video in chronological order using these numbered frames as the visual story reference. Preserve character, location and style continuity.";
    public string ReferencePattern { get; set; } = "Beat{00}";
    public List<StoryGridPreset> Presets { get; set; } = [];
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

public static class StoryStripPromptTemplates
{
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

    public static string Fill(string template, StoryGridPreset preset, string? concept = null, string? character = null) =>
        template.Replace("{concept}", (concept ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
            .Replace("{aspect}", preset.AspectRatio, StringComparison.OrdinalIgnoreCase)
            .Replace("{panelCount}", (preset.Rows * preset.Columns).ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{columns}", preset.Columns.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{rows}", preset.Rows.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{panelDirection}", preset.RowsAreStrips
                ? $"Each row is a different story told left to right in {preset.Columns} chronological moments, ending on a surprising reveal."
                : "Each panel shows a completely different idea, composition, story moment, camera angle, environment, mood and visual hook; prioritize variety of ideas over small changes.",
                StringComparison.OrdinalIgnoreCase)
            .Replace("{character}", (character ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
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
    public string OriginalName { get; set; } = "";
    public string ImageFile { get; set; } = "";
    public StoryGridPreset Configuration { get; set; } = new();
    public int Width { get; set; }
    public int Height { get; set; }
    public double AspectRatio { get; set; }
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
    public string ImageFile { get; set; } = "";
    public string ThumbnailFile { get; set; } = "";
    public string FullResolutionFile { get; set; } = "";
    public int Row { get; set; }
    public int Column { get; set; }
    public int StripIndex { get; set; } = -1;
    public int FrameIndex { get; set; } = -1;
    public string Review { get; set; } = "Unreviewed";
}

public sealed class StoryStrip
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Story";
    public string Notes { get; set; } = "";
    public string DerivedFromStripId { get; set; } = "";
    public string GeneratedFromGridId { get; set; } = "";
    public List<string?> Slots { get; set; } = [];
}

public sealed class StoryStripStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static string Root => Path.Combine(FileSystem.AppDataDirectory, "StoryStrips");
    private static string Folder(string id) => Path.Combine(Root, id);
    private static string Document(string id) => Path.Combine(Folder(id), "project.json");
    public string ImagePath(StoryStripProject project, string relative) => Path.Combine(Folder(project.Id), relative);

    public async Task<List<StoryStripProject>> ListAsync(string username)
    {
        if (!Directory.Exists(Root)) return [];
        var result = new List<StoryStripProject>();
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var project = await ReadAtAsync(Path.Combine(dir, "project.json"));
            if (project?.Username == username) result.Add(project);
        }
        return result.OrderByDescending(p => p.UpdatedUtc).ToList();
    }

    public Task<StoryStripProject?> LoadAsync(string id) => ReadAtAsync(Document(id));

    public async Task<StoryStripProject> CreateAsync(string username, string name)
    {
        var project = new StoryStripProject { Username = username, Name = name.Trim() };
        var round = new StoryRound { Name = "Round 1" };
        var strip = new StoryStrip { Name = "Story A" };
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

    public async Task ImportAsync(StoryStripProject project, StoryRound round,
        IReadOnlyList<AgentBatchInputFile> inputs, StoryGridPreset preset, string generatedWith)
    {
        if (preset.Rows is < 1 or > 30 || preset.Columns is < 1 or > 30 ||
            preset.Margin < 0 || preset.Gutter < 0)
            throw new InvalidOperationException("Grid rows and columns must be 1–30; margin and gutter cannot be negative.");
        string mediaDir = Path.Combine(Folder(project.Id), "media");
        Directory.CreateDirectory(mediaDir);
        foreach (var input in inputs)
        {
            await using var stream = await input.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            using var bitmap = SKBitmap.Decode(memory.ToArray()) ??
                throw new InvalidOperationException($"Could not read {input.FileName} as an image.");
            var rectangles = CellRects(bitmap.Width, bitmap.Height, preset);
            var grid = new StoryGrid
            {
                RoundId = round.Id, OriginalName = input.FileName,
                Configuration = ClonePreset(preset), Width = bitmap.Width, Height = bitmap.Height,
                AspectRatio = (double)bitmap.Width / bitmap.Height,
                StripsPerImage = preset.RowsAreStrips ? preset.Rows : 0,
                FramesPerStrip = preset.RowsAreStrips ? preset.Columns : 0,
                GeneratedWith = generatedWith.ReplaceLineEndings("\n").Trim()
            };
            grid.ImageFile = $"media/{grid.Id}_original{SafeExtension(input.FileName)}";
            await File.WriteAllBytesAsync(ImagePath(project, grid.ImageFile), memory.ToArray());
            var rowFrames = new Dictionary<int, List<string?>>();
            foreach (var (row, col, rect) in rectangles)
            {
                var frame = new StoryFrame
                {
                    RoundId = round.Id, GridId = grid.Id, Row = row, Column = col,
                    StripIndex = preset.RowsAreStrips ? row : -1,
                    FrameIndex = preset.RowsAreStrips ? col : -1,
                    ImageFile = $"media/{Guid.NewGuid():N}.png",
                    ThumbnailFile = $"media/{Guid.NewGuid():N}_thumb.png"
                };
                using var crop = new SKBitmap(rect.Width, rect.Height);
                using (var canvas = new SKCanvas(crop))
                    canvas.DrawBitmap(bitmap, rect, new SKRect(0, 0, rect.Width, rect.Height));
                await WritePngAsync(ImagePath(project, frame.ImageFile), crop);
                int thumbW = Math.Min(240, crop.Width);
                int thumbH = Math.Max(1, (int)Math.Round((double)crop.Height * thumbW / crop.Width));
                using var thumb = crop.Resize(new SKImageInfo(thumbW, thumbH), SKFilterQuality.Medium) ?? crop.Copy();
                await WritePngAsync(ImagePath(project, frame.ThumbnailFile), thumb);
                project.Frames.Add(frame);
                if (!rowFrames.TryGetValue(row, out var slots)) rowFrames[row] = slots = [];
                slots.Add(frame.Id);
            }
            project.Grids.Add(grid);
            if (preset.RowsAreStrips)
                foreach (var pair in rowFrames.OrderBy(item => item.Key))
                    project.Strips.Add(new StoryStrip
                    {
                        Name = $"{round.Name} · {input.FileName} · row {pair.Key + 1}",
                        GeneratedFromGridId = grid.Id, Slots = pair.Value
                    });
            await SaveAsync(project);
        }
    }

    public async Task AttachFullResolutionAsync(StoryStripProject project, StoryFrame frame, AgentBatchInputFile input)
    {
        string relative = $"media/{frame.Id}_full{SafeExtension(input.FileName)}";
        await using var source = await input.OpenReadAsync();
        await using (var target = File.Create(ImagePath(project, relative))) await source.CopyToAsync(target);
        frame.FullResolutionFile = relative;
        await SaveAsync(project);
    }

    public static List<(int Row, int Column, SKRectI Rect)> CellRects(int width, int height, StoryGridPreset p)
    {
        int innerW = width - 2 * p.Margin - (p.Columns - 1) * p.Gutter;
        int innerH = height - 2 * p.Margin - (p.Rows - 1) * p.Gutter;
        if (innerW < p.Columns || innerH < p.Rows)
            throw new InvalidOperationException("Grid margin or gutter leaves no room for the requested cells.");
        var result = new List<(int, int, SKRectI)>();
        for (int row = 0; row < p.Rows; row++)
            for (int col = 0; col < p.Columns; col++)
            {
                int left = p.Margin + col * p.Gutter + col * innerW / p.Columns;
                int right = p.Margin + col * p.Gutter + (col + 1) * innerW / p.Columns;
                int top = p.Margin + row * p.Gutter + row * innerH / p.Rows;
                int bottom = p.Margin + row * p.Gutter + (row + 1) * innerH / p.Rows;
                result.Add((row, col, new SKRectI(left, top, right, bottom)));
            }
        return result;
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
