using SQLite;

namespace Bannister.Models;

[Table("dev_workflows")]
public class DevWorkflow
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
}

[Table("dev_workflow_steps")]
public class DevWorkflowStep
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int WorkflowId { get; set; }
    public int SortOrder { get; set; }
    public string StepType { get; set; } = "Manual";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public bool UseAllConstraints { get; set; }
    public string CheckKind { get; set; } = "";
    public string WrapPrefix { get; set; } = "";
    public string WrapSuffix { get; set; } = "";
    public bool? WrapTemplateOnly { get; set; } = false;
    public string? InputName { get; set; }
    public string? OutputName { get; set; }
    public string? Parser { get; set; }
    public string? BeginMarker { get; set; }
    public string? EndMarker { get; set; }
    public string? ApprovedNext { get; set; }
    public string? RejectedNext { get; set; }
    public bool AppendConstraints { get; set; }
    public int? PickCount { get; set; } = 5;
    public string IncludedGroups { get; set; } = "";
    public string SectionsJson { get; set; } = "[]";
    public string LinksJson { get; set; } = "[]";
    public string ConfirmUrlTemplate { get; set; } = "";
    public string ConfirmSuccessLabel { get; set; } = "Confirmed";
    public string ConfirmFailureLabel { get; set; } = "Failed";
    public string ConfirmFailurePromptTemplate { get; set; } = "";
    public bool? RequireGitUpToDate { get; set; } = false;
    public string ListSaveStateKey { get; set; } = "";
    public string ListSaveMode { get; set; } = "replace";
    public string ListExcludeStateKey { get; set; } = "";
    public string ListStateDisplayLabel { get; set; } = "";
    public string PickSourceStateKey { get; set; } = "";
    public string PickExcludeStateKey { get; set; } = "";
    public string PickBlockStateKey { get; set; } = "";
    public string PickBlockDisplayLabel { get; set; } = "";
    public string PickBlockRemoveLabel { get; set; } = "";
    public string PickMode { get; set; } = "random";
    public string PickFilterField { get; set; } = "";
    public string PickFilterMode { get; set; } = "";
    public string PickGroupField { get; set; } = "";
    public string PickGroupLabelsJson { get; set; } = "{}";
    public string PickGroupBadgesJson { get; set; } = "{}";
    public bool? PickAllowSourceSearch { get; set; } = false;
    public bool? PickAllowSourceCreate { get; set; } = false;
    public bool? PickAllowEmpty { get; set; } = false;
    public string PickEmptyHint { get; set; } = "";
    public string CompletionActionsJson { get; set; } = "[]";
    public string ConditionStateKey { get; set; } = "";
    public string ConditionOutputName { get; set; } = "";
    public string ConditionMode { get; set; } = "";
    public string ConditionReason { get; set; } = "";
    public string ChoicePrompt { get; set; } = "";
    public string ChoicesJson { get; set; } = "[]";
    public string ReviewRulesJson { get; set; } = "[]";
    public string ReviewButtonsJson { get; set; } = "[]";
    public string ReviewPromptLabel { get; set; } = "";
    public string ReviewPromptTemplate { get; set; } = "";
    public string ReviewPromptField { get; set; } = "";
    public string ReviewPromptValue { get; set; } = "";
    public bool? ReviewPromptNegate { get; set; } = false;
    public string ReviewTargetItemKeyField { get; set; } = "";
    public string ReviewInitialItemsInput { get; set; } = "";
    public string ReviewInitialCollectOutput { get; set; } = "";
    public bool? ReviewCompactLayout { get; set; } = false;
    public string ReviewGroupField { get; set; } = "";
    public string ReviewGroupsJson { get; set; } = "[]";
    public string ReviewDisplayFields { get; set; } = "";
    public string ReviewHiddenFields { get; set; } = "";
    public string JsonMappingsJson { get; set; } = "[]";
    public string ItemQueryName { get; set; } = "";
    public string ReadLimitField { get; set; } = "";
    public string ReadLimitValue { get; set; } = "";
    public int? ReadLimitCount { get; set; } = 0;
}

public sealed class DevWorkflowReviewGroup
{
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
    public bool StartCollapsed { get; set; }
}

public sealed class DevWorkflowPasteSection
{
    public string Label { get; set; } = "";
    public string OutputName { get; set; } = "";
    public bool Required { get; set; }
}

[Table("dev_programming_constraints")]
public class DevProgrammingConstraint
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Text { get; set; } = "";
    public int SortOrder { get; set; }
}

[Table("dev_global_programming_constraints")]
public class DevGlobalProgrammingConstraint
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Text { get; set; } = "";
    public int SortOrder { get; set; }
    public bool? IsArchived { get; set; } = false;
}

[Table("dev_project_programming_constraints")]
public class DevProjectProgrammingConstraint
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int ProjectId { get; set; }
    public string Text { get; set; } = "";
    public int SortOrder { get; set; }
}

[Table("dev_constraint_migrations")]
public class DevConstraintMigration
{
    [PrimaryKey] public string Username { get; set; } = "";
    public DateTime CompletedAt { get; set; } = DateTime.UtcNow;
    public int LegacyConstraintCount { get; set; }
    public int ProjectCount { get; set; }
    public int ProjectConstraintCount { get; set; }
}

[Table("dev_project_global_constraints")]
public class DevProjectGlobalConstraint
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int ProjectId { get; set; }
    [Indexed] public int GlobalConstraintId { get; set; }
}

[Table("dev_project_only_constraints")]
public class DevProjectOnlyConstraint
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int ProjectId { get; set; }
    public string Text { get; set; } = "";
    public bool? IsArchived { get; set; } = false;
}

[Table("dev_project_constraint_order")]
public class DevProjectConstraintOrder
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int ProjectId { get; set; }
    public string ConstraintKind { get; set; } = "";
    public int ConstraintId { get; set; }
    public int SortOrder { get; set; }
}

[Table("dev_constraint_model_migrations")]
public class DevConstraintModelMigration
{
    [PrimaryKey] public string Username { get; set; } = "";
    public DateTime CompletedAt { get; set; } = DateTime.UtcNow;
    public int ProjectCount { get; set; }
    public int GlobalLinkCount { get; set; }
    public int ProjectOnlyCount { get; set; }
    public string ReportText { get; set; } = "";
}

[Table("dev_workflow_overrides")]
public class DevWorkflowOverride
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public int WorkflowId { get; set; }
    public int StepId { get; set; }
    public string WorkflowName { get; set; } = "";
    public string StepName { get; set; } = "";
    public DateTime OverriddenAt { get; set; } = DateTime.UtcNow;
}

[Table("dev_workflow_device_settings")]
public class DevWorkflowDeviceSetting
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string MachineName { get; set; } = "";
    public string RepoFolder { get; set; } = "";
    public int? LastUsedWorkflowId { get; set; }
    public int? LastUsedProjectId { get; set; }
    public bool LegacyRepoMigrated { get; set; }
}

[Table("dev_workflow_projects")]
public class DevWorkflowProject
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public string ProjectContext { get; set; } = "";
    public string PromptClosing { get; set; } = "";
    public string PublishMethod { get; set; } = "";
    public string PublishCommand { get; set; } = "";
}

[Table("dev_workflow_variable_definitions")]
public class DevWorkflowVariableDefinition
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool? IsArchived { get; set; } = false;
}

[Table("dev_workflow_project_variable_values")]
public class DevWorkflowProjectVariableValue
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int ProjectId { get; set; }
    [Indexed] public int VariableDefinitionId { get; set; }
    public string Value { get; set; } = "";
}

[Table("dev_workflow_seeds")]
public class DevWorkflowSeedMarker
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string SeedKey { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("dev_workflow_seed_workflows")]
public class DevWorkflowSeedWorkflow
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string SeedKey { get; set; } = "";
    [Indexed] public int WorkflowId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("dev_workflow_seed_steps")]
public class DevWorkflowSeedStep
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string SeedKey { get; set; } = "";
    [Indexed] public int WorkflowId { get; set; }
    [Indexed] public string StepKey { get; set; } = "";
    public int StepId { get; set; }
    public DateTime AppliedAt { get; set; } = DateTime.UtcNow;
}

[Table("dev_workflow_seed_actions")]
public class DevWorkflowSeedAction
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string SeedKey { get; set; } = "";
    [Indexed] public int WorkflowId { get; set; }
    [Indexed] public string ActionKey { get; set; } = "";
    public int ActionId { get; set; }
    public DateTime AppliedAt { get; set; } = DateTime.UtcNow;
}

[Table("dev_workflow_seed_removals")]
public class DevWorkflowSeedRemovalMarker
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public string SeedKey { get; set; } = "";
    [Indexed] public int WorkflowId { get; set; }
    [Indexed] public string RemovalKey { get; set; } = "";
    public DateTime AppliedAt { get; set; } = DateTime.UtcNow;
}

[Table("dev_workflow_completion_actions")]
public class DevWorkflowCompletionAction
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int WorkflowId { get; set; }
    public int SortOrder { get; set; }
    public string Operation { get; set; } = "set";
    public string StateKey { get; set; } = "";
    public string StateKind { get; set; } = "text";
    public string ValueTemplate { get; set; } = "";
    public string DisplayLabel { get; set; } = "";
    public bool? ShowOnHeader { get; set; } = false;
    public string HeaderTemplate { get; set; } = "";
    public string HeaderVisibilityKey { get; set; } = "";
    public string HeaderFallbackTemplate { get; set; } = "";
    public string ItemFieldName { get; set; } = "";
    public string ItemActionName { get; set; } = "";
    public string ItemListTemplate { get; set; } = "";
    public string ItemFieldMappingsJson { get; set; } = "{}";
}

[Table("dev_workflow_project_item_sources")]
public sealed class DevWorkflowProjectItemSourceBinding
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int ProjectId { get; set; }
    public string SourceKey { get; set; } = "";
    public string ScopeKey { get; set; } = "";
}

[Table("dev_workflow_project_memory")]
public class DevWorkflowProjectMemory
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public string Username { get; set; } = "";
    [Indexed] public int ProjectId { get; set; }
    [Indexed] public string Key { get; set; } = "";
    public string Kind { get; set; } = "text";
    public string Value { get; set; } = "";
    public string DisplayLabel { get; set; } = "";
    public string RemoveButtonLabel { get; set; } = "";
    public string HeaderTemplate { get; set; } = "";
    public string HeaderVisibilityKey { get; set; } = "";
    public string HeaderFallbackTemplate { get; set; } = "";
    public bool? ShowOnHeader { get; set; } = false;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class DevWorkflowLogEntry
{
    public DateTime Timestamp { get; set; }
    public string Text { get; set; } = "";
}

public sealed class DevWorkflowChoice
{
    public string Label { get; set; } = "";
    public List<DevWorkflowCompletionAction> Actions { get; set; } = [];
}

public sealed class DevWorkflowReviewRule
{
    public string Field { get; set; } = "";
    public string Value { get; set; } = "";
    public bool Negate { get; set; }
    public DevWorkflowCompletionAction Action { get; set; } = new();
}

public sealed class DevWorkflowReviewButton
{
    public string Label { get; set; } = "";
    public string Field { get; set; } = "";
    public string Value { get; set; } = "";
    public bool Negate { get; set; }
    public bool AlsoApplyToAll { get; set; }
    public string ApplyAllLabel { get; set; } = "";
    public string ApplyAllField { get; set; } = "";
    public string ApplyAllValue { get; set; } = "";
    public bool ApplyAllNegate { get; set; }
    public bool AlsoApplyToEachGroup { get; set; }
    public string ApplyGroupLabel { get; set; } = "";
    public string ApplyGroupField { get; set; } = "";
    public DevWorkflowCompletionAction Action { get; set; } = new();
}

public sealed class DevWorkflowJsonFieldMapping
{
    public string Path { get; set; } = "";
    public string OutputName { get; set; } = "";
    public bool Required { get; set; }
    public string AllowedValues { get; set; } = "";
}

[Table("dev_project_prompt_migrations")]
public class DevProjectPromptMigration
{
    [PrimaryKey] public string Username { get; set; } = "";
    public DateTime CompletedAt { get; set; } = DateTime.UtcNow;
    public int ProjectId { get; set; }
    public int StepCount { get; set; }
    public int ContextLength { get; set; }
    public int ClosingLength { get; set; }
    public string ReportText { get; set; } = "";
}

[Table("dev_workflow_project_folders")]
public class DevWorkflowProjectFolder
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    [Indexed] public int ProjectId { get; set; }
    [Indexed] public string MachineName { get; set; } = "";
    public string FolderPath { get; set; } = "";
}

public sealed class DevGitCheckResult
{
    public bool IsAvailable { get; init; }
    public bool Passed { get; init; }
    public bool IsBehind { get; init; }
    public string Message { get; init; } = "";
}

public enum DevCheckStatus { Passed, Failed, Unavailable }

public enum DevCheckFixKind
{
    RunCommand,
    OpenCommandWindow,
    OpenUrl,
    PickFolder,
    CreateFolder,
    EnterProjectVariable,
    PullGit,
    Confirm,
    Recheck
}

public sealed record DevCheckFixAction(
    string Label,
    DevCheckFixKind Kind,
    string Value = "",
    string Confirmation = "");

public sealed record DevCheckResult(
    DevCheckStatus Status,
    string Explanation,
    string Output = "",
    IReadOnlyDictionary<string, string>? ValuesToSave = null,
    IReadOnlyList<DevCheckFixAction>? FixActions = null);

public sealed record DevCheckContext(
    string Username,
    DevWorkflowProject? Project,
    string ProjectFolder,
    IReadOnlyDictionary<string, string> Variables);

public sealed record DevCheckHandler(
    string Kind,
    string DisplayName,
    string Description,
    bool RequiresProjectFolder,
    Func<DevCheckContext, CancellationToken, Task<DevCheckResult>> Evaluate);

public sealed record DevWorkflowLink(string Label, string Url);

public enum DevPublishAction
{
    Complete,
    ExistingProcessStep,
    CustomCommand,
    Skip
}

public sealed record DevPublishMethodDefinition(
    string Key,
    string Label,
    string Description,
    DevPublishAction Action,
    string CompletionMessage = "",
    string ProcessStepType = "",
    string CommandPlaceholder = "",
    string LegacyCommandVariableName = "");

[Table("dev_workflow_runs")]
public class DevWorkflowRun
{
    [PrimaryKey] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = "";
    public int WorkflowId { get; set; }
    public int ProjectId { get; set; }
    public string? HostKey { get; set; }
    public string? HostRecordId { get; set; }
    public int CurrentStepId { get; set; }
    public DateTime Started { get; set; }
    public DateTime Updated { get; set; }
    public DateTime? Ended { get; set; }
    public string StepsJson { get; set; } = "[]";
    public string StateJson { get; set; } = "{}";
    public string OutputsJson { get; set; } = "{}";
    public string CompletionActionsJson { get; set; } = "[]";
    public DateTime? CompletionActionsAppliedAt { get; set; }
    public int Revision { get; set; }
}

public sealed record DevRunHandler(string Provider, string Name, string DisplayName, bool IsParser,
    string[] RequiredInputs, string[] ProducedOutputs,
    Func<DevWorkflowRun, IReadOnlyDictionary<string,string>, string, Task<Dictionary<string,string>>> Evaluate)
{
    public string Key => Provider + "/" + Name;
    public override string ToString() => DisplayName;
}
