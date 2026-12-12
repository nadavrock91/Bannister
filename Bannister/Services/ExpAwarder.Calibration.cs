using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed partial class ExpAwarder
{
    private sealed class CalibrationSnapshot
    {
        public CalibrationSnapshot() { }
        public ExpState? State { get; set; }
        public List<ExpLog> Logs { get; set; } = [];
        public List<ActivityExpSetting> Activities { get; set; } = [];
    }

    private sealed class ActivityExpSetting
    {
        public ActivityExpSetting() { }
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string RewardType { get; set; } = "Fixed";
        public int ExpGain { get; set; }
        public int MeaningfulUntilLevel { get; set; }
        public double PercentOfLevel { get; set; }
        public int PercentCutoffLevel { get; set; }
        public int Multiplier { get; set; }
        public bool IsZeroCount { get; set; }
    }

    public async Task<string> BuildCalibrationPromptAsync(Game game)
    {
        var tiers = await meanings.GetTiersAsync(game.Username, game.GameId);
        if (tiers.Count != 10)
            throw new InvalidOperationException("Complete all ten level meaning tiers before calibrating EXP.");
        var reflections = await meanings.GetReflectionsAsync(game.Username, game.GameId);
        var points = await meanings.GetGamePointsAsync(game, includeAllVisibilities: true);
        var activityRows = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(item => item.Game == game.GameId).OrderBy(item => item.Id).ToList();
        var conn = await db.GetConnectionAsync();
        var logs = await conn.Table<ExpLog>()
            .Where(item => item.Username == game.Username && item.Game == game.GameId).ToListAsync();
        var periods = await ReadCapPeriodsAsync(conn, game.Username, game.GameId, db.IsReadOnly);
        int total = await exp.GetTotalExpAsync(game.Username, game.GameId);
        int level = ExpEngine.GetProgress(total).level;
        var sb = new StringBuilder();
        sb.AppendLine("Assess whether my game level matches my real-world behaviour. Be honest, not flattering. Recommend activity EXP settings that make the level meaning ladder reflect what I actually do. Do not invent activities.");
        sb.AppendLine($"Game: {game.DisplayName} (key {game.GameId}); current Lv {level}; total EXP {total}.");
        sb.AppendLine("Full level meaning ladder:");
        foreach (var tier in tiers)
            sb.AppendLine($"- Lv {tier.StartLevel}: {tier.Title} | In real life: {tier.InRealLife} | How it feels: {tier.HowItFeels} | Example: {tier.Example} | Next difference: {tier.NextDifference}");
        sb.AppendLine("Reflections that did not feel true:");
        foreach (var reflection in reflections.Where(item => item.DoesNotFeelTrue))
            sb.AppendLine($"- Lv {reflection.StartLevel} ({reflection.CreatedAt:d}): {reflection.Text}");
        sb.AppendLine("Context Game data points:");
        foreach (var point in points)
            sb.AppendLine($"- Priority {point.Priority}: {point.Text}");
        sb.AppendLine("Activities and current EXP settings:");
        sb.AppendLine("Award rules: a first zero-count completion expands base EXP tenfold; streak milestone bonuses are +5/+10/+20/+30/+50/+75/+100/+200/+300/+500/+1000 EXP at 3/5/7/10/14/21/30/60/90/180/365 days respectively. Negative and penalty log rows are retained during replay.");
        foreach (var activity in activityRows)
            sb.AppendLine($"- ID {activity.Id} | {activity.Name} | category {activity.Category} | {(activity.IsActive ? "Active" : "Inactive")} | {activity.RewardType} | flat {activity.ExpGain} | meaningful until Lv {activity.MeaningfulUntilLevel} | percent {activity.PercentOfLevel.ToString(CultureInfo.InvariantCulture)} | cutoff Lv {activity.PercentCutoffLevel} | multiplier {activity.Multiplier} | zero-count {activity.IsZeroCount} | streak tracked {activity.IsStreakTracked} | current display streak {activity.DisplayDayStreak} | auto-award {activity.AutoAwardFrequency} {activity.AutoAwardDays} | display {activity.DisplayDaysOfWeek} day {activity.DisplayDayOfMonth}");
        sb.AppendLine("EXP history by activity (awards, total, first/last, share of current total, last 30 days):");
        foreach (var activity in activityRows)
        {
            var own = logs.Where(item => item.ActivityId == activity.Id).OrderBy(item => item.LoggedAt).ToList();
            int sum = own.Sum(item => item.DeltaExp);
            double share = total == 0 ? 0 : 100.0 * sum / total;
            int recentDays = own.Where(item => item.LoggedAt >= DateTime.UtcNow.AddDays(-30))
                .Select(item => item.LoggedAt.ToLocalTime().Date).Distinct().Count();
            sb.AppendLine($"- ID {activity.Id} | {activity.Name} | {own.Count} awards/log rows | {sum} EXP | {(own.Count == 0 ? "none" : own[0].LoggedAt.ToLocalTime().ToString("d"))} to {(own.Count == 0 ? "none" : own[^1].LoggedAt.ToLocalTime().ToString("d"))} | {share:F1}% | active on {recentDays} of last 30 days");
        }
        sb.AppendLine("EXP totals per local month:");
        foreach (var group in logs.GroupBy(item => item.LoggedAt.ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture)).OrderBy(item => item.Key))
            sb.AppendLine($"- {group.Key}: {group.Sum(item => item.DeltaExp)} EXP");
        sb.AppendLine("Level caps and recorded blocking periods:");
        foreach (var activity in activityRows.Where(item => item.HasLevelCap))
            sb.AppendLine($"- Activity cap Lv {activity.LevelCapAt}: {activity.Name}, streak {activity.DisplayDayStreak}/{activity.LevelCapStreakRequired}");
        foreach (var cap in await escalationCaps.GetProgressAsync(game.Username, game.GameId, level, game.UseEscalationCaps))
            sb.AppendLine($"- Escalation Lv {cap.Cap.Level}: {cap.RequirementText}; {cap.ProgressText}; {cap.Evaluation.State}");
        foreach (var period in periods.OrderBy(item => item.CappedSinceUtc))
            sb.AppendLine($"- {(period.IsEscalation ? "Escalation" : "Activity")} cap #{period.CapId} Lv {period.Level}: {period.CappedSinceUtc:u} to {(period.EndedAtUtc?.ToString("u") ?? "now")}{(period.IsEstimated ? " (estimated start)" : "")}");
        sb.AppendLine("Judge which ladder tier my behaviour matches, whether my current level is too high, too low or accurate, and why. Identify activities that give too much or too little EXP. Recommend new settings per activity with a reason and a target level. Use only the IDs listed above. For each recommendation choose Fixed or PercentOfLevel, a flat EXP value, a percent number, a cutoff level, and a multiplier. Negative activities may keep negative flat EXP. The proposed settings apply to future awards; historical rows without enough inputs are kept unchanged during recalibration.");
        sb.AppendLine($"First line: GAME|{game.GameId}|{game.DisplayName.Replace('|', ' ')}");
        sb.AppendLine("Second line: ASSESS|matching tier start level|Too high or Too low or Accurate|one-line why");
        sb.AppendLine("Then: EXP|activity ID|Fixed or PercentOfLevel|flat EXP integer|percent decimal|cutoff level 1-100|multiplier integer 1-999|target level 1-100|one-line reason");
        sb.AppendLine("No Markdown, no embedded pipes or line breaks inside fields.");
        return sb.ToString();
    }

    public async Task<List<ExpCalibrationIteration>> GetCalibrationHistoryAsync(string username, string gameId)
    {
        try
        {
            var conn = await db.GetConnectionAsync();
            return (await conn.Table<ExpCalibrationIteration>()
                .Where(item => item.Username == username && item.GameId == gameId)
                .ToListAsync()).OrderByDescending(item => item.Id).ToList();
        }
        catch (SQLiteException ex) when (db.IsReadOnly && MissingSchema(ex))
        {
            throw new InvalidOperationException("This secondary device needs a fresh sync before calibration history can be shown.", ex);
        }
    }

    public async Task<ExpCalibrationPreview> PreviewCalibrationAsync(Game game,
        IReadOnlyList<ExpCalibrationChange> changes, string assessment)
    {
        EnsureCalibrationWritable();
        var tiers = await meanings.GetTiersAsync(game.Username, game.GameId);
        await _awardLock.WaitAsync();
        try
        {
            var conn = await db.GetConnectionAsync();
            ExpCalibrationPreview? preview = null;
            await conn.RunInTransactionAsync(connection =>
            {
                var snapshot = Capture(connection, game.Username, game.GameId);
                var periods = connection.Table<LevelCapPeriod>().Where(item =>
                    item.Username == game.Username && item.GameId == game.GameId).ToList();
                preview = Replay(snapshot, changes, assessment, game.Username, game.GameId, tiers, periods);
            });
            var allActivities = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
                .Where(item => item.Game == game.GameId).ToList();
            if (allActivities.Any(item => item.HasLevelCap) ||
                (await escalationCaps.GetCapsAsync(game.Username, game.GameId)).Count > 0)
                preview!.Warnings.Add("Historical cap configurations were not logged. Recorded blocking periods constrain recalculated awards; capped rows stay unchanged. Earlier cap rules cannot be reconstructed.");
            if (changes.Any(change => allActivities.Any(item => item.Id == change.ActivityId &&
                item.Multiplier != change.Multiplier)))
                preview!.Warnings.Add("Past multiplier groupings were not logged. The new multiplier applies to future awards only.");
            foreach (var activity in allActivities.Where(item => item.HasLevelCap && item.IsActive &&
                item.DisplayDayStreak < item.LevelCapStreakRequired))
            {
                int ceiling = ExpEngine.CumulativeExpForLevel(Math.Min(100, activity.LevelCapAt + 1)) - 1;
                if (preview!.AfterTotalExp > Math.Max(preview.BeforeTotalExp, ceiling))
                {
                    preview.CanApply = false;
                    preview.Warnings.Add($"Replay would pass the active Lv {activity.LevelCapAt} cap on {activity.Name}. Adjust the changes first.");
                }
            }
            if (game.UseEscalationCaps)
            {
                var progress = await escalationCaps.GetProgressAsync(game.Username, game.GameId,
                    preview!.AfterLevel, enabled: true);
                foreach (var cap in progress.Where(item => item.Evaluation.IsBlocking))
                {
                    int ceiling = ExpEngine.CumulativeExpForLevel(Math.Min(100, cap.Cap.Level + 1)) - 1;
                    if (preview.AfterTotalExp > Math.Max(preview.BeforeTotalExp, ceiling))
                    {
                        preview.CanApply = false;
                        preview.Warnings.Add($"Replay would pass the active Lv {cap.Cap.Level} escalation cap. Adjust the changes first.");
                    }
                }
            }
            return preview!;
        }
        finally { _awardLock.Release(); }
    }

    public async Task<ExpCalibrationIteration> ApplyCalibrationAsync(ExpCalibrationPreview preview)
    {
        EnsureCalibrationWritable();
        if (!preview.CanApply)
            throw new InvalidOperationException("The replay would pass an active level cap. Preview different changes.");
        await _awardLock.WaitAsync();
        try
        {
            var conn = await db.GetConnectionAsync();
            ExpCalibrationIteration? iteration = null;
            await conn.RunInTransactionAsync(connection =>
            {
                var snapshot = Capture(connection, preview.Username, preview.GameId);
                if (Fingerprint(snapshot) != preview.BaselineFingerprint)
                    throw new InvalidOperationException("EXP history or activity settings changed since preview. Preview again before applying.");
                iteration = new ExpCalibrationIteration
                {
                    Username = preview.Username, GameId = preview.GameId,
                    CreatedAt = DateTime.UtcNow, Kind = "Apply", Assessment = preview.Assessment,
                    Summary = $"Lv {preview.BeforeLevel} → Lv {preview.AfterLevel} ({preview.BeforeTier} → {preview.AfterTier})",
                    AppliedChangesJson = JsonSerializer.Serialize(preview.Changes),
                    BeforeSnapshotJson = JsonSerializer.Serialize(snapshot),
                    BeforeTotalExp = preview.BeforeTotalExp, AfterTotalExp = preview.AfterTotalExp,
                    BeforeLevel = preview.BeforeLevel, AfterLevel = preview.AfterLevel
                };
                // Insert the complete undo point before changing any EXP row.
                connection.Insert(iteration);
                foreach (var change in preview.Changes)
                {
                    var activity = connection.Find<Activity>(change.ActivityId)
                        ?? throw new InvalidOperationException($"Activity {change.ActivityId} was removed.");
                    activity.RewardType = change.RewardType;
                    activity.ExpGain = change.ExpGain;
                    activity.PercentOfLevel = change.PercentOfLevel;
                    activity.PercentCutoffLevel = change.PercentCutoffLevel;
                    activity.Multiplier = change.Multiplier;
                    connection.Update(activity);
                }
                foreach (var row in preview.ReplayedLogs)
                    connection.Update(row);
                var state = connection.Table<ExpState>().FirstOrDefault(item =>
                    item.Username == preview.Username && item.Game == preview.GameId);
                if (state == null)
                    connection.Insert(new ExpState { Username = preview.Username, Game = preview.GameId,
                        TotalExp = preview.AfterTotalExp, UpdatedAt = DateTime.UtcNow });
                else
                {
                    state.TotalExp = preview.AfterTotalExp;
                    state.UpdatedAt = DateTime.UtcNow;
                    connection.Update(state);
                }
                ExpService.RefreshCapPeriods(connection, preview.Username, preview.GameId);
            });
            return iteration!;
        }
        finally { _awardLock.Release(); }
    }

    public async Task<ExpCalibrationIteration> UndoCalibrationAsync(string username, string gameId, int iterationId)
    {
        EnsureCalibrationWritable();
        await _awardLock.WaitAsync();
        try
        {
            var conn = await db.GetConnectionAsync();
            ExpCalibrationIteration? undo = null;
            await conn.RunInTransactionAsync(connection =>
            {
                var target = connection.Table<ExpCalibrationIteration>().FirstOrDefault(item =>
                    item.Id == iterationId && item.Username == username && item.GameId == gameId)
                    ?? throw new InvalidOperationException("Calibration iteration not found.");
                var before = Capture(connection, username, gameId);
                var restored = JsonSerializer.Deserialize<CalibrationSnapshot>(target.BeforeSnapshotJson)
                    ?? throw new InvalidOperationException("Calibration snapshot is unreadable.");
                int afterTotal = restored.State?.TotalExp ?? 0;
                undo = new ExpCalibrationIteration
                {
                    Username = username, GameId = gameId, Kind = "Undo", CreatedAt = DateTime.UtcNow,
                    RestoredIterationId = target.Id,
                    Assessment = $"Restored the state before iteration #{target.Id}.",
                    Summary = $"Undo to before #{target.Id}: Lv {ExpEngine.GetProgress(before.State?.TotalExp ?? 0).level} → Lv {ExpEngine.GetProgress(afterTotal).level}",
                    AppliedChangesJson = target.AppliedChangesJson,
                    BeforeSnapshotJson = JsonSerializer.Serialize(before),
                    BeforeTotalExp = before.State?.TotalExp ?? 0, AfterTotalExp = afterTotal,
                    BeforeLevel = ExpEngine.GetProgress(before.State?.TotalExp ?? 0).level,
                    AfterLevel = ExpEngine.GetProgress(afterTotal).level
                };
                connection.Insert(undo);
                connection.Execute("DELETE FROM exp_log WHERE Username = ? AND Game = ?", username, gameId);
                foreach (var row in restored.Logs.OrderBy(item => item.Id))
                    connection.Execute("INSERT INTO exp_log (Id, Username, Game, ActivityId, ActivityName, DeltaExp, TotalExp, LevelBefore, LevelAfter, LoggedAt) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                        row.Id, row.Username, row.Game, row.ActivityId, row.ActivityName,
                        row.DeltaExp, row.TotalExp, row.LevelBefore, row.LevelAfter, row.LoggedAt);
                connection.Execute("DELETE FROM exp_state WHERE Username = ? AND Game = ?", username, gameId);
                if (restored.State != null)
                    connection.Execute("INSERT INTO exp_state (Id, Username, Game, TotalExp, UpdatedAt) VALUES (?, ?, ?, ?, ?)",
                        restored.State.Id, restored.State.Username, restored.State.Game,
                        restored.State.TotalExp, restored.State.UpdatedAt);
                foreach (var setting in restored.Activities)
                {
                    var activity = connection.Find<Activity>(setting.Id);
                    if (activity == null)
                        throw new InvalidOperationException($"Activity {setting.Id} no longer exists; this snapshot cannot be restored exactly.");
                    activity.RewardType = setting.RewardType;
                    activity.ExpGain = setting.ExpGain;
                    activity.MeaningfulUntilLevel = setting.MeaningfulUntilLevel;
                    activity.PercentOfLevel = setting.PercentOfLevel;
                    activity.PercentCutoffLevel = setting.PercentCutoffLevel;
                    activity.Multiplier = setting.Multiplier;
                    activity.IsZeroCount = setting.IsZeroCount;
                    connection.Update(activity);
                }
                ExpService.RefreshCapPeriods(connection, username, gameId);
            });
            return undo!;
        }
        finally { _awardLock.Release(); }
    }

    private static CalibrationSnapshot Capture(SQLiteConnection connection, string username, string gameId)
    {
        var state = connection.Table<ExpState>().FirstOrDefault(item =>
            item.Username == username && item.Game == gameId);
        var logs = connection.Table<ExpLog>().Where(item =>
            item.Username == username && item.Game == gameId).ToList().OrderBy(item => item.Id).ToList();
        var activityRows = connection.Table<Activity>().Where(item =>
            item.Username == username && item.Game == gameId).ToList().OrderBy(item => item.Id);
        return new CalibrationSnapshot
        {
            State = state, Logs = logs,
            Activities = activityRows.Select(item => new ActivityExpSetting
            {
                Id = item.Id, Name = item.Name, RewardType = item.RewardType,
                ExpGain = item.ExpGain, PercentOfLevel = item.PercentOfLevel,
                MeaningfulUntilLevel = item.MeaningfulUntilLevel,
                PercentCutoffLevel = item.PercentCutoffLevel, Multiplier = item.Multiplier,
                IsZeroCount = item.IsZeroCount
            }).ToList()
        };
    }

    private static ExpCalibrationPreview Replay(CalibrationSnapshot snapshot,
        IReadOnlyList<ExpCalibrationChange> changes, string assessment,
        string username, string gameId, List<LevelMeaning> tiers,
        List<LevelCapPeriod> periods)
    {
        var byId = snapshot.Activities.ToDictionary(item => item.Id);
        var selected = changes.ToDictionary(item => item.ActivityId);
        foreach (var change in changes)
        {
            if (!byId.ContainsKey(change.ActivityId))
                throw new InvalidOperationException($"Activity {change.ActivityId} is no longer in this game.");
            if (change.RewardType is not ("Fixed" or "PercentOfLevel") ||
                change.PercentCutoffLevel is < 1 or > 100 || change.Multiplier is < 1 or > 999 ||
                change.TargetLevel is < 1 or > 100 || change.ExpGain is < -1000000 or > 1000000 ||
                string.IsNullOrWhiteSpace(change.Reason) ||
                !double.IsFinite(change.PercentOfLevel) || change.PercentOfLevel is < -100 or > 100)
                throw new InvalidOperationException($"Invalid EXP settings for {byId[change.ActivityId].Name}.");
        }
        long initial = (long)(snapshot.State?.TotalExp ?? 0) - snapshot.Logs.Sum(item => (long)item.DeltaExp);
        long running = initial;
        var changed = new List<ExpCalibrationLogChange>();
        var unchanged = new List<ExpCalibrationUnchanged>();
        var replayed = new List<ExpLog>();
        var totals = new Dictionary<int, (long Before, long After)>();
        foreach (var original in snapshot.Logs.OrderBy(item => item.LoggedAt).ThenBy(item => item.Id))
        {
            int nextDelta = original.DeltaExp;
            if (selected.TryGetValue(original.ActivityId, out var proposal))
            {
                string? reason = ReplayLimit(original, byId[original.ActivityId], proposal);
                if (reason == null)
                {
                    var newActivity = new Activity
                    {
                        RewardType = proposal.RewardType, ExpGain = proposal.ExpGain,
                        PercentOfLevel = proposal.PercentOfLevel,
                        PercentCutoffLevel = proposal.PercentCutoffLevel
                    };
                    int replayLevel = ExpEngine.GetProgress((int)Math.Clamp(running, int.MinValue, int.MaxValue)).level;
                    nextDelta = GetBaseExp(newActivity, replayLevel);
                    if (nextDelta > 0)
                    {
                        foreach (var period in periods.Where(item =>
                            item.CappedSinceUtc <= original.LoggedAt &&
                            (!item.EndedAtUtc.HasValue || item.EndedAtUtc.Value >= original.LoggedAt)))
                        {
                            int ceiling = ExpEngine.CumulativeExpForLevel(Math.Min(100, period.Level + 1)) - 1;
                            nextDelta = (int)Math.Max(0, Math.Min(nextDelta, ceiling - running));
                        }
                    }
                }
                else unchanged.Add(new(original.Id, original.ActivityName, original.LoggedAt, reason));
                if (nextDelta != original.DeltaExp)
                    changed.Add(new(original.Id, original.ActivityId, original.ActivityName,
                        original.DeltaExp, nextDelta, original.LoggedAt));
                var prior = totals.GetValueOrDefault(original.ActivityId);
                totals[original.ActivityId] = (prior.Before + original.DeltaExp, prior.After + nextDelta);
            }
            long before = running;
            running += nextDelta;
            if (running is < int.MinValue or > int.MaxValue)
                throw new InvalidOperationException("Replayed EXP exceeds the supported integer range.");
            replayed.Add(new ExpLog
            {
                Id = original.Id, Username = original.Username, Game = original.Game,
                ActivityId = original.ActivityId, ActivityName = original.ActivityName,
                DeltaExp = nextDelta, TotalExp = (int)running,
                LevelBefore = ExpEngine.GetProgress((int)Math.Clamp(before, int.MinValue, int.MaxValue)).level,
                LevelAfter = ExpEngine.GetProgress((int)running).level,
                LoggedAt = original.LoggedAt
            });
        }
        int beforeTotal = snapshot.State?.TotalExp ?? 0;
        int afterTotal = (int)running;
        int beforeLevel = ExpEngine.GetProgress(beforeTotal).level;
        int afterLevel = ExpEngine.GetProgress(afterTotal).level;
        string Tier(int level) => tiers.FirstOrDefault(item => item.StartLevel == LevelMeaningService.TierStart(level))?.Title
            ?? $"Lv {LevelMeaningService.TierStart(level)}";
        return new ExpCalibrationPreview
        {
            Username = username, GameId = gameId, Changes = changes.ToList(),
            ChangedLogs = changed, UnchangedLogs = unchanged,
            ActivityTotals = totals.Select(item => new ExpCalibrationActivityTotal(byId[item.Key].Name,
                (int)item.Value.Before, (int)item.Value.After)).OrderBy(item => item.ActivityName).ToList(),
            ReplayedLogs = replayed, BeforeTotalExp = beforeTotal, AfterTotalExp = afterTotal,
            BeforeLevel = beforeLevel, AfterLevel = afterLevel,
            BeforeTier = Tier(beforeLevel), AfterTier = Tier(afterLevel),
            Assessment = assessment, BaselineFingerprint = Fingerprint(snapshot)
        };
    }

    private static string? ReplayLimit(ExpLog log, ActivityExpSetting activity,
        ExpCalibrationChange proposal)
    {
        if (proposal.Multiplier != activity.Multiplier)
            return "Historical multiplier groupings were not recorded; this setting changes future awards only.";
        if (log.DeltaExp <= 0) return "Negative or zero award/penalty retained.";
        if (log.LevelBefore <= 0) return "Legacy row has no reliable level before award.";
        if (!string.Equals(log.ActivityName, activity.Name, StringComparison.Ordinal))
            return "Award mode, streak bonus, cap or description is not reconstructible.";
        var oldActivity = new Activity
        {
            RewardType = activity.RewardType, ExpGain = activity.ExpGain,
            PercentOfLevel = activity.PercentOfLevel,
            PercentCutoffLevel = activity.PercentCutoffLevel
        };
        if (GetBaseExp(oldActivity, log.LevelBefore) != log.DeltaExp)
            return "Original multiplier, zero-count expansion or old EXP setting is unknown.";
        return null;
    }

    private static string Fingerprint(CalibrationSnapshot snapshot) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot))));

    private void EnsureCalibrationWritable()
    {
        if (!db.IsReadOnly) return;
        ReadOnlyModeNotifier.ShowBlockedWriteMessage();
        throw new InvalidOperationException("EXP calibration changes are blocked on this secondary device.");
    }

    private static bool MissingSchema(SQLiteException ex) =>
        ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase);

    private static async Task<List<LevelCapPeriod>> ReadCapPeriodsAsync(
        ISQLiteAsyncConnection connection, string username, string gameId, bool readOnly)
    {
        try
        {
            return await connection.Table<LevelCapPeriod>()
                .Where(item => item.Username == username && item.GameId == gameId).ToListAsync();
        }
        catch (SQLiteException ex) when (readOnly && MissingSchema(ex))
        {
            throw new InvalidOperationException("This secondary device needs a fresh sync before cap periods can be exported.", ex);
        }
    }
}
