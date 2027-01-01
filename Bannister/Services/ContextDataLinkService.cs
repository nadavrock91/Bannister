using System.Text.Json;
using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed record ContextGameDataLink(string GameId, string? Category = null, bool Automatic = false);
public sealed record ContextDataLinkSettings(List<ContextGameDataLink> Links, bool? IncludeFocus = null, string? TrackGameId = null);
[Table("context_data_link_settings")]
public sealed class ContextDataLinkSettingsRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    public string Username { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Json { get; set; } = "";
}
public sealed record ContextGameLinkedEvidence(ContextGameDataLink Link, string Label,
    ConsultJarvisEvidenceSection Section, int HiddenPrivate, int HiddenPublic, int AlreadyIncluded,
    IReadOnlyList<int> IncludedIds, IReadOnlyList<int> HiddenPrivateIds, IReadOnlyList<int> HiddenPublicIds)
{
    public int Hidden => HiddenPrivate + HiddenPublic;
    public string Notice(ActivityDisplayMode mode) => Hidden == 0 ? "All points visible in this mode." :
        $"{Hidden} {(Hidden == HiddenPrivate ? "private " : Hidden == HiddenPublic ? "public " : "")}points hidden in {ConsultJarvisVisibilitySummary.ModeName(mode)} mode and won't be included.";
}

/// <summary>Synced caller/track link settings and read-only, visibility-filtered Context Game evidence.</summary>
public sealed class ContextDataLinkService(DatabaseService db, CompanionService companions, GameService games)
{
    public const int EvidenceLimit = 40;
    public bool IsReadOnly => db.IsReadOnly;
    public async Task EnsureSchemaAsync()
    {
        var conn = await db.GetConnectionAsync();
        if (!db.IsReadOnly) await conn.CreateTableAsync<ContextDataLinkSettingsRow>();
        else {
            var columns = (await conn.GetTableInfoAsync("context_data_link_settings")).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!new[] { "Key", "Username", "Scope", "Json" }.All(columns.Contains))
                throw new InvalidOperationException("Context Game links need a fresh sync from your primary device.");
        }
    }
    private static string Key(string username, string scope) => JsonSerializer.Serialize(new[] { username, scope });
    public async Task<ContextDataLinkSettings> GetAsync(string username, string scope)
    {
        await EnsureSchemaAsync();
        var row = await (await db.GetConnectionAsync()).FindAsync<ContextDataLinkSettingsRow>(Key(username, scope));
        return row == null ? new([]) : JsonSerializer.Deserialize<ContextDataLinkSettings>(row.Json)
            ?? throw new InvalidOperationException("The saved Context Game links could not be read.");
    }
    public async Task SaveAsync(string username, string scope, ContextDataLinkSettings settings)
    {
        if (db.IsReadOnly) throw new ReadOnlyDatabaseException("Change Context Game links on your primary device.");
        await EnsureSchemaAsync();
        await (await db.GetConnectionAsync()).InsertOrReplaceAsync(new ContextDataLinkSettingsRow {
            Key = Key(username, scope), Username = username, Scope = scope, Json = JsonSerializer.Serialize(settings) });
    }
    public Task<ContextDataLinkSettings> TrackAsync(string username, string track) => GetAsync(username, "video-track:" + VideoExperimentTracks.Validate(track));
    public async Task<IReadOnlyList<ContextGameDataLink>> TrackLinksAsync(string username, string track)
    {
        var settings = await TrackAsync(username, track);
        return settings.TrackGameId is { Length: > 0 } game ? [new(game, Automatic: true)] : [];
    }
    public async Task<List<CompanionDataPoint>> ReadGamePointsAsync(string username, string gameId, ActivityDisplayMode mode)
    {
        var persona = (await companions.EnsureSinglePersonaAsync(username)).Persona;
        var result = new List<CompanionDataPoint>(); int page = 1, total;
        do {
            var batch = await companions.GetPointPageAsync(username, persona.Id, false, mode, gameId, false, null, false, null, page++, 200);
            result.AddRange(batch.Points); total = batch.Total;
            if (batch.Points.Count == 0) break;
        } while (result.Count < total);
        return result;
    }
    public async Task<List<ContextGameLinkedEvidence>> EvidenceAsync(string username, ActivityDisplayMode mode, IReadOnlyList<ContextGameDataLink> links,
        Func<string, string>? redact = null)
    {
        if (links.Count == 0) return [];
        var conn = await db.GetConnectionAsync();
        var persona = (await companions.EnsureSinglePersonaAsync(username)).Persona;
        var allGames = (await games.GetGamesAsync(username)).Concat(await games.GetInactiveGamesAsync(username)).DistinctBy(g => g.GameId).ToDictionary(g => g.GameId);
        var result = new List<ContextGameLinkedEvidence>(); var seen = new HashSet<int>();
        foreach (var link in links.DistinctBy(l => (l.GameId, l.Category))) {
            var game = allGames.GetValueOrDefault(link.GameId);
            string gameName = game == null ? "Missing game" : GameDisplayRules.AllowsVisibility(game.GameVisibility, mode) ? game.DisplayName : "🔒 Hidden game";
            string where = "p.Username=? AND p.CompanionId=? AND p.Status='active' AND p.GameId=? COLLATE NOCASE";
            var args = new List<object> { username, persona.Id, link.GameId };
            if (link.Category == "") where += " AND (p.Category IS NULL OR p.Category='')";
            else if (link.Category != null) { where += " AND p.Category=? COLLATE NOCASE"; args.Add(link.Category); }
            string join = " FROM companion_data_points p LEFT JOIN games g ON g.GameId=p.GameId AND g.Username=p.Username WHERE ";
            var counts = await conn.QueryAsync<CompanionService.ConsultVisibilityCount>(
                "SELECT COALESCE(p.VisibilityOverride,g.GameVisibility,2) AS Visibility,COUNT(*) AS Count" + join + where + " GROUP BY COALESCE(p.VisibilityOverride,g.GameVisibility,2)", args.ToArray());
            int hiddenPrivate = counts.Where(c => c.Visibility == 0 && !GameDisplayRules.AllowsVisibility(c.Visibility, mode)).Sum(c => c.Count);
            int hiddenPublic = counts.Where(c => c.Visibility == 1 && !GameDisplayRules.AllowsVisibility(c.Visibility, mode)).Sum(c => c.Count);
            int visible = counts.Where(c => GameDisplayRules.AllowsVisibility(c.Visibility, mode)).Sum(c => c.Count);
            var allowed = Enumerable.Range(0, 3).Where(v => GameDisplayRules.AllowsVisibility(v, mode)).ToArray();
            var hiddenIds = mode == ActivityDisplayMode.All ? new List<HiddenPointId>() :
                await conn.QueryAsync<HiddenPointId>("SELECT p.Id,COALESCE(p.VisibilityOverride,g.GameVisibility,2) AS Visibility" + join + where +
                    " AND COALESCE(p.VisibilityOverride,g.GameVisibility,2) NOT IN (" + string.Join(",", allowed) + ")", args.ToArray());
            where += " AND COALESCE(p.VisibilityOverride,g.GameVisibility,2) IN (" + string.Join(",", allowed) + ")";
            args.Add(EvidenceLimit);
            var rows = await conn.QueryAsync<CompanionDataPoint>("SELECT p.Id,p.Text,p.Priority,p.GameId,p.Category" + join + where +
                " ORDER BY p.Priority DESC,p.CreatedAt DESC,p.Id DESC LIMIT ?", args.ToArray());
            var included = rows.Where(p => seen.Add(p.Id)).ToList();
            string EvidenceText(string text) { text = redact?.Invoke(text) ?? text; return text.Length <= 1000 ? text : text[..1000] + "… [text truncated; full point is available in the app]"; }
            string categoryName = link.Category == null ? "All" : visible == 0 && hiddenPrivate + hiddenPublic > 0 ? "🔒 Hidden category" : link.Category == "" ? "No category" : link.Category;
            string label = $"Context Game · {gameName} · {categoryName}";
            var section = new ConsultJarvisEvidenceSection("CG-LINK-" + (result.Count + 1), label,
                "CG-DP followed by a number identifies a Context Game point; use that integer ID for extraction changes.\n" +
                string.Join("\n", included.Select(p => $"CG-DP{p.Id} [priority {p.Priority}]: {EvidenceText(p.Text)}")), included.Count, Math.Max(0, visible - rows.Count));
            result.Add(new(link, label, section, hiddenPrivate, hiddenPublic, rows.Count - included.Count,
                included.Select(p => p.Id).ToList(), hiddenIds.Where(p => p.Visibility == 0).Select(p => p.Id).ToList(), hiddenIds.Where(p => p.Visibility == 1).Select(p => p.Id).ToList()));
        }
        return result;
    }
    public sealed class HiddenPointId { public int Id { get; set; } public int Visibility { get; set; } }
}
