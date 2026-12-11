using SQLite;

namespace Bannister.Models;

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
}
