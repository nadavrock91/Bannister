using SQLite;

namespace Bannister.Models;

[Table("spot_activity_links")]
public sealed class SpotActivityLink
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public string Username { get; set; } = "";
    public int SpotId { get; set; }
    public int ActivityId { get; set; }
}

[Table("spot_activity_applications")]
public sealed class SpotActivityApplication
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public string Username { get; set; } = "";
    public int SpotId { get; set; }
    public int ActivityId { get; set; }
    public int ExpLogId { get; set; }
    public int OccurrenceNumber { get; set; }
    public string Day { get; set; } = "";
    // Only set when this award's explicit Spot Done callback created the row.
    public int? CompletionId { get; set; }
}
