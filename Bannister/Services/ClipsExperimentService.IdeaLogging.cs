using System.Text;
using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public static string ExperimentIdeaCategory(string track) => "Video experiments · " + VideoExperimentTracks.Label(track);
    private static string IdeaSection(ClipsExperimentItem item) => item.Status switch {
        ClipsExperimentItemStatus.Running => "Currently Running",
        ClipsExperimentItemStatus.Completed => "Completed",
        ClipsExperimentItemStatus.NotRelevant => "Not relevant",
        ClipsExperimentItemStatus.Queued => item.QueuePlacement == ClipsExperimentQueuePlacement.UpNext ? "Up Next" : "Do Eventually",
        _ => "Not Yet Run"
    };

    // Caller owns a primary-only write transaction. Never automatically backfill old unlinked rows.
    private static void SyncExperimentIdea(SQLiteConnection db, ClipsExperimentItem item, bool create)
    {
        var stored = db.Find<ClipsExperimentItem>(item.Id);
        if (stored == null || stored.IsDuplicate || (!create && !stored.IdeaId.HasValue)) return;
        item.IdeaId = stored.IdeaId;
        var parent = db.Find<ClipsExperiment>(stored.ExperimentId) ?? throw new InvalidOperationException("The experiment's track is missing.");
        var text = new StringBuilder();
        text.AppendLine($"Video Experiments · {VideoExperimentTracks.Label(parent.Track)} · VE-EXP{stored.Id}");
        text.AppendLine($"Created: {stored.CreatedDate:yyyy-MM-dd HH:mm} · Section: {IdeaSection(stored)}");
        text.AppendLine("\nOrdered steps:");
        var steps = StepTexts(stored.Description);
        text.AppendLine(steps.Count == 0 ? "None yet." : string.Join("\n", steps.Select((s, n) => $"{n + 1}. {s}")));
        text.AppendLine("\nPrompts:");
        var prompts = db.Table<ClipsExperimentPrompt>().Where(p => p.ExperimentItemId == stored.Id).ToList();
        var real = prompts.Where(p => !p.IsMigrationMarker).OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToList();
        if (real.Count > 0) foreach (var prompt in real) text.AppendLine($"{prompt.Title}\nStep: {prompt.StepText}\n{prompt.PromptText}\n");
        else text.AppendLine(prompts.Any(p => p.IsMigrationMarker) ? "None." : stored.Prompts);
        if (!string.IsNullOrWhiteSpace(stored.JarvisReason)) text.AppendLine("\nJarvis reason: " + stored.JarvisReason);
        if (stored.NotRelevantOn is { } marked) text.AppendLine($"\nMarked not relevant on {marked:yyyy-MM-dd}");
        item.IdeaId = IdeaLoggerService.SaveLinkedArtifact(db, stored.IdeaId, stored.Username, stored.Title,
            text.ToString(), ExperimentIdeaCategory(parent.Track), stored.CreatedDate, !string.IsNullOrWhiteSpace(stored.JarvisReason));
        db.Execute("UPDATE ClipsExperimentItem SET IdeaId = ? WHERE Id = ?", item.IdeaId, item.Id);
    }

    public sealed record IdeaBackfillPreview(int Pending, int Skipped);
    public sealed record IdeaBackfillResult(int Created, int Skipped, int Failed);
    public async Task<IdeaBackfillPreview> PreviewIdeaBackfillAsync(string username, string track)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Log existing experiments on your primary device.");
        await InitAsync(); VideoExperimentTracks.Validate(track);
        var conn = await _db.GetConnectionAsync();
        var items = await conn.QueryAsync<ClipsExperimentItem>("SELECT i.* FROM ClipsExperimentItem i JOIN ClipsExperiment e ON e.Id = i.ExperimentId WHERE i.Username = ? AND e.Track = ?", username, track);
        return new(items.Count(i => !i.IsDuplicate && !i.IdeaId.HasValue), items.Count(i => i.IsDuplicate || i.IdeaId.HasValue));
    }

    public async Task<IdeaBackfillResult> BackfillIdeasAsync(string username, string track)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Log existing experiments on your primary device.");
        await InitAsync(); VideoExperimentTracks.Validate(track);
        var conn = await _db.GetConnectionAsync();
        var items = await conn.QueryAsync<ClipsExperimentItem>("SELECT i.* FROM ClipsExperimentItem i JOIN ClipsExperiment e ON e.Id = i.ExperimentId WHERE i.Username = ? AND e.Track = ?", username, track);
        int created = 0, skipped = 0, failed = 0;
        foreach (var row in items) {
            try {
                bool added = false;
                await conn.RunInTransactionAsync(db => {
                    var item = db.Find<ClipsExperimentItem>(row.Id);
                    if (item == null || item.IsDuplicate || item.IdeaId.HasValue) return;
                    SyncExperimentIdea(db, item, create: true); added = true;
                });
                if (added) created++; else skipped++;
            }
            catch (Exception ex) { failed++; System.Diagnostics.Debug.WriteLine($"[Video Experiments] Idea backfill failed for {row.Id}: {ex.GetType().Name}"); }
        }
        using var notification = ObserveWrite("item", track: track);
        return new(created, skipped, failed);
    }
}
