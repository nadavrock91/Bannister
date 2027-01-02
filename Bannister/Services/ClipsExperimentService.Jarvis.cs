using System.Globalization;
using Bannister.Models;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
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
        var correlations = await GetCorrelationsAsync(username, collectionId);
        var settings = await GetQueueSettingsAsync(username, track);
        var foundation = await GetFoundationSnapshotAsync(username, collectionId);
        var evidence = await Task.Run(() => BuildJarvisEvidence(username, collection, items, posts, platforms, metrics, correlations, settings, DateTime.Today));
        return AddFoundationEvidence(evidence, foundation, items, posts, platforms);
    }

    /// <summary>Compact evidence from one collection/track, using the page's existing statistics and outlier rules.</summary>
    public static ConsultJarvisLinkedEvidence BuildJarvisEvidence(string username, ClipsExperiment collection,
        IReadOnlyList<ClipsExperimentItem> items, IReadOnlyList<ClipsPost> posts,
        IReadOnlyList<ClipsExperimentPlatform> platforms, IReadOnlyList<ClipsPostPlatformData> metrics,
        IReadOnlyList<ClipsSuspectedCorrelation> correlations,
        ClipsExperimentQueueSettings settings, DateTime today)
    {
        VideoExperimentTracks.Validate(collection.Track);
        string Compact(string value, int limit) { var s = value.ReplaceLineEndings(" ").Trim(); return s.Length <= limit ? s : s[..limit] + "… [truncated]"; }
        string Number(double? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "unknown";
        string Section(ClipsExperimentItem item) => item.IsDuplicate ? "duplicates" : item.Status switch {
            ClipsExperimentItemStatus.Running => "running", ClipsExperimentItemStatus.Completed => "completed",
            ClipsExperimentItemStatus.NotRelevant => "notRelevant",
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
                $"{Compact(s.Platform.Name, 50)} avg views={Number(s.AllPosts.AverageViews)}, " +
                $"retention3/10/20/30/60s={Number(s.AllPosts.AverageRetention3s)}/{Number(s.AllPosts.AverageRetention10s)}/{Number(s.AllPosts.AverageRetention20s)}/{Number(s.AllPosts.AverageRetention30s)}/{Number(s.AllPosts.AverageRetention60s)}%, " +
                $"avg watch m:ss={VideoPlatformMetrics.WatchTime(s.AllPosts.AverageWatchSeconds)}, completion={Number(s.AllPosts.AverageCompletionPercent)}%, " +
                $"avg shares={Number(s.AllPosts.AverageShares)}, shares/1000 views={Number(s.AllPosts.AverageSharesPerThousand)}, " +
                $"avg followers gained={Number(s.AllPosts.AverageFollowersGained)}, followers/1000 views={Number(s.AllPosts.AverageFollowersPerThousand)}, outlier={s.Outliers.Count > 0}"));
            results.Add($"VE-EXP{item.Id}: {Compact(item.Title, 120)} | {Section(item)} | posts={itemPosts.Count}, measured={postTotals.Count}; " +
                $"total views={(postTotals.Count == 0 ? "unknown" : postTotals.Sum().ToString(CultureInfo.InvariantCulture))}, avg per measured post={Number(postTotals.Count == 0 ? null : postTotals.Average())}, best post={(postTotals.Count == 0 ? "unknown" : postTotals.Max().ToString(CultureInfo.InvariantCulture))}; " +
                $"outlier={platformStats.Any(s => s.Outliers.Count > 0)}" + (perPlatform.Length > 0 ? " | " + perPlatform : " | no recorded platform metrics"));
        }
        var scopedCorrelations = correlations.Where(c => c.ExperimentId == collection.Id && c.Username == username).OrderByDescending(c => c.UpdatedAtUtc).ToList();
        string Text(IEnumerable<string> lines) => string.Join("\n", lines.DefaultIfEmpty("None recorded."));
        return new([
            new("VE-RESULTS", "Running/completed results", "Views sum recorded platforms, not unique viewers. Missing measurements are unknown; compare like platforms. Likes are not stored. Metric averages skip unknowns. Shares/followers per 1000 views are arithmetic averages of measured post rates, excluding missing or zero views (not pooled rates). " + OutlierRuleDescription + "\n" + Text(results), results.Count),
            new("VE-CORRELATIONS", "Suspected correlations · observations, not proven causes", Text(scopedCorrelations.Select(c => {
                long total = (long)c.Happened + c.DidNotHappen;
                return $"VE-CORR{c.Id}: {Compact(c.Text, 350)} | Happened={c.Happened}, Didn't happen={c.DidNotHappen}; ratio={(total == 0 ? "no observations" : Number(100d * c.Happened / total) + "%")}";
            })), scopedCorrelations.Count),
            new("VE-EXPERIMENTS", "Existing experiments (use VE-EXP IDs for duplicateOf; titles may be shortened) · order within each section", Text(scopedItems.GroupBy(Section).SelectMany(g => g.OrderBy(i => i.SortOrder).ThenByDescending(i => i.CreatedDate).Select((i, index) =>
                $"VE-EXP{i.Id}: {Compact(i.Title, 120)} | section={g.Key}, order={index + 1}; steps={Compact(string.Join(" / ", StepTexts(i.Description).Take(4)), 260)}"))), scopedItems.Count),
            new("VE-QUEUE", "Track and queue rules", $"Track: {VideoExperimentTracks.Label(collection.Track)}; collection={collection.Id}. Never mix tracks. {UpNextPromptRule(settings, today)}Explicit user placement/order always wins. Otherwise follow the caller-selected unspecified-placement policy; rank positions within each section by expected value, not input listing order. Existing experiments describe planned methods, not evidence of success. For evidence-based placement, strongest expected value goes to upNext, other well-supported ideas to doEventually, and speculative or weakly supported ideas to notYetRun. Explain both placement and position using the results, data points and correlations above, cite VE-EXP/CG-DP/VE-CORR references in each reason, and say 'no evidence' when guessing.", 1)
        ], PrivacyNotice: "Video Experiments has no per-item privacy filter. Image-only activity references are redacted; Context Game/Focus points are not included unless explicitly requested.");
    }
}
