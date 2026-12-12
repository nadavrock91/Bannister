using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal static class LevelMeaningImportFlow
{
    public static async Task<bool> PasteAsync(ModeThemedPage page, Game game,
        LevelMeaningService service)
    {
        if (Resolve<DatabaseService>(page).IsReadOnly)
        {
            ReadOnlyModeNotifier.ShowBlockedWriteMessage();
            return false;
        }
        var games = await Resolve<GameService>(page).GetGamesAsync(game.Username);
        return await LlmTableImportFlow.RunAsync(page, new LlmTableImportRequest<LevelMeaning>
        {
            BuildPrompt = _ => "",
            SkipPromptStep = true,
            CopiedMessage = "",
            PasteTitle = "Paste level meaning ladder",
            PasteInstructions = $"Paste the ten-tier ladder for {game.DisplayName}. You can edit each selected tier before saving.",
            ValidateBeforeReviewAsync = async answer =>
            {
                bool valid = await LlmImportHeader.ValidateAsync(answer, "GAME",
                    game.GameId, game.DisplayName, "Game mismatch", "Unverified game",
                    key => Task.FromResult(games.FirstOrDefault(item =>
                        string.Equals(item.GameId, key, StringComparison.OrdinalIgnoreCase))?.DisplayName),
                    (title, message) => page.DisplayAlert(title, message, "Continue", "Cancel"));
                if (!valid) return false;
                string? today = answer.ReplaceLineEndings("\n").Split('\n')
                    .Select(line => line.Trim())
                    .FirstOrDefault(line => line.StartsWith("TODAY|", StringComparison.OrdinalIgnoreCase));
                if (today != null)
                    await page.DisplayAlert("Where you are today", today[6..].Trim(), "Review tiers");
                return true;
            },
            Parse = answer => Parse(answer, game),
            ShowReview = true,
            ReviewTitle = "Review and edit level meanings",
            ReviewPrimaryText = tier => $"Lv {tier.StartLevel}: {tier.Title}",
            ReviewSecondaryText = tier => $"In real life: {tier.InRealLife}\nHow it feels: {tier.HowItFeels}",
            ReviewEditor = EditTier,
            ApplyButtonText = "Save selected tiers",
            ApplyAsync = async rows =>
            {
                var previous = (await service.GetTiersAsync(game.Username, game.GameId))
                    .ToDictionary(tier => tier.StartLevel);
                var changed = rows.Where(tier =>
                    !previous.TryGetValue(tier.StartLevel, out var old) || !SameMeaning(old, tier))
                    .ToList();
                await service.SaveTiersAsync(rows);

                string category = $"{game.DisplayName.Trim()} level meaning";
                var requests = changed.Select(tier => new IdeaLogRequest
                {
                    Username = game.Username,
                    Category = category,
                    IsLlmSource = false,
                    Title = $"{game.DisplayName} · Lv {tier.StartLevel}–{TierEnd(tier.StartLevel)} '{tier.Title}'",
                    Body = $"In real life: {tier.InRealLife}\nFeels like: {tier.HowItFeels}\nSomeone at this level: {tier.Example}\nWhat separates it from the next tier: {tier.NextDifference}"
                });
                var result = await Resolve<IdeaLoggerService>(page).LogBatchSilentAsync(requests);
                string message = $"{rows.Count} tiers saved. {result.SavedCount} ideas logged to '{category}'.";
                if (result.Failures.Count > 0)
                    message += $"\n{result.Failures.Count} ideas could not be logged: {result.Failures[0].Error}";
                await ShowResultAsync(page, message);
            }
        });
    }

    private static bool SameMeaning(LevelMeaning left, LevelMeaning right) =>
        string.Equals(left.Title, right.Title, StringComparison.Ordinal) &&
        string.Equals(left.InRealLife, right.InRealLife, StringComparison.Ordinal) &&
        string.Equals(left.HowItFeels, right.HowItFeels, StringComparison.Ordinal) &&
        string.Equals(left.Example, right.Example, StringComparison.Ordinal) &&
        string.Equals(left.NextDifference, right.NextDifference, StringComparison.Ordinal);

    private static int TierEnd(int start) => start == 90 ? 100 : start == 1 ? 9 : start + 9;

    private static async Task ShowResultAsync(ModeThemedPage page, string message)
    {
        var title = (new Label { Text = "Level meanings saved", FontSize = 18,
            FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var body = (new Label { Text = message, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var ok = (new Button { Text = "OK" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var closed = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        ok.Clicked += (_, _) => { popup?.Close(); closed.TrySetResult(); };
        popup = ViewportPopup.Show(page, body, ok, title, 520, 340);
        await closed.Task;
    }

    private static LlmTableParseResult<LevelMeaning> Parse(string response, Game game)
    {
        var parsed = LlmTableImportFlow.ParsePipeRows(response.ReplaceLineEndings("\n"), (parts, line) =>
        {
            if (!string.Equals(parts[0].Trim(), "TIER", StringComparison.OrdinalIgnoreCase))
                return new LlmPipeRowResult<LevelMeaning>(false);
            if (parts.Length != 7 || !int.TryParse(parts[1].Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int start) ||
                !(start == 1 || start is >= 10 and <= 90 && start % 10 == 0))
                return new(true, Error: $"Line {line}: expected TIER|valid start level|title|real life|feeling|example|next difference.");
            return new(true, new LevelMeaning
            {
                Username = game.Username, GameId = game.GameId, StartLevel = start,
                Title = parts[2].Trim(), InRealLife = parts[3].Trim(),
                HowItFeels = parts[4].Trim(), Example = parts[5].Trim(),
                NextDifference = parts[6].Trim(), Source = "LLM"
            });
        });
        var errors = parsed.Errors.ToList();
        if (!response.ReplaceLineEndings("\n").Split('\n')
            .Any(line => line.Trim().StartsWith("TODAY|", StringComparison.OrdinalIgnoreCase)))
            errors.Add("The answer needs a TODAY|At Lv … line.");
        int[] expected = [1, 10, 20, 30, 40, 50, 60, 70, 80, 90];
        if (parsed.Rows.Count != expected.Length ||
            !parsed.Rows.Select(item => item.StartLevel).Order().SequenceEqual(expected))
            errors.Add("The answer must contain exactly one tier at each start level: 1, 10, 20, …, 90.");
        if (parsed.Rows.Any(item => string.IsNullOrWhiteSpace(item.Title) ||
            string.IsNullOrWhiteSpace(item.InRealLife) || string.IsNullOrWhiteSpace(item.HowItFeels) ||
            string.IsNullOrWhiteSpace(item.Example) || string.IsNullOrWhiteSpace(item.NextDifference)))
            errors.Add("Every tier needs all five descriptions.");
        return new(parsed.Rows, errors);
    }

    private static View EditTier(LevelMeaning tier)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        Add("Title", tier.Title, value => tier.Title = value, false);
        Add("In real life", tier.InRealLife, value => tier.InRealLife = value, true);
        Add("How it feels", tier.HowItFeels, value => tier.HowItFeels = value, true);
        Add("Someone at this level", tier.Example, value => tier.Example = value, true);
        Add("What separates it from the next tier", tier.NextDifference,
            value => tier.NextDifference = value, true);
        return stack;

        void Add(string title, string value, Action<string> update, bool multiline)
        {
            void Apply(string text)
            {
                string normalized = text.ReplaceLineEndings("\n").Trim();
                if (!string.Equals(normalized, value, StringComparison.Ordinal))
                    tier.Source = "edited by me";
                update(normalized);
            }
            stack.Children.Add((new Label { Text = title, FontSize = 11 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            if (multiline)
            {
                var editor = (new Editor { Text = value, AutoSize = EditorAutoSizeOption.TextChanges,
                    MinimumHeightRequest = 50 })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                    .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
                editor.TextChanged += (_, _) => Apply(editor.Text ?? "");
                stack.Children.Add(editor);
            }
            else
            {
                var entry = (new Entry { Text = value })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                    .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
                entry.TextChanged += (_, _) => Apply(entry.Text ?? "");
                stack.Children.Add(entry);
            }
        }
    }

    private static T Resolve<T>(Page page) where T : class =>
        (T?)page.Handler?.MauiContext?.Services.GetService(typeof(T))
        ?? throw new InvalidOperationException($"{typeof(T).Name} is unavailable.");
}
