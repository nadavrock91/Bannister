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
        public List<SpotActivityApplication>? SpotApplications { get; set; }
        public List<InBetweenCompletion>? SpotCompletions { get; set; }
    }

    private sealed class ActivityExpSetting
    {
        public ActivityExpSetting() { }
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string RewardType { get; set; } = "Fixed";
        public int ExpGain { get; set; }
        public bool IsCustomExpOverride { get; set; }
        public bool IsCalibrationLocked { get; set; }
        public bool IsImageOnly { get; set; }
        public bool IsPenalty { get; set; }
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
                int beforeHeld = Math.Max(0, preview.BeforeTotalExp - ExpService.EffectiveTotalExp(
                    connection, preview.Username, preview.GameId, preview.BeforeTotalExp));
                iteration = new ExpCalibrationIteration
                {
                    Username = preview.Username, GameId = preview.GameId,
                    CreatedAt = DateTime.UtcNow, Kind = "Apply", Assessment = preview.Assessment,
                    Summary = $"Lv {preview.BeforeLevel} → Lv {preview.AfterLevel} ({preview.BeforeTier} → {preview.AfterTier})",
                    AppliedChangesJson = JsonSerializer.Serialize(preview.Changes),
                    AuditSummaryJson = preview.AuditSummaryJson,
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
                    if (activity.IsCalibrationLocked)
                        throw new InvalidOperationException($"Activity #{activity.Id} is locked from calibration. Preview again.");
                    ApplyActivityChange(activity, change);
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
                var after = Capture(connection, preview.Username, preview.GameId);
                int afterHeld = Math.Max(0, preview.AfterTotalExp - ExpService.EffectiveTotalExp(
                    connection, preview.Username, preview.GameId, preview.AfterTotalExp));
                var details = BuildHistoryDetails(snapshot, after,
                    preview.Changes, beforeHeld, afterHeld, lockStateRecorded: true);
                details.RecordedBlockedAwardsExp = preview.RecordedBlockedAwardsExp;
                details.ProjectedReplayBlockedExp = preview.ProjectedReplayBlockedExp;
                details.ReplayCoverage = preview.ReplayCoverage;
                details.AuditSummaryJson = preview.AuditSummaryJson;
                iteration.DetailsJson = JsonSerializer.Serialize(details);
                connection.Update(iteration);
            });
            EscalationCapDecisionCache.Invalidate(preview.Username, preview.GameId);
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
                int beforeStored = before.State?.TotalExp ?? 0;
                int beforeHeld = Math.Max(0, beforeStored - ExpService.EffectiveTotalExp(
                    connection, username, gameId, beforeStored));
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
                        row.DeltaExp, row.TotalExp, row.LevelBefore, row.LevelAfter, row.LoggedAtRaw);
                SpotActivityApplications.Restore(connection, restored.SpotApplications ?? before.SpotApplications ?? [],
                    restored.SpotCompletions ?? before.SpotCompletions ?? [], restored.Logs.Select(row => row.Id).ToHashSet());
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
                var after = Capture(connection, username, gameId);
                int afterHeld = Math.Max(0, afterTotal - ExpService.EffectiveTotalExp(
                    connection, username, gameId, afterTotal));
                undo.DetailsJson = JsonSerializer.Serialize(BuildHistoryDetails(before, after,
                    [], beforeHeld, afterHeld, scope: "Undo · " + ScopeFromJson(target.AppliedChangesJson),
                    lockStateRecorded: true));
                connection.Update(undo);
            });
            EscalationCapDecisionCache.Invalidate(username, gameId);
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
        var spotApplications = SpotActivityApplications.Capture(connection, username, gameId);
        return new CalibrationSnapshot
        {
            State = state, Logs = logs,
            SpotApplications = spotApplications,
            SpotCompletions = SpotActivityApplications.CaptureCompletions(connection, spotApplications),
            Activities = activityRows.Select(CaptureSetting).ToList()
        };
    }

    private static ActivityExpSetting CaptureSetting(Activity item) => new()
    {
        Id = item.Id, Name = item.Name, RewardType = item.RewardType,
        ExpGain = item.ExpGain, IsCustomExpOverride = item.IsCustomExpOverride,
        IsCalibrationLocked = item.IsCalibrationLocked,
        IsImageOnly = item.IsImageOnly,
        IsPenalty = item.ExpGain < 0 || (item.RewardType == "PercentOfLevel" && item.PercentOfLevel < 0) ||
            string.Equals(item.Category, "Negative", StringComparison.OrdinalIgnoreCase),
        PercentOfLevel = item.PercentOfLevel,
        StopsContributingAtLevel = item.StopsContributingAtLevel,
        MeaningfulUntilLevel = item.MeaningfulUntilLevel,
        PercentCutoffLevel = item.PercentCutoffLevel, Multiplier = item.Multiplier,
        IsZeroCount = item.IsZeroCount
    };

    private static Activity AsActivity(ActivityExpSetting item) => new()
    {
        Id = item.Id, Name = item.Name, RewardType = item.RewardType,
        ExpGain = item.ExpGain, IsCustomExpOverride = item.IsCustomExpOverride,
        IsCalibrationLocked = item.IsCalibrationLocked,
        IsImageOnly = item.IsImageOnly,
        Category = item.IsPenalty ? "Negative" : "Misc",
        PercentOfLevel = item.PercentOfLevel,
        StopsContributingAtLevel = item.StopsContributingAtLevel,
        MeaningfulUntilLevel = item.MeaningfulUntilLevel,
        PercentCutoffLevel = item.PercentCutoffLevel, Multiplier = item.Multiplier,
        IsZeroCount = item.IsZeroCount
    };

    private static void ApplyActivityChange(Activity activity, ExpCalibrationChange change)
    {
        if (change.ExcludeFromHistory) return;
        if (change.PreserveRewardFields)
        {
            string? preservedStopError = change.ResolveStopLevel(activity.StopsContributingAtLevel, out int? stop);
            if (preservedStopError != null) throw new InvalidOperationException(preservedStopError);
            activity.StopsContributingAtLevel = stop;
            return;
        }
        string? error = ResolveFixedCalibrationReward(change,
            activity.MeaningfulUntilLevel, out int meaningfulLevel, out int flatExp);
        if (error != null) throw new InvalidOperationException(error);
        if ((activity.ExpGain < 0 || string.Equals(activity.Category, "Negative", StringComparison.OrdinalIgnoreCase)) &&
            !change.MeaningfulLevelOnly && change.RewardType == "Fixed" && flatExp >= 0)
            throw new InvalidOperationException($"Activity #{activity.Id} is a penalty; its reward must remain negative.");
        if (change.MeaningfulLevelOnly)
        {
            if (activity.RewardType != "Fixed")
                throw new InvalidOperationException($"Activity #{activity.Id} is not a Fixed reward activity.");
            if (activity.ExpGain < 0 || string.Equals(activity.Category, "Negative", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Activity #{activity.Id} is a penalty and cannot use level-only calibration.");
            bool wasDerived = !activity.IsCustomExpOverride && UsesMeaningfulLevelFormula(activity);
            activity.MeaningfulUntilLevel = meaningfulLevel;
            if (wasDerived || change.SwitchCustomToLevelFirst)
            {
                activity.ExpGain = flatExp;
                activity.IsCustomExpOverride = false;
            }
            if (change.ClearStalePercent) activity.PercentOfLevel = 0;
            return;
        }
        if (change.RelevanceAndRewardOnly)
        {
            if (activity.RewardType != "Fixed")
                throw new InvalidOperationException($"Activity #{activity.Id} does not use Fixed EXP.");
            if (activity.ExpGain < 0 || string.Equals(activity.Category, "Negative", StringComparison.OrdinalIgnoreCase))
            {
                if (flatExp >= 0 || !change.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Activity #{activity.Id} is a penalty; its explicit reward must remain negative.");
            }
            activity.MeaningfulUntilLevel = meaningfulLevel;
            activity.ExpGain = flatExp;
            activity.IsCustomExpOverride = change.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase);
            return;
        }
        activity.RewardType = change.RewardType;
        activity.MeaningfulUntilLevel = meaningfulLevel;
        activity.ExpGain = flatExp;
        activity.IsCustomExpOverride = change.RewardType == "Fixed" &&
            change.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase);
        activity.PercentOfLevel = change.PercentOfLevel;
        activity.PercentCutoffLevel = change.PercentCutoffLevel;
        activity.Multiplier = change.Multiplier;
        string? stopError = change.ResolveStopLevel(activity.StopsContributingAtLevel, out int? newStop);
        if (stopError != null) throw new InvalidOperationException(stopError);
        activity.StopsContributingAtLevel = newStop;
    }

    private static ExpCalibrationHistoryDetails BuildHistoryDetails(CalibrationSnapshot before,
        CalibrationSnapshot after, IReadOnlyList<ExpCalibrationChange> changes,
        int? beforeHeld, int? afterHeld, string? scope = null, bool logDetailsRecorded = true,
        bool customFlagRecorded = true, bool lockStateRecorded = false)
    {
        var details = new ExpCalibrationHistoryDetails
        {
            Scope = scope ?? (changes.Count > 0 && changes.All(item => item.MeaningfulLevelOnly)
                ? "Meaningful until level only" : changes.Count > 0 &&
                    changes.All(item => item.RelevanceAndRewardOnly) ? "Relevance and reward" : "Full calibration"),
            BeforeHeldExp = beforeHeld, AfterHeldExp = afterHeld,
            BeforeEffectiveLevel = beforeHeld is int firstHeld
                ? ExpEngine.GetProgress((before.State?.TotalExp ?? 0) - firstHeld).level : null,
            AfterEffectiveLevel = afterHeld is int lastHeld
                ? ExpEngine.GetProgress((after.State?.TotalExp ?? 0) - lastHeld).level : null,
            LogDetailsRecorded = logDetailsRecorded,
            LockStateRecorded = lockStateRecorded
        };
        if (lockStateRecorded)
            details.LockedActivities = before.Activities
                .Where(item => item.IsCalibrationLocked)
                .Select(item => new ExpCalibrationLockedActivityDetail(item.Id, item.Name, item.IsImageOnly))
                .ToList();
        var beforeById = before.Activities.ToDictionary(item => item.Id);
        var reasons = changes.ToDictionary(item => item.ActivityId, item => item.Reason);
        foreach (var current in after.Activities)
        {
            if (!beforeById.TryGetValue(current.Id, out var old)) continue;
            var fields = new List<ExpCalibrationFieldDetail>();
            void Add(string label, object? left, object? right)
            {
                string previous = left?.ToString() ?? "None";
                string next = right?.ToString() ?? "None";
                if (previous != next) fields.Add(new(label, previous, next));
            }
            Add("Reward type", old.RewardType, current.RewardType);
            Add("Meaningful until level", old.MeaningfulUntilLevel, current.MeaningfulUntilLevel);
            Add("EXP per completion", old.ExpGain, current.ExpGain);
            if (customFlagRecorded)
                Add("Reward mode", old.IsCustomExpOverride ? "Set explicitly" : "Derived from level",
                    current.IsCustomExpOverride ? "Set explicitly" : "Derived from level");
            Add("Percent of level", old.PercentOfLevel, current.PercentOfLevel);
            Add("Stop scaling at level", old.PercentCutoffLevel, current.PercentCutoffLevel);
            Add("Stops giving EXP at level", old.StopsContributingAtLevel, current.StopsContributingAtLevel);
            Add("Multiplier", old.Multiplier, current.Multiplier);
            if (fields.Count == 0) continue;
            string name = ExpCalibrationService.ActivityDisplayName(new Activity { Name = current.Name.Length > 0 ? current.Name : old.Name });
            if (name.Length == 0) name = $"Activity #{current.Id}";
            details.Activities.Add(new(current.Id, name, fields,
                reasons.GetValueOrDefault(current.Id) ?? ""));
        }
        if (logDetailsRecorded)
        {
            var oldLogs = before.Logs.ToDictionary(item => item.Id);
            var newLogs = after.Logs.ToDictionary(item => item.Id);
            foreach (int id in oldLogs.Keys.Union(newLogs.Keys).OrderBy(item => item))
            {
                oldLogs.TryGetValue(id, out var old);
                newLogs.TryGetValue(id, out var current);
                if (old?.DeltaExp == current?.DeltaExp) continue;
                var source = current ?? old!;
                string name = ExpCalibrationService.ActivityDisplayName(new Activity { Name = source.ActivityName });
                details.Logs.Add(new(id, source.LoggedAt, name.Length == 0 ? $"Activity #{source.ActivityId}" : name,
                    old?.DeltaExp, current?.DeltaExp));
            }
        }
        return details;
    }

    private static string ScopeFromJson(string changesJson)
    {
        try
        {
            var changes = JsonSerializer.Deserialize<List<ExpCalibrationChange>>(changesJson);
            return changes is { Count: > 0 } && changes.All(item => item.MeaningfulLevelOnly)
                ? "Meaningful until level only" : changes is { Count: > 0 } &&
                    changes.All(item => item.RelevanceAndRewardOnly) ? "Relevance and reward" : "Full calibration";
        }
        catch (JsonException) { return "Full calibration"; }
    }

    public static ExpCalibrationHistoryDetails GetHistoryDetails(ExpCalibrationIteration iteration,
        ExpCalibrationIteration? restoredTarget)
    {
        if (!string.IsNullOrWhiteSpace(iteration.DetailsJson))
        {
            try
            {
                var recorded = JsonSerializer.Deserialize<ExpCalibrationHistoryDetails>(iteration.DetailsJson);
                if (recorded != null) return recorded;
            }
            catch (JsonException) { }
        }
        var unavailable = new ExpCalibrationHistoryDetails
        {
            Scope = iteration.Kind == "Undo" ? "Undo · " + ScopeFromJson(iteration.AppliedChangesJson)
                : ScopeFromJson(iteration.AppliedChangesJson),
            Limitations = ["Details not recorded for this calibration."]
        };
        try
        {
            var before = JsonSerializer.Deserialize<CalibrationSnapshot>(iteration.BeforeSnapshotJson);
            if (before == null) return unavailable;
            if (iteration.Kind == "Undo")
            {
                if (restoredTarget == null) return unavailable;
                var restored = JsonSerializer.Deserialize<CalibrationSnapshot>(restoredTarget.BeforeSnapshotJson);
                if (restored == null) return unavailable;
                var undoDetails = BuildHistoryDetails(before, restored, [], null, null,
                    scope: "Undo · " + ScopeFromJson(iteration.AppliedChangesJson),
                    customFlagRecorded: iteration.BeforeSnapshotJson.Contains("\"IsCustomExpOverride\"", StringComparison.Ordinal) &&
                        restoredTarget.BeforeSnapshotJson.Contains("\"IsCustomExpOverride\"", StringComparison.Ordinal));
                undoDetails.Limitations.Add("Held EXP at the time of this undo was not recorded.");
                return undoDetails;
            }
            var changes = JsonSerializer.Deserialize<List<ExpCalibrationChange>>(iteration.AppliedChangesJson);
            if (changes == null) return unavailable;
            var after = new CalibrationSnapshot { State = before.State, Logs = before.Logs,
                Activities = before.Activities.Select(item => CaptureSetting(AsActivity(item))).ToList() };
            var afterById = after.Activities.ToDictionary(item => item.Id);
            foreach (var change in changes)
            {
                if (!afterById.TryGetValue(change.ActivityId, out var setting)) continue;
                var projected = AsActivity(setting);
                ApplyActivityChange(projected, change);
                afterById[change.ActivityId] = CaptureSetting(projected);
            }
            after.Activities = afterById.Values.OrderBy(item => item.Id).ToList();
            var details = BuildHistoryDetails(before, after, changes, null, null,
                logDetailsRecorded: false,
                customFlagRecorded: iteration.BeforeSnapshotJson.Contains("\"IsCustomExpOverride\"", StringComparison.Ordinal));
            details.Limitations.Add("Historical EXP log changes and held EXP were not recorded for this calibration.");
            if (!iteration.BeforeSnapshotJson.Contains("\"IsCustomExpOverride\"", StringComparison.Ordinal))
                details.Limitations.Add("The previous Custom override flag was not recorded in this snapshot.");
            return details;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return unavailable;
        }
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
            if (byId[change.ActivityId].IsCalibrationLocked)
                throw new InvalidOperationException($"Activity #{change.ActivityId} is locked from calibration.");
            if (change.MeaningfulLevelOnly && (byId[change.ActivityId].IsPenalty ||
                snapshot.Logs.Any(log => log.ActivityId == change.ActivityId && log.DeltaExp < 0)))
                throw new InvalidOperationException($"Activity #{change.ActivityId} has penalty history and cannot use level-only calibration.");
            if (change.RelevanceAndRewardOnly && (byId[change.ActivityId].IsPenalty ||
                snapshot.Logs.Any(log => log.ActivityId == change.ActivityId && log.DeltaExp < 0)) &&
                (!change.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase) ||
                 ResolveFixedCalibrationReward(change, byId[change.ActivityId].MeaningfulUntilLevel, out _, out int penaltyExp) != null || penaltyExp >= 0))
                throw new InvalidOperationException($"Activity #{change.ActivityId} is a penalty and must keep a negative explicit reward.");
            string? error = change.ExcludeFromHistory ? null : change.PreserveRewardFields
                ? change.ResolveStopLevel(byId[change.ActivityId].StopsContributingAtLevel, out _)
                : change.MeaningfulLevelOnly || change.RelevanceAndRewardOnly
                ? byId[change.ActivityId].RewardType == "Fixed"
                    ? ResolveFixedCalibrationReward(change,
                        byId[change.ActivityId].MeaningfulUntilLevel, out _, out _)
                    : "Level-only calibration requires a Fixed reward."
                : ValidateCalibrationSettings(change,
                    byId[change.ActivityId].StopsContributingAtLevel);
            if (!change.MeaningfulLevelOnly && !change.RelevanceAndRewardOnly && error == null && change.TargetLevel is < 1 or > 100)
                error = $"Target level {change.TargetLevel} must be 1–100.";
            if (change.RelevanceAndRewardOnly && error == null)
            {
                ResolveFixedCalibrationReward(change, byId[change.ActivityId].MeaningfulUntilLevel,
                    out _, out int proposedAmount);
                error = ValidateExpSettings("Fixed", proposedAmount, 0,
                    byId[change.ActivityId].PercentCutoffLevel,
                    byId[change.ActivityId].Multiplier,
                    byId[change.ActivityId].StopsContributingAtLevel);
            }
            if (!change.MeaningfulLevelOnly && error == null && string.IsNullOrWhiteSpace(change.Reason))
                error = "A reason is required.";
            if (error != null)
                throw new InvalidOperationException($"Invalid EXP settings for activity #{change.ActivityId}: {error}");
            if (byId[change.ActivityId].IsPenalty || snapshot.Logs.Any(log => log.ActivityId == change.ActivityId && log.DeltaExp < 0))
            {
                if (!change.ExcludeFromHistory && !change.PreserveRewardFields && !change.MeaningfulLevelOnly)
                {
                    ResolveFixedCalibrationReward(change, byId[change.ActivityId].MeaningfulUntilLevel,
                        out _, out int proposedExp);
                    if (change.RewardType == "Fixed" && proposedExp >= 0 ||
                        change.RewardType == "PercentOfLevel" && change.PercentOfLevel >= 0)
                        throw new InvalidOperationException($"Activity #{change.ActivityId} is a penalty and must keep a negative reward.");
                }
            }
        }
        long initial = (long)(snapshot.State?.TotalExp ?? 0) - snapshot.Logs.Sum(item => (long)item.DeltaExp);
        long running = initial;
        var changed = new List<ExpCalibrationLogChange>();
        var unchanged = new List<ExpCalibrationUnchanged>();
        var replayed = new List<ExpLog>();
        var retainedReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        int recalculatedRows = 0, retainedRows = 0;
        long recalculatedRecordedExp = 0, retainedRecordedExp = 0, projectedBlockedExp = 0;
        var projectedBlockedByActivity = new Dictionary<int, long>();
        var totals = new Dictionary<int, (long Before, long After)>();
        var orderedLogs = snapshot.Logs.Any(item => !item.KnownLoggedAt.HasValue)
            ? snapshot.Logs.OrderBy(item => item.Id)
            : snapshot.Logs.OrderBy(item => item.LoggedAt).ThenBy(item => item.Id);
        foreach (var original in orderedLogs)
        {
            int nextDelta = original.DeltaExp;
            if (selected.TryGetValue(original.ActivityId, out var exclusion) && exclusion.ExcludeFromHistory)
            {
                nextDelta = 0;
                recalculatedRows++;
                recalculatedRecordedExp += original.DeltaExp;
                if (original.DeltaExp != 0)
                    changed.Add(new(original.Id, original.ActivityId, original.ActivityName,
                        original.DeltaExp, 0, original.LoggedAt));
                var prior = totals.GetValueOrDefault(original.ActivityId);
                totals[original.ActivityId] = (prior.Before + original.DeltaExp, prior.After);
            }
            else if (selected.TryGetValue(original.ActivityId, out var proposal) &&
                original.KnownLoggedAt.HasValue)
            {
                int proposedFlatExp = byId[original.ActivityId].ExpGain;
                string? rewardError = proposal.PreserveRewardFields ? null : ResolveFixedCalibrationReward(proposal,
                    byId[original.ActivityId].MeaningfulUntilLevel, out _, out proposedFlatExp);
                if (rewardError != null) throw new InvalidOperationException(rewardError);
                if (proposal.MeaningfulLevelOnly && !proposal.SwitchCustomToLevelFirst &&
                    (byId[original.ActivityId].IsCustomExpOverride ||
                     byId[original.ActivityId].ExpGain !=
                        FixedExpForMeaningfulLevel(byId[original.ActivityId].MeaningfulUntilLevel)))
                    proposedFlatExp = byId[original.ActivityId].ExpGain;
                var newActivity = new Activity
                {
                    RewardType = proposal.PreserveRewardFields ? byId[original.ActivityId].RewardType : proposal.RewardType,
                    ExpGain = proposedFlatExp,
                    StopsContributingAtLevel = ResolveProposedStop(proposal, byId[original.ActivityId].StopsContributingAtLevel),
                    PercentOfLevel = proposal.PreserveRewardFields ? byId[original.ActivityId].PercentOfLevel : proposal.PercentOfLevel,
                    PercentCutoffLevel = proposal.PreserveRewardFields ? byId[original.ActivityId].PercentCutoffLevel : proposal.PercentCutoffLevel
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
                    reason = "Streak bonus amount retained; milestone history is not reconstructible.";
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
                            int ceiling = ExpService.CapCeilingExp(period.Level);
                            long blockedPart = Math.Max(0L, nextDelta - Math.Max(0L, Math.Min(nextDelta, ceiling - running)));
                            projectedBlockedExp += blockedPart;
                            projectedBlockedByActivity[original.ActivityId] =
                                projectedBlockedByActivity.GetValueOrDefault(original.ActivityId) + blockedPart;
                            nextDelta = (int)Math.Max(0, Math.Min(nextDelta, ceiling - running));
                        }
                    }
                }
                if (reason == null)
                {
                    recalculatedRows++;
                    recalculatedRecordedExp += original.DeltaExp;
                }
                else
                {
                    unchanged.Add(new(original.Id, original.ActivityName, original.LoggedAt, reason));
                    retainedRows++;
                    retainedRecordedExp += original.DeltaExp;
                    retainedReasons[reason] = retainedReasons.GetValueOrDefault(reason) + 1;
                }
                if (nextDelta != original.DeltaExp)
                    changed.Add(new(original.Id, original.ActivityId, original.ActivityName,
                        original.DeltaExp, nextDelta, original.LoggedAt));
                var prior = totals.GetValueOrDefault(original.ActivityId);
                totals[original.ActivityId] = (prior.Before + original.DeltaExp, prior.After + nextDelta);
            }
            else if (selected.ContainsKey(original.ActivityId))
            {
                const string reason = "Unknown date; original EXP preserved";
                unchanged.Add(new(original.Id, original.ActivityName, original.LoggedAt, reason));
                retainedRows++;
                retainedRecordedExp += original.DeltaExp;
                retainedReasons[reason] = retainedReasons.GetValueOrDefault(reason) + 1;
                var prior = totals.GetValueOrDefault(original.ActivityId);
                totals[original.ActivityId] = (prior.Before + original.DeltaExp,
                    prior.After + original.DeltaExp);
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
                LoggedAtRaw = original.LoggedAtRaw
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
            ProjectedReplayBlockedExp = projectedBlockedExp,
            ProjectedBlockedByActivity = projectedBlockedByActivity,
            ReplayCoverage = new ExpCalibrationReplayCoverage(recalculatedRows, recalculatedRecordedExp,
                retainedRows, retainedRecordedExp, retainedReasons),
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
