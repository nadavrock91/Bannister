using SQLite;

namespace Bannister.Models;

public readonly record struct LevelCapKey(bool IsEscalation, int CapId);

// The open period owns the start time. Whole-row activity saves after an award
// must never overwrite it with a stale value from the UI.
[Table("level_cap_periods")]
public sealed class LevelCapPeriod
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string GameId { get; set; } = "";
    public bool IsEscalation { get; set; }
    public int CapId { get; set; }
    public int Level { get; set; }
    public DateTime CappedSinceUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public bool IsEstimated { get; set; }
}

public enum LevelCapRequirementType
{
    NotSetUp = 0,
    UnlockOnce = 1,
    TotalAmount = 2,
    TotalDays = 3,
    Streak = 4
}

[Table("escalation_level_caps")]
public sealed class EscalationLevelCap
{
    [Ignore]
    public LevelCapKey CapKey => new(true, Id);

    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    [Indexed]
    public string Username { get; set; } = "";
    [Indexed]
    public string GameId { get; set; } = "";
    public int Level { get; set; }
    public LevelCapRequirementType RequirementType { get; set; }
    public string Condition { get; set; } = "";
    public int TargetActivityId { get; set; }
    public int RequiredAmount { get; set; } = 1;
    public int BaselineAmount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LiftedAt { get; set; }
    public int UnlockActivityId { get; set; }
    public DateTime? RenewalStartedAtUtc { get; set; }
    // Zero uses the current per-game or global setting.
    public int RenewalPeriodDays { get; set; }
    // A fulfilled requirement is no longer eligible for renewal, including streaks.
    public DateTime? RenewalStoppedAtUtc { get; set; }
}

[Table("escalation_cap_retirements")]
public sealed class EscalationCapRetirement
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string GameId { get; set; } = "";
    public int CapId { get; set; }
    public int Level { get; set; }
    public LevelCapRequirementType RequirementType { get; set; }
    public string Condition { get; set; } = "";
    public int TargetActivityId { get; set; }
    public int RequiredAmount { get; set; }
    public int BaselineAmount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime RenewalStartedAtUtc { get; set; }
    public DateTime ExpiredAtUtc { get; set; }
    public int ExpiredAfterDays { get; set; }
    public string RequirementText { get; set; } = "";
    public string ProgressText { get; set; } = "";
}
