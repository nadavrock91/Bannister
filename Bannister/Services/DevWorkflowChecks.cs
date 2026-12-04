using System.Diagnostics;
using System.Text.Json;
using Bannister.Models;

namespace Bannister.Services;

public static class DevWorkflowChecks
{
    public const string GitUpToDate = "GitUpToDate";
    public const string NodeInstalled = "NodeInstalled";
    public const string GitConfigured = "GitConfigured";
    public const string CodexInstalled = "CodexInstalled";
    public const string ProjectFolder = "ProjectFolder";
    public const string GitRepository = "GitRepository";
    public const string GitOrigin = "GitOrigin";
    public const string GitPushAccess = "GitPushAccess";
    public const string VercelInstalled = "VercelInstalled";
    public const string VercelLoggedIn = "VercelLoggedIn";
    public const string VercelLinked = "VercelLinked";
    public const string VercelGitConnected = "VercelGitConnected";
    public const string SiteUrlKnown = "SiteUrlKnown";

    public static void Register(DevWorkflowService service)
    {
        service.RegisterCheck(new(GitUpToDate, "Git up to date", true,
            async (context, _) =>
            {
                var result = await service.CheckGitAsync(context.ProjectFolder);
                var fixes = new List<DevCheckFixAction>();
                if (result.IsBehind)
                    fixes.Add(new("Pull", DevCheckFixKind.PullGit));
                fixes.Add(new("Set Folder", DevCheckFixKind.PickFolder));
                fixes.Add(new("Re-check", DevCheckFixKind.Recheck));
                return new(
                    result.IsAvailable && result.Passed
                        ? DevCheckStatus.Passed
                        : result.IsAvailable ? DevCheckStatus.Failed : DevCheckStatus.Unavailable,
                    result.Message,
                    FixActions: fixes);
            }));

        service.RegisterCheck(CommandCheck(NodeInstalled, "Node.js installed", false,
            "node --version", "Node.js is installed.",
            [new("Open Node.js website", DevCheckFixKind.OpenUrl, "https://nodejs.org/"), Recheck()]));

        service.RegisterCheck(CommandCheck(GitConfigured, "Git installed and configured", false,
            "git --version && git config --global --get user.name && git config --global --get user.email",
            "Git is installed and the global user name and email are configured.",
            [
                new("Open Git website", DevCheckFixKind.OpenUrl, "https://git-scm.com/downloads"),
                new("Enter Git user name", DevCheckFixKind.EnterProjectVariable, "git_user_name"),
                new("Enter Git email", DevCheckFixKind.EnterProjectVariable, "git_user_email"),
                new("Apply Git identity", DevCheckFixKind.RunCommand,
                    "git config --global user.name \"{var.git_user_name}\" && git config --global user.email \"{var.git_user_email}\""),
                Recheck()
            ]));

        service.RegisterCheck(CommandCheck(CodexInstalled, "Codex CLI installed", false,
            "codex --version", "Codex CLI is installed.",
            [new("Install Codex CLI", DevCheckFixKind.RunCommand, "npm install -g @openai/codex"), Recheck()]));

        service.RegisterCheck(new(ProjectFolder, "Project folder set and exists", false,
            (context, _) => Task.FromResult(
                !string.IsNullOrWhiteSpace(context.ProjectFolder) && Directory.Exists(context.ProjectFolder)
                    ? new DevCheckResult(DevCheckStatus.Passed, $"Project folder exists: {context.ProjectFolder}")
                    : new DevCheckResult(DevCheckStatus.Failed,
                        string.IsNullOrWhiteSpace(context.ProjectFolder)
                            ? "No project folder is set on this machine."
                            : $"Project folder does not exist: {context.ProjectFolder}",
                        FixActions:
                        [
                            new("Pick existing folder", DevCheckFixKind.PickFolder),
                            new("Create project folder", DevCheckFixKind.CreateFolder),
                            Recheck()
                        ]))));

        service.RegisterCheck(CommandCheck(GitRepository, "Folder is a Git repository", true,
            "git rev-parse --is-inside-work-tree", "The folder is a Git repository.",
            [new("Initialize repository", DevCheckFixKind.RunCommand,
                "git init && git add . && git commit --allow-empty -m \"initial commit\"",
                "Initialize Git, stage all files, and create the initial commit?"), Recheck()]));

        service.RegisterCheck(CommandCheck(GitOrigin, "Connected to GitHub", true,
            "git remote get-url origin", "The origin remote exists.",
            [
                new("Create GitHub repository", DevCheckFixKind.OpenUrl, "https://github.com/new"),
                new("Enter repository address", DevCheckFixKind.EnterProjectVariable, "github_repository"),
                new("Connect and push", DevCheckFixKind.RunCommand,
                    "git remote add origin \"{var.github_repository}\" && git branch -M main && git push -u origin main"),
                Recheck()
            ]));

        service.RegisterCheck(CommandCheck(GitPushAccess, "Can push to GitHub", true,
            "git push --dry-run", "GitHub push access is working.",
            [new("Open Git push window", DevCheckFixKind.OpenCommandWindow, "git push"), Recheck()]));

        service.RegisterCheck(CommandCheck(VercelInstalled, "Vercel CLI installed", false,
            "vercel --version", "Vercel CLI is installed.",
            [new("Install Vercel", DevCheckFixKind.RunCommand, "npm install -g vercel"), Recheck()]));

        service.RegisterCheck(CommandCheck(VercelLoggedIn, "Logged in to Vercel", false,
            "vercel whoami", "Vercel CLI is logged in.",
            [new("Log in", DevCheckFixKind.OpenCommandWindow, "vercel login"), Recheck()]));

        service.RegisterCheck(new(VercelLinked, "Folder linked to Vercel", true,
            (context, _) => Task.FromResult(
                File.Exists(Path.Combine(context.ProjectFolder, ".vercel", "project.json"))
                    ? new DevCheckResult(DevCheckStatus.Passed, "The folder is linked to a Vercel project.")
                    : new DevCheckResult(DevCheckStatus.Failed,
                        "The folder is not linked to a Vercel project.",
                        FixActions:
                        [new("Link project", DevCheckFixKind.OpenCommandWindow, "vercel link"), Recheck()]))));

        service.RegisterCheck(new(VercelGitConnected, "Vercel deploys on push", true,
            async (context, cancellationToken) =>
            {
                string settingsUrl = await FindVercelGitSettingsUrlAsync(context, cancellationToken)
                    ?? "https://vercel.com/dashboard";
                return new DevCheckResult(
                    DevCheckStatus.Unavailable,
                    "Vercel CLI has no reliable non-interactive check for the Git repository connection. Confirm it after connecting the project.",
                    FixActions:
                    [
                        new("Connect", DevCheckFixKind.OpenCommandWindow, "vercel git connect"),
                        new("Open Vercel Git settings", DevCheckFixKind.OpenUrl, settingsUrl),
                        new("Confirm connected", DevCheckFixKind.Confirm),
                        Recheck()
                    ]);
            }));

        service.RegisterCheck(new(SiteUrlKnown, "Site URL known", false,
            (context, _) =>
            {
                string value = context.Variables.TryGetValue("site_url", out string? siteUrl)
                    ? siteUrl.Trim() : "";
                return Task.FromResult(value.Length > 0
                    ? new DevCheckResult(DevCheckStatus.Passed, $"Site URL: {value}")
                    : new DevCheckResult(DevCheckStatus.Failed, "The site URL is not set.",
                        FixActions:
                        [new("Enter site URL", DevCheckFixKind.EnterProjectVariable, "site_url"), Recheck()]));
            }));
    }

    private static DevCheckHandler CommandCheck(
        string kind,
        string displayName,
        bool requiresFolder,
        string command,
        string success,
        IReadOnlyList<DevCheckFixAction> fixes) =>
        new(kind, displayName, requiresFolder, async (context, cancellationToken) =>
        {
            string folder = requiresFolder ? context.ProjectFolder : Environment.CurrentDirectory;
            var process = await RunCommandAsync(folder, command, cancellationToken);
            return new(
                process.ExitCode == 0 ? DevCheckStatus.Passed :
                    process.Started ? DevCheckStatus.Failed : DevCheckStatus.Unavailable,
                process.ExitCode == 0 ? success : process.Error,
                process.Output,
                FixActions: process.ExitCode == 0 ? [] : fixes);
        });

    private static DevCheckFixAction Recheck() => new("Re-check", DevCheckFixKind.Recheck);

    private static async Task<string?> FindVercelGitSettingsUrlAsync(
        DevCheckContext context, CancellationToken cancellationToken)
    {
        try
        {
            string projectJson = Path.Combine(context.ProjectFolder, ".vercel", "project.json");
            if (!File.Exists(projectJson)) return null;
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(projectJson, cancellationToken));
            if (!document.RootElement.TryGetProperty("projectName", out var projectNameProperty)) return null;
            string projectName = projectNameProperty.GetString() ?? "";
            if (projectName.Length == 0) return null;
            var whoAmI = await RunCommandAsync(context.ProjectFolder, "vercel whoami", cancellationToken);
            if (whoAmI.ExitCode != 0) return null;
            string owner = whoAmI.Output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault()?.Trim() ?? "";
            if (owner.Length == 0) return null;
            return $"https://vercel.com/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(projectName)}/settings/git";
        }
        catch
        {
            return null;
        }
    }

    private sealed record CommandResult(bool Started, int ExitCode, string Output, string Error);

    private static async Task<CommandResult> RunCommandAsync(
        string folder, string command, CancellationToken cancellationToken)
    {
#if WINDOWS
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /s /c {command}",
                WorkingDirectory = folder,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process == null) return new(false, -1, "", "Process.Start returned no process.");
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            string output = (await outputTask).ReplaceLineEndings("\n").Trim();
            string error = (await errorTask).ReplaceLineEndings("\n").Trim();
            string combined = string.Join("\n", new[] { output, error }
                .Where(value => value.Length > 0));
            return new(true, process.ExitCode, combined,
                process.ExitCode == 0 ? "" :
                error.Length > 0 ? error : $"Command exited with code {process.ExitCode}.");
        }
        catch (Exception ex)
        {
            return new(false, -1, "", ex.Message);
        }
#else
        await Task.CompletedTask;
        return new(false, -1, "", "Local checks are not available on this platform.");
#endif
    }
}
