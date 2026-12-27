using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed class InBetweenSpotService(DatabaseService db)
{
    public static readonly string[] Capabilities = ["Hands free", "Eyes free", "Audio only", "Can use phone", "Can talk", "Can write"];
    public static int DayBit(DayOfWeek day) => 1 << (int)day;
    public bool IsReadOnly => db.IsReadOnly;
    public static int NextPriority(int? minuteOfDay, int currentMinute) =>
        minuteOfDay.HasValue && minuteOfDay.Value >= currentMinute ? 0 : minuteOfDay.HasValue ? 1 : 2;
    public static bool AppliesToOccurrence(InBetweenAssignment item, int number) =>
        !item.OccurrenceNumber.HasValue || item.OccurrenceNumber == number;

    public async Task<List<InBetweenCompletion>> ReadCompletionsAsync(string username, string day)
    {
        var connection = await db.GetConnectionAsync();
        if ((await connection.GetTableInfoAsync("in_between_completions")).Count == 0) return [];
        return await db.ReadExistingColumnsAsync<InBetweenCompletion>(
            "WHERE Username = ? AND Day = ?", username, day);
    }

    public async Task<bool> HasCompletionHistoryAsync() =>
        (await (await db.GetConnectionAsync()).GetTableInfoAsync("in_between_completions")).Count > 0;

    public async Task<List<InBetweenCompletion>> ReadWeekCompletionsAsync(string username, string firstDay, string lastDay)
    {
        if (!await HasCompletionHistoryAsync()) return [];
        return await db.ReadExistingColumnsAsync<InBetweenCompletion>(
            "WHERE Username = ? AND Day >= ? AND Day <= ?", username, firstDay, lastDay);
    }

    public async Task<bool> RecordDoneAsync(InBetweenCompletion completion)
    {
        Writable();
        if (!DateTime.TryParseExact(completion.Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date) || date.Date != DateTime.Today)
            throw new InvalidOperationException("Record Done for today's occurrences only.");
        bool recorded = false;
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            var spot = connection.Find<InBetweenSpot>(completion.SpotId);
            var item = connection.Find<InBetweenAssignment>(completion.AssignmentId);
            if (spot == null || item == null || spot.Username != completion.Username || item.Username != completion.Username ||
                item.SpotId != spot.Id || completion.OccurrenceNumber < 1 || completion.OccurrenceNumber > spot.Times ||
                (spot.Days & item.Days & DayBit(date.DayOfWeek)) == 0 || !AppliesToOccurrence(item, completion.OccurrenceNumber))
                throw new InvalidOperationException("This assignment is no longer scheduled for this occurrence.");
            if (item.Kind == "Activity") throw new InvalidOperationException("Use the activity's normal EXP award path.");
            recorded = MarkCompletion(connection, completion);
        });
        return recorded;
    }

    public async Task<List<T>> ReadAsync<T>(string username) where T : new()
    {
        try
        {
            var connection = await db.GetConnectionAsync();
            var mapping = await connection.GetMappingAsync<T>();
            if ((await connection.GetTableInfoAsync(mapping.TableName)).Count == 0) return [];
            return await db.ReadExistingColumnsAsync<T>("WHERE [Username] = ?", username);
        }
        catch (SQLiteException ex) when (db.IsReadOnly && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        { return []; }
    }

    public async Task SaveAsync(InBetweenSpot spot)
    {
        Writable();
        if (string.IsNullOrWhiteSpace(spot.Name) || spot.Days is < 1 or > 127 || spot.Times is < 1 or > 100 || spot.Minutes is < 1 or > 1440)
            throw new InvalidOperationException("Enter a name, at least one weekday, 1–100 occurrences and 1–1440 minutes.");
        var connection = await db.GetConnectionAsync();
        if (spot.Id == 0) await connection.InsertAsync(spot); else await connection.UpdateAsync(spot);
    }

    public async Task SaveAsync(InBetweenAssignment item)
    {
        Writable();
        if (item.Days is < 1 or > 127 || (item.Kind == "Text" && string.IsNullOrWhiteSpace(item.Text)))
            throw new InvalidOperationException("Choose weekdays and enter an assignment.");
        var connection = await db.GetConnectionAsync();
        var spot = await connection.FindAsync<InBetweenSpot>(item.SpotId);
        if (spot == null || spot.Username != item.Username ||
            item.OccurrenceNumber.HasValue && (item.OccurrenceNumber < 1 || item.OccurrenceNumber > spot.Times))
            throw new InvalidOperationException("Choose an occurrence that exists in this spot.");
        if (item.Id == 0) await connection.InsertAsync(item); else await connection.UpdateAsync(item);
    }

    // Called inside the normal EXP award transaction. A repeated tap cannot award the same slot twice.
    public static bool MarkCompletion(SQLiteConnection connection, InBetweenCompletion completion) =>
        connection.Execute("INSERT OR IGNORE INTO in_between_completions " +
            "(Username, SpotId, AssignmentId, OccurrenceNumber, Day) VALUES (?, ?, ?, ?, ?)",
            completion.Username, completion.SpotId, completion.AssignmentId, completion.OccurrenceNumber, completion.Day) == 1;

    public async Task DeleteAsync(InBetweenSpot spot)
    {
        Writable();
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            connection.Execute("DELETE FROM in_between_assignments WHERE SpotId = ? AND Username = ?", spot.Id, spot.Username);
            connection.Execute("DELETE FROM in_between_completions WHERE SpotId = ? AND Username = ?", spot.Id, spot.Username);
            connection.Execute("DELETE FROM in_between_spots WHERE Id = ? AND Username = ?", spot.Id, spot.Username);
        });
    }

    public async Task DeleteAsync(InBetweenAssignment item)
    {
        Writable();
        await (await db.GetConnectionAsync()).ExecuteAsync(
            "DELETE FROM in_between_assignments WHERE Id = ? AND Username = ?", item.Id, item.Username);
    }

    private void Writable()
    {
        if (db.IsReadOnly) throw new InvalidOperationException("View only on this secondary device.");
    }
}
