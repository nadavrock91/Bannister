using Bannister.Models;

namespace Bannister.Services;

public class SequenceTaskService
{
    private readonly DatabaseService _db;
    private bool _initialized;

    public SequenceTaskService(DatabaseService db) => _db = db;

    public async Task InitAsync()
    {
        if (_initialized) return;
        var conn = await _db.GetConnectionAsync();
        await _db.EnsureTableAsync<SequenceTaskGroup>();
        await _db.EnsureTableAsync<SequenceTaskItem>();
        await _db.EnsureTableAsync<SequenceTaskException>();
        await _db.EnsureTableAsync<SequenceTaskCandidate>();
        await _db.EnsureTableAsync<SequenceDataPoint>();
        if (!_db.IsReadOnly)
        {
            try { await conn.ExecuteAsync("ALTER TABLE sequence_task_items ADD COLUMN IsPendingTemplate INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await conn.ExecuteAsync("ALTER TABLE sequence_task_items ADD COLUMN PendingTemplateAt TEXT"); } catch { }
            try { await conn.ExecuteAsync("ALTER TABLE sequence_task_items ADD COLUMN PendingTemplatePrompt TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await conn.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS ix_seq_candidate_group_task ON sequence_task_candidates (GroupId, TaskItemId)"); } catch { }
            // Defensive backfills keep old/partially migrated databases NULL-safe.
            try { await conn.ExecuteAsync("UPDATE sequence_data_points SET SortOrder = 0 WHERE SortOrder IS NULL"); } catch { }
            try { await conn.ExecuteAsync("UPDATE sequence_data_points SET IsArchived = 0 WHERE IsArchived IS NULL"); } catch { }
        }
        _initialized = true;
    }

    public async Task<List<SequenceTaskGroup>> GetActiveGroupsAsync()
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<SequenceTaskGroup>()
            .Where(g => !g.IsArchived)
            .OrderBy(g => g.CreatedDate)
            .ToListAsync();
    }

    public async Task<List<SequenceTaskGroup>> GetAllGroupsAsync()
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<SequenceTaskGroup>()
            .OrderByDescending(g => g.CreatedDate)
            .ToListAsync();
    }

    public async Task SaveGroupAsync(SequenceTaskGroup group)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (group.Id == 0) await conn.InsertAsync(group);
        else await conn.UpdateAsync(group);
    }

    public async Task UpdateGroupTemplateAsync(int groupId, string template)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var group = await conn.FindAsync<SequenceTaskGroup>(groupId);
        if (group == null) return;
        group.ExportPromptTemplate = template;
        await SaveGroupAsync(group);
    }

    public async Task ArchiveGroupAsync(int id)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var group = await conn.FindAsync<SequenceTaskGroup>(id);
        if (group == null) return;
        group.IsArchived = true;
        await conn.UpdateAsync(group);
    }

    public async Task DeleteGroupAsync(int groupId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var links = await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId)
            .ToListAsync();
        foreach (var link in links)
            await conn.DeleteAsync(link);
        var group = await conn.FindAsync<SequenceTaskGroup>(groupId);
        if (group != null)
            await conn.DeleteAsync(group);
    }

    public async Task AddTaskItemAsync(int groupId, int taskItemId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var count = await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId)
            .CountAsync();
        var existing = await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId && i.TaskItemId == taskItemId)
            .CountAsync();
        if (existing > 0) return;
        await conn.InsertAsync(new SequenceTaskItem
        {
            GroupId = groupId,
            TaskItemId = taskItemId,
            SortOrder = count
        });
    }

    public async Task<List<int>> GetTaskItemIdsAsync(int groupId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var items = await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId)
            .OrderBy(i => i.SortOrder)
            .ToListAsync();
        return items.Select(i => i.TaskItemId).ToList();
    }

    public async Task<List<SequenceTaskItem>> GetLinksAsync(int groupId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId)
            .OrderBy(i => i.SortOrder)
            .ToListAsync();
    }

    public async Task DeleteItemAsync(int id)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var item = await conn.FindAsync<SequenceTaskItem>(id);
        if (item != null) await conn.DeleteAsync(item);
    }

    public async Task UpdateItemPendingTestAsync(int sequenceTaskItemId, bool isPendingTest)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var item = await conn.FindAsync<SequenceTaskItem>(sequenceTaskItemId);
        if (item == null) return;
        item.IsPendingTest = isPendingTest;
        await conn.UpdateAsync(item);
    }

    public async Task SetItemPendingTemplateAsync(
        int sequenceTaskItemId, string renderedPrompt, DateTime queuedAt)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var item = await conn.FindAsync<SequenceTaskItem>(sequenceTaskItemId);
        if (item == null) return;
        item.IsPendingTemplate = true;
        item.PendingTemplatePrompt = renderedPrompt;
        item.PendingTemplateAt = queuedAt;
        await conn.UpdateAsync(item);
    }

    public async Task ClearItemPendingTemplateAsync(int sequenceTaskItemId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var item = await conn.FindAsync<SequenceTaskItem>(sequenceTaskItemId);
        if (item == null) return;
        item.IsPendingTemplate = false;
        item.PendingTemplatePrompt = "";
        item.PendingTemplateAt = null;
        await conn.UpdateAsync(item);
    }

    public async Task<List<SequenceTaskException>> GetExceptionsAsync(int groupId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<SequenceTaskException>()
            .Where(e => e.GroupId == groupId)
            .OrderBy(e => e.Id)
            .ToListAsync();
    }

    public async Task SaveExceptionAsync(SequenceTaskException exception)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (exception.Id == 0) await conn.InsertAsync(exception);
        else await conn.UpdateAsync(exception);
    }

    public async Task DeleteExceptionAsync(int id)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var exception = await conn.FindAsync<SequenceTaskException>(id);
        if (exception != null) await conn.DeleteAsync(exception);
    }

    public async Task InsertTaskItemAtAsync(
        int groupId,
        int taskItemId,
        int beforeTaskItemId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var links = await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId)
            .OrderBy(i => i.SortOrder)
            .ToListAsync();

        int sortOrder;
        if (beforeTaskItemId == 0)
        {
            sortOrder = 0;
            foreach (var link in links)
            {
                link.SortOrder++;
                await conn.UpdateAsync(link);
            }
        }
        else
        {
            var before = links.FirstOrDefault(
                i => i.TaskItemId == beforeTaskItemId);
            if (before != null)
            {
                sortOrder = before.SortOrder;
                foreach (var link in links.Where(
                    i => i.SortOrder >= sortOrder))
                {
                    link.SortOrder++;
                    await conn.UpdateAsync(link);
                }
            }
            else
            {
                sortOrder = links.Count;
            }
        }

        await conn.InsertAsync(new SequenceTaskItem
        {
            GroupId = groupId,
            TaskItemId = taskItemId,
            SortOrder = sortOrder
        });
    }

    public async Task InsertTaskItemBeforeAsync(int groupId, int taskItemId, int beforeTaskId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var existing = await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId && i.TaskItemId == taskItemId)
            .CountAsync();
        if (existing > 0) return;
        var anchor = await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId && i.TaskItemId == beforeTaskId)
            .FirstOrDefaultAsync();
        int insertAt = anchor?.SortOrder ?? 0;
        // Shift all items at or after insertAt up by 1
        var toShift = (await conn.Table<SequenceTaskItem>()
            .Where(i => i.GroupId == groupId)
            .ToListAsync())
            .Where(i => i.SortOrder >= insertAt)
            .ToList();
        foreach (var item in toShift)
        {
            item.SortOrder++;
            await conn.UpdateAsync(item);
        }
        await conn.InsertAsync(new SequenceTaskItem
        {
            GroupId = groupId,
            TaskItemId = taskItemId,
            SortOrder = insertAt
        });
    }

    public async Task<List<SequenceTaskCandidate>> GetCandidatesAsync(int groupId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<SequenceTaskCandidate>()
            .Where(c => c.GroupId == groupId)
            .ToListAsync();
    }

    public async Task AddCandidateAsync(int groupId, int taskItemId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var existing = await conn.Table<SequenceTaskCandidate>()
            .Where(c => c.GroupId == groupId && c.TaskItemId == taskItemId)
            .CountAsync();
        if (existing > 0) return;
        await conn.InsertAsync(new SequenceTaskCandidate { GroupId = groupId, TaskItemId = taskItemId });
    }

    public async Task RemoveCandidateAsync(int groupId, int taskItemId)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<SequenceTaskCandidate>()
            .Where(c => c.GroupId == groupId && c.TaskItemId == taskItemId)
            .FirstOrDefaultAsync();
        if (row != null) await conn.DeleteAsync(row);
    }

    public async Task<List<SequenceDataPoint>> GetDataPointsAsync(int groupId, bool includeArchived = false)
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        List<SequenceDataPoint> points;
        try
        {
            points = await conn.Table<SequenceDataPoint>()
                .Where(point => point.GroupId == groupId)
                .OrderBy(point => point.SortOrder)
                .ThenBy(point => point.Id)
                .ToListAsync();
        }
        catch (SQLite.SQLiteException ex) when (
            _db.IsReadOnly && ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
        return includeArchived ? points : points.Where(point => !point.IsArchived).ToList();
    }

    public async Task SaveDataPointAsync(SequenceDataPoint point)
    {
        if (_db.IsReadOnly)
        {
            ReadOnlyModeNotifier.ShowBlockedWriteMessage();
            return;
        }
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        point.UpdatedAt = DateTime.UtcNow;
        if (point.Id == 0)
        {
            var points = await GetDataPointsAsync(point.GroupId, includeArchived: true);
            point.SortOrder = points.Count == 0 ? 0 : points.Max(item => item.SortOrder) + 1;
            point.CreatedAt = point.UpdatedAt;
            await conn.InsertAsync(point);
        }
        else
        {
            await conn.UpdateAsync(point);
        }
    }

    public async Task SetDataPointArchivedAsync(int id, bool archived)
    {
        if (_db.IsReadOnly)
        {
            ReadOnlyModeNotifier.ShowBlockedWriteMessage();
            return;
        }
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var point = await conn.FindAsync<SequenceDataPoint>(id);
        if (point == null) return;
        point.IsArchived = archived;
        point.UpdatedAt = DateTime.UtcNow;
        await conn.UpdateAsync(point);
    }

    public async Task MoveDataPointAsync(int groupId, int id, int direction)
    {
        if (_db.IsReadOnly)
        {
            ReadOnlyModeNotifier.ShowBlockedWriteMessage();
            return;
        }
        var active = await GetDataPointsAsync(groupId);
        int index = active.FindIndex(point => point.Id == id);
        int otherIndex = index + direction;
        if (index < 0 || otherIndex < 0 || otherIndex >= active.Count) return;
        (active[index].SortOrder, active[otherIndex].SortOrder) =
            (active[otherIndex].SortOrder, active[index].SortOrder);
        active[index].UpdatedAt = DateTime.UtcNow;
        active[otherIndex].UpdatedAt = DateTime.UtcNow;
        var conn = await _db.GetConnectionAsync();
        await conn.UpdateAsync(active[index]);
        await conn.UpdateAsync(active[otherIndex]);
    }

    public async Task ApplyDataPointOrderAsync(int groupId, IReadOnlyList<int> orderedIds)
    {
        if (_db.IsReadOnly)
        {
            ReadOnlyModeNotifier.ShowBlockedWriteMessage();
            return;
        }
        var points = await GetDataPointsAsync(groupId, includeArchived: true);
        var byId = points.ToDictionary(point => point.Id);
        int order = 0;
        foreach (int id in orderedIds)
        {
            if (!byId.TryGetValue(id, out var point) || point.IsArchived) continue;
            point.SortOrder = order++;
            point.UpdatedAt = DateTime.UtcNow;
        }
        foreach (var point in points.Where(point => !point.IsArchived && !orderedIds.Contains(point.Id)))
        {
            point.SortOrder = order++;
            point.UpdatedAt = DateTime.UtcNow;
        }
        var conn = await _db.GetConnectionAsync();
        foreach (var point in points.Where(point => !point.IsArchived))
            await conn.UpdateAsync(point);
    }
}
