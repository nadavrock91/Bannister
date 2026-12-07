using SQLite;

namespace Bannister.Models;

[Table("opening_clip_prompt_generations")]
public class OpeningClipPromptGeneration
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public int? ImageSessionItemId { get; set; }
    public string Name { get; set; } = "";
    public string TitlesJson { get; set; } = "[]";
    public string HooksJson { get; set; } = "[]";
    public string PromptsJson { get; set; } = "[]";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
