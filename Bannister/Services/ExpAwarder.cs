using Bannister.Models;

namespace Bannister.Services;

public enum ExpAwardMode
{
    Normal,
    StreakCard,
    AutoAward,
    CatchUp
}

public sealed record ExpAwardResult(
    int ExpAwarded,
    int BaseExpRequested,
    int BonusExpRequested,
    bool FirstZeroCountCompletion,
    string BonusDetails,
    string? FailureReason = null,
    bool AlreadyAwarded = false,
    string? CapReason = null,
    int BonusExpAwarded = 0,
    bool EscalationCapLifted = false,
    ExpCapBlock? CapBlock = null)
{
    public bool Succeeded => FailureReason == null;
    public int BaseExpAwarded => ExpAwarded - BonusExpAwarded;
}

public sealed record ExpAwardedEvent(
    string Username,
    string GameId,
    int TotalExpBefore,
    int TotalExpAfter,
    int LevelBefore,
    int LevelAfter);

public sealed class ExpAwardBatch : IAsyncDisposable
{
    private readonly ExpAwarder _owner;
    private readonly object _context;
    private bool _disposed;

    internal ExpAwardBatch(ExpAwarder owner, object context)
    {
        _owner = owner;
        _context = context;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        return _owner.EndBatchAsync(_context);
    }
}

public sealed partial class ExpAwarder(
    DatabaseService db,
    ExpService exp,
    ActivityService activities,
    StreakService streaks,
    NewHabitService newHabits,
    DragonService dragons,
    AttemptService attempts,
    EscalationCapService escalationCaps)
{
    public const int MaxRecommendedFlatExp = 1_000_000;
    public const double MaxRecommendedPercentOfLevel = 200;
    public const int MaxRecommendedMultiplier = 999;

    public static string RecommendationLimitsText =>
        $"Fixed EXP is a whole number from {-MaxRecommendedFlatExp} to {MaxRecommendedFlatExp} (0 is allowed). " +
        $"PercentOfLevel is a nonzero finite percentage from {-MaxRecommendedPercentOfLevel} to {MaxRecommendedPercentOfLevel}; values above 100 are allowed and award more than one level span. " +
        $"Multiplier is a whole number from 1 to {MaxRecommendedMultiplier}. " +
        "Percent scaling cutoff is Lv 1–100. Stops contributing at level is Lv 1–100 or NONE. " +
        "Fixed uses the flat EXP field; PercentOfLevel uses the percent field. Set the unused field to 0. " +
        "The maximum expanded award (including a first zero-count completion) must fit a 32-bit signed integer.";

    public static string? ValidateExpSettings(string rewardType, int flatExp, double percentOfLevel,
        int percentCutoffLevel, int multiplier, int? stopsContributingAtLevel)
    {
        if (rewardType is not ("Fixed" or "PercentOfLevel"))
            return "Reward type must be Fixed or PercentOfLevel.";
        if (flatExp < -MaxRecommendedFlatExp || flatExp > MaxRecommendedFlatExp)
            return $"Fixed EXP {flatExp} is outside the allowed ±{MaxRecommendedFlatExp}.";
        if (!double.IsFinite(percentOfLevel)) return "Percent must be a finite number.";
        if (percentOfLevel < -MaxRecommendedPercentOfLevel || percentOfLevel > MaxRecommendedPercentOfLevel)
            return $"Percent {percentOfLevel} is outside the allowed ±{MaxRecommendedPercentOfLevel}.";
        if (rewardType == "PercentOfLevel" && percentOfLevel == 0)
            return "PercentOfLevel requires a nonzero percent.";
        if (percentCutoffLevel is < 1 or > 100)
            return $"Percent scaling cutoff Lv {percentCutoffLevel} must be 1–100.";
        if (multiplier is < 1 or > MaxRecommendedMultiplier)
            return $"Multiplier {multiplier} must be 1–{MaxRecommendedMultiplier}.";
        if (stopsContributingAtLevel is < 1 or > 100)
            return $"Stops contributing at Lv {stopsContributingAtLevel} must be 1–100 or NONE.";
        double largestBase = rewardType == "Fixed" ? Math.Abs((double)flatExp) :
            ExpEngine.ExpSpanForLevel(percentCutoffLevel) * Math.Abs(percentOfLevel) / 100.0;
        if (largestBase * multiplier * 10 > int.MaxValue)
            return "The expanded award would exceed the supported integer EXP range; reduce the amount or multiplier.";
        return null;
    }
    private sealed class BatchContext(BatchContext? parent)
    {
        public BatchContext? Parent { get; } = parent;
        public Dictionary<string, ExpAwardedEvent> Changes { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly DatabaseService _db = db;
    private readonly SemaphoreSlim _awardLock = new(1);
    private readonly AsyncLocal<BatchContext?> _currentBatch = new();

    public event Func<ExpAwardedEvent, Task>? AwardSucceeded;

    public static ExpAwarder Current =>
        Application.Current?.Handler?.MauiContext?.Services.GetRequiredService<ExpAwarder>()
        ?? throw new InvalidOperationException("ExpAwarder is unavailable.");

    public ExpAwardBatch BeginBatch()
    {
        var context = new BatchContext(_currentBatch.Value);
        _currentBatch.Value = context;
        return new ExpAwardBatch(this, context);
    }

    internal ValueTask EndBatchAsync(object contextObject)
    {
        if (contextObject is not BatchContext context || !ReferenceEquals(_currentBatch.Value, context))
            throw new InvalidOperationException("EXP batch scopes must be disposed in reverse order.");

        _currentBatch.Value = context.Parent;
        if (context.Parent != null)
        {
            foreach (var change in context.Changes.Values)
                AddBatchChange(context.Parent, change);
            return ValueTask.CompletedTask;
        }

        return new ValueTask(RaiseBatchSucceededAsync(context.Changes.Values.ToList()));
    }

    public static int GetBaseExp(Activity activity, int level, ExpAwardMode mode = ExpAwardMode.Normal)
    {
        if (activity.StopsContributingAtLevel is int stopLevel && level >= stopLevel)
            return 0;
        if (activity.RewardType != "PercentOfLevel")
            return activity.ExpGain;

        // Historical rows were allowed to carry a zero percent. ExpEngine intentionally
        // returned +1 for that value; strict editing rules must not change stored awards.
        // A non-finite or unrepresentable percent cannot produce a safe integer award.
        if (!double.IsFinite(activity.PercentOfLevel))
            return 0;
        int calculationLevel = Math.Min(level, activity.PercentCutoffLevel);
        double candidate = ExpEngine.ExpSpanForLevel(calculationLevel) *
            activity.PercentOfLevel / 100.0;
        if (!double.IsFinite(candidate) || candidate is < int.MinValue or > int.MaxValue)
            return 0;
        return mode == ExpAwardMode.StreakCard
            ? ExpEngine.ExpForPercentOfLevel(Math.Min(level, activity.PercentCutoffLevel), activity.PercentOfLevel)
            : ExpEngine.ExpForPercentOfLevel(level, activity.PercentOfLevel, activity.PercentCutoffLevel);
    }

    public static long GetCompletionPreviewExp(Activity activity, int level) =>
        (long)GetBaseExp(activity, level) * activity.Multiplier;

    public static int FixedExpForMeaningfulLevel(int meaningfulLevel)
    {
        if (meaningfulLevel is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(meaningfulLevel), "Meaningful level must be 1–100.");
        return meaningfulLevel * 2;
    }

    public static bool UsesMeaningfulLevelFormula(Activity activity) =>
        activity.RewardType == "Fixed" && activity.MeaningfulUntilLevel is >= 1 and <= 100 &&
        activity.ExpGain == FixedExpForMeaningfulLevel(activity.MeaningfulUntilLevel);

    public static string? ResolveFixedCalibrationReward(ExpCalibrationChange change,
        int existingMeaningfulLevel, out int meaningfulLevel, out int flatExp)
    {
        meaningfulLevel = existingMeaningfulLevel;
        flatExp = 0;
        string directive = (change.FixedRewardDirective ?? "").Trim();
        if (change.RewardType == "PercentOfLevel")
            return directive.Equals("NONE", StringComparison.OrdinalIgnoreCase)
                ? null : "PercentOfLevel requires NONE in the fixed reward field.";
        if (change.RewardType != "Fixed") return "Reward type must be Fixed or PercentOfLevel.";
        if (int.TryParse(directive, out int level) && level is >= 1 and <= 100)
        {
            meaningfulLevel = level;
            flatExp = FixedExpForMeaningfulLevel(level);
            return null;
        }
        string[] parts = directive.Split(':');
        if (parts.Length == 3 && parts[0].Equals("CUSTOM", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(parts[1], out level) && level is >= 1 and <= 100 &&
            int.TryParse(parts[2], out int customExp))
        {
            meaningfulLevel = level;
            flatExp = customExp;
            return null;
        }
        return "Fixed reward must be a meaningful level 1–100 or CUSTOM:<level>:<EXP>.";
    }

    public static string? ValidateCalibrationSettings(ExpCalibrationChange change, int? existingStop)
    {
        string? stopError = change.ResolveStopLevel(existingStop, out int? stop);
        if (stopError != null) return stopError;
        string? fixedError = ResolveFixedCalibrationReward(change, 100, out _, out int flatExp);
        if (fixedError != null) return fixedError;
        if (change.RewardType == "Fixed" && change.PercentOfLevel != 0)
            return "Fixed rewards require 0 in the percent field.";
        return ValidateExpSettings(change.RewardType, flatExp, change.PercentOfLevel,
            change.PercentCutoffLevel, change.Multiplier, stop);
    }

    public async Task<ExpAwardResult> AwardAsync(
        string username,
        Activity activity,
        ExpAwardMode mode = ExpAwardMode.Normal,
        string? gameId = null,
        int? displayedLevel = null,
        int? effectiveMultiplier = null,
        string? logDescription = null,
        DateTime? loggedAt = null,
        Func<Activity, Task>? onZeroCountCompleted = null,
        bool checkDragon = true,
        Func<SQLite.SQLiteConnection, bool>? markAward = null, SpotAwardTarget? spotTarget = null)
    {
        await _awardLock.WaitAsync();
        int awarded = 0, baseRequested = 0, bonusRequested = 0, bonusAwarded = 0;
        int totalExpBefore = 0;
        int levelBefore = 0;
        string? resolvedGameId = null;
        bool capturedBefore = false;
        bool firstZeroCount = false;
        bool escalationCapLifted = false;
        string bonusDetails = "";
        string? capReason = null;
        ExpCapBlock? capBlock = null;
        try
        {
            if (_db.IsReadOnly)
            {
                ReadOnlyModeNotifier.ShowBlockedWriteMessage();
                return new(0, 0, 0, false, "", "EXP cannot be awarded on a read-only device.");
            }

            gameId ??= activity.Game;
            resolvedGameId = gameId;
            totalExpBefore = await exp.GetTotalExpAsync(username, gameId);
            levelBefore = ExpEngine.GetProgress(totalExpBefore).level;
            capturedBefore = true;
            int level = displayedLevel ?? (await exp.GetProgressAsync(username, gameId)).level;
            bool outgrown = activity.StopsContributingAtLevel is int stopLevel && levelBefore >= stopLevel;
            int baseExp = outgrown ? 0 : GetBaseExp(activity, level, mode);
            if (outgrown)
                capReason = $"No EXP: {activity.Name} stopped contributing at Lv {activity.StopsContributingAtLevel}";
            bool backdatedMode = mode is ExpAwardMode.AutoAward or ExpAwardMode.CatchUp;
            int multiplier = Math.Max(1, effectiveMultiplier ?? activity.Multiplier);
            var spotApplicationDay = SpotActivityApplications.ApplicationDay(loggedAt);
            firstZeroCount = mode != ExpAwardMode.CatchUp && activity.IsZeroCount && activity.TimesCompleted == 0;
            long requested = (long)baseExp * multiplier * (firstZeroCount ? 10 : 1);
            if (requested is < int.MinValue or > int.MaxValue ||
                (long)totalExpBefore + requested is < int.MinValue or > int.MaxValue)
            {
                baseExp = 0;
                requested = 0;
            }
            baseRequested = (int)requested;
            bool combinedEntry = firstZeroCount || mode is ExpAwardMode.StreakCard or ExpAwardMode.AutoAward;
            string displayName = activity.IsImageOnly ? "" : activity.Name;
            int entries = combinedEntry ? 1 : multiplier;
            if (entries <= 0 && markAward != null)
                return new(0, 0, 0, false, "", "The activity must have a positive multiplier for a one-time award.");
            for (int i = 0; i < entries; i++)
            {
                string description = mode switch
                {
                    ExpAwardMode.AutoAward => $"{activity.Name} (Auto Award)",
                    ExpAwardMode.CatchUp when multiplier > 1 => $"{activity.Name} (Catch-Up {i + 1}/{multiplier})",
                    ExpAwardMode.CatchUp => $"{activity.Name} (Catch-Up)",
                    _ => logDescription ?? displayName
                };
                var applied = await exp.ApplyExpAsync(username, gameId, description,
                    combinedEntry ? baseRequested : baseExp, activity.Id, loggedAt, i == 0 ? markAward : null,
                    spotCompletionUnits: combinedEntry ? multiplier : 1,
                    spotApplicationDay: spotApplicationDay, spotTarget: i == 0 ? spotTarget : null);
                if (applied.AlreadyAwarded)
                    return new(0, 0, 0, false, "", AlreadyAwarded: true);
                awarded += applied.Awarded;
                capReason ??= applied.CapReason;
                if (applied.CapBlock is { } block)
                    capBlock = capBlock == null ? block : capBlock with
                    {
                        Requested = capBlock.Requested + block.Requested,
                        Added = capBlock.Added + block.Added
                    };
            }

            if (activity.IsStreakTracked)
                await streaks.RecordActivityUsageAsync(username, gameId, activity.Id, activity.Name, activity, loggedAt);
            if (activity.HabitType != "None")
                await activities.RecordHabitCompletionAsync(activity, loggedAt);
            bool requiredStreak = activity.HasLevelCap;
            if (activity.OptOutDisplayDayStreak && !requiredStreak)
                requiredStreak = (await escalationCaps.GetCapsAsync(username, gameId))
                    .Any(cap => cap.TargetActivityId == activity.Id &&
                        cap.RequirementType == LevelCapRequirementType.Streak && !cap.LiftedAt.HasValue);
            await activities.RecordDisplayDayStreakAsync(activity, loggedAt, requiredStreak);

            activity.TimesCompleted = (int)Math.Min(int.MaxValue,
                (long)activity.TimesCompleted + multiplier);
            if (firstZeroCount)
            {
                activity.IsZeroCount = false;
                activity.ZeroCountCompletedAt = DateTime.Now;
                activity.Category = "Misc";
            }
            await activities.UpdateActivityAsync(activity);
            escalationCapLifted = await escalationCaps.CompleteRequirementsForActivityAsync(username, activity);
            if (activity.HasLevelCap)
                await exp.RefreshCapPeriodsAfterCompletionAsync(username, gameId);
            if (firstZeroCount && onZeroCountCompleted != null)
                await onZeroCountCompleted(activity);

            if (backdatedMode)
                await newHabits.RecordHabitDoneAsync(activity.Id, loggedAt);
            else
                await RecordDailyNewHabitProgressAsync(username, activity.Id);

            if (baseExp > 0)
            {
                int bonus = ActivityService.CalculateStreakBonus(activity.DisplayDayStreak);
                if (bonus > 0)
                {
                    string suffix = mode switch
                    {
                        ExpAwardMode.AutoAward => "Auto Award Streak Bonus",
                        ExpAwardMode.CatchUp => "Catch-Up Streak Bonus",
                        _ => "Streak Bonus"
                    };
                    var applied = await exp.ApplyExpAsync(username, gameId, $"{displayName} ({suffix})",
                        bonus, activity.Id, loggedAt);
                    awarded += applied.Awarded;
                    bonusAwarded += applied.Awarded;
                    bonusRequested = bonus;
                    capReason ??= applied.CapReason;
                    if (applied.CapBlock is { } block)
                        capBlock = capBlock == null ? block : capBlock with
                        {
                            Requested = capBlock.Requested + block.Requested,
                            Added = capBlock.Added + block.Added
                        };
                    string prefix = mode == ExpAwardMode.AutoAward ? "??" : "";
                    bonusDetails = $"{prefix} {displayName} streak bonus ({activity.DisplayDayStreak} days): +{applied.Awarded}";
                }
            }

            if (checkDragon)
            {
                var progress = await exp.GetProgressAsync(username, gameId);
                await CheckDragonVictoryAsync(username, gameId, progress.level);
            }

            int totalExpAfter = await exp.GetTotalExpAsync(username, gameId);
            int levelAfter = ExpEngine.GetProgress(totalExpAfter).level;
            await PublishAwardSucceededAsync(new ExpAwardedEvent(
                username, gameId, totalExpBefore, totalExpAfter, levelBefore, levelAfter));

            return new(awarded, baseRequested, bonusRequested, firstZeroCount, bonusDetails,
                CapReason: capReason, BonusExpAwarded: bonusAwarded,
                EscalationCapLifted: escalationCapLifted, CapBlock: capBlock);
        }
        catch (Exception ex)
        {
            if (_currentBatch.Value != null && capturedBefore && resolvedGameId != null)
            {
                try
                {
                    int totalExpAfter = await exp.GetTotalExpAsync(username, resolvedGameId);
                    if (totalExpAfter != totalExpBefore)
                    {
                        AddBatchChange(_currentBatch.Value, new ExpAwardedEvent(
                            username, resolvedGameId, totalExpBefore, totalExpAfter, levelBefore,
                            ExpEngine.GetProgress(totalExpAfter).level));
                    }
                }
                catch (Exception batchEx)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to capture partial EXP batch change: {batchEx.Message}");
                }
            }
            return new(awarded, baseRequested, bonusRequested, firstZeroCount, bonusDetails, ex.Message,
                CapReason: capReason, BonusExpAwarded: bonusAwarded);
        }
        finally
        {
            _awardLock.Release();
        }
    }

    private Task PublishAwardSucceededAsync(ExpAwardedEvent change)
    {
        if (_currentBatch.Value == null)
            return RaiseAwardSucceededAsync(change);

        AddBatchChange(_currentBatch.Value, change);
        return Task.CompletedTask;
    }

    private static void AddBatchChange(BatchContext context, ExpAwardedEvent change)
    {
        string key = $"{change.Username}\0{change.GameId}";
        if (context.Changes.TryGetValue(key, out var existing))
        {
            context.Changes[key] = existing with
            {
                TotalExpAfter = change.TotalExpAfter,
                LevelAfter = change.LevelAfter
            };
        }
        else
        {
            context.Changes.Add(key, change);
        }
    }

    private async Task RaiseBatchSucceededAsync(IReadOnlyList<ExpAwardedEvent> changes)
    {
        foreach (var change in changes)
            await RaiseAwardSucceededAsync(change);
    }

    private async Task RaiseAwardSucceededAsync(ExpAwardedEvent change)
    {
        var handlers = AwardSucceeded?.GetInvocationList()
            .Cast<Func<ExpAwardedEvent, Task>>()
            .ToList();
        if (handlers == null || handlers.Count == 0) return;

        await Task.WhenAll(handlers.Select(async handler =>
        {
            try
            {
                await handler(change);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"EXP award listener failed: {ex.Message}");
            }
        }));
    }

    public async Task<bool> CheckDragonVictoryAsync(string username, string gameId, int level)
    {
        if (level < 100 || await dragons.IsDragonSlainAsync(username, gameId))
            return false;

        await dragons.SlayDragonAsync(username, gameId);
        var dragon = await dragons.GetDragonAsync(username, gameId);
        if (dragon != null)
            await attempts.MarkAttemptSuccessfulAsync(username, gameId, dragon.Title);
        return true;
    }

    public async Task<int> ApplyEscalationPenaltyAsync(string username, string gameId)
    {
        var (level, expInto, _) = await exp.GetProgressAsync(username, gameId);
        int loss = level >= 2
            ? ExpEngine.TotalExpAtLevelStart(level) - ExpEngine.TotalExpAtLevelStart(level - 2) + expInto
            : level == 1 ? expInto : 0;
        if (loss > 0)
            await ApplyAdjustmentAsync(username, gameId, "? Meaningful Escalation Penalty", -loss);
        return loss;
    }

    public Task ApplyAdjustmentAsync(string username, string gameId, string description, int amount, int activityId = 0) =>
        exp.ApplyExpAsync(username, gameId, description, amount, activityId);

    public Task<(bool leveledDown, int fromLevel, int toLevel, int expLost)> ApplyStreakBreakLevelDownAsync(
        string username, string gameId, Activity activity) =>
        exp.HandleStreakBreakLevelDownAsync(username, gameId, activity);

    public async Task<int> ImportSharedExpAsync(string username,
        IEnumerable<SyncService.SharedExpRecordDto> expRecords, IEnumerable<SyncService.SharedExpStateDto> expStates)
    {
        // Insert EXP records not already present in the actual ExpLog table.
        var conn = await _db.GetConnectionAsync();
        int expInserted = 0;
        foreach (var rec in expRecords)
        {
            string timestampRaw = rec.TimestampRaw ?? ExpLog.ToStorageText(rec.Timestamp);
            var existing = await conn.Table<ExpLog>()
                .Where(r => r.Username == username &&
                    r.Game == rec.GameId &&
                    r.ActivityName == rec.ActivityName &&
                    r.LoggedAtRaw == timestampRaw)
                .FirstOrDefaultAsync();
            if (existing != null) continue;

            var state = await conn.Table<ExpState>()
                .Where(s => s.Username == username &&
                    s.Game == rec.GameId)
                .FirstOrDefaultAsync();
            int totalBefore = state?.TotalExp ?? 0;
            var (levelBefore, _, _) = ExpEngine.GetProgress(totalBefore);
            var (levelAfter, _, _) = ExpEngine.GetProgress(
                totalBefore + rec.ExpGained);
            await conn.InsertAsync(new ExpLog
            {
                Username = username,
                Game = rec.GameId,
                ActivityName = rec.ActivityName,
                DeltaExp = rec.ExpGained,
                TotalExp = totalBefore + rec.ExpGained,
                LevelBefore = levelBefore,
                LevelAfter = levelAfter,
                LoggedAtRaw = timestampRaw
            });
            expInserted++;
        }

        // ExpState stores TotalExp; game level is derived by ExpEngine.
        foreach (var state in expStates)
        {
            var localState = await conn.Table<ExpState>()
                .Where(s => s.Username == username &&
                    s.Game == state.GameId)
                .FirstOrDefaultAsync();
            if (localState == null)
            {
                await conn.InsertAsync(new ExpState
                {
                    Username = username,
                    Game = state.GameId,
                    TotalExp = state.TotalExp,
                    UpdatedAt = state.LastUpdated
                });
            }
            else if (state.TotalExp > localState.TotalExp)
            {
                localState.TotalExp = state.TotalExp;
                localState.UpdatedAt = state.LastUpdated;
                await conn.UpdateAsync(localState);
            }
        }

        return expInserted;
    }

    public async Task<bool> DeleteLogEntryAsync(string username, string gameId, int id)
    {
        var conn = await _db.GetConnectionAsync();
        bool deleted = false;
        await conn.RunInTransactionAsync(db =>
        {
            var log = db.Table<ExpLog>().FirstOrDefault(row => row.Id == id && row.Username == username && row.Game == gameId);
            if (log == null) return;

            var state = db.Table<ExpState>().FirstOrDefault(row => row.Username == username && row.Game == gameId);
            if (state != null)
            {
                state.TotalExp -= log.DeltaExp;
                state.UpdatedAt = DateTime.UtcNow;
                db.Update(state);
            }

            db.Delete(log);
            deleted = true;
        });
        return deleted;
    }

    /// <summary>
    /// Record that a habit's positive activity was completed.
    /// ONLY increments the streak counter - does NOT graduate or change allowance.
    /// Graduation happens only when entering the Habits page.
    /// </summary>
    private async Task RecordDailyNewHabitProgressAsync(string username, int activityId)
    {
        try
        {
            var conn = await _db.GetConnectionAsync();
            if (!_db.IsReadOnly) await conn.CreateTableAsync<NewHabit>();
            
            var habit = (await _db.ReadExistingColumnsAsync<NewHabit>(
                "WHERE Username = ? AND PositiveActivityId = ? AND Status = 'active' LIMIT 1",
                username, activityId)).FirstOrDefault();

            if (habit == null) return;

            var today = DateTime.UtcNow.Date;

            if (habit.LastAppliedDate.HasValue && habit.LastAppliedDate.Value.Date == today)
            {
                System.Diagnostics.Debug.WriteLine($"[NEWHABIT] Already recorded today for {habit.HabitName}");
                return;
            }

            bool isConsecutive = habit.LastAppliedDate.HasValue 
                && (today - habit.LastAppliedDate.Value.Date).TotalDays == 1;

            if (isConsecutive || habit.ConsecutiveDays == 0)
            {
                habit.ConsecutiveDays++;
            }
            else
            {
                habit.ConsecutiveDays = 1;
            }

            habit.LastAppliedDate = today;

            // NOTE: We do NOT graduate here anymore.
            // Graduation only happens in the Habits page with user confirmation.
            // This method ONLY updates the streak counter.

            await conn.UpdateAsync(habit);
            System.Diagnostics.Debug.WriteLine($"[NEWHABIT] Recorded day {habit.ConsecutiveDays}/{habit.DaysToGraduate} for {habit.HabitName}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[NEWHABIT] Error recording progress: {ex.Message}");
        }
    }

}
