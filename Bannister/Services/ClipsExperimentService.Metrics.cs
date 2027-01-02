using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public enum TimePart { Hours, Minutes, Seconds }

    // Each edit is a patch to the latest row, never a stale whole-form replacement.
    private static readonly HashSet<string> ScalarMetricColumns = [
        nameof(ClipsPostPlatformData.Retention3s), nameof(ClipsPostPlatformData.Retention10s),
        nameof(ClipsPostPlatformData.Retention20s), nameof(ClipsPostPlatformData.Retention30s),
        nameof(ClipsPostPlatformData.Retention60s), nameof(ClipsPostPlatformData.CompletionPercent),
        nameof(ClipsPostPlatformData.TotalViews), nameof(ClipsPostPlatformData.Shares), nameof(ClipsPostPlatformData.FollowersGained) ];

    public Task<ClipsPostPlatformData> SavePostMetricAsync(int postId, int platformId, string column, ClipsPostPlatformData value)
    {
        if (!ScalarMetricColumns.Contains(column)) throw new ArgumentException("Unknown platform metric.");
        if (VideoPlatformMetrics.Validate(value) is { } error) throw new ArgumentException(error);
        var property = typeof(ClipsPostPlatformData).GetProperty(column)!;
        return SaveMetricPatchAsync(postId, platformId, row => property.SetValue(row, property.GetValue(value)));
    }

    public Task<ClipsPostPlatformData> SavePostWatchPartAsync(int postId, int platformId, TimePart part, long? value, bool clearAll)
    {
        if (part == TimePart.Hours) throw new ArgumentException("Watch time uses minutes and seconds.");
        ValidateTimePart(part, value);
        return SaveMetricPatchAsync(postId, platformId, row =>
            row.AverageWatchSeconds = ReplaceTimePart(row.AverageWatchSeconds, part, value, clearAll, watch: true));
    }

    private async Task<ClipsPostPlatformData> SaveMetricPatchAsync(int postId, int platformId, Action<ClipsPostPlatformData> patch)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Edit platform metrics on your primary device.");
        await InitAsync(); var conn = await _db.GetConnectionAsync(); int parentId = 0;
        ClipsPostPlatformData result = null!;
        await conn.RunInTransactionAsync(db => {
            var post = db.Find<ClipsPost>(postId); var platform = db.Find<ClipsExperimentPlatform>(platformId);
            if (post == null || platform == null || post.ExperimentId != platform.ExperimentId)
                throw new InvalidOperationException("Choose a platform from this track.");
            parentId = post.ExperimentId;
            result = db.Table<ClipsPostPlatformData>().Where(d => d.PostId == postId && d.PlatformId == platformId)
                .OrderByDescending(d => d.UpdatedDate).FirstOrDefault() ?? new() { PostId = postId, PlatformId = platformId };
            patch(result); result.UpdatedDate = DateTime.UtcNow;
            if (result.Id == 0) db.Insert(result); else db.Update(result);
        });
        DataChanged?.Invoke(new("metrics", parentId, Metrics: result));
        return result;
    }

    public async Task<ClipsPost> SavePostLengthPartAsync(int postId, TimePart part, long? value, bool clearAll)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Edit video length on your primary device.");
        ValidateTimePart(part, value, minutesUnderHour: true);
        await InitAsync(); var conn = await _db.GetConnectionAsync(); ClipsPost result = null!;
        await conn.RunInTransactionAsync(db => {
            result = db.Find<ClipsPost>(postId) ?? throw new InvalidOperationException("This post was removed. Reopen the experiment.");
            result.VideoLengthSeconds = ReplaceTimePart(result.VideoLengthSeconds, part, value, clearAll, watch: false);
            db.Execute("UPDATE ClipsPost SET VideoLengthSeconds = ? WHERE Id = ?", result.VideoLengthSeconds, postId);
        });
        DataChanged?.Invoke(new("post", result.ExperimentId, Post: result));
        return result;
    }

    private static void ValidateTimePart(TimePart part, long? value, bool minutesUnderHour = false)
    {
        if (!Enum.IsDefined(part) || value < 0 || ((part == TimePart.Seconds || minutesUnderHour && part == TimePart.Minutes) && value > 59))
            throw new ArgumentException("Use whole digits; minutes/seconds must be 0–59 where applicable.");
    }
    private static long? ReplaceTimePart(long? current, TimePart part, long? value, bool clearAll, bool watch)
    {
        if (clearAll) return null;
        long total = current ?? 0, number = value ?? 0;
        return checked(part switch {
            TimePart.Hours => number * 3600 + total % 3600,
            TimePart.Minutes => watch ? number * 60 + total % 60 : total / 3600 * 3600 + number * 60 + total % 60,
            TimePart.Seconds => total / 60 * 60 + number,
            _ => throw new ArgumentException("Unknown time part.") });
    }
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
