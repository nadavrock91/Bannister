using System.Globalization;
using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal sealed record EscalationRecommendation(LevelCapRequirementType Type, string Subject, int Amount, string Why);

internal static class EscalationRecommendationFlow
{
    public static async Task<string?> BuildPromptAsync(EscalationLevelCap cap)
    {
        var companions = Resolve<CompanionService>();
        var points = new List<CompanionDataPoint>();
        foreach (var persona in await companions.GetCompanionsAsync(cap.Username))
            points.AddRange((await companions.GetPointsAsync(cap.Username, persona.Id))
                .Where(point => string.Equals(point.GameId, cap.GameId, StringComparison.OrdinalIgnoreCase)));
        points = points.OrderByDescending(point => point.Priority).ThenByDescending(point => point.CreatedAt).ToList();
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
        sb.AppendLine("All data points sorted to this game:");
        foreach (var point in points) sb.AppendLine($"- Priority {point.Priority}: {point.Text}");
        sb.AppendLine("Recommend 2-3 requirements for this milestone, each meaningfully more advanced than the previous cap. Use existing activity names exactly for Total amount, Total days, or Streak. For Unlock once, provide a free-text condition. Give one line of why per option.");
        sb.AppendLine($"First line: GAME|{game.GameId}|{Clean(game.DisplayName)}");
        sb.AppendLine("Then only rows: CAP|Unlock once or Total amount or Total days or Streak|condition or existing activity name|positive integer amount|one-line why");
        sb.AppendLine("No Markdown, no embedded pipes or line breaks inside fields.");
        return sb.ToString();
    }

    public static async Task<bool> PasteAsync(ModeThemedPage page, EscalationLevelCap cap,
        Func<EscalationRecommendation, Task> apply)
    {
        var games = await Resolve<GameService>().GetGamesAsync(cap.Username);
        var game = games.FirstOrDefault(item => item.GameId == cap.GameId);
        if (game == null) return false;
        var activities = (await Resolve<ActivityService>().GetActivitiesIncludingInactiveAsync(cap.Username))
            .Where(item => item.Game == cap.GameId && item.IsActive).ToList();
        return await LlmTableImportFlow.RunAsync(page, new LlmTableImportRequest<EscalationRecommendation>
        {
            BuildPrompt = _ => "", SkipPromptStep = true, CopiedMessage = "",
            PasteTitle = "Paste escalation recommendations",
            PasteInstructions = $"Paste recommendations for {game.DisplayName}. Pick one during review.",
            ValidateBeforeReviewAsync = answer => LlmImportHeader.ValidateAsync(answer, "GAME", game.GameId,
                game.DisplayName, "Game mismatch", "Unverified game",
                key => Task.FromResult(games.FirstOrDefault(item =>
                    string.Equals(item.GameId, key, StringComparison.OrdinalIgnoreCase))?.DisplayName),
                (title, message) => page.DisplayAlert(title, message, "Continue", "Cancel")),
            Parse = answer => LlmTableImportFlow.ParsePipeRows(answer, (parts, line) =>
            {
                if (!string.Equals(parts[0].Trim(), "CAP", StringComparison.OrdinalIgnoreCase))
                    return new LlmPipeRowResult<EscalationRecommendation>(false);
                if (parts.Length != 5) return new(true, Error: $"Line {line}: expected five fields.");
                int typeIndex = Array.FindIndex(new[] { "Unlock once", "Total amount", "Total days", "Streak" },
                    name => string.Equals(name, parts[1].Trim(), StringComparison.OrdinalIgnoreCase));
                if (typeIndex < 0 || !int.TryParse(parts[3].Trim(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int amount) || amount <= 0)
                    return new(true, Error: $"Line {line}: invalid type or amount.");
                return new(true, new EscalationRecommendation((LevelCapRequirementType)(typeIndex + 1),
                    parts[2].Trim(), amount, parts[4].Trim()));
            }),
            ShowReview = true, SingleSelection = true, ReviewTitle = "Choose a recommendation",
            ReviewPrimaryText = row => $"{row.Type}: {row.Subject}",
            ReviewSecondaryText = row => $"{row.Amount} · {row.Why}" +
                (row.Type != LevelCapRequirementType.UnlockOnce &&
                 !activities.Any(activity => string.Equals(activity.Name, row.Subject, StringComparison.OrdinalIgnoreCase))
                    ? " · Unknown activity: choose one in setup" : ""),
            ApplyButtonText = "Use selected",
            ApplyAsync = async rows => { if (rows.Count > 0) await apply(rows[0]); }
        });
    }

    private static string Clean(string value) => value.ReplaceLineEndings(" ").Replace('|', '/');
    private static T Resolve<T>() where T : class =>
        (T?)Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(T))
        ?? throw new InvalidOperationException($"{typeof(T).Name} is not registered.");
}
