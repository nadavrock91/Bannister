using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    private static async Task<bool> HasMetricColumnsAsync(ISQLiteAsyncConnection conn)
    {
        var names = (await conn.GetTableInfoAsync("ClipsPostPlatformData")).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new[] { nameof(ClipsPostPlatformData.Retention3s), nameof(ClipsPostPlatformData.Retention60s),
            nameof(ClipsPostPlatformData.AverageWatchSeconds), nameof(ClipsPostPlatformData.CompletionPercent),
            nameof(ClipsPostPlatformData.Shares), nameof(ClipsPostPlatformData.FollowersGained) }.All(names.Contains);
    }
    public async Task SavePostPlatformDataAsync(ClipsPostPlatformData data)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Edit platform metrics on your primary device.");
        if (VideoPlatformMetrics.Validate(data) is { } error) throw new ArgumentException(error);
        await InitAsync(); var conn = await _db.GetConnectionAsync(); int parentId = 0;
        await conn.RunInTransactionAsync(db => {
            var post = db.Find<ClipsPost>(data.PostId); var platform = db.Find<ClipsExperimentPlatform>(data.PlatformId);
            if (post == null || platform == null || post.ExperimentId != platform.ExperimentId)
                throw new InvalidOperationException("Choose a platform from this track.");
            parentId = post.ExperimentId;
            var existing = data.Id > 0 ? db.Find<ClipsPostPlatformData>(data.Id) : db.Table<ClipsPostPlatformData>()
                .Where(d => d.PostId == data.PostId && d.PlatformId == data.PlatformId).OrderByDescending(d => d.UpdatedDate).FirstOrDefault();
            if (data.Id > 0 && existing == null) throw new InvalidOperationException("The metric row was removed. Reopen the post.");
            if (existing != null && (existing.PostId != data.PostId || existing.PlatformId != data.PlatformId))
                throw new InvalidOperationException("The metric row belongs to another post or track.");
            data.UpdatedDate = DateTime.UtcNow;
            if (existing != null) { data.Id = existing.Id; db.Update(data); } else db.Insert(data);
        });
        DataChanged?.Invoke(new("metrics", parentId, Metrics: data));
    }
}
