using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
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
            return "A duplicate warning must name the existing experiment in duplicateOf.";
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
        idea = new(title, steps, placement, position, prompts);
        return ClipsExperimentService.ValidateIdea(idea);
    }

    private async Task AddIdeasWithJarvisAsync()
    {
        if (_busy || _refreshing) return;
        try {
            string? guidance = await MediaDialogs.TextAsync(this, "Your ideas and guidance", "", multiline: true);
            if (guidance == null) return;
            if (string.IsNullOrWhiteSpace(guidance)) { await DisplayAlert("Ideas required", "Describe your ideas and where they should go.", "OK"); return; }
            string track = _track;
            var parent = await _service.GetActiveExperimentAsync(track);
            if (parent == null) { await DisplayAlert("No series yet", "Create this track's initial series before importing ideas.", "OK"); return; }
            _redact = await ConsultJarvisFlow.RedactorAsync(this, _auth.CurrentUsername);
            var existing = await _service.GetExperimentItemsAsync(_auth.CurrentUsername, parent.Id);
            var settings = await _service.GetQueueSettingsAsync(_auth.CurrentUsername, track);
            string Section(ClipsExperimentItem item) => item.IsDuplicate ? "duplicates" : item.Status switch {
                ClipsExperimentItemStatus.Running => "running", ClipsExperimentItemStatus.Completed => "completed",
                ClipsExperimentItemStatus.Queued => item.QueuePlacement == ClipsExperimentQueuePlacement.UpNext ? "upNext" : "doEventually",
                _ => "notYetRun" };
            var context = _redact($"Video Experiments track: {VideoExperimentTracks.Label(track)} ({(track == VideoExperimentTracks.Vlogs ? "vlog" : "visual story")}). Use only this track.\n" +
                "Your ideas and guidance:\n" + guidance + "\n\nExisting experiments (order is 1-based within each section):\n" +
                JsonSerializer.Serialize(existing.GroupBy(Section).SelectMany(group => group.OrderBy(i => i.SortOrder)
                    .ThenByDescending(i => i.CreatedDate).Select((item, index) => new {
                        id = item.Id, title = item.Title, section = group.Key, order = index + 1,
                        stepsSummary = string.Join(" / ", ClipsExperimentService.StepTexts(item.Description).Take(4)).TruncateForIdeaContext(600)
                    })), new JsonSerializerOptions { WriteIndented = true }) +
                $"\nToday's Up Next limit: {Math.Max(0, settings.GetLimit(DateTime.Today.DayOfWeek))}. Existing cap rules still apply; overflow goes to Do Eventually.\n" +
                "Use these ideas and guidance, avoid unintended duplicates, and match the style of the existing step chains. Never mix tracks.");
            ConsultJarvisRecommendationItem Describe(JsonElement item) {
                var lines = new List<string>();
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                    lines.AddRange(steps.EnumerateArray().Select((s, index) => $"{index + 1}. {(s.ValueKind == JsonValueKind.String ? s.GetString() : "Invalid step")}"));
                lines.Add("Reason: " + IdeaText(item, "reason"));
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("prompts", out var prompts) && prompts.ValueKind == JsonValueKind.Array)
                    foreach (var prompt in prompts.EnumerateArray()) lines.Add("Prompt: " + (prompt.ValueKind == JsonValueKind.String ? prompt.GetString() : IdeaText(prompt, "text")));
                string duplicateOf = IdeaText(item, "duplicateOf");
                if (string.IsNullOrWhiteSpace(duplicateOf)) duplicateOf = existing.FirstOrDefault(i =>
                    string.Equals(i.Title.Trim(), IdeaText(item, "title").Trim(), StringComparison.OrdinalIgnoreCase))?.Title ?? "";
                return new(string.IsNullOrWhiteSpace(IdeaText(item, "title")) ? "Untitled experiment" : IdeaText(item, "title"), lines,
                    [new("title", "Title"), new("placement", "Placement", ConsultJarvisFieldKind.Choice, IdeaPlacements),
                     new("position", "Position in section (optional)", ConsultJarvisFieldKind.Integer)],
                    string.IsNullOrWhiteSpace(duplicateOf) ? null : "Possible duplicate of: " + duplicateOf);
            }
            // Different guidance starts a distinct saved discussion; repeating the same
            // guidance can resume its unfinished session without loading an older brief.
            string guidanceKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(guidance)));
            _returningFromConsult = true;
            try {
                await Navigation.PushAsync(new ConsultJarvisPage(new ConsultJarvisRequest(
                    Username: _auth.CurrentUsername, SessionKey: $"video-experiments:{track}:{parent.Id}:line-up-ideas:{guidanceKey}",
                    Topic: $"Add experiment ideas / {VideoExperimentTracks.Label(track)}", Context: context, PointIds: [],
                    RecommendationSchema: "Return one JSON object with an experiments array. Each experiment has title (non-empty string), steps (ordered array of non-empty unnumbered strings), optional prompts (array of objects {title,text,step}; step is 1-based or null for unassigned), placement (exactly upNext, doEventually or notYetRun), optional position (1-based integer within that section, or null to append), reason (short string), duplicate (boolean), duplicateOf (existing experiment title if duplicate, otherwise null). Preserve the requested idea order. Identify potential duplicates but let me decide whether to add them. Fit the existing step-chain style and the user's placement guidance. Example: {\"experiments\":[{\"title\":\"Test a new hook\",\"steps\":[\"Choose a premise\",\"Create two hooks\",\"Publish and compare\"],\"prompts\":[],\"placement\":\"notYetRun\",\"position\":null,\"reason\":\"Tests the idea before scaling\",\"duplicate\":false,\"duplicateOf\":null}]}",
                    PreferDirect: true, AllowEvidence: false,
                    DirectInstructions: "Honor placements explicitly supplied in the ideas and guidance. When an idea has no placement, default to notYetRun and state that assumption. Do not assume upNext. The existing daily Up Next limit applies; its overflow goes to doEventually, preserving the given order. State any placement or ordering assumptions briefly in the assumptions field.",
                    RecommendationList: new("experiments", Describe, item => ParseJarvisIdea(item, out _), "Apply selected ideas"),
                    TryApplyRecommendation: async result => {
                        try {
                        if (_service.IsReadOnly) throw new ReadOnlyDatabaseException("Import ideas on your primary device.");
                        if (_track != track) throw new InvalidOperationException("Return to the original track to import these ideas.");
                        var validated = new List<ClipsExperimentService.IdeaImport>();
                        var errors = new List<string>(); int index = 0;
                        foreach (var item in result.GetProperty("experiments").EnumerateArray()) {
                            index++;
                            if (ParseJarvisIdea(item, out var idea) is { } error) errors.Add($"Item {index}: {error}");
                            else validated.Add(idea!);
                        }
                        if (validated.Count == 0) { await DisplayAlert("No valid ideas", errors.Count > 0 ? string.Join("\n", errors) : "Select at least one valid idea.", "OK"); return false; }
                        var imported = await _service.ImportIdeasAsync(_auth.CurrentUsername, parent.Id, track, validated);
                        await RefreshExperimentTabsAsync();
                        await RequestViewAsync(track, "Lined up", "Loading Lined up...", userInitiated: false);
                        await DisplayAlert("Ideas added", $"{imported.Added} experiment(s) added to {VideoExperimentTracks.Label(track)}." +
                            (imported.UpNextOverflow > 0 ? $" The daily Up Next limit moved {imported.UpNextOverflow} experiment(s) to Do Eventually." : "") +
                            (errors.Count > 0 ? "\nSkipped:\n" + string.Join("\n", errors) : ""), "OK");
                        return true;
                        }
                        catch (Exception ex) {
                            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Idea import failed: {ex}");
                            await DisplayAlert("Could not add ideas", _redact(ex.Message), "OK");
                            return false;
                        }
                    })));
            }
            catch { _returningFromConsult = false; throw; }
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Add ideas with Jarvis failed: {ex}");
            await DisplayAlert("Could not consult Jarvis", _redact(ex.Message), "OK");
        }
    }
}

internal static class ExperimentIdeaContextText
{
    internal static string TruncateForIdeaContext(this string value, int maximum) => value.Length <= maximum ? value : value[..maximum] + "...";
}
