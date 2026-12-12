using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public class ChallengeTasksPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly TaskService _tasks;
    private readonly WeeklyChallengeService _challengeService;
    private readonly SequenceTaskService _sequenceTaskService;
    private readonly IdeasService? _ideasService;
    private readonly TaskMetricService _taskMetrics;
    private readonly TaskMetricScoringService _metricScoring;
    private readonly bool _isFocusMode;

    private VerticalStackLayout _chartContainer = null!;
    private VerticalStackLayout _commitmentsList = null!;
    private VerticalStackLayout _topCandidatesList = null!;
    private Label _progressLabel = null!;
    private Label _summaryLabel = null!;
    private Button _addCommitmentBtn = null!;
    private bool _topCandidatesExpanded;
    private DataGridView? _commitmentGrid;
    private DataGridView? _candidateGrid;
    private DataGridView.ViewState? _commitmentState;
    private DataGridView.ViewState? _candidateState;
    private TaskPriorityMetric? _activeMetric;
    private Dictionary<int, TaskMetricEstimate> _metricEstimates = new();
    private IReadOnlyDictionary<int, int> _metricRatings = new Dictionary<int, int>();

    public ChallengeTasksPage(
        AuthService auth,
        TaskService tasks,
        WeeklyChallengeService challengeService,
        SequenceTaskService sequenceTaskService,
        IdeasService? ideasService,
        bool isFocusMode)
    {
        _auth = auth;
        _tasks = tasks;
        _challengeService = challengeService;
        _sequenceTaskService = sequenceTaskService;
        _ideasService = ideasService;
        _taskMetrics = Application.Current?.Handler?.MauiContext?.Services.GetService<TaskMetricService>()
            ?? throw new InvalidOperationException("TaskMetricService not available");
        _metricScoring = Application.Current?.Handler?.MauiContext?.Services.GetService<TaskMetricScoringService>()
            ?? throw new InvalidOperationException("TaskMetricScoringService not available");
        _isFocusMode = isFocusMode;
        Title = isFocusMode ? "Focus Tasks" : "Free Tasks";

        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private void BuildUI()
    {
        var mainStack = new VerticalStackLayout { Padding = 20, Spacing = 12 };
        var accent = _isFocusMode ? ThemeKey.HighlightVioletText : ThemeKey.InfoText;
        var pale = _isFocusMode ? ThemeKey.HighlightViolet : ThemeKey.RowSelected;

        mainStack.Children.Add((new Label
        {
            Text = _isFocusMode ? "\U0001F3AF Focus Tasks" : "\U0001F30D Free Tasks",
            FontSize = 22,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, accent, ThemeKey.PageText1, classifyPageText: true));
        mainStack.Children.Add((new Label
        {
            Text = _isFocusMode
                ? "Tasks toward your weekly focus category."
                : "Tasks from any non-focus category.",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));

        _chartContainer = new VerticalStackLayout { Spacing = 4 };
        mainStack.Children.Add(_chartContainer);
        _summaryLabel = (new Label { FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true);
        mainStack.Children.Add(_summaryLabel);

        var editRow = new HorizontalStackLayout { Spacing = 8 };
        var editAllowanceButton = (new Button
        {
            Text = "\u270F Allowance",
            CornerRadius = 4,
            HeightRequest = 28,
            FontSize = 10,
            Padding = new Thickness(6, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightViolet).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
        editAllowanceButton.Clicked += async (_, _) => await EditAllowanceAsync();
        editRow.Children.Add(editAllowanceButton);

        var editStreakButton = (new Button
        {
            Text = "\u270F Streak",
            CornerRadius = 4,
            HeightRequest = 28,
            FontSize = 10,
            Padding = new Thickness(6, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightViolet).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
        editStreakButton.Clicked += async (_, _) => await EditStreakAsync();
        editRow.Children.Add(editStreakButton);
        mainStack.Children.Add(editRow);

        _progressLabel = (new Label
        {
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, accent, ThemeKey.PageText1, classifyPageText: true);
        mainStack.Children.Add(_progressLabel);
        _commitmentsList = new VerticalStackLayout { Spacing = 4 };
        mainStack.Children.Add(_commitmentsList);

        _addCommitmentBtn = (new Button
        {
            Text = _isFocusMode ? "+ Pick Focus Task" : "+ Pick Free Task",
            FontSize = 13,
            CornerRadius = 8,
            HeightRequest = 40
        }).ThemeColor(VisualElement.BackgroundColorProperty, pale).ThemeColor(Button.TextColorProperty, accent);
        _addCommitmentBtn.Clicked += async (_, _) => await AddCommitmentAsync();
        mainStack.Children.Add(_addCommitmentBtn);

        _topCandidatesList = new VerticalStackLayout { Spacing = 2 };
        mainStack.Children.Add(_topCandidatesList);

        var candidateButtons = new HorizontalStackLayout { Spacing = 8 };
        var addCandidate = (new Button
        {
            Text = "+ Top Candidate",
            FontSize = 11,
            CornerRadius = 4,
            HeightRequest = 28,
            Padding = new Thickness(8, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        addCandidate.Clicked += async (_, _) => await AddTopCandidateAsync();
        candidateButtons.Children.Add(addCandidate);

        var markExisting = (new Button
        {
            Text = "\u2B50 From Existing",
            FontSize = 11,
            CornerRadius = 4,
            HeightRequest = 28,
            Padding = new Thickness(8, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, pale).ThemeColor(Button.TextColorProperty, accent);
        markExisting.Clicked += async (_, _) => await MarkExistingAsTopCandidateAsync();
        candidateButtons.Children.Add(markExisting);
        mainStack.Children.Add(candidateButtons);

        if (_isFocusMode)
        {
            var consult = (new Button
            {
                Text = "Consult LLM",
                FontSize = 11,
                CornerRadius = 4,
                HeightRequest = 28
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightViolet).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
            consult.Clicked += async (_, _) => await ConsultLlmAsync();
            mainStack.Children.Add(consult);
        }

        var rootGrid = new Grid();
        rootGrid.Children.Add(new ScrollView { Content = mainStack });
        Content = rootGrid;
    }

    private async Task EditAllowanceAsync()
    {
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null) return;

        string? input = await DisplayPromptAsync(
            "Edit Allowance",
            $"Current: {challenge.CurrentAllowance}\nNew value:",
            "Save",
            "Cancel",
            initialValue: challenge.CurrentAllowance.ToString(),
            maxLength: 3,
            keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(input) || !int.TryParse(input, out int newValue)) return;
        newValue = Math.Max(1, newValue);

        string? reason = await DisplayPromptAsync(
            "Reason (optional)",
            "Why are you changing the allowance?",
            "Save",
            "Skip",
            maxLength: 200);

        int oldValue = challenge.CurrentAllowance;
        challenge.CurrentAllowance = newValue;
        await _challengeService.UpdateChallengeAsync(challenge);
        await _challengeService.LogManualEditAsync(
            challenge.Id,
            "Allowance",
            oldValue,
            newValue,
            reason?.Trim() ?? "");
        await RefreshAsync();
    }

    private async Task EditStreakAsync()
    {
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null) return;

        string? input = await DisplayPromptAsync(
            "Edit Streak",
            $"Current: {challenge.SuccessStreak}\nNew value:",
            "Save",
            "Cancel",
            initialValue: challenge.SuccessStreak.ToString(),
            maxLength: 3,
            keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(input) || !int.TryParse(input, out int newValue)) return;
        newValue = Math.Max(0, newValue);

        string? reason = await DisplayPromptAsync(
            "Reason (optional)",
            "Why are you changing the streak?",
            "Save",
            "Skip",
            maxLength: 200);

        int oldValue = challenge.SuccessStreak;
        challenge.SuccessStreak = newValue;
        await _challengeService.UpdateChallengeAsync(challenge);
        await _challengeService.LogManualEditAsync(
            challenge.Id,
            "Streak",
            oldValue,
            newValue,
            reason?.Trim() ?? "");
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null)
        {
            _progressLabel.Text = "No active challenge. Start one from the Tasks page.";
            _summaryLabel.Text = "";
            _commitmentState = _commitmentGrid?.CaptureViewState();
            _candidateState = _candidateGrid?.CaptureViewState();
            _commitmentsList.Children.Clear();
            _topCandidatesList.Children.Clear();
            _addCommitmentBtn.IsVisible = false;
            return;
        }

        var commitments = await _challengeService.GetCurrentWeekCommitmentsAsync(challenge.Id);
        var relevant = commitments.Where(c => c.IsFocusTask == _isFocusMode).ToList();
        var (focusTarget, freeTarget) = WeeklyChallengeService.CalculateTaskSplit(
            challenge.CurrentAllowance, challenge.FreeTaskRatio);
        int target = _isFocusMode ? focusTarget : freeTarget;
        int completed = relevant.Count(c => c.IsCompleted);

        _summaryLabel.Text = $"Allowance: {challenge.CurrentAllowance}/wk \u2022 Ratio: 1 free per {challenge.FreeTaskRatio} \u2022 Streak: {challenge.SuccessStreak} weeks";
        _progressLabel.Text = _isFocusMode
            ? $"Focus: {completed}/{target} ({challenge.FocusCategory})"
            : target > 0 ? $"Free: {completed}/{target}" : "Free Tasks: unlocks at allowance 3";

        var taskLookup = (await _tasks.GetActiveTasksAsync(_auth.CurrentUsername))
            .Concat(await _tasks.GetCompletedTasksAsync(_auth.CurrentUsername))
            .GroupBy(t => t.Id)
            .ToDictionary(g => g.Key, g => g.First());
        await RefreshMetricContextAsync();

        _commitmentState = _commitmentGrid?.CaptureViewState();
        _commitmentsList.Children.Clear();
        if (relevant.Count > 0)
        {
            string expectedHeader = MetricHeader("Expected");
            string priorityHeader = MetricHeader("Metric Priority");
            var headers = new List<string> { "Done", "Priority", expectedHeader, priorityHeader, "Title", "Category", "Actions" };
            var rows = relevant.Select(commitment =>
            {
                taskLookup.TryGetValue(commitment.TaskId, out var task);
                return new List<string>
                {
                    commitment.IsCompleted ? "\u2611" : "\u2610",
                    PriorityDot(task?.Priority ?? 2),
                    FormatExpected(task),
                    FormatMetricPriority(task),
                    task?.Title ?? $"Task #{commitment.TaskId}",
                    task?.Category ?? "",
                    "\u2716"
                };
            }).ToList();

            var commitmentGrid = DataGridView.Create(headers, rows)
                .WithHeaderStyle(AppColors.Get(ThemeKey.HighlightIndigoText), AppColors.Get(ThemeKey.ButtonPrimaryText))
                .WithHeaderTextProvider(index => headers[index])
                .WithAlternateRowColor(AppColors.Get(ThemeKey.HighlightViolet))
                .WithColumnWidths(60, 220)
                .WithCellPadding(6)
                .WithFontSize(12, 12)
                .WithFullRows(rows)
                .WithIdColumn("Done")
                .WithSortableNumberColumn("Done", index => relevant[index].IsCompleted ? 1 : 0)
                .WithSortableNumberColumn("Priority", index =>
                    taskLookup.TryGetValue(relevant[index].TaskId, out var task) ? task.Priority : null)
                .WithSortableNumberColumn(expectedHeader, index =>
                    taskLookup.TryGetValue(relevant[index].TaskId, out var task) ? GetExpectedChange(task) : null)
                .WithSortableNumberColumn(priorityHeader, index =>
                    taskLookup.TryGetValue(relevant[index].TaskId, out var task) ? GetMetricPriority(task) : null)
                .WithSortableTextColumn("Title", index =>
                    taskLookup.TryGetValue(relevant[index].TaskId, out var task) ? task.Title : null)
                .WithSortableTextColumn("Category", index =>
                    taskLookup.TryGetValue(relevant[index].TaskId, out var task) ? task.Category : null)
                .OnCellTapped(async (_, e) =>
                {
                    if (e.OriginalRowIndex < 0 || e.OriginalRowIndex >= relevant.Count) return;
                    var commitment = relevant[e.OriginalRowIndex];

                    if (e.ColumnIndex == 0 && !commitment.IsCompleted)
                    {
                        if (taskLookup.TryGetValue(commitment.TaskId, out var task))
                            await _tasks.CompleteTaskAsync(task);
                        await _challengeService.MarkCommitmentCompletedAsync(commitment.TaskId);
                        await RefreshAsync();
                    }
                    else if (e.ColumnIndex == 6)
                    {
                        bool confirm = await DisplayAlert("Remove?", "Remove this commitment?", "Remove", "Cancel");
                        if (!confirm) return;
                        await _challengeService.RemoveCommitmentAsync(commitment.Id);
                        await RefreshAsync();
                    }
                })
                .WithUpdateCallback((_, _, _) => Task.FromResult(false))
                .Build();

            if (_commitmentState.HasValue) commitmentGrid.RestoreViewState(_commitmentState.Value);
            _commitmentGrid = commitmentGrid;
            commitmentGrid.ToolbarView.HorizontalOptions = LayoutOptions.Fill;
            commitmentGrid.GridView.HorizontalOptions = LayoutOptions.Fill;
            _commitmentsList.Children.Add(commitmentGrid.ToolbarView);
            _commitmentsList.Children.Add(commitmentGrid.GridView);
        }

        _addCommitmentBtn.IsVisible = target > relevant.Count;
        _addCommitmentBtn.IsEnabled = _addCommitmentBtn.IsVisible;
        await RefreshTopCandidatesAsync(challenge, commitments.Select(c => c.TaskId).ToHashSet());

        if (_isFocusMode) await RefreshChartAsync();
        else _chartContainer.IsVisible = false;
    }

    private async Task RefreshMetricContextAsync()
    {
        int rememberedMetricId = Preferences.Default.Get(
            $"tasks_active_metric_{_auth.CurrentUsername}",
            0);
        _activeMetric = (await _taskMetrics.GetMetricsAsync(_auth.CurrentUsername, activeOnly: true))
            .FirstOrDefault(metric => metric.Id == rememberedMetricId);
        _metricEstimates = _activeMetric == null
            ? new Dictionary<int, TaskMetricEstimate>()
            : await _taskMetrics.GetEstimatesAsync(_auth.CurrentUsername, _activeMetric.Id);
        _metricRatings = _activeMetric == null
            ? new Dictionary<int, int>()
            : _metricScoring.CalculatePriorityRatings(_activeMetric, _metricEstimates.Values);
    }

    private string MetricHeader(string name) => _activeMetric == null
        ? $"{name} (Select a metric on Tasks)"
        : name;

    private double? GetExpectedChange(TaskItem? task)
    {
        if (task == null || _activeMetric == null ||
            !TaskMetricService.AppliesTo(_activeMetric, task) ||
            !_metricEstimates.TryGetValue(task.Id, out var estimate)) return null;
        return _metricScoring.CalculateExpectedChange(estimate);
    }

    private int? GetMetricPriority(TaskItem? task)
    {
        if (task == null || _activeMetric == null ||
            !TaskMetricService.AppliesTo(_activeMetric, task)) return null;
        return _metricRatings.TryGetValue(task.Id, out int rating) ? rating : null;
    }

    private string FormatExpected(TaskItem? task)
    {
        double? expected = GetExpectedChange(task);
        if (!expected.HasValue || _activeMetric == null) return "";
        string number = expected.Value.ToString("0.####", CultureInfo.InvariantCulture);
        return $"{(expected.Value >= 0 ? "+" : "")}{number} {_activeMetric.Unit}";
    }

    private string FormatMetricPriority(TaskItem? task) =>
        GetMetricPriority(task)?.ToString(CultureInfo.InvariantCulture) ?? "";

    private async Task RefreshTopCandidatesAsync(WeeklyChallenge challenge, HashSet<int> committedIds)
    {
        _candidateState = _candidateGrid?.CaptureViewState();
        _topCandidatesList.Children.Clear();
        var candidates = (await _tasks.GetActiveTasksAsync(_auth.CurrentUsername))
            .Where(t => t.IsTopCandidate && !t.IsCompleted && !committedIds.Contains(t.Id) &&
                (_isFocusMode
                    ? string.Equals(t.Category, challenge.FocusCategory, StringComparison.OrdinalIgnoreCase)
                    : !string.Equals(t.Category, challenge.FocusCategory, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (candidates.Count == 0) return;

        var header = (new Label
        {
            Text = _topCandidatesExpanded
                ? $"\u25BC \u2B50 Top Candidates ({candidates.Count})"
                : $"\u25B6 \u2B50 Top Candidates ({candidates.Count})",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText3, classifyPageText: true);
        var headerTap = new TapGestureRecognizer();
        headerTap.Tapped += async (_, _) =>
        {
            _topCandidatesExpanded = !_topCandidatesExpanded;
            await RefreshAsync();
        };
        header.GestureRecognizers.Add(headerTap);
        _topCandidatesList.Children.Add(header);
        if (!_topCandidatesExpanded) return;

        string expectedHeader = MetricHeader("Expected");
        string priorityHeader = MetricHeader("Metric Priority");
        var headers = new List<string> { "Id", "Priority", expectedHeader, priorityHeader, "Title", "Category", "Remove", "Done", "Seq" };
        var sortedCandidates = candidates
            .OrderByDescending(task => task.Priority)
            .ThenBy(task => task.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var rows = sortedCandidates.Select(task => new List<string>
            {
                task.Id.ToString(),
                task.Priority.ToString(),
                FormatExpected(task),
                FormatMetricPriority(task),
                task.Title,
                task.Category,
                "\u2B50",
                "\u2713",
                "\u2192"
            }).ToList();

        var candidatesGrid = DataGridView.Create(headers, rows)
                .WithHeaderStyle(AppColors.Get(ThemeKey.HighlightIndigoText), AppColors.Get(ThemeKey.ButtonPrimaryText))
                .WithHeaderTextProvider(index => headers[index])
                .WithAlternateRowColor(AppColors.Get(ThemeKey.HighlightViolet))
                .WithColumnWidths(1, 220)
                .WithCellPadding(6)
                .WithFontSize(12, 12)
                .WithFullRows(rows)
                .WithIdColumn("Id")
                .WithSortableNumberColumn("Id", index => sortedCandidates[index].Id)
                .WithSortableNumberColumn("Priority", index => sortedCandidates[index].Priority)
                .WithSortableNumberColumn(expectedHeader, index => GetExpectedChange(sortedCandidates[index]))
                .WithSortableNumberColumn(priorityHeader, index => GetMetricPriority(sortedCandidates[index]))
                .WithSortableTextColumn("Title", index => sortedCandidates[index].Title)
                .WithSortableTextColumn("Category", index => sortedCandidates[index].Category)
                .OnCellTapped(async (_, e) =>
                {
                    if ((e.ColumnIndex != 6 && e.ColumnIndex != 7 && e.ColumnIndex != 8) ||
                        e.OriginalRowIndex < 0 || e.OriginalRowIndex >= sortedCandidates.Count) return;
                    var task = sortedCandidates[e.OriginalRowIndex];
                    if (e.ColumnIndex == 6)
                    {
                        task.IsTopCandidate = false;
                        await _tasks.UpdateTaskAsync(task);
                    }
                    else
                    {
                        if (e.ColumnIndex == 7)
                        {
                            await _tasks.CompleteTaskAsync(task);
                        }
                        else
                        {
                            var groups = await _sequenceTaskService.GetActiveGroupsAsync();
                            if (groups.Count == 0)
                            {
                                await DisplayAlert("Sequence Tasks", "No active sequence groups. Create one in Sequence Tasks first.", "OK");
                                return;
                            }

                            SequenceTaskGroup? group;
                            if (groups.Count == 1)
                            {
                                group = groups[0];
                            }
                            else
                            {
                                var selectedName = await DisplayActionSheet(
                                    "Select Sequence Group",
                                    "Cancel",
                                    null,
                                    groups.Select(g => g.Name).ToArray());
                                if (string.IsNullOrWhiteSpace(selectedName) || selectedName == "Cancel") return;
                                group = groups.FirstOrDefault(g => g.Name == selectedName);
                            }

                            if (group == null) return;
                            await _sequenceTaskService.AddTaskItemAsync(
                                group.Id, task.Id);
                            await DisplayAlert("Sequence Tasks", $"Added to {group.Name}", "OK");
                        }
                    }
                    await RefreshAsync();
                })
                .WithUpdateCallback(async (idValue, columnName, newValue) =>
                {
                    if (!string.Equals(columnName, "Priority", StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (!int.TryParse(idValue, out var taskId))
                        return false;
                    if (!int.TryParse(newValue, out var newPriority))
                        return false;

                    var task = sortedCandidates.FirstOrDefault(t => t.Id == taskId);
                    if (task == null) return false;
                    task.Priority = newPriority;
                    await _tasks.UpdateTaskAsync(task);
                    await RefreshAsync();
                    return true;
                })
                .Build();
        if (_candidateState.HasValue) candidatesGrid.RestoreViewState(_candidateState.Value);
        _candidateGrid = candidatesGrid;
        candidatesGrid.ToolbarView.HorizontalOptions = LayoutOptions.Fill;
        candidatesGrid.GridView.HorizontalOptions = LayoutOptions.Fill;
        _topCandidatesList.Children.Add(candidatesGrid.ToolbarView);
        _topCandidatesList.Children.Add(candidatesGrid.GridView);
    }

    private async Task AddCommitmentAsync()
    {
        if (DateTime.Today.DayOfWeek == DayOfWeek.Saturday)
        {
            await DisplayAlert("Deadline Passed", "You can designate tasks again starting Sunday.", "OK");
            return;
        }
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null) return;
        var available = _isFocusMode
            ? await _challengeService.GetAvailableFocusTasksAsync(_auth.CurrentUsername, challenge.FocusCategory)
            : await _challengeService.GetAvailableNonFocusTasksAsync(_auth.CurrentUsername, challenge.FocusCategory);
        if (available.Count == 0)
        {
            await DisplayAlert("No Tasks", "No available tasks for this section.", "OK");
            return;
        }
        var selected = await ShowTaskPickerAsync(available, _isFocusMode ? challenge.FocusCategory : "Non-focus");
        if (selected == null) return;
        await _challengeService.AddCommitmentAsync(challenge.Id, selected.Id, _isFocusMode);
        await RefreshAsync();
    }

    private async Task AddTopCandidateAsync()
    {
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null) return;

        string? fixedCategory = _isFocusMode ? challenge.FocusCategory : null;
        var newTask = await TaskCreationHelper.ShowCreateTaskAsync(
            this, _auth, _tasks, _ideasService,
            fixedCategory: fixedCategory,
            markAsTopCandidate: true,
            excludedCategory: _isFocusMode ? null : challenge.FocusCategory);

        if (newTask != null)
            await RefreshAsync();
    }

    private async Task MarkExistingAsTopCandidateAsync()
    {
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null) return;
        var tasks = (await _tasks.GetActiveTasksAsync(_auth.CurrentUsername))
            .Where(t => !t.IsTopCandidate && (_isFocusMode
                ? string.Equals(t.Category, challenge.FocusCategory, StringComparison.OrdinalIgnoreCase)
                : !string.Equals(t.Category, challenge.FocusCategory, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (tasks.Count == 0)
        {
            await DisplayAlert("No Tasks", "No available tasks to mark.", "OK");
            return;
        }
        var selected = await ShowTaskPickerAsync(tasks, _isFocusMode ? challenge.FocusCategory : "Non-focus");
        if (selected == null) return;
        selected.IsTopCandidate = true;
        await _tasks.UpdateTaskAsync(selected);
        await RefreshAsync();
    }

    private async Task ConsultLlmAsync()
    {
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null) return;
        var tasks = await _challengeService.GetAvailableFocusTasksAsync(_auth.CurrentUsername, challenge.FocusCategory);
        if (tasks.Count == 0)
        {
            await DisplayAlert("No Tasks", "No focus tasks to prioritize.", "OK");
            return;
        }
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Prioritize these weekly focus tasks.");
        sb.AppendLine($"FOCUS CATEGORY: {challenge.FocusCategory}");
        sb.AppendLine("ID|TITLE|PRIORITY|BRIEF|NOTES");
        foreach (var task in tasks)
        {
            string title = task.Title.ReplaceLineEndings(" ").Replace('|', '/');
            string brief = (task.Brief ?? "").ReplaceLineEndings(" ").Replace('|', '/');
            string notes = (task.Notes ?? "").ReplaceLineEndings(" ").Replace('|', '/');
            sb.AppendLine($"{task.Id}|{title}|{task.Priority}|{brief}|{notes}");
        }
        sb.AppendLine("Return ID|PRIORITY|PICK_THIS_WEEK|REASON, one task per line.");
        await Clipboard.SetTextAsync(sb.ToString());
        await DisplayAlert("Prompt Copied", $"Exported {tasks.Count} tasks. Paste into your LLM.", "OK");
    }

    private async Task<TaskItem?> ShowTaskPickerAsync(List<TaskItem> tasks, string categoryLabel)
    {
        var tcs = new TaskCompletionSource<TaskItem?>();
        var overlay = (new Grid { }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        var list = new VerticalStackLayout { Padding = 8, Spacing = 4 };
        var search = new Entry { Placeholder = "Search tasks...", Margin = new Thickness(12, 8, 12, 0) };
        void Rebuild(string query)
        {
            list.Children.Clear();
            var shown = tasks.Where(t => string.IsNullOrWhiteSpace(query) ||
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (t.Notes ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t => t.IsTopCandidate).ThenBy(t => t.Priority).ThenBy(t => t.Title).ToList();
            foreach (var task in shown) list.Children.Add(BuildPickerCard(task, overlay, tcs));
            if (shown.Count == 0) list.Children.Add((new Label { Text = "No tasks match your search." }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2, classifyPageText: true));
        }
        search.TextChanged += (_, e) => Rebuild(e.NewTextValue ?? "");
        var cancel = (new Button { Text = "Cancel", BackgroundColor = Colors.Transparent }).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
        cancel.Clicked += (_, _) =>
        {
            if (Content is Grid rootGrid)
                rootGrid.Children.Remove(overlay);
            tcs.TrySetResult(null);
        };
        var stack = new VerticalStackLayout
        {
            Children =
            {
                (new Label { Text = $"Pick Task — {categoryLabel}", FontSize = 18, FontAttributes = FontAttributes.Bold, Padding = 16 }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightVioletText),
                search,
                new ScrollView { MaximumHeightRequest = 400, Content = list },
                cancel
            }
        };
        overlay.Children.Add((new Frame
        {
            Padding = 0, CornerRadius = 12,             MaximumWidthRequest = 480, MaximumHeightRequest = 600,
            HorizontalOptions = LayoutOptions.Fill, VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(16, 0), Content = stack
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));
        if (Content is Grid rootGrid)
            rootGrid.Children.Add(overlay);
        Rebuild("");
        return await tcs.Task;
    }

    private Frame BuildPickerCard(TaskItem task, Grid overlay, TaskCompletionSource<TaskItem?> tcs)
    {
        var frame = (new Frame
        {
            Padding = 12, CornerRadius = 8, HasShadow = false,
            Content = (new Label
            {
                Text = $"{PriorityDot(task.Priority)} {(task.IsTopCandidate ? "\u2B50 " : "")}{task.Title}",
                FontSize = 14, LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true)
        }).ThemeColor(VisualElement.BackgroundColorProperty, task.IsTopCandidate ? ThemeKey.WarningBackground : ThemeKey.SecondarySurface).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, task.IsTopCandidate ? ThemeKey.WarningText : (ThemeKey?)null);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (Content is Grid rootGrid)
                rootGrid.Children.Remove(overlay);
            tcs.TrySetResult(task);
        };
        frame.GestureRecognizers.Add(tap);
        return frame;
    }

    private async Task RefreshChartAsync()
    {
        _chartContainer.IsVisible = true;
        _chartContainer.Children.Clear();
        _chartContainer.Children.Add((new Label
        {
            Text = "Focus Allowance History", FontSize = 14,
            FontAttributes = FontAttributes.Bold         }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText1, classifyPageText: true));
        var history = await _challengeService.GetChallengeHistoryAsync(_auth.CurrentUsername, 12);
        if (history.Count == 0)
        {
            _chartContainer.Children.Add((new Label { Text = "No challenge history yet.", FontSize = 12, FontAttributes = FontAttributes.Italic }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true));
            return;
        }
        history.Reverse();
        int max = Math.Max(1, history.Max(c => c.CurrentAllowance));
        var grid = new Grid { ColumnSpacing = 4, RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        for (int i = 0; i < history.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var challenge = history[i];
            var barStack = new VerticalStackLayout { VerticalOptions = LayoutOptions.End, HorizontalOptions = LayoutOptions.Center };
            barStack.Children.Add(new Label { Text = challenge.CurrentAllowance.ToString(), FontSize = 9, HorizontalTextAlignment = TextAlignment.Center });
            barStack.Children.Add((new BoxView { HeightRequest = Math.Max(8, challenge.CurrentAllowance / (double)max * 80), WidthRequest = 20, CornerRadius = 4 }).ThemeColor(BoxView.ColorProperty, ThemeKey.HighlightVioletText));
            grid.Add(barStack, i, 0);
            grid.Add((new Label { Text = challenge.StartedAt.ToString("M/d"), FontSize = 8, HorizontalTextAlignment = TextAlignment.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true), i, 1);
        }
        _chartContainer.Children.Add((new Frame { Padding = 12, CornerRadius = 10, BorderColor = Colors.Transparent, HasShadow = false, Content = grid }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface));
    }

    private static string PriorityDot(int priority) => priority switch
    {
        1 => "\U0001F534",
        3 => "\U0001F7E2",
        _ => "\U0001F7E1"
    };
}
