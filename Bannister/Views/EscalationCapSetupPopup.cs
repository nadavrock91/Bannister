using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public static class EscalationCapSetupPopup
{
    private static readonly HashSet<string> DeferredMilestones = new(StringComparer.Ordinal);
    private static readonly object DeferredMilestonesLock = new();

    public static bool DeferredThisSession(string username, string gameId, int level)
    {
        lock (DeferredMilestonesLock)
            return DeferredMilestones.Contains($"{username}:{gameId}:{level}");
    }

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
        condition.HeightRequest = 86;
        var conditionMask = (new Label { Text = "🔒 Private activity · tap 👁 to edit",
            IsVisible = true, VerticalTextAlignment = TextAlignment.Center,
            Padding = new Thickness(8) })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, ThemeKey.InputText);
        var revealCondition = Button("👁", ThemeKey.SecondaryButtonBackground);
        revealCondition.IsVisible = false;
        revealCondition.Clicked += (_, _) =>
        {
            conditionMask.IsVisible = !conditionMask.IsVisible;
            revealCondition.Text = conditionMask.IsVisible ? "👁" : "Hide";
        };
        var conditionRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            HeightRequest = 86 };
        conditionRow.Add(condition, 0, 0);
        conditionRow.Add(conditionMask, 0, 0);
        conditionRow.Add(revealCondition, 1, 0);
        var unlockVisual = new ContentView();
        var activityLabel = Label("Target activity", FontAttributes.Bold);
        var activityPicker = Picker("Choose an activity");
        var selectedActivityVisual = new VerticalStackLayout { Spacing = 3 };
        var amountLabel = Label("Required amount", FontAttributes.Bold);
        var amount = Entry(cap.RequiredAmount.ToString(CultureInfo.InvariantCulture), "1", Keyboard.Numeric);
        var validation = Label("", FontAttributes.None, ThemeKey.CardText2);
        List<Activity> candidates = [];

        var tierHeading = Label($"Lv {cap.Level} escalation cap", FontAttributes.Bold, ThemeKey.CardText1, 18);
        body.Children.Add(tierHeading);
        body.Children.Add(Label("Requirement type", FontAttributes.Bold));
        body.Children.Add(typePicker);
        body.Children.Add(conditionLabel);
        body.Children.Add(conditionRow);
        body.Children.Add(unlockVisual);
        body.Children.Add(activityLabel);
        body.Children.Add(activityPicker);
        body.Children.Add(selectedActivityVisual);
        activityPicker.SelectedIndexChanged += (_, _) =>
        {
            selectedActivityVisual.Children.Clear();
            int index = activityPicker.SelectedIndex;
            if (index >= 0 && index < candidates.Count)
                selectedActivityVisual.Children.Add(ActivityNameView.Create(page, candidates[index]));
        };
        body.Children.Add(amountLabel);
        body.Children.Add(amount);
        body.Children.Add(validation);
        var guidance = Label("", FontAttributes.None, ThemeKey.CardText2);
        var steps = Label("1. Copy interview prompt · 2. Paste conversation · 3. Paste extraction answer",
            FontAttributes.Bold, ThemeKey.CardText1);
        var quickInterview = Button("Interview about this game", ThemeKey.InfoButtonBackground);
        var pasteRecommendation = Button("Paste recommendation", ThemeKey.SecondaryButtonBackground);
        var interviewPanel = new VerticalStackLayout { Spacing = 6, Children = { steps, quickInterview } };
        body.Children.Add(guidance);
        body.Children.Add(interviewPanel);
        body.Children.Add(pasteRecommendation);

        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        var later = Button("Later", ThemeKey.SecondaryButtonBackground);
        var optOut = Button("Opt out for this game", ThemeKey.ErrorButtonBackground);
        var today = Button("Don't ask again today", ThemeKey.WarningButtonBackground);
        var consult = Button("Consult LLM", ThemeKey.InfoButtonBackground);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End };
        footer.Children.Add(optOut);
        footer.Children.Add(today);
        footer.Children.Add(consult);
        footer.Children.Add(later);
        footer.Children.Add(save);
        ViewportPopupHandle? popup = null;

        async Task RefreshConsultAsync()
        {
            var game = (await Resolve<GameService>().GetGamesAsync(cap.Username))
                .FirstOrDefault(item => item.GameId == cap.GameId);
            var points = game == null ? new List<CompanionDataPoint>()
                : await Resolve<LevelMeaningService>().GetGamePointsAsync(game);
            int totalPoints = game == null ? 0 :
                (await Resolve<LevelMeaningService>().GetGamePointsAsync(game, includeAllVisibilities: true)).Count;
            bool hasPoints = points.Count > 0;
            interviewPanel.IsVisible = true;
            pasteRecommendation.IsVisible = hasPoints;
            consult.IsVisible = hasPoints;
            guidance.Text = hasPoints
                ? $"{points.Count} game data point{(points.Count == 1 ? "" : "s")} available for recommendations."
                : totalPoints > 0
                    ? "This game's data points are hidden in the current mode. Switch to Both mode to use them for recommendations."
                : "There are no data points for this game yet. A quick interview will collect context first.";
            quickInterview.Text = ContextGameQuickInterview.HasPending(cap)
                ? "Continue interview about this game"
                : totalPoints == 0 ? "Interview about this game (recommended)" : "Interview about this game";
        }

        consult.Clicked += async (_, _) =>
        {
            var game = (await Resolve<GameService>().GetGamesAsync(cap.Username))
                .FirstOrDefault(item => item.GameId == cap.GameId);
            if (game == null) return;
            var capTargets = (await Resolve<EscalationCapService>()
                .GetCapsAsync(cap.Username, cap.GameId))
                .Select(item => item.TargetActivityId).ToHashSet();
            if (!await LlmExportVisibilityPrompt.ConfirmAsync(page, game,
                Resolve<LevelMeaningService>(), activities, Resolve<PrivacyModeService>(),
                activity => activity.IsActive || activity.HasLevelCap || capTargets.Contains(activity.Id))) return;
            var prompt = await EscalationRecommendationFlow.BuildPromptAsync(cap);
            if (prompt == null) { await RefreshConsultAsync(); return; }
            if (await ClipboardFeedback.CopyAsync(page, prompt, "Recommendation prompt copied to clipboard."))
            {
                guidance.Text = "Prompt copied. Paste it into your LLM, then click Paste recommendation.";
                pasteRecommendation.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground);
            }
            else
                guidance.Text = "Could not copy the recommendation prompt. Click Consult LLM to try again.";
        };
        pasteRecommendation.Clicked += async (_, _) =>
        {
            await EscalationRecommendationFlow.PasteAsync(page, cap, async recommendation =>
            {
                if (recommendation.TargetActivityId > 0)
                    await LoadActivitiesAsync();
                typePicker.SelectedIndex = Array.IndexOf(Types, recommendation.Type);
                condition.Text = recommendation.Type == LevelCapRequirementType.UnlockOnce ? recommendation.Subject : "";
                amount.Text = recommendation.Amount.ToString(CultureInfo.InvariantCulture);
                if (recommendation.Type != LevelCapRequirementType.UnlockOnce)
                {
                    activityPicker.SelectedIndex = candidates.FindIndex(activity =>
                        recommendation.TargetActivityId > 0
                            ? activity.Id == recommendation.TargetActivityId
                            : string.Equals(activity.Name, recommendation.Subject, StringComparison.OrdinalIgnoreCase));
                }
                Refresh();
                if (recommendation.Type != LevelCapRequirementType.UnlockOnce && activityPicker.SelectedIndex < 0)
                    validation.Text = $"Unknown activity '{recommendation.Subject}'. Choose a target activity.";
            });
        };
        quickInterview.Clicked += async (_, _) =>
        {
            string? copyMessage = null;
            bool applied = await ContextGameQuickInterview.ShowAsync(page, cap,
                message => copyMessage = message);
            await RefreshConsultAsync();
            if (applied)
                guidance.Text = "Interview data points are available. Consult LLM to get cap recommendations.";
            else if (copyMessage != null)
            {
                guidance.Text = copyMessage;
                quickInterview.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground);
            }
        };

        async Task LoadActivitiesAsync()
        {
            var unlockActivity = cap.TargetActivityId > 0
                ? await activities.GetActivityAsync(cap.TargetActivityId) : null;
            conditionMask.IsVisible = unlockActivity?.IsImageOnly == true;
            revealCondition.IsVisible = unlockActivity?.IsImageOnly == true;
            unlockVisual.Content = unlockActivity?.IsImageOnly == true
                ? ActivityNameView.Create(page, unlockActivity) : null;
            candidates = (await activities.GetActivitiesIncludingInactiveAsync(cap.Username))
                .Where(activity => activity.Game == cap.GameId && activity.IsActive && !activity.IsLevelUnlock)
                .OrderBy(activity => activity.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            activityPicker.ItemsSource = candidates.Select(activity => ActivityNameView.Text(activity)).ToList();
            int selected = candidates.FindIndex(activity => activity.Id == cap.TargetActivityId);
            activityPicker.SelectedIndex = selected >= 0 ? selected : (candidates.Count > 0 ? 0 : -1);
            Refresh();
        }

        void Refresh()
        {
            var type = Types[Math.Max(0, typePicker.SelectedIndex)];
            bool unlock = type == LevelCapRequirementType.UnlockOnce;
            conditionLabel.IsVisible = conditionRow.IsVisible = unlock;
            unlockVisual.IsVisible = unlock && unlockVisual.Content != null;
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
        later.Clicked += (_, _) =>
        {
            lock (DeferredMilestonesLock)
                DeferredMilestones.Add($"{cap.Username}:{cap.GameId}:{cap.Level}");
            popup?.Close();
            completion.TrySetResult(false);
        };
        today.Clicked += (_, _) =>
        {
            SuppressToday(cap.Username, cap.GameId);
            popup?.Close();
            completion.TrySetResult(false);
        };
        optOut.Clicked += async (_, _) =>
        {
            bool confirmed = await ConfirmOptOutAsync(page);
            if (!confirmed) return;
            var games = Resolve<GameService>();
            var game = (await games.GetGamesAsync(cap.Username)).FirstOrDefault(x => x.GameId == cap.GameId);
            if (game == null) { validation.Text = "Game not found."; return; }
            game.UseEscalationCaps = false;
            await games.UpdateGameAsync(game);
            popup?.Close();
            completion.TrySetResult(false);
        };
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
                lock (DeferredMilestonesLock)
                    DeferredMilestones.Remove($"{cap.Username}:{cap.GameId}:{cap.Level}");
                popup?.Close();
                completion.TrySetResult(true);
            }
            catch (Exception ex)
            {
                validation.Text = $"Could not save: {ex.Message}";
            }
        };

        ViewportPopup.GuardInitialActions(footer);
        popup = ViewportPopup.Show(page, body, footer,
            Label("Set up escalation cap", FontAttributes.Bold, ThemeKey.CardText1, 19), 560, 680);
        _ = LoadTierHeadingAsync();
        _ = LoadActivitiesAsync();
        _ = RefreshConsultAsync();
        Refresh();
        return completion.Task;

        async Task LoadTierHeadingAsync()
        {
            try
            {
                var tier = (await Resolve<LevelMeaningService>().GetTiersAsync(cap.Username, cap.GameId))
                    .FirstOrDefault(item => item.StartLevel == LevelMeaningService.TierStart(cap.Level));
                if (tier != null && !string.IsNullOrWhiteSpace(tier.Title))
                    tierHeading.Text = $"Lv {cap.Level} unlock: becoming {tier.Title}";
            }
            catch (Exception ex) { guidance.Text = ex.Message; }
        }
    }

    public static bool SuppressedToday(string username, string gameId) =>
        Preferences.Default.Get(SuppressionKey(username, gameId), "") == DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static void SuppressToday(string username, string gameId) =>
        Preferences.Default.Set(SuppressionKey(username, gameId), DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private static string SuppressionKey(string username, string gameId) =>
        $"escalation_prompt_suppressed_{username}_{gameId}";

    private static Task<bool> ConfirmOptOutAsync(ModeThemedPage page)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = Label("Turn off escalation caps for this game? You can turn them back on in Level Caps.",
            FontAttributes.None, ThemeKey.CardText1, 15);
        var keep = Button("Keep on", ThemeKey.SecondaryButtonBackground);
        var turnOff = Button("Turn off", ThemeKey.ErrorButtonBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End,
            Children = { keep, turnOff } };
        ViewportPopupHandle? popup = null;
        keep.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(false); };
        turnOff.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(true); };
        ViewportPopup.GuardInitialActions(footer);
        popup = ViewportPopup.Show(page, message, footer,
            Label("Turn off escalation caps?", FontAttributes.Bold, ThemeKey.CardText1, 18), 500, 320);
        return result.Task;
    }

    private static T Resolve<T>() where T : class =>
        (T?)Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(T))
        ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered.");

    private static Label Label(string text, FontAttributes attributes,
        ThemeKey color = ThemeKey.CardText2, double size = 12) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes })
        .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, color);

    private static Editor Entry(string text, string placeholder, Keyboard? keyboard = null) =>
        (new Editor { Text = text, Placeholder = placeholder, Keyboard = keyboard ?? Keyboard.Default,
            AutoSize = EditorAutoSizeOption.TextChanges })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Microsoft.Maui.Controls.Editor.PlaceholderColorProperty, ThemeKey.InputText);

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
