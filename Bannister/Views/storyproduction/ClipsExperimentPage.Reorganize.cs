using System.Text.Json;
using System.Text.RegularExpressions;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private static readonly ConsultJarvisChoice[] ReorganizationSections = [
        new("upNext", "Up Next"), new("doEventually", "Do Eventually"),
        new("notYetRun", "Not Yet Run"), new("notRelevant", "Not relevant") ];
    private static string SectionLabel(string code) => ReorganizationSections.FirstOrDefault(c => c.Value == code)?.Label ?? code;

    internal static string? ParseReorganization(JsonElement item, out ClipsExperimentService.ExperimentMove? move)
    {
        move = null;
        var reference = Regex.Match(IdeaText(item, "experiment").Trim(), @"^VE-EXP([1-9]\d*)$", RegexOptions.IgnoreCase);
        if (!reference.Success || !int.TryParse(reference.Groups[1].Value, out int id))
            return "Use an experiment reference such as VE-EXP54.";
        if (!item.TryGetProperty("position", out var position) || position.ValueKind != JsonValueKind.Number || !position.TryGetInt32(out int number) || number < 1)
            return "Position must be a whole number starting at 1.";
        string reason = IdeaText(item, "reason");
        if (!reason.Contains("no evidence", StringComparison.OrdinalIgnoreCase) &&
            !Regex.IsMatch(reason, @"\b(?:VE-(?:EXP|CORR)|CG-DP)\d+\b", RegexOptions.IgnoreCase))
            return "The reason must cite VE-EXP, CG-DP or VE-CORR evidence, or say 'no evidence'.";
        move = new(id, IdeaText(item, "section").Trim(), number, reason);
        return ClipsExperimentService.ValidateMove(move);
    }

    private async Task ReorganizeWithJarvisAsync(bool resumeOnly = false)
    {
        if (_service.IsReadOnly || _busy || _refreshing) return;
        string track = _track;
        try {
            var parent = await _service.GetActiveExperimentAsync(track);
            if (parent == null) { await DisplayAlert("No series yet", "Create a series for this track first.", "OK"); return; }
            _redact = await ConsultJarvisFlow.RedactorAsync(this, _auth.CurrentUsername);
            var existing = await _service.GetExperimentItemsAsync(_auth.CurrentUsername, parent.Id);
            var eligible = existing.Where(ClipsExperimentService.IsLineupExperiment).ToDictionary(i => i.Id);
            if (eligible.Count == 0) { await DisplayAlert("Nothing lined up", "There are no Up Next, Do Eventually, Not Yet Run or Not relevant experiments to reorganize.", "OK"); return; }
            var positions = eligible.Values.GroupBy(ClipsExperimentService.ExperimentSectionCode)
                .SelectMany(g => g.OrderBy(i => i.SortOrder).ThenByDescending(i => i.CreatedDate).ThenBy(i => i.Id)
                    .Select((item, index) => (item.Id, Position: index + 1))).ToDictionary(p => p.Id, p => p.Position);
            string? Validate(JsonElement item) {
                if (ParseReorganization(item, out var move) is { } error) return error;
                return eligible.ContainsKey(move!.Id) ? null : $"Unknown or ineligible experiment VE-EXP{move.Id} in this track. Running, Completed and Duplicates cannot be reorganized.";
            }
            ConsultJarvisRecommendationItem Describe(JsonElement item) {
                var reference = Regex.Match(IdeaText(item, "experiment").Trim(), @"^VE-EXP([1-9]\d*)$", RegexOptions.IgnoreCase);
                var found = reference.Success && int.TryParse(reference.Groups[1].Value, out int id) ? eligible.GetValueOrDefault(id) : null;
                string from = found == null ? "Unknown experiment" : $"{SectionLabel(ClipsExperimentService.ExperimentSectionCode(found))} #{positions[found.Id]}";
                string target = SectionLabel(IdeaText(item, "section"));
                string position = item.TryGetProperty("position", out var value) ? value.ToString() : "?";
                return new(found?.Title ?? IdeaText(item, "experiment"),
                    [$"from {from} → to {target} #{position}", "Reason: " + IdeaText(item, "reason")],
                    [new("section", "Target section", ConsultJarvisFieldKind.Choice, ReorganizationSections),
                     new("position", "Position in section", ConsultJarvisFieldKind.Integer), new("reason", "Reason")]);
            }
            _returningFromConsult = true;
            await ConsultJarvisPage.OpenAsync(this, new ConsultJarvisRequest(
                Username: _auth.CurrentUsername, SessionKey: $"video-experiments:{track}:{parent.Id}:reorganize",
                Topic: "Reorganize Video Experiments / " + VideoExperimentTracks.Label(track),
                Context: $"Reorganize the existing {VideoExperimentTracks.Label(track)} lineup. Do not create experiments or change their steps/prompts. Propose only meaningful changes.\nEligible references in this review: " + string.Join(", ", eligible.Keys.Select(id => $"VE-EXP{id}")),
                PointIds: [], PreferDirect: true, AllowEvidence: false, Presentation: ConsultJarvisPresentation.Instant,
                InlineHost: VideoJarvisHost(track), RestoreInstantDraft: resumeOnly,
                InlineIsActive: () => _pageVisible && _activeView._track == track,
                InstantTaskLabel: "Reorganize with Jarvis",
                InputSettingsScope: "video-experiments:" + track + ":reorganize",
                InputTitle: "Guidance (optional)", RequireInput: false,
                EvidenceProvider: query => _service.GetJarvisEvidenceAsync(query.Username, parent.Id, track),
                ContextLinkScope: "video-experiments:" + track, EvidenceVersion: "reorganize-not-relevant-v1",
                AutomaticContextLinks: () => ContextLinks.TrackLinksAsync(_auth.CurrentUsername, track),
                DirectInstructions: "Reorganize only the eligible existing VE-EXP references. Never propose changes to running, completed or duplicate experiments. Honor explicit guidance; otherwise prioritize expected value using the linked results, Context Game points and correlations. Weak ideas can stay Not Yet Run; ideas the user does not plan to run belong in notRelevant. Set positions within each destination section relative to existing items, strongest expected value first unless the guidance specifies otherwise. Respect today's Up Next limit; overflow goes to doEventually. Explain placement and position with evidence citations or say no evidence. Return only experiments whose section/order should change, at most one change per experiment. Include assumptions.",
                RecommendationSchema: "Return a JSON object with changes (array) and assumptions (array of short strings). Each change has experiment (VE-EXP ID string, e.g. VE-EXP54), section (exactly upNext / doEventually / notYetRun / notRelevant), position (positive 1-based integer in the destination section), reason (explain section and position, citing VE-EXP/CG-DP/VE-CORR references or saying no evidence). No new experiments. Example: {\"changes\":[{\"experiment\":\"VE-EXP54\",\"section\":\"notRelevant\",\"position\":1,\"reason\":\"no evidence: this method is outside the stated goal\"}],\"assumptions\":[]}",
                RecommendationList: new("changes", Describe, Validate, "Apply selected changes"),
                TryApplySessionRecommendation: async (result, _) => {
                    try {
                        if (_track != track) throw new InvalidOperationException("Return to the original track before applying these changes.");
                        var moves = new List<ClipsExperimentService.ExperimentMove>();
                        foreach (var item in result.GetProperty("changes").EnumerateArray()) {
                            if (Validate(item) is { } error) throw new ArgumentException(error);
                            ParseReorganization(item, out var move); moves.Add(move!);
                        }
                        if (moves.Count == 0) throw new ArgumentException("Select at least one valid change.");
                        var applied = await _service.ReorganizeExperimentsAsync(_auth.CurrentUsername, parent.Id, track, moves);
                        await RefreshExperimentTabsAsync();
                        await DisplayAlert("Experiments reorganized", $"{applied.Changed} changes applied." +
                            (applied.UpNextOverflow > 0 ? $" {applied.UpNextOverflow} experiment(s) overflowed to Do Eventually." : ""), "OK");
                        return true;
                    }
                    catch (Exception ex) {
                        System.Diagnostics.Debug.WriteLine($"[Video Experiments] Reorganization failed: {ex.GetType().Name}");
                        await DisplayAlert("Could not reorganize", _redact(ex.Message), "OK"); return false;
                    }
                }));
            if (!resumeOnly && _activeView._track == track) RestoreScroll(0);
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Reorganize with Jarvis failed: {ex.GetType().Name}");
            await DisplayAlert("Could not consult Jarvis", _redact(ex.Message), "OK");
        }
        finally { if (Navigation.NavigationStack.LastOrDefault() == this) _returningFromConsult = false; }
    }
}
