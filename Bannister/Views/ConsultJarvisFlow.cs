using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public static partial class ConsultJarvisFlow
{
    internal static async Task<string?> PasteAnswerAsync(ModeThemedPage page, string username, CompanionInterview interview)
    {
        var saved = await ConsultJarvisSessionStore.ReadAsync(username, "context-interview-" + interview.Id);
        var redact = await RedactorAsync(page, username);
        return await CompanionTextInputPage.ShowAsync(page.Navigation, "Paste Extraction Result", redact(saved?.Answer ?? ""), "Paste the structured extraction result...");
    }
    internal static ConsultJarvisEngine Engine(ModeThemedPage page, string username) => new(page, username,
        Resolve<CompanionService>(page), Resolve<PrivacyModeService>(page), () => GamesAsync(page, username), () => Task.CompletedTask);
    internal static T Resolve<T>(ModeThemedPage page) where T : notnull =>
        page.Handler!.MauiContext!.Services.GetRequiredService<T>();
    internal static async Task<List<Game>> GamesAsync(ModeThemedPage page, string username) =>
        (await Resolve<GameService>(page).GetGamesAsync(username)).Concat(await Resolve<GameService>(page).GetInactiveGamesAsync(username))
        .DistinctBy(g => g.GameId, StringComparer.OrdinalIgnoreCase).ToList();
    internal static async Task<Func<string, string>> RedactorAsync(ModeThemedPage page, string username)
    {
        var activities = await Resolve<ActivityService>(page).GetActivitiesIncludingInactiveAsync(username);
        var hidden = activities.Where(a => a.IsImageOnly && !string.IsNullOrWhiteSpace(a.Name)).OrderByDescending(a => a.Name.Length).ToList();
        return text =>
        {
            foreach (var activity in hidden)
            {
                string replacement = $"[PRIVATE_REF:{activity.Id}]";
                var parts = System.Text.RegularExpressions.Regex.Split(text,
                    "(\\[PRIVATE_REF:\\d+\\]|\\b(?:addPoint|addPriority|addGame|addCategory|setPriority|archivePoint|updatePoint)\\s*\\[\\s*\\d+\\s*\\]\\s*=|\"(?:[^\"\\\\]|\\\\.)*\"\\s*:|BEGIN RECOMMENDATION|END RECOMMENDATION|\\b\\d+\\b)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                for (int index = 0; index < parts.Length; index += 2)
                {
                    string normalized = activity.Name.Replace('_', ' ');
                    foreach (string variant in new[] { activity.Name, normalized,
                        System.Text.Json.JsonSerializer.Serialize(activity.Name)[1..^1], System.Text.Json.JsonSerializer.Serialize(normalized)[1..^1],
                        activity.Name.Replace("\\", "\\\\").Replace("\"", "\\\""), normalized.Replace("\\", "\\\\").Replace("\"", "\\\"") }
                        .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().OrderByDescending(name => name.Length))
                        parts[index] = parts[index].Replace(variant, replacement, StringComparison.OrdinalIgnoreCase);
                }
                text = string.Concat(parts);
            }
            return text;
        };
    }
}
