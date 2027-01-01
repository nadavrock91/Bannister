using SQLite;

namespace Bannister.Models;

public static class VideoExperimentTracks
{
    public const string VisualStories = "visual-stories";
    public const string Vlogs = "vlogs";
    public static string Label(string track) => track == Vlogs ? "Vlogs" : "Visual stories";
    public static string Validate(string track) => track is VisualStories or Vlogs ? track :
        throw new ArgumentException("Unknown video experiment track.", nameof(track));
}

public class ClipsExperiment
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    [Indexed] public string Track { get; set; } = VideoExperimentTracks.VisualStories;
    public string Name { get; set; } = "";
    public int TotalPosts { get; set; }
    public bool IsArchived { get; set; }
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
}

public class ClipsPost
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public int ExperimentId { get; set; }
    public int? ExperimentItemId { get; set; }
    public string Title { get; set; } = "";
    public string Concept { get; set; } = "";
    public DateTime PostedDate { get; set; } = DateTime.Today;
}

public class ClipsDataPoint
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string Username { get; set; } = "";
    [Indexed]
    public int ExperimentId { get; set; }
    public string Text { get; set; } = "";
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
}

public class ClipsExperimentItem
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public int Number { get; set; }
    public string Username { get; set; } = "";
    [Indexed]
    public int ExperimentId { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Prompts { get; set; } = "";
    public string Mode { get; set; } = "";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string Status { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsRun { get; set; }
    public bool IsQueued { get; set; }
    public bool IsExplicitlyNotYetRun { get; set; }
    public string QueuePlacement { get; set; } = "";
    public bool IsQueueParked { get; set; }
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
}

[Table("clips_experiment_prompts")]
public class ClipsExperimentPrompt
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int ExperimentItemId { get; set; }
    public string Username { get; set; } = "";
    public string StepText { get; set; } = "";
    public string Title { get; set; } = "";
    public string PromptText { get; set; } = "";
    public int SortOrder { get; set; }
    public bool IsMigrationMarker { get; set; }
}

public static class ClipsExperimentItemStatus
{
    public const string NotYetRun = "NotYetRun";
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Completed = "Completed";
}

public static class ClipsExperimentQueuePlacement
{
    public const string UpNext = "UpNext";
    public const string Eventually = "Eventually";
}

public class ClipsExperimentQueueSettings
{
    [PrimaryKey]
    public string Username { get; set; } = "";
    public int Sunday { get; set; } = 3;
    public int Monday { get; set; } = 3;
    public int Tuesday { get; set; } = 3;
    public int Wednesday { get; set; } = 3;
    public int Thursday { get; set; } = 3;
    public int Friday { get; set; } = 3;
    public int Saturday { get; set; } = 3;
    public string LastExperimentMode { get; set; } = "";

    public int GetLimit(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => Sunday,
        DayOfWeek.Monday => Monday,
        DayOfWeek.Tuesday => Tuesday,
        DayOfWeek.Wednesday => Wednesday,
        DayOfWeek.Thursday => Thursday,
        DayOfWeek.Friday => Friday,
        _ => Saturday
    };
}

public class ClipsExperimentPlatform
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    [Indexed]
    public int ExperimentId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
}

public class ClipsPostPlatformData
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    [Indexed]
    public int PostId { get; set; }
    public int PlatformId { get; set; }
    public double? Retention10s { get; set; }
    public double? Retention20s { get; set; }
    public double? Retention30s { get; set; }
    public int? TotalViews { get; set; }
    public DateTime UpdatedDate { get; set; } = DateTime.UtcNow;
}

[Table("video_experiment_queue_settings")]
public class VideoExperimentQueueSettings
{
    [PrimaryKey] public string Key { get; set; } = "";
    public string Username { get; set; } = "";
    public string Track { get; set; } = VideoExperimentTracks.VisualStories;
    public string SettingsJson { get; set; } = "";
}
