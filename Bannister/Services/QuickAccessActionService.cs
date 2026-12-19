using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public class QuickAccessActionService
{
    private readonly DatabaseService _db;
    private readonly IdeaLoggerService _ideaLogger;

    public QuickAccessActionService(DatabaseService db, IdeaLoggerService ideaLogger)
    {
        _db = db;
        _ideaLogger = ideaLogger;
    }

    public bool IsReadOnly => _db.IsReadOnly;

    private async Task EnsureTableAsync()
    {
        if (_db.IsReadOnly) return;
        var conn = await _db.GetConnectionAsync();
        try { await conn.CreateTableAsync<QuickAccessAction>(); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE quick_access_actions ADD COLUMN PromptType TEXT"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE quick_access_actions ADD COLUMN PromptText TEXT"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE quick_access_actions ADD COLUMN IsFavorite INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE quick_access_actions ADD COLUMN SourceKey TEXT"); } catch { }
        await conn.ExecuteAsync("UPDATE quick_access_actions SET IsFavorite = 0 WHERE IsFavorite IS NULL");
        await conn.CreateTableAsync<QuickAccessCategory>();
        await conn.CreateTableAsync<QuickAccessActionCategory>();
    }

    public async Task<List<QuickAccessAction>> GetAllAsync(string username)
    {
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        try
        {
            // SourceKey is only needed by the primary's template mirror. Older
            // secondary snapshots can show Quick Access without that column.
            string sourceKeyColumn = _db.IsReadOnly ? "" : ", SourceKey";
            return await conn.QueryAsync<QuickAccessAction>(
                "SELECT Id, Username, Title, ActionType, FilePath, PromptType, PromptText, SortOrder, " +
                "CreatedAt, COALESCE(IsFavorite, 0) AS IsFavorite" + sourceKeyColumn +
                " FROM quick_access_actions " +
                "WHERE Username = ? ORDER BY SortOrder", username);
        }
        catch (SQLiteException ex) when (_db.IsReadOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return new List<QuickAccessAction>();
        }
        catch (SQLiteException ex) when (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            return new List<QuickAccessAction>();
        }
    }

    public async Task<bool> UpdatePromptAsync(int id, string username, string title, string promptText)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return false; }
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        var action = await conn.Table<QuickAccessAction>()
            .Where(item => item.Id == id && item.Username == username)
            .FirstOrDefaultAsync();
        if (action == null || action.ActionType is not ("prompt_wrap" or "copy_to_clipboard")) return false;
        if (string.Equals(action.Title, title, StringComparison.Ordinal) &&
            string.Equals(action.PromptText ?? "", promptText, StringComparison.Ordinal)) return true;
        action.Title = title;
        action.PromptText = promptText;
        await conn.UpdateAsync(action);
        await LogPromptIdeaAsync(action);
        return true;
    }

    public async Task<bool> UpdateVideoAsync(int id, string username, string title, string filePath)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return false; }
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        var action = await conn.Table<QuickAccessAction>()
            .Where(item => item.Id == id && item.Username == username)
            .FirstOrDefaultAsync();
        if (action == null || action.ActionType != "open_video") return false;
        if (action.Title == title && action.FilePath == filePath) return true;
        action.Title = title;
        action.FilePath = filePath;
        await conn.UpdateAsync(action);
        return true;
    }

    public async Task<bool> SetFavoriteAsync(string username, int actionId, bool favorite)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return false; }
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.ExecuteAsync(
            "UPDATE quick_access_actions SET IsFavorite = ? WHERE Id = ? AND Username = ?",
            favorite ? 1 : 0, actionId, username) > 0;
    }

    public async Task<int> CreateAsync(
        string username,
        string title,
        string actionType,
        string filePath,
        string? promptType = null,
        string? promptText = null)
    {
        await EnsureTableAsync();
        if (_db.IsReadOnly) return 0;
        var conn = await _db.GetConnectionAsync();

        var existingMax = 0;
        try
        {
            var last = await conn.Table<QuickAccessAction>()
                .Where(a => a.Username == username)
                .OrderByDescending(a => a.SortOrder)
                .FirstOrDefaultAsync();
            if (last != null) existingMax = last.SortOrder;
        }
        catch { }

        var action = new QuickAccessAction
        {
            Username = username,
            Title = title,
            ActionType = actionType,
            FilePath = filePath,
            PromptType = promptType,
            PromptText = promptText,
            IsFavorite = false,
            SortOrder = existingMax + 1
        };
        await conn.InsertAsync(action);
        await LogPromptIdeaAsync(action);
        return action.Id;
    }

    private async Task LogPromptIdeaAsync(QuickAccessAction action)
    {
        if (_db.IsReadOnly || action.ActionType is not ("prompt_wrap" or "copy_to_clipboard")) return;
        try
        {
            await _ideaLogger.LogSilentlyAsync(new IdeaLogRequest
            {
                Username = action.Username,
                Title = "Quick Access prompt · " + action.Title,
                Body = "Quick Access prompt · " + action.Title + ": " + action.PromptText,
                Category = "Quick Access prompts",
                IsLlmSource = false
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[QUICK ACCESS] Idea logging failed: {ex}");
        }
    }

    public async Task<bool> DeleteAsync(int id)
    {
        await EnsureTableAsync();
        if (_db.IsReadOnly) return false;
        var conn = await _db.GetConnectionAsync();
        await conn.ExecuteAsync("DELETE FROM quick_access_action_categories WHERE ActionId = ?", id);
        var rows = await conn.DeleteAsync<QuickAccessAction>(id);
        return rows > 0;
    }

    public async Task SyncTemplateActionsAsync(string username, string sourcePrefix,
        string categoryName, IReadOnlyList<PromptTemplateDefinition> templates)
    {
        if (_db.IsReadOnly) return;
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        var category = (await GetCategoriesAsync(username)).FirstOrDefault(item =>
            string.Equals(item.Name, categoryName, StringComparison.OrdinalIgnoreCase));
        int categoryId = category?.Id ?? await CreateCategoryAsync(username, categoryName);
        if (categoryId == 0) return;
        var owned = (await GetAllAsync(username)).Where(item =>
            item.SourceKey?.StartsWith(sourcePrefix, StringComparison.Ordinal) == true).ToList();
        var wanted = templates.ToDictionary(item => sourcePrefix + item.Id, StringComparer.Ordinal);
        foreach (var action in owned)
        {
            if (!wanted.TryGetValue(action.SourceKey!, out var template))
            {
                await DeleteAsync(action.Id);
                continue;
            }
            await UpdatePromptAsync(action.Id, username, template.Name, template.Body);
            await SetActionCategoriesAsync(username, action.Id, [categoryId]);
        }
        var existingKeys = owned.Select(item => item.SourceKey).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, template) in wanted)
        {
            if (existingKeys.Contains(key)) continue;
            int id = await CreateAsync(username, template.Name, "copy_to_clipboard", "",
                promptText: template.Body);
            if (id == 0) continue;
            await conn.ExecuteAsync("UPDATE quick_access_actions SET SourceKey = ? WHERE Id = ? AND Username = ?",
                key, id, username);
            await SetActionCategoriesAsync(username, id, [categoryId]);
        }
    }

    public async Task<List<QuickAccessCategory>> GetCategoriesAsync(string username)
    {
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        try
        {
            return await conn.Table<QuickAccessCategory>()
                .Where(category => category.Username == username)
                .OrderBy(category => category.SortOrder).ToListAsync();
        }
        catch (SQLiteException ex) when (_db.IsReadOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
    }

    public async Task<Dictionary<int, HashSet<int>>> GetCategoryLinksAsync(string username)
    {
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        try
        {
            var links = await conn.QueryAsync<QuickAccessActionCategory>(
                "SELECT link.Id, link.ActionId, link.CategoryId FROM quick_access_action_categories link " +
                "JOIN quick_access_actions action ON action.Id = link.ActionId " +
                "JOIN quick_access_categories category ON category.Id = link.CategoryId " +
                "WHERE action.Username = ? AND category.Username = ?", username, username);
            return links.GroupBy(link => link.ActionId)
                .ToDictionary(group => group.Key,
                    group => group.Select(link => link.CategoryId).ToHashSet());
        }
        catch (SQLiteException ex) when (_db.IsReadOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase)))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
    }

    public async Task<int> CreateCategoryAsync(string username, string name)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return 0; }
        name = name.ReplaceLineEndings(" ").Trim();
        if (name.Length == 0) return 0;
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        var existing = await GetCategoriesAsync(username);
        if (existing.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))) return 0;
        var category = new QuickAccessCategory { Username = username, Name = name,
            SortOrder = existing.Count == 0 ? 1 : existing.Max(item => item.SortOrder) + 1 };
        await conn.InsertAsync(category);
        return category.Id;
    }

    public async Task<bool> RenameCategoryAsync(string username, int id, string name)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return false; }
        name = name.ReplaceLineEndings(" ").Trim();
        if (name.Length == 0) return false;
        await EnsureTableAsync();
        var categories = await GetCategoriesAsync(username);
        var category = categories.FirstOrDefault(item => item.Id == id);
        if (category == null || categories.Any(item => item.Id != id &&
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))) return false;
        category.Name = name;
        return await (await _db.GetConnectionAsync()).UpdateAsync(category) > 0;
    }

    public async Task<bool> DeleteCategoryAsync(string username, int id)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return false; }
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        var category = await conn.Table<QuickAccessCategory>()
            .Where(item => item.Id == id && item.Username == username).FirstOrDefaultAsync();
        if (category == null) return false;
        await conn.RunInTransactionAsync(tx =>
        {
            tx.Execute("DELETE FROM quick_access_action_categories WHERE CategoryId = ?", id);
            tx.Delete(category);
        });
        return true;
    }

    public async Task<bool> MoveCategoryAsync(string username, int id, int direction)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return false; }
        var categories = await GetCategoriesAsync(username);
        int index = categories.FindIndex(item => item.Id == id);
        int other = index + direction;
        if (index < 0 || other < 0 || other >= categories.Count) return false;
        (categories[index].SortOrder, categories[other].SortOrder) =
            (categories[other].SortOrder, categories[index].SortOrder);
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(tx =>
        {
            tx.Update(categories[index]);
            tx.Update(categories[other]);
        });
        return true;
    }

    public async Task<bool> SetActionCategoriesAsync(string username, int actionId,
        IEnumerable<int> categoryIds)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return false; }
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();
        var action = await conn.Table<QuickAccessAction>()
            .Where(item => item.Id == actionId && item.Username == username).FirstOrDefaultAsync();
        if (action == null) return false;
        var allowed = (await GetCategoriesAsync(username)).Select(item => item.Id).ToHashSet();
        var selected = categoryIds.Distinct().Where(allowed.Contains).ToList();
        await conn.RunInTransactionAsync(tx =>
        {
            tx.Execute("DELETE FROM quick_access_action_categories WHERE ActionId = ?", actionId);
            foreach (int categoryId in selected)
                tx.Insert(new QuickAccessActionCategory { ActionId = actionId, CategoryId = categoryId });
        });
        return true;
    }

    public async Task<int> DuplicateAsync(string username, int actionId)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return 0; }
        var source = (await GetAllAsync(username)).FirstOrDefault(item => item.Id == actionId);
        if (source == null) return 0;
        int id = await CreateAsync(username, source.Title + " (copy)", source.ActionType,
            source.FilePath, source.PromptType, source.PromptText);
        if (id == 0) return 0;
        if (source.IsFavorite) await SetFavoriteAsync(username, id, true);
        var links = await GetCategoryLinksAsync(username);
        await SetActionCategoriesAsync(username, id,
            links.GetValueOrDefault(actionId) ?? []);
        return id;
    }

    public async Task<bool> MoveUpAsync(int actionId)
    {
        if (_db.IsReadOnly) return false;
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();

        var current = await conn.Table<QuickAccessAction>().FirstOrDefaultAsync(a => a.Id == actionId);
        if (current == null) return false;

        var above = await conn.Table<QuickAccessAction>()
            .Where(a => a.Username == current.Username && a.SortOrder < current.SortOrder)
            .OrderByDescending(a => a.SortOrder)
            .FirstOrDefaultAsync();

        if (above == null) return false;

        var tmp = current.SortOrder;
        current.SortOrder = above.SortOrder;
        above.SortOrder = tmp;
        await conn.UpdateAsync(current);
        await conn.UpdateAsync(above);
        return true;
    }

    public async Task<bool> MoveDownAsync(int actionId)
    {
        if (_db.IsReadOnly) return false;
        await EnsureTableAsync();
        var conn = await _db.GetConnectionAsync();

        var current = await conn.Table<QuickAccessAction>().FirstOrDefaultAsync(a => a.Id == actionId);
        if (current == null) return false;

        var below = await conn.Table<QuickAccessAction>()
            .Where(a => a.Username == current.Username && a.SortOrder > current.SortOrder)
            .OrderBy(a => a.SortOrder)
            .FirstOrDefaultAsync();

        if (below == null) return false;

        var tmp = current.SortOrder;
        current.SortOrder = below.SortOrder;
        below.SortOrder = tmp;
        await conn.UpdateAsync(current);
        await conn.UpdateAsync(below);
        return true;
    }
}
