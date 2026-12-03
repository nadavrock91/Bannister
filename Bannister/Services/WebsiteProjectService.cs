using Bannister.Models;
using System.Text.Json;

namespace Bannister.Services;

public class WebsiteProjectService
{
    private readonly DatabaseService _db;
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
                project.MigratedWorkflowRunId = stored.MigratedWorkflowRunId;
                project.PendingWorkflowMigrationReport = stored.PendingWorkflowMigrationReport;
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
            string runnerKey = key + "/runner";
            workflow = db.Table<DevWorkflow>().FirstOrDefault(w =>
                w.Username == site.Username && (w.HostTemplateKey == key || w.HostTemplateKey == runnerKey));
            if (workflow != null)
            {
                WebsiteWorkflowProvider.UpgradeReleaseSteps(db,workflow);
                if (workflow.HostTemplateKey == key)
                {
                    WebsiteWorkflowProvider.InstallWebsiteUtilities(db,workflow);
                    workflow.HostTemplateKey = runnerKey;
                    db.Update(workflow);
                }
                return;
            }
            string hostRecordId = site.Id.ToString();
            workflow = new DevWorkflow { Username = site.Username, Name = "Website task", HostTemplateKey = runnerKey,
                DefaultHostKey = "Website Builder", DefaultHostRecordId = hostRecordId,
                SortOrder = db.Table<DevWorkflow>().Count(w => w.Username == site.Username) };
            db.Insert(workflow);
            foreach (var step in WebsiteWorkflowProvider.TemplateSteps())
            {
                step.Username = site.Username;
                step.WorkflowId = workflow.Id;
                db.Insert(step);
            }
            WebsiteWorkflowProvider.InstallWebsiteUtilities(db,workflow);
        });
        return workflow!;
    }

    internal async Task<DevWorkflowRun?> PrepareWebsiteRunAsync(WebsiteProject site, DevWorkflow workflow,
        bool start, string? action = null, bool parkActive = false)
    {
        EnsureWritable();
        var conn = await _db.GetConnectionAsync();
        DevWorkflowRun? run = null;
        string? resumeRunId = null;
        string hostRecordId = site.Id.ToString();
        await conn.RunInTransactionAsync(db =>
        {
            var stored = db.Get<WebsiteProject>(site.Id);
            if (stored.Username != site.Username || stored.DevProjectId != site.DevProjectId ||
                stored.DevProjectId.GetValueOrDefault() <= 0) throw new InvalidOperationException("Website link changed.");
            int projectId = stored.DevProjectId.Value;
            run = db.Table<DevWorkflowRun>().FirstOrDefault(r => r.Username == stored.Username &&
                r.ProjectId == projectId && r.WorkflowId == workflow.Id && r.Ended == null && r.ParkedAt == null);
            bool migrating = stored.WorkflowState != 0 && stored.MigratedWorkflowRunId == null;
            if (run != null)
            {
                if (run.HostKey != "Website Builder" || run.HostRecordId != hostRecordId)
                    throw new InvalidOperationException("The active run belongs to a different host.");
                if (migrating && !start)
                    throw new InvalidOperationException("Migration is pending. Open the active Dev Workflow run and finish or reset it first. The legacy work has been preserved.");
                if (!parkActive) return;
                resumeRunId = run.Id;
                run.ParkedAt = DateTime.UtcNow;
                run.Updated = DateTime.UtcNow;
                run.Revision++;
                db.Update(run);
                run = null;
            }
            if (!start && !migrating) return;
            var steps = db.Table<DevWorkflowStep>().Where(s => s.WorkflowId == workflow.Id && s.Username == site.Username)
                .OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToList();
            DevWorkflowStep Find(string name) => steps.FirstOrDefault(s => s.StepType == "Website Builder/" + name ||
                s.Parser == "Website Builder/" + name) ?? throw new InvalidOperationException($"Restore the {name} step in the Website task editor.");
            var step = steps.First();
            var outputs = new Dictionary<string,string>();
            var checkpoints = new Dictionary<string,string>();
            if (migrating)
            {
                outputs = new() { ["title"] = stored.PendingTaskTitle ?? "", ["prompt"] = stored.PendingCodexPrompt ?? "",
                    ["commit"] = stored.PendingCommitMessage ?? "", ["credit"] = Math.Max(1,stored.PendingBatchSize).ToString(),
                    ["picks"] = stored.PendingPickedItemsJson ?? "", ["queuedTasks"] = stored.QueuedTasksJson ?? "",
                    ["queueIndex"] = stored.QueuedTasksIndex.ToString() };
                checkpoints = JsonSerializer.Deserialize<Dictionary<string,string>>(stored.LegacyReleaseJson ?? "{}")!;
                step = stored.WorkflowState switch
                {
                    1 => Find("Import plan"),
                    2 => steps.Single(s => s.StepType == "Copy" && s.InputName == "prompt" &&
                        s.ApprovedNext == (steps.IndexOf(Find("Commit message"))+1).ToString()),
                    3 => Find("Commit and push"),
                    4 => Find("Verify deployment"),
                    _ => throw new InvalidOperationException("Unknown legacy workflow state.")
                };
                if (stored.WorkflowState == 3)
                {
                    step.StepType = "Website Builder/Recover legacy commit";
                    step.Text = "Recover commit, push and deployment";
                }
                if (stored.WorkflowState == 4) checkpoints.TryAdd("deployment","Previously advanced to deployment verification");
            }
            else if (action != null) step = Find(action);
            run = new DevWorkflowRun { Username = stored.Username, WorkflowId = workflow.Id, ProjectId = projectId,
                HostKey = "Website Builder", HostRecordId = hostRecordId, CurrentStepId = step.Id,
                Started = DateTime.UtcNow, Updated = DateTime.UtcNow, StepsJson = JsonSerializer.Serialize(steps),
                OutputsJson = JsonSerializer.Serialize(outputs), CheckpointsJson = JsonSerializer.Serialize(checkpoints),
                ResumeRunId = resumeRunId };
            db.Insert(run);
            if (migrating)
            {
                stored.MigratedWorkflowRunId = run.Id;
                stored.PendingWorkflowMigrationReport = $"{stored.Title}: migrated to {step.Text}. Task: {stored.PendingTaskTitle}. " +
                    $"Credit {outputs["credit"]}, queue index {outputs["queueIndex"]}. Saved prompt, commit message, picks and {checkpoints.Count} release checkpoints.";
                db.Update(stored);
            }
        });
        return run;
    }

    internal async Task AcknowledgeWorkflowReportAsync(WebsiteProject site)
    {
        EnsureWritable();
        await (await _db.GetConnectionAsync()).ExecuteAsync(
            "UPDATE website_projects SET PendingWorkflowMigrationReport = NULL WHERE Id = ? AND MigratedWorkflowRunId = ?",
            site.Id,site.MigratedWorkflowRunId);
    }

    private async Task ResolveLinkAsync(WebsiteProject site)
    {
        if (site.DevProjectId.GetValueOrDefault() <= 0) return;
        var conn = await _db.GetConnectionAsync();
        site.LinkedProject = await conn.Table<DevWorkflowProject>().FirstOrDefaultAsync(p =>
            p.Id == site.DevProjectId && p.Username == site.Username);
        if (site.LinkedProject == null) return;
        int linkedProjectId = site.LinkedProject.Id;
        string machineName = Environment.MachineName;
        site.MachineFolder = (await conn.Table<DevWorkflowProjectFolder>().FirstOrDefaultAsync(f =>
            f.ProjectId == linkedProjectId && f.MachineName == machineName))?.FolderPath;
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
            string machineName = Environment.MachineName;
            var folder = db.Table<DevWorkflowProjectFolder>().FirstOrDefault(f =>
                f.ProjectId == project.Id && f.MachineName == machineName);
            if (string.IsNullOrWhiteSpace(folder?.FolderPath) && Directory.Exists(site.CodebasePath))
            {
                if (folder == null) db.Insert(new DevWorkflowProjectFolder { ProjectId = project.Id, MachineName = machineName, FolderPath = site.CodebasePath });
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
        project.LatestQAReport = "";
        project.LatestQAReportCapturedAt = null;
        project.UpdatedAt = DateTime.UtcNow;
    }

}
