using Bannister.Models;

namespace Bannister.Services;

public sealed record ConsultJarvisVisibilitySummary(int Total, int Visible, int HiddenPrivate, int HiddenPublic)
{
    public int Hidden => Total - Visible;
    public string HiddenPoints => Hidden == HiddenPrivate ? $"{Hidden} private {(Hidden == 1 ? "point" : "points")}" :
        Hidden == HiddenPublic ? $"{Hidden} public {(Hidden == 1 ? "point" : "points")}" : $"{Hidden} {(Hidden == 1 ? "point" : "points")}";
    public static string ModeName(ActivityDisplayMode mode) => mode switch
    { ActivityDisplayMode.PublicOnly => "Public", ActivityDisplayMode.PrivateOnly => "Private", _ => "All" };
    public string EvidenceNotice(ActivityDisplayMode mode) => Hidden == 0 ? "All points visible in this mode." :
        $"{HiddenPoints} {(Hidden == 1 ? "is" : "are")} hidden in {ModeName(mode)} mode and won't be included.";
    public string CopyNotice(ActivityDisplayMode mode) => Hidden == 0 ? "All points visible in this mode." :
        $"{HiddenPoints} will not be included because you're in {ModeName(mode)} mode.";
}

public partial class CompanionService
{
    private static (List<string> Conditions, List<object> Args) ConsultEvidenceScope(
        string username, int companionId, string scope, IReadOnlyList<int>? pointIds)
    {
        var conditions = new List<string> { "p.Username = ?", "p.CompanionId = ?", "p.Status = 'active'" };
        var args = new List<object> { username, companionId };
        if (scope == "") conditions.Add("(p.GameId IS NULL OR p.GameId = '')");
        else if (scope != "*") { conditions.Add("p.GameId = ? COLLATE NOCASE"); args.Add(scope); }
        if (pointIds != null)
            conditions.Add(pointIds.Count == 0 ? "0 = 1" : "p.Id IN (" + string.Join(",", pointIds.Distinct()) + ")");
        return (conditions, args);
    }

    private const string ConsultEvidenceJoin =
        " FROM companion_data_points p LEFT JOIN games g ON g.GameId = p.GameId AND g.Username = p.Username WHERE ";

    // Only aggregate counts are read for hidden points; their text is never loaded.
    public async Task<ConsultJarvisVisibilitySummary> GetConsultEvidenceVisibilityAsync(
        string username, int companionId, ActivityDisplayMode mode, string scope, IReadOnlyList<int>? pointIds = null)
    {
        var conn = await ConnectionAsync();
        var columns = (await conn.GetTableInfoAsync("companion_data_points"))
            .Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (columns.Count == 0) return new(0, 0, 0, 0);
        string visibility = columns.Contains("VisibilityOverride") ? "p.VisibilityOverride" : "NULL";
        string effective = $"COALESCE({visibility}, g.GameVisibility, 2)";
        var (conditions, args) = ConsultEvidenceScope(username, companionId, scope, pointIds);
        var counts = await conn.QueryAsync<ConsultVisibilityCount>(
            $"SELECT {effective} AS Visibility, COUNT(*) AS Count" + ConsultEvidenceJoin +
            string.Join(" AND ", conditions) + $" GROUP BY {effective}", args.ToArray());
        bool Visible(ConsultVisibilityCount count) => GameDisplayRules.AllowsVisibility(count.Visibility, mode);
        return new(counts.Sum(c => c.Count), counts.Where(Visible).Sum(c => c.Count),
            counts.Where(c => c.Visibility == 0 && !Visible(c)).Sum(c => c.Count),
            counts.Where(c => c.Visibility == 1 && !Visible(c)).Sum(c => c.Count));
    }

    public sealed class ConsultVisibilityCount
    {
        public int Visibility { get; set; }
        public int Count { get; set; }
    }

    // Read-only projection: no timestamps or image payloads are needed in the evidence picker.
    public async Task<(List<CompanionDataPoint> Points, int Total)> GetConsultEvidencePageAsync(
        string username, int companionId, ActivityDisplayMode mode, string scope,
        int page, int pageSize, IReadOnlyList<int>? pointIds = null)
    {
        var conn = await ConnectionAsync();
        var columns = (await conn.GetTableInfoAsync("companion_data_points"))
            .Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (columns.Count == 0) return ([], 0);
        string visibility = columns.Contains("VisibilityOverride") ? "p.VisibilityOverride" : "NULL";
        var (conditions, args) = ConsultEvidenceScope(username, companionId, scope, pointIds);
        if (mode != ActivityDisplayMode.All)
        {
            var allowed = Enumerable.Range(0, 3).Where(v => GameDisplayRules.AllowsVisibility(v, mode)).ToArray();
            conditions.Add($"COALESCE({visibility}, g.GameVisibility, 2) IN (?, ?)");
            args.Add(allowed[0]); args.Add(allowed[1]);
        }
        string from = ConsultEvidenceJoin + string.Join(" AND ", conditions);
        int total = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*)" + from, args.ToArray());
        pageSize = Math.Clamp(pageSize, 1, 200);
        int boundedPage = Math.Clamp(page, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
        var pageArgs = args.Concat(new object[] { pageSize, (boundedPage - 1) * pageSize }).ToArray();
        var points = await conn.QueryAsync<CompanionDataPoint>($"SELECT p.Id, p.Text, p.Priority, p.GameId, p.Category, p.Status, {visibility} AS VisibilityOverride" + from +
            " ORDER BY p.Priority DESC, p.CreatedAt DESC, p.Id DESC LIMIT ? OFFSET ?", pageArgs);
        return (points, total);
    }
}
