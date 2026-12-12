using SQLite;

namespace Bannister.Models;

[Table("level_meanings")]
public sealed class LevelMeaning
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed("ix_level_meaning_game_tier", 1, Unique = true)] public string Username { get; set; } = "";
    [Indexed("ix_level_meaning_game_tier", 2, Unique = true)] public string GameId { get; set; } = "";
    [Indexed("ix_level_meaning_game_tier", 3, Unique = true)] public int StartLevel { get; set; }
    public string Title { get; set; } = "";
    public string InRealLife { get; set; } = "";
    public string HowItFeels { get; set; } = "";
    public string Example { get; set; } = "";
    public string NextDifference { get; set; } = "";
    public string Source { get; set; } = "LLM";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[Table("level_meaning_reflections")]
public sealed class LevelMeaningReflection
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string GameId { get; set; } = "";
    public int StartLevel { get; set; }
    public string Text { get; set; } = "";
    public bool DoesNotFeelTrue { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
