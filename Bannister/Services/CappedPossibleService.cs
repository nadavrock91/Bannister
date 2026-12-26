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
        var attempts = await streaks.GetStreakAttemptsAsync(activity.Username, activity.Game, activity.Id);
        if (attempts.Count == 0)
            await streaks.StartNewStreakAsync(activity.Username, activity.Game, activity.Id, activity.Name);
    }

    public async Task ActivateAsync(Activity activity)
    {
        if (database.IsReadOnly) return;
        if (!activity.IsPossible || activity.CappedPossibleLevel <= 0) return;
        activity.IsPossible = false;
        ClearReason(activity);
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
