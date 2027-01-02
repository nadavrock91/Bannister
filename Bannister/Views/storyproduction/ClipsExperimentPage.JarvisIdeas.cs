using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private const string IdeasDiscussionInstructions =
        "For this experiment-ideas discussion, go through my ideas ONE AT A TIME, in my original listing order, not in evidence-ranked scheduling order. " +
        "For each idea, ask only the clarifying questions needed to understand my intended method, what changes versus existing experiments, and what is being tested. Do not ask again about details already provided. " +
        "Propose an official name in the style of the existing experiment titles: a concise step-chain title. Ask me to confirm that name or change it, and use the name I agree to. Do not move on to the next idea until its intent and official name are agreed. " +
        "Point out likely duplicates of existing experiments by VE-EXP ID, explain the overlap or difference, and let me decide; do not silently drop an idea. " +
        "After every idea is clarified, summarize the agreed list in my original order, including the confirmed official names, clarified methods, what each tests, any explicit placement guidance and duplicate references. " +
        "Then say I can now request the extraction, and stop. Do not return extraction blocks until asked. Clarification order does not set the final section positions: those still follow explicit guidance and evidence-based ranking.";

    private const string IdeasExtractionInstructions =
        "For this experiment-ideas extraction, use the official names explicitly agreed in the conversation VERBATIM as the experiment titles; do not rename them again or substitute shortened existing-experiment titles. " +
        "Use the clarified methods for the ordered steps, and retain the agreed prompts where supplied. Do not turn the clarifying questions into experiment steps. " +
        "Apply my explicit placement and ordering guidance from the input or conversation first. For an idea without an explicit placement, follow the selected 'When I don't say' rule. " +
        "Within each section, rank positions by expected value from the linked evidence unless I explicitly requested a different order; the order in which we discussed ideas is not a scheduling instruction. Each reason must explain placement and position with evidence references or say 'no evidence'. " +
        "Keep duplicate flags and VE-EXP IDs from the discussion. If a name or method was not actually agreed, do not claim agreement: use the best supported interpretation and identify that gap in assumptions. " +
        "Return the SAME experiments list schema and BEGIN/END RECOMMENDATION markers specified below, including the assumptions field.";
    private static readonly ConsultJarvisChoice[] IdeaPlacements = [
        new("upNext", "Up Next"), new("doEventually", "Do Eventually"), new("notYetRun", "Not Yet Run") ];

    private static string IdeaText(JsonElement item, string property) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    internal static string? ParseJarvisIdea(JsonElement item, out ClipsExperimentService.IdeaImport? idea)
    {
        idea = null;
        if (item.ValueKind != JsonValueKind.Object) return "Each experiment must be a JSON object.";
        string title = IdeaText(item, "title");
        if (string.IsNullOrWhiteSpace(title)) return "Empty title: enter an experiment title.";
        string reason = IdeaText(item, "reason");
        if (!reason.Contains("no evidence", StringComparison.OrdinalIgnoreCase) &&
            !System.Text.RegularExpressions.Regex.IsMatch(reason, @"\b(?:VE-(?:EXP|DP|CORR)|CG-DP)\d+\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "The reason must cite linked evidence (VE-EXP, CG-DP or VE-CORR followed by its ID), or say 'no evidence' when guessing.";
        string placement = IdeaText(item, "placement").Trim();
        placement = placement.ToLowerInvariant() switch { "upnext" => "upNext", "doeventually" => "doEventually", "notyetrun" => "notYetRun", _ => placement };
        if (placement is not ("upNext" or "doEventually" or "notYetRun"))
            return $"Unknown placement '{placement}'. Choose upNext, doEventually or notYetRun.";
        if (!item.TryGetProperty("steps", out var stepsValue) || stepsValue.ValueKind != JsonValueKind.Array ||
            stepsValue.GetArrayLength() == 0 || stepsValue.EnumerateArray().Any(s => s.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(s.GetString())))
            return "Steps must be an ordered JSON array of non-empty text entries.";
        var steps = stepsValue.EnumerateArray().Select(s => s.GetString()!).ToList();
        int? position = null;
        if (item.TryGetProperty("position", out var positionValue) && positionValue.ValueKind != JsonValueKind.Null) {
            if (positionValue.ValueKind != JsonValueKind.Number || !positionValue.TryGetInt32(out int number) || number < 1)
                return "Position must be a whole number starting at 1, or blank to append.";
            position = number;
        }
        if (item.TryGetProperty("duplicate", out var duplicate) && duplicate.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return "The duplicate flag must be true or false.";
        if (duplicate.ValueKind == JsonValueKind.True && string.IsNullOrWhiteSpace(IdeaText(item, "duplicateOf")))
            return "A duplicate warning must reference the existing experiment in duplicateOf (VE-EXP ID preferred; title accepted).";
        var prompts = new List<ClipsExperimentService.IdeaPrompt>();
        if (item.TryGetProperty("prompts", out var promptValues) && promptValues.ValueKind != JsonValueKind.Null) {
            if (promptValues.ValueKind != JsonValueKind.Array) return "Optional prompts must be a JSON array.";
            foreach (var prompt in promptValues.EnumerateArray()) {
                string text = prompt.ValueKind == JsonValueKind.String ? prompt.GetString() ?? "" : IdeaText(prompt, "text");
                if (string.IsNullOrWhiteSpace(text)) return "Every prompt needs non-empty text.";
                int? step = null;
                if (prompt.ValueKind == JsonValueKind.Object && prompt.TryGetProperty("step", out var stepValue) && stepValue.ValueKind != JsonValueKind.Null) {
                    if (stepValue.ValueKind != JsonValueKind.Number || !stepValue.TryGetInt32(out int number) || number < 1 || number > steps.Count)
                        return "A prompt's step must be a whole number within the ordered step list, or null for unassigned.";
                    step = number;
                }
                prompts.Add(new(IdeaText(prompt, "title"), text, step));
            }
        }
        idea = new(title, steps, placement, position, prompts, reason);
        return ClipsExperimentService.ValidateIdea(idea);
    }

    private async Task AddIdeasWithJarvisAsync(bool resumeOnly = false)
    {
        if (_busy || _refreshing) return;
        try {
            string track = _track;
            var parent = await _service.GetActiveExperimentAsync(track);
            if (parent == null) { await DisplayAlert("No series yet", "Create this track's initial series before importing ideas.", "OK"); return; }
            _redact = await ConsultJarvisFlow.RedactorAsync(this, _auth.CurrentUsername);
            var existing = await _service.GetExperimentItemsAsync(_auth.CurrentUsername, parent.Id);
            var context = $"Video Experiments track: {VideoExperimentTracks.Label(track)} ({(track == VideoExperimentTracks.Vlogs ? "vlog" : "visual story")}). Use only this track.\n" +
                "Turn the user's ideas and guidance into experiments. Use the linked results, data points and correlations to choose placement/order; avoid unintended duplicates and match the existing step-chain style.";
            string? DuplicateTitle(JsonElement item) {
                string reference = IdeaText(item, "duplicateOf").Trim();
                var id = System.Text.RegularExpressions.Regex.Match(reference, @"^VE-EXP(\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (id.Success && int.TryParse(id.Groups[1].Value, out int number))
                    return existing.FirstOrDefault(e => e.Id == number)?.Title;
                return existing.FirstOrDefault(e => string.Equals(e.Title.Trim(),
                    string.IsNullOrWhiteSpace(reference) ? IdeaText(item, "title").Trim() : reference,
                    StringComparison.OrdinalIgnoreCase))?.Title;
            }
            string? Validate(JsonElement item) {
                if (ParseJarvisIdea(item, out _) is { } error) return error;
                if (!string.IsNullOrWhiteSpace(IdeaText(item, "duplicateOf")) && DuplicateTitle(item) == null)
                    return "duplicateOf does not match an experiment in this track. Use its VE-EXP ID or full title.";
                return null;
            }
            ConsultJarvisRecommendationItem Describe(JsonElement item) {
                var lines = new List<string>();
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                    lines.AddRange(steps.EnumerateArray().Select((s, index) => $"{index + 1}. {(s.ValueKind == JsonValueKind.String ? s.GetString() : "Invalid step")}"));
                lines.Add("Reason: " + IdeaText(item, "reason"));
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("prompts", out var prompts) && prompts.ValueKind == JsonValueKind.Array)
                    foreach (var prompt in prompts.EnumerateArray()) lines.Add("Prompt: " + (prompt.ValueKind == JsonValueKind.String ? prompt.GetString() : IdeaText(prompt, "text")));
                string duplicateOf = DuplicateTitle(item) ?? "";
                return new(string.IsNullOrWhiteSpace(IdeaText(item, "title")) ? "Untitled experiment" : IdeaText(item, "title"), lines,
                    [new("title", "Title"), new("placement", "Placement", ConsultJarvisFieldKind.Choice, IdeaPlacements),
                     new("position", "Position in section (optional)", ConsultJarvisFieldKind.Integer), new("reason", "Reason · cite evidence, or say no evidence")],
                    string.IsNullOrWhiteSpace(duplicateOf) ? null : "Possible duplicate of: " + duplicateOf);
            }
            _returningFromConsult = true;
            try {
                await ConsultJarvisPage.OpenAsync(this, new ConsultJarvisRequest(
                    Username: _auth.CurrentUsername, SessionKey: $"video-experiments:{track}:{parent.Id}:line-up-ideas",
                    Topic: $"Add experiment ideas / {VideoExperimentTracks.Label(track)}", Context: context, PointIds: [],
                    RecommendationSchema: "Return one JSON object with an experiments array. Each experiment has title (non-empty string), steps (ordered array of non-empty unnumbered strings), optional prompts (array of objects {title,text,step}; step is 1-based or null for unassigned), placement (exactly upNext, doEventually or notYetRun), position (1-based integer within that section, ranked by expected value; use null only if the user requests appending), reason (short string explaining both placement and position, citing VE-EXP/CG-DP/VE-CORR evidence references, or explicitly saying no evidence when guessing), duplicate (boolean), duplicateOf (VE-EXP ID of the existing experiment, e.g. VE-EXP54, if duplicate, otherwise null; a full title is accepted as a legacy fallback). Rank position within each section by expected value, not listing order, unless the user explicitly requests an order. Identify potential duplicates but let me decide whether to add them. Fit the existing step-chain style and the user's placement guidance. Example: {\"experiments\":[{\"title\":\"Test a new hook\",\"steps\":[\"Choose a premise\",\"Create two hooks\",\"Publish and compare\"],\"prompts\":[],\"placement\":\"notYetRun\",\"position\":1,\"reason\":\"no evidence: speculative hook test belongs in notYetRun; first there because its learning value is highest among the speculative ideas\",\"duplicate\":false,\"duplicateOf\":null}]}",
                    PreferDirect: true, AllowEvidence: false, Presentation: ConsultJarvisPresentation.Instant,
                    OfferDiscussFirst: true, DiscussionInstructions: IdeasDiscussionInstructions,
                    ExtractionInstructions: IdeasExtractionInstructions,
                    InlineHost: VideoJarvisHost(track), RestoreInstantDraft: resumeOnly,
                    InlineIsActive: () => _pageVisible && _activeView._track == track,
                    InstantTaskLabel: "Add ideas with Jarvis",
                    InputSettingsScope: "video-experiments:" + track + ":line-up-ideas",
                    InputTitle: "Your ideas and guidance", RequireInput: true,
                    EvidenceProvider: query => _service.GetJarvisEvidenceAsync(query.Username, parent.Id, track),
                    ContextLinkScope: "video-experiments:" + track, EvidenceVersion: "platform-metrics-v5",
                    AutomaticContextLinks: () => ContextLinks.TrackLinksAsync(_auth.CurrentUsername, track),
                    DirectInstructions: "Explicit placements and order in the user's guidance always win over inferred choices. Every reason must explain why BOTH the placement and position were chosen, citing VE-EXP/CG-DP/VE-CORR references, or saying no evidence when guessing. Existing experiments are identified by VE-EXP IDs: return that ID in duplicateOf, not their shortened title. Keep a short assumptions field describing any placement or ordering assumptions.",
                    InputChoice: new("When I don't say", [new("decide", "Let Jarvis decide"), new("notYetRun", "Not Yet Run"), new("doEventually", "Do Eventually")], "decide",
                        choice => choice switch {
                            "notYetRun" => "For ideas without an explicit placement, the user chose Not Yet Run (notYetRun). Rank positions by expected value and state this placement assumption.",
                            "doEventually" => "For ideas without an explicit placement, the user chose Do Eventually (doEventually). Rank positions by expected value and state this placement assumption.",
                            _ => "For ideas without an explicit placement, let Jarvis decide from the linked evidence: strongest expected value to upNext, other well-supported ideas to doEventually, speculative or weakly supported ideas to notYetRun. Rank positions within each section by expected value rather than listing order. Explain placement and position in each reason, cite evidence or say no evidence, and state assumptions."
                        }),
                    RecommendationList: new("experiments", Describe, Validate, "Apply selected ideas"),
                    TryApplySessionRecommendation: async (result, session) => {
                        try {
                        if (_service.IsReadOnly) throw new ReadOnlyDatabaseException("Import ideas on your primary device.");
                        if (_track != track) throw new InvalidOperationException("Return to the original track to import these ideas.");
                        var validated = new List<ClipsExperimentService.IdeaImport>();
                        var errors = new List<string>(); int index = 0;
                        foreach (var item in result.GetProperty("experiments").EnumerateArray()) {
                            index++;
                            if (Validate(item) is { } error) errors.Add($"Item {index}: {error}");
                            else { ParseJarvisIdea(item, out var idea); validated.Add(idea!); }
                        }
                        if (validated.Count == 0) { await DisplayAlert("No valid ideas", errors.Count > 0 ? string.Join("\n", errors) : "Select at least one valid idea.", "OK"); return false; }
                        var operation = await WithUpNextConsentAsync(consent => _service.ImportIdeasAsync(_auth.CurrentUsername, parent.Id, track, validated,
                            new(session.SessionId, _redact($"Topic: {session.Topic}\nDate: {DateTime.Now:yyyy-MM-dd}\n\nIdeas and guidance:\n{session.Input}\n\nConversation:\n{session.Conversation}")), consent));
                        if (!operation.Applied) return false;
                        var imported = operation.Result;
                        await RefreshExperimentTabsAsync();
                        await RequestViewAsync(track, "Lined up", "Loading Lined up...", userInitiated: false);
                        await DisplayAlert("Ideas added", $"{imported.Added} experiment(s) added to {VideoExperimentTracks.Label(track)}." +
                            (errors.Count > 0 ? "\nSkipped:\n" + string.Join("\n", errors) : ""), "OK");
                        return true;
                        }
                        catch (Exception ex) {
                            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Idea import failed: {ex}");
                            await DisplayAlert("Could not add ideas", _redact(ex.Message), "OK");
                            return false;
                        }
                    }));
                if (!resumeOnly && _activeView._track == track) RestoreScroll(0);
            }
            catch { _returningFromConsult = false; throw; }
            finally { if (Navigation.NavigationStack.LastOrDefault() == this) _returningFromConsult = false; }
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Add ideas with Jarvis failed: {ex}");
            await DisplayAlert("Could not consult Jarvis", _redact(ex.Message), "OK");
        }
    }
}
