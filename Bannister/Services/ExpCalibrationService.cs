using System.Globalization;
using System.Text;
using Bannister.Models;
using SQLite;

namespace Bannister.Services;

// Collects game context for calibration. EXP replay and every EXP write remain in ExpAwarder.
public sealed class ExpCalibrationService(
    DatabaseService db, ExpService exp, ActivityService activities,
    EscalationCapService escalationCaps, LevelMeaningService meanings, ExpAwarder awarder,
    PrivacyModeService privacy, ExpAuditService auditService)
{
    public static string ActivityDisplayName(Activity activity)
    {
        if (activity.IsImageOnly) return "Private activity";
        string name = (activity.Name ?? "").Trim();
        if (name.Length == 0) return "";
        if (name.Contains('_') && !name.Contains(' '))
        {
            name = name.Replace('_', ' ');
            name = char.ToUpperInvariant(name[0]) + name[1..];
        }
        return name;
    }

    public static bool IsPenalty(Activity activity, IEnumerable<ExpLog>? logs = null) =>
        activity.ExpGain < 0 || (activity.RewardType == "PercentOfLevel" && activity.PercentOfLevel < 0) ||
        string.Equals(activity.Category, "Negative", StringComparison.OrdinalIgnoreCase) ||
        (logs?.Any(log => log.ActivityId == activity.Id && log.DeltaExp < 0) ?? false);

    public async Task<List<ExpCalibrationIteration>> GetHistoryAsync(string username, string gameId)
    {
        try
        {
            var rows = db.IsReadOnly
                ? await db.ReadExistingColumnsAsync<ExpCalibrationIteration>(
                    "WHERE [Username] = ? AND [GameId] = ?", username, gameId)
                : await (await db.GetConnectionAsync()).Table<ExpCalibrationIteration>()
                    .Where(item => item.Username == username && item.GameId == gameId).ToListAsync();
            return rows.OrderByDescending(item => item.Id).ToList();
        }
        catch (SQLiteException ex) when (db.IsReadOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("This secondary device needs a fresh sync before calibration history can be shown.", ex);
        }
    }

    public async Task<string> BuildPromptAsync(Game game, bool meaningfulLevelOnly = false,
        bool relevanceAndReward = false)
    {
        var tiers = await meanings.GetTiersAsync(game.Username, game.GameId);
        if (tiers.Count != 10)
            throw new InvalidOperationException("Complete all ten level meaning tiers before calibrating EXP.");
        var reflections = await meanings.GetReflectionsAsync(game.Username, game.GameId);
        var points = await meanings.GetGamePointsAsync(game);
        var mode = privacy.GetDisplayMode(game.Username);
        var allActivityRows = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(item => item.Game == game.GameId).OrderBy(item => item.Id).ToList();
        var activityRows = allActivityRows.Where(item => !item.IsCalibrationLocked &&
            ActivityDisplayRules.IsVisible(item, mode)).ToList();
        var hiddenActivityIds = allActivityRows.Where(item => item.IsCalibrationLocked ||
                !ActivityDisplayRules.IsVisible(item, mode))
            .Select(item => item.Id).ToHashSet();
        var conn = await db.GetConnectionAsync();
        var logs = await conn.Table<ExpLog>()
            .Where(item => item.Username == game.Username && item.Game == game.GameId).ToListAsync();
        logs = logs.Where(item => !hiddenActivityIds.Contains(item.ActivityId)).ToList();
        int total = await exp.GetStoredTotalExpAsync(game.Username, game.GameId);
        int level = ExpEngine.GetProgress(total).level;
        var allCapProgress = await escalationCaps.GetProgressAsync(game.Username, game.GameId,
            level, game.UseEscalationCaps);
        var capProgress = allCapProgress
            .Where(cap => cap.TargetActivity == null ||
                (!cap.TargetActivity.IsCalibrationLocked && ActivityDisplayRules.IsVisible(cap.TargetActivity, mode)))
            .ToList();
        var hiddenCapIds = allCapProgress.Where(cap => cap.TargetActivity != null &&
                (cap.TargetActivity.IsCalibrationLocked || !ActivityDisplayRules.IsVisible(cap.TargetActivity, mode)))
            .Select(cap => cap.Cap.Id).ToHashSet();
        var periods = (await ReadCapPeriodsAsync(conn, game.Username, game.GameId, db.IsReadOnly))
            .Where(period => period.IsEscalation ? !hiddenCapIds.Contains(period.CapId) :
                !hiddenActivityIds.Contains(period.CapId)).ToList();
        if (relevanceAndReward)
        {
            var audit = await auditService.BuildAsync(game);
            var prompt = new StringBuilder();
            prompt.AppendLine("Evaluate separately how long each Fixed activity develops me (relevance) and its EXP per completion (reward weight). Relevance is a hint for an optional hard stop; it does not automatically taper or stop EXP. Consider aggregate shares, repetition and overlap. Bannister computes projected EXP; do not do arithmetic yourself. No other settings change. Penalty rewards must remain negative and explicit.");
            prompt.AppendLine($"Game: {game.DisplayName} (key {game.GameId}). Blind assessment: {(audit.BlindAssessment is null ? "none" : $"Lv {audit.BlindAssessment.MinLevel}-{audit.BlindAssessment.MaxLevel}, likely {audit.BlindAssessment.LikelyLevel}, {audit.BlindAssessment.Confidence}")}.");
            prompt.AppendLine("Level meaning ladder:");
            foreach (var tier in tiers)
                prompt.AppendLine($"- Lv {tier.StartLevel}: {tier.Title} | {tier.InRealLife} | {tier.Example}");
            prompt.AppendLine("Context Game data points:");
            foreach (var point in points)
                prompt.AppendLine($"- Priority {point.Priority}: {point.Text}");
            prompt.AppendLine("EXP audit. Recorded award rows and the current completion counter are different measures. Shares are of game EXP:");
            foreach (var row in audit.Rows.Where(row => activityRows.Any(activity => activity.Id == row.Activity.Id) && row.Activity.RewardType == "Fixed"))
            {
                var activity = row.Activity;
                string modeLabel = activity.IsCustomExpOverride || !ExpAwarder.UsesMeaningfulLevelFormula(activity) ? "EXPLICIT" : "DERIVED";
                prompt.AppendLine($"- ID {activity.Id} | {ActivityDisplayName(activity)} | relevance Lv {activity.MeaningfulUntilLevel} | {modeLabel} | {activity.ExpGain} EXP per completion | {row.AwardRows} recorded award rows | {row.CompletionCounter} current completion counter | {row.CurrentExp} EXP | {row.CurrentShare:F1}% share | {row.RetainedRows} rows kept at recorded amount | {(IsPenalty(activity, logs) ? "PENALTY: negative explicit reward only" : "")}");
            }
            prompt.AppendLine("Return only these pipe rows; no Markdown, embedded pipes or line breaks inside fields:");
            prompt.AppendLine($"GAME|{game.GameId}|{game.DisplayName.Replace('|', ' ')}");
            prompt.AppendLine("REWARD|activity ID|activity name exactly as listed|meaningful level 1-100|DERIVED or EXPLICIT|AUTO for DERIVED, or signed whole-number EXP for EXPLICIT|one-line reason");
            prompt.AppendLine("DERIVED sets EXP per completion to meaningful level × 2. EXPLICIT uses the proposed EXP amount independently. The hard stop stays unchanged. For a penalty use EXPLICIT and a negative amount. Include only activities you want to change.");
            return prompt.ToString();
        }
        if (meaningfulLevelOnly)
        {
            var levelPrompt = new StringBuilder();
            levelPrompt.AppendLine("Recommend only a MeaningfulUntilLevel (1-100) for non-penalty activities in this game. Derived Fixed rewards become level × 2 EXP per completion; Explicit and legacy stored amounts stay unchanged. Penalty activities are excluded and must not receive LEVEL rows. Do not recommend changes to any other activity setting. Do not invent activities. Recorded award rows are not the same as completions; the current completion counter is separate and may include awards with multiple rows.");
            levelPrompt.AppendLine($"Game: {game.DisplayName} (key {game.GameId}); current Lv {level}; total EXP {total}.");
            levelPrompt.AppendLine("Level meaning ladder:");
            foreach (var tier in tiers)
                levelPrompt.AppendLine($"- Lv {tier.StartLevel}: {tier.Title} | {tier.InRealLife} | {tier.Example}");
            levelPrompt.AppendLine("Activities (current MeaningfulUntilLevel and context):");
            foreach (var activity in activityRows.Where(item => ActivityDisplayName(item).Length > 0 &&
                !IsPenalty(item, logs)))
            {
                var own = logs.Where(item => item.ActivityId == activity.Id).ToList();
                levelPrompt.AppendLine($"- ID {activity.Id} | {ActivityDisplayName(activity)} | current Lv {activity.MeaningfulUntilLevel} | {(activity.IsImageOnly && activity.Category == activity.Name ? "Private category" : activity.Category)} | {activity.Notes} | {(activity.IsActive ? "active" : "inactive")} | {own.Count} recorded award rows | {activity.TimesCompleted} current completion counter (not historical log count) | {own.Sum(item => item.DeltaExp)} historical EXP");
            }
            levelPrompt.AppendLine($"Excluded penalty activities: {activityRows.Count(item => IsPenalty(item, logs))}; leave them unchanged.");
            levelPrompt.AppendLine("Return only one row per activity, with no Markdown or extra fields:");
            levelPrompt.AppendLine($"GAME|{game.GameId}|{game.DisplayName.Replace('|', ' ')}");
            levelPrompt.AppendLine("LEVEL|activity ID|activity name|new MeaningfulUntilLevel (integer 1-100)");
            return levelPrompt.ToString();
        }
        var sb = new StringBuilder();
        sb.AppendLine("Assess whether my game level matches my real-world behaviour. Be honest, not flattering. Recommend activity EXP settings that make the level meaning ladder reflect what I actually do. Do not invent activities.");
        sb.AppendLine($"Game: {game.DisplayName} (key {game.GameId}); current Lv {level}; total EXP {total}.");
        if (mode != ActivityDisplayMode.All)
            sb.AppendLine("Activity details, activity history and monthly totals below follow the current visibility mode. Current level and total EXP remain the full game totals.");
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
            sb.AppendLine($"- ID {activity.Id} | {ActivityDisplayName(activity)} | category {(activity.IsImageOnly && activity.Category == activity.Name ? "Private category" : activity.Category)} | {(activity.IsActive ? "Active" : "Inactive")} | {activity.RewardType} | meaningful until Lv {activity.MeaningfulUntilLevel} | {(activity.RewardType != "Fixed" ? "other" : activity.IsCustomExpOverride ? "explicit custom" : ExpAwarder.UsesMeaningfulLevelFormula(activity) ? "level formula" : "legacy EXP value (unmarked)")} | flat {activity.ExpGain} | percent {activity.PercentOfLevel.ToString(CultureInfo.InvariantCulture)} | cutoff Lv {activity.PercentCutoffLevel} | stops giving EXP at Lv {activity.StopsContributingAtLevel?.ToString() ?? "none"} | multiplier {activity.Multiplier} | zero-count {activity.IsZeroCount} | streak tracked {activity.IsStreakTracked} | current display streak {activity.DisplayDayStreak} | auto-award {activity.AutoAwardFrequency} {activity.AutoAwardDays} | display {activity.DisplayDaysOfWeek} day {activity.DisplayDayOfMonth}");
        sb.AppendLine("EXP history by activity (recorded award rows, current completion counter, total, first/last, share of current total, last 30 days). The completion counter is current activity state, not a reconstruction from log rows:");
        foreach (var activity in activityRows)
        {
            var own = logs.Where(item => item.ActivityId == activity.Id).OrderBy(item => item.LoggedAt).ToList();
            var dated = own.Where(item => item.KnownLoggedAt.HasValue).ToList();
            int sum = own.Sum(item => item.DeltaExp);
            double share = total == 0 ? 0 : 100.0 * sum / total;
            int recentDays = dated.Where(item => item.LoggedAt >= DateTime.UtcNow.AddDays(-30))
                .Select(item => item.LoggedAt.ToLocalTime().Date).Distinct().Count();
            string firstDate = own.Count == 0 ? "none" : dated.Count == 0
                ? "unknown date" : dated[0].LoggedAt.ToLocalTime().ToString("d");
            string lastDate = own.Count == 0 ? "none" : dated.Count == 0
                ? "unknown date" : dated[^1].LoggedAt.ToLocalTime().ToString("d");
            sb.AppendLine($"- ID {activity.Id} | {ActivityDisplayName(activity)} | {own.Count} recorded award rows | {activity.TimesCompleted} current completion counter | {sum} EXP | {firstDate} to {lastDate} | {own.Count - dated.Count} unknown date | {share:F1}% | active on {recentDays} of last 30 days");
        }
        sb.AppendLine("EXP totals per local month:");
        foreach (var group in logs.Where(item => item.KnownLoggedAt.HasValue)
            .GroupBy(item => item.LoggedAt.ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture)).OrderBy(item => item.Key))
            sb.AppendLine($"- {group.Key}: {group.Sum(item => item.DeltaExp)} EXP");
        sb.AppendLine($"- unknown date: {logs.Where(item => !item.KnownLoggedAt.HasValue).Sum(item => item.DeltaExp)} EXP");
        sb.AppendLine("Level caps and recorded blocking periods:");
        foreach (var activity in activityRows.Where(item => item.HasLevelCap))
            sb.AppendLine($"- Activity cap Lv {activity.LevelCapAt}: {ActivityDisplayName(activity)}, streak {activity.DisplayDayStreak}/{activity.LevelCapStreakRequired}");
        foreach (var cap in capProgress)
            sb.AppendLine($"- Escalation Lv {cap.Cap.Level}: {cap.RequirementText}; {cap.ProgressText}; {cap.Evaluation.State}");
        foreach (var period in periods.OrderBy(item => item.CappedSinceUtc))
            sb.AppendLine($"- {(period.IsEscalation ? "Escalation" : "Activity")} cap #{period.CapId} Lv {period.Level}: {period.CappedSinceUtc:u} to {(period.EndedAtUtc?.ToString("u") ?? "now")}{(period.IsEstimated ? " (estimated start)" : "")}");
        sb.AppendLine("Judge which ladder tier my behaviour matches, whether my current level is too high, too low or accurate, and why. Identify activities that give too much or too little EXP. Recommend new settings per activity with a reason and a target level. Use only the IDs listed above. Negative activities may keep negative flat EXP. The proposed settings apply to future awards; historical rows without enough inputs are kept unchanged during recalibration.");
        sb.AppendLine("EXP setting limits: " + ExpAwarder.RecommendationLimitsText);
        sb.AppendLine($"First line: GAME|{game.GameId}|{game.DisplayName.Replace('|', ' ')}");
        sb.AppendLine("Second line: ASSESS|matching tier start level|Too high or Too low or Accurate|one-line why");
        sb.AppendLine("For Fixed rewards, recommend the level up to which the activity meaningfully moves me forward. The app stores MeaningfulUntilLevel and derives flat EXP as level × 2. This level is a sizing input, not a zero-EXP cutoff. Use CUSTOM:<meaningful level>:<flat EXP> only when the formula does not fit, and explain why. PercentOfLevel awards rounded(level EXP span × percent / 100), scaling only up to the percent cutoff; put NONE in the fixed reward field. Multiplier repeats the award. Stop level is the separate first level at which completions still count but give zero EXP. Streak milestone bonuses require a positive computed base award; their fixed bonus amount comes from the streak milestone, not from the base award.");
        sb.AppendLine("Then exactly: EXP|activity ID from the list|reward type Fixed or PercentOfLevel|fixed reward: meaningful level 1-100, CUSTOM:<level 1-100>:<whole-number EXP>, or NONE for PercentOfLevel|percent decimal (use 0 for Fixed; 200 means 200% of a level span)|percent scaling cutoff level 1-100 (100 for Fixed)|multiplier integer 1-999|assessment target level 1-100 (advisory only)|stop level 1-100, NONE to clear, or KEEP to retain|one-line reason. A CUSTOM reason must explain why level × 2 does not fit.");
        sb.AppendLine("No Markdown, no embedded pipes or line breaks inside fields.");
        return sb.ToString();
    }

    public async Task<ExpCalibrationPreview> PreviewAsync(Game game,
        IReadOnlyList<ExpCalibrationChange> changes, string assessment)
    {
        var tiers = await meanings.GetTiersAsync(game.Username, game.GameId);
        var tierTitles = tiers.ToDictionary(item => item.StartLevel, item => item.Title);
        var preview = await awarder.PreviewCalibrationAsync(
            game.Username, game.GameId, changes, assessment, tierTitles);
        var capLoss = await exp.GetCapLossTotalsAsync(game.Username, game.GameId);
        preview.RecordedBlockedAwardsExp = capLoss.BlockedAwards;
        var conn = await db.GetConnectionAsync();
        var sqlite = conn.GetConnection();
        using (sqlite.Lock())
        {
            int beforeEffective = ExpService.EffectiveTotalExp(sqlite, game.Username, game.GameId, preview.BeforeTotalExp);
            int afterEffective = ExpService.EffectiveTotalExp(sqlite, game.Username, game.GameId, preview.AfterTotalExp);
            preview.BeforeHeldExp = Math.Max(0, preview.BeforeTotalExp - beforeEffective);
            preview.AfterHeldExp = Math.Max(0, preview.AfterTotalExp - afterEffective);
            preview.BeforeEffectiveLevel = ExpEngine.GetProgress(beforeEffective).level;
            preview.AfterEffectiveLevel = ExpEngine.GetProgress(afterEffective).level;
        }
        var allActivities = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(item => item.Game == game.GameId).ToList();
        if (allActivities.Any(item => item.HasLevelCap) ||
            (await escalationCaps.GetCapsAsync(game.Username, game.GameId)).Count > 0)
            preview.Warnings.Add("Historical cap configurations were not logged. Recorded blocking periods constrain recalculated awards; capped rows stay unchanged. Earlier cap rules cannot be reconstructed.");
        if (changes.Any(change => allActivities.Any(item => item.Id == change.ActivityId &&
            item.Multiplier != change.Multiplier)))
            preview.Warnings.Add("Past multiplier groupings were not logged. The new multiplier applies to future awards only.");
        foreach (var activity in allActivities.Where(item => item.HasLevelCap && item.IsActive &&
            item.DisplayDayStreak < item.LevelCapStreakRequired))
        {
            int ceiling = ExpService.CapCeilingExp(activity.LevelCapAt);
            if (preview.AfterTotalExp > Math.Max(preview.BeforeTotalExp, ceiling))
            {
                preview.CanApply = false;
                preview.Warnings.Add($"Replay would pass the active Lv {activity.LevelCapAt} cap on {ActivityDisplayName(activity)}. Adjust the changes first.");
            }
        }
        if (game.UseEscalationCaps)
        {
            var progress = await escalationCaps.GetProgressAsync(game.Username, game.GameId,
                preview.AfterLevel, enabled: true);
            // The cap blocks entry into its level, as it does for live awards.
            foreach (var cap in progress.Where(item => preview.AfterLevel >= item.Cap.Level &&
                item.Evaluation.State is LevelCapState.Blocking or LevelCapState.WillBlock))
            {
                int ceiling = ExpService.CapCeilingExp(cap.Cap.Level);
                if (preview.AfterTotalExp > Math.Max(preview.BeforeTotalExp, ceiling))
                {
                    preview.CanApply = false;
                    preview.Warnings.Add($"Replay would pass the active Lv {cap.Cap.Level} escalation cap. Adjust the changes first.");
                }
            }
        }
        return preview;
    }

    private static async Task<List<LevelCapPeriod>> ReadCapPeriodsAsync(
        ISQLiteAsyncConnection connection, string username, string gameId, bool readOnly)
    {
        try
        {
            return await connection.Table<LevelCapPeriod>()
                .Where(item => item.Username == username && item.GameId == gameId).ToListAsync();
        }
        catch (SQLiteException ex) when (readOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("This secondary device needs a fresh sync before cap periods can be exported.", ex);
        }
    }
}
