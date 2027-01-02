using Bannister.Models;
using SQLite;
using System.Text.Json;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public sealed record PostDateRange(DateTime? First, DateTime? Last, int Posts);
    public static PostDateRange DatesFromPosts(ClipsExperimentItem item, IEnumerable<ClipsPost> posts)
    {
        var assigned = posts.Where(p => p.ExperimentId == item.ExperimentId && p.ExperimentItemId == item.Id).ToList();
        var dates = assigned.Select(p => p.PostedDate.Date).Where(d => d != DateTime.MinValue.Date).ToList();
        return dates.Count > 0 ? new(dates.Min(), dates.Max(), assigned.Count) : new(null, null, assigned.Count);
    }
    public static string FormatPostDates(ClipsExperimentItem item, PostDateRange dates) => dates.First is { } first
        ? FormatDatePair(first, dates.Last)
        : dates.Posts > 0 ? "Unknown post dates"
        : (item.Status is ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.Completed) && item.StartDate is { } start
            ? $"Started {start:MMM d, yyyy}" : "No posts yet";
    public static string FormatDatePair(DateTime? start, DateTime? end) => start == null && end == null ? "Not set"
        : start == null ? $"Through {end:MMM d, yyyy}" : end == null ? $"From {start:MMM d, yyyy}"
        : start.Value.Year == end.Value.Year ? $"{start:MMM d} \u2013 {end:MMM d, yyyy}" : $"{start:MMM d, yyyy} \u2013 {end:MMM d, yyyy}";

    public sealed record DateRepairChange(int Id, int Number, string Title, int ParentId,
        DateTime? OldStart, DateTime? OldEnd, DateTime NewStart, DateTime NewEnd, int Posts);
    [Table("video_experiment_date_repairs")]
    public sealed class DateRepairRecord
    {
        [PrimaryKey, AutoIncrement] public int Id { get; set; }
        public string Username { get; set; } = "";
        public string Track { get; set; } = "";
        public DateTime AppliedAtUtc { get; set; }
        public string ChangesJson { get; set; } = "";
    }
    public async Task<List<DateRepairChange>> PreviewDateRepairAsync(string username, string track)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Repair dates on your primary device.");
        VideoExperimentTracks.Validate(track);
        var conn = await _db.GetConnectionAsync();
        var items = await conn.QueryAsync<ClipsExperimentItem>("SELECT i.* FROM ClipsExperimentItem i JOIN ClipsExperiment e ON e.Id = i.ExperimentId WHERE i.Username = ? AND e.Track = ? AND i.IsDuplicate = 0", username, track);
        var posts = await conn.QueryAsync<ClipsPost>("SELECT p.* FROM ClipsPost p JOIN ClipsExperiment e ON e.Id = p.ExperimentId WHERE e.Track = ?", track);
        return items.OrderBy(i => i.Number).Select(i => (Item: i, Dates: DatesFromPosts(i, posts)))
            .Where(row => row.Dates.First != null && (row.Item.StartDate != row.Dates.First || row.Item.EndDate != row.Dates.Last))
            .Select(row => new DateRepairChange(row.Item.Id, row.Item.Number, row.Item.Title, row.Item.ExperimentId,
                row.Item.StartDate, row.Item.EndDate, row.Dates.First!.Value, row.Dates.Last!.Value, row.Dates.Posts)).ToList();
    }
    public async Task<int> ApplyDateRepairAsync(string username, string track, IReadOnlyList<DateRepairChange> approved)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Repair dates on your primary device.");
        VideoExperimentTracks.Validate(track);
        if (approved.Count == 0) return 0;
        if (approved.Select(c => c.Id).Distinct().Count() != approved.Count) throw new ArgumentException("Duplicate repair entries.");
        var conn = await _db.GetConnectionAsync();
        // This table is created only on the primary, after the user presses Apply.
        await conn.CreateTableAsync<DateRepairRecord>();
        using var notification = ObserveWrite("item", track: track);
        await conn.RunInTransactionAsync(db => {
            foreach (var change in approved) {
                var item = db.Find<ClipsExperimentItem>(change.Id);
                var parent = item == null ? null : db.Find<ClipsExperiment>(item.ExperimentId);
                if (item == null || item.Username != username || item.IsDuplicate || item.ExperimentId != change.ParentId || parent?.Track != track ||
                    item.StartDate != change.OldStart || item.EndDate != change.OldEnd)
                    throw new InvalidOperationException("An experiment changed after this preview. Cancel and preview the repair again.");
                var posts = db.Table<ClipsPost>().Where(p => p.ExperimentItemId == item.Id && p.ExperimentId == item.ExperimentId).ToList();
                var dates = DatesFromPosts(item, posts);
                if (dates.First != change.NewStart || dates.Last != change.NewEnd || dates.Posts != change.Posts)
                    throw new InvalidOperationException("Post dates or assignments changed after this preview. Cancel and preview again.");
            }
            foreach (var change in approved)
                db.Execute("UPDATE ClipsExperimentItem SET StartDate = ?, EndDate = ? WHERE Id = ?", change.NewStart, change.NewEnd, change.Id);
            db.Insert(new DateRepairRecord { Username = username, Track = track, AppliedAtUtc = DateTime.UtcNow,
                ChangesJson = JsonSerializer.Serialize(approved) });
        });
        return approved.Count;
    }

    public async Task<List<ClipsExperimentItem>> GetAssignmentCandidatesAsync(string username, int parentId, string track)
    {
        var parent = await (await _db.GetConnectionAsync()).FindAsync<ClipsExperiment>(parentId);
        if (parent?.Track != VideoExperimentTracks.Validate(track)) throw new InvalidOperationException("Return to the post's original track.");
        return (await GetExperimentItemsAsync(username, parentId)).Where(i => !i.IsDuplicate).ToList();
    }
    public Task AssignPostsAsync(string username, string track, int targetId, IReadOnlyList<int> postIds, bool startTarget = false) =>
        SaveAssignmentAsync(username, track, targetId, postIds, startTarget, null);
    public Task SaveAssignedPostAsync(string username, string track, ClipsPost post, int targetId, bool startTarget) =>
        SaveAssignmentAsync(username, track, targetId, [], startTarget, post);

    private async Task SaveAssignmentAsync(string username, string track, int targetId, IReadOnlyList<int> postIds, bool startTarget, ClipsPost? newPost)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Assign posts on your primary device.");
        VideoExperimentTracks.Validate(track);
        if (newPost?.Id > 0 || newPost?.VideoLengthSeconds < 0) throw new ArgumentException("Use an unsaved, valid post.");
        if (newPost == null && postIds.Count == 0) throw new ArgumentException("Select at least one post.");
        var conn = await _db.GetConnectionAsync();
        using var notification = ObserveWrite("post", track: track);
        await conn.RunInTransactionAsync(db => {
            var target = db.Find<ClipsExperimentItem>(targetId);
            var parent = target == null ? null : db.Find<ClipsExperiment>(target.ExperimentId);
            if (target == null || target.Username != username || target.IsDuplicate || parent?.Track != track)
                throw new InvalidOperationException("Choose a non-duplicate experiment in this track.");
            var posts = postIds.Distinct().Select(id => db.Find<ClipsPost>(id)
                ?? throw new InvalidOperationException("A selected post was deleted.")).ToList();
            if (newPost != null) posts.Add(newPost);
            if (posts.Any(p => p.ExperimentId != target.ExperimentId)) throw new InvalidOperationException("Choose an experiment in the post's track and series.");
            foreach (var post in posts) {
                if (post.Id == 0) { post.ExperimentItemId = targetId; db.Insert(post); }
                else db.Execute("UPDATE ClipsPost SET ExperimentItemId = ? WHERE Id = ?", targetId, post.Id);
            }
            if (startTarget && target.Status != ClipsExperimentItemStatus.Running) {
                // This one explicit choice does not displace other Running experiments.
                target.Status = ClipsExperimentItemStatus.Running; target.IsQueued = false; target.IsRun = false;
                target.IsExplicitlyNotYetRun = false; target.IsQueueParked = false; target.QueuePlacement = "";
                db.Execute("UPDATE ClipsExperimentItem SET Status = ?, IsQueued = 0, IsRun = 0, IsExplicitlyNotYetRun = 0, IsQueueParked = 0, QueuePlacement = '' WHERE Id = ?",
                    target.Status, target.Id);
                SyncExperimentIdea(db, target, create: false);
            }
        });
    }
}
