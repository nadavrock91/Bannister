using System.Globalization;
using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal sealed class ActivityExpRecommendation
{
    public string RewardType { get; set; } = "Fixed";
    public double Amount { get; set; }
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
        var recent = logs.Where(item => item.LoggedAt >= DateTime.UtcNow.AddDays(-30))
            .GroupBy(item => item.ActivityId).ToDictionary(group => group.Key,
                group => (Count: group.Count(), Exp: group.Sum(item => item.DeltaExp)));
        var exp = Resolve<ExpService>(page);
        int level = (await exp.GetProgressAsync(game.Username, game.GameId)).level;
        int total = await exp.GetTotalExpAsync(game.Username, game.GameId);
        var sb = new StringBuilder();
        sb.AppendLine("Recommend EXP for this activity, judged against the level meaning ladder and real-world progression. At which levels is this action meaningful? Choose fixed EXP or percent of the current level and explain why. Recommend an amount and the level at which it stops contributing meaningfully, or NONE if it should never stop. Do not confuse the stop level with the percent scaling cutoff.");
        sb.AppendLine("EXP setting limits: " + ExpAwarder.RecommendationLimitsText);
        sb.AppendLine("Fixed awards its flat EXP amount per completion. PercentOfLevel awards rounded(current level EXP span × percent / 100), with the level capped at the percent scaling cutoff; the percent recommendation does not change that cutoff. The multiplier repeats the award and is retained. The stop level is the first level at which completions still count but give zero EXP. MeaningfulUntilLevel is a legacy stored value, has no award effect, and is not changed by this recommendation. A positive computed base award can earn a separate fixed streak milestone bonus.");
        sb.AppendLine($"Game: {game.DisplayName}; current Lv {level}; total EXP {total}.");
        sb.AppendLine($"Activity: {draft.Name}; description: {draft.Notes}; category: {draft.Category}; schedule: {draft.DisplayDaysOfWeek}, day of month {draft.DisplayDayOfMonth}; type: {draft.RewardType}; current fixed EXP: {draft.ExpGain}; current percent: {draft.PercentOfLevel.ToString(CultureInfo.InvariantCulture)}; percent scaling cutoff: {draft.PercentCutoffLevel}; multiplier: {draft.Multiplier}; current stop level: {draft.StopsContributingAtLevel?.ToString() ?? "none"}.");
        sb.AppendLine("Level meaning ladder:");
        foreach (var tier in await meanings.GetTiersAsync(game.Username, game.GameId))
            sb.AppendLine($"- Lv {tier.StartLevel}: {tier.Title} | {tier.InRealLife} | {tier.HowItFeels}");
        sb.AppendLine("Context Game data points visible in this mode:");
        foreach (var point in await meanings.GetGamePointsAsync(game)) sb.AppendLine($"- {point.Text}");
        sb.AppendLine("Other active activities and EXP earned in the last 30 days:");
        foreach (var other in others)
        {
            var earned = recent.GetValueOrDefault(other.Id);
            sb.AppendLine($"- {other.Name} | {other.RewardType} | fixed {other.ExpGain} | percent {other.PercentOfLevel.ToString(CultureInfo.InvariantCulture)} | cutoff {other.PercentCutoffLevel} | multiplier {other.Multiplier} | stop {other.StopsContributingAtLevel?.ToString() ?? "none"} | {earned.Count} awards | {earned.Exp} EXP");
        }
        sb.AppendLine($"First line: GAME|{game.GameId}|{game.DisplayName.Replace('|', ' ')}");
        sb.AppendLine("Then exactly one line: EXP|reward type Fixed or PercentOfLevel|amount (whole-number flat EXP if Fixed, percent number if PercentOfLevel; 200 means 200% of a level span)|stop contributing at level 1-100 or NONE|why this type and amount|why this stop level. The existing multiplier and percent scaling cutoff remain unchanged.");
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
                bool validStop = parts.Length > 3 && (parts[3].Trim().Equals("NONE", StringComparison.OrdinalIgnoreCase) ||
                    int.TryParse(parts[3].Trim(), out _));
                if (parts.Length != 6 ||
                    !double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) ||
                    !validStop)
                    return new(true, Error: $"Line {line}: expected EXP|Fixed or PercentOfLevel|amount|level or NONE|type reason|stop reason.");
                return new(true, new ActivityExpRecommendation
                {
                    RewardType = type, Amount = amount,
                    StopLevel = int.TryParse(parts[3].Trim(), out int parsed) ? parsed : null,
                    TypeReason = parts[4].Trim(), StopReason = parts[5].Trim()
                });
            }),
            ShowReview = true, SingleSelection = true, ReviewTitle = "Review EXP recommendation",
            ReviewPrimaryText = row => $"{row.RewardType}: {row.Amount.ToString(CultureInfo.InvariantCulture)}; stops at {row.StopLevel?.ToString() ?? "none"}",
            ReviewSecondaryText = row => $"Type and amount: {row.TypeReason}\nStop level: {row.StopReason}",
            ReviewValidation = row => Validate(row, currentDraft()),
            ReviewEditorWithValidationRefresh = (row, refreshValidation) =>
            {
                var type = new Picker { ItemsSource = new[] { "Fixed", "PercentOfLevel" }, SelectedItem = row.RewardType };
                type.ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
                var amount = (new Entry { Text = row.Amount.ToString(CultureInfo.InvariantCulture), Placeholder = "Amount", Keyboard = Keyboard.Numeric })
                    .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
                var stop = (new Entry { Text = row.StopLevel?.ToString() ?? "", Placeholder = "Stop level (empty = none)", Keyboard = Keyboard.Numeric })
                    .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
                type.SelectedIndexChanged += (_, _) => { row.RewardType = type.SelectedItem?.ToString() ?? ""; refreshValidation(); };
                amount.TextChanged += (_, _) =>
                {
                    row.Amount = double.TryParse((amount.Text ?? "").ReplaceLineEndings("\n"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;
                    refreshValidation();
                };
                stop.TextChanged += (_, _) =>
                {
                    string value = (stop.Text ?? "").ReplaceLineEndings("\n").Trim();
                    row.StopLevel = value.Length == 0 ? null : int.TryParse(value, out int parsed) ? parsed : 0;
                    refreshValidation();
                };
                return new VerticalStackLayout { Spacing = 5, Children = { type, amount, stop } };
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
        if (!double.IsFinite(row.Amount)) return "Amount must be a finite number.";
        if (row.RewardType == "Fixed" && row.Amount != Math.Truncate(row.Amount))
            return "Fixed EXP must be a whole number.";
        if (row.RewardType == "Fixed" && row.Amount is < int.MinValue or > int.MaxValue)
            return "Fixed EXP is outside the supported integer range.";
        int flat = row.RewardType == "Fixed" ? (int)row.Amount : 0;
        double percent = row.RewardType == "PercentOfLevel" ? row.Amount : 0;
        return ExpAwarder.ValidateExpSettings(row.RewardType, flat, percent,
            draft.PercentCutoffLevel, draft.Multiplier, row.StopLevel);
    }
}
