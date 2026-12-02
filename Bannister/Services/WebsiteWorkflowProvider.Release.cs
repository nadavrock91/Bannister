using System.Diagnostics;
using System.Text.Json;
using Bannister.Models;
using Bannister.Views;

namespace Bannister.Services;

internal static partial class WebsiteWorkflowProvider
{
    internal sealed class ReleaseJournal(string? json, Func<string,Task> persist)
    {
        private readonly Dictionary<string,string> entries = JsonSerializer.Deserialize<Dictionary<string,string>>(json ?? "{}")!;
        internal string? Get(string key) => entries.GetValueOrDefault(key);
        internal async Task SetAsync(string key,string value)
        {
            entries[key] = value;
            await persist(JsonSerializer.Serialize(entries));
        }
        internal string Summary => string.Join("\n", new[] { "commitHash", "pushed", "deployment", "legacyRecoveryChoice" }
            .Select(k => $"{k}: {Get(k) ?? "pending"}"));
    }

    private static ReleaseJournal RunJournal(DevWorkflowService dev, DevWorkflowRun run) =>
        new(run.CheckpointsJson, async json => { run.CheckpointsJson = json; await dev.SaveRunAsync(run); });

    internal static async Task CommitPushAsync(WebsiteProject site,string message,ReleaseJournal journal)
    {
        string? choice = journal.Get("legacyRecoveryChoice");
        if (choice == "Retry deploy only" || journal.Get("pushed") != null) return;
        var folder = site.EffectiveFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) throw new DirectoryNotFoundException("Set a valid project folder.");
        async Task<string> Git(params string[] args)
        {
            var result = await DevWorkflowService.RunGitAsync("git",folder,args);
            if (result.ExitCode != 0) throw new InvalidOperationException($"git {args[0]} failed: {result.Error}\n{result.Output}");
            return result.Output.TrimEnd();
        }
        var hash = journal.Get("commitHash");
        if (hash == null)
        {
            if (choice != "Push existing commit")
            {
                if (string.IsNullOrWhiteSpace(message)) throw new InvalidOperationException("Enter a commit message.");
                // A unique local reflog action identifies our commit if the process exits before saving its hash.
                var token = journal.Get("commitIntent");
                if (token == null)
                {
                    token = "bannister-" + Guid.NewGuid().ToString("N");
                    await journal.SetAsync("commitIntent",token);
                }
                var reflog = await DevWorkflowService.RunGitAsync("git",folder,"reflog","-1","--format=%H%x09%gs","HEAD");
                if (reflog.ExitCode == 0 && reflog.Output.Contains("\t"+token+":",StringComparison.Ordinal))
                    hash = reflog.Output.Split('\t')[0];
                else
                {
                    await Git("add",".");
                    var commit = new ProcessStartInfo("git") { WorkingDirectory = folder, UseShellExecute = false,
                        CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                    commit.Environment["GIT_REFLOG_ACTION"] = token;
                    foreach (var arg in new[] { "commit","-m",message.Trim() }) commit.ArgumentList.Add(arg);
                    using var process = Process.Start(commit) ?? throw new InvalidOperationException("Cannot start git.");
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync();
                    var output = await stdout + "\n" + await stderr;
                    if (process.ExitCode != 0) throw new InvalidOperationException("Commit failed: "+output);
                }
            }
            hash ??= await Git("rev-parse","HEAD");
            await journal.SetAsync("commitHash",hash);
        }
        if (await Git("rev-parse","HEAD") != hash) throw new InvalidOperationException("HEAD changed after the saved commit. Check the project folder and branch before pushing.");
        await Git("push");
        await journal.SetAsync("pushed",hash);
    }

    internal static async Task DeployAsync(ModeThemedPage page,WebsiteProjectService sites,WebsiteProject site,ReleaseJournal journal)
    {
        if (journal.Get("deployment") != null) return;
        if (journal.Get("pushed") == null && journal.Get("legacyRecoveryChoice") != "Retry deploy only")
            throw new InvalidOperationException("Push must succeed before deployment.");
        if (string.IsNullOrWhiteSpace(site.DeployCommand))
        {
            await journal.SetAsync("deployment","No deploy command configured");
            return;
        }
        if (!Directory.Exists(site.EffectiveFolder)) throw new DirectoryNotFoundException("Project folder unavailable.");
        using var cancel = new CancellationTokenSource();
        var log = (new Label { LineBreakMode = LineBreakMode.WordWrap }).ThemeColor(Label.TextColorProperty,ThemeKey.CardText1);
        var stop = (new Button { Text = "Cancel deployment" }).ThemeColor(Button.BackgroundColorProperty,ThemeKey.ButtonPrimaryBackground)
            .ThemeColor(Button.TextColorProperty,ThemeKey.ButtonPrimaryText);
        stop.Clicked += (_,_) => cancel.Cancel();
        var popup = ViewportPopup.Show(page,log,stop,(new Label { Text = "Deployment" }).ThemeColor(Label.TextColorProperty,ThemeKey.CardText1));
        var lines = new Queue<string>();
        string? url = null;
        var start = new ProcessStartInfo("cmd.exe") { WorkingDirectory = site.EffectiveFolder, Arguments = "/c "+site.DeployCommand,
            UseShellExecute = false,CreateNoWindow = true,RedirectStandardError = true,RedirectStandardOutput = true };
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start deploy command.");
            using var registration = cancel.Token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
            async Task Drain(StreamReader reader,string prefix)
            {
                while (await reader.ReadLineAsync() is {} line)
                {
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        if (lines.Count == 200) lines.Dequeue();
                        lines.Enqueue(prefix+line);
                        log.Text = string.Join("\n",lines);
                        if (prefix.Length == 0 && line.Trim().StartsWith("https://",StringComparison.OrdinalIgnoreCase) &&
                            !line.Contains(".vercel.app",StringComparison.OrdinalIgnoreCase)) url = line.Trim();
                    });
                }
            }
            await Task.WhenAll(Drain(process.StandardOutput,""),Drain(process.StandardError,"[stderr] "),process.WaitForExitAsync());
            cancel.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException($"Deploy failed (exit {process.ExitCode})\n"+string.Join("\n",lines.TakeLast(20)));
            await journal.SetAsync("deployment",url ?? "Succeeded (exit 0)");
            if (url != null && string.IsNullOrWhiteSpace(site.SiteUrl))
            {
                var current = await sites.GetByIdAsync(site.Id);
                if (current != null && string.IsNullOrWhiteSpace(current.SiteUrl)) { current.SiteUrl = url; await sites.SaveAsync(current); }
            }
        }
        finally { popup.Close(); }
    }

    internal static async Task OpenDeploymentAsync(WebsiteProject site)
    {
        var raw = site.DeploymentUrl?.Trim();
        if (string.IsNullOrEmpty(raw)) throw new InvalidOperationException("Set the deployment URL first.");
        if (!raw.Contains("://")) raw = "https://" + raw;
        if (!Uri.TryCreate(raw,UriKind.Absolute,out var uri) || uri.Scheme is not ("http" or "https"))
            throw new FormatException("Enter an HTTP or HTTPS deployment URL.");
        await Launcher.OpenAsync(uri);
    }

    private static void RegisterRelease(DevWorkflowService dev,Func<WebsiteProjectService> websites,Func<OwnerModeService> owner)
    {
        void Register(string name,string[] inputs,Func<ModeThemedPage,WebsiteProject,ReleaseJournal,IReadOnlyDictionary<string,string>,Task<Dictionary<string,string>>> execute)
        {
            dev.Register(new DevRunHandler("Website Builder", name,name,false,inputs,[],(_,_,_) => throw new InvalidOperationException("Window required."))
            {
                Interactive = async (page,run,values) =>
                {
                    if (!await owner().IsUnlockedAsync()) throw new InvalidOperationException("Unlock owner mode first.");
                    var site = await SiteAsync(websites(),run);
                    var journal = RunJournal(dev,run);
                    return await execute(page,site,journal,values);
                },
                UseAlternateNext = values => values.ContainsKey("deployError") || values.GetValueOrDefault("deploymentDecision") == "Rejected"
                ,ApplyApproved = name != "Verify deployment" ? null : (db,run,v) =>
                {
                    var entries = JsonSerializer.Deserialize<Dictionary<string,string>>(run.CheckpointsJson ?? "{}")!;
                    if (v["deploymentDecision"] == "Rejected")
                    {
                        entries["lastRejectedRelease"] = string.Join("\n",new[] { entries.GetValueOrDefault("commitHash"),
                            entries.GetValueOrDefault("pushed"), entries.GetValueOrDefault("deployment") });
                        foreach (var key in new[] { "commitHash","commitIntent","pushed","deployment","legacyRecoveryChoice" }) entries.Remove(key);
                    }
                    entries["deploymentDecision"] = v["deploymentDecision"];
                    run.CheckpointsJson = JsonSerializer.Serialize(entries);
                }
            });
        }
        foreach (var name in new[] { "Commit and push","Recover legacy commit","Deploy" })
            Register(name,[],async (page,site,journal,values) =>
            {
                var message = values.GetValueOrDefault("commit") ?? site.PendingCommitMessage;
                if (name == "Recover legacy commit" && journal.Get("recoveryResult") == null && journal.Get("legacyRecoveryChoice") == null)
                    await journal.SetAsync("legacyRecoveryChoice",await ChooseRecoveryAsync(page,site.EffectiveFolder));
                if (name != "Deploy")
                {
                    if (journal.Get("commitHash") == null && journal.Get("legacyRecoveryChoice") is not ("Retry deploy only" or "Push existing commit"))
                        message = await EditReleaseTextAsync(page,"Commit message",message) ?? throw new OperationCanceledException();
                    await CommitPushAsync(site,message,journal);
                }
                if (name != "Commit and push")
                {
                    try { await DeployAsync(page,websites(),site,journal); }
                    catch (Exception ex) when (name == "Deploy" && journal.Get("deployment") == null)
                    {
                        site.PendingTaskTitle = values.GetValueOrDefault("title") ?? site.PendingTaskTitle;
                        return new() { ["deployError"] = ex.Message, ["diagnosisPrompt"] = BuildDeployErrorPrompt(site,ex.Message) };
                    }
                }
                if (name == "Recover legacy commit") await journal.SetAsync("recoveryResult",journal.Summary);
                return new() { ["releaseStatus"] = journal.Summary };
            });
        Register("Verify deployment",[],async (page,site,journal,_) =>
        {
            if (journal.Get("deployment") == null) throw new InvalidOperationException("Deployment has not succeeded.");
            while (true)
            {
                var answer = await DecideAsync(page,journal.Summary+"\n"+site.DeploymentUrl,"Open URL","Edit URL","Accept","Reject");
                if (answer == "Open URL") await OpenDeploymentAsync(site);
                else if (answer == "Edit URL") await EditReleaseUrlAsync(page,websites(),site);
                else return new() { ["deploymentDecision"] = answer == "Accept" ? "Accepted" : "Rejected" };
            }
        });
        dev.Register(new("Website Builder","Complete website task","Complete website task",false,["title","credit"],["title","credit"],
            async (run,v,_) => {
                if (!await owner().IsUnlockedAsync()) throw new InvalidOperationException("Unlock owner mode first.");
                await SiteAsync(websites(),run);
                if (v.GetValueOrDefault("deploymentDecision") != "Accepted") throw new InvalidOperationException("Accept deployment first.");
                if (!int.TryParse(v["credit"],out int credit) || credit < 1) throw new FormatException("Invalid task credit.");
                return new() { ["title"] = v["title"], ["credit"] = credit.ToString() };
            })
        {
            ApplyApproved = (db,run,v) =>
            {
                var saved = db.Get<DevWorkflowRun>(run.Id);
                var entries = JsonSerializer.Deserialize<Dictionary<string,string>>(saved.CheckpointsJson ?? "{}")!;
                if (entries.ContainsKey("websiteCompletion")) return;
                if (entries.GetValueOrDefault("deploymentDecision") != "Accepted" || !entries.ContainsKey("deployment"))
                    throw new InvalidOperationException("This release needs an accepted deployment.");
                websites().ApplyRunChange(db,run,site => WebsiteProjectService.ApplyCompletion(site,v["title"],int.Parse(v["credit"])));
                entries["websiteCompletion"] = DateTime.UtcNow.ToString("O");
                run.CheckpointsJson = JsonSerializer.Serialize(entries);
            }
        });
    }

    internal static async Task EditReleaseUrlAsync(ModeThemedPage page,WebsiteProjectService sites,WebsiteProject site)
    {
        var url = await EditReleaseTextAsync(page,"Deployment URL",site.DeploymentUrl);
        if (url == null) return;
        await sites.SetDeploymentUrlAsync(site.Id,url);
        site.DeploymentUrl = url;
    }

    private static async Task<string?> EditReleaseTextAsync(ModeThemedPage page,string title,string? initial)
    {
        var entry = (new Editor { Text = initial, AutoSize = EditorAutoSizeOption.TextChanges }).ThemeColor(Editor.TextColorProperty,ThemeKey.CardText1);
        var buttons = new HorizontalStackLayout();
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        foreach (var name in new[] { "Save","Cancel" })
        {
            var button = (new Button { Text = name }).ThemeColor(Button.BackgroundColorProperty,ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(Button.TextColorProperty,ThemeKey.ButtonPrimaryText);
            button.Clicked += (_,_) => { popup?.Close(); result.TrySetResult(name == "Save"); };
            buttons.Add(button);
        }
        popup = ViewportPopup.Show(page,entry,buttons,(new Label { Text = title }).ThemeColor(Label.TextColorProperty,ThemeKey.CardText1));
        return await result.Task ? (entry.Text ?? "").ReplaceLineEndings("\n").Trim() : null;
    }
}
