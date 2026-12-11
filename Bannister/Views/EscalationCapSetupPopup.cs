using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public static class EscalationCapSetupPopup
{
    private static readonly LevelCapRequirementType[] Types =
    [
        LevelCapRequirementType.UnlockOnce,
        LevelCapRequirementType.TotalAmount,
        LevelCapRequirementType.TotalDays,
        LevelCapRequirementType.Streak
    ];

    public static Task<bool> ShowAsync(
        ModeThemedPage page,
        EscalationCapService service,
        ActivityService activities,
        EscalationLevelCap cap)
    {
        var completion = new TaskCompletionSource<bool>();
        var body = new VerticalStackLayout { Spacing = 10 };
        var typePicker = Picker("Requirement type");
        typePicker.ItemsSource = new[] { "Unlock once", "Total amount", "Total days", "Streak" };
        typePicker.SelectedIndex = Math.Max(0, Array.IndexOf(Types, cap.RequirementType));

        var conditionLabel = Label("Condition", FontAttributes.Bold);
        var condition = Entry(cap.Condition, "Set up a weekly review system");
        var activityLabel = Label("Target activity", FontAttributes.Bold);
        var activityPicker = Picker("Choose an activity");
        var amountLabel = Label("Required amount", FontAttributes.Bold);
        var amount = Entry(cap.RequiredAmount.ToString(CultureInfo.InvariantCulture), "1", Keyboard.Numeric);
        var validation = Label("", FontAttributes.None, ThemeKey.CardText2);
        List<Activity> candidates = [];

        body.Children.Add(Label($"Lv {cap.Level} escalation cap", FontAttributes.Bold, ThemeKey.CardText1, 18));
        body.Children.Add(Label("Requirement type", FontAttributes.Bold));
        body.Children.Add(typePicker);
        body.Children.Add(conditionLabel);
        body.Children.Add(condition);
        body.Children.Add(activityLabel);
        body.Children.Add(activityPicker);
        body.Children.Add(amountLabel);
        body.Children.Add(amount);
        body.Children.Add(validation);

        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        var later = Button("Later", ThemeKey.SecondaryButtonBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        footer.Children.Add(later);
        footer.Children.Add(save);
        ViewportPopupHandle? popup = null;

        async Task LoadActivitiesAsync()
        {
            candidates = (await activities.GetActivitiesIncludingInactiveAsync(cap.Username))
                .Where(activity => activity.Game == cap.GameId && activity.IsActive && !activity.IsLevelUnlock)
                .OrderBy(activity => activity.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            activityPicker.ItemsSource = candidates.Select(activity => activity.Name).ToList();
            int selected = candidates.FindIndex(activity => activity.Id == cap.TargetActivityId);
            activityPicker.SelectedIndex = selected >= 0 ? selected : (candidates.Count > 0 ? 0 : -1);
            Refresh();
        }

        void Refresh()
        {
            var type = Types[Math.Max(0, typePicker.SelectedIndex)];
            bool unlock = type == LevelCapRequirementType.UnlockOnce;
            conditionLabel.IsVisible = condition.IsVisible = unlock;
            activityLabel.IsVisible = activityPicker.IsVisible = !unlock;
            amountLabel.IsVisible = amount.IsVisible = !unlock;
            bool validAmount = int.TryParse((amount.Text ?? "").ReplaceLineEndings("\n").Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0;
            bool valid = unlock
                ? !string.IsNullOrWhiteSpace((condition.Text ?? "").ReplaceLineEndings("\n"))
                : activityPicker.SelectedIndex >= 0 && validAmount;
            save.IsEnabled = valid;
            validation.Text = valid ? "Ready to save." : unlock
                ? "Enter the unlock condition."
                : "Choose an activity and enter an amount of 1 or more.";
        }

        typePicker.SelectedIndexChanged += (_, _) => Refresh();
        condition.TextChanged += (_, _) => Refresh();
        amount.TextChanged += (_, _) => Refresh();
        activityPicker.SelectedIndexChanged += (_, _) => Refresh();
        later.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(false); };
        save.Clicked += async (_, _) =>
        {
            var type = Types[Math.Max(0, typePicker.SelectedIndex)];
            string normalizedCondition = (condition.Text ?? "").ReplaceLineEndings("\n").Trim();
            int.TryParse((amount.Text ?? "").ReplaceLineEndings("\n").Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int required);
            int selected = activityPicker.SelectedIndex;
            int activityId = selected >= 0 && selected < candidates.Count ? candidates[selected].Id : 0;
            try
            {
                await service.SaveAsync(cap, normalizedCondition, activityId, type, Math.Max(1, required));
                popup?.Close();
                completion.TrySetResult(true);
            }
            catch (Exception ex)
            {
                validation.Text = $"Could not save: {ex.Message}";
            }
        };

        popup = ViewportPopup.Show(page, body, footer,
            Label("Set up escalation cap", FontAttributes.Bold, ThemeKey.CardText1, 19), 560, 680);
        _ = LoadActivitiesAsync();
        Refresh();
        return completion.Task;
    }

    private static Label Label(string text, FontAttributes attributes,
        ThemeKey color = ThemeKey.CardText2, double size = 12) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes })
        .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, color);

    private static Entry Entry(string text, string placeholder, Keyboard? keyboard = null) =>
        (new Entry { Text = text, Placeholder = placeholder, Keyboard = keyboard ?? Keyboard.Default })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Microsoft.Maui.Controls.Entry.PlaceholderColorProperty, ThemeKey.InputText);

    private static Picker Picker(string title) =>
        (new Picker { Title = title })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Microsoft.Maui.Controls.Picker.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Microsoft.Maui.Controls.Picker.TitleColorProperty, ThemeKey.InputText);

    private static Button Button(string text, ThemeKey background) =>
        (new Button { Text = text, CornerRadius = 8, HeightRequest = 42, Padding = new Thickness(14, 0) })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
