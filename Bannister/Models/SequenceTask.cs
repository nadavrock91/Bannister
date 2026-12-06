using SQLite;

namespace Bannister.Models;

[Table("sequence_task_groups")]
public class SequenceTaskGroup
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public string Name { get; set; } = "";
    public string ExportPromptTemplate { get; set; } = "{tasks}";
    public DateTime CreatedDate { get; set; } = DateTime.Now;
    public bool IsArchived { get; set; }
    /// <summary>Maximum number of incomplete tasks allowed in this group. 0 = no cap.</summary>
    public int TaskCap { get; set; } = 0;
}

[Table("sequence_task_items")]
public class SequenceTaskItem
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public int GroupId { get; set; }

    public int TaskItemId { get; set; }
    public int SortOrder { get; set; }
    public bool IsPendingTest { get; set; }
    public bool IsPendingTemplate { get; set; }
    public DateTime? PendingTemplateAt { get; set; }
    public string PendingTemplatePrompt { get; set; } = "";
}

[Table("sequence_task_exceptions")]
public class SequenceTaskException
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public int GroupId { get; set; }
    public string Label { get; set; } = "";
}

[Table("sequence_task_candidates")]
public class SequenceTaskCandidate
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public int GroupId { get; set; }
    public int TaskItemId { get; set; }
}

[Table("sequence_data_points")]
public class SequenceDataPoint
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public int GroupId { get; set; }
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsArchived { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = "Manual";
}
