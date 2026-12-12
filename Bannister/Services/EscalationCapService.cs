using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed record EscalationCapProgress(
    EscalationLevelCap Cap,
    Activity? TargetActivity,
    int CurrentAmount,
    LevelCapEvaluation Evaluation,
    string RequirementText,
    string ProgressText);

public sealed class EscalationCapService(
    DatabaseService db,
    ActivityService activities)
{
    private readonly DatabaseService _db = db;
    private readonly ActivityService _activities = activities;

    public static int NextMilestone(int currentLevel) =>
        Math.Max(10, (currentLevel / 10 + 1) * 10);

    public async Task<List<EscalationLevelCap>> GetCapsAsync(string username, string gameId)
    {
        try
        {
            var conn = await _db.GetConnectionAsync();
            return (await conn.Table<EscalationLevelCap>()
                .Where(cap => cap.Username == username && cap.GameId == gameId)
                .ToListAsync())
                .OrderBy(cap => cap.Level)
                .ToList();
        }
        catch (SQLiteException ex) when (_db.IsReadOnly && IsMissingSchema(ex))
        {
            throw new InvalidOperationException(
                "This secondary device needs a fresh sync before escalation caps can be shown.", ex);
        }
    }

    public async Task<EscalationLevelCap?> GetCapAsync(string username, string gameId, int level)
    {
        var caps = await GetCapsAsync(username, gameId);
        return caps.FirstOrDefault(cap => cap.Level == level);
    }

    public async Task<EscalationLevelCap> EnsurePlaceholderAsync(string username, string gameId, int level)
    {
        var existing = await GetCapAsync(username, gameId, level);
        if (existing != null) return existing;
        EnsureWritable();
        var cap = new EscalationLevelCap
        {
            Username = username,
            GameId = gameId,
            Level = level,
            RequirementType = LevelCapRequirementType.NotSetUp,
            RequiredAmount = 1,
            CreatedAt = DateTime.UtcNow
        };
        await (await _db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            connection.Insert(cap);
            ExpService.RefreshCapPeriods(connection, username, gameId);
        });
        return cap;
    }

    public async Task SaveAsync(EscalationLevelCap cap, string condition, int targetActivityId,
        LevelCapRequirementType type, int requiredAmount)
    {
        EnsureWritable();
        var conn = await _db.GetConnectionAsync();
        Activity? target = targetActivityId > 0 ? await _activities.GetActivityAsync(targetActivityId) : null;

        if (cap.UnlockActivityId > 0 && type != LevelCapRequirementType.UnlockOnce)
            await ArchiveUnlockActivityAsync(cap.UnlockActivityId);

        cap.RequirementType = type;
        cap.Condition = condition.ReplaceLineEndings("\n").Trim();
        cap.RequiredAmount = Math.Max(1, requiredAmount);
        cap.LiftedAt = null;
        cap.CreatedAt = DateTime.UtcNow;

        if (type == LevelCapRequirementType.UnlockOnce)
        {
            Activity unlock;
            if (cap.UnlockActivityId > 0)
            {
                unlock = await _activities.GetActivityAsync(cap.UnlockActivityId)
                    ?? await CreateUnlockActivityAsync(cap);
                unlock.Name = UnlockName(cap.Level, cap.Condition);
                unlock.IsActive = true;
                unlock.Category = "Level Unlock";
                unlock.ExpGain = 0;
                unlock.ManualPriority = int.MinValue;
                unlock.IsLevelUnlock = true;
                unlock.LevelUnlockCapId = cap.Id;
                await _activities.UpdateActivityAsync(unlock);
            }
            else
            {
                unlock = await CreateUnlockActivityAsync(cap);
            }
            cap.UnlockActivityId = unlock.Id;
            cap.TargetActivityId = unlock.Id;
            cap.BaselineAmount = unlock.TimesCompleted;
        }
        else
        {
            cap.TargetActivityId = targetActivityId;
            cap.UnlockActivityId = 0;
            cap.BaselineAmount = type == LevelCapRequirementType.TotalAmount
                ? target?.TimesCompleted ?? 0
                : 0;
        }

        await conn.RunInTransactionAsync(connection =>
        {
            connection.Update(cap);
            ExpService.RefreshCapPeriods(connection, cap.Username, cap.GameId);
        });
    }

    public async Task RemoveAsync(EscalationLevelCap cap)
    {
        EnsureWritable();
        if (cap.UnlockActivityId > 0)
            await ArchiveUnlockActivityAsync(cap.UnlockActivityId);
        await (await _db.GetConnectionAsync()).RunInTransactionAsync(connection =>
        {
            connection.Delete(cap);
            ExpService.RefreshCapPeriods(connection, cap.Username, cap.GameId);
        });
    }

    public async Task<List<EscalationCapProgress>> GetProgressAsync(
        string username, string gameId, int currentLevel, bool enabled)
    {
        var caps = await GetCapsAsync(username, gameId);
        var result = new List<EscalationCapProgress>();
        foreach (var cap in caps)
        {
            Activity? target = cap.TargetActivityId > 0
                ? await _activities.GetActivityAsync(cap.TargetActivityId)
                : null;
            int amount = await CurrentAmountAsync(cap, target);
            var evaluation = ExpService.EvaluateLevelCap(cap, currentLevel, amount, enabled);
            result.Add(new(cap, target, amount, evaluation,
                RequirementText(cap, target), ProgressText(cap, amount)));
        }
        return result;
    }

    public async Task<bool> CompleteRequirementsForActivityAsync(string username, Activity activity)
    {
        if (_db.IsReadOnly) return false;
        var caps = await GetCapsAsync(username, activity.Game);
        bool lifted = false;
        foreach (var cap in caps.Where(cap => cap.TargetActivityId == activity.Id && !cap.LiftedAt.HasValue))
        {
            int amount = await CurrentAmountAsync(cap, activity);
            if (cap.RequirementType != LevelCapRequirementType.Streak &&
                cap.RequirementType != LevelCapRequirementType.NotSetUp &&
                amount >= cap.RequiredAmount)
            {
                cap.LiftedAt = DateTime.UtcNow;
                await (await _db.GetConnectionAsync()).RunInTransactionAsync(connection =>
                {
                    connection.Update(cap);
                    ExpService.RefreshCapPeriods(connection, username, activity.Game);
                });
                lifted = true;
                if (cap.UnlockActivityId == activity.Id)
                {
                    activity.IsActive = false;
                    activity.Category = "Expired";
                    await _activities.UpdateActivityAsync(activity);
                }
            }
        }
        // Streak requirements can become blocking again, so they have no permanent LiftedAt.
        if (caps.Any(c => c.TargetActivityId == activity.Id && c.RequirementType == LevelCapRequirementType.Streak))
            await (await _db.GetConnectionAsync()).RunInTransactionAsync(connection =>
                ExpService.RefreshCapPeriods(connection, username, activity.Game));
        return lifted;
    }

    private async Task<int> CurrentAmountAsync(EscalationLevelCap cap, Activity? target)
    {
        if (cap.LiftedAt.HasValue) return cap.RequiredAmount;
        return cap.RequirementType switch
        {
            LevelCapRequirementType.UnlockOnce or LevelCapRequirementType.TotalAmount =>
                Math.Max(0, (target?.TimesCompleted ?? cap.BaselineAmount) - cap.BaselineAmount),
            LevelCapRequirementType.Streak => target?.DisplayDayStreak ?? 0,
            LevelCapRequirementType.TotalDays => await DistinctDaysAsync(cap),
            _ => 0
        };
    }

    private async Task<int> DistinctDaysAsync(EscalationLevelCap cap)
    {
        int activityId = cap.TargetActivityId;
        DateTime createdAt = cap.CreatedAt;
        var logs = await (await _db.GetConnectionAsync()).Table<ExpLog>()
            .Where(log => log.Username == cap.Username && log.Game == cap.GameId &&
                log.ActivityId == activityId && log.LoggedAt >= createdAt)
            .ToListAsync();
        return logs.Select(log => log.LoggedAt.ToLocalTime().Date).Distinct().Count();
    }

    private async Task<Activity> CreateUnlockActivityAsync(EscalationLevelCap cap)
    {
        var activity = new Activity
        {
            Username = cap.Username,
            Game = cap.GameId,
            Name = UnlockName(cap.Level, cap.Condition),
            ExpGain = 0,
            Category = "Level Unlock",
            IsActive = true,
            StartDate = DateTime.Now,
            ManualPriority = int.MinValue,
            IsLevelUnlock = true,
            LevelUnlockCapId = cap.Id
        };
        return await _activities.CreateActivityAsync(activity, requireUniqueName: true);
    }

    private async Task ArchiveUnlockActivityAsync(int activityId)
    {
        var activity = await _activities.GetActivityAsync(activityId);
        if (activity == null) return;
        activity.IsActive = false;
        activity.Category = "Expired";
        await _activities.UpdateActivityAsync(activity);
    }

    public static string RequirementText(EscalationLevelCap cap, Activity? target) => cap.RequirementType switch
    {
        LevelCapRequirementType.NotSetUp => $"Set up your Lv {cap.Level} unlock",
        LevelCapRequirementType.UnlockOnce => cap.Condition,
        _ => target?.Name ?? "Missing activity"
    };

    public static string ProgressText(EscalationLevelCap cap, int amount) => cap.RequirementType switch
    {
        LevelCapRequirementType.NotSetUp => "Not set up",
        LevelCapRequirementType.UnlockOnce => $"{Math.Min(amount, 1)} / 1 clicked",
        LevelCapRequirementType.TotalAmount => $"{amount} / {cap.RequiredAmount} times",
        LevelCapRequirementType.TotalDays => $"{amount} / {cap.RequiredAmount} days",
        LevelCapRequirementType.Streak => $"streak {amount} / {cap.RequiredAmount}",
        _ => ""
    };

    private static string UnlockName(int level, string condition) => $"🔓 Lv {level}: {condition}";

    private void EnsureWritable()
    {
        if (!_db.IsReadOnly) return;
        ReadOnlyModeNotifier.ShowBlockedWriteMessage();
        throw new InvalidOperationException("Escalation caps cannot be changed on a read-only device.");
    }

    internal static bool IsMissingSchema(SQLiteException ex) =>
        ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase);
}
