using System.Globalization;
using System.Text;
using System.Text.Json;
using Bannister.Models;
using Bannister.Services;
using Microsoft.Maui.Storage;

namespace Bannister.Views;

public partial class WebsiteBuilderPage
{
    private sealed record WorkflowImportProjectChoice(
        string Label, DevWorkflowProject? Project, bool CreateNew)
    {
        public override string ToString() => Label;
    }

    private sealed class WorkflowImportPreviewItem
    {
        public required string Key { get; init; }
        public required string Label { get; init; }
        public required string Kind { get; init; }
        public required string SourceSummary { get; init; }
        public required string TargetSummary { get; init; }
        public required bool HasSource { get; init; }
        public required bool HasTarget { get; init; }
        public Picker? ModePicker { get; set; }
    }

    private async Task MoveWorkflowDataToDevWorkflowAsync()
    {
        var websiteProject = await GetCurrentProjectOrAlertAsync();
        if (websiteProject == null) return;

        string username = _auth.CurrentUsername;
        var projects = await _devWorkflowService.GetProjectsAsync(username);
        DevWorkflowProject? folderMatch = null;
        string websiteFolder = NormalizeFolderForMatch(websiteProject.CodebasePath);
        if (websiteFolder.Length > 0)
        {
            foreach (var project in projects)
            {
                string folder = NormalizeFolderForMatch(
                    await _devWorkflowService.GetProjectFolderAsync(project.Id));
                if (string.Equals(websiteFolder, folder, StringComparison.OrdinalIgnoreCase))
                {
                    folderMatch = project;
                    break;
                }
            }
        }

        var choice = await ShowWorkflowImportProjectPickerAsync(
            websiteProject, projects, folderMatch);
        if (choice == null) return;

        DevWorkflowProject target;
        bool createdTarget = choice.CreateNew;
        if (choice.CreateNew)
        {
            var globals = await _devWorkflowService.GetGlobalConstraintsAsync(username);
            target = await _devWorkflowService.CreateProjectWithConstraintsAsync(
                new DevWorkflowProject
                {
                    Username = username,
                    Name = string.IsNullOrWhiteSpace(websiteProject.Title)
                        ? "Website project"
                        : websiteProject.Title.Trim(),
                    SortOrder = projects.Count == 0 ? 0 : projects.Max(item => item.SortOrder) + 1
                },
                globals.Select(item => item.Id).ToList());
            if (!string.IsNullOrWhiteSpace(websiteProject.CodebasePath))
                await _devWorkflowService.SetProjectFolderAsync(
                    target.Id, websiteProject.CodebasePath.Trim());
        }
        else
        {
            target = choice.Project!;
        }

        string sourceKey = $"website-project:{websiteProject.Id}";
        var marker = await _devWorkflowService.GetProjectImportMarkerAsync(
            username, sourceKey, target.Id);
        if (marker != null && !await ShowWorkflowImportConfirmationAsync(
                "Already imported",
                $"This Website Builder project was already imported into {target.Name} on " +
                $"{marker.ImportedAt.ToLocalTime():yyyy-MM-dd HH:mm}. Import it again? " +
                "Merges will skip duplicate log text and list titles.",
                "Import again"))
            return;

        DateTime importTime = DateTime.UtcNow;
        var memory = BuildWebsiteWorkflowMemoryImport(websiteProject, importTime);
        var variables = new List<DevProjectVariableImportItem>
        {
            new("site_url", websiteProject.SiteUrl ?? ""),
            new("deploy_check_url", websiteProject.DeploymentUrl ?? ""),
            new("deploy_command", websiteProject.DeployCommand ?? "")
        };
        string projectContext = !string.IsNullOrWhiteSpace(websiteProject.VisionRefined)
            ? websiteProject.VisionRefined
            : websiteProject.VisionRaw ?? "";

        var configuredMemory = await ShowWorkflowImportPreviewAsync(
            target, memory, variables, projectContext);
        if (configuredMemory == null)
        {
            if (createdTarget) await _devWorkflowService.DeleteProjectAsync(target);
            return;
        }

        var result = await _devWorkflowService.ImportProjectAsync(new DevProjectImportRequest(
            username,
            target.Id,
            sourceKey,
            importTime,
            configuredMemory,
            variables,
            projectContext));

        await ShowWorkflowImportSummaryAsync(target.Name, result);
        await _devWorkflowService.SetLastUsedProjectIdAsync(target.Id);
        _embeddedDevWorkflowBody.IsVisible = true;
        _embeddedDevWorkflowToggle.Text = "Collapse";
        Preferences.Default.Set("website_builder_dev_workflow_expanded", true);
        await ActivateEmbeddedDevWorkflowAsync(websiteProject, target.Id);
    }

    private async Task<WorkflowImportProjectChoice?> ShowWorkflowImportProjectPickerAsync(
        WebsiteProject websiteProject,
        IReadOnlyList<DevWorkflowProject> projects,
        DevWorkflowProject? folderMatch)
    {
        var choices = projects.Select(project => new WorkflowImportProjectChoice(
                project == folderMatch ? $"{project.Name} (folder match)" : project.Name,
                project,
                false))
            .ToList();
        var createChoice = new WorkflowImportProjectChoice(
            $"Create new project: {websiteProject.Title}", null, true);
        choices.Add(createChoice);

        var picker = (new Picker
        {
            Title = "Dev Workflow project",
            ItemsSource = choices,
            SelectedItem = folderMatch == null
                ? createChoice
                : choices.First(item => item.Project?.Id == folderMatch.Id)
        }).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        var body = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                ImportLabel(
                    "Choose where this Website Builder project's workflow history should go. " +
                    "The website data will not be changed or cleared.", ThemeKey.CardText2),
                picker
            }
        };
        var select = CreatePrimaryButton("Preview import", ThemeKey.SuccessButtonBackground);
        var cancel = CreateSecondaryButton("Cancel");
        var footer = ImportButtonRow(select, cancel);
        var completion = new TaskCompletionSource<WorkflowImportProjectChoice?>();
        ViewportPopupHandle? popup = null;
        void Complete(WorkflowImportProjectChoice? value)
        {
            if (!completion.TrySetResult(value)) return;
            popup?.Close();
        }
        select.Clicked += (_, _) => Complete(picker.SelectedItem as WorkflowImportProjectChoice);
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(this, body, footer, ImportHeader("Move data to Dev Workflow"),
            maximumWidth: 700, maximumHeight: 520);
        return await completion.Task;
    }

    private async Task<IReadOnlyList<DevProjectMemoryImportItem>?> ShowWorkflowImportPreviewAsync(
        DevWorkflowProject target,
        IReadOnlyList<DevProjectMemoryImportItem> memory,
        IReadOnlyList<DevProjectVariableImportItem> variables,
        string projectContext)
    {
        var existingMemory = (await _devWorkflowService.GetProjectMemoryAsync(
                _auth.CurrentUsername, target.Id))
            .ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        var definitions = await _devWorkflowService.GetVariableDefinitionsAsync(
            _auth.CurrentUsername, includeArchived: true);
        var values = await _devWorkflowService.GetProjectVariableValuesAsync(
            _auth.CurrentUsername, target.Id);

        var previews = new List<WorkflowImportPreviewItem>();
        var content = new VerticalStackLayout { Spacing = 12 };
        content.Children.Add(ImportLabel(
            $"Target: {target.Name}\nReview every source and target value. Nothing is written until Apply import.",
            ThemeKey.CardText2));

        foreach (var item in memory)
        {
            existingMemory.TryGetValue(item.Key, out var existing);
            bool hasSource = HasWorkflowImportValue(item.Kind, item.Value);
            bool hasTarget = existing != null && HasWorkflowImportValue(existing.Kind, existing.Value);
            var preview = new WorkflowImportPreviewItem
            {
                Key = item.Key,
                Label = item.DisplayLabel.Length > 0 ? item.DisplayLabel : item.Key,
                Kind = item.Kind,
                SourceSummary = SummarizeWorkflowImportValue(item.Kind, item.Value),
                TargetSummary = existing == null
                    ? "Empty"
                    : SummarizeWorkflowImportValue(existing.Kind, existing.Value),
                HasSource = hasSource,
                HasTarget = hasTarget
            };
            content.Children.Add(CreateWorkflowImportPreviewCard(preview));
            previews.Add(preview);
        }

        foreach (var variable in variables)
        {
            var definition = definitions.FirstOrDefault(item => string.Equals(
                item.Name, variable.Name, StringComparison.OrdinalIgnoreCase));
            string existing = definition != null && values.TryGetValue(definition.Id, out string? value)
                ? value
                : "";
            content.Children.Add(CreateWorkflowImportFixedCard(
                $"Variable: {variable.Name}",
                SummarizeText(variable.Value),
                SummarizeText(existing),
                "Fill only if target is empty"));
        }
        content.Children.Add(CreateWorkflowImportFixedCard(
            "Project context",
            SummarizeText(projectContext),
            SummarizeText(target.ProjectContext),
            "Fill only if target is empty"));

        var apply = CreatePrimaryButton("Apply import", ThemeKey.SuccessButtonBackground);
        var cancel = CreateSecondaryButton("Cancel");
        var completion = new TaskCompletionSource<IReadOnlyList<DevProjectMemoryImportItem>?>();
        ViewportPopupHandle? popup = null;
        void Complete(IReadOnlyList<DevProjectMemoryImportItem>? value)
        {
            if (!completion.TrySetResult(value)) return;
            popup?.Close();
        }
        apply.Clicked += (_, _) =>
        {
            var configured = memory.Select(item =>
            {
                var preview = previews.First(row => string.Equals(
                    row.Key, item.Key, StringComparison.OrdinalIgnoreCase));
                return item with { Mode = SelectedImportMode(preview.ModePicker, item.Kind) };
            }).ToList();
            Complete(configured);
        };
        cancel.Clicked += (_, _) => Complete(null);
        popup = ViewportPopup.Show(this, content, ImportButtonRow(apply, cancel),
            ImportHeader("Preview workflow data import"), maximumWidth: 880, maximumHeight: 780);
        return await completion.Task;
    }

    private View CreateWorkflowImportPreviewCard(WorkflowImportPreviewItem preview)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Children.Add(ImportLabel(preview.Label, ThemeKey.CardText1, bold: true));
        stack.Children.Add(ImportLabel($"Source: {preview.SourceSummary}", ThemeKey.CardText2));
        stack.Children.Add(ImportLabel($"Target: {preview.TargetSummary}", ThemeKey.CardText3));
        if (preview.HasSource && preview.HasTarget)
        {
            var modes = preview.Kind is "list" or "log"
                ? new[] { "Keep existing", "Replace", "Merge" }
                : new[] { "Keep existing", "Replace" };
            preview.ModePicker = (new Picker
            {
                ItemsSource = modes,
                SelectedItem = preview.Kind is "list" or "log" ? "Merge" : "Keep existing",
                Title = "Conflict action"
            }).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground)
              .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
            stack.Children.Add(preview.ModePicker);
        }
        else
        {
            stack.Children.Add(ImportLabel(
                preview.HasSource ? "Action: Import" : "Action: Skip empty source",
                ThemeKey.CardText3));
        }
        return (new Microsoft.Maui.Controls.Frame
        {
            Padding = 10,
            CornerRadius = 8,
            HasShadow = false,
            Content = stack
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface);
    }

    private static View CreateWorkflowImportFixedCard(
        string label, string source, string target, string action)
    {
        var stack = new VerticalStackLayout
        {
            Spacing = 5,
            Children =
            {
                ImportLabel(label, ThemeKey.CardText1, bold: true),
                ImportLabel($"Source: {source}", ThemeKey.CardText2),
                ImportLabel($"Target: {target}", ThemeKey.CardText3),
                ImportLabel($"Action: {action}", ThemeKey.CardText3)
            }
        };
        return (new Microsoft.Maui.Controls.Frame
        {
            Padding = 10,
            CornerRadius = 8,
            HasShadow = false,
            Content = stack
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface);
    }

    private async Task<bool> ShowWorkflowImportConfirmationAsync(
        string title, string message, string confirmLabel)
    {
        var confirm = CreatePrimaryButton(confirmLabel, ThemeKey.WarningButtonBackground);
        var cancel = CreateSecondaryButton("Cancel");
        var completion = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        void Complete(bool result)
        {
            if (!completion.TrySetResult(result)) return;
            popup?.Close();
        }
        confirm.Clicked += (_, _) => Complete(true);
        cancel.Clicked += (_, _) => Complete(false);
        popup = ViewportPopup.Show(this,
            new VerticalStackLayout
            {
                Children = { ImportLabel(message, ThemeKey.CardText2) }
            },
            ImportButtonRow(confirm, cancel), ImportHeader(title),
            maximumWidth: 680, maximumHeight: 430);
        return await completion.Task;
    }

    private async Task ShowWorkflowImportSummaryAsync(
        string projectName, DevProjectImportResult result)
    {
        var lines = result.Items.Select(item => $"{item.Key}: {item.Result}").ToList();
        var body = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                ImportLabel(
                    $"Imported into {projectName}. {result.ChangedCount} changed; " +
                    $"{result.KeptCount} kept or unchanged.", ThemeKey.CardText1, bold: true),
                ImportLabel(string.Join("\n", lines), ThemeKey.CardText2)
            }
        };
        var close = CreatePrimaryButton("Done", ThemeKey.SuccessButtonBackground);
        var completion = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) =>
        {
            if (!completion.TrySetResult(true)) return;
            popup?.Close();
        };
        popup = ViewportPopup.Show(this, body, ImportButtonRow(close),
            ImportHeader("Import complete"), maximumWidth: 760, maximumHeight: 650);
        await completion.Task;
    }

    private static IReadOnlyList<DevProjectMemoryImportItem> BuildWebsiteWorkflowMemoryImport(
        WebsiteProject project, DateTime importTime)
    {
        string qaBacklog = BuildQaBacklogJson(project.LatestQAReport ?? "");
        string blocked = BuildBlockedItemsJson(project.BlockedQAItemsJson);
        string batchHistory = BuildBatchHistoryLogJson(project.BatchVerificationHistoryJson, importTime);
        string rating = ReadStuckRisk(project.StuckAnalysisJson);
        return
        [
            new("tasks_done", "number", project.TaskCount.ToString(CultureInfo.InvariantCulture),
                DevProjectImportMode.Keep, "Tasks done", true,
                "Tasks done: {state.tasks_done}/{state.task_target}", "task_target",
                "Tasks done: {state.tasks_done}"),
            new("task_target", "number", project.TaskTarget.ToString(CultureInfo.InvariantCulture),
                DevProjectImportMode.Keep, "Task target"),
            new("tasks_since_summary", "number",
                project.TasksSinceSummaryUpdate.ToString(CultureInfo.InvariantCulture),
                DevProjectImportMode.Keep, "Since summary", true),
            new("completed_tasks", "log", BuildDatedLogJson(project.CompletedTaskTitles, importTime),
                DevProjectImportMode.Merge, "Completed tasks"),
            new("commit_history", "log", BuildDatedLogJson(project.CommitStatements, importTime),
                DevProjectImportMode.Merge, "Commit history"),
            new("qa_backlog", "list", qaBacklog, DevProjectImportMode.Merge, "QA report"),
            new("qa_backlog_captured_at", "text",
                project.LatestQAReportCapturedAt?.ToUniversalTime().ToString("O") ?? "",
                DevProjectImportMode.Keep, "QA report captured at"),
            new("blocked_items", "list", blocked, DevProjectImportMode.Merge, "Blocked items"),
            new("batch_history", "log", batchHistory, DevProjectImportMode.Merge, "Batch history"),
            new("project_summary", "text", project.ProjectSummary ?? "",
                DevProjectImportMode.Keep, "Project summary"),
            new("stuck_analysis", "text", project.StuckAnalysisJson ?? "",
                DevProjectImportMode.Keep, "Stuck analysis"),
            new("stuck_risk", "text", rating, DevProjectImportMode.Keep, "Stuck risk", true,
                "Stuck risk: {state.stuck_risk}", "stuck_risk"),
            new("missing_focus_title", "text", project.ActiveMissingTitle ?? "",
                DevProjectImportMode.Keep, "Focus", true,
                "Focus: {state.missing_focus_title} ({state.missing_focus_tasks} tasks)",
                "missing_focus_title"),
            new("missing_focus_detail", "text", project.ActiveMissingDetail ?? "",
                DevProjectImportMode.Keep, "Missing focus detail"),
            new("missing_focus_tasks", "number",
                project.ActiveMissingTaskCount.ToString(CultureInfo.InvariantCulture),
                DevProjectImportMode.Keep, "Missing focus tasks"),
            new("missing_focus_qa", "text", project.ActiveMissingQAReport ?? "",
                DevProjectImportMode.Keep, "Missing focus QA")
        ];
    }

    private static string BuildDatedLogJson(string? source, DateTime importTime)
    {
        var entries = new List<DevWorkflowLogEntry>();
        foreach (string line in (source ?? "").ReplaceLineEndings("\n")
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parsed = TryParseDatedLine(line);
            entries.Add(new DevWorkflowLogEntry
            {
                Timestamp = parsed.Date == DateTime.MinValue ? importTime : parsed.Date,
                Text = parsed.Text
            });
        }
        return JsonSerializer.Serialize(entries);
    }

    private static string BuildQaBacklogJson(string report)
    {
        var items = new List<Dictionary<string, object>>();
        foreach (var parsed in ParseQAReport(report))
        {
            string normalized = parsed.Body.ReplaceLineEndings("\n").Trim();
            var lines = normalized.Split('\n').Select(line => line.Trim()).ToList();
            if (lines.Count == 0 || lines[0].Length == 0) continue;
            string title = lines[0];
            string url = lines.FirstOrDefault(line => line.StartsWith("URL: ",
                StringComparison.OrdinalIgnoreCase))?[5..].Trim() ?? "";
            var steps = new List<string>();
            int stepIndex = lines.FindIndex(line => line.StartsWith(
                "Steps to reproduce: ", StringComparison.OrdinalIgnoreCase));
            if (stepIndex >= 0)
            {
                string first = lines[stepIndex]["Steps to reproduce: ".Length..].Trim();
                if (first.Length > 0) steps.Add(first);
                for (int index = stepIndex + 1; index < lines.Count; index++)
                {
                    if (!lines[index].StartsWith("- ", StringComparison.Ordinal)) break;
                    steps.Add(lines[index][2..].Trim());
                }
            }
            var detailLines = lines.Skip(1).Where((line, index) =>
            {
                int actualIndex = index + 1;
                if (line.Length == 0 || line.StartsWith("URL: ", StringComparison.OrdinalIgnoreCase))
                    return false;
                if (stepIndex >= 0 && actualIndex >= stepIndex &&
                    (actualIndex == stepIndex || line.StartsWith("- ", StringComparison.Ordinal)))
                    return false;
                return true;
            });
            items.Add(new Dictionary<string, object>
            {
                ["group"] = ToTitleCaseGroup(parsed.Category),
                ["title"] = title,
                ["steps"] = steps,
                ["detail"] = string.Join("\n", detailLines).Trim(),
                ["url"] = url
            });
        }
        return JsonSerializer.Serialize(items);
    }

    private static string BuildBlockedItemsJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "[]";
        try
        {
            var titles = JsonSerializer.Deserialize<List<string>>(json) ?? [];
            return JsonSerializer.Serialize(titles
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .Select(title => new Dictionary<string, string>
                {
                    ["group"] = "",
                    ["title"] = title.Trim()
                }));
        }
        catch (JsonException) { return "[]"; }
    }

    private static string BuildBatchHistoryLogJson(string? json, DateTime importTime)
    {
        if (string.IsNullOrWhiteSpace(json)) return "[]";
        try
        {
            var source = JsonSerializer.Deserialize<List<string>>(json) ?? [];
            var entries = new List<DevWorkflowLogEntry>();
            foreach (string item in source)
            {
                DateTime timestamp = importTime;
                string text = item;
                try
                {
                    using var document = JsonDocument.Parse(item);
                    var root = document.RootElement;
                    if (root.TryGetProperty("Date", out var dateProperty) &&
                        DateTime.TryParse(dateProperty.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
                            out DateTime parsedDate))
                        timestamp = parsedDate;
                    text = FormatBatchHistoryEntry(root);
                }
                catch (JsonException) { }
                entries.Add(new DevWorkflowLogEntry { Timestamp = timestamp, Text = text });
            }
            return JsonSerializer.Serialize(entries);
        }
        catch (JsonException) { return "[]"; }
    }

    private static string FormatBatchHistoryEntry(JsonElement root)
    {
        var lines = new List<string>();
        string title = root.TryGetProperty("TaskTitle", out var titleProperty)
            ? titleProperty.GetString() ?? ""
            : "";
        if (title.Length > 0) lines.Add(title);
        int done = root.TryGetProperty("DoneCount", out var doneProperty) &&
                   doneProperty.TryGetInt32(out int doneCount) ? doneCount : 0;
        int total = root.TryGetProperty("TotalCount", out var totalProperty) &&
                    totalProperty.TryGetInt32(out int totalCount) ? totalCount : 0;
        lines.Add($"{done}/{total} items addressed");
        if (root.TryGetProperty("Items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                string group = item.TryGetProperty("Category", out var groupProperty)
                    ? groupProperty.GetString() ?? ""
                    : "";
                string itemTitle = item.TryGetProperty("Title", out var itemTitleProperty)
                    ? itemTitleProperty.GetString() ?? ""
                    : "";
                bool itemDone = item.TryGetProperty("Done", out var itemDoneProperty) &&
                                itemDoneProperty.ValueKind == JsonValueKind.True;
                string notes = item.TryGetProperty("Notes", out var notesProperty)
                    ? notesProperty.GetString() ?? ""
                    : "";
                lines.Add($"[{group}] {itemTitle}: {(itemDone ? "Done" : "Not done")}" +
                          (notes.Length > 0 ? $" - {notes}" : ""));
            }
        }
        return string.Join("\n", lines);
    }

    private static string ReadStuckRisk(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("Rating", out var rating)
                ? rating.GetString()?.Trim() ?? ""
                : "";
        }
        catch (JsonException) { return ""; }
    }

    private static string ToTitleCaseGroup(string group) => group.ToUpperInvariant() switch
    {
        "BROKEN" => "Broken",
        "ROUGH" => "Rough",
        "MISSING" => "Missing",
        _ => group
    };

    private static bool HasWorkflowImportValue(string kind, string? value)
    {
        if (kind == "number") return !string.IsNullOrWhiteSpace(value);
        if (kind is "list" or "log")
        {
            try
            {
                using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(value) ? "[]" : value);
                return document.RootElement.ValueKind == JsonValueKind.Array &&
                       document.RootElement.GetArrayLength() > 0;
            }
            catch (JsonException) { return false; }
        }
        return !string.IsNullOrWhiteSpace(value);
    }

    private static string SummarizeWorkflowImportValue(string kind, string? value)
    {
        if (!HasWorkflowImportValue(kind, value)) return "Empty";
        if (kind == "number") return value!.Trim();
        if (kind == "log")
        {
            try
            {
                var entries = JsonSerializer.Deserialize<List<DevWorkflowLogEntry>>(value!) ?? [];
                string first = string.Join(" | ", entries.Take(2).Select(entry =>
                    $"{entry.Timestamp.ToLocalTime():yyyy-MM-dd}: {FirstLine(entry.Text)}"));
                return $"{entries.Count} entries" + (first.Length > 0 ? $" - {first}" : "");
            }
            catch (JsonException) { return "Invalid log"; }
        }
        if (kind == "list")
        {
            try
            {
                using var document = JsonDocument.Parse(value!);
                var titles = document.RootElement.EnumerateArray().Take(2).Select(item =>
                {
                    string title = item.TryGetProperty("title", out var titleProperty)
                        ? titleProperty.GetString() ?? ""
                        : "";
                    string group = item.TryGetProperty("group", out var groupProperty)
                        ? groupProperty.GetString() ?? ""
                        : "";
                    return group.Length > 0 ? $"[{group}] {title}" : title;
                });
                int count = document.RootElement.GetArrayLength();
                string first = string.Join(" | ", titles);
                return $"{count} items" + (first.Length > 0 ? $" - {first}" : "");
            }
            catch (JsonException) { return "Invalid list"; }
        }
        return SummarizeText(value);
    }

    private static string SummarizeText(string? text)
    {
        string normalized = (text ?? "").ReplaceLineEndings("\n").Trim();
        if (normalized.Length == 0) return "Empty";
        string lines = string.Join(" | ", normalized.Split('\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(2));
        if (lines.Length > 180) lines = lines[..177] + "...";
        return $"{normalized.Length} characters - {lines}";
    }

    private static string FirstLine(string? text) => (text ?? "").ReplaceLineEndings("\n")
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault() ?? "";

    private static DevProjectImportMode SelectedImportMode(Picker? picker, string kind)
    {
        if (picker?.SelectedItem is not string selected)
            return kind is "list" or "log" ? DevProjectImportMode.Merge : DevProjectImportMode.Keep;
        return selected switch
        {
            "Replace" => DevProjectImportMode.Replace,
            "Merge" => DevProjectImportMode.Merge,
            _ => DevProjectImportMode.Keep
        };
    }

    private static Label ImportLabel(string text, ThemeKey color, bool bold = false) =>
        (new Label
        {
            Text = text,
            FontSize = 13,
            FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, color);

    private static View ImportHeader(string text) => ImportLabel(text, ThemeKey.CardText1, bold: true);

    private static View ImportButtonRow(params Button[] buttons)
    {
        var row = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.End
        };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }
}
