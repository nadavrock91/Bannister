using Bannister.Models;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public const int OutlierMinimumExperimentPosts = 3;
    public const int OutlierMinimumComparisonPosts = 5;
    public const string OutlierRuleDescription = "Outliers require at least 3 measured posts in the experiment on that platform and 5 other measured track posts on the same platform. A post qualifies at 3x or more of the positive track median, excluding itself. Zero views count; missing and negative views do not. Single-post experiments are not flagged. The top outlier has the greatest views/median ratio; ties use excess views, then stable post/platform IDs.";

    // One sorted reference pool per platform. Removing the candidate by index avoids
    // re-sorting the whole track for every post. Platform IDs keep tracks separate.
    private sealed class OutlierBaseline
    {
        private readonly List<ClipsPostPlatformData> _sorted;
        private readonly Dictionary<int, int> _indices;
        public OutlierBaseline(IEnumerable<ClipsPostPlatformData> rows)
        {
            _sorted = rows.Where(r => r.TotalViews is >= 0).OrderBy(r => r.TotalViews).ThenBy(r => r.PostId).ToList();
            _indices = _sorted.Select((row, index) => (row.PostId, index)).ToDictionary(p => p.PostId, p => p.index);
        }
        public ClipsExperimentOutlier? Evaluate(ClipsPost post, int views)
        {
            int peers = _sorted.Count - 1;
            if (views <= 0 || peers < OutlierMinimumComparisonPosts || !_indices.TryGetValue(post.Id, out int removed)) return null;
            int At(int index) => _sorted[index >= removed ? index + 1 : index].TotalViews!.Value;
            int middle = peers / 2;
            double median = peers % 2 == 1 ? At(middle) : ((long)At(middle - 1) + At(middle)) / 2d;
            if (median <= 0 || views < ViralOutlierMedianMultiplier * median) return null;
            return new(post, views, median, peers);
        }
    }

    private static ClipsExperimentTopOutlier? GreatestOutlier(IReadOnlyList<ClipsExperimentPlatformStatistics> stats,
        IReadOnlyList<ClipsPostPlatformData> itemData, IReadOnlyList<ClipsExperimentPlatform> platforms)
    {
        var best = stats.SelectMany(platform => platform.Outliers.Select(post => (Platform: platform.Platform, Outlier: post)))
            .OrderByDescending(p => p.Outlier.Ratio).ThenByDescending(p => p.Outlier.Views - p.Outlier.TrackMedian!.Value)
            .ThenBy(p => p.Outlier.Post.Id).ThenBy(p => p.Platform.Id).FirstOrDefault();
        if (best.Outlier == null) return null;
        var byPlatform = itemData.Where(d => d.PostId == best.Outlier.Post.Id).ToDictionary(d => d.PlatformId);
        var breakdown = platforms.Where(p => p.ExperimentId == best.Outlier.Post.ExperimentId)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name).Select(p => new ClipsOutlierPlatformViews(
                p.Id, p.Name, byPlatform.GetValueOrDefault(p.Id)?.TotalViews)).ToList();
        return new(best.Outlier.Post, best.Platform, best.Outlier.Views, best.Outlier.TrackMedian!.Value,
            best.Outlier.ComparisonPosts, best.Outlier.Ratio, breakdown);
    }
}

public sealed record ClipsOutlierPlatformViews(int PlatformId, string Platform, int? Views);
public sealed record ClipsExperimentTopOutlier(ClipsPost Post, ClipsExperimentPlatform WinningPlatform,
    int Views, double TrackMedian, int ComparisonPosts, double Ratio, IReadOnlyList<ClipsOutlierPlatformViews> Platforms)
{
    public long TotalRecordedViews => Platforms.Where(p => p.Views is >= 0).Sum(p => (long)p.Views!.Value);
}
