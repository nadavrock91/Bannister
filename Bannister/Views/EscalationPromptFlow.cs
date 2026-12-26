using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal static class EscalationPromptFlow
{
    public static async Task RecordAsync(ContentPage page, EscalationHistoryService history,
        string username, Activity activity, string gameName, string source,
        string type, string from, string to, string defaultFrom, string defaultTo)
    {
        try
        {
            await history.LogAsync(new MeaningfulEscalationRecord
            {
                Username = username, GameId = activity.Game, ActivityId = activity.Id,
                Type = type, FromValue = string.IsNullOrWhiteSpace(from) ? defaultFrom : from,
                ToValue = string.IsNullOrWhiteSpace(to) ? defaultTo : to,
                OccurredOn = DateTime.Today, Source = source
            });
        }
        catch (EscalationAlreadyCountedException)
        {
            await page.DisplayAlert("Escalation", $"Already counted as an escalation in {gameName} this month", "OK");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ESCALATION] {source}: {ex}");
            await page.DisplayAlert("Escalation was not recorded", ex.Message, "OK");
        }
    }

    public static async Task AskAfterGraduationAsync(ContentPage page,
        EscalationHistoryService history, string username, Activity activity,
        string gameName, int target, string frequency)
    {
        bool alreadyCounted = await history.HasActivityThisMonthAsync(username,
            activity.Game, activity.Id, DateTime.Today);
        var choice = new EscalationChoiceView(gameName, alreadyCounted);
        var body = new VerticalStackLayout { Spacing = 12 };
        body.Children.Add(ActivityNameView.Create(page, activity, fontSize: 21,
            imageSize: 84, rowHeight: 98, wrapName: true));
        body.Children.Add(choice.Content);
        var footer = new HorizontalStackLayout { Spacing = 8,
            HorizontalOptions = LayoutOptions.End };
        var done = (new Button { Text = "Continue" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(done);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var popup = ViewportPopup.Show(page, body, footer, maximumWidth: 620, maximumHeight: 650);
        done.Clicked += (_, _) => { popup.Close(); completed.TrySetResult(); };
        await completed.Task;
        if (choice.IsYes)
            await RecordAsync(page, history, username, activity, gameName,
                "habit-graduation", choice.Type, choice.From, choice.To,
                "Habit in progress", $"Graduated after {target} {frequency.ToLowerInvariant()} periods");
    }
}
