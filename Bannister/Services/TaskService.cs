using Bannister.Models;

namespace Bannister.Services;

public class TaskService
{
    private readonly DatabaseService _db;
    private bool _initialized = false;

    public TaskService(DatabaseService db)
    {
        _db = db;
    }

    private async Task EnsureInitializedAsync()
    {
        if (_initialized) return;
        
        var conn = await _db.GetConnectionAsync();
        if (!_db.IsReadOnly)
        {
            await conn.CreateTableAsync<TaskItem>();
            try { await conn.ExecuteAsync("ALTER TABLE tasks ADD COLUMN RoutineId INTEGER"); } catch { }
            try { await conn.ExecuteAsync("ALTER TABLE tasks ADD COLUMN IsTopCandidate INTEGER DEFAULT 0"); } catch { }
            try { await conn.ExecuteAsync("ALTER TABLE tasks ADD COLUMN Impact TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await conn.ExecuteAsync("ALTER TABLE tasks ADD COLUMN IsPrivate INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await conn.ExecuteAsync("ALTER TABLE tasks ADD COLUMN Brief TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await conn.ExecuteAsync("ALTER TABLE tasks ADD COLUMN BriefUpdatedAt TEXT"); } catch { }
        }
        _initialized = true;
    }

    // === CRUD Operations ===

    public async Task<List<TaskItem>> GetActiveTasksAsync(string username)
    {
        await EnsureInitializedAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<TaskItem>()
            .Where(t => t.Username == username && !t.IsCompleted)
            .OrderByDescending(t => t.Priority)
            .ThenBy(t => t.DueDate)
            .ThenBy(t => t.CreatedAt)
            .ToListAsync();
    }

    public async Task<List<TaskItem>> GetCompletedTasksAsync(string username)
    {
        await EnsureInitializedAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<TaskItem>()
            .Where(t => t.Username == username && t.IsCompleted)
            .OrderByDescending(t => t.CompletedAt)
            .ToListAsync();
    }

    public async Task<List<TaskItem>> GetTasksByCategoryAsync(string username, string category)
    {
        await EnsureInitializedAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<TaskItem>()
            .Where(t => t.Username == username && t.Category == category && !t.IsCompleted)
            .OrderByDescending(t => t.Priority)
            .ThenBy(t => t.DueDate)
            .ToListAsync();
    }

    public async Task<List<string>> GetCategoriesAsync(string username)
    {
        var tasks = await GetActiveTasksAsync(username);
        var completedTasks = await GetCompletedTasksAsync(username);
        
        return tasks
            .Concat(completedTasks)
            .Select(t => t.Category)
            .Distinct()
            .OrderBy(c => c)
            .ToList();
    }

    public async Task<TaskItem> CreateTaskAsync(
        string username,
        string title,
        string category = "General",
        int priority = 0,
        DateTime? dueDate = null,
        string notes = "",
        string impact = "",
        bool isPrivate = false,
        string brief = "")
    {
        await EnsureInitializedAsync();
        var task = new TaskItem
        {
            Username = username,
            Title = title,
            Category = category,
            Priority = priority,
            DueDate = dueDate,
            Notes = notes,
            Impact = impact,
            Brief = brief,
            BriefUpdatedAt = string.IsNullOrWhiteSpace(brief) ? null : DateTime.UtcNow,
            IsPrivate = isPrivate,
            CreatedAt = DateTime.UtcNow
        };

        var conn = await _db.GetConnectionAsync();
        await conn.InsertAsync(task);
        
        return task;
    }

    /// <summary>
    /// One-time migration: inverts existing 0-3 priority values
    /// to the new higher-is-better scale.
    /// Old: 0=Urgent 1=High 2=Medium 3=Low
    /// New: 3=was Urgent 2=was High 1=was Medium 0=was Low
    /// </summary>
    public async Task MigratePriorityValuesAsync(string username)
    {
        await EnsureInitializedAsync();
        if (_db.IsReadOnly) return;
        var conn = await _db.GetConnectionAsync();
        var tasks = await conn.Table<TaskItem>()
            .Where(t => t.Username == username && t.PriorityScaleVersion < 1)
            .ToListAsync();

        foreach (var task in tasks)
        {
            if (task.Priority >= 0 && task.Priority <= 3)
                task.Priority = 3 - task.Priority;

            task.PriorityScaleVersion = 1;
            await conn.UpdateAsync(task);
        }
    }

    public async Task UpdateTaskAsync(TaskItem task)
    {
        await EnsureInitializedAsync();
        var conn = await _db.GetConnectionAsync();
        await conn.UpdateAsync(task);
    }

    public async Task CompleteTaskAsync(TaskItem task)
    {
        task.IsCompleted = true;
        task.CompletedAt = DateTime.UtcNow;
        await UpdateTaskAsync(task);
    }

    public async Task<TaskItem?> GetTaskAsync(string username, int taskId)
    {
        await EnsureInitializedAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<TaskItem>()
            .Where(task => task.Username == username && task.Id == taskId)
            .FirstOrDefaultAsync();
    }

    public async Task SetBriefAsync(string username, int taskId, string brief)
    {
        var task = await GetTaskAsync(username, taskId) ??
                   throw new InvalidOperationException("The task no longer exists.");
        task.Brief = (brief ?? "").ReplaceLineEndings("\n").Trim();
        task.BriefUpdatedAt = DateTime.UtcNow;
        await UpdateTaskAsync(task);
    }

    public async Task UncompleteTaskAsync(TaskItem task)
    {
        task.IsCompleted = false;
        task.CompletedAt = null;
        await UpdateTaskAsync(task);
    }

    public async Task DeleteTaskAsync(TaskItem task)
    {
        await EnsureInitializedAsync();
        var conn = await _db.GetConnectionAsync();
        await conn.DeleteAsync(task);
    }

    public async Task DeleteCompletedTasksAsync(string username)
    {
        await EnsureInitializedAsync();
        var conn = await _db.GetConnectionAsync();
        var completed = await GetCompletedTasksAsync(username);
        foreach (var task in completed)
        {
            await conn.DeleteAsync(task);
        }
    }

    // === Stats ===

    public async Task<(int active, int overdue, int dueToday, int urgent)> GetStatsAsync(string username)
    {
        var tasks = await GetActiveTasksAsync(username);
        int active = tasks.Count;
        int overdue = tasks.Count(t => t.IsOverdue);
        int dueToday = tasks.Count(t => t.IsDueToday);
        int urgent = tasks.Count(t => t.IsUrgent);
        
        return (active, overdue, dueToday, urgent);
    }
}
