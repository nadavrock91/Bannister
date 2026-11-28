using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class TaskMetricDataPointsPage : ModeThemedPage
{
    private readonly string _username;
    private readonly TaskPriorityMetric _metric;
    private readonly TaskMetricService _metrics;
    private readonly DatePicker _date = (new DatePicker { Date = DateTime.Today })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(DatePicker.TextColorProperty, ThemeKey.InputText);
    private readonly Picker _type = (new Picker())
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
    private readonly Entry _value = Input("Optional numeric value");
    private readonly Editor _text = EditorInput("Describe the measurement or practice.");
    private readonly VerticalStackLayout _list = new() { Spacing = 8 };
    private TaskMetricDataPoint? _editing;

    public TaskMetricDataPointsPage(string username, TaskPriorityMetric metric, TaskMetricService metrics)
    {
        _username = username;
        _metric = metric;
        _metrics = metrics;
        Title = $"{metric.Name} Data Points";

        _type.Items.Add(TaskMetricDataPointType.Measurement);
        _type.Items.Add(TaskMetricDataPointType.Practice);
        _type.SelectedIndex = 0;

        var save = CreateButton("Save data point", ThemeKey.SuccessButtonBackground);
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
                    CardLabel("Data point", 18, true),
                    CardLabel("Date"), _date,
                    CardLabel("Type"), _type,
                    CardLabel($"Numeric value ({metric.Unit}, optional)"), _value,
                    CardLabel("Text"), _text,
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
                    (new Label { Text = $"{metric.Name} data points", FontSize = 24, FontAttributes = FontAttributes.Bold })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1),
                    (new Label { Text = "Record measurements and practices that describe the metric's current situation." })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2),
                    form,
                    (new Label { Text = "History", FontSize = 18, FontAttributes = FontAttributes.Bold })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1),
                    _list
                }
            }
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _list.Children.Clear();
        var points = await _metrics.GetDataPointsAsync(_username, _metric.Id);
        if (points.Count == 0)
        {
            _list.Children.Add((new Label { Text = "No data points yet." })
                .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
            return;
        }

        foreach (var point in points)
        {
            var edit = CreateButton("Edit", ThemeKey.InfoButtonBackground);
            edit.Clicked += (_, _) => Edit(point);
            var delete = CreateButton("Delete", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) => await DeleteAsync(point);
            string value = point.NumericValue.HasValue
                ? $"{point.NumericValue.Value.ToString("0.####", CultureInfo.InvariantCulture)} {_metric.Unit}"
                : "No numeric value";
            _list.Children.Add((new Frame
            {
                Padding = 10,
                CornerRadius = 8,
                Content = new VerticalStackLayout
                {
                    Spacing = 4,
                    Children =
                    {
                        CardLabel($"{point.Date:d} | {point.Type}", 15, true),
                        CardLabel(value, 11),
                        CardLabel(point.Text),
                        new HorizontalStackLayout { Spacing = 6, Children = { edit, delete } }
                    }
                }
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
              .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
        }
    }

    private void Edit(TaskMetricDataPoint point)
    {
        _editing = point;
        _date.Date = point.Date;
        _type.SelectedIndex = point.Type == TaskMetricDataPointType.Practice ? 1 : 0;
        _value.Text = point.NumericValue?.ToString(CultureInfo.InvariantCulture) ?? "";
        _text.Text = point.Text;
    }

    private void ClearForm()
    {
        _editing = null;
        _date.Date = DateTime.Today;
        _type.SelectedIndex = 0;
        _value.Text = "";
        _text.Text = "";
    }

    private async Task SaveAsync()
    {
        string valueText = Normalize(_value.Text);
        string text = Normalize(_text.Text);
        if (string.IsNullOrWhiteSpace(text))
        {
            await DisplayAlert("Text required", "Describe this measurement or practice.", "OK");
            return;
        }

        double? numericValue = null;
        if (valueText.Length > 0)
        {
            bool parsed = double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                          double.TryParse(valueText, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
            if (!parsed || !double.IsFinite(value))
            {
                await DisplayAlert("Invalid value", "Enter a valid number or leave the numeric value blank.", "OK");
                return;
            }
            numericValue = value;
        }

        var point = _editing ?? new TaskMetricDataPoint
        {
            Username = _username,
            MetricId = _metric.Id
        };
        point.Date = _date.Date;
        point.Type = _type.SelectedIndex == 1 ? TaskMetricDataPointType.Practice : TaskMetricDataPointType.Measurement;
        point.NumericValue = numericValue;
        point.Text = text;
        await _metrics.SaveDataPointAsync(point);
        ClearForm();
        await RefreshAsync();
    }

    private async Task DeleteAsync(TaskMetricDataPoint point)
    {
        bool confirm = await DisplayAlert("Delete data point?", "This data point will be permanently deleted.", "Delete", "Cancel");
        if (!confirm) return;
        await _metrics.DeleteDataPointAsync(point.Id);
        if (_editing?.Id == point.Id) ClearForm();
        await RefreshAsync();
    }

    private static string Normalize(string? text) => (text ?? "").ReplaceLineEndings("\n").Trim();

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

    private static Label CardLabel(string text, double size = 12, bool bold = false) => (new Label
    {
        Text = text,
        FontSize = size,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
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
