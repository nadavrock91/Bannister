using SQLite;

namespace Bannister.Models;

[Table("prompt_comparison_groups")]
public class PromptComparisonGroup
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public string CriteriaText { get; set; } = "";
    public string BatchFieldsText { get; set; } = "";
    public string CriteriaJson { get; set; } = "";
    public string BatchFieldsJson { get; set; } = "";
    public int MinimumTrials { get; set; } = 2;
    public bool Archived { get; set; }
}

[Table("prompt_comparison_targets")]
public class PromptComparisonTarget
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int GroupId { get; set; }
    public string ModelName { get; set; } = "";
    public string Version { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool Archived { get; set; }
}

[Table("prompt_comparison_templates")]
public class PromptComparisonTemplate
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int GroupId { get; set; }
    public string Name { get; set; } = "";
    public string ApproachDescription { get; set; } = "";
    public string TemplateText { get; set; } = "";
    public int? ParentTemplateId { get; set; }
    public string VariantHypothesis { get; set; } = "";
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public bool Archived { get; set; }
}

[Table("prompt_comparison_batches")]
public class PromptComparisonBatch
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int GroupId { get; set; }
    [Indexed] public int TargetId { get; set; }
    public string PlaceholderValuesJson { get; set; } = "{}";
    public string BatchValuesJson { get; set; } = "{}";
    public string SelectedTemplateIdsJson { get; set; } = "[]";
    public DateTime BatchDate { get; set; } = DateTime.UtcNow;
}

[Table("prompt_comparison_trials")]
public class PromptComparisonTrial
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int GroupId { get; set; }
    [Indexed] public int BatchId { get; set; }
    [Indexed] public int TemplateId { get; set; }
    public string FilledPrompt { get; set; } = "";
    public string ScoresJson { get; set; } = "{}";
    public string Notes { get; set; } = "";
    public DateTime TrialDate { get; set; } = DateTime.UtcNow;
}

public sealed record PromptComparisonCriterion(string Name, double Minimum, double Maximum);

public sealed record PromptTemplateStatistics(
    PromptComparisonTemplate Template,
    int TrialCount,
    IReadOnlyDictionary<string, double?> CriterionAverages,
    double? OverallAverage,
    double? BestOverall,
    DateTime? LastUsed);

