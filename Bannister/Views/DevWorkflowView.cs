using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed record DevWorkflowSelection(int? WorkflowId, int? ProjectId);

public class DevWorkflowView : ContentView
{
    private readonly Func<string> _getUsername;
    private readonly DevWorkflowService _service;
    private readonly bool _compact;
    private readonly bool _useInternalScroll;
    private readonly bool _showTitle;
    private readonly string? _selectionScope;
    private readonly VerticalStackLayout _content = new() { Spacing = 12 };
    private readonly ScrollView _runScroll;
    private List<DevWorkflow> _workflows = new();
    private List<DevWorkflowStep> _steps = new();
    private List<DevGlobalProgrammingConstraint> _globalConstraints = new();
    private List<DevGlobalProgrammingConstraint> _archivedGlobalConstraints = new();
    private List<DevWorkflowVariableDefinition> _variableDefinitions = new();
    private List<DevWorkflowCompletionAction> _completionActions = new();
    private List<DevWorkflowProjectMemory> _projectMemory = new();
    private string _projectMemoryHeader = "";
    private List<DevWorkflowVariableDefinition> _archivedVariableDefinitions = new();
    private List<DevAppliedConstraint> _selectedProjectConstraints = new();
    private List<DevWorkflowProject> _projects = new();
    private Dictionary<int, int> _projectConstraintCounts = new();
    private readonly Dictionary<int, string> _projectFolders = new();
    private readonly Dictionary<int, DevWorkflowProjectItemSourceBinding> _projectItemSourceBindings = new();
    private readonly Dictionary<int, string> _projectItemSourceLabels = new();
    private bool _projectItemSourceLabelsLoaded;
    private string _projectItemSourceLabelsUsername = "";
    private DevWorkflow? _selected;
    private DevWorkflowProject? _selectedProject;
    private DevWorkflowProjectItemSourceBinding? _itemSourceBinding;
    private string _projectFolder = "";
    private string _migrationNotice = "";
    private DevWorkflowRun? _run;
    private readonly string? _hostKey, _hostRecordId;
    private Dictionary<string,string> _outputs = new();
    private Dictionary<int, StepChecklistState> _runStates = new();
    private readonly Dictionary<int, List<string>> _missingVariablesByStep = new();
    private readonly Dictionary<int, List<string>> _missingOutputsByStep = new();
    private readonly Dictionary<int, DevCheckResult> _checkResultsByStep = new();
    private readonly Dictionary<int, ConfirmStepRun> _confirmRunsByStep = new();

    private sealed record ConfirmStepRun(string Url);
    private sealed record PublishChoice(DevPublishMethodDefinition Method, string Command);

    private sealed class PickItemGroup(string name) : List<DevWorkflowListItem>
    {
        public string Name { get; } = name;
    }

    private sealed class StepChecklistState
    {
        public bool Overridden { get; set; }
        public bool Done { get; set; }
        public bool Skipped { get; set; }
        public string Message { get; set; } = "";
        public bool Behind { get; set; }
        public bool GitGuardFailed { get; set; }
        public string LastInput { get; set; } = "";
        public string Output { get; set; } = "";
        public bool CompletionActionsApplied { get; set; }
        public bool MemoryActionsAppliedBeforeTracking { get; set; }
        public HashSet<string> AppliedMemoryActionKeys { get; set; } = new(StringComparer.Ordinal);
        public bool Reopened { get; set; }
        public string Choice { get; set; } = "";
        public HashSet<string> UsedReviewButtons { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<int, string> ReviewSelections { get; set; } = new();
        public Dictionary<string, DevWorkflowListItem> CreatedReviewItems { get; set; } = new();
    }

    private enum ConstraintAddMode
    {
        Cancel,
        One,
        Separate
    }

    public DevWorkflowView(Func<string> getUsername, DevWorkflowService service,
        bool compact = false, string? hostKey = null, string? hostRecordId = null,
        string? selectionScope = null, bool useInternalScroll = true, bool showTitle = true)
    {
        _hostKey = hostKey; _hostRecordId = hostRecordId;
        _getUsername = getUsername; _service = service; _compact = compact;
        _selectionScope = string.IsNullOrWhiteSpace(selectionScope) ? null : selectionScope;
        _useInternalScroll = useInternalScroll;
        _showTitle = showTitle;
        this.ThemeColor(VisualElement.BackgroundColorProperty, compact ? ThemeKey.SecondarySurface : (ThemeKey?)null);
        _runScroll = new ScrollView { Content = _content };
        Content = _useInternalScroll ? _runScroll : _content;
    }

    private string Username => _getUsername();
    public DevWorkflowSelection CurrentSelection => new(_selected?.Id, _selectedProject?.Id);

    private string ScopedSelectionKey(string kind)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(_selectionScope!));
        return $"dev_workflow_selection_{kind}_{Convert.ToHexString(hash)}";
    }

    private Task<int?> GetRememberedWorkflowIdAsync() => _selectionScope == null
        ? _service.GetLastUsedWorkflowIdAsync()
        : Task.FromResult(ReadScopedSelection("workflow"));

    private Task<int?> GetRememberedProjectIdAsync() => _selectionScope == null
        ? _service.GetLastUsedProjectIdAsync()
        : Task.FromResult(ReadScopedSelection("project"));

    private int? ReadScopedSelection(string kind)
    {
        string key = ScopedSelectionKey(kind);
        if (!Preferences.Default.ContainsKey(key)) return null;
        int value = Preferences.Default.Get(key, 0);
        return value > 0 ? value : null;
    }

    private async Task RememberWorkflowIdAsync(int? workflowId)
    {
        if (_selectionScope == null)
            await _service.SetLastUsedWorkflowIdAsync(workflowId);
        else
            WriteScopedSelection("workflow", workflowId);
    }

    private async Task RememberProjectIdAsync(int? projectId)
    {
        if (_selectionScope == null)
            await _service.SetLastUsedProjectIdAsync(projectId);
        else
            WriteScopedSelection("project", projectId);
    }

    private void WriteScopedSelection(string kind, int? value)
    {
        string key = ScopedSelectionKey(kind);
        if (value.HasValue) Preferences.Default.Set(key, value.Value);
        else Preferences.Default.Remove(key);
    }

    public Task ActivateAsync() => ActivateAsync(null);

    public async Task ActivateAsync(DevWorkflowSelection? initialSelection)
    {
        await _service.InitAsync();
        var seedResults = await _service.EnsureSeedsAsync(Username);
        if (seedResults.Count > 0)
            _migrationNotice = string.Join(Environment.NewLine, seedResults.Select(x => x.Message));
        var migration = await _service.EnsureConstraintModelMigrationAsync(Username);
        if (migration.Performed)
        {
            string notice =
                $"Project constraints converted: {migration.GlobalLinkCount} global link(s) and " +
                $"{migration.ProjectOnlyCount} project-only constraint(s) across " +
                $"{migration.ProjectCount} project(s)." +
                (string.IsNullOrWhiteSpace(migration.ReportText)
                    ? ""
                    : Environment.NewLine + migration.ReportText);
            _migrationNotice = string.IsNullOrWhiteSpace(_migrationNotice)
                ? notice
                : _migrationNotice + Environment.NewLine + notice;
        }
        var promptMigration = await _service.EnsureProjectPromptMigrationAsync(Username);
        if (promptMigration.Performed)
        {
            string notice = "Project prompt migration: " + promptMigration.ReportText;
            _migrationNotice = string.IsNullOrWhiteSpace(_migrationNotice)
                ? notice
                : _migrationNotice + Environment.NewLine + notice;
        }
        _workflows = await _service.GetWorkflowsAsync(Username);
        int? lastId = await GetRememberedWorkflowIdAsync() ?? initialSelection?.WorkflowId;
        _selected = lastId.HasValue ? _workflows.FirstOrDefault(x => x.Id == lastId) : null;
        if (lastId.HasValue && _selected == null)
        {
            await RememberWorkflowIdAsync(null);
            _selected = initialSelection?.WorkflowId is { } initialWorkflowId
                ? _workflows.FirstOrDefault(x => x.Id == initialWorkflowId)
                : null;
        }
        _projects = await _service.GetProjectsAsync(Username);
        int? lastProjectId = await GetRememberedProjectIdAsync() ?? initialSelection?.ProjectId;
        _selectedProject = lastProjectId.HasValue
            ? _projects.FirstOrDefault(x => x.Id == lastProjectId)
            : null;
        if (lastProjectId.HasValue && _selectedProject == null)
        {
            await RememberProjectIdAsync(null);
            _selectedProject = initialSelection?.ProjectId is { } initialProjectId
                ? _projects.FirstOrDefault(x => x.Id == initialProjectId)
                : null;
        }
        if (_selected != null) await RememberWorkflowIdAsync(_selected.Id);
        if (_selectedProject != null) await RememberProjectIdAsync(_selectedProject.Id);
        await RefreshAsync();
    }

    public async Task ActivateAsync(int workflowId, int projectId)
    {
        await _service.InitAsync();
        await _service.EnsureSeedsAsync(Username);
        await _service.EnsureProjectPromptMigrationAsync(Username);
        _selected = (await _service.GetWorkflowsAsync(Username)).Single(w => w.Id == workflowId);
        _selectedProject = (await _service.GetProjectsAsync(Username)).Single(p => p.Id == projectId);
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _workflows = await _service.GetWorkflowsAsync(Username);
        if (_selected != null) _selected = _workflows.FirstOrDefault(x => x.Id == _selected.Id);
        _steps = _selected == null ? new() : await _service.GetStepsAsync(Username, _selected.Id);
        _completionActions = _selected == null
            ? new()
            : await _service.GetCompletionActionsAsync(Username, _selected.Id);
        _globalConstraints = await _service.GetGlobalConstraintsAsync(Username);
        _archivedGlobalConstraints = await _service.GetArchivedGlobalConstraintsAsync(Username);
        _variableDefinitions = await _service.GetVariableDefinitionsAsync(Username);
        _archivedVariableDefinitions = await _service.GetArchivedVariableDefinitionsAsync(Username);
        _projects = await _service.GetProjectsAsync(Username);
        _projectConstraintCounts = await _service.GetProjectConstraintCountsAsync(Username);
        await RefreshProjectItemSourceLabelsAsync();
        if (_selectedProject != null)
            _selectedProject = _projects.FirstOrDefault(x => x.Id == _selectedProject.Id);
        _selectedProjectConstraints = _selectedProject == null
            ? new()
            : await _service.GetAppliedConstraintsAsync(Username, _selectedProject.Id);
        _projectMemory = _selectedProject == null
            ? new()
            : await _service.GetProjectMemoryAsync(Username, _selectedProject.Id);
        _itemSourceBinding = _selectedProject != null &&
                             _projectItemSourceBindings.TryGetValue(
                                 _selectedProject.Id, out var selectedBinding)
            ? selectedBinding
            : null;
        _projectMemoryHeader = await BuildProjectMemoryHeaderAsync();
        _projectFolders.Clear();
        foreach (var project in _projects)
            _projectFolders[project.Id] = await _service.GetProjectFolderAsync(project.Id);
        _projectFolder = _selectedProject != null && _projectFolders.TryGetValue(_selectedProject.Id, out var folder)
            ? folder : "";
        ResetRunState();
        if (_selected != null)
            _run = await _service.ActiveRunAsync(Username, _selected.Id, _selectedProject?.Id ?? 0);
        if (_run != null)
        {
            _steps = JsonSerializer.Deserialize<List<DevWorkflowStep>>(_run.StepsJson)!;
            _runStates = JsonSerializer.Deserialize<Dictionary<int, StepChecklistState>>(_run.StateJson)!;
            foreach (var state in _runStates.Values)
            {
                state.AppliedMemoryActionKeys ??= new(StringComparer.Ordinal);
                state.UsedReviewButtons ??= new(StringComparer.Ordinal);
                state.ReviewSelections ??= new();
                state.CreatedReviewItems ??= new();
                foreach (string used in state.UsedReviewButtons)
                {
                    int separator = used.IndexOf(':');
                    if (separator > 0 && int.TryParse(used[..separator], out int sourceIndex))
                        state.ReviewSelections.TryAdd(sourceIndex, used[(separator + 1)..]);
                }
            }
            _outputs = JsonSerializer.Deserialize<Dictionary<string,string>>(_run.OutputsJson)!;
            _completionActions = JsonSerializer.Deserialize<List<DevWorkflowCompletionAction>>(
                _run.CompletionActionsJson) ?? new();
            bool conditionsChanged = ApplyAutomaticConditions();
            bool needsCompletion = _run.CompletionActionsAppliedAt == null &&
                                   _steps.Count > 0 && _steps.All(IsFinished) &&
                                   _runStates.Values.Any(state => state.Done);
            if (conditionsChanged || needsCompletion)
            {
                _run.StateJson = JsonSerializer.Serialize(_runStates);
                _run.CurrentStepId = _steps.FirstOrDefault(step => !IsFinished(step))?.Id ?? 0;
                if (needsCompletion) await PersistAsync(applyCompletion: true);
                else await _service.SaveRunAsync(_run);
            }
        }
        Content = _useInternalScroll ? _runScroll : _content;
        BuildRunUI();
    }

    private async Task RefreshProjectItemSourceLabelsAsync()
    {
        if (!string.Equals(_projectItemSourceLabelsUsername, Username, StringComparison.Ordinal))
        {
            _projectItemSourceBindings.Clear();
            _projectItemSourceLabels.Clear();
            _projectItemSourceLabelsLoaded = false;
            _projectItemSourceLabelsUsername = Username;
        }
        var savedBindings = await _service.GetProjectItemSourceBindingsAsync(Username);
        var previousBindings = _projectItemSourceBindings.ToDictionary(pair => pair.Key, pair => pair.Value);
        _projectItemSourceBindings.Clear();
        foreach (var binding in savedBindings)
            _projectItemSourceBindings[binding.ProjectId] = binding;

        var activeProjectIds = _projects.Select(project => project.Id).ToHashSet();
        foreach (int projectId in _projectItemSourceLabels.Keys
                     .Where(projectId => !activeProjectIds.Contains(projectId) ||
                                         !_projectItemSourceBindings.ContainsKey(projectId)).ToList())
            _projectItemSourceLabels.Remove(projectId);

        foreach (var project in _projects)
        {
            if (!_projectItemSourceBindings.TryGetValue(project.Id, out var binding) ||
                !_service.ItemSources.TryGetValue(binding.SourceKey, out var source))
                continue;
            bool bindingUnchanged = previousBindings.TryGetValue(project.Id, out var previous) &&
                                    string.Equals(previous.SourceKey, binding.SourceKey, StringComparison.Ordinal) &&
                                    string.Equals(previous.ScopeKey, binding.ScopeKey, StringComparison.Ordinal);
            if (_projectItemSourceLabelsLoaded && bindingUnchanged &&
                _projectItemSourceLabels.ContainsKey(project.Id))
                continue;
            var scopes = await source.GetScopes(new DevItemSourceContext(Username, project));
            string scopeName = scopes.FirstOrDefault(scope => string.Equals(
                scope.Key, binding.ScopeKey, StringComparison.Ordinal))?.Name ?? binding.ScopeKey;
            _projectItemSourceLabels[project.Id] = $"{source.DisplayName} → {scopeName}";
        }
        _projectItemSourceLabelsLoaded = true;
    }

    private void BuildRunUI()
    {
        _content.Children.Clear(); _content.Padding = _compact ? 8 : 16;
        if (_showTitle)
            _content.Children.Add((new Label { Text = "Dev Workflow", FontSize = _compact ? 21 : 26, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, _compact ? ThemeKey.HighlightVioletText : ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        if (!string.IsNullOrWhiteSpace(_migrationNotice))
        {
            _content.Children.Add((new Label
            {
                Text = _migrationNotice,
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
        }
        BuildHeader();
        if (_selected != null)
        {
            _content.Children.Add(BuildRunControls());
            if (_run != null)
                _content.Children.Add((new Label { Text = $"Active run · started {_run.Started.ToLocalTime():g} · " +
                    (CurrentStep() is { } next ? $"step {next.SortOrder + 1}" : "complete") }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
            if (_steps.Count == 0) _content.Children.Add((new Label { Text = "This workflow has no steps. Use Edit to add some." }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));
            int currentStepId = CurrentStep()?.Id ?? 0;
            foreach (var step in _steps)
                _content.Children.Add(step.Id == currentStepId
                    ? BuildRunStep(step)
                    : BuildRunStepSummary(step));
            if (_steps.Count > 0 && CurrentStep() == null)
            {
                var completeRow = new HorizontalStackLayout { Spacing = 8 };
                completeRow.Children.Add((new Label
                {
                    Text = "Workflow complete",
                    FontSize = 16,
                    FontAttributes = FontAttributes.Bold,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1,
                    classifyPageText: true));
                if (_run != null && FindBackTarget() != null)
                {
                    var back = Small("Back", ThemeKey.SecondaryButtonBackground);
                    back.Clicked += async (_, _) => await GuardRunAsync(GoBackAsync);
                    completeRow.Children.Add(back);
                }
                _content.Children.Add(completeRow);
            }
        }
        BuildSettingsArea();
    }

    private View BuildRunStepSummary(DevWorkflowStep step)
    {
        var state = StateFor(step);
        string title = !string.IsNullOrWhiteSpace(step.Title)
            ? step.Title
            : step.StepType == "Check" ? "Git up to date"
            : step.UseAllConstraints ? "All programming constraints"
            : step.Text;
        string status = state.Done ? "Done" : state.Skipped ? "Skipped" : "Not started";
        string message = BuildStepSummaryMessage(step, state);
        var text = new VerticalStackLayout { Spacing = 1 };
        text.Children.Add((new Label
        {
            Text = $"{step.SortOrder + 1}. [{step.StepType}] {title}",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        text.Children.Add((new Label
        {
            Text = message.Length == 0 ? status : $"{status} · {message}",
            FontSize = 10,
            MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty,
            state.Done ? ThemeKey.SuccessText : ThemeKey.CardText2,
            ThemeKey.PageText2));
        return (new Border
        {
            Content = text,
            Padding = new Thickness(8, 5),
            StrokeThickness = 1
        }).ThemeColor(Border.StrokeProperty, ThemeKey.Separator)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    }

    private string BuildStepSummaryMessage(DevWorkflowStep step, StepChecklistState state)
    {
        if (step.StepType == "Review list" &&
            !string.IsNullOrWhiteSpace(step.InputName) &&
            _outputs.TryGetValue(step.InputName, out string? reviewJson))
        {
            try
            {
                var items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(reviewJson) ?? [];
                var selections = items.Select(item => ReviewSelection(state, item.SourceIndex))
                    .Where(value => value.Length > 0)
                    .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .Select(group => $"{group.Key} {group.Count()} of {items.Count}")
                    .ToList();
                return selections.Count == 0
                    ? $"0 of {items.Count} handled"
                    : string.Join(" · ", selections);
            }
            catch (JsonException) { return "Review list unavailable"; }
        }
        if (step.StepType == "Pick items")
        {
            string currentKey = "__picked_current_" + (step.OutputName ?? "").ToLowerInvariant();
            if (_outputs.TryGetValue(currentKey, out string? pickedJson))
            {
                try
                {
                    int count = (JsonSerializer.Deserialize<List<DevWorkflowListItem>>(pickedJson) ?? []).Count;
                    return $"Picked {count} item(s)";
                }
                catch (JsonException) { return "Picked items unavailable"; }
            }
        }
        string message = (state.Message ?? "").ReplaceLineEndings(" ").Trim();
        return message.Length <= 160 ? message : message[..157] + "...";
    }

    private View BuildRunControls()
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 7
        };
        var reset = Button(_run == null ? "Start" : "Reset", ThemeKey.NeutralDarkButton);
        reset.Clicked += async (_, _) => await GuardRunAsync(async () =>
        {
            if (_run == null) { BeginRun(); ApplyAutomaticConditions(); await PersistAsync(); }
            else await EndRunAndReloadWorkflowAsync();
        });
        row.Add(reset, 0, 0);
        if (_projects.Count == 0)
        {
            var add = Button("Add a project", ThemeKey.SecondaryButtonBackground);
            add.Clicked += async (_, _) => await AddProjectAsync();
            row.Add(add, 1, 0);
        }
        else
        {
            var picker = new Picker
            {
                Title = "Project",
                ItemsSource = _projects,
                ItemDisplayBinding = new Binding(nameof(DevWorkflowProject.Name)),
                SelectedItem = _selectedProject,
                MaximumWidthRequest = 180,
                HorizontalOptions = LayoutOptions.Fill
            };
            picker.SelectedIndexChanged += async (_, _) =>
            {
                if (picker.SelectedItem is not DevWorkflowProject project || project.Id == _selectedProject?.Id) return;
                _selectedProject = project;
                _projectFolder = _projectFolders.TryGetValue(project.Id, out var path) ? path : "";
                _selectedProjectConstraints = await _service.GetAppliedConstraintsAsync(Username, project.Id);
                ResetRunState();
                await RememberProjectIdAsync(project.Id);
                await RefreshAsync();
            };
            row.Add(picker, 1, 0);
        }
        var stack = new VerticalStackLayout { Spacing = 3, Children = { row } };
        if (!string.IsNullOrWhiteSpace(_projectMemoryHeader))
        {
            stack.Children.Add((new Label
            {
                Text = _projectMemoryHeader,
                FontSize = 11,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
        }
        return stack;
    }

    private async Task<string> BuildProjectMemoryHeaderAsync()
    {
        if (_selectedProject == null) return "";
        var parts = new List<string>();
        foreach (var memory in _projectMemory.Where(item => item.ShowOnHeader == true))
        {
            string visibilityKey = string.IsNullOrWhiteSpace(memory.HeaderVisibilityKey)
                ? memory.Key
                : memory.HeaderVisibilityKey;
            var visibility = _projectMemory.FirstOrDefault(item =>
                string.Equals(item.Key, visibilityKey, StringComparison.OrdinalIgnoreCase));
            bool visible = string.IsNullOrWhiteSpace(memory.HeaderVisibilityKey) ||
                           !string.IsNullOrWhiteSpace(visibility?.Value);
            string template = visible
                ? memory.HeaderTemplate
                : memory.HeaderFallbackTemplate;
            if (!visible && string.IsNullOrWhiteSpace(template)) continue;
            if (!string.IsNullOrWhiteSpace(template))
            {
                var expansion = await _service.ExpandProjectTemplateAsync(
                    Username, template, _selectedProject, _outputs);
                if (!string.IsNullOrWhiteSpace(expansion.Text)) parts.Add(expansion.Text.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(memory.Value))
                parts.Add($"{(string.IsNullOrWhiteSpace(memory.DisplayLabel) ? memory.Key : memory.DisplayLabel)}: {memory.Value}");
        }
        return string.Join(" · ", parts);
    }

    private static List<DevWorkflowChoice> ReadChoices(string? json)
    {
        try { return JsonSerializer.Deserialize<List<DevWorkflowChoice>>(json ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    private void BuildHeader()
    {
        var stack = new VerticalStackLayout { Spacing = 7 };
        stack.Children.Add((new Label { Text = _selected?.Name ?? "Select a workflow", FontSize = 20, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        var pickerWorkflows = _workflows
            .OrderBy(workflow => workflow.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(workflow => workflow.Id)
            .ToList();
        var picker = new Picker
        {
            Title = "Workflow",
            ItemsSource = pickerWorkflows,
            ItemDisplayBinding = new Binding(nameof(DevWorkflow.Name)),
            SelectedItem = _selected
        };
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (picker.SelectedItem is not DevWorkflow workflow || workflow.Id == _selected?.Id) return;
            _selected = workflow; ResetRunState();
            await RememberWorkflowIdAsync(workflow.Id); await RefreshAsync();
        };
        stack.Children.Add(picker);
        var actions = new HorizontalStackLayout { Spacing = 6 };
        if (_selected != null) { var edit = Button("Edit", ThemeKey.ButtonPrimaryBackground); edit.Clicked += async (_, _) => await ShowEditorAsync(_selected); actions.Children.Add(edit); }
        var create = Button(_workflows.Count == 0 ? "Create Workflow" : "New Workflow", ThemeKey.SuccessButtonBackground); create.Clicked += async (_, _) => await ShowEditorAsync(null); actions.Children.Add(create);
        stack.Children.Add(actions); _content.Children.Add(Card(stack));
    }

    private async Task ShowEditorAsync(DevWorkflow? workflow)
    {
        var editor = new DevWorkflowEditorView(Username, _service, workflow, _compact);
        editor.Saved += async saved => { _selected = saved; await RememberWorkflowIdAsync(saved.Id); ResetRunState(); await RefreshAsync(); };
        editor.Cancelled += async () => await RefreshAsync();
        editor.Deleted += async () => { _selected = null; await RememberWorkflowIdAsync(null); ResetRunState(); await RefreshAsync(); };
        Content = editor; await editor.ActivateAsync();
    }

    private View BuildRunStep(DevWorkflowStep step)
    {
        string text = !string.IsNullOrWhiteSpace(step.Title)
            ? step.Title
            : step.StepType == "Check" ? "Git up to date"
            : step.UseAllConstraints ? "All programming constraints"
            : step.Text;
        var state = StateFor(step);
        bool current = CurrentStep()?.Id == step.Id;
        var stack = new VerticalStackLayout { Spacing = 5,
            IsEnabled = current || !_steps.Any(x => !string.IsNullOrEmpty(x.ApprovedNext) || !string.IsNullOrEmpty(x.RejectedNext)) };
        var heading = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        var checkBox = (new CheckBox { IsChecked = state.Done, VerticalOptions = LayoutOptions.Center }).ThemeColor(CheckBox.ColorProperty, ThemeKey.SuccessText);
        bool processStep = step.StepType is "Git commit & push" or "Run command" or "Vercel deploy";
        bool deployStep = step.StepType == "Deploy";
        bool deployNeedsFolder = deployStep && _selectedProject != null &&
            _service.PublishMethods.TryGetValue(
                _selectedProject.PublishMethod ?? "", out var selectedPublishMethod) &&
            selectedPublishMethod.Action is DevPublishAction.ExistingProcessStep or
                DevPublishAction.CustomCommand;
        bool confirmStep = step.StepType == "Check & confirm";
        bool choiceStep = step.StepType == "Choice";
        bool reviewStep = step.StepType == "Review list";
        bool pasteJsonStep = step.StepType == "Paste JSON";
        bool readItemsStep = step.StepType == "Read items";
        bool extended = step.StepType is not ("Copy" or "Manual" or "Check" or "Check & confirm" or "Wrap & Copy" or "Paste list" or "Paste sections" or "Paste JSON" or "Read items" or "Pick items" or "Git commit & push" or "Run command" or "Vercel deploy" or "Deploy" or "Choice" or "Review list");
        checkBox.IsEnabled = !extended;
        if (processStep || deployStep || confirmStep || choiceStep || reviewStep || pasteJsonStep || readItemsStep) checkBox.IsEnabled = false;
        checkBox.CheckedChanged += async (_, e) => await GuardRunAsync(() => SetDoneAsync(step, e.Value));
        heading.Add(checkBox, 0, 0);
        heading.Add(new Label
        {
            Text = $"{step.SortOrder + 1}. [{step.StepType}] {text}", FontSize = 14,
            FontAttributes = current ? FontAttributes.Bold : FontAttributes.None,
            LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center
        }, 1, 0);
        var headingActions = new HorizontalStackLayout { Spacing = 4 };
        if (current && _run != null && FindBackTarget() != null)
        {
            var back = Small("Back", ThemeKey.SecondaryButtonBackground);
            back.Clicked += async (_, _) => await GuardRunAsync(GoBackAsync);
            headingActions.Children.Add(back);
        }
        if (step.StepType is "Check" or "Check & confirm" or "Wrap & Copy")
        {
            string runLabel = string.IsNullOrWhiteSpace(state.Message)
                ? "Run"
                : step.StepType == "Check & confirm" ? "Retry" : "Re-run";
            var run = Small(runLabel, ThemeKey.HighlightVioletText);
            run.IsEnabled = !state.Skipped;
            run.Clicked += async (_, _) => await GuardRunAsync(async () =>
            {
                if (step.StepType == "Check") await RunCheckAsync(step);
                else if (step.StepType == "Check & confirm") await RunCheckAndConfirmAsync(step);
                else await RunWrapAndCopyAsync(step);
            });
            headingActions.Children.Add(run);
        }
        if (deployStep && !state.Done && !state.Skipped)
        {
            var deploy = Small("Deploy", ThemeKey.ButtonPrimaryBackground);
            deploy.Clicked += async (_, _) => await GuardRunAsync(() => RunDeployStepAsync(step));
            headingActions.Children.Add(deploy);
        }
        string? handlerKey = step.StepType == "Paste & Apply" ? step.Parser : step.StepType;
        bool missing = (processStep && !_service.CanRunLocalProcesses) ||
            (extended && !(step.StepType == "Paste & Apply" && handlerKey == "marker block") &&
             !_service.Handlers.ContainsKey(handlerKey ?? ""));
        if ((extended || processStep) && !state.Done && !state.Skipped)
        {
            if (missing)
                stack.Children.Add((new Label
                    {
                        Text = $"This step needs {handlerKey?.Split('/')[0]} — open it in a host that provides this action"
                    })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            else if (extended)
            {
                var apply = Small("Run");
                apply.Clicked += async (_, _) => await GuardRunAsync(() => EvaluateAsync(step));
                headingActions.Children.Add(apply);
            }
            else
            {
                string actionText = string.IsNullOrWhiteSpace(state.Message)
                    ? step.StepType switch
                    {
                        "Git commit & push" => "Commit & Push",
                        "Vercel deploy" => "Deploy",
                        _ => "Run"
                    }
                    : "Retry";
                var runProcess = Small(actionText, ThemeKey.ButtonPrimaryBackground);
                runProcess.Clicked += async (_, _) =>
                    await GuardRunAsync(() => RunProcessStepAsync(step));
                headingActions.Children.Add(runProcess);
            }
        }
        var skip = Small(missing && !state.Skipped ? "Override" : state.Skipped ? "Unskip" : "Skip");
        skip.IsEnabled = !state.Done;
        skip.Clicked += async (_, _) => await GuardRunAsync(async () =>
        {
            if (missing && !state.Skipped)
            {
                if (!await ShowConfirmationAsync("Override unavailable step", "Skip this step and record the override?", "Override")) return;
                await LogOverrideAsync(step);
                state.Overridden = true;
            }
            await ToggleSkipAsync(step);
        });
        headingActions.Children.Add(skip);
        heading.Add(headingActions, 2, 0); stack.Children.Add(heading);

        if (step.StepType == "Check" &&
            _service.CheckHandlers.TryGetValue(step.CheckKind ?? "", out var checkHandler) &&
            !string.IsNullOrWhiteSpace(checkHandler.Description))
            stack.Children.Add((new Label
            {
                Text = checkHandler.Description,
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        string normalizedStepText = (step.Text ?? "").ReplaceLineEndings("\n").Trim();
        bool earlierStepShowsText = normalizedStepText.Length > 0 && _steps
            .TakeWhile(candidate => candidate.Id != step.Id)
            .Any(candidate => candidate.StepType is "Check" or "Check & confirm" or "Manual" &&
                string.Equals(
                    (candidate.Text ?? "").ReplaceLineEndings("\n").Trim(),
                    normalizedStepText,
                    StringComparison.Ordinal));
        if (normalizedStepText.Length > 0 && !earlierStepShowsText &&
            (step.StepType is "Check" or "Check & confirm" or "Manual"))
            stack.Children.Add((new Label
            {
                Text = step.Text,
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        foreach (var link in ReadLinks(step.LinksJson))
        {
            var linkButton = Small(link.Label, ThemeKey.SecondaryButtonBackground);
            linkButton.Clicked += async (_, _) =>
            {
                try { await Launcher.OpenAsync(link.Url); }
                catch (Exception ex) { await ShowMessageAsync("Open link", ex.Message); }
            };
            stack.Children.Add(linkButton);
        }

        if (state.Skipped)
            stack.Children.Add((new Label
            {
                Text = state.Overridden
                    ? "overridden"
                    : string.IsNullOrWhiteSpace(state.Message) ? "skipped" : state.Message,
                FontSize = 12
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3,
                classifyPageText: true));
        else if (!string.IsNullOrWhiteSpace(state.Message))
            stack.Children.Add((new Label { Text = state.Message, FontSize = 12, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, state.Done ? ThemeKey.SuccessText : ThemeKey.ErrorText, ThemeKey.PageText3, classifyPageText: true));

        var actions = new HorizontalStackLayout { Spacing = 5 };
        if (step.StepType == "Copy" && !state.Done && !state.Skipped)
        {
            var copy = Small("Copy", ThemeKey.ButtonPrimaryBackground); copy.Clicked += async (_, _) => await GuardRunAsync(() => CopyAndCompleteAsync(step)); actions.Children.Add(copy);
        }
        if (step.StepType == "Paste list" && !state.Done && !state.Skipped)
        {
            var pasteList = Small("Paste list", ThemeKey.ButtonPrimaryBackground);
            pasteList.Clicked += async (_, _) => await GuardRunAsync(() => RunPasteListAsync(step));
            actions.Children.Add(pasteList);
        }
        if (readItemsStep && !state.Done && !state.Skipped)
        {
            if (_itemSourceBinding == null)
            {
                stack.Children.Add((new Label
                {
                    Text = "This project has no item source. Set one in project Settings / Constraints.",
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText2));
                if (_selectedProject != null)
                {
                    var setSource = Small("Set item source", ThemeKey.SecondaryButtonBackground);
                    setSource.Clicked += async (_, _) =>
                        await GuardRunAsync(() => ShowProjectConstraintsAsync(_selectedProject));
                    actions.Children.Add(setSource);
                }
            }
            else
            {
                var read = Small("Read items", ThemeKey.ButtonPrimaryBackground);
                read.Clicked += async (_, _) => await GuardRunAsync(() => RunReadItemsAsync(step));
                actions.Children.Add(read);
            }
        }
        if (step.StepType == "Paste sections" && !state.Done && !state.Skipped)
        {
            var pasteSections = Small("Paste sections", ThemeKey.ButtonPrimaryBackground);
            pasteSections.Clicked += async (_, _) =>
                await GuardRunAsync(() => RunPasteSectionsAsync(step));
            actions.Children.Add(pasteSections);
        }
        if (pasteJsonStep && !state.Done && !state.Skipped)
        {
            var pasteJson = Small("Paste JSON", ThemeKey.ButtonPrimaryBackground);
            pasteJson.Clicked += async (_, _) => await GuardRunAsync(() => RunPasteJsonAsync(step));
            actions.Children.Add(pasteJson);
        }
        if (step.StepType == "Pick items" && !state.Skipped)
            stack.Children.Add(BuildPickItemsControls(step));
        if (choiceStep && !state.Done && !state.Skipped)
        {
            if (!string.IsNullOrWhiteSpace(step.ChoicePrompt))
                stack.Children.Add((new Label { Text = step.ChoicePrompt, LineBreakMode = LineBreakMode.WordWrap })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
            foreach (var choice in ReadChoices(step.ChoicesJson).Take(4))
            {
                var choiceButton = Button(choice.Label, ThemeKey.SecondaryButtonBackground);
                choiceButton.Clicked += async (_, _) => await GuardRunAsync(() => ChooseAsync(step, choice));
                actions.Children.Add(choiceButton);
            }
        }
        if (reviewStep && !state.Skipped)
            stack.Children.Add(BuildReviewListControls(step));
        if (step.StepType == "Check" && !state.Done && !state.Skipped &&
            _checkResultsByStep.TryGetValue(step.Id, out var checkResult))
        {
            foreach (var fixAction in checkResult.FixActions ?? [])
            {
                var fix = Small(fixAction.Label, ThemeKey.SecondaryButtonBackground);
                fix.Clicked += async (_, _) =>
                    await GuardRunAsync(() => ExecuteCheckFixAsync(step, fixAction));
                actions.Children.Add(fix);
            }
        }
        ConfirmStepRun? confirmRun = _confirmRunsByStep.TryGetValue(step.Id, out var activeConfirm)
            ? activeConfirm
            : !string.IsNullOrWhiteSpace(state.LastInput)
                ? new(state.LastInput)
                : null;
        if (confirmStep && !state.Done && !state.Skipped && confirmRun != null)
        {
            var open = Small("Open", ThemeKey.ButtonPrimaryBackground);
            open.Clicked += async (_, _) => await GuardRunAsync(() => OpenConfirmUrlAsync(confirmRun.Url));
            var success = Small(
                string.IsNullOrWhiteSpace(step.ConfirmSuccessLabel) ? "Confirmed" : step.ConfirmSuccessLabel,
                ThemeKey.SuccessButtonBackground);
            success.Clicked += async (_, _) => await GuardRunAsync(() => ConfirmStepSucceededAsync(step));
            var failure = Small(
                string.IsNullOrWhiteSpace(step.ConfirmFailureLabel) ? "Failed" : step.ConfirmFailureLabel,
                ThemeKey.ErrorButtonBackground);
            failure.Clicked += async (_, _) =>
                await GuardRunAsync(() => ConfirmStepFailedAsync(step));
            actions.Children.Add(open);
            actions.Children.Add(success);
            actions.Children.Add(failure);
        }
        if ((processStep || deployStep) && !state.Done && !state.Skipped && state.GitGuardFailed)
        {
            var pull = Small("Pull", ThemeKey.SecondaryButtonBackground);
            pull.Clicked += async (_, _) => await GuardRunAsync(() => PullAndRecheckProcessGuardAsync(step));
            var recheck = Small("Re-check", ThemeKey.SecondaryButtonBackground);
            recheck.Clicked += async (_, _) => await GuardRunAsync(() => CheckProcessGitGuardAsync(step));
            actions.Children.Add(pull);
            actions.Children.Add(recheck);
        }
        if (step.StepType == "Check" && !string.IsNullOrWhiteSpace(state.Output))
            stack.Children.Add((new Editor
            {
                Text = state.Output,
                IsReadOnly = true,
                FontFamily = "Consolas",
                FontSize = 11,
                AutoSize = EditorAutoSizeOption.TextChanges
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.MediaBackground)
              .ThemeColor(InputView.TextColorProperty, ThemeKey.MediaText));
        if ((processStep || deployNeedsFolder) && !state.Done && !state.Skipped &&
            (string.IsNullOrWhiteSpace(_projectFolder) || NeedsProjectFolder(state.Message)))
        {
            var folder = Small("Set Folder", ThemeKey.SecondaryButtonBackground);
            folder.Clicked += async (_, _) =>
            {
                if (_selectedProject != null)
                    await SetProjectFolderAndRefreshAsync(_selectedProject);
            };
            folder.IsEnabled = _selectedProject != null;
            actions.Children.Add(folder);
        }
        if (actions.Children.Count > 0) stack.Children.Add(actions);
        if (_missingVariablesByStep.TryGetValue(step.Id, out var missingVariables) &&
            missingVariables.Count > 0)
            stack.Children.Add(BuildMissingVariables(step, missingVariables));
        if (_missingOutputsByStep.TryGetValue(step.Id, out var missingOutputs) &&
            missingOutputs.Count > 0)
            stack.Children.Add(BuildMissingOutputs(missingOutputs));
        return (new Border
        {
            Content = stack, Padding = 10,
            StrokeThickness = current ? 2 : 1
        }).ThemeColor(Border.StrokeProperty, current ? ThemeKey.HighlightVioletText : ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, current ? ThemeKey.HighlightViolet : ThemeKey.CardBackground);
    }

    private bool HandleMissingReferences(
        DevWorkflowStep step, IReadOnlyList<string> missingVariables,
        IReadOnlyList<string> missingOutputs)
    {
        if (missingVariables.Count == 0 && missingOutputs.Count == 0) return true;
        if (missingVariables.Count > 0)
            _missingVariablesByStep[step.Id] = missingVariables
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missingOutputs.Count > 0)
            _missingOutputsByStep[step.Id] = missingOutputs
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var state = StateFor(step);
        string projectName = _selectedProject?.Name ?? "no selected project";
        var messages = new List<string>();
        if (missingVariables.Count > 0)
            messages.Add($"Missing variable(s) {string.Join(", ", missingVariables)} for {projectName}");
        if (missingOutputs.Count > 0)
            messages.Add($"Missing saved output(s): {string.Join(", ", missingOutputs)}");
        state.Message = string.Join(". ", messages);
        BuildRunUI();
        return false;
    }

    private View BuildMissingVariables(DevWorkflowStep step, IReadOnlyList<string> names)
    {
        var stack = new VerticalStackLayout { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        string projectName = _selectedProject?.Name ?? "no selected project";
        stack.Children.Add((new Label
        {
            Text = $"Missing variable value for {projectName}. Save it here, then run this step again.",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText2,
            classifyPageText: true));
        var editors = new Dictionary<string, Editor>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            stack.Children.Add((new Label
            {
                Text = _variableDefinitions.FirstOrDefault(definition =>
                        string.Equals(definition.Name, name, StringComparison.OrdinalIgnoreCase)) is { } definition &&
                    !string.IsNullOrWhiteSpace(definition.Description)
                        ? $"{{var.{name}}}\n{definition.Description}"
                        : $"{{var.{name}}}",
                FontSize = 12,
                FontAttributes = FontAttributes.Bold
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
            var editor = ThemedEditor($"Value for {name}");
            editors[name] = editor;
            stack.Children.Add(editor);
        }
        var save = Small("Save variable value", ThemeKey.ButtonPrimaryBackground);
        save.IsEnabled = _selectedProject != null;
        save.Clicked += async (_, _) => await GuardRunAsync(async () =>
        {
            if (_selectedProject == null)
                throw new InvalidOperationException("Select a project before saving variable values.");
            foreach (var pair in editors)
                await _service.SaveMissingProjectVariableAsync(
                    Username, _selectedProject.Id, pair.Key,
                    (pair.Value.Text ?? "").ReplaceLineEndings("\n"));
            _missingVariablesByStep.Remove(step.Id);
            StateFor(step).Message = "Variable value saved. Run this step again.";
            BuildRunUI();
        });
        stack.Children.Add(save);
        return stack;
    }

    private static View BuildMissingOutputs(IReadOnlyList<string> names) =>
        (new Label
        {
            Text = $"Run the earlier step that produces {string.Join(", ", names.Select(x => $"{{output.{x}}}"))}, then run this step again.",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText2,
            classifyPageText: true);

    private async Task RunPasteListAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        if (string.IsNullOrWhiteSpace(step.OutputName))
        {
            state.Message = "This step needs an output name. Edit the workflow to add one.";
            BuildRunUI();
            return;
        }
        string? input = await ShowMultilineInputAsync(
            "Paste list", state.LastInput, "Paste a JSON list or a ```json code block");
        if (input == null) return;
        input = input.ReplaceLineEndings("\n");
        state.LastInput = input;
        try
        {
            var parsed = DevWorkflowService.ParseList(input);
            int savedCount = parsed.Items.Count;
            int excludedCount = 0;
            if (!string.IsNullOrWhiteSpace(step.ListSaveStateKey))
            {
                if (_selectedProject == null)
                    throw new InvalidOperationException("Select a project before saving a project list.");
                var saved = await _service.SavePastedListToMemoryAsync(
                    Username, _selectedProject.Id, step.ListSaveStateKey, step.ListSaveMode,
                    step.ListExcludeStateKey, input, step.ListStateDisplayLabel);
                _outputs[step.OutputName] = saved.RunOutputJson;
                savedCount = saved.SavedCount;
                excludedCount = saved.ExcludedCount;
                _projectMemory = await _service.GetProjectMemoryAsync(
                    Username, _selectedProject.Id);
            }
            else
                _outputs[step.OutputName] = parsed.Json;
            state.Done = true;
            state.Skipped = false;
            string counts = parsed.GroupCounts.Count == 0
                ? "no groups"
                : string.Join(", ", parsed.GroupCounts.Select(x => $"{x.Key}: {x.Value}"));
            state.Message = $"Saved {savedCount} item(s)" +
                (string.IsNullOrWhiteSpace(step.ListSaveStateKey)
                    ? $" to {step.OutputName}"
                    : $" to {step.ListSaveStateKey}") +
                $"; left out {excludedCount} blocked item(s) ({counts}).";
            await AdvanceAsync(step);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            state.Done = false;
            state.Message = "Invalid list: " + ex.Message;
            BuildRunUI();
        }
    }

    private async Task RunReadItemsAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        if (_selectedProject == null)
        {
            state.Message = "Select a project before reading items.";
            BuildRunUI();
            return;
        }
        if (string.IsNullOrWhiteSpace(step.ItemQueryName) || string.IsNullOrWhiteSpace(step.OutputName))
        {
            state.Message = "This step needs an item query name and result output name.";
            BuildRunUI();
            return;
        }
        try
        {
            string json = await _service.ReadBoundItemsAsync(
                Username, _selectedProject, step.ItemQueryName);
            json = DevWorkflowService.LimitListItemsByFieldValue(
                json, step.ReadLimitField, step.ReadLimitValue, step.ReadLimitCount ?? 0);
            var parsed = DevWorkflowService.ParseList(json);
            _outputs[step.OutputName] = json;
            state.Done = true;
            state.Skipped = false;
            state.Message = $"Read {parsed.Items.Count} item(s) from {step.ItemQueryName}.";
            await AdvanceAsync(step);
        }
        catch (InvalidOperationException ex)
        {
            state.Message = ex.Message;
            BuildRunUI();
        }
    }

    private async Task RunPasteSectionsAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        var sections = DevWorkflowService.ReadPasteSections(step.SectionsJson);
        string? input = await ShowMultilineInputAsync(
            "Paste sections", state.LastInput, "Paste labeled sections");
        if (input == null) return;
        input = input.ReplaceLineEndings("\n");
        state.LastInput = input;
        try
        {
            var values = DevWorkflowService.ParseSections(input, sections);
            foreach (var pair in values) _outputs[pair.Key] = pair.Value;
            state.Done = true;
            state.Skipped = false;
            state.Message = string.Join("\n", sections.Select(section =>
            {
                string value = values[section.OutputName];
                string firstLine = value.Split('\n').FirstOrDefault()?.Trim() ?? "";
                return $"{section.OutputName}: {(firstLine.Length == 0 ? "(empty)" : firstLine)}";
            }));
            await AdvanceAsync(step);
        }
        catch (InvalidOperationException ex)
        {
            state.Done = false;
            state.Skipped = false;
            state.Message = ex.Message;
            BuildRunUI();
        }
    }

    private async Task RunPasteJsonAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        if (string.IsNullOrWhiteSpace(step.OutputName))
        {
            state.Message = "This step needs a base output name.";
            BuildRunUI();
            return;
        }
        string? input = await ShowMultilineInputAsync(
            "Paste JSON", state.LastInput, "Paste a JSON object or a ```json code block");
        if (input == null) return;
        input = input.ReplaceLineEndings("\n");
        state.LastInput = input;
        try
        {
            var values = DevWorkflowService.ParseJsonObject(
                input, DevWorkflowService.ReadJsonFieldMappings(step.JsonMappingsJson),
                step.OutputName);
            foreach (var pair in values) _outputs[pair.Key] = pair.Value;
            state.Done = true;
            state.Skipped = false;
            state.Message = "Saved " + string.Join(", ", values.Keys.Select(key =>
                "{output." + key + "}")) + ".";
            await AdvanceAsync(step);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            state.Done = false;
            state.Message = "Invalid JSON: " + ex.Message;
            BuildRunUI();
        }
    }

    private async Task RunCheckAndConfirmAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        _confirmRunsByStep.Remove(step.Id);
        _missingVariablesByStep.Remove(step.Id);
        _missingOutputsByStep.Remove(step.Id);
        state.LastInput = "";
        state.Output = "";
        var urlExpansion = await _service.ExpandProjectTemplateAsync(
            Username, step.ConfirmUrlTemplate, _selectedProject, _outputs);
        if (!HandleMissingReferences(
                step, urlExpansion.MissingVariables, urlExpansion.MissingOutputs))
            return;
        if (!Uri.TryCreate(urlExpansion.Text.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            state.Done = false;
            state.Message = "The expanded check URL must be an absolute http or https URL.";
            BuildRunUI();
            return;
        }
        _missingVariablesByStep.Remove(step.Id);
        _missingOutputsByStep.Remove(step.Id);
        _confirmRunsByStep[step.Id] = new(uri.AbsoluteUri);
        var ready = state;
        ready.Done = false;
        ready.Skipped = false;
        ready.Message = "";
        ready.LastInput = uri.AbsoluteUri;
        ready.Output = "";
        BeginRun();
        await PersistAsync();
    }

    private async Task OpenConfirmUrlAsync(string url)
    {
        try { await Launcher.OpenAsync(new Uri(url)); }
        catch (Exception ex) { await ShowMessageAsync("Open URL", ex.Message); }
    }

    private async Task ConfirmStepSucceededAsync(DevWorkflowStep step)
    {
        _confirmRunsByStep.Remove(step.Id);
        _missingVariablesByStep.Remove(step.Id);
        _missingOutputsByStep.Remove(step.Id);
        var state = StateFor(step);
        state.Done = true;
        state.Skipped = false;
        state.Output = "";
        state.Message = string.IsNullOrWhiteSpace(step.ConfirmSuccessLabel)
            ? "Confirmed"
            : step.ConfirmSuccessLabel;
        await AdvanceAsync(step);
    }

    private async Task ConfirmStepFailedAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        state.Done = false;
        state.Skipped = false;
        state.Output = "";
        var expansion = await _service.ExpandProjectTemplateOmittingMissingOutputLinesAsync(
            Username, step.ConfirmFailurePromptTemplate, _selectedProject, _outputs);
        if (!HandleMissingReferences(step, expansion.MissingVariables, Array.Empty<string>()))
            return;
        _missingVariablesByStep.Remove(step.Id);
        _missingOutputsByStep.Remove(step.Id);
        string failurePrompt = expansion.Text;
        if (!string.IsNullOrWhiteSpace(failurePrompt))
        {
            await Clipboard.SetTextAsync(failurePrompt.ReplaceLineEndings("\n"));
            state.Message = "Failure prompt copied";
        }
        else
            state.Message = "Failure recorded";
        if (expansion.MissingOutputs.Count > 0)
            state.Message += $" (without {string.Join(", ", expansion.MissingOutputs)}" +
                " \u2014 those steps weren't run)";
        BeginRun();
        await PersistAsync();
    }

    private async Task<bool> CheckProcessGitGuardAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        bool wasFailed = state.GitGuardFailed;
        var result = await _service.CheckGitAsync(_projectFolder);
        if (result.IsAvailable && result.Passed)
        {
            state.GitGuardFailed = false;
            if (wasFailed)
            {
                state.Message = "";
                BeginRun();
                await PersistAsync();
            }
            return true;
        }
        state.Done = false;
        state.Skipped = false;
        state.GitGuardFailed = true;
        state.Message = step.StepType == "Vercel deploy"
            ? "This folder is behind GitHub (or has uncommitted changes). Deploying now would publish old code. Pull first."
            : "This folder is behind its remote (or has uncommitted changes). Running now could use old code. Pull first.";
        BeginRun();
        await PersistAsync();
        return false;
    }

    private async Task PullAndRecheckProcessGuardAsync(DevWorkflowStep step)
    {
        await _service.PullAsync(_projectFolder);
        await CheckProcessGitGuardAsync(step);
    }

    private async Task RunDeployStepAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        if (_selectedProject == null)
        {
            state.Done = false;
            state.Message = "Select a project before running this step.";
            BuildRunUI();
            return;
        }

        var project = _selectedProject;
        _service.PublishMethods.TryGetValue(project.PublishMethod ?? "", out var method);
        bool needsChoice = method == null ||
            method.Action == DevPublishAction.CustomCommand &&
            string.IsNullOrWhiteSpace(project.PublishCommand);
        if (needsChoice)
        {
            var choice = await ShowPublishMethodQuestionAsync(project, method);
            if (choice == null) return;
            method = choice.Method;
            project.PublishMethod = method.Key;
            if (method.Action == DevPublishAction.CustomCommand)
                project.PublishCommand = choice.Command.ReplaceLineEndings("\n").Trim();
            await _service.SaveProjectAsync(project);
            if (_selectedProject?.Id == project.Id) _selectedProject = project;
        }
        if (method == null) return;

        switch (method.Action)
        {
            case DevPublishAction.Complete:
                state.Done = true;
                state.Skipped = false;
                state.Message = method.CompletionMessage;
                await AdvanceAsync(step);
                return;
            case DevPublishAction.Skip:
                state.Done = false;
                state.Skipped = true;
                state.Overridden = false;
                state.Message = method.CompletionMessage;
                await AdvanceAsync(step);
                return;
            case DevPublishAction.ExistingProcessStep:
            case DevPublishAction.CustomCommand:
                if (!_service.CanRunLocalProcesses)
                {
                    state.Done = false;
                    state.Message = $"This step needs {method.Label} \u2014 open it in a host that provides this action";
                    BuildRunUI();
                    return;
                }
                string processType = method.Action == DevPublishAction.CustomCommand
                    ? "Run command"
                    : method.ProcessStepType;
                string command = method.Action == DevPublishAction.CustomCommand
                    ? project.PublishCommand
                    : "";
                await RunProcessStepAsync(CreateDeployProcessStep(
                    step, processType, command));
                return;
        }
    }

    private async Task<PublishChoice?> ShowPublishMethodQuestionAsync(
        DevWorkflowProject project, DevPublishMethodDefinition? selectedMethod)
    {
        var page = PopupHostPage();
        if (page == null) return null;
        var methods = _service.PublishMethods.Values
            .OrderBy(method => method.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(method => method.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (methods.Count == 0) return null;
        var custom = methods.FirstOrDefault(method =>
            method.Action == DevPublishAction.CustomCommand);
        string suggestedCommand = (project.PublishCommand ?? "").ReplaceLineEndings("\n").Trim();
        if (suggestedCommand.Length == 0 && custom != null &&
            !string.IsNullOrWhiteSpace(custom.LegacyCommandVariableName))
            suggestedCommand = await _service.GetProjectVariableValueByNameAsync(
                Username, project.Id, custom.LegacyCommandVariableName);

        bool customSuggested = selectedMethod?.Action == DevPublishAction.CustomCommand ||
            selectedMethod == null && suggestedCommand.Length > 0;
        var result = new TaskCompletionSource<PublishChoice?>();
        var commandEditor = ThemedEditor(custom?.CommandPlaceholder ?? "Publish command");
        commandEditor.Text = suggestedCommand;
        var status = (new Label
        {
            Text = customSuggested && suggestedCommand.Length > 0
                ? "An existing publish command was found. Confirm it or choose another method."
                : "",
            FontSize = 11,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var content = new VerticalStackLayout { Spacing = 10 };
        content.Children.Add((new Label
        {
            Text = "How does this project get published?",
            FontSize = 17,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));

        ViewportPopupHandle? popup = null;
        void Complete(PublishChoice? choice)
        {
            if (!result.TrySetResult(choice)) return;
            popup?.Close();
        }

        foreach (var definition in methods)
        {
            var option = Button(
                definition.Label,
                selectedMethod?.Key == definition.Key ||
                customSuggested && definition.Action == DevPublishAction.CustomCommand
                    ? ThemeKey.ButtonPrimaryBackground
                    : ThemeKey.SecondaryButtonBackground);
            option.HeightRequest = 48;
            option.FontSize = 13;
            content.Children.Add(option);
            content.Children.Add((new Label
            {
                Text = definition.Description,
                FontSize = 11,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            if (definition.Action == DevPublishAction.CustomCommand)
            {
                content.Children.Add(commandEditor);
                option.Clicked += (_, _) =>
                {
                    string command = (commandEditor.Text ?? "").ReplaceLineEndings("\n").Trim();
                    if (command.Length == 0)
                    {
                        status.Text = "Enter the publish command first.";
                        commandEditor.Focus();
                        return;
                    }
                    Complete(new(definition, command));
                };
            }
            else
                option.Clicked += (_, _) => Complete(new(definition, project.PublishCommand ?? ""));
        }
        content.Children.Add(status);

        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(cancel),
            PopupHeader("Deploy"),
            maximumWidth: 680,
            maximumHeight: 760);
        return await result.Task;
    }

    private static DevWorkflowStep CreateDeployProcessStep(
        DevWorkflowStep source, string stepType, string command) => new()
    {
        Id = source.Id,
        Username = source.Username,
        WorkflowId = source.WorkflowId,
        SortOrder = source.SortOrder,
        StepType = stepType,
        Title = source.Title,
        Text = command,
        ApprovedNext = source.ApprovedNext,
        RejectedNext = source.RejectedNext,
        RequireGitUpToDate = source.RequireGitUpToDate != false
    };

    private async Task RunProcessStepAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        bool git = step.StepType == "Git commit & push";
        bool vercel = step.StepType == "Vercel deploy";
        var expansion = await _service.ExpandProjectTemplateAsync(
            Username, step.Text, _selectedProject, _outputs);
        if (!HandleMissingReferences(
                step, expansion.MissingVariables, expansion.MissingOutputs))
            return;
        if (_selectedProject == null)
        {
            state.Done = false;
            state.Message = "Select a project before running this step.";
            BuildRunUI();
            return;
        }
        if (string.IsNullOrWhiteSpace(_projectFolder))
        {
            state.Done = false;
            state.Message = $"No project folder set for {_selectedProject.Name} on this machine.";
            BuildRunUI();
            return;
        }
        if (!Directory.Exists(_projectFolder))
        {
            state.Done = false;
            state.Message = $"Project folder does not exist: {_projectFolder}";
            BuildRunUI();
            return;
        }
        if (step.RequireGitUpToDate == true && !await CheckProcessGitGuardAsync(step))
            return;

        var page = PopupHostPage();
        if (page == null)
        {
            state.Done = false;
            state.Message = "A popup host is not available.";
            BuildRunUI();
            return;
        }

        string valueName = git ? "Commit message" : "Command";
        var folderLabel = (new Label
        {
            Text = $"Folder\n{_projectFolder}",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var valueLabel = (new Label
        {
            Text = $"{valueName}\n{expansion.Text}",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap,
            IsVisible = !vercel
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var explanation = (new Label
        {
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText);
        var urlLink = Button("", ThemeKey.InfoBackground);
        urlLink.IsVisible = false;
        var commandOutput = new StreamingCommandView(
            outputHeight: 320,
            showHeading: false,
            showCancelButton: false);
        var content = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { folderLabel, valueLabel, explanation, urlLink, commandOutput }
        };
        var run = Button(
            git ? "Commit & Push" : vercel ? "Deploy" : "Run",
            ThemeKey.SuccessButtonBackground);
        var fix = Button("Fix", ThemeKey.SecondaryButtonBackground);
        fix.IsVisible = false;
        var cancel = Button("Cancel", ThemeKey.ErrorButtonBackground);
        cancel.IsVisible = false;
        var close = Button("Close", ThemeKey.NeutralDarkButton);
        var closed = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        CancellationTokenSource? cancellation = null;
        DevVercelFailureKind vercelFailure = DevVercelFailureKind.None;

        void AppendLog(string line) => commandOutput.AppendLine(line);

        run.Clicked += async (_, _) =>
        {
            if (step.RequireGitUpToDate == true && !await CheckProcessGitGuardAsync(step))
            {
                if (closed.TrySetResult(true)) popup?.Close();
                return;
            }
            run.IsEnabled = false;
            fix.IsVisible = false;
            close.IsEnabled = false;
            cancel.IsVisible = true;
            explanation.IsVisible = false;
            urlLink.IsVisible = false;
            commandOutput.IsVisible = true;
            state.Done = false;
            state.Skipped = false;
            state.Message = "";
            BeginRun();
            commandOutput.Reset();
            AppendLog($"$ cd {_projectFolder}");
            cancellation = new CancellationTokenSource();
            DevProcessResult result;
            DevVercelResult? vercelResult = null;
            try
            {
                if (git)
                    result = await _service.GitCommitAndPushAsync(
                        _projectFolder, expansion.Text, AppendLog, cancellation.Token);
                else if (vercel)
                {
                    var commandResult = await commandOutput.RunShellCommandAsync(
                        _projectFolder, "vercel --prod --yes", cancellation.Token);
                    result = new DevProcessResult(
                        commandResult.Started,
                        commandResult.ExitCode,
                        commandResult.Cancelled,
                        commandResult.Error);
                    vercelResult = _service.InterpretVercelDeployResult(
                        result, commandResult.OutputLines);
                }
                else
                {
                    var commandResult = await commandOutput.RunShellCommandAsync(
                        _projectFolder, expansion.Text, cancellation.Token);
                    result = new DevProcessResult(
                        commandResult.Started,
                        commandResult.ExitCode,
                        commandResult.Cancelled,
                        commandResult.Error);
                }
            }
            catch (Exception ex)
            {
                result = new(false, -1, false, ex.Message);
            }
            finally
            {
                cancellation?.Dispose();
                cancellation = null;
                cancel.IsVisible = false;
                close.IsEnabled = true;
            }

            bool succeeded = vercel ? vercelResult?.Succeeded == true : result.Succeeded;
            if (succeeded)
            {
                AppendLog("");
                AppendLog(git
                    ? "Commit and push succeeded."
                    : vercel ? "Vercel production deploy succeeded."
                    : "Command succeeded (exit code 0).");
                if (vercel && vercelResult?.ProductionUrl is { } deployUrl)
                {
                    _outputs["deploy_url"] = deployUrl;
                    urlLink.Text = deployUrl;
                    urlLink.IsVisible = true;
                }
                state.Done = true;
                state.Message = git
                    ? "Committed and pushed"
                    : vercel && !string.IsNullOrWhiteSpace(vercelResult!.ProductionUrl)
                        ? $"Deployed: {vercelResult.ProductionUrl}"
                        : vercel ? "Deployed"
                    : "Command completed";
                run.IsVisible = false;
                await AdvanceAsync(step);
                return;
            }

            string error = vercelResult?.Explanation ?? (result.Cancelled
                    ? "Cancelled."
                    : string.IsNullOrWhiteSpace(result.Error)
                        ? $"Process exited with code {result.ExitCode}."
                        : result.Error);
            AppendLog("");
            AppendLog(error);
            state.Done = false;
            state.Message = error;
            run.Text = "Retry";
            run.IsEnabled = true;
            if (vercel && vercelResult != null)
            {
                vercelFailure = vercelResult.FailureKind;
                explanation.Text = error;
                explanation.IsVisible = true;
                fix.IsVisible = vercelFailure is DevVercelFailureKind.NotInstalled or
                    DevVercelFailureKind.NotLoggedIn or DevVercelFailureKind.NotLinked;
                fix.Text = vercelFailure switch
                {
                    DevVercelFailureKind.NotInstalled => "Install Vercel",
                    DevVercelFailureKind.NotLoggedIn => "Log in",
                    DevVercelFailureKind.NotLinked => "Link project",
                    _ => "Fix"
                };
            }
            await PersistAsync();
        };
        fix.Clicked += async (_, _) =>
        {
            if (vercelFailure == DevVercelFailureKind.NotInstalled)
            {
                run.IsEnabled = false;
                fix.IsEnabled = false;
                close.IsEnabled = false;
                cancel.IsVisible = true;
                commandOutput.IsVisible = true;
                cancellation = new CancellationTokenSource();
                DevVercelResult install;
                try
                {
                    var commandResult = await commandOutput.RunShellCommandAsync(
                        _projectFolder, "npm install -g vercel", cancellation.Token);
                    var processResult = new DevProcessResult(
                        commandResult.Started,
                        commandResult.ExitCode,
                        commandResult.Cancelled,
                        commandResult.Error);
                    install = new DevVercelResult(
                        processResult,
                        null,
                        processResult.Succeeded
                            ? DevVercelFailureKind.None
                            : DevVercelFailureKind.Other,
                        processResult.Succeeded
                            ? "Vercel was installed. Retry the deploy."
                            : processResult.Error);
                }
                catch (Exception ex)
                {
                    install = new DevVercelResult(
                        new DevProcessResult(false, -1, false, ex.Message),
                        null,
                        DevVercelFailureKind.Other,
                        ex.Message);
                }
                finally
                {
                    cancellation?.Dispose();
                    cancellation = null;
                    cancel.IsVisible = false;
                    close.IsEnabled = true;
                    fix.IsEnabled = true;
                }
                explanation.Text = install.Explanation;
                state.Message = install.Explanation;
                if (install.Process.Succeeded)
                {
                    fix.IsVisible = false;
                    vercelFailure = DevVercelFailureKind.None;
                    run.IsEnabled = true;
                    run.Text = "Retry";
                }
                else
                {
                    vercelFailure = install.FailureKind;
                    fix.IsVisible = false;
                    run.IsEnabled = true;
                }
                await PersistAsync();
                return;
            }

            string action = vercelFailure == DevVercelFailureKind.NotLoggedIn
                ? "login"
                : "link";
            var opened = _service.OpenVercelInteractive(_projectFolder, action);
            string message = opened.Started
                ? action == "login"
                    ? "Complete Vercel login in the opened window, then select Retry."
                    : "Complete project linking in the opened window, then select Retry."
                : opened.Error;
            explanation.Text = message;
            state.Message = message;
            if (opened.Started) fix.IsVisible = false;
            await PersistAsync();
        };
        cancel.Clicked += (_, _) => cancellation?.Cancel();
        urlLink.Clicked += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(urlLink.Text)) return;
            try { await Launcher.OpenAsync(new Uri(urlLink.Text)); }
            catch (Exception ex) { await ShowMessageAsync("Open deploy URL", ex.Message); }
        };
        close.Clicked += (_, _) =>
        {
            if (!closed.TrySetResult(true)) return;
            popup?.Close();
        };
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(run, fix, cancel, close),
            PopupHeader(git ? "Git commit & push" : vercel ? "Vercel deploy" : "Run command"),
            maximumWidth: 820,
            maximumHeight: 760);
        await closed.Task;
    }

    private View BuildPickItemsControls(DevWorkflowStep step)
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        var state = StateFor(step);
        string currentKey = "__picked_current_" + (step.OutputName ?? "").ToLowerInvariant();
        if (state.Done)
        {
            if (_outputs.TryGetValue(currentKey, out string? currentJson) &&
                !string.IsNullOrWhiteSpace(currentJson))
            {
                var parsed = DevWorkflowService.ParseList(currentJson);
                foreach (var item in parsed.Items)
                {
                    var row = new Grid
                    {
                        ColumnDefinitions =
                        {
                            new ColumnDefinition(GridLength.Star),
                            new ColumnDefinition(GridLength.Auto)
                        },
                        ColumnSpacing = 6
                    };
                    row.Add((new Label
                    {
                        Text = $"[{item.Group}] {item.Title}",
                        LineBreakMode = LineBreakMode.WordWrap,
                        FontSize = 11
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
                    if (!string.IsNullOrWhiteSpace(step.PickBlockStateKey))
                    {
                        var block = Small("Block", ThemeKey.ErrorButtonBackground);
                        string title = item.Title;
                        block.Clicked += async (_, _) => await GuardRunAsync(() =>
                            BlockPickedItemAsync(step, title));
                        row.Add(block, 1, 0);
                    }
                    stack.Children.Add(row);
                }
            }
            return stack;
        }
        var count = ThemedEntry("Count");
        count.Text = Math.Max(1, step.PickCount ?? 5).ToString();
        count.Keyboard = Keyboard.Numeric;
        var showAll = new CheckBox();
        var showAllRow = new HorizontalStackLayout
        {
            Spacing = 6,
            IsVisible = string.Equals(step.PickMode, "choose", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(step.PickFilterField) &&
                        !string.IsNullOrWhiteSpace(step.PickFilterMode),
            Children =
            {
                showAll,
                (new Label { Text = "Show all", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1)
            }
        };
        var pick = Small("Pick", ThemeKey.ButtonPrimaryBackground);
        pick.Clicked += async (_, _) => await GuardRunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(step.InputName) &&
                string.IsNullOrWhiteSpace(step.PickSourceStateKey))
            {
                StateFor(step).Message = "This step needs a source output name.";
                BuildRunUI();
                return;
            }
            string? source;
            int excludedCount = 0;
            if (!string.IsNullOrWhiteSpace(step.PickSourceStateKey))
            {
                if (_selectedProject == null)
                    throw new InvalidOperationException("Select a project before picking from a project list.");
                var prepared = await _service.PrepareProjectListForPickingAsync(
                    Username, _selectedProject.Id, step.PickSourceStateKey,
                    step.PickExcludeStateKey);
                source = prepared.SourceJson;
                excludedCount = prepared.ExcludedCount;
            }
            else if (!_outputs.TryGetValue(step.InputName!, out source) ||
                     string.IsNullOrWhiteSpace(source))
            {
                HandleMissingReferences(step, Array.Empty<string>(), [step.InputName!]);
                return;
            }
            else if (!string.IsNullOrWhiteSpace(step.PickExcludeStateKey))
            {
                if (_selectedProject == null)
                    throw new InvalidOperationException("Select a project before excluding a project list.");
                var filtered = await _service.ExcludeProjectListFromPickSourceAsync(
                    Username, _selectedProject.Id, source, step.PickExcludeStateKey);
                source = filtered.SourceJson;
                excludedCount = filtered.ExcludedCount;
            }
            if (string.IsNullOrWhiteSpace(step.OutputName))
            {
                StateFor(step).Message = "This step needs a result output name.";
                BuildRunUI();
                return;
            }
            string runSource = source;
            if (!showAll.IsChecked && !string.IsNullOrWhiteSpace(step.PickFilterField) &&
                !string.IsNullOrWhiteSpace(step.PickFilterMode))
                source = DevWorkflowService.FilterListItems(
                    source, step.PickFilterField, step.PickFilterMode);
            if (!int.TryParse((count.Text ?? "").ReplaceLineEndings("\n").Trim(), out int requested) ||
                requested < 1)
            {
                StateFor(step).Message = "Count must be a whole number greater than zero.";
                BuildRunUI();
                return;
            }
            string sourceIdentity = !string.IsNullOrWhiteSpace(step.PickSourceStateKey)
                ? "state_" + step.PickSourceStateKey
                : "output_" + step.InputName;
            string historyKey = "__picked_list_" + sourceIdentity.ToLowerInvariant();
            _outputs.TryGetValue(historyKey, out string? history);
            var groups = (step.IncludedGroups ?? "").ReplaceLineEndings("\n")
                .Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            try
            {
                DevWorkflowPickResult result;
                if (string.Equals(step.PickMode, "choose", StringComparison.OrdinalIgnoreCase))
                {
                    var selection = await ShowPickSelectionAsync(
                        source, history, groups, requested, step);
                    if (selection == null) return;
                    source = selection.SourceJson;
                    if (!string.IsNullOrWhiteSpace(step.InputName))
                    {
                        string mergedSource = DevWorkflowService.MergeListItems(
                            runSource, source);
                        _outputs[step.InputName] = mergedSource;
                        _outputs[step.InputName + "_count"] =
                            (JsonSerializer.Deserialize<List<DevWorkflowListItem>>(mergedSource)?.Count ?? 0)
                            .ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    result = DevWorkflowService.PickSelectedListItems(
                        source, history, selection.SourceIndexes);
                }
                else if (string.Equals(step.PickMode, "first", StringComparison.OrdinalIgnoreCase))
                {
                    var eligible = DevWorkflowService.EligibleListItems(source, history, groups);
                    result = DevWorkflowService.PickSelectedListItems(
                        source, history, eligible.Take(requested).Select(item => item.SourceIndex).ToList());
                }
                else
                    result = DevWorkflowService.PickListItems(source, history, requested, groups);
                if (result.PickedCount == 0)
                {
                    if (step.PickAllowEmpty == true &&
                        string.Equals(step.PickMode, "choose", StringComparison.OrdinalIgnoreCase))
                    {
                        _outputs[historyKey] = history ?? "[]";
                        _outputs[step.OutputName] = "[]";
                        _outputs[currentKey] = "[]";
                        _outputs["__picked_history_items_" + sourceIdentity.ToLowerInvariant()] = "[]";
                        _outputs[step.OutputName + "_count"] = "0";
                        _missingOutputsByStep.Remove(step.Id);
                        var emptyState = StateFor(step);
                        emptyState.Done = true;
                        emptyState.Skipped = false;
                        emptyState.Message = "Continued with no items.";
                        await AdvanceAsync(step);
                        return;
                    }
                    StateFor(step).Message = "No unpicked items remain in the included groups.";
                    BuildRunUI();
                    return;
                }
                _outputs[historyKey] = result.PickedIndexesJson;
                _outputs[step.OutputName] = result.Text;
                _outputs[currentKey] = result.PickedItemsJson;
                _outputs["__picked_history_items_" + sourceIdentity.ToLowerInvariant()] =
                    result.PickedItemsJson;
                _outputs[step.OutputName + "_count"] = result.PickedCount.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                SaveSinglePickedFields(step.OutputName, result.PickedItemsJson);
                _missingOutputsByStep.Remove(step.Id);
                var state = StateFor(step);
                state.Done = true;
                state.Skipped = false;
                string shortage = result.PickedCount < requested
                    ? $" Requested {requested}, but only {result.PickedCount} remained."
                    : "";
                string breakdown = string.Join(", ", result.GroupCounts.Select(x => $"{x.Key}: {x.Value}"));
                state.Message = $"Picked {result.PickedCount} item(s).{shortage}" +
                    (breakdown.Length > 0 ? $" ({breakdown})" : "") +
                    (excludedCount > 0 ? $" Excluded {excludedCount} blocked item(s)." : "") +
                    "\n\n" + result.Text;
                await AdvanceAsync(step);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                StateFor(step).Message = "Could not pick items: " + ex.Message;
                BuildRunUI();
            }
        });
        stack.Children.Add((new Label
        {
            Text = "Count",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        stack.Children.Add(new HorizontalStackLayout { Spacing = 6, Children = { count, pick } });
        if (!string.IsNullOrWhiteSpace(step.PickEmptyHint))
            stack.Children.Add((new Label
            {
                Text = step.PickEmptyHint.Trim(),
                FontSize = 11,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        stack.Children.Add(showAllRow);
        return stack;
    }

    private sealed record PickSelectionResult(
        string SourceJson, IReadOnlyList<int> SourceIndexes);

    private async Task<PickSelectionResult?> ShowPickSelectionAsync(
        string sourceJson, string? history, IReadOnlyList<string> groups,
        int count, DevWorkflowStep step)
    {
        var page = PopupHostPage() ??
                   throw new InvalidOperationException("No page is available for the picker.");
        string currentSource = sourceJson;
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selectionOrder = new List<string>();
        var done = new TaskCompletionSource<PickSelectionResult?>();
        var rows = new CollectionView
        {
            IsGrouped = true,
            MaximumHeightRequest = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Always,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical)
            {
                ItemSpacing = 3
            },
            ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem
        };
        var status = (new Label { FontSize = 11, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var groupLabels = ReadStringMap(step.PickGroupLabelsJson);
        var groupBadges = ReadStringMap(step.PickGroupBadgesJson);
        Button confirm = null!;
        void UpdateConfirm()
        {
            bool none = selected.Count == 0;
            confirm.IsEnabled = !none || step.PickAllowEmpty == true;
            confirm.Text = none && step.PickAllowEmpty == true
                ? "Continue with none"
                : count == 1 ? "Choose" : "Use selected";
        }

        string Identity(DevWorkflowListItem item) =>
            !string.IsNullOrWhiteSpace(item.ItemKey)
                ? $"{item.SourceKey}\n{item.ScopeKey}\n{item.ItemKey}"
                : $"{item.Group}\n{item.Title}";
        string GroupValue(DevWorkflowListItem item) =>
            string.IsNullOrWhiteSpace(step.PickGroupField)
                ? item.Group
                : ReviewField(item, step.PickGroupField);
        string Heading(DevWorkflowListItem item)
        {
            string value = GroupValue(item);
            return groupLabels.TryGetValue(value, out string? heading)
                ? heading
                : string.IsNullOrWhiteSpace(value) ? "Other" : value;
        }
        string ItemText(DevWorkflowListItem item)
        {
            string value = GroupValue(item);
            string badge = groupBadges.TryGetValue(value, out string? configured)
                ? configured.Trim()
                : "";
            string prefix = badge.Length == 0 ? "" : badge + " · ";
            return prefix + item.Title;
        }
        IReadOnlyList<DevWorkflowListItem> Eligible() =>
            DevWorkflowService.EligibleListItems(currentSource, history, groups);
        void SelectAdded(IEnumerable<DevWorkflowListItem> items)
        {
            foreach (var item in items)
            {
                string key = Identity(item);
                if (selected.Contains(key)) continue;
                if (count == 1)
                {
                    selected.Clear();
                    selectionOrder.Clear();
                }
                else if (selected.Count >= count && selectionOrder.Count > 0)
                {
                    selected.Remove(selectionOrder[0]);
                    selectionOrder.RemoveAt(0);
                }
                selected.Add(key);
                selectionOrder.Add(key);
            }
        }
        void RebuildRows()
        {
            var eligible = Eligible();
            var grouped = new List<PickItemGroup>();
            foreach (string heading in eligible.Select(Heading).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var group = new PickItemGroup(heading);
                group.AddRange(eligible.Where(item => string.Equals(
                    Heading(item), heading, StringComparison.OrdinalIgnoreCase)));
                grouped.Add(group);
            }
            rows.ItemsSource = grouped;
            rows.HeightRequest = Math.Min(560, Math.Max(80, eligible.Count * 44));
            status.Text = eligible.Count == 0 ? "No available items." : "";
            UpdateConfirm();
        }

        DevItemSourceDefinition? boundSource = null;
        if (_itemSourceBinding != null)
            _service.ItemSources.TryGetValue(_itemSourceBinding.SourceKey, out boundSource);
        bool canSearch = step.PickAllowSourceSearch == true &&
            _selectedProject != null && boundSource?.SearchItems != null;
        bool canCreate = step.PickAllowSourceCreate == true &&
            _selectedProject != null && boundSource?.CreateItem != null;
        confirm = Button(count == 1 ? "Choose" : "Use selected", ThemeKey.SuccessButtonBackground);
        confirm.IsEnabled = step.PickAllowEmpty == true;
        rows.GroupHeaderTemplate = new DataTemplate(() =>
        {
            var heading = (new Label
            {
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                Margin = new Thickness(0, 4, 0, 2),
                IsVisible = !string.IsNullOrWhiteSpace(step.PickGroupField)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            heading.SetBinding(Label.TextProperty, nameof(PickItemGroup.Name));
            return heading;
        });
        rows.ItemTemplate = new DataTemplate(() =>
        {
            var box = new CheckBox();
            var label = (new Label
            {
                VerticalOptions = LayoutOptions.Center,
                MaxLines = 2,
                LineBreakMode = LineBreakMode.TailTruncation
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star)
                }
            };
            row.Add(box, 0, 0);
            row.Add(label, 1, 0);
            DevWorkflowListItem? current = null;
            bool updating = false;
            row.BindingContextChanged += (_, _) =>
            {
                current = row.BindingContext as DevWorkflowListItem;
                updating = true;
                if (current != null)
                {
                    box.IsChecked = selected.Contains(Identity(current));
                    label.Text = string.IsNullOrWhiteSpace(step.PickGroupField) &&
                                 !string.IsNullOrWhiteSpace(current.Group)
                        ? $"[{current.Group}] {current.Title}"
                        : ItemText(current);
                    ToolTipProperties.SetText(label, current.Title);
                }
                updating = false;
            };
            box.CheckedChanged += (_, e) =>
            {
                if (updating || current == null) return;
                string key = Identity(current);
                if (e.Value)
                {
                    if (count == 1)
                    {
                        selected.Clear();
                        selectionOrder.Clear();
                        selected.Add(key);
                        selectionOrder.Add(key);
                        rows.Dispatcher.Dispatch(RebuildRows);
                        return;
                    }
                    if (selected.Count >= count)
                    {
                        updating = true;
                        box.IsChecked = false;
                        updating = false;
                        status.Text = $"Choose up to {count} item(s), or increase Count.";
                        return;
                    }
                    if (selected.Add(key)) selectionOrder.Add(key);
                }
                else
                {
                    selected.Remove(key);
                    selectionOrder.Remove(key);
                }
                UpdateConfirm();
            };
            return row;
        });
        var addExisting = Button("Add existing", ThemeKey.SecondaryButtonBackground);
        addExisting.IsVisible = canSearch;
        var create = Button("New", ThemeKey.SecondaryButtonBackground);
        create.IsVisible = canCreate;
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        confirm.Clicked += (_, _) =>
        {
            var indexes = Eligible().Where(item => selected.Contains(Identity(item)))
                .Select(item => item.SourceIndex).ToList();
            if (done.TrySetResult(new(currentSource, indexes))) popup?.Close();
        };
        cancel.Clicked += (_, _) =>
        {
            if (done.TrySetResult(null)) popup?.Close();
        };
        addExisting.Clicked += async (_, _) =>
        {
            if (_selectedProject == null) return;
            try
            {
                string? additions = await ShowItemSourceSearchAsync(_selectedProject);
                if (string.IsNullOrWhiteSpace(additions)) return;
                currentSource = DevWorkflowService.MergeListItems(currentSource, additions);
                SelectAdded(JsonSerializer.Deserialize<List<DevWorkflowListItem>>(additions) ?? []);
                status.Text = "Added existing item(s) to this run.";
                RebuildRows();
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                status.Text = ex.Message;
            }
        };
        create.Clicked += async (_, _) =>
        {
            if (_selectedProject == null) return;
            try
            {
                string? addition = await _service.CreateBoundItemAsync(
                    Username, _selectedProject, page);
                if (string.IsNullOrWhiteSpace(addition)) return;
                currentSource = DevWorkflowService.MergeListItems(currentSource, addition);
                SelectAdded(JsonSerializer.Deserialize<List<DevWorkflowListItem>>(addition) ?? []);
                status.Text = "Created and selected a new item.";
                RebuildRows();
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                status.Text = ex.Message;
            }
        };
        RebuildRows();
        var body = new VerticalStackLayout { Spacing = 8, Children = { status, rows } };
        popup = ViewportPopup.Show(page, body,
            PopupButtons(confirm, addExisting, create, cancel),
            PopupHeader($"Choose up to {count}"), maximumWidth: 720, maximumHeight: 760);
        return await done.Task;
    }

    private async Task<string?> ShowItemSourceSearchAsync(DevWorkflowProject project)
    {
        var page = PopupHostPage() ??
                   throw new InvalidOperationException("No page is available for item search.");
        var search = ThemedEntry("Search by title or details");
        var rows = new CollectionView
        {
            MaximumHeightRequest = 520,
            VerticalScrollBarVisibility = ScrollBarVisibility.Always,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical)
            {
                ItemSpacing = 3
            },
            ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem
        };
        var status = (new Label { FontSize = 11, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var selected = new Dictionary<string, DevWorkflowListItem>(StringComparer.OrdinalIgnoreCase);
        var done = new TaskCompletionSource<string?>();
        var find = Button("Search", ThemeKey.SecondaryButtonBackground);
        var add = Button("Add selected", ThemeKey.SuccessButtonBackground);
        add.IsEnabled = false;
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        rows.ItemTemplate = new DataTemplate(() =>
        {
            var box = new CheckBox();
            var label = (new Label
            {
                MaxLines = 2,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star)
                }
            };
            row.Add(box, 0, 0);
            row.Add(label, 1, 0);
            DevWorkflowListItem? current = null;
            bool updating = false;
            row.BindingContextChanged += (_, _) =>
            {
                current = row.BindingContext as DevWorkflowListItem;
                updating = true;
                if (current != null)
                {
                    string key = string.IsNullOrWhiteSpace(current.ItemKey)
                        ? current.Title : current.ItemKey;
                    box.IsChecked = selected.ContainsKey(key);
                    label.Text = string.IsNullOrWhiteSpace(current.Group)
                        ? current.Title : $"[{current.Group}] {current.Title}";
                    ToolTipProperties.SetText(label, current.Title);
                }
                updating = false;
            };
            box.CheckedChanged += (_, args) =>
            {
                if (updating || current == null) return;
                string key = string.IsNullOrWhiteSpace(current.ItemKey)
                    ? current.Title : current.ItemKey;
                if (args.Value) selected[key] = current;
                else selected.Remove(key);
                add.IsEnabled = selected.Count > 0;
            };
            return row;
        });
        find.Clicked += async (_, _) =>
        {
            string query = (search.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (query.Length == 0)
            {
                status.Text = "Enter search text.";
                return;
            }
            List<DevWorkflowListItem> items;
            try
            {
                string json = await _service.SearchBoundItemsAsync(Username, project, query);
                items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(json) ?? [];
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                status.Text = ex.Message;
                return;
            }
            selected.Clear();
            add.IsEnabled = false;
            rows.ItemsSource = items;
            rows.HeightRequest = Math.Min(520, Math.Max(80, items.Count * 44));
            status.Text = items.Count == 0
                ? "No matching items."
                : $"Found {items.Count} item(s).";
        };
        add.Clicked += (_, _) =>
        {
            if (done.TrySetResult(JsonSerializer.Serialize(selected.Values.ToList())))
                popup?.Close();
        };
        cancel.Clicked += (_, _) =>
        {
            if (done.TrySetResult(null)) popup?.Close();
        };
        var body = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { search, status, rows }
        };
        popup = ViewportPopup.Show(page, body, PopupButtons(find, add, cancel),
            PopupHeader("Add existing"), maximumWidth: 680, maximumHeight: 720);
        return await done.Task;
    }

    private static Dictionary<string, string> ReadStringMap(string? json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json ?? "{}") ?? [];
            return new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveSinglePickedFields(string outputName, string pickedItemsJson)
    {
        string prefix = outputName + ".";
        foreach (var key in _outputs.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            _outputs.Remove(key);
        using var document = JsonDocument.Parse(pickedItemsJson);
        if (document.RootElement.GetArrayLength() != 1) return;
        foreach (var property in document.RootElement[0].EnumerateObject())
        {
            _outputs[prefix + property.Name] = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? ""
                : property.Value.ToString();
        }
    }

    private static List<DevWorkflowReviewRule> ReadReviewRules(string? json)
    {
        try { return JsonSerializer.Deserialize<List<DevWorkflowReviewRule>>(json ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<DevWorkflowReviewButton> ReadReviewButtons(string? json)
    {
        try { return JsonSerializer.Deserialize<List<DevWorkflowReviewButton>>(json ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    private static string ReviewField(DevWorkflowListItem item, string field)
    {
        if (field.Equals("title", StringComparison.OrdinalIgnoreCase)) return item.Title;
        if (field.Equals("group", StringComparison.OrdinalIgnoreCase)) return item.Group;
        var pair = item.Fields.FirstOrDefault(candidate =>
            string.Equals(candidate.Key, field, StringComparison.OrdinalIgnoreCase));
        if (pair.Key == null) return "";
        var value = pair.Value;
        return value.Items == null ? value.Text ?? "" : string.Join(", ", value.Items);
    }

    private static bool ReviewMatches(
        DevWorkflowListItem item, string field, string value, bool negate)
    {
        bool equal = string.Equals(ReviewField(item, field).Trim(), value.Trim(),
            StringComparison.OrdinalIgnoreCase);
        return negate ? !equal : equal;
    }

    private static string ReviewItemJson(DevWorkflowListItem item)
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
        return JsonSerializer.Serialize(values);
    }

    private static string FormatReviewItems(IEnumerable<DevWorkflowListItem> source)
    {
        return string.Join("\n", source.Select(item =>
        {
            string status = ReviewField(item, "status").Trim();
            string note = ReviewField(item, "note").Trim();
            string prefix = status.Length == 0 ? "" : $"[{status}] ";
            return prefix + item.Title + (note.Length == 0 ? "" : $" — {note}");
        }));
    }

    private Dictionary<string, string> ReviewItemContext(
        DevWorkflowStep step, DevWorkflowListItem item)
    {
        string sourceKey = item.SourceKey;
        string scopeKey = item.ScopeKey;
        string itemKey = item.ItemKey;
        if (!string.IsNullOrWhiteSpace(step.ReviewTargetItemKeyField))
        {
            sourceKey = _itemSourceBinding?.SourceKey ?? "";
            scopeKey = _itemSourceBinding?.ScopeKey ?? "";
            itemKey = ReviewField(item, step.ReviewTargetItemKeyField).Trim();
        }
        var context = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["item"] = ReviewItemJson(item),
            ["item.title"] = item.Title,
            ["item.group"] = item.Group,
            ["item.status"] = ReviewField(item, "status"),
            ["item.note"] = ReviewField(item, "note"),
            ["item.notes"] = ReviewField(item, "notes"),
            ["item.brief"] = ReviewField(item, "brief"),
            ["item.source_key"] = sourceKey,
            ["item.scope_key"] = scopeKey,
            ["item.key"] = itemKey
        };
        foreach (var field in item.Fields)
            context["item." + field.Key] = ReviewField(item, field.Key);
        return context;
    }

    private static Dictionary<string, string> ReviewAggregateContext(
        IReadOnlyList<DevWorkflowListItem> items)
    {
        var context = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["items"] = FormatReviewItems(items)
        };
        foreach (var group in items.GroupBy(item => ReviewField(item, "status").Trim(),
                     StringComparer.OrdinalIgnoreCase))
            if (!string.IsNullOrWhiteSpace(group.Key))
                context["count." + group.Key] = group.Count().ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
        foreach (string status in new[] { "Done", "Partial", "Not done" })
            context.TryAdd("count." + status, "0");
        return context;
    }

    private View BuildReviewListControls(DevWorkflowStep step)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        var state = StateFor(step);
        string initialItemsKey = "__picked_current_" +
            (step.ReviewInitialItemsInput ?? "").ToLowerInvariant();
        if (!_outputs.ContainsKey(initialItemsKey))
            initialItemsKey = step.ReviewInitialItemsInput ?? "";
        if (!string.IsNullOrWhiteSpace(initialItemsKey) &&
            !string.IsNullOrWhiteSpace(step.ReviewInitialCollectOutput) &&
            _outputs.TryGetValue(initialItemsKey, out string? initialItems) &&
            !string.IsNullOrWhiteSpace(initialItems))
        {
            _outputs.TryGetValue(step.ReviewInitialCollectOutput, out string? collected);
            string merged = DevWorkflowService.MergeListItems(collected ?? "[]", initialItems);
            _outputs[step.ReviewInitialCollectOutput] = merged;
            _outputs[step.ReviewInitialCollectOutput + "_count"] =
                (JsonSerializer.Deserialize<List<DevWorkflowListItem>>(merged)?.Count ?? 0)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (string.IsNullOrWhiteSpace(step.InputName) ||
            !_outputs.TryGetValue(step.InputName, out string? source) ||
            string.IsNullOrWhiteSpace(source))
        {
            stack.Children.Add((new Label
            {
                Text = $"Run the earlier step that produces {{output.{step.InputName}}}.",
                FontSize = 12
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText2));
            return stack;
        }
        List<DevWorkflowListItem> items;
        try { items = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(source) ?? []; }
        catch (JsonException)
        {
            stack.Children.Add((new Label { Text = "The review source is not a valid list." })
                .ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText));
            return stack;
        }
        var buttons = ReadReviewButtons(step.ReviewButtonsJson);
        if (step.ReviewCompactLayout == true)
            return BuildCompactReviewListControls(step, state, items, buttons);
        foreach (var item in items)
        {
            var itemStack = new VerticalStackLayout { Spacing = 4 };
            itemStack.Children.Add((new Label
            {
                Text = (string.IsNullOrWhiteSpace(item.Group) ? "" : $"[{item.Group}] ") + item.Title,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
            foreach (var field in item.Fields)
            {
                string fieldValue = field.Value.Items == null
                    ? field.Value.Text ?? ""
                    : string.Join(", ", field.Value.Items);
                if (fieldValue.Length == 0) continue;
                itemStack.Children.Add((new Label
                {
                    Text = $"{field.Key}: {fieldValue}", FontSize = 11,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            }
            if (!state.Done)
                foreach (var buttonDefinition in buttons.Where(button => ReviewMatches(
                             item, button.Field, button.Value, button.Negate)))
                {
                    string useKey = item.SourceIndex + ":" + buttonDefinition.Label;
                    if (state.UsedReviewButtons.Contains(useKey)) continue;
                    var button = Small(buttonDefinition.Label, ThemeKey.SecondaryButtonBackground);
                    button.Clicked += async (_, _) => await GuardRunAsync(() =>
                        ApplyReviewButtonAsync(step, item, buttonDefinition, useKey));
                    itemStack.Children.Add(button);
                }
            stack.Children.Add(Card(itemStack));
        }
        if (!state.Done)
            foreach (var buttonDefinition in buttons.Where(button => button.AlsoApplyToAll))
            {
                string applyAllField = string.IsNullOrWhiteSpace(buttonDefinition.ApplyAllField)
                    ? buttonDefinition.Field
                    : buttonDefinition.ApplyAllField;
                string applyAllValue = string.IsNullOrWhiteSpace(buttonDefinition.ApplyAllField)
                    ? buttonDefinition.Value
                    : buttonDefinition.ApplyAllValue;
                bool applyAllNegate = string.IsNullOrWhiteSpace(buttonDefinition.ApplyAllField)
                    ? buttonDefinition.Negate
                    : buttonDefinition.ApplyAllNegate;
                var remaining = items.Where(item => ReviewMatches(
                        item, applyAllField, applyAllValue, applyAllNegate) &&
                    !ReviewItemHandled(state, item.SourceIndex))
                    .ToList();
                if (remaining.Count == 0) continue;
                var applyAll = Button(
                    string.IsNullOrWhiteSpace(buttonDefinition.ApplyAllLabel)
                        ? buttonDefinition.Label + " all"
                        : buttonDefinition.ApplyAllLabel,
                    ThemeKey.SecondaryButtonBackground);
                applyAll.Clicked += async (_, _) => await GuardRunAsync(() =>
                    ApplyReviewButtonToAllAsync(step, remaining, buttonDefinition));
                stack.Children.Add(applyAll);
            }
        if (!state.Done && !string.IsNullOrWhiteSpace(step.ReviewPromptTemplate))
        {
            var matching = items.Where(item => ReviewMatches(item,
                step.ReviewPromptField, step.ReviewPromptValue,
                step.ReviewPromptNegate == true)).ToList();
            if (matching.Count > 0)
            {
                var copyPrompt = Button(
                    string.IsNullOrWhiteSpace(step.ReviewPromptLabel)
                        ? "Copy prompt for these items"
                        : step.ReviewPromptLabel,
                    ThemeKey.SecondaryButtonBackground);
                copyPrompt.Clicked += async (_, _) => await GuardRunAsync(() =>
                    CopyReviewPromptAsync(step, matching));
                stack.Children.Add(copyPrompt);
            }
        }
        if (!state.Done)
        {
            var finish = Button("Finish review", ThemeKey.SuccessButtonBackground);
            finish.Clicked += async (_, _) => await GuardRunAsync(() => FinishReviewAsync(step, items));
            stack.Children.Add(finish);
        }
        return stack;
    }

    private View BuildCompactReviewListControls(
        DevWorkflowStep step,
        StepChecklistState state,
        IReadOnlyList<DevWorkflowListItem> items,
        IReadOnlyList<DevWorkflowReviewButton> buttons)
    {
        var root = new VerticalStackLayout { Spacing = 8 };
        var groups = BuildReviewGroups(step, items);
        var summaryParts = new List<string>();
        foreach (var group in groups)
        {
            var selections = group.Items
                .Select(item => ReviewSelection(state, item.SourceIndex))
                .Where(value => value.Length > 0)
                .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
                .Select(values => $"{values.Count()} {values.Key.ToLowerInvariant()}")
                .ToList();
            summaryParts.Add(selections.Count == 0
                ? $"{group.Label}: {group.Items.Count}"
                : $"{group.Label}: {group.Items.Count} ({string.Join(", ", selections)})");
        }
        root.Children.Add((new Label
        {
            Text = string.Join(" · ", summaryParts),
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));

        if (!state.Done)
        {
            var topActions = new FlexLayout
            {
                Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
                Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start,
                AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
            };
            foreach (var definition in buttons.Where(button => button.AlsoApplyToAll))
            {
                string field = string.IsNullOrWhiteSpace(definition.ApplyAllField)
                    ? definition.Field : definition.ApplyAllField;
                string value = string.IsNullOrWhiteSpace(definition.ApplyAllField)
                    ? definition.Value : definition.ApplyAllValue;
                bool negate = string.IsNullOrWhiteSpace(definition.ApplyAllField)
                    ? definition.Negate : definition.ApplyAllNegate;
                var remaining = items.Where(item =>
                    ReviewMatches(item, field, value, negate) &&
                    !string.Equals(ReviewSelection(state, item.SourceIndex), definition.Label,
                        StringComparison.Ordinal)).ToList();
                if (remaining.Count == 0) continue;
                var applyAll = Small(
                    string.IsNullOrWhiteSpace(definition.ApplyAllLabel)
                        ? definition.Label + " all" : definition.ApplyAllLabel,
                    ThemeKey.SecondaryButtonBackground);
                applyAll.Clicked += async (_, _) => await GuardRunAsync(() =>
                    ApplyReviewButtonToAllAsync(step, remaining, definition));
                topActions.Children.Add(applyAll);
            }
            if (!string.IsNullOrWhiteSpace(step.ReviewPromptTemplate))
            {
                var matching = items.Where(item => ReviewMatches(item,
                    step.ReviewPromptField, step.ReviewPromptValue,
                    step.ReviewPromptNegate == true)).ToList();
                if (matching.Count > 0)
                {
                    var copyPrompt = Small(
                        string.IsNullOrWhiteSpace(step.ReviewPromptLabel)
                            ? "Copy prompt for these items" : step.ReviewPromptLabel,
                        ThemeKey.SecondaryButtonBackground);
                    copyPrompt.Clicked += async (_, _) => await GuardRunAsync(() =>
                        CopyReviewPromptAsync(step, matching));
                    topActions.Children.Add(copyPrompt);
                }
            }
            var finish = Small("Finish review", ThemeKey.SuccessButtonBackground);
            finish.Clicked += async (_, _) => await GuardRunAsync(() => FinishReviewAsync(step, items));
            topActions.Children.Add(finish);
            root.Children.Add(topActions);
        }

        var hiddenFields = ParseReviewFieldList(step.ReviewHiddenFields)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var displayFields = ParseReviewFieldList(step.ReviewDisplayFields);
        var expandedGroups = groups
            .Where((group, index) => index == 0 || !group.StartCollapsed)
            .Select(group => group.Label)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new CollectionView
        {
            MaximumHeightRequest = 620,
            VerticalScrollBarVisibility = ScrollBarVisibility.Always,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical)
            {
                ItemSpacing = 2
            },
            ItemSizingStrategy = ItemSizingStrategy.MeasureFirstItem
        };
        list.ItemTemplate = new DataTemplate(() =>
        {
            var host = new ContentView();
            host.BindingContextChanged += (_, _) =>
            {
                host.Content = host.BindingContext is DevWorkflowListItem item
                    ? BuildCompactReviewRow(
                        step, state, item, buttons, hiddenFields, displayFields)
                    : null;
            };
            return host;
        });
        void RefreshVisibleRows()
        {
            var visibleItems = groups
                .Where(group => expandedGroups.Contains(group.Label))
                .SelectMany(group => group.Items)
                .ToList();
            list.ItemsSource = visibleItems;
            list.HeightRequest = Math.Min(620, Math.Max(80, visibleItems.Count * 44));
        }
        var groupToggles = new FlexLayout
        {
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
        };
        for (int groupIndex = 0; groupIndex < groups.Count; groupIndex++)
        {
            var group = groups[groupIndex];
            bool collapsed = !expandedGroups.Contains(group.Label);
            var toggle = Small(
                collapsed ? $"Show {group.Label} ({group.Items.Count})" : $"Hide {group.Label} ({group.Items.Count})",
                ThemeKey.SecondaryButtonBackground);
            toggle.Clicked += (_, _) =>
            {
                if (!expandedGroups.Add(group.Label)) expandedGroups.Remove(group.Label);
                bool visible = expandedGroups.Contains(group.Label);
                toggle.Text = visible
                    ? $"Hide {group.Label} ({group.Items.Count})"
                    : $"Show {group.Label} ({group.Items.Count})";
                RefreshVisibleRows();
            };
            groupToggles.Children.Add(toggle);
            if (!state.Done)
                foreach (var definition in buttons.Where(button => button.AlsoApplyToEachGroup))
                {
                    string groupField = string.IsNullOrWhiteSpace(definition.ApplyGroupField)
                        ? step.ReviewGroupField
                        : definition.ApplyGroupField;
                    if (string.IsNullOrWhiteSpace(groupField)) continue;
                    var remaining = group.Items.Where(item =>
                            ReviewMatches(item, groupField, group.Value, false) &&
                            ReviewMatches(item, definition.Field, definition.Value, definition.Negate) &&
                            !string.Equals(ReviewSelection(state, item.SourceIndex), definition.Label,
                                StringComparison.Ordinal))
                        .ToList();
                    if (remaining.Count == 0) continue;
                    var applyGroup = Small(
                        string.IsNullOrWhiteSpace(definition.ApplyGroupLabel)
                            ? definition.Label + " this group"
                            : definition.ApplyGroupLabel,
                        ThemeKey.SecondaryButtonBackground);
                    applyGroup.Clicked += async (_, _) => await GuardRunAsync(() =>
                        ApplyReviewButtonToAllAsync(step, remaining, definition));
                    groupToggles.Children.Add(applyGroup);
                }
        }
        root.Children.Add(groupToggles);
        RefreshVisibleRows();
        root.Children.Add(list);
        return root;
    }

    private View BuildCompactReviewRow(
        DevWorkflowStep step,
        StepChecklistState state,
        DevWorkflowListItem item,
        IReadOnlyList<DevWorkflowReviewButton> buttons,
        IReadOnlySet<string> hidden,
        IReadOnlyList<string> display)
    {
        var title = (new Label
        {
            Text = item.Title,
            FontAttributes = FontAttributes.Bold,
            FontSize = 12,
            MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        ToolTipProperties.SetText(title, item.Title);
        var expandTitle = new TapGestureRecognizer();
        expandTitle.Tapped += (_, _) =>
        {
            bool expanded = title.MaxLines == 0;
            title.MaxLines = expanded ? 1 : 0;
            title.LineBreakMode = expanded ? LineBreakMode.TailTruncation : LineBreakMode.WordWrap;
        };
        title.GestureRecognizers.Add(expandTitle);

        IEnumerable<KeyValuePair<string, DevWorkflowListValue>> fields = item.Fields;
        if (display.Count > 0)
            fields = display.Select(name => item.Fields.FirstOrDefault(field =>
                    string.Equals(field.Key, name, StringComparison.OrdinalIgnoreCase)))
                .Where(field => !string.IsNullOrWhiteSpace(field.Key));
        var detailValues = fields
            .Where(field => !hidden.Contains(field.Key))
            .Select(field => field.Value.Items == null
                ? field.Value.Text ?? "" : string.Join(", ", field.Value.Items))
            .Where(value => value.Length > 0)
            .ToList();
        var left = new VerticalStackLayout { Spacing = 1 };
        left.Children.Add(title);
        if (detailValues.Count > 0)
            left.Children.Add((new Label
            {
                Text = string.Join(" · ", detailValues),
                FontSize = 10,
                MaxLines = 1,
                LineBreakMode = LineBreakMode.TailTruncation
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        string selected = ReviewSelection(state, item.SourceIndex);
        if (selected.Length > 0)
        {
            bool negative = selected.Contains("reject", StringComparison.OrdinalIgnoreCase) ||
                            selected.Contains("skip", StringComparison.OrdinalIgnoreCase) ||
                            selected.Contains("not ", StringComparison.OrdinalIgnoreCase);
            left.Children.Add((new Label
            {
                Text = (negative ? "✗ " : "✓ ") + selected,
                FontSize = 10
            }).ThemeColor(Label.TextColorProperty,
                negative ? ThemeKey.WarningText : ThemeKey.SuccessText,
                ThemeKey.CardText2));
        }

        var actions = new HorizontalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center };
        if (!state.Done)
            foreach (var definition in buttons.Where(button => ReviewMatches(
                         item, button.Field, button.Value, button.Negate)))
            {
                var action = Small(definition.Label, ThemeKey.SecondaryButtonBackground);
                action.IsEnabled = !string.Equals(selected, definition.Label, StringComparison.Ordinal);
                string useKey = item.SourceIndex + ":" + definition.Label;
                action.Clicked += async (_, _) => await GuardRunAsync(() =>
                    ApplyReviewButtonAsync(step, item, definition, useKey));
                actions.Children.Add(action);
            }
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6,
            Padding = new Thickness(4, 3)
        };
        row.Add(left, 0, 0);
        row.Add(actions, 1, 0);
        return row;
    }

    private static List<string> ParseReviewFieldList(string? value) =>
        (value ?? "").ReplaceLineEndings("\n")
        .Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static List<(string Value, string Label, bool StartCollapsed, List<DevWorkflowListItem> Items)>
        BuildReviewGroups(DevWorkflowStep step, IReadOnlyList<DevWorkflowListItem> items)
    {
        if (string.IsNullOrWhiteSpace(step.ReviewGroupField))
            return [("", "Items", false, items.ToList())];
        List<DevWorkflowReviewGroup> configured;
        try
        {
            configured = JsonSerializer.Deserialize<List<DevWorkflowReviewGroup>>(
                step.ReviewGroupsJson ?? "[]") ?? [];
        }
        catch (JsonException) { configured = []; }
        string Value(DevWorkflowListItem item) => ReviewField(item, step.ReviewGroupField);
        var result = new List<(string, string, bool, List<DevWorkflowListItem>)>();
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in configured)
        {
            var matching = items.Where(item => string.Equals(
                Value(item), definition.Value, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matching.Count == 0) continue;
            included.Add(definition.Value);
            result.Add((definition.Value,
                string.IsNullOrWhiteSpace(definition.Label) ? definition.Value : definition.Label,
                definition.StartCollapsed, matching));
        }
        foreach (var value in items.Select(Value).Where(value => !included.Contains(value))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            included.Add(value);
            result.Add((value, string.IsNullOrWhiteSpace(value) ? "Other" : value, false,
                items.Where(item => string.Equals(Value(item), value,
                    StringComparison.OrdinalIgnoreCase)).ToList()));
        }
        return result;
    }

    private static bool ReviewItemHandled(StepChecklistState state, int sourceIndex) =>
        state.ReviewSelections.ContainsKey(sourceIndex) ||
        state.UsedReviewButtons.Any(key => key.StartsWith(
            sourceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":",
            StringComparison.Ordinal));

    private static string ReviewSelection(StepChecklistState state, int sourceIndex)
    {
        if (state.ReviewSelections.TryGetValue(sourceIndex, out string? selection)) return selection;
        string prefix = sourceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
        string? legacy = state.UsedReviewButtons.FirstOrDefault(key => key.StartsWith(prefix, StringComparison.Ordinal));
        return legacy == null ? "" : legacy[prefix.Length..];
    }

    private static bool SetReviewSelection(StepChecklistState state, int sourceIndex, string label)
    {
        if (string.Equals(ReviewSelection(state, sourceIndex), label, StringComparison.Ordinal)) return false;
        string prefix = sourceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
        state.UsedReviewButtons.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        state.UsedReviewButtons.Add(prefix + label);
        state.ReviewSelections[sourceIndex] = label;
        return true;
    }

    private async Task ApplyReviewButtonAsync(DevWorkflowStep step, DevWorkflowListItem item,
        DevWorkflowReviewButton button, string useKey)
    {
        var state = StateFor(step);
        if (!SetReviewSelection(state, item.SourceIndex, button.Label)) return;
        bool runOutputAction = await ApplyReviewRunOutputActionAsync(
            step, item, button.Action);
        var expanded = IsNoOpAction(button.Action) || runOutputAction
            ? []
            : await ExpandMemoryActionsAsync(
                [button.Action], context: ReviewItemContext(step, item));
        expanded = await SelectMemoryActionsForApplicationAsync(
            state, expanded, "review:" + useKey);
        BeginRun();
        _run!.StateJson = JsonSerializer.Serialize(_runStates);
        _run.OutputsJson = JsonSerializer.Serialize(_outputs);
        if (expanded.Count > 0)
            await _service.SaveRunAndApplyMemoryActionsAsync(_run, expanded);
        else
            await _service.SaveRunAsync(_run);
        if (_selectedProject != null)
        {
            _projectMemory = await _service.GetProjectMemoryAsync(Username, _selectedProject.Id);
            _projectMemoryHeader = await BuildProjectMemoryHeaderAsync();
        }
        state.Message = $"{button.Label}: {item.Title}";
        BuildRunUI();
    }

    private static bool IsNoOpAction(DevWorkflowCompletionAction action) =>
        string.IsNullOrWhiteSpace(action.Operation) ||
        string.Equals(action.Operation.Trim(), "none", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> ApplyReviewRunOutputActionAsync(
        DevWorkflowStep step, DevWorkflowListItem reviewedItem,
        DevWorkflowCompletionAction action)
    {
        string operation = (action.Operation ?? "").ReplaceLineEndings("\n").Trim().ToLowerInvariant();
        var state = StateFor(step);
        if (operation == "remove created source item from output")
        {
            string removeOutput = (action.StateKey ?? "").ReplaceLineEndings("\n").Trim();
            ValidateReviewOutputName(action.Operation, removeOutput);
            string removeKey = ReviewCreationKey(step, reviewedItem);
            if (state.CreatedReviewItems.TryGetValue(removeKey, out var createdItem))
                UpdateReviewOutput(removeOutput, createdItem, collect: false);
            return true;
        }
        if (operation == "create source item from row and collect")
        {
            if (_selectedProject == null)
                throw new InvalidOperationException("Select a project before creating an item.");
            string createOutput = (action.StateKey ?? "").ReplaceLineEndings("\n").Trim();
            ValidateReviewOutputName(action.Operation, createOutput);
            string creationKey = ReviewCreationKey(step, reviewedItem);
            if (!state.CreatedReviewItems.TryGetValue(creationKey, out var created))
            {
                Dictionary<string, string> mappings;
                try
                {
                    mappings = JsonSerializer.Deserialize<Dictionary<string, string>>(
                        (action.ItemFieldMappingsJson ?? "{}").ReplaceLineEndings("\n")) ?? [];
                }
                catch (JsonException ex)
                {
                    throw new InvalidOperationException(
                        "The create-item field mapping is not valid JSON.", ex);
                }
                if (mappings.Count == 0 || mappings.Keys.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidOperationException(
                        "The create-item action needs at least one named field mapping.");
                var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var context = ReviewItemContext(step, reviewedItem);
                foreach (var mapping in mappings)
                {
                    var expansion = await _service.ExpandProjectTemplateAsync(
                        Username, mapping.Value ?? "", _selectedProject, _outputs,
                        context: context);
                    if (expansion.MissingVariables.Count > 0 || expansion.MissingOutputs.Count > 0)
                        throw new InvalidOperationException(
                            $"Could not expand create-item field '{mapping.Key}'.");
                    fields[mapping.Key.Trim()] = expansion.Text;
                }
                created = await _service.CreateBoundItemFromFieldsAsync(
                    Username, _selectedProject, fields);
                state.CreatedReviewItems[creationKey] = created;
                BeginRun();
                _run!.StateJson = JsonSerializer.Serialize(_runStates);
                _run.OutputsJson = JsonSerializer.Serialize(_outputs);
                await _service.SaveRunAsync(_run);
            }
            UpdateReviewOutput(createOutput, created, collect: true);
            BeginRun();
            _run!.StateJson = JsonSerializer.Serialize(_runStates);
            _run.OutputsJson = JsonSerializer.Serialize(_outputs);
            await _service.SaveRunAsync(_run);
            return true;
        }
        if (operation is not ("collect into output" or "remove from output")) return false;
        string outputName = (action.StateKey ?? "").ReplaceLineEndings("\n").Trim();
        ValidateReviewOutputName(action.Operation, outputName);
        string existingCreationKey = ReviewCreationKey(step, reviewedItem);
        var target = state.CreatedReviewItems.GetValueOrDefault(existingCreationKey) ??
                     ResolveReviewRunOutputItem(step, reviewedItem);
        UpdateReviewOutput(outputName, target, operation == "collect into output");
        return true;
    }

    private static void ValidateReviewOutputName(string? operation, string outputName)
    {
        if (!DevWorkflowService.IsValidVariableName(outputName))
            throw new InvalidOperationException(
                $"Review action '{operation}' needs a valid output name.");
    }

    private void UpdateReviewOutput(
        string outputName, DevWorkflowListItem target, bool collect)
    {
        var items = _outputs.TryGetValue(outputName, out string? current) &&
                    !string.IsNullOrWhiteSpace(current)
            ? JsonSerializer.Deserialize<List<DevWorkflowListItem>>(current) ?? []
            : [];
        bool SameItem(DevWorkflowListItem candidate)
        {
            if (!string.IsNullOrWhiteSpace(target.ItemKey))
                return string.Equals(candidate.SourceKey, target.SourceKey, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(candidate.ScopeKey, target.ScopeKey, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(candidate.ItemKey, target.ItemKey, StringComparison.OrdinalIgnoreCase);
            return string.Equals(candidate.Title.Trim(), target.Title.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }
        if (collect)
        {
            if (!items.Any(SameItem)) items.Add(target);
        }
        else
            items.RemoveAll(item => SameItem(item));
        items = items.Select((item, index) => item with { SourceIndex = index + 1 }).ToList();
        _outputs[outputName] = JsonSerializer.Serialize(items);
        _outputs[outputName + "_count"] = items.Count.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string ReviewCreationKey(
        DevWorkflowStep step, DevWorkflowListItem item)
    {
        string identity = $"{step.Id}\n{item.SourceIndex}\n{ReviewItemJson(item)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private DevWorkflowListItem ResolveReviewRunOutputItem(
        DevWorkflowStep step, DevWorkflowListItem reviewedItem)
    {
        var context = ReviewItemContext(step, reviewedItem);
        string sourceKey = context["item.source_key"];
        string scopeKey = context["item.scope_key"];
        string itemKey = context["item.key"];
        if (!string.IsNullOrWhiteSpace(itemKey))
            foreach (string value in _outputs.Values)
            {
                List<DevWorkflowListItem>? candidates;
                try { candidates = JsonSerializer.Deserialize<List<DevWorkflowListItem>>(value); }
                catch (JsonException) { continue; }
                var match = candidates?.FirstOrDefault(candidate =>
                    string.Equals(candidate.SourceKey, sourceKey, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.ScopeKey, scopeKey, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(candidate.ItemKey, itemKey, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
        return reviewedItem with
        {
            SourceKey = sourceKey,
            ScopeKey = scopeKey,
            ItemKey = itemKey
        };
    }

    private async Task ApplyReviewButtonToAllAsync(
        DevWorkflowStep step,
        IReadOnlyList<DevWorkflowListItem> items,
        DevWorkflowReviewButton button)
    {
        var state = StateFor(step);
        var expanded = new List<DevExpandedCompletionAction>();
        foreach (var item in items)
        {
            string useKey = item.SourceIndex + ":" + button.Label;
            if (!SetReviewSelection(state, item.SourceIndex, button.Label)) continue;
            bool runOutputAction = await ApplyReviewRunOutputActionAsync(
                step, item, button.Action);
            if (!IsNoOpAction(button.Action) && !runOutputAction)
                expanded.AddRange(await ExpandMemoryActionsAsync(
                    [button.Action], context: ReviewItemContext(step, item)));
        }
        expanded = await SelectMemoryActionsForApplicationAsync(
            state, expanded, "review-all:" + button.Label);
        BeginRun();
        _run!.StateJson = JsonSerializer.Serialize(_runStates);
        _run.OutputsJson = JsonSerializer.Serialize(_outputs);
        if (expanded.Count > 0)
            await _service.SaveRunAndApplyMemoryActionsAsync(_run, expanded);
        else
            await _service.SaveRunAsync(_run);
        state.Message = $"{button.Label}: {items.Count} item(s).";
        BuildRunUI();
    }

    private async Task CopyReviewPromptAsync(
        DevWorkflowStep step, IReadOnlyList<DevWorkflowListItem> items)
    {
        var expansion = await _service.ExpandProjectTemplateAsync(
            Username, step.ReviewPromptTemplate, _selectedProject, _outputs,
            context: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["items"] = FormatReviewItems(items)
            });
        if (!HandleMissingReferences(step, expansion.MissingVariables, expansion.MissingOutputs)) return;
        await Clipboard.SetTextAsync(expansion.Text);
        StateFor(step).Message = $"Copied prompt for {items.Count} item(s).";
        BuildRunUI();
    }

    private async Task FinishReviewAsync(
        DevWorkflowStep step, IReadOnlyList<DevWorkflowListItem> items)
    {
        var expanded = new List<DevExpandedCompletionAction>();
        var changes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in ReadReviewRules(step.ReviewRulesJson))
        {
            foreach (var item in items.Where(item => ReviewMatches(
                         item, rule.Field, rule.Value, rule.Negate)))
            {
                expanded.AddRange(await ExpandMemoryActionsAsync(
                    [rule.Action], context: ReviewItemContext(step, item)));
                string label = string.IsNullOrWhiteSpace(rule.Action.DisplayLabel)
                    ? rule.Action.StateKey
                    : rule.Action.DisplayLabel;
                string key = rule.Action.Operation + " " + label;
                changes[key] = changes.GetValueOrDefault(key) + 1;
            }
        }
        var aggregateContext = ReviewAggregateContext(items);
        expanded.AddRange(await ExpandMemoryActionsAsync(
            ReadMemoryActions(step.CompletionActionsJson), context: aggregateContext));
        var state = StateFor(step);
        state.Done = true;
        state.Skipped = false;
        state.Message = changes.Count == 0
            ? $"Reviewed {items.Count} item(s)."
            : $"Reviewed {items.Count} item(s): " + string.Join(", ",
                changes.Select(change => $"{change.Key} ({change.Value})")) + ".";
        await AdvanceAsync(step, expandedActionsOverride: expanded);
    }

    private async Task BlockPickedItemAsync(DevWorkflowStep step, string title)
    {
        if (_selectedProject == null || string.IsNullOrWhiteSpace(step.OutputName) ||
            string.IsNullOrWhiteSpace(step.PickBlockStateKey)) return;
        string currentKey = "__picked_current_" + step.OutputName.ToLowerInvariant();
        if (!_outputs.TryGetValue(currentKey, out string? currentJson)) return;
        using var currentDocument = JsonDocument.Parse(currentJson);
        var item = currentDocument.RootElement.EnumerateArray().FirstOrDefault(element =>
            element.TryGetProperty("title", out var property) &&
            string.Equals(property.GetString()?.Trim(), title.Trim(),
                StringComparison.OrdinalIgnoreCase));
        if (item.ValueKind == JsonValueKind.Undefined) return;
        await _service.AppendUniqueProjectListItemAsync(
            Username, _selectedProject.Id, step.PickBlockStateKey, item.GetRawText(),
            step.PickBlockDisplayLabel, step.PickBlockRemoveLabel);
        string retained = DevWorkflowService.RemoveExternalListTitle(currentJson, title);
        string? source;
        if (!string.IsNullOrWhiteSpace(step.PickSourceStateKey))
        {
            var prepared = await _service.PrepareProjectListForPickingAsync(
                Username, _selectedProject.Id, step.PickSourceStateKey,
                step.PickExcludeStateKey);
            source = prepared.SourceJson;
        }
        else
        {
            source = _outputs.TryGetValue(step.InputName ?? "", out var outputSource)
                ? outputSource
                : null;
            if (source != null && !string.IsNullOrWhiteSpace(step.PickExcludeStateKey))
                source = (await _service.ExcludeProjectListFromPickSourceAsync(
                    Username, _selectedProject.Id, source, step.PickExcludeStateKey)).SourceJson;
        }
        string sourceIdentity = !string.IsNullOrWhiteSpace(step.PickSourceStateKey)
            ? "state_" + step.PickSourceStateKey
            : "output_" + step.InputName;
        string historyItemsKey = "__picked_history_items_" + sourceIdentity.ToLowerInvariant();
        _outputs.TryGetValue(historyItemsKey, out string? historyItems);
        if (!string.IsNullOrWhiteSpace(source))
        {
            source = DevWorkflowService.ExcludeExternalTitlesFromPickSource(
                source, historyItems ?? "[]");
            var replacement = DevWorkflowService.PickListItems(
                source, null, 1,
                (step.IncludedGroups ?? "").ReplaceLineEndings("\n")
                    .Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries |
                                           StringSplitOptions.TrimEntries));
            if (replacement.PickedCount > 0)
            {
                retained = DevWorkflowService.CombineExternalLists(
                    retained, replacement.PickedItemsJson);
                _outputs[historyItemsKey] = DevWorkflowService.CombineExternalLists(
                    historyItems ?? "[]", replacement.PickedItemsJson);
            }
        }
        var remaining = DevWorkflowService.ParseList(retained);
        _outputs[currentKey] = retained;
        _outputs[step.OutputName] = DevWorkflowService.FormatExternalList(retained);
        _outputs[step.OutputName + "_count"] = remaining.Items.Count.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        SaveSinglePickedFields(step.OutputName, retained);
        StateFor(step).Message = $"Blocked {title}. Current pick has {remaining.Items.Count} item(s).";
        _projectMemory = await _service.GetProjectMemoryAsync(Username, _selectedProject.Id);
        BeginRun();
        await PersistAsync();
    }

    private void BuildSettingsArea()
    {
        var toggle = Button("⋮ Settings / Constraints", ThemeKey.NeutralDarkButton);
        var panel = new VerticalStackLayout { Spacing = 10, IsVisible = false }; toggle.Clicked += (_, _) => panel.IsVisible = !panel.IsVisible;
        panel.Children.Add(BuildProjects()); panel.Children.Add(BuildProjectMemory());
        panel.Children.Add(BuildVariables());
        panel.Children.Add(BuildGlobalConstraints()); panel.Children.Add(BuildOverrideLog());
        _content.Children.Add(toggle); _content.Children.Add(panel);
    }

    private View BuildProjects()
    {
        var stack = new VerticalStackLayout { Spacing = 7 };
        stack.Children.Add((new Label { Text = "Projects", FontSize = 17, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        foreach (var project in _projects)
        {
            string path = _projectFolders.TryGetValue(project.Id, out var saved) ? saved : "";
            var item = new VerticalStackLayout { Spacing = 4 };
            item.Children.Add((new Label { Text = project.Name, FontSize = 14, FontAttributes = FontAttributes.Bold })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
            item.Children.Add((new Label
            {
                Text = string.IsNullOrWhiteSpace(path) ? "Not set on this machine" : path,
                FontSize = 11, LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
            string publishMethod = _service.PublishMethods.TryGetValue(
                project.PublishMethod ?? "", out var method)
                ? method.Label
                : "Not chosen";
            item.Children.Add((new Label
            {
                Text = $"Publishing: {publishMethod}",
                FontSize = 11,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3,
                classifyPageText: true));
            string itemBinding = _projectItemSourceLabels.TryGetValue(project.Id, out var bindingLabel)
                ? bindingLabel
                : "Not set";
            item.Children.Add((new Label
            {
                Text = $"Items: {itemBinding}",
                FontSize = 11,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3,
                classifyPageText: true));
            var actions = new FlexLayout
            {
                Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
                Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
            };
            var folder = Small(string.IsNullOrWhiteSpace(path) ? "Set Folder" : "Change Folder", ThemeKey.SecondaryButtonBackground);
            folder.Clicked += async (_, _) => await SetProjectFolderAndRefreshAsync(project);
            int constraintCount = _projectConstraintCounts.TryGetValue(project.Id, out int count) ? count : 0;
            var constraints = Small($"Settings / Constraints ({constraintCount})", ThemeKey.ButtonPrimaryBackground);
            constraints.Clicked += async (_, _) => await ShowProjectConstraintsAsync(project);
            var rename = Small("Rename"); rename.Clicked += async (_, _) => await RenameProjectAsync(project);
            var delete = Small("Delete", ThemeKey.ErrorButtonBackground); delete.Clicked += async (_, _) => await DeleteProjectAsync(project);
            foreach (var action in new[] { folder, constraints, rename, delete })
            {
                action.Margin = new Thickness(2);
                actions.Children.Add(action);
            }
            item.Children.Add(actions); stack.Children.Add(item);
        }
        var add = Button("Add Project", ThemeKey.SuccessButtonBackground); add.Clicked += async (_, _) => await AddProjectAsync(); stack.Children.Add(add);
        return Card(stack);
    }

    private View BuildProjectMemory()
    {
        var stack = new VerticalStackLayout { Spacing = 7 };
        stack.Children.Add((new Label
        {
            Text = "Project memory",
            FontSize = 17,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        if (_selectedProject == null)
        {
            stack.Children.Add((new Label { Text = "Select a project to view its memory." })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            return Card(stack);
        }
        foreach (var memory in _projectMemory)
        {
            string formatted = DevWorkflowService.FormatProjectMemory(memory);
            string preview = formatted.ReplaceLineEndings(" ").Trim();
            if (preview.Length > 120) preview = preview[..117] + "...";
            var row = new VerticalStackLayout { Spacing = 4 };
            row.Children.Add((new Label
            {
                Text = $"{memory.Key} · {memory.Kind}" +
                       (memory.ShowOnHeader == true ? " · header" : ""),
                FontAttributes = FontAttributes.Bold,
                FontSize = 12
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
            row.Children.Add((new Label
            {
                Text = preview.Length == 0 ? "(empty)" : preview,
                FontSize = 11,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            var actions = new FlexLayout
            {
                Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
                Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap
            };
            if (memory.Kind is "list" or "log")
            {
                var view = Small("View");
                view.Clicked += async (_, _) => await ShowProjectMemoryAsync(memory);
                actions.Children.Add(view);
            }
            else
            {
                var edit = Small("Edit");
                edit.Clicked += async (_, _) => await EditProjectMemoryValueAsync(memory);
                actions.Children.Add(edit);
            }
            var header = Small("Header");
            header.Clicked += async (_, _) => await EditProjectMemoryHeaderAsync(memory);
            var clear = Small("Clear", ThemeKey.ErrorButtonBackground);
            clear.Clicked += async (_, _) =>
            {
                if (!await ShowConfirmationAsync(
                        "Clear project memory", $"Clear '{memory.Key}'?", "Clear")) return;
                await _service.ClearProjectMemoryAsync(
                    Username, memory.ProjectId, memory.Key);
                await RefreshAsync();
            };
            actions.Children.Add(header);
            actions.Children.Add(clear);
            row.Children.Add(actions);
            stack.Children.Add(Card(row));
        }
        if (_projectMemory.Count == 0)
            stack.Children.Add((new Label { Text = "No project memory yet.", FontSize = 12 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        return Card(stack);
    }

    private async Task ShowProjectMemoryAsync(DevWorkflowProjectMemory memory)
    {
        var page = PopupHostPage();
        if (page == null) return;
        string value = DevWorkflowService.FormatProjectMemory(memory);
        string copyValue = value;
        string copyLabel = "Copy all";
        ViewportPopupHandle? popup = null;
        View body;
        if (memory.Kind == "list")
        {
            var rows = new VerticalStackLayout { Spacing = 7 };
            foreach (var item in DevWorkflowService.ParseList(memory.Value).Items)
            {
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    ColumnSpacing = 6
                };
                row.Add((new Label
                {
                    Text = (string.IsNullOrWhiteSpace(item.Group) ? "" : $"[{item.Group}] ") + item.Title,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
                var remove = Button(
                    string.IsNullOrWhiteSpace(memory.RemoveButtonLabel)
                        ? "Remove"
                        : memory.RemoveButtonLabel,
                    ThemeKey.ErrorButtonBackground);
                string title = item.Title;
                remove.Clicked += async (_, _) =>
                {
                    await _service.RemoveProjectMemoryListTitleAsync(
                        Username, memory.ProjectId, memory.Key, title);
                    popup?.Close();
                    await RefreshAsync();
                };
                row.Add(remove, 1, 0);
                rows.Children.Add(row);
            }
            body = rows;
        }
        else if (memory.Kind == "log")
        {
            List<DevWorkflowLogEntry> entries;
            try { entries = JsonSerializer.Deserialize<List<DevWorkflowLogEntry>>(memory.Value) ?? []; }
            catch (JsonException) { entries = []; }
            DateTime earliest = entries.Count == 0
                ? DateTime.Today.AddDays(-30)
                : entries.Min(entry => entry.Timestamp.ToLocalTime().Date);
            var from = new DatePicker
            {
                Date = DateTime.Today.AddDays(-30) < earliest ? earliest : DateTime.Today.AddDays(-30),
                MinimumDate = earliest.AddYears(-1), MaximumDate = DateTime.Today
            }.ThemeColor(DatePicker.BackgroundColorProperty, ThemeKey.InputBackground);
            var to = new DatePicker
            {
                Date = DateTime.Today, MinimumDate = earliest.AddYears(-1), MaximumDate = DateTime.Today
            }.ThemeColor(DatePicker.BackgroundColorProperty, ThemeKey.InputBackground);
            var filtered = (new Editor
            {
                IsReadOnly = true, FontFamily = "Consolas", MinimumHeightRequest = 300,
                AutoSize = EditorAutoSizeOption.TextChanges
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.MediaBackground)
              .ThemeColor(InputView.TextColorProperty, ThemeKey.MediaText);
            void RebuildLogFilter()
            {
                DateTime fromDate = from.Date;
                DateTime through = to.Date.AddDays(1);
                copyValue = string.Join("\n\n", entries
                    .Where(entry =>
                    {
                        DateTime local = entry.Timestamp.ToLocalTime();
                        return local >= fromDate && local < through;
                    })
                    .OrderByDescending(entry => entry.Timestamp)
                    .Select(entry => $"{entry.Timestamp.ToLocalTime():yyyy-MM-dd — HH:mm}\n{entry.Text}"));
                filtered.Text = copyValue.Length == 0 ? "No entries in this date range." : copyValue;
            }
            from.DateSelected += (_, _) => RebuildLogFilter();
            to.DateSelected += (_, _) => RebuildLogFilter();
            RebuildLogFilter();
            copyLabel = "Copy filtered";
            body = new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    new HorizontalStackLayout
                    {
                        Spacing = 7,
                        Children =
                        {
                            (new Label { Text = "From", VerticalOptions = LayoutOptions.Center })
                                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                            from,
                            (new Label { Text = "To", VerticalOptions = LayoutOptions.Center })
                                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                            to
                        }
                    },
                    filtered
                }
            };
        }
        else
            body = (new Editor
        {
            Text = value,
            IsReadOnly = true,
            FontFamily = "Consolas",
            MinimumHeightRequest = 300,
            AutoSize = EditorAutoSizeOption.TextChanges
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.MediaBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.MediaText);
        var copy = Button(copyLabel, ThemeKey.ButtonPrimaryBackground);
        var close = Button("Close", ThemeKey.NeutralDarkButton);
        copy.Clicked += async (_, _) => await Clipboard.SetTextAsync(copyValue);
        close.Clicked += (_, _) => popup?.Close();
        popup = ViewportPopup.Show(page, body, PopupButtons(copy, close),
            PopupHeader(string.IsNullOrWhiteSpace(memory.DisplayLabel)
                ? memory.Key
                : memory.DisplayLabel), maximumWidth: 760, maximumHeight: 720);
    }

    private async Task EditProjectMemoryValueAsync(DevWorkflowProjectMemory memory)
    {
        string? value = await ShowMultilineInputAsync(
            $"Edit {memory.Key}", memory.Value, memory.Kind == "number" ? "Number" : "Text");
        if (value == null) return;
        await _service.SetProjectMemoryAsync(
            Username, memory.ProjectId, memory.Key, memory.Kind,
            value.ReplaceLineEndings("\n"), memory.DisplayLabel, memory.ShowOnHeader == true);
        await RefreshAsync();
    }

    private async Task EditProjectMemoryHeaderAsync(DevWorkflowProjectMemory memory)
    {
        var page = PopupHostPage();
        if (page == null) return;
        var label = ThemedEntry("Display label");
        label.Text = memory.DisplayLabel;
        var show = new CheckBox { IsChecked = memory.ShowOnHeader == true };
        var removeLabel = ThemedEntry("List remove button label (default: Remove)");
        removeLabel.Text = memory.RemoveButtonLabel;
        var headerTemplate = ThemedEntry("Header template (optional; supports {state.key})");
        headerTemplate.Text = memory.HeaderTemplate;
        var headerVisibility = ThemedEntry("Show only when this state key is not empty");
        headerVisibility.Text = memory.HeaderVisibilityKey;
        var headerFallback = ThemedEntry("Fallback header template when that key is empty");
        headerFallback.Text = memory.HeaderFallbackTemplate;
        var save = Button("Save", ThemeKey.ButtonPrimaryBackground);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        save.Clicked += async (_, _) =>
        {
            await _service.UpdateProjectMemoryMetadataAsync(
                memory, (label.Text ?? "").ReplaceLineEndings("\n"), show.IsChecked,
                (removeLabel.Text ?? "").ReplaceLineEndings("\n"),
                (headerTemplate.Text ?? "").ReplaceLineEndings("\n"),
                (headerVisibility.Text ?? "").ReplaceLineEndings("\n"),
                (headerFallback.Text ?? "").ReplaceLineEndings("\n"));
            popup?.Close();
            await RefreshAsync();
        };
        cancel.Clicked += (_, _) => popup?.Close();
        var body = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                label,
                removeLabel,
                headerTemplate,
                headerVisibility,
                headerFallback,
                new HorizontalStackLayout
                {
                    Spacing = 6,
                    Children =
                    {
                        show,
                        (new Label { Text = "Show on project header", VerticalOptions = LayoutOptions.Center })
                            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
                    }
                }
            }
        };
        popup = ViewportPopup.Show(page, body, PopupButtons(save, cancel),
            PopupHeader("Project memory header"), maximumWidth: 620, maximumHeight: 520);
    }

    private View BuildVariables()
    {
        var stack = new VerticalStackLayout { Spacing = 7 };
        stack.Children.Add((new Label
        {
            Text = "Variables",
            FontSize = 17,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        stack.Children.Add((new Label
        {
            Text = "Shared definitions. Each project stores its own multi-line value and templates use {var.name}.",
            FontSize = 11,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        foreach (var definition in _variableDefinitions)
        {
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 5
            };
            string details = string.IsNullOrWhiteSpace(definition.Description)
                ? $"{{var.{definition.Name}}}"
                : $"{{var.{definition.Name}}}\n{definition.Description}";
            row.Add((new Label
            {
                Text = details,
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
            var actions = new HorizontalStackLayout { Spacing = 2 };
            var edit = Small("Edit");
            edit.Clicked += async (_, _) => await EditVariableDefinitionAsync(definition);
            var archive = Small("Archive", ThemeKey.ErrorButtonBackground);
            archive.Clicked += async (_, _) =>
            {
                await _service.SetVariableDefinitionArchivedAsync(definition, true);
                await RefreshAsync();
            };
            actions.Children.Add(edit);
            actions.Children.Add(archive);
            row.Add(actions, 1, 0);
            stack.Children.Add(row);
        }
        if (_variableDefinitions.Count == 0)
            stack.Children.Add((new Label { Text = "No variables yet.", FontSize = 12 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));

        var name = ThemedEntry("Variable name (letters, digits, underscores)");
        var description = ThemedEditor("Optional description");
        var add = Button("Add variable", ThemeKey.SuccessButtonBackground);
        add.Clicked += async (_, _) => await GuardRunAsync(async () =>
        {
            await _service.AddVariableDefinitionAsync(
                Username, name.Text ?? "", description.Text ?? "");
            await RefreshAsync();
        });
        stack.Children.Add(name);
        stack.Children.Add(description);
        stack.Children.Add(add);

        var archivedRows = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        var archivedToggle = Button(
            $"Archived variables ({_archivedVariableDefinitions.Count})",
            ThemeKey.NeutralDarkButton);
        archivedToggle.Clicked += (_, _) => archivedRows.IsVisible = !archivedRows.IsVisible;
        foreach (var definition in _archivedVariableDefinitions)
        {
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                }
            };
            row.Add((new Label
            {
                Text = $"{{var.{definition.Name}}}",
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
            var restore = Small("Restore", ThemeKey.SuccessButtonBackground);
            restore.Clicked += async (_, _) =>
            {
                await _service.SetVariableDefinitionArchivedAsync(definition, false);
                await RefreshAsync();
            };
            row.Add(restore, 1, 0);
            archivedRows.Children.Add(row);
        }
        if (_archivedVariableDefinitions.Count == 0)
            archivedRows.Children.Add((new Label { Text = "No archived variables.", FontSize = 12 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        stack.Children.Add(archivedToggle);
        stack.Children.Add(archivedRows);
        return Card(stack);
    }

    private async Task EditVariableDefinitionAsync(DevWorkflowVariableDefinition definition)
    {
        var page = PopupHostPage();
        if (page == null) return;
        var result = new TaskCompletionSource<(string Name, string Description)?>();
        var name = ThemedEntry("Variable name");
        name.Text = definition.Name;
        var description = ThemedEditor("Optional description");
        description.Text = definition.Description;
        var save = Button("Save", ThemeKey.ButtonPrimaryBackground);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete((string Name, string Description)? value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        save.Clicked += (_, _) => Complete((name.Text ?? "", description.Text ?? ""));
        cancel.Clicked += (_, _) => Complete(null);
        var body = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label { Text = "Name", FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                name,
                (new Label { Text = "Description", FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                description
            }
        };
        popup = ViewportPopup.Show(page, body, PopupButtons(save, cancel),
            (new Label { Text = "Edit variable", FontSize = 20, FontAttributes = FontAttributes.Bold })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
            maximumWidth: 620, maximumHeight: 650);
        var edited = await result.Task;
        if (edited == null) return;
        await GuardRunAsync(async () =>
        {
            await _service.RenameVariableDefinitionAsync(
                definition, edited.Value.Name, edited.Value.Description);
            await RefreshAsync();
        });
    }

    private View BuildGlobalConstraints()
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        stack.Children.Add((new Label { Text = "Global constraints", FontSize = 17, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        stack.Children.Add((new Label
        {
            Text = "Shared constraints. Projects enable them independently; this order is the default for new projects.",
            FontSize = 11,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        foreach (var item in _globalConstraints)
        {
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
            row.Add((new Label
            {
                Text = item.Text,
                FontSize = 12,
                VerticalOptions = LayoutOptions.Center,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
            var controls = new HorizontalStackLayout { Spacing = 2 }; int index = _globalConstraints.IndexOf(item);
            var edit = Small("Edit"); edit.Clicked += async (_, _) => await EditGlobalConstraintAsync(item);
            var up = Small("↑"); var down = Small("↓"); up.IsEnabled = index > 0; down.IsEnabled = index < _globalConstraints.Count - 1; up.Clicked += async (_, _) => await SwapGlobalConstraintsAsync(index, index - 1); down.Clicked += async (_, _) => await SwapGlobalConstraintsAsync(index, index + 1);
            var archive = Small("Archive", ThemeKey.ErrorButtonBackground); archive.Clicked += async (_, _) => await ArchiveGlobalConstraintAsync(item);
            controls.Children.Add(edit); controls.Children.Add(up); controls.Children.Add(down); controls.Children.Add(archive); row.Add(controls, 1, 0); stack.Children.Add(row);
        }
        var entry = ThemedEditor("One or more global programming constraints");
        var add = Button("Add", ThemeKey.SuccessButtonBackground);
        add.Clicked += async (_, _) => await AddGlobalConstraintAsync(entry);
        var copy = Button("Copy all", ThemeKey.ButtonPrimaryBackground); copy.Clicked += async (_, _) => await Clipboard.SetTextAsync(GlobalConstraintBlock());
        stack.Children.Add(entry);
        stack.Children.Add(new HorizontalStackLayout { Spacing = 5, Children = { add, copy } });

        var archivedRows = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        var archivedToggle = Button(
            $"Archived global constraints ({_archivedGlobalConstraints.Count})",
            ThemeKey.NeutralDarkButton);
        archivedToggle.Clicked += (_, _) => archivedRows.IsVisible = !archivedRows.IsVisible;
        if (_archivedGlobalConstraints.Count == 0)
            archivedRows.Children.Add((new Label { Text = "No archived global constraints.", FontSize = 12 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        foreach (var item in _archivedGlobalConstraints)
        {
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 5
            };
            row.Add((new Label
            {
                Text = item.Text,
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
            var controls = new HorizontalStackLayout { Spacing = 2 };
            var restore = Small("Restore", ThemeKey.SuccessButtonBackground);
            restore.Clicked += async (_, _) =>
            {
                await _service.RestoreGlobalConstraintAsync(item);
                await RefreshAsync();
            };
            var delete = Small("Delete permanently", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) => await DeleteGlobalConstraintPermanentlyAsync(item);
            controls.Children.Add(restore);
            controls.Children.Add(delete);
            row.Add(controls, 1, 0);
            archivedRows.Children.Add(row);
        }
        stack.Children.Add(archivedToggle);
        stack.Children.Add(archivedRows);
        return Card(stack);
    }

    private View BuildOverrideLog()
    {
        var stack = new VerticalStackLayout { Spacing = 5 }; var toggle = Button("View Override Log", ThemeKey.NeutralDarkButton); var list = new VerticalStackLayout { Spacing = 4, IsVisible = false };
        toggle.Clicked += async (_, _) => { list.IsVisible = !list.IsVisible; if (!list.IsVisible) return; list.Children.Clear(); foreach (var item in await _service.GetOverridesAsync(Username)) list.Children.Add(new Label { Text = $"{item.OverriddenAt.ToLocalTime():dd MMM yyyy HH:mm} — {item.WorkflowName} / {item.StepName}", FontSize = 11 }); };
        stack.Children.Add(toggle); stack.Children.Add(list); return Card(stack);
    }

    private StepChecklistState StateFor(DevWorkflowStep step)
    {
        if (!_runStates.TryGetValue(step.Id, out var state))
        {
            state = new StepChecklistState();
            _runStates[step.Id] = state;
        }
        return state;
    }

    private bool IsFinished(DevWorkflowStep step) { var state = StateFor(step); return state.Done || state.Skipped; }
    private DevWorkflowStep? CurrentStep() => _run == null ? _steps.FirstOrDefault(x => !IsFinished(x))
        : _steps.FirstOrDefault(x => x.Id == _run.CurrentStepId);

    private DevWorkflowStep? FindBackTarget()
    {
        int currentIndex = CurrentStep() is { } current
            ? _steps.FindIndex(step => step.Id == current.Id)
            : _steps.Count;
        for (int index = currentIndex - 1; index >= 0; index--)
        {
            if (IsFinished(_steps[index]))
                return _steps[index];
        }
        return null;
    }

    private async Task GoBackAsync()
    {
        if (_run == null || FindBackTarget() is not { } target)
            return;

        var state = StateFor(target);
        if (state.CompletionActionsApplied && state.AppliedMemoryActionKeys.Count == 0)
            state.MemoryActionsAppliedBeforeTracking = true;
        state.CompletionActionsApplied = false;
        state.Reopened = true;
        state.Done = false;
        state.Skipped = false;
        state.Overridden = false;
        state.Message = "";
        state.Behind = false;
        state.GitGuardFailed = false;
        state.Output = "";
        state.Choice = "";
        state.UsedReviewButtons.Clear();
        state.ReviewSelections.Clear();
        _checkResultsByStep.Remove(target.Id);
        _confirmRunsByStep.Remove(target.Id);
        _missingVariablesByStep.Remove(target.Id);
        _missingOutputsByStep.Remove(target.Id);
        _run.CurrentStepId = target.Id;
        await PersistAsync();
    }

    private async Task SetDoneAsync(DevWorkflowStep step, bool done)
    {
        var state = StateFor(step);
        if (state.Done == done) return;
        if (done && step.StepType == "Check" && !string.IsNullOrWhiteSpace(state.Message))
        {
            await LogOverrideAsync(step);
            state.Overridden = true;
            state.Message = "Overridden";
        }
        else if (!done)
        {
            state.Overridden = false;
            state.Message = "";
            state.Behind = false;
        }
        state.Done = done; state.Skipped = false;
        await AdvanceAsync(step);
    }

    private async Task ToggleSkipAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        if (state.Done) return;
        if (!state.Skipped && step.StepType == "Check" && !string.IsNullOrWhiteSpace(state.Message))
        {
            await LogOverrideAsync(step);
            state.Overridden = true;
        }
        state.Skipped = !state.Skipped;
        if (!state.Skipped) { state.Overridden = false; state.Message = ""; state.Behind = false; }
        await AdvanceAsync(step);
    }

    private async Task CopyAndCompleteAsync(DevWorkflowStep step)
    {
        string value;
        if (!string.IsNullOrEmpty(step.InputName))
            value = ReadInput(step.InputName);
        else if (step.UseAllConstraints)
            value = ConstraintBlock();
        else
        {
            var expansion = await _service.ExpandProjectTemplateAsync(
                Username, step.Text, _selectedProject, _outputs);
            if (!HandleMissingReferences(step, expansion.MissingVariables, expansion.MissingOutputs)) return;
            value = expansion.Text;
        }
        await Clipboard.SetTextAsync(value);
        _missingVariablesByStep.Remove(step.Id);
        _missingOutputsByStep.Remove(step.Id);
        SaveOutput(step, value);
        var state = StateFor(step); state.Done = true; state.Skipped = false; state.Message = "Copied";
        await AdvanceAsync(step);
    }

    private async Task RunCheckAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        state.Done = false; state.Skipped = false; state.Behind = false; state.Output = "";
        if (!_service.CheckHandlers.TryGetValue(step.CheckKind ?? "", out var handler))
        {
            state.Message = $"Check kind is not registered: {step.CheckKind}";
            _checkResultsByStep[step.Id] = new(
                DevCheckStatus.Unavailable, state.Message,
                FixActions: [new("Re-check", DevCheckFixKind.Recheck)]);
            await AdvanceAsync(step);
            return;
        }
        if (_selectedProject == null)
        {
            state.Message = "No project selected";
            await AdvanceAsync(step);
            return;
        }
        DevCheckResult result;
        if (handler.RequiresProjectFolder &&
            (string.IsNullOrWhiteSpace(_projectFolder) || !Directory.Exists(_projectFolder)))
        {
            result = new(DevCheckStatus.Unavailable,
                string.IsNullOrWhiteSpace(_projectFolder)
                    ? $"No folder set for {_selectedProject.Name} on this machine"
                    : $"Project folder does not exist: {_projectFolder}",
                FixActions:
                [
                    new("Pick existing folder", DevCheckFixKind.PickFolder),
                    new("Create project folder", DevCheckFixKind.CreateFolder),
                    new("Re-check", DevCheckFixKind.Recheck)
                ]);
        }
        else
        {
            var variables = await ReadProjectVariablesByNameAsync(_selectedProject.Id);
            result = await handler.Evaluate(
                new(Username, _selectedProject, _projectFolder, variables),
                CancellationToken.None);
            if (result.ValuesToSave != null)
                foreach (var pair in result.ValuesToSave)
                    await _service.SaveMissingProjectVariableAsync(
                        Username, _selectedProject.Id, pair.Key, pair.Value);
        }
        _checkResultsByStep[step.Id] = result;
        state.Message = result.Explanation;
        state.Output = result.Output;
        if (result.Status == DevCheckStatus.Passed)
            state.Done = true;
        await AdvanceAsync(step);
    }

    private async Task RunWrapAndCopyAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        var prefixExpansion = await _service.ExpandProjectTemplateAsync(
            Username, step.WrapPrefix, _selectedProject, _outputs);
        var suffixExpansion = await _service.ExpandProjectTemplateAsync(
            Username, step.WrapSuffix, _selectedProject, _outputs);
        var missing = prefixExpansion.MissingVariables
            .Concat(suffixExpansion.MissingVariables)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var missingOutputs = prefixExpansion.MissingOutputs
            .Concat(suffixExpansion.MissingOutputs)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!HandleMissingReferences(step, missing, missingOutputs)) return;
        string prefix = prefixExpansion.Text;
        string suffix = suffixExpansion.Text;
        string? input = null;
        if (step.WrapTemplateOnly != true)
        {
            input = string.IsNullOrEmpty(step.InputName)
                ? await ShowMultilineInputAsync("Paste your task", state.LastInput)
                : ReadInput(step.InputName);
            if (string.IsNullOrWhiteSpace(input)) return;
        }
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(prefix)) parts.Add(prefix);
        if (!string.IsNullOrWhiteSpace(input)) parts.Add(input.Trim());
        if (!string.IsNullOrWhiteSpace(suffix)) parts.Add(suffix);
        if (step.AppendConstraints && !string.IsNullOrWhiteSpace(ConstraintBlock()))
            parts.Add(ConstraintBlock().Trim());
        string result = string.Join(Environment.NewLine + Environment.NewLine, parts);
        await Clipboard.SetTextAsync(result);
        _missingVariablesByStep.Remove(step.Id);
        _missingOutputsByStep.Remove(step.Id);
        SaveOutput(step, result);
        if (input != null) state.LastInput = input;
        state.Done = true;
        state.Skipped = false;
        state.Message = $"Copied ({result.Length} characters)";
        await AdvanceAsync(step);
    }

    private async Task<string?> ShowMultilineInputAsync(
        string title, string initialValue, string placeholder = "Paste your task")
    {
        var page = PopupHostPage();
        if (page == null) return null;
        var result = new TaskCompletionSource<string?>();
        var editor = (new Editor
        {
            Placeholder = placeholder,
            Text = initialValue,
            MinimumHeightRequest = 260,
            AutoSize = EditorAutoSizeOption.TextChanges
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
        var paste = Button("Paste", ThemeKey.ButtonPrimaryBackground);
        var ok = Button("OK", ThemeKey.SecondaryButtonBackground);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(string? value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        paste.Clicked += async (_, _) =>
        {
            try
            {
                if (!Clipboard.HasText) return;
                string? clipboardText = (await Clipboard.GetTextAsync())?.ReplaceLineEndings("\n");
                if (string.IsNullOrEmpty(clipboardText)) return;
                string current = editor.Text ?? "";
                int start = Math.Clamp(editor.CursorPosition, 0, current.Length);
                int length = Math.Clamp(editor.SelectionLength, 0, current.Length - start);
                editor.Text = current.Remove(start, length).Insert(start, clipboardText);
                editor.CursorPosition = start + clipboardText.Length;
                editor.SelectionLength = 0;
            }
            catch
            {
                // Clipboard access can be unavailable; leave the input unchanged.
            }
            finally
            {
                editor.Focus();
            }
        };
        ok.Clicked += (_, _) => Complete(editor.Text?.ReplaceLineEndings("\n"));
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(
            page,
            editor,
            PopupButtons(paste, ok, cancel),
            PopupHeader(title),
            maximumWidth: 680,
            maximumHeight: 720);
        editor.Focus();
        return await result.Task;
    }

    private async Task PullAndRecheckAsync(DevWorkflowStep step)
    {
        await _service.PullAsync(_projectFolder);
        await RunCheckAsync(step);
    }

    private async Task<Dictionary<string, string>> ReadProjectVariablesByNameAsync(int projectId)
    {
        var definitions = await _service.GetVariableDefinitionsAsync(Username);
        var values = await _service.GetProjectVariableValuesAsync(Username, projectId);
        return definitions.ToDictionary(
            definition => definition.Name,
            definition => values.TryGetValue(definition.Id, out string? value) ? value : "",
            StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<DevWorkflowLink> ReadLinks(string? json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<DevWorkflowLink>>(
                string.IsNullOrWhiteSpace(json) ? "[]" : json) ?? [];
        }
        catch { return []; }
    }

    private async Task ExecuteCheckFixAsync(DevWorkflowStep step, DevCheckFixAction action)
    {
        if (_selectedProject == null) return;
        switch (action.Kind)
        {
            case DevCheckFixKind.Recheck:
                await RunCheckAsync(step);
                return;
            case DevCheckFixKind.PullGit:
                await PullAndRecheckAsync(step);
                return;
            case DevCheckFixKind.OpenUrl:
                try { await Launcher.OpenAsync(action.Value); }
                catch (Exception ex) { await ShowMessageAsync(action.Label, ex.Message); }
                return;
            case DevCheckFixKind.PickFolder:
            {
                string? folder = await _service.PickAndSaveProjectFolderAsync(_selectedProject.Id);
                if (folder == null) return;
                _projectFolder = folder;
                _projectFolders[_selectedProject.Id] = folder;
                await RunCheckAsync(step);
                return;
            }
            case DevCheckFixKind.CreateFolder:
            {
                string? folder = await _service.PickCreateAndSaveProjectFolderAsync(
                    _selectedProject.Id, _selectedProject.Name);
                if (folder == null) return;
                _projectFolder = folder;
                _projectFolders[_selectedProject.Id] = folder;
                await RunCheckAsync(step);
                return;
            }
            case DevCheckFixKind.EnterProjectVariable:
                _missingVariablesByStep[step.Id] = [action.Value];
                BuildRunUI();
                return;
            case DevCheckFixKind.OpenCommandWindow:
            {
                var expansion = await _service.ExpandProjectTemplateAsync(
                    Username, action.Value, _selectedProject, _outputs);
                if (!HandleMissingReferences(step, expansion.MissingVariables, expansion.MissingOutputs)) return;
                var opened = _service.OpenInteractiveCommand(_projectFolder, expansion.Text);
                if (!opened.Started) await ShowMessageAsync(action.Label, opened.Error);
                return;
            }
            case DevCheckFixKind.RunCommand:
            {
                if (!string.IsNullOrWhiteSpace(action.Confirmation) &&
                    !await ShowConfirmationAsync(action.Label, action.Confirmation, action.Label)) return;
                var expansion = await _service.ExpandProjectTemplateAsync(
                    Username, action.Value, _selectedProject, _outputs);
                if (!HandleMissingReferences(step, expansion.MissingVariables, expansion.MissingOutputs)) return;
                var variables = await ReadProjectVariablesByNameAsync(_selectedProject.Id);
                foreach (var pair in variables.Where(pair =>
                             action.Value.Contains($"{{var.{pair.Key}}}", StringComparison.OrdinalIgnoreCase)))
                    if (pair.Value.IndexOfAny(['"', '&', '|', '<', '>', '^', '\r', '\n']) >= 0)
                    {
                        await ShowMessageAsync(action.Label,
                            "A command value contains characters that are unsafe for Command Prompt.");
                        return;
                    }
                bool succeeded = await ShowCheckCommandAsync(action.Label, expansion.Text);
                if (succeeded) await RunCheckAsync(step);
                return;
            }
            case DevCheckFixKind.Confirm:
                StateFor(step).Done = true;
                StateFor(step).Message = "Confirmed";
                await AdvanceAsync(step);
                return;
        }
    }

    private async Task<bool> ShowCheckCommandAsync(string title, string command)
    {
        var page = PopupHostPage();
        if (page == null) return false;
        var output = new StreamingCommandView(320, showCancelButton: true);
        var close = Button("Close", ThemeKey.NeutralDarkButton);
        close.IsEnabled = false;
        var closed = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { if (closed.TrySetResult(true)) popup?.Close(); };
        popup = ViewportPopup.Show(page, output, PopupButtons(close), PopupHeader(title),
            maximumWidth: 820, maximumHeight: 720);
        string folder = Directory.Exists(_projectFolder) ? _projectFolder : Environment.CurrentDirectory;
        var result = await output.RunShellCommandAsync(folder, command);
        output.AppendLine("");
        output.AppendLine(result.Succeeded
            ? "Command succeeded."
            : result.Cancelled ? "Command cancelled." : result.Error);
        close.IsEnabled = true;
        await closed.Task;
        return result.Succeeded;
    }

    private async Task LogOverrideAsync(DevWorkflowStep step) =>
        await _service.SaveOverrideAsync(new DevWorkflowOverride
        {
            Username = Username, WorkflowId = _selected!.Id, StepId = step.Id,
            WorkflowName = _selected.Name,
            StepName = step.Text.Length > 0 ? step.Text : "Git up to date"
        });

    private void ResetRunState()
    {
        _run = null;
        _runStates.Clear();
        _outputs.Clear();
        _missingVariablesByStep.Clear();
        _missingOutputsByStep.Clear();
        _checkResultsByStep.Clear();
        _confirmRunsByStep.Clear();
    }

    private async Task EndRunAndReloadWorkflowAsync()
    {
        if (_run == null || _selected == null) return;
        _run.Ended = DateTime.UtcNow;
        await _service.SaveRunAsync(_run);
        ResetRunState();
        _steps = await _service.GetStepsAsync(Username, _selected.Id);
        _completionActions = await _service.GetCompletionActionsAsync(Username, _selected.Id);
        BuildRunUI();
    }

    private void BeginRun()
    {
        _run ??= new DevWorkflowRun { Username = Username, WorkflowId = _selected!.Id,
            ProjectId = _selectedProject?.Id ?? 0, HostKey = _hostKey, HostRecordId = _hostRecordId,
            CurrentStepId = _steps.FirstOrDefault()?.Id ?? 0, Started = DateTime.UtcNow,
            StepsJson = JsonSerializer.Serialize(_steps),
            CompletionActionsJson = JsonSerializer.Serialize(_completionActions) };
    }

    private bool _busy;
    private async Task GuardRunAsync(Func<Task> work)
    {
        if (_busy) return;
        _busy = true;
        _content.IsEnabled = false;
        try { await work(); }
        catch (Exception ex) { await RefreshAsync(); await ShowMessageAsync("Workflow", ex.Message); }
        finally { _content.IsEnabled = true; _busy = false; }
    }

    private string ReadInput(string key) => _outputs.TryGetValue(key, out var value) ? value :
        throw new InvalidOperationException($"Missing saved output: {key}");

    private void SaveOutput(DevWorkflowStep step, string value)
    {
        if (!string.IsNullOrWhiteSpace(step.OutputName)) _outputs[step.OutputName] = value;
    }

    private async Task PersistAsync(bool applyCompletion = false)
    {
        foreach (var step in _steps) StateFor(step);
        _run!.StateJson = JsonSerializer.Serialize(_runStates);
        _run.OutputsJson = JsonSerializer.Serialize(_outputs);
        if (applyCompletion && _run.CompletionActionsAppliedAt == null)
        {
            var expandedActions = await ExpandMemoryActionsAsync(_completionActions);
            await _service.SaveRunAndApplyCompletionAsync(_run, expandedActions);
            if (_selectedProject != null)
            {
                _projectMemory = await _service.GetProjectMemoryAsync(
                    Username, _selectedProject.Id);
                _projectMemoryHeader = await BuildProjectMemoryHeaderAsync();
            }
        }
        else
            await _service.SaveRunAsync(_run);
        BuildRunUI();
    }

    private static List<DevWorkflowCompletionAction> ReadMemoryActions(string? json)
    {
        try { return JsonSerializer.Deserialize<List<DevWorkflowCompletionAction>>(json ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    private async Task<List<DevExpandedCompletionAction>> ExpandMemoryActionsAsync(
        IEnumerable<DevWorkflowCompletionAction> actions, string? input = null,
        IReadOnlyDictionary<string, string>? context = null)
    {
        var expanded = new List<DevExpandedCompletionAction>();
        foreach (var action in actions.OrderBy(action => action.SortOrder).ThenBy(action => action.Id))
        {
            var result = await _service.ExpandProjectTemplateAsync(
                Username, action.ValueTemplate, _selectedProject, _outputs, input, context);
            if (result.MissingVariables.Count > 0)
                throw new InvalidOperationException("Missing project variable(s) for memory action: " +
                    string.Join(", ", result.MissingVariables));
            if (result.MissingOutputs.Count > 0)
                throw new InvalidOperationException("Missing saved output(s) for memory action: " +
                    string.Join(", ", result.MissingOutputs));
            string itemListJson = "";
            if (!string.IsNullOrWhiteSpace(action.ItemListTemplate))
            {
                var listResult = await _service.ExpandProjectTemplateAsync(
                    Username, action.ItemListTemplate, _selectedProject, _outputs, input, context);
                if (listResult.MissingVariables.Count > 0)
                    throw new InvalidOperationException("Missing project variable(s) for item action: " +
                        string.Join(", ", listResult.MissingVariables));
                if (listResult.MissingOutputs.Count > 0)
                    throw new InvalidOperationException("Missing saved output(s) for item action: " +
                        string.Join(", ", listResult.MissingOutputs));
                itemListJson = listResult.Text;
            }
            string ContextValue(string key) => context != null && context.TryGetValue(key, out string? value)
                ? value : "";
            expanded.Add(new(action.Operation, action.StateKey, action.StateKind, result.Text,
                action.DisplayLabel, action.ShowOnHeader == true,
                action.HeaderTemplate, action.HeaderVisibilityKey,
                action.HeaderFallbackTemplate,
                action.ItemFieldName, action.ItemActionName, itemListJson,
                ContextValue("item.source_key"), ContextValue("item.scope_key"),
                ContextValue("item.key")));
        }
        return expanded;
    }

    private static string MemoryActionTrackingKey(
        DevExpandedCompletionAction action, int index, string scope)
    {
        string identity = string.Join("\n",
            scope,
            index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            action.Operation.Trim().ToLowerInvariant(),
            action.StateKey.Trim().ToLowerInvariant(),
            action.StateKind.Trim().ToLowerInvariant());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static bool IsConfirmationRequiredForRepeat(string operation) =>
        operation.Trim().ToLowerInvariant() is "append log" or "append list" or "increment";

    private static string DescribeMemoryAction(DevExpandedCompletionAction action)
    {
        string label = string.IsNullOrWhiteSpace(action.DisplayLabel)
            ? action.StateKey.Replace('_', ' ')
            : action.DisplayLabel.Trim();
        return action.Operation.Trim().ToLowerInvariant() switch
        {
            "append log" or "append list" => $"added to {label}",
            "increment" => $"incremented {label}",
            _ => $"updated {label}"
        };
    }

    private async Task<List<DevExpandedCompletionAction>> SelectMemoryActionsForApplicationAsync(
        StepChecklistState state,
        IReadOnlyList<DevExpandedCompletionAction> actions,
        string scope = "completion")
    {
        state.AppliedMemoryActionKeys ??= new(StringComparer.Ordinal);
        var selected = new List<DevExpandedCompletionAction>();
        for (int index = 0; index < actions.Count; index++)
        {
            var action = actions[index];
            string trackingKey = MemoryActionTrackingKey(action, index, scope);
            bool wasApplied = state.MemoryActionsAppliedBeforeTracking ||
                              state.AppliedMemoryActionKeys.Contains(trackingKey);
            if (wasApplied && IsConfirmationRequiredForRepeat(action.Operation) &&
                !await ShowYesNoConfirmationAsync(
                    "Repeat memory action",
                    $"This step already {DescribeMemoryAction(action)}. Do it again?"))
                continue;

            selected.Add(action);
            state.AppliedMemoryActionKeys.Add(trackingKey);
        }
        return selected;
    }

    private bool ApplyAutomaticConditions()
    {
        bool changed = false;
        foreach (var candidate in _steps.Where(candidate => !StateFor(candidate).Done &&
                     (!string.IsNullOrWhiteSpace(candidate.ConditionStateKey) ||
                      !string.IsNullOrWhiteSpace(candidate.ConditionOutputName)) &&
                     !string.IsNullOrWhiteSpace(candidate.ConditionMode)))
        {
            bool usesOutput = !string.IsNullOrWhiteSpace(candidate.ConditionOutputName);
            string value;
            bool isEmpty;
            if (usesOutput)
            {
                string outputName = candidate.ConditionOutputName.Trim();
                isEmpty = true;
                if (_outputs.TryGetValue(outputName + "_count", out string? countText) &&
                    int.TryParse(countText, out int count))
                    isEmpty = count <= 0;
                else if (_outputs.TryGetValue(outputName, out string? outputValue))
                {
                    value = outputValue ?? "";
                    isEmpty = string.IsNullOrWhiteSpace(value);
                    if (!isEmpty)
                    {
                        try
                        {
                            isEmpty = (JsonSerializer.Deserialize<List<DevWorkflowListItem>>(value)?.Count ?? 0) == 0;
                        }
                        catch (JsonException) { }
                    }
                }
                value = isEmpty ? "" : "value";
            }
            else
            {
                value = _projectMemory.FirstOrDefault(memory => string.Equals(
                    memory.Key, candidate.ConditionStateKey, StringComparison.OrdinalIgnoreCase))?.Value ?? "";
                isEmpty = string.IsNullOrWhiteSpace(value);
            }
            bool shouldRun = string.Equals(candidate.ConditionMode, "empty", StringComparison.OrdinalIgnoreCase)
                ? isEmpty
                : !isEmpty;
            var state = StateFor(candidate);
            if (shouldRun)
            {
                if (state.Skipped && state.Message.StartsWith("Not needed: ", StringComparison.Ordinal))
                {
                    state.Skipped = false;
                    state.Message = "";
                    changed = true;
                }
                continue;
            }
            if (state.Skipped && state.Message.StartsWith("Not needed: ", StringComparison.Ordinal))
                continue;
            state.Skipped = true;
            state.Message = "Not needed: " + (string.IsNullOrWhiteSpace(candidate.ConditionReason)
                ? usesOutput
                    ? $"run output {candidate.ConditionOutputName} did not meet the condition"
                    : $"project memory {candidate.ConditionStateKey} did not meet the condition"
                : candidate.ConditionReason.Trim());
            changed = true;
        }
        return changed;
    }

    private async Task ChooseAsync(DevWorkflowStep step, DevWorkflowChoice choice)
    {
        var state = StateFor(step);
        state.Done = true;
        state.Skipped = false;
        state.Choice = choice.Label;
        state.Message = "Selected: " + choice.Label;
        await AdvanceAsync(step, explicitActions: choice.Actions);
    }

    private async Task AdvanceAsync(DevWorkflowStep step, bool rejected = false,
        IReadOnlyList<DevWorkflowCompletionAction>? explicitActions = null,
        IReadOnlyList<DevExpandedCompletionAction>? expandedActionsOverride = null)
    {
        BeginRun();
        var state = StateFor(step);
        var stepActions = explicitActions ?? ReadMemoryActions(step.CompletionActionsJson);
        bool wasReopened = state.Reopened;
        bool completeBeforeActions = _steps.Count > 0 && _steps.All(IsFinished) &&
                                     _runStates.Values.Any(item => item.Done);
        if (state.Done && !state.CompletionActionsApplied &&
            (stepActions.Count > 0 || expandedActionsOverride != null))
        {
            var expandedStepActions = expandedActionsOverride?.ToList() ??
                                      await ExpandMemoryActionsAsync(stepActions, state.LastInput);
            expandedStepActions = await SelectMemoryActionsForApplicationAsync(
                state, expandedStepActions);
            state.CompletionActionsApplied = true;
            _run!.StateJson = JsonSerializer.Serialize(_runStates);
            _run.OutputsJson = JsonSerializer.Serialize(_outputs);
            if (completeBeforeActions && _run.CompletionActionsAppliedAt == null)
            {
                var runActions = await ExpandMemoryActionsAsync(_completionActions);
                runActions.AddRange(expandedStepActions);
                await _service.SaveRunAndApplyCompletionAsync(_run, runActions);
            }
            else
                await _service.SaveRunAndApplyMemoryActionsAsync(_run, expandedStepActions);
            if (_selectedProject != null)
            {
                _projectMemory = await _service.GetProjectMemoryAsync(Username, _selectedProject.Id);
                _projectMemoryHeader = await BuildProjectMemoryHeaderAsync();
            }
        }
        ApplyAutomaticConditions();
        var target = rejected ? step.RejectedNext : step.ApprovedNext;
        if (!wasReopened && IsFinished(step) && int.TryParse(target, out int number))
        {
            if (number < 1 || number > _steps.Count) throw new InvalidOperationException("Transition target is outside this run.");
            var next = _steps[number - 1];
            _runStates.Remove(next.Id);
            _run!.CurrentStepId = next.Id;
        }
        else if (!wasReopened && IsFinished(step) &&
                 _steps.Any(x => !string.IsNullOrEmpty(x.ApprovedNext) ||
                                 !string.IsNullOrEmpty(x.RejectedNext)))
            _run!.CurrentStepId = _steps.Skip(step.SortOrder + 1).FirstOrDefault()?.Id ?? 0;
        else _run!.CurrentStepId = _steps.FirstOrDefault(x => !IsFinished(x))?.Id ?? 0;
        state.Reopened = false;
        bool complete = _steps.Count > 0 && _steps.All(IsFinished) &&
                        _runStates.Values.Any(state => state.Done);
        await PersistAsync(complete);
    }

    private async Task EvaluateAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        bool paste = step.StepType == "Paste & Apply";
        string? input = paste
            ? await ShowMultilineInputAsync("Paste & Apply", state.LastInput)
            : "";
        if (input == null) return;
        input = input.ReplaceLineEndings("\n");
        state.LastInput = input;
        BeginRun();
        Dictionary<string,string> values;
        if (paste && step.Parser == "marker block")
        {
            string begin = step.BeginMarker ?? "", end = step.EndMarker ?? "";
            int index = input.IndexOf(begin, StringComparison.Ordinal);
            if (begin.Length == 0 || index < 0) throw new InvalidOperationException("Opening marker or label missing.");
            int start = index + begin.Length;
            int stop = end.Length == 0 ? input.Length : input.IndexOf(end, start, StringComparison.Ordinal);
            if (stop < start) throw new InvalidOperationException("Closing marker missing.");
            string value = input[start..stop].Trim();
            if (value.Length == 0) throw new InvalidOperationException("Empty marker result.");
            values = new() { [step.OutputName!] = value };
        }
        else
        {
            var handler = _service.Handlers[paste ? step.Parser! : step.StepType];
            foreach (string key in handler.RequiredInputs) ReadInput(key);
            values = await handler.Evaluate(_run!, _outputs, input);
            if (handler.ProducedOutputs.Any(k => !values.ContainsKey(k))) throw new InvalidOperationException("Handler omitted a required output.");
        }
        bool approved = await ShowConfirmationAsync("Review result", string.Join("\n\n", values.Select(x => $"{x.Key}\n{x.Value}")), "Approve");
        if (!approved && (string.IsNullOrEmpty(step.RejectedNext) || !await ShowConfirmationAsync(
            "Reject result", $"Discard the result and go to step {step.RejectedNext}?", "Reject"))) return;
        if (approved) foreach (var value in values) _outputs[value.Key] = value.Value;
        state.Done = approved; state.Skipped = !approved;
        state.Message = approved ? "Approved" : "Rejected";
        await AdvanceAsync(step, !approved);
    }
    private string ConstraintBlock() => string.Join(
        Environment.NewLine,
        _selectedProjectConstraints.Select(x => x.Text));

    private string GlobalConstraintBlock() => string.Join(
        Environment.NewLine,
        _globalConstraints.Select(x => x.Text));

    private async Task EditGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    {
        string? text = await ShowConstraintTextPromptAsync(
            "Edit global constraint", "Constraint text", item.Text);
        if (string.IsNullOrWhiteSpace(text)) return;
        item.Text = text.ReplaceLineEndings("\n").Trim();
        await _service.SaveGlobalConstraintAsync(item);
        await RefreshAsync();
    }

    private async Task ArchiveGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    {
        await _service.ArchiveGlobalConstraintAsync(item);
        await RefreshAsync();
    }

    private async Task DeleteGlobalConstraintPermanentlyAsync(
        DevGlobalProgrammingConstraint item)
    {
        var affectedProjects = await _service.GetProjectsUsingGlobalConstraintAsync(
            Username, item.Id);
        string affectedText = affectedProjects.Count == 0
            ? "No projects have a remembered link to it."
            : "Its remembered links will be removed from: " +
              string.Join(", ", affectedProjects.Select(project => project.Name)) + ".";
        bool confirmed = await ShowConfirmationAsync(
            "Delete global constraint permanently",
            $"Permanently delete this archived shared constraint?\n\n{item.Text}\n\n{affectedText}",
            "Delete permanently");
        if (!confirmed) return;
        await _service.DeleteGlobalConstraintAsync(item);
        await RefreshAsync();
    }

    private async Task SwapGlobalConstraintsAsync(int first, int second)
    {
        (_globalConstraints[first].SortOrder, _globalConstraints[second].SortOrder) =
            (_globalConstraints[second].SortOrder, _globalConstraints[first].SortOrder);
        await _service.SaveGlobalConstraintAsync(_globalConstraints[first]);
        await _service.SaveGlobalConstraintAsync(_globalConstraints[second]);
        await RefreshAsync();
    }

    private async Task AddGlobalConstraintAsync(Editor editor)
    {
        string normalized = (editor.Text ?? "").ReplaceLineEndings("\n");
        var nonEmptyLines = normalized.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
        if (nonEmptyLines.Count == 0) return;
        ConstraintAddMode mode = nonEmptyLines.Count > 1
            ? await ShowConstraintAddModeAsync(nonEmptyLines.Count)
            : ConstraintAddMode.Separate;
        if (mode == ConstraintAddMode.Cancel) return;
        var requested = mode == ConstraintAddMode.One
            ? new List<string> { normalized.Trim() }
            : nonEmptyLines;

        var activeGlobals = await _service.GetGlobalConstraintsAsync(Username);
        var archivedGlobals = await _service.GetArchivedGlobalConstraintsAsync(Username);
        var allGlobals = activeGlobals.Concat(archivedGlobals).ToList();
        var existing = allGlobals
            .Where(item => DevWorkflowService.NormalizeConstraintText(item.Text).Length > 0)
            .GroupBy(item => DevWorkflowService.NormalizeConstraintText(item.Text))
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var requestedKeys = new HashSet<string>(StringComparer.Ordinal);
        var additions = new List<string>();
        var activeDuplicates = new List<string>();
        var archivedDuplicates = new List<string>();
        var repeatedInput = new List<string>();
        foreach (string text in requested)
        {
            string key = DevWorkflowService.NormalizeConstraintText(text);
            if (key.Length == 0) continue;
            if (existing.TryGetValue(key, out var matches))
            {
                if (matches.Any(item => item.IsArchived != true)) activeDuplicates.Add(text);
                else archivedDuplicates.Add(text);
                continue;
            }
            if (!requestedKeys.Add(key)) repeatedInput.Add(text);
            else additions.Add(text);
        }

        HashSet<int> projectIds = new();
        if (additions.Count > 0 && _projects.Count > 0)
        {
            var selected = await ShowCheckboxSelectionAsync(
                additions.Count == 1 ? "Add global constraint" : "Add global constraints",
                "Enable the new shared constraint(s) for any existing projects selected below. " +
                "Projects are unticked by default.",
                _projects.Select(project => (project.Id, project.Name)).ToList(),
                false,
                additions.Count == 1 ? "Add constraint" : "Add constraints");
            if (selected == null) return;
            projectIds = selected;
        }

        int nextSortOrder = allGlobals.Count == 0 ? 0 : allGlobals.Max(x => x.SortOrder) + 1;
        foreach (string text in additions)
        {
            await _service.AddGlobalConstraintAsync(new DevGlobalProgrammingConstraint
            {
                Username = Username,
                Text = text,
                SortOrder = nextSortOrder++
            }, projectIds);
        }
        editor.Text = "";
        await RefreshAsync();
        var report = new List<string>();
        if (additions.Count > 0) report.Add($"Added {additions.Count} global constraint(s).");
        if (activeDuplicates.Count > 0)
        {
            report.Add("Already exists in Global constraints:");
            report.AddRange(activeDuplicates.Select(text => $"• {text}"));
        }
        if (archivedDuplicates.Count > 0)
        {
            report.Add("Already exists in Archived — restore it instead:");
            report.AddRange(archivedDuplicates.Select(text => $"• {text}"));
        }
        if (repeatedInput.Count > 0)
        {
            report.Add("Repeated in this input:");
            report.AddRange(repeatedInput.Select(text => $"• {text}"));
        }
        if (report.Count == 0) report.Add("No constraints were added.");
        await ShowMessageAsync("Global constraints", string.Join("\n", report));
    }

    private async Task AddProjectAsync()
    {
        var definition = await ShowNewProjectPopupAsync();
        if (definition == null) return;
        var project = new DevWorkflowProject
        {
            Username = Username,
            Name = definition.Value.Name,
            SortOrder = _projects.Count
        };
        await _service.CreateProjectWithConstraintsAsync(project, definition.Value.GlobalConstraintIds);
        _selectedProject = project;
        ResetRunState();
        await RememberProjectIdAsync(project.Id);
        await _service.PickAndSaveProjectFolderAsync(project.Id);
        await RefreshAsync();
    }

    private async Task<(string Name, HashSet<int> GlobalConstraintIds)?> ShowNewProjectPopupAsync()
    {
        var page = PopupHostPage();
        if (page == null) return null;
        var result = new TaskCompletionSource<(string Name, HashSet<int> GlobalConstraintIds)?>();
        var name = ThemedEntry("Project name");
        var checks = _globalConstraints.ToDictionary(
            constraint => constraint.Id,
            _ => (CheckBox)(new CheckBox { IsChecked = true })
                .ThemeColor(CheckBox.ColorProperty, ThemeKey.SuccessText));
        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add((new Label
        {
            Text = "Project name",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        content.Children.Add(name);
        content.Children.Add((new Label
        {
            Text = "Starting constraints",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 6, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        content.Children.Add((new Label
        {
            Text = "Untick any global constraints this project should not enable.",
            FontSize = 11,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        if (_globalConstraints.Count == 0)
        {
            content.Children.Add((new Label { Text = "No global constraints yet.", FontSize = 12 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        }
        foreach (var constraint in _globalConstraints)
            content.Children.Add(CheckboxRow(checks[constraint.Id], constraint.Text));

        var create = Button("Create project", ThemeKey.SuccessButtonBackground);
        create.IsEnabled = false;
        name.TextChanged += (_, _) => create.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        var footer = PopupButtons(create, cancel);
        var header = PopupHeader("Add project");
        ViewportPopupHandle? popup = null;
        void Complete((string Name, HashSet<int> GlobalConstraintIds)? value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        create.Clicked += (_, _) =>
        {
            string projectName = name.Text?.ReplaceLineEndings("\n").Trim() ?? "";
            if (projectName.Length == 0) return;
            Complete((projectName, checks.Where(pair => pair.Value.IsChecked)
                .Select(pair => pair.Key).ToHashSet()));
        };
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(page, content, footer, header, maximumWidth: 680, maximumHeight: 700);
        name.Focus();
        return await result.Task;
    }

    private async Task ShowProjectConstraintsAsync(DevWorkflowProject project)
    {
        var page = PopupHostPage();
        if (page == null) return;
        var variableDefinitions = await _service.GetVariableDefinitionsAsync(Username);
        var variableValues = await _service.GetProjectVariableValuesAsync(Username, project.Id);
        var itemSources = _service.ItemSources.Values
            .OrderBy(source => source.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(source => source.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var existingItemBinding = await _service.GetProjectItemSourceBindingAsync(Username, project.Id);
        int itemSourceIndex = existingItemBinding == null ? -1 : itemSources.FindIndex(source =>
            string.Equals(source.Key, existingItemBinding.SourceKey, StringComparison.Ordinal));
        var itemSourcePicker = (new Picker
        {
            Title = "Item source",
            ItemsSource = new[] { "Not set" }.Concat(itemSources.Select(source => source.DisplayName)).ToList(),
            SelectedIndex = itemSourceIndex + 1
        }).ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
          .ThemeColor(Picker.TitleColorProperty, ThemeKey.CardText2);
        var itemScopePicker = (new Picker { Title = "Item source scope" })
            .ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.CardText2);
        var itemScopes = new List<DevItemSourceScope>();
        async Task UpdateItemScopesAsync(bool keepExisting)
        {
            itemScopes.Clear();
            if (itemSourcePicker.SelectedIndex <= 0)
            {
                itemScopePicker.ItemsSource = Array.Empty<string>();
                itemScopePicker.SelectedIndex = -1;
                itemScopePicker.IsEnabled = false;
                return;
            }
            var source = itemSources[itemSourcePicker.SelectedIndex - 1];
            itemScopes.AddRange((await source.GetScopes(new DevItemSourceContext(Username, project)))
                .OrderBy(scope => scope.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(scope => scope.Key, StringComparer.OrdinalIgnoreCase));
            itemScopePicker.ItemsSource = itemScopes.Select(scope => scope.Name).ToList();
            int selectedScope = keepExisting && existingItemBinding != null &&
                                string.Equals(existingItemBinding.SourceKey, source.Key, StringComparison.Ordinal)
                ? itemScopes.FindIndex(scope => string.Equals(
                    scope.Key, existingItemBinding.ScopeKey, StringComparison.Ordinal))
                : -1;
            itemScopePicker.SelectedIndex = selectedScope;
            itemScopePicker.IsEnabled = true;
        }
        itemSourcePicker.SelectedIndexChanged += async (_, _) => await UpdateItemScopesAsync(false);
        await UpdateItemScopesAsync(true);
        var publishMethods = _service.PublishMethods.Values
            .OrderBy(method => method.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(method => method.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var customPublishMethod = publishMethods.FirstOrDefault(method =>
            method.Action == DevPublishAction.CustomCommand);
        string publishCommandValue = (project.PublishCommand ?? "").ReplaceLineEndings("\n").Trim();
        if (publishCommandValue.Length == 0 && string.IsNullOrWhiteSpace(project.PublishMethod) &&
            customPublishMethod != null &&
            !string.IsNullOrWhiteSpace(customPublishMethod.LegacyCommandVariableName))
        {
            var legacyDefinition = variableDefinitions.FirstOrDefault(definition =>
                string.Equals(
                    definition.Name,
                    customPublishMethod.LegacyCommandVariableName,
                    StringComparison.OrdinalIgnoreCase));
            if (legacyDefinition != null &&
                variableValues.TryGetValue(legacyDefinition.Id, out string? legacyCommand))
                publishCommandValue = (legacyCommand ?? "").ReplaceLineEndings("\n").Trim();
        }
        int publishMethodIndex = publishMethods.FindIndex(method =>
            string.Equals(method.Key, project.PublishMethod, StringComparison.Ordinal));
        if (publishMethodIndex < 0 && publishCommandValue.Length > 0 &&
            customPublishMethod != null)
            publishMethodIndex = publishMethods.IndexOf(customPublishMethod);
        var publishMethodPicker = (new Picker
        {
            Title = "Publish method",
            ItemsSource = new[] { "Not chosen" }.Concat(
                publishMethods.Select(method => method.Label)).ToList(),
            SelectedIndex = publishMethodIndex + 1
        }).ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
          .ThemeColor(Picker.TitleColorProperty, ThemeKey.CardText2);
        var publishCommandEditor = ThemedEditor(
            customPublishMethod?.CommandPlaceholder ?? "Publish command");
        publishCommandEditor.Text = publishCommandValue;
        void UpdatePublishFields()
        {
            var selected = publishMethodPicker.SelectedIndex > 0
                ? publishMethods[publishMethodPicker.SelectedIndex - 1]
                : null;
            publishCommandEditor.IsVisible = selected?.Action == DevPublishAction.CustomCommand;
        }
        publishMethodPicker.SelectedIndexChanged += (_, _) => UpdatePublishFields();
        UpdatePublishFields();
        var closed = new TaskCompletionSource<bool>();
        var globalRows = new VerticalStackLayout { Spacing = 6 };
        var projectRows = new VerticalStackLayout { Spacing = 6 };
        var archivedProjectRows = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        var appliedRows = new VerticalStackLayout { Spacing = 6 };
        var status = (new Label { FontSize = 11, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var projectContext = ThemedEditor("Project context used by {project.context}");
        projectContext.Text = (project.ProjectContext ?? "").ReplaceLineEndings("\n");
        var promptClosing = ThemedEditor("Prompt closing used by {project.closing}");
        promptClosing.Text = (project.PromptClosing ?? "").ReplaceLineEndings("\n");
        var variableRows = new VerticalStackLayout { Spacing = 8 };
        var variableEditors = new Dictionary<int, Editor>();
        foreach (var definition in variableDefinitions)
        {
            variableRows.Children.Add((new Label
            {
                Text = string.IsNullOrWhiteSpace(definition.Description)
                    ? $"{{var.{definition.Name}}}"
                    : $"{{var.{definition.Name}}} — {definition.Description}",
                FontSize = 12,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
            var editor = ThemedEditor($"Value for {definition.Name}; empty means not set");
            editor.Text = variableValues.TryGetValue(definition.Id, out string? value)
                ? value.ReplaceLineEndings("\n") : "";
            variableEditors[definition.Id] = editor;
            variableRows.Children.Add(editor);
        }
        if (variableDefinitions.Count == 0)
            variableRows.Children.Add((new Label
            {
                Text = "No variable definitions yet. Add them from Settings / Constraints → Variables.",
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        var saveProjectSettings = Button("Save", ThemeKey.ButtonPrimaryBackground);
        var addEntry = ThemedEditor("One or more project-specific programming constraints");
        var add = Button("Add", ThemeKey.SuccessButtonBackground);
        var archivedToggle = Button("Archived project-only constraints (0)", ThemeKey.NeutralDarkButton);
        archivedToggle.Clicked += (_, _) =>
            archivedProjectRows.IsVisible = !archivedProjectRows.IsVisible;
        var body = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                (new Label { Text = "Publishing", FontSize = 16, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                (new Label
                {
                    Text = "Choose how this project is published. Deploy steps use this setting.",
                    FontSize = 11,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                publishMethodPicker,
                publishCommandEditor,
                (new Label { Text = "Items", FontSize = 16, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                (new Label
                {
                    Text = "Bind this project to a registered item source and scope for Read items steps.",
                    FontSize = 11,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                itemSourcePicker,
                itemScopePicker,
                (new Label { Text = "Project prompt", FontSize = 16, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                (new Label
                {
                    Text = "Template placeholders: {project.name}, {project.context}, {project.closing}, {project.constraints}, {var.name}, {output.name}, {state.name}, {state.log_name:N}",
                    FontSize = 11,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                (new Label { Text = "Project context", FontSize = 12, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                projectContext,
                (new Label { Text = "Prompt closing", FontSize = 12, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                promptClosing,
                (new Label { Text = "Variables", FontSize = 12, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                variableRows,
                (new Label
                {
                    Text = "Wrap & Copy appends the Applied order below. Shared globals can be enabled independently for this project.",
                    FontSize = 11,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                status,
                (new Label { Text = "Global constraints", FontSize = 16, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                globalRows,
                (new Label
                {
                    Text = "Project-only constraints", FontSize = 16,
                    FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                projectRows,
                addEntry,
                PopupButtons(add),
                archivedToggle,
                archivedProjectRows,
                (new Label
                {
                    Text = "Applied order", FontSize = 16,
                    FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                (new Label
                {
                    Text = "Enabled globals and project-only constraints, in prompt priority order.",
                    FontSize = 11, LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                appliedRows
            }
        };

        string SelectedPublishMethodKey() => publishMethodPicker.SelectedIndex > 0
            ? publishMethods[publishMethodPicker.SelectedIndex - 1].Key
            : "";
        string SelectedItemSourceKey() => itemSourcePicker.SelectedIndex > 0
            ? itemSources[itemSourcePicker.SelectedIndex - 1].Key
            : "";
        string SelectedItemScopeKey() => itemScopePicker.SelectedIndex >= 0 &&
                                         itemScopePicker.SelectedIndex < itemScopes.Count
            ? itemScopes[itemScopePicker.SelectedIndex].Key
            : "";
        string savedPublishMethod = SelectedPublishMethodKey();
        string savedPublishCommand = (publishCommandEditor.Text ?? "")
            .ReplaceLineEndings("\n").Trim();
        string savedItemSource = SelectedItemSourceKey();
        string savedItemScope = SelectedItemScopeKey();
        string savedProjectContext = (projectContext.Text ?? "").ReplaceLineEndings("\n").Trim();
        string savedPromptClosing = (promptClosing.Text ?? "").ReplaceLineEndings("\n").Trim();
        var savedVariables = variableEditors.ToDictionary(
            pair => pair.Key,
            pair => (pair.Value.Text ?? "").ReplaceLineEndings("\n"));

        bool HasUnsavedProjectSettings() =>
            !string.Equals(savedPublishMethod, SelectedPublishMethodKey(), StringComparison.Ordinal) ||
            !string.Equals(savedPublishCommand,
                (publishCommandEditor.Text ?? "").ReplaceLineEndings("\n").Trim(),
                StringComparison.Ordinal) ||
            !string.Equals(savedItemSource, SelectedItemSourceKey(), StringComparison.Ordinal) ||
            !string.Equals(savedItemScope, SelectedItemScopeKey(), StringComparison.Ordinal) ||
            !string.Equals(savedProjectContext,
                (projectContext.Text ?? "").ReplaceLineEndings("\n").Trim(),
                StringComparison.Ordinal) ||
            !string.Equals(savedPromptClosing,
                (promptClosing.Text ?? "").ReplaceLineEndings("\n").Trim(),
                StringComparison.Ordinal) ||
            variableEditors.Any(pair => !string.Equals(
                savedVariables.GetValueOrDefault(pair.Key, ""),
                (pair.Value.Text ?? "").ReplaceLineEndings("\n"),
                StringComparison.Ordinal));

        void CaptureSavedProjectSettings()
        {
            savedPublishMethod = SelectedPublishMethodKey();
            savedPublishCommand = (publishCommandEditor.Text ?? "")
                .ReplaceLineEndings("\n").Trim();
            savedItemSource = SelectedItemSourceKey();
            savedItemScope = SelectedItemScopeKey();
            savedProjectContext = (projectContext.Text ?? "").ReplaceLineEndings("\n").Trim();
            savedPromptClosing = (promptClosing.Text ?? "").ReplaceLineEndings("\n").Trim();
            savedVariables = variableEditors.ToDictionary(
                pair => pair.Key,
                pair => (pair.Value.Text ?? "").ReplaceLineEndings("\n"));
        }

        async Task<bool> SaveProjectSettingsAsync()
        {
            var selectedPublishMethod = publishMethodPicker.SelectedIndex > 0
                ? publishMethods[publishMethodPicker.SelectedIndex - 1]
                : null;
            string publishCommand = (publishCommandEditor.Text ?? "")
                .ReplaceLineEndings("\n").Trim();
            if (selectedPublishMethod?.Action == DevPublishAction.CustomCommand &&
                publishCommand.Length == 0)
            {
                status.Text = "Enter the publish command before saving Another command.";
                publishCommandEditor.Focus();
                return false;
            }
            project.ProjectContext = (projectContext.Text ?? "").ReplaceLineEndings("\n").Trim();
            project.PromptClosing = (promptClosing.Text ?? "").ReplaceLineEndings("\n").Trim();
            project.PublishMethod = selectedPublishMethod?.Key ?? "";
            project.PublishCommand = publishCommand;
            string selectedItemSourceKey = itemSourcePicker.SelectedIndex > 0
                ? itemSources[itemSourcePicker.SelectedIndex - 1].Key : "";
            string selectedItemScopeKey = itemScopePicker.SelectedIndex >= 0 &&
                                          itemScopePicker.SelectedIndex < itemScopes.Count
                ? itemScopes[itemScopePicker.SelectedIndex].Key : "";
            if (selectedItemSourceKey.Length > 0 && selectedItemScopeKey.Length == 0)
            {
                status.Text = "Choose an item source scope before saving.";
                itemScopePicker.Focus();
                return false;
            }
            try
            {
                await _service.SaveProjectSettingsAsync(
                    project, selectedItemSourceKey, selectedItemScopeKey,
                    variableEditors.ToDictionary(
                        pair => pair.Key,
                        pair => (pair.Value.Text ?? "").ReplaceLineEndings("\n")));
                if (_selectedProject?.Id == project.Id) _selectedProject = project;
                if (_selectedProject?.Id == project.Id)
                    _itemSourceBinding = await _service.GetProjectItemSourceBindingAsync(
                        Username, project.Id);
                CaptureSavedProjectSettings();
                status.Text = "Saved.";
                saveProjectSettings.Text = "Saved";
                return true;
            }
            catch (Exception ex)
            {
                status.Text = "Could not save project settings: " + ex.Message;
                saveProjectSettings.Text = "Save";
                return false;
            }
        }

        saveProjectSettings.Clicked += async (_, _) =>
        {
            saveProjectSettings.IsEnabled = false;
            await SaveProjectSettingsAsync();
            saveProjectSettings.IsEnabled = true;
        };
        void MarkProjectSettingsDirty()
        {
            if (HasUnsavedProjectSettings()) saveProjectSettings.Text = "Save";
        }
        publishMethodPicker.SelectedIndexChanged += (_, _) => MarkProjectSettingsDirty();
        publishCommandEditor.TextChanged += (_, _) => MarkProjectSettingsDirty();
        itemSourcePicker.SelectedIndexChanged += (_, _) => MarkProjectSettingsDirty();
        itemScopePicker.SelectedIndexChanged += (_, _) => MarkProjectSettingsDirty();
        projectContext.TextChanged += (_, _) => MarkProjectSettingsDirty();
        promptClosing.TextChanged += (_, _) => MarkProjectSettingsDirty();
        foreach (var editor in variableEditors.Values)
            editor.TextChanged += (_, _) => MarkProjectSettingsDirty();

        async Task ReloadRowsAsync()
        {
            _globalConstraints = await _service.GetGlobalConstraintsAsync(Username);
            var enabledIds = await _service.GetEnabledGlobalConstraintIdsAsync(Username, project.Id);
            var projectOnly = await _service.GetProjectOnlyConstraintsAsync(Username, project.Id);
            var archivedProjectOnly = await _service.GetArchivedProjectOnlyConstraintsAsync(
                Username, project.Id);
            var applied = await _service.GetAppliedConstraintsAsync(Username, project.Id);
            globalRows.Children.Clear();
            projectRows.Children.Clear();
            archivedProjectRows.Children.Clear();
            appliedRows.Children.Clear();
            archivedToggle.Text = $"Archived project-only constraints ({archivedProjectOnly.Count})";

            if (_globalConstraints.Count == 0)
                globalRows.Children.Add((new Label { Text = "No global constraints yet.", FontSize = 12 })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            foreach (var constraint in _globalConstraints)
            {
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    ColumnSpacing = 5
                };
                row.Add((new Label
                {
                    Text = constraint.Text,
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
                var toggle = (Switch)(new Switch
                {
                    IsToggled = enabledIds.Contains(constraint.Id),
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Switch.OnColorProperty, ThemeKey.SuccessText);
                toggle.Toggled += async (_, args) =>
                {
                    await _service.SetGlobalConstraintEnabledAsync(
                        Username, project.Id, constraint.Id, args.Value);
                    status.Text = args.Value
                        ? $"Enabled global constraint for {project.Name}."
                        : $"Disabled global constraint for {project.Name}.";
                    await ReloadRowsAsync();
                };
                row.Add(toggle, 1, 0);
                globalRows.Children.Add(row);
            }

            if (projectOnly.Count == 0)
                projectRows.Children.Add((new Label { Text = "No project-only constraints.", FontSize = 12 })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            foreach (var constraint in projectOnly)
            {
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    ColumnSpacing = 5
                };
                row.Add((new Label
                {
                    Text = constraint.Text, FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
                var controls = new HorizontalStackLayout { Spacing = 2 };
                var edit = Small("Edit");
                edit.Clicked += async (_, _) =>
                {
                    string? value = await ShowConstraintTextPromptAsync(
                        "Edit project constraint", "Constraint text", constraint.Text);
                    if (string.IsNullOrWhiteSpace(value)) return;
                    value = value.ReplaceLineEndings("\n").Trim();
                    var save = await _service.UpdateProjectOnlyConstraintAsync(constraint, value);
                    status.Text = save.ConvertedToGlobal
                        ? $"This is a global constraint — enabled it for {project.Name}"
                        : "Project-only constraint updated.";
                    await ReloadRowsAsync();
                };
                var archive = Small("Archive", ThemeKey.ErrorButtonBackground);
                archive.Clicked += async (_, _) =>
                {
                    await _service.ArchiveProjectOnlyConstraintAsync(constraint);
                    status.Text = "Project-only constraint archived.";
                    await ReloadRowsAsync();
                };
                controls.Children.Add(edit);
                controls.Children.Add(archive);
                row.Add(controls, 1, 0);
                projectRows.Children.Add(row);
            }

            if (archivedProjectOnly.Count == 0)
                archivedProjectRows.Children.Add((new Label
                {
                    Text = "No archived project-only constraints.", FontSize = 12
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            foreach (var constraint in archivedProjectOnly)
            {
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    ColumnSpacing = 5
                };
                row.Add((new Label
                {
                    Text = constraint.Text,
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
                var controls = new HorizontalStackLayout { Spacing = 2 };
                var restore = Small("Restore", ThemeKey.SuccessButtonBackground);
                restore.Clicked += async (_, _) =>
                {
                    await _service.RestoreProjectOnlyConstraintAsync(constraint);
                    status.Text = "Project-only constraint restored at the end of Applied order.";
                    await ReloadRowsAsync();
                };
                var delete = Small("Delete permanently", ThemeKey.ErrorButtonBackground);
                delete.Clicked += async (_, _) =>
                {
                    bool confirmed = await ShowConfirmationAsync(
                        "Delete project-only constraint permanently",
                        $"Permanently delete this archived constraint?\n\n{constraint.Text}",
                        "Delete permanently");
                    if (!confirmed) return;
                    await _service.DeleteProjectOnlyConstraintAsync(constraint);
                    status.Text = "Project-only constraint permanently deleted.";
                    await ReloadRowsAsync();
                };
                controls.Children.Add(restore);
                controls.Children.Add(delete);
                row.Add(controls, 1, 0);
                archivedProjectRows.Children.Add(row);
            }

            if (applied.Count == 0)
                appliedRows.Children.Add((new Label { Text = "No constraints apply to this project.", FontSize = 12 })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            for (int index = 0; index < applied.Count; index++)
            {
                var constraint = applied[index];
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    ColumnSpacing = 5
                };
                var labels = new VerticalStackLayout { Spacing = 1 };
                labels.Children.Add((new Label
                {
                    Text = constraint.Text, FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
                labels.Children.Add((new Label
                {
                    Text = constraint.Kind == DevWorkflowService.GlobalConstraintKind ? "Global" : "Project",
                    FontSize = 10
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3));
                row.Add(labels, 0, 0);
                var controls = new HorizontalStackLayout { Spacing = 2 };
                var up = Small("↑");
                up.IsEnabled = index > 0;
                up.Clicked += async (_, _) =>
                {
                    await _service.MoveAppliedConstraintAsync(Username, project.Id, constraint.OrderId, -1);
                    await ReloadRowsAsync();
                };
                var down = Small("↓");
                down.IsEnabled = index < applied.Count - 1;
                down.Clicked += async (_, _) =>
                {
                    await _service.MoveAppliedConstraintAsync(Username, project.Id, constraint.OrderId, 1);
                    await ReloadRowsAsync();
                };
                controls.Children.Add(up);
                controls.Children.Add(down);
                row.Add(controls, 1, 0);
                appliedRows.Children.Add(row);
            }
        }

        add.Clicked += async (_, _) =>
        {
            string normalized = (addEntry.Text ?? "").ReplaceLineEndings("\n");
            var lines = normalized.Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToList();
            if (lines.Count == 0) return;
            ConstraintAddMode mode = lines.Count > 1
                ? await ShowConstraintAddModeAsync(lines.Count)
                : ConstraintAddMode.Separate;
            if (mode == ConstraintAddMode.Cancel) return;
            var requested = mode == ConstraintAddMode.One
                ? new List<string> { normalized.Trim() }
                : lines;
            var enabledIds = await _service.GetEnabledGlobalConstraintIdsAsync(Username, project.Id);
            var activeGlobals = await _service.GetGlobalConstraintsAsync(Username);
            var archivedGlobals = await _service.GetArchivedGlobalConstraintsAsync(Username);
            var activeProjectOnly = await _service.GetProjectOnlyConstraintsAsync(Username, project.Id);
            var archivedProjectOnly = await _service.GetArchivedProjectOnlyConstraintsAsync(
                Username, project.Id);
            var activeGlobalKeys = activeGlobals
                .Select(item => DevWorkflowService.NormalizeConstraintText(item.Text))
                .ToHashSet(StringComparer.Ordinal);
            var archivedGlobalKeys = archivedGlobals
                .Select(item => DevWorkflowService.NormalizeConstraintText(item.Text))
                .ToHashSet(StringComparer.Ordinal);
            var activeProjectKeys = activeProjectOnly
                .Select(item => DevWorkflowService.NormalizeConstraintText(item.Text))
                .ToHashSet(StringComparer.Ordinal);
            var archivedProjectKeys = archivedProjectOnly
                .Select(item => DevWorkflowService.NormalizeConstraintText(item.Text))
                .ToHashSet(StringComparer.Ordinal);
            var inputKeys = new HashSet<string>(StringComparer.Ordinal);
            var added = new List<string>();
            var switchedOn = new List<string>();
            var alreadyOn = new List<string>();
            var activeDuplicates = new List<string>();
            var archivedDuplicates = new List<string>();
            var repeatedInput = new List<string>();
            foreach (string value in requested)
            {
                string key = DevWorkflowService.NormalizeConstraintText(value);
                if (key.Length == 0) continue;
                if (activeProjectKeys.Contains(key) && !activeGlobalKeys.Contains(key))
                {
                    activeDuplicates.Add(value);
                    continue;
                }
                if (!activeGlobalKeys.Contains(key) &&
                    (archivedGlobalKeys.Contains(key) || archivedProjectKeys.Contains(key)))
                {
                    archivedDuplicates.Add(value);
                    continue;
                }
                if (!inputKeys.Add(key))
                {
                    repeatedInput.Add(value);
                    continue;
                }
                var save = await _service.AddProjectOnlyConstraintAsync(Username, project.Id, value);
                if (!save.ConvertedToGlobal)
                {
                    added.Add(value);
                    activeProjectKeys.Add(key);
                    continue;
                }
                if (save.GlobalConstraint != null && enabledIds.Add(save.GlobalConstraint.Id))
                    switchedOn.Add(save.GlobalConstraint.Text);
                else if (save.GlobalConstraint != null)
                    alreadyOn.Add(save.GlobalConstraint.Text);
            }
            var report = new List<string>();
            if (added.Count > 0)
            {
                report.Add("Added project-only:");
                report.AddRange(added.Select(text => $"• {text}"));
            }
            if (switchedOn.Count > 0)
            {
                report.Add("Switched on global:");
                report.AddRange(switchedOn.Select(text => $"• {text}"));
            }
            if (alreadyOn.Count > 0)
            {
                report.Add("Already switched on:");
                report.AddRange(alreadyOn.Select(text => $"• {text}"));
            }
            if (activeDuplicates.Count > 0)
            {
                report.Add("Already exists for this project:");
                report.AddRange(activeDuplicates.Select(text => $"• {text}"));
            }
            if (archivedDuplicates.Count > 0)
            {
                report.Add("Already exists in Archived — restore it instead:");
                report.AddRange(archivedDuplicates.Select(text => $"• {text}"));
            }
            if (repeatedInput.Count > 0)
            {
                report.Add("Repeated in this input:");
                report.AddRange(repeatedInput.Select(text => $"• {text}"));
            }
            status.Text = string.Join("\n", report);
            addEntry.Text = "";
            await ReloadRowsAsync();
        };

        var close = Button("Close", ThemeKey.SecondaryButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += async (_, _) =>
        {
            if (HasUnsavedProjectSettings())
            {
                bool saveBeforeClosing = await ShowSaveOrDiscardAsync(
                    "Unsaved project settings",
                    "Save changes to publishing, items, project prompt, and variables before closing?");
                if (saveBeforeClosing && !await SaveProjectSettingsAsync()) return;
            }
            if (!closed.TrySetResult(true)) return;
            popup?.Close();
        };
        await ReloadRowsAsync();
        popup = ViewportPopup.Show(
            page,
            body,
            PopupButtons(saveProjectSettings, close),
            PopupHeader($"{project.Name} settings / constraints"),
            maximumWidth: 820,
            maximumHeight: 760);
        await closed.Task;
        await RefreshAsync();
    }

    private async Task<HashSet<int>?> ShowCheckboxSelectionAsync(
        string title,
        string description,
        IReadOnlyList<(int Id, string Text)> items,
        bool initiallyChecked,
        string confirmText)
    {
        var page = PopupHostPage();
        if (page == null) return null;
        var result = new TaskCompletionSource<HashSet<int>?>();
        var checks = items.ToDictionary(
            item => item.Id,
            _ => (CheckBox)(new CheckBox { IsChecked = initiallyChecked })
                .ThemeColor(CheckBox.ColorProperty, ThemeKey.SuccessText));
        var content = new VerticalStackLayout { Spacing = 7 };
        content.Children.Add((new Label
        {
            Text = description,
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        foreach (var item in items)
            content.Children.Add(CheckboxRow(checks[item.Id], item.Text));

        var confirm = Button(confirmText, ThemeKey.SuccessButtonBackground);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(HashSet<int>? value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        confirm.Clicked += (_, _) => Complete(checks
            .Where(pair => pair.Value.IsChecked)
            .Select(pair => pair.Key)
            .ToHashSet());
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(confirm, cancel),
            PopupHeader(title),
            maximumWidth: 720,
            maximumHeight: 720);
        return await result.Task;
    }

    private async Task<ConstraintAddMode> ShowConstraintAddModeAsync(int lineCount)
    {
        var page = PopupHostPage();
        if (page == null) return ConstraintAddMode.Cancel;
        var result = new TaskCompletionSource<ConstraintAddMode>();
        var message = (new Label
        {
            Text = $"The pasted text contains {lineCount} non-empty lines. How should they be added?",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var separate = Button($"Add as {lineCount} separate constraints", ThemeKey.SuccessButtonBackground);
        var one = Button("Add as one constraint", ThemeKey.ButtonPrimaryBackground);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(ConstraintAddMode mode)
        {
            if (!result.TrySetResult(mode)) return;
            popup?.Close();
        }
        separate.Clicked += (_, _) => Complete(ConstraintAddMode.Separate);
        one.Clicked += (_, _) => Complete(ConstraintAddMode.One);
        cancel.Clicked += (_, _) => Complete(ConstraintAddMode.Cancel);
        popup = ViewportPopup.Show(
            page,
            message,
            PopupButtons(separate, one, cancel),
            PopupHeader("Add constraints"),
            maximumWidth: 720,
            maximumHeight: 480);
        return await result.Task;
    }

    private async Task<string?> ShowConstraintTextPromptAsync(
        string title, string description, string initialValue)
    {
        var page = PopupHostPage();
        if (page == null) return null;
        var result = new TaskCompletionSource<string?>();
        var editor = ThemedEditor(description);
        editor.Text = initialValue.ReplaceLineEndings("\n");
        var content = new VerticalStackLayout
        {
            Spacing = 7,
            Children =
            {
                (new Label
                {
                    Text = description,
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                editor
            }
        };
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        save.IsEnabled = !string.IsNullOrWhiteSpace(initialValue);
        editor.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(editor.Text);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(string? value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        save.Clicked += (_, _) => Complete(editor.Text?.ReplaceLineEndings("\n").Trim());
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(save, cancel),
            PopupHeader(title),
            maximumWidth: 720,
            maximumHeight: 720);
        editor.Focus();
        return await result.Task;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var page = PopupHostPage();
        if (page == null) return;
        var result = new TaskCompletionSource<bool>();
        var content = (new Label
        {
            Text = message,
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var ok = Button("OK", ThemeKey.SecondaryButtonBackground);
        ViewportPopupHandle? popup = null;
        ok.Clicked += (_, _) =>
        {
            if (!result.TrySetResult(true)) return;
            popup?.Close();
        };
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(ok),
            PopupHeader(title),
            maximumWidth: 720,
            maximumHeight: 620);
        await result.Task;
    }

    private async Task<string?> ShowTextPromptAsync(string title, string description, string initialValue)
    {
        var page = PopupHostPage();
        if (page == null) return null;
        var result = new TaskCompletionSource<string?>();
        var entry = ThemedEntry(description);
        entry.Text = initialValue;
        var content = new VerticalStackLayout
        {
            Spacing = 7,
            Children =
            {
                (new Label
                {
                    Text = description,
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                entry
            }
        };
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        save.IsEnabled = !string.IsNullOrWhiteSpace(initialValue);
        entry.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(entry.Text);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(string? value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        save.Clicked += (_, _) => Complete(entry.Text?.ReplaceLineEndings("\n").Trim());
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(save, cancel),
            PopupHeader(title),
            maximumWidth: 620,
            maximumHeight: 420);
        entry.Focus();
        return await result.Task;
    }

    private async Task<bool> ShowConfirmationAsync(
        string title, string message, string confirmText)
    {
        var page = PopupHostPage();
        if (page == null) return false;
        var result = new TaskCompletionSource<bool>();
        var content = (new Label
        {
            Text = message,
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var confirm = Button(confirmText, ThemeKey.ErrorButtonBackground);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(bool value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        confirm.Clicked += (_, _) => Complete(true);
        cancel.Clicked += (_, _) => Complete(false);
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(confirm, cancel),
            PopupHeader(title),
            maximumWidth: 680,
            maximumHeight: 520);
        return await result.Task;
    }

    private async Task<bool> ShowSaveOrDiscardAsync(string title, string message)
    {
        var page = PopupHostPage();
        if (page == null) return false;
        var result = new TaskCompletionSource<bool>();
        var content = (new Label
        {
            Text = message,
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        var discard = Button("Discard", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(bool value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        save.Clicked += (_, _) => Complete(true);
        discard.Clicked += (_, _) => Complete(false);
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(save, discard),
            PopupHeader(title),
            maximumWidth: 680,
            maximumHeight: 520);
        return await result.Task;
    }

    private async Task<bool> ShowYesNoConfirmationAsync(string title, string message)
    {
        var page = PopupHostPage();
        if (page == null) return false;
        var result = new TaskCompletionSource<bool>();
        var content = (new Label
        {
            Text = message,
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var yes = Button("Yes", ThemeKey.SuccessButtonBackground);
        var no = Button("No", ThemeKey.NeutralDarkButton);
        ViewportPopupHandle? popup = null;
        void Complete(bool value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        yes.Clicked += (_, _) => Complete(true);
        no.Clicked += (_, _) => Complete(false);
        popup = ViewportPopup.Show(
            page,
            content,
            PopupButtons(yes, no),
            PopupHeader(title),
            maximumWidth: 680,
            maximumHeight: 520);
        no.Focus();
        return await result.Task;
    }

    private static View CheckboxRow(CheckBox checkBox, string text)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 6
        };
        row.Add(checkBox, 0, 0);
        row.Add((new Label
        {
            Text = text,
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 1, 0);
        return row;
    }

    private static Label PopupHeader(string text) =>
        (new Label
        {
            Text = text,
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

    private static FlexLayout PopupButtons(params Button[] buttons)
    {
        var row = new FlexLayout
        {
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
        };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(3);
            row.Children.Add(button);
        }
        return row;
    }

    private static Entry ThemedEntry(string placeholder) =>
        (new Entry { Placeholder = placeholder })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

    private static Editor ThemedEditor(string placeholder) =>
        (new Editor
        {
            Placeholder = placeholder,
            MinimumHeightRequest = 84,
            AutoSize = EditorAutoSizeOption.TextChanges
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

    private async Task RenameProjectAsync(DevWorkflowProject project)
    {
        string? name = await ShowTextPromptAsync("Rename Project", "Project name", project.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        project.Name = name.Trim(); await _service.SaveProjectAsync(project); await RefreshAsync();
    }

    private async Task DeleteProjectAsync(DevWorkflowProject project)
    {
        if (!await ShowConfirmationAsync(
                "Delete Project", $"Delete '{project.Name}'?", "Delete")) return;
        await _service.DeleteProjectAsync(project);
        if (_selectedProject?.Id == project.Id) { _selectedProject = null; _projectFolder = ""; ResetRunState(); }
        await RefreshAsync();
    }

    private async Task SetProjectFolderAndRefreshAsync(DevWorkflowProject project)
    {
        string? selected = await _service.PickAndSaveProjectFolderAsync(project.Id);
        if (selected != null) await RefreshAsync();
    }

    private async Task SetProjectFolderAndRecheckAsync(DevWorkflowStep step)
    {
        if (_selectedProject == null) return;
        string? selected = await _service.PickAndSaveProjectFolderAsync(_selectedProject.Id);
        if (selected == null) return;
        _projectFolder = selected;
        _projectFolders[_selectedProject.Id] = selected;
        await RunCheckAsync(step);
    }

    private static bool NeedsProjectFolder(string message) =>
        message.StartsWith("No folder set for ", StringComparison.OrdinalIgnoreCase) ||
        message.StartsWith("Repo folder does not exist", StringComparison.OrdinalIgnoreCase) ||
        message.StartsWith("No project folder set for ", StringComparison.OrdinalIgnoreCase) ||
        message.StartsWith("Project folder does not exist", StringComparison.OrdinalIgnoreCase);

    private Page? HostPage()
    {
        for (Element? element = this; element != null; element = element.Parent)
            if (element is Page page) return page;
        return Application.Current?.Windows.FirstOrDefault()?.Page;
    }

    private ModeThemedPage? PopupHostPage() => HostPage() as ModeThemedPage;
    private static Frame Card(View content) => (new Frame(){ Content = content, Padding = 10, CornerRadius = 9, HasShadow = false }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    private static Button Button(string text, ThemeKey color) => (new Button(){ Text = text, FontSize = 12, CornerRadius = 6, HeightRequest = 36, Padding = new Thickness(10, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, color).ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
    private static Button Small(string text, ThemeKey color = ThemeKey.NeutralDarkButton) => (new Button(){ Text = text, FontSize = 10, CornerRadius = 5, HeightRequest = 30, Padding = new Thickness(7, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, color).ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

}
