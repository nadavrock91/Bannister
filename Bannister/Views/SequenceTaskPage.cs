using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class SequenceTaskPage : Bannister.Views.ModeThemedPage
{
    private const string TutorialTemplate =
        "I just completed the following development task:\n\n{task}\n\n" +
        "Please evaluate whether this warrants creating a video tutorial. " +
        "Consider: is there a substantial new feature a user would need guidance on? " +
        "Return your verdict and reasoning.";
    private readonly SequenceTaskService _service;
    private readonly AuthService _auth;
    private readonly PrivacyModeService _privacyMode;
    private readonly TaskService _tasks;
    private readonly IdeasService? _ideasService;
    private readonly VerticalStackLayout _content;
    private SequenceTaskGroup? _openGroup;
    private Entry _nameEntry = null!;
    private Editor _templateEditor = null!;
    private Editor _tasksEditor = null!;
    private Entry _capEntry = null!;
    private bool _busy;
    private readonly HashSet<int> _selectedTaskIds = new();
    private Button? _doneSelectedButton;
    private Grid _root = null!;
    private bool _sortTopCandidatesByDate;
    private bool _topCandidatesExpanded;

    public SequenceTaskPage(SequenceTaskService service, AuthService auth,
        TaskService tasks, IdeasService? ideasService)
    {
        _service = service; _auth = auth; _tasks = tasks; _ideasService = ideasService;
        _privacyMode = Application.Current?.Handler?.MauiContext?.Services
            .GetService<PrivacyModeService>()
            ?? throw new InvalidOperationException("PrivacyModeService not available");
        Title = "Sequence Tasks";
        _content = new VerticalStackLayout { Padding = new Thickness(16, 16, 16, 32), Spacing = 12 };
        _root = new Grid();
        _root.Children.Add(new ScrollView { Content = _content });
        Content = _root;
    }

    protected override async void OnAppearing()
    { base.OnAppearing(); await RefreshAsync(); }

    private bool IsPublicMode() =>
        _privacyMode.GetDisplayMode(_auth.CurrentUsername)
            == ActivityDisplayMode.PublicOnly;

    private static string FormatTaskForPrompt(TaskItem task)
    {
        string title = task.Title.ReplaceLineEndings(" ").Trim();
        string brief = (task.Brief ?? "").ReplaceLineEndings("\n").Trim();
        return brief.Length == 0 ? title : $"{title}\nBrief: {brief}";
    }

    private View BuildTaskContext(TaskItem task, string title, ThemeKey titleColor)
    {
        var content = new VerticalStackLayout { Spacing = 2 };
        content.Children.Add((new Label
        {
            Text = title,
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, titleColor, ThemeKey.PageText2));

        if (!string.IsNullOrWhiteSpace(task.Brief) && !(IsPublicMode() && task.IsPrivate))
        {
            var brief = (new Label
            {
                Text = task.Brief.ReplaceLineEndings("\n").Trim(),
                FontSize = 11,
                MaxLines = 1,
                LineBreakMode = LineBreakMode.TailTruncation
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);
            var expand = new TapGestureRecognizer();
            expand.Tapped += (_, _) =>
            {
                bool isExpanded = brief.MaxLines == 0;
                brief.MaxLines = isExpanded ? 1 : 0;
                brief.LineBreakMode = isExpanded
                    ? LineBreakMode.TailTruncation
                    : LineBreakMode.WordWrap;
            };
            brief.GestureRecognizers.Add(expand);
            content.Children.Add(brief);
        }
        return content;
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        await _service.InitAsync();
        _content.Children.Clear();
        _content.Children.Add((new Label { Text = "Sequence Tasks", FontSize = 24, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        if (_openGroup != null)
        {
            var current = (await _service.GetAllGroupsAsync()).FirstOrDefault(g => g.Id == _openGroup.Id && !g.IsArchived);
            if (current != null) { _openGroup = current; _content.Children.Add(await BuildOpenGroupAsync(current)); return; }
            _openGroup = null;
        }
        _content.Children.Add((new Label { Text = "Active Groups", FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        foreach (var group in await _service.GetActiveGroupsAsync()) _content.Children.Add(await BuildGroupCardAsync(group));
        _content.Children.Add(BuildCreateForm());
    }

    private async Task<Dictionary<int, TaskItem>> LoadLinkedTasksAsync(IEnumerable<SequenceTaskItem> links)
    {
        var active = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
        var completed = await _tasks.GetCompletedTasksAsync(_auth.CurrentUsername);
        var wanted = links.Select(l => l.TaskItemId).ToHashSet();
        return active.Concat(completed).Where(t => wanted.Contains(t.Id)).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
    }

    private async Task<View> BuildGroupCardAsync(SequenceTaskGroup group)
    {
        var links = await _service.GetLinksAsync(group.Id);
        var tasks = await LoadLinkedTasksAsync(links);
        var body = new VerticalStackLayout { Spacing = 6 };
        body.Children.Add((new Label { Text = group.Name, FontSize = 16, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        body.Children.Add((new Label { Text = $"{links.Count} task{(links.Count == 1 ? "" : "s")} · {tasks.Values.Count(t => t.IsCompleted)} completed", FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        var open = MakeButton("Open", ThemeKey.InfoBackground, ThemeKey.InfoText);
        open.Clicked += async (_, _) => { _openGroup = group; await RefreshAsync(); };
        body.Children.Add(open);
        var card = Card(body);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => { _openGroup = group; await RefreshAsync(); };
        card.GestureRecognizers.Add(tap);
        return card;
    }

    private async Task<TaskItem?> ChooseExistingTaskAsync(List<TaskItem> allTasks)
    {
        if (allTasks.Count == 0)
        {
            await DisplayAlert("No Tasks", "No active tasks found.", "OK");
            return null;
        }

        var completion = new TaskCompletionSource<TaskItem?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlay = (new Grid
        {
            Margin = new Thickness(-20),
            ZIndex = 100
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        Grid.SetRow(overlay, 0);
        Grid.SetRowSpan(overlay, 4);

        void Complete(TaskItem? selected)
        {
            _root.Children.Remove(overlay);
            completion.TrySetResult(selected);
        }

        var filtered = allTasks.ToList();
        filtered = filtered.OrderByDescending(t => t.CreatedAt).ToList();

        var items = new VerticalStackLayout
        {
            Padding = new Thickness(12, 8),
            Spacing = 6
        };

        // Collect distinct categories in the order they first appear after sorting
        var allCategories = filtered
            .Select(t => t.Category ?? "")
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct()
            .ToList();

        string selectedCategory = "";  // "" means All

        var searchEntry = (new Entry
        {
            Placeholder = "Search tasks…",
            Margin = new Thickness(0, 0, 0, 8)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText).ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

        void RebuildButtons(string query)
        {
            items.Children.Clear();
            var matches = filtered
                .Where(t =>
                    (string.IsNullOrWhiteSpace(selectedCategory) ||
                     string.Equals(t.Category ?? "", selectedCategory, StringComparison.OrdinalIgnoreCase)) &&
                    (string.IsNullOrWhiteSpace(query) ||
                     t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     (t.Category ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (matches.Count == 0)
            {
                items.Children.Add((new Label
                {
                    Text = "No results",
                    FontSize = 13,
                    Margin = new Thickness(4, 8)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
                return;
            }

            foreach (var task in matches)
            {
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = new GridLength(80) }
                    },
                    Margin = new Thickness(0, 2)
                };

                var btn = (new Button
                {
                    Text = $"{task.Title}  [{task.Category}]",
                    FontSize = 13,
                    CornerRadius = 7,
                    Padding = new Thickness(12, 8),
                    HorizontalOptions = LayoutOptions.Fill,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground);
                btn.Clicked += (_, _) => Complete(task);

                var dateLabel = (new Label
                {
                    Text = task.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy"),
                    FontSize = 10,
                    VerticalOptions = LayoutOptions.Center,
                    Margin = new Thickness(6, 0, 4, 0)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);

                Grid.SetColumn(btn, 0);
                Grid.SetColumn(dateLabel, 1);
                row.Children.Add(btn);
                row.Children.Add(dateLabel);
                items.Children.Add(row);
            }
        }

        var categoryPicker = (new Picker
        {
            Title = "All Categories",
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 6)
        }).ThemeColor(Picker.TextColorProperty, ThemeKey.InputText).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        categoryPicker.Items.Add("All");
        foreach (var cat in allCategories)
            categoryPicker.Items.Add(cat);
        categoryPicker.SelectedIndex = 0;
        categoryPicker.SelectedIndexChanged += (_, _) =>
        {
            selectedCategory = categoryPicker.SelectedIndex <= 0 ? "" : allCategories[categoryPicker.SelectedIndex - 1];
            RebuildButtons(searchEntry.Text ?? "");
        };

        searchEntry.TextChanged += (_, e) => RebuildButtons(e.NewTextValue ?? "");

        RebuildButtons("");

        var cancel = (new Button
        {
            Text = "Cancel",
            FontSize = 14,
            CornerRadius = 7,
            Padding = new Thickness(12, 8),
            HorizontalOptions = LayoutOptions.Fill
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground);
        cancel.Clicked += (_, _) => Complete(null);

        var cardContent = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label
                {
                    Text = "Add Existing Task",
                    FontSize = 18,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                categoryPicker,
                searchEntry,
                new ScrollView
                {
                    MaximumHeightRequest = 340,
                    Content = items
                },
                cancel
            }
        };

        overlay.Children.Add((new Frame
        {
            Content = cardContent,
            Padding = 18,
            CornerRadius = 12,
            MaximumWidthRequest = 520,
            MaximumHeightRequest = 600,
            Margin = new Thickness(20),
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            HasShadow = true
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));

        _root.Children.Add(overlay);
        return await completion.Task;
    }

    private async Task<View> BuildOpenGroupAsync(SequenceTaskGroup group)
    {
        var links = await _service.GetLinksAsync(group.Id);
        var tasks = await LoadLinkedTasksAsync(links);
        async Task<bool> IsCapReachedAsync(TaskItem? task = null)
        {
            if (group.TaskCap <= 0) return false;
            var currentLinks = await _service.GetLinksAsync(group.Id);
            var allActive = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
            var incompleteCount = currentLinks.Count(l =>
                !l.IsPendingTest &&
                allActive.Any(t => t.Id == l.TaskItemId && !t.IsCompleted));
            if (incompleteCount < group.TaskCap) return false;

            if (task != null)
            {
                bool addToTopCandidates = await DisplayAlert(
                    "Cap Reached",
                    $"This group has a cap of {group.TaskCap} incomplete tasks.\n\nAdd \"{task.Title}\" to Top Candidates instead so you can add it later?",
                    "Add to Top Candidates", "Cancel");
                if (addToTopCandidates)
                {
                    await _service.AddCandidateAsync(group.Id, task.Id);
                    await DisplayAlert("Added to Top Candidates", $"\"{task.Title}\" will appear in the Top Candidates section below.", "OK");
                }
            }
            else
            {
                await DisplayAlert("Cap Reached",
                    $"This group has a cap of {group.TaskCap} incomplete tasks. Complete or remove a task to make room.",
                    "OK");
            }
            return true;
        }
        var body = new VerticalStackLayout { Spacing = 10 };
        var headingRow = new HorizontalStackLayout { Spacing = 8 };
        headingRow.Children.Add((new Label { Text = group.Name, FontSize = 22, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        var editTemplate = MakeButton("Edit Template", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        headingRow.Children.Add(editTemplate);
        var editCap = MakeButton(group.TaskCap > 0 ? $"Cap: {group.TaskCap}" : "Set Cap", ThemeKey.WarningBackground, ThemeKey.WarningText);
        var capPanel = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        var capEditEntry = (new Entry
        {
            Text = group.TaskCap > 0 ? group.TaskCap.ToString() : "",
            Placeholder = "Task cap (0 = no cap)",
            Keyboard = Keyboard.Numeric
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        var saveCap = MakeButton("Save Cap", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        saveCap.Clicked += async (_, _) =>
        {
            int newCap = int.TryParse(capEditEntry.Text, out var c) ? c : 0;
            group.TaskCap = newCap;
            await _service.SaveGroupAsync(group);
            capPanel.IsVisible = false;
            await RefreshAsync();
        };
        capPanel.Children.Add(capEditEntry);
        capPanel.Children.Add(saveCap);
        editCap.Clicked += (_, _) => capPanel.IsVisible = !capPanel.IsVisible;
        headingRow.Children.Add(editCap);
        body.Children.Add(headingRow);
        var dataPoints = MakeButton("Data points", ThemeKey.InfoBackground, ThemeKey.InfoText);
        dataPoints.Clicked += async (_, _) => await ShowDataPointsAsync(group);
        var exportIdeas = MakeButton("Export for task ideas", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        exportIdeas.Clicked += async (_, _) => await ExportTaskIdeasAsync(group);
        var importIdeas = MakeButton("Import task ideas", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        importIdeas.Clicked += async (_, _) => await ImportTaskIdeasAsync(group);
        body.Children.Add(new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { dataPoints, exportIdeas, importIdeas }
        });
        var templatePanel = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        var templateEditor = (new Editor { Text = group.ExportPromptTemplate, HeightRequest = 140, AutoSize = EditorAutoSizeOption.Disabled }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        var saveTemplate = MakeButton("Save Template", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        saveTemplate.Clicked += async (_, _) =>
        {
            await _service.UpdateGroupTemplateAsync(group.Id, templateEditor.Text ?? "");
            templatePanel.IsVisible = false;
            await RefreshAsync();
        };
        templatePanel.Children.Add(templateEditor);
        templatePanel.Children.Add(saveTemplate);
        editTemplate.Clicked += (_, _) => templatePanel.IsVisible = !templatePanel.IsVisible;
        body.Children.Add(templatePanel);
        body.Children.Add(capPanel);

        body.Children.Add((new Label { Text = $"{tasks.Values.Count(t => t.IsCompleted)} of {links.Count} completed", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        var selectionActions = new HorizontalStackLayout { Spacing = 6 };
        var selectAll = MakeButton("Select All", ThemeKey.InfoBackground, ThemeKey.InfoText);
        selectAll.Clicked += async (_, _) =>
        {
            foreach (var link in links)
                if (tasks.TryGetValue(link.TaskItemId, out var task) && !task.IsCompleted && !link.IsPendingTest)
                    _selectedTaskIds.Add(task.Id);
            await RefreshAsync();
        };
        _doneSelectedButton = MakeButton($"Done Selected ({_selectedTaskIds.Count})", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        _doneSelectedButton.IsEnabled = _selectedTaskIds.Count > 0;
        _doneSelectedButton.Clicked += async (_, _) => await CompleteSelectedAsync(group, links, tasks);
        selectionActions.Children.Add(selectAll);
        selectionActions.Children.Add(_doneSelectedButton);
        body.Children.Add(selectionActions);
        foreach (var link in links)
        {
            if (tasks.TryGetValue(link.TaskItemId, out var task) &&
                !task.IsCompleted && !link.IsPendingTest)
                body.Children.Add(BuildItemRow(group, link, task));
        }

        var pendingLinks = links.Where(link => link.IsPendingTest &&
            tasks.TryGetValue(link.TaskItemId, out var task) && !task.IsCompleted).ToList();
        var pendingSection = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        foreach (var link in pendingLinks)
            if (tasks.TryGetValue(link.TaskItemId, out var task))
                pendingSection.Children.Add(BuildItemRow(group, link, task, true));
        var pendingToggle = MakeButton($"⏳ Pending Test ({pendingLinks.Count})", ThemeKey.WarningBackground, ThemeKey.WarningText);
        pendingToggle.IsVisible = pendingLinks.Count > 0;
        pendingToggle.Clicked += (_, _) => pendingSection.IsVisible = !pendingSection.IsVisible;
        body.Children.Add(pendingToggle);
        body.Children.Add(pendingSection);

        var pendingTemplateLinks = links
            .Where(link => link.IsPendingTemplate &&
                tasks.TryGetValue(link.TaskItemId, out var task) &&
                task.IsCompleted)
            .OrderBy(link => link.PendingTemplateAt ?? DateTime.MinValue)
            .ThenBy(link => link.Id)
            .ToList();
        var pendingTemplateSection = new VerticalStackLayout
        {
            Spacing = 6,
            IsVisible = false
        };
        foreach (var link in pendingTemplateLinks)
        {
            if (tasks.TryGetValue(link.TaskItemId, out var task))
                pendingTemplateSection.Children.Add(
                    BuildPendingTemplateRow(link, task));
        }
        var pendingTemplateToggle = MakeButton(
            $"Pending Template ({pendingTemplateLinks.Count})",
            ThemeKey.HighlightIndigo,
            ThemeKey.HighlightIndigoText);
        pendingTemplateToggle.IsVisible = pendingTemplateLinks.Count > 0;
        pendingTemplateToggle.Clicked += (_, _) =>
            pendingTemplateSection.IsVisible =
                !pendingTemplateSection.IsVisible;
        body.Children.Add(pendingTemplateToggle);
        body.Children.Add(pendingTemplateSection);

        var completedLinks = links
            .Where(link => tasks.TryGetValue(
                link.TaskItemId, out var task) &&
                task.IsCompleted && !link.IsPendingTemplate)
            .ToList();
        var completedSection = new VerticalStackLayout
        {
            Spacing = 6,
            IsVisible = false
        };
        foreach (var link in completedLinks)
        {
            if (tasks.TryGetValue(link.TaskItemId, out var task))
                completedSection.Children.Add(
                    BuildItemRow(group, link, task));
        }
        var completedToggle = MakeButton(
            $"✓ Completed ({completedLinks.Count})",
            ThemeKey.NeutralButtonBackground,
            ThemeKey.CardText2);
        completedToggle.IsVisible = completedLinks.Count > 0;
        completedToggle.Clicked += (_, _) =>
            completedSection.IsVisible =
                !completedSection.IsVisible;
        body.Children.Add(completedToggle);
        body.Children.Add(completedSection);

        var exceptions = await _service.GetExceptionsAsync(group.Id);
        var exceptionPanel = new VerticalStackLayout
        {
            Spacing = 6,
            IsVisible = false
        };
        var exceptionList = new VerticalStackLayout { Spacing = 4 };
        foreach (var exception in exceptions)
        {
            var exceptionRow = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                }
            };
            exceptionRow.Add((new Label
            {
                Text = exception.Label,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
            var deleteException = MakeButton("Delete", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
            deleteException.Clicked += async (_, _) =>
            {
                await _service.DeleteExceptionAsync(exception.Id);
                await RefreshAsync();
            };
            exceptionRow.Add(deleteException, 1, 0);
            exceptionList.Children.Add(exceptionRow);
        }
        exceptionPanel.Children.Add(exceptionList);
        var exceptionInput = (new Entry
        {
            Placeholder = "Exception type label"
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        var addException = MakeButton("Add", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        addException.Clicked += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(exceptionInput.Text)) return;
            await _service.SaveExceptionAsync(new SequenceTaskException
            {
                GroupId = group.Id,
                Label = exceptionInput.Text.Trim()
            });
            await RefreshAsync();
        };
        var exceptionAddRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        exceptionAddRow.Add(exceptionInput, 0, 0);
        exceptionAddRow.Add(addException, 1, 0);
        exceptionPanel.Children.Add(exceptionAddRow);
        var exceptionToggle = MakeButton("Exception Types", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        exceptionToggle.Clicked += (_, _) =>
            exceptionPanel.IsVisible = !exceptionPanel.IsVisible;
        body.Children.Add(exceptionToggle);
        body.Children.Add(exceptionPanel);

        var exceptionButtons = new HorizontalStackLayout { Spacing = 6 };
        foreach (var exception in exceptions)
        {
            var exceptionButton = MakeButton(
                exception.Label, ThemeKey.WarningBackground, ThemeKey.WarningText);
            exceptionButton.Clicked += async (_, _) =>
            {
                var incomplete = links
                    .Where(l => tasks.TryGetValue(l.TaskItemId, out var t) && !t.IsCompleted && !l.IsPendingTest)
                    .Select(l => tasks[l.TaskItemId])
                    .ToList();
                var beforeTaskId = await ShowInsertPositionOverlayAsync(incomplete);
                if (!beforeTaskId.HasValue) return;

                bool fromExisting = await DisplayAlert("Add Task", "Add a new task or pick from existing?", "From Existing", "New Task");
                if (fromExisting)
                {
                    var allTasks = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
                    var existingTask = await ChooseExistingTaskAsync(allTasks);
                    if (existingTask == null) return;
                    var duplicate = (await _service.GetLinksAsync(group.Id))
                        .Count(i => i.TaskItemId == existingTask.Id);
                    if (duplicate > 0)
                    {
                        await DisplayAlert("Already Added", $"\"{existingTask.Title}\" is already in this group.", "OK");
                        return;
                    }
                    await _service.InsertTaskItemAtAsync(group.Id, existingTask.Id, beforeTaskId.Value);
                }
                else
                {
                    var newTask = await TaskCreationHelper.ShowCreateTaskAsync(
                        this, _auth, _tasks, _ideasService);
                    if (newTask == null) return;
                    await _service.InsertTaskItemAtAsync(group.Id, newTask.Id, beforeTaskId.Value);
                }
                await RefreshAsync();
            };
            exceptionButtons.Children.Add(exceptionButton);
        }
        if (exceptions.Count > 0)
            body.Children.Add(exceptionButtons);

        var add = MakeButton("+ Add Task", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        add.Clicked += async (_, _) =>
        {
            bool fromExisting = await DisplayAlert("Add Task", "Add a new task or pick from existing?", "From Existing", "New Task");
            if (fromExisting)
            {
                var allTasks = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
                var existingTask = await ChooseExistingTaskAsync(allTasks);
                if (existingTask == null) return;
                var duplicate = (await _service.GetLinksAsync(group.Id))
                    .Count(i => i.TaskItemId == existingTask.Id);
                if (duplicate > 0)
                {
                    await DisplayAlert("Already Added", $"\"{existingTask.Title}\" is already in this group.", "OK");
                    return;
                }
                if (await IsCapReachedAsync(existingTask)) return;
                bool insertMode = await DisplayAlert("Add Task", "Where would you like to add this task?", "Insert at position", "Add to end");
                if (insertMode)
                {
                    var currentLinks = await _service.GetLinksAsync(group.Id);
                    var currentTaskIds = currentLinks.Select(l => l.TaskItemId).ToList();
                    var allActiveTasks = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
                    var incompleteTasks = currentTaskIds
                        .Select(id => allActiveTasks.FirstOrDefault(t => t.Id == id))
                        .Where(t => t != null)
                        .Cast<TaskItem>()
                        .ToList();
                    var insertBeforeTaskId = await ShowInsertPositionOverlayAsync(incompleteTasks);
                    if (insertBeforeTaskId == null) return;
                    if (insertBeforeTaskId == 0)
                        await _service.InsertTaskItemAtAsync(group.Id, existingTask.Id, 0);
                    else
                        await _service.InsertTaskItemBeforeAsync(group.Id, existingTask.Id, insertBeforeTaskId.Value);
                }
                else
                {
                    await _service.AddTaskItemAsync(group.Id, existingTask.Id);
                }
                await RefreshAsync();
            }
            else
            {
                var task = await TaskCreationHelper.ShowCreateTaskAsync(this, _auth, _tasks, _ideasService);
                if (task != null)
                {
                    if (await IsCapReachedAsync(task)) return;
                    await _service.AddTaskItemAsync(group.Id, task.Id);
                    await RefreshAsync();
                }
            }
        };

        var addExisting = MakeButton("+ From Existing", ThemeKey.InfoBackground, ThemeKey.InfoText);
        addExisting.Clicked += async (_, _) =>
        {
            var allTasks = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
            var existingTask = await ChooseExistingTaskAsync(allTasks);
            if (existingTask == null) return;
            var duplicate = (await _service.GetLinksAsync(group.Id))
                .Count(i => i.TaskItemId == existingTask.Id);
            if (duplicate > 0)
            {
                await DisplayAlert("Already Added", $"\"{existingTask.Title}\" is already in this group.", "OK");
                return;
            }
            if (await IsCapReachedAsync(existingTask)) return;
            bool insertMode = await DisplayAlert("Add Task", "Where would you like to add this task?", "Insert at position", "Add to end");
            if (insertMode)
            {
                var currentLinks = await _service.GetLinksAsync(group.Id);
                var currentTaskIds = currentLinks.Select(l => l.TaskItemId).ToList();
                var allActiveTasks = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
                var incompleteTasks = currentTaskIds
                    .Select(id => allActiveTasks.FirstOrDefault(t => t.Id == id))
                    .Where(t => t != null)
                    .Cast<TaskItem>()
                    .ToList();
                var insertBeforeTaskId = await ShowInsertPositionOverlayAsync(incompleteTasks);
                if (insertBeforeTaskId == null) return;
                if (insertBeforeTaskId == 0)
                    await _service.InsertTaskItemAtAsync(group.Id, existingTask.Id, 0);
                else
                    await _service.InsertTaskItemBeforeAsync(group.Id, existingTask.Id, insertBeforeTaskId.Value);
            }
            else
            {
                await _service.AddTaskItemAsync(group.Id, existingTask.Id);
            }
            await RefreshAsync();
        };

        var addRow = new HorizontalStackLayout { Spacing = 8 };
        addRow.Children.Add(add);
        addRow.Children.Add(addExisting);
        body.Children.Add(addRow);

        var export = MakeButton("Export & Archive", ThemeKey.WarningBackground, ThemeKey.WarningText);
        export.Clicked += async (_, _) =>
        {
            var taskLines = links.Where(l => tasks.ContainsKey(l.TaskItemId))
                .Select((l, i) => $"{i + 1}. {FormatTaskForPrompt(tasks[l.TaskItemId])}");
            var prompt = (group.ExportPromptTemplate ?? "{tasks}").Replace("{tasks}", string.Join("\n", taskLines));
            await Clipboard.SetTextAsync(prompt);
            await _service.ArchiveGroupAsync(group.Id); _openGroup = null;
            await DisplayAlert("Exported", "Prompt copied and group archived.", "OK"); await RefreshAsync();
        };
        body.Children.Add(export);
        var close = MakeButton("Close Group", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        close.Clicked += async (_, _) => { _openGroup = null; await RefreshAsync(); };
        body.Children.Add(close);
        var archive = MakeButton("Archive Group", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
        archive.Clicked += async (_, _) =>
        {
            if (!await DisplayAlert("Archive Group", $"Archive \"{group.Name}\"?", "Archive", "Cancel")) return;
            await _service.ArchiveGroupAsync(group.Id); _openGroup = null; await RefreshAsync();
        };
        body.Children.Add(archive);
        var deleteGroup = MakeButton("Delete Group", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
        deleteGroup.Clicked += async (_, _) =>
        {
            bool confirm = await DisplayAlert(
                "Delete Group",
                "Delete this group? This will remove the group and all its task links. Tasks themselves will not be deleted.",
                "Delete", "Cancel");
            if (!confirm) return;
            await _service.DeleteGroupAsync(group.Id);
            _openGroup = null;
            await RefreshAsync();
        };
        body.Children.Add(deleteGroup);

        var candidates = await _service.GetCandidatesAsync(group.Id);
        var allTasksForCandidates = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
        var groupLinkedIds2 = links.Select(l => l.TaskItemId).ToHashSet();
        var candidateTasks = candidates
            .Select(c => allTasksForCandidates.FirstOrDefault(t => t.Id == c.TaskItemId))
            .Where(t => t != null && !groupLinkedIds2.Contains(t.Id))
            .Cast<TaskItem>()
            .ToList();

        candidateTasks = (_sortTopCandidatesByDate
                ? candidateTasks.OrderByDescending(t => t.CreatedAt)
                : candidateTasks
                    .OrderBy(t => t.Priority <= 0)
                    .ThenByDescending(t => t.Priority)
                    .ThenByDescending(t => t.CreatedAt))
            .ToList();

        if (candidateTasks.Count > 0)
        {
            var tcBody = new VerticalStackLayout
            {
                Spacing = 6,
                IsVisible = _topCandidatesExpanded
            };
            var tcHeaderLabel = (new Label
            {
                Text = _topCandidatesExpanded
                    ? $"▼ ⭐ Top Candidates ({candidateTasks.Count})"
                    : $"▶ ⭐ Top Candidates ({candidateTasks.Count})",
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                Margin = new Thickness(0, 8, 0, 2)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText1);
            var tcHeaderTap = new TapGestureRecognizer();
            tcHeaderTap.Tapped += (_, _) =>
            {
                _topCandidatesExpanded = !_topCandidatesExpanded;
                tcBody.IsVisible = _topCandidatesExpanded;
                tcHeaderLabel.Text = _topCandidatesExpanded
                    ? $"▼ ⭐ Top Candidates ({candidateTasks.Count})"
                    : $"▶ ⭐ Top Candidates ({candidateTasks.Count})";
            };
            tcHeaderLabel.GestureRecognizers.Add(tcHeaderTap);

            var tcColumns = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = new GridLength(48) },
                    new ColumnDefinition { Width = new GridLength(82) },
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = GridLength.Auto }
                },
                Margin = new Thickness(0, 0, 0, 2)
            };
            tcColumns.Children.Add((new Label
            {
                Text = "Task",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
            var ratingHeader = (new Button
            {
                Text = _sortTopCandidatesByDate ? "Rating" : "Rating ▼",
                FontSize = 10,
                FontAttributes = FontAttributes.Bold,
                BackgroundColor = Colors.Transparent,
                Padding = 0,
                HeightRequest = 28,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
            if (_sortTopCandidatesByDate)
                ratingHeader.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground);
            ratingHeader.Clicked += async (_, _) =>
            {
                if (!_sortTopCandidatesByDate) return;
                _sortTopCandidatesByDate = false;
                await RefreshAsync();
            };
            Grid.SetColumn(ratingHeader, 1);
            tcColumns.Children.Add(ratingHeader);
            var dateHeader = (new Button
            {
                Text = _sortTopCandidatesByDate ? "Date ▼" : "Date",
                FontSize = 10,
                FontAttributes = FontAttributes.Bold,
                BackgroundColor = Colors.Transparent,
                Padding = 0,
                HeightRequest = 28
            }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
            if (!_sortTopCandidatesByDate)
                dateHeader.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground);
            dateHeader.Clicked += async (_, _) =>
            {
                if (_sortTopCandidatesByDate) return;
                _sortTopCandidatesByDate = true;
                await RefreshAsync();
            };
            Grid.SetColumn(dateHeader, 2);
            tcColumns.Children.Add(dateHeader);
            tcBody.Children.Add(tcColumns);

            foreach (var candidate in candidateTasks)
            {
                var capturedCandidate = candidate;
                var tcRow = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = new GridLength(48) },
                        new ColumnDefinition { Width = new GridLength(82) },
                        new ColumnDefinition { Width = GridLength.Auto },
                        new ColumnDefinition { Width = GridLength.Auto }
                    },
                    Margin = new Thickness(0, 2)
                };
                tcRow.Children.Add(BuildTaskContext(
                    capturedCandidate,
                    $"{capturedCandidate.Title}  [{capturedCandidate.Category}]",
                    ThemeKey.CardText1));
                var priorityLabel = (new Label
                {
                    Text = capturedCandidate.Priority > 0
                        ? capturedCandidate.Priority.ToString()
                        : "—",
                    FontSize = 12,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);
                Grid.SetColumn(priorityLabel, 1);
                tcRow.Children.Add(priorityLabel);
                var dateLabel = (new Label
                {
                    Text = capturedCandidate.CreatedAt.ToLocalTime()
                        .ToString("dd/MM/yyyy"),
                    FontSize = 10,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);
                Grid.SetColumn(dateLabel, 2);
                tcRow.Children.Add(dateLabel);
                var addBtn = MakeButton("+ Add", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
                addBtn.Clicked += async (_, _) =>
                {
                    var duplicate = (await _service.GetLinksAsync(group.Id))
                        .Count(i => i.TaskItemId == capturedCandidate.Id);
                    if (duplicate > 0)
                    {
                        await DisplayAlert("Already Added", $"\"{capturedCandidate.Title}\" is already in this group.", "OK");
                        return;
                    }
                    if (await IsCapReachedAsync(capturedCandidate)) return;
                    bool insertMode = await DisplayAlert("Add Task", "Where would you like to add this task?", "Insert at position", "Add to end");
                    if (insertMode)
                    {
                        var currentLinks3 = await _service.GetLinksAsync(group.Id);
                        var currentTaskIds3 = currentLinks3.Select(l => l.TaskItemId).ToList();
                        var allActiveTasks3 = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
                        var incompleteTasks3 = currentTaskIds3
                            .Select(id => allActiveTasks3.FirstOrDefault(t => t.Id == id))
                            .Where(t => t != null)
                            .Cast<TaskItem>()
                            .ToList();
                        var insertBeforeTaskId3 = await ShowInsertPositionOverlayAsync(incompleteTasks3);
                        if (insertBeforeTaskId3 == null) return;
                        if (insertBeforeTaskId3 == 0)
                            await _service.InsertTaskItemAtAsync(group.Id, capturedCandidate.Id, 0);
                        else
                            await _service.InsertTaskItemBeforeAsync(group.Id, capturedCandidate.Id, insertBeforeTaskId3.Value);
                    }
                    else
                    {
                        await _service.AddTaskItemAsync(group.Id, capturedCandidate.Id);
                    }
                    await _service.RemoveCandidateAsync(group.Id, capturedCandidate.Id);
                    await RefreshAsync();
                };
                var removeBtn = MakeButton("✕", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
                removeBtn.Clicked += async (_, _) =>
                {
                    await _service.RemoveCandidateAsync(group.Id, capturedCandidate.Id);
                    await RefreshAsync();
                };
                Grid.SetColumn(addBtn, 3);
                Grid.SetColumn(removeBtn, 4);
                tcRow.Children.Add(addBtn);
                tcRow.Children.Add(removeBtn);
                tcBody.Children.Add(tcRow);
            }

            body.Children.Add(tcHeaderLabel);
            body.Children.Add(tcBody);
        }
        return Card(body);
    }

    private async Task<int?> ShowInsertPositionOverlayAsync(
        List<TaskItem> incompleteTasks)
    {
        var tcs = new TaskCompletionSource<int?>();
        var overlay = (new Grid
        {
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

        var title = (new Label
        {
            Text = "Insert before which task?",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);

        Grid rootGrid = null!;
        View? originalContent = null;
        var list = new VerticalStackLayout { Spacing = 8 };
        var topButton = MakeButton(
            "⬆ Insert at Top", ThemeKey.InfoBackground, ThemeKey.InfoText);
        topButton.Clicked += (_, _) => Close(0);
        list.Children.Add(topButton);

        foreach (var task in incompleteTasks)
        {
            var capturedTask = task;
            var publicMode = IsPublicMode();
            var buttonLabel = (publicMode && capturedTask.IsPrivate)
                ? (string.IsNullOrWhiteSpace(capturedTask.Impact) ? "(private)" : capturedTask.Impact)
                : capturedTask.Title;
            var taskButton = MakeButton(
                buttonLabel, ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
            taskButton.HorizontalOptions = LayoutOptions.Fill;
            taskButton.LineBreakMode = LineBreakMode.WordWrap;
            taskButton.MinimumHeightRequest = 44;
            taskButton.Clicked += (_, _) =>
                Close(capturedTask.Id);
            list.Children.Add(taskButton);
        }

        var cancelButton = MakeButton(
            "Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancelButton.Clicked += (_, _) => Close(null);

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 16,
            WidthRequest = 360,
            MaximumHeightRequest = 600,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    title,
                    new ScrollView
                    {
                        MaximumHeightRequest = 440,
                        Content = list
                    },
                    cancelButton
                }
            }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        if (Content is Grid existingGrid)
        {
            rootGrid = existingGrid;
        }
        else
        {
            originalContent = Content;
            rootGrid = new Grid();
            if (originalContent != null)
            {
                Content = null;
                rootGrid.Children.Add(originalContent);
            }
            Content = rootGrid;
        }

        void Close(int? result)
        {
            rootGrid.Children.Remove(overlay);
            tcs.TrySetResult(result);
        }

        overlay.Children.Add(card);
        rootGrid.Children.Add(overlay);

        var selected = await tcs.Task;
        if (originalContent != null &&
            ReferenceEquals(Content, rootGrid))
        {
            rootGrid.Children.Remove(originalContent);
            Content = null;
            Content = originalContent;
        }

        return selected;
    }

    private async Task CompleteSelectedAsync(SequenceTaskGroup group, List<SequenceTaskItem> links, Dictionary<int, TaskItem> tasks)
    {
        var selected = links
            .Where(link => _selectedTaskIds.Contains(link.TaskItemId) && !link.IsPendingTest && tasks.TryGetValue(link.TaskItemId, out var task) && !task.IsCompleted)
            .Select(link => tasks[link.TaskItemId])
            .ToList();
        if (selected.Count == 0) return;
        var numbered = string.Join("\n", selected.Select((task, index) =>
            $"{index + 1}. {FormatTaskForPrompt(task)}"));
        var prompt = (group.ExportPromptTemplate ?? "{task}").Replace("{task}", numbered);
        await Clipboard.SetTextAsync(prompt);
        _busy = true;
        try
        {
            foreach (var task in selected)
                await _tasks.CompleteTaskAsync(task);
        }
        finally { _busy = false; }
        _selectedTaskIds.Clear();
        await DisplayAlert("Prompt Copied", $"Prompt copied for {selected.Count} tasks — paste into LLM before continuing", "OK");
        await RefreshAsync();
    }

    private async Task InsertTaskBeforeAsync(SequenceTaskGroup group, int beforeTaskItemId)
    {
        var newTask = await TaskCreationHelper.ShowCreateTaskAsync(
            this, _auth, _tasks, _ideasService);
        if (newTask == null) return;
        await _service.InsertTaskItemAtAsync(
            group.Id, newTask.Id, beforeTaskItemId);
        await RefreshAsync();
    }

    private View BuildPendingTemplateRow(
        SequenceTaskItem link, TaskItem task)
    {
        var publicMode = IsPublicMode();
        var displayText = publicMode && task.IsPrivate
            ? (string.IsNullOrWhiteSpace(task.Impact) ? "(private)" : task.Impact)
            : task.Title;
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(8, 6)
        };
        row.Add(new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                (new Label
                {
                    Text = displayText,
                    FontSize = 14
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                (new Label
                {
                    Text = link.PendingTemplateAt.HasValue
                        ? $"Completed {link.PendingTemplateAt.Value.ToLocalTime():dd MMM yyyy HH:mm}"
                        : "Completed",
                    FontSize = 11
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3)
            }
        }, 0, 0);
        var copy = MakeButton("Copy", ThemeKey.InfoBackground, ThemeKey.InfoText);
        copy.Clicked += async (_, _) =>
        {
            await Clipboard.SetTextAsync(link.PendingTemplatePrompt ?? "");
            await _service.ClearItemPendingTemplateAsync(link.Id);
            await RefreshAsync();
        };
        row.Add(copy, 1, 0);
        return (new Border
        {
            Content = row,
            StrokeThickness = 1,
            Padding = 2
        }).ThemeColor(Border.StrokeProperty, ThemeKey.HighlightIndigo).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightViolet);
    }

    private View BuildItemRow(SequenceTaskGroup group, SequenceTaskItem link, TaskItem task, bool pendingTest = false)
    {
        var body = new VerticalStackLayout { Spacing = 4 };
        if (!task.IsCompleted && !pendingTest)
        {
            var selectRow = new HorizontalStackLayout { Spacing = 6 };
            var check = new CheckBox { IsChecked = _selectedTaskIds.Contains(task.Id), VerticalOptions = LayoutOptions.Center };
            check.CheckedChanged += (_, e) =>
            {
                if (e.Value) _selectedTaskIds.Add(task.Id); else _selectedTaskIds.Remove(task.Id);
                if (_doneSelectedButton != null)
                {
                    _doneSelectedButton.Text = $"Done Selected ({_selectedTaskIds.Count})";
                    _doneSelectedButton.IsEnabled = _selectedTaskIds.Count > 0;
                }
            };
            selectRow.Children.Add(check);
            selectRow.Children.Add((new Label { Text = "Select this task", VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            body.Children.Add(selectRow);
        }
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) }, Padding = new Thickness(8, 6) };
        var publicMode = IsPublicMode();
        var displayText = (publicMode && task.IsPrivate)
            ? (string.IsNullOrWhiteSpace(task.Impact) ? "(private)" : task.Impact)
            : task.Title;
        row.Add(BuildTaskContext(
            task,
            task.IsCompleted ? $"✓ {displayText}" : displayText,
            task.IsCompleted ? ThemeKey.CardText3 : ThemeKey.CardText1), 0, 0);
        var copy = MakeButton("Copy", ThemeKey.InfoBackground, ThemeKey.InfoText);
        copy.Clicked += async (_, _) =>
        {
            var publicMode = IsPublicMode();
            var copyText = (publicMode && task.IsPrivate)
                ? (string.IsNullOrWhiteSpace(task.Impact) ? "(private)" : task.Impact)
                : FormatTaskForPrompt(task);
            await Clipboard.SetTextAsync(copyText);
        };
        row.Add(copy, 1, 0);
        if (!task.IsCompleted && pendingTest)
        {
            var moveBack = MakeButton("↩ Move Back", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
            moveBack.Clicked += async (_, _) => { await _service.UpdateItemPendingTestAsync(link.Id, false); await RefreshAsync(); };
            row.Add(moveBack, 2, 0);
            var pendingDone = MakeButton("✓ Done", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
            pendingDone.Clicked += async (_, _) => { await _tasks.CompleteTaskAsync(task); await RefreshAsync(); };
            row.Add(pendingDone, 3, 0);
        }
        else if (!task.IsCompleted)
        {
            var done = MakeButton("Done", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
            done.Clicked += async (_, _) =>
            {
                if (_busy) return; _busy = true;
                try
                {
                    await _tasks.CompleteTaskAsync(task);
                    var prompt = (group.ExportPromptTemplate ?? "").Replace("{task}", FormatTaskForPrompt(task));
                    await Clipboard.SetTextAsync(prompt);
                    await DisplayAlert("Prompt Copied", "✓ Prompt copied to clipboard — paste into your LLM before continuing to the next task.", "OK");
                }
                finally { _busy = false; }
                await RefreshAsync();
            };
            row.Add(done, 2, 0);
            var pending = MakeButton("Done (Pending Test)", ThemeKey.WarningBackground, ThemeKey.WarningText);
            pending.Clicked += async (_, _) =>
            {
                var prompt = (group.ExportPromptTemplate ?? "{task}").Replace("{task}", FormatTaskForPrompt(task));
                await Clipboard.SetTextAsync(prompt);
                await DisplayAlert("Prompt Copied", "✓ Prompt copied to clipboard — paste into your LLM before continuing to the next task.", "OK");
                await _service.UpdateItemPendingTestAsync(link.Id, true);
                await RefreshAsync();
            };
            row.Add(pending, 3, 0);
            var pendingTemplate = MakeButton(
                "Done (pending template)",
                ThemeKey.HighlightIndigo,
                ThemeKey.HighlightIndigoText);
            pendingTemplate.Clicked += async (_, _) =>
            {
                if (_busy) return;
                _busy = true;
                try
                {
                    var prompt = (group.ExportPromptTemplate ?? "")
                        .Replace("{task}", FormatTaskForPrompt(task));
                    await _tasks.CompleteTaskAsync(task);
                    await _service.SetItemPendingTemplateAsync(
                        link.Id,
                        prompt,
                        task.CompletedAt ?? DateTime.UtcNow);
                }
                finally
                {
                    _busy = false;
                }
                await RefreshAsync();
            };
            row.Add(pendingTemplate, 4, 0);
            var exception = MakeButton("＋", ThemeKey.WarningBackground, ThemeKey.WarningText);
            exception.Clicked += async (_, _) => await InsertTaskBeforeAsync(group, task.Id);
            row.Add(exception, 5, 0);
        }
        var edit = MakeButton("Edit", ThemeKey.WarningBackground, ThemeKey.WarningText);
        edit.Clicked += async (_, _) =>
        {
            var newTitle = await DisplayPromptAsync("Edit Task", "Task title:", "Save", "Cancel", initialValue: task.Title);
            if (string.IsNullOrWhiteSpace(newTitle)) return;
            task.Title = newTitle.Trim();
            await _tasks.UpdateTaskAsync(task);
            await RefreshAsync();
        };
        row.Add(edit, pendingTest ? 4 : 6, 0);
        if (!task.IsCompleted)
        {
            var toCandidate = MakeButton("→ Cand", ThemeKey.HighlightYellow, ThemeKey.HighlightYellowText);
            toCandidate.Clicked += async (_, _) =>
            {
                await _service.AddCandidateAsync(group.Id, task.Id);
                await _service.DeleteItemAsync(link.Id);
                await RefreshAsync();
            };
            row.Add(toCandidate, pendingTest ? 5 : 7, 0);
        }
        var delete = MakeButton("Delete", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
        delete.Clicked += async (_, _) => { await _service.DeleteItemAsync(link.Id); await RefreshAsync(); };
        row.Add(delete, pendingTest ? 6 : 8, 0);
        body.Children.Add(row);
        if (task.IsCompleted) body.Children.Add((new Label { Text = $"Completed {task.CompletedAt:dd MMM yyyy}", FontSize = 11, Margin = new Thickness(8, -4, 0, 0) }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3));
        return (new Border { Content = body, StrokeThickness = 1, Padding = 2 }).ThemeColor(Border.StrokeProperty, ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, task.IsCompleted ? ThemeKey.SecondarySurface : ThemeKey.CardBackground);
    }

    private View BuildCreateForm()
    {
        var form = new VerticalStackLayout { Spacing = 8 };
        form.Children.Add((new Label { Text = "Create New Group", FontSize = 18, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0) }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        _nameEntry = (new Entry { Placeholder = "Group name" }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        _templateEditor = (new Editor { Placeholder = "Wrap around each completed task. Use {task} where the task description should appear.", HeightRequest = 140, AutoSize = EditorAutoSizeOption.Disabled }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        _tasksEditor = (new Editor { Placeholder = "Paste tasks, one per line...", HeightRequest = 180, AutoSize = EditorAutoSizeOption.Disabled }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        _capEntry = (new Entry { Placeholder = "Task cap (0 = no cap)", Keyboard = Keyboard.Numeric }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        form.Children.Add(_nameEntry);
        form.Children.Add(_capEntry);
        form.Children.Add(_templateEditor);
        var tutorial = MakeButton("Use Tutorial Check Template", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        tutorial.Clicked += (_, _) => _templateEditor.Text = TutorialTemplate;
        form.Children.Add(tutorial); form.Children.Add(_tasksEditor);
        var save = MakeButton("Save & Start", ThemeKey.SuccessBackground, ThemeKey.SuccessText); save.Clicked += async (_, _) => await SaveGroupAsync(); form.Children.Add(save);
        return Card(form);
    }

    private async Task SaveGroupAsync()
    {
        if (_busy || string.IsNullOrWhiteSpace(_nameEntry.Text) || string.IsNullOrWhiteSpace(_templateEditor.Text)) return;
        _busy = true;
        try
        {
            var group = new SequenceTaskGroup { Name = _nameEntry.Text.Trim(), ExportPromptTemplate = _templateEditor.Text.Trim(), CreatedDate = DateTime.Now, TaskCap = int.TryParse(_capEntry.Text, out var cap) ? cap : 0 };
            await _service.SaveGroupAsync(group);
            var lines = (_tasksEditor.Text ?? "").Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0);
            foreach (var line in lines)
            {
                var task = await _tasks.CreateTaskAsync(_auth.CurrentUsername, line);
                await _service.AddTaskItemAsync(group.Id, task.Id);
            }
            _openGroup = group;
        }
        finally { _busy = false; }
        await RefreshAsync();
    }

    private static Frame Card(View content) => (new Frame(){ Content = content, Padding = 12, CornerRadius = 8, HasShadow = false }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface);
    private static Button MakeButton(string text, ThemeKey background, ThemeKey foreground) => (new Button(){ Text = text, CornerRadius = 6, FontSize = 12, HeightRequest = 36, Padding = new Thickness(10, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, background).ThemeColor(Button.TextColorProperty, foreground);
}
