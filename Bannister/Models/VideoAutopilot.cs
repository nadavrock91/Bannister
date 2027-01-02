using SQLite;
using System.Globalization;

namespace Bannister.Models;

[Table("video_editing_prompt_versions")]
public class VideoEditingPromptVersion
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int ExperimentItemId { get; set; }
    public string Username { get; set; } = "";
    public int Version { get; set; }
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = "manual";
    public string? JarvisSessionId { get; set; }
    public string? JarvisSessionKey { get; set; }
}

[Table("video_metric_definitions")]
public class VideoMetricDefinition
{
    [PrimaryKey] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "";
    public string Track { get; set; } = "";
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public string Meaning { get; set; } = "";
    public string Type { get; set; } = "number";
    public string Unit { get; set; } = "";
    public double? Minimum { get; set; }
    public double? Maximum { get; set; }
    public string Aggregation { get; set; } = "average";
    public string ObservationWindow { get; set; } = "";
    public bool IsRetired { get; set; }
    public string CreatedBy { get; set; } = "manual";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("video_metric_values")]
public class VideoMetricValue
{
    [PrimaryKey] public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public string MetricKey { get; set; } = "";
    public string? DefinitionId { get; set; }
    [Indexed] public int PostId { get; set; }
    public int PlatformId { get; set; }
    public string ObservationWindow { get; set; } = "";
    public double? NumberValue { get; set; }
    public long? CountValue { get; set; }
    public string? TextValue { get; set; }
    public bool? BooleanValue { get; set; }
    public DateTime MeasuredAt { get; set; } = DateTime.UtcNow;
}

[Table("video_data_requests")]
public class VideoDataRequest
{
    [PrimaryKey] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "";
    [Indexed] public int ExperimentItemId { get; set; }
    public string MetricKey { get; set; } = "";
    public int PlatformId { get; set; }
    public string ObservationWindow { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("video_data_unavailable")]
public class VideoDataUnavailable
{
    [PrimaryKey] public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public string RequestId { get; set; } = "";
    public int PostId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("video_experiment_operations")]
public class VideoExperimentOperation
{
    [PrimaryKey] public string Id { get; set; } = "";
    public string Username { get; set; } = "";
    public string OperationKey { get; set; } = "";
    public string Kind { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string ResultId { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed record VideoMetricSpec(string Key, string Name, string Meaning, string Type, string Unit,
    double? Minimum, double? Maximum, string Aggregation, string Window, bool IsFixed, bool Retired = false, bool Derived = false);
public sealed record VideoMetricReading(string MetricKey, int PostId, int PlatformId, string Window,
    double? Number, long? Count, string? Text, bool? Boolean, DateTime? MeasuredAt)
{
    public bool HasValue => Number.HasValue || Count.HasValue || Text != null || Boolean.HasValue;
    public double? Numeric => Number ?? (double?)Count ?? (Boolean.HasValue ? Boolean.Value ? 1d : 0d : null);
    public string Display => Text ?? (Boolean.HasValue ? Boolean.Value ? "true" : "false" :
        Count?.ToString(CultureInfo.InvariantCulture) ?? Number?.ToString("0.########", CultureInfo.InvariantCulture) ?? "–");
}
public sealed record VideoMetricSnapshot(IReadOnlyList<VideoMetricSpec> Specs, IReadOnlyList<VideoMetricReading> Readings);
public sealed record VideoMissingDatum(VideoDataRequest Request, ClipsPost Post, ClipsExperimentPlatform Platform, VideoMetricSpec Metric);
