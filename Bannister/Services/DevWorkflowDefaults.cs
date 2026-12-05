using Bannister.Models;
using System.Text.Json;

namespace Bannister.Services;

public static class DevWorkflowDefaults
{
    public static IReadOnlyList<DevPublishMethodDefinition> PublishMethods { get; } =
    [
        new(
            "automatic-push",
            "Automatically when I push",
            "The hosting service watches the git repository and publishes each push.",
            DevPublishAction.Complete,
            CompletionMessage: "Your host deploys automatically on push"),
        new(
            "vercel-command",
            "Vercel command",
            "Run the Vercel production deploy command in this project's folder.",
            DevPublishAction.ExistingProcessStep,
            ProcessStepType: "Vercel deploy"),
        new(
            "another-command",
            "Another command",
            "Run a project-specific command, such as netlify deploy --prod or npm run deploy.",
            DevPublishAction.CustomCommand,
            CommandPlaceholder: "Publish command",
            LegacyCommandVariableName: "deploy_command"),
        new(
            "no-deploy",
            "No deploy",
            "This project is not published and this step will be skipped.",
            DevPublishAction.Skip,
            CompletionMessage: "This project isn't published")
    ];

    public static void Register(DevWorkflowService service)
    {
        foreach (var seed in Seeds) service.RegisterSeed(seed);
        foreach (var method in PublishMethods) service.RegisterPublishMethod(method);
    }

    private static readonly IReadOnlySet<string> WebsiteSetupRepeatedGuideStepKeys =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "git-origin",
            "git-push",
            "vercel-login",
            "vercel-link",
            "vercel-git",
            "site-url"
        };

    private static readonly DevWorkflowStep WebsiteDeployCommandStep = new()
    {
        SortOrder = 11,
        StepType = "Run command",
        Title = "Deploy",
        Text = "{var.deploy_command}"
    };

    private static readonly DevWorkflowStepSeed VercelDeployStep = new(
        "vercel-deploy",
        new DevWorkflowStep
        {
            SortOrder = 11,
            StepType = "Vercel deploy",
            Title = "Deploy to Vercel"
        });

    private static readonly DevWorkflowStepSeed GuardedVercelDeployStep = new(
        "vercel-deploy-git-guarded",
        new DevWorkflowStep
        {
            SortOrder = 11,
            StepType = "Vercel deploy",
            Title = "Deploy to Vercel",
            RequireGitUpToDate = true
        });

    private static readonly DevWorkflowStepSeed GenericDeployStep =
        CreateGenericDeployStep(11);

    private static readonly DevWorkflowStepSeed DeploymentConfirmationStep = new(
        "check-deployment",
        new DevWorkflowStep
        {
            SortOrder = 12,
            StepType = "Check & confirm",
            Title = "Check deployment",
            ConfirmUrlTemplate = "{var.deploy_check_url}",
            ConfirmSuccessLabel = "Deployed OK",
            ConfirmFailureLabel = "Deployment failed",
            ConfirmFailurePromptTemplate = WebsiteDeploymentFailurePrompt
        });

    private static readonly DevWorkflowStepSeed ExplainedDeploymentConfirmationStep =
        CreateExplainedDeploymentConfirmationStep(12);

    private static readonly DevWorkflowStepSeed CheckGitStep = new(
        "check-git",
        new DevWorkflowStep
        {
            SortOrder = 0,
            StepType = "Check",
            Title = "Check git is up to date",
            CheckKind = "GitUpToDate",
            Text = "Check git is up to date"
        });

    private static readonly DevWorkflowStepSeed PasteTaskPlanStep =
        CreatePasteTaskPlanStep(7);

    private static readonly DevWorkflowStepSeed CopyCodexPromptStep =
        CreateCopyCodexPromptStep(8);

    private static readonly DevWorkflowStepSeed PasteCodexResultStep =
        CreatePasteCodexResultStep(9);

    private static readonly DevWorkflowStepSeed LegacyGitCommitPushStep =
        CreateLegacyGitCommitPushStep(10);

    private static readonly DevWorkflowStepSeed GitCommitPushStep =
        CreateGitCommitPushStep(10);

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteCompletionTail =
    [
        PasteCodexResultStep,
        LegacyGitCommitPushStep,
        GenericDeployStep,
        ExplainedDeploymentConfirmationStep
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> OriginalWebsiteSteps =
    [
        CheckGitStep,
        new("copy-qa-template", new DevWorkflowStep { SortOrder = 1, StepType = "Copy", Title = "Copy QA template", Text = OriginalWebsiteQaTemplate })
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV2 =
    [
        CheckGitStep,
        new("copy-qa-template", new DevWorkflowStep { SortOrder = 1, StepType = "Copy", Title = "Copy QA template", Text = WebsiteQaTemplate }),
        new("paste-qa-report", new DevWorkflowStep { SortOrder = 2, StepType = "Paste list", Title = "Paste QA report", OutputName = "qa_items" }),
        new("pick-first-qa-batch", new DevWorkflowStep
        {
            SortOrder = 3, StepType = "Pick items", Title = "Pick 5 from QA report",
            InputName = "qa_items", OutputName = "picked", PickCount = 5,
            IncludedGroups = "Missing\nBroken\nRough"
        }),
        new("copy-picked-qa-prompt", new DevWorkflowStep { SortOrder = 4, StepType = "Copy", Title = "Copy picked QA prompt", Text = WebsiteArcPrompt }),
        new("pick-random-qa-batch", new DevWorkflowStep
        {
            SortOrder = 5, StepType = "Pick items", Title = "Pick random batch from QA",
            InputName = "qa_items", OutputName = "picked", PickCount = 5,
            IncludedGroups = "Missing\nBroken\nRough"
        }),
        new("copy-batch-prompt", new DevWorkflowStep { SortOrder = 6, StepType = "Copy", Title = "Copy Batch Prompt", Text = WebsiteArcPrompt })
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV3 =
    [
        .. WebsiteStepsV2,
        PasteTaskPlanStep,
        CopyCodexPromptStep
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV4 =
    [
        .. WebsiteStepsV3,
        PasteCodexResultStep,
        LegacyGitCommitPushStep,
        new("deploy", new DevWorkflowStep
        {
            SortOrder = WebsiteDeployCommandStep.SortOrder,
            StepType = WebsiteDeployCommandStep.StepType,
            Title = WebsiteDeployCommandStep.Title,
            Text = WebsiteDeployCommandStep.Text
        })
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV5 =
    [
        .. WebsiteStepsV4.Take(WebsiteStepsV4.Count - 1),
        VercelDeployStep
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV6 =
    [
        .. WebsiteStepsV5.Take(WebsiteStepsV5.Count - 1),
        GuardedVercelDeployStep,
        DeploymentConfirmationStep
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV7 =
    [
        .. WebsiteStepsV3,
        .. WebsiteCompletionTail
    ];

    private static readonly DevWorkflowStepSeed WebsiteMemoryPasteQaStep = new(
        "paste-qa-report-memory-v2", new DevWorkflowStep
        {
            SortOrder = 2,
            StepType = "Paste list",
            Title = "Paste QA report",
            OutputName = "qa_items",
            ListSaveStateKey = "qa_backlog",
            ListSaveMode = "replace",
            ListExcludeStateKey = "blocked_items",
            ListStateDisplayLabel = "QA report"
        });

    private static readonly DevWorkflowStepSeed WebsiteMemoryBatchPickStep = new(
        "pick-random-qa-batch-memory-v2", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Pick items",
            Title = "Pick random batch from QA",
            OutputName = "picked",
            PickCount = 5,
            IncludedGroups = "Missing\nBroken\nRough",
            PickSourceStateKey = "qa_backlog",
            PickExcludeStateKey = "blocked_items",
            PickBlockStateKey = "blocked_items",
            PickBlockDisplayLabel = "Blocked items",
            PickBlockRemoveLabel = "Unblock"
        });

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV8 =
    [
        WebsiteStepsV2[0],
        WebsiteStepsV2[1],
        WebsiteMemoryPasteQaStep,
        WebsiteMemoryBatchPickStep,
        new("copy-batch-prompt", new DevWorkflowStep
        {
            SortOrder = 4, StepType = "Copy", Title = "Copy Batch Prompt", Text = WebsiteArcPrompt
        }),
        CreatePasteTaskPlanStep(5),
        CreateCopyCodexPromptStep(6),
        .. CreateWebsiteCompletionTail(7)
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStepsV9 =
    [
        .. WebsiteStepsV8,
        .. CreateWebsiteVerificationSteps(11, "{output.picked}")
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteManualTaskSteps =
    [
        CheckGitStep,
        new("create-manual-task-prompt", new DevWorkflowStep
        {
            SortOrder = 1,
            StepType = "Wrap & Copy",
            Title = "Generate manual task prompt",
            Text = "Describe what you want done. This will be wrapped in a prompt for the LLM to generate a Codex-ready task.",
            WrapPrefix = WebsiteManualTaskPrefix,
            WrapSuffix = WebsiteManualTaskSuffix
        }),
        CreatePasteTaskPlanStep(2),
        CreateCopyCodexPromptStep(3),
        .. CreateWebsiteCompletionTail(4)
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteAddMissingFeatureStepsV1 =
    [
        CheckGitStep,
        new("paste-qa-report", new DevWorkflowStep
        {
            SortOrder = 1,
            StepType = "Paste list",
            Title = "Paste QA report",
            OutputName = "qa_items"
        }),
        new("pick-missing-feature", new DevWorkflowStep
        {
            SortOrder = 2,
            StepType = "Pick items",
            Title = "Pick a missing feature",
            InputName = "qa_items",
            OutputName = "missing_feature",
            PickCount = 1,
            IncludedGroups = "Missing"
        }),
        new("copy-missing-progress-qa", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Copy",
            Title = "Copy missing progress QA",
            Text = WebsiteMissingProgressQaPrompt
        }),
        new("copy-next-missing-task", new DevWorkflowStep
        {
            SortOrder = 4,
            StepType = "Wrap & Copy",
            Title = "Paste progress QA and copy next task",
            Text = "Paste the focused QA result. It will be wrapped in the next-task planning prompt.",
            WrapPrefix = WebsiteMissingTaskPrefix,
            WrapSuffix = WebsiteMissingTaskSuffix
        }),
        CreatePasteTaskPlanStep(5),
        CreateCopyCodexPromptStep(6),
        .. CreateWebsiteCompletionTail(7)
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteAddMissingFeatureSteps =
    [
        WebsiteAddMissingFeatureStepsV1[0],
        new("paste-qa-report-memory-v2", new DevWorkflowStep
        {
            SortOrder = 1,
            StepType = "Paste list",
            Title = "Paste QA report",
            OutputName = "qa_items",
            ListSaveStateKey = "qa_backlog",
            ListSaveMode = "replace",
            ListExcludeStateKey = "blocked_items",
            ListStateDisplayLabel = "QA report"
        }),
        new("pick-missing-feature-memory-v2", new DevWorkflowStep
        {
            SortOrder = 2,
            StepType = "Pick items",
            Title = "Pick a missing feature",
            OutputName = "missing_feature",
            PickCount = 1,
            IncludedGroups = "Missing",
            PickSourceStateKey = "qa_backlog",
            PickExcludeStateKey = "blocked_items",
            PickBlockStateKey = "blocked_items",
            PickBlockDisplayLabel = "Blocked items",
            PickBlockRemoveLabel = "Unblock"
        }),
        .. WebsiteAddMissingFeatureStepsV1.Skip(3)
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteAddMissingFeatureStepsV3 =
    [
        WebsiteAddMissingFeatureSteps[0],
        new("paste-qa-report-focus-v3", new DevWorkflowStep
        {
            SortOrder = 1, StepType = "Paste list", Title = "Paste QA report",
            OutputName = "qa_items", ListSaveStateKey = "qa_backlog", ListSaveMode = "replace",
            ListExcludeStateKey = "blocked_items", ListStateDisplayLabel = "QA report",
            ConditionStateKey = "missing_focus_title", ConditionMode = "empty",
            ConditionReason = "a feature is already in focus"
        }),
        new("choose-missing-feature-v3", new DevWorkflowStep
        {
            SortOrder = 2, StepType = "Pick items", Title = "Choose a missing feature",
            OutputName = "missing_feature", PickCount = 1, PickMode = "choose",
            IncludedGroups = "Missing", PickSourceStateKey = "qa_backlog",
            PickExcludeStateKey = "blocked_items", PickBlockStateKey = "blocked_items",
            PickBlockDisplayLabel = "Blocked items", PickBlockRemoveLabel = "Unblock",
            ConditionStateKey = "missing_focus_title", ConditionMode = "empty",
            ConditionReason = "a feature is already in focus",
            CompletionActionsJson = """
            [{"SortOrder":0,"Operation":"set","StateKey":"missing_focus_title","StateKind":"text","ValueTemplate":"{output.missing_feature.title}","DisplayLabel":"Focus","ShowOnHeader":true,"HeaderTemplate":"Focus: {state.missing_focus_title} ({state.missing_focus_tasks} tasks)","HeaderVisibilityKey":"missing_focus_title"},{"SortOrder":1,"Operation":"set","StateKey":"missing_focus_detail","StateKind":"text","ValueTemplate":"{output.missing_feature.detail}"},{"SortOrder":2,"Operation":"set","StateKey":"missing_focus_tasks","StateKind":"number","ValueTemplate":"0"},{"SortOrder":3,"Operation":"clear","StateKey":"missing_focus_qa","StateKind":"text"}]
            """
        }),
        new("copy-missing-progress-qa-focus-v3", new DevWorkflowStep
        {
            SortOrder = 3, StepType = "Copy", Title = "Copy missing progress QA",
            Text = WebsiteMissingProgressQaPromptV3
        }),
        new("paste-missing-progress-qa-v3", new DevWorkflowStep
        {
            SortOrder = 4, StepType = "Wrap & Copy", Title = "Paste progress QA",
            Text = "Paste the focused QA result.", WrapPrefix = "", WrapSuffix = "",
            CompletionActionsJson = """
            [{"SortOrder":0,"Operation":"set","StateKey":"missing_focus_qa","StateKind":"text","ValueTemplate":"{input}"}]
            """
        }),
        new("copy-next-missing-task-focus-v3", new DevWorkflowStep
        {
            SortOrder = 5, StepType = "Copy", Title = "Copy next missing-feature task",
            Text = WebsiteMissingTaskPromptV3
        }),
        CreatePasteTaskPlanStep(6),
        CreateCopyCodexPromptStep(7),
        .. CreateWebsiteCompletionTail(8),
        new("choose-missing-feature-next-v3", new DevWorkflowStep
        {
            SortOrder = 12, StepType = "Choice", Title = "Choose what happens next",
            ChoicePrompt = "What next for this feature?",
            ChoicesJson = WebsiteMissingFeatureChoicesJson
        })
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteAddMissingFeatureStepsV4 =
    [
        .. WebsiteAddMissingFeatureStepsV3.Take(WebsiteAddMissingFeatureStepsV3.Count - 1),
        .. CreateWebsiteVerificationSteps(12,
            "Title: {state.missing_focus_title}\n{output.missing_feature}"),
        new("choose-missing-feature-next-v3", new DevWorkflowStep
        {
            SortOrder = 15, StepType = "Choice", Title = "Choose what happens next",
            ChoicePrompt = "What next for this feature?",
            ChoicesJson = WebsiteMissingFeatureChoicesJson
        })
    ];

    private static readonly IReadOnlyList<DevWorkflowVariableSeed> WebsiteWorkflowVariables =
    [
        new("site_url", "The website address to test"),
        new(
            "deploy_check_url",
            "Page where you can see whether the latest deploy finished, e.g. your Vercel deployments page https://vercel.com/<team>/~/deployments, or the live site."),
        new(
            "deploy_command",
            "Command that deploys this project, run in its folder")
    ];

    private static readonly IReadOnlyList<DevWorkflowProjectMemorySeed> WebsiteProjectMemory =
    [
        new("task_target", "number", "Task target"),
        new("tasks_done", "number", "Tasks done", "0", true,
            "Tasks done: {state.tasks_done}/{state.task_target}", "task_target",
            "Tasks done: {state.tasks_done}")
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteInvestigateStuckSteps =
    [
        CheckGitStep,
        new("copy-investigation-prompt", new DevWorkflowStep
        {
            SortOrder = 1, StepType = "Wrap & Copy", Title = "Investigate stuck symptom",
            Text = "Describe the recurring symptom and include any related files or code paths.",
            WrapPrefix = WebsiteInvestigationPromptPrefix,
            WrapSuffix = WebsiteInvestigationPromptSuffix,
            AppendConstraints = true
        })
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteNextTaskSteps =
    [
        CheckGitStep,
        new("copy-next-task-prompt", new DevWorkflowStep
        {
            SortOrder = 1, StepType = "Copy", Title = "Copy next task prompt",
            Text = WebsiteNextTaskPrompt
        }),
        new("paste-next-task", new DevWorkflowStep
        {
            SortOrder = 2, StepType = "Paste sections", Title = "Paste next task",
            SectionsJson = NextTaskSections
        }),
        CreateCopyCodexPromptStep(3),
        .. CreateWebsiteCompletionTail(4),
        .. CreateWebsiteVerificationSteps(8, "Title: {output.arc_title}")
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteStuckAnalysisSteps =
    [
        new("copy-stuck-analysis", new DevWorkflowStep
        {
            SortOrder = 0, StepType = "Copy", Title = "Copy stuck analysis",
            Text = WebsiteStuckAnalysisPrompt
        }),
        new("paste-stuck-analysis", new DevWorkflowStep
        {
            SortOrder = 1, StepType = "Paste JSON", Title = "Paste analysis result",
            OutputName = "stuck_analysis",
            JsonMappingsJson = StuckAnalysisMappings,
            CompletionActionsJson = """
            [{"SortOrder":0,"Operation":"set","StateKey":"stuck_risk","StateKind":"text","ValueTemplate":"{output.stuck_rating}","DisplayLabel":"Stuck risk","ShowOnHeader":true,"HeaderTemplate":"Stuck risk: {state.stuck_risk}","HeaderVisibilityKey":"stuck_risk"},{"SortOrder":1,"Operation":"set","StateKey":"stuck_analysis","StateKind":"text","ValueTemplate":"{output.stuck_analysis_json}","DisplayLabel":"Stuck analysis"}]
            """
        })
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WebsiteUpdateSummarySteps =
    [
        new("copy-summary-prompt", new DevWorkflowStep
        {
            SortOrder = 0, StepType = "Copy", Title = "Copy update summary prompt",
            Text = WebsiteUpdateSummaryPrompt
        }),
        new("paste-summary", new DevWorkflowStep
        {
            SortOrder = 1, StepType = "Wrap & Copy", Title = "Paste summary result",
            Text = "Paste the complete summary.",
            CompletionActionsJson = """
            [{"SortOrder":0,"Operation":"set","StateKey":"project_summary","StateKind":"text","ValueTemplate":"{input}","DisplayLabel":"Project summary"},{"SortOrder":1,"Operation":"set","StateKey":"tasks_since_summary","StateKind":"number","ValueTemplate":"0","DisplayLabel":"Since summary","ShowOnHeader":true}]
            """
        })
    ];

    private static readonly IReadOnlyList<DevWorkflowCompletionActionSeed>
        WebsiteBuilderCompletionActions = CreateWebsiteCompletionActions("{output.picked_count}");

    private static readonly IReadOnlyList<DevWorkflowCompletionActionSeed>
        WebsiteSingleTaskCompletionActions = CreateWebsiteCompletionActions("1");

    private static readonly IReadOnlyList<DevWorkflowCompletionActionSeed>
        WebsiteMissingFeatureCompletionActions =
    [
        .. WebsiteSingleTaskCompletionActions,
        new("increment-missing-focus-tasks-v3", new DevWorkflowCompletionAction
        {
            SortOrder = 3, Operation = "increment", StateKey = "missing_focus_tasks",
            StateKind = "number", ValueTemplate = "1"
        })
    ];

    private const string WriteTaskBriefsPrompt = """
    This is a READ-ONLY task: read the codebase, but do not change, build, or commit anything.

    For each task in the JSON below, inspect the relevant code and write a structured brief.

    {output.to_brief:json}

    Return ONLY a JSON code block in this exact shape:

    ```json
    { "items": [ { "id": "<item_key exactly as given>", "title": "<title>", "brief": "Goal: …\nChanges: …\nTouches: <pages/services/models/files>\nDepends on: <ids or none>\nConflicts with: <ids or none>\nSize: S|M|L\nRisks: …" } ] }
    ```

    Use the item_key values as ids. Keep each brief under approximately 120 words. Base "Touches" on actual files you found in the codebase, and mark uncertainty explicitly.

    Project context:
    {project.context}

    {project.constraints}
    """;

    private static readonly DevWorkflowStepSeed WriteTaskBriefsReviewStepV1 =
        new("review-briefs", new DevWorkflowStep
        {
            SortOrder = 4,
            StepType = "Review list",
            Title = "Review briefs",
            InputName = "briefs",
            ReviewTargetItemKeyField = "id",
            ReviewButtonsJson = """
            [{"Label":"Save","AlsoApplyToAll":true,"ApplyAllLabel":"Save all","Action":{"Operation":"set item field","ItemFieldName":"brief","ValueTemplate":"{item.brief}"}},{"Label":"Skip","Action":{"Operation":"none"}}]
            """
        });

    private static readonly DevWorkflowStepSeed WriteTaskBriefsReviewStepV2 =
        new("review-briefs-compact-v2", new DevWorkflowStep
        {
            SortOrder = 4,
            StepType = "Review list",
            Title = "Review briefs",
            InputName = "briefs",
            ReviewTargetItemKeyField = "id",
            ReviewButtonsJson = """
            [{"Label":"Save","AlsoApplyToAll":true,"ApplyAllLabel":"Save all","Action":{"Operation":"set item field","ItemFieldName":"brief","ValueTemplate":"{item.brief}"}},{"Label":"Skip","Action":{"Operation":"none"}}]
            """,
            ReviewCompactLayout = true,
            ReviewDisplayFields = "brief",
            ReviewHiddenFields = "id"
        });

    private static readonly IReadOnlyList<DevWorkflowStepSeed> WriteTaskBriefsSteps =
    [
        new("read-bundle-pool", new DevWorkflowStep
        {
            SortOrder = 0,
            StepType = "Read items",
            Title = "Read task pool",
            ItemQueryName = "bundle-pool",
            OutputName = "pool"
        }),
        new("choose-tasks", new DevWorkflowStep
        {
            SortOrder = 1,
            StepType = "Pick items",
            Title = "Choose tasks to brief",
            InputName = "pool",
            OutputName = "to_brief",
            PickMode = "choose",
            PickCount = 10,
            PickFilterField = "brief",
            PickFilterMode = "empty"
        }),
        new("copy-brief-prompt", new DevWorkflowStep
        {
            SortOrder = 2,
            StepType = "Copy",
            Title = "Copy brief prompt",
            Text = WriteTaskBriefsPrompt
        }),
        new("paste-briefs", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Paste list",
            Title = "Paste briefs",
            OutputName = "briefs"
        }),
        WriteTaskBriefsReviewStepV2
    ];

    private const string BundleNextTaskFitPrompt = """
    Project context:
    {project.context}

    Decide which tasks from the available pool can be bundled into the same single Codex run as the next task.

    Next task:
    {output.next:json}

    Available pool:
    {output.pool:json}

    Rules:
    - Always include the next task.
    - Bundle only tasks that are independent of each other. Prefer tasks that touch the same pages, services, or files.
    - Never bundle a task whose "Depends on" names an unfinished task outside the bundle, or whose "Conflicts with" names a bundled task.
    - Keep the total size reasonable for one run: about one L, or up to three M, or up to five S, including the next task.
    - Be conservative with tasks that have an empty brief, and say that the missing brief is the reason for caution.
    - Cover every task in the available pool.

    Return ONLY a JSON code block in this exact shape:

    ```json
    { "items": [ { "id": "<item_key exactly as given>", "title": "<title>", "decision": "Bundle|Skip", "reason": "one sentence" } ] }
    ```
    """;

    private const string BundleTasksFitPromptV3 = """
    Project context:
    {project.context}

    Decide which additional tasks can be bundled into the same single Codex run as the tasks already chosen.

    These tasks are already chosen and must be in the bundle:
    {output.chosen:json}

    Consider adding tasks from the following pool (exclude the chosen ones):
    {output.pool:json}

    Rules:
    - The already chosen tasks must all stay in the bundle.
    - Bundle only tasks that are independent of each other. Prefer tasks that touch the same pages, services, or files.
    - Never bundle a task whose "Depends on" names an unfinished task outside the bundle, or whose "Conflicts with" names a bundled task.
    - Keep the total size reasonable for one run: about one L, or up to three M, or up to five S, including the chosen tasks.
    - Be conservative with tasks that have an empty brief, and say that the missing brief is the reason for caution.
    - Cover every non-chosen task in the available pool.

    Return ONLY a JSON code block in this exact shape:

    ```json
    { "items": [ { "id": "<item_key exactly as given>", "title": "<title>", "decision": "Bundle|Skip", "reason": "one sentence" } ] }
    ```
    """;

    private const string BundleTasksFitPromptV4 = """
    Project context:
    {project.context}

    Decide which additional tasks can be bundled into the same single Codex run as the tasks already chosen.

    These tasks are already chosen and must be in the bundle:
    {output.chosen:json}

    Consider adding tasks from the following pool (the chosen tasks have already been removed):
    {output.pool:json:exclude=chosen}

    Rules:
    - The already chosen tasks must all stay in the bundle.
    - Bundle only tasks that are independent of each other. Prefer tasks that touch the same pages, services, or files.
    - Never bundle a task whose "Depends on" names an unfinished task outside the bundle, or whose "Conflicts with" names a bundled task.
    - Keep the total size reasonable for one run: about one L, or up to three M, or up to five S, including the chosen tasks.
    - Be conservative with tasks that have an empty brief, and say that the missing brief is the reason for caution.
    - Cover every task in the remaining pool.

    Return ONLY a JSON code block in this exact shape:

    ```json
    { "items": [ { "id": "<item_key exactly as given>", "title": "<title>", "decision": "Bundle|Skip", "reason": "one sentence" } ] }
    ```
    """;

    private const string BundleTasksIdeasPrompt = """
    Project context:
    {project.context}

    Propose 2–4 useful task bundles from this pool:
    {output.pool:json}

    Each bundle must be a set of tasks that fits into one Codex run.

    Rules:
    - Bundle only tasks that are independent of each other. Prefer tasks that touch the same pages, services, or files.
    - Never include a task whose "Depends on" names an unfinished task outside its bundle, or whose "Conflicts with" names another task in its bundle.
    - Keep each bundle's total size reasonable for one run: about one L, or up to three M, or up to five S.
    - Be conservative with tasks that have an empty brief, and say that the missing brief is the reason for caution.
    - Name each proposed bundle and give one sentence explaining why each task belongs in it.
    - List only tasks that belong to a proposed bundle.

    Reply ONLY with a JSON code block in this exact shape:

    ```json
    { "items": [ { "id": "<item_key>", "title": "...", "bundle": "<bundle name>", "reason": "one sentence" } ] }
    ```
    """;

    private const string BundleTasksIdeasPromptV2 = """
    Project context:
    {project.context}

    Already chosen (must be included in every bundle you propose; may be empty):
    {output.chosen:json}

    Pool:
    {output.pool:json:exclude=chosen}

    When chosen tasks exist, propose 2–4 alternative bundles. Each bundle is the chosen tasks plus tasks from the pool that fit with them. When no tasks are chosen, propose 2–4 useful bundles from the pool.

    Rules:
    - Bundle only tasks that are independent of each other. Prefer tasks that touch the same pages, services, or files.
    - Never include a task whose "Depends on" names an unfinished task outside its bundle, or whose "Conflicts with" names another task in its bundle.
    - Keep each bundle's total size reasonable for one run: about one L, or up to three M, or up to five S, including the already chosen tasks.
    - Be conservative with tasks that have an empty brief, and say that the missing brief is the reason for caution.
    - Name each proposed bundle and give one sentence explaining why each task belongs in it.
    - List only pool tasks that belong to a proposed bundle. Do not list the already chosen tasks in the reply.

    Reply ONLY with a JSON code block in this exact shape:

    ```json
    { "items": [ { "id": "<item_key>", "title": "...", "bundle": "<bundle name>", "reason": "one sentence" } ] }
    ```
    """;

    private const string BundleTasksExplorationPrompt = """
    READ-ONLY: explore the codebase, do not change, build or commit anything.

    Project context:
    {project.context}

    These tasks are chosen for the next run:
    {output.chosen:json}

    Find the code they touch.

    From this pool, list existing tasks that touch the same code and can safely be done in the same run:
    {output.pool:json:exclude=chosen}

    Existing tasks must be independent, have no ordering dependency, and keep the total run to a reasonable size.

    Also list up to 5 NEW small improvements you noticed in that same code—bugs, inconsistencies, missing handling, or cleanups—that are worth doing in the same run.

    For every item, give a one-sentence reason and the files involved. Size each item S, M, or L. Keep the whole run within about one L, three M, or five S, including the chosen tasks.

    Reply ONLY with a JSON code block in this exact shape:

    ```json
    { "items": [ { "kind": "existing|new", "id": "<item_key for existing, empty for new>", "title": "...", "brief": "Goal/Changes/Touches/Size for new items", "files": "...", "size": "S|M|L", "reason": "..." } ] }
    ```

    Project constraints:
    {project.constraints}
    """;

    private const string BundleTasksExplorationPromptV2 = """
    READ-ONLY: explore the codebase, do not change, build or commit anything.

    Project context:
    {project.context}

    These tasks are planned for the next run:
    {output.bundle:json}

    Find the code they touch.

    From this pool, list existing tasks that touch the same code and can safely be done in the same run:
    {output.pool:json:exclude=bundle}

    Existing tasks must be independent, have no ordering dependency, and keep the total run to a reasonable size.

    Also list up to 5 NEW small improvements you noticed in that same code—bugs, inconsistencies, missing handling, or cleanups—that are worth doing in the same run.

    For every item, give a one-sentence reason and the files involved. Size each item S, M, or L. Keep the whole run within about one L, three M, or five S, including the planned tasks.

    Reply ONLY with a JSON code block in this exact shape:

    ```json
    { "items": [ { "kind": "existing|new", "id": "<item_key for existing, empty for new>", "title": "...", "brief": "Goal/Changes/Touches/Size for new items", "files": "...", "size": "S|M|L", "reason": "..." } ] }
    ```

    Project constraints:
    {project.constraints}
    """;

    private const string BundleNextTaskCombinedPromptPrefix = """
    Project context:
    {project.context}

    Turn the tasks in the JSON below into ONE Codex implementation prompt with one numbered section per task.
    Use each task's title, notes, and brief when writing its section.

    {output.bundle:json}

    The Codex prompt must tell Codex to:
    - Implement each numbered section independently.
    - Report for each section what changed and whether that section is complete.
    - List test steps for each section.
    """;

    private const string BundleNextTaskCombinedPromptSuffix = """
    {project.closing}

    {project.constraints}
    """;

    private static readonly DevWorkflowStepSeed BundleNextTaskReadPoolStepV1 =
        new("read-bundle-pool", new DevWorkflowStep
        {
            SortOrder = 1,
            StepType = "Read items",
            Title = "Read task pool",
            ItemQueryName = "bundle-pool",
            OutputName = "pool"
        });

    private static readonly DevWorkflowStepSeed BundleNextTaskReadPoolStepV2 =
        new("read-bundle-pool-limit-candidates-v2", new DevWorkflowStep
        {
            SortOrder = 1,
            StepType = "Read items",
            Title = "Read task pool",
            ItemQueryName = "bundle-pool",
            OutputName = "pool",
            ReadLimitField = "role",
            ReadLimitValue = "candidate",
            ReadLimitCount = 10
        });

    private static readonly DevWorkflowStepSeed BundleTasksReadPoolStepV3 =
        new("read-bundle-pool-all-candidates-v3", new DevWorkflowStep
        {
            SortOrder = 1,
            StepType = "Read items",
            Title = "Read task pool",
            ItemQueryName = "bundle-pool",
            OutputName = "pool"
        });

    private static readonly IReadOnlyList<DevWorkflowStepSeed> BundleNextTaskStepsV2 =
    [
        new("check-git-optional", new DevWorkflowStep
        {
            SortOrder = 0,
            StepType = "Check",
            Title = "Check git (optional)",
            CheckKind = "GitUpToDate",
            Text = "Check that the project folder is up to date before planning the bundled run."
        }),
        BundleNextTaskReadPoolStepV2,
        new("pick-next-task", new DevWorkflowStep
        {
            SortOrder = 2,
            StepType = "Pick items",
            Title = "Take next task",
            InputName = "pool",
            OutputName = "next",
            PickMode = "first",
            PickCount = 1
        }),
        new("copy-fit-check-prompt", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Copy",
            Title = "Copy fit-check prompt",
            Text = BundleNextTaskFitPrompt
        }),
        new("paste-suggestions", new DevWorkflowStep
        {
            SortOrder = 4,
            StepType = "Paste list",
            Title = "Paste bundle suggestions",
            OutputName = "suggestions"
        }),
        new("review-suggestions", new DevWorkflowStep
        {
            SortOrder = 5,
            StepType = "Review list",
            Title = "Review bundle suggestions",
            InputName = "suggestions",
            ReviewTargetItemKeyField = "id",
            ReviewButtonsJson = """
            [{"Label":"Accept","AlsoApplyToAll":true,"ApplyAllLabel":"Accept all suggested","ApplyAllField":"decision","ApplyAllValue":"Bundle","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Action":{"Operation":"remove from output","StateKey":"bundle"}}]
            """
        }),
        new("copy-combined-prompt", new DevWorkflowStep
        {
            SortOrder = 6,
            StepType = "Wrap & Copy",
            Title = "Copy combined prompt",
            Text = "Build one Codex prompt from the accepted bundle.",
            WrapPrefix = BundleNextTaskCombinedPromptPrefix,
            WrapSuffix = BundleNextTaskCombinedPromptSuffix,
            WrapTemplateOnly = true
        }),
        new("paste-codex-result", new DevWorkflowStep
        {
            SortOrder = 7,
            StepType = "Paste sections",
            Title = "Paste Codex result",
            SectionsJson = """
            [{"Label":"COMMIT MESSAGE","OutputName":"commit_message","Required":false}]
            """
        }),
        new("git-commit-push", new DevWorkflowStep
        {
            SortOrder = 8,
            StepType = "Git commit & push",
            Title = "Commit & push (optional)",
            Text = "{output.commit_message}"
        }),
        new("mark-tasks-done", new DevWorkflowStep
        {
            SortOrder = 9,
            StepType = "Review list",
            Title = "Mark tasks done",
            InputName = "bundle",
            ReviewButtonsJson = """
            [{"Label":"Done","AlsoApplyToAll":true,"ApplyAllLabel":"Done all","Action":{"Operation":"invoke item action","ItemActionName":"complete"}},{"Label":"Not done","Action":{"Operation":"none"}}]
            """
        })
    ];

    private static readonly DevWorkflowStepSeed BundleTasksChooseStepV3 =
        new("choose-tasks-v3", new DevWorkflowStep
        {
            SortOrder = 2,
            StepType = "Pick items",
            Title = "Choose tasks",
            InputName = "pool",
            OutputName = "chosen",
            PickMode = "choose",
            PickCount = 10,
            PickGroupField = "role",
            PickGroupLabelsJson = """
            {"next":"Pending","sequence":"Pending","candidate":"Top candidates","added":"Added"}
            """,
            PickGroupBadgesJson = """
            {"next":"next"}
            """,
            PickAllowSourceSearch = true,
            PickAllowSourceCreate = true
        });

    private static readonly DevWorkflowStepSeed BundleTasksChooseStepV4 =
        new("choose-tasks-allow-empty-v4", new DevWorkflowStep
        {
            SortOrder = 2,
            StepType = "Pick items",
            Title = "Choose tasks",
            InputName = "pool",
            OutputName = "chosen",
            PickMode = "choose",
            PickCount = 10,
            PickGroupField = "role",
            PickGroupLabelsJson = """
            {"next":"Pending","sequence":"Pending","candidate":"Top candidates","added":"Added"}
            """,
            PickGroupBadgesJson = """
            {"next":"next"}
            """,
            PickAllowSourceSearch = true,
            PickAllowSourceCreate = true,
            PickAllowEmpty = true,
            PickEmptyHint = "Choose nothing to ask the AI for bundle ideas."
        });

    private static readonly DevWorkflowStepSeed BundleTasksFitPromptStepV3 =
        new("copy-fit-check-prompt-v3", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Copy",
            Title = "Copy fit-check prompt",
            Text = BundleTasksFitPromptV3
        });

    private static readonly DevWorkflowStepSeed BundleTasksFitPromptStepV4 =
        new("copy-fit-check-prompt-exclude-chosen-v4", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Copy",
            Title = "Copy fit-check prompt",
            Text = BundleTasksFitPromptV4
        });

    private static readonly DevWorkflowStepSeed BundleTasksFitPromptStepV5 =
        new("copy-fit-check-prompt-when-chosen-v5", new DevWorkflowStep
        {
            SortOrder = 6,
            StepType = "Copy",
            Title = "Copy fit-check prompt",
            Text = BundleTasksFitPromptV4,
            ConditionOutputName = "chosen",
            ConditionMode = "not empty",
            ConditionReason = "no starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksPasteSuggestionsStepV3 =
        new("paste-suggestions-v3", new DevWorkflowStep
        {
            SortOrder = 4,
            StepType = "Paste list",
            Title = "Paste suggestions",
            OutputName = "suggestions"
        });

    private static readonly DevWorkflowStepSeed BundleTasksPasteSuggestionsStepV4 =
        new("paste-suggestions-when-chosen-v4", new DevWorkflowStep
        {
            SortOrder = 7,
            StepType = "Paste list",
            Title = "Paste suggestions",
            OutputName = "suggestions",
            ConditionOutputName = "chosen",
            ConditionMode = "not empty",
            ConditionReason = "no starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksReviewStepV3 =
        new("review-suggestions-v3", new DevWorkflowStep
        {
            SortOrder = 5,
            StepType = "Review list",
            Title = "Select from recommendations",
            InputName = "suggestions",
            ReviewTargetItemKeyField = "id",
            ReviewInitialItemsInput = "chosen",
            ReviewInitialCollectOutput = "bundle",
            ReviewButtonsJson = """
            [{"Label":"Accept","AlsoApplyToAll":true,"ApplyAllLabel":"Accept all suggested","ApplyAllField":"decision","ApplyAllValue":"Bundle","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Action":{"Operation":"remove from output","StateKey":"bundle"}}]
            """
        });

    private static readonly DevWorkflowStepSeed BundleTasksReviewStepV4 =
        new("review-suggestions-compact-v4", new DevWorkflowStep
        {
            SortOrder = 5,
            StepType = "Review list",
            Title = "Select from recommendations",
            InputName = "suggestions",
            ReviewTargetItemKeyField = "id",
            ReviewInitialItemsInput = "chosen",
            ReviewInitialCollectOutput = "bundle",
            ReviewButtonsJson = """
            [{"Label":"Accept","AlsoApplyToAll":true,"ApplyAllLabel":"Accept all suggested","ApplyAllField":"decision","ApplyAllValue":"Bundle","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Action":{"Operation":"remove from output","StateKey":"bundle"}}]
            """,
            ReviewCompactLayout = true,
            ReviewGroupField = "decision",
            ReviewGroupsJson = """
            [{"Value":"Bundle","Label":"Bundle","StartCollapsed":false},{"Value":"Skip","Label":"Skip","StartCollapsed":true}]
            """,
            ReviewDisplayFields = "decision\nreason",
            ReviewHiddenFields = "id"
        });

    private static readonly DevWorkflowStepSeed BundleTasksReviewStepV5 =
        new("review-suggestions-when-chosen-v5", new DevWorkflowStep
        {
            SortOrder = 8,
            StepType = "Review list",
            Title = "Select from recommendations",
            InputName = "suggestions",
            ReviewTargetItemKeyField = "id",
            ReviewInitialItemsInput = "chosen",
            ReviewInitialCollectOutput = "bundle",
            ReviewButtonsJson = """
            [{"Label":"Accept","AlsoApplyToAll":true,"ApplyAllLabel":"Accept all suggested","ApplyAllField":"decision","ApplyAllValue":"Bundle","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Action":{"Operation":"remove from output","StateKey":"bundle"}}]
            """,
            ReviewCompactLayout = true,
            ReviewGroupField = "decision",
            ReviewGroupsJson = """
            [{"Value":"Bundle","Label":"Bundle","StartCollapsed":false},{"Value":"Skip","Label":"Skip","StartCollapsed":true}]
            """,
            ReviewDisplayFields = "decision\nreason",
            ReviewHiddenFields = "id",
            ConditionOutputName = "chosen",
            ConditionMode = "not empty",
            ConditionReason = "no starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksExplorationPromptStepV6 =
        new("copy-exploration-prompt-v6", new DevWorkflowStep
        {
            SortOrder = 6,
            StepType = "Copy",
            Title = "Copy exploration prompt (Codex, read-only)",
            Text = BundleTasksExplorationPrompt,
            ConditionOutputName = "chosen",
            ConditionMode = "not empty",
            ConditionReason = "no starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksPasteExplorationStepV5 =
        new("paste-exploration-v5", new DevWorkflowStep
        {
            SortOrder = 7,
            StepType = "Paste list",
            Title = "Paste exploration",
            OutputName = "exploration",
            ConditionOutputName = "chosen",
            ConditionMode = "not empty",
            ConditionReason = "no starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksReviewExplorationStepV6 =
        new("review-exploration-v6", new DevWorkflowStep
        {
            SortOrder = 8,
            StepType = "Review list",
            Title = "Select from exploration",
            InputName = "exploration",
            ReviewTargetItemKeyField = "id",
            ReviewInitialItemsInput = "chosen",
            ReviewInitialCollectOutput = "bundle",
            ReviewButtonsJson = """
            [{"Label":"Accept","Field":"kind","Value":"existing","AlsoApplyToEachGroup":true,"ApplyGroupLabel":"Accept all","ApplyGroupField":"kind","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Field":"kind","Value":"existing","Action":{"Operation":"remove from output","StateKey":"bundle"}},{"Label":"Accept","Field":"kind","Value":"new","AlsoApplyToEachGroup":true,"ApplyGroupLabel":"Accept all","ApplyGroupField":"kind","Action":{"Operation":"create source item from row and collect","StateKey":"bundle","ItemFieldMappingsJson":"{\"title\":\"{item.title}\",\"notes\":\"{item.notes}\",\"brief\":\"{item.brief}\"}"}},{"Label":"Reject","Field":"kind","Value":"new","Action":{"Operation":"remove created source item from output","StateKey":"bundle"}}]
            """,
            ReviewCompactLayout = true,
            ReviewGroupField = "kind",
            ReviewGroupsJson = """
            [{"Value":"existing","Label":"From your tasks","StartCollapsed":false},{"Value":"new","Label":"New suggestions","StartCollapsed":false}]
            """,
            ReviewDisplayFields = "kind\nfiles\nsize\nreason\nbrief",
            ReviewHiddenFields = "id",
            ConditionOutputName = "chosen",
            ConditionMode = "not empty",
            ConditionReason = "no starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksIdeasPromptStep =
        new("copy-bundle-ideas-prompt-v1", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Copy",
            Title = "Copy bundle ideas prompt",
            Text = BundleTasksIdeasPrompt,
            ConditionOutputName = "chosen",
            ConditionMode = "empty",
            ConditionReason = "starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksPasteIdeasStep =
        new("paste-bundle-ideas-v1", new DevWorkflowStep
        {
            SortOrder = 4,
            StepType = "Paste list",
            Title = "Paste bundle ideas",
            OutputName = "ideas",
            ConditionOutputName = "chosen",
            ConditionMode = "empty",
            ConditionReason = "starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksChooseBundleStep =
        new("choose-a-bundle-v1", new DevWorkflowStep
        {
            SortOrder = 5,
            StepType = "Review list",
            Title = "Choose a bundle",
            InputName = "ideas",
            ReviewTargetItemKeyField = "id",
            ReviewButtonsJson = """
            [{"Label":"Accept","AlsoApplyToEachGroup":true,"ApplyGroupLabel":"Accept this bundle","ApplyGroupField":"bundle","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Action":{"Operation":"remove from output","StateKey":"bundle"}}]
            """,
            ReviewCompactLayout = true,
            ReviewGroupField = "bundle",
            ReviewDisplayFields = "bundle\nreason",
            ReviewHiddenFields = "id",
            ConditionOutputName = "chosen",
            ConditionMode = "empty",
            ConditionReason = "starting tasks were chosen"
        });

    private static readonly DevWorkflowStepSeed BundleTasksIdeasPromptStepV2 =
        new("copy-bundle-ideas-prompt-always-v2", new DevWorkflowStep
        {
            SortOrder = 3,
            StepType = "Copy",
            Title = "Copy bundle ideas prompt",
            Text = BundleTasksIdeasPromptV2
        });

    private static readonly DevWorkflowStepSeed BundleTasksPasteIdeasStepV2 =
        new("paste-bundle-ideas-always-v2", new DevWorkflowStep
        {
            SortOrder = 4,
            StepType = "Paste list",
            Title = "Paste bundle ideas",
            OutputName = "ideas"
        });

    private static readonly DevWorkflowStepSeed BundleTasksChooseBundleStepV2 =
        new("choose-a-bundle-always-v2", new DevWorkflowStep
        {
            SortOrder = 5,
            StepType = "Review list",
            Title = "Choose a bundle",
            InputName = "ideas",
            ReviewTargetItemKeyField = "id",
            ReviewInitialItemsInput = "chosen",
            ReviewInitialCollectOutput = "bundle",
            ReviewButtonsJson = """
            [{"Label":"Accept","AlsoApplyToEachGroup":true,"ApplyGroupLabel":"Accept this bundle","ApplyGroupField":"bundle","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Action":{"Operation":"remove from output","StateKey":"bundle"}}]
            """,
            ReviewCompactLayout = true,
            ReviewGroupField = "bundle",
            ReviewDisplayFields = "bundle\nreason",
            ReviewHiddenFields = "id"
        });

    private static readonly DevWorkflowStepSeed BundleTasksExplorationPromptStepV7 =
        new("copy-exploration-prompt-from-bundle-v7", new DevWorkflowStep
        {
            SortOrder = 6,
            StepType = "Copy",
            Title = "Copy exploration prompt (Codex, read-only)",
            Text = BundleTasksExplorationPromptV2,
            ConditionOutputName = "bundle",
            ConditionMode = "not empty",
            ConditionReason = "nothing chosen or accepted"
        });

    private static readonly DevWorkflowStepSeed BundleTasksPasteExplorationStepV6 =
        new("paste-exploration-from-bundle-v6", new DevWorkflowStep
        {
            SortOrder = 7,
            StepType = "Paste list",
            Title = "Paste exploration",
            OutputName = "exploration",
            ConditionOutputName = "bundle",
            ConditionMode = "not empty",
            ConditionReason = "nothing chosen or accepted"
        });

    private static readonly DevWorkflowStepSeed BundleTasksReviewExplorationStepV7 =
        new("review-exploration-from-bundle-v7", new DevWorkflowStep
        {
            SortOrder = 8,
            StepType = "Review list",
            Title = "Select from exploration",
            InputName = "exploration",
            ReviewTargetItemKeyField = "id",
            ReviewButtonsJson = """
            [{"Label":"Accept","Field":"kind","Value":"existing","AlsoApplyToEachGroup":true,"ApplyGroupLabel":"Accept all","ApplyGroupField":"kind","Action":{"Operation":"collect into output","StateKey":"bundle"}},{"Label":"Reject","Field":"kind","Value":"existing","Action":{"Operation":"remove from output","StateKey":"bundle"}},{"Label":"Accept","Field":"kind","Value":"new","AlsoApplyToEachGroup":true,"ApplyGroupLabel":"Accept all","ApplyGroupField":"kind","Action":{"Operation":"create source item from row and collect","StateKey":"bundle","ItemFieldMappingsJson":"{\"title\":\"{item.title}\",\"notes\":\"{item.notes}\",\"brief\":\"{item.brief}\"}"}},{"Label":"Reject","Field":"kind","Value":"new","Action":{"Operation":"remove created source item from output","StateKey":"bundle"}}]
            """,
            ReviewCompactLayout = true,
            ReviewGroupField = "kind",
            ReviewGroupsJson = """
            [{"Value":"existing","Label":"From your tasks","StartCollapsed":false},{"Value":"new","Label":"New suggestions","StartCollapsed":false}]
            """,
            ReviewDisplayFields = "kind\nfiles\nsize\nreason\nbrief",
            ReviewHiddenFields = "id",
            ConditionOutputName = "bundle",
            ConditionMode = "not empty",
            ConditionReason = "nothing chosen or accepted"
        });

    private static readonly IReadOnlyList<DevWorkflowStepSeed> BundleTasksFinalStepsV5 =
    [
        new("copy-combined-prompt", new DevWorkflowStep
        {
            SortOrder = 9,
            StepType = "Wrap & Copy",
            Title = "Copy combined prompt",
            Text = "Build one Codex prompt from the accepted bundle.",
            WrapPrefix = BundleNextTaskCombinedPromptPrefix,
            WrapSuffix = BundleNextTaskCombinedPromptSuffix,
            WrapTemplateOnly = true
        }),
        new("paste-codex-result", new DevWorkflowStep
        {
            SortOrder = 10,
            StepType = "Paste sections",
            Title = "Paste Codex result",
            SectionsJson = """
            [{"Label":"COMMIT MESSAGE","OutputName":"commit_message","Required":false}]
            """
        }),
        new("git-commit-push", new DevWorkflowStep
        {
            SortOrder = 11,
            StepType = "Git commit & push",
            Title = "Commit & push (optional)",
            Text = "{output.commit_message}"
        }),
        new("mark-tasks-done", new DevWorkflowStep
        {
            SortOrder = 12,
            StepType = "Review list",
            Title = "Mark tasks done",
            InputName = "bundle",
            ReviewButtonsJson = """
            [{"Label":"Done","AlsoApplyToAll":true,"ApplyAllLabel":"Done all","Action":{"Operation":"invoke item action","ItemActionName":"complete"}},{"Label":"Not done","Action":{"Operation":"none"}}]
            """
        })
    ];

    private static readonly IReadOnlyList<DevWorkflowStepSeed> BundleTasksStepsV6 =
    [
        BundleNextTaskStepsV2[0],
        BundleTasksReadPoolStepV3,
        BundleTasksChooseStepV4,
        BundleTasksIdeasPromptStepV2,
        BundleTasksPasteIdeasStepV2,
        BundleTasksChooseBundleStepV2,
        BundleTasksExplorationPromptStepV7,
        BundleTasksPasteExplorationStepV6,
        BundleTasksReviewExplorationStepV7,
        BundleTasksFinalStepsV5[0],
        BundleTasksFinalStepsV5[1],
        BundleTasksFinalStepsV5[2],
        BundleTasksFinalStepsV5[3]
    ];

    public static IReadOnlyList<DevWorkflowSeedDefinition> Seeds { get; } =
    [
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "bundle-next-task-flow", "Bundle tasks", [], BundleTasksStepsV6,
            Replacements:
            [
                new DevWorkflowSeedReplacement(
                    "read-bundle-pool",
                    BundleNextTaskReadPoolStepV1.Step,
                    BundleNextTaskReadPoolStepV2,
                    "Bundle tasks: candidate pool is now limited to 10 items.",
                    "Bundle tasks: customized Read task pool was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "read-bundle-pool-limit-candidates-v2",
                    BundleNextTaskReadPoolStepV2.Step,
                    BundleTasksReadPoolStepV3,
                    "Bundle tasks: Read task pool now includes every candidate.",
                    "Bundle tasks: customized Read task pool kept its candidate limit."),
                new DevWorkflowSeedReplacement(
                    "pick-next-task",
                    BundleNextTaskStepsV2[2].Step,
                    BundleTasksChooseStepV3,
                    "Bundle tasks: Take next task was replaced with Choose tasks.",
                    "Bundle tasks: customized Take next task was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "copy-fit-check-prompt",
                    BundleNextTaskStepsV2[3].Step,
                    BundleTasksFitPromptStepV3,
                    "Bundle tasks: fit-check prompt now uses your chosen starting tasks.",
                    "Bundle tasks: customized fit-check prompt was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "copy-fit-check-prompt-v3",
                    BundleTasksFitPromptStepV3.Step,
                    BundleTasksFitPromptStepV4,
                    "Bundle tasks: chosen tasks are now excluded from the fit-check pool.",
                    "Bundle tasks: customized fit-check prompt was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "paste-suggestions",
                    BundleNextTaskStepsV2[4].Step,
                    BundleTasksPasteSuggestionsStepV3,
                    "Bundle tasks: Paste bundle suggestions was renamed Paste suggestions.",
                    "Bundle tasks: customized Paste bundle suggestions was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "review-suggestions",
                    BundleNextTaskStepsV2[5].Step,
                    BundleTasksReviewStepV3,
                    "Bundle tasks: recommendations now start with the chosen tasks already collected.",
                    "Bundle tasks: customized recommendation review was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "review-suggestions-v3",
                    BundleTasksReviewStepV3.Step,
                    BundleTasksReviewStepV4,
                    "Bundle tasks: recommendation review now uses compact grouped rows.",
                    "Bundle tasks: customized recommendation review was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "choose-tasks-v3",
                    BundleTasksChooseStepV3.Step,
                    BundleTasksChooseStepV4,
                    "Bundle tasks: Choose tasks now allows continuing with none to ask for bundle ideas.",
                    "Bundle tasks: customized Choose tasks was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "copy-fit-check-prompt-exclude-chosen-v4",
                    BundleTasksFitPromptStepV4.Step,
                    BundleTasksFitPromptStepV5,
                    "Bundle tasks: fit-check prompt now runs only when starting tasks were chosen.",
                    "Bundle tasks: customized fit-check prompt was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "paste-suggestions-v3",
                    BundleTasksPasteSuggestionsStepV3.Step,
                    BundleTasksPasteSuggestionsStepV4,
                    "Bundle tasks: Paste suggestions now runs only when starting tasks were chosen.",
                    "Bundle tasks: customized Paste suggestions was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "review-suggestions-compact-v4",
                    BundleTasksReviewStepV4.Step,
                    BundleTasksReviewStepV5,
                    "Bundle tasks: recommendation review now runs only when starting tasks were chosen.",
                    "Bundle tasks: customized recommendation review was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "copy-fit-check-prompt-when-chosen-v5",
                    BundleTasksFitPromptStepV5.Step,
                    BundleTasksExplorationPromptStepV6,
                    "Bundle tasks: the fit-check was replaced with a read-only Codex exploration prompt.",
                    "Bundle tasks: customized fit-check prompt was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "paste-suggestions-when-chosen-v4",
                    BundleTasksPasteSuggestionsStepV4.Step,
                    BundleTasksPasteExplorationStepV5,
                    "Bundle tasks: Paste suggestions was replaced with Paste exploration.",
                    "Bundle tasks: customized Paste suggestions was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "review-suggestions-when-chosen-v5",
                    BundleTasksReviewStepV5.Step,
                    BundleTasksReviewExplorationStepV6,
                    "Bundle tasks: recommendation review now accepts existing tasks or creates new source items.",
                    "Bundle tasks: customized recommendation review was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "copy-bundle-ideas-prompt-v1",
                    BundleTasksIdeasPromptStep.Step,
                    BundleTasksIdeasPromptStepV2,
                    "Bundle tasks: bundle ideas now always runs and builds alternatives around chosen tasks.",
                    "Bundle tasks: customized bundle ideas prompt was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "paste-bundle-ideas-v1",
                    BundleTasksPasteIdeasStep.Step,
                    BundleTasksPasteIdeasStepV2,
                    "Bundle tasks: Paste bundle ideas now always runs.",
                    "Bundle tasks: customized Paste bundle ideas was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "choose-a-bundle-v1",
                    BundleTasksChooseBundleStep.Step,
                    BundleTasksChooseBundleStepV2,
                    "Bundle tasks: Choose a bundle now starts with chosen tasks already collected.",
                    "Bundle tasks: customized Choose a bundle was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "copy-exploration-prompt-v6",
                    BundleTasksExplorationPromptStepV6.Step,
                    BundleTasksExplorationPromptStepV7,
                    "Bundle tasks: Codex exploration now starts from the accepted bundle.",
                    "Bundle tasks: customized exploration prompt was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "paste-exploration-v5",
                    BundleTasksPasteExplorationStepV5.Step,
                    BundleTasksPasteExplorationStepV6,
                    "Bundle tasks: Paste exploration now follows any non-empty bundle.",
                    "Bundle tasks: customized Paste exploration was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "review-exploration-v6",
                    BundleTasksReviewExplorationStepV6.Step,
                    BundleTasksReviewExplorationStepV7,
                    "Bundle tasks: exploration review now extends the current bundle without pre-collecting chosen tasks again.",
                    "Bundle tasks: customized exploration review was left unchanged.")
            ],
            PreviousWorkflowNames: ["Bundle next task"])),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "write-task-briefs-flow", "Write task briefs", [], WriteTaskBriefsSteps,
            Replacements:
            [
                new DevWorkflowSeedReplacement(
                    "review-briefs",
                    WriteTaskBriefsReviewStepV1.Step,
                    WriteTaskBriefsReviewStepV2,
                    "Write task briefs: review now uses compact rows.",
                    "Write task briefs: customized review was left unchanged.")
            ])),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-builder-flow", "Website builder flow",
            WebsiteWorkflowVariables,
            WebsiteStepsV9,
            new DevWorkflowSeedRecovery(
                "website-builder-flow-recovery-v4",
                ["website-builder-flow-v1", "website-builder-flow-v2", "website-builder-flow-v3"],
                [
                    new DevWorkflowSeedVersion(OriginalWebsiteSteps),
                    new DevWorkflowSeedVersion(WebsiteStepsV2),
                    new DevWorkflowSeedVersion(WebsiteStepsV3),
                    new DevWorkflowSeedVersion(WebsiteStepsV4),
                    new DevWorkflowSeedVersion(WebsiteStepsV5),
                    new DevWorkflowSeedVersion(WebsiteStepsV6),
                    new DevWorkflowSeedVersion(WebsiteStepsV7)
                ]),
            Replacements:
            [
                new DevWorkflowSeedReplacement(
                    "deploy",
                    WebsiteDeployCommandStep,
                    VercelDeployStep,
                    "Website builder flow: Deploy replaced with Deploy to Vercel.",
                    "Website builder flow: Deploy was changed or deleted, so it was left alone."),
                new DevWorkflowSeedReplacement(
                    "vercel-deploy",
                    VercelDeployStep.Step,
                    GuardedVercelDeployStep,
                    "Website builder flow: Deploy to Vercel now requires git to be up to date.",
                    "Website builder flow: Deploy to Vercel was changed or deleted, so its git guard was left alone."),
                new DevWorkflowSeedReplacement(
                    "vercel-deploy-git-guarded",
                    GuardedVercelDeployStep.Step,
                    GenericDeployStep,
                    "Website builder flow: Deploy to Vercel was replaced with Deploy.",
                    "Website builder flow: Deploy to Vercel was changed or deleted, so it was left alone."),
                new DevWorkflowSeedReplacement(
                    "check-deployment",
                    DeploymentConfirmationStep.Step,
                    ExplainedDeploymentConfirmationStep,
                    "Website builder flow: Check deployment now explains that it confirms the latest deploy.",
                    "Website builder flow: Check deployment was changed or deleted, so it was left alone."),
                new DevWorkflowSeedReplacement(
                    "paste-qa-report",
                    WebsiteStepsV2[2].Step,
                    WebsiteMemoryPasteQaStep,
                    "Website builder flow: Paste QA report now saves the filtered project backlog.",
                    "Website builder flow: customized Paste QA report was left unchanged."),
                new DevWorkflowSeedReplacement(
                    "pick-random-qa-batch",
                    WebsiteStepsV2[5].Step,
                    WebsiteMemoryBatchPickStep,
                    "Website builder flow: random batch now uses the project backlog and blocked list.",
                    "Website builder flow: customized random batch pick was left unchanged."),
                CommitHistoryReplacement("Website builder flow"),
                WebsiteVerificationReviewReplacement("Website builder flow", 13)
            ],
            CompletionActions: WebsiteBuilderCompletionActions,
            Removals:
            [
                new("remove-first-batch-pick-v2", "pick-first-qa-batch", WebsiteStepsV2[3].Step,
                    "Website builder flow: removed duplicate Pick 5 from QA report.",
                    "Website builder flow: customized Pick 5 from QA report was left unchanged."),
                new("remove-first-batch-prompt-v2", "copy-picked-qa-prompt", WebsiteStepsV2[4].Step,
                    "Website builder flow: removed duplicate Copy picked QA prompt.",
                    "Website builder flow: customized Copy picked QA prompt was left unchanged.")
            ],
            ProjectMemory: WebsiteProjectMemory)),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-manual-task-flow", "Website manual task",
            WebsiteWorkflowVariables,
            WebsiteManualTaskSteps,
            Replacements: [CommitHistoryReplacement("Website manual task")],
            CompletionActions: WebsiteSingleTaskCompletionActions)),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-add-missing-feature-flow", "Website add missing feature",
            WebsiteWorkflowVariables,
            WebsiteAddMissingFeatureStepsV4,
            Replacements:
            [
                new("paste-qa-report", WebsiteAddMissingFeatureStepsV1[1].Step,
                    WebsiteAddMissingFeatureSteps[1],
                    "Website add missing feature: Paste QA report now saves the filtered project backlog.",
                    "Website add missing feature: customized Paste QA report was left unchanged."),
                new("pick-missing-feature", WebsiteAddMissingFeatureStepsV1[2].Step,
                    WebsiteAddMissingFeatureSteps[2],
                    "Website add missing feature: Missing pick now uses the project backlog and blocked list.",
                    "Website add missing feature: customized Missing pick was left unchanged."),
                new("paste-qa-report-memory-v2", WebsiteAddMissingFeatureSteps[1].Step,
                    WebsiteAddMissingFeatureStepsV3[1],
                    "Website add missing feature: Paste QA report now skips when a feature is already in focus.",
                    "Website add missing feature: customized Paste QA report was left unchanged."),
                new("pick-missing-feature-memory-v2", WebsiteAddMissingFeatureSteps[2].Step,
                    WebsiteAddMissingFeatureStepsV3[2],
                    "Website add missing feature: Missing pick now lets you choose and remembers the focus.",
                    "Website add missing feature: customized Missing pick was left unchanged."),
                new("copy-missing-progress-qa", WebsiteAddMissingFeatureStepsV1[3].Step,
                    WebsiteAddMissingFeatureStepsV3[3],
                    "Website add missing feature: focused QA now uses the remembered feature and task count.",
                    "Website add missing feature: customized focused QA prompt was left unchanged."),
                new("copy-next-missing-task", WebsiteAddMissingFeatureStepsV1[4].Step,
                    WebsiteAddMissingFeatureStepsV3[4],
                    "Website add missing feature: progress QA is now remembered between runs.",
                    "Website add missing feature: customized progress QA step was left unchanged."),
                CommitHistoryReplacement("Website add missing feature"),
                WebsiteVerificationReviewReplacement("Website add missing feature", 14)
            ],
            CompletionActions: WebsiteMissingFeatureCompletionActions)),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-investigate-stuck-flow", "Website investigate stuck symptom",
            WebsiteWorkflowVariables, WebsiteInvestigateStuckSteps)),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-next-task-flow", "Website next task",
            WebsiteWorkflowVariables, WebsiteNextTaskSteps,
            Replacements: [WebsiteVerificationReviewReplacement("Website next task", 10)],
            CompletionActions: WebsiteSingleTaskCompletionActions)),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-stuck-analysis-flow", "Website stuck analysis",
            WebsiteWorkflowVariables, WebsiteStuckAnalysisSteps)),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-update-summary-flow", "Website update summary",
            WebsiteWorkflowVariables, WebsiteUpdateSummarySteps)),
        DevWorkflowService.NormalizeSeedDefinition(new DevWorkflowSeedDefinition(
            "website-setup-flow", "Website setup",
            [
                new("site_url", "The live production URL for this website"),
                new("git_user_name", "Name used for Git commits"),
                new("git_user_email", "Email used for Git commits"),
                new("github_repository", "GitHub repository URL")
            ],
            WebsiteSetupSteps(includeRepeatedGuideText: false),
            Replacements: WebsiteSetupGuideTextReplacements()))
    ];

    private static DevWorkflowStepSeed CreatePasteTaskPlanStep(int sortOrder) => new(
        "paste-task-plan",
        new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Paste sections",
            Title = "Paste task plan",
            SectionsJson = TaskPlanSections
        });

    private static DevWorkflowStepSeed CreateCopyCodexPromptStep(int sortOrder) => new(
        "copy-codex-prompt",
        new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Copy",
            Title = "Copy Codex prompt",
            Text = "{output.codex_prompt}"
        });

    private static DevWorkflowStepSeed CreatePasteCodexResultStep(int sortOrder) => new(
        "paste-codex-result",
        new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Paste sections",
            Title = "Paste Codex result",
            SectionsJson = CodexResultSections
        });

    private static DevWorkflowStepSeed CreateLegacyGitCommitPushStep(int sortOrder) => new(
        "git-commit-push",
        new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Git commit & push",
            Title = "Commit & push",
            Text = "{output.commit_message}"
        });

    private static DevWorkflowStepSeed CreateGitCommitPushStep(int sortOrder) => new(
        "git-commit-push-history-v2",
        new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Git commit & push",
            Title = "Commit & push",
            Text = "{output.commit_message}",
            CompletionActionsJson = """
            [{"Operation":"append log","StateKey":"commit_history","StateKind":"log","ValueTemplate":"{output.commit_message}","DisplayLabel":"Commit history"}]
            """
        });

    private static DevWorkflowSeedReplacement CommitHistoryReplacement(string workflowName) =>
        new(
            "git-commit-push",
            CreateLegacyGitCommitPushStep(0).Step,
            CreateGitCommitPushStep(0),
            $"{workflowName}: Commit & push now records commit history.",
            $"{workflowName}: customized Commit & push was left unchanged.");

    private static DevWorkflowStepSeed CreateGenericDeployStep(int sortOrder) => new(
        "deploy-method",
        new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Deploy",
            Title = "Deploy",
            RequireGitUpToDate = true
        });

    private static DevWorkflowStepSeed CreateExplainedDeploymentConfirmationStep(int sortOrder) => new(
        "check-deployment-explained",
        new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Check & confirm",
            Title = "Check deployment",
            Text = "Confirms that the latest deploy finished successfully before the workflow continues.",
            ConfirmUrlTemplate = "{var.deploy_check_url}",
            ConfirmSuccessLabel = "Deployed OK",
            ConfirmFailureLabel = "Deployment failed",
            ConfirmFailurePromptTemplate = WebsiteDeploymentFailurePrompt
        });

    private static IReadOnlyList<DevWorkflowStepSeed> CreateWebsiteCompletionTail(int firstSortOrder) =>
    [
        CreatePasteCodexResultStep(firstSortOrder),
        CreateGitCommitPushStep(firstSortOrder + 1),
        CreateGenericDeployStep(firstSortOrder + 2),
        CreateExplainedDeploymentConfirmationStep(firstSortOrder + 3)
    ];

    private static DevWorkflowStepSeed CreateWebsiteVerificationReviewStepV1(int sortOrder) =>
        new("review-verification-v1", new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Review list",
            Title = "Review verification",
            InputName = "verification",
            ReviewRulesJson = """
            [{"Field":"status","Value":"Done","Negate":false,"Action":{"Operation":"remove from list","StateKey":"qa_backlog","StateKind":"list","ValueTemplate":"{item.title}","DisplayLabel":"QA report"}}]
            """,
            ReviewButtonsJson = """
            [{"Label":"Block","Field":"status","Value":"Done","Negate":true,"Action":{"Operation":"append list","StateKey":"blocked_items","StateKind":"list","ValueTemplate":"{item}","DisplayLabel":"Blocked items"}}]
            """,
            ReviewPromptLabel = "Copy block-or-keep prompt",
            ReviewPromptField = "status",
            ReviewPromptValue = "Done",
            ReviewPromptNegate = true,
            ReviewPromptTemplate = WebsiteBlockOrKeepPrompt,
            CompletionActionsJson = """
            [{"Operation":"append log","StateKey":"batch_history","StateKind":"log","ValueTemplate":"{output.arc_title}: {count.Done} done / {count.Partial} partial / {count.Not done} not done\n\n{items}","DisplayLabel":"Batch history"}]
            """
        });

    private static DevWorkflowStepSeed CreateWebsiteVerificationReviewStepV2(int sortOrder) =>
        new("review-verification-compact-v2", new DevWorkflowStep
        {
            SortOrder = sortOrder,
            StepType = "Review list",
            Title = "Review verification",
            InputName = "verification",
            ReviewRulesJson = """
            [{"Field":"status","Value":"Done","Negate":false,"Action":{"Operation":"remove from list","StateKey":"qa_backlog","StateKind":"list","ValueTemplate":"{item.title}","DisplayLabel":"QA report"}}]
            """,
            ReviewButtonsJson = """
            [{"Label":"Block","Field":"status","Value":"Done","Negate":true,"Action":{"Operation":"append list","StateKey":"blocked_items","StateKind":"list","ValueTemplate":"{item}","DisplayLabel":"Blocked items"}}]
            """,
            ReviewPromptLabel = "Copy block-or-keep prompt",
            ReviewPromptField = "status",
            ReviewPromptValue = "Done",
            ReviewPromptNegate = true,
            ReviewPromptTemplate = WebsiteBlockOrKeepPrompt,
            CompletionActionsJson = """
            [{"Operation":"append log","StateKey":"batch_history","StateKind":"log","ValueTemplate":"{output.arc_title}: {count.Done} done / {count.Partial} partial / {count.Not done} not done\n\n{items}","DisplayLabel":"Batch history"}]
            """,
            ReviewCompactLayout = true,
            ReviewGroupField = "status",
            ReviewGroupsJson = """
            [{"Value":"Done","Label":"Done","StartCollapsed":false},{"Value":"Partial","Label":"Partial","StartCollapsed":true},{"Value":"Not done","Label":"Not done","StartCollapsed":true}]
            """,
            ReviewHiddenFields = "id"
        });

    private static DevWorkflowSeedReplacement WebsiteVerificationReviewReplacement(
        string workflowName, int sortOrder) => new(
        "review-verification-v1",
        CreateWebsiteVerificationReviewStepV1(sortOrder).Step,
        CreateWebsiteVerificationReviewStepV2(sortOrder),
        $"{workflowName}: verification review now uses compact grouped rows.",
        $"{workflowName}: customized verification review was left unchanged.");

    private static IReadOnlyList<DevWorkflowStepSeed> CreateWebsiteVerificationSteps(
        int firstSortOrder, string pickedItemsTemplate) =>
    [
        new("copy-verification-prompt-v1", new DevWorkflowStep
        {
            SortOrder = firstSortOrder,
            StepType = "Wrap & Copy",
            Title = "Copy verify prompt",
            Text = "Paste Codex's full output. It will be wrapped in a verification prompt.",
            WrapPrefix = WebsiteVerificationPromptPrefix.Replace(
                "{picked_items}", pickedItemsTemplate, StringComparison.Ordinal),
            WrapSuffix = WebsiteVerificationPromptSuffix
        }),
        new("paste-verification-v1", new DevWorkflowStep
        {
            SortOrder = firstSortOrder + 1,
            StepType = "Paste list",
            Title = "Paste verification",
            OutputName = "verification"
        }),
        CreateWebsiteVerificationReviewStepV2(firstSortOrder + 2)
    ];

    private static IReadOnlyList<DevWorkflowCompletionActionSeed>
        CreateWebsiteCompletionActions(string countTemplate) =>
    [
        new("increment-tasks-done", new DevWorkflowCompletionAction
        {
            SortOrder = 0,
            Operation = "increment",
            StateKey = "tasks_done",
            StateKind = "number",
            ValueTemplate = countTemplate,
            DisplayLabel = "Tasks done",
            ShowOnHeader = true
        }),
        new("increment-tasks-since-summary", new DevWorkflowCompletionAction
        {
            SortOrder = 1,
            Operation = "increment",
            StateKey = "tasks_since_summary",
            StateKind = "number",
            ValueTemplate = countTemplate,
            DisplayLabel = "Since summary",
            ShowOnHeader = true
        }),
        new("append-completed-task", new DevWorkflowCompletionAction
        {
            SortOrder = 2,
            Operation = "append log",
            StateKey = "completed_tasks",
            StateKind = "log",
            ValueTemplate = "{output.arc_title}",
            DisplayLabel = "Completed tasks"
        })
    ];

    private static IReadOnlyList<DevWorkflowStepSeed> WebsiteSetupSteps(
        bool includeRepeatedGuideText)
    {
        var guide = WebsiteSetupGuideDefinition.Steps.ToDictionary(step => step.Key);
        var result = new List<DevWorkflowStepSeed>();
        int order = 0;
        void Add(string key, string sourceKey, string type, string? checkKind = null, string? title = null)
        {
            var source = guide[sourceKey];
            string seedKey = includeRepeatedGuideText ||
                             !WebsiteSetupRepeatedGuideStepKeys.Contains(key)
                ? key
                : key + "-guide-v2";
            result.Add(new(seedKey, new DevWorkflowStep
            {
                SortOrder = order++,
                StepType = type,
                Title = title ?? source.Title,
                Text = includeRepeatedGuideText ||
                       !WebsiteSetupRepeatedGuideStepKeys.Contains(key)
                    ? source.Text
                    : "",
                CheckKind = checkKind ?? "",
                LinksJson = JsonSerializer.Serialize(source.Actions
                    .Where(action => action.Kind == WebsiteSetupActionKind.ExternalLink)
                    .Select(action => new DevWorkflowLink(action.Label, action.Payload)))
            }));
        }

        Add("node", "node", "Check", DevWorkflowChecks.NodeInstalled);
        Add("openai-account", "openai-account", "Manual");
        Add("codex-install", "codex-install", "Check", DevWorkflowChecks.CodexInstalled);
        Add("codex-login", "codex-login", "Manual");
        Add("vscode", "vscode", "Manual");
        Add("git", "git", "Check", DevWorkflowChecks.GitConfigured);
        Add("github-account", "github-account", "Manual");
        Add("domain", "domain", "Manual");
        Add("project-folder", "project-folder", "Check", DevWorkflowChecks.ProjectFolder);
        Add("tech-stack", "tech-stack", "Manual");
        Add("hosting", "hosting", "Manual");
        Add("git-repository", "github-push", "Check", DevWorkflowChecks.GitRepository,
            "Initialize Git repository");
        Add("git-origin", "github-push", "Check", DevWorkflowChecks.GitOrigin,
            "Connect GitHub origin");
        Add("git-push", "github-push", "Check", DevWorkflowChecks.GitPushAccess,
            "Verify GitHub push access");
        Add("vercel-install", "vercel-deploy", "Check", DevWorkflowChecks.VercelInstalled,
            "Install Vercel CLI");
        Add("vercel-login", "vercel-deploy", "Check", DevWorkflowChecks.VercelLoggedIn,
            "Log in to Vercel");
        Add("vercel-link", "vercel-deploy", "Check", DevWorkflowChecks.VercelLinked,
            "Link folder to Vercel");
        Add("vercel-git", "vercel-deploy", "Check", DevWorkflowChecks.VercelGitConnected,
            "Connect Vercel to GitHub");
        Add("database", "database", "Manual");
        Add("connect-domain", "connect-domain", "Manual");
        Add("site-url", "connect-domain", "Check", DevWorkflowChecks.SiteUrlKnown,
            "Save site URL");
        return result;
    }

    private static IReadOnlyList<DevWorkflowSeedReplacement>
        WebsiteSetupGuideTextReplacements()
    {
        var legacy = WebsiteSetupSteps(includeRepeatedGuideText: true)
            .ToDictionary(step => step.Key, StringComparer.Ordinal);
        var current = WebsiteSetupSteps(includeRepeatedGuideText: false)
            .ToDictionary(step => step.Key, StringComparer.Ordinal);
        return WebsiteSetupRepeatedGuideStepKeys.Select(key =>
            new DevWorkflowSeedReplacement(
                key,
                legacy[key].Step,
                current[key + "-guide-v2"],
                "Website setup: repeated guide text was removed from derived checks.",
                "Website setup: customized check text was left unchanged."))
            .ToList();
    }

    private const string TaskPlanSections =
        "[{\"Label\":\"ARC TITLE\",\"OutputName\":\"arc_title\",\"Required\":true}," +
        "{\"Label\":\"CODEX PROMPT\",\"OutputName\":\"codex_prompt\",\"Required\":true}]";

    private const string CodexResultSections =
        "[{\"Label\":\"COMMIT MESSAGE\",\"OutputName\":\"commit_message\",\"Required\":true}]";

    private const string NextTaskSections =
        "[{\"Label\":\"NEXT TASK\",\"OutputName\":\"arc_title\",\"Required\":true}," +
        "{\"Label\":\"CODEX PROMPT\",\"OutputName\":\"codex_prompt\",\"Required\":true}]";

    private const string StuckAnalysisMappings =
        "[{\"Path\":\"Rating\",\"OutputName\":\"stuck_rating\",\"Required\":true," +
        "\"AllowedValues\":\"LOW,MEDIUM,HIGH\"}," +
        "{\"Path\":\"Summary\",\"OutputName\":\"stuck_summary\",\"Required\":false}," +
        "{\"Path\":\"Patterns\",\"OutputName\":\"stuck_patterns\",\"Required\":false}]";

    private const string WebsiteInvestigationPromptPrefix = """
    INVESTIGATION TASK — no code changes, no builds, no git. Read-only.

    Report findings under a REPORT heading. Read the codebase carefully. Do not attempt to fix anything in this pass.

    The following symptom has recurred multiple times across previous fix attempts. The input also includes any related files or code paths the user has surfaced:

    """;

    private const string WebsiteInvestigationPromptSuffix = """
    Your task:

    1. Locate the code paths involved in this symptom. Report file paths, class names, method names, and quote the current implementation.

    2. Read prior fix attempts (recent commits or code comments referencing the symptom) and report what was previously tried. This is critical — if the same fix keeps being re-attempted, that pattern is itself evidence of a wrong root-cause hypothesis.

    3. Trace the actual data flow: what does the code EXPECT to happen, what could ACTUALLY happen at each step, and where does the assumption break down. Consider:
       - API endpoint responses may differ from documentation.
       - Rate limits, timeouts, or empty responses.
       - Race conditions on client-side hydration.
       - Cached stale data.
       - Silent try/catch swallowing errors.
       - Type coercion issues.
       - Off-by-one on pagination or timestamps.

    4. Propose a ROOT-CAUSE hypothesis, not a symptom-level patch. Explain what is fundamentally wrong. If multiple hypotheses fit the evidence, list them ranked by likelihood.

    5. Propose a structural fix. Describe what to change and why. Do NOT write the code — this is a diagnosis, not a fix. The user will submit a follow-up fix task based on your findings.

    6. If the true root cause is undiagnosable without more evidence, list what evidence would clarify it (specific log lines to add, specific test cases to run, specific API responses to capture).

    Report format: numbered sections matching the questions above. Quote code where relevant. At the end, one short paragraph with your best-guess root cause and the single most important next diagnostic or fix step.

    Do not modify any files. Do not run builds. Do not run git.
    """;

    private const string WebsiteNextTaskPrompt = """
    You are helping me build a website step by step using Codex CLI. Suggest the next concrete development task.

    PROJECT: {project.name}
    PROGRESS: {state.tasks_done} of {state.task_target} tasks completed

    VISION:
    {project.context}

    CURRENT STATE (latest Codex-generated summary):
    {state.project_summary}

    COMPLETED TASKS SO FAR (most recent first):
    {state.completed_tasks:5}

    LATEST QA REPORT:
    Captured at: {state.qa_backlog_captured_at}
    {state.qa_backlog}

    Weight the QA findings heavily when choosing the next task. Prioritize BROKEN items above MISSING items, MISSING items above ROUGH items, and ROUGH items above net new ideas.

    YOUR JOB:
    Pick ONE concrete next task that advances this project. Be specific: which file or feature, what to add, why this step matters. Then write a ready-to-paste Codex prompt for the task. Respond in this exact format:

    NEXT TASK:
    (brief 1-2 sentence description of what to build and why)

    CODEX PROMPT:
    (the full prompt to paste into Codex CLI - clear, self-contained, specific about what files/components to edit)

    IMPORTANT FORMATTING:
    - Output the entire response as plain text. NO markdown code fences (no triple-backticks, no backticks anywhere). NO markdown bold or italics. Just plain text with the section headers NEXT TASK: and CODEX PROMPT:.
    - Do this so the user can copy your entire response in one block and paste it into Bannister, which will parse out the CODEX PROMPT portion for them.
    - NEXT TASK should be ONE LINE (max 100 chars) - this becomes the task title.
    - CODEX PROMPT should be a complete self-contained prompt Codex can execute directly. Write it as flowing plain text with paragraph breaks and indented sub-points if needed, but NO code fences.
    - End your CODEX PROMPT with these exact lines (no formatting):
      IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.
      At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing what you did>
    - Output the commit message as a single unbroken paragraph with no line breaks anywhere inside the COMMIT MESSAGE: section. The parser reads only the first line after the marker.
    - This lets the automation extract the commit message after Codex finishes.

    That's it. No other commentary.

    {project.constraints}
    """;

    private const string WebsiteStuckAnalysisPrompt = """
    You are analyzing a software development workflow for signs of being stuck.
    Below is an interleaved timeline of TASK completions (website building QA tasks) and COMMIT statements (actual code changes to the Website Builder page itself — the orchestration tool).

    CRITICAL: A COMMIT entry means the development tooling itself was changed. When you see a COMMIT, the workflow may have been unblocked or restructured. Do NOT treat tasks before and after a tooling COMMIT as part of the same stuck pattern. Evaluate each segment between COMMITs independently.

    PROJECT: {project.name}
    PROGRESS: {state.tasks_done} of {state.task_target} tasks completed

    VISION:
    {project.context}

    TIMELINE (newest first):
    ─────────────────────────────────────────
    {logs:completed_tasks,commit_history}
    ─────────────────────────────────────────

    ANALYSIS REQUEST:
    1. Identify any repeated patterns suggesting the workflow is stuck (same items appearing across multiple tasks, recurring failures, circular fixes).
    2. For each stuck pattern found, note whether a COMMIT entry after it may have resolved it.
    3. Rate current stuck risk: LOW / MEDIUM / HIGH with explanation.
    4. If stuck, suggest what category of change (tooling commit vs QA task vs architecture) is most likely to unblock progress.

    RESPONSE FORMAT:
    After your analysis, output a JSON block wrapped in ```json fences with EXACTLY this shape:
    ```json
    {
      "Rating": "LOW|MEDIUM|HIGH",
      "Summary": "One or two sentence summary of current workflow health.",
      "Patterns": [
        { "Name": "Short pattern name", "Status": "ACTIVE|RESOLVED|EMERGING", "Detail": "Brief explanation" }
      ]
    }
    ```
    """;

    private const string WebsiteUpdateSummaryPrompt = """
    You are reviewing a website-in-progress to produce a summary that will give context to a fresh LLM chat session later.

    Read through the project files in this folder and produce a concise summary covering:

    1. WHAT THE SITE IS: one-paragraph description of the project's purpose and target audience based on the code.
    2. CURRENT STATE: what pages, components, and features exist right now.
    3. TECH STACK: framework, key dependencies, styling approach.
    4. STRUCTURE: notable folder organization decisions.
    5. RECENT WORK: from git log if available, what's been changed recently.
    6. WHAT'S MISSING: obvious gaps or unfinished pieces.

    Keep the summary to 200-400 words total. Use plain text with clear section headers. Output ONLY the summary text - no preamble, no follow-up offers, just the summary I can copy into a separate tool.
    """;

    private const string WebsiteManualTaskPrefix = """
    You are generating a single Codex-ready task for a website project.

    PROJECT: {project.name}
    SITE: {var.site_url}

    PROJECT VISION:
    {project.context}

    USER REQUEST:
    """;

    private const string WebsiteManualTaskSuffix = """
    Generate a single task for Codex. Output ONLY these two sections, no preamble:

    ARC TITLE: <short title for this task, 4-8 words>

    CODEX PROMPT:
    <detailed implementation prompt with specific file paths, function names, and expected behavior>

    The CODEX PROMPT must end with these instructions verbatim:
    IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.
    At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing everything you did>

    {project.constraints}
    """;

    private const string WebsiteMissingProgressQaPrompt = """
    I need a focused QA report on a specific MISSING feature being actively developed.

    MISSING FEATURE AND DESCRIPTION:
    {output.missing_feature}

    TASKS COMPLETED SO FAR: 0

    Visit the live site and evaluate ONLY the progress toward implementing this specific missing feature.

    Report in strict C# format:

    ```csharp
    qaReport.CapturedAt = "<ISO 8601 UTC timestamp>";

    // What parts of the missing feature are now working
    qaReport.Working[1] = "...";

    // What is broken in the implementation so far (bugs blocking progress)
    qaReport.Broken[1].Title = "...";
    qaReport.Broken[1].Detail = "...";

    // What is rough/incomplete in the implementation
    qaReport.Rough[1].Title = "...";
    qaReport.Rough[1].Detail = "...";

    // What sub-parts of this feature are still missing
    qaReport.Missing[1].Title = "...";
    qaReport.Missing[1].Detail = "...";
    ```

    Focus ONLY on this feature. Do not report on unrelated site issues.

    {project.constraints}
    """;

    private const string WebsiteMissingTaskPrefix = """
    You are planning the next task toward implementing a specific MISSING feature for a website project.

    MISSING FEATURE AND DESCRIPTION:
    {output.missing_feature}

    TASKS COMPLETED SO FAR: 0

    CURRENT PROGRESS QA REPORT:
    """;

    private const string WebsiteMissingTaskSuffix = """
    RULE: Every task MUST advance this missing feature. The only exception is if a BROKEN item in the progress QA is a fatal bug that blocks further progress — in that case, fix that bug as the task, then continue toward the missing feature in the next cycle.

    Break the next step into a single tractable Codex task. Be specific about file paths, function names, and expected behavior.

    Output format — return ONLY these two sections in this order, no explanation, no preamble, no closing remarks:

    ARC TITLE:
    <one short title, 6-12 words>

    CODEX PROMPT:
    <the full codex prompt for this single task>

    The CODEX PROMPT section should end with these instructions to Codex verbatim:

    "IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.
    At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing everything you did across all changes>"

    {project.constraints}
    """;

    private const string WebsiteMissingProgressQaPromptV3 = """
    I need a focused QA report on a specific MISSING feature being actively developed.

    MISSING FEATURE: {state.missing_focus_title}
    DESCRIPTION: {state.missing_focus_detail}

    TASKS COMPLETED SO FAR: {state.missing_focus_tasks}

    Visit the live site and evaluate ONLY the progress toward implementing this specific missing feature.

    Report in strict C# format:

    ```csharp
    qaReport.CapturedAt = "<ISO 8601 UTC timestamp>";

    // What parts of the missing feature are now working
    qaReport.Working[1] = "...";

    // What is broken in the implementation so far (bugs blocking progress)
    qaReport.Broken[1].Title = "...";
    qaReport.Broken[1].Detail = "...";

    // What is rough/incomplete in the implementation
    qaReport.Rough[1].Title = "...";
    qaReport.Rough[1].Detail = "...";

    // What sub-parts of this feature are still missing
    qaReport.Missing[1].Title = "...";
    qaReport.Missing[1].Detail = "...";
    ```

    Focus ONLY on this feature. Do not report on unrelated site issues.

    {project.constraints}
    """;

    private const string WebsiteMissingTaskPromptV3 = """
    You are planning the next task toward implementing a specific MISSING feature for a website project.

    MISSING FEATURE: {state.missing_focus_title}
    DESCRIPTION: {state.missing_focus_detail}

    TASKS COMPLETED SO FAR: {state.missing_focus_tasks}

    CURRENT PROGRESS QA REPORT:
    {state.missing_focus_qa}

    RULE: Every task MUST advance this missing feature. The only exception is if a BROKEN item in the progress QA is a fatal bug that blocks further progress — in that case, fix that bug as the task, then continue toward the missing feature in the next cycle.

    Break the next step into a single tractable Codex task. Be specific about file paths, function names, and expected behavior.

    Output format — return ONLY these two sections in this order, no explanation, no preamble, no closing remarks:

    ARC TITLE:
    <one short title, 6-12 words>

    CODEX PROMPT:
    <the full codex prompt for this single task>

    The CODEX PROMPT section should end with these instructions to Codex verbatim:

    "IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.
    At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing everything you did across all changes>"

    {project.constraints}
    """;

    private const string WebsiteMissingFeatureChoicesJson = """
    [{"Label":"Continue","Actions":[]},{"Label":"Done","Actions":[{"SortOrder":0,"Operation":"remove from list","StateKey":"qa_backlog","StateKind":"list","ValueTemplate":"{state.missing_focus_title}"},{"SortOrder":1,"Operation":"clear","StateKey":"missing_focus_title","StateKind":"text"},{"SortOrder":2,"Operation":"clear","StateKey":"missing_focus_detail","StateKind":"text"},{"SortOrder":3,"Operation":"clear","StateKey":"missing_focus_tasks","StateKind":"number"},{"SortOrder":4,"Operation":"clear","StateKey":"missing_focus_qa","StateKind":"text"}]},{"Label":"Abandon","Actions":[{"SortOrder":0,"Operation":"clear","StateKey":"missing_focus_title","StateKind":"text"},{"SortOrder":1,"Operation":"clear","StateKey":"missing_focus_detail","StateKind":"text"},{"SortOrder":2,"Operation":"clear","StateKey":"missing_focus_tasks","StateKind":"number"},{"SortOrder":3,"Operation":"clear","StateKey":"missing_focus_qa","StateKind":"text"}]}]
    """;

    private const string WebsiteVerificationPromptPrefix = """
    You are verifying whether a code change (Codex output) successfully addressed the QA items it was supposed to fix.

    TASK TITLE: {output.arc_title}

    TASK PROMPT GIVEN TO CODEX:
    {output.codex_prompt}

    QA ITEMS THIS BATCH WAS SUPPOSED TO ADDRESS:
    {picked_items}

    CODEX OUTPUT:
    """;

    private const string WebsiteVerificationPromptSuffix = """
    INSTRUCTIONS:
    For each QA item listed above, determine whether the Codex output addressed it.
    Use the exact picked-item title. Classify the result as Done, Partial, or Not done.

    Respond ONLY with a JSON code block in this exact shape:

    ```json
    {
      "items": [
        {
          "title": "<exact picked title>",
          "status": "Done|Partial|Not done",
          "note": "Brief explanation"
        }
      ]
    }
    ```

    Include ALL QA items from the list above. No commentary outside the code block.

    {project.constraints}
    """;

    private const string WebsiteBlockOrKeepPrompt = """
    I need help deciding whether to block these QA items from future automated task picks.

    CONTEXT: I am building a website using an automated workflow where a QA agent finds issues, they get picked for Codex (an AI coding agent) to fix, and the results are verified. Items that Codex cannot fix (infrastructure, deployment config, external service issues) should be BLOCKED so they stop wasting cycles.

    ITEMS TO EVALUATE:
    {items}

    QUESTION: Can each issue be fixed by editing source code files in the repo, or does it require manual action outside of code (hosting dashboard, DNS config, third-party service setup, environment variables, etc.)?

    For each item, respond with exactly one of:
    BLOCK — if this requires action outside of code changes
    KEEP — if this can be fixed by editing source code
    Then briefly explain why.
    """;

    private const string WebsiteDeploymentFailurePrompt = """
    A deployment error occurred after committing and pushing the latest changes. Diagnose the error and provide a fix.

    PROJECT CONTEXT:
    Website: {var.site_url}

    RECENT COMPLETED TASKS:
    - {output.arc_title}

    TASK THAT CAUSED THE ERROR: {output.commit_message}

    DEPLOYMENT ERROR:
    Paste the error from the Vercel build log, browser console, or terminal here before submitting this prompt:
    [PASTE DEPLOYMENT ERROR HERE]

    INSTRUCTIONS:
    1. Diagnose the root cause of this deployment error.
    2. Provide the fix as a Codex CLI prompt in the standard format.
    3. Format your entire response as a QA report using this exact C# object-literal format:

    qaReport.Broken[0].Title = "Short description of the deployment error";
    qaReport.Broken[0].Detail = "Detailed explanation of root cause and the fix. Include file paths and code changes needed.";

    Use qaReport.Broken for errors that prevent deployment. If the fix reveals additional issues, add them as qaReport.Rough entries.
    After the QA report block, provide the Codex prompt under an ARC TITLE and CODEX PROMPT heading in the standard format:

    ARC TITLE: ...
    CODEX PROMPT:
    ```
    ...
    ```

    {project.constraints}
    """;

    private const string WebsiteQaTemplate = """
SITE TO TEST: {var.site_url}

I need a QA report of the current state of the website.

Test the site thoroughly. Report findings in a specific JSON format that my tool parses.

=== REPORT FORMAT ===

Output ONLY a single JSON code block. No preamble, no closing remarks, no commentary outside the code block.

```json
{
  "capturedAt": "<ISO 8601 UTC timestamp>",
  "items": [
    { "group": "Working", "title": "One-line summary of what works." },
    { "group": "Broken", "title": "One-line summary of what's broken", "steps": ["Step 1", "Step 2", "Step 3"], "detail": "Impact and context.", "url": "https://the-url-where-issue-lives.com" },
    { "group": "Rough", "title": "...", "detail": "...", "url": "..." },
    { "group": "Missing", "title": "No user accounts" }
  ]
}
```

=== RULES ===

- group is one of: Working, Broken, Rough, Missing.
- Working items: title only.
- Broken items: title, steps, detail and url are all required.
- Rough items: title, detail and url are required. steps optional.
- Missing items: title required. steps, detail and url optional.
- steps is an array of short strings, one per step.
- Must be valid JSON: escape double quotes inside strings as \", no line breaks inside strings, no trailing commas, no comments.
- Include ALL findings. Do not summarize or omit.

Output ONLY the JSON code block.

{project.constraints}
""";

    private const string WebsiteArcPrompt = """
You're planning the next arc of work for a website project as a single combined Codex prompt. Below are 5 items picked at random from the latest QA report, spanning BROKEN, ROUGH, and MISSING categories. Bundle them into ONE Codex prompt that describes all 5 tasks' worth of changes as a coherent arc.

Plan the arc so each piece of work builds on the previous where possible. Order the changes so they compound sensibly. Be specific about file paths, function names, and expected behavior for every piece of the arc.

MISSING items must always make progress — never fully defer a MISSING item. If a MISSING item is too large for a single arc, break it into a tractable first step: define the data model, create the UI skeleton, add a placeholder page, build the API route, or scaffold the feature with a clear TODO for the next arc. Explicitly state what this arc accomplishes toward the MISSING item and what remains for future arcs. The goal is incremental progress every time a MISSING item is picked, not infinite deferral. Do not add net-new items — work only from the 5 below.

Output format — return ONLY these two sections in this order, no explanation, no preamble, no closing remarks:

ARC TITLE:
<one short title, 6-12 words>

CODEX PROMPT:
<the full combined codex prompt covering the picked items>

The CODEX PROMPT section should end with these instructions to Codex verbatim:

"IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.
At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing everything you did across all changes>"

THE 5 PICKED ITEMS:

{output.picked}

{project.constraints}
""";

    private const string OriginalWebsiteQaTemplate = """
SITE TO TEST: {var.site_url}

I need a QA report of the current state of the website.

Test the site thoroughly. Report findings in a specific C# format that my Bannister tool parses.

=== REPORT FORMAT ===

Output ONLY a single C# code block. No preamble, no closing remarks, no commentary outside the code block.

```csharp
qaReport.CapturedAt = "<ISO 8601 UTC timestamp>";

qaReport.Working[1] = "One-line summary of what works.";
qaReport.Working[2] = "Next working item.";

qaReport.Broken[1].Title = "One-line summary of what's broken";
qaReport.Broken[1].Steps = "Step 1 | Step 2 | Step 3";
qaReport.Broken[1].Detail = "Impact and context.";
qaReport.Broken[1].Url = "https://the-url-where-issue-lives.com";

qaReport.Broken[2].Title = "...";

qaReport.Rough[1].Title = "...";
qaReport.Rough[1].Detail = "...";
qaReport.Rough[1].Url = "...";

qaReport.Missing[1].Title = "No user accounts";
qaReport.Missing[2].Title = "No personal watchlists";
```

=== RULES ===

- Sections: Working, Broken, Rough, Missing.
- Working items: single string per index — just a Title-like sentence.
- Broken items: Title (required), Steps (required, pipe-separated with " | "), Detail (required), Url (required).
- Rough items: Title (required), Detail (required), Url (required). Steps optional.
- Missing items: Title (required). Steps/Detail/Url optional.
- Number items sequentially per section starting at 1.
- Escape any double quotes inside strings with \\".
- No line breaks inside strings — one line per assignment.
- Steps use " | " (space-pipe-space) as separator.
- No trailing commas, no comments inside the code block.
- Include ALL findings. Do not summarize or omit.

Output ONLY the C# code block.

{project.constraints}
""";
}
