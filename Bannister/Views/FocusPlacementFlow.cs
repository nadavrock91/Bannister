using Bannister.Models;
using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace Bannister.Views;

internal static class FocusPlacementFlow
{
    internal sealed record FocusApplyResult(int FocusChangesApplied, int DataPointsAdded, int IdeaLoggingFailures);
    private static string GameKey(string username) => $"focus.linkedgame.{username}";
    public static string LinkedGameId(string username) => Preferences.Default.Get(GameKey(username), "");
    public static void SetLinkedGameId(string username, string gameId) => Preferences.Default.Set(GameKey(username), gameId);

    public static async Task<HashSet<int>> LinkedFocusIdsAsync(string username, CompanionService companions)
    {
        var ids = new HashSet<int>();
        foreach (var companion in await companions.GetCompanionsAsync(username))
            foreach (var point in await companions.GetPointsAsync(username, companion.Id, true))
                if (point.FocusPointId.HasValue) ids.Add(point.FocusPointId.Value);
        return ids;
    }

    public static async Task<FocusApplyResult> ApplyAsync(string username, IReadOnlyList<FocusReviewItem> selected,
        DatabaseService database, CompanionService companions, Game? linkedGame)
    {
        if (database.IsReadOnly) throw new ReadOnlyDatabaseException("Focus changes require the primary device.");
        var connection = await database.GetConnectionAsync();
        var newLinks = new List<(int FocusId, int? ContextId, string Text, bool AlsoLog)>();
        int focusChangesApplied = 0;
        await connection.RunInTransactionAsync(db =>
        {
            var points = db.Table<FocusBulletPoint>()
                .Where(point => point.Username == username && point.Status == "active")
                .OrderBy(point => point.SortOrder).ToList();
            var order = points.Select(point => point.Id).ToList();
            var byId = points.ToDictionary(point => point.Id);
            foreach (var item in selected)
            {
                if (item.Action == FocusReviewAction.Archive && byId.TryGetValue(item.PointId, out var archived))
                {
                    archived.Status = "archived";
                    archived.ArchivedAt = DateTime.UtcNow;
                    db.Update(archived);
                    order.Remove(archived.Id);
                    focusChangesApplied++;
                }
                else if (item.Action == FocusReviewAction.Move && byId.ContainsKey(item.PointId))
                {
                    order.Remove(item.PointId);
                    int position = item.AfterId == 0 ? 0 : order.IndexOf(item.AfterId) + 1;
                    order.Insert(Math.Clamp(position, 0, order.Count), item.PointId);
                    focusChangesApplied++;
                }
                else if (item.Action == FocusReviewAction.Add && !string.IsNullOrWhiteSpace(item.Text))
                {
                    var point = new FocusBulletPoint { Username = username, Text = item.Text.Trim() };
                    db.Insert(point);
                    byId[point.Id] = point;
                    int position = item.AfterId == 0 ? 0 : order.IndexOf(item.AfterId) + 1;
                    order.Insert(Math.Clamp(position, 0, order.Count), point.Id);
                    newLinks.Add((point.Id, item.ContextPointId, point.Text, item.AlsoLog));
                    focusChangesApplied++;
                }
                else if (item.Action == FocusReviewAction.Merge && byId.TryGetValue(item.AfterId, out var target))
                {
                    target.Text = item.Text.Trim();
                    db.Update(target);
                    focusChangesApplied++;
                    if (item.ContextPointId.HasValue)
                        newLinks.Add((target.Id, item.ContextPointId, target.Text, false));
                }
            }
            for (int i = 0; i < order.Count; i++)
            {
                var point = byId[order[i]];
                point.SortOrder = i + 1;
                db.Update(point);
            }
        });

        Companion? persona = null;
        int dataPointsAdded = 0;
        int ideaLoggingFailures = 0;
        foreach (var link in newLinks)
        {
            if (link.ContextId.HasValue)
            {
                var point = await connection.FindAsync<CompanionDataPoint>(link.ContextId.Value);
                if (point == null || point.Username != username) continue;
                point.FocusPointId = link.FocusId;
                await companions.SavePointAsync(point);
            }
            else if (link.AlsoLog && linkedGame != null)
            {
                persona ??= (await companions.EnsureSinglePersonaAsync(username)).Persona;
                var saved = await companions.SaveManualPointAsync(username, persona, "All of Bannister", link.Text, 3,
                    linkedGame.GameId, null, linkedGame.GameVisibility, "focus", link.FocusId);
                dataPointsAdded++;
                ideaLoggingFailures += saved.IdeaLoggingFailures;
            }
        }
        return new FocusApplyResult(focusChangesApplied,
            dataPointsAdded, ideaLoggingFailures);
    }

    public static async Task OfferAsync(ModeThemedPage page, string username,
        IReadOnlyList<int>? newPointIds)
    {
        if (newPointIds == null || newPointIds.Count == 0) return;
        string linkedGameId = LinkedGameId(username);
        if (string.IsNullOrWhiteSpace(linkedGameId)) return;
        var services = page.Handler?.MauiContext?.Services;
        if (services == null) return;
        var database = services.GetRequiredService<DatabaseService>();
        if (database.IsReadOnly) return;
        var companions = services.GetRequiredService<CompanionService>();
        var focus = new FocusContextService(database);
        var ids = newPointIds.ToHashSet();
        var source = new List<CompanionDataPoint>();
        foreach (var companion in await companions.GetCompanionsAsync(username))
            source.AddRange((await companions.GetPointsAsync(username, companion.Id))
                .Where(point => ids.Contains(point.Id) &&
                    string.Equals(point.GameId, linkedGameId, StringComparison.OrdinalIgnoreCase)));
        var games = (await services.GetRequiredService<GameService>().GetGamesAsync(username))
            .ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
        var mode = services.GetRequiredService<PrivacyModeService>().GetDisplayMode(username);
        source = source.Where(point => CompanionService.IsVisibleInDisplayMode(point, games, mode)).ToList();
        if (source.Count == 0) return;
        if (!await page.DisplayAlert("Place in Focus Context?",
            $"Review placement for {source.Count} new Context Game data point(s).", "Copy placement prompt", "Skip")) return;

        var current = await focus.GetPointsOrEmptyAsync(username);
        var prompt = new System.Text.StringBuilder();
        prompt.AppendLine("Suggest Focus Context placement for each new Context Game data point. Return exactly one line per new point, no Markdown or explanations.");
        prompt.AppendLine("Format: POINT|contextId|ADD|afterFocusId, POINT|contextId|SKIP|0, or POINT|contextId|MERGE|focusId|complete merged text.");
        prompt.AppendLine("Use afterFocusId 0 to insert at the start. Use stable Focus IDs, not list numbers. For MERGE, provide the complete replacement text; do not use a pipe or newline within it.");
        prompt.AppendLine("CURRENT FOCUS CONTEXT:");
        foreach (var (point, index) in current.Select((point, index) => (point, index)))
            prompt.AppendLine($"{index + 1}. [ID:{point.Id}] {point.Text}");
        prompt.AppendLine("NEW CONTEXT GAME POINTS:");
        foreach (var point in source) prompt.AppendLine($"[ID:{point.Id}] {point.Text}");
        await Clipboard.SetTextAsync(prompt.ToString());
        var response = await LlmTableImportFlow.ShowPasteOverlayAsync(page, "Paste placement",
            "Paste the POINT rows returned by the LLM.", "Review placement");
        if (string.IsNullOrWhiteSpace(response)) return;
        try
        {
        var byId = source.ToDictionary(point => point.Id);
        var focusIds = current.Select(point => point.Id).ToHashSet();
        var items = new List<FocusReviewItem>();
        var seen = new HashSet<int>();
        foreach (var line in response.ReplaceLineEndings("\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Trim().Split('|', 5);
            if (parts.Length < 4 || parts[0] != "POINT" ||
                !int.TryParse(parts[1], out int id) || !byId.ContainsKey(id) || !seen.Add(id) ||
                !int.TryParse(parts[3], out int anchor))
                throw new FormatException($"Invalid placement row: {line}");
            string action = parts[2].ToUpperInvariant();
            if (action == "ADD" && (anchor == 0 || focusIds.Contains(anchor)))
                items.Add(new FocusReviewItem { Action = FocusReviewAction.Add, ContextPointId = id,
                    AfterId = anchor, Text = byId[id].Text });
            else if (action == "MERGE" && focusIds.Contains(anchor) && parts.Length == 5 &&
                !string.IsNullOrWhiteSpace(parts[4]))
                items.Add(new FocusReviewItem { Action = FocusReviewAction.Merge, ContextPointId = id,
                    AfterId = anchor, Text = parts[4].Trim() });
            else if (action == "SKIP" && anchor == 0)
                items.Add(new FocusReviewItem { Action = FocusReviewAction.Skip,
                    ContextPointId = id, Text = byId[id].Text });
            else throw new FormatException($"Invalid placement row: {line}");
        }
        if (seen.Count != source.Count) throw new FormatException("Return one placement row for every new point.");
        var decision = await FocusReviewPage.ShowAsync(page.Navigation, username, current, items);
        if (decision != null) await ApplyAsync(username, decision.Selected, database, companions, null);
        }
        catch (FormatException ex)
        {
            await page.DisplayAlert("Invalid placement", ex.Message, "OK");
        }
    }
}
