using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal static class LlmExportVisibilityPrompt
{
    public static async Task<bool> ConfirmAsync(
        ModeThemedPage page, Game game, LevelMeaningService meanings,
        ActivityService activities, PrivacyModeService privacy,
        Func<Activity, bool> includeActivity)
    {
        var mode = privacy.GetDisplayMode(game.Username);
        if (mode == ActivityDisplayMode.All) return true;

        var allPoints = await meanings.GetGamePointsAsync(game, includeAllVisibilities: true);
        var byId = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase)
        {
            [game.GameId] = game
        };
        int omittedPoints = allPoints.Count(point =>
            !CompanionService.IsVisibleInDisplayMode(point, byId, mode));

        var activityRows = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(activity => activity.Game == game.GameId && includeActivity(activity)).ToList();
        int omittedActivities = activityRows.Count(activity => !ActivityDisplayRules.IsVisible(activity, mode));
        if (omittedPoints == 0 && omittedActivities == 0) return true;

        string modeName = mode == ActivityDisplayMode.PrivateOnly ? "Private" : "Public";
        string activityCount = omittedActivities == 0 ? "" : $" and {omittedActivities} activities";
        string message = "This game has both private and public items. " +
            $"In {modeName} mode, {omittedPoints} data points{activityCount} are left out of this prompt. " +
            "You might want to do this in Both mode to account for everything.";

        var completion = new TaskCompletionSource<bool>();
        var body = (new Label { Text = message, LineBreakMode = LineBreakMode.WordWrap, FontSize = 14 })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var header = (new Label { Text = "Items left out of this prompt", FontSize = 18,
            FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var continueButton = (new Button { Text = "Continue anyway" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancelButton = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancelButton, continueButton } };
        var popup = ViewportPopup.Show(page, body, footer, header,
            maximumWidth: 550, maximumHeight: 360);
        continueButton.Clicked += (_, _) => { popup.Close(); completion.TrySetResult(true); };
        cancelButton.Clicked += (_, _) => { popup.Close(); completion.TrySetResult(false); };
        return await completion.Task;
    }
}
