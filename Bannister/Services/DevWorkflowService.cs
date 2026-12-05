using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed record DevConstraintMigrationResult(
    bool Performed,
    int GlobalConstraintCount,
    int ProjectCount,
    int ProjectConstraintCount);

public sealed record DevConstraintModelMigrationResult(
    bool Performed,
    int ProjectCount,
    int GlobalLinkCount,
    int ProjectOnlyCount,
    string ReportText);

public sealed record DevAppliedConstraint(
    int OrderId,
    string Kind,
    int ConstraintId,
    string Text,
    int SortOrder);

public sealed record DevProjectConstraintSaveResult(
    bool ConvertedToGlobal,
    DevGlobalProgrammingConstraint? GlobalConstraint);

public sealed record DevProjectPromptMigrationResult(
    bool Performed,
    int ProjectId,
    int StepCount,
    int ContextLength,
    int ClosingLength,
    string ReportText);

public sealed record DevWorkflowVariableSeed(string Name, string Description);
public sealed record DevWorkflowProjectMemorySeed(
    string Key,
    string Kind,
    string DisplayLabel,
    string InitialValue = "",
    bool ShowOnHeader = false,
    string HeaderTemplate = "",
    string HeaderVisibilityKey = "",
    string HeaderFallbackTemplate = "");
public sealed record DevWorkflowStepSeed(string Key, DevWorkflowStep Step);
public sealed record DevWorkflowCompletionActionSeed(string Key, DevWorkflowCompletionAction Action);
public sealed record DevWorkflowSeedVersion(IReadOnlyList<DevWorkflowStepSeed> Steps);
public sealed record DevWorkflowSeedRecovery(
    string MarkerKey,
    IReadOnlyList<string> LegacyMarkerKeys,
    IReadOnlyList<DevWorkflowSeedVersion> Versions);
public sealed record DevWorkflowSeedReplacement(
    string OldStepKey,
    DevWorkflowStep ExpectedOldStep,
    DevWorkflowStepSeed Replacement,
    string ReplacedMessage,
    string ChangedMessage);
public sealed record DevWorkflowSeedRemoval(
    string Key,
    string StepKey,
    DevWorkflowStep ExpectedStep,
    string RemovedMessage,
    string ChangedMessage);
public sealed record DevWorkflowSeedDefinition(
    string Key,
    string WorkflowName,
    IReadOnlyList<DevWorkflowVariableSeed> Variables,
    IReadOnlyList<DevWorkflowStepSeed> Steps,
    DevWorkflowSeedRecovery? Recovery = null,
    IReadOnlyList<DevWorkflowSeedReplacement>? Replacements = null,
    IReadOnlyList<DevWorkflowCompletionActionSeed>? CompletionActions = null,
    IReadOnlyList<DevWorkflowSeedRemoval>? Removals = null,
    IReadOnlyList<DevWorkflowProjectMemorySeed>? ProjectMemory = null,
    IReadOnlyList<string>? PreviousWorkflowNames = null);
public sealed record DevExpandedCompletionAction(
    string Operation,
    string StateKey,
    string StateKind,
    string Value,
    string DisplayLabel,
    bool ShowOnHeader,
    string HeaderTemplate = "",
    string HeaderVisibilityKey = "",
    string HeaderFallbackTemplate = "",
    string ItemFieldName = "",
    string ItemActionName = "",
    string ItemListJson = "",
    string SourceKey = "",
    string ScopeKey = "",
    string ItemKey = "");
public sealed record DevTemplateExpansionResult(
    string Text,
    IReadOnlyList<string> MissingVariables,
    IReadOnlyList<string> MissingOutputs);
public sealed record DevWorkflowSeedResult(string Key, string Message);
public sealed record DevProcessResult(
    bool Started,
    int ExitCode,
    bool Cancelled,
    string Error)
{
    public bool Succeeded => Started && !Cancelled && ExitCode == 0;
}
public enum DevVercelFailureKind
{
    None,
    NotInstalled,
    NotLoggedIn,
    NotLinked,
    Other
}
public sealed record DevVercelResult(
    DevProcessResult Process,
    string? ProductionUrl,
    DevVercelFailureKind FailureKind,
    string Explanation)
{
    public bool Succeeded => Process.Succeeded;
}
public sealed record DevWorkflowListValue(string? Text, IReadOnlyList<string>? Items);
public sealed record DevWorkflowListItem(
    int SourceIndex,
    string Title,
    string Group,
    IReadOnlyDictionary<string, DevWorkflowListValue> Fields,
    string SourceKey = "",
    string ScopeKey = "",
    string ItemKey = "");
public sealed record DevWorkflowListParseResult(
    string Json,
    string ListJson,
    string? CapturedAt,
    IReadOnlyList<DevWorkflowListItem> Items,
    IReadOnlyDictionary<string, int> GroupCounts);
public sealed record DevWorkflowPickResult(
    string Text,
    string PickedItemsJson,
    string PickedIndexesJson,
    int RequestedCount,
    int PickedCount,
    int RemainingBeforePick,
    IReadOnlyDictionary<string, int> GroupCounts);
public sealed record DevListMemorySaveResult(
    string RunOutputJson, int SavedCount, int ExcludedCount, string CapturedAt);
public sealed record DevItemSourceContext(string Username, DevWorkflowProject Project);
public sealed record DevItemSourceScope(string Key, string Name);
public sealed record DevItemSourceQuery(string Key, string DisplayName);
public sealed record DevItemSourceOperation(string Key, string DisplayName);
public sealed record DevItemSourceItem(
    string ItemKey,
    string Title,
    string Group,
    IReadOnlyDictionary<string, DevWorkflowListValue> Fields);
public sealed record DevItemSourceDefinition(
    string Key,
    string DisplayName,
    IReadOnlyList<DevItemSourceQuery> Queries,
    IReadOnlyList<DevItemSourceOperation> SetFieldOperations,
    IReadOnlyList<DevItemSourceOperation> Actions,
    Func<DevItemSourceContext, Task<IReadOnlyList<DevItemSourceScope>>> GetScopes,
    Func<DevItemSourceContext, string, string, Task<IReadOnlyList<DevItemSourceItem>>> ReadItems,
    Func<DevItemSourceContext, string, string, string, string, Task> SetField,
    Func<DevItemSourceContext, string, string, string, Task> InvokeAction,
    Func<DevItemSourceContext, string, string, Task<IReadOnlyList<DevItemSourceItem>>>? SearchItems = null,
    Func<DevItemSourceContext, string, ContentPage, Task<DevItemSourceItem?>>? CreateItem = null,
    Func<DevItemSourceContext, string, IReadOnlyDictionary<string, string>, Task<DevItemSourceItem>>?
        CreateItemFromFields = null);

public class DevWorkflowService
{
    public const string GlobalConstraintKind = "Global";
    public const string ProjectConstraintKind = "Project";
    public const string ProjectNamePlaceholder = "{project.name}";
    public const string ProjectContextPlaceholder = "{project.context}";
    public const string ProjectClosingPlaceholder = "{project.closing}";
    public const string ProjectConstraintsPlaceholder = "{project.constraints}";
    public const string ProjectConstraintsHeading =
        "PROJECT CONSTRAINTS (MANDATORY — violating any of these will cause deployment failures or wasted work):";
    private const string NeutralPromptInstruction = "Turn the task below into a Codex prompt.";
    private readonly DatabaseService _db;
    private readonly List<DevWorkflowSeedDefinition> _seeds = new();
    private readonly SemaphoreSlim _seedGate = new(1, 1);
    private bool _initialized;

    public DevWorkflowService(DatabaseService db)
    {
        _db = db;
        DevWorkflowChecks.Register(this);
    }

    public void RegisterSeed(DevWorkflowSeedDefinition seed) =>
        _seeds.Add(NormalizeSeedDefinition(seed));

    public Dictionary<string, DevRunHandler> Handlers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DevCheckHandler> CheckHandlers { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DevPublishMethodDefinition> PublishMethods { get; } =
        new(StringComparer.Ordinal);
    public Dictionary<string, DevItemSourceDefinition> ItemSources { get; } =
        new(StringComparer.Ordinal);

    public bool CanRunLocalProcesses
    {
        get
        {
#if WINDOWS
            return true;
#else
            return false;
#endif
        }
    }
    // Register host actions and parsers on the shared service at application startup.
    public void Register(DevRunHandler handler) => Handlers.Add(handler.Key, handler);
    public void RegisterCheck(DevCheckHandler handler) => CheckHandlers.Add(handler.Kind, handler);
    public void RegisterPublishMethod(DevPublishMethodDefinition method) =>
        PublishMethods.Add(method.Key, method);
    public void RegisterItemSource(DevItemSourceDefinition source) => ItemSources.Add(source.Key, source);

    public async Task<DevWorkflowRun?> ActiveRunAsync(string user, int workflow, int project)
    {
        await InitAsync();
        return await (await _db.GetConnectionAsync()).Table<DevWorkflowRun>()
            .Where(r => r.Username == user && r.WorkflowId == workflow && r.ProjectId == project && r.Ended == null)
            .FirstOrDefaultAsync();
    }

    public async Task SaveRunAsync(DevWorkflowRun run)
    {
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var saved = db.Find<DevWorkflowRun>(run.Id);
            if (saved?.Ended != null || (saved?.Revision ?? 0) != run.Revision)
                throw new InvalidOperationException("This run changed in another window. Reload it to resume.");
            run.Updated = DateTime.UtcNow;
            run.Revision++;
            if (saved == null) db.Insert(run); else db.Update(run);
        });
    }

    public async Task<bool> SaveRunAndApplyCompletionAsync(
        DevWorkflowRun run, IReadOnlyList<DevExpandedCompletionAction> actions)
    {
        await ApplyItemActionsAsync(run.Username, run.ProjectId, actions);
        actions = actions.Where(action => !IsItemOperation(action.Operation)).ToList();
        var conn = await _db.GetConnectionAsync();
        bool applied = false;
        await conn.RunInTransactionAsync(db =>
        {
            var saved = db.Find<DevWorkflowRun>(run.Id);
            if (saved?.Ended != null || (saved?.Revision ?? 0) != run.Revision)
                throw new InvalidOperationException("This run changed in another window. Reload it to resume.");
            if (saved?.CompletionActionsAppliedAt != null)
            {
                run.CompletionActionsAppliedAt = saved.CompletionActionsAppliedAt;
                return;
            }
            if (actions.Count > 0 && run.ProjectId <= 0)
                throw new InvalidOperationException("Select a project before completing a workflow with completion actions.");
            foreach (var action in actions)
                ApplyMemoryOperation(db, run.Username, run.ProjectId,
                    NormalizeMemoryKey(action.StateKey), NormalizeMemoryKind(action.StateKind),
                    action.Operation, action.Value, action.DisplayLabel, action.ShowOnHeader,
                    action.HeaderTemplate, action.HeaderVisibilityKey,
                    action.HeaderFallbackTemplate);
            run.CompletionActionsAppliedAt = DateTime.UtcNow;
            run.Updated = DateTime.UtcNow;
            run.Revision++;
            if (saved == null) db.Insert(run); else db.Update(run);
            applied = true;
        });
        return applied;
    }

    public async Task SaveRunAndApplyMemoryActionsAsync(
        DevWorkflowRun run, IReadOnlyList<DevExpandedCompletionAction> actions)
    {
        await ApplyItemActionsAsync(run.Username, run.ProjectId, actions);
        actions = actions.Where(action => !IsItemOperation(action.Operation)).ToList();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var saved = db.Find<DevWorkflowRun>(run.Id);
            if (saved?.Ended != null || (saved?.Revision ?? 0) != run.Revision)
                throw new InvalidOperationException("This run changed in another window. Reload it to resume.");
            if (actions.Count > 0 && run.ProjectId <= 0)
                throw new InvalidOperationException("Select a project before running memory actions.");
            foreach (var action in actions)
                ApplyMemoryOperation(db, run.Username, run.ProjectId,
                    NormalizeMemoryKey(action.StateKey), NormalizeMemoryKind(action.StateKind),
                    action.Operation, action.Value, action.DisplayLabel, action.ShowOnHeader,
                    action.HeaderTemplate, action.HeaderVisibilityKey,
                    action.HeaderFallbackTemplate);
            run.Updated = DateTime.UtcNow;
            run.Revision++;
            if (saved == null) db.Insert(run); else db.Update(run);
        });
    }

    public async Task InitAsync()
    {
        if (_initialized) return;
        var conn = await _db.GetConnectionAsync();
        await conn.CreateTableAsync<DevWorkflowRun>();
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_one_active_run ON dev_workflow_runs(Username, WorkflowId, ProjectId) WHERE Ended IS NULL");
        await conn.CreateTableAsync<DevWorkflow>();
        await conn.CreateTableAsync<DevWorkflowStep>();
        await conn.CreateTableAsync<DevProgrammingConstraint>();
        await conn.CreateTableAsync<DevGlobalProgrammingConstraint>();
        await conn.CreateTableAsync<DevProjectProgrammingConstraint>();
        await conn.CreateTableAsync<DevConstraintMigration>();
        await conn.CreateTableAsync<DevProjectGlobalConstraint>();
        await conn.CreateTableAsync<DevProjectOnlyConstraint>();
        await conn.CreateTableAsync<DevProjectConstraintOrder>();
        await conn.CreateTableAsync<DevConstraintModelMigration>();
        await conn.CreateTableAsync<DevWorkflowOverride>();
        await conn.CreateTableAsync<DevWorkflowDeviceSetting>();
        await conn.CreateTableAsync<DevWorkflowProject>();
        await conn.CreateTableAsync<DevWorkflowProjectFolder>();
        await conn.CreateTableAsync<DevWorkflowProjectItemSourceBinding>();
        await conn.CreateTableAsync<DevProjectPromptMigration>();
        await conn.CreateTableAsync<DevWorkflowVariableDefinition>();
        await conn.CreateTableAsync<DevWorkflowProjectVariableValue>();
        await conn.CreateTableAsync<DevWorkflowSeedMarker>();
        await conn.CreateTableAsync<DevWorkflowSeedWorkflow>();
        await conn.CreateTableAsync<DevWorkflowSeedStep>();
        await conn.CreateTableAsync<DevWorkflowSeedAction>();
        await conn.CreateTableAsync<DevWorkflowSeedRemovalMarker>();
        await conn.CreateTableAsync<DevWorkflowCompletionAction>();
        await conn.CreateTableAsync<DevWorkflowProjectMemory>();
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_variable_name ON dev_workflow_variable_definitions(Username, Name COLLATE NOCASE)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_project_variable ON dev_workflow_project_variable_values(Username, ProjectId, VariableDefinitionId)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed ON dev_workflow_seeds(Username, SeedKey)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed_workflow ON dev_workflow_seed_workflows(Username, SeedKey)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed_step ON dev_workflow_seed_steps(Username, SeedKey, WorkflowId, StepKey)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed_action ON dev_workflow_seed_actions(Username, SeedKey, WorkflowId, ActionKey)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed_removal ON dev_workflow_seed_removals(Username, SeedKey, WorkflowId, RemovalKey)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_project_memory_key ON dev_workflow_project_memory(Username, ProjectId, Key COLLATE NOCASE)");
        await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_project_item_source ON dev_workflow_project_item_sources(Username, ProjectId)");
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_runs ADD COLUMN CompletionActionsJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_runs ADD COLUMN CompletionActionsAppliedAt TEXT"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_device_settings ADD COLUMN LastUsedWorkflowId INTEGER"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_device_settings ADD COLUMN LastUsedProjectId INTEGER"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_device_settings ADD COLUMN LegacyRepoMigrated INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN WrapPrefix TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN WrapSuffix TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN AppendConstraints INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN Title TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickCount INTEGER NOT NULL DEFAULT 5"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN IncludedGroups TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN SectionsJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN LinksJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmUrlTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmSuccessLabel TEXT NOT NULL DEFAULT 'Confirmed'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmFailureLabel TEXT NOT NULL DEFAULT 'Failed'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmFailurePromptTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN RequireGitUpToDate INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ListSaveStateKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ListSaveMode TEXT NOT NULL DEFAULT 'replace'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ListExcludeStateKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ListStateDisplayLabel TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickSourceStateKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickExcludeStateKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickBlockStateKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickBlockDisplayLabel TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickBlockRemoveLabel TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickMode TEXT NOT NULL DEFAULT 'random'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN CompletionActionsJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConditionStateKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConditionMode TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConditionReason TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ChoicePrompt TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ChoicesJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewRulesJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewButtonsJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewPromptLabel TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewPromptTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewPromptField TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewPromptValue TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewPromptNegate INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewCompactLayout INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewGroupField TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewGroupsJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewDisplayFields TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewHiddenFields TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN JsonMappingsJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ItemQueryName TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickFilterField TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickFilterMode TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewTargetItemKeyField TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN WrapTemplateOnly INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReadLimitField TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReadLimitValue TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReadLimitCount INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickGroupField TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickGroupLabelsJson TEXT NOT NULL DEFAULT '{}'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickGroupBadgesJson TEXT NOT NULL DEFAULT '{}'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickAllowSourceSearch INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickAllowSourceCreate INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickAllowEmpty INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickEmptyHint TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConditionOutputName TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewInitialItemsInput TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ReviewInitialCollectOutput TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_completion_actions ADD COLUMN ItemFieldName TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_completion_actions ADD COLUMN ItemActionName TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_completion_actions ADD COLUMN ItemListTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_completion_actions ADD COLUMN ItemFieldMappingsJson TEXT NOT NULL DEFAULT '{}'"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_project_memory ADD COLUMN RemoveButtonLabel TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_project_memory ADD COLUMN HeaderTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_project_memory ADD COLUMN HeaderVisibilityKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_completion_actions ADD COLUMN HeaderTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_completion_actions ADD COLUMN HeaderVisibilityKey TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_completion_actions ADD COLUMN HeaderFallbackTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_project_memory ADD COLUMN HeaderFallbackTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_global_programming_constraints ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_project_only_constraints ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_projects ADD COLUMN ProjectContext TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_projects ADD COLUMN PromptClosing TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_projects ADD COLUMN PublishMethod TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_projects ADD COLUMN PublishCommand TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_variable_definitions ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0"); } catch { }
        await conn.ExecuteAsync("UPDATE dev_global_programming_constraints SET IsArchived = 0 WHERE IsArchived IS NULL");
        await conn.ExecuteAsync("UPDATE dev_project_only_constraints SET IsArchived = 0 WHERE IsArchived IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET AppendConstraints = 0 WHERE AppendConstraints IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickCount = 5 WHERE PickCount IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET IncludedGroups = '' WHERE IncludedGroups IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET SectionsJson = '[]' WHERE SectionsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET LinksJson = '[]' WHERE LinksJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmUrlTemplate = '' WHERE ConfirmUrlTemplate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmSuccessLabel = 'Confirmed' WHERE ConfirmSuccessLabel IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmFailureLabel = 'Failed' WHERE ConfirmFailureLabel IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmFailurePromptTemplate = '' WHERE ConfirmFailurePromptTemplate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET RequireGitUpToDate = 0 WHERE RequireGitUpToDate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ListSaveStateKey = '' WHERE ListSaveStateKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ListSaveMode = 'replace' WHERE ListSaveMode IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ListExcludeStateKey = '' WHERE ListExcludeStateKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ListStateDisplayLabel = '' WHERE ListStateDisplayLabel IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickSourceStateKey = '' WHERE PickSourceStateKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickExcludeStateKey = '' WHERE PickExcludeStateKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickBlockStateKey = '' WHERE PickBlockStateKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickBlockDisplayLabel = '' WHERE PickBlockDisplayLabel IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickBlockRemoveLabel = '' WHERE PickBlockRemoveLabel IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickMode = 'random' WHERE PickMode IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET CompletionActionsJson = '[]' WHERE CompletionActionsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConditionStateKey = '' WHERE ConditionStateKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConditionOutputName = '' WHERE ConditionOutputName IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConditionMode = '' WHERE ConditionMode IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ConditionReason = '' WHERE ConditionReason IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ChoicePrompt = '' WHERE ChoicePrompt IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ChoicesJson = '[]' WHERE ChoicesJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewRulesJson = '[]' WHERE ReviewRulesJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewButtonsJson = '[]' WHERE ReviewButtonsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewPromptLabel = '' WHERE ReviewPromptLabel IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewPromptTemplate = '' WHERE ReviewPromptTemplate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewPromptField = '' WHERE ReviewPromptField IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewPromptValue = '' WHERE ReviewPromptValue IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewPromptNegate = 0 WHERE ReviewPromptNegate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewCompactLayout = 0 WHERE ReviewCompactLayout IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewGroupField = '' WHERE ReviewGroupField IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewGroupsJson = '[]' WHERE ReviewGroupsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewDisplayFields = '' WHERE ReviewDisplayFields IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewHiddenFields = '' WHERE ReviewHiddenFields IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickAllowEmpty = 0 WHERE PickAllowEmpty IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickEmptyHint = '' WHERE PickEmptyHint IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET JsonMappingsJson = '[]' WHERE JsonMappingsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ItemQueryName = '' WHERE ItemQueryName IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickFilterField = '' WHERE PickFilterField IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickFilterMode = '' WHERE PickFilterMode IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewTargetItemKeyField = '' WHERE ReviewTargetItemKeyField IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET WrapTemplateOnly = 0 WHERE WrapTemplateOnly IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReadLimitField = '' WHERE ReadLimitField IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReadLimitValue = '' WHERE ReadLimitValue IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReadLimitCount = 0 WHERE ReadLimitCount IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickGroupField = '' WHERE PickGroupField IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickGroupLabelsJson = '{}' WHERE PickGroupLabelsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickGroupBadgesJson = '{}' WHERE PickGroupBadgesJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickAllowSourceSearch = 0 WHERE PickAllowSourceSearch IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET PickAllowSourceCreate = 0 WHERE PickAllowSourceCreate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewInitialItemsInput = '' WHERE ReviewInitialItemsInput IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_steps SET ReviewInitialCollectOutput = '' WHERE ReviewInitialCollectOutput IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET ItemFieldName = '' WHERE ItemFieldName IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET ItemActionName = '' WHERE ItemActionName IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET ItemListTemplate = '' WHERE ItemListTemplate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET ItemFieldMappingsJson = '{}' WHERE ItemFieldMappingsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_projects SET PublishMethod = '' WHERE PublishMethod IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_projects SET PublishCommand = '' WHERE PublishCommand IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_device_settings SET LegacyRepoMigrated = 0 WHERE LegacyRepoMigrated IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_variable_definitions SET IsArchived = 0 WHERE IsArchived IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_runs SET CompletionActionsJson = '[]' WHERE CompletionActionsJson IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET ShowOnHeader = 0 WHERE ShowOnHeader IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_project_memory SET ShowOnHeader = 0 WHERE ShowOnHeader IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_project_memory SET RemoveButtonLabel = '' WHERE RemoveButtonLabel IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_project_memory SET HeaderTemplate = '' WHERE HeaderTemplate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_project_memory SET HeaderVisibilityKey = '' WHERE HeaderVisibilityKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET HeaderTemplate = '' WHERE HeaderTemplate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET HeaderVisibilityKey = '' WHERE HeaderVisibilityKey IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_completion_actions SET HeaderFallbackTemplate = '' WHERE HeaderFallbackTemplate IS NULL");
        await conn.ExecuteAsync("UPDATE dev_workflow_project_memory SET HeaderFallbackTemplate = '' WHERE HeaderFallbackTemplate IS NULL");
        _initialized = true;
    }

    public async Task<IReadOnlyList<DevWorkflowSeedResult>> EnsureSeedsAsync(string username)
    {
        await _seedGate.WaitAsync();
        try
        {
            await InitAsync();
            var conn = await _db.GetConnectionAsync();
            var results = new List<DevWorkflowSeedResult>();
            foreach (var seed in _seeds)
            {
                string message = "";
                bool recordRecoveryMarker = false;
                await conn.RunInTransactionAsync(db =>
                {
                var definitions = db.Table<DevWorkflowVariableDefinition>()
                    .Where(x => x.Username == username).ToList();
                foreach (var variable in seed.Variables)
                {
                    var existing = definitions.FirstOrDefault(x =>
                        string.Equals(x.Name, variable.Name, StringComparison.OrdinalIgnoreCase));
                    if (existing == null)
                    {
                        existing = new DevWorkflowVariableDefinition
                        {
                            Username = username,
                            Name = variable.Name,
                            Description = variable.Description,
                            IsArchived = false
                        };
                        db.Insert(existing);
                        definitions.Add(existing);
                    }
                }
                EnsureSeedProjectMemory(db, username, seed.ProjectMemory ?? []);

                string seedKey = seed.Key;
                var provenance = db.Table<DevWorkflowSeedWorkflow>()
                    .FirstOrDefault(x => x.Username == username && x.SeedKey == seedKey);
                DevWorkflow? workflow;
                if (provenance == null)
                {
                    var recovery = FindRecoveryTarget(db, username, seed);
                    if (recovery.Target != null)
                    {
                        workflow = recovery.Target;
                        provenance = new DevWorkflowSeedWorkflow
                        {
                            Username = username,
                            SeedKey = seedKey,
                            WorkflowId = workflow.Id,
                            CreatedAt = DateTime.UtcNow
                        };
                        db.Insert(provenance);
                        foreach (var pair in recovery.AppliedSteps)
                            InsertAppliedSeedStep(db, username, seedKey, workflow.Id, pair.Key, pair.Value.Id);
                        recordRecoveryMarker = seed.Recovery != null;
                        if (recovery.CandidateCount > 1)
                            message = $"{seed.WorkflowName}: recovered '{workflow.Name}' (workflow {workflow.Id}), the closest of {recovery.CandidateCount} possible workflows.";
                    }
                    else if (HasLegacySeedMarker(db, username, seed))
                    {
                        message = $"{seed.WorkflowName}: recovery could not find the previously seeded workflow; it will retry next time.";
                        return;
                    }
                    else
                    {
                        var workflows = db.Table<DevWorkflow>().Where(x => x.Username == username).ToList();
                        workflow = new DevWorkflow
                        {
                            Username = username,
                            Name = seed.WorkflowName,
                            SortOrder = workflows.Count == 0 ? 0 : workflows.Max(x => x.SortOrder) + 1
                        };
                        db.Insert(workflow);
                        provenance = new DevWorkflowSeedWorkflow
                        {
                            Username = username,
                            SeedKey = seedKey,
                            WorkflowId = workflow.Id,
                            CreatedAt = DateTime.UtcNow
                        };
                        db.Insert(provenance);
                        var createdTitles = AddMissingSeedSteps(db, username, seed, workflow);
                        AddMissingSeedCompletionActions(db, username, seed, workflow);
                        message = $"Created {seed.WorkflowName} with {createdTitles.Count} built-in step(s).";
                        return;
                    }
                }
                else
                {
                    int workflowId = provenance.WorkflowId;
                    workflow = db.Table<DevWorkflow>().FirstOrDefault(x =>
                        x.Username == username && x.Id == workflowId);
                    if (workflow == null) return;
                }

                if (seed.PreviousWorkflowNames?.Contains(
                        workflow.Name, StringComparer.OrdinalIgnoreCase) == true &&
                    !string.Equals(workflow.Name, seed.WorkflowName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    string oldName = workflow.Name;
                    workflow.Name = seed.WorkflowName;
                    db.Update(workflow);
                    string renamed = $"Renamed built-in workflow '{oldName}' to '{seed.WorkflowName}'.";
                    message = message.Length == 0 ? renamed : message + " " + renamed;
                }

                var replacementMessages = ApplySeedReplacements(
                    db, username, seed, workflow);
                if (replacementMessages.Count > 0)
                {
                    string replacements = string.Join(" ", replacementMessages);
                    message = message.Length == 0 ? replacements : message + " " + replacements;
                }
                var removalMessages = ApplySeedRemovals(db, username, seed, workflow);
                if (removalMessages.Count > 0)
                {
                    string removals = string.Join(" ", removalMessages);
                    message = message.Length == 0 ? removals : message + " " + removals;
                }
                var addedTitles = AddMissingSeedSteps(db, username, seed, workflow);
                if (addedTitles.Count > 0)
                {
                    string added = $"{seed.WorkflowName}: added {string.Join(", ", addedTitles)}.";
                    message = message.Length == 0 ? added : message + " " + added;
                }
                var addedActions = AddMissingSeedCompletionActions(
                    db, username, seed, workflow);
                if (addedActions.Count > 0)
                {
                    string added = $"{seed.WorkflowName}: added completion actions {string.Join(", ", addedActions)}.";
                    message = message.Length == 0 ? added : message + " " + added;
                }
                NormalizeWorkflowStepOrder(db, username, workflow.Id);
                if (recordRecoveryMarker && seed.Recovery != null)
                {
                    string recoveryKey = seed.Recovery.MarkerKey;
                    var marker = db.Table<DevWorkflowSeedMarker>().FirstOrDefault(x =>
                        x.Username == username && x.SeedKey == recoveryKey);
                    if (marker == null)
                        db.Insert(new DevWorkflowSeedMarker
                        {
                            Username = username,
                            SeedKey = recoveryKey,
                            CreatedAt = DateTime.UtcNow
                        });
                }
                });
                if (message.Length > 0) results.Add(new(seed.Key, message));
            }
            return results;
        }
        finally
        {
            _seedGate.Release();
        }
    }

    private sealed record SeedRecoveryTarget(
        DevWorkflow? Target,
        IReadOnlyDictionary<string, DevWorkflowStep> AppliedSteps,
        int CandidateCount);

    private static SeedRecoveryTarget FindRecoveryTarget(
        SQLiteConnection db, string username, DevWorkflowSeedDefinition seed)
    {
        if (seed.Recovery == null)
            return new(null, new Dictionary<string, DevWorkflowStep>(), 0);

        var workflows = db.Table<DevWorkflow>().Where(x => x.Username == username).ToList();
        var allSteps = db.Table<DevWorkflowStep>().Where(x => x.Username == username).ToList();
        var versions = seed.Recovery.Versions.Append(new DevWorkflowSeedVersion(seed.Steps)).ToList();
        var candidates = new List<(DevWorkflow Workflow, Dictionary<string, DevWorkflowStep> Applied,
            bool Exact, bool Named)>();
        foreach (var workflow in workflows)
        {
            var actual = allSteps.Where(x => x.WorkflowId == workflow.Id)
                .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();
            Dictionary<string, DevWorkflowStep> best = new(StringComparer.Ordinal);
            bool exact = false;
            foreach (var version in versions)
            {
                var matched = MatchSeedSteps(actual, version.Steps);
                if (matched.Count > best.Count) best = matched;
                if (matched.Count == version.Steps.Count && actual.Count == version.Steps.Count)
                    exact = true;
            }
            bool named = string.Equals(workflow.Name, seed.WorkflowName, StringComparison.OrdinalIgnoreCase);
            if (named || exact)
                candidates.Add((workflow, best, exact, named));
        }

        var selected = candidates
            .OrderByDescending(x => x.Applied.Count)
            .ThenByDescending(x => x.Exact)
            .ThenByDescending(x => x.Named)
            .ThenBy(x => x.Workflow.SortOrder)
            .ThenBy(x => x.Workflow.Id)
            .FirstOrDefault();
        return selected.Workflow == null
            ? new(null, new Dictionary<string, DevWorkflowStep>(), 0)
            : new(selected.Workflow, selected.Applied, candidates.Count);
    }

    private static Dictionary<string, DevWorkflowStep> MatchSeedSteps(
        IReadOnlyList<DevWorkflowStep> actual, IReadOnlyList<DevWorkflowStepSeed> expected)
    {
        var matched = new Dictionary<string, DevWorkflowStep>(StringComparer.Ordinal);
        var usedIds = new HashSet<int>();
        foreach (var seeded in expected)
        {
            var found = actual.FirstOrDefault(step =>
                !usedIds.Contains(step.Id) && SeedStepSignatureMatches(step, seeded.Step));
            if (found == null) continue;
            usedIds.Add(found.Id);
            matched[seeded.Key] = found;
        }
        return matched;
    }

    private static bool SeedStepSignatureMatches(DevWorkflowStep left, DevWorkflowStep right) =>
        NormalizeComparable(left.StepType) == NormalizeComparable(right.StepType) &&
        NormalizeComparable(left.Title) == NormalizeComparable(right.Title) &&
        NormalizeComparable(left.Text) == NormalizeComparable(right.Text);

    private static string NormalizeComparable(string? value) =>
        (value ?? "").ReplaceLineEndings("\n").Trim();

    private static bool HasLegacySeedMarker(
        SQLiteConnection db, string username, DevWorkflowSeedDefinition seed)
    {
        if (seed.Recovery == null) return false;
        foreach (string markerKey in seed.Recovery.LegacyMarkerKeys)
        {
            string key = markerKey;
            if (db.Table<DevWorkflowSeedMarker>().FirstOrDefault(x =>
                    x.Username == username && x.SeedKey == key) != null)
                return true;
        }
        return false;
    }

    private static List<string> AddMissingSeedSteps(
        SQLiteConnection db, string username, DevWorkflowSeedDefinition seed, DevWorkflow workflow)
    {
        int workflowId = workflow.Id;
        string seedKey = seed.Key;
        var existingSteps = db.Table<DevWorkflowStep>()
            .Where(x => x.Username == username && x.WorkflowId == workflowId)
            .ToList();
        var applied = db.Table<DevWorkflowSeedStep>()
            .Where(x => x.Username == username && x.SeedKey == seedKey && x.WorkflowId == workflowId)
            .ToList()
            .ToDictionary(x => x.StepKey, StringComparer.Ordinal);
        bool useSeedOrder = existingSteps.Count == 0 && applied.Count == 0;
        var addedTitles = new List<string>();
        for (int i = 0; i < seed.Steps.Count; i++)
        {
            var seeded = seed.Steps[i];
            if (applied.ContainsKey(seeded.Key)) continue;

            int sortOrder = useSeedOrder
                ? seeded.Step.SortOrder
                : existingSteps.Count == 0 ? 0 : existingSteps.Max(x => x.SortOrder) + 1;
            if (!useSeedOrder && i > 0 &&
                applied.TryGetValue(seed.Steps[i - 1].Key, out var preceding))
            {
                var precedingStep = existingSteps.FirstOrDefault(x => x.Id == preceding.StepId);
                if (precedingStep != null)
                {
                    var lastStep = existingSteps.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Last();
                    sortOrder = lastStep.Id == precedingStep.Id
                        ? precedingStep.SortOrder + 1
                        : precedingStep.SortOrder;
                }
            }
            var step = CloneSeedStep(seeded.Step, username, workflowId);
            step.SortOrder = sortOrder;
            db.Insert(step);
            existingSteps.Add(step);
            var appliedStep = InsertAppliedSeedStep(
                db, username, seedKey, workflowId, seeded.Key, step.Id);
            applied[seeded.Key] = appliedStep;
            addedTitles.Add(string.IsNullOrWhiteSpace(step.Title) ? seeded.Key : step.Title);
        }
        return addedTitles;
    }

    private static void EnsureSeedProjectMemory(
        SQLiteConnection db, string username,
        IReadOnlyList<DevWorkflowProjectMemorySeed> definitions)
    {
        if (definitions.Count == 0) return;
        var projects = db.Table<DevWorkflowProject>()
            .Where(project => project.Username == username).ToList();
        var rows = db.Table<DevWorkflowProjectMemory>()
            .Where(memory => memory.Username == username).ToList();
        foreach (var project in projects)
        foreach (var definition in definitions)
        {
            var row = rows.FirstOrDefault(memory => memory.ProjectId == project.Id &&
                string.Equals(memory.Key, definition.Key, StringComparison.OrdinalIgnoreCase));
            if (row == null)
            {
                row = new DevWorkflowProjectMemory
                {
                    Username = username,
                    ProjectId = project.Id,
                    Key = NormalizeMemoryKey(definition.Key),
                    Kind = NormalizeMemoryKind(definition.Kind),
                    Value = definition.InitialValue.ReplaceLineEndings("\n").Trim(),
                    DisplayLabel = definition.DisplayLabel.ReplaceLineEndings("\n").Trim(),
                    ShowOnHeader = definition.ShowOnHeader,
                    HeaderTemplate = definition.HeaderTemplate.ReplaceLineEndings("\n").Trim(),
                    HeaderVisibilityKey = definition.HeaderVisibilityKey.ReplaceLineEndings("\n").Trim(),
                    HeaderFallbackTemplate = definition.HeaderFallbackTemplate.ReplaceLineEndings("\n").Trim(),
                    UpdatedAt = DateTime.UtcNow
                };
                db.Insert(row);
                rows.Add(row);
                continue;
            }
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(definition.DisplayLabel) &&
                string.IsNullOrWhiteSpace(row.DisplayLabel))
            {
                row.DisplayLabel = definition.DisplayLabel.Trim();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(definition.HeaderTemplate) &&
                string.IsNullOrWhiteSpace(row.HeaderTemplate))
            {
                row.HeaderTemplate = definition.HeaderTemplate.ReplaceLineEndings("\n").Trim();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(definition.HeaderVisibilityKey) &&
                string.IsNullOrWhiteSpace(row.HeaderVisibilityKey))
            {
                row.HeaderVisibilityKey = definition.HeaderVisibilityKey.ReplaceLineEndings("\n").Trim();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(definition.HeaderFallbackTemplate) &&
                string.IsNullOrWhiteSpace(row.HeaderFallbackTemplate))
            {
                row.HeaderFallbackTemplate = definition.HeaderFallbackTemplate.ReplaceLineEndings("\n").Trim();
                changed = true;
            }
            if (changed)
            {
                row.UpdatedAt = DateTime.UtcNow;
                db.Update(row);
            }
        }
    }

    private static void NormalizeWorkflowStepOrder(
        SQLiteConnection db, string username, int workflowId)
    {
        var steps = db.Table<DevWorkflowStep>()
            .Where(step => step.Username == username && step.WorkflowId == workflowId)
            .ToList().OrderBy(step => step.SortOrder).ThenBy(step => step.Id).ToList();
        for (int index = 0; index < steps.Count; index++)
        {
            if (steps[index].SortOrder == index) continue;
            steps[index].SortOrder = index;
            db.Update(steps[index]);
        }
    }

    private static List<string> AddMissingSeedCompletionActions(
        SQLiteConnection db, string username, DevWorkflowSeedDefinition seed, DevWorkflow workflow)
    {
        var seededActions = seed.CompletionActions ?? [];
        if (seededActions.Count == 0) return [];
        int workflowId = workflow.Id;
        string seedKey = seed.Key;
        var applied = db.Table<DevWorkflowSeedAction>()
            .Where(x => x.Username == username && x.SeedKey == seedKey && x.WorkflowId == workflowId)
            .ToList()
            .ToDictionary(x => x.ActionKey, StringComparer.Ordinal);
        var added = new List<string>();
        foreach (var seeded in seededActions)
        {
            if (applied.ContainsKey(seeded.Key)) continue;
            var action = CloneCompletionAction(seeded.Action, username, workflowId);
            db.Insert(action);
            var marker = new DevWorkflowSeedAction
            {
                Username = username,
                SeedKey = seedKey,
                WorkflowId = workflowId,
                ActionKey = seeded.Key,
                ActionId = action.Id,
                AppliedAt = DateTime.UtcNow
            };
            db.Insert(marker);
            applied[seeded.Key] = marker;
            added.Add(string.IsNullOrWhiteSpace(action.DisplayLabel)
                ? action.StateKey
                : action.DisplayLabel);
        }
        return added;
    }

    private static List<string> ApplySeedReplacements(
        SQLiteConnection db, string username, DevWorkflowSeedDefinition seed,
        DevWorkflow workflow)
    {
        var messages = new List<string>();
        if (seed.Replacements == null || seed.Replacements.Count == 0) return messages;
        int workflowId = workflow.Id;
        string seedKey = seed.Key;
        var applied = db.Table<DevWorkflowSeedStep>()
            .Where(x => x.Username == username && x.SeedKey == seedKey && x.WorkflowId == workflowId)
            .ToList()
            .ToDictionary(x => x.StepKey, StringComparer.Ordinal);
        foreach (var replacement in seed.Replacements)
        {
            string newKey = replacement.Replacement.Key;
            if (applied.ContainsKey(newKey) ||
                !applied.TryGetValue(replacement.OldStepKey, out var oldApplied))
                continue;

            int stepId = oldApplied.StepId;
            var stored = db.Table<DevWorkflowStep>().FirstOrDefault(x =>
                x.Username == username && x.WorkflowId == workflowId && x.Id == stepId);
            if (stored != null && SeedStepsEquivalent(stored, replacement.ExpectedOldStep))
            {
                CopySeedStepFields(stored, replacement.Replacement.Step);
                db.Update(stored);
                var newApplied = InsertAppliedSeedStep(
                    db, username, seedKey, workflowId, newKey, stored.Id);
                applied[newKey] = newApplied;
                AddReplacementMessage(messages, replacement.ReplacedMessage);
            }
            else
            {
                var newApplied = InsertAppliedSeedStep(
                    db, username, seedKey, workflowId, newKey, stepId);
                applied[newKey] = newApplied;
                AddReplacementMessage(messages, replacement.ChangedMessage);
            }
        }
        return messages;
    }

    private static List<string> ApplySeedRemovals(
        SQLiteConnection db, string username, DevWorkflowSeedDefinition seed, DevWorkflow workflow)
    {
        var removals = seed.Removals ?? [];
        if (removals.Count == 0) return [];
        int workflowId = workflow.Id;
        string seedKey = seed.Key;
        var appliedSteps = db.Table<DevWorkflowSeedStep>()
            .Where(x => x.Username == username && x.SeedKey == seedKey && x.WorkflowId == workflowId)
            .ToList().ToDictionary(x => x.StepKey, StringComparer.Ordinal);
        var appliedRemovals = db.Table<DevWorkflowSeedRemovalMarker>()
            .Where(x => x.Username == username && x.SeedKey == seedKey && x.WorkflowId == workflowId)
            .ToList().Select(x => x.RemovalKey).ToHashSet(StringComparer.Ordinal);
        var messages = new List<string>();
        foreach (var removal in removals)
        {
            if (appliedRemovals.Contains(removal.Key)) continue;
            bool removed = false;
            if (appliedSteps.TryGetValue(removal.StepKey, out var applied))
            {
                int stepId = applied.StepId;
                var stored = db.Table<DevWorkflowStep>().FirstOrDefault(x =>
                    x.Username == username && x.WorkflowId == workflowId && x.Id == stepId);
                if (stored != null && SeedStepsEquivalent(stored, removal.ExpectedStep))
                {
                    db.Delete(stored);
                    removed = true;
                }
            }
            db.Insert(new DevWorkflowSeedRemovalMarker
            {
                Username = username,
                SeedKey = seedKey,
                WorkflowId = workflowId,
                RemovalKey = removal.Key,
                AppliedAt = DateTime.UtcNow
            });
            AddReplacementMessage(messages,
                removed ? removal.RemovedMessage : removal.ChangedMessage);
        }
        return messages;
    }

    private static void AddReplacementMessage(List<string> messages, string message)
    {
        if (!string.IsNullOrWhiteSpace(message) && !messages.Contains(message, StringComparer.Ordinal))
            messages.Add(message);
    }

    private static bool SeedStepsEquivalent(DevWorkflowStep left, DevWorkflowStep right) =>
        NormalizeSeedText(left.StepType) == NormalizeSeedText(right.StepType) &&
        NormalizeSeedText(left.Title) == NormalizeSeedText(right.Title) &&
        NormalizeSeedText(left.Text) == NormalizeSeedText(right.Text) &&
        left.UseAllConstraints == right.UseAllConstraints &&
        NormalizeSeedText(left.CheckKind) == NormalizeSeedText(right.CheckKind) &&
        NormalizeSeedText(left.WrapPrefix) == NormalizeSeedText(right.WrapPrefix) &&
        NormalizeSeedText(left.WrapSuffix) == NormalizeSeedText(right.WrapSuffix) &&
        (left.WrapTemplateOnly ?? false) == (right.WrapTemplateOnly ?? false) &&
        NormalizeSeedText(left.InputName) == NormalizeSeedText(right.InputName) &&
        NormalizeSeedText(left.OutputName) == NormalizeSeedText(right.OutputName) &&
        NormalizeSeedText(left.Parser) == NormalizeSeedText(right.Parser) &&
        NormalizeSeedText(left.BeginMarker) == NormalizeSeedText(right.BeginMarker) &&
        NormalizeSeedText(left.EndMarker) == NormalizeSeedText(right.EndMarker) &&
        NormalizeSeedText(left.ApprovedNext) == NormalizeSeedText(right.ApprovedNext) &&
        NormalizeSeedText(left.RejectedNext) == NormalizeSeedText(right.RejectedNext) &&
        left.AppendConstraints == right.AppendConstraints &&
        (left.PickCount ?? 5) == (right.PickCount ?? 5) &&
        NormalizeSeedText(left.IncludedGroups) == NormalizeSeedText(right.IncludedGroups) &&
        NormalizeSeedText(left.SectionsJson) == NormalizeSeedText(right.SectionsJson) &&
        NormalizeSeedText(left.LinksJson) == NormalizeSeedText(right.LinksJson) &&
        NormalizeSeedText(left.ConfirmUrlTemplate) == NormalizeSeedText(right.ConfirmUrlTemplate) &&
        NormalizeSeedText(left.ConfirmSuccessLabel) == NormalizeSeedText(right.ConfirmSuccessLabel) &&
        NormalizeSeedText(left.ConfirmFailureLabel) == NormalizeSeedText(right.ConfirmFailureLabel) &&
        NormalizeSeedText(left.ConfirmFailurePromptTemplate) == NormalizeSeedText(right.ConfirmFailurePromptTemplate) &&
        (left.RequireGitUpToDate ?? false) == (right.RequireGitUpToDate ?? false) &&
        NormalizeSeedText(left.ListSaveStateKey) == NormalizeSeedText(right.ListSaveStateKey) &&
        NormalizeSeedText(left.ListSaveMode) == NormalizeSeedText(right.ListSaveMode) &&
        NormalizeSeedText(left.ListExcludeStateKey) == NormalizeSeedText(right.ListExcludeStateKey) &&
        NormalizeSeedText(left.ListStateDisplayLabel) == NormalizeSeedText(right.ListStateDisplayLabel) &&
        NormalizeSeedText(left.PickSourceStateKey) == NormalizeSeedText(right.PickSourceStateKey) &&
        NormalizeSeedText(left.PickExcludeStateKey) == NormalizeSeedText(right.PickExcludeStateKey) &&
        NormalizeSeedText(left.PickBlockStateKey) == NormalizeSeedText(right.PickBlockStateKey) &&
        NormalizeSeedText(left.PickBlockDisplayLabel) == NormalizeSeedText(right.PickBlockDisplayLabel) &&
        NormalizeSeedText(left.PickBlockRemoveLabel) == NormalizeSeedText(right.PickBlockRemoveLabel) &&
        NormalizeSeedText(left.PickMode) == NormalizeSeedText(right.PickMode) &&
        NormalizeSeedText(left.PickFilterField) == NormalizeSeedText(right.PickFilterField) &&
        NormalizeSeedText(left.PickFilterMode) == NormalizeSeedText(right.PickFilterMode) &&
        NormalizeSeedText(left.PickGroupField) == NormalizeSeedText(right.PickGroupField) &&
        NormalizeSeedText(left.PickGroupLabelsJson) == NormalizeSeedText(right.PickGroupLabelsJson) &&
        NormalizeSeedText(left.PickGroupBadgesJson) == NormalizeSeedText(right.PickGroupBadgesJson) &&
        (left.PickAllowSourceSearch ?? false) == (right.PickAllowSourceSearch ?? false) &&
        (left.PickAllowSourceCreate ?? false) == (right.PickAllowSourceCreate ?? false) &&
        (left.PickAllowEmpty ?? false) == (right.PickAllowEmpty ?? false) &&
        NormalizeSeedText(left.PickEmptyHint) == NormalizeSeedText(right.PickEmptyHint) &&
        NormalizeSeedText(left.CompletionActionsJson) == NormalizeSeedText(right.CompletionActionsJson) &&
        NormalizeSeedText(left.ConditionStateKey) == NormalizeSeedText(right.ConditionStateKey) &&
        NormalizeSeedText(left.ConditionOutputName) == NormalizeSeedText(right.ConditionOutputName) &&
        NormalizeSeedText(left.ConditionMode) == NormalizeSeedText(right.ConditionMode) &&
        NormalizeSeedText(left.ConditionReason) == NormalizeSeedText(right.ConditionReason) &&
        NormalizeSeedText(left.ChoicePrompt) == NormalizeSeedText(right.ChoicePrompt) &&
        NormalizeSeedText(left.ChoicesJson) == NormalizeSeedText(right.ChoicesJson) &&
        NormalizeSeedText(left.ReviewRulesJson) == NormalizeSeedText(right.ReviewRulesJson) &&
        NormalizeSeedText(left.ReviewButtonsJson) == NormalizeSeedText(right.ReviewButtonsJson) &&
        NormalizeSeedText(left.ReviewPromptLabel) == NormalizeSeedText(right.ReviewPromptLabel) &&
        NormalizeSeedText(left.ReviewPromptTemplate) == NormalizeSeedText(right.ReviewPromptTemplate) &&
        NormalizeSeedText(left.ReviewPromptField) == NormalizeSeedText(right.ReviewPromptField) &&
        NormalizeSeedText(left.ReviewPromptValue) == NormalizeSeedText(right.ReviewPromptValue) &&
        (left.ReviewPromptNegate ?? false) == (right.ReviewPromptNegate ?? false) &&
        NormalizeSeedText(left.ReviewTargetItemKeyField) == NormalizeSeedText(right.ReviewTargetItemKeyField) &&
        NormalizeSeedText(left.ReviewInitialItemsInput) == NormalizeSeedText(right.ReviewInitialItemsInput) &&
        NormalizeSeedText(left.ReviewInitialCollectOutput) == NormalizeSeedText(right.ReviewInitialCollectOutput) &&
        (left.ReviewCompactLayout ?? false) == (right.ReviewCompactLayout ?? false) &&
        NormalizeSeedText(left.ReviewGroupField) == NormalizeSeedText(right.ReviewGroupField) &&
        NormalizeSeedText(left.ReviewGroupsJson) == NormalizeSeedText(right.ReviewGroupsJson) &&
        NormalizeSeedText(left.ReviewDisplayFields) == NormalizeSeedText(right.ReviewDisplayFields) &&
        NormalizeSeedText(left.ReviewHiddenFields) == NormalizeSeedText(right.ReviewHiddenFields) &&
        NormalizeSeedText(left.JsonMappingsJson) == NormalizeSeedText(right.JsonMappingsJson) &&
        NormalizeSeedText(left.ItemQueryName) == NormalizeSeedText(right.ItemQueryName) &&
        NormalizeSeedText(left.ReadLimitField) == NormalizeSeedText(right.ReadLimitField) &&
        NormalizeSeedText(left.ReadLimitValue) == NormalizeSeedText(right.ReadLimitValue) &&
        (left.ReadLimitCount ?? 0) == (right.ReadLimitCount ?? 0);

    private static void CopySeedStepFields(DevWorkflowStep target, DevWorkflowStep source)
    {
        target.StepType = source.StepType;
        target.Title = source.Title;
        target.Text = source.Text;
        target.UseAllConstraints = source.UseAllConstraints;
        target.CheckKind = source.CheckKind;
        target.WrapPrefix = source.WrapPrefix;
        target.WrapSuffix = source.WrapSuffix;
        target.WrapTemplateOnly = source.WrapTemplateOnly;
        target.InputName = source.InputName;
        target.OutputName = source.OutputName;
        target.Parser = source.Parser;
        target.BeginMarker = source.BeginMarker;
        target.EndMarker = source.EndMarker;
        target.ApprovedNext = source.ApprovedNext;
        target.RejectedNext = source.RejectedNext;
        target.AppendConstraints = source.AppendConstraints;
        target.PickCount = source.PickCount;
        target.IncludedGroups = source.IncludedGroups;
        target.SectionsJson = source.SectionsJson;
        target.LinksJson = source.LinksJson;
        target.ConfirmUrlTemplate = source.ConfirmUrlTemplate;
        target.ConfirmSuccessLabel = source.ConfirmSuccessLabel;
        target.ConfirmFailureLabel = source.ConfirmFailureLabel;
        target.ConfirmFailurePromptTemplate = source.ConfirmFailurePromptTemplate;
        target.RequireGitUpToDate = source.RequireGitUpToDate;
        target.ListSaveStateKey = source.ListSaveStateKey;
        target.ListSaveMode = source.ListSaveMode;
        target.ListExcludeStateKey = source.ListExcludeStateKey;
        target.ListStateDisplayLabel = source.ListStateDisplayLabel;
        target.PickSourceStateKey = source.PickSourceStateKey;
        target.PickExcludeStateKey = source.PickExcludeStateKey;
        target.PickBlockStateKey = source.PickBlockStateKey;
        target.PickBlockDisplayLabel = source.PickBlockDisplayLabel;
        target.PickBlockRemoveLabel = source.PickBlockRemoveLabel;
        target.PickMode = source.PickMode;
        target.PickFilterField = source.PickFilterField;
        target.PickFilterMode = source.PickFilterMode;
        target.PickGroupField = source.PickGroupField;
        target.PickGroupLabelsJson = source.PickGroupLabelsJson;
        target.PickGroupBadgesJson = source.PickGroupBadgesJson;
        target.PickAllowSourceSearch = source.PickAllowSourceSearch;
        target.PickAllowSourceCreate = source.PickAllowSourceCreate;
        target.PickAllowEmpty = source.PickAllowEmpty;
        target.PickEmptyHint = source.PickEmptyHint;
        target.CompletionActionsJson = source.CompletionActionsJson;
        target.ConditionStateKey = source.ConditionStateKey;
        target.ConditionOutputName = source.ConditionOutputName;
        target.ConditionMode = source.ConditionMode;
        target.ConditionReason = source.ConditionReason;
        target.ChoicePrompt = source.ChoicePrompt;
        target.ChoicesJson = source.ChoicesJson;
        target.ReviewRulesJson = source.ReviewRulesJson;
        target.ReviewButtonsJson = source.ReviewButtonsJson;
        target.ReviewPromptLabel = source.ReviewPromptLabel;
        target.ReviewPromptTemplate = source.ReviewPromptTemplate;
        target.ReviewPromptField = source.ReviewPromptField;
        target.ReviewPromptValue = source.ReviewPromptValue;
        target.ReviewPromptNegate = source.ReviewPromptNegate;
        target.ReviewTargetItemKeyField = source.ReviewTargetItemKeyField;
        target.ReviewInitialItemsInput = source.ReviewInitialItemsInput;
        target.ReviewInitialCollectOutput = source.ReviewInitialCollectOutput;
        target.ReviewCompactLayout = source.ReviewCompactLayout;
        target.ReviewGroupField = source.ReviewGroupField;
        target.ReviewGroupsJson = source.ReviewGroupsJson;
        target.ReviewDisplayFields = source.ReviewDisplayFields;
        target.ReviewHiddenFields = source.ReviewHiddenFields;
        target.JsonMappingsJson = source.JsonMappingsJson;
        target.ItemQueryName = source.ItemQueryName;
        target.ReadLimitField = source.ReadLimitField;
        target.ReadLimitValue = source.ReadLimitValue;
        target.ReadLimitCount = source.ReadLimitCount;
    }

    private static DevWorkflowSeedStep InsertAppliedSeedStep(
        SQLiteConnection db, string username, string seedKey, int workflowId,
        string stepKey, int stepId)
    {
        var applied = new DevWorkflowSeedStep
        {
            Username = username,
            SeedKey = seedKey,
            WorkflowId = workflowId,
            StepKey = stepKey,
            StepId = stepId,
            AppliedAt = DateTime.UtcNow
        };
        db.Insert(applied);
        return applied;
    }

    private static DevWorkflowStep CloneSeedStep(
        DevWorkflowStep source, string username, int workflowId) => new()
    {
        Username = username,
        WorkflowId = workflowId,
        SortOrder = source.SortOrder,
        StepType = source.StepType,
        Title = source.Title,
        Text = source.Text,
        UseAllConstraints = source.UseAllConstraints,
        CheckKind = source.CheckKind,
        WrapPrefix = source.WrapPrefix,
        WrapSuffix = source.WrapSuffix,
        WrapTemplateOnly = source.WrapTemplateOnly,
        InputName = source.InputName,
        OutputName = source.OutputName,
        Parser = source.Parser,
        BeginMarker = source.BeginMarker,
        EndMarker = source.EndMarker,
        ApprovedNext = source.ApprovedNext,
        RejectedNext = source.RejectedNext,
        AppendConstraints = source.AppendConstraints,
        PickCount = source.PickCount,
        IncludedGroups = source.IncludedGroups,
        SectionsJson = source.SectionsJson,
        LinksJson = source.LinksJson,
        ConfirmUrlTemplate = source.ConfirmUrlTemplate,
        ConfirmSuccessLabel = source.ConfirmSuccessLabel,
        ConfirmFailureLabel = source.ConfirmFailureLabel,
        ConfirmFailurePromptTemplate = source.ConfirmFailurePromptTemplate,
        RequireGitUpToDate = source.RequireGitUpToDate,
        ListSaveStateKey = source.ListSaveStateKey,
        ListSaveMode = source.ListSaveMode,
        ListExcludeStateKey = source.ListExcludeStateKey,
        ListStateDisplayLabel = source.ListStateDisplayLabel,
        PickSourceStateKey = source.PickSourceStateKey,
        PickExcludeStateKey = source.PickExcludeStateKey,
        PickBlockStateKey = source.PickBlockStateKey,
        PickBlockDisplayLabel = source.PickBlockDisplayLabel,
        PickBlockRemoveLabel = source.PickBlockRemoveLabel,
        PickMode = source.PickMode,
        PickFilterField = source.PickFilterField,
        PickFilterMode = source.PickFilterMode,
        PickGroupField = source.PickGroupField,
        PickGroupLabelsJson = source.PickGroupLabelsJson,
        PickGroupBadgesJson = source.PickGroupBadgesJson,
        PickAllowSourceSearch = source.PickAllowSourceSearch,
        PickAllowSourceCreate = source.PickAllowSourceCreate,
        PickAllowEmpty = source.PickAllowEmpty,
        PickEmptyHint = source.PickEmptyHint,
        CompletionActionsJson = source.CompletionActionsJson,
        ConditionStateKey = source.ConditionStateKey,
        ConditionOutputName = source.ConditionOutputName,
        ConditionMode = source.ConditionMode,
        ConditionReason = source.ConditionReason,
        ChoicePrompt = source.ChoicePrompt,
        ChoicesJson = source.ChoicesJson,
        ReviewRulesJson = source.ReviewRulesJson,
        ReviewButtonsJson = source.ReviewButtonsJson,
        ReviewPromptLabel = source.ReviewPromptLabel,
        ReviewPromptTemplate = source.ReviewPromptTemplate,
        ReviewPromptField = source.ReviewPromptField,
        ReviewPromptValue = source.ReviewPromptValue,
        ReviewPromptNegate = source.ReviewPromptNegate,
        ReviewTargetItemKeyField = source.ReviewTargetItemKeyField,
        ReviewInitialItemsInput = source.ReviewInitialItemsInput,
        ReviewInitialCollectOutput = source.ReviewInitialCollectOutput,
        ReviewCompactLayout = source.ReviewCompactLayout,
        ReviewGroupField = source.ReviewGroupField,
        ReviewGroupsJson = source.ReviewGroupsJson,
        ReviewDisplayFields = source.ReviewDisplayFields,
        ReviewHiddenFields = source.ReviewHiddenFields,
        JsonMappingsJson = source.JsonMappingsJson,
        ItemQueryName = source.ItemQueryName,
        ReadLimitField = source.ReadLimitField,
        ReadLimitValue = source.ReadLimitValue,
        ReadLimitCount = source.ReadLimitCount
    };

    private static DevWorkflowCompletionAction CloneCompletionAction(
        DevWorkflowCompletionAction source, string username, int workflowId) => new()
    {
        Username = username,
        WorkflowId = workflowId,
        SortOrder = source.SortOrder,
        Operation = source.Operation,
        StateKey = source.StateKey,
        StateKind = source.StateKind,
        ValueTemplate = source.ValueTemplate,
        DisplayLabel = source.DisplayLabel,
        ShowOnHeader = source.ShowOnHeader ?? false,
        HeaderTemplate = source.HeaderTemplate,
        HeaderVisibilityKey = source.HeaderVisibilityKey,
        HeaderFallbackTemplate = source.HeaderFallbackTemplate,
        ItemFieldName = source.ItemFieldName,
        ItemActionName = source.ItemActionName,
        ItemListTemplate = source.ItemListTemplate,
        ItemFieldMappingsJson = source.ItemFieldMappingsJson
    };

    public static DevWorkflowSeedDefinition NormalizeSeedDefinition(DevWorkflowSeedDefinition seed) =>
        seed with
        {
            Steps = seed.Steps.Select(NormalizeSeedStep).ToList(),
            Recovery = seed.Recovery == null
                ? null
                : seed.Recovery with
                {
                    Versions = seed.Recovery.Versions
                        .Select(version => new DevWorkflowSeedVersion(
                            version.Steps.Select(NormalizeSeedStep).ToList()))
                        .ToList()
                },
            Replacements = seed.Replacements?
                .Select(replacement => replacement with
                {
                    ExpectedOldStep = NormalizeSeedStep(replacement.ExpectedOldStep),
                    Replacement = NormalizeSeedStep(replacement.Replacement)
                })
                .ToList(),
            CompletionActions = seed.CompletionActions?
                .Select(seeded => seeded with
                {
                    Action = NormalizeCompletionAction(seeded.Action)
                })
                .ToList(),
            Removals = seed.Removals?
                .Select(removal => removal with
                {
                    ExpectedStep = NormalizeSeedStep(removal.ExpectedStep)
                }).ToList(),
            ProjectMemory = seed.ProjectMemory?
                .Select(memory => memory with
                {
                    Key = NormalizeSeedText(memory.Key),
                    Kind = NormalizeSeedText(memory.Kind).ToLowerInvariant(),
                    DisplayLabel = NormalizeSeedText(memory.DisplayLabel),
                    InitialValue = NormalizeSeedText(memory.InitialValue),
                    HeaderTemplate = NormalizeSeedText(memory.HeaderTemplate),
                    HeaderVisibilityKey = NormalizeSeedText(memory.HeaderVisibilityKey),
                    HeaderFallbackTemplate = NormalizeSeedText(memory.HeaderFallbackTemplate)
                }).ToList()
        };

    private static DevWorkflowCompletionAction NormalizeCompletionAction(
        DevWorkflowCompletionAction source) => new()
    {
        SortOrder = source.SortOrder,
        Operation = NormalizeSeedText(source.Operation).ToLowerInvariant(),
        StateKey = NormalizeSeedText(source.StateKey),
        StateKind = NormalizeSeedText(source.StateKind).ToLowerInvariant(),
        ValueTemplate = NormalizeSeedText(source.ValueTemplate),
        DisplayLabel = NormalizeSeedText(source.DisplayLabel),
        ShowOnHeader = source.ShowOnHeader ?? false,
        HeaderTemplate = NormalizeSeedText(source.HeaderTemplate),
        HeaderVisibilityKey = NormalizeSeedText(source.HeaderVisibilityKey),
        HeaderFallbackTemplate = NormalizeSeedText(source.HeaderFallbackTemplate),
        ItemFieldName = NormalizeSeedText(source.ItemFieldName),
        ItemActionName = NormalizeSeedText(source.ItemActionName),
        ItemListTemplate = NormalizeSeedText(source.ItemListTemplate),
        ItemFieldMappingsJson = NormalizeSeedText(source.ItemFieldMappingsJson)
    };

    private static DevWorkflowStepSeed NormalizeSeedStep(DevWorkflowStepSeed seeded) =>
        seeded with { Step = NormalizeSeedStep(seeded.Step) };

    private static DevWorkflowStep NormalizeSeedStep(DevWorkflowStep source) => new()
    {
        SortOrder = source.SortOrder,
        StepType = NormalizeSeedText(source.StepType),
        Title = NormalizeSeedText(source.Title),
        Text = NormalizeSeedText(source.Text),
        UseAllConstraints = source.UseAllConstraints,
        CheckKind = NormalizeSeedText(source.CheckKind),
        WrapPrefix = NormalizeSeedText(source.WrapPrefix),
        WrapSuffix = NormalizeSeedText(source.WrapSuffix),
        WrapTemplateOnly = source.WrapTemplateOnly ?? false,
        InputName = NormalizeNullableSeedText(source.InputName),
        OutputName = NormalizeNullableSeedText(source.OutputName),
        Parser = NormalizeNullableSeedText(source.Parser),
        BeginMarker = NormalizeNullableSeedText(source.BeginMarker),
        EndMarker = NormalizeNullableSeedText(source.EndMarker),
        ApprovedNext = NormalizeNullableSeedText(source.ApprovedNext),
        RejectedNext = NormalizeNullableSeedText(source.RejectedNext),
        AppendConstraints = source.AppendConstraints,
        PickCount = source.PickCount,
        IncludedGroups = NormalizeSeedText(source.IncludedGroups),
        SectionsJson = NormalizeSeedText(source.SectionsJson),
        LinksJson = NormalizeSeedText(source.LinksJson),
        ConfirmUrlTemplate = NormalizeSeedText(source.ConfirmUrlTemplate),
        ConfirmSuccessLabel = NormalizeSeedText(source.ConfirmSuccessLabel),
        ConfirmFailureLabel = NormalizeSeedText(source.ConfirmFailureLabel),
        ConfirmFailurePromptTemplate = NormalizeSeedText(source.ConfirmFailurePromptTemplate),
        RequireGitUpToDate = source.RequireGitUpToDate ?? false,
        ListSaveStateKey = NormalizeSeedText(source.ListSaveStateKey),
        ListSaveMode = NormalizeSeedText(source.ListSaveMode),
        ListExcludeStateKey = NormalizeSeedText(source.ListExcludeStateKey),
        ListStateDisplayLabel = NormalizeSeedText(source.ListStateDisplayLabel),
        PickSourceStateKey = NormalizeSeedText(source.PickSourceStateKey),
        PickExcludeStateKey = NormalizeSeedText(source.PickExcludeStateKey),
        PickBlockStateKey = NormalizeSeedText(source.PickBlockStateKey),
        PickBlockDisplayLabel = NormalizeSeedText(source.PickBlockDisplayLabel),
        PickBlockRemoveLabel = NormalizeSeedText(source.PickBlockRemoveLabel),
        PickMode = NormalizeSeedText(source.PickMode),
        PickFilterField = NormalizeSeedText(source.PickFilterField),
        PickFilterMode = NormalizeSeedText(source.PickFilterMode),
        PickGroupField = NormalizeSeedText(source.PickGroupField),
        PickGroupLabelsJson = NormalizeSeedText(source.PickGroupLabelsJson),
        PickGroupBadgesJson = NormalizeSeedText(source.PickGroupBadgesJson),
        PickAllowSourceSearch = source.PickAllowSourceSearch ?? false,
        PickAllowSourceCreate = source.PickAllowSourceCreate ?? false,
        PickAllowEmpty = source.PickAllowEmpty ?? false,
        PickEmptyHint = NormalizeSeedText(source.PickEmptyHint),
        CompletionActionsJson = NormalizeSeedText(source.CompletionActionsJson),
        ConditionStateKey = NormalizeSeedText(source.ConditionStateKey),
        ConditionOutputName = NormalizeSeedText(source.ConditionOutputName),
        ConditionMode = NormalizeSeedText(source.ConditionMode),
        ConditionReason = NormalizeSeedText(source.ConditionReason),
        ChoicePrompt = NormalizeSeedText(source.ChoicePrompt),
        ChoicesJson = NormalizeSeedText(source.ChoicesJson),
        ReviewRulesJson = NormalizeSeedText(source.ReviewRulesJson),
        ReviewButtonsJson = NormalizeSeedText(source.ReviewButtonsJson),
        ReviewPromptLabel = NormalizeSeedText(source.ReviewPromptLabel),
        ReviewPromptTemplate = NormalizeSeedText(source.ReviewPromptTemplate),
        ReviewPromptField = NormalizeSeedText(source.ReviewPromptField),
        ReviewPromptValue = NormalizeSeedText(source.ReviewPromptValue),
        ReviewPromptNegate = source.ReviewPromptNegate ?? false,
        ReviewTargetItemKeyField = NormalizeSeedText(source.ReviewTargetItemKeyField),
        ReviewInitialItemsInput = NormalizeSeedText(source.ReviewInitialItemsInput),
        ReviewInitialCollectOutput = NormalizeSeedText(source.ReviewInitialCollectOutput),
        ReviewCompactLayout = source.ReviewCompactLayout ?? false,
        ReviewGroupField = NormalizeSeedText(source.ReviewGroupField),
        ReviewGroupsJson = NormalizeSeedText(source.ReviewGroupsJson),
        ReviewDisplayFields = NormalizeSeedText(source.ReviewDisplayFields),
        ReviewHiddenFields = NormalizeSeedText(source.ReviewHiddenFields),
        JsonMappingsJson = NormalizeSeedText(source.JsonMappingsJson),
        ItemQueryName = NormalizeSeedText(source.ItemQueryName),
        ReadLimitField = NormalizeSeedText(source.ReadLimitField),
        ReadLimitValue = NormalizeSeedText(source.ReadLimitValue),
        ReadLimitCount = Math.Max(0, source.ReadLimitCount ?? 0)
    };

    private static string NormalizeSeedText(string? value) =>
        (value ?? "").ReplaceLineEndings("\n");

    private static string? NormalizeNullableSeedText(string? value) =>
        value?.ReplaceLineEndings("\n");

    public async Task<DevProjectPromptMigrationResult> EnsureProjectPromptMigrationAsync(string username)
    {
        await InitAsync();
        await MigrateLegacyRepoAsync(username);
        var conn = await _db.GetConnectionAsync();
        var completed = await conn.Table<DevProjectPromptMigration>()
            .Where(x => x.Username == username).FirstOrDefaultAsync();
        if (completed != null)
            return new(false, completed.ProjectId, completed.StepCount, completed.ContextLength,
                completed.ClosingLength, completed.ReportText);

        bool performed = false;
        int projectId = 0;
        int stepCount = 0;
        int contextLength = 0;
        int closingLength = 0;
        string reportText = "No stored project-specific Wrap & Copy template was found.";
        await conn.RunInTransactionAsync(db =>
        {
            var existingMarker = db.Table<DevProjectPromptMigration>()
                .FirstOrDefault(x => x.Username == username);
            if (existingMarker != null)
            {
                projectId = existingMarker.ProjectId;
                stepCount = existingMarker.StepCount;
                contextLength = existingMarker.ContextLength;
                closingLength = existingMarker.ClosingLength;
                reportText = existingMarker.ReportText;
                return;
            }

            var projects = db.Table<DevWorkflowProject>()
                .Where(x => x.Username == username)
                .ToList()
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            var steps = db.Table<DevWorkflowStep>()
                .Where(x => x.Username == username && x.StepType == "Wrap & Copy")
                .ToList()
                .OrderBy(x => x.WorkflowId)
                .ThenBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();

            DevWorkflowProject? migratedProject = null;
            string migratedContext = "";
            string migratedClosing = "";
            foreach (var step in steps)
            {
                if (!TryReadStoredProjectTemplate(step.WrapPrefix, projects,
                        out var project, out string context, out string neutralPrefix))
                    continue;

                string closing = (step.WrapSuffix ?? "").ReplaceLineEndings("\n").Trim();
                if (migratedProject == null)
                {
                    string existingContext = (project.ProjectContext ?? "").ReplaceLineEndings("\n").Trim();
                    string existingClosing = (project.PromptClosing ?? "").ReplaceLineEndings("\n").Trim();
                    if ((existingContext.Length > 0 &&
                         !string.Equals(existingContext, context, StringComparison.Ordinal)) ||
                        (existingClosing.Length > 0 &&
                         !string.Equals(existingClosing, closing, StringComparison.Ordinal)))
                        continue;

                    migratedProject = project;
                    migratedContext = existingContext.Length > 0 ? existingContext : context;
                    migratedClosing = existingClosing.Length > 0 ? existingClosing : closing;
                    project.ProjectContext = migratedContext;
                    project.PromptClosing = migratedClosing;
                    db.Update(project);
                }
                if (project.Id != migratedProject.Id ||
                    !string.Equals(context, migratedContext, StringComparison.Ordinal) ||
                    !string.Equals(closing, migratedClosing, StringComparison.Ordinal))
                    continue;

                step.WrapPrefix = neutralPrefix;
                step.WrapSuffix = ProjectClosingPlaceholder;
                db.Update(step);
                stepCount++;
            }

            if (stepCount > 0)
            {
                var migratedSteps = steps
                    .Where(step => step.WrapPrefix.Contains(ProjectNamePlaceholder, StringComparison.Ordinal))
                    .ToDictionary(step => step.Id);
                var activeRuns = db.Table<DevWorkflowRun>()
                    .Where(run => run.Username == username && run.Ended == null)
                    .ToList();
                foreach (var run in activeRuns)
                {
                    var runSteps = JsonSerializer.Deserialize<List<DevWorkflowStep>>(run.StepsJson) ?? new();
                    bool changed = false;
                    foreach (var runStep in runSteps)
                    {
                        if (!migratedSteps.TryGetValue(runStep.Id, out var migratedStep)) continue;
                        runStep.WrapPrefix = migratedStep.WrapPrefix;
                        runStep.WrapSuffix = migratedStep.WrapSuffix;
                        changed = true;
                    }
                    if (!changed) continue;
                    run.StepsJson = JsonSerializer.Serialize(runSteps);
                    db.Update(run);
                }
            }

            if (migratedProject != null)
            {
                projectId = migratedProject.Id;
                contextLength = migratedContext.Length;
                closingLength = migratedClosing.Length;
                reportText = $"{migratedProject.Name}: updated {stepCount} Wrap & Copy step(s)." +
                             $"\nProject context moved:\n{migratedContext}" +
                             $"\nPrompt closing moved:\n{migratedClosing}";
            }

            db.Insert(new DevProjectPromptMigration
            {
                Username = username,
                CompletedAt = DateTime.UtcNow,
                ProjectId = projectId,
                StepCount = stepCount,
                ContextLength = contextLength,
                ClosingLength = closingLength,
                ReportText = reportText
            });
            performed = true;
        });
        return new(performed, projectId, stepCount, contextLength, closingLength, reportText);
    }

    private static bool TryReadStoredProjectTemplate(
        string? prefix,
        IReadOnlyList<DevWorkflowProject> projects,
        out DevWorkflowProject project,
        out string context,
        out string neutralPrefix)
    {
        string stored = (prefix ?? "").ReplaceLineEndings("\n").Trim();
        foreach (var candidate in projects.Where(item => !string.IsNullOrWhiteSpace(item.Name)))
        {
            string heading = candidate.Name.Trim() + " task.";
            if (!stored.StartsWith(heading, StringComparison.OrdinalIgnoreCase)) continue;
            int instructionIndex = stored.IndexOf(
                NeutralPromptInstruction, heading.Length, StringComparison.OrdinalIgnoreCase);
            if (instructionIndex < 0) continue;

            project = candidate;
            context = stored[heading.Length..instructionIndex].Trim();
            string instructionAndAfter = stored[instructionIndex..];
            neutralPrefix = $"{ProjectNamePlaceholder} task. {ProjectContextPlaceholder} {instructionAndAfter}";
            return true;
        }

        project = null!;
        context = "";
        neutralPrefix = "";
        return false;
    }

    public async Task<List<DevWorkflowProjectMemory>> GetProjectMemoryAsync(
        string username, int projectId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowProjectMemory>()
            .Where(x => x.Username == username && x.ProjectId == projectId)
            .OrderByDescending(x => x.ShowOnHeader).ThenBy(x => x.Key).ToListAsync();
    }

    public async Task<DevWorkflowProjectMemory?> GetProjectMemoryAsync(
        string username, int projectId, string key)
    {
        await InitAsync();
        string normalizedKey = NormalizeMemoryKey(key);
        var rows = await (await _db.GetConnectionAsync()).Table<DevWorkflowProjectMemory>()
            .Where(x => x.Username == username && x.ProjectId == projectId).ToListAsync();
        return rows.FirstOrDefault(x => string.Equals(
            x.Key, normalizedKey, StringComparison.OrdinalIgnoreCase));
    }

    public async Task SetProjectMemoryAsync(
        string username, int projectId, string key, string kind, string value,
        string displayLabel = "", bool showOnHeader = false)
    {
        await MutateProjectMemoryAsync(username, projectId, key, kind, "set", value,
            displayLabel, showOnHeader);
    }

    public async Task IncrementProjectMemoryAsync(
        string username, int projectId, string key, string amount,
        string displayLabel = "", bool showOnHeader = false) =>
        await MutateProjectMemoryAsync(username, projectId, key, "number", "increment", amount,
            displayLabel, showOnHeader);

    public async Task AppendProjectMemoryLogAsync(
        string username, int projectId, string key, string text,
        string displayLabel = "", bool showOnHeader = false) =>
        await MutateProjectMemoryAsync(username, projectId, key, "log", "append log", text,
            displayLabel, showOnHeader);

    public async Task AppendProjectMemoryListAsync(
        string username, int projectId, string key, string itemsJson,
        string displayLabel = "", bool showOnHeader = false) =>
        await MutateProjectMemoryAsync(username, projectId, key, "list", "append list", itemsJson,
            displayLabel, showOnHeader);

    public async Task RemoveProjectMemoryListTitleAsync(
        string username, int projectId, string key, string title) =>
        await MutateProjectMemoryAsync(username, projectId, key, "list", "remove from list", title,
            "", false);

    public async Task ClearProjectMemoryAsync(string username, int projectId, string key) =>
        await MutateProjectMemoryAsync(username, projectId, key, "text", "clear", "", "", false);

    public async Task<DevListMemorySaveResult> SavePastedListToMemoryAsync(
        string username, int projectId, string stateKey, string mode,
        string excludeStateKey, string input, string displayLabel)
    {
        await InitAsync();
        var parsed = ParseList(input);
        string normalizedKey = NormalizeMemoryKey(stateKey);
        string normalizedMode = string.Equals(mode, "append", StringComparison.OrdinalIgnoreCase)
            ? "append"
            : "replace";
        string capturedAt = string.IsNullOrWhiteSpace(parsed.CapturedAt)
            ? DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            : parsed.CapturedAt!;
        string filteredJson = parsed.ListJson;
        int excludedCount = 0;
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var rows = db.Table<DevWorkflowProjectMemory>()
                .Where(x => x.Username == username && x.ProjectId == projectId).ToList();
            if (!string.IsNullOrWhiteSpace(excludeStateKey))
            {
                string excludeKey = NormalizeMemoryKey(excludeStateKey);
                var excluded = rows.FirstOrDefault(x => string.Equals(
                    x.Key, excludeKey, StringComparison.OrdinalIgnoreCase));
                (filteredJson, excludedCount) = FilterExternalListByTitles(
                    parsed.ListJson, excluded?.Value ?? "[]");
            }
            string value = filteredJson;
            if (normalizedMode == "append")
            {
                var existing = rows.FirstOrDefault(x => string.Equals(
                    x.Key, normalizedKey, StringComparison.OrdinalIgnoreCase));
                value = AppendListJson(existing?.Value ?? "[]", filteredJson);
            }
            ApplyMemoryOperation(db, username, projectId, normalizedKey, "list", "set",
                value, displayLabel, false);
            ApplyMemoryOperation(db, username, projectId, normalizedKey + "_captured_at",
                "text", "set", capturedAt, displayLabel + " captured at", false);
        });
        var filtered = ParseList(filteredJson);
        return new(filtered.Json, filtered.Items.Count, excludedCount, capturedAt);
    }

    public async Task<bool> AppendUniqueProjectListItemAsync(
        string username, int projectId, string key, string itemJson,
        string displayLabel, string removeButtonLabel)
    {
        await InitAsync();
        string normalizedKey = NormalizeMemoryKey(key);
        bool added = false;
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var rows = db.Table<DevWorkflowProjectMemory>()
                .Where(x => x.Username == username && x.ProjectId == projectId).ToList();
            var row = rows.FirstOrDefault(x => string.Equals(
                x.Key, normalizedKey, StringComparison.OrdinalIgnoreCase));
            var incoming = ParseList("[" + itemJson + "]");
            string title = incoming.Items[0].Title.Trim();
            var titles = ReadExternalListTitles(row?.Value ?? "[]");
            if (titles.Contains(title)) return;
            ApplyMemoryOperation(db, username, projectId, normalizedKey, "list", "append list",
                "[" + itemJson + "]", displayLabel, false);
            row = db.Table<DevWorkflowProjectMemory>().FirstOrDefault(x =>
                x.Username == username && x.ProjectId == projectId && x.Key == normalizedKey);
            if (row != null)
            {
                row.RemoveButtonLabel = removeButtonLabel;
                db.Update(row);
            }
            added = true;
        });
        return added;
    }

    public async Task<(string SourceJson, int ExcludedCount)> PrepareProjectListForPickingAsync(
        string username, int projectId, string sourceKey, string excludeKey)
    {
        var rows = await GetProjectMemoryAsync(username, projectId);
        var source = rows.FirstOrDefault(x => string.Equals(
            x.Key, NormalizeMemoryKey(sourceKey), StringComparison.OrdinalIgnoreCase));
        if (source == null || source.Kind != "list")
            throw new InvalidOperationException($"Project list '{sourceKey}' is empty or missing.");
        string json = source.Value;
        int excluded = 0;
        if (!string.IsNullOrWhiteSpace(excludeKey))
        {
            var exclude = rows.FirstOrDefault(x => string.Equals(
                x.Key, NormalizeMemoryKey(excludeKey), StringComparison.OrdinalIgnoreCase));
            (json, excluded) = FilterExternalListByTitles(json, exclude?.Value ?? "[]");
        }
        return (ParseList(json).Json, excluded);
    }

    public async Task<string> ReadBoundItemsAsync(
        string username, DevWorkflowProject project, string queryName)
    {
        var binding = await GetProjectItemSourceBindingAsync(username, project.Id) ??
                      throw new InvalidOperationException("This project has no item source. Set it in project Settings / Constraints.");
        if (!ItemSources.TryGetValue(binding.SourceKey, out var source))
            throw new InvalidOperationException("The project's item source is not available on this device.");
        if (!source.Queries.Any(query => string.Equals(query.Key, queryName, StringComparison.Ordinal)))
            throw new InvalidOperationException($"The item source does not provide query '{queryName}'.");
        var items = await source.ReadItems(
            new DevItemSourceContext(username, project), binding.ScopeKey, queryName);
        return JsonSerializer.Serialize(items.Select((item, index) => new DevWorkflowListItem(
            index + 1, item.Title, item.Group, item.Fields,
            source.Key, binding.ScopeKey, item.ItemKey)).ToList());
    }

    public async Task<string> SearchBoundItemsAsync(
        string username, DevWorkflowProject project, string searchText)
    {
        var binding = await GetProjectItemSourceBindingAsync(username, project.Id) ??
                      throw new InvalidOperationException(
                          "This project has no item source. Set it in project Settings / Constraints.");
        if (!ItemSources.TryGetValue(binding.SourceKey, out var source) ||
            source.SearchItems == null)
            throw new InvalidOperationException(
                "The project's item source does not support searching for existing items.");
        string text = (searchText ?? "").ReplaceLineEndings("\n").Trim();
        var items = await source.SearchItems(
            new DevItemSourceContext(username, project), binding.ScopeKey, text);
        return SerializeSourceItems(items, source.Key, binding.ScopeKey);
    }

    public async Task<string?> CreateBoundItemAsync(
        string username, DevWorkflowProject project, ContentPage page)
    {
        var binding = await GetProjectItemSourceBindingAsync(username, project.Id) ??
                      throw new InvalidOperationException(
                          "This project has no item source. Set it in project Settings / Constraints.");
        if (!ItemSources.TryGetValue(binding.SourceKey, out var source) ||
            source.CreateItem == null)
            throw new InvalidOperationException(
                "The project's item source does not support creating items.");
        var item = await source.CreateItem(
            new DevItemSourceContext(username, project), binding.ScopeKey, page);
        return item == null
            ? null
            : SerializeSourceItems([item], source.Key, binding.ScopeKey);
    }

    public async Task<DevWorkflowListItem> CreateBoundItemFromFieldsAsync(
        string username,
        DevWorkflowProject project,
        IReadOnlyDictionary<string, string> fields)
    {
        var binding = await GetProjectItemSourceBindingAsync(username, project.Id) ??
                      throw new InvalidOperationException(
                          "This project has no item source. Set it in project Settings / Constraints.");
        if (!ItemSources.TryGetValue(binding.SourceKey, out var source) ||
            source.CreateItemFromFields == null)
            throw new InvalidOperationException(
                "The project's item source does not support creating items from fields.");
        var normalized = fields.ToDictionary(
            pair => (pair.Key ?? "").ReplaceLineEndings("\n").Trim(),
            pair => (pair.Value ?? "").ReplaceLineEndings("\n").Trim(),
            StringComparer.OrdinalIgnoreCase);
        var item = await source.CreateItemFromFields(
            new DevItemSourceContext(username, project), binding.ScopeKey, normalized);
        return new DevWorkflowListItem(
            0, item.Title, item.Group, item.Fields,
            source.Key, binding.ScopeKey, item.ItemKey);
    }

    private static string SerializeSourceItems(
        IReadOnlyList<DevItemSourceItem> items, string sourceKey, string scopeKey) =>
        JsonSerializer.Serialize(items.Select((item, index) => new DevWorkflowListItem(
            index + 1, item.Title, item.Group, item.Fields,
            sourceKey, scopeKey, item.ItemKey)).ToList());

    public static string MergeListItems(string firstJson, string secondJson)
    {
        var first = ParseList(string.IsNullOrWhiteSpace(firstJson) ? "[]" : firstJson)
            .Items.ToList();
        var second = ParseList(string.IsNullOrWhiteSpace(secondJson) ? "[]" : secondJson)
            .Items;
        bool SameItem(DevWorkflowListItem left, DevWorkflowListItem right)
        {
            if (!string.IsNullOrWhiteSpace(left.ItemKey) &&
                !string.IsNullOrWhiteSpace(right.ItemKey))
                return string.Equals(left.SourceKey, right.SourceKey,
                           StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(left.ScopeKey, right.ScopeKey,
                           StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(left.ItemKey, right.ItemKey,
                           StringComparison.OrdinalIgnoreCase);
            return string.Equals(left.Title.Trim(), right.Title.Trim(),
                       StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(left.Group.Trim(), right.Group.Trim(),
                       StringComparison.OrdinalIgnoreCase);
        }
        foreach (var item in second)
            if (!first.Any(existing => SameItem(existing, item)))
                first.Add(item);
        return JsonSerializer.Serialize(first.Select((item, index) =>
            item with { SourceIndex = index + 1 }).ToList());
    }

    public static string LimitListItemsByFieldValue(
        string sourceJson, string fieldName, string fieldValue, int maxCount)
    {
        fieldName = (fieldName ?? "").ReplaceLineEndings("\n").Trim();
        fieldValue = (fieldValue ?? "").ReplaceLineEndings("\n").Trim();
        if (fieldName.Length == 0 && fieldValue.Length == 0 && maxCount <= 0)
            return sourceJson;
        if (fieldName.Length == 0 || fieldValue.Length == 0 || maxCount <= 0)
            throw new InvalidOperationException(
                "The item limit needs a field name, field value, and maximum greater than zero.");

        bool Matches(DevWorkflowListItem item)
        {
            if (string.Equals(fieldName, "title", StringComparison.OrdinalIgnoreCase))
                return string.Equals(item.Title.Trim(), fieldValue, StringComparison.OrdinalIgnoreCase);
            if (string.Equals(fieldName, "group", StringComparison.OrdinalIgnoreCase))
                return string.Equals(item.Group.Trim(), fieldValue, StringComparison.OrdinalIgnoreCase);
            var field = item.Fields.FirstOrDefault(pair =>
                string.Equals(pair.Key, fieldName, StringComparison.OrdinalIgnoreCase));
            if (field.Key == null) return false;
            return field.Value.Items != null
                ? field.Value.Items.Any(value => string.Equals(
                    value.Trim(), fieldValue, StringComparison.OrdinalIgnoreCase))
                : string.Equals((field.Value.Text ?? "").Trim(), fieldValue,
                    StringComparison.OrdinalIgnoreCase);
        }

        int keptMatches = 0;
        var kept = new List<DevWorkflowListItem>();
        foreach (var item in ParseList(sourceJson).Items)
        {
            bool matches = Matches(item);
            if (!matches || keptMatches < maxCount)
                kept.Add(item);
            if (matches) keptMatches++;
        }
        return JsonSerializer.Serialize(kept);
    }

    public async Task<(string SourceJson, int ExcludedCount)> ExcludeProjectListFromPickSourceAsync(
        string username, int projectId, string sourceJson, string excludeKey)
    {
        if (string.IsNullOrWhiteSpace(excludeKey)) return (sourceJson, 0);
        var excluded = await GetProjectMemoryAsync(username, projectId, excludeKey);
        var titles = ReadExternalListTitles(excluded?.Value ?? "[]");
        var items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(sourceJson) ?? [];
        var kept = items.Where(x => !titles.Contains(x.Title.Trim())).ToList();
        return (JsonSerializer.Serialize(kept), items.Count - kept.Count);
    }

    private static HashSet<string> ReadExternalListTitles(string json)
    {
        var parsed = ParseList(string.IsNullOrWhiteSpace(json) ? "[]" : json);
        return parsed.Items.Select(x => x.Title.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsItemOperation(string operation) =>
        operation.Trim().ToLowerInvariant() is "set item field" or "invoke item action";

    private async Task ApplyItemActionsAsync(
        string username, int projectId, IReadOnlyList<DevExpandedCompletionAction> actions)
    {
        var itemActions = actions.Where(action => IsItemOperation(action.Operation)).ToList();
        if (itemActions.Count == 0) return;
        if (projectId <= 0)
            throw new InvalidOperationException("Select a project before running item actions.");
        var project = (await GetProjectsAsync(username)).FirstOrDefault(item => item.Id == projectId) ??
                      throw new InvalidOperationException("The selected project no longer exists.");
        var context = new DevItemSourceContext(username, project);
        foreach (var action in itemActions)
        {
            IReadOnlyList<DevWorkflowListItem> items;
            if (!string.IsNullOrWhiteSpace(action.ItemListJson))
                items = ParseList(action.ItemListJson).Items;
            else
                items = [new DevWorkflowListItem(1, "", "",
                    new Dictionary<string, DevWorkflowListValue>(),
                    action.SourceKey, action.ScopeKey, action.ItemKey)];

            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.SourceKey) ||
                    string.IsNullOrWhiteSpace(item.ScopeKey) ||
                    string.IsNullOrWhiteSpace(item.ItemKey))
                    throw new InvalidOperationException(
                        "The item action needs items read from a registered source.");
                if (!ItemSources.TryGetValue(item.SourceKey, out var source))
                    throw new InvalidOperationException($"Item source '{item.SourceKey}' is unavailable.");
                string operation = action.Operation.Trim().ToLowerInvariant();
                if (operation == "set item field")
                {
                    if (!source.SetFieldOperations.Any(field => string.Equals(
                            field.Key, action.ItemFieldName, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException(
                            $"Item source '{source.DisplayName}' cannot set '{action.ItemFieldName}'.");
                    await source.SetField(context, item.ScopeKey, item.ItemKey,
                        action.ItemFieldName, action.Value);
                }
                else
                {
                    if (!source.Actions.Any(sourceAction => string.Equals(
                            sourceAction.Key, action.ItemActionName, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException(
                            $"Item source '{source.DisplayName}' cannot run '{action.ItemActionName}'.");
                    await source.InvokeAction(context, item.ScopeKey, item.ItemKey,
                        action.ItemActionName);
                }
            }
        }
    }

    private static (string Json, int ExcludedCount) FilterExternalListByTitles(
        string sourceJson, string excludedJson)
    {
        var excluded = ReadExternalListTitles(excludedJson);
        using var source = JsonDocument.Parse(sourceJson);
        var kept = source.RootElement.EnumerateArray().Where(item =>
        {
            if (!TryGetJsonProperty(item, "title", out var title) ||
                title.ValueKind != JsonValueKind.String) return true;
            return !excluded.Contains((title.GetString() ?? "").Trim());
        }).Select(x => x.Clone()).ToList();
        return (JsonSerializer.Serialize(kept), source.RootElement.GetArrayLength() - kept.Count);
    }

    public async Task UpdateProjectMemoryMetadataAsync(
        DevWorkflowProjectMemory memory, string displayLabel, bool showOnHeader,
        string removeButtonLabel = "", string headerTemplate = "",
        string headerVisibilityKey = "", string headerFallbackTemplate = "")
    {
        await InitAsync();
        memory.DisplayLabel = (displayLabel ?? "").ReplaceLineEndings("\n").Trim();
        memory.ShowOnHeader = showOnHeader;
        memory.RemoveButtonLabel = (removeButtonLabel ?? "").ReplaceLineEndings("\n").Trim();
        memory.HeaderTemplate = (headerTemplate ?? "").ReplaceLineEndings("\n").Trim();
        memory.HeaderVisibilityKey = (headerVisibilityKey ?? "").ReplaceLineEndings("\n").Trim();
        memory.HeaderFallbackTemplate = (headerFallbackTemplate ?? "").ReplaceLineEndings("\n").Trim();
        memory.UpdatedAt = DateTime.UtcNow;
        await (await _db.GetConnectionAsync()).UpdateAsync(memory);
    }

    private async Task MutateProjectMemoryAsync(
        string username, int projectId, string key, string kind, string operation, string value,
        string displayLabel, bool showOnHeader)
    {
        await InitAsync();
        string normalizedKey = NormalizeMemoryKey(key);
        string normalizedKind = NormalizeMemoryKind(kind);
        string normalizedValue = (value ?? "").ReplaceLineEndings("\n").Trim();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db => ApplyMemoryOperation(
            db, username, projectId, normalizedKey, normalizedKind, operation,
            normalizedValue, displayLabel, showOnHeader));
    }

    private static string NormalizeMemoryKey(string key)
    {
        string normalized = (key ?? "").ReplaceLineEndings("\n").Trim();
        if (!IsValidVariableName(normalized))
            throw new InvalidOperationException("State keys use only letters, digits and underscores.");
        return normalized;
    }

    private static string NormalizeMemoryKind(string kind)
    {
        string normalized = (kind ?? "").Trim().ToLowerInvariant();
        if (normalized is not ("text" or "number" or "list" or "log"))
            throw new InvalidOperationException("State kind must be text, number, list or log.");
        return normalized;
    }

    private static void ApplyMemoryOperation(
        SQLiteConnection db, string username, int projectId, string key, string kind,
        string operation, string value, string displayLabel, bool showOnHeader,
        string headerTemplate = "", string headerVisibilityKey = "",
        string headerFallbackTemplate = "")
    {
        var rows = db.Table<DevWorkflowProjectMemory>()
            .Where(x => x.Username == username && x.ProjectId == projectId).ToList();
        var row = rows.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
        if (row == null)
        {
            row = new DevWorkflowProjectMemory
            {
                Username = username,
                ProjectId = projectId,
                Key = key,
                Kind = kind,
                Value = kind is "list" or "log" ? "[]" : kind == "number" ? "0" : "",
                DisplayLabel = displayLabel,
                ShowOnHeader = showOnHeader,
                HeaderTemplate = headerTemplate,
                HeaderVisibilityKey = headerVisibilityKey,
                HeaderFallbackTemplate = headerFallbackTemplate,
                UpdatedAt = DateTime.UtcNow
            };
            db.Insert(row);
        }
        else if (!string.Equals(row.Kind, kind, StringComparison.OrdinalIgnoreCase) && operation != "clear")
            throw new InvalidOperationException($"State '{key}' is {row.Kind}, not {kind}.");

        switch (operation.Trim().ToLowerInvariant())
        {
            case "set":
                row.Kind = kind;
                row.Value = NormalizeMemoryValue(kind, value);
                break;
            case "increment":
                decimal current = decimal.TryParse(row.Value, NumberStyles.Number,
                    CultureInfo.InvariantCulture, out decimal parsedCurrent) ? parsedCurrent : 0;
                if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture,
                        out decimal amount))
                    throw new InvalidOperationException($"'{value}' is not a number.");
                row.Value = (current + amount).ToString("0.############################",
                    CultureInfo.InvariantCulture);
                break;
            case "append log":
                if (string.IsNullOrWhiteSpace(value))
                    throw new InvalidOperationException("A log entry cannot be empty.");
                var log = ReadLog(row.Value);
                log.Add(new DevWorkflowLogEntry { Timestamp = DateTime.UtcNow, Text = value });
                row.Value = JsonSerializer.Serialize(log);
                break;
            case "append list":
                row.Value = AppendListJson(row.Value, value);
                break;
            case "remove from list":
                row.Value = RemoveListTitle(row.Value, value);
                break;
            case "clear":
                row.Value = row.Kind is "list" or "log" ? "[]" : row.Kind == "number" ? "0" : "";
                break;
            default:
                throw new InvalidOperationException($"Unknown completion action '{operation}'.");
        }
        if (!string.IsNullOrWhiteSpace(displayLabel)) row.DisplayLabel = displayLabel.Trim();
        if (showOnHeader) row.ShowOnHeader = true;
        if (!string.IsNullOrWhiteSpace(headerTemplate)) row.HeaderTemplate = headerTemplate;
        if (!string.IsNullOrWhiteSpace(headerVisibilityKey))
            row.HeaderVisibilityKey = headerVisibilityKey;
        if (!string.IsNullOrWhiteSpace(headerFallbackTemplate))
            row.HeaderFallbackTemplate = headerFallbackTemplate;
        row.UpdatedAt = DateTime.UtcNow;
        db.Update(row);
    }

    private static string NormalizeMemoryValue(string kind, string value) => kind switch
    {
        "number" => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture,
            out decimal number)
            ? number.ToString("0.############################", CultureInfo.InvariantCulture)
            : throw new InvalidOperationException($"'{value}' is not a number."),
        "list" => NormalizeListJson(value),
        "log" => JsonSerializer.Serialize(ReadLog(value)),
        _ => value
    };

    private static List<DevWorkflowLogEntry> ReadLog(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<DevWorkflowLogEntry>>(json) ?? []; }
        catch (JsonException) { throw new InvalidOperationException("Stored log data is invalid."); }
    }

    private static string NormalizeListJson(string json)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("List state must be a JSON array.");
        string normalized = document.RootElement.GetRawText();
        ParseList(normalized);
        return normalized;
    }

    private static string AppendListJson(string existingJson, string itemsJson)
    {
        using var existing = JsonDocument.Parse(string.IsNullOrWhiteSpace(existingJson) ? "[]" : existingJson);
        using var added = JsonDocument.Parse(itemsJson);
        var items = existing.RootElement.EnumerateArray().Select(x => x.Clone()).ToList();
        if (added.RootElement.ValueKind == JsonValueKind.Array)
            items.AddRange(added.RootElement.EnumerateArray().Select(x => x.Clone()));
        else if (added.RootElement.ValueKind == JsonValueKind.Object)
            items.Add(added.RootElement.Clone());
        else
            throw new InvalidOperationException("Append to list needs a JSON item or array.");
        string combined = JsonSerializer.Serialize(items);
        ParseList(combined);
        return combined;
    }

    private static string RemoveListTitle(string existingJson, string title)
    {
        using var existing = JsonDocument.Parse(string.IsNullOrWhiteSpace(existingJson) ? "[]" : existingJson);
        string match = (title ?? "").Trim();
        var items = existing.RootElement.EnumerateArray()
            .Where(item => !TryGetJsonProperty(item, "title", out var property) ||
                           property.ValueKind != JsonValueKind.String ||
                           !string.Equals(property.GetString()?.Trim(), match,
                               StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Clone()).ToList();
        return JsonSerializer.Serialize(items);
    }

    public static string FormatProjectMemory(DevWorkflowProjectMemory memory, int? logLimit = null)
    {
        if (memory.Kind == "log")
        {
            var entries = ReadLog(memory.Value).OrderByDescending(x => x.Timestamp);
            if (logLimit is > 0) entries = entries.Take(logLimit.Value).OrderByDescending(x => x.Timestamp);
            return string.Join("\n", entries.Select(x =>
                $"{x.Timestamp.ToLocalTime():yyyy-MM-dd} — {x.Text}"));
        }
        if (memory.Kind == "list")
        {
            var parsed = ParseList(memory.Value);
            return string.Join("\n\n", parsed.Items.Select(FormatPickedItem));
        }
        return memory.Value ?? "";
    }

    public async Task<DevTemplateExpansionResult> ExpandProjectTemplateAsync(
        string username, string? template, DevWorkflowProject? project,
        IReadOnlyDictionary<string, string>? outputs = null, string? input = null,
        IReadOnlyDictionary<string, string>? context = null)
    {
        string expanded = (template ?? "").ReplaceLineEndings("\n");
        expanded = expanded.Replace("{input}", (input ?? "").ReplaceLineEndings("\n"),
            StringComparison.OrdinalIgnoreCase);
        if (context != null)
            foreach (var pair in context)
                expanded = expanded.Replace("{" + pair.Key + "}",
                    (pair.Value ?? "").ReplaceLineEndings("\n"),
                    StringComparison.OrdinalIgnoreCase);
        expanded = ReplaceProjectPlaceholder(expanded, ProjectNamePlaceholder, project?.Name ?? "");
        expanded = ReplaceProjectPlaceholder(expanded, ProjectContextPlaceholder, project?.ProjectContext ?? "");
        expanded = ReplaceProjectPlaceholder(expanded, ProjectClosingPlaceholder, project?.PromptClosing ?? "");
        string constraints = "";
        if (project != null)
        {
            var applied = await GetAppliedConstraintsAsync(username, project.Id);
            if (applied.Count > 0)
                constraints = ProjectConstraintsHeading + "\n" +
                    string.Join("\n", applied.Select(x => x.Text));
        }
        expanded = ReplaceProjectPlaceholder(expanded, ProjectConstraintsPlaceholder, constraints);

        var stateRows = project == null
            ? []
            : await GetProjectMemoryAsync(username, project.Id);
        var stateByKey = stateRows.ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);
        var logMatches = Regex.Matches(
                expanded, @"\{logs:([A-Za-z0-9_,]+)(?::([0-9]+))?\}", RegexOptions.IgnoreCase)
            .Cast<Match>().ToList();
        foreach (var match in logMatches)
        {
            var merged = new List<(DateTime Timestamp, int Sequence, string Label, string Text)>();
            int sequence = 0;
            foreach (string key in match.Groups[1].Value.Split(',',
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!stateByKey.TryGetValue(key, out var memory) || memory.Kind != "log") continue;
                string label = string.IsNullOrWhiteSpace(memory.DisplayLabel)
                    ? memory.Key
                    : memory.DisplayLabel;
                foreach (var entry in ReadLog(memory.Value))
                    merged.Add((entry.Timestamp, sequence++, label, entry.Text));
            }
            var ordered = merged.OrderByDescending(entry => entry.Timestamp)
                .ThenBy(entry => entry.Sequence);
            if (match.Groups[2].Success &&
                int.TryParse(match.Groups[2].Value, out int logLimit) && logLimit > 0)
                ordered = ordered.Take(logLimit).OrderByDescending(entry => entry.Timestamp)
                    .ThenBy(entry => entry.Sequence);
            string text = string.Join("\n", ordered.SelectMany(entry =>
                (entry.Text ?? "").ReplaceLineEndings("\n").Split('\n')
                    .Select(line =>
                        $"{entry.Timestamp.ToLocalTime():yyyy-MM-dd} — [{entry.Label}] {line}")));
            expanded = expanded.Replace(match.Value, text, StringComparison.OrdinalIgnoreCase);
        }
        var stateMatches = Regex.Matches(
                expanded, @"\{state\.([A-Za-z0-9_]+)(?::([0-9]+))?\}", RegexOptions.IgnoreCase)
            .Cast<Match>().ToList();
        var missingStateTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in stateMatches)
        {
            string key = match.Groups[1].Value;
            int? limit = match.Groups[2].Success && int.TryParse(match.Groups[2].Value, out int parsedLimit)
                ? parsedLimit
                : null;
            if (!stateByKey.TryGetValue(key, out var state) || string.IsNullOrWhiteSpace(state.Value))
            {
                missingStateTokens.Add(match.Value);
                continue;
            }
            expanded = expanded.Replace(match.Value, FormatProjectMemory(state, limit),
                StringComparison.OrdinalIgnoreCase);
        }
        if (missingStateTokens.Count > 0)
        {
            var lines = expanded.Split('\n')
                .Where(line => !missingStateTokens.Any(token =>
                    line.Contains(token, StringComparison.OrdinalIgnoreCase)));
            expanded = string.Join("\n", lines);
        }

        var requestedNames = Regex.Matches(expanded, @"\{var\.([A-Za-z0-9_]+)\}", RegexOptions.IgnoreCase)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var missing = new List<string>();
        if (requestedNames.Count > 0)
        {
            var definitions = await GetVariableDefinitionsAsync(username, includeArchived: false);
            var values = project == null
                ? new Dictionary<int, string>()
                : await GetProjectVariableValuesAsync(username, project.Id);
            foreach (string name in requestedNames)
            {
                var definition = definitions.FirstOrDefault(x =>
                    string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                string value = definition != null && values.TryGetValue(definition.Id, out string? saved)
                    ? (saved ?? "").ReplaceLineEndings("\n").Trim()
                    : "";
                if (definition == null || value.Length == 0)
                {
                    missing.Add(name);
                    continue;
                }
                expanded = expanded.Replace($"{{var.{name}}}", value, StringComparison.OrdinalIgnoreCase);
            }
        }
        var missingOutputs = new List<string>();
        var requestedOutputs = Regex.Matches(
                expanded,
                @"\{output\.([A-Za-z0-9_.]+)(:json(?::exclude=([A-Za-z0-9_.]+))?)?\}",
                RegexOptions.IgnoreCase)
            .Cast<Match>()
            .GroupBy(match => match.Value, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        foreach (var match in requestedOutputs)
        {
            string name = match.Groups[1].Value;
            bool jsonModifier = match.Groups[2].Success;
            string OutputValue(string outputName, bool preferPickedList)
            {
                var pair = outputs?.FirstOrDefault(x => string.Equals(
                    x.Key, outputName, StringComparison.OrdinalIgnoreCase));
                string found = pair?.Value ?? "";
                if (!preferPickedList || outputs == null) return found;
                string pickedListKey = "__picked_current_" + outputName.ToLowerInvariant();
                var pickedList = outputs.FirstOrDefault(x => string.Equals(
                    x.Key, pickedListKey, StringComparison.OrdinalIgnoreCase));
                return string.IsNullOrWhiteSpace(pickedList.Value)
                    ? found
                    : pickedList.Value;
            }
            string value = OutputValue(name, jsonModifier);
            if (value.Length == 0)
            {
                missingOutputs.Add(name);
                continue;
            }
            if (jsonModifier)
            {
                string excludeName = match.Groups[3].Value;
                string excludeValue = "";
                if (excludeName.Length > 0)
                {
                    excludeValue = OutputValue(excludeName, preferPickedList: true);
                    if (excludeValue.Length == 0)
                    {
                        missingOutputs.Add(excludeName);
                        continue;
                    }
                }
                value = CompactListOutputJson(value, excludeValue);
            }
            expanded = expanded.Replace(match.Value, value, StringComparison.OrdinalIgnoreCase);
        }
        return new(expanded.Trim(), missing, missingOutputs);
    }

    private static string CompactListOutputJson(string value, string excludedValue = "")
    {
        DevWorkflowListParseResult parsed;
        try { parsed = ParseList(value); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidOperationException("The :json output modifier requires a list output.", ex);
        }
        var excludedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(excludedValue))
        {
            try
            {
                excludedKeys.UnionWith(ParseList(excludedValue).Items
                    .Select(item => item.ItemKey)
                    .Where(key => !string.IsNullOrWhiteSpace(key)));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new InvalidOperationException(
                    "The :json:exclude output modifier requires another list output.", ex);
            }
        }
        var result = parsed.Items
            .Where(item => string.IsNullOrWhiteSpace(item.ItemKey) ||
                           !excludedKeys.Contains(item.ItemKey))
            .Select(item =>
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["item_key"] = item.ItemKey,
                ["title"] = item.Title
            };
            foreach (var field in item.Fields)
                values[field.Key] = field.Value.Items ?? (object?)field.Value.Text ?? "";
            return values;
        }).ToList();
        return JsonSerializer.Serialize(result);
    }

    public async Task<DevTemplateExpansionResult>
        ExpandProjectTemplateOmittingMissingOutputLinesAsync(
            string username, string? template, DevWorkflowProject? project,
            IReadOnlyDictionary<string, string>? outputs = null)
    {
        var expansion = await ExpandProjectTemplateAsync(
            username, template, project, outputs);
        if (expansion.MissingOutputs.Count == 0) return expansion;

        var missing = expansion.MissingOutputs.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lines = expansion.Text.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !Regex.Matches(
                    line,
                    @"\{output\.([A-Za-z0-9_]+)\}",
                    RegexOptions.IgnoreCase)
                .Any(match => missing.Contains(match.Groups[1].Value)))
            .ToList();
        string cleaned = Regex.Replace(string.Join("\n", lines), @"\n{3,}", "\n\n").Trim();
        return expansion with { Text = cleaned };
    }

    public static DevWorkflowListParseResult ParseList(string input)
    {
        string normalized = (input ?? "").ReplaceLineEndings("\n").Trim();
        var fenced = Regex.Match(normalized,
            @"```json\s*(?<json>[\s\S]*?)```", RegexOptions.IgnoreCase);
        string json = fenced.Success ? fenced.Groups["json"].Value.Trim() : normalized;
        if (json.Length == 0) throw new InvalidOperationException("Paste a JSON list first.");

        using var document = JsonDocument.Parse(json);
        JsonElement array;
        string? capturedAt = null;
        if (document.RootElement.ValueKind == JsonValueKind.Array)
            array = document.RootElement;
        else if (document.RootElement.ValueKind == JsonValueKind.Object &&
                 TryGetJsonProperty(document.RootElement, "items", out var itemsProperty) &&
                 itemsProperty.ValueKind == JsonValueKind.Array)
            array = itemsProperty;
        else
            throw new InvalidOperationException("Expected a bare JSON array or an object containing an items array.");
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            TryGetJsonProperty(document.RootElement, "capturedAt", out var capturedProperty) &&
            capturedProperty.ValueKind == JsonValueKind.String)
            capturedAt = capturedProperty.GetString()?.Trim();
        string listJson = array.GetRawText();

        var items = new List<DevWorkflowListItem>();
        int sourceIndex = 0;
        foreach (var element in array.EnumerateArray())
        {
            sourceIndex++;
            if (element.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException($"Item {sourceIndex} must be a JSON object.");
            if (!TryGetJsonProperty(element, "title", out var titleProperty) ||
                titleProperty.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(titleProperty.GetString()))
                throw new InvalidOperationException($"Item {sourceIndex} needs a non-empty title.");
            string group = "";
            if (TryGetJsonProperty(element, "group", out var groupProperty))
            {
                if (groupProperty.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException($"Item {sourceIndex} group must be a string.");
                group = groupProperty.GetString()?.Trim() ?? "";
            }
            string sourceKey = ReadItemMetadata(element, "_source_key");
            string scopeKey = ReadItemMetadata(element, "_scope_key");
            string itemKey = ReadItemMetadata(element, "_item_key");
            var fields = new Dictionary<string, DevWorkflowListValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals("title", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("group", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("_source_key", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("_scope_key", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("_item_key", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("sourceKey", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("scopeKey", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("itemKey", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("sourceIndex", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("fields", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (property.Value.ValueKind == JsonValueKind.String)
                    fields[property.Name] = new(property.Value.GetString() ?? "", null);
                else if (property.Value.ValueKind == JsonValueKind.Array)
                {
                    var values = new List<string>();
                    foreach (var value in property.Value.EnumerateArray())
                    {
                        if (value.ValueKind != JsonValueKind.String)
                            throw new InvalidOperationException(
                                $"Item {sourceIndex} field '{property.Name}' must contain only strings.");
                        values.Add(value.GetString() ?? "");
                    }
                    fields[property.Name] = new(null, values);
                }
                else
                    throw new InvalidOperationException(
                        $"Item {sourceIndex} field '{property.Name}' must be a string or an array of strings.");
            }
            if (TryGetJsonProperty(element, "fields", out var nestedFields) &&
                nestedFields.ValueKind == JsonValueKind.Object)
                foreach (var property in nestedFields.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Object &&
                        TryGetJsonProperty(property.Value, "text", out var textValue) &&
                        textValue.ValueKind == JsonValueKind.String)
                        fields[property.Name] = new(textValue.GetString() ?? "", null);
                    else if (property.Value.ValueKind == JsonValueKind.Object &&
                             TryGetJsonProperty(property.Value, "items", out var itemValues) &&
                             itemValues.ValueKind == JsonValueKind.Array)
                        fields[property.Name] = new(null, itemValues.EnumerateArray()
                            .Select(value => value.GetString() ?? "").ToList());
                }
            items.Add(new(sourceIndex, titleProperty.GetString()!.Trim(), group, fields,
                sourceKey, scopeKey, itemKey));
        }
        var counts = items.GroupBy(x => string.IsNullOrWhiteSpace(x.Group) ? "(no group)" : x.Group,
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        return new(JsonSerializer.Serialize(items), listJson, capturedAt, items, counts);
    }

    private static string ReadItemMetadata(JsonElement element, string snakeName)
    {
        if (TryGetJsonProperty(element, snakeName, out var value) && value.ValueKind == JsonValueKind.String)
            return value.GetString()?.Trim() ?? "";
        string camelName = snakeName switch
        {
            "_source_key" => "sourceKey",
            "_scope_key" => "scopeKey",
            "_item_key" => "itemKey",
            _ => snakeName
        };
        return TryGetJsonProperty(element, camelName, out value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? ""
            : "";
    }

    public static List<DevWorkflowPasteSection> ReadPasteSections(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try
        {
            return JsonSerializer.Deserialize<List<DevWorkflowPasteSection>>(json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public static List<DevWorkflowJsonFieldMapping> ReadJsonFieldMappings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<DevWorkflowJsonFieldMapping>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static Dictionary<string, string> ParseJsonObject(
        string input, IReadOnlyList<DevWorkflowJsonFieldMapping> mappings, string outputName)
    {
        string normalized = (input ?? "").ReplaceLineEndings("\n").Trim();
        var fence = Regex.Match(normalized,
            @"```(?:json)?\s*(?<json>[\s\S]*?)```", RegexOptions.IgnoreCase);
        string json = fence.Success ? fence.Groups["json"].Value.Trim() : normalized;
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Expected a JSON object.");
        var outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [outputName + "_json"] = document.RootElement.GetRawText()
        };
        foreach (var mapping in mappings)
        {
            string path = (mapping.Path ?? "").ReplaceLineEndings("\n").Trim();
            string mappedOutput = (mapping.OutputName ?? "").ReplaceLineEndings("\n").Trim();
            if (path.Length == 0 || !IsValidVariableName(mappedOutput))
                throw new InvalidOperationException("Each JSON mapping needs a property path and a valid output name.");
            bool found = TryReadJsonPath(document.RootElement, path, out var value);
            string text = found ? JsonValueText(value) : "";
            if (mapping.Required && text.Length == 0)
                throw new InvalidOperationException($"Required JSON field '{path}' is missing or empty.");
            if (text.Length > 0 && !string.IsNullOrWhiteSpace(mapping.AllowedValues))
            {
                var allowed = mapping.AllowedValues.ReplaceLineEndings("\n")
                    .Split([',', '\n', '|'], StringSplitOptions.RemoveEmptyEntries |
                                             StringSplitOptions.TrimEntries);
                string? canonical = allowed.FirstOrDefault(candidate =>
                    string.Equals(candidate, text, StringComparison.OrdinalIgnoreCase));
                if (canonical == null)
                    throw new InvalidOperationException(
                        $"JSON field '{path}' must be one of: {string.Join(", ", allowed)}.");
                text = canonical;
            }
            outputs[mappedOutput] = text;
        }
        return outputs;
    }

    private static bool TryReadJsonPath(JsonElement root, string path, out JsonElement value)
    {
        value = root;
        foreach (string segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries |
                                                     StringSplitOptions.TrimEntries))
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                var property = value.EnumerateObject().FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, segment, StringComparison.OrdinalIgnoreCase));
                if (property.Name == null) return false;
                value = property.Value;
            }
            else if (value.ValueKind == JsonValueKind.Array &&
                     int.TryParse(segment, out int index) && index >= 0 && index < value.GetArrayLength())
                value = value[index];
            else return false;
        }
        return true;
    }

    private static string JsonValueText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()?.Trim() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => value.GetRawText(),
        _ => value.GetRawText()
    };

    public static string WritePasteSections(IEnumerable<DevWorkflowPasteSection> sections) =>
        JsonSerializer.Serialize(sections.Select(section => new DevWorkflowPasteSection
        {
            Label = (section.Label ?? "").ReplaceLineEndings("\n").Trim(),
            OutputName = (section.OutputName ?? "").ReplaceLineEndings("\n").Trim(),
            Required = section.Required
        }).ToList());

    public static IReadOnlyDictionary<string, string> ParseSections(
        string input, IReadOnlyList<DevWorkflowPasteSection> sections)
    {
        string normalized = (input ?? "").ReplaceLineEndings("\n");
        if (sections.Count == 0)
            throw new InvalidOperationException("No sections are configured.");

        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in sections)
        {
            string label = (section.Label ?? "").ReplaceLineEndings("\n").Trim();
            string output = (section.OutputName ?? "").ReplaceLineEndings("\n").Trim();
            if (label.Length == 0)
                throw new InvalidOperationException("Every section needs a label.");
            if (!labels.Add(label))
                throw new InvalidOperationException($"Section label '{label}' is configured more than once.");
            if (!IsValidVariableName(output))
                throw new InvalidOperationException($"Section '{label}' needs a valid output name.");
            if (!outputs.Add(output))
                throw new InvalidOperationException($"Output name '{output}' is configured more than once.");
        }

        var markers = new List<(DevWorkflowPasteSection Section, Match Match)>();
        foreach (var section in sections)
        {
            string label = section.Label.ReplaceLineEndings("\n").Trim();
            string labelPattern = string.Join(@"\s+", label
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(Regex.Escape));
            var match = Regex.Match(
                normalized,
                $@"(?im)^[ \t]*{labelPattern}[ \t]*:[ \t]*(?<inline>[^\n]*)$",
                RegexOptions.CultureInvariant);
            if (match.Success) markers.Add((section, match));
        }
        markers.Sort((left, right) => left.Match.Index.CompareTo(right.Match.Index));

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in sections)
        {
            var marker = markers.FirstOrDefault(item => ReferenceEquals(item.Section, section));
            if (marker.Match == null)
            {
                if (section.Required)
                    throw new InvalidOperationException($"Required section '{section.Label}' is missing.");
                values[section.OutputName] = "";
                continue;
            }

            string inline = marker.Match.Groups["inline"].Value;
            int start = inline.Length > 0
                ? marker.Match.Groups["inline"].Index
                : marker.Match.Index + marker.Match.Length;
            int end = markers
                .Where(item => item.Match.Index > marker.Match.Index)
                .Select(item => item.Match.Index)
                .DefaultIfEmpty(normalized.Length)
                .Min();
            string value = normalized[start..end].Trim();
            if (section.Required && value.Length == 0)
                throw new InvalidOperationException($"Required section '{section.Label}' is empty.");
            values[section.OutputName] = value;
        }
        return values;
    }

    public static DevWorkflowPickResult PickListItems(
        string sourceJson, string? pickedIndexesJson, int requestedCount,
        IReadOnlyList<string> includedGroups)
    {
        var items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(sourceJson) ??
            throw new InvalidOperationException("The source output is not a saved list.");
        var alreadyPicked = string.IsNullOrWhiteSpace(pickedIndexesJson)
            ? new HashSet<int>()
            : (JsonSerializer.Deserialize<List<int>>(pickedIndexesJson) ?? new()).ToHashSet();
        var allowedGroups = includedGroups.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim()).ToList();
        var candidates = items.Where(item => !alreadyPicked.Contains(item.SourceIndex) &&
            (allowedGroups.Count == 0 || allowedGroups.Contains(item.Group,
                StringComparer.OrdinalIgnoreCase))).ToList();
        int target = Math.Min(Math.Max(1, requestedCount), candidates.Count);
        var picks = new List<DevWorkflowListItem>();
        var groupOrder = allowedGroups.Count > 0
            ? allowedGroups
            : candidates.Select(x => x.Group).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string group in groupOrder)
        {
            if (picks.Count >= target) break;
            var groupCandidates = candidates.Where(x =>
                    string.Equals(x.Group, group, StringComparison.OrdinalIgnoreCase) &&
                    !picks.Contains(x))
                .OrderBy(_ => Random.Shared.Next()).ToList();
            if (groupCandidates.Count > 0) picks.Add(groupCandidates[0]);
        }
        foreach (var item in candidates.Where(x => !picks.Contains(x))
                     .OrderBy(_ => Random.Shared.Next()))
        {
            if (picks.Count >= target) break;
            picks.Add(item);
        }
        picks = picks.OrderBy(_ => Random.Shared.Next()).ToList();
        foreach (var item in picks) alreadyPicked.Add(item.SourceIndex);
        string text = string.Join("\n\n", picks.Select(FormatPickedItem));
        var counts = picks.GroupBy(x => string.IsNullOrWhiteSpace(x.Group) ? "(no group)" : x.Group,
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        return new(text, WriteExternalListJson(picks), JsonSerializer.Serialize(alreadyPicked.OrderBy(x => x)),
            requestedCount, picks.Count, candidates.Count, counts);
    }

    public static IReadOnlyList<DevWorkflowListItem> EligibleListItems(
        string sourceJson, string? pickedIndexesJson, IReadOnlyList<string> includedGroups)
    {
        var items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(sourceJson) ?? [];
        var picked = string.IsNullOrWhiteSpace(pickedIndexesJson)
            ? new HashSet<int>()
            : (JsonSerializer.Deserialize<List<int>>(pickedIndexesJson) ?? []).ToHashSet();
        var groups = includedGroups.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        return items.Where(x => !picked.Contains(x.SourceIndex) &&
            (groups.Count == 0 || groups.Contains(x.Group, StringComparer.OrdinalIgnoreCase))).ToList();
    }

    public static string FilterListItems(string sourceJson, string fieldName, string filterMode)
    {
        string normalizedField = (fieldName ?? "").ReplaceLineEndings("\n").Trim();
        string normalizedMode = (filterMode ?? "").ReplaceLineEndings("\n").Trim().ToLowerInvariant();
        if (normalizedField.Length == 0 || normalizedMode.Length == 0) return sourceJson;
        if (normalizedMode is not ("empty" or "not empty"))
            throw new InvalidOperationException("Item filter mode must be empty or not empty.");
        var items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(sourceJson) ?? [];
        bool HasValue(DevWorkflowListItem item)
        {
            string value = normalizedField.Equals("title", StringComparison.OrdinalIgnoreCase)
                ? item.Title
                : normalizedField.Equals("group", StringComparison.OrdinalIgnoreCase)
                    ? item.Group
                    : item.Fields.FirstOrDefault(pair => string.Equals(
                        pair.Key, normalizedField, StringComparison.OrdinalIgnoreCase)).Value is { } field
                        ? field.Items == null ? field.Text ?? "" : string.Join("\n", field.Items)
                        : "";
            return !string.IsNullOrWhiteSpace(value);
        }
        return JsonSerializer.Serialize(items.Where(item =>
            normalizedMode == "empty" ? !HasValue(item) : HasValue(item)).ToList());
    }

    public static DevWorkflowPickResult PickSelectedListItems(
        string sourceJson, string? pickedIndexesJson, IReadOnlyList<int> sourceIndexes)
    {
        var items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(sourceJson) ?? [];
        var selected = items.Where(x => sourceIndexes.Contains(x.SourceIndex)).ToList();
        var picked = string.IsNullOrWhiteSpace(pickedIndexesJson)
            ? new HashSet<int>()
            : (JsonSerializer.Deserialize<List<int>>(pickedIndexesJson) ?? []).ToHashSet();
        foreach (var item in selected) picked.Add(item.SourceIndex);
        var counts = selected.GroupBy(x => string.IsNullOrWhiteSpace(x.Group) ? "(no group)" : x.Group,
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        return new(string.Join("\n\n", selected.Select(FormatPickedItem)),
            WriteExternalListJson(selected), JsonSerializer.Serialize(picked.OrderBy(x => x)),
            sourceIndexes.Count, selected.Count, selected.Count, counts);
    }

    private static string WriteExternalListJson(IEnumerable<DevWorkflowListItem> items) =>
        JsonSerializer.Serialize(items.Select(item =>
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["title"] = item.Title
            };
            if (!string.IsNullOrWhiteSpace(item.Group)) values["group"] = item.Group;
            if (!string.IsNullOrWhiteSpace(item.SourceKey)) values["_source_key"] = item.SourceKey;
            if (!string.IsNullOrWhiteSpace(item.ScopeKey)) values["_scope_key"] = item.ScopeKey;
            if (!string.IsNullOrWhiteSpace(item.ItemKey)) values["_item_key"] = item.ItemKey;
            foreach (var field in item.Fields)
                values[field.Key] = field.Value.Items ?? (object?)field.Value.Text ?? "";
            return values;
        }).ToList());

    public static string FormatExternalList(string json)
    {
        var parsed = ParseList(string.IsNullOrWhiteSpace(json) ? "[]" : json);
        return string.Join("\n\n", parsed.Items.Select(FormatPickedItem));
    }

    public static string RemoveExternalListTitle(string json, string title) =>
        RemoveListTitle(json, title);

    public static string CombineExternalLists(string firstJson, string secondJson)
    {
        using var first = JsonDocument.Parse(string.IsNullOrWhiteSpace(firstJson) ? "[]" : firstJson);
        using var second = JsonDocument.Parse(string.IsNullOrWhiteSpace(secondJson) ? "[]" : secondJson);
        var items = first.RootElement.EnumerateArray().Select(x => x.Clone())
            .Concat(second.RootElement.EnumerateArray().Select(x => x.Clone())).ToList();
        return JsonSerializer.Serialize(items);
    }

    public static string ExcludeExternalTitlesFromPickSource(
        string sourceJson, string externalItemsJson)
    {
        var titles = ReadExternalListTitles(externalItemsJson);
        var items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(sourceJson) ?? [];
        return JsonSerializer.Serialize(items.Where(x => !titles.Contains(x.Title.Trim())).ToList());
    }

    private static string FormatPickedItem(DevWorkflowListItem item)
    {
        var body = new System.Text.StringBuilder(item.Title);
        if (item.Fields.TryGetValue("steps", out var steps))
        {
            var values = steps.Items?.Where(x => !string.IsNullOrWhiteSpace(x)).ToList() ??
                (string.IsNullOrWhiteSpace(steps.Text)
                    ? new List<string>()
                    : new List<string> { steps.Text! });
            if (values.Count > 0)
            {
                body.AppendLine();
                body.AppendLine();
                body.Append("Steps to reproduce: ");
                body.Append(values[0]);
                foreach (string value in values.Skip(1)) body.Append("\n  - " + value);
            }
        }
        if (item.Fields.TryGetValue("detail", out var detail) &&
            !string.IsNullOrWhiteSpace(detail.Text))
        {
            body.AppendLine();
            body.AppendLine();
            body.Append(detail.Text);
        }
        if (item.Fields.TryGetValue("url", out var url) &&
            !string.IsNullOrWhiteSpace(url.Text))
        {
            body.AppendLine();
            body.Append("URL: ");
            body.Append(url.Text);
        }
        foreach (var field in item.Fields.Where(x =>
                     !x.Key.Equals("steps", StringComparison.OrdinalIgnoreCase) &&
                     !x.Key.Equals("detail", StringComparison.OrdinalIgnoreCase) &&
                     !x.Key.Equals("url", StringComparison.OrdinalIgnoreCase)))
        {
            string value = field.Value.Items != null
                ? string.Join(" | ", field.Value.Items)
                : field.Value.Text ?? "";
            if (value.Length > 0)
            {
                body.AppendLine();
                body.AppendLine();
                body.Append(field.Key + ": " + value);
            }
        }
        string groupPrefix = string.IsNullOrWhiteSpace(item.Group)
            ? ""
            : $"[{item.Group.ToUpperInvariant()}] ";
        return groupPrefix + body.ToString().Trim();
    }

    private static bool TryGetJsonProperty(
        JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }

    private static string ReplaceProjectPlaceholder(string text, string placeholder, string value)
    {
        string normalizedValue = (value ?? "").ReplaceLineEndings("\n").Trim();
        if (normalizedValue.Length > 0)
            return text.Replace(placeholder, normalizedValue, StringComparison.OrdinalIgnoreCase);

        var lines = text.Split('\n');
        var result = new List<string>(lines.Length);
        foreach (string line in lines)
        {
            if (string.Equals(line.Trim(), placeholder, StringComparison.OrdinalIgnoreCase)) continue;
            string cleaned = line
                .Replace(" " + placeholder, "", StringComparison.OrdinalIgnoreCase)
                .Replace("\t" + placeholder, "", StringComparison.OrdinalIgnoreCase)
                .Replace(placeholder + " ", "", StringComparison.OrdinalIgnoreCase)
                .Replace(placeholder + "\t", "", StringComparison.OrdinalIgnoreCase)
                .Replace(placeholder, "", StringComparison.OrdinalIgnoreCase);
            result.Add(cleaned);
        }
        string joined = string.Join("\n", result);
        while (joined.Contains("\n\n\n", StringComparison.Ordinal))
            joined = joined.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        return joined;
    }

    public static bool IsValidVariableName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && Regex.IsMatch(name.Trim(), "^[A-Za-z0-9_]+$");

    public async Task<List<DevWorkflowVariableDefinition>> GetVariableDefinitionsAsync(
        string username, bool includeArchived = false)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var all = await conn.Table<DevWorkflowVariableDefinition>()
            .Where(x => x.Username == username).OrderBy(x => x.Id).ToListAsync();
        return includeArchived ? all : all.Where(x => x.IsArchived != true).ToList();
    }

    public async Task<List<DevWorkflowVariableDefinition>> GetArchivedVariableDefinitionsAsync(
        string username)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowVariableDefinition>()
            .Where(x => x.Username == username && x.IsArchived == true)
            .OrderBy(x => x.Id).ToListAsync();
    }

    public async Task<DevWorkflowVariableDefinition> AddVariableDefinitionAsync(
        string username, string name, string description)
    {
        await InitAsync();
        name = name.Trim();
        if (!IsValidVariableName(name))
            throw new InvalidOperationException("Variable names may contain only letters, digits and underscores.");
        var conn = await _db.GetConnectionAsync();
        var existing = (await conn.Table<DevWorkflowVariableDefinition>()
                .Where(x => x.Username == username).ToListAsync())
            .FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            throw new InvalidOperationException(existing.IsArchived == true
                ? $"{name} already exists in Archived — restore it instead."
                : $"A variable named {name} already exists.");
        var definition = new DevWorkflowVariableDefinition
        {
            Username = username,
            Name = name,
            Description = (description ?? "").ReplaceLineEndings("\n").Trim(),
            IsArchived = false
        };
        await conn.InsertAsync(definition);
        return definition;
    }

    public async Task RenameVariableDefinitionAsync(
        DevWorkflowVariableDefinition definition, string name, string description)
    {
        await InitAsync();
        name = name.Trim();
        if (!IsValidVariableName(name))
            throw new InvalidOperationException("Variable names may contain only letters, digits and underscores.");
        var conn = await _db.GetConnectionAsync();
        string definitionUsername = definition.Username;
        int definitionId = definition.Id;
        var duplicate = (await conn.Table<DevWorkflowVariableDefinition>()
                .Where(x => x.Username == definitionUsername).ToListAsync())
            .FirstOrDefault(x => x.Id != definitionId &&
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (duplicate != null)
            throw new InvalidOperationException($"A variable named {name} already exists.");

        string oldPlaceholder = $"{{var.{definition.Name}}}";
        string newPlaceholder = $"{{var.{name}}}";
        await conn.RunInTransactionAsync(db =>
        {
            var steps = db.Table<DevWorkflowStep>()
                .Where(x => x.Username == definitionUsername).ToList();
            foreach (var step in steps)
            {
                step.Text = (step.Text ?? "").Replace(oldPlaceholder, newPlaceholder,
                    StringComparison.OrdinalIgnoreCase);
                step.WrapPrefix = (step.WrapPrefix ?? "").Replace(oldPlaceholder, newPlaceholder,
                    StringComparison.OrdinalIgnoreCase);
                step.WrapSuffix = (step.WrapSuffix ?? "").Replace(oldPlaceholder, newPlaceholder,
                    StringComparison.OrdinalIgnoreCase);
                db.Update(step);
            }
            var activeRuns = db.Table<DevWorkflowRun>()
                .Where(x => x.Username == definitionUsername && x.Ended == null).ToList();
            foreach (var run in activeRuns)
            {
                var runSteps = JsonSerializer.Deserialize<List<DevWorkflowStep>>(run.StepsJson) ?? new();
                bool changed = false;
                foreach (var step in runSteps)
                {
                    string text = (step.Text ?? "").Replace(oldPlaceholder, newPlaceholder,
                        StringComparison.OrdinalIgnoreCase);
                    string prefix = (step.WrapPrefix ?? "").Replace(oldPlaceholder, newPlaceholder,
                        StringComparison.OrdinalIgnoreCase);
                    string suffix = (step.WrapSuffix ?? "").Replace(oldPlaceholder, newPlaceholder,
                        StringComparison.OrdinalIgnoreCase);
                    changed |= text != step.Text || prefix != step.WrapPrefix || suffix != step.WrapSuffix;
                    step.Text = text;
                    step.WrapPrefix = prefix;
                    step.WrapSuffix = suffix;
                }
                if (!changed) continue;
                run.StepsJson = JsonSerializer.Serialize(runSteps);
                run.Updated = DateTime.UtcNow;
                run.Revision++;
                db.Update(run);
            }
            definition.Name = name;
            definition.Description = (description ?? "").ReplaceLineEndings("\n").Trim();
            db.Update(definition);
        });
    }

    public async Task SetVariableDefinitionArchivedAsync(
        DevWorkflowVariableDefinition definition, bool archived)
    {
        await InitAsync();
        definition.IsArchived = archived;
        await (await _db.GetConnectionAsync()).UpdateAsync(definition);
    }

    public async Task<Dictionary<int, string>> GetProjectVariableValuesAsync(
        string username, int projectId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return (await conn.Table<DevWorkflowProjectVariableValue>()
                .Where(x => x.Username == username && x.ProjectId == projectId).ToListAsync())
            .GroupBy(x => x.VariableDefinitionId)
            .ToDictionary(x => x.Key, x => x.Last().Value ?? "");
    }

    public async Task<string> GetProjectVariableValueByNameAsync(
        string username, int projectId, string variableName)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var definitions = await conn.Table<DevWorkflowVariableDefinition>()
            .Where(x => x.Username == username).ToListAsync();
        var definition = definitions.FirstOrDefault(item =>
            string.Equals(item.Name, variableName, StringComparison.OrdinalIgnoreCase));
        if (definition == null) return "";
        int definitionId = definition.Id;
        var value = await conn.Table<DevWorkflowProjectVariableValue>()
            .Where(x => x.Username == username && x.ProjectId == projectId &&
                x.VariableDefinitionId == definitionId)
            .FirstOrDefaultAsync();
        return (value?.Value ?? "").ReplaceLineEndings("\n").Trim();
    }

    public async Task SaveProjectVariableValuesAsync(
        string username, int projectId, IReadOnlyDictionary<int, string> values)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var existing = db.Table<DevWorkflowProjectVariableValue>()
                .Where(x => x.Username == username && x.ProjectId == projectId).ToList()
                .ToDictionary(x => x.VariableDefinitionId);
            foreach (var pair in values)
            {
                string value = (pair.Value ?? "").ReplaceLineEndings("\n").Trim();
                if (existing.TryGetValue(pair.Key, out var row))
                {
                    row.Value = value;
                    db.Update(row);
                }
                else if (value.Length > 0)
                {
                    db.Insert(new DevWorkflowProjectVariableValue
                    {
                        Username = username,
                        ProjectId = projectId,
                        VariableDefinitionId = pair.Key,
                        Value = value
                    });
                }
            }
        });
    }

    public async Task SaveMissingProjectVariableAsync(
        string username, int projectId, string name, string value)
    {
        value = (value ?? "").ReplaceLineEndings("\n").Trim();
        if (value.Length == 0) throw new InvalidOperationException($"Enter a value for {name}.");
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var definitions = db.Table<DevWorkflowVariableDefinition>()
                .Where(x => x.Username == username).ToList();
            var definition = definitions.FirstOrDefault(x =>
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (definition == null)
            {
                definition = new DevWorkflowVariableDefinition
                {
                    Username = username,
                    Name = name,
                    IsArchived = false
                };
                db.Insert(definition);
            }
            else if (definition.IsArchived == true)
            {
                definition.IsArchived = false;
                db.Update(definition);
            }
            int variableDefinitionId = definition.Id;
            var row = db.Table<DevWorkflowProjectVariableValue>()
                .FirstOrDefault(x => x.Username == username && x.ProjectId == projectId &&
                                     x.VariableDefinitionId == variableDefinitionId);
            if (row == null)
                db.Insert(new DevWorkflowProjectVariableValue
                {
                    Username = username,
                    ProjectId = projectId,
                    VariableDefinitionId = definition.Id,
                    Value = value
                });
            else
            {
                row.Value = value;
                db.Update(row);
            }
        });
    }

    public async Task<List<DevWorkflow>> GetWorkflowsAsync(string username)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflow>().Where(x => x.Username == username)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveWorkflowAsync(DevWorkflow item)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        if (item.Id == 0) await conn.InsertAsync(item); else await conn.UpdateAsync(item);
    }

    public async Task DeleteWorkflowAsync(DevWorkflow item)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        foreach (var step in await GetStepsAsync(item.Username, item.Id)) await conn.DeleteAsync(step);
        foreach (var action in await GetCompletionActionsAsync(item.Username, item.Id))
            await conn.DeleteAsync(action);
        await conn.DeleteAsync(item);
    }

    public async Task<List<DevWorkflowCompletionAction>> GetCompletionActionsAsync(
        string username, int workflowId)
    {
        await InitAsync();
        return await (await _db.GetConnectionAsync()).Table<DevWorkflowCompletionAction>()
            .Where(x => x.Username == username && x.WorkflowId == workflowId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task<List<DevWorkflowStep>> GetStepsAsync(string username, int workflowId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowStep>()
            .Where(x => x.Username == username && x.WorkflowId == workflowId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveStepAsync(DevWorkflowStep item)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        if (item.Id == 0) await conn.InsertAsync(item); else await conn.UpdateAsync(item);
    }

    public async Task DeleteStepAsync(DevWorkflowStep item)
    { await InitAsync(); var conn = await _db.GetConnectionAsync(); await conn.DeleteAsync(item); }

    public async Task<DevConstraintMigrationResult> EnsureConstraintMigrationAsync(string username)
    {
        await InitAsync();
        await MigrateLegacyRepoAsync(username);
        var conn = await _db.GetConnectionAsync();
        var completed = await conn.Table<DevConstraintMigration>()
            .Where(x => x.Username == username).FirstOrDefaultAsync();
        if (completed != null)
            return new(false, completed.LegacyConstraintCount, completed.ProjectCount,
                completed.ProjectConstraintCount);

        bool performed = false;
        int globalCount = 0;
        int projectCount = 0;
        int projectConstraintCount = 0;
        await conn.RunInTransactionAsync(db =>
        {
            var existingMarker = db.Table<DevConstraintMigration>()
                .FirstOrDefault(x => x.Username == username);
            if (existingMarker != null)
            {
                globalCount = existingMarker.LegacyConstraintCount;
                projectCount = existingMarker.ProjectCount;
                projectConstraintCount = existingMarker.ProjectConstraintCount;
                return;
            }

            var legacy = db.Table<DevProgrammingConstraint>()
                .Where(x => x.Username == username)
                .ToList()
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            var projects = db.Table<DevWorkflowProject>()
                .Where(x => x.Username == username)
                .ToList();
            foreach (var constraint in legacy)
            {
                db.Insert(new DevGlobalProgrammingConstraint
                {
                    Username = username,
                    Text = constraint.Text,
                    SortOrder = constraint.SortOrder
                });
            }
            foreach (var project in projects)
            {
                foreach (var constraint in legacy)
                {
                    db.Insert(new DevProjectProgrammingConstraint
                    {
                        Username = username,
                        ProjectId = project.Id,
                        Text = constraint.Text,
                        SortOrder = constraint.SortOrder
                    });
                }
            }

            globalCount = legacy.Count;
            projectCount = projects.Count;
            projectConstraintCount = legacy.Count * projects.Count;
            db.Insert(new DevConstraintMigration
            {
                Username = username,
                CompletedAt = DateTime.UtcNow,
                LegacyConstraintCount = globalCount,
                ProjectCount = projectCount,
                ProjectConstraintCount = projectConstraintCount
            });
            performed = true;
        });
        return new(performed, globalCount, projectCount, projectConstraintCount);
    }

    public async Task<DevConstraintModelMigrationResult> EnsureConstraintModelMigrationAsync(string username)
    {
        await EnsureConstraintMigrationAsync(username);
        var conn = await _db.GetConnectionAsync();
        var completed = await conn.Table<DevConstraintModelMigration>()
            .Where(x => x.Username == username).FirstOrDefaultAsync();
        if (completed != null)
            return new(false, completed.ProjectCount, completed.GlobalLinkCount,
                completed.ProjectOnlyCount, completed.ReportText);

        bool performed = false;
        int projectCount = 0;
        int globalLinkCount = 0;
        int projectOnlyCount = 0;
        string reportText = "";
        await conn.RunInTransactionAsync(db =>
        {
            var existingMarker = db.Table<DevConstraintModelMigration>()
                .FirstOrDefault(x => x.Username == username);
            if (existingMarker != null)
            {
                projectCount = existingMarker.ProjectCount;
                globalLinkCount = existingMarker.GlobalLinkCount;
                projectOnlyCount = existingMarker.ProjectOnlyCount;
                reportText = existingMarker.ReportText;
                return;
            }

            var globals = db.Table<DevGlobalProgrammingConstraint>()
                .Where(x => x.Username == username)
                .ToList()
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            var globalByText = globals
                .GroupBy(item => NormalizeConstraintText(item.Text))
                .Where(group => group.Key.Length > 0)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var projects = db.Table<DevWorkflowProject>()
                .Where(x => x.Username == username)
                .ToList()
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            var report = new List<string>();
            foreach (var project in projects)
            {
                var copies = db.Table<DevProjectProgrammingConstraint>()
                    .Where(x => x.Username == username && x.ProjectId == project.Id)
                    .ToList()
                    .OrderBy(x => x.SortOrder)
                    .ThenBy(x => x.Id)
                    .ToList();
                var linkedGlobalIds = new HashSet<int>();
                int projectGlobals = 0;
                int projectOnly = 0;
                int nextOrder = 0;
                foreach (var copy in copies)
                {
                    string normalized = NormalizeConstraintText(copy.Text);
                    if (globalByText.TryGetValue(normalized, out var global) &&
                        linkedGlobalIds.Add(global.Id))
                    {
                        db.Insert(new DevProjectGlobalConstraint
                        {
                            Username = username,
                            ProjectId = project.Id,
                            GlobalConstraintId = global.Id
                        });
                        db.Insert(new DevProjectConstraintOrder
                        {
                            Username = username,
                            ProjectId = project.Id,
                            ConstraintKind = GlobalConstraintKind,
                            ConstraintId = global.Id,
                            SortOrder = nextOrder++
                        });
                        projectGlobals++;
                    }
                    else if (!globalByText.ContainsKey(normalized))
                    {
                        var projectConstraint = new DevProjectOnlyConstraint
                        {
                            Username = username,
                            ProjectId = project.Id,
                            Text = copy.Text
                        };
                        db.Insert(projectConstraint);
                        db.Insert(new DevProjectConstraintOrder
                        {
                            Username = username,
                            ProjectId = project.Id,
                            ConstraintKind = ProjectConstraintKind,
                            ConstraintId = projectConstraint.Id,
                            SortOrder = nextOrder++
                        });
                        projectOnly++;
                    }
                }
                globalLinkCount += projectGlobals;
                projectOnlyCount += projectOnly;
                report.Add($"{project.Name}: {projectGlobals} global enabled, {projectOnly} project-only");
            }

            projectCount = projects.Count;
            reportText = string.Join(Environment.NewLine, report);
            db.Insert(new DevConstraintModelMigration
            {
                Username = username,
                CompletedAt = DateTime.UtcNow,
                ProjectCount = projectCount,
                GlobalLinkCount = globalLinkCount,
                ProjectOnlyCount = projectOnlyCount,
                ReportText = reportText
            });
            performed = true;
        });
        return new(performed, projectCount, globalLinkCount, projectOnlyCount, reportText);
    }

    public static string NormalizeConstraintText(string text)
    {
        string normalized = (text ?? "").ReplaceLineEndings("\n").Trim();
        while (normalized.Length > 0 && char.IsPunctuation(normalized[^1]))
            normalized = normalized[..^1].TrimEnd();
        return normalized.ToUpperInvariant();
    }

    public async Task<List<DevGlobalProgrammingConstraint>> GetGlobalConstraintsAsync(string username)
    {
        await EnsureConstraintModelMigrationAsync(username);
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevGlobalProgrammingConstraint>()
            .Where(x => x.Username == username &&
                        (x.IsArchived == null || x.IsArchived == false))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task<List<DevGlobalProgrammingConstraint>> GetArchivedGlobalConstraintsAsync(
        string username)
    {
        await EnsureConstraintModelMigrationAsync(username);
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevGlobalProgrammingConstraint>()
            .Where(x => x.Username == username && x.IsArchived == true)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        if (item.Id == 0) await conn.InsertAsync(item); else await conn.UpdateAsync(item);
    }

    public async Task DeleteGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            foreach (var link in db.Table<DevProjectGlobalConstraint>()
                         .Where(x => x.Username == item.Username && x.GlobalConstraintId == item.Id)
                         .ToList())
                db.Delete(link);
            foreach (var order in db.Table<DevProjectConstraintOrder>()
                         .Where(x => x.Username == item.Username &&
                                     x.ConstraintKind == GlobalConstraintKind &&
                                     x.ConstraintId == item.Id)
                         .ToList())
                db.Delete(order);
            db.Delete(item);
        });
    }

    public async Task ArchiveGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            item.IsArchived = true;
            db.Update(item);
            foreach (var order in db.Table<DevProjectConstraintOrder>()
                         .Where(x => x.Username == item.Username &&
                                     x.ConstraintKind == GlobalConstraintKind &&
                                     x.ConstraintId == item.Id).ToList())
                db.Delete(order);
        });
    }

    public async Task RestoreGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            item.IsArchived = false;
            db.Update(item);
            var projectIds = db.Table<DevProjectGlobalConstraint>()
                .Where(x => x.Username == item.Username && x.GlobalConstraintId == item.Id)
                .ToList()
                .Select(x => x.ProjectId)
                .Distinct()
                .ToList();
            foreach (int projectId in projectIds)
                EnableGlobalConstraint(db, item.Username, projectId, item.Id);
        });
    }

    public async Task<List<DevWorkflowProject>> GetProjectsUsingGlobalConstraintAsync(
        string username, int globalConstraintId)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        var projectIds = (await conn.Table<DevProjectGlobalConstraint>()
                .Where(x => x.Username == username && x.GlobalConstraintId == globalConstraintId)
                .ToListAsync())
            .Select(x => x.ProjectId)
            .ToHashSet();
        return (await conn.Table<DevWorkflowProject>().Where(x => x.Username == username).ToListAsync())
            .Where(x => projectIds.Contains(x.Id))
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Id)
            .ToList();
    }

    public async Task<HashSet<int>> GetEnabledGlobalConstraintIdsAsync(string username, int projectId)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        return (await conn.Table<DevProjectGlobalConstraint>()
                .Where(x => x.Username == username && x.ProjectId == projectId)
                .ToListAsync())
            .Select(x => x.GlobalConstraintId)
            .ToHashSet();
    }

    public async Task<List<DevProjectOnlyConstraint>> GetProjectOnlyConstraintsAsync(
        string username, int projectId)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        var constraints = await conn.Table<DevProjectOnlyConstraint>()
            .Where(x => x.Username == username && x.ProjectId == projectId &&
                        (x.IsArchived == null || x.IsArchived == false))
            .ToListAsync();
        var order = await conn.Table<DevProjectConstraintOrder>()
            .Where(x => x.Username == username && x.ProjectId == projectId &&
                        x.ConstraintKind == ProjectConstraintKind).ToListAsync();
        var positions = order.ToDictionary(x => x.ConstraintId, x => x.SortOrder);
        return constraints.OrderBy(x => positions.TryGetValue(x.Id, out int position) ? position : int.MaxValue)
            .ThenBy(x => x.Id)
            .ToList();
    }

    public async Task<List<DevProjectOnlyConstraint>> GetArchivedProjectOnlyConstraintsAsync(
        string username, int projectId)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevProjectOnlyConstraint>()
            .Where(x => x.Username == username && x.ProjectId == projectId &&
                        x.IsArchived == true)
            .OrderBy(x => x.Id)
            .ToListAsync();
    }

    public async Task<List<DevAppliedConstraint>> GetAppliedConstraintsAsync(string username, int projectId)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        var orders = await conn.Table<DevProjectConstraintOrder>()
            .Where(x => x.Username == username && x.ProjectId == projectId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
        var globals = (await conn.Table<DevGlobalProgrammingConstraint>()
                .Where(x => x.Username == username).ToListAsync())
            .ToDictionary(x => x.Id);
        var projectOnly = (await conn.Table<DevProjectOnlyConstraint>()
                .Where(x => x.Username == username && x.ProjectId == projectId).ToListAsync())
            .ToDictionary(x => x.Id);
        var result = new List<DevAppliedConstraint>();
        foreach (var order in orders)
        {
            string? text = order.ConstraintKind == GlobalConstraintKind &&
                           globals.TryGetValue(order.ConstraintId, out var global) &&
                           global.IsArchived != true
                ? global.Text
                : order.ConstraintKind == ProjectConstraintKind &&
                  projectOnly.TryGetValue(order.ConstraintId, out var local) &&
                  local.IsArchived != true
                    ? local.Text
                    : null;
            if (text != null)
                result.Add(new(order.Id, order.ConstraintKind, order.ConstraintId, text, order.SortOrder));
        }
        return result;
    }

    public async Task<Dictionary<int, int>> GetProjectConstraintCountsAsync(string username)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        var rows = await conn.Table<DevProjectConstraintOrder>()
            .Where(x => x.Username == username).ToListAsync();
        return rows.GroupBy(x => x.ProjectId).ToDictionary(group => group.Key, group => group.Count());
    }

    public async Task<DevWorkflowProject> CreateProjectWithConstraintsAsync(
        DevWorkflowProject project, IReadOnlyCollection<int> globalConstraintIds)
    {
        await EnsureConstraintModelMigrationAsync(project.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            db.Insert(project);
            var selectedIds = globalConstraintIds.ToHashSet();
            var globals = db.Table<DevGlobalProgrammingConstraint>()
                .Where(x => x.Username == project.Username &&
                            (x.IsArchived == null || x.IsArchived == false))
                .ToList()
                .Where(x => selectedIds.Contains(x.Id))
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            for (int index = 0; index < globals.Count; index++)
            {
                db.Insert(new DevProjectGlobalConstraint
                {
                    Username = project.Username,
                    ProjectId = project.Id,
                    GlobalConstraintId = globals[index].Id
                });
                db.Insert(new DevProjectConstraintOrder
                {
                    Username = project.Username,
                    ProjectId = project.Id,
                    ConstraintKind = GlobalConstraintKind,
                    ConstraintId = globals[index].Id,
                    SortOrder = index
                });
            }
        });
        return project;
    }

    public async Task AddGlobalConstraintAsync(
        DevGlobalProgrammingConstraint constraint, IReadOnlyCollection<int> projectIds)
    {
        await EnsureConstraintModelMigrationAsync(constraint.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            db.Insert(constraint);
            foreach (int projectId in projectIds.Distinct())
            {
                bool projectExists = db.Table<DevWorkflowProject>()
                    .Where(x => x.Id == projectId && x.Username == constraint.Username)
                    .Count() > 0;
                if (!projectExists) continue;
                EnableGlobalConstraint(db, constraint.Username, projectId, constraint.Id);
            }
        });
    }

    public async Task SetGlobalConstraintEnabledAsync(
        string username, int projectId, int globalConstraintId, bool enabled)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            if (enabled)
            {
                bool active = db.Table<DevGlobalProgrammingConstraint>()
                    .Where(x => x.Id == globalConstraintId && x.Username == username &&
                                (x.IsArchived == null || x.IsArchived == false))
                    .Count() > 0;
                if (!active) return;
                EnableGlobalConstraint(db, username, projectId, globalConstraintId);
                return;
            }
            foreach (var link in db.Table<DevProjectGlobalConstraint>()
                         .Where(x => x.Username == username && x.ProjectId == projectId &&
                                     x.GlobalConstraintId == globalConstraintId).ToList())
                db.Delete(link);
            foreach (var order in db.Table<DevProjectConstraintOrder>()
                         .Where(x => x.Username == username && x.ProjectId == projectId &&
                                     x.ConstraintKind == GlobalConstraintKind &&
                                     x.ConstraintId == globalConstraintId).ToList())
                db.Delete(order);
        });
    }

    public async Task<DevProjectConstraintSaveResult> AddProjectOnlyConstraintAsync(
        string username, int projectId, string text)
    {
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        DevGlobalProgrammingConstraint? matchedGlobal = null;
        await conn.RunInTransactionAsync(db =>
        {
            matchedGlobal = FindMatchingGlobal(db, username, text);
            if (matchedGlobal != null)
            {
                EnableGlobalConstraint(db, username, projectId, matchedGlobal.Id);
                return;
            }
            var item = new DevProjectOnlyConstraint
            {
                Username = username,
                ProjectId = projectId,
                Text = text.Trim()
            };
            db.Insert(item);
            db.Insert(new DevProjectConstraintOrder
            {
                Username = username,
                ProjectId = projectId,
                ConstraintKind = ProjectConstraintKind,
                ConstraintId = item.Id,
                SortOrder = NextAppliedOrder(db, username, projectId)
            });
        });
        return new(matchedGlobal != null, matchedGlobal);
    }

    public async Task<DevProjectConstraintSaveResult> UpdateProjectOnlyConstraintAsync(
        DevProjectOnlyConstraint item, string text)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        DevGlobalProgrammingConstraint? matchedGlobal = null;
        await conn.RunInTransactionAsync(db =>
        {
            matchedGlobal = FindMatchingGlobal(db, item.Username, text);
            if (matchedGlobal == null)
            {
                item.Text = text.Trim();
                db.Update(item);
                return;
            }

            var projectOrder = db.Table<DevProjectConstraintOrder>()
                .FirstOrDefault(x => x.Username == item.Username && x.ProjectId == item.ProjectId &&
                                     x.ConstraintKind == ProjectConstraintKind && x.ConstraintId == item.Id);
            bool alreadyEnabled = db.Table<DevProjectGlobalConstraint>()
                .Where(x => x.Username == item.Username && x.ProjectId == item.ProjectId &&
                            x.GlobalConstraintId == matchedGlobal.Id).Count() > 0;
            if (!alreadyEnabled)
            {
                db.Insert(new DevProjectGlobalConstraint
                {
                    Username = item.Username,
                    ProjectId = item.ProjectId,
                    GlobalConstraintId = matchedGlobal.Id
                });
                if (projectOrder != null)
                {
                    projectOrder.ConstraintKind = GlobalConstraintKind;
                    projectOrder.ConstraintId = matchedGlobal.Id;
                    db.Update(projectOrder);
                }
                else
                {
                    db.Insert(new DevProjectConstraintOrder
                    {
                        Username = item.Username,
                        ProjectId = item.ProjectId,
                        ConstraintKind = GlobalConstraintKind,
                        ConstraintId = matchedGlobal.Id,
                        SortOrder = NextAppliedOrder(db, item.Username, item.ProjectId)
                    });
                }
            }
            else if (projectOrder != null)
                db.Delete(projectOrder);
            db.Delete(item);
        });
        return new(matchedGlobal != null, matchedGlobal);
    }

    public async Task DeleteProjectOnlyConstraintAsync(DevProjectOnlyConstraint item)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            foreach (var order in db.Table<DevProjectConstraintOrder>()
                         .Where(x => x.Username == item.Username && x.ProjectId == item.ProjectId &&
                                     x.ConstraintKind == ProjectConstraintKind && x.ConstraintId == item.Id)
                         .ToList())
                db.Delete(order);
            db.Delete(item);
        });
    }

    public async Task ArchiveProjectOnlyConstraintAsync(DevProjectOnlyConstraint item)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            item.IsArchived = true;
            db.Update(item);
            foreach (var order in db.Table<DevProjectConstraintOrder>()
                         .Where(x => x.Username == item.Username && x.ProjectId == item.ProjectId &&
                                     x.ConstraintKind == ProjectConstraintKind && x.ConstraintId == item.Id)
                         .ToList())
                db.Delete(order);
        });
    }

    public async Task RestoreProjectOnlyConstraintAsync(DevProjectOnlyConstraint item)
    {
        await EnsureConstraintModelMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            item.IsArchived = false;
            db.Update(item);
            bool ordered = db.Table<DevProjectConstraintOrder>()
                .Where(x => x.Username == item.Username && x.ProjectId == item.ProjectId &&
                            x.ConstraintKind == ProjectConstraintKind && x.ConstraintId == item.Id)
                .Count() > 0;
            if (!ordered)
                db.Insert(new DevProjectConstraintOrder
                {
                    Username = item.Username,
                    ProjectId = item.ProjectId,
                    ConstraintKind = ProjectConstraintKind,
                    ConstraintId = item.Id,
                    SortOrder = NextAppliedOrder(db, item.Username, item.ProjectId)
                });
        });
    }

    public async Task MoveAppliedConstraintAsync(
        string username, int projectId, int orderId, int direction)
    {
        if (direction == 0) return;
        await EnsureConstraintModelMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var orders = db.Table<DevProjectConstraintOrder>()
                .Where(x => x.Username == username && x.ProjectId == projectId)
                .ToList()
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            int index = orders.FindIndex(x => x.Id == orderId);
            int otherIndex = index + Math.Sign(direction);
            if (index < 0 || otherIndex < 0 || otherIndex >= orders.Count) return;
            (orders[index].SortOrder, orders[otherIndex].SortOrder) =
                (orders[otherIndex].SortOrder, orders[index].SortOrder);
            db.Update(orders[index]);
            db.Update(orders[otherIndex]);
        });
    }

    private static void EnableGlobalConstraint(
        SQLiteConnection db, string username, int projectId, int globalConstraintId)
    {
        bool active = db.Table<DevGlobalProgrammingConstraint>()
            .Where(x => x.Username == username && x.Id == globalConstraintId &&
                        (x.IsArchived == null || x.IsArchived == false))
            .Count() > 0;
        if (!active) return;
        bool linked = db.Table<DevProjectGlobalConstraint>()
            .Where(x => x.Username == username && x.ProjectId == projectId &&
                        x.GlobalConstraintId == globalConstraintId).Count() > 0;
        if (!linked)
            db.Insert(new DevProjectGlobalConstraint
            {
                Username = username,
                ProjectId = projectId,
                GlobalConstraintId = globalConstraintId
            });
        bool ordered = db.Table<DevProjectConstraintOrder>()
            .Where(x => x.Username == username && x.ProjectId == projectId &&
                        x.ConstraintKind == GlobalConstraintKind &&
                        x.ConstraintId == globalConstraintId).Count() > 0;
        if (!ordered)
            db.Insert(new DevProjectConstraintOrder
            {
                Username = username,
                ProjectId = projectId,
                ConstraintKind = GlobalConstraintKind,
                ConstraintId = globalConstraintId,
                SortOrder = NextAppliedOrder(db, username, projectId)
            });
    }

    private static DevGlobalProgrammingConstraint? FindMatchingGlobal(
        SQLiteConnection db, string username, string text)
    {
        string normalized = NormalizeConstraintText(text);
        if (normalized.Length == 0) return null;
        return db.Table<DevGlobalProgrammingConstraint>()
            .Where(x => x.Username == username &&
                        (x.IsArchived == null || x.IsArchived == false))
            .ToList()
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Id)
            .FirstOrDefault(x => NormalizeConstraintText(x.Text) == normalized);
    }

    private static int NextAppliedOrder(SQLiteConnection db, string username, int projectId)
    {
        var rows = db.Table<DevProjectConstraintOrder>()
            .Where(x => x.Username == username && x.ProjectId == projectId)
            .ToList();
        return rows.Count == 0 ? 0 : rows.Max(x => x.SortOrder) + 1;
    }

    public async Task SaveOverrideAsync(DevWorkflowOverride item)
    { await InitAsync(); var conn = await _db.GetConnectionAsync(); await conn.InsertAsync(item); }

    public async Task<List<DevWorkflowOverride>> GetOverridesAsync(string username)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowOverride>().Where(x => x.Username == username)
            .OrderByDescending(x => x.OverriddenAt).ToListAsync();
    }

    public async Task<List<DevWorkflowProject>> GetProjectsAsync(string username)
    {
        await InitAsync();
        await MigrateLegacyRepoAsync(username);
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowProject>()
            .Where(x => x.Username == username)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveProjectAsync(DevWorkflowProject project)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        if (project.Id == 0) await conn.InsertAsync(project); else await conn.UpdateAsync(project);
    }

    public async Task SaveProjectSettingsAsync(
        DevWorkflowProject project,
        string sourceKey,
        string scopeKey,
        IReadOnlyDictionary<int, string> variableValues)
    {
        await InitAsync();
        sourceKey = (sourceKey ?? "").ReplaceLineEndings("\n").Trim();
        scopeKey = (scopeKey ?? "").ReplaceLineEndings("\n").Trim();
        if ((sourceKey.Length == 0) != (scopeKey.Length == 0))
            throw new InvalidOperationException("Choose both an item source and scope.");
        if (sourceKey.Length > 0 && !ItemSources.ContainsKey(sourceKey))
            throw new InvalidOperationException("The selected item source is unavailable.");

        string username = project.Username;
        int projectId = project.Id;
        var normalizedValues = variableValues.ToDictionary(
            pair => pair.Key,
            pair => (pair.Value ?? "").ReplaceLineEndings("\n").Trim());
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            db.Update(project);

            var binding = db.Table<DevWorkflowProjectItemSourceBinding>()
                .Where(item => item.Username == username && item.ProjectId == projectId)
                .FirstOrDefault();
            if (sourceKey.Length == 0)
            {
                if (binding != null) db.Delete(binding);
            }
            else if (binding == null)
                db.Insert(new DevWorkflowProjectItemSourceBinding
                {
                    Username = username,
                    ProjectId = projectId,
                    SourceKey = sourceKey,
                    ScopeKey = scopeKey
                });
            else
            {
                binding.SourceKey = sourceKey;
                binding.ScopeKey = scopeKey;
                db.Update(binding);
            }

            var existingValues = db.Table<DevWorkflowProjectVariableValue>()
                .Where(value => value.Username == username && value.ProjectId == projectId)
                .ToList()
                .ToDictionary(value => value.VariableDefinitionId);
            foreach (var pair in normalizedValues)
            {
                if (existingValues.TryGetValue(pair.Key, out var value))
                {
                    value.Value = pair.Value;
                    db.Update(value);
                }
                else if (pair.Value.Length > 0)
                    db.Insert(new DevWorkflowProjectVariableValue
                    {
                        Username = username,
                        ProjectId = projectId,
                        VariableDefinitionId = pair.Key,
                        Value = pair.Value
                    });
            }
        });
    }

    public async Task DeleteProjectAsync(DevWorkflowProject project)
    {
        await EnsureConstraintModelMigrationAsync(project.Username); var conn = await _db.GetConnectionAsync();
        int projectId = project.Id;
        string projectUsername = project.Username;
        await conn.RunInTransactionAsync(db =>
        {
            foreach (var folder in db.Table<DevWorkflowProjectFolder>()
                         .Where(x => x.ProjectId == projectId).ToList())
                db.Delete(folder);
            foreach (var value in db.Table<DevWorkflowProjectVariableValue>()
                         .Where(x => x.Username == projectUsername && x.ProjectId == projectId).ToList())
                db.Delete(value);
            foreach (var constraint in db.Table<DevProjectOnlyConstraint>()
                         .Where(x => x.Username == projectUsername && x.ProjectId == projectId).ToList())
                db.Delete(constraint);
            foreach (var link in db.Table<DevProjectGlobalConstraint>()
                         .Where(x => x.Username == projectUsername && x.ProjectId == projectId).ToList())
                db.Delete(link);
            foreach (var order in db.Table<DevProjectConstraintOrder>()
                         .Where(x => x.Username == projectUsername && x.ProjectId == projectId).ToList())
                db.Delete(order);
            foreach (var memory in db.Table<DevWorkflowProjectMemory>()
                         .Where(x => x.Username == projectUsername && x.ProjectId == projectId).ToList())
                db.Delete(memory);
            foreach (var binding in db.Table<DevWorkflowProjectItemSourceBinding>()
                         .Where(x => x.Username == projectUsername && x.ProjectId == projectId).ToList())
                db.Delete(binding);
            db.Delete(project);
        });
        if (await GetLastUsedProjectIdAsync() == project.Id)
            await SetLastUsedProjectIdAsync(null);
    }

    public async Task<string> GetProjectFolderAsync(int projectId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        string machineName = Environment.MachineName;
        var row = await conn.Table<DevWorkflowProjectFolder>()
            .Where(x => x.ProjectId == projectId && x.MachineName == machineName)
            .FirstOrDefaultAsync();
        return row?.FolderPath ?? "";
    }

    public async Task<DevWorkflowProjectItemSourceBinding?> GetProjectItemSourceBindingAsync(
        string username, int projectId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowProjectItemSourceBinding>()
            .Where(binding => binding.Username == username && binding.ProjectId == projectId)
            .FirstOrDefaultAsync();
    }

    public async Task<List<DevWorkflowProjectItemSourceBinding>>
        GetProjectItemSourceBindingsAsync(string username)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowProjectItemSourceBinding>()
            .Where(binding => binding.Username == username)
            .OrderBy(binding => binding.ProjectId)
            .ToListAsync();
    }

    public async Task SetProjectItemSourceBindingAsync(
        string username, int projectId, string sourceKey, string scopeKey)
    {
        await InitAsync();
        sourceKey = (sourceKey ?? "").ReplaceLineEndings("\n").Trim();
        scopeKey = (scopeKey ?? "").ReplaceLineEndings("\n").Trim();
        var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowProjectItemSourceBinding>()
            .Where(binding => binding.Username == username && binding.ProjectId == projectId)
            .FirstOrDefaultAsync();
        if (sourceKey.Length == 0 || scopeKey.Length == 0)
        {
            if (row != null) await conn.DeleteAsync(row);
            return;
        }
        if (!ItemSources.ContainsKey(sourceKey))
            throw new InvalidOperationException("The selected item source is unavailable.");
        if (row == null)
            await conn.InsertAsync(new DevWorkflowProjectItemSourceBinding
            {
                Username = username, ProjectId = projectId,
                SourceKey = sourceKey, ScopeKey = scopeKey
            });
        else
        {
            row.SourceKey = sourceKey;
            row.ScopeKey = scopeKey;
            await conn.UpdateAsync(row);
        }
    }

    public async Task SetProjectFolderAsync(int projectId, string folder)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowProjectFolder>()
            .Where(x => x.ProjectId == projectId && x.MachineName == Environment.MachineName)
            .FirstOrDefaultAsync();
        if (row == null)
            await conn.InsertAsync(new DevWorkflowProjectFolder
            { ProjectId = projectId, MachineName = Environment.MachineName, FolderPath = folder });
        else { row.FolderPath = folder; await conn.UpdateAsync(row); }
    }

    public async Task<string?> PickAndSaveProjectFolderAsync(int projectId)
    {
#if WINDOWS
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        var window = Application.Current?.Windows.FirstOrDefault();
        if (window?.Handler?.PlatformView == null) return null;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window.Handler.PlatformView);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return null;
        await SetProjectFolderAsync(projectId, folder.Path);
        return folder.Path;
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    public async Task<string?> PickCreateAndSaveProjectFolderAsync(
        int projectId, string projectName)
    {
#if WINDOWS
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        var window = Application.Current?.Windows.FirstOrDefault();
        if (window?.Handler?.PlatformView == null) return null;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window.Handler.PlatformView);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var parent = await picker.PickSingleFolderAsync();
        if (parent == null) return null;
        string folderName = new string((projectName ?? "")
            .Trim().ToLowerInvariant()
            .Select(character => char.IsLetterOrDigit(character) ? character : '-')
            .ToArray()).Trim('-');
        while (folderName.Contains("--", StringComparison.Ordinal))
            folderName = folderName.Replace("--", "-", StringComparison.Ordinal);
        if (folderName.Length == 0) folderName = $"project-{projectId}";
        string folder = Path.Combine(parent.Path, folderName);
        Directory.CreateDirectory(folder);
        await SetProjectFolderAsync(projectId, folder);
        return folder;
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    public (bool Started, string Error) OpenInteractiveCommand(
        string folder, string command)
    {
#if WINDOWS
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/k {command}",
                WorkingDirectory = Directory.Exists(folder) ? folder : Environment.CurrentDirectory,
                UseShellExecute = true,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Normal
            };
            return (Process.Start(info) != null, "");
        }
        catch (Exception ex) { return (false, ex.Message); }
#else
        return (false, "Local commands are not available on this platform.");
#endif
    }

    public async Task<int?> GetLastUsedProjectIdAsync()
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();
        return row?.LastUsedProjectId;
    }

    public async Task SetLastUsedProjectIdAsync(int? projectId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await GetDeviceSettingAsync(conn);
        if (row == null)
            await conn.InsertAsync(new DevWorkflowDeviceSetting
            { MachineName = Environment.MachineName, LastUsedProjectId = projectId });
        else { row.LastUsedProjectId = projectId; await conn.UpdateAsync(row); }
    }

    private async Task MigrateLegacyRepoAsync(string username)
    {
        var conn = await _db.GetConnectionAsync();
        var setting = await GetDeviceSettingAsync(conn);
        if (setting == null || setting.LegacyRepoMigrated) return;
        if (!string.IsNullOrWhiteSpace(setting.RepoFolder))
        {
            string trimmed = setting.RepoFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed);
            if (string.IsNullOrWhiteSpace(name)) name = "Repository";
            var project = await conn.Table<DevWorkflowProject>()
                .Where(x => x.Username == username && x.Name == name).FirstOrDefaultAsync();
            if (project == null)
            {
                project = new DevWorkflowProject
                {
                    Username = username,
                    Name = name,
                    SortOrder = await conn.Table<DevWorkflowProject>()
                        .Where(x => x.Username == username).CountAsync()
                };
                await conn.InsertAsync(project);
            }
            await SetProjectFolderAsync(project.Id, setting.RepoFolder);
            setting.LastUsedProjectId ??= project.Id;
        }
        setting.LegacyRepoMigrated = true;
        await conn.UpdateAsync(setting);
    }

    private static Task<DevWorkflowDeviceSetting?> GetDeviceSettingAsync(SQLite.ISQLiteAsyncConnection conn) =>
        conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();

    public async Task<int?> GetLastUsedWorkflowIdAsync()
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();
        return row?.LastUsedWorkflowId;
    }

    public async Task SetLastUsedWorkflowIdAsync(int? workflowId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();
        if (row == null)
            await conn.InsertAsync(new DevWorkflowDeviceSetting
            { MachineName = Environment.MachineName, LastUsedWorkflowId = workflowId });
        else { row.LastUsedWorkflowId = workflowId; await conn.UpdateAsync(row); }
    }

    public async Task SaveWorkflowWithStepsAsync(
        DevWorkflow workflow, IReadOnlyList<DevWorkflowStep> steps,
        IReadOnlyList<DevWorkflowCompletionAction>? completionActions = null)
    {
        await SaveWorkflowAsync(workflow);
        var conn = await _db.GetConnectionAsync();
        var existing = await GetStepsAsync(workflow.Username, workflow.Id);
        var retainedIds = steps.Where(x => x.Id > 0).Select(x => x.Id).ToHashSet();
        foreach (var removed in existing.Where(x => !retainedIds.Contains(x.Id)))
            await conn.DeleteAsync(removed);
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            step.Username = workflow.Username;
            step.WorkflowId = workflow.Id;
            step.SortOrder = i;
            await SaveStepAsync(step);
        }
        if (completionActions == null) return;
        var existingActions = await GetCompletionActionsAsync(workflow.Username, workflow.Id);
        var retainedActionIds = completionActions.Where(x => x.Id > 0).Select(x => x.Id).ToHashSet();
        foreach (var removed in existingActions.Where(x => !retainedActionIds.Contains(x.Id)))
            await conn.DeleteAsync(removed);
        for (int i = 0; i < completionActions.Count; i++)
        {
            var action = completionActions[i];
            action.Username = workflow.Username;
            action.WorkflowId = workflow.Id;
            action.SortOrder = i;
            action.Operation = action.Operation.Trim().ToLowerInvariant();
            if (IsItemOperation(action.Operation))
            {
                action.StateKey = "";
                action.StateKind = "text";
            }
            else
            {
                action.StateKey = NormalizeMemoryKey(action.StateKey);
                action.StateKind = NormalizeMemoryKind(action.StateKind);
            }
            action.ValueTemplate = (action.ValueTemplate ?? "").ReplaceLineEndings("\n").Trim();
            action.ItemFieldName = (action.ItemFieldName ?? "").ReplaceLineEndings("\n").Trim();
            action.ItemActionName = (action.ItemActionName ?? "").ReplaceLineEndings("\n").Trim();
            action.ItemListTemplate = (action.ItemListTemplate ?? "").ReplaceLineEndings("\n").Trim();
            action.ItemFieldMappingsJson = (action.ItemFieldMappingsJson ?? "{}").ReplaceLineEndings("\n").Trim();
            action.DisplayLabel = (action.DisplayLabel ?? "").ReplaceLineEndings("\n").Trim();
            action.ShowOnHeader ??= false;
            if (action.Id == 0) await conn.InsertAsync(action); else await conn.UpdateAsync(action);
        }
    }

    public async Task<DevGitCheckResult> CheckGitAsync(string folder)
    {
#if WINDOWS
        if (string.IsNullOrWhiteSpace(folder))
            return Unavailable("No repo folder set");
        if (!Directory.Exists(folder))
            return Unavailable($"Repo folder does not exist: {folder}");

        var git = FindGitExecutable();
        if (git.Path == null)
            return Unavailable($"git not found (looked in: {string.Join(", ", git.LookedIn)})");

        var repo = await RunGitAsync(git.Path, folder, "rev-parse", "--is-inside-work-tree");
        if (!repo.Started)
            return Unavailable($"git could not be started: {repo.Error}");
        if (repo.ExitCode != 0 || !repo.Output.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            return Unavailable("Folder is not a git repo");

        var fetch = await RunGitAsync(git.Path, folder, "fetch");
        if (!fetch.Started)
            return Unavailable($"git could not be started: {fetch.Error}");
        if (fetch.ExitCode != 0) return new() { IsAvailable = true, Message = fetch.Error.Trim(), Passed = false };
        var counts = await RunGitAsync(git.Path, folder, "rev-list", "--left-right", "--count", "HEAD...@{upstream}");
        if (!counts.Started)
            return Unavailable($"git could not be started: {counts.Error}");
        if (counts.ExitCode != 0)
        {
            string error = counts.Error.Trim();
            if (error.Contains("no upstream", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("unknown revision", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("ambiguous argument", StringComparison.OrdinalIgnoreCase))
                return Unavailable("No upstream branch");
            return Unavailable($"git failed: {NonEmpty(error, counts.Output)}");
        }
        var parts = counts.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int ahead = parts.Length > 0 && int.TryParse(parts[0], out var a) ? a : 0;
        int behind = parts.Length > 1 && int.TryParse(parts[1], out var b) ? b : 0;
        var status = await RunGitAsync(git.Path, folder, "status", "--porcelain");
        if (!status.Started)
            return Unavailable($"git could not be started: {status.Error}");
        if (status.ExitCode != 0)
            return Unavailable($"git failed: {NonEmpty(status.Error, status.Output)}");
        int changed = status.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        if (behind > 0) return new() { IsAvailable = true, IsBehind = true, Message = $"Behind by {behind} commits" };
        if (ahead > 0) return new() { IsAvailable = true, Message = $"{ahead} unpushed commits" };
        if (changed > 0) return new() { IsAvailable = true, Message = $"{changed} changed files" };
        return new() { IsAvailable = true, Passed = true, Message = "Up to date" };
#else
        await Task.CompletedTask;
        return Unavailable("Not available on this platform");
#endif
    }

    public async Task<DevGitCheckResult> PullAsync(string folder)
    {
#if WINDOWS
        if (string.IsNullOrWhiteSpace(folder)) return Unavailable("No repo folder set");
        if (!Directory.Exists(folder)) return Unavailable($"Repo folder does not exist: {folder}");
        var git = FindGitExecutable();
        if (git.Path == null)
            return Unavailable($"git not found (looked in: {string.Join(", ", git.LookedIn)})");
        var pull = await RunGitAsync(git.Path, folder, "pull", "--ff-only");
        if (!pull.Started) return Unavailable($"git could not be started: {pull.Error}");
        if (pull.ExitCode != 0)
            return new() { IsAvailable = true, Message = pull.Error.Trim(), Passed = false };
        return await CheckGitAsync(folder);
#else
        await Task.CompletedTask;
        return Unavailable("Not available on this platform");
#endif
    }

    private static DevGitCheckResult Unavailable(string message) => new()
    { IsAvailable = false, Passed = true, Message = message };

    public async Task<DevProcessResult> GitCommitAndPushAsync(
        string folder,
        string commitMessage,
        Action<string> appendOutput,
        CancellationToken cancellationToken)
    {
#if WINDOWS
        if (string.IsNullOrWhiteSpace(folder))
            return new(false, -1, false, "No project folder is set on this machine.");
        if (!Directory.Exists(folder))
            return new(false, -1, false, $"Project folder does not exist: {folder}");
        if (string.IsNullOrWhiteSpace(commitMessage))
            return new(false, -1, false, "The expanded commit message is empty.");

        var git = FindGitExecutable();
        if (git.Path == null)
            return new(false, -1, false,
                $"git not found (looked in: {string.Join(", ", git.LookedIn)})");

        var commands = new[]
        {
            (Display: "git add .", Arguments: new[] { "add", "." }),
            (Display: $"git commit -m {commitMessage}", Arguments: new[] { "commit", "-m", commitMessage }),
            (Display: "git push", Arguments: new[] { "push" })
        };
        foreach (var command in commands)
        {
            appendOutput($"$ {command.Display}");
            var result = await RunStreamingProcessAsync(
                git.Path, folder, command.Arguments, appendOutput, cancellationToken);
            if (!result.Succeeded) return result;
            appendOutput("");
        }
        return new(true, 0, false, "");
#else
        await Task.CompletedTask;
        return new(false, -1, false, "Local processes are not available in this host.");
#endif
    }

    public async Task<DevProcessResult> RunCommandAsync(
        string folder,
        string command,
        Action<string> appendOutput,
        CancellationToken cancellationToken)
    {
#if WINDOWS
        if (string.IsNullOrWhiteSpace(folder))
            return new(false, -1, false, "No project folder is set on this machine.");
        if (!Directory.Exists(folder))
            return new(false, -1, false, $"Project folder does not exist: {folder}");
        if (string.IsNullOrWhiteSpace(command))
            return new(false, -1, false, "The expanded command is empty.");

        appendOutput($"$ {command}");
        appendOutput("");
        return await RunStreamingProcessAsync(
            "cmd.exe", folder, ["/d", "/s", "/c", command], appendOutput,
            cancellationToken);
#else
        await Task.CompletedTask;
        return new(false, -1, false, "Local processes are not available in this host.");
#endif
    }

    public DevVercelResult InterpretVercelDeployResult(
        DevProcessResult process,
        IReadOnlyList<string> outputLines)
    {
#if WINDOWS
        string combined = string.Join("\n", outputLines);
        if (process.Succeeded)
        {
            string? url = FindVercelProductionUrl(combined);
            return new(process, url, DevVercelFailureKind.None, "");
        }
        if (process.Cancelled)
            return new(process, null, DevVercelFailureKind.Other, "Cancelled.");

        string normalized = StripAnsi(combined).ToLowerInvariant();
        if (VercelOutputMeansNotInstalled(normalized))
            return new(process, null, DevVercelFailureKind.NotInstalled,
                "Vercel isn't installed on this computer.");
        if (VercelOutputNeedsLogin(normalized))
            return new(process, null, DevVercelFailureKind.NotLoggedIn,
                "You're not logged in to Vercel on this computer.");
        if (VercelOutputNeedsLink(normalized))
            return new(process, null, DevVercelFailureKind.NotLinked,
                "This folder isn't linked to a Vercel project yet.");
        string explanation = !string.IsNullOrWhiteSpace(process.Error)
            ? process.Error
            : $"Vercel exited with code {process.ExitCode}.";
        return new(process, null, DevVercelFailureKind.Other, explanation);
#else
        return new(process, null, DevVercelFailureKind.Other,
            "Local processes are not available in this host.");
#endif
    }

    public (bool Started, string Error) OpenVercelInteractive(
        string folder, string action) =>
        OpenInteractiveCommand(folder, $"vercel {action}");

#if WINDOWS
    private static string? FindVercelProductionUrl(string output)
    {
        string clean = StripAnsi(output);
        var lines = clean.ReplaceLineEndings("\n").Split('\n');
        var preferred = lines
            .Where(line => line.Contains("production", StringComparison.OrdinalIgnoreCase))
            .SelectMany(FindHttpsUrls)
            .LastOrDefault();
        return preferred ?? lines.SelectMany(FindHttpsUrls).LastOrDefault();
    }

    private static IEnumerable<string> FindHttpsUrls(string text) =>
        Regex.Matches(text, @"https://[^\s\]\[<>]+", RegexOptions.IgnoreCase)
            .Select(match => match.Value.TrimEnd('.', ',', ';', ')'));

    private static string StripAnsi(string text) =>
        Regex.Replace(text ?? "", @"\x1B\[[0-?]*[ -/]*[@-~]", "");

    private static bool VercelOutputMeansNotInstalled(string output) =>
        (output.Contains("vercel", StringComparison.Ordinal) &&
         output.Contains("is not recognized", StringComparison.Ordinal)) ||
        output.Contains("command not found: vercel", StringComparison.Ordinal) ||
        output.Contains("'vercel' not found", StringComparison.Ordinal);

    private static bool VercelOutputNeedsLogin(string output) =>
        output.Contains("not logged in", StringComparison.Ordinal) ||
        output.Contains("no existing credentials", StringComparison.Ordinal) ||
        output.Contains("please log in", StringComparison.Ordinal) ||
        output.Contains("vercel login", StringComparison.Ordinal) ||
        output.Contains("authentication token", StringComparison.Ordinal) ||
        output.Contains("invalid token", StringComparison.Ordinal);

    private static bool VercelOutputNeedsLink(string output) =>
        output.Contains("vercel link", StringComparison.Ordinal) ||
        output.Contains("not linked", StringComparison.Ordinal) ||
        output.Contains("set up and deploy", StringComparison.Ordinal) ||
        output.Contains("link to existing project", StringComparison.Ordinal) ||
        output.Contains("project not found", StringComparison.Ordinal);

    private static (string? Path, List<string> LookedIn) FindGitExecutable()
    {
        var candidates = new List<string>();
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try { candidates.Add(Path.Combine(directory.Trim().Trim('"'), "git.exe")); }
                catch { }
            }
        }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "git.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd", "git.exe"));
        var distinct = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (distinct.FirstOrDefault(File.Exists), distinct);
    }

    private static string NonEmpty(string first, string second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() :
        !string.IsNullOrWhiteSpace(second) ? second.Trim() : "Unknown error";

    private static async Task<(bool Started, int ExitCode, string Output, string Error)> RunGitAsync(
        string gitPath, string folder, params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = gitPath,
                WorkingDirectory = folder,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process == null) return (false, -1, "", "Process.Start returned no process.");
            string output = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (true, process.ExitCode, output, error);
        }
        catch (Exception ex) { return (false, -1, "", ex.Message); }
    }

    private static async Task<DevProcessResult> RunStreamingProcessAsync(
        string fileName,
        string folder,
        IReadOnlyList<string> arguments,
        Action<string> appendOutput,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = folder,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string argument in arguments) info.ArgumentList.Add(argument);
            using var process = new Process { StartInfo = info };
            var outputDone = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var errorDone = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data == null) outputDone.TrySetResult(true);
                else TryAppendOutput(appendOutput, args.Data);
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data == null)
                {
                    errorDone.TrySetResult(true);
                    return;
                }
                errors.Add(args.Data);
                TryAppendOutput(appendOutput, $"[stderr] {args.Data}");
            };
            if (!process.Start())
                return new(false, -1, false, "Process.Start returned false.");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var registration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch { }
            });
            try
            {
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(outputDone.Task, errorDone.Task);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
                catch { }
                return new(true, -1, true, "Cancelled.");
            }
            if (cancellationToken.IsCancellationRequested)
                return new(true, process.ExitCode, true, "Cancelled.");
            string error = process.ExitCode == 0
                ? ""
                : errors.LastOrDefault(line => !string.IsNullOrWhiteSpace(line)) ??
                  $"Process exited with code {process.ExitCode}.";
            return new(true, process.ExitCode, false, error);
        }
        catch (Exception ex)
        {
            return new(false, -1, cancellationToken.IsCancellationRequested, ex.Message);
        }
    }

    private static void TryAppendOutput(Action<string> appendOutput, string line)
    {
        try { appendOutput(line); }
        catch { }
    }
#endif
}
