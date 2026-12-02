using System.Text.Json;
using Bannister.Models;
using Bannister.Views;

namespace Bannister.Services;

internal static partial class WebsiteWorkflowProvider
{
    private sealed record Pick(string Category, string Body)
    {
        public string Title => Body.Split('\n')[0].Trim();
    }

    private static void RegisterTaskActions(DevWorkflowService service, Func<WebsiteProjectService> websites, Func<OwnerModeService> owner)
    {
        void Action(string name, bool paste, string[] inputs, string[] outputs,
            Func<WebsiteProject, IReadOnlyDictionary<string,string>, string, Dictionary<string,string>> prepare,
            Action<WebsiteProject,IReadOnlyDictionary<string,string>>? apply = null)
        {
            service.Register(new DevRunHandler("Website Builder", name, name, paste, inputs, outputs,
                async (run, values, text) => {
                    if (name is ("Import stuck analysis" or "Record commit statement") && !await owner().IsUnlockedAsync())
                        throw new InvalidOperationException("Unlock owner mode first.");
                    return prepare(await SiteAsync(websites(), run), values, text.ReplaceLineEndings("\n"));
                })
            {
                UseAlternateNext = name == "Clean plan" ? values => values["cleanup"] == "EMPTY" : null,
                ApplyApproved = apply == null ? null : (db, run, values) =>
                    websites().ApplyRunChange(db, run, site => apply(site, values))
            });
        }
        Action("Save QA report", true, [], ["report"], (_,_,text) => {
            var report = Required(text);
            if (ParseQAReport(report).Count == 0 && !System.Text.RegularExpressions.Regex.IsMatch(report,
                @"qaReport\.Working\[\d+\]\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new FormatException("Expected qaReport assignments.");
            return new() { ["report"] = report };
        }, (site,v) => { site.LatestQAReport = v["report"]; site.LatestQAReportCapturedAt = DateTime.UtcNow; });
        service.Register(new DevRunHandler("Website Builder","Investigate stuck","Investigate stuck",false,[],["prompt"],
            (_,_,_) => throw new InvalidOperationException("Workflow window required."))
        {
            Interactive = async (page,run,_) => {
                var site = await SiteAsync(websites(),run);
                var symptom = Required(await EditReleaseTextAsync(page,"Describe the stuck symptom","") ?? throw new OperationCanceledException());
                var paths = await EditReleaseTextAsync(page,"Related paths (optional)","") ?? throw new OperationCanceledException();
                var key = $"website_builder_investigation_prompt_{run.Username}";
                var original = await SecureStorage.GetAsync(key) ?? DefaultInvestigationPrompt;
                var template = await EditReleaseTextAsync(page,"Investigation template",original) ?? throw new OperationCanceledException();
                if (template != original) await SecureStorage.SetAsync(key,template);
                return new() { ["prompt"] = template.Replace("{SYMPTOM_DESCRIPTION}",symptom).Replace("{RELATED_PATHS}",
                    paths.Length == 0 ? "(none provided)" : paths) + BuildConstraintsBlock(site) };
            }
        });
        Action("Manual task", true, [], ["prompt","credit"], (site, _, text) =>
            new() { ["prompt"] = BuildManualPrompt(site, Required(text)), ["credit"] = "1", ["picks"] = "" });
        Action("Single task", false, [], ["prompt","credit"], (site,_,_) =>
            new() { ["prompt"] = BuildNextTaskPrompt(site) + BuildConstraintsBlock(site), ["credit"] = "1", ["picks"] = "" });
        Action("Import plan", true, [], ["title","prompt"], (_, _, text) =>
        {
            var plan = ImportPlan(text);
            return new() { ["title"] = plan.Title, ["prompt"] = plan.Prompt };
        });
        Action("Clean plan", true, ["title","prompt"], ["title","prompt","cleanup"], (_, values, text) =>
        {
            var plan = CleanPlan(text, values["title"], values["prompt"]);
            return new() { ["title"] = plan.Title, ["prompt"] = plan.Prompt, ["cleanup"] = plan.Command };
        });
        Action("Record commit statement", true, [], ["statement"], (_, _, text) =>
            new() { ["statement"] = Required(text).Replace('\n',' ') },
            (site, v) => WebsiteProjectService.RecordStatement(site, v["statement"]));
        Action("Import stuck analysis", true, [], ["analysis"], (_, _, text) =>
            new() { ["analysis"] = ParseStuckAnalysis(text) }, (site,v) => WebsiteProjectService.SetAnalysis(site,v["analysis"]));
        Action("Save focus progress", true, [], ["progress"], (site, _, text) =>
            new() { ["progress"] = Required(text), ["focus"] = Required(site.ActiveMissingTitle) },
            (site,v) => { CheckFocus(site,v); WebsiteProjectService.SetFocusProgress(site,v["progress"]); });
        Action("Abandon focus", false, [], ["focus"], (site, _, _) =>
            new() { ["focus"] = Required(site.ActiveMissingTitle) },
            (site,v) => { CheckFocus(site,v); WebsiteProjectService.ClearFocus(site); });
        static HashSet<string> Blocked(WebsiteProject site) => JsonSerializer.Deserialize<List<string>>(
            string.IsNullOrWhiteSpace(site.BlockedQAItemsJson) ? "[]" : site.BlockedQAItemsJson)!.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Action("Focused arc", false, [], ["prompt","credit","picks"], (site, _, _) =>
        {
            var title = Required(site.ActiveMissingTitle);
            var blocked = Blocked(site);
            if (blocked.Contains(title)) throw new InvalidOperationException("Focus item is blocked.");
            return new() { ["prompt"] = BuildFocusedArcPrompt(site,FocusProgressContext(site,blocked)),
                ["credit"] = "1", ["picks"] = JsonSerializer.Serialize(new[] { new { Category = "MISSING", Title = title, Body = site.ActiveMissingDetail } }) };
        });
        Action("Cleanup prompt",false,["title","prompt"],["promptForCleanup"],(site,v,_) =>
            new() { ["promptForCleanup"] = BuildCleanupPrompt(site,v["title"],v["prompt"],Blocked(site)) });
        Action("Verify output prompt",true,["title","prompt"],["verificationPrompt"],(site,v,text) =>
        {
            site.PendingTaskTitle = v["title"]; site.PendingCodexPrompt = v["prompt"];
            site.PendingPickedItemsJson = v.GetValueOrDefault("picks") ?? "";
            return new() { ["verificationPrompt"] = BuildVerificationPrompt(site,Required(text)) };
        });
        Action("Choose branch",false,[],["choice"],(_,_,_) => new() { ["choice"] = "Approve for Yes, reject for No." });
        Action("Focus QA", false, [], ["prompt"], (site, _, _) =>
            new() { ["prompt"] = BuildMissingProgressPrompt(site) });
        Action("Finish focus", false, [], ["focus"], (site,_,_) => new() { ["focus"] = Required(site.ActiveMissingTitle) },
            (site,v) => { CheckFocus(site,v); FinishFocus(site); });
        service.Register(new DevRunHandler("Website Builder","Apply verification","Apply verification",false,
            ["title","verificationText"], ["historyEntry","verificationItems","decisions"], (_,_,_) => throw new InvalidOperationException("Window required."))
        {
            Interactive = async (page,run,v) => await PrepareVerificationAsync(page,websites(),await SiteAsync(websites(),run),v["title"],v["verificationText"]),
            ApplyApproved = (db,run,v) => websites().ApplyRunChange(db,run,site => ApplyVerification(site,v))
        });
        foreach (var name in new[] { "Pick QA items", "Sample QA items", "Start focus" })
        {
            service.Register(new DevRunHandler("Website Builder", name, name, false, [], [],
                (_,_,_) => throw new InvalidOperationException("Workflow window required."))
            {
                Interactive = async (page, run, _) =>
                {
                    var sites = websites();
                    var site = await SiteAsync(sites,run);
                    var checkpoints = JsonSerializer.Deserialize<Dictionary<string,string>>(run.CheckpointsJson ?? "{}")!;
                    string key = $"qa-selection/{run.CurrentStepId}";
                    if (name != "Start focus" && checkpoints.TryGetValue(key,out var saved))
                        return JsonSerializer.Deserialize<Dictionary<string,string>>(saved)!;
                    var blocked = await sites.GetBlockedQAItemsAsync(site.Id);
                    var pool = ParseQAReport(site.LatestQAReport ?? "").Where(i => !blocked.Contains(i.Body.Split('\n')[0].Trim())).ToList();
                    if (name == "Start focus")
                    {
                        if (!string.IsNullOrEmpty(site.ActiveMissingTitle)) throw new InvalidOperationException("A feature is already in focus.");
                        pool.RemoveAll(i => i.Category != "MISSING");
                    }
                    if (pool.Count == 0 && name != "Pick QA items") throw new InvalidOperationException("No eligible QA items.");
                    var picks = name switch {
                        "Pick QA items" => await ReviewQAPicksAsync(page,site.LatestQAReport ?? "") ?? throw new OperationCanceledException(),
                        "Sample QA items" => PickFive(pool),
                        _ => await ChooseItemsAsync(page,pool,true)
                    };
                    if (name == "Start focus") return new() { ["focus"] = picks[0].Body.Split('\n')[0].Trim(), ["detail"] = picks[0].Body };
                    string credit = await SecureStorage.GetAsync($"website_builder_batch_size_{run.Username}") ?? "5";
                    var result = new Dictionary<string,string> { ["credit"] = credit is "3" or "7" or "10" ? credit : "5",
                        ["picks"] = JsonSerializer.Serialize(picks.Select(p => new Pick(p.Category,p.Body))),
                        ["prompt"] = AssembleArcPromptWithPicks(picks,BuildConstraintsBlock(site)) };
                    checkpoints[key] = JsonSerializer.Serialize(result);
                    run.CheckpointsJson = JsonSerializer.Serialize(checkpoints);
                    await service.SaveRunAsync(run);
                    return result;
                },
                ApplyApproved = name != "Start focus" ? null : (db,run,v) => websites().ApplyRunChange(db,run,site =>
                {
                    if (!string.IsNullOrEmpty(site.ActiveMissingTitle)) throw new InvalidOperationException("Focus changed.");
                    WebsiteProjectService.SetFocus(site,v["focus"],v["detail"]);
                })
            });
        }
    }

    private static async Task<WebsiteProject> SiteAsync(WebsiteProjectService sites, DevWorkflowRun run)
    {
        if (sites.IsReadOnly || run.HostKey != "Website Builder" || !int.TryParse(run.HostRecordId,out int id))
            throw new InvalidOperationException("A writable website run is required.");
        var site = await sites.GetByIdAsync(id);
        if (site == null || site.Username != run.Username || site.DevProjectId != run.ProjectId)
            throw new InvalidOperationException("Website project link changed.");
        return site;
    }
    internal static string FocusProgressContext(WebsiteProject project, HashSet<string> blocked)
    {
        string progressQA = !string.IsNullOrWhiteSpace(project.ActiveMissingQAReport)
            ? project.ActiveMissingQAReport
            : "(No progress QA yet — this is the first task.)";

        // Strip blocked items from progress QA so the LLM never generates plans for them
        if (progressQA != "(No progress QA yet — this is the first task.)")
        {
                if (blocked.Count > 0)
                {
                    var parsed = ParseQAReport(progressQA);
                    var filtered = parsed.Where(item =>
                    {
                        var firstLine = item.Body.Split('\n')[0].Trim();
                        return !blocked.Contains(firstLine);
                    }).ToList();

                    if (filtered.Count < parsed.Count)
                    {
                        var sb = new System.Text.StringBuilder();
                        int idx = 0;
                        var grouped = filtered.GroupBy(r => r.Category)
                            .OrderBy(g => g.Key switch { "BROKEN" => 0, "ROUGH" => 1, "MISSING" => 2, _ => 3 });
                        foreach (var group in grouped)
                        {
                            foreach (var item in group)
                            {
                                string title = item.Body.Split('\n')[0].Trim();
                                sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Title = \"{EscapeQAString(title)}\";");
                                var detail = string.Join("\n", item.Body.Split('\n').Skip(1)).Trim();
                                if (!string.IsNullOrWhiteSpace(detail))
                                {
                                    detail = detail.Replace("Steps to reproduce: ", "").Trim();
                                    sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Detail = \"{EscapeQAString(detail)}\";");
                                }
                                idx++;
                            }
                        }
                        progressQA = sb.ToString();
                    }
                }
        }
        return progressQA;
    }
    internal static (string Title,string Prompt,bool Batch) ImportPlan(string text)
    {
        text = text.ReplaceLineEndings("\n");
        if (ParseBatchTaskResponse(text) is {} arc) return (arc.ArcTitle,arc.CodexPrompt,true);
        if (ParseLlmTaskResponse(text) is {} task) return (task.TaskTitle,task.CodexPrompt,false);
        throw new FormatException("Expected a task or arc title and CODEX PROMPT.");
    }
    internal static (string Title,string Prompt,string Command) CleanPlan(string text,string title,string prompt)
    {
        text = text.ReplaceLineEndings("\n").Trim();
        if (text.Equals("SKIP",StringComparison.OrdinalIgnoreCase)) return (title,prompt,"SKIP");
        if (text.Equals("EMPTY",StringComparison.OrdinalIgnoreCase)) return ("","","EMPTY");
        var arc = ParseBatchTaskResponse(text) ?? throw new FormatException("Expected ARC TITLE and CODEX PROMPT.");
        return (arc.ArcTitle,arc.CodexPrompt,"Updated");
    }
    private static string Required(string text) => !string.IsNullOrWhiteSpace(text) ? text.Trim() : throw new FormatException("A value is required.");
    internal static async Task<List<(string Category,string Body)>?> ReviewQAPicksAsync(ModeThemedPage page,string report)
    {
        var result = new TaskCompletionSource<List<(string,string)>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = (new Editor { Text = report, AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(Editor.TextColorProperty,ThemeKey.CardText1);
        var preview = (new Label { LineBreakMode = LineBreakMode.WordWrap }).ThemeColor(Label.TextColorProperty,ThemeKey.CardText1);
        var body = new VerticalStackLayout { Children = { editor,preview } };
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        ViewportPopupHandle? popup = null;
        List<(string Category,string Body)> picks = new();
        void Sample()
        {
            picks = PickFive(ParseQAReport((editor.Text ?? "").ReplaceLineEndings("\n")));
            preview.Text = picks.Count == 0 ? "No actionable items found." :
                string.Join("\n\n", picks.Select(p => $"[{p.Category}] {p.Body}"));
        }
        Sample();
        editor.TextChanged += (_,_) => { picks.Clear(); preview.Text = "Parse and pick to review the edited report."; };
        foreach (var label in new[] { "Parse and re-pick","Use picks","Cancel" })
        {
            var button = (new Button { Text = label }).ThemeColor(Button.BackgroundColorProperty,ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(Button.TextColorProperty,ThemeKey.ButtonPrimaryText);
            button.Clicked += (_,_) =>
            {
                if (label == "Parse and re-pick") { Sample(); return; }
                if (label == "Use picks" && picks.Count == 0) return;
                popup?.Close(); result.TrySetResult(label == "Cancel" ? null : picks);
            };
            footer.Add(button);
        }
        popup = ViewportPopup.Show(page,body,footer,(new Label { Text = "Pick 5 from QA report" }).ThemeColor(Label.TextColorProperty,ThemeKey.CardText1));
        return await result.Task;
    }
    private static void CheckFocus(WebsiteProject site,IReadOnlyDictionary<string,string> values)
    {
        if (site.ActiveMissingTitle != values["focus"]) throw new InvalidOperationException("Focus changed.");
    }
    private static async Task<List<(string Category,string Body)>> ChooseItemsAsync(ModeThemedPage page,
        List<(string Category,string Body)> pool,bool single)
    {
        var result = new TaskCompletionSource<List<(string,string)>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checks = new List<CheckBox>();
        var body = new VerticalStackLayout();
        var sampled = single ? new() : PickFive(pool);
        foreach (var item in pool)
        {
            var check = new CheckBox { IsChecked = sampled.Contains(item) };
            checks.Add(check);
            if (single) check.CheckedChanged += (_,e) => { if (e.Value) foreach (var other in checks.Where(c => c != check)) other.IsChecked = false; };
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
            row.Add(check); row.Add((new Label { Text = item.Body }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),1);
            body.Add(row);
        }
        var footer = new HorizontalStackLayout();
        ViewportPopupHandle? popup = null;
        foreach (var name in new[] { "Use selection", "Cancel" })
        {
            var button = (new Button { Text = name }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_,_) =>
            {
                var chosen = pool.Where((_,i) => checks[i].IsChecked).ToList();
                if (name != "Cancel" && chosen.Count == 0) return;
                popup?.Close();
                if (name == "Cancel") result.TrySetCanceled(); else result.TrySetResult(chosen);
            };
            footer.Add(button);
        }
        popup = ViewportPopup.Show(page,body,footer,(new Label { Text = single ? "Choose focus" : "Choose QA items" }).ThemeColor(Label.TextColorProperty,ThemeKey.CardText1));
        return await result.Task;
    }
}
