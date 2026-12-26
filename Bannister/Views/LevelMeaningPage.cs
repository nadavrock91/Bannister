using Bannister.Models;
using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Bannister.Views;

public sealed class LevelMeaningPage : ModeThemedPage
{
    private readonly Game _game;
    private readonly LevelMeaningService _meanings;
    private readonly ExpService _exp;
    private readonly DatabaseService _db;
    private readonly bool _startGeneration;
    private readonly VerticalStackLayout _cards = new() { Spacing = 10 };
    private readonly Label _summary;
    private readonly Label _nextStep;
    private readonly Button _paste;
    private readonly Button _interview;
    private bool _loading;
    private bool _started;

    public LevelMeaningPage(Game game, LevelMeaningService meanings, ExpService exp,
        DatabaseService db, bool startGeneration = false)
    {
        _game = game; _meanings = meanings; _exp = exp; _db = db;
        _startGeneration = startGeneration;
        Title = $"Level meaning · {game.DisplayName}";
        _summary = PageText("Loading ladder…", ThemeKey.PageText2, 13);
        _nextStep = PageText("", ThemeKey.PageText2, 13);
        var heading = PageText("Level meaning", ThemeKey.PageText1, 24);
        heading.FontAttributes = FontAttributes.Bold;
        var generate = Button("Generate / Regenerate with LLM", ThemeKey.InfoButtonBackground);
        var calibrate = Button("Calibrate EXP", ThemeKey.InfoButtonBackground);
        var assess = Button("Assess my level (blind)", ThemeKey.InfoButtonBackground);
        assess.Clicked += async (_, _) =>
        {
            var services = Application.Current?.Handler?.MauiContext?.Services
                ?? throw new InvalidOperationException("App services are unavailable.");
            await Navigation.PushAsync(new BlindLevelAssessmentPage(_game,
                services.GetRequiredService<BlindLevelAssessmentService>(), _exp, _db,
                services.GetRequiredService<ActivityService>()));
        };
        _paste = Button("Paste ladder", ThemeKey.SecondaryButtonBackground);
        _interview = Button("Interview about this game", ThemeKey.InfoButtonBackground);
        _paste.IsEnabled = !_db.IsReadOnly;
        generate.Clicked += async (_, _) => await GenerateAsync();
        calibrate.Clicked += async (_, _) =>
        {
            if ((await _meanings.GetTiersAsync(_game.Username, _game.GameId)).Count != 10)
            {
                _nextStep.Text = "Define all ten level meaning tiers first, then calibrate EXP.";
                await GenerateAsync();
                return;
            }
            await Navigation.PushAsync(new ExpCalibrationPage(_game, _meanings, _db,
                ExpAwarder.Current, _exp,
                Application.Current?.Handler?.MauiContext?.Services.GetService<ExpCalibrationService>()
                    ?? throw new InvalidOperationException("EXP calibration service is unavailable.")));
        };
        _paste.Clicked += async (_, _) =>
        {
            if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
            if (await LevelMeaningImportFlow.PasteAsync(this, _game, _meanings)) await LoadAsync();
        };
        _interview.Clicked += async (_, _) =>
        {
            if (await ContextGameQuickInterview.ShowAsync(this, _game))
                await GenerateAsync();
        };
        var controls = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { generate, _paste, _interview, assess, calibrate } };
        var content = new VerticalStackLayout { Padding = 20, Spacing = 12,
            Children = { heading, _summary, controls, _nextStep, _cards } };
        Content = new ScrollView { Content = content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loading) return;
        await LoadAsync();
        if (!_started && _startGeneration)
        {
            _started = true;
            await GenerateAsync();
        }
    }

    private async Task GenerateAsync()
    {
        try
        {
            var points = await _meanings.GetGamePointsAsync(_game);
            int allPointCount = (await _meanings.GetGamePointsAsync(_game,
                includeAllVisibilities: true)).Count;
            _interview.Text = allPointCount == 0 ? "Interview about this game (recommended)" :
                ContextGameQuickInterview.HasPending(_game) ? "Continue interview about this game" :
                "Interview about this game";
            if (points.Count == 0)
                _nextStep.Text = allPointCount > 0
                    ? "This game's data points are hidden in the current mode. Switch to Both mode to include them."
                    : "No Context Game data points yet. Quick interview can give the LLM a better basis for this ladder.";
            var services = Application.Current?.Handler?.MauiContext?.Services
                ?? throw new InvalidOperationException("App services are unavailable.");
            var capTargets = (await services.GetRequiredService<EscalationCapService>()
                .GetCapsAsync(_game.Username, _game.GameId))
                .Select(cap => cap.TargetActivityId).ToHashSet();
            if (!await LlmExportVisibilityPrompt.ConfirmAsync(this, _game, _meanings,
                services.GetRequiredService<ActivityService>(),
                services.GetRequiredService<PrivacyModeService>(),
                activity => activity.IsActive || capTargets.Contains(activity.Id))) return;
            var prompt = await _meanings.BuildPromptAsync(_game);
            if (await ClipboardFeedback.CopyAsync(this, prompt, "Level meaning prompt copied to clipboard."))
            {
                _nextStep.Text = "Prompt copied. Paste it into your LLM, then click Paste ladder.";
                _paste.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground);
            }
            else _nextStep.Text = "Could not copy the prompt. Try Generate again.";
        }
        catch (Exception ex) { _nextStep.Text = ex.Message; }
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var tiers = await _meanings.GetTiersAsync(_game.Username, _game.GameId);
            var reflections = await _meanings.GetReflectionsAsync(_game.Username, _game.GameId);
            int level = (await _exp.GetProgressAsync(_game.Username, _game.GameId)).level;
            int current = LevelMeaningService.TierStart(level);
            int? next = LevelMeaningService.NextTier(level);
            _summary.Text = $"Lv {level} · {tiers.Count} of 10 tiers defined" +
                (_db.IsReadOnly ? " · View only on this secondary device" : "");
            _cards.Children.Clear();
            foreach (int start in new[] { 1, 10, 20, 30, 40, 50, 60, 70, 80, 90 })
            {
                var tier = tiers.FirstOrDefault(item => item.StartLevel == start) ?? new LevelMeaning
                { Username = _game.Username, GameId = _game.GameId, StartLevel = start };
                _cards.Children.Add(BuildCard(tier, reflections.Where(item => item.StartLevel == start),
                    start == current, start == next));
            }
        }
        catch (Exception ex)
        {
            _summary.Text = ex.Message;
            _cards.Children.Clear();
        }
        finally { _loading = false; }
    }

    private View BuildCard(LevelMeaning tier, IEnumerable<LevelMeaningReflection> reflections,
        bool current, bool next)
    {
        int end = tier.StartLevel == 1 ? 9 : tier.StartLevel == 90 ? 100 : tier.StartLevel + 9;
        var title = CardText($"Lv {tier.StartLevel}–{end} · " +
            (string.IsNullOrWhiteSpace(tier.Title) ? "Not defined" : tier.Title), ThemeKey.CardText1, 17);
        title.FontAttributes = FontAttributes.Bold;
        var badge = CardText(current ? "Your current tier" : next ? "Where you're heading" : "",
            ThemeKey.CardText2, 12);
        var details = new VerticalStackLayout { Spacing = 7, IsVisible = current || next };
        AddEditor("Title", tier.Title, value => tier.Title = value, false);
        AddEditor("In real life", tier.InRealLife, value => tier.InRealLife = value, true);
        AddEditor("How it feels", tier.HowItFeels, value => tier.HowItFeels = value, true);
        AddEditor("Someone at this level", tier.Example, value => tier.Example = value, true);
        AddEditor("What separates it from the next tier", tier.NextDifference,
            value => tier.NextDifference = value, true);
        if (tier.Id > 0)
        {
            details.Children.Add(CardText($"Source: {tier.Source} · Updated {tier.UpdatedAt.ToLocalTime():d}",
                ThemeKey.CardText3, 11));
        }
        foreach (var reflection in reflections)
            details.Children.Add(CardText($"{reflection.CreatedAt.ToLocalTime():d} · " +
                (reflection.DoesNotFeelTrue ? "Doesn't feel true yet · " : "Reflection · ") + reflection.Text,
                ThemeKey.CardText2, 12));
        var save = Button("Save this tier", ThemeKey.SuccessButtonBackground);
        save.IsEnabled = !_db.IsReadOnly;
        save.Clicked += async (_, _) =>
        {
            tier.Source = "edited by me";
            try { await _meanings.SaveTiersAsync([tier]); await LoadAsync(); }
            catch (Exception ex) { await DisplayAlert("Level meaning", ex.Message, "OK"); }
        };
        details.Children.Add(save);
        var expand = Button(details.IsVisible ? "Hide details" : "Show details", ThemeKey.SecondaryButtonBackground);
        expand.Clicked += (_, _) =>
        {
            details.IsVisible = !details.IsVisible;
            expand.Text = details.IsVisible ? "Hide details" : "Show details";
        };
        var layout = new VerticalStackLayout { Spacing = 5,
            Children = { badge, title, expand, details } };
        return (new Frame { Padding = 12, CornerRadius = 8, Content = layout })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty,
                current ? ThemeKey.HighlightIndigo : ThemeKey.Separator);

        void AddEditor(string label, string value, Action<string> update, bool multiline)
        {
            details.Children.Add(CardText(label, ThemeKey.CardText2, 12));
            if (multiline)
            {
                var editor = (new Editor { Text = value, AutoSize = EditorAutoSizeOption.TextChanges,
                    MinimumHeightRequest = 58, IsReadOnly = _db.IsReadOnly })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                    .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
                editor.TextChanged += (_, _) => update((editor.Text ?? "").ReplaceLineEndings("\n").Trim());
                details.Children.Add(editor);
            }
            else
            {
                var entry = (new Entry { Text = value, IsReadOnly = _db.IsReadOnly })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                    .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
                entry.TextChanged += (_, _) => update((entry.Text ?? "").ReplaceLineEndings("\n").Trim());
                details.Children.Add(entry);
            }
        }
    }

    private static Label PageText(string text, ThemeKey color, double size) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color);
    private static Label CardText(string text, ThemeKey color, double size) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color);
    private static Button Button(string text, ThemeKey color) =>
        (new Button { Text = text, HeightRequest = 40, Padding = new Thickness(12, 0) })
        .ThemeColor(VisualElement.BackgroundColorProperty, color)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
