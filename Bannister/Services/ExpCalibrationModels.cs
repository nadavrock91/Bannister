using Bannister.Models;

namespace Bannister.Services;

public sealed class ExpCalibrationChange
{
    public int ActivityId { get; set; }
    public string ActivityName { get; set; } = "";
    public string RewardType { get; set; } = "Fixed";
    public string FixedRewardDirective { get; set; } = "20";
    public double PercentOfLevel { get; set; }
    public int PercentCutoffLevel { get; set; } = 100;
    public int Multiplier { get; set; } = 1;
    public string StopLevelDirective { get; set; } = "KEEP";
    public int TargetLevel { get; set; }
    public string Reason { get; set; } = "";
    public bool MeaningfulLevelOnly { get; set; }
    public bool RelevanceAndRewardOnly { get; set; }
    public bool SwitchCustomToLevelFirst { get; set; }
    public bool ClearStalePercent { get; set; }
    public bool ExcludeFromHistory { get; set; }
    public bool PreserveRewardFields { get; set; }

    public string? ResolveStopLevel(int? existing, out int? stop)
    {
        var directive = StopLevelDirective.Trim();
        if (directive.Equals("KEEP", StringComparison.OrdinalIgnoreCase))
        {
            stop = existing;
            return null;
        }
        if (directive.Equals("NONE", StringComparison.OrdinalIgnoreCase))
        {
            stop = null;
            return null;
        }
        if (int.TryParse(directive, out int level) && level is >= 1 and <= 100)
        {
            stop = level;
            return null;
        }
        stop = existing;
        return "Stop level must be 1–100, NONE, or KEEP.";
    }
}

public sealed record ExpCalibrationLogChange(int LogId, int ActivityId, string ActivityName,
    int BeforeExp, int AfterExp, DateTime LoggedAt);
public sealed record ExpCalibrationUnchanged(int LogId, string ActivityName, DateTime LoggedAt,
    string Reason);
public sealed record ExpCalibrationActivityTotal(string ActivityName, int BeforeExp, int AfterExp);
public sealed record ExpCalibrationReplayCoverage(int RecalculatedRows, long RecalculatedRecordedExp,
    int RetainedRows, long RetainedRecordedExp, IReadOnlyDictionary<string, int> RetainedReasons);

public sealed record ExpCalibrationFieldDetail(string Field, string Before, string After);
public sealed record ExpCalibrationActivityDetail(int ActivityId, string ActivityName,
    IReadOnlyList<ExpCalibrationFieldDetail> Fields, string Reason);
public sealed record ExpCalibrationHistoryLogDetail(int LogId, DateTime LoggedAt,
    string ActivityName, int? BeforeExp, int? AfterExp);
public sealed record ExpCalibrationLockedActivityDetail(int ActivityId, string ActivityName,
    bool IsImageOnly);

public sealed class ExpCalibrationHistoryDetails
{
    public string Scope { get; set; } = "Full calibration";
    public List<ExpCalibrationActivityDetail> Activities { get; set; } = [];
    public List<ExpCalibrationHistoryLogDetail> Logs { get; set; } = [];
    public bool LogDetailsRecorded { get; set; }
    public bool LockStateRecorded { get; set; }
    public List<ExpCalibrationLockedActivityDetail> LockedActivities { get; set; } = [];
    public int? BeforeHeldExp { get; set; }
    public int? AfterHeldExp { get; set; }
    public int? BeforeEffectiveLevel { get; set; }
    public int? AfterEffectiveLevel { get; set; }
    public long? RecordedBlockedAwardsExp { get; set; }
    public long? ProjectedReplayBlockedExp { get; set; }
    public ExpCalibrationReplayCoverage? ReplayCoverage { get; set; }
    public string AuditSummaryJson { get; set; } = "";
    public List<string> Limitations { get; set; } = [];
    public int LogExpDifference => Logs.Sum(log => (log.AfterExp ?? 0) - (log.BeforeExp ?? 0));
}

public sealed class ExpCalibrationPreview
{
    public required string Username { get; init; }
    public required string GameId { get; init; }
    public required IReadOnlyList<ExpCalibrationChange> Changes { get; init; }
    public required IReadOnlyList<ExpCalibrationLogChange> ChangedLogs { get; init; }
    public required IReadOnlyList<ExpCalibrationUnchanged> UnchangedLogs { get; init; }
    public required IReadOnlyList<ExpCalibrationActivityTotal> ActivityTotals { get; init; }
    public required IReadOnlyList<ExpLog> ReplayedLogs { get; init; }
    public int BeforeTotalExp { get; init; }
    public int AfterTotalExp { get; init; }
    public int BeforeLevel { get; init; }
    public int AfterLevel { get; init; }
    public int BeforeEffectiveLevel { get; set; }
    public int AfterEffectiveLevel { get; set; }
    public int BeforeHeldExp { get; set; }
    public int AfterHeldExp { get; set; }
    public long RecordedBlockedAwardsExp { get; set; }
    public long ProjectedReplayBlockedExp { get; init; }
    public IReadOnlyDictionary<int, long> ProjectedBlockedByActivity { get; init; } =
        new Dictionary<int, long>();
    public required ExpCalibrationReplayCoverage ReplayCoverage { get; init; }
    public string BeforeTier { get; init; } = "";
    public string AfterTier { get; init; } = "";
    public string Assessment { get; init; } = "";
    public string BaselineFingerprint { get; init; } = "";
    public bool CanApply { get; set; } = true;
    public List<string> Warnings { get; set; } = [];
    public string AuditSummaryJson { get; set; } = "";
}
