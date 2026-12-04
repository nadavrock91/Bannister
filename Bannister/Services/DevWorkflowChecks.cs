using System.Diagnostics;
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
        service.RegisterCheck(new(GitUpToDate, "Git up to date",
            "Checks that the selected folder's Git branch is not behind its remote.", true,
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

        service.RegisterCheck(CommandCheck(NodeInstalled, "Node.js installed",
            "Checks that Node.js is installed on this computer.", false,
            "node --version", "Node.js is installed.",
            [new("Open Node.js website", DevCheckFixKind.OpenUrl, "https://nodejs.org/"), Recheck()]));

        service.RegisterCheck(CommandCheck(GitConfigured, "Git installed and configured",
            "Checks that Git is installed and has a global commit name and email.", false,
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

        service.RegisterCheck(CommandCheck(CodexInstalled, "Codex CLI installed",
            "Checks that the Codex command-line tool is installed on this computer.", false,
            "codex --version", "Codex CLI is installed.",
            [new("Install Codex CLI", DevCheckFixKind.RunCommand, "npm install -g @openai/codex"), Recheck()]));

        service.RegisterCheck(new(ProjectFolder, "Project folder set and exists",
            "Checks that this project has a folder selected on this computer and that it exists.", false,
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

        service.RegisterCheck(CommandCheck(GitRepository, "Folder is a Git repository",
            "Checks that the selected project folder is a Git repository.", true,
            "git rev-parse --is-inside-work-tree", "The folder is a Git repository.",
            [new("Initialize repository", DevCheckFixKind.RunCommand,
                "git init && git add . && git commit --allow-empty -m \"initial commit\"",
                "Initialize Git, stage all files, and create the initial commit?"), Recheck()]));

        service.RegisterCheck(CommandCheck(GitOrigin, "Connected to GitHub",
            "Checks that the Git repository has an origin remote.", true,
            "git remote get-url origin", "The origin remote exists.",
            [
                new("Create GitHub repository", DevCheckFixKind.OpenUrl, "https://github.com/new"),
                new("Enter repository address", DevCheckFixKind.EnterProjectVariable, "github_repository"),
                new("Connect and push", DevCheckFixKind.RunCommand,
                    "git remote add origin \"{var.github_repository}\" && git branch -M main && git push -u origin main"),
                Recheck()
            ]));

        service.RegisterCheck(CommandCheck(GitPushAccess, "Can push to GitHub",
            "Checks that Git can push this repository to its remote without sending changes.", true,
            "git push --dry-run", "GitHub push access is working.",
            [new("Open Git push window", DevCheckFixKind.OpenCommandWindow, "git push"), Recheck()]));

        service.RegisterCheck(CommandCheck(VercelInstalled, "Vercel CLI installed",
            "Checks that Vercel's command-line tool is installed on this computer.", false,
            "vercel --version", "Vercel CLI is installed.",
            [new("Install Vercel", DevCheckFixKind.RunCommand, "npm install -g vercel"), Recheck()]));

        service.RegisterCheck(CommandCheck(VercelLoggedIn, "Logged in to Vercel",
            "Checks that Vercel's command-line tool is logged in on this computer.", false,
            "vercel whoami", "Vercel CLI is logged in.",
            [new("Log in", DevCheckFixKind.OpenCommandWindow, "vercel login"), Recheck()]));

        service.RegisterCheck(new(VercelLinked, "Folder linked to Vercel",
            "Checks that this folder is linked to the intended Vercel project.", true,
            async (context, cancellationToken) =>
            {
                var link = await VercelProjectLinkReader.ReadAsync(
                    context.ProjectFolder, cancellationToken);
                return link != null
                    ? new DevCheckResult(DevCheckStatus.Passed,
                        $"The folder is linked to Vercel project '{link.ProjectName}'.")
                    : new DevCheckResult(DevCheckStatus.Failed,
                        "The folder is not linked to a Vercel project.",
                        FixActions:
                        [new("Link project", DevCheckFixKind.OpenCommandWindow, "vercel link"), Recheck()]);
            }));

        service.RegisterCheck(new(VercelGitConnected, "Vercel deploys on push",
            "Checks that the Vercel project is connected to Git so pushes trigger deployments.", true,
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

        service.RegisterCheck(new(SiteUrlKnown, "Site URL known",
            "Checks that the project's live website address is saved for later workflow steps.", false,
            async (context, cancellationToken) =>
            {
                string value = context.Variables.TryGetValue("site_url", out string? siteUrl)
                    ? siteUrl.Trim() : "";
                if (value.Length > 0)
                    return new DevCheckResult(DevCheckStatus.Passed, $"Site URL: {value}");
                var link = await VercelProjectLinkReader.ReadAsync(
                    context.ProjectFolder, cancellationToken);
                string productionUrl = link?.ProductionUrl ?? "";
                if (!string.IsNullOrWhiteSpace(productionUrl))
                    return new DevCheckResult(
                        DevCheckStatus.Passed,
                        $"Site URL: {productionUrl}",
                        ValuesToSave: new Dictionary<string, string>
                        {
                            ["site_url"] = productionUrl
                        });
                return new DevCheckResult(DevCheckStatus.Failed, "The site URL is not set.",
                    FixActions:
                    [new("Enter site URL", DevCheckFixKind.EnterProjectVariable, "site_url"), Recheck()]);
            }));
    }

    private static DevCheckHandler CommandCheck(
        string kind,
        string displayName,
        string description,
        bool requiresFolder,
        string command,
        string success,
        IReadOnlyList<DevCheckFixAction> fixes) =>
        new(kind, displayName, description, requiresFolder, async (context, cancellationToken) =>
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
            var link = await VercelProjectLinkReader.ReadAsync(
                context.ProjectFolder, cancellationToken);
            if (link == null || link.ProjectName.Length == 0) return null;
            var whoAmI = await RunCommandAsync(context.ProjectFolder, "vercel whoami", cancellationToken);
            if (whoAmI.ExitCode != 0) return null;
            string owner = whoAmI.Output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault()?.Trim() ?? "";
            if (owner.Length == 0) return null;
            return $"https://vercel.com/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(link.ProjectName)}/settings/git";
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
