using Bannister.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Bannister.Services
{
    public enum LevelCapState
    {
        Inactive,
        WillBlock,
        Blocking,
        Satisfied
    }

    public sealed record LevelCapEvaluation(LevelCapState State, bool IsBlocking);

    public sealed record LevelCapStatus(bool IsEscalation, int CapId, int Level, LevelCapState State,
        DateTime? CappedSinceUtc, int? DaysCapped, bool IsEstimated, DateTime? EndedAtUtc)
    {
        public bool IsBlocking => State == LevelCapState.Blocking;
        public bool WasCapped => State == LevelCapState.Satisfied && EndedAtUtc.HasValue;
        public LevelCapKey CapKey => new(IsEscalation, CapId);
        public string DurationText
        {
            get
            {
                if (DaysCapped is not int days) return "";
                if (IsBlocking && days == 0) return "Capped today";
                string duration = days == 1 ? "1 day" : $"{days} days";
                return IsBlocking ? $"Capped for {duration}" : WasCapped ? $"Was capped {duration}" : "";
            }
        }
    }

    public sealed record ExpTotals(int StoredExp, int EffectiveExp)
    {
        public int HeldExp => Math.Max(0, StoredExp - EffectiveExp);
    }

    public sealed record CapLossTotals(long HeldNow, long BlockedAwards, int EffectiveExp)
    {
        public long TotalLost => HeldNow + BlockedAwards;
        public int CurrentLevel => ExpEngine.GetLevelFromTotalExp(EffectiveExp);
        public int UncappedLevel => ExpEngine.GetLevelFromTotalExp((int)Math.Min(int.MaxValue,
            (long)EffectiveExp + TotalLost));
        public string Summary => $"Blocked by caps: {TotalLost:N0} EXP · you'd be Lv {UncappedLevel} " +
            $"({Math.Max(0, UncappedLevel - CurrentLevel)} levels lost)";
        public string Breakdown => $"Held now: {HeldNow:N0} EXP · blocked awards: {BlockedAwards:N0} EXP";
    }

    public sealed record ExpCapBlock(int Level, int RequiredActivityId, string UnlockText,
        int Requested, int Added)
    {
        public int Blocked => Requested - Added;
    }

    public class ExpService
    {
        private readonly DatabaseService _db;

        public ExpService(DatabaseService db) => _db = db;

        public async Task EnsureUserStateAsync(string username, string game)
        {
            var conn = await _db.GetConnectionAsync();
            var existing = await conn.Table<ExpState>()
                .Where(x => x.Username == username && x.Game == game)
                .FirstOrDefaultAsync();

            if (existing == null)
            {
                if (_db.IsReadOnly) return; // skip on secondary devices; downstream reads handle missing state

                // Calculate total EXP from historical exp_log entries
                int logCount = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM exp_log WHERE Username = ? AND Game = ?", username, game);
                int totalExp = await conn.ExecuteScalarAsync<int>(
                    "SELECT COALESCE(SUM(DeltaExp), 0) FROM exp_log WHERE Username = ? AND Game = ?",
                    username, game);
                
                System.Diagnostics.Debug.WriteLine($"EnsureUserStateAsync: Creating new state for {username}/{game}");
                System.Diagnostics.Debug.WriteLine($"  Found {logCount} historical exp_log entries");
                System.Diagnostics.Debug.WriteLine($"  Calculated TotalExp from history: {totalExp}");

                await conn.InsertAsync(new ExpState
                {
                    Username = username,
                    Game = game,
                    TotalExp = totalExp, // Use calculated total from history
                    UpdatedAt = DateTime.UtcNow
                });
            }
        }

        public async Task<int> GetStoredTotalExpAsync(string username, string game)
        {
            var conn = await _db.GetConnectionAsync();
            var state = await conn.Table<ExpState>()
                .Where(x => x.Username == username && x.Game == game)
                .FirstOrDefaultAsync();
            return state?.TotalExp ?? 0;
        }

        public async Task<ExpTotals> GetExpTotalsAsync(string username, string game)
        {
            var conn = await _db.GetConnectionAsync();
            int stored = await GetStoredTotalExpAsync(username, game);
            try
            {
                var db = conn.GetConnection();
                using (db.Lock())
                    return new(stored, EffectiveTotalExp(db, username, game, stored));
            }
            catch (SQLite.SQLiteException ex) when (_db.IsReadOnly && EscalationCapService.IsMissingSchema(ex))
            {
                throw new InvalidOperationException(
                    "This secondary device needs a fresh sync before capped EXP can be shown.", ex);
            }
        }

        public async Task<CapLossTotals> GetCapLossTotalsAsync(string username, string game)
        {
            var totals = await GetExpTotalsAsync(username, game);
            var conn = await _db.GetConnectionAsync();
            // Read only the text column. Old logs may have an empty LoggedAt that cannot
            // be materialized as DateTime, and the award suffix is independent of date.
            var rows = await conn.QueryAsync<CapAwardMarker>(
                "SELECT Id, ActivityName FROM exp_log WHERE Username = ? AND Game = ? " +
                "AND ActivityName LIKE '%[CAPPED:%'", username, game);
            long blocked = 0;
            var recordedIds = new HashSet<int>();
            try
            {
                var recorded = await conn.QueryAsync<CapBlockedAward>(
                    "SELECT ExpLogId, BlockedExp FROM cap_blocked_awards WHERE Username = ? AND Game = ?",
                    username, game);
                foreach (var award in recorded)
                {
                    blocked += Math.Max(0, award.BlockedExp);
                    recordedIds.Add(award.ExpLogId);
                }
            }
            catch (SQLite.SQLiteException ex) when (_db.IsReadOnly &&
                EscalationCapService.IsMissingSchema(ex)) { }
            foreach (var row in rows)
            {
                if (recordedIds.Contains(row.Id)) continue;
                var match = System.Text.RegularExpressions.Regex.Match(row.ActivityName ?? "",
                    @"\[CAPPED:\s*(\d+)\s*/\s*(\d+)\]\s*$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success && long.TryParse(match.Groups[1].Value, out long awarded) &&
                    long.TryParse(match.Groups[2].Value, out long requested))
                    blocked += Math.Max(0, requested - awarded);
            }
            return new CapLossTotals(totals.HeldExp, blocked, totals.EffectiveExp);
        }

        private sealed class CapAwardMarker
        {
            public int Id { get; set; }
            public string ActivityName { get; set; } = "";
        }

        public async Task<int> GetTotalExpAsync(string username, string game) =>
            (await GetExpTotalsAsync(username, game)).EffectiveExp;

        public async Task<(int level, int expIntoLevel, int expNeeded)> GetProgressAsync(string username, string game)
        {
            int totalExp = await GetTotalExpAsync(username, game);
            return ExpEngine.GetProgress(totalExp);
        }

        public static LevelCapEvaluation EvaluateLevelCap(Activity activity, int currentLevel, int totalExp)
        {
            if (!activity.IsActive || activity.IsPossible)
                return new(LevelCapState.Inactive, false);
            if (activity.DisplayDayStreak >= activity.LevelCapStreakRequired)
                return new(LevelCapState.Satisfied, false);
            if (totalExp >= CapCeilingExp(activity.LevelCapAt))
                return new(LevelCapState.Blocking, true);
            return new(LevelCapState.WillBlock, false);
        }

        public static LevelCapEvaluation EvaluateLevelCap(
            EscalationLevelCap cap, int currentLevel, int currentAmount, int totalExp, bool enabled = true)
        {
            if (!enabled)
                return new(LevelCapState.Inactive, false);
            if (cap.LiftedAt.HasValue ||
                cap.RequirementType != LevelCapRequirementType.NotSetUp && currentAmount >= cap.RequiredAmount)
                return new(LevelCapState.Satisfied, false);
            if (totalExp >= CapCeilingExp(cap.Level))
                return new(LevelCapState.Blocking, true);
            return new(LevelCapState.WillBlock, false);
        }

        // The stored total is retained; only the effective total is limited.
        public static int CapCeilingExp(int capLevel) =>
            Math.Max(0, ExpEngine.CumulativeExpForLevel(capLevel) - 1);

        public static string CapStatusText(int capLevel, int totalExp)
        {
            int level = ExpEngine.GetLevelFromTotalExp(totalExp);
            int remaining = Math.Max(0, CapCeilingExp(capLevel) - totalExp);
            return remaining == 0
                ? $"Blocked · Lv {Math.Max(capLevel, level + 1)} locked until requirement met"
                : $"Holding · Lv {Math.Max(capLevel, level + 1)} locked · {remaining:N0} EXP until blocked";
        }

        /// <summary>
        /// Find an active legacy cap whose EXP ceiling has been reached.
        /// </summary>
        public async Task<Activity?> GetBlockingLevelCapAsync(string username, string game, int currentLevel)
        {
            var conn = await _db.GetConnectionAsync();
            int totalExp = await GetTotalExpAsync(username, game);
            
            // Find activities with level caps
            var cappedActivities = await conn.Table<Activity>()
                .Where(a => a.Username == username && a.Game == game && a.HasLevelCap && a.IsActive)
                .ToListAsync();

            foreach (var activity in cappedActivities)
            {
                // The cap is blocked only after the applicable EXP ceiling is reached.
                if (EvaluateLevelCap(activity, currentLevel, totalExp).IsBlocking)
                {
                    return activity;
                }
            }

            return null;
        }

        /// <summary>
        /// Get all active level caps for display purposes.
        /// </summary>
        public async Task<List<(Activity activity, bool isBlocking)>> GetAllLevelCapsAsync(string username, string game, int currentLevel)
        {
            var conn = await _db.GetConnectionAsync();
            int totalExp = await GetTotalExpAsync(username, game);
            
            var cappedActivities = await conn.Table<Activity>()
                .Where(a => a.Username == username && a.Game == game && a.HasLevelCap && a.IsActive)
                .ToListAsync();

            var result = new List<(Activity, bool)>();
            foreach (var activity in cappedActivities)
            {
                bool isBlocking = EvaluateLevelCap(activity, currentLevel, totalExp).IsBlocking;
                result.Add((activity, isBlocking));
            }

            return result.OrderBy(x => x.Item1.LevelCapAt).ToList();
        }

        private sealed record CapSnapshot(Activity? Legacy, EscalationLevelCap? Escalation,
            Activity? Target = null, int Amount = 0, bool Enabled = true)
        {
            public LevelCapKey Key => Legacy?.CapKey ?? Escalation!.CapKey;
            // Only time spent at the applicable EXP ceiling counts.
            public LevelCapEvaluation TimingAt(int totalExp)
            {
                return At(totalExp);
            }

            public int Level => Legacy?.LevelCapAt ?? Escalation!.Level;
            public LevelCapEvaluation At(int totalExp) => Legacy != null
                ? EvaluateLevelCap(Legacy, ExpEngine.GetLevelFromTotalExp(totalExp), totalExp)
                : EvaluateLevelCap(Escalation!, ExpEngine.GetLevelFromTotalExp(totalExp), Amount, totalExp, Enabled);
            public bool IsUnmet => Legacy != null
                ? Legacy.HasLevelCap && Legacy.IsActive && !Legacy.IsPossible &&
                  Legacy.DisplayDayStreak < Legacy.LevelCapStreakRequired
                : Enabled && !Escalation!.LiftedAt.HasValue &&
                  (Escalation.RequirementType == LevelCapRequirementType.NotSetUp || Amount < Escalation.RequiredAmount);
            public int Ceiling => CapCeilingExp(Level);
        }

        private static List<CapSnapshot> LoadCaps(SQLite.SQLiteConnection db, string username, string game)
        {
            // SELECT * maps only columns present in an older read-only snapshot.
            var caps = db.Query<Activity>(
                "SELECT * FROM game_activities WHERE Username = ? AND Game = ? AND HasLevelCap = 1",
                username, game).Select(a => new CapSnapshot(a, null)).ToList();
            bool enabled = db.Query<Game>(
                "SELECT * FROM games WHERE Username = ? AND GameId = ? LIMIT 1",
                username, game).FirstOrDefault()
                ?.UseEscalationCaps == true;
            foreach (var cap in db.Table<EscalationLevelCap>()
                .Where(c => c.Username == username && c.GameId == game).OrderBy(c => c.Level).ToList())
            {
                if (!enabled || cap.LiftedAt.HasValue)
                {
                    caps.Add(new(null, cap, Enabled: enabled));
                    continue;
                }
                var target = cap.TargetActivityId > 0 ? db.Find<Activity>(cap.TargetActivityId) : null;
                int amount = cap.RequirementType switch
                {
                    LevelCapRequirementType.UnlockOnce or LevelCapRequirementType.TotalAmount =>
                        Math.Max(0, (target?.TimesCompleted ?? cap.BaselineAmount) - cap.BaselineAmount),
                    LevelCapRequirementType.Streak => target?.DisplayDayStreak ?? 0,
                    LevelCapRequirementType.TotalDays => db.ExecuteScalar<int>(
                        "SELECT COUNT(DISTINCT date(LoggedAt, 'localtime')) FROM exp_log " +
                        "WHERE Username = ? AND Game = ? AND ActivityId = ? " +
                        "AND LoggedAt >= ? AND date(LoggedAt) IS NOT NULL",
                        username, game, cap.TargetActivityId, cap.CreatedAt),
                    _ => 0
                };
                caps.Add(new(null, cap, target, amount));
            }
            return caps;
        }

        internal static int EffectiveTotalExp(SQLite.SQLiteConnection db, string username,
            string game, int storedExp)
        {
            int effective = storedExp;
            foreach (var cap in LoadCaps(db, username, game).Where(cap => cap.IsUnmet))
                effective = Math.Min(effective, cap.Ceiling);
            return effective;
        }

        private static List<LevelCapPeriod> OpenPeriods(SQLite.SQLiteConnection db, string username, string game) =>
            db.Query<LevelCapPeriod>(@"SELECT Id, Username, GameId, IsEscalation, CapId, Level,
                CappedSinceUtc, EndedAtUtc, IsEstimated FROM level_cap_periods
                WHERE Username = ? AND GameId = ? AND EndedAtUtc IS NULL", username, game);

        private sealed class CapExpLogRow
        {
            public string ActivityName { get; set; } = "";
            public int DeltaExp { get; set; }
            public int TotalExp { get; set; }
            public int LevelAfter { get; set; }
            public string? LoggedAtText { get; set; }
        }

        private static List<LevelCapPeriod> TrackCaps(SQLite.SQLiteConnection db, string username, string game,
            int totalExp, List<CapSnapshot> caps, DateTime now, bool backfill = false)
        {
            int effectiveExp = totalExp;
            foreach (var cap in caps.Where(cap => cap.IsUnmet))
                effectiveExp = Math.Min(effectiveExp, cap.Ceiling);
            var blocking = caps.Where(c => c.TimingAt(effectiveExp).IsBlocking).ToDictionary(c => c.Key);
            var periods = OpenPeriods(db, username, game);
            foreach (var period in periods)
            {
                var key = new LevelCapKey(period.IsEscalation, period.CapId);
                if (blocking.TryGetValue(key, out var cap) && cap.Level == period.Level)
                {
                    blocking.Remove(key);
                    continue;
                }
                period.EndedAtUtc = now;
                db.Update(period);
            }
            periods.RemoveAll(p => p.EndedAtUtc.HasValue);
            var logs = backfill && blocking.Count > 0
                ? db.Query<CapExpLogRow>("SELECT ActivityName, DeltaExp, TotalExp, LevelAfter, " +
                    "CAST(LoggedAt AS TEXT) AS LoggedAtText FROM exp_log " +
                    "WHERE Username = ? AND Game = ? ORDER BY Id DESC", username, game)
                : null;
            foreach (var cap in blocking.Values)
            {
                var period = new LevelCapPeriod
                {
                    Username = username, GameId = game, IsEscalation = cap.Key.IsEscalation,
                    CapId = cap.Key.CapId, Level = cap.Level, IsEstimated = backfill,
                    CappedSinceUtc = logs == null ? now : EstimateStart(logs, cap, totalExp, now)
                };
                db.Insert(period);
                periods.Add(period);
            }
            return periods;
        }

        // Insertion order follows state changes even when catch-up awards are backdated.
        // Walk back through stored totals to the award that first reached this ceiling.
        // A marked capped award can cover a missing total.
        private static DateTime EstimateStart(List<CapExpLogRow> logs, CapSnapshot cap, int totalExp, DateTime now)
        {
            int ceiling = cap.Ceiling;
            DateTime start = now;
            foreach (var log in logs)
            {
                bool cappedAward = log.ActivityName?.Contains("[CAPPED:", StringComparison.OrdinalIgnoreCase) == true;
                if (log.LevelAfter <= 0 && log.TotalExp == 0 && log.DeltaExp == 0 && !cappedAward) continue;
                if (log.TotalExp < ceiling && !(cappedAward && log.TotalExp == 0)) break;
                if (DateTime.TryParse(log.LoggedAtText,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal |
                    System.Globalization.DateTimeStyles.AdjustToUniversal, out var loggedAt) &&
                    loggedAt > DateTime.MinValue && loggedAt <= now)
                    start = DateTime.SpecifyKind(loggedAt, DateTimeKind.Utc);
                if (log.DeltaExp > 0 && log.TotalExp - (long)log.DeltaExp < ceiling) break;
            }
            if (cap.Escalation is { } escalation && escalation.CreatedAt > start)
                return escalation.CreatedAt > now ? now : DateTime.SpecifyKind(escalation.CreatedAt, DateTimeKind.Utc);
            return start;
        }

        internal static void BackfillCapPeriods(SQLite.SQLiteConnection db)
        {
            var games = db.Query<ExpState>(@"SELECT Username, Game FROM game_activities WHERE HasLevelCap = 1
                UNION SELECT Username, GameId FROM escalation_level_caps");
            foreach (var row in games)
            {
                int totalExp = CurrentTotalExp(db, row.Username, row.Game);
                TrackCaps(db, row.Username, row.Game, totalExp, LoadCaps(db, row.Username, row.Game),
                    DateTime.UtcNow, backfill: true);
            }
        }

        private static int CurrentTotalExp(SQLite.SQLiteConnection db, string username, string game) =>
            db.Table<ExpState>()
                .FirstOrDefault(s => s.Username == username && s.Game == game)?.TotalExp ?? 0;

        internal static void RefreshCapPeriods(SQLite.SQLiteConnection db, string username, string game) =>
            TrackCaps(db, username, game, CurrentTotalExp(db, username, game),
                LoadCaps(db, username, game), DateTime.UtcNow);

        internal async Task RefreshCapPeriodsAfterCompletionAsync(string username, string game)
        {
            if (_db.IsReadOnly) return;
            var conn = await _db.GetConnectionAsync();
            await conn.RunInTransactionAsync(db => RefreshCapPeriods(db, username, game));
            EscalationCapDecisionCache.Invalidate(username, game);
        }

        /// <summary>Current blocking period or latest closed period, measured in local calendar days.</summary>
        public async Task<List<LevelCapStatus>> GetLevelCapStatusesAsync(string username, string gameId)
        {
            var conn = await _db.GetConnectionAsync();
            var result = new List<LevelCapStatus>();
            void Read(SQLite.SQLiteConnection db, bool readOnly)
            {
                int storedExp = CurrentTotalExp(db, username, gameId);
                var caps = LoadCaps(db, username, gameId);
                int totalExp = storedExp;
                foreach (var cap in caps.Where(cap => cap.IsUnmet))
                    totalExp = Math.Min(totalExp, cap.Ceiling);
                var now = DateTime.UtcNow;
                var periods = readOnly ? OpenPeriods(db, username, gameId)
                    : TrackCaps(db, username, gameId, storedExp, caps, now);
                var closed = db.Query<LevelCapPeriod>(@"SELECT * FROM level_cap_periods WHERE Id IN (
                    SELECT MAX(Id) FROM level_cap_periods
                    WHERE Username = ? AND GameId = ? AND EndedAtUtc IS NOT NULL
                    GROUP BY IsEscalation, CapId, Level)",
                    username, gameId);
                foreach (var cap in caps.OrderBy(c => c.Level))
                {
                    var evaluation = cap.TimingAt(totalExp);
                    var candidates = evaluation.State switch
                    {
                        LevelCapState.Blocking => periods,
                        LevelCapState.Satisfied => closed,
                        _ => null
                    };
                    var period = candidates?.FirstOrDefault(p => p.IsEscalation == cap.Key.IsEscalation &&
                        p.CapId == cap.Key.CapId && p.Level == cap.Level);
                    DateTime? start = period == null ? null : DateTime.SpecifyKind(period.CappedSinceUtc, DateTimeKind.Utc);
                    DateTime? end = period?.EndedAtUtc is DateTime ended ? DateTime.SpecifyKind(ended, DateTimeKind.Utc) : null;
                    int? days = start.HasValue
                        ? Math.Max(0, ((end ?? now).ToLocalTime().Date - start.Value.ToLocalTime().Date).Days)
                        : null;
                    result.Add(new(cap.Key.IsEscalation, cap.Key.CapId, cap.Level, evaluation.State,
                        start, days, period?.IsEstimated == true, end));
                }
            }

            if (!_db.IsReadOnly)
                await conn.RunInTransactionAsync(db => Read(db, false));
            else
            {
                // The secondary connection disallows transactions, including read transactions.
                try
                {
                    await Task.Run(() =>
                    {
                        var db = conn.GetConnection();
                        using (db.Lock()) Read(db, true);
                    });
                }
                catch (SQLite.SQLiteException ex) when (EscalationCapService.IsMissingSchema(ex))
                {
                    throw new InvalidOperationException(
                        "This secondary device needs a fresh sync before level cap durations can be shown.", ex);
                }
            }
            return result;
        }

        internal async Task<(int Awarded, bool AlreadyAwarded, string? CapReason, ExpCapBlock? CapBlock)> ApplyExpAsync(
            string username, string game, string activityName, int deltaExp, int activityId = 0,
            DateTime? backdatedTo = null, Func<SQLite.SQLiteConnection, bool>? markAward = null,
            int spotCompletionUnits = 0, DateTime? spotApplicationDay = null, SpotAwardTarget? spotTarget = null)
        {
            if (_db.IsReadOnly)
            {
                ReadOnlyModeNotifier.ShowBlockedWriteMessage();
                throw new InvalidOperationException("EXP cannot be awarded on a read-only device.");
            }

            var conn = await _db.GetConnectionAsync();
            var loggedAtUtc = NormalizeLoggedAtUtc(backdatedTo);

            int awarded = 0;
            bool alreadyAwarded = false;
            string? capReason = null;
            ExpCapBlock? capBlock = null;
            await conn.RunInTransactionAsync(db =>
            {
                if (markAward != null && !markAward(db))
                {
                    alreadyAwarded = true;
                    return;
                }

                // Get current state
                var state = db.Table<ExpState>()
                    .Where(x => x.Username == username && x.Game == game)
                    .FirstOrDefault();

                int currentExp = state?.TotalExp ?? 0;

                // Check for level cap blocking (only for positive EXP)
                int actualDeltaExp = deltaExp;
                string blockedReason = null;

                var caps = LoadCaps(db, username, game);
                if (deltaExp > 0)
                {
                    var unmetCaps = caps.Where(c => c.IsUnmet).OrderBy(c => c.Ceiling).ToList();
                    var limitingCap = unmetCaps.FirstOrDefault();
                    var blockingActivity = limitingCap?.Legacy;
                    var blocking = limitingCap?.Escalation != null ? limitingCap : null;
                    var blockingEscalationCap = blocking?.Escalation;
                    int escalationProgress = blocking?.Amount ?? 0;
                    var escalationTarget = blocking?.Target;

                    if (unmetCaps.Count > 0)
                    {
                        int maxAllowedExp = unmetCaps[0].Ceiling;
                        if ((long)currentExp + deltaExp > maxAllowedExp)
                        {
                            actualDeltaExp = (int)Math.Max(0, (long)maxAllowedExp - currentExp);

                            string unlockText;
                            int requiredActivityId;
                            int capLevel;

                            if (blockingActivity != null)
                            {
                                capLevel = blockingActivity.LevelCapAt;
                                requiredActivityId = blockingActivity.Id;
                                unlockText = $"Reach a {blockingActivity.LevelCapStreakRequired}-day streak on '{(blockingActivity.IsImageOnly ? "Private activity" : blockingActivity.Name)}' " +
                                    $"({blockingActivity.DisplayDayStreak} / {blockingActivity.LevelCapStreakRequired} days).";
                                blockedReason = $"Level capped at {blockingActivity.LevelCapAt} by '{(blockingActivity.IsImageOnly ? "Private activity" : blockingActivity.Name)}' " +
                                               $"(need {blockingActivity.LevelCapStreakRequired}-day streak, current: {blockingActivity.DisplayDayStreak})";
                                capReason = $"Capped: Lv {blockingActivity.LevelCapAt} needs a {blockingActivity.LevelCapStreakRequired}-day streak on {(blockingActivity.IsImageOnly ? "Private activity" : blockingActivity.Name)}";
                            }
                            else
                            {
                                capLevel = blockingEscalationCap!.Level;
                                requiredActivityId = escalationTarget?.Id ?? 0;
                                string requirementText = EscalationCapService.PlainRequirementText(blockingEscalationCap, escalationTarget);
                                string progressText = EscalationCapService.ProgressText(blockingEscalationCap, escalationProgress);
                                unlockText = $"{requirementText} ({progressText}).";
                                string requirement = EscalationCapService.RequirementText(blockingEscalationCap!, escalationTarget);
                                string progress = EscalationCapService.ProgressText(blockingEscalationCap!, escalationProgress);
                                blockedReason = $"Escalation level cap at Lv {blockingEscalationCap!.Level}: {requirement} ({progress})";
                                capReason = $"Capped: {requirement} — {progress}";
                            }

                            capBlock = new ExpCapBlock(capLevel, requiredActivityId, unlockText,
                                deltaExp, actualDeltaExp);

                            System.Diagnostics.Debug.WriteLine($"[LEVEL CAP] {blockedReason}");
                            System.Diagnostics.Debug.WriteLine($"[LEVEL CAP] Original EXP: {deltaExp}, Capped to: {actualDeltaExp}");
                        }
                    }
                }

                int newTotal = currentExp + actualDeltaExp;

                // New log level markers reflect effective progress; stored totals remain historical.
                int effectiveBefore = currentExp;
                int effectiveAfter = newTotal;
                foreach (var cap in caps.Where(cap => cap.IsUnmet))
                {
                    int ceiling = cap.Ceiling;
                    effectiveBefore = Math.Min(effectiveBefore, ceiling);
                    effectiveAfter = Math.Min(effectiveAfter, ceiling);
                }
                var (levelBefore, _, _) = ExpEngine.GetProgress(effectiveBefore);
                var (levelAfter, _, _) = ExpEngine.GetProgress(effectiveAfter);

                // Update or insert state
                if (state != null)
                {
                    state.TotalExp = newTotal;
                    state.UpdatedAt = DateTime.UtcNow;
                    db.Update(state);
                }
                else
                {
                    db.Insert(new ExpState
                    {
                        Username = username,
                        Game = game,
                        TotalExp = newTotal,
                        UpdatedAt = DateTime.UtcNow
                    });
                }

                // Log the change with level tracking
                // Include blocked info in activity name if applicable
                string loggedName = blockedReason != null
                    ? $"{activityName} [CAPPED: {actualDeltaExp}/{deltaExp}]"
                    : activityName;

                var expLog = new ExpLog
                {
                    Username = username,
                    Game = game,
                    ActivityId = activityId,
                    ActivityName = loggedName,
                    DeltaExp = actualDeltaExp,
                    TotalExp = newTotal,
                    LevelBefore = levelBefore,
                    LevelAfter = levelAfter,
                    LoggedAt = loggedAtUtc
                };
                db.Insert(expLog);
                if (spotCompletionUnits > 0 && activityId > 0)
                    SpotActivityApplications.Record(db, username, activityId, expLog.Id,
                        spotApplicationDay ?? SpotActivityApplications.ApplicationDay(backdatedTo), spotCompletionUnits, spotTarget);
                if (deltaExp > actualDeltaExp)
                    db.Insert(new CapBlockedAward
                    {
                        Username = username, Game = game, ExpLogId = expLog.Id,
                        BlockedExp = deltaExp - actualDeltaExp
                    });

                // TotalDays includes the log inserted above, even for a zero-EXP unlock.
                if (caps.Any(c => c.Escalation?.RequirementType == LevelCapRequirementType.TotalDays &&
                                  c.Escalation.TargetActivityId == activityId))
                    caps = LoadCaps(db, username, game);
                TrackCaps(db, username, game, newTotal, caps, DateTime.UtcNow);
                awarded = actualDeltaExp;
            });
            if (!alreadyAwarded)
                EscalationCapDecisionCache.Invalidate(username, game);
            return (awarded, alreadyAwarded, capReason, capBlock);
        }

        public async Task<List<ExpLog>> GetExpLogsForActivityOnDateAsync(string username, string game, int activityId, DateTime date)
        {
            var conn = await _db.GetConnectionAsync();
            var logs = await conn.Table<ExpLog>()
                .Where(x => x.Username == username && x.Game == game && x.ActivityId == activityId)
                .ToListAsync();

            var localDate = date.Date;
            return logs
                .Where(log => log.KnownLoggedAt?.ToLocalTime().Date == localDate)
                .OrderByDescending(log => log.LoggedAt)
                .ToList();
        }

        private static DateTime NormalizeLoggedAtUtc(DateTime? backdatedTo)
        {
            if (!backdatedTo.HasValue)
                return DateTime.UtcNow;

            var value = backdatedTo.Value;
            if (value.Kind == DateTimeKind.Utc)
                return value;

            var local = value.Kind == DateTimeKind.Local
                ? value
                : DateTime.SpecifyKind(value, DateTimeKind.Local);

            return local.ToUniversalTime();
        }

        /// <summary>
        /// Handle level down when a streak is broken on a level-cap activity.
        /// Returns true if a level down occurred.
        /// </summary>
        internal async Task<(bool leveledDown, int fromLevel, int toLevel, int expLost)>
            HandleStreakBreakLevelDownAsync(string username, string game, Activity activity)
        {
            if (_db.IsReadOnly || activity.IsPossible || !activity.HasLevelCap ||
                !activity.LevelDownOnStreakBreak)
            {
                return (false, 0, 0, 0);
            }

            var conn = await _db.GetConnectionAsync();
            
            var state = await conn.Table<ExpState>()
                .Where(x => x.Username == username && x.Game == game)
                .FirstOrDefaultAsync();

            if (state == null) return (false, 0, 0, 0);

            var (currentLevel, _, _) = ExpEngine.GetProgress(state.TotalExp);

            // Only level down if we're above the cap level
            if (currentLevel <= activity.LevelCapAt)
            {
                return (false, 0, 0, 0);
            }

            // Calculate EXP for the cap level (start of that level)
            int targetExp = ExpEngine.CumulativeExpForLevel(activity.LevelCapAt);
            int expLost = state.TotalExp - targetExp;

            // Set EXP to start of cap level
            state.TotalExp = targetExp;
            state.UpdatedAt = DateTime.UtcNow;
            await conn.RunInTransactionAsync(db =>
            {
                db.Update(state);

                // Log the level down
                db.Insert(new ExpLog
                {
                    Username = username,
                    Game = game,
                    ActivityId = activity.Id,
                    ActivityName = $"⚠️ LEVEL DOWN: Broke streak on '{activity.Name}'",
                    DeltaExp = -expLost,
                    TotalExp = targetExp,
                    LevelBefore = currentLevel,
                    LevelAfter = activity.LevelCapAt,
                    LoggedAt = DateTime.UtcNow
                });
                TrackCaps(db, username, game, targetExp, LoadCaps(db, username, game), DateTime.UtcNow);
            });
            EscalationCapDecisionCache.Invalidate(username, game);

            System.Diagnostics.Debug.WriteLine($"[LEVEL DOWN] {activity.Name} streak broken!");
            System.Diagnostics.Debug.WriteLine($"[LEVEL DOWN] Level {currentLevel} -> {activity.LevelCapAt}, lost {expLost} EXP");

            return (true, currentLevel, activity.LevelCapAt, expLost);
        }

        public async Task<List<ExpLog>> GetRecentLogsAsync(string username, string game, int limit = 20)
        {
            var conn = await _db.GetConnectionAsync();
            return await conn.Table<ExpLog>()
                .Where(x => x.Username == username && x.Game == game)
                .OrderByDescending(x => x.Id)
                .Take(limit)
                .ToListAsync();
        }
    }
}
