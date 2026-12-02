using System.Text;
using System.Text.RegularExpressions;
using Bannister.Models;
using Bannister.Views;
using System.Text.Json;

namespace Bannister.Services;

internal static class WebsiteWorkflowProvider
{
    public static void Register(DevWorkflowService service, Func<WebsiteProjectService> websites)
    {
        void Parser(string name, string[] outputs, Func<string, Dictionary<string,string>> parse) =>
            service.Register(new("Website Builder", name, name, true, [], outputs,
                (_, _, text) => Task.FromResult(parse(text.ReplaceLineEndings("\n")))));
        Parser("Single task plan", ["title", "prompt"], text =>
        {
            var parsed = ParseLlmTaskResponse(text) ?? throw new FormatException("Expected NEXT TASK: and CODEX PROMPT:.");
            return new() { ["title"] = parsed.TaskTitle, ["prompt"] = parsed.CodexPrompt };
        });
        Parser("Arc plan", ["title", "prompt"], text =>
        {
            var parsed = ParseBatchTaskResponse(text) ?? throw new FormatException("Expected ARC TITLE: and CODEX PROMPT:.");
            return new() { ["title"] = parsed.ArcTitle, ["prompt"] = parsed.CodexPrompt };
        });
        Parser("Commit message", ["commit"], text => new() { ["commit"] = ParseCodexCommitMessage(text)
            ?? throw new FormatException("Expected COMMIT MESSAGE:.") });
        void Prompt(string name, Func<WebsiteProject,string> build) =>
            service.Register(new("Website Builder", name, name, false, [], ["prompt"], async (run, _, _) =>
            {
                if (run.HostKey != "Website Builder" || !int.TryParse(run.HostRecordId, out int id))
                    throw new InvalidOperationException("Open this workflow from Website Builder.");
                var site = await websites().GetByIdAsync(id);
                if (site == null || site.Username != run.Username || site.DevProjectId != run.ProjectId)
                    throw new InvalidOperationException("Website project link changed.");
                return new() { ["prompt"] = build(site) };
            }));
        Prompt("Update summary", _ => UpdateSummaryPrompt);
        Prompt("Vision refinement", site => string.Format(VisionRefinementPromptTemplate, site.Title, site.VisionRaw));
        Prompt("QA exploration", site => BuildQAExplorationPrompt(site) + BuildConstraintsBlock(site));
        Prompt("Next single task", site => BuildNextTaskPrompt(site) + BuildConstraintsBlock(site));
        service.Register(new DevRunHandler("Website Builder", "Recover legacy commit", "Recover legacy commit",
            false, [], ["recoveryChoice"], (_, _, _) => throw new InvalidOperationException("Window required."))
        {
            Interactive = async (page, run, _) =>
            {
                var sites = websites();
                if (sites.IsReadOnly || run.HostKey != "Website Builder" || !int.TryParse(run.HostRecordId, out int id))
                    throw new InvalidOperationException("Open a writable website workflow.");
                var site = await sites.GetByIdAsync(id);
                if (site == null || site.Username != run.Username || site.DevProjectId != run.ProjectId)
                    throw new InvalidOperationException("Website project link changed.");
                var checkpoints = JsonSerializer.Deserialize<Dictionary<string,string>>(run.CheckpointsJson ?? "{}")!;
                if (!checkpoints.TryGetValue("legacyRecoveryChoice", out var choice))
                {
                    choice = await ChooseRecoveryAsync(page, site.EffectiveFolder);
                    checkpoints["legacyRecoveryChoice"] = choice;
                    run.CheckpointsJson = JsonSerializer.Serialize(checkpoints);
                    await service.SaveRunAsync(run);
                }
                return new() { ["recoveryChoice"] = choice };
            }
        });
    }

    private static async Task<string> ChooseRecoveryAsync(ModeThemedPage page, string folder)
    {
        async Task<string?> Read(params string[] args)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
            var result = await DevWorkflowService.RunGitAsync("git", folder, args);
            return result.ExitCode == 0 ? result.Output.TrimEnd() : null;
        }
        var branch = await Read("branch", "--show-current");
        var head = await Read("log", "-1", "--format=%H%n%B");
        var counts = (await Read("rev-list", "--left-right", "--count", "HEAD...@{upstream}"))?.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var status = await Read("status", "--porcelain", "--untracked-files=normal");
        var changed = status == null ? "Unknown" : status.Length == 0 ? "No" : "Yes";
        var upstream = counts?.Length == 2 ? $"Ahead {counts[0]}, behind {counts[1]}" : "Unavailable";
        var content = (new Label { Text = $"Branch: {branch ?? "Unavailable"}\nHEAD: {head ?? "Unavailable"}\n" +
            $"Tracking branch: {upstream}\nUncommitted changes: {changed}", LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void Add(string title, bool enabled)
        {
            var button = (new Button { Text = title, IsEnabled = enabled })
                .ThemeColor(Button.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(title); };
            footer.Children.Add(button);
        }
        Add("Commit & push", !string.IsNullOrEmpty(status));
        Add("Push existing commit", counts?.Length == 2 && int.TryParse(counts[0], out int ahead) && ahead > 0);
        Add("Retry deploy only", true);
        popup = ViewportPopup.Show(page, content, footer, (new Label { Text = "Recover pending commit" })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        return await completion.Task;
    }

    internal const string UpdateSummaryPrompt = "You are reviewing a website-in-progress to produce a summary that will give context to a fresh LLM chat session later.\n\nRead through the project files in this folder and produce a concise summary covering:\n\n1. WHAT THE SITE IS: one-paragraph description of the project's purpose and target audience based on the code.\n2. CURRENT STATE: what pages, components, and features exist right now.\n3. TECH STACK: framework, key dependencies, styling approach.\n4. STRUCTURE: notable folder organization decisions.\n5. RECENT WORK: from git log if available, what's been changed recently.\n6. WHAT'S MISSING: obvious gaps or unfinished pieces.\n\nKeep the summary to 200-400 words total. Use plain text with clear section headers. Output ONLY the summary text - no preamble, no follow-up offers, just the summary I can copy into a separate tool.";

    internal const string VisionRefinementPromptTemplate = "I'm building a website called {0}. Below is my raw description of what I want this site to be, written informally in my own words. Please rewrite this as a clear concise vision statement suitable for handing to other LLMs as context for development tasks. Keep the spirit of what I said but make it well-structured, complete, and actionable. Cover: target audience, core purpose, key features the site should have, the tone/feel, and what makes it different from alternatives. Output ONLY the rewritten vision text - no preamble, no follow-up offers.\n\nMY RAW DESCRIPTION:\n{1}";

    internal const string DefaultInvestigationPrompt = """
INVESTIGATION TASK — no code changes, no builds, no git. Read-only.

Report findings under a REPORT heading. Read the codebase carefully. Do not attempt to fix anything in this pass.

The following symptom has recurred multiple times across previous fix attempts:

{SYMPTOM_DESCRIPTION}

Related files/code paths (if the user has surfaced any):
{RELATED_PATHS}

Your task:

1. Locate the code paths involved in this symptom. Report file paths, class names, method names, and quote the current implementation.

2. Read prior fix attempts (recent commits or code comments referencing the symptom) and report what was previously tried. This is critical — if the same fix keeps being re-attempted, that pattern is itself evidence of a wrong root-cause hypothesis.

3. Trace the actual data flow: what does the code EXPECT to happen, what could ACTUALLY happen at each step, and where does the assumption break down. Consider:
   - API endpoint responses may differ from documentation.
   - Rate limits, timeouts, or empty responses.
   - Race conditions on client-side hydration.
   - Cached stale data.
   - Silent try/catch swallowing errors.
   - Type coercion issues.
   - Off-by-one on pagination or timestamps.

4. Propose a ROOT-CAUSE hypothesis, not a symptom-level patch. Explain what is fundamentally wrong. If multiple hypotheses fit the evidence, list them ranked by likelihood.

5. Propose a structural fix. Describe what to change and why. Do NOT write the code — this is a diagnosis, not a fix. The user will submit a follow-up fix task based on your findings.

6. If the true root cause is undiagnosable without more evidence, list what evidence would clarify it (specific log lines to add, specific test cases to run, specific API responses to capture).

Report format: numbered sections matching the questions above. Quote code where relevant. At the end, one short paragraph with your best-guess root cause and the single most important next diagnostic or fix step.

Do not modify any files. Do not run builds. Do not run git.
""";

    internal const string DefaultArcFromPicksPrompt = """
You're planning the next arc of work for a website project as a single combined Codex prompt. Below are 5 items picked at random from the latest QA report, spanning BROKEN, ROUGH, and MISSING categories. Bundle them into ONE Codex prompt that describes all 5 tasks' worth of changes as a coherent arc.

Plan the arc so each piece of work builds on the previous where possible. Order the changes so they compound sensibly. Be specific about file paths, function names, and expected behavior for every piece of the arc.

MISSING items must always make progress — never fully defer a MISSING item. If a MISSING item is too large for a single arc, break it into a tractable first step: define the data model, create the UI skeleton, add a placeholder page, build the API route, or scaffold the feature with a clear TODO for the next arc. Explicitly state what this arc accomplishes toward the MISSING item and what remains for future arcs. The goal is incremental progress every time a MISSING item is picked, not infinite deferral. Do not add net-new items — work only from the 5 below.

Output format — return ONLY these two sections in this order, no explanation, no preamble, no closing remarks:

ARC TITLE:
<one short title, 6-12 words>

CODEX PROMPT:
<the full combined codex prompt covering the picked items>

The CODEX PROMPT section should end with these instructions to Codex verbatim:

"IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.
At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing everything you did across all changes>"

THE 5 PICKED ITEMS:

{PICKED_ITEMS}
""";

    internal const string MissingFocusQAPromptTemplate = """
I need a focused QA report on a specific MISSING feature being actively developed.

MISSING FEATURE: {MISSING_TITLE}

DESCRIPTION: {MISSING_DETAIL}

TASKS COMPLETED SO FAR: {TASK_COUNT}

Visit the live site and evaluate ONLY the progress toward implementing this specific missing feature.

Report in strict C# format:

```csharp
qaReport.CapturedAt = "<ISO 8601 UTC timestamp>";

// What parts of the missing feature are now working
qaReport.Working[1] = "...";

// What is broken in the implementation so far (bugs blocking progress)
qaReport.Broken[1].Title = "...";
qaReport.Broken[1].Detail = "...";

// What is rough/incomplete in the implementation
qaReport.Rough[1].Title = "...";
qaReport.Rough[1].Detail = "...";

// What sub-parts of this feature are still missing
qaReport.Missing[1].Title = "...";
qaReport.Missing[1].Detail = "...";
```

Focus ONLY on this feature. Do not report on unrelated site issues.
""";

    internal const string MissingFocusArcPromptTemplate = """
You are planning the next task toward implementing a specific MISSING feature for a website project.

MISSING FEATURE: {MISSING_TITLE}

DESCRIPTION: {MISSING_DETAIL}

TASKS COMPLETED SO FAR: {TASK_COUNT}

CURRENT PROGRESS QA REPORT:
{PROGRESS_QA}

RULE: Every task MUST advance this missing feature. The only exception is if a BROKEN item in the progress QA is a fatal bug that blocks further progress — in that case, fix that bug as the task, then continue toward the missing feature in the next cycle.

Break the next step into a single tractable Codex task. Be specific about file paths, function names, and expected behavior.

Output format — return ONLY these two sections in this order, no explanation, no preamble, no closing remarks:

ARC TITLE:
<one short title, 6-12 words>

CODEX PROMPT:
<the full codex prompt for this single task>

The CODEX PROMPT section should end with these instructions to Codex verbatim:

"IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.
At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing everything you did across all changes>"
""";

    internal const string DefaultQAPromptTemplate = """
I need a QA report of the current state of the website.

Test the site thoroughly. Report findings in a specific C# format that my Bannister tool parses.

=== REPORT FORMAT ===

Output ONLY a single C# code block. No preamble, no closing remarks, no commentary outside the code block.

```csharp
qaReport.CapturedAt = "<ISO 8601 UTC timestamp>";

qaReport.Working[1] = "One-line summary of what works.";
qaReport.Working[2] = "Next working item.";

qaReport.Broken[1].Title = "One-line summary of what's broken";
qaReport.Broken[1].Steps = "Step 1 | Step 2 | Step 3";
qaReport.Broken[1].Detail = "Impact and context.";
qaReport.Broken[1].Url = "https://the-url-where-issue-lives.com";

qaReport.Broken[2].Title = "...";

qaReport.Rough[1].Title = "...";
qaReport.Rough[1].Detail = "...";
qaReport.Rough[1].Url = "...";

qaReport.Missing[1].Title = "No user accounts";
qaReport.Missing[2].Title = "No personal watchlists";
```

=== RULES ===

- Sections: Working, Broken, Rough, Missing.
- Working items: single string per index — just a Title-like sentence.
- Broken items: Title (required), Steps (required, pipe-separated with " | "), Detail (required), Url (required).
- Rough items: Title (required), Detail (required), Url (required). Steps optional.
- Missing items: Title (required). Steps/Detail/Url optional.
- Number items sequentially per section starting at 1.
- Escape any double quotes inside strings with \\".
- No line breaks inside strings — one line per assignment.
- Steps use " | " (space-pipe-space) as separator.
- No trailing commas, no comments inside the code block.
- Include ALL findings. Do not summarize or omit.

Output ONLY the C# code block.
""";

    internal static string FormatQAReportUtc(DateTime? capturedAt)
    {
        return capturedAt.HasValue
            ? $"{capturedAt.Value.ToUniversalTime():yyyy-MM-dd HH:mm} UTC"
            : "unknown time UTC";
    }

    internal static string BuildConstraintsBlock(WebsiteProject project)
    {

        var lines = project.EffectiveConstraints;

        if (lines.Length == 0)
            return "";

        var sb = new System.Text.StringBuilder();
        sb.AppendLine();
        sb.AppendLine("PROJECT CONSTRAINTS (MANDATORY — violating any of these will cause deployment failures or wasted work):");
        foreach (var line in lines)
            sb.AppendLine($"- {line}");
        return sb.ToString();
    }

    internal static List<(string Category, string Body)> ParseQAReport(string report)
    {
        var items = new List<(string Category, string Body)>();
        if (string.IsNullOrWhiteSpace(report)) return items;

        // Strip code fences if present (```csharp ... ``` or bare ``` ... ```)
        var trimmed = report.Trim().Replace("\r\n", "\n").Replace("\r", "\n");
        trimmed = Regex.Replace(trimmed, @"^```(?:csharp|c#|cs)?\s*\n", "", RegexOptions.IgnoreCase);
        trimmed = Regex.Replace(trimmed, @"\n```\s*$", "");

        // Group patterns:
        //   qaReport.Working[N] = "value";
        //   qaReport.Broken[N].Title = "value";
        //   qaReport.Broken[N].Steps = "value";
        //   qaReport.Broken[N].Detail = "value";
        //   qaReport.Broken[N].Url = "value";
        // Section is one of Working / Broken / Rough / Missing (case-insensitive).
        var assignmentRegex = new Regex(
            @"qaReport\.(?<section>Working|Broken|Rough|Missing)\[(?<idx>\d+)\](?:\.(?<field>Title|Steps|Detail|Url))?\s*=\s*""(?<value>(?:[^""\\]|\\.)*)""\s*;",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);

        // Bucket by (section, index) so multiple fields for the same item combine into one body.
        var bucket = new Dictionary<(string Section, int Index), Dictionary<string, string>>();

        foreach (Match match in assignmentRegex.Matches(trimmed))
        {
            var section = match.Groups["section"].Value.ToUpperInvariant();
            if (section == "WORKING")
                continue;

            if (!int.TryParse(match.Groups["idx"].Value, out var idx))
                continue;

            var field = match.Groups["field"].Success ? match.Groups["field"].Value : "";
            var rawValue = match.Groups["value"].Value;

            // Unescape common C# string escapes.
            var value = rawValue
                .Replace("\\\"", "\"")
                .Replace("\\\\", "\\")
                .Replace("\\n", "\n")
                .Replace("\\t", "\t");

            var key = (section, idx);
            if (!bucket.TryGetValue(key, out var fields))
            {
                fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bucket[key] = fields;
            }

            // For sections with sub-fields (Broken, Rough, Missing), use the field name.
            // If no field suffix is supplied, treat the assignment as Title.
            var fieldKey = string.IsNullOrEmpty(field) ? "Title" : field;
            fields[fieldKey] = value;
        }

        static int SectionPriority(string section) => section switch
        {
            "BROKEN" => 0,
            "ROUGH" => 1,
            "MISSING" => 2,
            _ => 3
        };

        foreach (var kvp in bucket
            .OrderBy(k => SectionPriority(k.Key.Section))
            .ThenBy(k => k.Key.Index))
        {
            var (section, _) = kvp.Key;
            var fields = kvp.Value;

            if (!fields.ContainsKey("Title") || string.IsNullOrWhiteSpace(fields["Title"]))
                continue;

            var sb = new StringBuilder();
            sb.Append(fields["Title"]);

            if (fields.TryGetValue("Steps", out var steps) && !string.IsNullOrWhiteSpace(steps))
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.Append("Steps to reproduce: ");
                sb.Append(steps.Replace(" | ", "\n  - "));
            }

            if (fields.TryGetValue("Detail", out var detail) && !string.IsNullOrWhiteSpace(detail))
            {
                sb.AppendLine();
                sb.AppendLine();
                sb.Append(detail);
            }

            if (fields.TryGetValue("Url", out var url) && !string.IsNullOrWhiteSpace(url))
            {
                sb.AppendLine();
                sb.Append("URL: ");
                sb.Append(url);
            }

            items.Add((section, sb.ToString().Trim()));
        }

        return items;
    }

    internal static string EscapeQAString(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "")
            .Replace("\t", "\\t");
    }

    internal static List<(string Category, string Body)> PickFive(List<(string Category, string Body)> items)
    {
        var rng = new Random();
        var broken = items.Where(i => i.Category == "BROKEN").OrderBy(_ => rng.Next()).ToList();
        var rough = items.Where(i => i.Category == "ROUGH").OrderBy(_ => rng.Next()).ToList();
        var missing = items.Where(i => i.Category == "MISSING").OrderBy(_ => rng.Next()).ToList();

        var picks = new List<(string Category, string Body)>();
        int target = Math.Min(5, items.Count);

        // Guarantee at least 1 MISSING if any exist
        if (missing.Count > 0)
        {
            picks.Add(missing[0]);
            missing.RemoveAt(0);
        }

        // Guarantee at least 1 BROKEN if any exist
        if (broken.Count > 0 && picks.Count < target)
        {
            picks.Add(broken[0]);
            broken.RemoveAt(0);
        }

        // Guarantee at least 1 ROUGH if any exist
        if (rough.Count > 0 && picks.Count < target)
        {
            picks.Add(rough[0]);
            rough.RemoveAt(0);
        }

        // Fill remaining slots from all remaining items randomly
        var remaining = broken.Concat(rough).Concat(missing).OrderBy(_ => rng.Next()).ToList();
        foreach (var item in remaining)
        {
            if (picks.Count >= target) break;
            picks.Add(item);
        }

        // Shuffle final picks so order is random
        return picks.OrderBy(_ => rng.Next()).ToList();
    }

    internal static string AssembleArcPromptWithPicks(List<(string Category, string Body)> picks, string constraints = "")
    {
        var sb = new StringBuilder();
        for (int i = 0; i < picks.Count; i++)
        {
            sb.AppendLine($"[{picks[i].Category}] {picks[i].Body}");
            if (i < picks.Count - 1)
                sb.AppendLine();
        }

        var result = DefaultArcFromPicksPrompt.Replace("{PICKED_ITEMS}", sb.ToString(), StringComparison.Ordinal);
        return result + constraints;

    }

    internal static string GetProjectVisionContext(WebsiteProject project)
    {
        return !string.IsNullOrWhiteSpace(project.VisionRefined)
            ? project.VisionRefined
            : !string.IsNullOrWhiteSpace(project.VisionRaw)
                ? project.VisionRaw
                : !string.IsNullOrWhiteSpace(project.IdeaText)
                    ? project.IdeaText
                    : "(no vision set yet)";
    }

    internal static List<string> GetRecentCompletedTaskTitles(WebsiteProject project, int count)
    {
        return (project.CompletedTaskTitles ?? "")
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(count)
            .ToList();
    }

    internal static string BuildQAExplorationPrompt(WebsiteProject project)
    {
        var liveUrl = !string.IsNullOrWhiteSpace(project.SiteUrl)
            ? project.SiteUrl
            : $"https://{project.Title}";
        var vision = GetProjectVisionContext(project);
        var summary = !string.IsNullOrWhiteSpace(project.ProjectSummary)
            ? project.ProjectSummary
            : "(no project summary saved yet)";
        var recentTasks = GetRecentCompletedTaskTitles(project, 5);

        var prompt = new StringBuilder();
        prompt.AppendLine("You are a QA exploration agent for a live website.");
        prompt.AppendLine();
        prompt.AppendLine($"LIVE SITE URL: {liveUrl}");
        prompt.AppendLine();
        prompt.AppendLine("PROJECT VISION:");
        prompt.AppendLine(vision);
        prompt.AppendLine();
        prompt.AppendLine("PROJECT SUMMARY:");
        prompt.AppendLine(summary);
        prompt.AppendLine();
        prompt.AppendLine("MOST RECENT COMPLETED TASKS:");
        if (recentTasks.Count == 0)
        {
            prompt.AppendLine("(no completed tasks logged yet)");
        }
        else
        {
            foreach (var task in recentTasks)
                prompt.AppendLine($"- {task}");
        }
        prompt.AppendLine();
        prompt.AppendLine("INSTRUCTIONS:");
        prompt.AppendLine("Visit the live site as a real user would. Walk through the site, click into key surfaces, try the main flows, and observe the actual deployed behavior.");
        prompt.AppendLine("Do not edit any code. Do not propose implementation tasks. Only observe and report what you find.");
        prompt.AppendLine("Output plain text only, with no markdown code fences anywhere, so the whole response pastes cleanly into Bannister.");
        prompt.AppendLine();
        prompt.AppendLine("Organize your report under these exact labeled sections:");
        prompt.AppendLine("WORKING");
        prompt.AppendLine("What is functioning well.");
        prompt.AppendLine();
        prompt.AppendLine("BROKEN");
        prompt.AppendLine("What is actively broken, with steps to reproduce.");
        prompt.AppendLine();
        prompt.AppendLine("ROUGH");
        prompt.AppendLine("What works but feels unfinished or confusing.");
        prompt.AppendLine();
        prompt.AppendLine("MISSING");
        prompt.AppendLine("What a user would expect to find that is not there.");
        prompt.AppendLine();
        prompt.AppendLine("Be concrete and specific: name the route, name the element, and describe what happened.");
        return prompt.ToString();
    }

    internal static string BuildProjectContextBlock(WebsiteProject project)
    {
        var vision = GetProjectVisionContext(project);
        var summary = !string.IsNullOrWhiteSpace(project.ProjectSummary)
            ? project.ProjectSummary
            : "(not yet generated - tap Copy Update Summary Prompt after Codex has built something)";
        var taskLog = !string.IsNullOrWhiteSpace(project.CompletedTaskTitles)
            ? project.CompletedTaskTitles
            : "(no tasks logged yet - this is the first task)";

        var prompt = new StringBuilder();
        prompt.AppendLine($"PROJECT: {project.Title}");
        prompt.AppendLine($"PROGRESS: {project.TaskCount} of {project.TaskTarget} tasks completed");
        prompt.AppendLine();
        prompt.AppendLine("VISION:");
        prompt.AppendLine(vision);
        prompt.AppendLine();
        prompt.AppendLine("CURRENT STATE (latest Codex-generated summary):");
        prompt.AppendLine(summary);
        prompt.AppendLine();
        prompt.AppendLine("COMPLETED TASKS SO FAR (most recent first):");
        prompt.AppendLine(taskLog);
        prompt.AppendLine();
        if (!string.IsNullOrWhiteSpace(project.LatestQAReport))
        {
            prompt.AppendLine("LATEST QA REPORT:");
            prompt.AppendLine($"Captured at: {FormatQAReportUtc(project.LatestQAReportCapturedAt)}");
            prompt.AppendLine(project.LatestQAReport);
            prompt.AppendLine();
            prompt.AppendLine("Weight the QA findings heavily when choosing the next task. Prioritize BROKEN items above MISSING items, MISSING items above ROUGH items, and ROUGH items above net new ideas.");
            prompt.AppendLine();
        }
        return prompt.ToString();
    }

    internal static string BuildNextTaskPrompt(WebsiteProject project)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("You are helping me build a website step by step using Codex CLI. Suggest the next concrete development task.");
        prompt.AppendLine();
        prompt.Append(BuildProjectContextBlock(project));
        prompt.AppendLine("YOUR JOB:");
        prompt.AppendLine("Pick ONE concrete next task that advances this project. Be specific: which file or feature, what to add, why this step matters. Then write a ready-to-paste Codex prompt for the task. Respond in this exact format:");
        prompt.AppendLine();
        prompt.AppendLine("NEXT TASK:");
        prompt.AppendLine("(brief 1-2 sentence description of what to build and why)");
        prompt.AppendLine();
        prompt.AppendLine("CODEX PROMPT:");
        prompt.AppendLine("(the full prompt to paste into Codex CLI - clear, self-contained, specific about what files/components to edit)");
        prompt.AppendLine();
        prompt.AppendLine("IMPORTANT FORMATTING:");
        prompt.AppendLine("- Output the entire response as plain text. NO markdown code fences (no triple-backticks, no backticks anywhere). NO markdown bold or italics. Just plain text with the section headers NEXT TASK: and CODEX PROMPT:.");
        prompt.AppendLine("- Do this so the user can copy your entire response in one block and paste it into Bannister, which will parse out the CODEX PROMPT portion for them.");
        prompt.AppendLine("- NEXT TASK should be ONE LINE (max 100 chars) - this becomes the task title.");
        prompt.AppendLine("- CODEX PROMPT should be a complete self-contained prompt Codex can execute directly. Write it as flowing plain text with paragraph breaks and indented sub-points if needed, but NO code fences.");
        prompt.AppendLine("- End your CODEX PROMPT with these exact lines (no formatting):");
        prompt.AppendLine("  IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. Do NOT stage or commit changes. Only edit files. Bannister will run the commit and push for you after you output the commit message below.");
        prompt.AppendLine("  At the end of your work, output a single line in this format: COMMIT MESSAGE: <one-line git commit message describing what you did>");
        prompt.AppendLine("- Output the commit message as a single unbroken paragraph with no line breaks anywhere inside the COMMIT MESSAGE: section. The parser reads only the first line after the marker.");
        prompt.AppendLine("- This lets the automation extract the commit message after Codex finishes.");
        prompt.AppendLine();
        prompt.Append("That's it. No other commentary.");
        return prompt.ToString();
    }

    internal static (string TaskTitle, string CodexPrompt)? ParseLlmTaskResponse(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        response = TextParsing.NormalizeLineEndings(response);

        const string nextMarker = "NEXT TASK:";
        const string codexMarker = "CODEX PROMPT:";
        var nextIndex = IndexOfMarker(response, nextMarker);
        var codexIndex = IndexOfMarker(response, codexMarker);

        if (nextIndex < 0 || codexIndex < 0 || codexIndex <= nextIndex)
            return null;

        var taskSectionStart = nextIndex + nextMarker.Length;
        var taskSection = response[taskSectionStart..codexIndex].Trim();
        var codexPrompt = response[(codexIndex + codexMarker.Length)..].Trim();

        var taskTitle = ExtractFirstMeaningfulLine(taskSection);
        if (string.IsNullOrWhiteSpace(taskTitle) || string.IsNullOrWhiteSpace(codexPrompt))
            return null;

        return (taskTitle, codexPrompt);
    }

    internal static (string ArcTitle, string CodexPrompt)? ParseBatchTaskResponse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        raw = raw.Replace("\r\n", "\n").Replace("\r", "\n");

        var arcTitleMatch = Regex.Match(
            raw,
            @"(?im)^\s*ARC\s+TITLE\s*:\s*(?<title>.+?)\s*$",
            RegexOptions.CultureInvariant);
        if (!arcTitleMatch.Success)
            return null;

        var promptMarkerMatch = Regex.Match(
            raw,
            @"(?im)^\s*CODEX\s+PROMPT\s*:\s*$",
            RegexOptions.CultureInvariant);
        if (!promptMarkerMatch.Success)
            return null;

        var arcTitle = arcTitleMatch.Groups["title"].Value.Trim();
        var codexPromptStart = promptMarkerMatch.Index + promptMarkerMatch.Length;
        var codexPrompt = raw[codexPromptStart..].Trim();

        if (string.IsNullOrWhiteSpace(arcTitle) || string.IsNullOrWhiteSpace(codexPrompt))
            return null;

        return (arcTitle, codexPrompt);
    }

    internal static string? ParseCodexCommitMessage(string codexOutput)
    {
        if (string.IsNullOrWhiteSpace(codexOutput))
            return null;

        const string marker = "COMMIT MESSAGE:";
        var markerIndex = IndexOfMarker(codexOutput, marker);
        if (markerIndex < 0)
            return null;

        var start = markerIndex + marker.Length;
        var lineEnd = codexOutput.IndexOfAny(new[] { '\r', '\n' }, start);
        var rawMessage = lineEnd >= 0
            ? codexOutput[start..lineEnd]
            : codexOutput[start..];
        var message = rawMessage.Trim().TrimStart(':').Trim();
        return string.IsNullOrWhiteSpace(message) ? null : message;
    }

    internal static int IndexOfMarker(string text, string marker)
    {
        return text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
    }

    internal static string ExtractFirstMeaningfulLine(string text)
    {
        var lines = text
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Where(line => !(line.StartsWith("(") && line.EndsWith(")")))
            .ToList();

        if (lines.Count == 0)
            return "";

        var first = lines[0];
        if (first.StartsWith("- "))
            first = first[2..].Trim();
        if (first.StartsWith("* "))
            first = first[2..].Trim();

        return first.Length > 100 ? first[..100].Trim() : first;
    }
}
