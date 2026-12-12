using System.Globalization;
using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal sealed record EscalationRecommendation(LevelCapRequirementType Type, string Subject, int Amount,
    string Why, bool IsNew = false, string Description = "", string Frequency = "", int TargetActivityId = 0);

internal static class EscalationRecommendationFlow
{
    public static async Task<string?> BuildPromptAsync(EscalationLevelCap cap)
    {
        var companions = Resolve<CompanionService>();
        var points = new List<CompanionDataPoint>();
        foreach (var persona in await companions.GetCompanionsAsync(cap.Username))
            points.AddRange((await companions.GetPointsAsync(cap.Username, persona.Id))
                .Where(point => string.Equals(point.GameId, cap.GameId, StringComparison.OrdinalIgnoreCase)));
        if (points.Count == 0) return null;
        var game = (await Resolve<GameService>().GetGamesAsync(cap.Username))
            .FirstOrDefault(item => item.GameId == cap.GameId);
        if (game == null) return null;
        var activities = (await Resolve<ActivityService>().GetActivitiesIncludingInactiveAsync(cap.Username))
            .Where(item => item.Game == cap.GameId).ToList();
        var exp = Resolve<ExpService>();
        int level = (await exp.GetProgressAsync(cap.Username, cap.GameId)).level;
        int totalExp = await exp.GetTotalExpAsync(cap.Username, cap.GameId);
        var logs = await Resolve<DatabaseService>().GetExpLogsForGameAsync(cap.Username, cap.GameId);
        var recent = logs.Where(log => log.LoggedAt >= DateTime.UtcNow.AddDays(-30))
            .GroupBy(log => log.ActivityId).ToDictionary(group => group.Key, group => group.Count());
        var sb = new StringBuilder();
        sb.AppendLine("Escalation caps force me to escalate my systems before I can keep leveling.");
        sb.AppendLine($"Game: {game.DisplayName} (key {game.GameId})");
        sb.AppendLine($"Current level: {level}; milestone: Lv {cap.Level}; total EXP: {totalExp}");
        sb.AppendLine("Active activities (last 30 days, total completions, display-day streak):");
        foreach (var activity in activities.Where(item => item.IsActive))
            sb.AppendLine($"- {activity.Name} | recent {recent.GetValueOrDefault(activity.Id)} | total {activity.TimesCompleted} | streak {activity.DisplayDayStreak}");
        sb.AppendLine("Existing and past level caps:");
        foreach (var old in await Resolve<EscalationCapService>().GetProgressAsync(cap.Username, cap.GameId, level, game.UseEscalationCaps))
            sb.AppendLine($"- Lv {old.Cap.Level} | {old.Cap.RequirementType} | {old.RequirementText} | {old.ProgressText} | {(old.Cap.LiftedAt.HasValue ? "Lifted" : old.Evaluation.State.ToString())}");
        foreach (var old in activities.Where(item => item.HasLevelCap))
            sb.AppendLine($"- Lv {old.LevelCapAt} | Streak | {old.Name} | streak {old.DisplayDayStreak}/{old.LevelCapStreakRequired} | {ExpService.EvaluateLevelCap(old, level).State}");
        var meanings = Resolve<LevelMeaningService>();
        var tiers = await meanings.GetTiersAsync(cap.Username, cap.GameId);
        int currentTier = LevelMeaningService.TierStart(level);
        int guardedTier = LevelMeaningService.TierStart(cap.Level);
        sb.AppendLine("Current and guarded level meanings (the requirement should help you actually become the next tier):");
        foreach (var tier in tiers.Where(item => item.StartLevel == currentTier || item.StartLevel == guardedTier))
            sb.AppendLine($"- Lv {tier.StartLevel}: {tier.Title} | In real life: {tier.InRealLife} | How it feels: {tier.HowItFeels} | Example: {tier.Example} | Next difference: {tier.NextDifference}");
        sb.AppendLine("Reflections that did not feel true:");
        foreach (var reflection in (await meanings.GetReflectionsAsync(cap.Username, cap.GameId))
            .Where(item => item.DoesNotFeelTrue))
            sb.AppendLine($"- Lv {reflection.StartLevel}: {reflection.Text}");
        sb.AppendLine("All data points sorted to this game:");
        foreach (var point in points.OrderByDescending(item => item.Priority).ThenByDescending(item => item.CreatedAt))
            sb.AppendLine($"- Priority {point.Priority}: {point.Text}");
        sb.AppendLine("Recommend 2-3 requirements for this milestone, each meaningfully more advanced than the previous cap. Use existing activity names exactly as listed above. If a NEW activity is genuinely best, propose a short description and how often it should be done. Give a one-line why. NEW activities may use Total amount, Total days or Streak.");
        sb.AppendLine($"First line: GAME|{game.GameId}|{Clean(game.DisplayName)}");
        sb.AppendLine("Then only rows in either format:");
        sb.AppendLine("CAP|Unlock once or Total amount or Total days or Streak|condition or exact existing activity name|positive integer amount|one-line why");
        sb.AppendLine("NEW|new activity name|short description|frequency in plain words|Total amount or Total days or Streak|positive integer amount|one-line why");
        sb.AppendLine("No Markdown, no embedded pipes or line breaks inside fields.");
        return sb.ToString();
    }

    public static async Task<bool> PasteAsync(ModeThemedPage page, EscalationLevelCap cap,
        Func<EscalationRecommendation, Task> apply, string? initialResponse = null)
    {
        var games = await Resolve<GameService>().GetGamesAsync(cap.Username);
        var game = games.FirstOrDefault(item => item.GameId == cap.GameId);
        if (game == null) return false;
        var activities = (await Resolve<ActivityService>().GetActivitiesIncludingInactiveAsync(cap.Username))
            .Where(item => item.Game == cap.GameId && item.IsActive && !item.IsLevelUnlock).ToList();
        string? pasted = initialResponse;
        return await LlmTableImportFlow.RunAsync(page, new LlmTableImportRequest<EscalationRecommendation>
        {
            BuildPrompt = _ => "", SkipPromptStep = true, CopiedMessage = "",
            InitialResponse = initialResponse,
            PasteTitle = "Paste escalation recommendations",
            PasteInstructions = $"Paste recommendations for {game.DisplayName}. Pick one during review.",
            ValidateBeforeReviewAsync = answer =>
            {
                pasted = answer;
                return LlmImportHeader.ValidateAsync(answer, "GAME", game.GameId, game.DisplayName,
                    "Game mismatch", "Unverified game",
                    key => Task.FromResult(games.FirstOrDefault(item =>
                        string.Equals(item.GameId, key, StringComparison.OrdinalIgnoreCase))?.DisplayName),
                    (title, message) => page.DisplayAlert(title, message, "Continue", "Cancel"));
            },
            Parse = answer => LlmTableImportFlow.ParsePipeRows(answer, (parts, line) =>
            {
                bool isNew = string.Equals(parts[0].Trim(), "NEW", StringComparison.OrdinalIgnoreCase);
                if (!isNew && !string.Equals(parts[0].Trim(), "CAP", StringComparison.OrdinalIgnoreCase))
                    return new LlmPipeRowResult<EscalationRecommendation>(false);
                if (parts.Length != (isNew ? 7 : 5))
                    return new(true, Error: $"Line {line}: expected {(isNew ? 7 : 5)} fields.");
                int typeIndex = Array.FindIndex(new[] { "Unlock once", "Total amount", "Total days", "Streak" },
                    value => string.Equals(value, parts[isNew ? 4 : 1].Trim(), StringComparison.OrdinalIgnoreCase));
                if (typeIndex < 0 || isNew && typeIndex == 0 ||
                    !int.TryParse(parts[isNew ? 5 : 3].Trim(), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out int amount) || amount <= 0)
                    return new(true, Error: $"Line {line}: invalid type or amount.");
                return new(true, new EscalationRecommendation((LevelCapRequirementType)(typeIndex + 1),
                    parts[isNew ? 1 : 2].Trim(), amount, parts[isNew ? 6 : 4].Trim(), isNew,
                    isNew ? parts[2].Trim() : "", isNew ? parts[3].Trim() : ""));
            }),
            ShowReview = true, SingleSelection = true, ReviewTitle = "Choose a recommendation",
            ReviewPrimaryText = row => Describe(row, activities),
            ReviewSecondaryText = row => row.IsNew
                ? $"{row.Description}\nHow often: {row.Frequency}\nWhy: {row.Why}"
                : $"Why: {row.Why}",
            ApplyButtonText = "Use selected",
            ApplyAsync = async rows =>
            {
                if (rows.Count == 0) return;
                var row = rows[0];
                if (row.Type != LevelCapRequirementType.UnlockOnce && !row.IsNew)
                {
                    var matched = MatchActivity(activities, row.Subject);
                    if (matched != null) row = row with { Subject = matched.Name, TargetActivityId = matched.Id };
                    else
                    {
                        string? choice = await ChooseUnmatchedAsync(page, row.Subject);
                        if (choice == null) { if (pasted != null) await PasteAsync(page, cap, apply, pasted); return; }
                        if (choice == "Create as new activity") row = row with { IsNew = true };
                    }
                }
                if (row.IsNew)
                {
                    if (Resolve<DatabaseService>().IsReadOnly)
                    { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
                    var created = await ActivityCreationPage.CreateActivityModalAsync(page.Navigation,
                        Resolve<AuthService>(), Resolve<ActivityService>(), Resolve<GameService>(), cap.GameId,
                        prefillName: row.Subject,
                        prefillDescription: string.IsNullOrWhiteSpace(row.Frequency) ? row.Description :
                            $"{row.Description}\nSuggested frequency: {row.Frequency}");
                    if (created == null)
                    {
                        if (pasted != null) await PasteAsync(page, cap, apply, pasted);
                        return;
                    }
                    row = row with { Subject = created.Name, TargetActivityId = created.Id };
                }
                await apply(row);
            }
        });
    }

    internal static Activity? MatchActivity(IEnumerable<Activity> activities, string name) =>
        activities.FirstOrDefault(activity => string.Equals(Normalize(activity.Name), Normalize(name), StringComparison.Ordinal));

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static string Describe(EscalationRecommendation row, IReadOnlyList<Activity> activities)
    {
        var matched = MatchActivity(activities, row.Subject);
        string target = matched?.Name ?? row.Subject;
        if (row.IsNew) return $"New activity: {row.Subject} · {Phrase(row.Type, row.Amount)}";
        if (row.Type != LevelCapRequirementType.UnlockOnce && matched == null)
            return $"⚠ Activity not found: {row.Subject} · {Phrase(row.Type, row.Amount)}";
        return row.Type switch
        {
            LevelCapRequirementType.UnlockOnce => $"Do once: {row.Subject}",
            LevelCapRequirementType.TotalAmount => $"Complete {target} {row.Amount} times",
            LevelCapRequirementType.TotalDays => $"Do {target} on {row.Amount} different days",
            _ => $"Reach a {row.Amount}-day streak on {target}"
        };
    }

    private static string Phrase(LevelCapRequirementType type, int amount) => type switch
    {
        LevelCapRequirementType.TotalAmount => $"complete {amount} times",
        LevelCapRequirementType.TotalDays => $"do on {amount} different days",
        _ => $"reach a {amount}-day streak"
    };

    private static async Task<string?> ChooseUnmatchedAsync(ModeThemedPage page, string subject)
    {
        var completion = new TaskCompletionSource<string?>();
        var body = (new Label { Text = $"Activity not found: {subject}. Choose how to proceed." })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        ViewportPopupHandle? popup = null;
        foreach (string choice in new[] { "Pick existing activity", "Create as new activity", "Cancel" })
        {
            string captured = choice;
            var button = (new Button { Text = choice })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(captured == "Cancel" ? null : captured); };
            footer.Children.Add(button);
        }
        popup = ViewportPopup.Show(page, body, footer, maximumWidth: 540, maximumHeight: 340);
        return await completion.Task;
    }

    private static string Clean(string value) => value.ReplaceLineEndings(" ").Replace('|', '/');
    private static T Resolve<T>() where T : class =>
        (T?)Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(T))
        ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered.");
}
