using Bannister.Models;
using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Storage;

namespace Bannister.Views;

public partial class ActivityGamePage
{
    private Label? _levelMeaningTitle;
    private Button? _levelMeaningButton;
    private Button? _calibrateExpButton;
    private bool _showingLevelMeaningReflection;

    private LevelMeaningService MeaningService =>
        Application.Current?.Handler?.MauiContext?.Services.GetService<LevelMeaningService>()
        ?? throw new InvalidOperationException("Level meaning service is unavailable.");

    private void ConfigureLevelMeaningTitle()
    {
        _levelMeaningTitle = (new Label
        {
            Text = "What does this level mean? Define it",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await OpenLevelMeaningAsync(_levelMeaningTitle?.Text?.StartsWith("What does", StringComparison.Ordinal) == true);
        _levelMeaningTitle.GestureRecognizers.Add(tap);
        expBarView.SetSubtitle(_levelMeaningTitle);
    }

    private void AddLevelMeaningButton(VerticalStackLayout stack)
    {
        _levelMeaningButton = (new Button { Text = "Level meaning", CornerRadius = 8, FontSize = 13 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _levelMeaningButton.Clicked += async (_, _) => await OpenLevelMeaningAsync(false);
        stack.Children.Add(_levelMeaningButton);
        var assess = (new Button { Text = "Assess my level (blind)", CornerRadius = 8, FontSize = 13 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        assess.Clicked += async (_, _) =>
        {
            if (_isGroupingMode || _game == null) return;
            var services = Application.Current?.Handler?.MauiContext?.Services
                ?? throw new InvalidOperationException("App services are unavailable.");
            await Navigation.PushAsync(new BlindLevelAssessmentPage(_game,
                services.GetRequiredService<BlindLevelAssessmentService>(), _exp, _db,
                services.GetRequiredService<ActivityService>()));
        };
        stack.Children.Add(assess);
    }

    private void AddExpCalibrationButton(VerticalStackLayout stack)
    {
        _calibrateExpButton = (new Button { Text = "Calibrate EXP", CornerRadius = 8, FontSize = 13 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _calibrateExpButton.Clicked += async (_, _) =>
        {
            if (_isGroupingMode || _game == null) return;
            try
            {
                if ((await MeaningService.GetTiersAsync(_auth.CurrentUsername, _game.GameId)).Count != 10)
                {
                    await OpenLevelMeaningAsync(true);
                    return;
                }
                await Navigation.PushAsync(new ExpCalibrationPage(_game, MeaningService, _db,
                    ExpAwarder.Current, _exp,
                    Application.Current?.Handler?.MauiContext?.Services.GetService<ExpCalibrationService>()
                        ?? throw new InvalidOperationException("EXP calibration service is unavailable.")));
            }
            catch (Exception ex) { await DisplayAlert("Calibrate EXP", ex.Message, "OK"); }
        };
        stack.Children.Add(_calibrateExpButton);
    }

    private async Task OpenLevelMeaningAsync(bool startGeneration)
    {
        if (_isGroupingMode || _game == null) return;
        await Navigation.PushAsync(new LevelMeaningPage(_game, MeaningService, _exp, _db, startGeneration));
    }

    private async Task RefreshLevelMeaningTitleAsync()
    {
        if (_levelMeaningTitle == null) return;
        _levelMeaningTitle.IsVisible = !_isGroupingMode;
        if (_isGroupingMode || _game == null) return;
        try
        {
            int tierStart = LevelMeaningService.TierStart(_currentLevel);
            var meaning = (await MeaningService.GetTiersAsync(_auth.CurrentUsername, _game.GameId))
                .FirstOrDefault(item => item.StartLevel == tierStart);
            _levelMeaningTitle.Text = meaning == null || string.IsNullOrWhiteSpace(meaning.Title)
                ? $"What does Lv {_currentLevel} mean? Define it"
                : meaning.Title;
        }
        catch (Exception ex)
        {
            _levelMeaningTitle.Text = ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase)
                ? "Fresh sync needed for level meaning"
                : "Level meaning unavailable";
        }
    }

    private async Task CheckTierCrossingAsync()
    {
        if (_isGroupingMode || _game == null || _showingLevelMeaningReflection) return;
        string key = $"level_meaning_seen:{_auth.CurrentUsername}:{_game.GameId}";
        int level = (await _exp.GetProgressAsync(_auth.CurrentUsername, _game.GameId)).level;
        int tier = LevelMeaningService.TierStart(level);
        int previous = Preferences.Default.Get(key, 0);
        if (previous == 0 || tier <= previous)
        {
            Preferences.Default.Set(key, tier);
            return;
        }
        try
        {
            var meaning = (await MeaningService.GetTiersAsync(_auth.CurrentUsername, _game.GameId))
                .FirstOrDefault(item => item.StartLevel == tier);
            Preferences.Default.Set(key, tier);
            if (meaning != null)
                await ShowTierReflectionAsync(meaning);
        }
        catch (InvalidOperationException ex) when (_db.IsReadOnly &&
            ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert("Fresh sync required", ex.Message, "OK");
        }
    }

    private async Task ShowTierReflectionAsync(LevelMeaning meaning)
    {
        _showingLevelMeaningReflection = true;
        var completion = new TaskCompletionSource();
        var body = new VerticalStackLayout { Spacing = 9 };
        body.Children.Add(CardText($"Lv {meaning.StartLevel} · {meaning.Title}", 19, ThemeKey.CardText1));
        body.Children.Add(CardText("In real life", 12, ThemeKey.CardText2));
        body.Children.Add(CardText(meaning.InRealLife, 14, ThemeKey.CardText1));
        body.Children.Add(CardText("How it feels", 12, ThemeKey.CardText2));
        body.Children.Add(CardText(meaning.HowItFeels, 14, ThemeKey.CardText1));
        body.Children.Add(CardText("Does this feel true about you right now? What changed?", 13, ThemeKey.CardText2));
        var reflection = (new Editor { Placeholder = "Write a reflection…",
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 100,
            IsVisible = !_db.IsReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(reflection);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var skip = ReflectionButton(_db.IsReadOnly ? "Close" : "Skip", ThemeKey.SecondaryButtonBackground);
        footer.Children.Add(skip);
        Button? mismatch = null;
        Button? save = null;
        if (!_db.IsReadOnly)
        {
            mismatch = ReflectionButton("Doesn't feel true yet", ThemeKey.WarningButtonBackground);
            save = ReflectionButton("Save", ThemeKey.SuccessButtonBackground);
            save.IsEnabled = false;
            reflection.TextChanged += (_, _) => save.IsEnabled =
                !string.IsNullOrWhiteSpace((reflection.Text ?? "").ReplaceLineEndings("\n"));
            footer.Children.Add(mismatch);
            footer.Children.Add(save);
        }
        ViewportPopupHandle? popup = null;
        void Close() { popup?.Close(); completion.TrySetResult(); }
        skip.Clicked += (_, _) => Close();
        async Task SaveAsync(bool doesNotFeelTrue)
        {
            try
            {
                await MeaningService.SaveReflectionAsync(new LevelMeaningReflection
                {
                    Username = _auth.CurrentUsername, GameId = meaning.GameId,
                    StartLevel = meaning.StartLevel, DoesNotFeelTrue = doesNotFeelTrue,
                    Text = string.IsNullOrWhiteSpace(reflection.Text)
                        ? (doesNotFeelTrue ? "Doesn't feel true yet." : "")
                        : reflection.Text.ReplaceLineEndings("\n").Trim()
                });
                Close();
            }
            catch (Exception ex) { await DisplayAlert("Level reflection", ex.Message, "OK"); }
        }
        if (mismatch != null) mismatch.Clicked += async (_, _) => await SaveAsync(true);
        if (save != null) save.Clicked += async (_, _) => await SaveAsync(false);
        popup = ViewportPopup.Show(this, body, footer, maximumWidth: 570, maximumHeight: 660);
        try { await completion.Task; }
        finally { _showingLevelMeaningReflection = false; }
    }

    private static Label CardText(string text, double size, ThemeKey color) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color);
    private static Button ReflectionButton(string text, ThemeKey background) =>
        (new Button { Text = text, HeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
