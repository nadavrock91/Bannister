using SQLite;

namespace Bannister.Models;

[Table("agent_batches")]
public class AgentBatch
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string ContextKey { get; set; } = "";
    public string StorageKey { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int TargetPerImage { get; set; } = 10;
    public string Settings { get; set; } = "";
    public string InstructionTemplate { get; set; } = "";
    public bool IsArchived { get; set; }
}

[Table("agent_batch_images")]
public class AgentBatchImage
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int BatchId { get; set; }
    public string SafeName { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public int SortOrder { get; set; }
    public string PromptsText { get; set; } = "";
}

[Table("agent_batch_prompt_rows")]
public class AgentBatchPromptRow
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int BatchId { get; set; }
    [Indexed] public int BatchImageId { get; set; }
    public string FileName { get; set; } = "";
    public int RowNumber { get; set; }
    public string Title { get; set; } = "";
    public string Hook { get; set; } = "";
    public string Prompt { get; set; } = "";
    [Indexed] public string PromptHash { get; set; } = "";
    public string Status { get; set; } = "";
}

[Table("agent_prompt_profiles")]
public class AgentPromptProfile
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string ContextKey { get; set; } = "";
    [Indexed] public string PromptHash { get; set; } = "";
    public string Prompt { get; set; } = "";
    public bool IsModerationProne { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[Table("agent_batch_preferences")]
public class AgentBatchPreference
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string ContextKey { get; set; } = "";
    public string InstructionTemplate { get; set; } = "";
}

