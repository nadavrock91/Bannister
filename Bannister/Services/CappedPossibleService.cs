using Bannister.Models;

namespace Bannister.Services;

/// <summary>Placement and release of activities created while effective EXP is blocked.</summary>
public sealed class CappedPossibleService(
    DatabaseService database, ExpService exp, AppSettingsService settings, StreakService streaks)
{
    public async Task<bool> IsEnabledAsync(Game game)
    {
        if (game.MoveNewActivitiesToPossibleWhileCapped is bool choice) return choice;
        return await settings.GetAsync(game.Username,
            AppSettingsService.MoveNewActivitiesToPossibleWhileCappedKey) != "0";
    }

    public async Task<LevelCapStatus?> BlockingCapAsync(string username, string gameId) =>
        (await exp.GetLevelCapStatusesAsync(username, gameId))
            .Where(status => status.IsBlocking)
            .OrderBy(status => status.Level)
            .FirstOrDefault();

    public async Task ApplyOnCreateAsync(Activity activity)
    {
        if (database.IsReadOnly || activity.IsPossible || activity.IsLevelUnlock || activity.HasLevelCap)
            return;
        var conn = await database.GetConnectionAsync();
        var game = await conn.Table<Game>().Where(row => row.Username == activity.Username &&
            row.GameId == activity.Game).FirstOrDefaultAsync();
        if (game == null || !await IsEnabledAsync(game)) return;
        var cap = await BlockingCapAsync(activity.Username, activity.Game);
        if (cap == null) return;
        activity.IsPossible = true;
        activity.CappedPossibleLevel = cap.Level;
        activity.CappedPossibleGameId = activity.Game;
        activity.CappedPossibleCapId = cap.CapId;
        activity.CappedPossibleIsEscalation = cap.IsEscalation;
        activity.CappedPossiblePromptPending = true;
    }

    public static void ParkStreak(Activity activity)
    {
        if (!activity.IsPossible || !activity.IsStreakTracked) return;
        activity.PendingStreakAttempt = true;
        activity.PendingStreakTargetDays = activity.StreakTargetDays;
        activity.PendingStreakTotalDaysCap = activity.StreakTotalDaysCap;
        activity.PendingStreakCapReachedNote = activity.StreakCapReachedNote;
        activity.PendingStreakCategory = activity.IsStreakContainer ? activity.Category : activity.Name;
        activity.PendingStreakOriginalCategory = activity.IsStreakContainer &&
            !string.IsNullOrWhiteSpace(activity.OriginalCategory)
            ? activity.OriginalCategory : activity.Category;
        activity.PendingStreakAutoIncrement = activity.IsStreakAutoIncrement;
        activity.PendingStreakShowAsDaysSinceStarted = activity.ShowStreakAsDaysSinceStarted;
        activity.Category = string.IsNullOrWhiteSpace(activity.PendingStreakOriginalCategory)
            ? "Misc" : activity.PendingStreakOriginalCategory;
        activity.IsStreakTracked = false;
        activity.IsStreakContainer = false;
        activity.IsStreakAutoIncrement = false;
        activity.ShowStreakAsDaysSinceStarted = false;
    }

    public static void RestoreStreak(Activity activity)
    {
        if (!activity.PendingStreakAttempt) return;
        activity.OriginalCategory = string.IsNullOrWhiteSpace(activity.PendingStreakOriginalCategory)
            ? activity.Category : activity.PendingStreakOriginalCategory;
        activity.Category = string.IsNullOrWhiteSpace(activity.PendingStreakCategory)
            ? activity.Name : activity.PendingStreakCategory;
        activity.StreakTargetDays = activity.PendingStreakTargetDays > 0 ? activity.PendingStreakTargetDays : 365;
        activity.StreakTotalDaysCap = activity.PendingStreakTotalDaysCap;
        activity.StreakCapReachedNote = activity.PendingStreakCapReachedNote;
        activity.IsStreakAutoIncrement = activity.PendingStreakAutoIncrement;
        activity.ShowStreakAsDaysSinceStarted = activity.PendingStreakShowAsDaysSinceStarted;
        activity.IsStreakTracked = true;
        activity.IsStreakContainer = true;
        activity.PendingStreakAttempt = false;
        activity.PendingStreakTargetDays = 0;
        activity.PendingStreakTotalDaysCap = 0;
        activity.PendingStreakCapReachedNote = "";
        activity.PendingStreakCategory = "";
        activity.PendingStreakOriginalCategory = "";
        activity.PendingStreakAutoIncrement = false;
        activity.PendingStreakShowAsDaysSinceStarted = false;
    }

    public static void ClearPendingStreak(Activity activity)
    {
        activity.PendingStreakAttempt = false;
        activity.PendingStreakTargetDays = 0;
        activity.PendingStreakTotalDaysCap = 0;
        activity.PendingStreakCapReachedNote = "";
        activity.PendingStreakCategory = "";
        activity.PendingStreakOriginalCategory = "";
        activity.PendingStreakAutoIncrement = false;
        activity.PendingStreakShowAsDaysSinceStarted = false;
    }

    private static int EmptyParkableAttemptId(SQLite.SQLiteConnection conn, Activity activity)
    {
        if (!activity.IsActive || !activity.IsPossible ||
            !(activity.IsStreakTracked && activity.IsStreakContainer || activity.PendingStreakAttempt) ||
            activity.TimesCompleted != 0 ||
            activity.DisplayDayStreak != 0 || activity.LastDisplayDayUsed != null)
            return 0;
        // These existence checks must never materialize rows. Legacy date text in any
        // of these tables may be empty and cannot be parsed by SQLite-net's DateTime setter.
        if (conn.ExecuteScalar<int>("SELECT COUNT(*) FROM streak_attempts " +
            "WHERE Username = ? AND Game = ? AND ActivityId = ?",
            activity.Username, activity.Game, activity.Id) != 1) return 0;
        int attemptId = conn.ExecuteScalar<int>("SELECT COALESCE(MAX(Id), 0) FROM streak_attempts " +
            "WHERE Username = ? AND Game = ? AND ActivityId = ? AND AttemptNumber = 1 " +
            "AND DaysAchieved = 0 AND IsActive = 1 AND EndedAt IS NULL " +
            "AND StartedAt IS NOT NULL AND StartedAt <> '' " +
            "AND LastUsedDate IS NOT NULL AND LastUsedDate <> '' " +
            "AND date(StartedAt) IS NOT NULL AND date(StartedAt) = date(LastUsedDate)",
            activity.Username, activity.Game, activity.Id);
        if (attemptId == 0) return 0;
        if (conn.ExecuteScalar<int>("SELECT COUNT(*) FROM streak_logs WHERE StreakAttemptId = ?",
            attemptId) != 1 ||
            conn.ExecuteScalar<int>("SELECT COUNT(*) FROM streak_logs WHERE StreakAttemptId = ? " +
                "AND ChangeType = 'created'", attemptId) != 1) return 0;
        if (conn.ExecuteScalar<int>("SELECT COUNT(*) FROM streak_target_completions " +
            "WHERE StreakAttemptId = ?", attemptId) != 0) return 0;
        if (conn.ExecuteScalar<int>("SELECT COUNT(*) FROM exp_log " +
            "WHERE Username = ? AND Game = ? AND ActivityId = ?",
            activity.Username, activity.Game, activity.Id) != 0) return 0;
        return attemptId;
    }

    public async Task<List<Activity>> RepairableStreaksAsync(string username, string gameId)
    {
        if (database.IsReadOnly) return [];
        try
        {
            var conn = await database.GetConnectionAsync();
            var candidates = await conn.Table<Activity>().Where(row => row.Username == username &&
                row.Game == gameId && row.IsPossible && row.IsStreakTracked).ToListAsync();
            var eligible = new List<Activity>();
            await conn.RunInTransactionAsync(db =>
            {
                foreach (var activity in candidates)
                    if (EmptyParkableAttemptId(db, activity) != 0) eligible.Add(activity);
            });
            return eligible;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Parked streak offer skipped: {ex}");
            return [];
        }
    }

    public async Task<bool> ParkEmptyStreakAsync(int activityId)
    {
        if (database.IsReadOnly) return false;
        try
        {
            var conn = await database.GetConnectionAsync();
            bool repaired = false;
            await conn.RunInTransactionAsync(db =>
            {
                var activity = db.Table<Activity>().FirstOrDefault(row => row.Id == activityId);
                if (activity == null) return;
                int attemptId = EmptyParkableAttemptId(db, activity);
                if (attemptId == 0) return;
                ParkStreak(activity);
                db.Update(activity);
                db.Execute("DELETE FROM streak_logs WHERE StreakAttemptId = ?", attemptId);
                db.Execute("DELETE FROM streak_attempts WHERE Id = ?", attemptId);
                repaired = true;
            });
            return repaired;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Empty streak parking skipped for activity {activityId}: {ex}");
            return false;
        }
    }

    public async Task SuspendStreakAsync(Activity activity)
    {
        if (database.IsReadOnly || !activity.IsPossible || !activity.PendingStreakAttempt) return;
        if (await ParkEmptyStreakAsync(activity.Id)) return;
        var conn = await database.GetConnectionAsync();
        await conn.ExecuteAsync("UPDATE streak_attempts SET IsActive = 0, EndedAt = ? " +
            "WHERE Username = ? AND Game = ? AND ActivityId = ? AND IsActive = 1",
            DateTime.UtcNow, activity.Username, activity.Game, activity.Id);
    }

    public async Task<List<Activity>> WaitingAsync(string username, string gameId)
    {
        if (database.IsReadOnly) return [];
        return await (await database.GetConnectionAsync()).Table<Activity>()
            .Where(row => row.Username == username && row.Game == gameId && row.IsActive &&
                row.IsPossible && row.CappedPossibleLevel > 0).ToListAsync();
    }

    public async Task<List<Activity>> ReleasedAsync(string username, string gameId)
    {
        var statuses = await exp.GetLevelCapStatusesAsync(username, gameId);
        var blocked = statuses.Where(status => status.IsBlocking)
            .Select(status => (status.IsEscalation, status.CapId, status.Level)).ToHashSet();
        return (await WaitingAsync(username, gameId)).Where(activity =>
            !blocked.Contains((activity.CappedPossibleIsEscalation,
                activity.CappedPossibleCapId, activity.CappedPossibleLevel))).ToList();
    }

    public static void ClearReason(Activity activity)
    {
        activity.CappedPossibleLevel = 0;
        activity.CappedPossibleGameId = "";
        activity.CappedPossibleCapId = 0;
        activity.CappedPossibleIsEscalation = false;
        activity.CappedPossiblePromptPending = false;
        activity.CappedPossibleReleaseNotified = false;
    }

    public async Task StartStreakIfNeededAsync(Activity activity)
    {
        if (!activity.IsStreakTracked || !activity.IsStreakContainer) return;
        var conn = await database.GetConnectionAsync();
        int activeCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM streak_attempts " +
            "WHERE Username = ? AND Game = ? AND ActivityId = ? AND IsActive = 1",
            activity.Username, activity.Game, activity.Id);
        if (activeCount == 0)
            await streaks.StartNewStreakAsync(activity.Username, activity.Game, activity.Id, activity.Name);
    }

    public async Task ActivateAsync(Activity activity)
    {
        if (database.IsReadOnly) return;
        if (!activity.IsPossible || activity.CappedPossibleLevel <= 0) return;
        activity.IsPossible = false;
        ClearReason(activity);
        RestoreStreak(activity);
        await (await database.GetConnectionAsync()).UpdateAsync(activity);
        await StartStreakIfNeededAsync(activity);
    }

    public async Task KeepAsync(Activity activity)
    {
        if (database.IsReadOnly || activity.CappedPossibleLevel <= 0) return;
        activity.CappedPossiblePromptPending = false;
        await (await database.GetConnectionAsync()).UpdateAsync(activity);
    }

    public async Task MarkReleaseNotifiedAsync(IEnumerable<Activity> activities)
    {
        if (database.IsReadOnly) return;
        var conn = await database.GetConnectionAsync();
        foreach (var activity in activities)
        {
            activity.CappedPossibleReleaseNotified = true;
            await conn.UpdateAsync(activity);
        }
    }

    public async Task OptOutAsync(Activity activity)
    {
        if (database.IsReadOnly) return;
        var conn = await database.GetConnectionAsync();
        var game = await conn.Table<Game>().Where(row => row.Username == activity.Username &&
            row.GameId == activity.Game).FirstOrDefaultAsync();
        if (game != null)
        {
            game.MoveNewActivitiesToPossibleWhileCapped = false;
            await conn.UpdateAsync(game);
        }
        await ActivateAsync(activity);
    }
}
