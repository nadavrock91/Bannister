using Bannister.Models;
using Bannister.Views;
using System.Text;
using System.Text.Json;

namespace Bannister.Services;

internal static partial class WebsiteWorkflowProvider
{
    internal static void FinishFocus(WebsiteProject project)
    {
        RemoveReportItems(project, new(StringComparer.OrdinalIgnoreCase) { project.ActiveMissingTitle });
        WebsiteProjectService.ClearFocus(project);
    }

    private static void RemoveReportItems(WebsiteProject project, HashSet<string> titles)
    {
        var parsed = ParseQAReport(project.LatestQAReport ?? "");
        var remaining = parsed.Where(i => !titles.Contains(i.Body.Split('\n')[0].Trim())).ToList();
        if (remaining.Count == parsed.Count) return;
        var sb = new StringBuilder();
        int index = 0;
        foreach (var item in remaining.OrderBy(i => i.Category switch { "BROKEN" => 0, "ROUGH" => 1, _ => 2 }))
        {
            var lines = item.Body.Split('\n');
            var prefix = $"qaReport.{item.Category[0]}{item.Category[1..].ToLowerInvariant()}[{index++}]";
            sb.AppendLine($"{prefix}.Title = \"{EscapeQAString(lines[0].Trim())}\";");
            var detail = string.Join("\n", lines.Skip(1)).Trim();
            if (detail.Length > 0) sb.AppendLine($"{prefix}.Detail = \"{EscapeQAString(detail.Replace("Steps to reproduce: ", "").Trim())}\";");
        }
        project.LatestQAReport = sb.ToString();
        project.LatestQAReportCapturedAt = DateTime.UtcNow;
    }

    internal static async Task<Dictionary<string,string>> PrepareVerificationAsync(ModeThemedPage page, WebsiteProjectService sites,
        WebsiteProject project,string title,string result)
    {
        var items = ParseVerification(result.ReplaceLineEndings("\n"));
        if (items.Count == 0) throw new FormatException("Expected verification.Item entries.");
        var blocked = await sites.GetBlockedQAItemsAsync(project.Id);
        var decisions = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var review = items.Where(i => !i.Done && !string.IsNullOrWhiteSpace(i.Title) && !blocked.Contains(i.Title)).ToList();
        if (review.Count > 0 && await DecideAsync(page,"Review unfinished items?", "Review","Skip") == "Review")
        foreach (var notDone in review)
        {
            string decision = await DecideAsync(page,notDone.Title,"Block","Keep","Consult LLM");
            if (decision == "Consult LLM")
            {
        var consultSb = new System.Text.StringBuilder();
        consultSb.AppendLine("I need help deciding whether to block this QA item from future automated task picks.");
        consultSb.AppendLine();
        consultSb.AppendLine("CONTEXT: I am building a website using an automated workflow where a QA agent finds issues, they get randomly picked for Codex (an AI coding agent) to fix, and the results are verified. Items that Codex cannot fix (infrastructure, deployment config, external service issues) should be BLOCKED so they stop wasting cycles.");
        consultSb.AppendLine();
        consultSb.AppendLine("ITEM TO EVALUATE:");
        consultSb.AppendLine($"Title: {notDone.Title}");
        if (!string.IsNullOrWhiteSpace(notDone.Notes))
            consultSb.AppendLine($"Last verification notes: {notDone.Notes}");
        consultSb.AppendLine();
        consultSb.AppendLine("QUESTION: Can this issue be fixed by editing source code files in the repo, or does it require manual action outside of code (Vercel dashboard, DNS config, third-party service setup, env vars, etc)?");
        consultSb.AppendLine();
        consultSb.AppendLine("Respond with exactly one of:");
        consultSb.AppendLine("BLOCK — if this requires action outside of code changes");
        consultSb.AppendLine("KEEP — if this can be fixed by editing source code");
        consultSb.AppendLine("Then briefly explain why.");

        // Add missing focus context if relevant
        if (!string.IsNullOrWhiteSpace(project.ActiveMissingTitle) &&
            string.Equals(notDone.Title, project.ActiveMissingTitle, StringComparison.OrdinalIgnoreCase))
        {
            consultSb.AppendLine();
            consultSb.AppendLine();
            consultSb.Append("ADDITIONAL CONTEXT: This item is currently the ACTIVE MISSING FOCUS — the user has been iterating on it for ");
            consultSb.Append(project.ActiveMissingTaskCount);
            consultSb.Append(" task(s). If you recommend BLOCK, the focus will be auto-abandoned. Consider whether the iteration so far suggests the issue is genuinely outside code scope, or if more tasks could resolve it.");
        }
                await Clipboard.SetTextAsync(consultSb.ToString());
                decision = await DecideAsync(page,"Consultation copied. Select the LLM’s recommendation for " + notDone.Title,"Block","Keep");
            }
            decisions[notDone.Title] = decision;
        }
        int done = items.Count(i => i.Done);
        var history = new { Date = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"), TaskTitle = title,
            DoneCount = done, TotalCount = items.Count, Items = items };
        return new() { ["historyEntry"] = JsonSerializer.Serialize(history), ["decisions"] = JsonSerializer.Serialize(decisions),
            ["verificationItems"] = JsonSerializer.Serialize(items) };
    }

    internal static void ApplyVerification(WebsiteProject project,IReadOnlyDictionary<string,string> values)
    {
        var history = JsonSerializer.Deserialize<List<string>>(string.IsNullOrWhiteSpace(project.BatchVerificationHistoryJson) ? "[]" : project.BatchVerificationHistoryJson)!;
        history.Insert(0,values["historyEntry"]);
        project.BatchVerificationHistoryJson = JsonSerializer.Serialize(history);
        var items = JsonSerializer.Deserialize<List<VerificationItem>>(values["verificationItems"])!;
        var remove = items.Where(i => i.Done).Select(i => i.Title.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var decisions = JsonSerializer.Deserialize<Dictionary<string,string>>(values["decisions"])!;
        var blocked = JsonSerializer.Deserialize<List<string>>(string.IsNullOrWhiteSpace(project.BlockedQAItemsJson) ? "[]" : project.BlockedQAItemsJson)!.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (title,decision) in decisions)
            if (decision == "Block")
            {
                blocked.Add(title);
                remove.UnionWith(blocked);
                if (string.Equals(project.ActiveMissingTitle,title,StringComparison.OrdinalIgnoreCase)) WebsiteProjectService.ClearFocus(project);
            }
        project.BlockedQAItemsJson = JsonSerializer.Serialize(blocked);
        RemoveReportItems(project,remove);
    }
    private static async Task<string> DecideAsync(ModeThemedPage page,string question,params string[] choices)
    {
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        ViewportPopupHandle? popup = null;
        foreach (var choice in choices)
        {
            var button = (new Button { Text = choice }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_,_) => { popup?.Close(); result.TrySetResult(choice); };
            footer.Add(button);
        }
        popup = ViewportPopup.Show(page,(new Label { Text = question }).ThemeColor(Label.TextColorProperty,ThemeKey.CardText1),footer);
        return await result.Task;
    }
}
