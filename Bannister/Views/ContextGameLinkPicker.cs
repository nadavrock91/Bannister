using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal static class ContextGameLinkPicker
{
    public static async Task<HashSet<string>> PrivateNamesAsync(ModeThemedPage page, string username)
    {
        var conn = await ConsultJarvisFlow.Resolve<DatabaseService>(page).GetConnectionAsync();
        bool flag = (await conn.GetTableInfoAsync("game_activities")).Any(c => c.Name == "IsImageOnly");
        var rows = await conn.QueryAsync<ConsultJarvisFlow.JarvisPrivateName>("SELECT Id,Name FROM game_activities WHERE Username=?" + (flag ? " AND IsImageOnly=1" : ""), username);
        return rows.SelectMany(r => new[] { r.Name, r.Name.Replace('_', ' ') }).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
    public static async Task<Game?> GameAsync(ModeThemedPage page, string username, bool allowCreate, string? current = null, bool suggestVideo = false)
    {
        var db = ConsultJarvisFlow.Resolve<DatabaseService>(page);
        var privacy = ConsultJarvisFlow.Resolve<PrivacyModeService>(page);
        var redact = await ConsultJarvisFlow.RedactorAsync(page, username);
        var games = await ConsultJarvisFlow.GamesAsync(page, username);
        var options = games.Select(g => new CompanionPointChoiceOption(g.GameId,
            (suggestVideo && System.Text.RegularExpressions.Regex.IsMatch(g.DisplayName + " " + g.GameId, "story|stories|video|vlog|production", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "Suggested · " : "") + redact(g.DisplayName), false, Game: g)).ToList();
        var choice = await CompanionPointChoicePage.ShowAsync(page.Navigation, "Game", options, current, privacy, username,
            allowCreate: allowCreate && !db.IsReadOnly, privateNames: await PrivateNamesAsync(page, username), showNone: false);
        if (choice?.Value is not { Length: > 0 } value) return null;
        var selected = games.FirstOrDefault(g => g.GameId == value);
        if (selected != null) return GameDisplayRules.AllowsVisibility(selected.GameVisibility, privacy.GetDisplayMode(username)) ? selected : null;
        if (!allowCreate || db.IsReadOnly) return null;
        if (!await page.DisplayAlert("Create game?", $"Create {redact(value)}?", "Create", "Cancel")) return null;
        string id = value.ToLowerInvariant().Replace(" ", "_").Replace("-", "_");
        if (games.Any(g => g.GameId == id)) {
            await page.DisplayAlert("Game already exists", "Switch display mode to select the existing game.", "OK"); return null;
        }
        return await ConsultJarvisFlow.Resolve<GameService>(page).CreateGameAsync(username, value,
            privacy.GetDisplayMode(username) == ActivityDisplayMode.PrivateOnly ? 0 : 1);
    }
    public static async Task<ContextGameDataLink?> LinkAsync(ModeThemedPage page, string username)
    {
        var game = await GameAsync(page, username, true);
        if (game == null) return null;
        var companions = ConsultJarvisFlow.Resolve<CompanionService>(page);
        var mode = ConsultJarvisFlow.Resolve<PrivacyModeService>(page).GetDisplayMode(username);
        var points = await ConsultJarvisFlow.Resolve<ContextDataLinkService>(page).ReadGamePointsAsync(username, game.GameId, mode);
        var redact = await ConsultJarvisFlow.RedactorAsync(page, username);
        var categories = points.Where(p => p.Category != null).Select(p => p.Category!).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(c => new CompanionPointChoiceOption(c, redact(c), redact(c) != c)).ToList();
        if (points.Any(p => string.IsNullOrEmpty(p.Category))) categories.Add(new("", "No category", false));
        var choice = await CompanionPointChoicePage.ShowAsync(page.Navigation, "Category", categories, null,
            ConsultJarvisFlow.Resolve<PrivacyModeService>(page), username, showNone: false,
            alternativeLabel: "All categories", alternativeValue: null);
        return choice == null ? null : new(game.GameId, choice.Value);
    }
}
