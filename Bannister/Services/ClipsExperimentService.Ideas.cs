using Bannister.Models;

namespace Bannister.Services;

public partial class ClipsExperimentService
{
    public sealed record IdeaPrompt(string Title, string Text, int? Step = null);
    public sealed record IdeaImport(string Title, IReadOnlyList<string> Steps, string Placement,
        int? Position = null, IReadOnlyList<IdeaPrompt>? Prompts = null);
    public sealed record IdeaImportResult(int Added, int UpNextOverflow);

    public static string? ValidateIdea(IdeaImport idea)
    {
        if (string.IsNullOrWhiteSpace(idea.Title)) return "Empty title: enter an experiment title.";
        if (idea.Placement is not ("upNext" or "doEventually" or "notYetRun"))
            return $"Unknown placement '{idea.Placement}'. Choose upNext, doEventually or notYetRun.";
        if (idea.Position is <= 0) return "Position must be a whole number starting at 1, or blank to append.";
        if (idea.Steps == null || idea.Steps.Count == 0 || idea.Steps.Any(string.IsNullOrWhiteSpace))
            return "Steps must be an ordered list of non-empty text entries.";
        if (idea.Prompts?.Any(p => string.IsNullOrWhiteSpace(p.Text) || p.Step is <= 0 || p.Step > idea.Steps.Count) == true)
            return "Each prompt needs text and an optional step number within the experiment's step list.";
        return null;
    }

    /// <summary>Adds a reviewed batch and its prompts atomically, without changing track storage.</summary>
    public async Task<IdeaImportResult> ImportIdeasAsync(string username, int parentId, string track, IReadOnlyList<IdeaImport> proposals)
    {
        if (IsReadOnly) throw new ReadOnlyDatabaseException("Import ideas on your primary device.");
        VideoExperimentTracks.Validate(track);
        if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("A user is required.");
        foreach (var proposal in proposals)
            if (ValidateIdea(proposal) is { } error) throw new ArgumentException(error);
        var ideas = proposals.Select(p => p with { Steps = p.Steps.ToArray(), Prompts = p.Prompts?.ToArray() }).ToArray();
        if (ideas.Length == 0) return new(0, 0);
        await InitAsync();
        var settings = await GetQueueSettingsAsync(username, track);
        int limit = Math.Max(0, settings.GetLimit(DateTime.Today.DayOfWeek));
        var conn = await _db.GetConnectionAsync();
        int overflow = 0;
        using var notification = ObserveWrite("item", () => parentId);
        await conn.RunInTransactionAsync(db => {
            var parent = db.Find<ClipsExperiment>(parentId);
            if (parent == null || parent.IsArchived || parent.Track != track)
                throw new InvalidOperationException("The original track's series changed or was removed. Reopen Add ideas with Jarvis.");
            var existing = db.Table<ClipsExperimentItem>().Where(i => i.Username == username && i.ExperimentId == parentId)
                .ToList().OrderBy(i => i.SortOrder).ThenByDescending(i => i.CreatedDate).ToList();
            var queued = existing.Where(i => !i.IsDuplicate && i.Status == ClipsExperimentItemStatus.Queued).ToList();
            for (int n = 0; n < queued.Count; n++)
                if (queued[n].QueuePlacement is not (ClipsExperimentQueuePlacement.UpNext or ClipsExperimentQueuePlacement.Eventually))
                    queued[n].QueuePlacement = n < limit ? ClipsExperimentQueuePlacement.UpNext : ClipsExperimentQueuePlacement.Eventually;
            var upNext = queued.Where(i => i.QueuePlacement == ClipsExperimentQueuePlacement.UpNext).ToList();
            var eventually = queued.Where(i => i.QueuePlacement == ClipsExperimentQueuePlacement.Eventually).ToList();
            var unrun = existing.Where(i => !i.IsDuplicate && i.Status == ClipsExperimentItemStatus.NotYetRun).ToList();
            var added = new List<(IdeaImport Idea, ClipsExperimentItem Item, int Index)>();
            for (int index = 0; index < ideas.Length; index++) {
                var idea = ideas[index];
                var steps = idea.Steps.Select(s => s.ReplaceLineEndings(" ").Trim()).ToList();
                var item = new ClipsExperimentItem { Username = username, ExperimentId = parentId, Title = idea.Title.Trim(),
                    Description = string.Join("\n", steps.Select((s, n) => $"{n + 1}. {s}")),
                    Status = idea.Placement == "notYetRun" ? ClipsExperimentItemStatus.NotYetRun : ClipsExperimentItemStatus.Queued,
                    QueuePlacement = idea.Placement == "upNext" ? ClipsExperimentQueuePlacement.UpNext : ClipsExperimentQueuePlacement.Eventually,
                    IsQueued = idea.Placement != "notYetRun", IsExplicitlyNotYetRun = idea.Placement == "notYetRun",
                    IsQueueParked = idea.Placement == "doEventually" };
                InsertNumberedItem(db, item);
                db.Insert(new ClipsExperimentPrompt { Username = username, ExperimentItemId = item.Id, IsMigrationMarker = true });
                int order = 0;
                foreach (var prompt in idea.Prompts ?? []) db.Insert(new ClipsExperimentPrompt {
                    Username = username, ExperimentItemId = item.Id, Title = string.IsNullOrWhiteSpace(prompt.Title) ? "Prompt" : prompt.Title.Trim(),
                    PromptText = prompt.Text, StepText = prompt.Step is int step ? steps[step - 1] : "", SortOrder = order++ });
                added.Add((idea, item, index));
            }
            void Insert(List<ClipsExperimentItem> destination, string placement)
            {
                int last = -1;
                foreach (var row in added.Where(a => a.Idea.Placement == placement).OrderBy(a => a.Idea.Position ?? int.MaxValue).ThenBy(a => a.Index)) {
                    int position = row.Idea.Position is int requested ? Math.Clamp(Math.Max(requested - 1, last + 1), 0, destination.Count) : destination.Count;
                    destination.Insert(position, row.Item); last = position;
                }
            }
            Insert(upNext, "upNext"); Insert(eventually, "doEventually"); Insert(unrun, "notYetRun");
            foreach (var item in upNext) item.IsQueueParked = false;
            while (upNext.Count < limit) {
                var next = eventually.FirstOrDefault(i => !i.IsQueueParked);
                if (next == null) break;
                eventually.Remove(next); upNext.Add(next);
            }
            if (upNext.Count > limit) {
                var extras = upNext.Skip(limit).ToList(); overflow = extras.Count;
                upNext.RemoveRange(limit, extras.Count);
                foreach (var item in extras) { item.QueuePlacement = ClipsExperimentQueuePlacement.Eventually; item.IsQueueParked = false; }
                eventually.InsertRange(0, extras);
            }
            NormalizeQueueList(upNext, ClipsExperimentQueuePlacement.UpNext);
            NormalizeQueueList(eventually, ClipsExperimentQueuePlacement.Eventually);
            for (int n = 0; n < unrun.Count; n++) unrun[n].SortOrder = n;
            foreach (var item in upNext.Concat(eventually).Concat(unrun)) db.Update(item);
        });
        return new(ideas.Length, overflow);
    }
}
