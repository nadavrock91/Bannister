using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal static class EscalationLogForm
{
    public static async Task<bool> ShowAsync(ContentPage page, AuthService auth,
        GameService gamesService, ActivityService activitiesService,
        PrivacyModeService privacy, EscalationHistoryService history,
        DatabaseService database, string? initialGameId = null,
        string source = "manual")
    {
        var mode = privacy.GetDisplayMode(auth.CurrentUsername);
        var games = GameDisplayRules.Apply(
            await gamesService.GetGamesAsync(auth.CurrentUsername), mode);
        if (games.Count == 0)
        {
            await page.DisplayAlert("Log escalation", "No visible games are available.", "OK");
            return false;
        }

        var body = new VerticalStackLayout { Spacing = 10 };
        Label Label(string text) => (new Label { Text = text, FontSize = 15,
            FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, ThemeKey.CardText1);
        Editor Input(string placeholder, int height = 65) =>
            (new Editor { Placeholder = placeholder, AutoSize = EditorAutoSizeOption.TextChanges,
                MinimumHeightRequest = height, FontSize = 15, IsReadOnly = database.IsReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);

        body.Children.Add(Label("Game"));
        var gamePicker = (new Picker { Title = "Choose game",
            ItemsSource = games.Select(game => game.DisplayName).ToList() })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        gamePicker.SelectedIndex = Math.Max(0, games.FindIndex(game => game.GameId == initialGameId));
        body.Children.Add(gamePicker);

        body.Children.Add(Label("What was escalated"));
        var selectedHost = new ContentView();
        body.Children.Add(selectedHost);
        var chooseActivity = (new Button { Text = "Choose activity or general" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        body.Children.Add(chooseActivity);
        var activitySearch = Input("Filter activities", 50);
        activitySearch.IsVisible = false;
        body.Children.Add(activitySearch);
        var activityChoices = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        body.Children.Add(activityChoices);
        var activities = new List<Activity>();
        Activity? selectedActivity = null;

        void ShowSelection() => selectedHost.Content = selectedActivity == null
            ? Label("General escalation for this game")
            : ActivityNameView.Create(page, selectedActivity, fontSize: 16,
                imageSize: 52, rowHeight: 62, maximumWidth: 500, wrapName: true);
        void ShowChoices()
        {
            activityChoices.Children.Clear();
            var general = (new Button { Text = "General (whole game)" })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
            general.Clicked += (_, _) =>
            {
                selectedActivity = null;
                ShowSelection();
                activityChoices.IsVisible = activitySearch.IsVisible = false;
            };
            activityChoices.Children.Add(general);
            string filter = activitySearch.Text?.Trim() ?? "";
            foreach (var activity in activities.Where(item =>
                filter.Length == 0 || (!item.IsImageOnly &&
                    item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))))
            {
                var row = new Grid { ColumnDefinitions = { new(GridLength.Star),
                    new(GridLength.Auto) }, ColumnSpacing = 8 };
                row.Add(ActivityNameView.Create(page, activity, fontSize: 15,
                    imageSize: 48, rowHeight: 58, maximumWidth: 450, wrapName: true), 0, 0);
                var select = (new Button { Text = "Select" })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                    .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
                select.Clicked += (_, _) =>
                {
                    selectedActivity = activity;
                    ShowSelection();
                    activityChoices.IsVisible = activitySearch.IsVisible = false;
                };
                row.Add(select, 1, 0);
                activityChoices.Children.Add(row);
            }
        }
        chooseActivity.Clicked += (_, _) =>
        {
            bool show = !activityChoices.IsVisible;
            activityChoices.IsVisible = activitySearch.IsVisible = show;
            if (show) ShowChoices();
        };
        activitySearch.TextChanged += (_, _) => { if (activityChoices.IsVisible) ShowChoices(); };
        gamePicker.SelectedIndexChanged += async (_, _) =>
        {
            selectedActivity = null;
            ShowSelection();
            if (gamePicker.SelectedIndex < 0) return;
            var game = games[gamePicker.SelectedIndex];
            activities = (await activitiesService.GetActivitiesAsync(auth.CurrentUsername, game.GameId))
                .Where(activity => ActivityDisplayRules.IsVisible(activity, mode)).ToList();
            if (activityChoices.IsVisible) ShowChoices();
        };
        ShowSelection();
        activities = (await activitiesService.GetActivitiesAsync(auth.CurrentUsername,
            games[gamePicker.SelectedIndex].GameId))
            .Where(activity => ActivityDisplayRules.IsVisible(activity, mode)).ToList();

        body.Children.Add(Label("Type"));
        var typePicker = (new Picker { ItemsSource = EscalationHistoryService.Types.ToList(),
            SelectedIndex = 0 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(typePicker);
        body.Children.Add(Label("From → To"));
        var from = Input("From (for example: 3 sets)");
        var to = Input("To (for example: 4 sets)");
        body.Children.Add(from);
        body.Children.Add(to);
        body.Children.Add(Label("Optional note"));
        var note = Input("What changed?", 95);
        body.Children.Add(note);
        body.Children.Add(Label("Date"));
        var date = new DatePicker { Date = DateTime.Today };
        date.ThemeColor(DatePicker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        body.Children.Add(date);

        var footer = new HorizontalStackLayout { Spacing = 8,
            HorizontalOptions = LayoutOptions.End };
        var cancel = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var save = (new Button { Text = "Log escalation", IsEnabled = !database.IsReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var popup = ViewportPopup.Show(page, body, footer, Label("Log meaningful escalation"), 720, 790);
        cancel.Clicked += (_, _) => { popup.Close(); completion.TrySetResult(false); };
        save.Clicked += async (_, _) =>
        {
            if (gamePicker.SelectedIndex < 0 || typePicker.SelectedIndex < 0) return;
            save.IsEnabled = false;
            try
            {
                await history.LogAsync(new MeaningfulEscalationRecord
                {
                    Username = auth.CurrentUsername,
                    GameId = games[gamePicker.SelectedIndex].GameId,
                    ActivityId = selectedActivity?.Id,
                    Type = EscalationHistoryService.Types[typePicker.SelectedIndex],
                    FromValue = from.Text ?? "",
                    ToValue = to.Text ?? "",
                    Note = note.Text ?? "",
                    OccurredOn = date.Date,
                    Source = source
                });
                popup.Close();
                completion.TrySetResult(true);
            }
            catch (EscalationAlreadyCountedException)
            {
                await page.DisplayAlert("Escalation",
                    $"Already counted as an escalation in {games[gamePicker.SelectedIndex].DisplayName} this month", "OK");
                save.IsEnabled = true;
            }
            catch (Exception ex)
            {
                await page.DisplayAlert("Cannot log escalation", ex.Message, "OK");
                save.IsEnabled = true;
            }
        };
        return await completion.Task;
    }
}
