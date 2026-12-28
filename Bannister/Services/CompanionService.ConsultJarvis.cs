using Bannister.Models;

namespace Bannister.Services;

public partial class CompanionService
{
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
        var conditions = new List<string> { "p.Username = ?", "p.CompanionId = ?", "p.Status = 'active'" };
        var args = new List<object> { username, companionId };
        if (scope == "") conditions.Add("(p.GameId IS NULL OR p.GameId = '')");
        else if (scope != "*") { conditions.Add("p.GameId = ? COLLATE NOCASE"); args.Add(scope); }
        if (pointIds != null)
            conditions.Add(pointIds.Count == 0 ? "0 = 1" : "p.Id IN (" + string.Join(",", pointIds.Distinct()) + ")");
        if (mode != ActivityDisplayMode.All)
        {
            var allowed = Enumerable.Range(0, 3).Where(v => GameDisplayRules.AllowsVisibility(v, mode)).ToArray();
            conditions.Add($"COALESCE({visibility}, g.GameVisibility, 2) IN (?, ?)");
            args.Add(allowed[0]); args.Add(allowed[1]);
        }
        string from = " FROM companion_data_points p LEFT JOIN games g ON g.GameId = p.GameId AND g.Username = p.Username WHERE " +
            string.Join(" AND ", conditions);
        int total = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*)" + from, args.ToArray());
        pageSize = Math.Clamp(pageSize, 1, 200);
        int boundedPage = Math.Clamp(page, 1, Math.Max(1, (total + pageSize - 1) / pageSize));
        var pageArgs = args.Concat(new object[] { pageSize, (boundedPage - 1) * pageSize }).ToArray();
        var points = await conn.QueryAsync<CompanionDataPoint>($"SELECT p.Id, p.Text, p.Priority, p.GameId, p.Category, p.Status, {visibility} AS VisibilityOverride" + from +
            " ORDER BY p.Priority DESC, p.CreatedAt DESC, p.Id DESC LIMIT ? OFFSET ?", pageArgs);
        return (points, total);
    }
}
