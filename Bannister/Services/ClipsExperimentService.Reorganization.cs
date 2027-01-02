using Bannister.Models;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public sealed record ExperimentMove(int Id, string Section, int Position, string Reason = "");
    public sealed record ReorganizationResult(int Changed, int UpNextOverflow);
    public static bool IsLineupExperiment(ClipsExperimentItem item) => !item.IsDuplicate &&
        item.Status is ClipsExperimentItemStatus.Queued or ClipsExperimentItemStatus.NotYetRun or ClipsExperimentItemStatus.NotRelevant;
    public static string ExperimentSectionCode(ClipsExperimentItem item) => item.IsDuplicate ? "duplicates" : item.Status switch {
        ClipsExperimentItemStatus.Running => "running", ClipsExperimentItemStatus.Completed => "completed",
        ClipsExperimentItemStatus.NotRelevant => "notRelevant",
        ClipsExperimentItemStatus.Queued => item.QueuePlacement == ClipsExperimentQueuePlacement.Eventually ? "doEventually" : "upNext",
        _ => "notYetRun"
    };
    public static string? ValidateMove(ExperimentMove move) => move.Section is not ("upNext" or "doEventually" or "notYetRun" or "notRelevant")
        ? $"Unknown section '{move.Section}'. Choose upNext, doEventually, notYetRun or notRelevant."
        : move.Position < 1 ? "Position must be a whole number starting at 1." : null;

    /// <summary>Atomic track-scoped movement. Bulk operations cannot change Running or Completed.</summary>
    public async Task<ReorganizationResult> ReorganizeExperimentsAsync(string username, int parentId, string track,
        IReadOnlyList<ExperimentMove> changes, bool manualMove = false, UpNextConsent? consent = null, int? confirmedProtectedMoveId = null)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Move experiments on your primary device.");
        VideoExperimentTracks.Validate(track);
        foreach (var move in changes) if (ValidateMove(move) is { } error) throw new ArgumentException(error);
        if (changes.Select(c => c.Id).Distinct().Count() != changes.Count)
            throw new ArgumentException("More than one change targets the same experiment. Keep only one change per VE-EXP ID.");
        if (changes.Count == 0) return new(0, 0);
        await InitAsync();
        int? limit = (await GetQueueSettingsAsync(username, track)).ActiveLimit(DateTime.Today.DayOfWeek);
        var conn = await _db.GetConnectionAsync(); int overflow = 0;
        using var notification = ObserveWrite("item", () => parentId, track: track);
        await conn.RunInTransactionAsync(db => {
            var parent = db.Find<ClipsExperiment>(parentId);
            if (parent == null || parent.IsArchived || parent.Track != track)
                throw new InvalidOperationException("The original track's series changed. Reopen Reorganize with Jarvis.");
            var all = db.Table<ClipsExperimentItem>().Where(i => i.Username == username && i.ExperimentId == parentId)
                .ToList().OrderBy(i => i.SortOrder).ThenByDescending(i => i.CreatedDate).ThenBy(i => i.Id).ToList();
            var byId = all.ToDictionary(i => i.Id);
            int previousCount = all.Count(i => IsLineupExperiment(i) && ExperimentSectionCode(i) == "upNext");
            foreach (var change in changes) {
                if (!byId.TryGetValue(change.Id, out var item))
                    throw new ArgumentException($"Unknown experiment VE-EXP{change.Id} in this track.");
                if (item.Status is ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.Completed &&
                    !(manualMove && changes.Count == 1 && confirmedProtectedMoveId == item.Id))
                    throw new InvalidOperationException($"VE-EXP{item.Id} is Running or Completed. Bulk changes cannot move it; use its own move action and confirm.");
                if (!manualMove && !IsLineupExperiment(item))
                    throw new InvalidOperationException($"VE-EXP{change.Id} is now Running, Completed or a Duplicate. Reopen the review; Jarvis can only reorganize the lineup.");
            }
            var ids = changes.Select(c => c.Id).ToHashSet();
            var sections = new[] { "upNext", "doEventually", "notYetRun", "notRelevant" }.ToDictionary(s => s,
                s => all.Where(i => IsLineupExperiment(i) && !ids.Contains(i.Id) && ExperimentSectionCode(i) == s).ToList());
            var activateDuplicates = new HashSet<int>();
            foreach (var change in changes) {
                var item = byId[change.Id];
                if (item.IsDuplicate) activateDuplicates.Add(item.Id);
                if (change.Section == "notRelevant" && item.Status != ClipsExperimentItemStatus.NotRelevant)
                    item.NotRelevantOn = DateTime.Now;
                item.IsDuplicate = false;
                item.Status = change.Section switch {
                    "notRelevant" => ClipsExperimentItemStatus.NotRelevant,
                    "notYetRun" => ClipsExperimentItemStatus.NotYetRun, _ => ClipsExperimentItemStatus.Queued };
                item.IsQueued = item.Status == ClipsExperimentItemStatus.Queued;
                item.IsRun = false; item.IsExplicitlyNotYetRun = change.Section == "notYetRun";
                item.QueuePlacement = change.Section == "upNext" ? ClipsExperimentQueuePlacement.UpNext :
                    change.Section == "doEventually" ? ClipsExperimentQueuePlacement.Eventually : "";
                item.IsQueueParked = change.Section == "doEventually";
            }
            foreach (var section in sections) {
                int last = -1;
                foreach (var change in changes.Where(c => c.Section == section.Key).OrderBy(c => c.Position)) {
                    int position = Math.Clamp(Math.Max(change.Position - 1, last + 1), 0, section.Value.Count);
                    section.Value.Insert(position, byId[change.Id]); last = position;
                }
            }
            var upNext = sections["upNext"]; var eventually = sections["doEventually"];
            overflow = ApplyUpNextPolicy(upNext, eventually, previousCount, limit, consent);
            NormalizeQueueList(upNext, ClipsExperimentQueuePlacement.UpNext);
            NormalizeQueueList(eventually, ClipsExperimentQueuePlacement.Eventually);
            foreach (var section in sections)
                for (int n = 0; n < section.Value.Count; n++) {
                    var item = section.Value[n]; item.SortOrder = n; db.Update(item);
                    SyncExperimentIdea(db, item, create: activateDuplicates.Contains(item.Id));
                }
        });
        return new(changes.Count, overflow);
    }
}
