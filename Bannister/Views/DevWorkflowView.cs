using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public class DevWorkflowView : ContentView
{
    private readonly Func<string> _getUsername;
    private readonly DevWorkflowService _service;
    private readonly bool _compact;
    private readonly VerticalStackLayout _content = new() { Spacing = 12 };
    private readonly ScrollView _runScroll;
    private List<DevWorkflow> _workflows = new();
    private List<DevWorkflowStep> _steps = new();
    private List<DevGlobalProgrammingConstraint> _globalConstraints = new();
    private List<DevGlobalProgrammingConstraint> _archivedGlobalConstraints = new();
    private List<DevAppliedConstraint> _selectedProjectConstraints = new();
    private List<DevWorkflowProject> _projects = new();
    private Dictionary<int, int> _projectConstraintCounts = new();
    private readonly Dictionary<int, string> _projectFolders = new();
    private DevWorkflow? _selected;
    private DevWorkflowProject? _selectedProject;
    private string _projectFolder = "";
    private string _migrationNotice = "";
    private DevWorkflowRun? _run;
    private readonly string? _hostKey, _hostRecordId;
    private Dictionary<string,string> _outputs = new();
    private Dictionary<int, StepChecklistState> _runStates = new();
    private bool _showAllSteps;
    private bool _showCompletedSteps;

    private sealed class StepChecklistState
    {
        public bool Overridden { get; set; }
        public bool Done { get; set; }
        public bool Skipped { get; set; }
        public string Message { get; set; } = "";
        public bool Behind { get; set; }
        public string LastInput { get; set; } = "";
    }

    private enum ConstraintAddMode
    {
        Cancel,
        One,
        Separate
    }

    public DevWorkflowView(Func<string> getUsername, DevWorkflowService service,
        bool compact = false, string? hostKey = null, string? hostRecordId = null)
    {
        _hostKey = hostKey; _hostRecordId = hostRecordId;
        _getUsername = getUsername; _service = service; _compact = compact;
        this.ThemeColor(VisualElement.BackgroundColorProperty, compact ? ThemeKey.SecondarySurface : (ThemeKey?)null);
        _runScroll = new ScrollView { Content = _content };
        Content = _runScroll;
    }

    private string Username => _getUsername();

    public async Task ActivateAsync()
    {
        await _service.InitAsync();
        var migration = await _service.EnsureConstraintModelMigrationAsync(Username);
        if (migration.Performed)
        {
            _migrationNotice =
                $"Project constraints converted: {migration.GlobalLinkCount} global link(s) and " +
                $"{migration.ProjectOnlyCount} project-only constraint(s) across " +
                $"{migration.ProjectCount} project(s)." +
                (string.IsNullOrWhiteSpace(migration.ReportText)
                    ? ""
                    : Environment.NewLine + migration.ReportText);
        }
        _workflows = await _service.GetWorkflowsAsync(Username);
        int? lastId = await _service.GetLastUsedWorkflowIdAsync();
        _selected = lastId.HasValue ? _workflows.FirstOrDefault(x => x.Id == lastId) : null;
        if (lastId.HasValue && _selected == null) await _service.SetLastUsedWorkflowIdAsync(null);
        _projects = await _service.GetProjectsAsync(Username);
        int? lastProjectId = await _service.GetLastUsedProjectIdAsync();
        _selectedProject = lastProjectId.HasValue
            ? _projects.FirstOrDefault(x => x.Id == lastProjectId)
            : null;
        if (lastProjectId.HasValue && _selectedProject == null)
            await _service.SetLastUsedProjectIdAsync(null);
        await RefreshAsync();
    }

    public async Task ActivateAsync(int workflowId, int projectId)
    {
        await _service.InitAsync();
        _selected = (await _service.GetWorkflowsAsync(Username)).Single(w => w.Id == workflowId);
        _selectedProject = (await _service.GetProjectsAsync(Username)).Single(p => p.Id == projectId);
        await RefreshAsync();
    }

    public async Task<bool> RunPromptShortcutAsync(string shortcutName)
    {
        var step = CurrentStep();
        if (_run == null || step == null) return false;
        string handlerKey = "Website Builder/" + shortcutName;
        if (step.StepType != handlerKey || !_service.Handlers.TryGetValue(handlerKey, out var handler)) return false;
        var copy = NextStep(step);
        if (copy?.StepType != "Copy" || string.IsNullOrWhiteSpace(copy.InputName) ||
            !handler.ProducedOutputs.Contains(copy.InputName)) return false;

        await GuardRunAsync(async () =>
        {
            foreach (string key in handler.RequiredInputs) ReadInput(key);
            var values = handler.Interactive == null
                ? await handler.Evaluate(_run, _outputs, "")
                : await handler.Interactive(PopupHostPage() ?? throw new InvalidOperationException("Workflow window unavailable."), _run, _outputs);
            if (handler.ProducedOutputs.Any(key => !values.ContainsKey(key)))
                throw new InvalidOperationException("Handler omitted a required output.");
            foreach (var value in values) _outputs[value.Key] = value.Value;
            var state = StateFor(step);
            state.Done = true;
            state.Skipped = false;
            state.Message = "Prompt built";
            Action<SQLite.SQLiteConnection>? apply = handler.ApplyApproved == null
                ? null
                : db => handler.ApplyApproved(db, _run, values);
            await AdvanceAsync(step, handler.UseAlternateNext?.Invoke(values) == true, apply);
            if (CurrentStep()?.Id != copy.Id) throw new InvalidOperationException("The shortcut no longer leads to its copy step.");
            await CopyAndCompleteAsync(copy);
            await ShowMessageAsync("Copied", $"Copied {shortcutName} prompt");
        });
        return true;
    }

    private async Task RefreshAsync()
    {
        _workflows = await _service.GetWorkflowsAsync(Username);
        if (_selected != null) _selected = _workflows.FirstOrDefault(x => x.Id == _selected.Id);
        _steps = _selected == null ? new() : await _service.GetStepsAsync(Username, _selected.Id);
        _globalConstraints = await _service.GetGlobalConstraintsAsync(Username);
        _archivedGlobalConstraints = await _service.GetArchivedGlobalConstraintsAsync(Username);
        _projects = await _service.GetProjectsAsync(Username);
        _projectConstraintCounts = await _service.GetProjectConstraintCountsAsync(Username);
        if (_selectedProject != null)
            _selectedProject = _projects.FirstOrDefault(x => x.Id == _selectedProject.Id);
        _selectedProjectConstraints = _selectedProject == null
            ? new()
            : await _service.GetAppliedConstraintsAsync(Username, _selectedProject.Id);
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
            _outputs = JsonSerializer.Deserialize<Dictionary<string,string>>(_run.OutputsJson)!;
        }
        Content = _runScroll;
        BuildRunUI();
    }

    private void BuildRunUI()
    {
        _content.Children.Clear(); _content.Padding = _compact ? 8 : 16;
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
                    (CurrentStep() is { } next ? $"Current: {StepName(next)}" : "complete") }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
            if (_steps.Count == 0) _content.Children.Add((new Label { Text = "This workflow has no steps. Use Edit to add some." }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));
            if (CurrentStep() is { } current)
            {
                var currentStack = new VerticalStackLayout { Spacing = 7 };
                currentStack.Children.Add((new Label { Text = "Current step", FontSize = 17, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
                currentStack.Children.Add(BuildRunStep(current));
                _content.Children.Add(currentStack);
                BuildProgress(current);
            }
            if (_steps.Count > 0 && CurrentStep() == null)
                _content.Children.Add((new Label { Text = "Workflow complete", FontSize = 16, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1, classifyPageText: true));
        }
        BuildSettingsArea();
    }

    private static string StepName(DevWorkflowStep step) =>
        string.IsNullOrWhiteSpace(step.Text) ? step.StepType : step.Text;

    private void BuildProgress(DevWorkflowStep current)
    {
        var progress = new VerticalStackLayout { Spacing = 6 };
        progress.Children.Add((new Label { Text = "Progress", FontSize = 16, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var completed = _steps.Where(step => step.Id != current.Id && IsFinished(step))
            .OrderBy(step => step.SortOrder).ToList();
        if (completed.Count > 0)
        {
            var completedToggle = Small(_showCompletedSteps ? "Hide completed" : $"Completed ({completed.Count})");
            completedToggle.Clicked += (_, _) => { _showCompletedSteps = !_showCompletedSteps; BuildRunUI(); };
            progress.Children.Add(completedToggle);
            if (_showCompletedSteps)
                foreach (var step in completed) progress.Children.Add(CompactStep(step, "Done"));
        }

        if (_steps.Count <= 8)
        {
            foreach (var step in _steps.Where(step => step.Id != current.Id))
                progress.Children.Add(BuildRunStep(step));
        }
        else
        {
            var upcoming = UpcomingSteps(current, 4);
            if (upcoming.Count > 0)
            {
                progress.Children.Add((new Label { Text = "Up next", FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                foreach (var step in upcoming) progress.Children.Add(CompactStep(step, "Upcoming"));
            }
            var showAll = Small(_showAllSteps ? "Hide all steps" : "Show all steps");
            showAll.Clicked += (_, _) => { _showAllSteps = !_showAllSteps; BuildRunUI(); };
            progress.Children.Add(showAll);
            if (_showAllSteps)
                foreach (var step in _steps.Where(step => step.Id != current.Id))
                    progress.Children.Add(BuildRunStep(step));
        }
        _content.Children.Add(Card(progress));
    }

    private View CompactStep(DevWorkflowStep step, string status) => (new Label
    {
        Text = $"{status} - {StepName(step)}",
        FontSize = 12,
        LineBreakMode = LineBreakMode.WordWrap
    }).ThemeColor(Label.TextColorProperty, status == "Done" ? ThemeKey.CardText3 : ThemeKey.CardText2);

    private List<DevWorkflowStep> UpcomingSteps(DevWorkflowStep current, int count)
    {
        var result = new List<DevWorkflowStep>();
        var seen = new HashSet<int> { current.Id };
        var step = current;
        while (result.Count < count)
        {
            var next = NextStep(step);
            if (next == null || !seen.Add(next.Id)) break;
            if (!IsFinished(next)) result.Add(next);
            step = next;
        }
        return result;
    }

    private DevWorkflowStep? NextStep(DevWorkflowStep step)
    {
        if (step.ApprovedNext == "end") return null;
        if (int.TryParse(step.ApprovedNext, out int number) && number >= 1 && number <= _steps.Count)
            return _steps[number - 1];
        return _steps.OrderBy(item => item.SortOrder).FirstOrDefault(item => item.SortOrder > step.SortOrder);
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
            if (_run == null) { BeginRun(); await PersistAsync(); }
            else { _run.Ended = DateTime.UtcNow; await _service.SaveRunAsync(_run); await RefreshAsync(); }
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
                await _service.SetLastUsedProjectIdAsync(project.Id);
                await RefreshAsync();
            };
            row.Add(picker, 1, 0);
        }
        return row;
    }

    private void BuildHeader()
    {
        var stack = new VerticalStackLayout { Spacing = 7 };
        stack.Children.Add((new Label { Text = _selected?.Name ?? "Select a workflow", FontSize = 20, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        var picker = new Picker { Title = "Workflow", ItemsSource = _workflows, ItemDisplayBinding = new Binding(nameof(DevWorkflow.Name)), SelectedItem = _selected };
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (picker.SelectedItem is not DevWorkflow workflow || workflow.Id == _selected?.Id) return;
            _selected = workflow; ResetRunState();
            await _service.SetLastUsedWorkflowIdAsync(workflow.Id); await RefreshAsync();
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
        editor.Saved += async saved => { _selected = saved; ResetRunState(); await RefreshAsync(); };
        editor.Cancelled += async () => await RefreshAsync();
        editor.Deleted += async () => { _selected = null; ResetRunState(); await RefreshAsync(); };
        Content = editor; await editor.ActivateAsync();
    }

    private View BuildRunStep(DevWorkflowStep step)
    {
        string text = step.StepType == "Check" ? "Git up to date" : step.UseAllConstraints ? "All programming constraints" : step.Text;
        var state = StateFor(step);
        bool current = CurrentStep()?.Id == step.Id;
        var stack = new VerticalStackLayout { Spacing = 5 };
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
        var host = _run?.HostKey ?? _selected?.DefaultHostKey;
        bool unavailableHost = host == "Website Builder" && !_service.Handlers.Keys.Any(k => k.StartsWith(host + "/", StringComparison.Ordinal));
        bool extended = unavailableHost || step.StepType is not ("Copy" or "Manual" or "Check" or "Wrap & Copy");
        checkBox.IsEnabled = current && !extended;
        checkBox.CheckedChanged += async (_, e) => await GuardRunAsync(() => SetDoneAsync(step, e.Value));
        heading.Add(checkBox, 0, 0);
        heading.Add((new Label
        {
            Text = $"{step.SortOrder + 1}. [{step.StepType}] {text}", FontSize = 14,
            FontAttributes = current ? FontAttributes.Bold : FontAttributes.None,
            LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 1, 0);
        var headingActions = new HorizontalStackLayout { Spacing = 4 };
        if (current && !unavailableHost && step.StepType is ("Check" or "Wrap & Copy"))
        {
            var run = Small(string.IsNullOrWhiteSpace(state.Message) ? "Run" : "Re-run", ThemeKey.HighlightVioletText);
            run.IsEnabled = !state.Skipped;
            run.Clicked += async (_, _) => await GuardRunAsync(async () =>
            {
                if (step.StepType == "Check") await RunCheckAsync(step);
                else await RunWrapAndCopyAsync(step);
            });
            headingActions.Children.Add(run);
        }
        string? handlerKey = step.StepType == "Paste & Apply" ? step.Parser : step.StepType;
        bool missing = unavailableHost || extended && !(step.StepType == "Paste & Apply" && handlerKey == "marker block") &&
            !_service.Handlers.ContainsKey(handlerKey ?? "");
        bool inlinePaste = current && step.StepType == "Paste & Apply";
        if (current && extended && !state.Done && !state.Skipped)
        {
            if (missing)
                stack.Children.Add((new Label { Text = $"This step needs {(unavailableHost ? host : handlerKey?.Split('/')[0])} — open it in Bannister" })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            else if (!inlinePaste)
            {
                var apply = Small("Run");
                apply.Clicked += async (_, _) => await GuardRunAsync(() => EvaluateAsync(step));
                headingActions.Children.Add(apply);
            }
        }
        var skip = Small(missing && !state.Skipped ? "Override" : state.Skipped ? "Unskip" : "Skip");
        skip.IsEnabled = current && !state.Done;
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
        if (!current && !state.Done && !state.Skipped)
        {
            var unavailable = Small(step.StepType == "Copy" ? "Copy" : "Run");
            unavailable.Opacity = 0.55;
            ToolTipProperties.SetText(unavailable, "Not the current step");
            unavailable.Clicked += async (_, _) => await ShowMessageAsync("Workflow", "Not the current step");
            headingActions.Children.Add(unavailable);
        }
        heading.Add(headingActions, 2, 0); stack.Children.Add(heading);

        if (inlinePaste && !missing && !state.Done && !state.Skipped)
        {
            var editor = (new Editor
            {
                Placeholder = "Paste the response here",
                AutoSize = EditorAutoSizeOption.TextChanges,
                MinimumHeightRequest = 110
            }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground)
                .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
                .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);
            var paste = Small("Paste from clipboard");
            paste.Clicked += async (_, _) => editor.Text = (await Clipboard.GetTextAsync())?.ReplaceLineEndings("\n") ?? "";
            var review = Small("Review & apply", ThemeKey.ButtonPrimaryBackground);
            review.Clicked += async (_, _) => await GuardRunAsync(() => EvaluateAsync(step, editor.Text ?? ""));
            stack.Children.Add(editor);
            stack.Children.Add(new HorizontalStackLayout { Spacing = 6, Children = { paste, review } });
        }

        if (state.Skipped)
            stack.Children.Add((new Label { Text = state.Overridden ? "overridden" : "skipped", FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        else if (!string.IsNullOrWhiteSpace(state.Message))
            stack.Children.Add((new Label { Text = state.Message, FontSize = 12, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, state.Done ? ThemeKey.SuccessText : ThemeKey.ErrorText, ThemeKey.PageText3, classifyPageText: true));

        var actions = new HorizontalStackLayout { Spacing = 5 };
        if (current && !unavailableHost && step.StepType == "Copy" && !state.Done && !state.Skipped)
        {
            var copy = Small("Copy", ThemeKey.ButtonPrimaryBackground); copy.Clicked += async (_, _) => await GuardRunAsync(() => CopyAndCompleteAsync(step)); actions.Children.Add(copy);
        }
        if (step.StepType == "Check" && !state.Done && !state.Skipped && !string.IsNullOrWhiteSpace(state.Message))
        {
            if (state.Behind) { var pull = Small("Pull", ThemeKey.ButtonPrimaryBackground); pull.Clicked += async (_, _) => await GuardRunAsync(() => PullAndRecheckAsync(step)); actions.Children.Add(pull); }
            if (NeedsProjectFolder(state.Message)) { var folder = Small("Set Folder", ThemeKey.SecondaryButtonBackground); folder.Clicked += async (_, _) => await GuardRunAsync(() => SetProjectFolderAndRecheckAsync(step)); actions.Children.Add(folder); }
        }
        if (actions.Children.Count > 0) stack.Children.Add(actions);
        var border = (new Border
        {
            Content = stack, Padding = 10,
            StrokeThickness = current ? 2 : 1
        }).ThemeColor(Border.StrokeProperty, current ? ThemeKey.HighlightVioletText : ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, current ? ThemeKey.HighlightViolet : ThemeKey.CardBackground);
        if (!current)
        {
            ToolTipProperties.SetText(border, "Not the current step");
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await ShowMessageAsync("Workflow", "Not the current step");
            border.GestureRecognizers.Add(tap);
        }
        return border;
    }

    private void BuildSettingsArea()
    {
        var toggle = Button("⋮ Settings / Constraints", ThemeKey.NeutralDarkButton);
        var panel = new VerticalStackLayout { Spacing = 10, IsVisible = false }; toggle.Clicked += (_, _) => panel.IsVisible = !panel.IsVisible;
        panel.Children.Add(BuildProjects()); panel.Children.Add(BuildGlobalConstraints()); panel.Children.Add(BuildOverrideLog());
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
            var actions = new FlexLayout
            {
                Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
                Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
            };
            var folder = Small(string.IsNullOrWhiteSpace(path) ? "Set Folder" : "Change Folder", ThemeKey.SecondaryButtonBackground);
            folder.Clicked += async (_, _) => await SetProjectFolderAndRefreshAsync(project);
            int constraintCount = _projectConstraintCounts.TryGetValue(project.Id, out int count) ? count : 0;
            var constraints = Small($"Constraints ({constraintCount})", ThemeKey.ButtonPrimaryBackground);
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
        string value = string.IsNullOrEmpty(step.InputName) ? step.UseAllConstraints ? ConstraintBlock() : step.Text : ReadInput(step.InputName);
        await Clipboard.SetTextAsync(value);
        SaveOutput(step, value);
        var state = StateFor(step); state.Done = true; state.Skipped = false; state.Message = "Copied";
        await AdvanceAsync(step);
    }

    private async Task RunCheckAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        state.Done = false; state.Skipped = false; state.Behind = false;
        if (_selectedProject == null) { state.Message = "No project selected"; state.Behind = false; await AdvanceAsync(step); return; }
        if (string.IsNullOrWhiteSpace(_projectFolder))
        {
            state.Message = $"No folder set for {_selectedProject.Name} on this machine"; state.Behind = false; await AdvanceAsync(step); return;
        }
        var result = await _service.CheckGitAsync(_projectFolder);
        state.Message = result.Message; state.Behind = result.IsBehind;
        if (result.IsAvailable && result.Passed)
        {
            state.Done = true; state.Skipped = false;
            await AdvanceAsync(step);
        }
        else await AdvanceAsync(step);
    }

    private async Task RunWrapAndCopyAsync(DevWorkflowStep step)
    {
        var state = StateFor(step);
        string? input = string.IsNullOrEmpty(step.InputName) ? await ShowMultilineInputAsync("Paste your task", state.LastInput) : ReadInput(step.InputName);
        if (string.IsNullOrWhiteSpace(input)) return;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(step.WrapPrefix)) parts.Add(step.WrapPrefix.Trim());
        parts.Add(input.Trim());
        if (!string.IsNullOrWhiteSpace(step.WrapSuffix)) parts.Add(step.WrapSuffix.Trim());
        if (step.AppendConstraints && !string.IsNullOrWhiteSpace(ConstraintBlock()))
            parts.Add(ConstraintBlock().Trim());
        string result = string.Join(Environment.NewLine + Environment.NewLine, parts);
        await Clipboard.SetTextAsync(result);
        SaveOutput(step, result);
        state.LastInput = input;
        state.Done = true;
        state.Skipped = false;
        state.Message = $"Copied ({result.Length} characters)";
        await AdvanceAsync(step);
    }

    private async Task<string?> ShowMultilineInputAsync(string title, string initialValue)
    {
        var page = PopupHostPage();
        if (page == null) return null;
        var result = new TaskCompletionSource<string?>();
        var editor = (new Editor
        {
            Placeholder = "Paste your task",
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
        var state = StateFor(step);
        var result = await _service.PullAsync(_projectFolder);
        state.Message = result.Message; state.Behind = result.IsBehind;
        if (result.IsAvailable && result.Passed)
        {
            state.Done = true;
        }
        await AdvanceAsync(step);
    }

    private async Task LogOverrideAsync(DevWorkflowStep step) =>
        await _service.SaveOverrideAsync(new DevWorkflowOverride
        {
            Username = Username, WorkflowId = _selected!.Id, StepId = step.Id,
            WorkflowName = _selected.Name,
            StepName = step.Text.Length > 0 ? step.Text : "Git up to date"
        });

    private void ResetRunState() { _run = null; _runStates.Clear(); _outputs.Clear(); }

    private void BeginRun()
    {
        _run ??= new DevWorkflowRun { Username = Username, WorkflowId = _selected!.Id,
            ProjectId = _selectedProject?.Id ?? 0, HostKey = _hostKey ?? _selected.DefaultHostKey,
            HostRecordId = _hostRecordId ?? _selected.DefaultHostRecordId,
            CurrentStepId = _steps.FirstOrDefault()?.Id ?? 0, Started = DateTime.UtcNow,
            StepsJson = JsonSerializer.Serialize(_steps) };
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

    private async Task PersistAsync(Action<SQLite.SQLiteConnection>? apply = null)
    {
        foreach (var step in _steps) StateFor(step);
        _run!.StateJson = JsonSerializer.Serialize(_runStates);
        _run.OutputsJson = JsonSerializer.Serialize(_outputs);
        await _service.SaveRunAsync(_run, apply);
        BuildRunUI();
    }

    private async Task AdvanceAsync(DevWorkflowStep step, bool rejected = false, Action<SQLite.SQLiteConnection>? apply = null)
    {
        BeginRun();
        var target = rejected ? step.RejectedNext : step.ApprovedNext;
        if (IsFinished(step) && target == "end") _run!.CurrentStepId = 0;
        else if (IsFinished(step) && int.TryParse(target, out int number))
        {
            if (number < 1 || number > _steps.Count) throw new InvalidOperationException("Transition target is outside this run.");
            var next = _steps[number - 1];
            _runStates.Remove(next.Id);
            _run!.CurrentStepId = next.Id;
        }
        else if (IsFinished(step) && _steps.Any(x => !string.IsNullOrEmpty(x.ApprovedNext) || !string.IsNullOrEmpty(x.RejectedNext)))
            _run!.CurrentStepId = _steps.Skip(step.SortOrder + 1).FirstOrDefault()?.Id ?? 0;
        else _run!.CurrentStepId = _steps.FirstOrDefault(x => !IsFinished(x))?.Id ?? 0;
        if (_run!.CurrentStepId == 0 && _run.HostKey == "Website Builder") _run.Ended = DateTime.UtcNow;
        await PersistAsync(apply);
        if (_run.Ended != null) await RefreshAsync();
    }

    private async Task EvaluateAsync(DevWorkflowStep step, string? suppliedInput = null)
    {
        bool paste = step.StepType == "Paste & Apply";
        string? input = paste ? suppliedInput ?? await ShowMultilineInputAsync("Paste & Apply", "") : "";
        if (input == null) return;
        input = input.ReplaceLineEndings("\n");
        BeginRun();
        Dictionary<string,string> values;
        Action<SQLite.SQLiteConnection>? apply = null;
        bool alternate = false;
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
            values = handler.Interactive == null ? await handler.Evaluate(_run!, _outputs, input)
                : await handler.Interactive(PopupHostPage() ?? throw new InvalidOperationException("Workflow window unavailable."), _run!, _outputs);
            if (handler.ProducedOutputs.Any(k => !values.ContainsKey(k))) throw new InvalidOperationException("Handler omitted a required output.");
            if (handler.ApplyApproved != null) apply = db => handler.ApplyApproved(db, _run!, values);
            alternate = handler.UseAlternateNext?.Invoke(values) == true;
        }
        bool approved = await ShowConfirmationAsync(step.Text, string.Join("\n\n", values.Select(x => $"{x.Key}\n{x.Value}")), "Approve");
        if (!approved && (string.IsNullOrEmpty(step.RejectedNext) || !await ShowConfirmationAsync(
            "Reject result", $"Discard the result and go to step {step.RejectedNext}?", "Reject"))) return;
        if (approved) foreach (var value in values) _outputs[value.Key] = value.Value;
        var state = StateFor(step);
        state.Done = approved; state.Skipped = !approved;
        state.Message = approved ? "Approved" : "Rejected";
        await AdvanceAsync(step, !approved || alternate, approved ? apply : null);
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
        await _service.SetLastUsedProjectIdAsync(project.Id);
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

    private ModeThemedPage? _constraintHost;
    public static Task EditProjectConstraintsAsync(ModeThemedPage host, DevWorkflowService service, DevWorkflowProject project)
    {
        var editor = new DevWorkflowView(() => project.Username, service) { _constraintHost = host };
        return editor.ShowProjectConstraintsAsync(project);
    }

    private async Task ShowProjectConstraintsAsync(DevWorkflowProject project)
    {
        var page = PopupHostPage();
        if (page == null) return;
        var closed = new TaskCompletionSource<bool>();
        var globalRows = new VerticalStackLayout { Spacing = 6 };
        var projectRows = new VerticalStackLayout { Spacing = 6 };
        var archivedProjectRows = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        var appliedRows = new VerticalStackLayout { Spacing = 6 };
        var status = (new Label { FontSize = 11, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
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
        close.Clicked += (_, _) =>
        {
            if (!closed.TrySetResult(true)) return;
            popup?.Close();
        };
        await ReloadRowsAsync();
        popup = ViewportPopup.Show(
            page,
            body,
            PopupButtons(close),
            PopupHeader($"{project.Name} constraints"),
            maximumWidth: 820,
            maximumHeight: 760);
        await closed.Task;
        if (_constraintHost == null) await RefreshAsync();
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
        message.StartsWith("Repo folder does not exist", StringComparison.OrdinalIgnoreCase);

    private Page? HostPage()
    {
        for (Element? element = this; element != null; element = element.Parent)
            if (element is Page page) return page;
        return Application.Current?.Windows.FirstOrDefault()?.Page;
    }

    private ModeThemedPage? PopupHostPage() => _constraintHost ?? HostPage() as ModeThemedPage;
    private static Frame Card(View content) => (new Frame(){ Content = content, Padding = 10, CornerRadius = 9, HasShadow = false }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    private static Button Button(string text, ThemeKey color) => (new Button(){ Text = text, FontSize = 12, CornerRadius = 6, HeightRequest = 36, Padding = new Thickness(10, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, color).ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
    private static Button Small(string text, ThemeKey color = ThemeKey.NeutralDarkButton) => (new Button(){ Text = text, FontSize = 10, CornerRadius = 5, HeightRequest = 30, Padding = new Thickness(7, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, color).ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

}
