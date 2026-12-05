using System.Globalization;
using Bannister.Models;
using Bannister.Views;

namespace Bannister.Services;

public static class TaskDevWorkflowItemSource
{
    public const string SourceKey = "sequence-tasks";

    public static void Register(
        DevWorkflowService workflows,
        SequenceTaskService sequences,
        TaskService tasks,
        TaskCompletionService completion,
        AuthService auth,
        IdeasService ideas)
    {
        workflows.RegisterItemSource(new DevItemSourceDefinition(
            SourceKey,
            "Task sequences",
            [
                new("next", "Next task"),
                new("pending", "Pending sequence tasks"),
                new("candidates", "Candidates"),
                new("bundle-pool", "Bundle pool")
            ],
            [new("brief", "Brief")],
            [new("complete", "Complete task")],
            async context => (await sequences.GetActiveGroupsAsync())
                .Select(group => new DevItemSourceScope(
                    group.Id.ToString(CultureInfo.InvariantCulture), group.Name))
                .ToList(),
            async (context, scopeKey, query) =>
                await ReadAsync(context, scopeKey, query, sequences, tasks),
            async (context, _, itemKey, field, value) =>
            {
                if (!string.Equals(field, "brief", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"This source cannot set '{field}'.");
                int taskId = ParseId(itemKey, "task");
                await tasks.SetBriefAsync(context.Username, taskId, value);
            },
            async (context, scopeKey, itemKey, action) =>
            {
                if (!string.Equals(action, "complete", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"This source cannot run '{action}'.");
                int groupId = ParseId(scopeKey, "sequence group");
                int taskId = ParseId(itemKey, "task");
                var links = await sequences.GetLinksAsync(groupId);
                if (!links.Any(link => link.TaskItemId == taskId))
                {
                    await sequences.AddTaskItemAsync(groupId, taskId);
                    await sequences.RemoveCandidateAsync(groupId, taskId);
                }
                await completion.CompleteWithCommitmentAsync(context.Username, taskId);
            },
            async (context, _, searchText) =>
            {
                string search = (searchText ?? "").ReplaceLineEndings("\n").Trim();
                var active = await tasks.GetActiveTasksAsync(context.Username);
                return active.Where(task => search.Length == 0 ||
                        task.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        (task.Notes ?? "").Contains(search, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(task => task.Priority <= 0)
                    .ThenByDescending(task => task.Priority)
                    .ThenByDescending(task => task.CreatedAt)
                    .Select(task => ToItem(task, task.Category, 0, "added"))
                    .ToList();
            },
            async (context, scopeKey, page) =>
            {
                int groupId = ParseId(scopeKey, "sequence group");
                var group = (await sequences.GetActiveGroupsAsync())
                    .FirstOrDefault(item => item.Id == groupId) ??
                    throw new InvalidOperationException(
                        "The selected task sequence no longer exists.");
                var task = await TaskCreationHelper.ShowCreateTaskAsync(
                    page, auth, tasks, ideas);
                if (task == null) return null;
                if (!string.Equals(task.Username, context.Username,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "The created item belongs to a different user.");
                await sequences.AddCandidateAsync(groupId, task.Id);
                return ToItem(task, group.Name, 0, "candidate");
            },
            async (context, scopeKey, fields) =>
            {
                int groupId = ParseId(scopeKey, "sequence group");
                var group = (await sequences.GetActiveGroupsAsync())
                    .FirstOrDefault(item => item.Id == groupId) ??
                    throw new InvalidOperationException(
                        "The selected task sequence no longer exists.");
                string title = Field(fields, "title");
                if (string.IsNullOrWhiteSpace(title))
                    throw new InvalidOperationException("A title is required to create an item.");
                string notes = Field(fields, "notes");
                string brief = Field(fields, "brief");
                int priority = int.TryParse(Field(fields, "priority"), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int parsedPriority)
                    ? parsedPriority
                    : 0;

                var linkedTasks = new List<TaskItem>();
                foreach (var link in await sequences.GetLinksAsync(groupId))
                {
                    var linked = await tasks.GetTaskAsync(context.Username, link.TaskItemId);
                    if (linked != null) linkedTasks.Add(linked);
                }
                string category = linkedTasks
                    .Where(task => !string.IsNullOrWhiteSpace(task.Category))
                    .GroupBy(task => task.Category, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(categories => categories.Count())
                    .ThenBy(categories => linkedTasks.FindIndex(task =>
                        string.Equals(task.Category, categories.Key,
                            StringComparison.OrdinalIgnoreCase)))
                    .Select(categories => categories.First().Category)
                    .FirstOrDefault() ?? "";

                var task = await tasks.CreateTaskAsync(
                    context.Username, title.Trim(), category, priority, notes: notes);
                task.Brief = brief;
                task.BriefUpdatedAt = DateTime.UtcNow;
                await tasks.UpdateTaskAsync(task);
                await sequences.AddCandidateAsync(groupId, task.Id);
                return ToItem(task, group.Name, 0, "new");
            }));
    }

    private static async Task<IReadOnlyList<DevItemSourceItem>> ReadAsync(
        DevItemSourceContext context,
        string scopeKey,
        string query,
        SequenceTaskService sequences,
        TaskService tasks)
    {
        int groupId = ParseId(scopeKey, "sequence group");
        var group = (await sequences.GetActiveGroupsAsync()).FirstOrDefault(item => item.Id == groupId) ??
                    throw new InvalidOperationException("The selected task sequence no longer exists.");
        var active = await tasks.GetActiveTasksAsync(context.Username);
        var activeById = active.ToDictionary(task => task.Id);
        var links = await sequences.GetLinksAsync(groupId);
        var pending = links
            .Where(link => !link.IsPendingTest && activeById.ContainsKey(link.TaskItemId))
            .OrderBy(link => link.SortOrder)
            .ToList();
        var linkedIds = links.Select(link => link.TaskItemId).ToHashSet();
        var candidates = (await sequences.GetCandidatesAsync(groupId))
            .Select(candidate => activeById.GetValueOrDefault(candidate.TaskItemId))
            .Where(task => task != null && !linkedIds.Contains(task.Id))
            .Cast<TaskItem>()
            .OrderBy(task => task.Priority <= 0)
            .ThenByDescending(task => task.Priority)
            .ThenByDescending(task => task.CreatedAt)
            .ToList();

        var result = new List<DevItemSourceItem>();
        if (query is "next" or "bundle-pool")
        {
            var next = pending.FirstOrDefault();
            if (next != null)
                result.Add(ToItem(activeById[next.TaskItemId], group.Name, next.SortOrder + 1, "next"));
        }
        if (query is "pending" or "bundle-pool")
        {
            var sequenceLinks = query == "bundle-pool" ? pending.Skip(1) : pending;
            result.AddRange(sequenceLinks.Select(link => ToItem(
                activeById[link.TaskItemId], group.Name, link.SortOrder + 1, "sequence")));
        }
        if (query is "candidates" or "bundle-pool")
            result.AddRange(candidates.Select(task => ToItem(task, group.Name, 0, "candidate")));
        if (query is not ("next" or "pending" or "candidates" or "bundle-pool"))
            throw new InvalidOperationException($"Unknown item query '{query}'.");
        return result;
    }

    private static DevItemSourceItem ToItem(TaskItem task, string group, int position, string role) =>
        new(task.Id.ToString(CultureInfo.InvariantCulture), task.Title, group,
            new Dictionary<string, DevWorkflowListValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["task_id"] = new(task.Id.ToString(CultureInfo.InvariantCulture), null),
                ["notes"] = new(task.Notes, null),
                ["category"] = new(task.Category, null),
                ["priority"] = new(task.Priority.ToString(CultureInfo.InvariantCulture), null),
                ["sequence_position"] = new(position > 0 ? position.ToString(CultureInfo.InvariantCulture) : "", null),
                ["role"] = new(role, null),
                ["brief"] = new(task.Brief, null),
                ["brief_updated_at"] = new(task.BriefUpdatedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "", null)
            });

    private static int ParseId(string value, string label) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id > 0
            ? id
            : throw new InvalidOperationException($"The {label} identifier is invalid.");

    private static string Field(
        IReadOnlyDictionary<string, string> fields, string name) =>
        fields.FirstOrDefault(pair => string.Equals(
            pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value?
            .ReplaceLineEndings("\n").Trim() ?? "";
}
