using System.Text.Json;
using System.Text.RegularExpressions;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private readonly Dictionary<int, ContentView> _stepJarvisHosts = [];
    private readonly HashSet<int> _restoringSteps = [];
    private sealed record RevisedStep(string Id, string Text);
    private sealed record StepProposal(string Title, List<RevisedStep> Steps, List<ClipsExperimentService.StepImportPrompt> Prompts);
    private static string StepSessionKey(string track, ClipsExperimentItem? item, bool revise) =>
        $"video-experiments:{track}:steps:{item?.Id.ToString() ?? "new"}:{(revise ? "revise" : "define")}";

    private ContentView StepHost(ClipsExperimentItem? item)
    {
        if (item == null) return new ContentView { IsVisible = false };
        if (!_stepJarvisHosts.TryGetValue(item.Id, out var host)) {
            _stepJarvisHosts[item.Id] = host = new ContentView { IsVisible = false };
        }
        return host;
    }

    private static void MountStepHost(ContentView host, VerticalStackLayout owner)
    {
        // A card and its Edit popup can both have tools for the same experiment.
        // Always reclaim the shared controller for the actual clicked tools; closing
        // Edit otherwise leaves the buttons pointing into its detached layout.
        if (ReferenceEquals(host.Parent, owner)) return;
        if (host.Parent is Layout previous) previous.Children.Remove(host);
        else if (host.Parent is ContentView previousContent) previousContent.Content = null;
        else if (host.Parent != null) throw new InvalidOperationException("The experiment's step panel could not be attached. Close the other editor and try again.");
        owner.Children.Add(host);
    }

    private async Task StepActionErrorAsync(string action, Exception exception)
    {
        System.Diagnostics.Debug.WriteLine($"[Video Experiments] {action} failed: {exception}");
        await DisplayAlert(action, _redact(exception.Message), "OK");
    }

    private static StepProposal ParseStepProposal(string answer, bool revise, string title,
        IReadOnlyList<(string Id, string Text)> oldSteps, IReadOnlyList<ClipsExperimentPrompt> oldPrompts)
    {
        var details = Regex.Match(answer, @"BEGIN EXPERIMENT DETAILS\s*([\s\S]*?)\s*END EXPERIMENT DETAILS", RegexOptions.IgnoreCase);
        if (answer.Contains("BEGIN EXPERIMENT DETAILS", StringComparison.OrdinalIgnoreCase) && !details.Success)
            throw new ArgumentException("The EXPERIMENT DETAILS block is missing its END marker.");
        string stepText = details.Success ? answer.Remove(details.Index, details.Length) : answer;
        List<(string Id, string Text)> steps;
        if (revise) {
            if (!TryParseRevisedSteps(stepText, oldSteps, out steps, out string error)) throw new ArgumentException(error);
        }
        else {
            if (!TryExtractExperimentSteps(stepText, out string numbered)) throw new ArgumentException("Paste the BEGIN EXPERIMENT STEPS numbered block from the LLM.");
            var remaining = oldSteps.ToList(); steps = [];
            foreach (string text in ClipsExperimentService.StepTexts(numbered)) {
                int index = remaining.FindIndex(s => string.Equals(s.Text, text, StringComparison.OrdinalIgnoreCase));
                steps.Add((index < 0 ? "NEW" : remaining[index].Id, text)); if (index >= 0) remaining.RemoveAt(index);
            }
        }
        var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var old in oldSteps) {
            string replacement = steps.FirstOrDefault(s => s.Id == old.Id).Text ?? "";
            if (changes.TryGetValue(old.Text, out string? previous) && previous != replacement)
                throw new ArgumentException("Two current steps have identical text but different revisions. Rename one before revising.");
            changes[old.Text] = replacement;
        }
        var prompts = oldPrompts.Select(p => new ClipsExperimentService.StepImportPrompt(p.Id > 0 ? p.Id : null,
            p.Title ?? "", p.PromptText ?? "", changes.TryGetValue(p.StepText ?? "", out string? next) ? next : steps.Any(s => s.Text == p.StepText) ? p.StepText ?? "" : "")).ToList();
        if (details.Success) {
            string json = Regex.Replace(details.Groups[1].Value.Trim(), @"^```(?:json)?\s*|\s*```$", "", RegexOptions.IgnoreCase);
            using var document = JsonDocument.Parse(json); var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ArgumentException("EXPERIMENT DETAILS must contain one JSON object.");
            if (root.TryGetProperty("title", out var newTitle)) {
                if (newTitle.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(newTitle.GetString())) throw new ArgumentException("The revised title cannot be empty.");
                title = newTitle.GetString()!;
            }
            if (root.TryGetProperty("prompts", out var patches)) {
                if (patches.ValueKind != JsonValueKind.Array) throw new ArgumentException("Prompt changes must be an array.");
                var used = new HashSet<int>();
                foreach (var patch in patches.EnumerateArray()) {
                    if (patch.ValueKind != JsonValueKind.Object) throw new ArgumentException("Each prompt change must be an object.");
                    int? id = null;
                    if (patch.TryGetProperty("id", out var idValue) && idValue.ValueKind != JsonValueKind.Null) {
                        if (idValue.ValueKind != JsonValueKind.Number || !idValue.TryGetInt32(out int n) || n < 1) throw new ArgumentException("A prompt ID must be a positive integer or null for a new prompt.");
                        id = n;
                        if (!used.Add(n) || !oldPrompts.Any(p => p.Id == n)) throw new ArgumentException($"Prompt {n} is unknown or repeated in this experiment.");
                    }
                    int index = id.HasValue ? prompts.FindIndex(p => p.Id == id) : -1;
                    bool delete = patch.TryGetProperty("delete", out var deletion) && deletion.ValueKind == JsonValueKind.True;
                    if (patch.TryGetProperty("delete", out deletion) && deletion.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new ArgumentException("Prompt delete must be true or false.");
                    if (delete) {
                        if (index < 0) throw new ArgumentException("Only an existing prompt can be deleted.");
                        prompts.RemoveAt(index); continue;
                    }
                    var old = index >= 0 ? prompts[index] : null;
                    string Read(string name, string fallback) => patch.TryGetProperty(name, out var value)
                        ? value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new ArgumentException($"Prompt {name} must be text.") : fallback;
                    string promptText = Read("text", old?.Text ?? "");
                    if (string.IsNullOrWhiteSpace(promptText)) throw new ArgumentException("A new or edited prompt needs non-empty text.");
                    string attached = old?.StepText ?? "";
                    if (patch.TryGetProperty("position", out var pos)) {
                        if (pos.ValueKind == JsonValueKind.Null) attached = "";
                        else if (pos.ValueKind != JsonValueKind.Number || !pos.TryGetInt32(out int n) || n < 1 || n > steps.Count)
                            throw new ArgumentException("Prompt position must name a step in the revised list, or null for unassigned.");
                        else attached = steps[n - 1].Text;
                    }
                    var changed = new ClipsExperimentService.StepImportPrompt(id, Read("title", old?.Title ?? "Prompt"), promptText, attached);
                    if (index >= 0) prompts[index] = changed; else prompts.Add(changed);
                }
            }
        }
        return new(title, steps.Select(s => new RevisedStep(s.Id, s.Text)).ToList(), prompts);
    }

    private static IReadOnlyList<string> StepDifferences(StepProposal proposal, string oldTitle,
        IReadOnlyList<(string Id, string Text)> oldSteps, IReadOnlyList<ClipsExperimentPrompt> prompts)
    {
        var lines = new List<string> { proposal.Title == oldTitle ? "Title: " + oldTitle : $"TITLE CHANGED\nOld: {oldTitle}\nNew: {proposal.Title}" };
        foreach (var row in proposal.Steps.Select((step, n) => (step, n))) {
            int before = oldSteps.ToList().FindIndex(s => s.Id == row.step.Id);
            lines.Add(before < 0 ? $"ADDED · #{row.n + 1}: {row.step.Text}" : oldSteps[before].Text != row.step.Text
                ? $"CHANGED [{row.step.Id}] · #{before + 1} → #{row.n + 1}\nOld: {oldSteps[before].Text}\nNew: {row.step.Text}"
                : $"{(before == row.n ? "KEPT" : "MOVED")} [{row.step.Id}] · #{before + 1} → #{row.n + 1}: {row.step.Text}");
        }
        foreach (var old in oldSteps.Where(s => !proposal.Steps.Any(n => n.Id == s.Id))) lines.Add($"REMOVED [{old.Id}]: {old.Text}");
        foreach (var prompt in proposal.Prompts) {
            var old = prompt.Id is int id ? prompts.FirstOrDefault(p => p.Id == id) : null;
            if (old == null) lines.Add($"PROMPT ADDED: {prompt.Title}\nStep: {prompt.StepText}\n{prompt.Text}");
            else if (old.Title != prompt.Title || old.PromptText != prompt.Text || old.StepText != prompt.StepText)
                lines.Add($"PROMPT CHANGED #{old.Id}\nOld: {old.Title} · step {old.StepText}\n{old.PromptText}\nNew: {prompt.Title} · step {prompt.StepText}\n{prompt.Text}");
        }
        foreach (var old in prompts.Where(p => !proposal.Prompts.Any(n => n.Id == p.Id))) lines.Add($"PROMPT REMOVED #{old.Id}: {old.Title}\n{old.PromptText}");
        return lines;
    }

    private async Task OpenStepJarvisAsync(ContentView host, bool revise, Func<string> getTitle, Func<string> getSteps,
        Func<string, Task> applyDraftSteps, ClipsExperimentItem? item, Action<string>? setSteps, Action<string>? setTitle,
        Editor? draftPrompts, Func<Task>? afterApplied, bool resumeOnly = false)
    {
        string track = _activeView._track;
        try {
            string key = StepSessionKey(track, item, revise);
            var mode = ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_auth.CurrentUsername);
            if (resumeOnly && await ConsultJarvisPage.PendingInstantAsync(_auth.CurrentUsername, key, mode) == null) return;
            var parent = await _service.GetActiveExperimentAsync(track);
            if (parent == null) throw new InvalidOperationException("Create the track's series first.");
            var expected = item == null ? null : (await _service.GetExperimentItemsAsync(_auth.CurrentUsername, item.ExperimentId)).FirstOrDefault(i => i.Id == item.Id)
                ?? throw new InvalidOperationException("The experiment was removed.");
            var prompts = item == null ? new List<ClipsExperimentPrompt>() : await _service.GetPromptsAsync(item);
            if (item == null && !string.IsNullOrWhiteSpace(draftPrompts?.Text)) prompts.Add(new ClipsExperimentPrompt { Title = "Draft prompts", PromptText = draftPrompts.Text });
            string title = getTitle(); string current = getSteps();
            var identities = item == null ? ClipsExperimentService.StepTexts(current).Select((text, n) => ($"S{n + 1}", text)).ToList()
                : GetRevisionIds(item, ClipsExperimentService.StepTexts(current));
            string context = revise ? BuildReviseStepsPrompt(title, identities, prompts, "Use my notes in the 'What did you actually do?' section below.") : BuildDefineStepsPrompt(title, current);
            context += "\n\nCurrent prompt bodies (retain unless explicitly changed):\n" + string.Join("\n\n", prompts.Select(p => $"Prompt ID {p.Id}: {p.Title}\nAttached step: {p.StepText}\n{p.PromptText}"));
            string format = revise
                ? "Return the original stable-ID import: one step per line, [S3] <text> for an existing step, [NEW] <text> for each added step; omit removed steps. No commentary, headings or code fences."
                : "Return BEGIN EXPERIMENT STEPS, then a numbered list (1. <step>, 2. <step>, ...), then END EXPERIMENT STEPS.";
            format += "\nOnly if the title or prompts need changing, append BEGIN EXPERIMENT DETAILS, one JSON object, then END EXPERIMENT DETAILS. Example: {\"title\":\"Revised title\",\"prompts\":[{\"id\":21,\"text\":\"Revised prompt\",\"title\":\"Prompt name\",\"position\":2},{\"id\":22,\"delete\":true},{\"text\":\"New prompt\",\"title\":\"New\",\"position\":1}]}. All fields are optional; absent prompts are retained. IDs refer only to current prompt IDs; omit id for a new prompt. position is the 1-based revised step number, or null for unassigned. This optional details block is the only extension to the original step-only format.";
            if (_activeView._track != track) throw new InvalidOperationException("The track changed while the step panel was opening. Open it again in the experiment's track.");
            await ConsultJarvisPage.OpenAsync(this, new ConsultJarvisRequest(_auth.CurrentUsername, key,
                revise ? "Revise experiment steps" : "Define experiment steps", context,
                PointIds: [], AllowEvidence: false, PreferDirect: true, AllowDiscussion: false,
                Presentation: ConsultJarvisPresentation.Instant, InlineHost: host, RestoreInstantDraft: resumeOnly,
                InputTitle: revise ? "What did you actually do?" : "What should the steps cover? (optional)",
                InputBeforeCopy: true, RequireInput: revise,
                InputSnippets: [new("include-experiment-title", "Include experiment title", title)],
                InputSnippetScope: "video-experiments:steps",
                InitialInput: item != null && revise ? LoadRevisionState(item).Notes : "",
                InlineIsActive: () => _pageVisible && _activeView._track == track,
                EvidenceProvider: query => _service.GetJarvisEvidenceAsync(query.Username, parent.Id, track),
                ContextLinkScope: "video-experiments:" + track, EvidenceVersion: "step-revision-platform-metrics-v3",
                AutomaticContextLinks: () => ContextLinks.TrackLinksAsync(_auth.CurrentUsername, track),
                ResponseFormat: new(format, answer => {
                    try { return new(JsonSerializer.SerializeToElement(ParseStepProposal(answer, revise, title, identities, prompts))); }
                    catch (Exception ex) { return new(null, ex.Message); }
                }),
                FormatRecommendation: json => StepDifferences(JsonSerializer.Deserialize<StepProposal>(json.GetRawText())!, title, identities, prompts),
                ApplyRecommendationLabel: "Apply revised experiment",
                TryApplySessionRecommendation: async (json, session) => {
                    try {
                        if (_service.IsReadOnly || _activeView._track != track) throw new InvalidOperationException("Apply on the primary device in the original track.");
                        var proposal = JsonSerializer.Deserialize<StepProposal>(json.GetRawText())!;
                        string description = string.Join("\n", proposal.Steps.Select((s, n) => $"{n + 1}. {s.Text}"));
                        if (item == null) {
                            setTitle?.Invoke(proposal.Title); await applyDraftSteps(description);
                            if (draftPrompts != null) draftPrompts.Text = string.Join("\n\n", proposal.Prompts.Select(p => p.Text));
                        }
                        else {
                            await _service.ApplyStepImportAsync(expected!, track, proposal.Title, description, prompts, proposal.Prompts);
                            item.Title = proposal.Title; item.Description = description; setTitle?.Invoke(proposal.Title); setSteps?.Invoke(description);
                            int next = LoadRevisionState(item).NextId;
                            SaveRevisionIds(item, proposal.Steps.Select(s => (s.Id == "NEW" ? $"S{next++}" : s.Id, s.Text)).ToList());
                            var state = LoadRevisionState(item); state.Notes = session.Input; SaveRevisionState(item, state);
                            if (afterApplied != null) await afterApplied();
                            if (_activeView.Catalog != null) await RefreshExperimentTabsAsync();
                        }
                        return true;
                    }
                    catch (Exception ex) { await StepActionErrorAsync("Could not apply steps", ex); return false; }
                }));
        }
        catch (Exception ex) {
            await StepActionErrorAsync("Could not open experiment steps", ex);
        }
    }
}
