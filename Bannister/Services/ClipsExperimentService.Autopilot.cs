using Bannister.Models;
using SQLite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bannister.Services;

public sealed record VideoFoundationSnapshot(VideoMetricSnapshot Metrics, IReadOnlyList<VideoEditingPromptVersion> Prompts,
    IReadOnlyList<VideoDataRequest> Requests, IReadOnlyList<VideoDataUnavailable> Unavailable);

public partial class ClipsExperimentService
{
    private async Task CreateFoundationSchemaAsync(ISQLiteAsyncConnection db)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Sync the autopilot schema from your primary device.");
        await db.CreateTableAsync<VideoEditingPromptVersion>(); await db.CreateTableAsync<VideoMetricDefinition>();
        await db.CreateTableAsync<VideoMetricValue>(); await db.CreateTableAsync<VideoDataRequest>();
        await db.CreateTableAsync<VideoDataUnavailable>(); await db.CreateTableAsync<VideoExperimentOperation>();
        await db.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS video_prompt_version ON video_editing_prompt_versions(ExperimentItemId,Version)");
        await db.ExecuteAsync("DROP INDEX IF EXISTS video_metric_name");
        await db.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS video_metric_active_name ON video_metric_definitions(Username,Track,NormalizedName,ObservationWindow) WHERE IsRetired=0");
        await db.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS video_metric_observation ON video_metric_values(MetricKey,PostId,PlatformId,ObservationWindow)");
        await db.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS video_request_field ON video_data_requests(ExperimentItemId,MetricKey,PlatformId,ObservationWindow)");
        await db.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS video_unavailable_field ON video_data_unavailable(RequestId,PostId)");
        await db.ExecuteAsync("CREATE TRIGGER IF NOT EXISTS video_prompt_immutable_update BEFORE UPDATE ON video_editing_prompt_versions BEGIN SELECT RAISE(ABORT,'Prompt versions are immutable'); END");
        await db.ExecuteAsync("CREATE TRIGGER IF NOT EXISTS video_prompt_immutable_delete BEFORE DELETE ON video_editing_prompt_versions BEGIN SELECT RAISE(ABORT,'Prompt versions are immutable'); END");
    }
    public async Task<bool> HasFoundationSchemaAsync()
    {
        await InitAsync(); var db = await _db.GetConnectionAsync();
        foreach (var (table, columns) in new[] {
            ("ClipsExperimentItem", new[]{"ParentExperimentItemId","RootExperimentItemId","IterationNumber"}),
            ("video_editing_prompt_versions", new[]{"Id","ExperimentItemId","Text","Version","CreatedAt","Source","JarvisSessionId","JarvisSessionKey"}),
            ("video_metric_definitions", new[]{"Id","Username","Track","Name","Meaning","Type","Unit","Minimum","Maximum","Aggregation","ObservationWindow","IsRetired","CreatedBy"}),
            ("video_metric_values", new[]{"Id","MetricKey","DefinitionId","PostId","PlatformId","ObservationWindow","NumberValue","CountValue","TextValue","BooleanValue","MeasuredAt"}),
            ("video_data_requests", new[]{"Id","Username","ExperimentItemId","MetricKey","PlatformId","ObservationWindow"}),
            ("video_data_unavailable", new[]{"Id","Username","RequestId","PostId"}),
            ("video_experiment_operations", new[]{"Id","Username","OperationKey","Kind","PayloadHash","ResultId"}) }) {
            var names = (await db.GetTableInfoAsync(table)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!columns.All(names.Contains)) return false;
        }
        return true;
    }
    private async Task<ISQLiteAsyncConnection> FoundationReadAsync()
    {
        if (!await HasFoundationSchemaAsync()) throw new InvalidOperationException("Video Experiments autopilot foundations need a fresh sync from your primary device.");
        return await _db.GetConnectionAsync();
    }
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    public static string NormalizeMetricWindow(string? value) => (value ?? "").Trim().ToLowerInvariant();
    private static ClipsExperimentItem OwnedItem(SQLiteConnection db, string username, int id)
    {
        var item = db.Find<ClipsExperimentItem>(id);
        if (item == null || item.Username != username) throw new InvalidOperationException("The experiment is missing or belongs to another user.");
        return item;
    }
    private static ClipsExperiment OwnedCollection(SQLiteConnection db, int id)
        => db.Find<ClipsExperiment>(id) ?? throw new InvalidOperationException("The Video Experiments track is missing.");

    private async Task<T> FoundationOperationAsync<T>(string username, string operationKey, string kind, object payload,
        Func<SQLiteConnection,T> apply, Func<T,string> identify, Func<SQLiteConnection,string,T> read, int? collection = null, string? track = null)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Change Video Experiments on your primary device.");
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 512)
            throw new ArgumentException("A user and a non-empty operation key (up to 512 characters) are required.");
        var db = await FoundationReadAsync(); T result = default!;
        await db.RunInTransactionAsync(tx => {
            string id = Hash(new[]{username, operationKey}), fingerprint = Hash(payload);
            var receipt = tx.Find<VideoExperimentOperation>(id);
            if (receipt != null) {
                if (receipt.Kind != kind || receipt.PayloadHash != fingerprint) throw new InvalidOperationException("This operation key was already used for a different request.");
                result = read(tx, receipt.ResultId); return;
            }
            result = apply(tx);
            tx.Insert(new VideoExperimentOperation { Id = id, Username = username, OperationKey = operationKey, Kind = kind,
                PayloadHash = fingerprint, ResultId = identify(result) });
        });
        DataChanged?.Invoke(new("foundation:" + kind, collection, track)); return result;
    }
    private static T Existing<T>(SQLiteConnection db, object id) where T : new()
        => db.Find<T>(id) ?? throw new InvalidOperationException("The original operation's record was removed; it will not be recreated by retrying.");

    public Task<ClipsExperimentItem> CreateIterationAsync(string username, int parentId, string title, string operationKey)
        => FoundationOperationAsync(username, operationKey, "iteration", new {parentId,title}, db => {
            var parent = OwnedItem(db, username, parentId);
            if (parent.IsDuplicate || string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Choose a real parent experiment and enter a title.");
            int root = parent.RootExperimentItemId ?? parent.Id;
            int number = db.Table<ClipsExperimentItem>().Where(i => i.Id == root || i.RootExperimentItemId == root).ToList()
                .Select(i => i.IterationNumber ?? 1).DefaultIfEmpty(1).Max() + 1;
            var item = new ClipsExperimentItem { Username = username, ExperimentId = parent.ExperimentId, Title = title.Trim(),
                Description = parent.Description, Prompts = parent.Prompts, Mode = parent.Mode,
                ParentExperimentItemId = parent.Id, RootExperimentItemId = root, IterationNumber = number,
                Status = ClipsExperimentItemStatus.NotYetRun, IsExplicitlyNotYetRun = true };
            InsertNumberedItem(db, item);
            foreach (var prompt in db.Table<ClipsExperimentPrompt>().Where(p => p.ExperimentItemId == parent.Id).ToList())
                db.Insert(new ClipsExperimentPrompt { ExperimentItemId = item.Id, Username = username, Title = prompt.Title,
                    StepText = prompt.StepText, PromptText = prompt.PromptText, SortOrder = prompt.SortOrder, IsMigrationMarker = prompt.IsMigrationMarker });
            var editing = db.Table<VideoEditingPromptVersion>().Where(v => v.ExperimentItemId == parent.Id).OrderByDescending(v => v.Version).FirstOrDefault();
            if (editing != null) db.Insert(new VideoEditingPromptVersion { Username = username, ExperimentItemId = item.Id, Version = 1,
                Text = editing.Text, Source = editing.Source, JarvisSessionId = editing.JarvisSessionId, JarvisSessionKey = editing.JarvisSessionKey });
            SyncExperimentIdea(db, item, create: true); return item;
        }, i => i.Id.ToString(), (db,id) => Existing<ClipsExperimentItem>(db,int.Parse(id)));

    public Task<ClipsExperimentItem> LinkIterationAsync(string username, int itemId, int parentId, string operationKey)
        => FoundationOperationAsync(username, operationKey, "lineage", new {itemId,parentId}, db => {
            var item = OwnedItem(db, username, itemId); var parent = OwnedItem(db,username,parentId);
            if (item.Id == parent.Id || item.ExperimentId != parent.ExperimentId || item.IsDuplicate || parent.IsDuplicate || parent.Number >= item.Number)
                throw new ArgumentException("Choose an earlier, real experiment in the same track.");
            if (db.Table<ClipsExperimentItem>().Where(i => i.ParentExperimentItemId == item.Id).Count() > 0)
                throw new InvalidOperationException("A chain with children cannot be reparented. Create a new iteration instead.");
            int root = parent.RootExperimentItemId ?? parent.Id;
            item.ParentExperimentItemId = parent.Id; item.RootExperimentItemId = root;
            item.IterationNumber = db.Table<ClipsExperimentItem>().Where(i => i.Id == root || i.RootExperimentItemId == root)
                .ToList().Select(i => i.IterationNumber ?? 1).DefaultIfEmpty(1).Max()+1;
            db.Update(item); return item;
        }, i => i.Id.ToString(), (db,id) => Existing<ClipsExperimentItem>(db,int.Parse(id)));

    public Task<VideoEditingPromptVersion> AddEditingPromptVersionAsync(string username, int itemId, string text, string source,
        string operationKey, string? jarvisSessionId = null, string? jarvisSessionKey = null)
        => FoundationOperationAsync(username,operationKey,"prompt-version",new{itemId,text,source,jarvisSessionId,jarvisSessionKey}, db => {
            OwnedItem(db,username,itemId);
            if (source is not ("manual" or "Jarvis")) throw new ArgumentException("Prompt source must be manual or Jarvis.");
            var row = new VideoEditingPromptVersion { Username=username,ExperimentItemId=itemId, Text=text,Source=source,
                JarvisSessionId=jarvisSessionId,JarvisSessionKey=jarvisSessionKey,
                Version=db.Table<VideoEditingPromptVersion>().Where(v=>v.ExperimentItemId==itemId).ToList().Select(v=>v.Version).DefaultIfEmpty(0).Max()+1 };
            db.Insert(row); return row;
        }, v=>v.Id.ToString(), (db,id)=>Existing<VideoEditingPromptVersion>(db,int.Parse(id)));

    public async Task<VideoFoundationSnapshot> GetFoundationSnapshotAsync(string username, int collectionId)
    {
        var db = await FoundationReadAsync();
        var collection = await db.FindAsync<ClipsExperiment>(collectionId) ?? throw new InvalidOperationException("Track missing.");
        var metrics = await GetMetricSnapshotAsync(username, collectionId, includeRetired: true);
        var prompts = await db.QueryAsync<VideoEditingPromptVersion>("SELECT v.* FROM video_editing_prompt_versions v JOIN ClipsExperimentItem i ON i.Id=v.ExperimentItemId WHERE i.Username=? AND i.ExperimentId=? ORDER BY v.Version DESC",username,collectionId);
        var requests = await db.QueryAsync<VideoDataRequest>("SELECT r.* FROM video_data_requests r JOIN ClipsExperimentItem i ON i.Id=r.ExperimentItemId WHERE i.Username=? AND i.ExperimentId=?",username,collectionId);
        var unavailable = await db.QueryAsync<VideoDataUnavailable>("SELECT u.* FROM video_data_unavailable u JOIN video_data_requests r ON r.Id=u.RequestId JOIN ClipsExperimentItem i ON i.Id=r.ExperimentItemId WHERE i.Username=? AND i.ExperimentId=?",username,collectionId);
        return new(metrics,prompts,requests,unavailable);
    }
}
