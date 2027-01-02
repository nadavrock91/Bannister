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
    public long? VideoLengthSeconds { get; set; }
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
    public int? MigratedPointId { get; set; }
    public string? MigratedGameId { get; set; }
    public DateTime? MigratedAtUtc { get; set; }
}

public class ClipsExperimentItem
{
    public int? ParentExperimentItemId { get; set; }
    public int? RootExperimentItemId { get; set; }
    public int? IterationNumber { get; set; }
    public int? IdeaId { get; set; }
    public string JarvisReason { get; set; } = "";
    public DateTime? NotRelevantOn { get; set; }
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public bool IsDuplicate { get; set; }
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

// Applied batches are recorded atomically with their experiment Ideas for safe retries.
[Table("video_experiment_idea_sessions")]
public class VideoExperimentIdeaSession
{
    [PrimaryKey] public string Key { get; set; } = "";
    public int IdeaId { get; set; }
}

public static class ClipsExperimentItemStatus
{
    public const string NotYetRun = "NotYetRun";
    public const string NotRelevant = "NotRelevant";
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
    // Stored in the track settings JSON. Do not add a column to the legacy table.
    [Ignore] public bool UseDailyLimit { get; set; }
    public int? ActiveLimit(DayOfWeek day) => UseDailyLimit ? Math.Max(0, GetLimit(day)) : null;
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
    public double? Retention3s { get; set; }
    public double? Retention10s { get; set; }
    public double? Retention20s { get; set; }
    public double? Retention30s { get; set; }
    public double? Retention60s { get; set; }
    public long? AverageWatchSeconds { get; set; }
    public double? CompletionPercent { get; set; }
    public long? Shares { get; set; }
    public long? FollowersGained { get; set; }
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

[Table("video_experiment_correlations")]
public class ClipsSuspectedCorrelation
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int ExperimentId { get; set; }
    public string Username { get; set; } = "";
    public string Text { get; set; } = "";
    public int Happened { get; set; }
    public int DidNotHappen { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastCounterUpdateUtc { get; set; }
}

public static class VideoPostLength
{
    // Numeric keyboards are a convenience; validate the complete pasted value too.
    public static bool DigitsOnly(string text) => text.All(c => c is >= '0' and <= '9');

    public static bool TryParse(string hours, string minutes, string seconds,
        out long? totalSeconds, out string error)
    {
        totalSeconds = null; error = "";
        if (hours.Length == 0 && minutes.Length == 0 && seconds.Length == 0) return true;
        if (!DigitsOnly(hours) || !DigitsOnly(minutes) || !DigitsOnly(seconds))
        { error = "Use digits only; pasted lines are preserved and must be corrected before saving."; return false; }
        bool Number(string text, out long value)
        { value = 0; return text.Length == 0 || long.TryParse(text, out value); }
        if (!Number(hours, out long h) || !Number(minutes, out long m) || !Number(seconds, out long sec))
        { error = "The video length is too large."; return false; }
        if (m > 59 || sec > 59)
        { error = "Minutes and seconds must each be between 0 and 59."; return false; }
        try { totalSeconds = checked(h * 3600 + m * 60 + sec); return true; }
        catch (OverflowException) { error = "The video length is too large."; return false; }
    }

    public static string Format(long? seconds) => seconds is not long value ? "" :
        value >= 3600 ? FormattableString.Invariant($"{value / 3600}:{value / 60 % 60:00}:{value % 60:00}") :
        FormattableString.Invariant($"{value / 60}:{value % 60:00}");
}
