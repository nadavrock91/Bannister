using Bannister.Models;

namespace Bannister.Services;

public sealed record VideoPointMigrationResult(int Copied, int Skipped, int Failed);

public partial class ClipsExperimentService
{
    public void NotifyContextPointsChanged(int collectionId) => DataChanged?.Invoke(new("point", collectionId));
    private ContextDataLinkService ContextLinks => _contextLinks ?? throw new InvalidOperationException("Context Game linking is unavailable. Restart Bannister.");
    private CompanionService Companions => _companions ?? throw new InvalidOperationException("Context Game services are unavailable. Restart Bannister.");
    public async Task<string?> GetContextGameIdAsync(string username, int collectionId)
    {
        await InitAsync();
        var collection = await (await _db.GetConnectionAsync()).FindAsync<ClipsExperiment>(collectionId)
            ?? throw new InvalidOperationException("Video Experiments collection is missing.");
        return (await ContextLinks.TrackAsync(username, collection.Track)).TrackGameId;
    }
    public async Task<(int Pending, int Migrated)> MigrationCountsAsync(string username, string track)
    {
        if (!await HasTrackSchemaAsync()) throw new InvalidOperationException("Video Experiments migration needs a fresh sync from your primary device.");
        var conn = await _db.GetConnectionAsync();
        string from = " FROM ClipsDataPoint p JOIN ClipsExperiment e ON e.Id=p.ExperimentId WHERE p.Username=? AND e.Track=?";
        int pending = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*)" + from + " AND p.MigratedPointId IS NULL", username, VideoExperimentTracks.Validate(track));
        int migrated = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*)" + from + " AND p.MigratedPointId IS NOT NULL", username, track);
        return (pending, migrated);
    }
    public async Task<VideoPointMigrationResult> CopyLegacyPointsAsync(string username, string track, string gameId)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Migrate Video Experiments points on your primary device.");
        await MigrationCountsAsync(username, track);
        var conn = await _db.GetConnectionAsync();
        if (await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM games WHERE Username=? AND GameId=?", username, gameId) == 0)
            throw new InvalidOperationException("The chosen Context Game game is missing.");
        var persona = (await Companions.EnsureSinglePersonaAsync(username)).Persona;
        var rows = await conn.QueryAsync<MigrationPointId>("SELECT p.Id FROM ClipsDataPoint p JOIN ClipsExperiment e ON e.Id=p.ExperimentId WHERE p.Username=? AND e.Track=? ORDER BY p.CreatedDate,p.Id", username, track);
        int copied = 0, skipped = 0, failed = 0;
        foreach (var row in rows) {
            bool didCopy = false;
            try {
                await conn.RunInTransactionAsync(tx => {
                    if (IsReadOnly) throw new ReadOnlyDatabaseException("Migration stopped because this is a secondary device.");
                    var current = tx.Find<ClipsDataPoint>(row.Id);
                    if (current == null || current.MigratedPointId.HasValue || string.IsNullOrWhiteSpace(current.Text)) return;
                    var point = new CompanionDataPoint { Username = username, CompanionId = persona.Id,
                        Text = current.Text, Priority = 3, GameId = gameId, Category = null,
                        CreatedAt = current.CreatedDate, UpdatedAt = current.CreatedDate, Source = "video-experiments" };
                    tx.Insert(point);
                    tx.Execute("UPDATE ClipsDataPoint SET MigratedPointId=?,MigratedGameId=?,MigratedAtUtc=? WHERE Id=?",
                        point.Id, gameId, DateTime.UtcNow, current.Id); didCopy = true;
                });
                if (didCopy) copied++; else skipped++;
            }
            catch (Exception ex) { failed++; System.Diagnostics.Debug.WriteLine($"[Video Experiments] Migration row {row.Id} failed: {ex.GetType().Name}"); }
        }
        return new(copied, skipped, failed);
    }
    public sealed class MigrationPointId { public int Id { get; set; } }
    public async Task<int> AddContextObservationAsync(string username, int collectionId, string text)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Save observations on your primary device.");
        var gameId = await GetContextGameIdAsync(username, collectionId)
            ?? throw new InvalidOperationException("Choose Context Game for this track from the page menu first.");
        var persona = (await Companions.EnsureSinglePersonaAsync(username)).Persona;
        var result = await Companions.SaveManualPointAsync(username, persona, "Video Experiments", text, 3, gameId, null, null, source: "video-experiments");
        DataChanged?.Invoke(new("point", collectionId));
        return result.PointId;
    }
}
