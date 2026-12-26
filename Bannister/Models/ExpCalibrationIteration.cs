using SQLite;

namespace Bannister.Models;

[Table("exp_calibration_iterations")]
public sealed class ExpCalibrationIteration
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string GameId { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = "Apply";
    public string Assessment { get; set; } = "";
    public string Summary { get; set; } = "";
    public string AppliedChangesJson { get; set; } = "[]";
    public string BeforeSnapshotJson { get; set; } = "";
    public string DetailsJson { get; set; } = "";
    public string AuditSummaryJson { get; set; } = "";
    public int BeforeTotalExp { get; set; }
    public int AfterTotalExp { get; set; }
    public int BeforeLevel { get; set; }
    public int AfterLevel { get; set; }
    public int? RestoredIterationId { get; set; }
}
