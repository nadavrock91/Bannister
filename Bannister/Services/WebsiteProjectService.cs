using Bannister.Models;
using System.Text.Json;

namespace Bannister.Services;

public class WebsiteProjectService
{
    private readonly DatabaseService _db;
    private static readonly JsonSerializerOptions QueuedTasksJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public DevWorkflowService Dev { get; }

    public WebsiteProjectService(DatabaseService db, DevWorkflowService dev)
    {
        _db = db;
        Dev = dev;
    }

    internal static void SetFocus(WebsiteProject project, string title, string detail)
    {
        project.ActiveMissingTitle = title ?? "";
        project.ActiveMissingDetail = detail ?? "";
        project.ActiveMissingTaskCount = 0;
        project.ActiveMissingQAReport = "";
    }

    internal static void SetFocusProgress(WebsiteProject project, string report)
    {
        project.ActiveMissingQAReport = report ?? "";
    }

    internal static void ClearFocus(WebsiteProject project)
    {
        project.ActiveMissingTitle = "";
        project.ActiveMissingDetail = "";
        project.ActiveMissingTaskCount = 0;
        project.ActiveMissingQAReport = "";
    }

    internal static void RecordStatement(WebsiteProject project, string statement)
    {
        var entry = $"{DateTime.Today:yyyy-MM-dd}: {statement.Trim()}";
        project.CommitStatements = string.IsNullOrWhiteSpace(project.CommitStatements)
            ? entry
            : $"{entry}\n{project.CommitStatements}";
    }

    internal static void SetAnalysis(WebsiteProject project, string json)
    {
        project.StuckAnalysisJson = json ?? "";
    }


    internal void ApplyRunChange(SQLite.SQLiteConnection db, DevWorkflowRun run, Action<WebsiteProject> change)
    {
        EnsureWritable();
        if (run.HostKey != "Website Builder" || !int.TryParse(run.HostRecordId, out int id))
            throw new InvalidOperationException("Website host context required.");
        var site = db.Get<WebsiteProject>(id);
        if (site.Username != run.Username || site.DevProjectId != run.ProjectId)
            throw new InvalidOperationException("Website project link changed.");
        change(site);
        site.UpdatedAt = DateTime.UtcNow;
        db.Update(site);
    }

    internal async Task SaveVerificationAsync(WebsiteProject project, IReadOnlyDictionary<string,string> values)
    {
        EnsureWritable();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var current = db.Get<WebsiteProject>(project.Id);
            if (current.Username != project.Username) throw new InvalidOperationException("Website owner changed.");
            WebsiteWorkflowProvider.ApplyVerification(current,values);
            current.UpdatedAt = DateTime.UtcNow;
            db.Update(current);
        });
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

        foreach (var project in projects) await ResolveLinkAsync(project);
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
            await conn.RunInTransactionAsync(db =>
            {
                var stored = db.Get<WebsiteProject>(project.Id);
                if ((stored.DevLinkVersion ?? 0) != (project.DevLinkVersion ?? 0))
                    throw new InvalidOperationException("The Dev Workflow link changed. Reload the website project.");
                db.Update(project);
            });
        }

        return project.Id;
    }

    public async Task<WebsiteProject?> GetByIdAsync(int id)
    {
        await EnsureDeploymentUrlColumnAsync();
        var conn = await _db.GetConnectionAsync();
        var project = await conn.Table<WebsiteProject>().FirstOrDefaultAsync(project => project.Id == id);
        if (project != null) await ResolveLinkAsync(project);
        return project;
    }

    public async Task<DevWorkflow> GetOrCreateWebsiteTaskAsync(WebsiteProject site)
    {
        EnsureWritable();
        await Dev.InitAsync();
        var conn = await _db.GetConnectionAsync();
        DevWorkflow? workflow = null;
        await conn.RunInTransactionAsync(db =>
        {
            var stored = db.Get<WebsiteProject>(site.Id);
            if (stored.Username != site.Username || stored.DevProjectId.GetValueOrDefault() <= 0 ||
                stored.DevProjectId != site.DevProjectId) throw new InvalidOperationException("Link the website project first.");
            string key = $"website/{site.Id}/project/{stored.DevProjectId}";
            workflow = db.Table<DevWorkflow>().FirstOrDefault(w => w.Username == site.Username && w.HostTemplateKey == key);
            if (workflow != null)
            {
                WebsiteWorkflowProvider.UpgradeReleaseSteps(db,workflow);
                return;
            }
            workflow = new DevWorkflow { Username = site.Username, Name = "Website task", HostTemplateKey = key,
                DefaultHostKey = "Website Builder", DefaultHostRecordId = site.Id.ToString(),
                SortOrder = db.Table<DevWorkflow>().Count(w => w.Username == site.Username) };
            db.Insert(workflow);
            foreach (var step in WebsiteWorkflowProvider.TemplateSteps())
            {
                step.Username = site.Username;
                step.WorkflowId = workflow.Id;
                db.Insert(step);
            }
        });
        return workflow!;
    }

    private async Task ResolveLinkAsync(WebsiteProject site)
    {
        if (site.DevProjectId.GetValueOrDefault() <= 0) return;
        var conn = await _db.GetConnectionAsync();
        site.LinkedProject = await conn.Table<DevWorkflowProject>().FirstOrDefaultAsync(p =>
            p.Id == site.DevProjectId && p.Username == site.Username);
        if (site.LinkedProject == null) return;
        site.MachineFolder = (await conn.Table<DevWorkflowProjectFolder>().FirstOrDefaultAsync(f =>
            f.ProjectId == site.LinkedProject.Id && f.MachineName == Environment.MachineName))?.FolderPath;
        site.AppliedConstraints = (await Dev.ReadAppliedConstraintsAsync(site.Username, site.LinkedProject.Id))
            .Select(c => c.Text).ToArray();
    }

    public async Task<string> LinkAsync(WebsiteProject snapshot, DevWorkflowProject? target,
        string[] source, string[] reviewed, bool merge, IReadOnlyDictionary<string,bool> archivedChoices)
    {
        EnsureWritable();
        await Dev.EnsureConstraintModelMigrationAsync(snapshot.Username);
        var conn = await _db.GetConnectionAsync();
        var report = new List<string>();
        await conn.RunInTransactionAsync(db =>
        {
            var site = db.Get<WebsiteProject>(snapshot.Id);
            if (site.Username != snapshot.Username || site.DevProjectId != snapshot.DevProjectId ||
                site.PromptConstraints != snapshot.PromptConstraints || site.DevLinkVersion != snapshot.DevLinkVersion)
                throw new InvalidOperationException("Website link changed. Reopen to review it.");
            var project = target == null ? new DevWorkflowProject { Name = site.Title, Username = site.Username,
                SortOrder = db.Table<DevWorkflowProject>().Count(p => p.Username == site.Username) } : db.Get<DevWorkflowProject>(target.Id);
            if (project.Username != site.Username) throw new InvalidOperationException("Project owner mismatch.");
            if (target == null) db.Insert(project);
            var current = DevWorkflowService.AppliedConstraints(db, site.Username, project.Id).Select(c => c.Text).ToArray();
            if (!current.SequenceEqual(reviewed)) throw new InvalidOperationException("Dev project constraints changed. Review again.");
            var seen = current.Select(DevWorkflowService.NormalizeConstraintText).ToHashSet();
            if (source.Length == 0) report.Add("Website has no constraints.");
            if (!merge) report.Add("Kept Dev project constraints.");
            var globals = db.Table<DevGlobalProgrammingConstraint>().Where(g => g.Username == site.Username)
                .OrderBy(g => g.SortOrder).ThenBy(g => g.Id).ToList();
            foreach (var line in merge ? source : Array.Empty<string>())
            {
                string key = DevWorkflowService.NormalizeConstraintText(line);
                if (!seen.Add(key)) continue;
                var matches = globals.Where(g => DevWorkflowService.NormalizeConstraintText(g.Text) == key).ToList();
                var global = matches.FirstOrDefault(g => g.IsArchived != true);
                if (global == null && matches.Count > 0)
                {
                    if (!archivedChoices.TryGetValue(key, out bool restore))
                        throw new InvalidOperationException("Archived matches changed. Review again.");
                    report.Add("Archived match: " + line);
                    if (restore) { global = matches[0]; DevWorkflowService.RestoreGlobal(db, global); }
                }
                if (global != null)
                {
                    DevWorkflowService.EnableGlobalConstraint(db, site.Username, project.Id, global.Id);
                    report.Add("Enabled global: " + global.Text);
                }
                else
                {
                    var local = new DevProjectOnlyConstraint { Username = site.Username, ProjectId = project.Id, Text = line };
                    db.Insert(local);
                    db.Insert(new DevProjectConstraintOrder { Username = site.Username, ProjectId = project.Id,
                        ConstraintKind = DevWorkflowService.ProjectConstraintKind, ConstraintId = local.Id,
                        SortOrder = DevWorkflowService.NextAppliedOrder(db, site.Username, project.Id) });
                    report.Add("Added project-only: " + line);
                }
            }
            var folder = db.Table<DevWorkflowProjectFolder>().FirstOrDefault(f => f.ProjectId == project.Id && f.MachineName == Environment.MachineName);
            if (string.IsNullOrWhiteSpace(folder?.FolderPath) && Directory.Exists(site.CodebasePath))
            {
                if (folder == null) db.Insert(new DevWorkflowProjectFolder { ProjectId = project.Id, MachineName = Environment.MachineName, FolderPath = site.CodebasePath });
                else { folder.FolderPath = site.CodebasePath; db.Update(folder); }
                report.Add("Folder set: " + site.CodebasePath);
            }
            else report.Add("Folder skipped: " + (string.IsNullOrWhiteSpace(folder?.FolderPath) ? "legacy path unavailable here" : "machine folder already set"));
            site.DevProjectId = project.Id;
            site.DevLinkVersion = (site.DevLinkVersion ?? 0) + 1;
            site.DevLinkReport = string.Join("\n", report);
            site.UpdatedAt = DateTime.UtcNow;
            db.Update(site);
        });
        return string.Join("\n", report);
    }

    public async Task DeleteAsync(int id)
    {
        EnsureWritable();
        var conn = await _db.GetConnectionAsync();
        var project = await GetByIdAsync(id);
        if (project != null)
            await conn.DeleteAsync(project);
    }

    public async Task<bool> IncrementTaskCountAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.TaskCount++;
        project.TasksSinceSummaryUpdate++;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> LogAndIncrementTaskAsync(int projectId, string taskTitle)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        if (!string.IsNullOrWhiteSpace(taskTitle))
        {
            var entry = $"{DateTime.Today:yyyy-MM-dd}: {taskTitle.Trim()}";
            project.CompletedTaskTitles = string.IsNullOrWhiteSpace(project.CompletedTaskTitles)
                ? entry
                : $"{entry}\n{project.CompletedTaskTitles}";
        }

        project.TaskCount++;
        project.TasksSinceSummaryUpdate++;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> DecrementTaskCountAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null || project.TaskCount <= 0)
            return false;

        project.TaskCount = Math.Max(0, project.TaskCount - 1);
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetTaskCountAsync(int projectId, int newCount)
    {
        EnsureWritable();
        if (newCount < 0)
            return false;

        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.TaskCount = newCount;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetTaskTargetAsync(int projectId, int newTarget)
    {
        EnsureWritable();
        if (newTarget <= 0)
            return false;

        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.TaskTarget = newTarget;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetCodebasePathAsync(int projectId, string path)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        if (project.LinkedProject != null) { await Dev.SetProjectFolderAsync(project.LinkedProject.Id, path); return true; }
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

    public async Task<bool> SetPendingPickedItemsAsync(int projectId, string json)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;
        project.PendingPickedItemsJson = json ?? "";
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> AppendBatchVerificationAsync(int projectId, string entryJson)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;

        var history = new List<string>();
        if (!string.IsNullOrWhiteSpace(project.BatchVerificationHistoryJson))
        {
            try
            {
                history = System.Text.Json.JsonSerializer.Deserialize<List<string>>(project.BatchVerificationHistoryJson) ?? new();
            }
            catch { }
        }

        history.Insert(0, entryJson);
        project.BatchVerificationHistoryJson = System.Text.Json.JsonSerializer.Serialize(history);
        await SaveAsync(project);
        return true;
    }

    public async Task<HashSet<string>> GetBlockedQAItemsAsync(int projectId)
    {
        var project = await GetByIdAsync(projectId);
        if (project == null || string.IsNullOrWhiteSpace(project.BlockedQAItemsJson))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var list = System.Text.Json.JsonSerializer.Deserialize<List<string>>(project.BlockedQAItemsJson);
            return new HashSet<string>(list ?? new(), StringComparer.OrdinalIgnoreCase);
        }
        catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    }

    public async Task<bool> SetBlockedQAItemsAsync(int projectId, HashSet<string> blockedTitles)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;

        project.BlockedQAItemsJson = System.Text.Json.JsonSerializer.Serialize(blockedTitles.ToList());
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetActiveMissingAsync(int projectId, string title, string detail)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;

        SetFocus(project, title, detail);
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> IncrementMissingTaskCountAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;

        project.ActiveMissingTaskCount++;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetActiveMissingQAReportAsync(int projectId, string report)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;

        SetFocusProgress(project, report);
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> ClearActiveMissingAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;

        ClearFocus(project);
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
        project.TasksSinceSummaryUpdate = 0;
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

    public async Task<bool> SetCompletedTaskTitlesAsync(int projectId, string titles)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.CompletedTaskTitles = titles;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> PrependCommitStatementAsync(int projectId, string statement)
    {
        EnsureWritable();
        if (string.IsNullOrWhiteSpace(statement))
            return false;

        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        RecordStatement(project, statement);
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetCommitStatementsAsync(int projectId, string statements)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.CommitStatements = statements;
        await SaveAsync(project);
        return true;
    }

    public async Task<string> GetCommitStatementsAsync(int projectId)
    {
        var project = await GetByIdAsync(projectId);
        return project?.CommitStatements ?? "";
    }

    public async Task<bool> SetStuckAnalysisAsync(int projectId, string json)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null) return false;

        SetAnalysis(project, json);
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> PrependTaskTitleAsync(int projectId, string title)
    {
        EnsureWritable();
        if (string.IsNullOrWhiteSpace(title))
            return false;

        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        var entry = $"{DateTime.Today:yyyy-MM-dd}: {title.Trim()}";
        project.CompletedTaskTitles = string.IsNullOrWhiteSpace(project.CompletedTaskTitles)
            ? entry
            : $"{entry}\n{project.CompletedTaskTitles}";
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetWorkflowStateAsync(int projectId, int state)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        if (project.WorkflowState == 4 && state == 3) project.LegacyReleaseJson = null;
        project.WorkflowState = state;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetPendingTaskTitleAsync(int projectId, string title)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.PendingTaskTitle = title;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetPendingCodexPromptAsync(int projectId, string prompt)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.PendingCodexPrompt = prompt;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetPendingCommitMessageAsync(int projectId, string message)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.PendingCommitMessage = message;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetLatestQAReportAsync(int projectId, string? report)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        var trimmedReport = (report ?? "").Trim();
        project.LatestQAReport = trimmedReport;
        project.LatestQAReportCapturedAt = string.IsNullOrWhiteSpace(trimmedReport)
            ? null
            : DateTime.UtcNow;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> SetQueuedTasksAsync(int projectId, List<WebsiteQueuedTask> tasks, int startingIndex)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        var normalized = NormalizeQueuedTasks(tasks);
        project.QueuedTasksJson = normalized.Count == 0
            ? ""
            : JsonSerializer.Serialize(normalized, QueuedTasksJsonOptions);
        project.QueuedTasksIndex = normalized.Count == 0
            ? 0
            : Math.Clamp(startingIndex, 0, normalized.Count - 1);

        await SaveAsync(project);
        return true;
    }

    public async Task<List<WebsiteQueuedTask>> GetQueuedTasksAsync(int projectId)
    {
        var project = await GetByIdAsync(projectId);
        return DeserializeQueuedTasks(project?.QueuedTasksJson);
    }

    public async Task<bool> AdvanceQueueIndexAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        var queue = DeserializeQueuedTasks(project.QueuedTasksJson);
        if (queue.Count == 0)
        {
            project.QueuedTasksJson = "";
            project.QueuedTasksIndex = 0;
            await SaveAsync(project);
            return false;
        }

        project.QueuedTasksIndex++;
        await SaveAsync(project);
        return project.QueuedTasksIndex < queue.Count;
    }

    public async Task<bool> UpdateQueuedTaskAsync(int projectId, int index, string title, string codexPrompt)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        var queue = DeserializeQueuedTasks(project.QueuedTasksJson);
        if (index < 0 || index >= queue.Count)
            return false;

        var cleanTitle = title.Trim();
        var cleanPrompt = codexPrompt.Trim();
        if (string.IsNullOrWhiteSpace(cleanTitle) || string.IsNullOrWhiteSpace(cleanPrompt))
            return false;

        queue[index] = new WebsiteQueuedTask(cleanTitle, cleanPrompt);
        project.QueuedTasksJson = JsonSerializer.Serialize(queue, QueuedTasksJsonOptions);

        if (index == project.QueuedTasksIndex)
        {
            project.PendingTaskTitle = cleanTitle;
            project.PendingCodexPrompt = cleanPrompt;
        }

        await SaveAsync(project);
        return true;
    }

    public async Task<bool> ClearQueueAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.QueuedTasksJson = "";
        project.QueuedTasksIndex = 0;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> LoadNextQueuedTaskAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        var queue = DeserializeQueuedTasks(project.QueuedTasksJson);
        if (queue.Count == 0 || project.QueuedTasksIndex < 0 || project.QueuedTasksIndex >= queue.Count)
            return false;

        var nextTask = queue[project.QueuedTasksIndex];
        project.PendingTaskTitle = nextTask.Title;
        project.PendingCodexPrompt = nextTask.CodexPrompt;
        project.PendingCommitMessage = "";
        project.WorkflowState = 2;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> ClearLatestQAReportAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.LatestQAReport = "";
        project.LatestQAReportCapturedAt = null;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> AdvanceToWaitingForLLMAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null || project.WorkflowState != 0)
            return false;

        project.WorkflowState = 1;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> AdvanceToReadyToExecuteAsync(int projectId, string taskTitle, string codexPrompt, int pendingBatchSize = 1)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null || project.WorkflowState != 1)
            return false;

        project.PendingTaskTitle = taskTitle;
        project.PendingCodexPrompt = codexPrompt;
        project.PendingCommitMessage = "";
        project.PendingBatchSize = Math.Max(1, pendingBatchSize);
        project.WorkflowState = 2;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> AdvanceToReadyToCommitAsync(int projectId, string commitMessage)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null || project.WorkflowState != 2)
            return false;

        project.PendingCommitMessage = commitMessage;
        project.LegacyReleaseJson = null;
        project.WorkflowState = 3;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> ResetWorkflowAsync(int projectId)
    {
        EnsureWritable();
        var project = await GetByIdAsync(projectId);
        if (project == null)
            return false;

        project.PendingTaskTitle = "";
        project.PendingCodexPrompt = "";
        project.PendingCommitMessage = "";
        project.PendingBatchSize = 1;
        project.QueuedTasksJson = "";
        project.QueuedTasksIndex = 0;
        project.WorkflowState = 0;
        await SaveAsync(project);
        return true;
    }

    public async Task<bool> CompleteWorkflowAsync(int projectId, string taskTitle)
    {
        EnsureWritable();
        var conn = await _db.GetConnectionAsync();
        bool completed = false;
        await conn.RunInTransactionAsync(db =>
        {
            var project = db.Get<WebsiteProject>(projectId);
            if (project.WorkflowState is not (3 or 4)) return;
            ApplyCompletion(project, taskTitle, project.PendingBatchSize);
            db.Update(project);
            completed = true;
        });
        return completed;
    }

    internal static void ApplyCompletion(WebsiteProject project, string taskTitle, int credit)
    {
        if (!string.IsNullOrWhiteSpace(taskTitle))
        {
            var entry = $"{DateTime.Today:yyyy-MM-dd}: {taskTitle.Trim()}";
            project.CompletedTaskTitles = string.IsNullOrWhiteSpace(project.CompletedTaskTitles)
                ? entry
                : $"{entry}\n{project.CompletedTaskTitles}";
        }

        var incrementBy = Math.Max(1, credit);
        if (!string.IsNullOrWhiteSpace(project.ActiveMissingTitle)) project.ActiveMissingTaskCount++;
        project.TaskCount += incrementBy;
        project.TasksSinceSummaryUpdate += incrementBy;
        project.PendingTaskTitle = "";
        project.PendingCodexPrompt = "";
        project.PendingCommitMessage = "";
        project.PendingBatchSize = 1;
        project.LatestQAReport = "";
        project.PendingPickedItemsJson = "";
        project.LatestQAReportCapturedAt = null;
        project.WorkflowState = 0;
        project.LegacyReleaseJson = null;
        project.UpdatedAt = DateTime.UtcNow;
    }

    internal async Task SaveLegacyReleaseAsync(WebsiteProject snapshot,string json)
    {
        EnsureWritable();
        var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var row = db.Get<WebsiteProject>(snapshot.Id);
            if (row.WorkflowState != 3 || row.LegacyReleaseJson != snapshot.LegacyReleaseJson)
                throw new InvalidOperationException("Release state changed. Reopen this project.");
            row.LegacyReleaseJson = json;
            row.UpdatedAt = DateTime.UtcNow;
            db.Update(row);
        });
        snapshot.LegacyReleaseJson = json;
    }

    private static List<WebsiteQueuedTask> NormalizeQueuedTasks(IEnumerable<WebsiteQueuedTask>? tasks)
    {
        if (tasks == null)
            return new List<WebsiteQueuedTask>();

        return tasks
            .Select(task => new WebsiteQueuedTask(task.Title.Trim(), task.CodexPrompt.Trim()))
            .Where(task => !string.IsNullOrWhiteSpace(task.Title) && !string.IsNullOrWhiteSpace(task.CodexPrompt))
            .ToList();
    }

    private static List<WebsiteQueuedTask> DeserializeQueuedTasks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new List<WebsiteQueuedTask>();

        try
        {
            var tasks = JsonSerializer.Deserialize<List<WebsiteQueuedTask>>(json, QueuedTasksJsonOptions);
            return NormalizeQueuedTasks(tasks);
        }
        catch
        {
            return new List<WebsiteQueuedTask>();
        }
    }
}
