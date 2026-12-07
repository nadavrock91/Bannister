using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class SequenceTaskPage
{
    private sealed class DataPointImportAction
    {
        public string Kind { get; init; } = "";
        public string Token { get; init; } = "";
        public string Category { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public string Reason { get; init; } = "";
        public IReadOnlyList<string> OrderTokens { get; init; } = [];
        public bool IsSkipped { get; init; }
        public string SkipReason { get; init; } = "";
        public string RawLine { get; init; } = "";
    }

    private sealed class TaskIdeaImportRow
    {
        public string Title { get; init; } = "";
        public string Brief { get; init; } = "";
        public IReadOnlyList<string> RelatedDataPointIds { get; init; } = [];
        public int Priority { get; init; }
        public bool IsSkipped { get; init; }
        public string SkipReason { get; init; } = "";
        public string RawLine { get; init; } = "";
    }

    private static string PointId(int id) => $"DP{id:0000}";
    private static string SequenceKey(SequenceTaskGroup group) => $"S{group.Id}";
    private static string SequenceHeader(SequenceTaskGroup group) =>
        $"SEQUENCE|{SequenceKey(group)}|{CleanPromptField(group.Name)}";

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
        var convert = MakeButton("Convert agent answer", ThemeKey.InfoBackground, ThemeKey.InfoText);
        convert.Clicked += async (_, _) => await ShowDataPointConversionAsync(group);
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
        var prompt = new StringBuilder(
            "Explore the software repository read-only. Change nothing: do not edit files, run formatters, install packages, commit, or write generated reports. " +
            "Inspect enough code to describe the software in plain language: its overview, main features, screens, workflows, data it stores, integrations, notable limitations or gaps, and tech stack. " +
            "Keep the answer concise, factual, and useful to someone suggesting new features.");
        if (points.Count > 0)
        {
            prompt.AppendLine().AppendLine();
            prompt.AppendLine("The sequence already has these active data points:");
            foreach (var point in points)
                prompt.AppendLine($"- {PointId(point.Id)} — {CleanPromptField(point.Category)} — {CleanPromptField(point.Title)}: {CleanPromptField(point.Description)}");
            prompt.AppendLine();
            prompt.Append("Check these against the code. Explain which are outdated, duplicated, or too vague and should be archived, including why; which should be reworded and how; and their recommended order of importance. Refer to each existing point by its ID.");
        }
        return prompt.ToString();
    }

    private async Task ShowDataPointConversionAsync(SequenceTaskGroup group)
    {
        var completion = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var answer = (new Editor
        {
            Placeholder = "Paste the coding agent's free-text answer here...",
            HeightRequest = 340,
            AutoSize = EditorAutoSizeOption.Disabled
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
        var copy = MakeButton("Copy conversion prompt", ThemeKey.InfoBackground, ThemeKey.InfoText);
        var cancel = MakeButton("Cancel", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        void Finish() { popup?.Close(); completion.TrySetResult(); }
        cancel.Clicked += (_, _) => Finish();
        copy.Clicked += async (_, _) =>
        {
            string normalized = (answer.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (normalized.Length == 0)
            {
                await DisplayAlert("Missing answer", "Paste the agent's answer first.", "OK");
                return;
            }
            await Clipboard.SetTextAsync(await BuildDataPointConversionPromptAsync(group, normalized));
            Finish();
            await DisplayAlert("Copied", "Conversion prompt copied. Paste the LLM's converted response into Import data points.", "OK");
        };
        var header = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                (new Label { Text = "Convert agent answer", FontSize = 18, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                (new Label
                {
                    Text = "Paste the free-text exploration answer. The copied prompt will include the current IDs and strict import rules.",
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2)
            }
        };
        popup = ViewportPopup.Show(
            this,
            answer,
            new HorizontalStackLayout { Spacing = 7, Children = { cancel, copy } },
            header,
            760,
            720);
        await completion.Task;
    }

    private async Task<string> BuildDataPointConversionPromptAsync(
        SequenceTaskGroup group,
        string agentAnswer)
    {
        var points = await _service.GetDataPointsAsync(group.Id);
        var prompt = new StringBuilder();
        prompt.AppendLine("Convert the agent answer below into the strict import format. Preserve factual meaning and do not invent facts. Output only the importable text: no commentary, Markdown fences, or extra lines.");
        prompt.AppendLine($"The very first line of your output must be exactly: {SequenceHeader(group)}");
        prompt.AppendLine("Rules:");
        prompt.AppendLine("- Include the four section headings exactly as shown.");
        prompt.AppendLine("- New points use unique IDs N001, N002, and so on.");
        prompt.AppendLine("- REWRITE and ARCHIVE rows may use only DP IDs listed under CURRENT ACTIVE DATA POINTS. If no DP IDs are listed, output no REWRITE or ARCHIVE rows.");
        prompt.AppendLine("- The ORDER row contains retained current DP IDs and new N IDs, most important first. Do not include archived IDs.");
        prompt.AppendLine("- Do not put pipe characters or line breaks inside a field.");
        prompt.AppendLine("- Category is concise free text. Description is a short factual statement.");
        prompt.AppendLine("- The rows under FORMAT demonstrate syntax only. Include a row only when the agent answer supports that change; otherwise leave that section empty.");
        prompt.AppendLine();
        prompt.AppendLine("FORMAT (replace the descriptive field names with real content):");
        prompt.AppendLine("[NEW]");
        prompt.AppendLine("NEW|N001|category|title|description");
        prompt.AppendLine("[REWRITES]");
        if (points.Count > 0)
            prompt.AppendLine($"REWRITE|{PointId(points[0].Id)}|category|title|description");
        prompt.AppendLine("[ARCHIVE]");
        if (points.Count > 0)
            prompt.AppendLine($"ARCHIVE|{PointId(points[0].Id)}|reason");
        prompt.AppendLine("[ORDER]");
        prompt.AppendLine(points.Count > 0
            ? $"ORDER|{PointId(points[0].Id)},N001"
            : "ORDER|N001");
        prompt.AppendLine();
        prompt.AppendLine("CURRENT ACTIVE DATA POINTS:");
        if (points.Count == 0)
        {
            prompt.AppendLine("(none; therefore no REWRITE or ARCHIVE rows are allowed)");
        }
        else
        {
            foreach (var point in points)
                prompt.AppendLine($"- {PointId(point.Id)} — {CleanPromptField(point.Category)} — {CleanPromptField(point.Title)}: {CleanPromptField(point.Description)}");
        }
        prompt.AppendLine();
        prompt.AppendLine("AGENT ANSWER:");
        prompt.AppendLine(agentAnswer.ReplaceLineEndings("\n"));
        return prompt.ToString();
    }

    private async Task ImportDataPointsAsync(SequenceTaskGroup group)
    {
        var existing = await _service.GetDataPointsAsync(group.Id);
        var byToken = existing.ToDictionary(point => PointId(point.Id), StringComparer.OrdinalIgnoreCase);
        await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<DataPointImportAction>
        {
            BuildPrompt = _ => "",
            SkipPromptStep = true,
            CopiedMessage = "",
            PasteTitle = "Import data points",
            PasteInstructions = "Paste the converted response. Invalid or unknown-ID lines will be shown as skipped during review instead of rejecting valid changes.",
            ValidateBeforeReviewAsync = text => ValidateSequenceHeaderAsync(group, text),
            Parse = text => ParseDataPointActions(text, byToken),
            ShowReview = true,
            ReviewTitle = $"Review data-point changes · {group.Name}",
            ReviewPrimaryText = action => action.Kind switch
            {
                "SKIPPED" => "Skipped line",
                "NEW" => $"New · {action.Category} · {action.Title}",
                "REWRITE" => $"Rewrite {action.Token} · {action.Title}",
                "ARCHIVE" => $"Archive {action.Token}",
                _ => "Apply recommended order"
            },
            ReviewSecondaryText = action => action.Kind switch
            {
                "SKIPPED" => $"{action.SkipReason}\n{action.RawLine}",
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
        var newTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string normalized = text.ReplaceLineEndings("\n");
        var lines = normalized.Split('\n');
        foreach (string raw in lines)
        {
            string[] candidate = raw.Trim().Split('|');
            if (candidate.Length == 5 &&
                string.Equals(candidate[0].Trim(), "NEW", StringComparison.OrdinalIgnoreCase) &&
                IsNewPointToken(candidate[1].Trim()) &&
                candidate.Skip(2).All(part => !string.IsNullOrWhiteSpace(part)))
                newTokens.Add(candidate[1].Trim());
        }

        int lineNumber = 0;
        var acceptedNewTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in lines)
        {
            lineNumber++;
            string line = raw.Trim();
            if (line.Length == 0 ||
                IsMarkdownFenceLine(CleanCopiedHeaderLine(line)) ||
                IsSequenceHeaderLine(line) ||
                IsDataPointSectionHeader(line)) continue;
            string[] parts = line.Split('|');
            string kind = parts[0].Trim().ToUpperInvariant();
            if (kind == "NEW" && parts.Length == 5)
            {
                string token = parts[1].Trim();
                if (!IsNewPointToken(token))
                    rows.Add(SkippedDataPointLine(line, lineNumber, "NEW ID must be an N-number such as N001."));
                else if (!acceptedNewTokens.Add(token))
                    rows.Add(SkippedDataPointLine(line, lineNumber, $"Duplicate NEW ID {token}."));
                else if (parts.Skip(2).Any(string.IsNullOrWhiteSpace))
                    rows.Add(SkippedDataPointLine(line, lineNumber, "NEW category, title and description are required."));
                else
                    rows.Add(new DataPointImportAction { Kind = kind, Token = token, Category = parts[2].Trim(), Title = parts[3].Trim(), Description = parts[4].Trim() });
            }
            else if (kind == "REWRITE" && parts.Length == 5)
            {
                string token = parts[1].Trim();
                if (!existing.ContainsKey(token))
                    rows.Add(SkippedDataPointLine(line, lineNumber, $"Unknown rewrite ID {token}; only current active IDs can be rewritten."));
                else if (parts.Skip(2).Any(string.IsNullOrWhiteSpace))
                    rows.Add(SkippedDataPointLine(line, lineNumber, "REWRITE category, title and description are required."));
                else
                    rows.Add(new DataPointImportAction { Kind = kind, Token = token, Category = parts[2].Trim(), Title = parts[3].Trim(), Description = parts[4].Trim() });
            }
            else if (kind == "ARCHIVE" && parts.Length == 3)
            {
                string token = parts[1].Trim();
                if (!existing.ContainsKey(token))
                    rows.Add(SkippedDataPointLine(line, lineNumber, $"Unknown archive ID {token}; only current active IDs can be archived."));
                else if (string.IsNullOrWhiteSpace(parts[2]))
                    rows.Add(SkippedDataPointLine(line, lineNumber, "ARCHIVE requires a reason."));
                else
                    rows.Add(new DataPointImportAction { Kind = kind, Token = token, Reason = parts[2].Trim() });
            }
            else if (kind == "ORDER" && parts.Length == 2)
            {
                var requested = parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var known = new List<string>();
                foreach (string token in requested)
                {
                    if (existing.ContainsKey(token) || newTokens.Contains(token))
                        known.Add(token);
                    else
                        rows.Add(SkippedDataPointLine(line, lineNumber, $"ORDER reference {token} is unknown and was dropped."));
                }
                if (known.Count > 0)
                    rows.Add(new DataPointImportAction { Kind = kind, OrderTokens = known });
                else
                    rows.Add(SkippedDataPointLine(line, lineNumber, "ORDER contained no known IDs."));
            }
            else
            {
                rows.Add(SkippedDataPointLine(line, lineNumber, "Invalid row type or field count."));
            }
        }
        return new(rows, []);
    }

    private static bool IsNewPointToken(string token) =>
        token.Length > 1 && token[0] == 'N' && token[1..].All(char.IsDigit);

    private static bool IsSequenceHeaderLine(string line)
    {
        string cleaned = CleanCopiedHeaderLine(line);
        string[] parts = cleaned.Split('|');
        return parts.Length > 0 && string.Equals(
            StripMarkdownWrapper(parts[0]).Trim(),
            "SEQUENCE",
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDataPointSectionHeader(string line)
    {
        string header = line.Trim().Trim('[', ']').TrimEnd(':').Trim().ToUpperInvariant();
        return header is "NEW" or "NEW POINTS" or "REWRITES" or "REWRITE" or
            "ARCHIVE" or "ARCHIVES" or "ARCHIVE SUGGESTIONS" or "ORDER";
    }

    private static DataPointImportAction SkippedDataPointLine(
        string line,
        int lineNumber,
        string reason) => new()
        {
            Kind = "SKIPPED",
            IsSkipped = true,
            SkipReason = $"Line {lineNumber}: {reason}",
            RawLine = line
        };

    private async Task ApplyDataPointActionsAsync(
        SequenceTaskGroup group,
        IReadOnlyList<DataPointImportAction> selected,
        IReadOnlyDictionary<string, SequenceDataPoint> existing)
    {
        var applicable = selected.Where(action => !action.IsSkipped).ToList();
        var resolved = existing.ToDictionary(pair => pair.Key, pair => pair.Value.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var action in applicable.Where(action => action.Kind == "NEW"))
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
        foreach (var action in applicable.Where(action => action.Kind == "REWRITE"))
        {
            if (!existing.TryGetValue(action.Token, out var point)) continue;
            point.Category = action.Category;
            point.Title = action.Title;
            point.Description = action.Description;
            await _service.SaveDataPointAsync(point);
        }
        foreach (var action in applicable.Where(action => action.Kind == "ARCHIVE"))
            if (resolved.TryGetValue(action.Token, out int id)) await _service.SetDataPointArchivedAsync(id, true);
        var order = applicable.LastOrDefault(action => action.Kind == "ORDER");
        if (order != null)
        {
            var ids = order.OrderTokens.Where(resolved.ContainsKey).Select(token => resolved[token]).ToList();
            await _service.ApplyDataPointOrderAsync(group.Id, ids);
        }
        await DisplayAlert("Imported", "Selected data-point changes were applied.", "OK");
    }

    private async Task ExportTaskIdeasAsync(SequenceTaskGroup target)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine($"Suggest new tasks that add features or improve the target software: {CleanPromptField(target.Name)}.");
        prompt.AppendLine("Avoid duplicating existing open tasks or candidates.");
        prompt.AppendLine($"The very first line of your output must be exactly: {SequenceHeader(target)}");
        prompt.AppendLine("After that header, return only pipe-delimited rows in this exact format, with no additional header and no pipe characters or line breaks inside fields:");
        prompt.AppendLine("TASK|title|self-contained brief|related data point IDs or none|priority number");
        prompt.AppendLine("Each brief must still make sense months later without this conversation. In one field, state what to build; why, including the problem or gap; which data points or existing features it relates to by title; and what done looks like as 1-3 observable checks. Separate those parts with semicolons, never line breaks.");
        prompt.AppendLine("In the related-ID field, list the motivating data point IDs separated by commas, or none. Include only IDs that materially motivated the task.");
        prompt.AppendLine().AppendLine($"TARGET SOFTWARE: {CleanPromptField(target.Name)}");
        prompt.AppendLine("ACTIVE DATA POINTS (in priority order):");
        var targetPoints = await _service.GetDataPointsAsync(target.Id);
        foreach (var point in targetPoints)
            prompt.AppendLine($"- {PointId(point.Id)} [{CleanPromptField(point.Category)}] {CleanPromptField(point.Title)}: {CleanPromptField(point.Description)}");
        if (targetPoints.Count == 0) prompt.AppendLine("- (none)");
        prompt.AppendLine("EXISTING OPEN TASKS:");
        var links = await _service.GetLinksAsync(target.Id);
        var taskMap = await LoadLinkedTasksAsync(links);
        var open = links
            .Where(link => taskMap.TryGetValue(link.TaskItemId, out var task) && !task.IsCompleted)
            .Select(link => taskMap[link.TaskItemId]);
        bool any = false;
        foreach (var task in open)
        {
            any = true;
            prompt.AppendLine($"- {CleanPromptField(task.Title)}" +
                (string.IsNullOrWhiteSpace(task.Brief)
                    ? ""
                    : $": {CleanPromptField(task.Brief)}"));
        }
        if (!any) prompt.AppendLine("- (none)");
        prompt.AppendLine("EXISTING CANDIDATES:");
        var candidateLinks = await _service.GetCandidatesAsync(target.Id);
        var activeTasks = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
        var linkedTaskIds = links.Select(link => link.TaskItemId).ToHashSet();
        var candidateTasks = candidateLinks
            .Select(candidate => activeTasks.FirstOrDefault(task =>
                task.Id == candidate.TaskItemId))
            .Where(task => task != null && !linkedTaskIds.Contains(task.Id))
            .Cast<TaskItem>()
            .ToList();
        foreach (var candidate in candidateTasks)
        {
            prompt.AppendLine($"- {CleanPromptField(candidate.Title)}" +
                (string.IsNullOrWhiteSpace(candidate.Brief)
                    ? ""
                    : $": {CleanPromptField(candidate.Brief)}"));
        }
        if (candidateTasks.Count == 0) prompt.AppendLine("- (none)");
        await Clipboard.SetTextAsync(prompt.ToString());
        await DisplayAlert("Copied", "Task-ideas prompt copied.", "OK");
    }

    private async Task ImportTaskIdeasAsync(SequenceTaskGroup group)
    {
        var dataPoints = await _service.GetDataPointsAsync(group.Id);
        var dataPointsById = dataPoints.ToDictionary(
            point => PointId(point.Id), StringComparer.OrdinalIgnoreCase);
        await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<TaskIdeaImportRow>
        {
            BuildPrompt = _ => "",
            SkipPromptStep = true,
            CopiedMessage = "",
            PasteTitle = "Import task ideas",
            PasteInstructions = $"Paste TASK rows for {group.Name}. Every selected row will be added to this sequence's candidates.",
            ValidateBeforeReviewAsync = text => ValidateSequenceHeaderAsync(group, text),
            Parse = text => ParseTaskIdeas(text, dataPointsById),
            ShowReview = true,
            ReviewTitle = $"Review candidate ideas · {group.Name}",
            ReviewPrimaryText = row => row.IsSkipped ? "Skipped line" : row.Title,
            ReviewLines = row => row.IsSkipped
                ?
                [
                    new LlmTableReviewLine(row.SkipReason, true),
                    new LlmTableReviewLine(row.RawLine)
                ]
                :
                [
                    new LlmTableReviewLine(row.Brief),
                    new LlmTableReviewLine(row.RelatedDataPointIds.Count == 0
                        ? "Related data points: none"
                        : $"Related data points: {string.Join(", ", row.RelatedDataPointIds.Select(id => dataPointsById[id].Title))}"),
                    new LlmTableReviewLine($"Suggested priority: {row.Priority} (not stored; candidate ratings use a different scale)")
                ],
            ApplyButtonText = "Add selected candidates",
            ApplyAsync = rows => ApplyTaskIdeasAsCandidatesAsync(group, rows, dataPointsById)
        });
    }

    private static LlmTableParseResult<TaskIdeaImportRow> ParseTaskIdeas(
        string text,
        IReadOnlyDictionary<string, SequenceDataPoint> dataPointsById)
    {
        var rows = new List<TaskIdeaImportRow>();
        string normalized = text.ReplaceLineEndings("\n");
        int lineNumber = 0;
        foreach (string raw in normalized.Split('\n'))
        {
            lineNumber++;
            string line = raw.Trim();
            if (line.Length == 0 ||
                IsMarkdownFenceLine(CleanCopiedHeaderLine(line)) ||
                IsSequenceHeaderLine(line) ||
                IsTaskSectionHeader(line)) continue;
            string[] parts = line.Split('|');
            if (!string.Equals(parts[0].Trim(), "TASK", StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(SkippedTaskIdeaLine(line, lineNumber, "Expected a TASK row."));
                continue;
            }
            if (parts.Length != 5)
            {
                rows.Add(SkippedTaskIdeaLine(line, lineNumber, "TASK requires exactly five fields."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(parts[1]) || string.IsNullOrWhiteSpace(parts[2]))
            {
                rows.Add(SkippedTaskIdeaLine(line, lineNumber, "TASK title and brief are required."));
                continue;
            }
            var relatedIds = parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(id => !string.Equals(id, "none", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var unknownIds = relatedIds.Where(id => !dataPointsById.ContainsKey(id)).ToList();
            if (unknownIds.Count > 0)
            {
                rows.Add(SkippedTaskIdeaLine(line, lineNumber,
                    $"Unknown related data point ID(s): {string.Join(", ", unknownIds)}."));
                continue;
            }
            if (!int.TryParse(parts[4].Trim(), out int priority) || priority < 0)
            {
                rows.Add(SkippedTaskIdeaLine(line, lineNumber, "Priority must be a non-negative number."));
                continue;
            }
            rows.Add(new TaskIdeaImportRow
            {
                Title = parts[1].Trim(),
                Brief = parts[2].Trim(),
                RelatedDataPointIds = relatedIds,
                Priority = priority
            });
        }
        return new(rows, []);
    }

    private static bool IsTaskSectionHeader(string line)
    {
        string header = line.Trim().Trim('[', ']').TrimEnd(':').Trim().ToUpperInvariant();
        return header is "TASK" or "TASKS" or "TASK IDEAS";
    }

    private static TaskIdeaImportRow SkippedTaskIdeaLine(
        string line,
        int lineNumber,
        string reason) => new()
        {
            IsSkipped = true,
            SkipReason = $"Line {lineNumber}: {reason}",
            RawLine = line
        };

    private async Task ApplyTaskIdeasAsCandidatesAsync(
        SequenceTaskGroup group,
        IReadOnlyList<TaskIdeaImportRow> rows,
        IReadOnlyDictionary<string, SequenceDataPoint> dataPointsById)
    {
        var applicable = rows.Where(row => !row.IsSkipped).ToList();
        foreach (var row in applicable)
        {
            string notes = $"Imported task idea from {group.Name} on {DateTime.Now:dd MMM yyyy}.";
            if (row.RelatedDataPointIds.Count > 0)
            {
                notes += $"\nRelated data points: {string.Join("; ", row.RelatedDataPointIds.Select(id => dataPointsById[id].Title))}";
            }
            var task = await _tasks.CreateTaskAsync(
                _auth.CurrentUsername,
                row.Title,
                group.Name,
                priority: 0,
                notes: notes,
                brief: row.Brief);
            await _service.AddCandidateAsync(group.Id, task.Id);
        }
        await DisplayAlert(
            "Imported",
            $"Added {applicable.Count} idea{(applicable.Count == 1 ? "" : "s")} to candidates.",
            "OK");
        await RefreshAsync();
    }

    private async Task<bool> ValidateSequenceHeaderAsync(
        SequenceTaskGroup current,
        string text)
    {
        string normalized = text.ReplaceLineEndings("\n");
        TryReadSequenceHeader(normalized, out string? key);

        if (string.Equals(key, SequenceKey(current), StringComparison.OrdinalIgnoreCase))
            return true;

        string title;
        string message;
        if (!string.IsNullOrWhiteSpace(key))
        {
            var groups = await _service.GetAllGroupsAsync();
            var other = groups.FirstOrDefault(group =>
                string.Equals(SequenceKey(group), key, StringComparison.OrdinalIgnoreCase));
            if (other != null)
            {
                title = "Sequence mismatch";
                message = $"This answer is for {other.Name}, but you're importing into {current.Name}.";
                return await ConfirmSequenceOverrideAsync(current, title, message);
            }
        }

        title = "Unverified sequence";
        message = $"This answer can't be verified as belonging to {current.Name}.";
        return await ConfirmSequenceOverrideAsync(current, title, message);
    }

    private static bool TryReadSequenceHeader(string normalizedText, out string? key)
    {
        key = null;
        foreach (string rawLine in normalizedText.Split('\n'))
        {
            string line = CleanCopiedHeaderLine(rawLine);
            if (line.Length == 0 || IsMarkdownFenceLine(line)) continue;
            if (!IsSequenceHeaderLine(line)) return false;

            string[] parts = line.Split('|');
            if (parts.Length != 3) return false;
            string candidate = RemoveCopyArtifacts(
                StripMarkdownWrapper(parts[1])).Trim();
            candidate = string.Concat(candidate.Where(character =>
                !char.IsWhiteSpace(character)));
            if (candidate.Length == 0) return false;
            key = candidate;
            return true;
        }
        return false;
    }

    private static string CleanCopiedHeaderLine(string value)
    {
        string cleaned = RemoveCopyArtifacts(value)
            .Replace('\u00A0', ' ')
            .Trim();
        if (cleaned.StartsWith('>'))
            cleaned = cleaned[1..].TrimStart();
        if (cleaned.Length > 6 &&
            ((cleaned.StartsWith("```", StringComparison.Ordinal) &&
              cleaned.EndsWith("```", StringComparison.Ordinal)) ||
             (cleaned.StartsWith("~~~", StringComparison.Ordinal) &&
              cleaned.EndsWith("~~~", StringComparison.Ordinal))))
            cleaned = cleaned[3..^3].Trim();
        return StripMarkdownWrapper(cleaned).Trim();
    }

    private static string RemoveCopyArtifacts(string value) =>
        string.Concat(value.Where(character => character is not
            ('\uFEFF' or '\u200B' or '\u200C' or '\u200D' or '\u2060')));

    private static bool IsMarkdownFenceLine(string line) =>
        line.StartsWith("```", StringComparison.Ordinal) ||
        line.StartsWith("~~~", StringComparison.Ordinal) ||
        line.All(character => character == '`' || character == '~');

    private static string StripMarkdownWrapper(string value)
    {
        string result = value.Trim();
        bool changed;
        do
        {
            changed = false;
            foreach ((string start, string end) in new[]
            {
                ("**", "**"), ("__", "__"), ("~~", "~~"),
                ("`", "`"), ("*", "*"), ("_", "_")
            })
            {
                if (result.Length <= start.Length + end.Length ||
                    !result.StartsWith(start, StringComparison.Ordinal) ||
                    !result.EndsWith(end, StringComparison.Ordinal) ||
                    result.IndexOf(end, start.Length, StringComparison.Ordinal) !=
                        result.Length - end.Length)
                    continue;
                result = result[start.Length..^end.Length].Trim();
                changed = true;
                break;
            }
        } while (changed);
        return result;
    }

    private async Task<bool> ConfirmSequenceOverrideAsync(
        SequenceTaskGroup current,
        string title,
        string message)
    {
        var completion = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        var cancel = MakeButton("Cancel", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        var importAnyway = MakeButton(
            $"Import into {current.Name} anyway",
            ThemeKey.WarningBackground,
            ThemeKey.WarningText);
        void Finish(bool result)
        {
            popup?.Close();
            completion.TrySetResult(result);
        }
        cancel.Clicked += (_, _) => Finish(false);
        importAnyway.Clicked += (_, _) => Finish(true);
        var header = (new Label
        {
            Text = title,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var body = (new Label
        {
            Text = message,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel, importAnyway }
        };
        popup = ViewportPopup.Show(this, body, actions, header, 680, 420);
        cancel.Focus();
        return await completion.Task;
    }

    private static string CleanPromptField(string? value) =>
        (value ?? "").ReplaceLineEndings(" ").Replace('|', '/').Trim();
}
