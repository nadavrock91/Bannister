using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed class ExpAuditRow
{
    public required Activity Activity { get; init; }
    public int AwardRows { get; set; }
    public int CompletionCounter => Activity.TimesCompleted;
    public long CurrentExp { get; set; }
    public long ProposedExp { get; set; }
    public double CurrentShare { get; set; }
    public double ProposedShare { get; set; }
    public long NormalExp { get; set; }
    public long AutoExp { get; set; }
    public long BonusExp { get; set; }
    public long MultiplierCandidateExp { get; set; }
    public long PenaltyExp { get; set; }
    public long BlockedExp { get; set; }
    public long ProjectedBlockedExp { get; set; }
    public long RetainedExp { get; set; }
    public int RetainedRows { get; set; }
    public long UnselectedExp { get; set; }
    public int UnselectedRows { get; set; }
    public long Change => ProposedExp - CurrentExp;
}
public sealed record ExpAuditOverlap(IReadOnlyList<int> ActivityIds, long CombinedExp,
    double Share, string Evidence);
public sealed record ExpAuditDriver(int ActivityId, long CurrentExp, long Change);
public sealed class ExpAuditSummary
{
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public int CurrentStoredLevel { get; set; }
    public int CurrentEffectiveLevel { get; set; }
    public int ProjectedStoredLevel { get; set; }
    public int ProjectedEffectiveLevel { get; set; }
    public string Gap { get; set; } = "No blind assessment yet.";
    public List<ExpAuditDriver> TopDrivers { get; set; } = [];
    public List<ExpAuditDriver> NegativeDrivers { get; set; } = [];
    public int RecalculatedRows { get; set; }
    public int RetainedRows { get; set; }
}
public sealed class ExpAuditSnapshot
{
    public List<ExpAuditRow> Rows { get; init; } = [];
    public List<ExpAuditOverlap> Overlaps { get; init; } = [];
    public ExpAuditSummary Summary { get; init; } = new();
    public BlindLevelAssessment? BlindAssessment { get; init; }
    public int CurrentStoredExp { get; init; }
    public int CurrentEffectiveExp { get; init; }
    public int ProjectedStoredExp { get; init; }
    public int ProjectedEffectiveExp { get; init; }
    public long UnattributedExp { get; init; }
    public long RecordedBlockedAwardsExp { get; init; }
    public long ProjectedReplayBlockedExp { get; init; }
    public ExpCalibrationReplayCoverage? Coverage { get; init; }
    public bool HasProposal { get; init; }
    public bool CapTotalsEstimated { get; init; }
}

public sealed class ExpAuditService(DatabaseService db, ActivityService activities,
    ExpService exp, BlindLevelAssessmentService blind, LevelMeaningService meanings)
{
    public async Task<ExpAuditSnapshot> BuildAsync(Game game, ExpCalibrationPreview? preview = null)
    {
        var rows = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(item => item.Game == game.GameId).OrderBy(item => item.Id)
            .Select(item => new ExpAuditRow { Activity = item }).ToList();
        var byId = rows.ToDictionary(item => item.Activity.Id);
        var connection = await db.GetConnectionAsync();
        var logs = await connection.Table<ExpLog>().Where(item =>
            item.Username == game.Username && item.Game == game.GameId).ToListAsync();
        var logById = logs.ToDictionary(item => item.Id);
        var retainedIds = preview?.UnchangedLogs.Select(item => item.LogId).ToHashSet();
        var selectedIds = preview?.Changes.Select(item => item.ActivityId).ToHashSet();
        var sameTimestampCounts = logs.Where(item => item.KnownLoggedAt.HasValue &&
                item.ActivityName?.Contains("Bonus", StringComparison.OrdinalIgnoreCase) != true &&
                item.ActivityName?.Contains("Auto Award", StringComparison.OrdinalIgnoreCase) != true)
            .GroupBy(item => (item.ActivityId, item.LoggedAtRaw))
            .ToDictionary(group => group.Key, group => group.Count());
        foreach (var log in logs)
        {
            if (!byId.TryGetValue(log.ActivityId, out var row)) continue;
            row.AwardRows++;
            row.CurrentExp += log.DeltaExp;
            string name = log.ActivityName ?? "";
            bool bonus = name.Contains("Bonus", StringComparison.OrdinalIgnoreCase);
            bool auto = name.Contains("Auto Award", StringComparison.OrdinalIgnoreCase);
            bool multiplier = !bonus && !auto && log.KnownLoggedAt.HasValue &&
                sameTimestampCounts.GetValueOrDefault((log.ActivityId, log.LoggedAtRaw)) > 1;
            if (log.DeltaExp < 0) row.PenaltyExp += log.DeltaExp;
            else if (bonus) row.BonusExp += log.DeltaExp;
            else if (auto) row.AutoExp += log.DeltaExp;
            else if (multiplier) row.MultiplierCandidateExp += log.DeltaExp;
            else row.NormalExp += log.DeltaExp;
            bool retained = preview == null
                ? !LooksExactlyReplayable(log, row.Activity, bonus)
                : retainedIds!.Contains(log.Id);
            if (preview != null && !selectedIds!.Contains(log.ActivityId))
            {
                row.UnselectedRows++;
                row.UnselectedExp += log.DeltaExp;
            }
            if (retained)
            {
                row.RetainedRows++;
                row.RetainedExp += log.DeltaExp;
            }
        }

        var blockedIds = new HashSet<int>();
        try
        {
            var blocked = await connection.QueryAsync<CapBlockedAward>(
                "SELECT ExpLogId, BlockedExp FROM cap_blocked_awards WHERE Username = ? AND Game = ?",
                game.Username, game.GameId);
            foreach (var item in blocked)
            {
                blockedIds.Add(item.ExpLogId);
                if (logById.TryGetValue(item.ExpLogId, out var log) &&
                    byId.TryGetValue(log.ActivityId, out var row))
                    row.BlockedExp += Math.Max(0, item.BlockedExp);
            }
        }
        catch (SQLiteException ex) when (db.IsReadOnly && MissingSchema(ex)) { }
        foreach (var log in logs.Where(item => !blockedIds.Contains(item.Id) &&
            item.ActivityName?.Contains("[CAPPED:", StringComparison.OrdinalIgnoreCase) == true))
        {
            var match = Regex.Match(log.ActivityName, @"\[CAPPED:\s*(\d+)\s*/\s*(\d+)\]\s*$",
                RegexOptions.IgnoreCase);
            if (match.Success && long.TryParse(match.Groups[1].Value, out long awarded) &&
                long.TryParse(match.Groups[2].Value, out long requested) &&
                byId.TryGetValue(log.ActivityId, out var row))
                row.BlockedExp += Math.Max(0, requested - awarded);
        }

        bool capTotalsEstimated = false;
        ExpTotals totals;
        try { totals = await exp.GetExpTotalsAsync(game.Username, game.GameId); }
        catch (Exception ex) when (db.IsReadOnly && DatabaseService.IsMissingSnapshotSchema(ex))
        {
            int stored = await exp.GetStoredTotalExpAsync(game.Username, game.GameId);
            totals = new ExpTotals(stored, stored);
            capTotalsEstimated = true;
        }
        CapLossTotals capLoss;
        try { capLoss = await exp.GetCapLossTotalsAsync(game.Username, game.GameId); }
        catch (Exception ex) when (db.IsReadOnly && DatabaseService.IsMissingSnapshotSchema(ex))
        {
            capLoss = new CapLossTotals(totals.HeldExp,
                rows.Sum(item => item.BlockedExp), totals.EffectiveExp);
            capTotalsEstimated = true;
        }
        int currentStored = preview?.BeforeTotalExp ?? totals.StoredExp;
        int currentEffective = preview == null ? totals.EffectiveExp :
            preview.BeforeTotalExp - preview.BeforeHeldExp;
        int proposedStored = preview?.AfterTotalExp ?? currentStored;
        int proposedEffective = preview == null ? currentEffective :
            preview.AfterTotalExp - preview.AfterHeldExp;
        var projectedTotals = preview?.ReplayedLogs.GroupBy(item => item.ActivityId)
            .ToDictionary(group => group.Key, group => group.Sum(item => (long)item.DeltaExp));
        foreach (var row in rows)
        {
            row.ProposedExp = preview == null ? row.CurrentExp :
                projectedTotals!.GetValueOrDefault(row.Activity.Id);
            row.CurrentShare = currentStored == 0 ? 0 : 100.0 * row.CurrentExp / currentStored;
            row.ProposedShare = proposedStored == 0 ? 0 : 100.0 * row.ProposedExp / proposedStored;
            row.ProjectedBlockedExp = preview?.ProjectedBlockedByActivity.GetValueOrDefault(row.Activity.Id) ?? 0;
        }
        var assessment = (await blind.GetHistoryAsync(game.Username, game.GameId)).FirstOrDefault();
        int currentStoredLevel = ExpEngine.GetProgress(currentStored).level;
        int currentEffectiveLevel = ExpEngine.GetProgress(currentEffective).level;
        int proposedStoredLevel = ExpEngine.GetProgress(proposedStored).level;
        int proposedEffectiveLevel = ExpEngine.GetProgress(proposedEffective).level;
        var topCurrent = rows.Where(item => item.CurrentExp > 0)
            .OrderByDescending(item => item.CurrentExp).Take(preview == null ? 10 : 5);
        List<ExpAuditRow> topIncrease = preview == null ? [] : rows.Where(item => item.Change > 0)
            .OrderByDescending(item => item.Change).Take(5).ToList();
        var topDrivers = topCurrent.Concat(topIncrease).DistinctBy(item => item.Activity.Id)
            .Concat(rows.Where(item => item.CurrentExp > 0).OrderByDescending(item => item.CurrentExp))
            .DistinctBy(item => item.Activity.Id).Take(10).ToList();
        var summary = new ExpAuditSummary
        {
            CurrentStoredLevel = currentStoredLevel, CurrentEffectiveLevel = currentEffectiveLevel,
            ProjectedStoredLevel = proposedStoredLevel, ProjectedEffectiveLevel = proposedEffectiveLevel,
            Gap = GapText(assessment, proposedEffectiveLevel, proposedEffective),
            TopDrivers = topDrivers
                .Select(item => new ExpAuditDriver(item.Activity.Id, item.CurrentExp, item.Change)).ToList(),
            NegativeDrivers = rows.Where(item => item.CurrentExp < 0 || item.Change < 0)
                .OrderBy(item => preview == null ? item.CurrentExp : item.Change).Take(10)
                .Select(item => new ExpAuditDriver(item.Activity.Id, item.CurrentExp, item.Change)).ToList(),
            RecalculatedRows = preview?.ReplayCoverage.RecalculatedRows ?? 0,
            RetainedRows = preview?.ReplayCoverage.RetainedRows ?? rows.Sum(item => item.RetainedRows)
        };
        return new ExpAuditSnapshot
        {
            Rows = rows, Overlaps = FindOverlaps(rows, logs, proposedStored), Summary = summary,
            BlindAssessment = assessment, CurrentStoredExp = currentStored,
            CurrentEffectiveExp = currentEffective, ProjectedStoredExp = proposedStored,
            ProjectedEffectiveExp = proposedEffective,
            UnattributedExp = currentStored - logs.Sum(item => (long)item.DeltaExp),
            RecordedBlockedAwardsExp = capLoss.BlockedAwards,
            ProjectedReplayBlockedExp = preview?.ProjectedReplayBlockedExp ?? 0,
            Coverage = preview?.ReplayCoverage, HasProposal = preview != null,
            CapTotalsEstimated = capTotalsEstimated
        };
    }

    public async Task<string> BuildExplanationPromptAsync(Game game, ExpAuditSnapshot audit)
    {
        var ladder = await meanings.GetTiersAsync(game.Username, game.GameId);
        var hiddenNames = audit.Rows.Where(item => item.Activity.IsImageOnly)
            .Select(item => item.Activity.Name).Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(item => item.Length).ToList();
        if (audit.BlindAssessment is { } savedAssessment)
        {
            try
            {
                var evidence = JsonSerializer.Deserialize<BlindEvidenceSnapshot>(savedAssessment.EvidenceSnapshotJson);
                if (evidence != null)
                    hiddenNames = hiddenNames.Concat(evidence.PrivateActivityNames)
                        .Where(item => !string.IsNullOrWhiteSpace(item))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderByDescending(item => item.Length).ToList();
            }
            catch (JsonException) { }
        }
        string Safe(string value)
        {
            foreach (string name in hiddenNames)
                value = value.Replace(name, "🔒 Private activity", StringComparison.OrdinalIgnoreCase);
            return value;
        }
        var text = new StringBuilder();
        text.AppendLine("Explain the discrepancy between the independent blind assessment and Bannister's EXP projection. Bannister computed all numbers below; do not recalculate them or force a predetermined level. Identify overlapping rewards, repetition, auto awards, penalties, and uncertain historical rows. Propose only specific, defensible activity setting changes. Never infer ability from EXP alone.");
        text.AppendLine($"Game: {Safe(game.DisplayName)} (key {game.GameId}). {audit.Summary.Gap}");
        text.AppendLine($"Current stored/effective Lv {audit.Summary.CurrentStoredLevel}/{audit.Summary.CurrentEffectiveLevel}; projected stored/effective Lv {audit.Summary.ProjectedStoredLevel}/{audit.Summary.ProjectedEffectiveLevel}.");
        text.AppendLine($"Held EXP current/projected: {Math.Max(0, audit.CurrentStoredExp - audit.CurrentEffectiveExp)} / {Math.Max(0, audit.ProjectedStoredExp - audit.ProjectedEffectiveExp)}. Recorded cap-blocked awards: {audit.RecordedBlockedAwardsExp}; projected replay cap clamp: {audit.ProjectedReplayBlockedExp} estimated and not additive.");
        if (audit.CapTotalsEstimated) text.AppendLine("Cap totals are estimated because this secondary snapshot lacks newer cap fields.");
        text.AppendLine("Level meaning ladder:");
        foreach (var tier in ladder)
            text.AppendLine($"LV{tier.StartLevel}: {Safe(tier.Title)} | {Safe(tier.InRealLife)} | {Safe(tier.HowItFeels)} | {Safe(tier.Example)} | {Safe(tier.NextDifference)}");
        if (audit.BlindAssessment is { } assessed)
        {
            text.AppendLine($"Blind assessment: Lv {assessed.MinLevel}-{assessed.MaxLevel}, likely {assessed.LikelyLevel}, {assessed.Confidence} confidence. This is advisory, not a target to force.");
            try
            {
                var reasons = JsonSerializer.Deserialize<List<BlindAssessmentReason>>(assessed.ReasonsJson) ?? [];
                foreach (var reason in reasons)
                    text.AppendLine($"Blind reason {reason.Number} ({reason.Citations}): {Safe(reason.Text)}");
            }
            catch (JsonException) { }
        }
        text.AppendLine("Per-activity computed audit (ID | name | reward type / meaningful level / flat EXP / percent / multiplier / stop level | recorded rows | current completion counter | current EXP/share | proposed EXP/share | change | auto | bonus | multiplier candidates estimated | penalties | recorded cap blocked | replay cap clamp estimated | retained not exactly replayable | unselected rows):");
        foreach (var row in audit.Rows.OrderByDescending(item => Math.Abs(item.Change)).ThenByDescending(item => item.CurrentExp))
            text.AppendLine($"{row.Activity.Id} | {ExpCalibrationService.ActivityDisplayName(row.Activity)} | {row.Activity.RewardType} / Lv {row.Activity.MeaningfulUntilLevel} / {row.Activity.ExpGain}{(row.Activity.IsCustomExpOverride ? " Custom" : "")} / {row.Activity.PercentOfLevel.ToString(CultureInfo.InvariantCulture)} / x{row.Activity.Multiplier} / {row.Activity.StopsContributingAtLevel?.ToString() ?? "none"} | {row.AwardRows} | {row.CompletionCounter} | {row.CurrentExp} / {row.CurrentShare:F1}% | {row.ProposedExp} / {row.ProposedShare:F1}% | {row.Change:+#;-#;0} | {row.AutoExp} | {row.BonusExp} | {row.MultiplierCandidateExp} estimated | {row.PenaltyExp} | {row.BlockedExp} | {row.ProjectedBlockedExp} estimated | {row.RetainedRows} rows / {row.RetainedExp} EXP estimated | {row.UnselectedRows} rows / {row.UnselectedExp} EXP");
        text.AppendLine("Top drivers: " + string.Join(", ", audit.Summary.TopDrivers.Select(item => $"ID {item.ActivityId} {item.CurrentExp} EXP, change {item.Change:+#;-#;0}")));
        text.AppendLine("Possible overlap groups (candidates only, not proven duplicates):");
        foreach (var group in audit.Overlaps)
            text.AppendLine($"IDs {string.Join(",", group.ActivityIds)}: {group.CombinedExp} EXP, {group.Share:F1}% share; {group.Evidence}");
        text.AppendLine($"Replay coverage: {audit.Coverage?.RecalculatedRows ?? 0} recalculated rows; {audit.Coverage?.RetainedRows ?? audit.Summary.RetainedRows} retained/estimated rows. Historical cap settings and some multiplier/bonus details cannot be reconstructed. Unattributed baseline EXP: {audit.UnattributedExp}.");
        text.AppendLine("Return only rows in the existing Full calibration reply format. Use a valid tier start (10,20,...,90) for ASSESS. Include EXP rows only for activities you recommend changing. Fixed rewards use 0 percent; use CUSTOM:<meaningful level>:<flat EXP> when the amount should differ from level × 2. Stop level is the first level with zero EXP, or KEEP. Explain each recommendation; don't change penalties to positive rewards.");
        text.AppendLine($"GAME|{game.GameId}|{Safe(game.DisplayName).Replace('|', ' ')}");
        text.AppendLine("ASSESS|matching tier start level|Too high or Too low or Accurate|one-line why");
        text.AppendLine("EXP|activity ID|Fixed or PercentOfLevel|meaningful level 1-100 or CUSTOM:<level>:<EXP> or NONE|percent decimal|percent cutoff level|multiplier|advisory target level|stop level or KEEP|one-line reason");
        return text.ToString();
    }

    private static bool LooksExactlyReplayable(ExpLog log, Activity activity, bool bonus)
    {
        if (bonus || !log.KnownLoggedAt.HasValue || log.DeltaExp < 0 || log.LevelBefore <= 0 ||
            !string.Equals(log.ActivityName, activity.Name, StringComparison.Ordinal)) return false;
        if (log.DeltaExp == 0 && !(activity.StopsContributingAtLevel is int stop && log.LevelBefore >= stop))
            return false;
        return ExpAwarder.GetBaseExp(activity, log.LevelBefore) == log.DeltaExp;
    }

    private static string GapText(BlindLevelAssessment? assessed, int projectedLevel, int projectedExp)
    {
        if (assessed == null) return "No blind assessment yet.";
        if (projectedLevel > assessed.MaxLevel)
        {
            long top = assessed.MaxLevel >= ExpEngine.MaxLevel ? int.MaxValue :
                ExpEngine.CumulativeExpForLevel(assessed.MaxLevel + 1) - 1L;
            return $"Projected Lv {projectedLevel} vs assessed Lv {assessed.MinLevel}–{assessed.MaxLevel}: about {Math.Max(0, projectedExp - top):N0} EXP above the range's top ({projectedLevel - assessed.MaxLevel} levels).";
        }
        if (projectedLevel < assessed.MinLevel)
            return $"Projected Lv {projectedLevel} vs assessed Lv {assessed.MinLevel}–{assessed.MaxLevel}: about {Math.Max(0, ExpEngine.CumulativeExpForLevel(assessed.MinLevel) - (long)projectedExp):N0} EXP below the range's start ({assessed.MinLevel - projectedLevel} levels).";
        return $"Projected Lv {projectedLevel} is within the blind assessment range Lv {assessed.MinLevel}–{assessed.MaxLevel}.";
    }

    private static List<ExpAuditOverlap> FindOverlaps(List<ExpAuditRow> rows, List<ExpLog> logs, int total)
    {
        var days = logs.Where(item => item.KnownLoggedAt.HasValue)
            .GroupBy(item => item.ActivityId).ToDictionary(group => group.Key,
                group => group.Select(item => item.KnownLoggedAt!.Value.ToLocalTime().Date).ToHashSet());
        var parent = rows.ToDictionary(item => item.Activity.Id, item => item.Activity.Id);
        int Root(int id) { while (parent[id] != id) id = parent[id]; return id; }
        for (int i = 0; i < rows.Count; i++)
        for (int j = i + 1; j < rows.Count; j++)
        {
            var a = rows[i].Activity; var b = rows[j].Activity;
            bool category = !string.IsNullOrWhiteSpace(a.Category) &&
                !string.Equals(a.Category, "Misc", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.Category, b.Category, StringComparison.OrdinalIgnoreCase);
            double name = Similarity(a.Name, b.Name);
            double notes = Similarity(a.Notes ?? "", b.Notes ?? "");
            days.TryGetValue(a.Id, out var ad); days.TryGetValue(b.Id, out var bd);
            int shared = ad == null || bd == null ? 0 : ad.Count(day => bd.Contains(day));
            double coDay = ad == null || bd == null || Math.Min(ad.Count, bd.Count) == 0 ? 0 :
                (double)shared / Math.Min(ad.Count, bd.Count);
            if (name >= 0.6 || notes >= 0.65 ||
                (category && (name >= 0.35 || notes >= 0.35 || shared >= 3 && coDay >= 0.6)))
                parent[Root(b.Id)] = Root(a.Id);
        }
        return rows.GroupBy(item => Root(item.Activity.Id)).Where(group => group.Count() > 1)
            .Select(group => new ExpAuditOverlap(group.Select(item => item.Activity.Id).Order().ToList(),
                group.Sum(item => item.ProposedExp), total == 0 ? 0 :
                    100.0 * group.Sum(item => item.ProposedExp) / total,
                "possible overlap: shared category, similar wording, or repeated same-day awards; review manually"))
            .OrderByDescending(item => item.CombinedExp).ToList();
    }

    private static double Similarity(string a, string b)
    {
        static HashSet<string> Tokens(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}")
            .Select(item => item.Value).Where(item => item is not ("the" or "and" or "for" or "with"))
            .ToHashSet();
        var left = Tokens(a); var right = Tokens(b);
        if (left.Count == 0 || right.Count == 0) return 0;
        return (double)left.Intersect(right).Count() / left.Union(right).Count();
    }

    private static bool MissingSchema(SQLiteException ex) =>
        ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase);
}
