using Bannister.Models;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public sealed record UpNextConsent(int Limit, int ProposedCount, bool MoveExtras);
    public sealed class UpNextConsentRequired(int limit, int proposedCount) : InvalidOperationException(
        $"Up Next allows {limit} per day and this would make {proposedCount}.")
    {
        public int Limit { get; } = limit;
        public int ProposedCount { get; } = proposedCount;
        public int Extra => ProposedCount - Limit;
    }

    private static int ApplyUpNextPolicy(List<ClipsExperimentItem> upNext, List<ClipsExperimentItem> eventually,
        int previousCount, int? limit, UpNextConsent? consent)
    {
        if (limit is not int maximum || upNext.Count <= maximum || upNext.Count <= previousCount) return 0;
        if (consent?.Limit != maximum || consent.ProposedCount != upNext.Count)
            throw new UpNextConsentRequired(maximum, upNext.Count);
        if (!consent.MoveExtras) return 0;
        var extras = upNext.Skip(maximum).ToList();
        upNext.RemoveRange(maximum, extras.Count);
        foreach (var item in extras) { item.QueuePlacement = ClipsExperimentQueuePlacement.Eventually; item.IsQueueParked = true; }
        eventually.InsertRange(0, extras);
        return extras.Count;
    }

    public static string UpNextPromptRule(ClipsExperimentQueueSettings settings, DateTime day) =>
        settings.ActiveLimit(day.DayOfWeek) is int limit
            ? $"Today's configured Up Next limit ({day:yyyy-MM-dd}, {day.DayOfWeek}) is {limit}. Preserve explicit Up Next requests even when they exceed it. Never silently redirect them to doEventually; Bannister asks the user how to handle the extra items. State any constraint in assumptions. "
            : "";

    public sealed class ExperimentState
    {
        public int Id { get; set; }
        public int Number { get; set; }
        public string Title { get; set; } = "";
        public string Status { get; set; } = "";
        public string QueuePlacement { get; set; } = "";
        public bool IsDuplicate { get; set; }
        public bool IsQueued { get; set; }
        public bool IsRun { get; set; }
        public bool IsExplicitlyNotYetRun { get; set; }
        public int? IdeaId { get; set; }
        public int ExperimentId { get; set; }
        public bool IsArchived { get; set; }
    }

    // Diagnostic read only: no InitAsync, migrations, backfill, or state repair.
    public async Task<List<ExperimentState>> InspectExperimentStateAsync(string username, string track, int number)
    {
        VideoExperimentTracks.Validate(track);
        return await (await _db.GetConnectionAsync()).QueryAsync<ExperimentState>(
            "SELECT i.Id, i.Number, i.Title, i.Status, i.QueuePlacement, i.IsDuplicate, i.IsQueued, i.IsRun, " +
            "i.IsExplicitlyNotYetRun, i.IdeaId, i.ExperimentId, e.IsArchived FROM ClipsExperimentItem i " +
            "JOIN ClipsExperiment e ON e.Id = i.ExperimentId WHERE i.Username = ? AND e.Track = ? AND i.Number = ?", username, track, number);
    }
}
