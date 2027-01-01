using System.Globalization;
using Bannister.Models;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public const int JarvisPointLimit = 40;

    public async Task<ConsultJarvisLinkedEvidence> GetJarvisEvidenceAsync(string username, int collectionId, string track)
    {
        VideoExperimentTracks.Validate(track);
        if (!await HasTrackSchemaAsync()) throw new InvalidOperationException("Video Experiments needs a fresh sync from your primary device.");
        var conn = await _db.GetConnectionAsync();
        var collection = await conn.FindAsync<ClipsExperiment>(collectionId);
        if (collection == null || collection.Track != track) throw new InvalidOperationException("The selected Video Experiments track is no longer available.");
        var items = await GetExperimentItemsAsync(username, collectionId);
        var posts = await GetPostsAsync(collectionId);
        var platforms = await GetPlatformsAsync(collectionId);
        var metrics = await GetPlatformDataForExperimentAsync(collectionId);
        int pointCount = await conn.Table<ClipsDataPoint>().Where(p => p.Username == username && p.ExperimentId == collectionId).CountAsync();
        var points = await conn.Table<ClipsDataPoint>().Where(p => p.Username == username && p.ExperimentId == collectionId)
            .OrderByDescending(p => p.CreatedDate).ThenByDescending(p => p.Id).Take(JarvisPointLimit).ToListAsync();
        var correlations = await GetCorrelationsAsync(username, collectionId);
        var settings = await GetQueueSettingsAsync(username, track);
        return await Task.Run(() => BuildJarvisEvidence(username, collection, items, posts, platforms, metrics, points, pointCount, correlations, settings, DateTime.Today));
    }

    /// <summary>Compact evidence from one collection/track, using the page's existing statistics and outlier rules.</summary>
    public static ConsultJarvisLinkedEvidence BuildJarvisEvidence(string username, ClipsExperiment collection,
        IReadOnlyList<ClipsExperimentItem> items, IReadOnlyList<ClipsPost> posts,
        IReadOnlyList<ClipsExperimentPlatform> platforms, IReadOnlyList<ClipsPostPlatformData> metrics,
        IReadOnlyList<ClipsDataPoint> points, int pointCount, IReadOnlyList<ClipsSuspectedCorrelation> correlations,
        ClipsExperimentQueueSettings settings, DateTime today)
    {
        VideoExperimentTracks.Validate(collection.Track);
        string Compact(string value, int limit) { var s = value.ReplaceLineEndings(" ").Trim(); return s.Length <= limit ? s : s[..limit] + "… [truncated]"; }
        string Number(double? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "unknown";
        string Section(ClipsExperimentItem item) => item.IsDuplicate ? "duplicates" : item.Status switch {
            ClipsExperimentItemStatus.Running => "running", ClipsExperimentItemStatus.Completed => "completed",
            ClipsExperimentItemStatus.Queued => item.QueuePlacement == ClipsExperimentQueuePlacement.UpNext ? "upNext" : "doEventually", _ => "notYetRun" };
        var scopedItems = items.Where(i => i.ExperimentId == collection.Id && i.Username == username).ToList();
        var scopedPosts = posts.Where(p => p.ExperimentId == collection.Id).ToList();
        var scopedPlatforms = platforms.Where(p => p.ExperimentId == collection.Id).ToList();
        var postIds = scopedPosts.Select(p => p.Id).ToHashSet(); var platformIds = scopedPlatforms.Select(p => p.Id).ToHashSet();
        var scopedMetrics = metrics.Where(m => postIds.Contains(m.PostId) && platformIds.Contains(m.PlatformId))
            .GroupBy(m => (m.PostId, m.PlatformId)).Select(g => g.OrderByDescending(m => m.UpdatedDate).First()).ToList();
        var stats = CalculateExperimentItemStatistics(scopedItems, scopedPosts, scopedPlatforms, scopedMetrics).ToDictionary(s => s.Experiment.Id);
        var results = new List<string>();
        foreach (var item in scopedItems.Where(i => !i.IsDuplicate && i.Status is ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.Completed)) {
            var itemPosts = scopedPosts.Where(p => p.ExperimentItemId == item.Id).ToList();
            var itemIds = itemPosts.Select(p => p.Id).ToHashSet();
            var measured = scopedMetrics.Where(m => itemIds.Contains(m.PostId) && m.TotalViews.HasValue).ToList();
            var postTotals = measured.GroupBy(m => m.PostId).Select(g => g.Sum(m => (long)m.TotalViews!.Value)).ToList();
            var platformStats = stats.GetValueOrDefault(item.Id)?.Platforms ?? [];
            string perPlatform = string.Join("; ", platformStats.Select(s =>
                $"{Compact(s.Platform.Name, 50)} avg views={Number(s.AllPosts.AverageViews)}, retention10/20/30s={Number(s.AllPosts.AverageRetention10s)}/{Number(s.AllPosts.AverageRetention20s)}/{Number(s.AllPosts.AverageRetention30s)}%, outlier={s.Outliers.Count > 0}"));
            results.Add($"VE-EXP{item.Id}: {Compact(item.Title, 120)} | {Section(item)} | posts={itemPosts.Count}, measured={postTotals.Count}; " +
                $"total views={(postTotals.Count == 0 ? "unknown" : postTotals.Sum().ToString(CultureInfo.InvariantCulture))}, avg per measured post={Number(postTotals.Count == 0 ? null : postTotals.Average())}, best post={(postTotals.Count == 0 ? "unknown" : postTotals.Max().ToString(CultureInfo.InvariantCulture))}; " +
                $"outlier={platformStats.Any(s => s.Outliers.Count > 0)}" + (perPlatform.Length > 0 ? " | " + perPlatform : " | no recorded platform metrics"));
        }
        var selectedPoints = points.Where(p => p.ExperimentId == collection.Id && p.Username == username)
            .OrderByDescending(p => p.CreatedDate).ThenByDescending(p => p.Id).Take(JarvisPointLimit).ToList();
        var scopedCorrelations = correlations.Where(c => c.ExperimentId == collection.Id && c.Username == username).OrderByDescending(c => c.UpdatedAtUtc).ToList();
        string Text(IEnumerable<string> lines) => string.Join("\n", lines.DefaultIfEmpty("None recorded."));
        return new([
            new("VE-RESULTS", "Running/completed results", "Views sum recorded platforms, not unique viewers. Missing measurements are unknown; compare like platforms. Likes/shares are not stored. Retention is the stored average percentage; outliers use the existing page rule.\n" + Text(results), results.Count),
            new("VE-POINTS", "Video Experiments data points · newest first", Text(selectedPoints.Select(p => $"VE-DP{p.Id} ({p.CreatedDate:yyyy-MM-dd}): {Compact(p.Text, 700)}")), selectedPoints.Count, Math.Max(0, pointCount - selectedPoints.Count)),
            new("VE-CORRELATIONS", "Suspected correlations · observations, not proven causes", Text(scopedCorrelations.Select(c => {
                long total = (long)c.Happened + c.DidNotHappen;
                return $"VE-CORR{c.Id}: {Compact(c.Text, 350)} | Happened={c.Happened}, Didn't happen={c.DidNotHappen}; ratio={(total == 0 ? "no observations" : Number(100d * c.Happened / total) + "%")}";
            })), scopedCorrelations.Count),
            new("VE-EXPERIMENTS", "Existing experiments · order within each section", Text(scopedItems.GroupBy(Section).SelectMany(g => g.OrderBy(i => i.SortOrder).ThenByDescending(i => i.CreatedDate).Select((i, index) =>
                $"VE-EXP{i.Id}: {Compact(i.Title, 120)} | section={g.Key}, order={index + 1}; steps={Compact(string.Join(" / ", StepTexts(i.Description).Take(4)), 260)}"))), scopedItems.Count),
            new("VE-QUEUE", "Track and queue rules", $"Track: {VideoExperimentTracks.Label(collection.Track)}; collection={collection.Id}. Never mix tracks. Today's Up Next limit ({today:yyyy-MM-dd}, {today.DayOfWeek})={Math.Max(0, settings.GetLimit(today.DayOfWeek))}; overflow goes to doEventually. Honor explicit placement/order; otherwise default to notYetRun, stating the assumption. Existing experiments describe planned methods, not evidence of success. Base placement/order on the results, data points and correlations above, cite VE-EXP/VE-DP/VE-CORR references in each reason, and say 'no evidence' when guessing.", 1)
        ], PrivacyNotice: "Video Experiments has no per-item privacy filter. Image-only activity references are redacted; Context Game/Focus points are not included unless explicitly requested.");
    }
}
