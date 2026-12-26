using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public enum CompanionVisibilityAuditAction { Move, SetPrivate, SetPublic, ClearOverride }

public sealed record CompanionVisibilityAuditRequest(
    int PointId,
    CompanionVisibilityAuditAction Action,
    string? TargetGameId,
    string? ExpectedGameId,
    int? ExpectedVisibilityOverride);

public sealed record CompanionVisibilityAuditResult(
    int Moved, int SetPrivate, int SetPublic, int ClearedOverride);

public partial class CompanionService
{
    private async Task EnsureVisibilityAuditSchemaAsync()
    {
        if (!_db.IsReadOnly) return;
        var conn = await ConnectionAsync();
        try
        {
            await conn.ExecuteScalarAsync<int>("SELECT Id FROM companion_visibility_audits LIMIT 1");
            await conn.ExecuteScalarAsync<int>("SELECT Id FROM companion_visibility_audit_changes LIMIT 1");
        }
        catch (SQLiteException ex)
        {
            throw new InvalidOperationException(
                "Context Game visibility audits require a fresh sync from the primary device.", ex);
        }
    }

    public async Task<List<CompanionDataPoint>> GetAllPointsForVisibilityAuditAsync(string username)
    {
        await EnsureVisibilityAuditSchemaAsync();
        if (_db.IsReadOnly)
            return await _db.ReadExistingColumnsAsync<CompanionDataPoint>(
                "WHERE [Username] = ?", username);
        return await (await ConnectionAsync()).Table<CompanionDataPoint>()
            .Where(point => point.Username == username).ToListAsync();
    }

    public async Task<CompanionVisibilityAudit?> GetLastVisibilityAuditAsync(string username)
    {
        await EnsureVisibilityAuditSchemaAsync();
        var audits = await (await ConnectionAsync()).Table<CompanionVisibilityAudit>()
            .Where(audit => audit.Username == username && audit.UndoneAtUtc == null).ToListAsync();
        return audits.OrderByDescending(audit => audit.Id).FirstOrDefault();
    }

    public async Task<CompanionVisibilityAuditResult> ApplyVisibilityAuditAsync(
        string username, IReadOnlyList<CompanionVisibilityAuditRequest> requests)
    {
        EnsureVisibilityAuditWritable();
        if (requests.Count == 0) return new(0, 0, 0, 0);
        if (requests.GroupBy(request => request.PointId).Any(group =>
            group.Count(request => request.Action == CompanionVisibilityAuditAction.Move) > 1 ||
            group.Count(request => request.Action != CompanionVisibilityAuditAction.Move) > 1))
            throw new InvalidOperationException("Choose at most one move and one visibility change per data point.");
        var conn = await ConnectionAsync();
        int moved = 0, setPrivate = 0, setPublic = 0, cleared = 0;
        await conn.RunInTransactionAsync(db =>
        {
            CompanionVisibilityAudit? audit = null;
            var initialStates = new Dictionary<int, (string? GameId, int? Override)>();
            foreach (var request in requests)
            {
                var point = db.Find<CompanionDataPoint>(request.PointId);
                if (point == null || point.Username != username)
                    throw new InvalidOperationException($"Data point {request.PointId} is no longer available.");
                if (!initialStates.TryGetValue(point.Id, out var initial))
                {
                    initial = (point.GameId, point.VisibilityOverride);
                    initialStates[point.Id] = initial;
                }
                if (!string.Equals(initial.GameId, request.ExpectedGameId, StringComparison.OrdinalIgnoreCase) ||
                    initial.Override != request.ExpectedVisibilityOverride)
                    throw new InvalidOperationException($"Data point {request.PointId} changed after review. Paste and review the audit again.");
                string? newGameId = point.GameId;
                int? newOverride = point.VisibilityOverride;
                switch (request.Action)
                {
                    case CompanionVisibilityAuditAction.Move:
                        if (string.IsNullOrWhiteSpace(request.TargetGameId))
                            throw new InvalidOperationException("A move needs a target game.");
                        string targetId = request.TargetGameId;
                        if (db.Table<Game>().FirstOrDefault(game =>
                            game.Username == username && game.GameId == targetId) == null)
                            throw new InvalidOperationException($"Target game for data point {request.PointId} is no longer available.");
                        newGameId = targetId;
                        break;
                    case CompanionVisibilityAuditAction.SetPrivate: newOverride = 0; break;
                    case CompanionVisibilityAuditAction.SetPublic: newOverride = 1; break;
                    case CompanionVisibilityAuditAction.ClearOverride: newOverride = null; break;
                    default: throw new InvalidOperationException("Unknown visibility audit action.");
                }
                if (string.Equals(newGameId, point.GameId, StringComparison.OrdinalIgnoreCase) &&
                    newOverride == point.VisibilityOverride) continue;
                audit ??= new CompanionVisibilityAudit { Username = username, AppliedAtUtc = DateTime.UtcNow };
                if (audit.Id == 0) db.Insert(audit);
                db.Insert(new CompanionVisibilityAuditChange
                {
                    AuditId = audit.Id, AppliedAtUtc = audit.AppliedAtUtc, PointId = point.Id,
                    OldGameId = point.GameId, NewGameId = newGameId,
                    OldVisibilityOverride = point.VisibilityOverride,
                    NewVisibilityOverride = newOverride
                });
                // Preserve text, category, dates, and every other point field exactly.
                db.Execute("UPDATE companion_data_points SET GameId = ?, VisibilityOverride = ? WHERE Id = ? AND Username = ?",
                    newGameId, newOverride, point.Id, username);
                switch (request.Action)
                {
                    case CompanionVisibilityAuditAction.Move: moved++; break;
                    case CompanionVisibilityAuditAction.SetPrivate: setPrivate++; break;
                    case CompanionVisibilityAuditAction.SetPublic: setPublic++; break;
                    case CompanionVisibilityAuditAction.ClearOverride: cleared++; break;
                }
            }
        });
        return new(moved, setPrivate, setPublic, cleared);
    }

    public async Task<int> UndoLastVisibilityAuditAsync(string username)
    {
        EnsureVisibilityAuditWritable();
        var conn = await ConnectionAsync();
        int restored = 0;
        await conn.RunInTransactionAsync(db =>
        {
            var audit = db.Table<CompanionVisibilityAudit>()
                .Where(item => item.Username == username && item.UndoneAtUtc == null)
                .OrderByDescending(item => item.Id).FirstOrDefault();
            if (audit == null) return;
            var changes = db.Table<CompanionVisibilityAuditChange>()
                .Where(item => item.AuditId == audit.Id).ToList()
                .OrderByDescending(change => change.Id).ToList();
            foreach (var change in changes)
            {
                var point = db.Find<CompanionDataPoint>(change.PointId);
                if (point == null || point.Username != username ||
                    !string.Equals(point.GameId, change.NewGameId, StringComparison.OrdinalIgnoreCase) ||
                    point.VisibilityOverride != change.NewVisibilityOverride)
                    throw new InvalidOperationException(
                        $"Data point {change.PointId} changed since this audit. Undo was cancelled without changing any points.");
                db.Execute("UPDATE companion_data_points SET GameId = ?, VisibilityOverride = ? WHERE Id = ? AND Username = ?",
                    change.OldGameId, change.OldVisibilityOverride, point.Id, username);
                restored++;
            }
            db.Execute("UPDATE companion_visibility_audits SET UndoneAtUtc = ? WHERE Id = ? AND Username = ?",
                DateTime.UtcNow, audit.Id, username);
        });
        return restored;
    }

    private void EnsureVisibilityAuditWritable()
    {
        if (!_db.IsReadOnly) return;
        ReadOnlyModeNotifier.ShowBlockedWriteMessage();
        throw new InvalidOperationException("Visibility audits cannot be applied on a read-only device.");
    }
}
