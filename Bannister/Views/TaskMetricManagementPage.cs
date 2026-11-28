using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class TaskMetricManagementPage : ModeThemedPage
{
    private readonly string _username;
    private readonly TaskMetricService _metrics;
    private readonly TaskService _tasks;
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };
    private readonly VerticalStackLayout _categoryList = new() { Spacing = 4 };
    private readonly Entry _name = Input("Metric name");
    private readonly Editor _description = EditorInput("Describe what one unit means and how tasks can affect it.");
    private readonly Entry _unit = Input("Unit, e.g. views");
    private readonly Picker _direction = PickerInput();
    private readonly Picker _scoringMode = PickerInput();
    private readonly Entry _effortUnit = Input("Effort unit, e.g. hours");
    private readonly Entry _priorityMin = Input("Minimum, e.g. 1");
    private readonly Entry _priorityMax = Input("Maximum, e.g. 100");
    private readonly Picker _priorityDirection = PickerInput();
    private readonly Entry _sortOrder = Input("Sort order");
    private readonly CheckBox _active = new() { IsChecked = true };
    private readonly Dictionary<string, CheckBox> _categoryChecks = new(StringComparer.OrdinalIgnoreCase);
    private TaskPriorityMetric? _editing;

    public TaskMetricManagementPage(string username, TaskMetricService metrics, TaskService tasks)
    {
        _username = username;
        _metrics = metrics;
        _tasks = tasks;
        Title = "Manage Task Metrics";

        _direction.Items.Add("Higher is better");
        _direction.Items.Add("Lower is better");
        _direction.SelectedIndex = 0;
        _scoringMode.Items.Add("Expected gain (impact × odds)");
        _scoringMode.Items.Add("Gain per effort (impact × odds ÷ effort)");
        _scoringMode.SelectedIndex = 0;
        _priorityDirection.Items.Add("Higher number = more urgent");
        _priorityDirection.Items.Add("Lower number = more urgent");
        _priorityDirection.SelectedIndex = 0;
        _priorityMin.Text = "1";
        _priorityMax.Text = "100";

        var save = CreateButton("Save metric", ThemeKey.SuccessButtonBackground);
        save.Clicked += async (_, _) => await SaveAsync();
        var clear = CreateButton("New / clear", ThemeKey.DisabledButtonBackground);
        clear.Clicked += (_, _) => ClearForm();

        var form = (new Frame
        {
            Padding = 14,
            CornerRadius = 8,
            Content = new VerticalStackLayout
            {
                Spacing = 7,
                Children =
                {
                    CardLabel("Metric definition", 18, true),
                    CardLabel("Name"), _name,
                    CardLabel("Description"), _description,
                    CardLabel("Unit"), _unit,
                    CardLabel("Direction"), _direction,
                    CardLabel("Scoring mode"), _scoringMode,
                    CardLabel("Effort unit (optional for expected gain)"), _effortUnit,
                    CardLabel("Priority range"),
                    new HorizontalStackLayout { Spacing = 8, Children = { _priorityMin, _priorityMax } },
                    CardLabel("Priority direction"), _priorityDirection,
                    CardLabel("Applies to task categories"),
                    new ScrollView { MaximumHeightRequest = 180, Content = _categoryList },
                    CardLabel("Sort order"), _sortOrder,
                    new HorizontalStackLayout
                    {
                        Spacing = 6,
                        Children =
                        {
                            _active,
                            CardLabel("Active")
                        }
                    },
                    CardLabel("For lower-is-better metrics, impact is the signed change in the metric. A decrease should be negative.", 11),
                    new HorizontalStackLayout { Spacing = 8, Children = { save, clear } }
                }
            }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
          .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16,
                Spacing = 12,
                Children =
                {
                    (new Label { Text = "Task Metric Priority", FontSize = 24, FontAttributes = FontAttributes.Bold })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1),
                    (new Label { Text = "Define reusable metrics and choose which task categories each metric covers." })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2),
                    form,
                    (new Label { Text = "Metrics", FontSize = 18, FontAttributes = FontAttributes.Bold })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1),
                    _list
                }
            }
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadCategoriesAsync();
        await RefreshAsync();
    }

    private async Task LoadCategoriesAsync()
    {
        var selected = _categoryChecks.Where(item => item.Value.IsChecked).Select(item => item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var categories = await _tasks.GetCategoriesAsync(_username);
        _categoryChecks.Clear();
        _categoryList.Children.Clear();
        foreach (string category in categories)
        {
            var check = new CheckBox { IsChecked = selected.Contains(category) };
            _categoryChecks[category] = check;
            _categoryList.Children.Add(new HorizontalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    check,
                    CardLabel(category)
                }
            });
        }
        if (categories.Count == 0)
            _categoryList.Children.Add(CardLabel("Create a task category first.", 11));
    }

    private async Task RefreshAsync()
    {
        _list.Children.Clear();
        var metrics = await _metrics.GetMetricsAsync(_username);
        if (metrics.Count == 0)
        {
            _list.Children.Add((new Label { Text = "No metrics yet." }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
            return;
        }

        foreach (var metric in metrics)
        {
            var (priorityMin, priorityMax) = TaskMetricScoringService.GetPriorityRange(metric);
            var edit = CreateButton("Edit", ThemeKey.InfoButtonBackground);
            edit.Clicked += (_, _) => Edit(metric);
            var dataPoints = CreateButton("Data points", ThemeKey.InfoButtonBackground);
            dataPoints.Clicked += async (_, _) => await Navigation.PushAsync(
                new TaskMetricDataPointsPage(_username, metric, _metrics));
            var delete = CreateButton("Delete", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) => await DeleteAsync(metric);
            string direction = metric.Direction == TaskMetricDirection.Lower ? "lower is better" : "higher is better";
            string formula = metric.ScoringMode == TaskMetricScoringMode.GainPerEffort ? "gain per effort" : "expected gain";
            string categories = string.Join(", ", TaskMetricService.GetCategories(metric));
            _list.Children.Add((new Frame
            {
                Padding = 10,
                CornerRadius = 8,
                Content = new VerticalStackLayout
                {
                    Spacing = 4,
                    Children =
                    {
                        CardLabel(metric.Name + (metric.IsActive ? "" : " (inactive)"), 15, true),
                        CardLabel($"{metric.Unit} · {direction} · {formula}", 11),
                        CardLabel($"Priority {priorityMin}–{priorityMax} · {(metric.PriorityDirection == TaskMetricPriorityDirection.LowerNumberMoreUrgent ? "lower number is more urgent" : "higher number is more urgent")}", 11),
                        CardLabel(string.IsNullOrWhiteSpace(categories) ? "No categories" : categories, 11),
                        new HorizontalStackLayout { Spacing = 6, Children = { dataPoints, edit, delete } }
                    }
                }
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
              .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
        }
    }

    private void Edit(TaskPriorityMetric metric)
    {
        var (priorityMin, priorityMax) = TaskMetricScoringService.GetPriorityRange(metric);
        _editing = metric;
        _name.Text = metric.Name;
        _description.Text = metric.Description;
        _unit.Text = metric.Unit;
        _direction.SelectedIndex = metric.Direction == TaskMetricDirection.Lower ? 1 : 0;
        _scoringMode.SelectedIndex = metric.ScoringMode == TaskMetricScoringMode.GainPerEffort ? 1 : 0;
        _effortUnit.Text = metric.EffortUnit;
        _priorityMin.Text = priorityMin.ToString();
        _priorityMax.Text = priorityMax.ToString();
        _priorityDirection.SelectedIndex = metric.PriorityDirection == TaskMetricPriorityDirection.LowerNumberMoreUrgent ? 1 : 0;
        _sortOrder.Text = metric.SortOrder.ToString();
        _active.IsChecked = metric.IsActive;
        var selected = TaskMetricService.GetCategories(metric).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _categoryChecks)
            item.Value.IsChecked = selected.Contains(item.Key);
    }

    private void ClearForm()
    {
        _editing = null;
        _name.Text = "";
        _description.Text = "";
        _unit.Text = "";
        _direction.SelectedIndex = 0;
        _scoringMode.SelectedIndex = 0;
        _effortUnit.Text = "";
        _priorityMin.Text = "1";
        _priorityMax.Text = "100";
        _priorityDirection.SelectedIndex = 0;
        _sortOrder.Text = "0";
        _active.IsChecked = true;
        foreach (var check in _categoryChecks.Values) check.IsChecked = false;
    }

    private async Task SaveAsync()
    {
        string name = Text(_name);
        string unit = Text(_unit);
        var categories = _categoryChecks.Where(item => item.Value.IsChecked).Select(item => item.Key).ToList();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(unit))
        {
            await DisplayAlert("Missing fields", "Name and unit are required.", "OK");
            return;
        }
        if (categories.Count == 0)
        {
            await DisplayAlert("Choose categories", "Select at least one task category.", "OK");
            return;
        }
        if (!int.TryParse(Text(_priorityMin), out int priorityMin) ||
            !int.TryParse(Text(_priorityMax), out int priorityMax) ||
            priorityMin >= priorityMax)
        {
            await DisplayAlert("Invalid priority range", "Enter whole-number minimum and maximum values, with the minimum below the maximum.", "OK");
            return;
        }

        string sortText = Text(_sortOrder);
        int sortOrder = int.TryParse(sortText, out int parsed) ? parsed : 0;
        var metric = _editing ?? new TaskPriorityMetric { Username = _username };
        metric.Name = name;
        metric.Description = Text(_description);
        metric.Unit = unit;
        metric.Direction = _direction.SelectedIndex == 1 ? TaskMetricDirection.Lower : TaskMetricDirection.Higher;
        metric.ScoringMode = _scoringMode.SelectedIndex == 1 ? TaskMetricScoringMode.GainPerEffort : TaskMetricScoringMode.ExpectedGain;
        metric.EffortUnit = Text(_effortUnit);
        metric.PriorityRangeMin = priorityMin;
        metric.PriorityRangeMax = priorityMax;
        metric.PriorityDirection = _priorityDirection.SelectedIndex == 1
            ? TaskMetricPriorityDirection.LowerNumberMoreUrgent
            : TaskMetricPriorityDirection.HigherNumberMoreUrgent;
        metric.SortOrder = sortOrder;
        metric.IsActive = _active.IsChecked;
        await _metrics.SaveMetricAsync(metric, categories);
        ClearForm();
        await RefreshAsync();
    }

    private async Task DeleteAsync(TaskPriorityMetric metric)
    {
        bool confirm = await DisplayAlert(
            "Delete metric?",
            $"Delete '{metric.Name}', its data points, and all of its task estimates?",
            "Delete",
            "Cancel");
        if (!confirm) return;
        await _metrics.DeleteMetricAsync(metric);
        if (_editing?.Id == metric.Id) ClearForm();
        await RefreshAsync();
    }

    private static string Text(InputView input) => (input.Text ?? "").ReplaceLineEndings("\n").Trim();

    private static Entry Input(string placeholder) => (new Entry { Placeholder = placeholder })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

    private static Editor EditorInput(string placeholder) => (new Editor
    {
        Placeholder = placeholder,
        HeightRequest = 90,
        AutoSize = EditorAutoSizeOption.Disabled
    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
      .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
      .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

    private static Picker PickerInput() => (new Picker())
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);

    private static Label CardLabel(string text, double size = 12, bool bold = false) => (new Label
    {
        Text = text,
        FontSize = size,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
        VerticalOptions = LayoutOptions.Center,
        LineBreakMode = LineBreakMode.WordWrap
    }).ThemeColor(Label.TextColorProperty, bold ? ThemeKey.CardText1 : ThemeKey.CardText2);

    private static Button CreateButton(string text, ThemeKey background) => (new Button
    {
        Text = text,
        CornerRadius = 6,
        FontSize = 12,
        Padding = new Thickness(10, 4)
    }).ThemeColor(VisualElement.BackgroundColorProperty, background)
      .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
