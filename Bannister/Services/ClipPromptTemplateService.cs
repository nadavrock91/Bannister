using Bannister.Models;

namespace Bannister.Services;

public class ClipPromptTemplateService
{
    private readonly DatabaseService _db;
    private bool _initialized;

    public ClipPromptTemplateService(DatabaseService db) => _db = db;
    public bool IsReadOnly => _db.IsReadOnly;

    public async Task InitAsync()
    {
        if (_initialized) return;
        if (!_db.IsReadOnly) await _db.EnsureTableAsync<ClipPromptTemplate>();
        _initialized = true;
    }

    public async Task<List<ClipPromptTemplate>> GetAllTemplatesAsync()
    {
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        try
        {
            return await conn.Table<ClipPromptTemplate>()
                .OrderBy(t => t.Name)
                .ToListAsync();
        }
        catch (SQLite.SQLiteException ex) when (_db.IsReadOnly &&
            ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlyModeNotifier.ShowFreshSyncRequiredMessage();
            return [];
        }
    }

    public async Task SaveTemplateAsync(ClipPromptTemplate template)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        if (template.Id == 0)
            await conn.InsertAsync(template);
        else
            await conn.UpdateAsync(template);
    }

    public async Task DeleteTemplateAsync(int id)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        await InitAsync();
        var conn = await _db.GetConnectionAsync();
        var template = await conn.FindAsync<ClipPromptTemplate>(id);
        if (template != null)
            await conn.DeleteAsync(template);
    }
}
