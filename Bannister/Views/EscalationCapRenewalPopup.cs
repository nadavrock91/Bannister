using System.Globalization;
using Bannister.Services;

namespace Bannister.Views;

public static class EscalationCapRenewalPopup
{
    public static Task<bool> ShowAsync(ModeThemedPage page, EscalationCapService service,
        ActivityService activities, EscalationCapProgress stale, bool forCalculateExp = false)
    {
        var completion = new TaskCompletionSource<bool>();
        var body = new VerticalStackLayout { Spacing = 10 };
        if (forCalculateExp)
        {
            var blocked = Text(
                $"Calculate EXP is blocked until you decide on your Lv {stale.Cap.Level} " +
                $"unlock '{stale.RequirementText}' (waiting {stale.DaysWaiting ?? 0} days).",
                ThemeKey.CardText1, 16);
            blocked.FontAttributes = FontAttributes.Bold;
            body.Children.Add(blocked);
        }
        body.Children.Add(Text(
            $"Your Lv {stale.Cap.Level} unlock '{stale.RequirementText}' has been waiting " +
            $"{stale.DaysWaiting ?? 0} days without being reached or completed.",
            ThemeKey.CardText1, 15));
        body.Children.Add(Text("Days to extend from today", ThemeKey.CardText2, 12));
        var days = (new Entry
        {
            Text = stale.RenewalPeriodDays.ToString(CultureInfo.InvariantCulture),
            Keyboard = Keyboard.Numeric
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(days);
        var validation = Text("", ThemeKey.CardText2, 12);
        body.Children.Add(validation);

        var extend = Button("Extend days", ThemeKey.SuccessButtonBackground);
        var replace = Button("Replace", ThemeKey.WarningButtonBackground);
        var today = Button(forCalculateExp ? "Cancel" : "Don't ask again today",
            ThemeKey.SecondaryButtonBackground);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End };
        footer.Children.Add(today);
        footer.Children.Add(replace);
        footer.Children.Add(extend);
        ViewportPopupHandle? popup = null;

        void Validate()
        {
            bool valid = int.TryParse((days.Text ?? "").ReplaceLineEndings("\n").Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) &&
                value is >= 1 and <= 3650;
            extend.IsEnabled = valid;
            extend.Text = valid ? $"Extend {value} days" : "Extend days";
            validation.Text = valid ? "" : "Enter 1 to 3650 days.";
        }
        days.TextChanged += (_, _) => Validate();
        Validate();

        extend.Clicked += async (_, _) =>
        {
            extend.IsEnabled = replace.IsEnabled = today.IsEnabled = false;
            try
            {
                int value = int.Parse((days.Text ?? "").ReplaceLineEndings("\n").Trim(),
                    CultureInfo.InvariantCulture);
                await service.ExtendAsync(stale.Cap, value);
                popup?.Close();
                completion.TrySetResult(true);
            }
            catch (Exception ex)
            {
                validation.Text = ex.Message;
                replace.IsEnabled = today.IsEnabled = true;
                Validate();
            }
        };
        replace.Clicked += async (_, _) =>
        {
            extend.IsEnabled = replace.IsEnabled = today.IsEnabled = false;
            bool retired = false;
            try
            {
                var placeholder = await service.RetireAsync(stale);
                retired = true;
                popup?.Close();
                await EscalationCapSetupPopup.ShowAsync(page, service, activities, placeholder);
                completion.TrySetResult(true);
            }
            catch (Exception ex)
            {
                if (retired)
                {
                    await ShowFailureAsync(page, ex.Message);
                    completion.TrySetResult(false);
                    return;
                }
                validation.Text = ex.Message;
                replace.IsEnabled = today.IsEnabled = true;
                Validate();
            }
        };
        today.Clicked += (_, _) =>
        {
            if (!forCalculateExp)
                EscalationCapSetupPopup.SuppressToday(stale.Cap.Username, stale.Cap.GameId);
            popup?.Close();
            completion.TrySetResult(false);
        };
        ViewportPopup.GuardInitialActions(footer);
        popup = ViewportPopup.Show(page, body, footer,
            Text("Renew escalation cap", ThemeKey.CardText1, 19), 600, 480);
        return completion.Task;
    }

    private static Label Text(string value, ThemeKey color, double size) =>
        (new Label { Text = value, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color);

    private static Button Button(string value, ThemeKey background) =>
        (new Button { Text = value, HeightRequest = 42, Padding = new Thickness(12, 0) })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

    private static async Task ShowFailureAsync(ModeThemedPage page, string message)
    {
        var done = new TaskCompletionSource();
        var close = Button("Close", ThemeKey.SecondaryButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page,
            Text(message, ThemeKey.CardText1, 13), close,
            Text("Could not open cap setup", ThemeKey.CardText1, 18), 500, 360);
        await done.Task;
    }
}
