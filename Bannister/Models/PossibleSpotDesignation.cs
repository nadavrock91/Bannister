using SQLite;

namespace Bannister.Models;

[Table("in_between_possible_designations")]
public sealed class PossibleSpotDesignation
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Scope { get; set; } = "In-between";
    public string Text { get; set; } = "";
    public int DurationDays { get; set; } = 365;
    public string LinkKind { get; set; } = "";
    public int LinkId { get; set; }
    public int? SourceDesignationId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("in_between_possible_designation_exceptions")]
public sealed class PossibleSpotDesignationException
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int PossibleDesignationId { get; set; }
    public int SpotId { get; set; }
}
