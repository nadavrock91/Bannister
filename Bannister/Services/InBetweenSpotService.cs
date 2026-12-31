using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed partial class InBetweenSpotService(DatabaseService db)
{
    public static string DayKey(DateTime day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    public static bool Applies(InBetweenDesignation designation, string day) =>
        string.CompareOrdinal(day, designation.StartDay) >= 0 &&
        string.CompareOrdinal(day, designation.ActualEndDay.Length > 0 ? designation.ActualEndDay : designation.EndDay) <= 0;

    public async Task StartDesignationAsync(InBetweenDesignation designation, IReadOnlyCollection<int> exceptionSpotIds, string replacementReason,
        bool replaceOverlapping = false, int? possibleDesignationId = null)
    {
        Writable();
        if (possibleDesignationId.HasValue) await RequirePossibleDesignationSchemaAsync();
        if (designation.Scope is not ("All" or "In-between" or "Whilst")) throw new InvalidOperationException("Choose a designation scope.");
        if (string.IsNullOrWhiteSpace(designation.Text) || designation.StartDay != DayKey(DateTime.Today) ||
            !DateTime.TryParseExact(designation.EndDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var end) || end.Date < DateTime.Today)
            throw new InvalidOperationException("Enter a designation and an end date on or after today.");
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            if (possibleDesignationId.HasValue)
            {
                var possible = connection.Find<PossibleSpotDesignation>(possibleDesignationId.Value);
                if (possible == null || possible.Username != designation.Username)
                    throw new InvalidOperationException("This possible designation is no longer available.");
            }
            var overlapping = connection.Table<InBetweenDesignation>().Where(d => d.Username == designation.Username && d.ActualEndDay == "")
                .ToList().Where(d => d.EndDay.CompareTo(designation.StartDay) >= 0 && (d.Scope == "All" || designation.Scope == "All" || d.Scope == designation.Scope)).ToList();
            foreach (var previous in overlapping)
            {
                if (!replaceOverlapping) throw new InvalidOperationException("Another designation overlaps these spots. Choose Replace before activating this one.");
                if (string.IsNullOrWhiteSpace(replacementReason)) throw new InvalidOperationException("Give a reason for replacing the current designation.");
                previous.ActualEndDay = DayKey(DateTime.Today.AddDays(-1));
                previous.Outcome = "Replaced";
                previous.EndReason = replacementReason;
                connection.Update(previous);
            }
            connection.Insert(designation);
            foreach (int spotId in exceptionSpotIds.Distinct())
            {
                var spot = connection.Find<InBetweenSpot>(spotId);
                if (spot == null || spot.Username != designation.Username) throw new InvalidOperationException("An exception spot is unavailable.");
                connection.Insert(new InBetweenDesignationException { Username = designation.Username,
                    DesignationId = designation.Id, SpotId = spotId });
            }
            if (possibleDesignationId.HasValue)
            {
                connection.Execute("DELETE FROM in_between_possible_designation_exceptions WHERE Username = ? AND PossibleDesignationId = ?",
                    designation.Username, possibleDesignationId.Value);
                connection.Execute("DELETE FROM in_between_possible_designations WHERE Username = ? AND Id = ?",
                    designation.Username, possibleDesignationId.Value);
            }
        });
    }

    public async Task EndDesignationAsync(InBetweenDesignation designation, string reason)
    {
        Writable();
        if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("Enter why the designation ended early.");
        designation.ActualEndDay = DayKey(DateTime.Today.AddDays(-1));
        designation.Outcome = "Ended early";
        designation.EndReason = reason;
        await (await db.GetConnectionAsync()).UpdateAsync(designation);
    }

    public async Task ExtendDesignationAsync(InBetweenDesignation designation, string endDay)
    {
        Writable();
        if (!DateTime.TryParseExact(endDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var end) || end.Date <= DateTime.Today)
            throw new InvalidOperationException("Choose a future end date.");
        var others = await ReadAsync<InBetweenDesignation>(designation.Username);
        if (others.Any(d => d.Id != designation.Id && d.ActualEndDay.Length == 0 && d.EndDay.CompareTo(designation.StartDay) >= 0 && (d.Scope == "All" || designation.Scope == "All" || d.Scope == designation.Scope))) throw new InvalidOperationException("Another designation already covers these spots.");
        designation.EndDay = endDay;
        designation.ActualEndDay = "";
        designation.Outcome = "";
        await (await db.GetConnectionAsync()).UpdateAsync(designation);
    }

    public async Task SetAdherenceAsync(InBetweenDesignation designation, string day, bool kept, string note)
    {
        Writable();
        if (!DateTime.TryParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date) || date.Date > DateTime.Today ||
            !Applies(designation, day)) throw new InvalidOperationException("Choose a past day within this designation.");
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            var existing = connection.Table<InBetweenDesignationDay>().FirstOrDefault(d =>
                d.Username == designation.Username && d.DesignationId == designation.Id && d.Day == day);
            if (existing == null) connection.Insert(new InBetweenDesignationDay { Username = designation.Username,
                DesignationId = designation.Id, Day = day, Kept = kept, Note = note });
            else { existing.Kept = kept; existing.Note = note; connection.Update(existing); }
        });
    }
    public static readonly string[] Capabilities = ["Hands free", "Eyes free", "Audio only", "Can use phone", "Can talk", "Can write"];
    public static int DayBit(DayOfWeek day) => 1 << (int)day;
    public bool IsReadOnly => db.IsReadOnly;
    public static string AudioTitle(AudioItem item)
    {
        // Text is the transcript, never a display title on the spots page.
        string title = Path.GetFileNameWithoutExtension((item.AudioPath ?? "").Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(title)) title = item.Source ?? "";
        if (string.IsNullOrWhiteSpace(title)) title = $"Audio item #{item.Id}";
        title = string.Join(" ", title.Replace('_', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (title.Length > 72) title = title[..69] + "…";
        if (item.AudioDurationSeconds > 0)
        {
            var duration = TimeSpan.FromSeconds(item.AudioDurationSeconds);
            title += duration.TotalHours >= 1 ? $" · {(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}" :
                $" · {(int)duration.TotalMinutes}:{duration.Seconds:00}";
        }
        return title;
    }

    public async Task<int> AssignSuggestedAsync(string username, int spotId, string kind, int referenceId, int requires)
    {
        Writable();
        if (kind is not ("Audio" or "Prompt" or "Task") || referenceId <= 0)
            throw new InvalidOperationException("Choose a suggested library item, prompt or task.");
        int added = 0;
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            var spot = connection.Find<InBetweenSpot>(spotId);
            if (spot == null || spot.Username != username) throw new InvalidOperationException("Spot is no longer available.");
            var existing = connection.Table<InBetweenAssignment>().Where(a => a.Username == username && a.SpotId == spotId).ToList();
            var gaps = Enumerable.Range(1, spot.Times).Select(number => (Number: number, Days:
                Enumerable.Range(0, 7).Where(day => (spot.Days & (1 << day)) != 0 &&
                    !existing.Any(a => (a.Days & (1 << day)) != 0 && AppliesToOccurrence(a, number)))
                    .Aggregate(0, (mask, day) => mask | (1 << day)))).Where(gap => gap.Days != 0).ToList();
            bool all = gaps.Count == spot.Times && gaps.All(gap => gap.Days == spot.Days);
            foreach (var gap in all ? gaps.Take(1) : gaps)
            {
                connection.Insert(new InBetweenAssignment { Username = username, SpotId = spotId,
                    Kind = kind, ReferenceId = referenceId, Requires = requires, Days = gap.Days,
                    OccurrenceNumber = all ? null : gap.Number });
                added++;
            }
        });
        return added;
    }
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
            if (completion.AssignmentId < 0)
            {
                var designation = connection.Find<InBetweenDesignation>(-completion.AssignmentId);
                bool exception = designation != null && connection.Table<InBetweenDesignationException>().Any(e =>
                    e.DesignationId == designation.Id && e.SpotId == completion.SpotId);
                if (spot == null || designation == null || exception || designation.Username != completion.Username ||
                    spot.Username != completion.Username || designation.ActualEndDay.Length > 0 || (designation.Scope != "All" && designation.Scope != spot.Kind) || !Applies(designation, completion.Day) ||
                    completion.OccurrenceNumber < 1 || completion.OccurrenceNumber > spot.Times ||
                    (spot.Days & DayBit(date.DayOfWeek)) == 0)
                    throw new InvalidOperationException("This designation is no longer scheduled for this occurrence.");
                recorded = MarkCompletion(connection, completion);
                return;
            }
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

    public async Task SaveAsync(InBetweenSpot spot, IReadOnlyCollection<int>? linkedActivityIds = null)
    {
        Writable();
        if (spot.Kind is not ("In-between" or "Whilst")) throw new InvalidOperationException("Choose a spot kind.");
        if (string.IsNullOrWhiteSpace(spot.Name) || spot.Days is < 1 or > 127 || spot.Times is < 1 or > 100 || spot.Minutes is < 1 or > 1440)
            throw new InvalidOperationException("Enter a name, at least one weekday, 1–100 occurrences and 1–1440 minutes.");
        var connection = await db.GetConnectionAsync();
        if (linkedActivityIds != null) await RequireActivityLinksSchemaAsync();
        await connection.RunInTransactionAsync(transaction =>
        {
            if (spot.Id > 0 && transaction.Find<InBetweenSpot>(spot.Id)?.Username != spot.Username)
                throw new InvalidOperationException("This spot is no longer available.");
            if (linkedActivityIds != null)
                foreach (int id in linkedActivityIds.Distinct())
                {
                    var activity = transaction.Find<Activity>(id);
                    bool retained = spot.Id > 0 && transaction.Table<SpotActivityLink>().Any(l => l.Username == spot.Username && l.SpotId == spot.Id && l.ActivityId == id);
                    if (!retained && (activity == null || activity.Username != spot.Username || !activity.IsActive))
                        throw new InvalidOperationException("A selected activity is unavailable. Remove it or refresh before saving.");
                }
            if (spot.Id == 0) transaction.Insert(spot); else transaction.Update(spot);
            if (linkedActivityIds == null) return;
            transaction.Execute("DELETE FROM spot_activity_links WHERE Username = ? AND SpotId = ?", spot.Username, spot.Id);
            foreach (int id in linkedActivityIds.Distinct())
                transaction.Insert(new SpotActivityLink { Username = spot.Username, SpotId = spot.Id, ActivityId = id });
        });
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
    public static bool MarkCompletion(SQLiteConnection connection, InBetweenCompletion completion)
    {
        var spot = connection.Find<InBetweenSpot>(completion.SpotId);
        if (spot == null || spot.Username != completion.Username || completion.OccurrenceNumber < 1 || completion.OccurrenceNumber > spot.Times ||
            !DateTime.TryParseExact(completion.Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var day) || (spot.Days & DayBit(day.DayOfWeek)) == 0) return false;
        if (connection.GetTableInfo("spot_activity_applications").Count > 0 &&
            connection.Table<SpotActivityApplication>().Any(a => a.Username == completion.Username && a.SpotId == completion.SpotId &&
                a.Day == completion.Day && a.OccurrenceNumber == completion.OccurrenceNumber)) return false;
        return connection.Execute("INSERT OR IGNORE INTO in_between_completions " +
            "(Username, SpotId, AssignmentId, OccurrenceNumber, Day) VALUES (?, ?, ?, ?, ?)",
            completion.Username, completion.SpotId, completion.AssignmentId, completion.OccurrenceNumber, completion.Day) == 1;
    }

    public async Task DeleteAsync(InBetweenSpot spot)
    {
        Writable();
        await (await db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            if (SpotActivityApplications.HasSchema(connection))
            {
                connection.Execute("DELETE FROM spot_activity_applications WHERE SpotId = ? AND Username = ?", spot.Id, spot.Username);
                connection.Execute("DELETE FROM spot_activity_links WHERE SpotId = ? AND Username = ?", spot.Id, spot.Username);
            }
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
