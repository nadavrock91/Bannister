using SQLite;

namespace Bannister.Models;

[Table("in_between_spots")]
public sealed class InBetweenSpot
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public string Icon { get; set; } = "";
    public int Days { get; set; } = 127;
    public int Times { get; set; } = 1;
    public int Minutes { get; set; } = 5;
    public int? MinuteOfDay { get; set; }
    public int Allows { get; set; }
    public string Notes { get; set; } = "";
    public int Visibility { get; set; }
}

[Table("in_between_assignments")]
public sealed class InBetweenAssignment
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int SpotId { get; set; }
    public string Kind { get; set; } = "Text";
    public int ReferenceId { get; set; }
    public string Text { get; set; } = "";
    public int Days { get; set; } = 127;
    public int Requires { get; set; }
    // Null retains the original behaviour: this assignment applies to every occurrence.
    public int? OccurrenceNumber { get; set; }
}

[Table("in_between_completions")]
public sealed class InBetweenCompletion
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public string Username { get; set; } = "";
    public int SpotId { get; set; }
    public int AssignmentId { get; set; }
    public int OccurrenceNumber { get; set; }
    public string Day { get; set; } = "";
}
