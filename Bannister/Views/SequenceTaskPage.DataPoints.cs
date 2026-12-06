using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class SequenceTaskPage
{
    private const string DataPointFormat =
        "[NEW]\nNEW|N001|category|title|description\n" +
        "[REWRITES]\nREWRITE|DP0001|category|title|description\n" +
        "[ARCHIVE]\nARCHIVE|DP0001|reason\n" +
        "[ORDER]\nORDER|DP0001,N001";

    private sealed class DataPointImportAction
    {
        public string Kind { get; init; } = "";
        public string Token { get; init; } = "";
        public string Category { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public string Reason { get; init; } = "";
        public IReadOnlyList<string> OrderTokens { get; init; } = [];
    }

    private sealed class TaskIdeaImportRow
    {
        public string SequenceName { get; init; } = "";
        public string Title { get; init; } = "";
        public string Brief { get; init; } = "";
        public int Priority { get; init; }
        public SequenceTaskGroup? Target { get; set; }
    }

    private static string PointId(int id) => $"DP{id:0000}";

    private async Task ShowDataPointsAsync(SequenceTaskGroup group)
    {
        var completion = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        bool showArchived = false;
        var list = new VerticalStackLayout { Spacing = 7 };
        var showArchivedCheck = new CheckBox();

        async Task RebuildAsync()
        {
            list.Children.Clear();
            var points = await _service.GetDataPointsAsync(group.Id, includeArchived: showArchived);
            if (points.Count == 0)
            {
                list.Children.Add((new Label
                {
                    Text = showArchived ? "No data points." : "No active data points yet.",
                    FontSize = 12
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                return;
            }

            var active = points.Where(point => !point.IsArchived).ToList();
            foreach (var point in points)
            {
                var captured = point;
                var text = new VerticalStackLayout
                {
                    Spacing = 2,
                    Children =
                    {
                        (new Label
                        {
                            Text = $"{PointId(point.Id)} · {point.Category} · {point.Title}" +
                                (point.IsArchived ? " · Archived" : ""),
                            FontAttributes = FontAttributes.Bold,
                            LineBreakMode = LineBreakMode.WordWrap
                        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                        (new Label
                        {
                            Text = point.Description,
                            FontSize = 12,
                            LineBreakMode = LineBreakMode.WordWrap
                        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                        (new Label
                        {
                            Text = $"Source: {point.Source} · Updated {point.UpdatedAt.ToLocalTime():yyyy-MM-dd}",
                            FontSize = 10
                        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3)
                    }
                };
                var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                var edit = MakeButton("Edit", ThemeKey.InfoBackground, ThemeKey.InfoText);
                edit.Clicked += async (_, _) =>
                {
                    await ShowDataPointEditorAsync(group, captured);
                    await RebuildAsync();
                };
                var archive = MakeButton(
                    point.IsArchived ? "Unarchive" : "Archive",
                    point.IsArchived ? ThemeKey.SuccessBackground : ThemeKey.WarningBackground,
                    point.IsArchived ? ThemeKey.SuccessText : ThemeKey.WarningText);
                archive.Clicked += async (_, _) =>
                {
                    await _service.SetDataPointArchivedAsync(captured.Id, !captured.IsArchived);
                    await RebuildAsync();
                };
                actions.Children.Add(edit);
                actions.Children.Add(archive);
                if (!point.IsArchived)
                {
                    int activeIndex = active.FindIndex(item => item.Id == point.Id);
                    var up = MakeButton("Up", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                    up.IsEnabled = activeIndex > 0;
                    up.Clicked += async (_, _) => { await _service.MoveDataPointAsync(group.Id, captured.Id, -1); await RebuildAsync(); };
                    var down = MakeButton("Down", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                    down.IsEnabled = activeIndex >= 0 && activeIndex + 1 < active.Count;
                    down.Clicked += async (_, _) => { await _service.MoveDataPointAsync(group.Id, captured.Id, 1); await RebuildAsync(); };
                    actions.Children.Add(up);
                    actions.Children.Add(down);
                }

                list.Children.Add((new Frame
                {
                    Padding = 9,
                    CornerRadius = 7,
                    Content = new VerticalStackLayout { Spacing = 5, Children = { text, actions } }
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface)
                  .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
            }
        }

        showArchivedCheck.CheckedChanged += async (_, args) =>
        {
            showArchived = args.Value;
            await RebuildAsync();
        };
        var add = MakeButton("Add", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        add.Clicked += async (_, _) => { await ShowDataPointEditorAsync(group, null); await RebuildAsync(); };
        var explore = MakeButton("Copy exploration prompt", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        explore.Clicked += async (_, _) =>
        {
            await Clipboard.SetTextAsync(await BuildExplorationPromptAsync(group));
            await DisplayAlert("Copied", "Exploration prompt copied.", "OK");
        };
        var convert = MakeButton("Copy format-conversion prompt", ThemeKey.InfoBackground, ThemeKey.InfoText);
        convert.Clicked += async (_, _) =>
        {
            await Clipboard.SetTextAsync(BuildDataPointConversionPrompt());
            await DisplayAlert("Copied", "Format-conversion prompt copied.", "OK");
        };
        var import = MakeButton("Import data points", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        import.Clicked += async (_, _) => { await ImportDataPointsAsync(group); await RebuildAsync(); };
        var close = MakeButton("Close", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        close.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(); };

        var header = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label { Text = $"Data points · {group.Name}", FontSize = 18, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                new HorizontalStackLayout
                {
                    Spacing = 5,
                    Children =
                    {
                        showArchivedCheck,
                        (new Label { Text = "Show archived", VerticalOptions = LayoutOptions.Center })
                            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2)
                    }
                },
                new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { add, explore, convert, import } }
            }
        };
        await RebuildAsync();
        popup = ViewportPopup.Show(this, list, close, header, 980, 780);
        await completion.Task;
    }

    private async Task ShowDataPointEditorAsync(SequenceTaskGroup group, SequenceDataPoint? existing)
    {
        var completion = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var category = ThemedEntry("Category", existing?.Category);
        var title = ThemedEntry("Title", existing?.Title);
        var description = (new Editor
        {
            Text = existing?.Description ?? "",
            Placeholder = "Short factual description",
            HeightRequest = 150,
            AutoSize = EditorAutoSizeOption.Disabled
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
        var save = MakeButton("Save", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        var cancel = MakeButton("Cancel", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        void Finish() { popup?.Close(); completion.TrySetResult(); }
        cancel.Clicked += (_, _) => Finish();
        save.Clicked += async (_, _) =>
        {
            string categoryText = (category.Text ?? "").ReplaceLineEndings("\n").Trim();
            string titleText = (title.Text ?? "").ReplaceLineEndings("\n").Trim();
            string descriptionText = (description.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (categoryText.Length == 0 || titleText.Length == 0 || descriptionText.Length == 0)
            {
                await DisplayAlert("Missing fields", "Category, title and description are required.", "OK");
                return;
            }
            var point = existing ?? new SequenceDataPoint { GroupId = group.Id, Source = "Manual" };
            point.Category = categoryText;
            point.Title = titleText;
            point.Description = descriptionText;
            await _service.SaveDataPointAsync(point);
            Finish();
        };
        var fields = new VerticalStackLayout
        {
            Spacing = 7,
            Children =
            {
                FieldLabel("Category"), category,
                FieldLabel("Title"), title,
                FieldLabel("Description"), description
            }
        };
        var actions = new HorizontalStackLayout { Spacing = 7, HorizontalOptions = LayoutOptions.End, Children = { cancel, save } };
        var header = (new Label
        {
            Text = existing == null ? "Add data point" : $"Edit {PointId(existing.Id)}",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        popup = ViewportPopup.Show(this, fields, actions, header, 650, 650);
        await completion.Task;
    }

    private static Entry ThemedEntry(string placeholder, string? text = null) =>
        (new Entry { Placeholder = placeholder, Text = text ?? "" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

    private static Label FieldLabel(string text) =>
        (new Label { Text = text, FontSize = 12, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);

    private async Task<string> BuildExplorationPromptAsync(SequenceTaskGroup group)
    {
        var points = await _service.GetDataPointsAsync(group.Id);
        var current = points.Count == 0
            ? "(none)"
            : string.Join("\n", points.Select(point =>
                $"{PointId(point.Id)} | {CleanPromptField(point.Category)} | {CleanPromptField(point.Title)} | {CleanPromptField(point.Description)}"));
        return
            "Explore the software repository read-only. Change nothing: do not edit files, run formatters, install packages, commit, or write generated reports. " +
            "Inspect enough code to describe what the software does, its main features, pages or screens, workflows, stored data, integrations, notable limitations or gaps, and tech stack. " +
            "Each data point must be concise, factual, and useful to someone suggesting new features.\n\n" +
            "Verify every current point against the code. Suggest archiving points that are outdated, duplicate, or too vague and give a reason. " +
            "Suggest rewrites by stable ID, and recommend the order of all retained and new points with the most important first.\n\n" +
            "CURRENT ACTIVE DATA POINTS\n" + current + "\n\n" +
            "Return only this exact pipe-delimited format. Do not use pipe characters or line breaks inside fields. " +
            "Use N001, N002, and so on as stable IDs for new rows, and include every retained or new ID in the single ORDER row. Empty sections still require their heading.\n\n" +
            DataPointFormat;
    }

    private static string BuildDataPointConversionPrompt() =>
        "Convert the free-form software description and advice I paste after this instruction into the exact format below. " +
        "Preserve factual meaning; do not invent facts. Use existing DP IDs exactly when present. Use N001, N002, and so on for new points. " +
        "Do not put pipe characters or line breaks inside fields. Return only the formatted sections and rows.\n\n" + DataPointFormat;

    private async Task ImportDataPointsAsync(SequenceTaskGroup group)
    {
        var existing = await _service.GetDataPointsAsync(group.Id, includeArchived: true);
        var byToken = existing.ToDictionary(point => PointId(point.Id), StringComparer.OrdinalIgnoreCase);
        await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<DataPointImportAction>
        {
            BuildPrompt = _ => BuildDataPointConversionPrompt(),
            CopiedMessage = "The format-conversion prompt was copied. Paste an already formatted response, or use the prompt to convert a free-form response first.",
            PasteTitle = "Import data points",
            PasteInstructions = "Paste the complete response with NEW, REWRITES, ARCHIVE and ORDER sections.",
            Parse = text => ParseDataPointActions(text, byToken),
            ShowReview = true,
            ReviewTitle = "Review data-point changes",
            ReviewPrimaryText = action => action.Kind switch
            {
                "NEW" => $"New · {action.Category} · {action.Title}",
                "REWRITE" => $"Rewrite {action.Token} · {action.Title}",
                "ARCHIVE" => $"Archive {action.Token}",
                _ => "Apply recommended order"
            },
            ReviewSecondaryText = action => action.Kind switch
            {
                "NEW" or "REWRITE" => action.Description,
                "ARCHIVE" => $"Reason: {action.Reason}",
                _ => string.Join(", ", action.OrderTokens)
            },
            ApplyButtonText = "Apply selected changes",
            ApplyAsync = selected => ApplyDataPointActionsAsync(group, selected, byToken)
        });
    }

    private static LlmTableParseResult<DataPointImportAction> ParseDataPointActions(
        string text,
        IReadOnlyDictionary<string, SequenceDataPoint> existing)
    {
        var rows = new List<DataPointImportAction>();
        var errors = new List<string>();
        var newTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string normalized = text.ReplaceLineEndings("\n");
        int lineNumber = 0;
        foreach (string raw in normalized.Split('\n'))
        {
            lineNumber++;
            string line = raw.Trim();
            if (line.Length == 0 || (line.StartsWith('[') && line.EndsWith(']'))) continue;
            string[] parts = line.Split('|');
            string kind = parts[0].Trim().ToUpperInvariant();
            if (kind == "NEW" && parts.Length == 5)
            {
                string token = parts[1].Trim();
                if (!token.StartsWith('N') || !newTokens.Add(token)) errors.Add($"Line {lineNumber}: NEW ID must be a unique N-number.");
                else rows.Add(new DataPointImportAction { Kind = kind, Token = token, Category = parts[2].Trim(), Title = parts[3].Trim(), Description = parts[4].Trim() });
            }
            else if (kind == "REWRITE" && parts.Length == 5)
            {
                string token = parts[1].Trim();
                if (!existing.ContainsKey(token)) errors.Add($"Line {lineNumber}: unknown rewrite ID {token}.");
                else rows.Add(new DataPointImportAction { Kind = kind, Token = token, Category = parts[2].Trim(), Title = parts[3].Trim(), Description = parts[4].Trim() });
            }
            else if (kind == "ARCHIVE" && parts.Length == 3)
            {
                string token = parts[1].Trim();
                if (!existing.ContainsKey(token)) errors.Add($"Line {lineNumber}: unknown archive ID {token}.");
                else rows.Add(new DataPointImportAction { Kind = kind, Token = token, Reason = parts[2].Trim() });
            }
            else if (kind == "ORDER" && parts.Length == 2)
            {
                rows.Add(new DataPointImportAction { Kind = kind, OrderTokens = parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) });
            }
            else
            {
                errors.Add($"Line {lineNumber}: invalid row or field count.");
            }
        }
        foreach (var order in rows.Where(row => row.Kind == "ORDER"))
            foreach (string token in order.OrderTokens)
                if (!existing.ContainsKey(token) && !newTokens.Contains(token)) errors.Add($"ORDER references unknown ID {token}.");
        return new(rows, errors);
    }

    private async Task ApplyDataPointActionsAsync(
        SequenceTaskGroup group,
        IReadOnlyList<DataPointImportAction> selected,
        IReadOnlyDictionary<string, SequenceDataPoint> existing)
    {
        var resolved = existing.ToDictionary(pair => pair.Key, pair => pair.Value.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var action in selected.Where(action => action.Kind == "NEW"))
        {
            var point = new SequenceDataPoint
            {
                GroupId = group.Id,
                Category = action.Category,
                Title = action.Title,
                Description = action.Description,
                Source = "Agent exploration"
            };
            await _service.SaveDataPointAsync(point);
            resolved[action.Token] = point.Id;
        }
        foreach (var action in selected.Where(action => action.Kind == "REWRITE"))
        {
            if (!existing.TryGetValue(action.Token, out var point)) continue;
            point.Category = action.Category;
            point.Title = action.Title;
            point.Description = action.Description;
            await _service.SaveDataPointAsync(point);
        }
        foreach (var action in selected.Where(action => action.Kind == "ARCHIVE"))
            if (resolved.TryGetValue(action.Token, out int id)) await _service.SetDataPointArchivedAsync(id, true);
        var order = selected.LastOrDefault(action => action.Kind == "ORDER");
        if (order != null)
        {
            var ids = order.OrderTokens.Where(resolved.ContainsKey).Select(token => resolved[token]).ToList();
            await _service.ApplyDataPointOrderAsync(group.Id, ids);
        }
        await DisplayAlert("Imported", "Selected data-point changes were applied.", "OK");
    }

    private async Task ExportTaskIdeasAsync()
    {
        var selected = await ChooseSequencesAsync("Export for task ideas");
        if (selected == null || selected.Count == 0) return;
        var prompt = new StringBuilder();
        prompt.AppendLine("Suggest new tasks that add features or improve the software described by each sequence. Borrow useful ideas across the different softwares where appropriate. Avoid duplicating existing open tasks.");
        prompt.AppendLine("Return only pipe-delimited rows in this exact format, with no header and no pipe characters or line breaks inside fields:");
        prompt.AppendLine("TASK|target sequence name|title|short brief explaining what and why|priority number");
        foreach (var group in selected)
        {
            prompt.AppendLine().AppendLine($"SEQUENCE: {CleanPromptField(group.Name)}");
            prompt.AppendLine("ACTIVE DATA POINTS:");
            var points = await _service.GetDataPointsAsync(group.Id);
            foreach (var point in points) prompt.AppendLine($"- [{CleanPromptField(point.Category)}] {CleanPromptField(point.Title)}: {CleanPromptField(point.Description)}");
            if (points.Count == 0) prompt.AppendLine("- (none)");
            prompt.AppendLine("EXISTING OPEN TASKS:");
            var links = await _service.GetLinksAsync(group.Id);
            var taskMap = await LoadLinkedTasksAsync(links);
            var open = links.Where(link => taskMap.TryGetValue(link.TaskItemId, out var task) && !task.IsCompleted).Select(link => taskMap[link.TaskItemId]);
            bool any = false;
            foreach (var task in open) { any = true; prompt.AppendLine($"- {CleanPromptField(task.Title)}" + (string.IsNullOrWhiteSpace(task.Brief) ? "" : $": {CleanPromptField(task.Brief)}")); }
            if (!any) prompt.AppendLine("- (none)");
        }
        await Clipboard.SetTextAsync(prompt.ToString());
        await DisplayAlert("Copied", "Task-ideas prompt copied.", "OK");
    }

    private async Task ImportTaskIdeasAsync()
    {
        var groups = await _service.GetActiveGroupsAsync();
        if (groups.Count == 0) { await DisplayAlert("No sequences", "Create a sequence first.", "OK"); return; }
        await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<TaskIdeaImportRow>
        {
            BuildPrompt = _ => "Convert the task ideas I paste into exact pipe-delimited rows. Return only rows, no header. Do not use pipe characters or line breaks inside fields.\nTASK|target sequence name|title|short brief explaining what and why|priority number",
            CopiedMessage = "The task-idea format prompt was copied. Paste an already formatted response, or use the prompt to convert it first.",
            PasteTitle = "Import task ideas",
            PasteInstructions = "Paste TASK rows. Unknown sequence names can be resolved during review.",
            Parse = text => ParseTaskIdeas(text, groups),
            ShowReview = true,
            ReviewTitle = "Review task ideas",
            ReviewPrimaryText = row => row.Target == null ? $"Unknown sequence: {row.SequenceName} · {row.Title}" : $"{row.Target.Name} · {row.Title}",
            ReviewLines = row =>
            [
                new LlmTableReviewLine(row.Brief),
                new LlmTableReviewLine($"Priority: {row.Priority}"),
                new LlmTableReviewLine(row.Target == null ? "Pick a target sequence below before applying." : "", row.Target == null)
            ],
            ReviewAccessoryView = row => BuildSequencePicker(row, groups),
            ApplyButtonText = "Create selected tasks",
            ApplyAsync = rows => ApplyTaskIdeasAsync(rows)
        });
    }

    private static LlmTableParseResult<TaskIdeaImportRow> ParseTaskIdeas(string text, IReadOnlyList<SequenceTaskGroup> groups)
    {
        return LlmTableImportFlow.ParsePipeRows<TaskIdeaImportRow>(text.ReplaceLineEndings("\n"), (parts, line) =>
        {
            if (!string.Equals(parts[0].Trim(), "TASK", StringComparison.OrdinalIgnoreCase)) return new(false);
            if (parts.Length != 5) return new(true, Error: $"Line {line}: TASK requires exactly five fields.");
            if (!int.TryParse(parts[4].Trim(), out int priority) || priority < 0) return new(true, Error: $"Line {line}: priority must be a non-negative number.");
            string sequenceName = parts[1].Trim();
            var target = groups.FirstOrDefault(group => string.Equals(group.Name, sequenceName, StringComparison.OrdinalIgnoreCase));
            return new(true, new TaskIdeaImportRow { SequenceName = sequenceName, Title = parts[2].Trim(), Brief = parts[3].Trim(), Priority = priority, Target = target });
        });
    }

    private static View? BuildSequencePicker(TaskIdeaImportRow row, IReadOnlyList<SequenceTaskGroup> groups)
    {
        if (row.Target != null) return null;
        var picker = (new Picker { Title = "Choose target sequence" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        foreach (var group in groups) picker.Items.Add(group.Name);
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && picker.SelectedIndex < groups.Count) row.Target = groups[picker.SelectedIndex];
        };
        return picker;
    }

    private async Task ApplyTaskIdeasAsync(IReadOnlyList<TaskIdeaImportRow> rows)
    {
        if (rows.Any(row => row.Target == null))
        {
            await DisplayAlert("Target required", "Pick a target sequence for every selected unknown sequence row, or untick it.", "OK");
            return;
        }
        foreach (var row in rows)
        {
            var task = await _tasks.CreateTaskAsync(
                _auth.CurrentUsername,
                row.Title,
                row.Target!.Name,
                row.Priority,
                brief: row.Brief);
            await _service.AddTaskItemAsync(row.Target.Id, task.Id);
        }
        await DisplayAlert("Imported", $"Created {rows.Count} sequenced task{(rows.Count == 1 ? "" : "s")}.", "OK");
        await RefreshAsync();
    }

    private async Task<List<SequenceTaskGroup>?> ChooseSequencesAsync(string title)
    {
        var groups = await _service.GetActiveGroupsAsync();
        if (groups.Count == 0) { await DisplayAlert("No sequences", "Create a sequence first.", "OK"); return null; }
        var completion = new TaskCompletionSource<List<SequenceTaskGroup>?>();
        ViewportPopupHandle? popup = null;
        var checks = groups.Select(group => (Group: group, Check: new CheckBox())).ToList();
        var body = new VerticalStackLayout { Spacing = 6 };
        foreach (var item in checks)
            body.Children.Add(new HorizontalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    item.Check,
                    (new Label { Text = item.Group.Name, VerticalOptions = LayoutOptions.Center })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
                }
            });
        var apply = MakeButton("Build prompt", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        var cancel = MakeButton("Cancel", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        void Finish(List<SequenceTaskGroup>? result) { popup?.Close(); completion.TrySetResult(result); }
        cancel.Clicked += (_, _) => Finish(null);
        apply.Clicked += (_, _) => Finish(checks.Where(item => item.Check.IsChecked).Select(item => item.Group).ToList());
        var header = (new Label { Text = title, FontSize = 18, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        popup = ViewportPopup.Show(this, body, new HorizontalStackLayout { Spacing = 7, Children = { cancel, apply } }, header, 600, 700);
        return await completion.Task;
    }

    private static string CleanPromptField(string? value) =>
        (value ?? "").ReplaceLineEndings(" ").Replace('|', '/').Trim();
}
