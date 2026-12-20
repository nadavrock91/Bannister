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
        public bool IsCustomExpOverride { get; set; }
        public int? StopsContributingAtLevel { get; set; }
        public int MeaningfulUntilLevel { get; set; }
        public double PercentOfLevel { get; set; }
        public int PercentCutoffLevel { get; set; }
        public int Multiplier { get; set; }
        public bool IsZeroCount { get; set; }
    }

    public async Task<ExpCalibrationPreview> PreviewCalibrationAsync(
        string username, string gameId, IReadOnlyList<ExpCalibrationChange> changes,
        string assessment, IReadOnlyDictionary<int, string> tierTitles)
    {
        EnsureCalibrationWritable();
        await _awardLock.WaitAsync();
        try
        {
            var conn = await db.GetConnectionAsync();
            ExpCalibrationPreview? preview = null;
            await conn.RunInTransactionAsync(connection =>
            {
                var snapshot = Capture(connection, username, gameId);
                var periods = connection.Table<LevelCapPeriod>().Where(item =>
                    item.Username == username && item.GameId == gameId).ToList();
                preview = Replay(snapshot, changes, assessment, username, gameId, tierTitles, periods);
            });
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
                    string? rewardError = ResolveFixedCalibrationReward(change,
                        activity.MeaningfulUntilLevel, out int meaningfulLevel, out int flatExp);
                    if (rewardError != null) throw new InvalidOperationException(rewardError);
                    if (change.MeaningfulLevelOnly)
                    {
                        if (activity.RewardType != "Fixed")
                            throw new InvalidOperationException($"{activity.Name} is not a Fixed reward activity.");
                        activity.MeaningfulUntilLevel = meaningfulLevel;
                        activity.ExpGain = flatExp;
                        activity.IsCustomExpOverride = false;
                        connection.Update(activity);
                        continue;
                    }
                    activity.RewardType = change.RewardType;
                    activity.MeaningfulUntilLevel = meaningfulLevel;
                    activity.ExpGain = flatExp;
                    activity.IsCustomExpOverride = change.RewardType == "Fixed" &&
                        change.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase);
                    activity.PercentOfLevel = change.PercentOfLevel;
                    activity.PercentCutoffLevel = change.PercentCutoffLevel;
                    activity.Multiplier = change.Multiplier;
                    var stopError = change.ResolveStopLevel(activity.StopsContributingAtLevel, out int? newStop);
                    if (stopError != null) throw new InvalidOperationException(stopError);
                    activity.StopsContributingAtLevel = newStop;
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
                    activity.IsCustomExpOverride = setting.IsCustomExpOverride;
                    activity.StopsContributingAtLevel = setting.StopsContributingAtLevel;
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
                ExpGain = item.ExpGain, IsCustomExpOverride = item.IsCustomExpOverride,
                PercentOfLevel = item.PercentOfLevel,
                StopsContributingAtLevel = item.StopsContributingAtLevel,
                MeaningfulUntilLevel = item.MeaningfulUntilLevel,
                PercentCutoffLevel = item.PercentCutoffLevel, Multiplier = item.Multiplier,
                IsZeroCount = item.IsZeroCount
            }).ToList()
        };
    }

    private static ExpCalibrationPreview Replay(CalibrationSnapshot snapshot,
        IReadOnlyList<ExpCalibrationChange> changes, string assessment,
        string username, string gameId, IReadOnlyDictionary<int, string> tierTitles,
        List<LevelCapPeriod> periods)
    {
        var byId = snapshot.Activities.ToDictionary(item => item.Id);
        var selected = changes.ToDictionary(item => item.ActivityId);
        foreach (var change in changes)
        {
            if (!byId.ContainsKey(change.ActivityId))
                throw new InvalidOperationException($"Activity {change.ActivityId} is no longer in this game.");
            string? error = ValidateCalibrationSettings(change,
                byId[change.ActivityId].StopsContributingAtLevel);
            if (error == null && change.TargetLevel is < 1 or > 100)
                error = $"Target level {change.TargetLevel} must be 1–100.";
            if (error == null && string.IsNullOrWhiteSpace(change.Reason))
                error = "A reason is required.";
            if (error != null)
                throw new InvalidOperationException($"Invalid EXP settings for {byId[change.ActivityId].Name}: {error}");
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
                string? rewardError = ResolveFixedCalibrationReward(proposal,
                    byId[original.ActivityId].MeaningfulUntilLevel, out _, out int proposedFlatExp);
                if (rewardError != null) throw new InvalidOperationException(rewardError);
                var newActivity = new Activity
                {
                    RewardType = proposal.RewardType, ExpGain = proposedFlatExp,
                    StopsContributingAtLevel = ResolveProposedStop(proposal, byId[original.ActivityId].StopsContributingAtLevel),
                    PercentOfLevel = proposal.PercentOfLevel,
                    PercentCutoffLevel = proposal.PercentCutoffLevel
                };
                int replayLevel = ExpEngine.GetProgress((int)Math.Clamp(running, int.MinValue, int.MaxValue)).level;
                bool knownBonus = original.ActivityName.EndsWith("(Streak Bonus)", StringComparison.Ordinal) ||
                    original.ActivityName.EndsWith("(Auto Award Streak Bonus)", StringComparison.Ordinal) ||
                    original.ActivityName.EndsWith("(Catch-Up Streak Bonus)", StringComparison.Ordinal);
                string? reason = knownBonus ? null : ReplayLimit(original, byId[original.ActivityId], proposal);
                if (knownBonus)
                {
                    // The milestone amount is stored in the log; its historical streak length is not.
                    // Keep that amount when the proposed base is positive, and remove it when no
                    // bonus could be awarded (including a newly reached stop level).
                    nextDelta = GetBaseExp(newActivity, replayLevel) > 0 ? original.DeltaExp : 0;
                }
                else if (reason == null)
                {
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
        string Tier(int level)
        {
            int start = level < 10 ? 1 : Math.Min(90, level / 10 * 10);
            return tierTitles.TryGetValue(start, out string? title) ? title : $"Lv {start}";
        }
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


    private static int? ResolveProposedStop(ExpCalibrationChange change, int? existing)
    {
        string? error = change.ResolveStopLevel(existing, out int? stop);
        if (error != null) throw new InvalidOperationException(error);
        return stop;
    }

    private static string? ReplayLimit(ExpLog log, ActivityExpSetting activity,
        ExpCalibrationChange proposal)
    {
        if (proposal.Multiplier != activity.Multiplier)
            return "Historical multiplier groupings were not recorded; this setting changes future awards only.";
        if (log.DeltaExp < 0) return "Negative award/penalty retained.";
        if (log.LevelBefore <= 0) return "Legacy row has no reliable level before award.";
        if (!string.Equals(log.ActivityName, activity.Name, StringComparison.Ordinal))
            return "Award mode, streak bonus, cap or description is not reconstructible.";
        var oldActivity = new Activity
        {
            RewardType = activity.RewardType, ExpGain = activity.ExpGain,
            StopsContributingAtLevel = activity.StopsContributingAtLevel,
            PercentOfLevel = activity.PercentOfLevel,
            PercentCutoffLevel = activity.PercentCutoffLevel
        };
        if (log.DeltaExp == 0 &&
            !(activity.StopsContributingAtLevel is int oldStop && log.LevelBefore >= oldStop))
            return "Zero award without a known stop level retained; cap or other cause is not reconstructible.";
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

}
