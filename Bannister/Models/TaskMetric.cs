using SQLite;

namespace Bannister.Models;

[Table("task_priority_metrics")]
public sealed class TaskPriorityMetric
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public string Username { get; set; } = "";

    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Direction { get; set; } = TaskMetricDirection.Higher;
    public string ScoringMode { get; set; } = TaskMetricScoringMode.ExpectedGain;
    public string EffortUnit { get; set; } = "";
    public int PriorityRangeMin { get; set; } = 1;
    public int PriorityRangeMax { get; set; } = 100;
    public string PriorityDirection { get; set; } = TaskMetricPriorityDirection.HigherNumberMoreUrgent;
    public string CategoriesJson { get; set; } = "[]";
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public override string ToString() => Name;
}

[Table("task_metric_estimates")]
public sealed class TaskMetricEstimate
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public string Username { get; set; } = "";

    [Indexed("IX_task_metric_estimate_task_metric", 1, Unique = true)]
    public int TaskId { get; set; }

    [Indexed("IX_task_metric_estimate_task_metric", 2, Unique = true)]
    public int MetricId { get; set; }

    public double EstimatedImpact { get; set; }
    public double SuccessProbability { get; set; }
    public double? EstimatedEffort { get; set; }
    public string Reason { get; set; } = "";
    public string Source { get; set; } = TaskMetricEstimateSource.Manual;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[Table("task_metric_data_points")]
public sealed class TaskMetricDataPoint
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public string Username { get; set; } = "";

    [Indexed]
    public int MetricId { get; set; }

    public DateTime Date { get; set; } = DateTime.Today;
    public string Type { get; set; } = TaskMetricDataPointType.Measurement;
    public double? NumericValue { get; set; }
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public static class TaskMetricDirection
{
    public const string Higher = "higher";
    public const string Lower = "lower";
}

public static class TaskMetricScoringMode
{
    public const string ExpectedGain = "expected_gain";
    public const string GainPerEffort = "gain_per_effort";
}

public static class TaskMetricPriorityDirection
{
    public const string HigherNumberMoreUrgent = "higher_number_more_urgent";
    public const string LowerNumberMoreUrgent = "lower_number_more_urgent";
}

public static class TaskMetricEstimateSource
{
    public const string Manual = "manual";
    public const string Llm = "llm";
}

public static class TaskMetricDataPointType
{
    public const string Measurement = "Measurement";
    public const string Practice = "Practice";
}
