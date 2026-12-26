using Bannister.Models;
using SQLite;

namespace Bannister.Services;

[Table("meaningful_escalations")]
public sealed class MeaningfulEscalationRecord
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string GameId { get; set; } = "";
    public int? ActivityId { get; set; }
    public string Type { get; set; } = "Other";
    public string FromValue { get; set; } = "";
    public string ToValue { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTime OccurredOn { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Source { get; set; } = "manual";
}

public sealed class EscalationAlreadyCountedException : InvalidOperationException
{
    public EscalationAlreadyCountedException() : base("This activity has already counted as an escalation this month.") { }
}

public sealed class EscalationHistoryService(
    DatabaseService database, GameService games, ActivityService activities,
    AppSettingsService settings)
{
    private const string MonthlyTargetKey = "meaningful_escalations_monthly_target";
    public static readonly string[] Types = ["Difficulty", "Volume", "Frequency", "Duration", "Other"];

    public async Task<List<MeaningfulEscalationRecord>> GetAsync(string username)
    {
        try
        {
            var connection = await database.GetConnectionAsync();
            if (database.IsReadOnly)
            {
                if ((await connection.GetTableInfoAsync("meaningful_escalations")).Count == 0)
                    return [];
            }
            else await database.EnsureTableAsync<MeaningfulEscalationRecord>();
            return (await connection.Table<MeaningfulEscalationRecord>()
                .Where(record => record.Username == username).ToListAsync())
                .OrderByDescending(record => record.OccurredOn)
                .ThenByDescending(record => record.Id).ToList();
        }
        catch (Exception ex) when (database.IsReadOnly && DatabaseService.IsMissingSnapshotSchema(ex))
        {
            return [];
        }
    }

    public async Task LogAsync(MeaningfulEscalationRecord record)
    {
        if (database.IsReadOnly) throw new InvalidOperationException("Escalations are read-only on this device.");
        if (string.IsNullOrWhiteSpace(record.Username) || string.IsNullOrWhiteSpace(record.GameId))
            throw new InvalidOperationException("Choose a game.");
        if (!Types.Contains(record.Type)) throw new InvalidOperationException("Choose an escalation type.");
        if (string.IsNullOrWhiteSpace(record.FromValue) || string.IsNullOrWhiteSpace(record.ToValue))
            throw new InvalidOperationException("Enter both the previous and new amount.");
        var game = await games.GetGameAsync(record.Username, record.GameId)
            ?? throw new InvalidOperationException("The game is unavailable.");
        if (record.ActivityId is { } id)
        {
            var activity = await activities.GetActivityAsync(id);
            if (activity == null || activity.Username != record.Username || activity.Game != record.GameId)
                throw new InvalidOperationException("The selected activity is unavailable in this game.");
        }
        record.FromValue = record.FromValue.Trim();
        record.ToValue = record.ToValue.Trim();
        record.Note = record.Note.Trim();
        record.OccurredOn = record.OccurredOn.Date;
        record.CreatedAt = DateTime.UtcNow;
        DateTime timerDate = record.OccurredOn == DateTime.Today
            ? DateTime.UtcNow
            : DateTime.SpecifyKind(record.OccurredOn, DateTimeKind.Local).ToUniversalTime();
        await database.EnsureTableAsync<MeaningfulEscalationRecord>();
        var connection = await database.GetConnectionAsync();
        await connection.RunInTransactionAsync(transaction =>
        {
            if (record.ActivityId is { } activityId)
            {
                var monthStart = new DateTime(record.OccurredOn.Year, record.OccurredOn.Month, 1);
                var nextMonth = monthStart.AddMonths(1);
                int existing = transaction.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM meaningful_escalations WHERE Username = ? AND GameId = ? " +
                    "AND ActivityId = ? AND OccurredOn >= ? AND OccurredOn < ?",
                    record.Username, record.GameId, activityId, monthStart, nextMonth);
                if (existing > 0) throw new EscalationAlreadyCountedException();
            }
            transaction.Insert(record);
            if (!game.LastMeaningfulEscalation.HasValue ||
                timerDate.Ticks > game.LastMeaningfulEscalation.Value.Ticks)
                transaction.Execute("UPDATE [games] SET [LastMeaningfulEscalation] = ? WHERE [Id] = ?",
                    timerDate, game.Id);
        });
    }

    public async Task<bool> HasActivityThisMonthAsync(string username, string gameId,
        int activityId, DateTime date)
    {
        var connection = await database.GetConnectionAsync();
        if (database.IsReadOnly && (await connection.GetTableInfoAsync("meaningful_escalations")).Count == 0)
            return false;
        if (!database.IsReadOnly) await database.EnsureTableAsync<MeaningfulEscalationRecord>();
        var monthStart = new DateTime(date.Year, date.Month, 1);
        return await connection.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM meaningful_escalations WHERE Username = ? AND GameId = ? " +
            "AND ActivityId = ? AND OccurredOn >= ? AND OccurredOn < ?",
            username, gameId, activityId, monthStart, monthStart.AddMonths(1)) > 0;
    }

    public async Task<int> GetMonthlyTargetAsync(string username)
    {
        try
        {
            string? saved = await settings.GetAsync(username, MonthlyTargetKey);
            return int.TryParse(saved, out int target) && target is >= 1 and <= 100
                ? target : 0;
        }
        catch (Exception ex) when (database.IsReadOnly && DatabaseService.IsMissingSnapshotSchema(ex))
        {
            return 0;
        }
    }

    public Task SetMonthlyTargetAsync(string username, int target)
    {
        if (database.IsReadOnly) throw new InvalidOperationException("The target is read-only on this device.");
        if (target is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(target));
        return settings.SetAsync(username, MonthlyTargetKey, target.ToString());
    }
}
