using SQLite;

namespace Bannister.Models;

[Table("tasks")]
public class TaskItem
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    
    [Indexed]
    public string Username { get; set; } = "";
    
    public string Title { get; set; } = "";
    
    public string Category { get; set; } = "General";
    
    public string Notes { get; set; } = "";

    public string Impact { get; set; } = "";

    public string Brief { get; set; } = "";

    public DateTime? BriefUpdatedAt { get; set; }

    public bool IsPrivate { get; set; } = false;
    
    public bool IsCompleted { get; set; } = false;

    /// <summary>Whether this task is marked as urgent (shown at top of day view)</summary>
    public bool IsUrgent { get; set; } = false;
    
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    
    public DateTime? CompletedAt { get; set; }
    
    // Priority: higher number = higher priority, no upper limit
    public int Priority { get; set; } = 0;

    // Tracks the persisted priority scale so legacy values are inverted only once.
    public int PriorityScaleVersion { get; set; } = 1;

    // Whether this task is a top pending candidate for weekly focus commitment
    public bool IsTopCandidate { get; set; } = false;
    
    // Optional due date
    public DateTime? DueDate { get; set; }

    // Optional routine source; null means this is a manual task.
    [Indexed]
    public int? RoutineId { get; set; }
    
    [Ignore]
    public bool IsOverdue => DueDate.HasValue && !IsCompleted && DueDate.Value.Date < DateTime.Today;
    
    [Ignore]
    public bool IsDueToday => DueDate.HasValue && !IsCompleted && DueDate.Value.Date == DateTime.Today;
}
