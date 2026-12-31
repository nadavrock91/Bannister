using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed record SpotAwardTarget(int SpotId, int AssignmentId, int OccurrenceNumber, string Day);

// Called only inside the primary award transaction. Schema creation belongs to DatabaseService.
internal static class SpotActivityApplications
{
    internal static bool HasSchema(SQLiteConnection connection) =>
        connection.GetTableInfo("spot_activity_links").Count > 0 &&
        connection.GetTableInfo("spot_activity_applications").Count > 0;

    internal static DateTime ApplicationDay(DateTime? awardedFor) => awardedFor.HasValue
        ? (awardedFor.Value.Kind == DateTimeKind.Utc ? awardedFor.Value.ToLocalTime() : awardedFor.Value).Date
        : DateTime.Today.AddDays(-1);

    internal static void Record(SQLiteConnection connection, string username, int activityId, int logId,
        DateTime day, int units, SpotAwardTarget? explicitTarget)
    {
        if (units < 1 || !HasSchema(connection)) return;
        string key = InBetweenSpotService.DayKey(day);
        var links = connection.Table<SpotActivityLink>().Where(l => l.Username == username && l.ActivityId == activityId).ToList();
        foreach (int spotId in links.Select(l => l.SpotId).Distinct())
        {
            var spot = connection.Find<InBetweenSpot>(spotId);
            if (spot == null || spot.Username != username || (spot.Days & (1 << (int)day.DayOfWeek)) == 0) continue;
            var manual = connection.Table<InBetweenCompletion>().Where(c => c.Username == username && c.SpotId == spotId && c.Day == key).ToList();
            var automatic = connection.Table<SpotActivityApplication>().Where(c => c.Username == username && c.SpotId == spotId && c.Day == key).ToList();
            var occupied = manual.Select(c => c.OccurrenceNumber).Concat(automatic.Select(c => c.OccurrenceNumber)).ToHashSet();
            int remaining = Math.Min(units, spot.Times);
            if (explicitTarget is { } target && target.SpotId == spotId && target.Day == key)
            {
                var owned = manual.FirstOrDefault(c => c.AssignmentId == target.AssignmentId && c.OccurrenceNumber == target.OccurrenceNumber);
                if (owned != null && target.OccurrenceNumber >= 1 && target.OccurrenceNumber <= spot.Times &&
                    !automatic.Any(c => c.OccurrenceNumber == target.OccurrenceNumber))
                {
                    connection.Insert(new SpotActivityApplication { Username = username, SpotId = spotId, ActivityId = activityId,
                        ExpLogId = logId, Day = key, OccurrenceNumber = target.OccurrenceNumber, CompletionId = owned.Id });
                    remaining--;
                }
            }
            for (int number = 1; number <= spot.Times && remaining > 0; number++)
            {
                if (!occupied.Add(number)) continue;
                connection.Insert(new SpotActivityApplication { Username = username, SpotId = spotId, ActivityId = activityId,
                    ExpLogId = logId, Day = key, OccurrenceNumber = number });
                remaining--;
            }
        }
    }

    internal static List<SpotActivityApplication> Capture(SQLiteConnection connection, string username, string gameId) =>
        !HasSchema(connection) ? [] : connection.Query<SpotActivityApplication>(
            "SELECT a.* FROM spot_activity_applications a JOIN exp_log l ON l.Id = a.ExpLogId AND l.Username = a.Username WHERE a.Username = ? AND l.Game = ?", username, gameId);

    internal static List<InBetweenCompletion> CaptureCompletions(SQLiteConnection connection, IReadOnlyList<SpotActivityApplication> applications)
    {
        var ids = applications.Where(a => a.CompletionId.HasValue).Select(a => a.CompletionId!.Value).Distinct().ToArray();
        return ids.Length == 0 ? [] : connection.Query<InBetweenCompletion>(
            "SELECT * FROM in_between_completions WHERE Id IN (" + string.Join(",", ids) + ")");
    }

    internal static void Restore(SQLiteConnection connection, IEnumerable<SpotActivityApplication> applications,
        IEnumerable<InBetweenCompletion> completions, IReadOnlySet<int> restoredLogIds)
    {
        if (!HasSchema(connection)) return;
        var owned = completions.ToDictionary(c => c.Id);
        foreach (var app in applications.Where(a => restoredLogIds.Contains(a.ExpLogId)))
        {
            var spot = connection.Find<InBetweenSpot>(app.SpotId);
            if (spot?.Username != app.Username) continue;
            // Other games or later manual actions may now occupy the slot. Never erase them.
            var copy = new SpotActivityApplication { Username = app.Username, SpotId = app.SpotId, ActivityId = app.ActivityId,
                ExpLogId = app.ExpLogId, Day = app.Day, OccurrenceNumber = app.OccurrenceNumber };
            if (connection.Insert(copy, "OR IGNORE") == 0) continue;
            if (app.CompletionId is int id && owned.TryGetValue(id, out var completion))
            {
                var marker = new InBetweenCompletion { Username = completion.Username, SpotId = completion.SpotId,
                    AssignmentId = completion.AssignmentId, Day = completion.Day, OccurrenceNumber = completion.OccurrenceNumber };
                if (connection.Insert(marker, "OR IGNORE") > 0)
                { copy.CompletionId = marker.Id; connection.Update(copy); }
            }
        }
    }
}
