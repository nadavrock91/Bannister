using Bannister.Models;
using System.Text.RegularExpressions;
using SQLite;
using System.Text.Json;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public const double ViralOutlierMedianMultiplier = 3d;

    private readonly DatabaseService _db;
    private readonly CompanionService? _companions;
    private readonly ContextDataLinkService? _contextLinks;
    private readonly PrivacyModeService? _privacy;
    private bool _initialized;
    // In-memory notifications only: view caches can discard hidden snapshots after a write.
    public sealed record DataChange(string Kind, int? ExperimentId = null, string? Track = null, int? ItemId = null, ClipsPostPlatformData? Metrics = null, ClipsPost? Post = null);
    public event Action<DataChange>? DataChanged;
    private IDisposable ObserveWrite(string kind, Func<int?>? parent = null, string? track = null, int? itemId = null) =>
        new WriteNotification(() => DataChanged?.Invoke(new(kind, parent?.Invoke(), track, itemId)));
    private sealed class WriteNotification(Action notify) : IDisposable
    {
        public void Dispose() => notify();
    }

    public ClipsExperimentService(DatabaseService db, CompanionService? companions = null,
        ContextDataLinkService? contextLinks = null, PrivacyModeService? privacy = null)
    { _db = db; _companions = companions; _contextLinks = contextLinks; _privacy = privacy; }
    public bool IsReadOnly => _db.IsReadOnly;

    public async Task InitAsync()
    {
        if (_initialized) return;
        if (_db.IsReadOnly) { _initialized = true; return; }
        var conn = await _db.GetConnectionAsync();
        await conn.CreateTableAsync<ClipsExperiment>();
        await conn.CreateTableAsync<ClipsPost>();
        try { await conn.ExecuteAsync("ALTER TABLE ClipsPost ADD COLUMN ExperimentItemId INTEGER"); } catch { }
        await conn.CreateTableAsync<ClipsDataPoint>();
        await conn.CreateTableAsync<ClipsSuspectedCorrelation>();
        await conn.CreateTableAsync<ClipsExperimentItem>();
        await conn.CreateTableAsync<IdeaItem>();
        await conn.CreateTableAsync<IdeaCategoryClassification>();
        await conn.CreateTableAsync<VideoExperimentIdeaSession>();
        await conn.ExecuteAsync("UPDATE ClipsExperimentItem SET IsDuplicate = 0 WHERE IsDuplicate IS NULL");
        await conn.CreateTableAsync<ClipsExperimentPrompt>();
        await conn.ExecuteAsync("UPDATE clips_experiment_prompts SET SortOrder = 0 WHERE SortOrder IS NULL");
        await conn.ExecuteAsync("UPDATE clips_experiment_prompts SET IsMigrationMarker = 0 WHERE IsMigrationMarker IS NULL");
        await conn.CreateTableAsync<ClipsExperimentQueueSettings>();
        await conn.CreateTableAsync<ClipsExperimentPlatform>();
        await conn.CreateTableAsync<ClipsPostPlatformData>();
        await CreateFoundationSchemaAsync(conn);
        try { await conn.ExecuteAsync("ALTER TABLE ClipsExperimentItem ADD COLUMN StartDate TEXT"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE ClipsExperimentItem ADD COLUMN EndDate TEXT"); } catch { }
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentItem " +
                "ADD COLUMN Status TEXT NOT NULL DEFAULT ''");
        }
        catch { }
        await conn.ExecuteAsync("UPDATE ClipsExperimentItem SET Status = '' WHERE Status IS NULL");
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentItem " +
                "ADD COLUMN Mode TEXT NOT NULL DEFAULT ''");
        }
        catch { }
        await conn.ExecuteAsync("UPDATE ClipsExperimentItem SET Mode = '' WHERE Mode IS NULL");
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentItem " +
                "ADD COLUMN Prompts TEXT NOT NULL DEFAULT ''");
        }
        catch { }
        await conn.ExecuteAsync("UPDATE ClipsExperimentItem SET Prompts = '' WHERE Prompts IS NULL");
        try { await conn.ExecuteAsync("ALTER TABLE ClipsExperimentItem ADD COLUMN SortOrder INTEGER NOT NULL DEFAULT 0"); } catch { }
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentItem " +
                "ADD COLUMN IsQueued INTEGER NOT NULL DEFAULT 0");
        }
        catch { }
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentItem " +
                "ADD COLUMN IsExplicitlyNotYetRun INTEGER NOT NULL DEFAULT 0");
        }
        catch { }
        await conn.ExecuteAsync(
            "UPDATE ClipsExperimentItem SET IsExplicitlyNotYetRun = 0 " +
            "WHERE IsExplicitlyNotYetRun IS NULL");
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentItem " +
                "ADD COLUMN QueuePlacement TEXT NOT NULL DEFAULT ''");
        }
        catch { }
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentItem " +
                "ADD COLUMN IsQueueParked INTEGER NOT NULL DEFAULT 0");
        }
        catch { }
        await conn.ExecuteAsync(
            "UPDATE ClipsExperimentItem SET QueuePlacement = '' WHERE QueuePlacement IS NULL");
        await conn.ExecuteAsync(
            "UPDATE ClipsExperimentItem SET IsQueueParked = 0 WHERE IsQueueParked IS NULL");
        try
        {
            await conn.ExecuteAsync(
                "ALTER TABLE ClipsExperimentQueueSettings " +
                "ADD COLUMN LastExperimentMode TEXT NOT NULL DEFAULT ''");
        }
        catch { }
        await conn.ExecuteAsync(
            "UPDATE ClipsExperimentQueueSettings SET LastExperimentMode = '' " +
            "WHERE LastExperimentMode IS NULL");
        await conn.CreateTableAsync<VideoExperimentQueueSettings>();
        await conn.ExecuteAsync("UPDATE ClipsExperiment SET Track = ? WHERE Track IS NULL OR Track = ''", VideoExperimentTracks.VisualStories);
        await conn.ExecuteAsync("UPDATE ClipsExperimentItem SET Number = Id WHERE Number IS NULL OR Number <= 0");
        foreach (var legacy in await conn.Table<ClipsExperimentQueueSettings>().ToListAsync())
        {
            string key = QueueKey(legacy.Username, VideoExperimentTracks.VisualStories);
            if (await conn.FindAsync<VideoExperimentQueueSettings>(key) == null)
                await conn.InsertAsync(new VideoExperimentQueueSettings { Key = key, Username = legacy.Username,
                    Track = VideoExperimentTracks.VisualStories, SettingsJson = JsonSerializer.Serialize(legacy) });
        }
        await MigrateExperimentItemStatusesAsync(conn);
        _initialized = true;
    }

    public async Task<bool> HasTrackSchemaAsync()
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        // Inspect secondary snapshots without ever repairing or creating schema.
        return await HasFoundationSchemaAsync() && await HasMetricColumnsAsync(conn) &&
            (await conn.GetTableInfoAsync("ClipsPost")).Any(c => c.Name == "VideoLengthSeconds") &&
            (await conn.GetTableInfoAsync("ClipsDataPoint")).Any(c => c.Name == "MigratedPointId") &&
            (await conn.GetTableInfoAsync("ClipsDataPoint")).Any(c => c.Name == "MigratedGameId") &&
            (await conn.GetTableInfoAsync("ClipsDataPoint")).Any(c => c.Name == "MigratedAtUtc") &&
            (await conn.GetTableInfoAsync("video_experiment_correlations")).Any(c => c.Name == "LastCounterUpdateUtc") &&
            (await conn.GetTableInfoAsync("ClipsExperiment")).Any(c => c.Name == "Track") &&
            (await conn.GetTableInfoAsync("ClipsExperimentItem")).Any(c => c.Name == "Number") &&
            (await conn.GetTableInfoAsync("ClipsExperimentItem")).Any(c => c.Name == "IdeaId") &&
            (await conn.GetTableInfoAsync("ClipsExperimentItem")).Any(c => c.Name == "NotRelevantOn") &&
            (await conn.GetTableInfoAsync("ClipsExperimentItem")).Any(c => c.Name == "JarvisReason") &&
            await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='video_experiment_idea_sessions'") == 1 &&
            (await conn.GetTableInfoAsync("ClipsExperimentItem")).Any(c => c.Name == "IsDuplicate") &&
            await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='video_experiment_queue_settings'") == 1;
    }

    private static string QueueKey(string username, string track) =>
        JsonSerializer.Serialize(new[] { username, VideoExperimentTracks.Validate(track) });

    private static async Task MigrateExperimentItemStatusesAsync(SQLite.ISQLiteAsyncConnection conn)
    {
        var emptyStatus = "";
        var allItems = await conn.Table<ClipsExperimentItem>().ToListAsync();
        if (!allItems.Any(item => item.Status == emptyStatus)) return;

        var today = DateTime.Today;
        var changed = new List<ClipsExperimentItem>();
        foreach (var group in allItems.GroupBy(item => (item.Username, item.ExperimentId)))
        {
            var ordered = group
                .OrderByDescending(item =>
                    !item.IsExplicitlyNotYetRun &&
                    (item.StartDate.HasValue || item.EndDate.HasValue))
                .ThenBy(item => item.SortOrder)
                .ThenByDescending(item => item.StartDate ?? item.EndDate)
                .ThenByDescending(item => item.CreatedDate)
                .ToList();
            var alreadyHasRunning = ordered.Any(item =>
                item.Status == ClipsExperimentItemStatus.Running);
            var oldActive = alreadyHasRunning
                ? null
                : ordered.FirstOrDefault(item =>
                    item.Status == emptyStatus &&
                    !item.IsRun &&
                    !item.IsQueued &&
                    !item.IsExplicitlyNotYetRun &&
                    item.StartDate.HasValue &&
                    item.EndDate.HasValue &&
                    item.StartDate.Value.Date <= today &&
                    item.EndDate.Value.Date >= today);

            foreach (var item in ordered.Where(item => item.Status == emptyStatus))
            {
                item.Status = !item.IsRun && item.IsQueued
                    ? ClipsExperimentItemStatus.Queued
                    : item.Id == oldActive?.Id
                        ? ClipsExperimentItemStatus.Running
                        : !item.IsExplicitlyNotYetRun &&
                          (item.IsRun ||
                           (!item.IsQueued && item.EndDate.HasValue &&
                            item.EndDate.Value.Date < today))
                            ? ClipsExperimentItemStatus.Completed
                            : ClipsExperimentItemStatus.NotYetRun;
                changed.Add(item);
            }
        }

        if (changed.Count == 0) return;
        await conn.RunInTransactionAsync(db =>
        {
            foreach (var item in changed)
                db.Update(item);
        });
    }

    public async Task<ClipsExperiment?> GetActiveExperimentAsync(string track = VideoExperimentTracks.VisualStories)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<ClipsExperiment>()
            .Where(e => !e.IsArchived && e.Track == track)
            .OrderByDescending(e => e.CreatedDate)
            .FirstOrDefaultAsync();
    }

    public async Task<List<ClipsExperiment>> GetAllExperimentsAsync(string track = VideoExperimentTracks.VisualStories)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<ClipsExperiment>()
            .Where(e => e.Track == track)
            .OrderByDescending(e => e.CreatedDate)
            .ToListAsync();
    }

    public async Task SaveExperimentAsync(ClipsExperiment experiment)
    {
        using var notification = ObserveWrite("root", () => experiment.Id, track: experiment.Track);
        VideoExperimentTracks.Validate(experiment.Track);
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (experiment.Id == 0)
            await conn.InsertAsync(experiment);
        else
            await conn.UpdateAsync(experiment);
    }

    public async Task<List<ClipsPost>> GetPostsAsync(int experimentId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<ClipsPost>()
            .Where(p => p.ExperimentId == experimentId)
            .OrderByDescending(p => p.PostedDate)
            .ToListAsync();
    }

    public async Task SavePostAsync(ClipsPost post)
    {
        using var notification = ObserveWrite("post", () => post.ExperimentId);
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Posts are read-only on this device.");
        if (post.VideoLengthSeconds < 0) throw new ArgumentOutOfRangeException(nameof(post.VideoLengthSeconds));
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (post.ExperimentItemId is int itemId)
        {
            var item = await conn.FindAsync<ClipsExperimentItem>(itemId);
            if (item == null || item.IsDuplicate || item.ExperimentId != post.ExperimentId)
                throw new InvalidOperationException("Choose an experiment from this track.");
        }
        if (post.Id == 0)
            await conn.InsertAsync(post);
        else
            await conn.UpdateAsync(post);
    }

    public async Task<List<ClipsPost>> GetPostsByExperimentAsync(int experimentItemId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<ClipsPost>()
            .Where(post => post.ExperimentItemId == experimentItemId)
            .OrderByDescending(post => post.PostedDate)
            .ToListAsync();
    }

    public async Task DeletePostAsync(int id)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var post = await conn.FindAsync<ClipsPost>(id);
        using var notification = ObserveWrite("post", () => post?.ExperimentId);
        if (post != null)
            await conn.DeleteAsync(post);
    }

    public async Task<List<ClipsSuspectedCorrelation>> GetCorrelationsAsync(string username, int experimentId)
    {
        if (!await HasTrackSchemaAsync())
            throw new InvalidOperationException("Video Experiments needs a fresh sync from your primary device.");
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<ClipsSuspectedCorrelation>()
            .Where(row => row.Username == username && row.ExperimentId == experimentId)
            .OrderByDescending(row => row.UpdatedAtUtc).ThenByDescending(row => row.Id).ToListAsync();
    }

    public async Task<ClipsSuspectedCorrelation> SaveCorrelationTextAsync(string username, int experimentId, int id, string text)
    {
        using var notification = ObserveWrite("correlation", () => experimentId);
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Suspected correlations are read-only on this device.");
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Enter a suspicion.", nameof(text));
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        ClipsSuspectedCorrelation saved = null!;
        await conn.RunInTransactionAsync(db =>
        {
            if (db.Find<ClipsExperiment>(experimentId) == null)
                throw new InvalidOperationException("The experiment no longer exists.");
            var row = id == 0 ? new ClipsSuspectedCorrelation { Username = username, ExperimentId = experimentId } :
                FindCorrelation(db, username, experimentId, id);
            row.Text = text.ReplaceLineEndings("\n").Trim();
            row.UpdatedAtUtc = DateTime.UtcNow;
            if (id == 0) db.Insert(row); else db.Update(row);
            saved = row;
        });
        return saved;
    }

    private static ClipsSuspectedCorrelation FindCorrelation(SQLiteConnection db, string username, int experimentId, int id)
    {
        var row = db.Find<ClipsSuspectedCorrelation>(id);
        if (row == null || row.Username != username || row.ExperimentId != experimentId)
            throw new InvalidOperationException("The suspicion no longer exists in this track.");
        return row;
    }

    public async Task<ClipsSuspectedCorrelation> UpdateCorrelationCounterAsync(string username, int experimentId, int id,
        bool happened, int value, bool adjust = false)
    {
        using var notification = ObserveWrite("correlation", () => experimentId);
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Counters are read-only on this device.");
        if (adjust ? value is not (-1 or 1) : value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        ClipsSuspectedCorrelation saved = null!;
        await conn.RunInTransactionAsync(db =>
        {
            var row = FindCorrelation(db, username, experimentId, id);
            int current = happened ? row.Happened : row.DidNotHappen;
            int updated = adjust ? (int)Math.Clamp((long)current + value, 0, int.MaxValue) : value;
            if (happened) row.Happened = updated; else row.DidNotHappen = updated;
            row.LastCounterUpdateUtc = row.UpdatedAtUtc = DateTime.UtcNow;
            db.Update(row);
            saved = row;
        });
        return saved;
    }

    public async Task DeleteCorrelationAsync(string username, int experimentId, int id)
    {
        using var notification = ObserveWrite("correlation", () => experimentId);
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Suspected correlations are read-only on this device.");
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db => db.Delete(FindCorrelation(db, username, experimentId, id)));
    }

    public async Task<List<CompanionDataPoint>> GetDataPointsAsync(string username, int experimentId)
    {
        var game = await GetContextGameIdAsync(username, experimentId);
        return game == null ? [] : await ContextLinks.ReadGamePointsAsync(username, game,
            (_privacy ?? new PrivacyModeService()).GetDisplayMode(username));
    }

    public async Task<List<ClipsExperimentItem>> GetExperimentItemsAsync(string username, int experimentId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var items = await conn.Table<ClipsExperimentItem>()
            .Where(item => item.Username == username && item.ExperimentId == experimentId)
            .ToListAsync();
        return OrderExperimentItems(items);
    }

    public static List<string> StepTexts(string description)
    {
        string normalized = (description ?? "").ReplaceLineEndings("\n");
        var steps = normalized.Split('\n')
            .Select(line => Regex.Match(line, @"^\s*\d+[.)]\s*(.+?)\s*$"))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value.Trim()).ToList();
        if (steps.Count == 0 && normalized.Trim().Length > 0) steps.Add(normalized.Trim());
        return steps;
    }

    private static List<ClipsExperimentPrompt> LegacyPrompts(ClipsExperimentItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Prompts)) return [];
        string text = item.Prompts.ReplaceLineEndings("\n");
        string[] blocks = Regex.Split(text, @"\n[ \t]*\n+");
        bool safeToSplit = blocks.Length > 1 && blocks.All(block =>
        {
            string first = block.Split('\n')[0].Trim();
            return first.Length is >= 8 and <= 120 && !first.EndsWith('.') &&
                block.Contains('\n');
        });
        if (!safeToSplit) blocks = [text];
        return blocks.Select((block, index) => new ClipsExperimentPrompt
        {
            ExperimentItemId = item.Id, Username = item.Username,
            Title = block.Split('\n')[0].Trim(), PromptText = block,
            SortOrder = index
        }).ToList();
    }

    private async Task EnsurePromptsMigratedAsync(ClipsExperimentItem item)
    {
        if (_db.IsReadOnly || item.Id == 0) return;
        var conn = await _db.GetConnectionAsync();
        int itemId = item.Id;
        var marker = await conn.Table<ClipsExperimentPrompt>()
            .Where(prompt => prompt.ExperimentItemId == itemId && prompt.IsMigrationMarker)
            .FirstOrDefaultAsync();
        if (marker != null) return;
        var legacy = LegacyPrompts(item);
        await conn.RunInTransactionAsync(db =>
        {
            foreach (var prompt in legacy) db.Insert(prompt);
            db.Insert(new ClipsExperimentPrompt
            {
                ExperimentItemId = item.Id, Username = item.Username,
                IsMigrationMarker = true
            });
        });
    }

    public async Task<List<ClipsExperimentPrompt>> GetPromptsAsync(ClipsExperimentItem item)
    {
        await InitAsync();
        if (!_db.IsReadOnly) await EnsurePromptsMigratedAsync(item);
        var conn = await _db.GetConnectionAsync();
        try
        {
            int itemId = item.Id;
            var rows = await conn.Table<ClipsExperimentPrompt>()
                .Where(prompt => prompt.ExperimentItemId == itemId)
                .OrderBy(prompt => prompt.SortOrder).ToListAsync();
            if (_db.IsReadOnly && rows.Count == 0) return LegacyPrompts(item);
            return rows.Where(prompt => !prompt.IsMigrationMarker).ToList();
        }
        catch (SQLiteException ex) when (_db.IsReadOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        {
            return LegacyPrompts(item);
        }
    }

    /// <summary>Loads only this parent's prompts in one read, preserving legacy migration semantics.</summary>
    public async Task<Dictionary<int, List<ClipsExperimentPrompt>>> GetPromptsForExperimentAsync(
        string username, int experimentId, IReadOnlyList<ClipsExperimentItem> items,
        CancellationToken cancellationToken = default)
    {
        await InitAsync(); cancellationToken.ThrowIfCancellationRequested();
        var scoped = items.Where(i => i.Username == username && i.ExperimentId == experimentId).ToList();
        var conn = await _db.GetConnectionAsync();
        List<ClipsExperimentPrompt> rows;
        try {
            rows = await conn.QueryAsync<ClipsExperimentPrompt>(
                "SELECT p.* FROM clips_experiment_prompts p JOIN ClipsExperimentItem i ON i.Id = p.ExperimentItemId " +
                "WHERE i.Username = ? AND i.ExperimentId = ?", username, experimentId);
        }
        catch (SQLiteException ex) when (IsReadOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        { return scoped.ToDictionary(i => i.Id, LegacyPrompts); }
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsReadOnly)
        {
            var marked = rows.Where(p => p.IsMigrationMarker).Select(p => p.ExperimentItemId).ToHashSet();
            var missing = scoped.Where(i => !marked.Contains(i.Id)).ToList();
            if (missing.Count > 0) {
                await conn.RunInTransactionAsync(db => {
                    foreach (var item in missing) {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (db.ExecuteScalar<int>("SELECT COUNT(*) FROM clips_experiment_prompts WHERE ExperimentItemId = ? AND IsMigrationMarker = 1", item.Id) > 0) continue;
                        foreach (var legacy in LegacyPrompts(item)) { db.Insert(legacy); rows.Add(legacy); }
                        var marker = new ClipsExperimentPrompt { ExperimentItemId = item.Id, Username = item.Username, IsMigrationMarker = true };
                        db.Insert(marker); rows.Add(marker);
                    }
                });
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => {
            var byItem = rows.GroupBy(p => p.ExperimentItemId).ToDictionary(g => g.Key, g => g.ToList());
            return scoped.ToDictionary(i => i.Id, i => byItem.TryGetValue(i.Id, out var found)
                ? found.Where(p => !p.IsMigrationMarker).OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToList()
                : IsReadOnly ? LegacyPrompts(i) : new List<ClipsExperimentPrompt>());
        }, cancellationToken);
    }

    public async Task SavePromptAsync(ClipsExperimentPrompt prompt)
    {
        using var notification = ObserveWrite("prompt", itemId: prompt.ExperimentItemId);
        if (_db.IsReadOnly) throw new ReadOnlyDatabaseException("Experiment prompts are read-only on this device.");
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db => {
            if (prompt.Id == 0) db.Insert(prompt); else db.Update(prompt);
            if (db.Find<ClipsExperimentItem>(prompt.ExperimentItemId) is { } item) SyncExperimentIdea(db, item, create: false);
        });
    }

    public async Task DeletePromptAsync(ClipsExperimentPrompt prompt)
    {
        using var notification = ObserveWrite("prompt", itemId: prompt.ExperimentItemId);
        if (_db.IsReadOnly) throw new ReadOnlyDatabaseException("Experiment prompts are read-only on this device.");
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db => {
            db.Delete(prompt);
            if (db.Find<ClipsExperimentItem>(prompt.ExperimentItemId) is { } item) SyncExperimentIdea(db, item, create: false);
        });
    }

    private async Task ReconcilePromptStepsAsync(ClipsExperimentItem item)
    {
        var valid = StepTexts(item.Description).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var prompt in await GetPromptsAsync(item))
        {
            if (string.IsNullOrWhiteSpace(prompt.StepText) || valid.Contains(prompt.StepText)) continue;
            prompt.StepText = "";
            await SavePromptAsync(prompt);
        }
    }

    public async Task<ClipsExperimentQueueSettings> GetQueueSettingsAsync(string username,
        string track = VideoExperimentTracks.VisualStories)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var row = await conn.FindAsync<VideoExperimentQueueSettings>(QueueKey(username, track));
        return row == null ? new ClipsExperimentQueueSettings { Username = username } :
            JsonSerializer.Deserialize<ClipsExperimentQueueSettings>(row.SettingsJson)
                ?? new ClipsExperimentQueueSettings { Username = username };
    }

    public async Task SaveQueueSettingsAsync(ClipsExperimentQueueSettings settings,
        string track = VideoExperimentTracks.VisualStories)
    {
        using var notification = ObserveWrite("queue", track: track);
        await InitAsync();
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Video Experiments is read-only on this device.");
        var conn = await _db.GetConnectionAsync();
        await conn.InsertOrReplaceAsync(new VideoExperimentQueueSettings {
            Key = QueueKey(settings.Username, track), Username = settings.Username, Track = track,
            SettingsJson = JsonSerializer.Serialize(settings) });
    }

    public async Task<ClipsExperimentItem?> GetActiveExperimentItemAsync(string username, int experimentId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var runningStatus = ClipsExperimentItemStatus.Running;
        return await conn.Table<ClipsExperimentItem>()
            .Where(item =>
                item.Username == username &&
                item.ExperimentId == experimentId &&
                item.Status == runningStatus && !item.IsDuplicate)
            .OrderBy(item => item.SortOrder)
            .FirstOrDefaultAsync();
    }

    public async Task<List<ClipsExperimentItem>> GetUnrunExperimentItemsAsync(string username, int experimentId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var notYetRunStatus = ClipsExperimentItemStatus.NotYetRun;
        var items = await conn.Table<ClipsExperimentItem>()
            .Where(item =>
                item.Username == username &&
                item.ExperimentId == experimentId &&
                item.Status == notYetRunStatus && !item.IsDuplicate)
            .ToListAsync();
        return OrderExperimentItems(items);
    }

    public async Task<List<ClipsExperimentItem>> GetQueuedExperimentItemsAsync(string username, int experimentId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var queuedStatus = ClipsExperimentItemStatus.Queued;
        var items = await conn.Table<ClipsExperimentItem>()
            .Where(item =>
                item.Username == username &&
                item.ExperimentId == experimentId &&
                item.Status == queuedStatus && !item.IsDuplicate)
            .ToListAsync();
        return items
            .OrderBy(item => item.SortOrder)
            .ThenByDescending(item => item.StartDate ?? item.EndDate)
            .ThenByDescending(item => item.CreatedDate)
            .ToList();
    }

    // Reading a queue must never move or rewrite any experiment, including on a secondary.
    public async Task<(List<ClipsExperimentItem> UpNext, List<ClipsExperimentItem> Eventually)>
        BalanceQueueAsync(string username, int experimentId, int? upNextLimit)
    {
        var queued = await GetQueuedExperimentItemsAsync(username, experimentId);
        foreach (var item in queued.Where(i => string.IsNullOrEmpty(i.QueuePlacement)))
            item.QueuePlacement = ClipsExperimentQueuePlacement.UpNext; // legacy display fallback only
        return (queued.Where(i => i.QueuePlacement != ClipsExperimentQueuePlacement.Eventually).ToList(),
            queued.Where(i => i.QueuePlacement == ClipsExperimentQueuePlacement.Eventually).ToList());
    }

    public async Task PlaceInQueueAsync(ClipsExperimentItem item, string username, int experimentId,
        int? upNextLimit, string placement, bool parked, bool atTopOfEventually = false, UpNextConsent? consent = null)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Move experiments on your primary device.");
        if (placement is not (ClipsExperimentQueuePlacement.UpNext or ClipsExperimentQueuePlacement.Eventually))
            throw new ArgumentException("Choose Up Next or Do Eventually.");
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var parent = await conn.FindAsync<ClipsExperiment>(experimentId)
            ?? throw new InvalidOperationException("The track's series was removed.");
        if (item.Id != 0) {
            await ReorganizeExperimentsAsync(username, experimentId, parent.Track,
                [new(item.Id, placement == ClipsExperimentQueuePlacement.UpNext ? "upNext" : "doEventually", atTopOfEventually ? 1 : int.MaxValue)],
                manualMove: true, consent: consent);
            return;
        }
        int? limit = (await GetQueueSettingsAsync(username, parent.Track)).ActiveLimit(DateTime.Today.DayOfWeek);
        using var notification = ObserveWrite("item", () => experimentId);
        await conn.RunInTransactionAsync(db => {
            var queued = db.Table<ClipsExperimentItem>().Where(i => i.Username == username && i.ExperimentId == experimentId &&
                i.Status == ClipsExperimentItemStatus.Queued && !i.IsDuplicate).ToList().OrderBy(i => i.SortOrder).ToList();
            var upNext = queued.Where(i => i.QueuePlacement != ClipsExperimentQueuePlacement.Eventually).ToList();
            var eventually = queued.Where(i => i.QueuePlacement == ClipsExperimentQueuePlacement.Eventually).ToList();
            int previousCount = upNext.Count;
            item.Username = username; item.ExperimentId = experimentId; item.Status = ClipsExperimentItemStatus.Queued;
            item.QueuePlacement = placement; item.IsQueued = true; item.IsRun = false; item.IsDuplicate = false;
            item.IsExplicitlyNotYetRun = false; item.IsQueueParked = parked;
            if (placement == ClipsExperimentQueuePlacement.UpNext) upNext.Add(item);
            else if (atTopOfEventually) eventually.Insert(0, item); else eventually.Add(item);
            ApplyUpNextPolicy(upNext, eventually, previousCount, limit, consent);
            InsertNumberedItem(db, item);
            NormalizeQueueList(upNext, ClipsExperimentQueuePlacement.UpNext);
            NormalizeQueueList(eventually, ClipsExperimentQueuePlacement.Eventually);
            foreach (var row in upNext.Concat(eventually)) db.Update(row);
            SyncExperimentIdea(db, item, create: true);
        });
    }

    public async Task SaveQueueListOrderAsync(IReadOnlyList<ClipsExperimentItem> items, string placement) =>
        await SaveLineupOrderAsync(items, placement);

    public async Task SaveLineupOrderAsync(IReadOnlyList<ClipsExperimentItem> items, string? placement = null)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Reorder experiments on your primary device.");
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        using var notification = ObserveWrite("item", () => items.FirstOrDefault()?.ExperimentId);
        await conn.RunInTransactionAsync(db => {
            var fresh = items.Select(item => {
                var stored = db.Find<ClipsExperimentItem>(item.Id);
                if (stored == null || stored.Username != item.Username || stored.ExperimentId != item.ExperimentId ||
                    !IsLineupExperiment(stored) || stored.Status != item.Status || stored.QueuePlacement != item.QueuePlacement)
                    throw new InvalidOperationException("The lineup changed. Refresh it before reordering; Running and Completed cannot be reordered here.");
                return stored;
            }).ToList();
            for (int n = 0; n < fresh.Count; n++) {
                if (placement != null && fresh[n].QueuePlacement != placement)
                    throw new InvalidOperationException("An experiment moved to another queue. Refresh before reordering.");
                db.Execute("UPDATE ClipsExperimentItem SET SortOrder = ? WHERE Id = ?", n, fresh[n].Id);
            }
        });
    }

    private static bool NormalizeQueueList(
        IReadOnlyList<ClipsExperimentItem> items,
        string placement)
    {
        var changed = false;
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].SortOrder != index)
            {
                items[index].SortOrder = index;
                changed = true;
            }
            if (items[index].QueuePlacement != placement)
            {
                items[index].QueuePlacement = placement;
                changed = true;
            }
        }
        return changed;
    }

    private static List<ClipsExperimentItem> OrderExperimentItems(
        IEnumerable<ClipsExperimentItem> items) =>
        items.OrderBy(item => item.SortOrder)
            .ThenByDescending(item => item.CreatedDate)
            .ToList();

    public async Task SaveExperimentItemAsync(ClipsExperimentItem experimentItem, bool allowStateChange = false)
    {
        using var notification = ObserveWrite("item", () => experimentItem.ExperimentId);
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (_db.IsReadOnly) throw new ReadOnlyDatabaseException("Experiments are read-only on this device.");
        if (experimentItem.Id != 0)
        {
            var original = await conn.FindAsync<ClipsExperimentItem>(experimentItem.Id);
            if (original != null)
            {
                if (!allowStateChange && (original.Status != experimentItem.Status || original.IsDuplicate != experimentItem.IsDuplicate))
                    throw new InvalidOperationException("The experiment's state changed. Refresh before editing it.");
                await EnsurePromptsMigratedAsync(original);
                if (!string.Equals(original.Description, experimentItem.Description, StringComparison.Ordinal))
                    await ReconcilePromptStepsAsync(experimentItem);
            }
        }
        if (string.IsNullOrWhiteSpace(experimentItem.Status))
            experimentItem.Status = ClipsExperimentItemStatus.NotYetRun;
        if (experimentItem.Status is ClipsExperimentItemStatus.Queued or ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.Completed)
            experimentItem.IsDuplicate = false;
        await conn.RunInTransactionAsync(db => {
            var stored = experimentItem.Id > 0 ? db.Find<ClipsExperimentItem>(experimentItem.Id) : null;
            if (experimentItem.Id > 0 && stored == null) throw new InvalidOperationException("The experiment was removed.");
            if (stored != null && !allowStateChange) {
                if (stored.Status != experimentItem.Status || stored.IsDuplicate != experimentItem.IsDuplicate)
                    throw new InvalidOperationException("The experiment's state changed. Refresh before editing it; this save cannot move a Running or Completed experiment.");
                // Field edits must not restore stale queue state or ordering.
                experimentItem.QueuePlacement = stored.QueuePlacement; experimentItem.IsQueueParked = stored.IsQueueParked;
                experimentItem.IsQueued = stored.IsQueued; experimentItem.IsRun = stored.IsRun;
                experimentItem.IsExplicitlyNotYetRun = stored.IsExplicitlyNotYetRun; experimentItem.SortOrder = stored.SortOrder;
            }
            experimentItem.IdeaId = stored?.IdeaId;
            if (stored != null) {
                // Only the lineage API changes these; an older open editor must not erase them.
                experimentItem.ParentExperimentItemId = stored.ParentExperimentItemId;
                experimentItem.RootExperimentItemId = stored.RootExperimentItemId;
                experimentItem.IterationNumber = stored.IterationNumber;
            }
            if (stored != null) experimentItem.JarvisReason = stored.JarvisReason;
            experimentItem.NotRelevantOn = stored?.NotRelevantOn;
            if (experimentItem.Status == ClipsExperimentItemStatus.NotRelevant && stored?.Status != ClipsExperimentItemStatus.NotRelevant)
                experimentItem.NotRelevantOn = DateTime.Now;
            if (experimentItem.Id == 0) InsertNumberedItem(db, experimentItem); else db.Update(experimentItem);
            SyncExperimentIdea(db, experimentItem, create: stored == null || stored.IsDuplicate);
        });
    }

    private static Task InsertNumberedItemAsync(ISQLiteAsyncConnection conn, ClipsExperimentItem item) =>
        conn.RunInTransactionAsync(db => InsertNumberedItem(db, item));

    private static void InsertNumberedItem(SQLiteConnection db, ClipsExperimentItem item)
    {
        var parent = db.Find<ClipsExperiment>(item.ExperimentId)
            ?? throw new InvalidOperationException("The video experiment no longer exists.");
        item.Number = db.ExecuteScalar<int>(
            "SELECT COALESCE(MAX(i.Number), 0) + 1 FROM ClipsExperimentItem i " +
            "JOIN ClipsExperiment e ON e.Id = i.ExperimentId WHERE e.Track = ?", parent.Track);
        db.Insert(item);
    }

    public async Task ApplyRevisedStepsAsync(ClipsExperimentItem item, string description,
        IReadOnlyDictionary<string, string> stepTextChanges)
    {
        using var notification = ObserveWrite("item", () => item.ExperimentId);
        if (_db.IsReadOnly) throw new ReadOnlyDatabaseException(
            "Experiment steps are read-only on this device.");
        await InitAsync();
        await EnsurePromptsMigratedAsync(item);
        var conn = await _db.GetConnectionAsync();
        int itemId = item.Id;
        await conn.RunInTransactionAsync(db =>
        {
            var stored = db.Find<ClipsExperimentItem>(itemId) ?? throw new InvalidOperationException("The experiment was removed.");
            item.IdeaId = stored.IdeaId;
            item.JarvisReason = stored.JarvisReason;
            item.NotRelevantOn = stored.NotRelevantOn;
            var prompts = db.Table<ClipsExperimentPrompt>()
                .Where(prompt => prompt.ExperimentItemId == itemId).ToList();
            foreach (var prompt in prompts)
            {
                if (prompt.IsMigrationMarker ||
                    !stepTextChanges.TryGetValue(prompt.StepText ?? "", out string? revisedText))
                    continue;
                prompt.StepText = revisedText;
                db.Update(prompt);
            }
            stored.Description = description;
            db.Update(stored);
            item.Description = description;
            SyncExperimentIdea(db, stored, create: false);
        });
    }

    public async Task<ClipsExperimentItem> DuplicateExperimentItemAsync(
        ClipsExperimentItem source,
        string newTitle)
    {
        using var notification = ObserveWrite("item", () => source.ExperimentId);
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Duplication is read-only on this device.");
        await InitAsync();
        var title = newTitle.ReplaceLineEndings("\n").Trim();
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("A title is required.", nameof(newTitle));

        var excludedProperties = new HashSet<string>(StringComparer.Ordinal)
        {
            nameof(ClipsExperimentItem.Id),
            nameof(ClipsExperimentItem.Number),
            nameof(ClipsExperimentItem.IdeaId),
            nameof(ClipsExperimentItem.ParentExperimentItemId), nameof(ClipsExperimentItem.RootExperimentItemId), nameof(ClipsExperimentItem.IterationNumber),
            nameof(ClipsExperimentItem.NotRelevantOn),
            nameof(ClipsExperimentItem.IsDuplicate),
            nameof(ClipsExperimentItem.Status),
            nameof(ClipsExperimentItem.IsRun),
            nameof(ClipsExperimentItem.IsQueued),
            nameof(ClipsExperimentItem.IsExplicitlyNotYetRun),
            nameof(ClipsExperimentItem.QueuePlacement),
            nameof(ClipsExperimentItem.IsQueueParked),
            nameof(ClipsExperimentItem.SortOrder),
            nameof(ClipsExperimentItem.CreatedDate),
            nameof(ClipsExperimentItem.StartDate), nameof(ClipsExperimentItem.EndDate)
        };
        var duplicate = new ClipsExperimentItem();
        foreach (var property in typeof(ClipsExperimentItem).GetProperties())
        {
            if (!property.CanRead || !property.CanWrite || excludedProperties.Contains(property.Name))
                continue;
            property.SetValue(duplicate, property.GetValue(source));
        }

        var existingItems = await GetExperimentItemsAsync(source.Username, source.ExperimentId);
        duplicate.Id = 0;
        duplicate.Title = title;
        duplicate.IsDuplicate = true;
        duplicate.IsRun = duplicate.IsQueued = duplicate.IsExplicitlyNotYetRun = false;
        duplicate.Status = ClipsExperimentItemStatus.NotYetRun;
        duplicate.QueuePlacement = "";
        duplicate.IsQueueParked = false;
        duplicate.SortOrder = existingItems.Count == 0
            ? 0
            : existingItems.Max(item => item.SortOrder) + 1;
        duplicate.CreatedDate = DateTime.UtcNow;

        var prompts = await GetPromptsAsync(source);
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            InsertNumberedItem(db, duplicate);
            foreach (var prompt in prompts)
                db.Insert(new ClipsExperimentPrompt { ExperimentItemId = duplicate.Id, Username = duplicate.Username,
                    StepText = prompt.StepText, Title = prompt.Title, PromptText = prompt.PromptText,
                    SortOrder = prompt.SortOrder });
            db.Insert(new ClipsExperimentPrompt { ExperimentItemId = duplicate.Id, Username = duplicate.Username,
                IsMigrationMarker = true });
        });
        return duplicate;
    }

    public async Task DeleteExperimentItemAsync(int id)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Delete experiments on your primary device.");
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        using var notification = ObserveWrite("item");
        await conn.RunInTransactionAsync(db => {
            var item = db.Find<ClipsExperimentItem>(id);
            if (item == null) return;
            if (item.IdeaId is int ideaId && db.Find<IdeaItem>(ideaId) is { } idea) {
                idea.FullIdea += $"\n\nExperiment deleted on {DateTime.Now:yyyy-MM-dd}";
                idea.ModifiedAt = DateTime.Now; db.Update(idea);
            }
            db.Execute("DELETE FROM clips_experiment_prompts WHERE ExperimentItemId = ?", id);
            db.Delete(item);
        });
    }

    public async Task MarkExperimentItemRunAsync(int id)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var experimentItem = await conn.FindAsync<ClipsExperimentItem>(id);
        using var notification = ObserveWrite("item", () => experimentItem?.ExperimentId);
        if (experimentItem == null) return;
        experimentItem.Status = ClipsExperimentItemStatus.Completed;
        experimentItem.IsDuplicate = false;
        await SaveExperimentItemAsync(experimentItem, allowStateChange: true);
    }

    public async Task UnmarkExperimentItemRunAsync(int id)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var experimentItem = await conn.FindAsync<ClipsExperimentItem>(id);
        using var notification = ObserveWrite("item", () => experimentItem?.ExperimentId);
        if (experimentItem == null) return;
        experimentItem.Status = ClipsExperimentItemStatus.NotYetRun;
        await SaveExperimentItemAsync(experimentItem, allowStateChange: true);
    }

    public async Task<List<ClipsExperimentPlatform>> GetPlatformsAsync(int experimentId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<ClipsExperimentPlatform>()
            .Where(p => p.ExperimentId == experimentId)
            .OrderBy(p => p.SortOrder)
            .ToListAsync();
    }

    public async Task SavePlatformAsync(ClipsExperimentPlatform platform)
    {
        using var notification = ObserveWrite("platform", () => platform.ExperimentId);
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (platform.Id == 0)
            await conn.InsertAsync(platform);
        else
            await conn.UpdateAsync(platform);
    }

    public async Task DeletePlatformAsync(int id)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var platform = await conn.FindAsync<ClipsExperimentPlatform>(id);
        using var notification = ObserveWrite("platform", () => platform?.ExperimentId);
        if (platform != null)
            await conn.DeleteAsync(platform);
        var data = await conn.Table<ClipsPostPlatformData>()
            .Where(item => item.PlatformId == id)
            .ToListAsync();
        foreach (var item in data)
            await conn.DeleteAsync(item);
    }

    public async Task<List<ClipsPostPlatformData>> GetPlatformDataForExperimentAsync(int experimentId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (!await HasMetricColumnsAsync(conn)) throw new InvalidOperationException("Video Experiments metrics need a fresh sync from your primary device.");
        return await conn.QueryAsync<ClipsPostPlatformData>(
            "SELECT d.* FROM ClipsPostPlatformData d JOIN ClipsPost p ON p.Id = d.PostId " +
            "JOIN ClipsExperimentPlatform f ON f.Id = d.PlatformId " +
            "WHERE p.ExperimentId = ? AND f.ExperimentId = p.ExperimentId", experimentId);
    }

    public async Task<Dictionary<string, Dictionary<string, (double avg10, double avg20, double avg30, int totalViews, int count)>>>
        GetConceptAveragesByPlatformAsync(
            int experimentId,
            IReadOnlyCollection<int>? includedPostIds = null)
    {
        var posts = await GetPostsAsync(experimentId);
        if (includedPostIds != null)
        {
            var included = includedPostIds.ToHashSet();
            posts = posts.Where(post => included.Contains(post.Id)).ToList();
        }
        var platforms = await GetPlatformsAsync(experimentId);
        var allData = await GetPlatformDataForExperimentAsync(experimentId);

        return await Task.Run(() => CalculateConceptAveragesByPlatform(posts, platforms, allData));
    }

    public static Dictionary<string, Dictionary<string, (double avg10, double avg20, double avg30, int totalViews, int count)>>
        CalculateConceptAveragesByPlatform(IReadOnlyList<ClipsPost> posts, IReadOnlyList<ClipsExperimentPlatform> platforms,
            IReadOnlyList<ClipsPostPlatformData> allData)
    {
        var platformMap = platforms.ToDictionary(platform => platform.Id, platform => platform.Name);
        var dataByPost = allData.GroupBy(data => data.PostId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var raw = new Dictionary<string, Dictionary<string, List<ClipsPostPlatformData>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var post in posts)
        {
            var concept = post.Concept.Trim();
            if (!raw.ContainsKey(concept))
                raw[concept] = new Dictionary<string, List<ClipsPostPlatformData>>(StringComparer.OrdinalIgnoreCase);
            if (!dataByPost.TryGetValue(post.Id, out var postData)) continue;
            foreach (var data in postData)
            {
                if (!platformMap.TryGetValue(data.PlatformId, out var name)) continue;
                if (!raw[concept].ContainsKey(name))
                    raw[concept][name] = new List<ClipsPostPlatformData>();
                raw[concept][name].Add(data);
            }
        }

        var result = new Dictionary<string, Dictionary<string, (double avg10, double avg20, double avg30, int totalViews, int count)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (concept, byPlatform) in raw)
        {
            result[concept] = new Dictionary<string, (double, double, double, int, int)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (platformName, items) in byPlatform)
            {
                result[concept][platformName] = (
                    items.Where(data => data.Retention10s.HasValue).Select(data => data.Retention10s!.Value).DefaultIfEmpty().Average(),
                    items.Where(data => data.Retention20s.HasValue).Select(data => data.Retention20s!.Value).DefaultIfEmpty().Average(),
                    items.Where(data => data.Retention30s.HasValue).Select(data => data.Retention30s!.Value).DefaultIfEmpty().Average(),
                    items.Where(data => data.TotalViews.HasValue).Sum(data => data.TotalViews!.Value),
                    items.Count);
            }
        }

        return result;
    }

    public async Task<List<ClipsExperimentItemStatistics>> GetExperimentItemStatisticsAsync(
        string username,
        int experimentId)
    {
        var experimentItems = await GetExperimentItemsAsync(username, experimentId);
        var posts = await GetPostsAsync(experimentId);
        var platforms = await GetPlatformsAsync(experimentId);
        var allPlatformData = await GetPlatformDataForExperimentAsync(experimentId);

        return await Task.Run(() => CalculateExperimentItemStatistics(experimentItems, posts, platforms, allPlatformData));
    }

    public static List<ClipsExperimentItemStatistics> CalculateExperimentItemStatistics(
        IReadOnlyList<ClipsExperimentItem> experimentItems, IReadOnlyList<ClipsPost> posts,
        IReadOnlyList<ClipsExperimentPlatform> platforms, IReadOnlyList<ClipsPostPlatformData> allPlatformData)
    {
        var postsByItem = posts
            .Where(post => post.ExperimentItemId.HasValue)
            .GroupBy(post => post.ExperimentItemId!.Value)
            .ToDictionary(group => group.Key, group => group.ToList());
        var platformById = platforms.ToDictionary(platform => platform.Id);
        var knownPosts = posts.ToDictionary(p => p.Id);
        var latestMetrics = allPlatformData.Where(d => knownPosts.TryGetValue(d.PostId, out var post) &&
                platformById.TryGetValue(d.PlatformId, out var platform) && post.ExperimentId == platform.ExperimentId)
            .GroupBy(d => (d.PostId, d.PlatformId)).Select(g => g.OrderByDescending(d => d.UpdatedDate).First()).ToList();
        var baselines = latestMetrics.GroupBy(d => d.PlatformId).ToDictionary(g => g.Key, g => new OutlierBaseline(g));
        var dataByPost = latestMetrics
            .GroupBy(data => data.PostId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var result = new List<ClipsExperimentItemStatistics>();
        foreach (var experimentItem in experimentItems
                     .Where(item => postsByItem.ContainsKey(item.Id))
                     .OrderByDescending(item => item.StartDate.HasValue || item.EndDate.HasValue)
                     .ThenByDescending(item => item.StartDate ?? item.EndDate)
                     .ThenByDescending(item => item.CreatedDate))
        {
            var itemPosts = postsByItem[experimentItem.Id].Where(post => post.ExperimentId == experimentItem.ExperimentId).ToList();
            var postById = itemPosts.ToDictionary(post => post.Id);
            var itemData = itemPosts
                .Where(post => dataByPost.ContainsKey(post.Id))
                .SelectMany(post => dataByPost[post.Id])
                .Where(data => platformById.ContainsKey(data.PlatformId))
                .GroupBy(data => (data.PostId, data.PlatformId))
                .Select(group => group.OrderByDescending(data => data.UpdatedDate).First())
                .Where(HasPlatformData)
                .ToList();

            var platformStatistics = new List<ClipsExperimentPlatformStatistics>();
            foreach (var platformGroup in itemData
                         .GroupBy(data => data.PlatformId)
                         .OrderBy(group => platformById[group.Key].SortOrder)
                         .ThenBy(group => platformById[group.Key].Name))
            {
                var platformData = platformGroup.ToList();
                var viewData = platformData.Where(data => data.TotalViews is >= 0).ToList();
                var outliers = !experimentItem.IsDuplicate && viewData.Count >= OutlierMinimumExperimentPosts
                    ? viewData.Select(data => baselines[data.PlatformId].Evaluate(postById[data.PostId], data.TotalViews!.Value))
                        .Where(outlier => outlier != null).Select(outlier => outlier!).OrderByDescending(outlier => outlier.Ratio)
                        .ThenBy(outlier => outlier.Post.Id).ToList()
                    : new List<ClipsExperimentOutlier>();
                var outlierPostIds = outliers.Select(outlier => outlier.Post.Id).ToHashSet();

                platformStatistics.Add(new ClipsExperimentPlatformStatistics(
                    platformById[platformGroup.Key],
                    CalculatePlatformAggregate(platformData),
                    outliers,
                    outliers.Count == 0
                        ? null
                        : CalculatePlatformAggregate(
                            platformData.Where(data => !outlierPostIds.Contains(data.PostId)).ToList())));
            }

            result.Add(new ClipsExperimentItemStatistics(
                experimentItem,
                itemPosts.Count,
                platformStatistics, DatesFromPosts(experimentItem, itemPosts).First, DatesFromPosts(experimentItem, itemPosts).Last,
                GreatestOutlier(platformStatistics, itemData, platforms)));
        }

        return result;
    }

    private static bool HasPlatformData(ClipsPostPlatformData data) => VideoPlatformMetrics.HasAny(data);

    private static ClipsExperimentPlatformAggregate CalculatePlatformAggregate(
        IReadOnlyList<ClipsPostPlatformData> data)
    {
        var views = data
            .Where(item => item.TotalViews.HasValue)
            .Select(item => item.TotalViews!.Value)
            .OrderBy(value => value)
            .ToList();
        return new ClipsExperimentPlatformAggregate(
            data.Select(item => item.PostId).Distinct().Count(),
            views.Count,
            views.Sum(value => (long)value),
            views.Count == 0 ? null : views.Average(),
            views.Count == 0 ? null : Median(views),
            views.Count == 0 ? null : views[0],
            views.Count == 0 ? null : views[^1],
            AverageRecorded(data.Select(item => item.Retention10s)),
            AverageRecorded(data.Select(item => item.Retention20s)),
            AverageRecorded(data.Select(item => item.Retention30s)),
            AverageRecorded(data.Select(item => item.Retention3s)),
            AverageRecorded(data.Select(item => item.Retention60s)),
            AverageRecorded(data.Select(item => (double?)item.AverageWatchSeconds)),
            AverageRecorded(data.Select(item => item.CompletionPercent)),
            AverageRecorded(data.Select(item => (double?)item.Shares)),
            AverageRecorded(data.Select(item => VideoPlatformMetrics.PerThousand(item.Shares, item.TotalViews))),
            AverageRecorded(data.Select(item => (double?)item.FollowersGained)),
            AverageRecorded(data.Select(item => VideoPlatformMetrics.PerThousand(item.FollowersGained, item.TotalViews))));
    }

    private static double? AverageRecorded(IEnumerable<double?> values)
    {
        var recorded = values.Where(value => value.HasValue).Select(value => value!.Value).ToList();
        return recorded.Count == 0 ? null : recorded.Average();
    }

    private static double Median(IReadOnlyList<int> sortedValues)
    {
        var middle = sortedValues.Count / 2;
        return sortedValues.Count % 2 == 1
            ? sortedValues[middle]
            : ((long)sortedValues[middle - 1] + sortedValues[middle]) / 2d;
    }
}

public sealed record ClipsExperimentItemStatistics(
    ClipsExperimentItem Experiment,
    int PostCount,
    IReadOnlyList<ClipsExperimentPlatformStatistics> Platforms, DateTime? FirstPostDate = null, DateTime? LastPostDate = null,
    ClipsExperimentTopOutlier? TopOutlier = null);

public sealed record ClipsExperimentPlatformStatistics(
    ClipsExperimentPlatform Platform,
    ClipsExperimentPlatformAggregate AllPosts,
    IReadOnlyList<ClipsExperimentOutlier> Outliers,
    ClipsExperimentPlatformAggregate? ExcludingOutliers);

public sealed record ClipsExperimentPlatformAggregate(
    int PostsWithData,
    int PostsWithViews,
    long TotalViews,
    double? AverageViews,
    double? MedianViews,
    int? MinimumViews,
    int? MaximumViews,
    double? AverageRetention10s,
    double? AverageRetention20s,
    double? AverageRetention30s, double? AverageRetention3s = null, double? AverageRetention60s = null,
    double? AverageWatchSeconds = null, double? AverageCompletionPercent = null,
    double? AverageShares = null, double? AverageSharesPerThousand = null,
    double? AverageFollowersGained = null, double? AverageFollowersPerThousand = null);

public sealed record ClipsExperimentOutlier(ClipsPost Post, int Views, double? TrackMedian = null, int ComparisonPosts = 0)
{
    public double Ratio => TrackMedian is > 0 ? Views / TrackMedian.Value : 0;
}
