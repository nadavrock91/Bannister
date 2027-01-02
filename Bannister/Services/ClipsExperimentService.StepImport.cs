using Bannister.Models;
using System.Text.Json;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public sealed record StepImportPrompt(int? Id, string Title, string Text, string StepText);

    public async Task ApplyStepImportAsync(ClipsExperimentItem expected, string track, string title, string description,
        IReadOnlyList<ClipsExperimentPrompt> expectedPrompts, IReadOnlyList<StepImportPrompt> prompts)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Apply experiment revisions on your primary device.");
        VideoExperimentTracks.Validate(track);
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("The revised experiment needs a title and at least one step.");
        await InitAsync(); var conn = await _db.GetConnectionAsync();
        using var notification = ObserveWrite("item", () => expected.ExperimentId, track: track);
        await conn.RunInTransactionAsync(db => {
            var stored = db.Find<ClipsExperimentItem>(expected.Id);
            var parent = db.Find<ClipsExperiment>(expected.ExperimentId);
            if (stored == null || stored.Username != expected.Username || stored.ExperimentId != expected.ExperimentId || parent?.Track != track)
                throw new InvalidOperationException("The original experiment is no longer available in this track.");
            if (stored.Title != expected.Title || stored.Description != expected.Description)
                throw new InvalidOperationException("This experiment changed after the prompt was copied. Cancel and copy a fresh prompt.");
            var current = db.Table<ClipsExperimentPrompt>().Where(p => p.ExperimentItemId == stored.Id).ToList();
            string Signature(IEnumerable<ClipsExperimentPrompt> rows) => JsonSerializer.Serialize(rows.Where(p => !p.IsMigrationMarker)
                .OrderBy(p => p.Id).Select(p => new { p.Id, p.Title, p.PromptText, p.StepText, p.SortOrder }));
            if (Signature(current) != Signature(expectedPrompts))
                throw new InvalidOperationException("The experiment's prompts changed. Cancel and copy a fresh revision prompt.");
            var known = current.Where(p => !p.IsMigrationMarker).ToDictionary(p => p.Id);
            var used = new HashSet<int>();
            foreach (var proposal in prompts) {
                if (proposal.Id is int id && (!known.ContainsKey(id) || !used.Add(id)))
                    throw new ArgumentException("A prompt ID is unknown or repeated in this experiment.");
                if (string.IsNullOrWhiteSpace(proposal.Text) && (proposal.Id == null || !string.IsNullOrWhiteSpace(known[proposal.Id.Value].PromptText)))
                    throw new ArgumentException("A new or changed prompt needs non-empty text.");
                if (proposal.StepText.Length > 0 && !StepTexts(description).Contains(proposal.StepText, StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("A prompt is attached to a step outside the revised list.");
            }
            foreach (var old in known.Values.Where(p => !used.Contains(p.Id))) db.Delete(old);
            for (int n = 0; n < prompts.Count; n++) {
                var proposal = prompts[n]; var prompt = proposal.Id is int id ? known[id] : new ClipsExperimentPrompt {
                    Username = stored.Username, ExperimentItemId = stored.Id };
                prompt.Title = proposal.Title; prompt.PromptText = proposal.Text; prompt.StepText = proposal.StepText; prompt.SortOrder = n;
                if (proposal.Id == null) db.Insert(prompt); else db.Update(prompt);
            }
            if (!current.Any(p => p.IsMigrationMarker)) db.Insert(new ClipsExperimentPrompt {
                Username = stored.Username, ExperimentItemId = stored.Id, IsMigrationMarker = true });
            stored.Title = title.Trim(); stored.Description = description;
            db.Update(stored); SyncExperimentIdea(db, stored, create: false);
        });
    }
}
