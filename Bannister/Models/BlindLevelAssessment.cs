using SQLite;

namespace Bannister.Models;

[Table("blind_level_assessments")]
public sealed class BlindLevelAssessment
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string GameId { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int MinLevel { get; set; }
    public int MaxLevel { get; set; }
    public int LikelyLevel { get; set; }
    public string Confidence { get; set; } = "medium";
    public string ReasonsJson { get; set; } = "[]";
    public string EvidenceSnapshotJson { get; set; } = "";
    public string LadderVersion { get; set; } = "";
    public string RawReply { get; set; } = "";
}
