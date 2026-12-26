using System.Globalization;
using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal sealed class ActivityExpRecommendation
{
    public string RewardType { get; set; } = "Fixed";
    public double Amount { get; set; }
    public int MeaningfulLevel { get; set; } = 20;
    public int? CustomExp { get; set; }
    public int? StopLevel { get; set; }
    public string TypeReason { get; set; } = "";
    public string StopReason { get; set; } = "";
}

internal static class ActivityExpRecommendationFlow
{
    private static T Resolve<T>(ModeThemedPage page) where T : notnull =>
        (Application.Current?.Handler?.MauiContext?.Services
            ?? throw new InvalidOperationException("App services are unavailable."))
            .GetRequiredService<T>();

    public static async Task CopyAsync(ModeThemedPage page, string gameId, Activity draft)
    {
        var games = await Resolve<GameService>(page).GetGamesAsync(draft.Username);
        var game = games.FirstOrDefault(item => item.GameId == gameId);
        if (game == null) { await page.DisplayAlert("Game unavailable", "Select a game first.", "OK"); return; }
        var meanings = Resolve<LevelMeaningService>(page);
        var activities = Resolve<ActivityService>(page);
        var privacy = Resolve<PrivacyModeService>(page);
        if (!await LlmExportVisibilityPrompt.ConfirmAsync(page, game, meanings, activities,
            privacy, item => item.IsActive && item.Id != draft.Id)) return;
        var mode = privacy.GetDisplayMode(game.Username);
        var others = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(item => item.Game == game.GameId && item.Id != draft.Id && item.IsActive &&
                ActivityDisplayRules.IsVisible(item, mode)).ToList();
        var logs = await Resolve<DatabaseService>(page).GetExpLogsForGameAsync(game.Username, game.GameId);
        var recent = logs.Where(item => item.KnownLoggedAt is DateTime date &&
            date >= DateTime.UtcNow.AddDays(-30))
            .GroupBy(item => item.ActivityId).ToDictionary(group => group.Key,
                group => (Count: group.Count(), Exp: group.Sum(item => item.DeltaExp)));
        var exp = Resolve<ExpService>(page);
        int level = (await exp.GetProgressAsync(game.Username, game.GameId)).level;
        int total = await exp.GetTotalExpAsync(game.Username, game.GameId);
        var sb = new StringBuilder();
        sb.AppendLine("Recommend EXP for this activity, judged against the level meaning ladder and real-world progression. For Fixed, recommend the meaningful-until level 1–100 first; the app derives EXP as level × 2. Recommend a CUSTOM EXP amount only if that formula does not fit and explain why. For PercentOfLevel, recommend a percent. Recommend a separate optional hard stop level, or NONE. Do not confuse the meaningful level, hard stop, and percent scaling cutoff.");
        sb.AppendLine("EXP setting limits: " + ExpAwarder.RecommendationLimitsText);
        sb.AppendLine("MeaningfulUntilLevel sizes Fixed rewards but does not itself stop them. Fixed awards the derived flat EXP unless an explicit custom amount is chosen. PercentOfLevel awards rounded(current level EXP span × percent / 100), with the level capped at the percent scaling cutoff; the percent recommendation does not change that cutoff. The multiplier repeats the award and is retained. The stop level is the first level at which completions still count but give zero EXP. A positive computed base award can earn a separate fixed streak milestone bonus.");
        sb.AppendLine($"Game: {game.DisplayName}; current Lv {level}; total EXP {total}.");
        sb.AppendLine($"Activity: {draft.Name}; description: {draft.Notes}; category: {draft.Category}; schedule: {draft.DisplayDaysOfWeek}, day of month {draft.DisplayDayOfMonth}; type: {draft.RewardType}; meaningful until Lv {draft.MeaningfulUntilLevel}; current fixed EXP: {draft.ExpGain} ({(ExpAwarder.UsesMeaningfulLevelFormula(draft) ? "formula" : "custom/other")}); current percent: {draft.PercentOfLevel.ToString(CultureInfo.InvariantCulture)}; percent scaling cutoff: {draft.PercentCutoffLevel}; multiplier: {draft.Multiplier}; current stop level: {draft.StopsContributingAtLevel?.ToString() ?? "none"}.");
        sb.AppendLine("Level meaning ladder:");
        foreach (var tier in await meanings.GetTiersAsync(game.Username, game.GameId))
            sb.AppendLine($"- Lv {tier.StartLevel}: {tier.Title} | {tier.InRealLife} | {tier.HowItFeels}");
        sb.AppendLine("Context Game data points visible in this mode:");
        foreach (var point in await meanings.GetGamePointsAsync(game)) sb.AppendLine($"- {point.Text}");
        sb.AppendLine("Other active activities and EXP earned in the last 30 days:");
        foreach (var other in others)
        {
            var earned = recent.GetValueOrDefault(other.Id);
            sb.AppendLine($"- {other.Name} | {other.RewardType} | meaningful until Lv {other.MeaningfulUntilLevel} | fixed {other.ExpGain} ({(ExpAwarder.UsesMeaningfulLevelFormula(other) ? "formula" : "custom/other")}) | percent {other.PercentOfLevel.ToString(CultureInfo.InvariantCulture)} | cutoff {other.PercentCutoffLevel} | multiplier {other.Multiplier} | stop {other.StopsContributingAtLevel?.ToString() ?? "none"} | {earned.Count} awards | {earned.Exp} EXP");
        }
        sb.AppendLine($"First line: GAME|{game.GameId}|{game.DisplayName.Replace('|', ' ')}");
        sb.AppendLine("Then exactly one line: EXP|Fixed or PercentOfLevel|meaningful-until level 1-100 for Fixed or NONE for PercentOfLevel|percent number for PercentOfLevel or 0 for Fixed|CUSTOM:<whole-number EXP> only when needed, otherwise NONE|stop level 1-100 or NONE|why this reward (explain why level × 2 fails for CUSTOM)|why this stop level. The existing multiplier and percent scaling cutoff remain unchanged.");
        sb.AppendLine("No Markdown, embedded pipes or line breaks inside fields.");
        await ClipboardFeedback.CopyAsync(page, sb.ToString(), "EXP recommendation prompt copied. Paste it into your LLM, then choose Paste recommendation.");
    }

    public static async Task PasteAsync(ModeThemedPage page, string gameId, string username,
        Func<Activity> currentDraft, Action<ActivityExpRecommendation> apply)
    {
        var games = await Resolve<GameService>(page).GetGamesAsync(username);
        var game = games.FirstOrDefault(item => item.GameId == gameId);
        if (game == null) return;
        try
        {
        await LlmTableImportFlow.RunAsync(page, new LlmTableImportRequest<ActivityExpRecommendation>
        {
            BuildPrompt = _ => "", SkipPromptStep = true, CopiedMessage = "",
            PasteTitle = "Paste EXP recommendation",
            PasteInstructions = "Paste the GAME header and EXP row. Review values before saving the activity.",
            ValidateBeforeReviewAsync = answer => LlmImportHeader.ValidateAsync(answer, "GAME",
                game.GameId, game.DisplayName, "Game mismatch", "Unverified game",
                key => Task.FromResult(games.FirstOrDefault(item =>
                    string.Equals(item.GameId, key, StringComparison.OrdinalIgnoreCase))?.DisplayName),
                (title, message) => page.DisplayAlert(title, message, "Continue", "Cancel")),
            Parse = answer => LlmTableImportFlow.ParsePipeRows(answer.ReplaceLineEndings("\n"), (parts, line) =>
            {
                if (!string.Equals(parts[0].Trim(), "EXP", StringComparison.OrdinalIgnoreCase))
                    return new LlmPipeRowResult<ActivityExpRecommendation>(false);
                string type = parts.Length > 1 ? parts[1].Trim() : "";
                bool validStop = parts.Length > 5 && (parts[5].Trim().Equals("NONE", StringComparison.OrdinalIgnoreCase) ||
                    int.TryParse(parts[5].Trim(), out _));
                if (parts.Length != 8 ||
                    !double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) ||
                    !validStop)
                    return new(true, Error: $"Line {line}: expected EXP|type|meaningful level or NONE|percent or 0|CUSTOM:EXP or NONE|stop or NONE|reward reason|stop reason.");
                string custom = parts[4].Trim();
                return new(true, new ActivityExpRecommendation
                {
                    RewardType = type, Amount = amount,
                    MeaningfulLevel = int.TryParse(parts[2].Trim(), out int meaningful) ? meaningful : 0,
                    CustomExp = custom.Equals("NONE", StringComparison.OrdinalIgnoreCase) ? null :
                        custom.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(custom[7..], out int parsedCustom) ? parsedCustom : int.MinValue,
                    StopLevel = int.TryParse(parts[5].Trim(), out int parsed) ? parsed : null,
                    TypeReason = parts[6].Trim(), StopReason = parts[7].Trim()
                });
            }),
            ShowReview = true, SingleSelection = true, ReviewTitle = "Review EXP recommendation",
            ReviewPrimaryText = row => row.RewardType == "Fixed"
                ? $"Meaningful until Lv {row.MeaningfulLevel}: {(row.CustomExp.HasValue ? $"CUSTOM {row.CustomExp} EXP" : $"{(row.MeaningfulLevel is >= 1 and <= 100 ? ExpAwarder.FixedExpForMeaningfulLevel(row.MeaningfulLevel) : 0)} EXP")}; stops at {row.StopLevel?.ToString() ?? "none"}"
                : $"Percent: {row.Amount.ToString(CultureInfo.InvariantCulture)}%; stops at {row.StopLevel?.ToString() ?? "none"}",
            ReviewSecondaryText = row => $"Type and amount: {row.TypeReason}\nStop level: {row.StopReason}",
            ReviewValidation = row => Validate(row, currentDraft()),
            ReviewEditorWithValidationRefresh = (row, refreshValidation) =>
            {
                var type = new Picker { ItemsSource = new[] { "Fixed", "PercentOfLevel" }, SelectedItem = row.RewardType };
                type.ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
                var meaningful = (new Entry { Text = row.MeaningfulLevel.ToString(), Placeholder = "Meaningful level (Fixed)", Keyboard = Keyboard.Numeric })
                    .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
                var amount = (new Entry { Text = row.Amount.ToString(CultureInfo.InvariantCulture), Placeholder = "Percent (PercentOfLevel)", Keyboard = Keyboard.Numeric })
                    .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
                var custom = (new Entry { Text = row.CustomExp?.ToString() ?? "", Placeholder = "Custom EXP (empty = level formula)", Keyboard = Keyboard.Numeric })
                    .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
                var stop = (new Entry { Text = row.StopLevel?.ToString() ?? "", Placeholder = "Stop level (empty = none)", Keyboard = Keyboard.Numeric })
                    .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
                type.SelectedIndexChanged += (_, _) => { row.RewardType = type.SelectedItem?.ToString() ?? ""; refreshValidation(); };
                meaningful.TextChanged += (_, _) => { row.MeaningfulLevel = int.TryParse((meaningful.Text ?? "").ReplaceLineEndings("\n"), out int level) ? level : 0; refreshValidation(); };
                amount.TextChanged += (_, _) =>
                {
                    row.Amount = double.TryParse((amount.Text ?? "").ReplaceLineEndings("\n"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;
                    refreshValidation();
                };
                custom.TextChanged += (_, _) => { string value = (custom.Text ?? "").ReplaceLineEndings("\n").Trim(); row.CustomExp = value.Length == 0 ? null : int.TryParse(value, out int exp) ? exp : int.MinValue; refreshValidation(); };
                stop.TextChanged += (_, _) =>
                {
                    string value = (stop.Text ?? "").ReplaceLineEndings("\n").Trim();
                    row.StopLevel = value.Length == 0 ? null : int.TryParse(value, out int parsed) ? parsed : 0;
                    refreshValidation();
                };
                return new VerticalStackLayout { Spacing = 5, Children = { type, meaningful, amount, custom, stop } };
            },
            ApplyButtonText = "Fill activity fields",
            ApplyAsync = rows =>
            {
                var row = rows[0];
                string? error = Validate(row, currentDraft());
                if (error != null) throw new InvalidOperationException(error);
                apply(row);
                return Task.CompletedTask;
            }
        });
        }
        catch (Exception ex)
        {
            await page.DisplayAlert("EXP recommendation not applied", ex.Message, "OK");
        }
    }

    private static string? Validate(ActivityExpRecommendation row, Activity draft)
    {
        if (!double.IsFinite(row.Amount)) return "Percent must be a finite number.";
        if (row.RewardType == "Fixed" && row.MeaningfulLevel is < 1 or > 100)
            return "Meaningful level must be 1–100.";
        if (row.RewardType == "Fixed" && row.Amount != 0)
            return "Fixed rows must put 0 in the percent field.";
        if (row.RewardType == "PercentOfLevel" && row.CustomExp.HasValue)
            return "Percent rows cannot use a custom fixed amount.";
        if (row.RewardType == "PercentOfLevel" && row.MeaningfulLevel != 0)
            return "Percent rows must put NONE in the meaningful-level field.";
        if (row.CustomExp == int.MinValue) return "Custom EXP must be a whole number.";
        if (string.IsNullOrWhiteSpace(row.TypeReason)) return "A reward reason is required.";
        if (string.IsNullOrWhiteSpace(row.StopReason)) return "A stop-level reason is required.";
        if (row.CustomExp.HasValue && string.IsNullOrWhiteSpace(row.TypeReason))
            return "Explain why the level formula does not fit this custom EXP amount.";
        int flat = row.RewardType == "Fixed" ? row.CustomExp ?? ExpAwarder.FixedExpForMeaningfulLevel(row.MeaningfulLevel) : 0;
        double percent = row.RewardType == "PercentOfLevel" ? row.Amount : 0;
        return ExpAwarder.ValidateExpSettings(row.RewardType, flat, percent,
            draft.PercentCutoffLevel, draft.Multiplier, row.StopLevel);
    }
}
