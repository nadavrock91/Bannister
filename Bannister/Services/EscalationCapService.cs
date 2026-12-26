using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed record EscalationCapProgress(
    EscalationLevelCap Cap,
    Activity? TargetActivity,
    int CurrentAmount,
    LevelCapEvaluation Evaluation,
    string RequirementText,
    string ProgressText,
    int? RenewalDaysRemaining = null,
    int? DaysWaiting = null,
    int RenewalPeriodDays = 0,
    bool IsStale = false)
{
    public string RenewalText => IsStale ? "Stale: waiting for your decision"
        : RenewalDaysRemaining is int days ? $"Renews in {days} days" : "";
}

public sealed class EscalationCapService(
    DatabaseService db,
    ActivityService activities,
    AppSettingsService settings)
{
    private readonly DatabaseService _db = db;
    private readonly ActivityService _activities = activities;
    private bool _renewalSchemaVerified;

    public async Task<int> GetGlobalRenewalDaysAsync(string username) =>
        ParseRenewalDays(await settings.GetAsync(username, AppSettingsService.EscalationRenewalDaysKey), 90);

    public async Task<int> GetEffectiveRenewalDaysAsync(string username, string gameId)
    {
        int global = await GetGlobalRenewalDaysAsync(username);
        return ParseRenewalDays(await settings.GetAsync(username,
            AppSettingsService.EscalationRenewalDaysGameKey(gameId)), global);
    }

    private static int ParseRenewalDays(string? value, int fallback) =>
        int.TryParse(value, out int days) && days is >= 1 and <= 3650 ? days : fallback;

    public static int NextMilestone(int currentLevel) =>
        Math.Max(10, (currentLevel / 10 + 1) * 10);

    public async Task<List<EscalationLevelCap>> GetCapsAsync(string username, string gameId)
    {
        try
        {
            var conn = await _db.GetConnectionAsync();
            if (_db.IsReadOnly && !_renewalSchemaVerified)
            {
                await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM escalation_level_caps WHERE " +
                    "RenewalStartedAtUtc IS NOT NULL OR RenewalPeriodDays IS NOT NULL OR " +
                    "RenewalStoppedAtUtc IS NOT NULL");
                await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM escalation_cap_retirements");
                _renewalSchemaVerified = true;
            }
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
        EscalationCapDecisionCache.Invalidate(username, gameId);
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
        cap.RenewalStartedAtUtc = cap.CreatedAt;
        cap.RenewalPeriodDays = 0;
        cap.RenewalStoppedAtUtc = null;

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
        EscalationCapDecisionCache.Invalidate(cap.Username, cap.GameId);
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
        EscalationCapDecisionCache.Invalidate(cap.Username, cap.GameId);
    }

    public async Task<List<EscalationCapRetirement>> GetRetirementsAsync(string username, string gameId)
    {
        try
        {
            var conn = await _db.GetConnectionAsync();
            return (await conn.Table<EscalationCapRetirement>()
                .Where(row => row.Username == username && row.GameId == gameId).ToListAsync())
                .OrderByDescending(row => row.ExpiredAtUtc).ToList();
        }
        catch (SQLiteException ex) when (_db.IsReadOnly && IsMissingSchema(ex))
        {
            throw new InvalidOperationException(
                "This secondary device needs a fresh sync before expired cap history can be shown.", ex);
        }
    }

    public async Task ExtendAsync(EscalationLevelCap cap, int days)
    {
        EnsureWritable();
        if (days is < 1 or > 3650)
            throw new InvalidOperationException("Choose 1 to 3650 renewal days.");
        Activity? target = cap.TargetActivityId > 0
            ? await _activities.GetActivityAsync(cap.TargetActivityId) : null;
        if (await CurrentAmountAsync(cap, target) >= cap.RequiredAmount)
            throw new InvalidOperationException("This requirement has already been met.");
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(connection =>
        {
            var current = connection.Find<EscalationLevelCap>(cap.Id)
                ?? throw new InvalidOperationException("This escalation cap was removed.");
            int currentId = current.Id;
            string currentUsername = current.Username;
            string currentGameId = current.GameId;
            if (current.RequirementType == LevelCapRequirementType.NotSetUp ||
                current.LiftedAt.HasValue || current.RenewalStoppedAtUtc.HasValue ||
                current.RenewalStartedAtUtc != cap.RenewalStartedAtUtc ||
                current.RenewalPeriodDays != cap.RenewalPeriodDays ||
                connection.Table<LevelCapPeriod>().FirstOrDefault(period =>
                    period.IsEscalation && period.CapId == currentId &&
                    period.Username == currentUsername && period.GameId == currentGameId) != null)
                throw new InvalidOperationException("This cap changed, was reached or was lifted. Reopen its status.");
            current.RenewalStartedAtUtc = DateTime.UtcNow;
            current.RenewalPeriodDays = days;
            connection.Update(current);
        });
        EscalationCapDecisionCache.Invalidate(cap.Username, cap.GameId);
    }

    public async Task<EscalationLevelCap> RetireAsync(EscalationCapProgress stale)
    {
        EnsureWritable();
        var cap = stale.Cap;
        if (!stale.IsStale)
            throw new InvalidOperationException("This cap is not stale.");
        Activity? target = cap.TargetActivityId > 0
            ? await _activities.GetActivityAsync(cap.TargetActivityId) : null;
        if (await CurrentAmountAsync(cap, target) >= cap.RequiredAmount)
            throw new InvalidOperationException("This requirement has already been met.");
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(connection =>
        {
            var current = connection.Find<EscalationLevelCap>(cap.Id)
                ?? throw new InvalidOperationException("This escalation cap was removed.");
            int currentId = current.Id;
            string currentUsername = current.Username;
            string currentGameId = current.GameId;
            if (current.RequirementType == LevelCapRequirementType.NotSetUp ||
                current.LiftedAt.HasValue || current.RenewalStoppedAtUtc.HasValue ||
                current.RenewalStartedAtUtc != cap.RenewalStartedAtUtc ||
                current.RenewalPeriodDays != cap.RenewalPeriodDays ||
                connection.Table<LevelCapPeriod>().FirstOrDefault(period =>
                    period.IsEscalation && period.CapId == currentId &&
                    period.Username == currentUsername && period.GameId == currentGameId) != null)
                throw new InvalidOperationException("This cap changed, was reached or was lifted. Reopen its status.");
            var now = DateTime.UtcNow;
            if (current.RenewalStartedAtUtc is not DateTime start ||
                (now - start).TotalDays < stale.RenewalPeriodDays)
                throw new InvalidOperationException("This cap is no longer stale.");
            connection.Insert(new EscalationCapRetirement
            {
                Username = current.Username, GameId = current.GameId, CapId = current.Id,
                Level = current.Level, RequirementType = current.RequirementType,
                Condition = current.Condition, TargetActivityId = current.TargetActivityId,
                RequiredAmount = current.RequiredAmount, BaselineAmount = current.BaselineAmount,
                CreatedAt = current.CreatedAt,
                RenewalStartedAtUtc = current.RenewalStartedAtUtc ?? now,
                ExpiredAtUtc = now, ExpiredAfterDays = stale.DaysWaiting ?? 0,
                RequirementText = stale.RequirementText, ProgressText = stale.ProgressText
            });
            if (current.UnlockActivityId > 0)
            {
                var unlock = connection.Find<Activity>(current.UnlockActivityId);
                if (unlock != null)
                {
                    unlock.IsActive = false;
                    unlock.Category = "Expired";
                    connection.Update(unlock);
                }
            }
            current.RequirementType = LevelCapRequirementType.NotSetUp;
            current.Condition = "";
            current.TargetActivityId = 0;
            current.RequiredAmount = 1;
            current.BaselineAmount = 0;
            current.UnlockActivityId = 0;
            current.LiftedAt = null;
            current.RenewalStartedAtUtc = null;
            current.RenewalPeriodDays = 0;
            current.RenewalStoppedAtUtc = null;
            connection.Update(current);
            ExpService.RefreshCapPeriods(connection, current.Username, current.GameId);
            cap = current;
        });
        EscalationCapDecisionCache.Invalidate(cap.Username, cap.GameId);
        return cap;
    }

    public async Task<List<EscalationCapProgress>> GetProgressAsync(
        string username, string gameId, int currentLevel, bool enabled)
    {
        var caps = await GetCapsAsync(username, gameId);
        var conn = await _db.GetConnectionAsync();
        int totalExp = await new ExpService(_db).GetTotalExpAsync(username, gameId);
        List<LevelCapPeriod> periods;
        try
        {
            periods = await conn.Table<LevelCapPeriod>()
                .Where(period => period.Username == username && period.GameId == gameId &&
                    period.IsEscalation).ToListAsync();
        }
        catch (SQLiteException ex) when (_db.IsReadOnly && IsMissingSchema(ex))
        {
            throw new InvalidOperationException("This secondary device needs a fresh sync before cap renewal can be shown.", ex);
        }
        int defaultDays = await GetEffectiveRenewalDaysAsync(username, gameId);
        DateTime now = DateTime.UtcNow;
        var result = new List<EscalationCapProgress>();
        foreach (var cap in caps)
        {
            Activity? target = cap.TargetActivityId > 0
                ? await _activities.GetActivityAsync(cap.TargetActivityId)
                : null;
            int amount = await CurrentAmountAsync(cap, target);
            var evaluation = ExpService.EvaluateLevelCap(cap, currentLevel, amount, totalExp, enabled);
            bool reached = evaluation.IsBlocking || periods.Any(period => period.CapId == cap.Id);
            bool fulfilled = cap.LiftedAt.HasValue ||
                (cap.RequirementType != LevelCapRequirementType.NotSetUp && amount >= cap.RequiredAmount);
            if ((reached || fulfilled) && cap.RenewalStoppedAtUtc == null && !_db.IsReadOnly)
            {
                cap.RenewalStoppedAtUtc = now;
                await conn.ExecuteAsync(
                    "UPDATE escalation_level_caps SET RenewalStoppedAtUtc = ? " +
                    "WHERE Id = ? AND RenewalStoppedAtUtc IS NULL", now, cap.Id);
            }
            int? remaining = null;
            int? waiting = null;
            int duration = cap.RenewalPeriodDays > 0 ? cap.RenewalPeriodDays : defaultDays;
            bool stale = false;
            if (cap.RequirementType != LevelCapRequirementType.NotSetUp &&
                !reached && !fulfilled && cap.RenewalStoppedAtUtc == null)
            {
                if (cap.RenewalStartedAtUtc == null && _db.IsReadOnly)
                    throw new InvalidOperationException("This secondary device needs a fresh sync before cap renewal can be shown.");
                if (cap.RenewalStartedAtUtc == null)
                {
                    cap.RenewalStartedAtUtc = now;
                    await conn.ExecuteAsync(
                        "UPDATE escalation_level_caps SET RenewalStartedAtUtc = ? " +
                        "WHERE Id = ? AND RenewalStartedAtUtc IS NULL", now, cap.Id);
                }
                DateTime started = cap.RenewalStartedAtUtc ?? now;
                double elapsed = Math.Max(0, (now - started).TotalDays);
                waiting = (int)Math.Floor(elapsed);
                stale = elapsed >= duration;
                remaining = stale ? 0 : (int)Math.Ceiling(duration - elapsed);
            }
            result.Add(new(cap, target, amount, evaluation,
                RequirementText(cap, target), ProgressText(cap, amount),
                remaining, waiting, duration, stale));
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
                cap.RenewalStoppedAtUtc = cap.LiftedAt;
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
        foreach (var streakCap in caps.Where(c => c.TargetActivityId == activity.Id &&
            c.RequirementType == LevelCapRequirementType.Streak))
        {
            if (streakCap.RenewalStoppedAtUtc == null &&
                await CurrentAmountAsync(streakCap, activity) >= streakCap.RequiredAmount)
                streakCap.RenewalStoppedAtUtc = DateTime.UtcNow;
            await (await _db.GetConnectionAsync()).RunInTransactionAsync(connection =>
            {
                connection.Update(streakCap);
                ExpService.RefreshCapPeriods(connection, username, activity.Game);
            });
        }
        if (lifted || caps.Any(cap => cap.TargetActivityId == activity.Id &&
            cap.RequirementType == LevelCapRequirementType.Streak))
            EscalationCapDecisionCache.Invalidate(username, activity.Game);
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
        return await (await _db.GetConnectionAsync()).ExecuteScalarAsync<int>(
            "SELECT COUNT(DISTINCT date(LoggedAt, 'localtime')) FROM exp_log " +
            "WHERE Username = ? AND Game = ? AND ActivityId = ? " +
            "AND LoggedAt >= ? AND date(LoggedAt) IS NOT NULL",
            cap.Username, cap.GameId, activityId, createdAt);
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

    public static string RequirementText(EscalationLevelCap cap, Activity? target) => target?.IsImageOnly == true
        ? "Private activity" : cap.RequirementType switch
    {
        LevelCapRequirementType.NotSetUp => $"Set up your Lv {cap.Level} unlock",
        LevelCapRequirementType.UnlockOnce => cap.Condition,
        _ => target?.Name ?? "Missing activity"
    };

    public static string PlainRequirementText(LevelCapRequirementType type, string subject, int amount)
    {
        string name = subject.Replace('_', ' ').Trim();
        if (name.Length > 0) name = char.ToUpperInvariant(name[0]) + name[1..];
        return type switch
        {
            LevelCapRequirementType.UnlockOnce => $"Do once: {name}",
            LevelCapRequirementType.TotalAmount => $"Complete {name} {amount} times",
            LevelCapRequirementType.TotalDays => $"Do {name} on {amount} different days",
            LevelCapRequirementType.Streak => $"Reach a {amount}-day streak on {name}",
            _ => name
        };
    }

    public static string PlainRequirementText(EscalationLevelCap cap, Activity? target) =>
        PlainRequirementText(cap.RequirementType, RequirementText(cap, target), cap.RequiredAmount);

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
