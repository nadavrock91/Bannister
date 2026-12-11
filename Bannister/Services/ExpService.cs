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
                var logs = await conn.Table<ExpLog>()
                    .Where(x => x.Username == username && x.Game == game)
                    .ToListAsync();
                
                int totalExp = logs.Sum(log => log.DeltaExp);
                
                System.Diagnostics.Debug.WriteLine($"EnsureUserStateAsync: Creating new state for {username}/{game}");
                System.Diagnostics.Debug.WriteLine($"  Found {logs.Count} historical exp_log entries");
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

        public async Task<int> GetTotalExpAsync(string username, string game)
        {
            var conn = await _db.GetConnectionAsync();
            var state = await conn.Table<ExpState>()
                .Where(x => x.Username == username && x.Game == game)
                .FirstOrDefaultAsync();
            return state?.TotalExp ?? 0;
        }

        public async Task<(int level, int expIntoLevel, int expNeeded)> GetProgressAsync(string username, string game)
        {
            int totalExp = await GetTotalExpAsync(username, game);
            return ExpEngine.GetProgress(totalExp);
        }

        public static LevelCapEvaluation EvaluateLevelCap(Activity activity, int currentLevel)
        {
            if (!activity.IsActive)
                return new(LevelCapState.Inactive, false);
            if (activity.DisplayDayStreak >= activity.LevelCapStreakRequired)
                return new(LevelCapState.Satisfied, false);
            if (currentLevel >= activity.LevelCapAt)
                return new(LevelCapState.Blocking, true);
            return new(LevelCapState.WillBlock, false);
        }

        public static LevelCapEvaluation EvaluateLevelCap(
            EscalationLevelCap cap, int currentLevel, int currentAmount, bool enabled = true)
        {
            if (!enabled)
                return new(LevelCapState.Inactive, false);
            if (cap.LiftedAt.HasValue ||
                cap.RequirementType != LevelCapRequirementType.NotSetUp && currentAmount >= cap.RequiredAmount)
                return new(LevelCapState.Satisfied, false);
            if (currentLevel >= cap.Level)
                return new(LevelCapState.Blocking, true);
            return new(LevelCapState.WillBlock, false);
        }

        /// <summary>
        /// Check if there's an active level cap blocking EXP gain.
        /// Returns the blocking activity if capped, null otherwise.
        /// </summary>
        public async Task<Activity?> GetBlockingLevelCapAsync(string username, string game, int currentLevel)
        {
            var conn = await _db.GetConnectionAsync();
            
            // Find activities with level caps
            var cappedActivities = await conn.Table<Activity>()
                .Where(a => a.Username == username && a.Game == game && a.HasLevelCap && a.IsActive)
                .ToListAsync();

            foreach (var activity in cappedActivities)
            {
                // Check if we're at or past the cap level AND streak requirement not met
                if (EvaluateLevelCap(activity, currentLevel).IsBlocking)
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
            
            var cappedActivities = await conn.Table<Activity>()
                .Where(a => a.Username == username && a.Game == game && a.HasLevelCap && a.IsActive)
                .ToListAsync();

            var result = new List<(Activity, bool)>();
            foreach (var activity in cappedActivities)
            {
                bool isBlocking = EvaluateLevelCap(activity, currentLevel).IsBlocking;
                result.Add((activity, isBlocking));
            }

            return result.OrderBy(x => x.Item1.LevelCapAt).ToList();
        }

        internal async Task<(int Awarded, bool AlreadyAwarded, string? CapReason)> ApplyExpAsync(
            string username, string game, string activityName, int deltaExp, int activityId = 0,
            DateTime? backdatedTo = null, Func<SQLite.SQLiteConnection, bool>? markAward = null)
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
                var (currentLevel, _, _) = ExpEngine.GetProgress(currentExp);

                // Check for level cap blocking (only for positive EXP)
                int actualDeltaExp = deltaExp;
                string blockedReason = null;

                if (deltaExp > 0)
                {
                    var cappedActivities = db.Table<Activity>()
                        .Where(a => a.Username == username && a.Game == game && a.HasLevelCap && a.IsActive)
                        .ToList();
                    var blockingActivity = cappedActivities
                        .FirstOrDefault(a => EvaluateLevelCap(a, currentLevel).IsBlocking);
                    EscalationLevelCap? blockingEscalationCap = null;
                    int escalationProgress = 0;
                    Activity? escalationTarget = null;
                    var gameRow = db.Table<Game>()
                        .Where(row => row.Username == username && row.GameId == game)
                        .FirstOrDefault();
                    if (gameRow?.UseEscalationCaps == true)
                    {
                        var escalationCaps = db.Table<EscalationLevelCap>()
                            .Where(cap => cap.Username == username && cap.GameId == game)
                            .ToList();
                        foreach (var escalationCap in escalationCaps.OrderBy(cap => cap.Level))
                        {
                            escalationTarget = escalationCap.TargetActivityId > 0
                                ? db.Table<Activity>().FirstOrDefault(activity => activity.Id == escalationCap.TargetActivityId)
                                : null;
                            escalationProgress = escalationCap.RequirementType switch
                            {
                                LevelCapRequirementType.UnlockOnce or LevelCapRequirementType.TotalAmount =>
                                    Math.Max(0, (escalationTarget?.TimesCompleted ?? escalationCap.BaselineAmount) - escalationCap.BaselineAmount),
                                LevelCapRequirementType.Streak => escalationTarget?.DisplayDayStreak ?? 0,
                                LevelCapRequirementType.TotalDays => db.Table<ExpLog>()
                                    .Where(log => log.Username == username && log.Game == game &&
                                        log.ActivityId == escalationCap.TargetActivityId && log.LoggedAt >= escalationCap.CreatedAt)
                                    .ToList()
                                    .Select(log => log.LoggedAt.ToLocalTime().Date)
                                    .Distinct()
                                    .Count(),
                                _ => 0
                            };
                            if (EvaluateLevelCap(escalationCap, currentLevel, escalationProgress).IsBlocking)
                            {
                                blockingEscalationCap = escalationCap;
                                break;
                            }
                        }
                    }

                    if (blockingActivity != null || blockingEscalationCap != null)
                    {
                        // Calculate how much EXP would be needed to level up
                        int expForNextLevel = ExpEngine.CumulativeExpForLevel(currentLevel + 1);

                        // If gaining this EXP would push us to next level, cap it
                        if (currentExp + deltaExp >= expForNextLevel)
                        {
                            // Cap EXP so we stay at exactly the threshold minus 1
                            int maxAllowedExp = expForNextLevel - 1;
                            actualDeltaExp = Math.Max(0, maxAllowedExp - currentExp);

                            if (blockingActivity != null)
                            {
                                blockedReason = $"Level capped at {blockingActivity.LevelCapAt} by '{blockingActivity.Name}' " +
                                               $"(need {blockingActivity.LevelCapStreakRequired}-day streak, current: {blockingActivity.DisplayDayStreak})";
                                capReason = $"Capped: Lv {blockingActivity.LevelCapAt} needs a {blockingActivity.LevelCapStreakRequired}-day streak on {blockingActivity.Name}";
                            }
                            else
                            {
                                string requirement = EscalationCapService.RequirementText(blockingEscalationCap!, escalationTarget);
                                string progress = EscalationCapService.ProgressText(blockingEscalationCap!, escalationProgress);
                                blockedReason = $"Escalation level cap at Lv {blockingEscalationCap!.Level}: {requirement} ({progress})";
                                capReason = $"Capped: {requirement} — {progress}";
                            }

                            System.Diagnostics.Debug.WriteLine($"[LEVEL CAP] {blockedReason}");
                            System.Diagnostics.Debug.WriteLine($"[LEVEL CAP] Original EXP: {deltaExp}, Capped to: {actualDeltaExp}");
                        }
                    }
                }

                int newTotal = currentExp + actualDeltaExp;

                // Calculate levels before and after
                var (levelBefore, _, _) = ExpEngine.GetProgress(currentExp);
                var (levelAfter, _, _) = ExpEngine.GetProgress(newTotal);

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

                db.Insert(new ExpLog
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
                });

                awarded = actualDeltaExp;
            });
            return (awarded, alreadyAwarded, capReason);
        }

        public async Task<List<ExpLog>> GetExpLogsForActivityOnDateAsync(string username, string game, int activityId, DateTime date)
        {
            var conn = await _db.GetConnectionAsync();
            var logs = await conn.Table<ExpLog>()
                .Where(x => x.Username == username && x.Game == game && x.ActivityId == activityId)
                .ToListAsync();

            var localDate = date.Date;
            return logs
                .Where(log => log.LoggedAt.ToLocalTime().Date == localDate)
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
            if (!activity.HasLevelCap || !activity.LevelDownOnStreakBreak)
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
            await conn.UpdateAsync(state);

            // Log the level down
            await conn.InsertAsync(new ExpLog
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
