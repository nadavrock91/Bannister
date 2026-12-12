using Bannister.Models;

namespace Bannister.Services;

public sealed class ExpCalibrationChange
{
    public int ActivityId { get; set; }
    public string ActivityName { get; set; } = "";
    public string RewardType { get; set; } = "Fixed";
    public int ExpGain { get; set; }
    public double PercentOfLevel { get; set; }
    public int PercentCutoffLevel { get; set; } = 100;
    public int Multiplier { get; set; } = 1;
    public int TargetLevel { get; set; }
    public string Reason { get; set; } = "";
}

public sealed record ExpCalibrationLogChange(int LogId, int ActivityId, string ActivityName,
    int BeforeExp, int AfterExp, DateTime LoggedAt);
public sealed record ExpCalibrationUnchanged(int LogId, string ActivityName, DateTime LoggedAt,
    string Reason);
public sealed record ExpCalibrationActivityTotal(string ActivityName, int BeforeExp, int AfterExp);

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
    public string BeforeTier { get; init; } = "";
    public string AfterTier { get; init; } = "";
    public string Assessment { get; init; } = "";
    public string BaselineFingerprint { get; init; } = "";
    public bool CanApply { get; set; } = true;
    public List<string> Warnings { get; set; } = [];
}
