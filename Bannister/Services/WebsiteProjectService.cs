using Bannister.Models;

namespace Bannister.Services;

public class WebsiteProjectService
{
    private readonly DatabaseService _db;
    public WebsiteProjectService(DatabaseService db)
    {
        _db = db;
    }

    public bool IsReadOnly => _db.IsReadOnly;

    private void EnsureWritable()
    {
        if (_db.IsReadOnly)
            throw new ReadOnlyDatabaseException("Website projects are read-only on secondary devices.");
    }

    private async Task EnsureDeploymentUrlColumnAsync()
    {
        if (_db.IsReadOnly)
            return;

        var conn = await _db.GetConnectionAsync();
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN DeploymentUrl TEXT DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN PendingPickedItemsJson TEXT DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN BatchVerificationHistoryJson TEXT DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN BlockedQAItemsJson TEXT DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN ActiveMissingTitle TEXT DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN ActiveMissingDetail TEXT DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN ActiveMissingTaskCount INTEGER DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN ActiveMissingQAReport TEXT DEFAULT ''"); } catch { }
    }

    public async Task<List<WebsiteProject>> GetAllForUserAsync(string username)
    {
        await EnsureDeploymentUrlColumnAsync();
        var conn = await _db.GetConnectionAsync();
        var projects = await conn.Table<WebsiteProject>()
            .Where(project => project.Username == username)
            .ToListAsync();

        return projects
            .OrderByDescending(project => project.UpdatedAt)
            .ThenBy(project => project.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<int> SaveAsync(WebsiteProject project)
    {
        EnsureWritable();
        await EnsureDeploymentUrlColumnAsync();
        var conn = await _db.GetConnectionAsync();
        project.UpdatedAt = DateTime.UtcNow;

        if (project.Id == 0)
        {
            project.CreatedAt = DateTime.UtcNow;
            await conn.InsertAsync(project);
        }
        else
        {
            await conn.UpdateAsync(project);
        }

        return project.Id;
    }

    public async Task<WebsiteProject?> GetByIdAsync(int id)
    {
        await EnsureDeploymentUrlColumnAsync();
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<WebsiteProject>().FirstOrDefaultAsync(project => project.Id == id);
    }

    public async Task DeleteAsync(int id)
    {
        EnsureWritable();
        var conn = await _db.GetConnectionAsync();
        var project = await GetByIdAsync(id);
        if (project != null)
            await conn.DeleteAsync(project);
    }

    public async Task<bool> SetCodebasePathAsync(int projectId, string path)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.CodebasePath = path;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetDeploymentUrlAsync(int projectId, string url)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.DeploymentUrl = url ?? "";
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetProjectSummaryAsync(int projectId, string summary)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.ProjectSummary = summary;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetVisionRawAsync(int projectId, string vision)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.VisionRaw = vision;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetVisionRefinedAsync(int projectId, string vision)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.VisionRefined = vision;
        await SaveAsync(project);
        return true;
    }

}
