using System.Diagnostics;
using Bannister.Models;

namespace Bannister.Services;

public sealed record DevConstraintMigrationResult(
    bool Performed,
    int GlobalConstraintCount,
    int ProjectCount,
    int ProjectConstraintCount);

public class DevWorkflowService
{
    private readonly DatabaseService _db;
    private bool _initialized;

    public DevWorkflowService(DatabaseService db) => _db = db;

    public async Task InitAsync()
    {
        if (_initialized) return;
        var conn = await _db.GetConnectionAsync();
        await conn.CreateTableAsync<DevWorkflow>();
        await conn.CreateTableAsync<DevWorkflowStep>();
        await conn.CreateTableAsync<DevProgrammingConstraint>();
        await conn.CreateTableAsync<DevGlobalProgrammingConstraint>();
        await conn.CreateTableAsync<DevProjectProgrammingConstraint>();
        await conn.CreateTableAsync<DevConstraintMigration>();
        await conn.CreateTableAsync<DevWorkflowOverride>();
        await conn.CreateTableAsync<DevWorkflowDeviceSetting>();
        await conn.CreateTableAsync<DevWorkflowProject>();
        await conn.CreateTableAsync<DevWorkflowProjectFolder>();
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_device_settings ADD COLUMN LastUsedWorkflowId INTEGER"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_device_settings ADD COLUMN LastUsedProjectId INTEGER"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_device_settings ADD COLUMN LegacyRepoMigrated INTEGER NOT NULL DEFAULT 0"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN WrapPrefix TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN WrapSuffix TEXT NOT NULL DEFAULT ''"); } catch { }
        try { await conn.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN AppendConstraints INTEGER NOT NULL DEFAULT 0"); } catch { }
        _initialized = true;
    }

    public async Task<List<DevWorkflow>> GetWorkflowsAsync(string username)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflow>().Where(x => x.Username == username)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveWorkflowAsync(DevWorkflow item)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        if (item.Id == 0) await conn.InsertAsync(item); else await conn.UpdateAsync(item);
    }

    public async Task DeleteWorkflowAsync(DevWorkflow item)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        foreach (var step in await GetStepsAsync(item.Username, item.Id)) await conn.DeleteAsync(step);
        await conn.DeleteAsync(item);
    }

    public async Task<List<DevWorkflowStep>> GetStepsAsync(string username, int workflowId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowStep>()
            .Where(x => x.Username == username && x.WorkflowId == workflowId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveStepAsync(DevWorkflowStep item)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        if (item.Id == 0) await conn.InsertAsync(item); else await conn.UpdateAsync(item);
    }

    public async Task DeleteStepAsync(DevWorkflowStep item)
    { await InitAsync(); var conn = await _db.GetConnectionAsync(); await conn.DeleteAsync(item); }

    public async Task<DevConstraintMigrationResult> EnsureConstraintMigrationAsync(string username)
    {
        await InitAsync();
        await MigrateLegacyRepoAsync(username);
        var conn = await _db.GetConnectionAsync();
        var completed = await conn.Table<DevConstraintMigration>()
            .Where(x => x.Username == username).FirstOrDefaultAsync();
        if (completed != null)
            return new(false, completed.LegacyConstraintCount, completed.ProjectCount,
                completed.ProjectConstraintCount);

        bool performed = false;
        int globalCount = 0;
        int projectCount = 0;
        int projectConstraintCount = 0;
        await conn.RunInTransactionAsync(db =>
        {
            var existingMarker = db.Table<DevConstraintMigration>()
                .FirstOrDefault(x => x.Username == username);
            if (existingMarker != null)
            {
                globalCount = existingMarker.LegacyConstraintCount;
                projectCount = existingMarker.ProjectCount;
                projectConstraintCount = existingMarker.ProjectConstraintCount;
                return;
            }

            var legacy = db.Table<DevProgrammingConstraint>()
                .Where(x => x.Username == username)
                .ToList()
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            var projects = db.Table<DevWorkflowProject>()
                .Where(x => x.Username == username)
                .ToList();
            foreach (var constraint in legacy)
            {
                db.Insert(new DevGlobalProgrammingConstraint
                {
                    Username = username,
                    Text = constraint.Text,
                    SortOrder = constraint.SortOrder
                });
            }
            foreach (var project in projects)
            {
                foreach (var constraint in legacy)
                {
                    db.Insert(new DevProjectProgrammingConstraint
                    {
                        Username = username,
                        ProjectId = project.Id,
                        Text = constraint.Text,
                        SortOrder = constraint.SortOrder
                    });
                }
            }

            globalCount = legacy.Count;
            projectCount = projects.Count;
            projectConstraintCount = legacy.Count * projects.Count;
            db.Insert(new DevConstraintMigration
            {
                Username = username,
                CompletedAt = DateTime.UtcNow,
                LegacyConstraintCount = globalCount,
                ProjectCount = projectCount,
                ProjectConstraintCount = projectConstraintCount
            });
            performed = true;
        });
        return new(performed, globalCount, projectCount, projectConstraintCount);
    }

    public async Task<List<DevGlobalProgrammingConstraint>> GetGlobalConstraintsAsync(string username)
    {
        await EnsureConstraintMigrationAsync(username);
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevGlobalProgrammingConstraint>().Where(x => x.Username == username)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    {
        await EnsureConstraintMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        if (item.Id == 0) await conn.InsertAsync(item); else await conn.UpdateAsync(item);
    }

    public async Task DeleteGlobalConstraintAsync(DevGlobalProgrammingConstraint item)
    { await InitAsync(); var conn = await _db.GetConnectionAsync(); await conn.DeleteAsync(item); }

    public async Task<List<DevProjectProgrammingConstraint>> GetProjectConstraintsAsync(
        string username, int projectId)
    {
        await EnsureConstraintMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevProjectProgrammingConstraint>()
            .Where(x => x.Username == username && x.ProjectId == projectId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveProjectConstraintAsync(DevProjectProgrammingConstraint item)
    {
        await EnsureConstraintMigrationAsync(item.Username); var conn = await _db.GetConnectionAsync();
        if (item.Id == 0) await conn.InsertAsync(item); else await conn.UpdateAsync(item);
    }

    public async Task DeleteProjectConstraintAsync(DevProjectProgrammingConstraint item)
    { await InitAsync(); var conn = await _db.GetConnectionAsync(); await conn.DeleteAsync(item); }

    public async Task<Dictionary<int, int>> GetProjectConstraintCountsAsync(string username)
    {
        await EnsureConstraintMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        var rows = await conn.Table<DevProjectProgrammingConstraint>()
            .Where(x => x.Username == username).ToListAsync();
        return rows.GroupBy(x => x.ProjectId).ToDictionary(group => group.Key, group => group.Count());
    }

    public async Task<DevWorkflowProject> CreateProjectWithConstraintsAsync(
        DevWorkflowProject project, IReadOnlyCollection<int> globalConstraintIds)
    {
        await EnsureConstraintMigrationAsync(project.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            db.Insert(project);
            var selectedIds = globalConstraintIds.ToHashSet();
            var globals = db.Table<DevGlobalProgrammingConstraint>()
                .Where(x => x.Username == project.Username)
                .ToList()
                .Where(x => selectedIds.Contains(x.Id))
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            for (int index = 0; index < globals.Count; index++)
            {
                db.Insert(new DevProjectProgrammingConstraint
                {
                    Username = project.Username,
                    ProjectId = project.Id,
                    Text = globals[index].Text,
                    SortOrder = index
                });
            }
        });
        return project;
    }

    public async Task AddGlobalConstraintAsync(
        DevGlobalProgrammingConstraint constraint, IReadOnlyCollection<int> projectIds)
    {
        await EnsureConstraintMigrationAsync(constraint.Username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            db.Insert(constraint);
            foreach (int projectId in projectIds.Distinct())
            {
                bool projectExists = db.Table<DevWorkflowProject>()
                    .Where(x => x.Id == projectId && x.Username == constraint.Username)
                    .Count() > 0;
                if (!projectExists) continue;
                bool alreadyExists = db.Table<DevProjectProgrammingConstraint>()
                    .Where(x => x.Username == constraint.Username && x.ProjectId == projectId &&
                                x.Text == constraint.Text)
                    .Count() > 0;
                if (alreadyExists) continue;
                var projectConstraints = db.Table<DevProjectProgrammingConstraint>()
                    .Where(x => x.Username == constraint.Username && x.ProjectId == projectId)
                    .ToList();
                int sortOrder = projectConstraints.Count == 0
                    ? 0
                    : projectConstraints.Max(x => x.SortOrder) + 1;
                db.Insert(new DevProjectProgrammingConstraint
                {
                    Username = constraint.Username,
                    ProjectId = projectId,
                    Text = constraint.Text,
                    SortOrder = sortOrder
                });
            }
        });
    }

    public async Task AddGlobalConstraintsToProjectAsync(
        string username, int projectId, IReadOnlyCollection<int> globalConstraintIds)
    {
        await EnsureConstraintMigrationAsync(username); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            var selectedIds = globalConstraintIds.ToHashSet();
            var globals = db.Table<DevGlobalProgrammingConstraint>()
                .Where(x => x.Username == username)
                .ToList()
                .Where(x => selectedIds.Contains(x.Id))
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Id)
                .ToList();
            var existing = db.Table<DevProjectProgrammingConstraint>()
                .Where(x => x.Username == username && x.ProjectId == projectId)
                .ToList();
            int nextOrder = existing.Count == 0 ? 0 : existing.Max(x => x.SortOrder) + 1;
            var existingText = existing.Select(x => x.Text.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var global in globals)
            {
                if (!existingText.Add(global.Text.Trim())) continue;
                db.Insert(new DevProjectProgrammingConstraint
                {
                    Username = username,
                    ProjectId = projectId,
                    Text = global.Text,
                    SortOrder = nextOrder++
                });
            }
        });
    }

    public async Task SaveOverrideAsync(DevWorkflowOverride item)
    { await InitAsync(); var conn = await _db.GetConnectionAsync(); await conn.InsertAsync(item); }

    public async Task<List<DevWorkflowOverride>> GetOverridesAsync(string username)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowOverride>().Where(x => x.Username == username)
            .OrderByDescending(x => x.OverriddenAt).ToListAsync();
    }

    public async Task<List<DevWorkflowProject>> GetProjectsAsync(string username)
    {
        await InitAsync();
        await MigrateLegacyRepoAsync(username);
        var conn = await _db.GetConnectionAsync();
        return await conn.Table<DevWorkflowProject>()
            .Where(x => x.Username == username)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToListAsync();
    }

    public async Task SaveProjectAsync(DevWorkflowProject project)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        if (project.Id == 0) await conn.InsertAsync(project); else await conn.UpdateAsync(project);
    }

    public async Task DeleteProjectAsync(DevWorkflowProject project)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        await conn.RunInTransactionAsync(db =>
        {
            foreach (var folder in db.Table<DevWorkflowProjectFolder>()
                         .Where(x => x.ProjectId == project.Id).ToList())
                db.Delete(folder);
            foreach (var constraint in db.Table<DevProjectProgrammingConstraint>()
                         .Where(x => x.ProjectId == project.Id).ToList())
                db.Delete(constraint);
            db.Delete(project);
        });
        if (await GetLastUsedProjectIdAsync() == project.Id)
            await SetLastUsedProjectIdAsync(null);
    }

    public async Task<string> GetProjectFolderAsync(int projectId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowProjectFolder>()
            .Where(x => x.ProjectId == projectId && x.MachineName == Environment.MachineName)
            .FirstOrDefaultAsync();
        return row?.FolderPath ?? "";
    }

    public async Task SetProjectFolderAsync(int projectId, string folder)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowProjectFolder>()
            .Where(x => x.ProjectId == projectId && x.MachineName == Environment.MachineName)
            .FirstOrDefaultAsync();
        if (row == null)
            await conn.InsertAsync(new DevWorkflowProjectFolder
            { ProjectId = projectId, MachineName = Environment.MachineName, FolderPath = folder });
        else { row.FolderPath = folder; await conn.UpdateAsync(row); }
    }

    public async Task<string?> PickAndSaveProjectFolderAsync(int projectId)
    {
#if WINDOWS
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        var window = Application.Current?.Windows.FirstOrDefault();
        if (window?.Handler?.PlatformView == null) return null;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window.Handler.PlatformView);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return null;
        await SetProjectFolderAsync(projectId, folder.Path);
        return folder.Path;
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    public async Task<int?> GetLastUsedProjectIdAsync()
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();
        return row?.LastUsedProjectId;
    }

    public async Task SetLastUsedProjectIdAsync(int? projectId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await GetDeviceSettingAsync(conn);
        if (row == null)
            await conn.InsertAsync(new DevWorkflowDeviceSetting
            { MachineName = Environment.MachineName, LastUsedProjectId = projectId });
        else { row.LastUsedProjectId = projectId; await conn.UpdateAsync(row); }
    }

    private async Task MigrateLegacyRepoAsync(string username)
    {
        var conn = await _db.GetConnectionAsync();
        var setting = await GetDeviceSettingAsync(conn);
        if (setting == null || setting.LegacyRepoMigrated) return;
        if (!string.IsNullOrWhiteSpace(setting.RepoFolder))
        {
            string trimmed = setting.RepoFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed);
            if (string.IsNullOrWhiteSpace(name)) name = "Repository";
            var project = await conn.Table<DevWorkflowProject>()
                .Where(x => x.Username == username && x.Name == name).FirstOrDefaultAsync();
            if (project == null)
            {
                project = new DevWorkflowProject
                {
                    Username = username,
                    Name = name,
                    SortOrder = await conn.Table<DevWorkflowProject>()
                        .Where(x => x.Username == username).CountAsync()
                };
                await conn.InsertAsync(project);
            }
            await SetProjectFolderAsync(project.Id, setting.RepoFolder);
            setting.LastUsedProjectId ??= project.Id;
        }
        setting.LegacyRepoMigrated = true;
        await conn.UpdateAsync(setting);
    }

    private static Task<DevWorkflowDeviceSetting?> GetDeviceSettingAsync(SQLite.ISQLiteAsyncConnection conn) =>
        conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();

    public async Task<int?> GetLastUsedWorkflowIdAsync()
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();
        return row?.LastUsedWorkflowId;
    }

    public async Task SetLastUsedWorkflowIdAsync(int? workflowId)
    {
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        var row = await conn.Table<DevWorkflowDeviceSetting>()
            .Where(x => x.MachineName == Environment.MachineName).FirstOrDefaultAsync();
        if (row == null)
            await conn.InsertAsync(new DevWorkflowDeviceSetting
            { MachineName = Environment.MachineName, LastUsedWorkflowId = workflowId });
        else { row.LastUsedWorkflowId = workflowId; await conn.UpdateAsync(row); }
    }

    public async Task SaveWorkflowWithStepsAsync(
        DevWorkflow workflow, IReadOnlyList<DevWorkflowStep> steps)
    {
        await SaveWorkflowAsync(workflow);
        var conn = await _db.GetConnectionAsync();
        var existing = await GetStepsAsync(workflow.Username, workflow.Id);
        var retainedIds = steps.Where(x => x.Id > 0).Select(x => x.Id).ToHashSet();
        foreach (var removed in existing.Where(x => !retainedIds.Contains(x.Id)))
            await conn.DeleteAsync(removed);
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            step.Username = workflow.Username;
            step.WorkflowId = workflow.Id;
            step.SortOrder = i;
            await SaveStepAsync(step);
        }
    }

    public async Task<DevGitCheckResult> CheckGitAsync(string folder)
    {
#if WINDOWS
        if (string.IsNullOrWhiteSpace(folder))
            return Unavailable("No repo folder set");
        if (!Directory.Exists(folder))
            return Unavailable($"Repo folder does not exist: {folder}");

        var git = FindGitExecutable();
        if (git.Path == null)
            return Unavailable($"git not found (looked in: {string.Join(", ", git.LookedIn)})");

        var repo = await RunGitAsync(git.Path, folder, "rev-parse", "--is-inside-work-tree");
        if (!repo.Started)
            return Unavailable($"git could not be started: {repo.Error}");
        if (repo.ExitCode != 0 || !repo.Output.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            return Unavailable("Folder is not a git repo");

        var fetch = await RunGitAsync(git.Path, folder, "fetch");
        if (!fetch.Started)
            return Unavailable($"git could not be started: {fetch.Error}");
        if (fetch.ExitCode != 0) return new() { IsAvailable = true, Message = fetch.Error.Trim(), Passed = false };
        var counts = await RunGitAsync(git.Path, folder, "rev-list", "--left-right", "--count", "HEAD...@{upstream}");
        if (!counts.Started)
            return Unavailable($"git could not be started: {counts.Error}");
        if (counts.ExitCode != 0)
        {
            string error = counts.Error.Trim();
            if (error.Contains("no upstream", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("unknown revision", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("ambiguous argument", StringComparison.OrdinalIgnoreCase))
                return Unavailable("No upstream branch");
            return Unavailable($"git failed: {NonEmpty(error, counts.Output)}");
        }
        var parts = counts.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int ahead = parts.Length > 0 && int.TryParse(parts[0], out var a) ? a : 0;
        int behind = parts.Length > 1 && int.TryParse(parts[1], out var b) ? b : 0;
        var status = await RunGitAsync(git.Path, folder, "status", "--porcelain");
        if (!status.Started)
            return Unavailable($"git could not be started: {status.Error}");
        if (status.ExitCode != 0)
            return Unavailable($"git failed: {NonEmpty(status.Error, status.Output)}");
        int changed = status.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        if (behind > 0) return new() { IsAvailable = true, IsBehind = true, Message = $"Behind by {behind} commits" };
        if (ahead > 0) return new() { IsAvailable = true, Message = $"{ahead} unpushed commits" };
        if (changed > 0) return new() { IsAvailable = true, Message = $"{changed} changed files" };
        return new() { IsAvailable = true, Passed = true, Message = "Up to date" };
#else
        await Task.CompletedTask;
        return Unavailable("Not available on this platform");
#endif
    }

    public async Task<DevGitCheckResult> PullAsync(string folder)
    {
#if WINDOWS
        if (string.IsNullOrWhiteSpace(folder)) return Unavailable("No repo folder set");
        if (!Directory.Exists(folder)) return Unavailable($"Repo folder does not exist: {folder}");
        var git = FindGitExecutable();
        if (git.Path == null)
            return Unavailable($"git not found (looked in: {string.Join(", ", git.LookedIn)})");
        var pull = await RunGitAsync(git.Path, folder, "pull", "--ff-only");
        if (!pull.Started) return Unavailable($"git could not be started: {pull.Error}");
        if (pull.ExitCode != 0)
            return new() { IsAvailable = true, Message = pull.Error.Trim(), Passed = false };
        return await CheckGitAsync(folder);
#else
        await Task.CompletedTask;
        return Unavailable("Not available on this platform");
#endif
    }

    private static DevGitCheckResult Unavailable(string message) => new()
    { IsAvailable = false, Passed = true, Message = message };

#if WINDOWS
    private static (string? Path, List<string> LookedIn) FindGitExecutable()
    {
        var candidates = new List<string>();
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try { candidates.Add(Path.Combine(directory.Trim().Trim('"'), "git.exe")); }
                catch { }
            }
        }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "git.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd", "git.exe"));
        var distinct = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (distinct.FirstOrDefault(File.Exists), distinct);
    }

    private static string NonEmpty(string first, string second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() :
        !string.IsNullOrWhiteSpace(second) ? second.Trim() : "Unknown error";

    private static async Task<(bool Started, int ExitCode, string Output, string Error)> RunGitAsync(
        string gitPath, string folder, params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = gitPath,
                WorkingDirectory = folder,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process == null) return (false, -1, "", "Process.Start returned no process.");
            string output = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (true, process.ExitCode, output, error);
        }
        catch (Exception ex) { return (false, -1, "", ex.Message); }
    }
#endif
}
