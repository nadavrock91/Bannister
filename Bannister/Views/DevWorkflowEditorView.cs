using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public class DevWorkflowEditorView : ContentView
{
    private readonly string _username;
    private readonly DevWorkflowService _service;
    private readonly bool _compact;
    private readonly DevWorkflow? _source;
    private readonly VerticalStackLayout _content = new() { Spacing = 10 };
    private readonly List<DevWorkflowStep> _steps = new();
    private readonly List<DevWorkflowCompletionAction> _completionActions = new();
    private Entry _name = null!;
    private string _draftName = "";
    private DevWorkflowStep? _editingStep;
    private DevWorkflowCompletionAction? _editingCompletionAction;

    public event Func<DevWorkflow, Task>? Saved;
    public event Func<Task>? Cancelled;
    public event Func<Task>? Deleted;

    public DevWorkflowEditorView(
        string username,
        DevWorkflowService service,
        DevWorkflow? workflow,
        bool compact = false)
    {
        _username = username;
        _service = service;
        _source = workflow;
        _compact = compact;
        Content = new ScrollView { Content = _content };
    }

    public async Task ActivateAsync()
    {
        _steps.Clear();
        _completionActions.Clear();
        _draftName = _source?.Name ?? "";
        if (_source != null)
        {
            foreach (var item in await _service.GetStepsAsync(_username, _source.Id))
                _steps.Add(Clone(item));
            foreach (var item in await _service.GetCompletionActionsAsync(_username, _source.Id))
                _completionActions.Add(Clone(item));
        }
        BuildUI();
    }

    private void BuildUI()
    {
        _content.Children.Clear();
        _content.Padding = _compact ? 8 : 16;
        _content.Children.Add((new Label
        {
            Text = _source == null ? "New Workflow" : "Edit Workflow",
            FontSize = _compact ? 21 : 25,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, _compact ? ThemeKey.HighlightVioletText : ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        _name = new Entry
        {
            Placeholder = "Workflow name",
            Text = _draftName,
            FontSize = 14
        };
        _name.TextChanged += (_, e) => _draftName = e.NewTextValue ?? "";
        _content.Children.Add(_name);
        _content.Children.Add(new Label { Text = "Steps", FontSize = 18, FontAttributes = FontAttributes.Bold });
        for (int i = 0; i < _steps.Count; i++)
            _content.Children.Add(BuildStepRow(_steps[i], i));
        _content.Children.Add(BuildStepForm());
        _content.Children.Add((new Label
        {
            Text = "When this run completes successfully",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        foreach (var action in _completionActions)
            _content.Children.Add(BuildCompletionActionRow(action));
        _content.Children.Add(BuildCompletionActionForm());

        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        save.Clicked += async (_, _) => await SaveAsync();
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        cancel.Clicked += async (_, _) => { if (Cancelled != null) await Cancelled.Invoke(); };
        var actions = new HorizontalStackLayout { Spacing = 7, Children = { save, cancel } };
        if (_source != null)
        {
            var delete = Button("Delete Workflow", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) => await DeleteAsync();
            actions.Children.Add(delete);
        }
        _content.Children.Add(actions);
    }

    private View BuildStepRow(DevWorkflowStep step, int index)
    {
        string text = !string.IsNullOrWhiteSpace(step.Title)
            ? step.Title
            : step.StepType == "Check"
                ? "Git up to date"
                : step.UseAllConstraints ? "All programming constraints" : step.Text;
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Children.Add(new Label
        {
            Text = $"{index + 1}. [{step.StepType}] {text}",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        });
        var buttons = new HorizontalStackLayout { Spacing = 4 };
        var edit = Small("Edit"); edit.Clicked += (_, _) => { _editingStep = step; BuildUI(); };
        var delete = Small("Delete", ThemeKey.ErrorButtonBackground); delete.Clicked += (_, _) => { _steps.Remove(step); if (_editingStep == step) _editingStep = null; BuildUI(); };
        var up = Small("↑"); up.IsEnabled = index > 0; up.Clicked += (_, _) => { Move(index, index - 1); };
        var down = Small("↓"); down.IsEnabled = index < _steps.Count - 1; down.Clicked += (_, _) => { Move(index, index + 1); };
        buttons.Children.Add(edit); buttons.Children.Add(delete); buttons.Children.Add(up); buttons.Children.Add(down);
        stack.Children.Add(buttons);
        return (new Border { Content = stack, Padding = 8, StrokeThickness = 1 }).ThemeColor(Border.StrokeProperty, ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    }

    private string DisplayHandler(string key) => _service.Handlers.TryGetValue(key, out var handler)
        ? $"{handler.DisplayName} ({handler.Provider})" : key;

    private View BuildStepForm()
    {
        var current = _editingStep;
        var stepTypes = new[] { "Manual", "Copy", "Check", "Check & confirm", "Wrap & Copy", "Paste & Apply", "Paste list", "Paste sections", "Paste JSON", "Read items", "Pick items", "Review list", "Git commit & push", "Run command", "Vercel deploy", "Deploy", "Choice" }
            .Concat(_service.Handlers.Values.Where(h => !h.IsParser).Select(h => h.Key))
            .Append(current?.StepType ?? "Manual")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(DisplayHandler, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var type = new Picker
        {
            Title = "Step type",
            ItemsSource = stepTypes.Select(DisplayHandler).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(stepTypes, current?.StepType ?? "Manual"))
        };
        var title = (new Entry
        {
            Placeholder = "Step title (optional)",
            Text = current?.Title ?? ""
        }).ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
          .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var text = new Editor
        {
            Placeholder = "Step text",
            Text = current?.Text ?? "",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 80
        }.ThemeColor(InputView.TextColorProperty, ThemeKey.CardText1)
         .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3)
         .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var all = new CheckBox { IsChecked = current?.UseAllConstraints ?? false };
        var allRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                all,
                new Label { Text = "Copy all programming constraints", VerticalOptions = LayoutOptions.Center }
            }
        };
        var checkKinds = _service.CheckHandlers.Values
            .OrderBy(handler => handler.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(handler => handler.Kind, StringComparer.OrdinalIgnoreCase)
            .ToList();
        int selectedCheckIndex = Math.Max(0, checkKinds.FindIndex(handler =>
            string.Equals(handler.Kind, current?.CheckKind, StringComparison.Ordinal)));
        var checkPicker = new Picker
        {
            Title = "Check",
            ItemsSource = checkKinds.Select(handler => handler.DisplayName).ToList(),
            SelectedIndex = selectedCheckIndex
        };
        var confirmUrl = Field("URL template ({var.name}, {output.name}, {state.name}, {project.name})", current?.ConfirmUrlTemplate);
        var confirmSuccessLabel = Field("Success button label", current?.ConfirmSuccessLabel);
        var confirmFailureLabel = Field("Failure button label", current?.ConfirmFailureLabel);
        var confirmFailurePrompt = new Editor
        {
            Placeholder = "Optional failure prompt template ({var.name}, {output.name}, {state.name}, {project.constraints})",
            Text = current?.ConfirmFailurePromptTemplate ?? "",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 120
        }.ThemeColor(InputView.TextColorProperty, ThemeKey.CardText1)
         .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3)
         .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var requireGit = new CheckBox { IsChecked = current?.RequireGitUpToDate == true };
        var requireGitRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                requireGit,
                (new Label
                {
                    Text = "Require git up to date before running",
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        var prefix = new Editor
        {
            Placeholder = "Prefix ({project.name}, {project.context}, {project.closing}, {project.constraints}, {var.name}, {output.name}, {state.name})",
            Text = current?.WrapPrefix ?? "",
            HeightRequest = 90,
            AutoSize = EditorAutoSizeOption.Disabled
        };
        var suffix = new Editor
        {
            Placeholder = "Suffix ({project.name}, {project.context}, {project.closing}, {project.constraints}, {var.name}, {output.name}, {state.name})",
            Text = current?.WrapSuffix ?? "",
            HeightRequest = 90,
            AutoSize = EditorAutoSizeOption.Disabled
        };
        var wrapTemplateOnly = new CheckBox { IsChecked = current?.WrapTemplateOnly == true };
        var wrapTemplateOnlyRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                wrapTemplateOnly,
                (new Label
                {
                    Text = "Prefix and suffix contain the whole prompt (no body input)",
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        var appendConstraints = new CheckBox { IsChecked = current?.AppendConstraints ?? false };
        var appendConstraintsRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                appendConstraints,
                new Label { Text = "Append programming constraints", VerticalOptions = LayoutOptions.Center }
            }
        };
        Entry Field(string hint, string? value) => (new Entry { Placeholder = hint, Text = value })
            .ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3);
        var input = Field("Saved input name (optional)", current?.InputName);
        var output = Field("Save output as", current?.OutputName);
        var itemQuery = Field("Registered item-source query name", current?.ItemQueryName);
        var readLimitField = Field(
            "Limit field name (optional, e.g. role)", current?.ReadLimitField);
        var readLimitValue = Field(
            "Limit field value (e.g. candidate)", current?.ReadLimitValue);
        var readLimitCount = Field(
            "Max items with that field value",
            (current?.ReadLimitCount ?? 0) > 0 ? current!.ReadLimitCount!.Value.ToString() : "");
        readLimitCount.Keyboard = Keyboard.Numeric;
        var pickCount = Field("Default count", Math.Max(1, current?.PickCount ?? 5).ToString());
        pickCount.Keyboard = Keyboard.Numeric;
        var includedGroups = new Editor
        {
            Placeholder = "Included groups (optional; comma-separated or one per line)",
            Text = current?.IncludedGroups ?? "",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 70
        }.ThemeColor(InputView.TextColorProperty, ThemeKey.CardText1)
         .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3)
         .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var listSaveState = Field("Also save to project list (state key)", current?.ListSaveStateKey);
        string[] saveModes = ["replace", "append"];
        var listSaveMode = new Picker
        {
            Title = "Project list save mode",
            ItemsSource = saveModes,
            SelectedIndex = Math.Max(0, Array.IndexOf(saveModes, current?.ListSaveMode ?? "replace"))
        }.ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1);
        var listExcludeState = Field("Leave out titles in project list (state key)", current?.ListExcludeStateKey);
        var listDisplayLabel = Field("Saved project list display label", current?.ListStateDisplayLabel);
        var pickSourceState = Field("Source project list (empty uses run output)", current?.PickSourceStateKey);
        var pickExcludeState = Field("Exclude titles in project list", current?.PickExcludeStateKey);
        var pickBlockState = Field("Allow blocking into project list", current?.PickBlockStateKey);
        var pickBlockLabel = Field("Blocked-list display label", current?.PickBlockDisplayLabel);
        var pickBlockRemove = Field("Blocked-list remove button label", current?.PickBlockRemoveLabel);
        string[] pickModes = ["random", "first", "choose"];
        var pickMode = new Picker
        {
            Title = "Picking mode",
            ItemsSource = pickModes,
            SelectedIndex = Math.Max(0, Array.IndexOf(pickModes, current?.PickMode ?? "random"))
        };
        var pickFilterField = Field("Only items where field (optional)", current?.PickFilterField);
        string[] pickFilterModes = ["", "empty", "not empty"];
        var pickFilterMode = new Picker
        {
            Title = "Item filter",
            ItemsSource = new[] { "No filter", "Is empty", "Is not empty" },
            SelectedIndex = Math.Max(0, Array.IndexOf(
                pickFilterModes, current?.PickFilterMode ?? ""))
        };
        var pickGroupField = Field("Group picker items by field (optional)", current?.PickGroupField);
        var pickGroupLabels = new Editor
        {
            Placeholder = "Group heading labels JSON, e.g. {\"sequence\":\"Pending\"}",
            Text = current?.PickGroupLabelsJson ?? "{}",
            MinimumHeightRequest = 75,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var pickGroupBadges = new Editor
        {
            Placeholder = "Item badges JSON, e.g. {\"next\":\"next\"}",
            Text = current?.PickGroupBadgesJson ?? "{}",
            MinimumHeightRequest = 75,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var pickAllowSearch = new CheckBox { IsChecked = current?.PickAllowSourceSearch == true };
        var pickAllowSearchRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                pickAllowSearch,
                (new Label { Text = "Allow Add existing from the bound item source", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        var pickAllowCreate = new CheckBox { IsChecked = current?.PickAllowSourceCreate == true };
        var pickAllowCreateRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                pickAllowCreate,
                (new Label { Text = "Allow New from the bound item source", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        var pickAllowEmpty = new CheckBox { IsChecked = current?.PickAllowEmpty == true };
        var pickAllowEmptyRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                pickAllowEmpty,
                (new Label { Text = "Allow continuing with no items", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        var pickEmptyHint = Field("Allow-empty hint (optional)", current?.PickEmptyHint);
        var conditionKey = Field("Only run based on project memory key (optional)", current?.ConditionStateKey);
        var conditionOutput = Field("Only run based on run output (optional)", current?.ConditionOutputName);
        string[] conditionModes = ["", "empty", "not empty"];
        var conditionMode = new Picker
        {
            Title = "Condition: none / is empty / is not empty",
            ItemsSource = new[] { "Always run", "Value is empty", "Value is not empty" },
            SelectedIndex = Math.Max(0, Array.IndexOf(conditionModes, current?.ConditionMode ?? ""))
        };
        var conditionReason = Field("Not-needed reason", current?.ConditionReason);
        var stepActions = new Editor
        {
            Placeholder = "Completion actions JSON (advanced)",
            Text = current?.CompletionActionsJson ?? "[]",
            MinimumHeightRequest = 80,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var choicePrompt = Field("Choice prompt", current?.ChoicePrompt);
        var choices = new Editor
        {
            Placeholder = "Choices JSON (up to four choices, each with label and actions)",
            Text = current?.ChoicesJson ?? "[]",
            MinimumHeightRequest = 100,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var reviewRules = new Editor
        {
            Placeholder = "Automatic review rules JSON",
            Text = current?.ReviewRulesJson ?? "[]",
            MinimumHeightRequest = 100,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var reviewButtons = new Editor
        {
            Placeholder = "Per-item review buttons JSON",
            Text = current?.ReviewButtonsJson ?? "[]",
            MinimumHeightRequest = 100,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var reviewPromptLabel = Field("Review prompt button label", current?.ReviewPromptLabel);
        var reviewPromptTemplate = new Editor
        {
            Placeholder = "Review prompt template ({items}, project/output/state placeholders)",
            Text = current?.ReviewPromptTemplate ?? "",
            MinimumHeightRequest = 120,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var reviewPromptField = Field("Prompt item field condition", current?.ReviewPromptField);
        var reviewPromptValue = Field("Prompt item field value", current?.ReviewPromptValue);
        var reviewPromptNegate = new CheckBox { IsChecked = current?.ReviewPromptNegate == true };
        var reviewTargetItemKey = Field(
            "Target source item key field (optional, e.g. id)",
            current?.ReviewTargetItemKeyField);
        var reviewInitialItemsInput = Field(
            "Pre-collect items from output (optional)", current?.ReviewInitialItemsInput);
        var reviewInitialCollectOutput = Field(
            "Pre-collect into output", current?.ReviewInitialCollectOutput);
        var reviewCompactLayout = new CheckBox { IsChecked = current?.ReviewCompactLayout == true };
        var reviewCompactLayoutRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                reviewCompactLayout,
                (new Label { Text = "Use compact review rows", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        var reviewGroupField = Field("Sort/group by field (optional)", current?.ReviewGroupField);
        var reviewGroups = new Editor
        {
            Placeholder = "Ordered groups JSON (value, label, startCollapsed)",
            Text = current?.ReviewGroupsJson ?? "[]",
            MinimumHeightRequest = 80,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var reviewDisplayFields = Field(
            "Compact display fields (comma or line separated)", current?.ReviewDisplayFields);
        var reviewHiddenFields = Field(
            "Hidden fields (comma or line separated)", current?.ReviewHiddenFields);
        var reviewPromptNegateRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                reviewPromptNegate,
                (new Label { Text = "Prompt condition is not equal", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        var jsonMappings = new Editor
        {
            Placeholder = "JSON field mappings (path, outputName, required, allowedValues)",
            Text = current?.JsonMappingsJson ?? "[]",
            MinimumHeightRequest = 110,
            AutoSize = EditorAutoSizeOption.TextChanges
        };
        var pasteSections = DevWorkflowService.ReadPasteSections(current?.SectionsJson);
        var pasteSectionRows = new VerticalStackLayout { Spacing = 6 };
        var addPasteSection = Small("Add section", ThemeKey.SecondaryButtonBackground);
        var pasteSectionSettings = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                (new Label
                {
                    Text = "Sections are matched case-insensitively as LABEL: and saved to separate outputs.",
                    FontSize = 11,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                pasteSectionRows,
                addPasteSection
            }
        };
        void RebuildPasteSections()
        {
            pasteSectionRows.Children.Clear();
            for (int index = 0; index < pasteSections.Count; index++)
            {
                var section = pasteSections[index];
                var label = Field("Label to find", section.Label);
                var sectionOutput = Field("Output name", section.OutputName);
                var required = new CheckBox { IsChecked = section.Required };
                var requiredRow = new HorizontalStackLayout
                {
                    Spacing = 5,
                    Children =
                    {
                        required,
                        (new Label { Text = "Required", VerticalOptions = LayoutOptions.Center })
                            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
                    }
                };
                label.TextChanged += (_, _) =>
                    section.Label = label.Text?.ReplaceLineEndings("\n") ?? "";
                sectionOutput.TextChanged += (_, _) =>
                    section.OutputName = sectionOutput.Text?.ReplaceLineEndings("\n") ?? "";
                required.CheckedChanged += (_, args) => section.Required = args.Value;
                var remove = Small("Remove", ThemeKey.ErrorButtonBackground);
                int removeIndex = index;
                remove.Clicked += (_, _) =>
                {
                    pasteSections.RemoveAt(removeIndex);
                    RebuildPasteSections();
                };
                pasteSectionRows.Children.Add(Card(new VerticalStackLayout
                {
                    Spacing = 5,
                    Children = { label, sectionOutput, requiredRow, remove }
                }));
            }
        }
        addPasteSection.Clicked += (_, _) =>
        {
            pasteSections.Add(new DevWorkflowPasteSection { Required = true });
            RebuildPasteSections();
        };
        RebuildPasteSections();
        var begin = Field("BEGIN marker or label", current?.BeginMarker);
        var end = Field("END marker (empty for label)", current?.EndMarker);
        var yes = Field("Approved next step number (optional)", current?.ApprovedNext);
        var no = Field("Rejected next step number (optional)", current?.RejectedNext);
        var parserNames = new[] { "marker block" }
            .Concat(_service.Handlers.Values.Where(h => h.IsParser).Select(h => h.Key))
            .Append(current?.Parser ?? "marker block")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(DisplayHandler, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var parser = (new Picker { ItemsSource = parserNames.Select(DisplayHandler).ToList(), SelectedIndex = parserNames.IndexOf(current?.Parser ?? "marker block") })
            .ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1);
        void UpdateFields()
        {
            string selected = stepTypes[Math.Max(0, type.SelectedIndex)];
            text.IsVisible = selected is not ("Check" or "Check & confirm" or "Paste list" or "Paste sections" or "Paste JSON" or "Read items" or "Pick items" or "Review list" or "Vercel deploy" or "Deploy" or "Choice");
            text.Placeholder = selected switch
            {
                "Wrap & Copy" => "Step name",
                "Git commit & push" => "Commit message template ({var.name}, {output.name})",
                "Run command" => "Command template ({var.name}, {output.name})",
                _ => "Step text"
            };
            input.IsVisible = selected is "Copy" or "Pick items" or "Review list" ||
                              selected == "Wrap & Copy" && !wrapTemplateOnly.IsChecked;
            input.Placeholder = selected is "Pick items" or "Review list"
                ? "Source output name"
                : "Saved input name (optional)";
            parser.IsVisible = selected == "Paste & Apply";
            begin.IsVisible = end.IsVisible = parser.IsVisible && parser.SelectedIndex == 0;
            output.IsVisible = begin.IsVisible ||
                (input.IsVisible && selected != "Review list") || selected is "Paste list" or "Paste JSON" or "Read items";
            output.Placeholder = selected == "Paste JSON"
                ? "Base output name (whole JSON becomes <name>_json)"
                : selected is "Paste list" or "Read items" ? "Output name"
                : selected == "Pick items" ? "Result output name" : "Save output as";
            pickCount.IsVisible = includedGroups.IsVisible = pickMode.IsVisible =
                pickFilterField.IsVisible = pickFilterMode.IsVisible = pickGroupField.IsVisible =
                pickGroupLabels.IsVisible = pickGroupBadges.IsVisible =
                pickAllowSearchRow.IsVisible = pickAllowCreateRow.IsVisible =
                pickAllowEmptyRow.IsVisible = pickEmptyHint.IsVisible =
                selected == "Pick items";
            listSaveState.IsVisible = listSaveMode.IsVisible = listExcludeState.IsVisible =
                listDisplayLabel.IsVisible = selected == "Paste list";
            pickSourceState.IsVisible = pickExcludeState.IsVisible = pickBlockState.IsVisible =
                pickBlockLabel.IsVisible = pickBlockRemove.IsVisible = selected == "Pick items";
            pasteSectionSettings.IsVisible = selected == "Paste sections";
            allRow.IsVisible = selected == "Copy";
            checkPicker.IsVisible = selected == "Check";
            confirmUrl.IsVisible = confirmSuccessLabel.IsVisible = confirmFailureLabel.IsVisible =
                confirmFailurePrompt.IsVisible = selected == "Check & confirm";
            requireGitRow.IsVisible = selected is "Run command" or "Vercel deploy" or "Deploy";
            prefix.IsVisible = selected == "Wrap & Copy";
            suffix.IsVisible = selected == "Wrap & Copy";
            wrapTemplateOnlyRow.IsVisible = selected == "Wrap & Copy";
            appendConstraintsRow.IsVisible = selected == "Wrap & Copy";
            choicePrompt.IsVisible = choices.IsVisible = selected == "Choice";
            reviewRules.IsVisible = reviewButtons.IsVisible = reviewPromptLabel.IsVisible =
                reviewPromptTemplate.IsVisible = reviewPromptField.IsVisible =
                reviewPromptValue.IsVisible = reviewPromptNegateRow.IsVisible =
                reviewTargetItemKey.IsVisible = reviewInitialItemsInput.IsVisible =
                reviewInitialCollectOutput.IsVisible = reviewCompactLayoutRow.IsVisible =
                reviewGroupField.IsVisible = reviewGroups.IsVisible =
                reviewDisplayFields.IsVisible = reviewHiddenFields.IsVisible =
                selected == "Review list";
            jsonMappings.IsVisible = selected == "Paste JSON";
            itemQuery.IsVisible = readLimitField.IsVisible = readLimitValue.IsVisible =
                readLimitCount.IsVisible = selected == "Read items";
        }
        parser.SelectedIndexChanged += (_, _) => UpdateFields();
        string previousSelectedType = current?.StepType ?? "Manual";
        type.SelectedIndexChanged += (_, _) =>
        {
            string selected = stepTypes[Math.Max(0, type.SelectedIndex)];
            if (selected == "Deploy" && previousSelectedType != "Deploy")
                requireGit.IsChecked = true;
            previousSelectedType = selected;
            UpdateFields();
        };
        wrapTemplateOnly.CheckedChanged += (_, _) => UpdateFields();
        UpdateFields();
        var apply = Button(current == null ? "Add Step" : "Update Step", ThemeKey.ButtonPrimaryBackground);
        apply.Clicked += (_, _) =>
        {
            string selected = stepTypes[Math.Max(0, type.SelectedIndex)];
            if (selected == "Wrap & Copy" && string.IsNullOrWhiteSpace(text.Text)) return;
            if (selected is not ("Check" or "Check & confirm" or "Paste list" or "Paste sections" or "Paste JSON" or "Read items" or "Pick items" or "Review list" or "Vercel deploy" or "Deploy" or "Choice") &&
                !(selected == "Copy" && all.IsChecked) && string.IsNullOrWhiteSpace(text.Text)) return;
            if (selected == "Choice")
            {
                try
                {
                    var parsedChoices = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowChoice>>(
                        (choices.Text ?? "[]").ReplaceLineEndings("\n")) ?? [];
                    if (parsedChoices.Count is < 1 or > 4 || parsedChoices.Any(choice => string.IsNullOrWhiteSpace(choice.Label))) return;
                }
                catch (System.Text.Json.JsonException) { return; }
            }
            try
            {
                _ = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowCompletionAction>>(
                    (stepActions.Text ?? "[]").ReplaceLineEndings("\n")) ?? [];
            }
            catch (System.Text.Json.JsonException) { return; }
            if (selected == "Review list")
            {
                try
                {
                    _ = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowReviewRule>>(
                        (reviewRules.Text ?? "[]").ReplaceLineEndings("\n")) ?? [];
                    _ = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowReviewButton>>(
                        (reviewButtons.Text ?? "[]").ReplaceLineEndings("\n")) ?? [];
                    _ = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowReviewGroup>>(
                        (reviewGroups.Text ?? "[]").ReplaceLineEndings("\n")) ?? [];
                }
                catch (System.Text.Json.JsonException) { return; }
            }
            if (selected == "Paste JSON")
            {
                try
                {
                    _ = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowJsonFieldMapping>>(
                        (jsonMappings.Text ?? "[]").ReplaceLineEndings("\n")) ?? [];
                }
                catch (System.Text.Json.JsonException) { return; }
            }
            if (selected == "Check & confirm" &&
                (string.IsNullOrWhiteSpace(Value(confirmUrl)) ||
                 string.IsNullOrWhiteSpace(Value(confirmSuccessLabel)) ||
                 string.IsNullOrWhiteSpace(Value(confirmFailureLabel)))) return;
            var item = current ?? new DevWorkflowStep();
            string? Value(Entry field) => field.Text?.ReplaceLineEndings("\n").Trim();
            if (parser.IsVisible && ((parser.SelectedIndex == 0 && string.IsNullOrWhiteSpace(Value(output))) ||
                (begin.IsVisible && string.IsNullOrWhiteSpace(Value(begin))))) return;
            if (selected == "Paste list" && string.IsNullOrWhiteSpace(Value(output))) return;
            if (selected == "Paste JSON" && string.IsNullOrWhiteSpace(Value(output))) return;
            if (selected == "Read items" &&
                (string.IsNullOrWhiteSpace(Value(itemQuery)) || string.IsNullOrWhiteSpace(Value(output)))) return;
            int parsedReadLimit = 0;
            if (selected == "Read items")
            {
                bool hasReadLimit = !string.IsNullOrWhiteSpace(Value(readLimitField)) ||
                                    !string.IsNullOrWhiteSpace(Value(readLimitValue)) ||
                                    !string.IsNullOrWhiteSpace(Value(readLimitCount));
                if (hasReadLimit &&
                    (string.IsNullOrWhiteSpace(Value(readLimitField)) ||
                     string.IsNullOrWhiteSpace(Value(readLimitValue)) ||
                     !int.TryParse(Value(readLimitCount), out parsedReadLimit) ||
                     parsedReadLimit <= 0)) return;
            }
            if (selected == "Pick items" &&
                ((string.IsNullOrWhiteSpace(Value(input)) &&
                  string.IsNullOrWhiteSpace(Value(pickSourceState))) ||
                 string.IsNullOrWhiteSpace(Value(output)))) return;
            if (selected == "Pick items")
            {
                try
                {
                    _ = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                        (pickGroupLabels.Text ?? "{}").ReplaceLineEndings("\n"));
                    _ = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                        (pickGroupBadges.Text ?? "{}").ReplaceLineEndings("\n"));
                }
                catch (System.Text.Json.JsonException) { return; }
            }
            if (selected == "Review list" &&
                (string.IsNullOrWhiteSpace(Value(input)) ||
                 string.IsNullOrWhiteSpace(Value(reviewInitialItemsInput)) !=
                 string.IsNullOrWhiteSpace(Value(reviewInitialCollectOutput)))) return;
            if (selected == "Paste sections")
            {
                var normalizedSections = pasteSections.Select(section => new DevWorkflowPasteSection
                {
                    Label = (section.Label ?? "").ReplaceLineEndings("\n").Trim(),
                    OutputName = (section.OutputName ?? "").ReplaceLineEndings("\n").Trim(),
                    Required = section.Required
                }).ToList();
                if (normalizedSections.Count == 0 ||
                    normalizedSections.Any(section => section.Label.Length == 0 ||
                        !DevWorkflowService.IsValidVariableName(section.OutputName)) ||
                    normalizedSections.Select(section => section.Label)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalizedSections.Count ||
                    normalizedSections.Select(section => section.OutputName)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalizedSections.Count)
                    return;
                pasteSections.Clear();
                pasteSections.AddRange(normalizedSections);
            }
            foreach (var target in new[] { Value(yes), Value(no) })
                if (!string.IsNullOrEmpty(target) && (!int.TryParse(target, out int n) || n < 1)) return;
            item.InputName = input.IsVisible ? Value(input) : null;
            item.OutputName = output.IsVisible ? Value(output) : null;
            item.Parser = parser.IsVisible ? parserNames[parser.SelectedIndex] : null;
            item.BeginMarker = Value(begin); item.EndMarker = Value(end);
            item.ApprovedNext = Value(yes); item.RejectedNext = Value(no);
            item.StepType = selected;
            item.Title = title.Text?.ReplaceLineEndings("\n").Trim() ?? "";
            item.Text = selected is "Vercel deploy" or "Check & confirm" or "Deploy" or "Review list" or "Paste JSON"
                ? ""
                : text.Text?.ReplaceLineEndings("\n").Trim() ?? "";
            item.UseAllConstraints = selected == "Copy" && all.IsChecked;
            item.CheckKind = selected == "Check" && checkKinds.Count > 0
                ? checkKinds[Math.Max(0, checkPicker.SelectedIndex)].Kind
                : "";
            item.WrapPrefix = selected == "Wrap & Copy"
                ? prefix.Text?.ReplaceLineEndings("\n").Trim() ?? ""
                : "";
            item.WrapSuffix = selected == "Wrap & Copy"
                ? suffix.Text?.ReplaceLineEndings("\n").Trim() ?? ""
                : "";
            item.WrapTemplateOnly = selected == "Wrap & Copy" && wrapTemplateOnly.IsChecked;
            item.AppendConstraints = selected == "Wrap & Copy" && appendConstraints.IsChecked;
            if (pickCount.IsVisible &&
                (!int.TryParse(Value(pickCount), out int parsedCount) || parsedCount < 1)) return;
            item.PickCount = pickCount.IsVisible ? int.Parse(Value(pickCount)!) : 5;
            item.IncludedGroups = includedGroups.IsVisible
                ? (includedGroups.Text ?? "").ReplaceLineEndings("\n").Trim()
                : "";
            item.ListSaveStateKey = listSaveState.IsVisible ? Value(listSaveState) ?? "" : "";
            item.ListSaveMode = listSaveState.IsVisible
                ? saveModes[Math.Max(0, listSaveMode.SelectedIndex)] : "replace";
            item.ListExcludeStateKey = listExcludeState.IsVisible ? Value(listExcludeState) ?? "" : "";
            item.ListStateDisplayLabel = listDisplayLabel.IsVisible ? Value(listDisplayLabel) ?? "" : "";
            item.PickSourceStateKey = pickSourceState.IsVisible ? Value(pickSourceState) ?? "" : "";
            item.PickExcludeStateKey = pickExcludeState.IsVisible ? Value(pickExcludeState) ?? "" : "";
            item.PickBlockStateKey = pickBlockState.IsVisible ? Value(pickBlockState) ?? "" : "";
            item.PickBlockDisplayLabel = pickBlockLabel.IsVisible ? Value(pickBlockLabel) ?? "" : "";
            item.PickBlockRemoveLabel = pickBlockRemove.IsVisible ? Value(pickBlockRemove) ?? "" : "";
            item.PickMode = pickMode.IsVisible
                ? pickModes[Math.Max(0, pickMode.SelectedIndex)] : "random";
            item.PickFilterField = pickFilterField.IsVisible ? Value(pickFilterField) ?? "" : "";
            item.PickFilterMode = pickFilterMode.IsVisible
                ? pickFilterModes[Math.Max(0, pickFilterMode.SelectedIndex)] : "";
            item.PickGroupField = pickGroupField.IsVisible ? Value(pickGroupField) ?? "" : "";
            item.PickGroupLabelsJson = pickGroupLabels.IsVisible
                ? (pickGroupLabels.Text ?? "{}").ReplaceLineEndings("\n").Trim() : "{}";
            item.PickGroupBadgesJson = pickGroupBadges.IsVisible
                ? (pickGroupBadges.Text ?? "{}").ReplaceLineEndings("\n").Trim() : "{}";
            item.PickAllowSourceSearch = pickAllowSearchRow.IsVisible && pickAllowSearch.IsChecked;
            item.PickAllowSourceCreate = pickAllowCreateRow.IsVisible && pickAllowCreate.IsChecked;
            item.PickAllowEmpty = pickAllowEmptyRow.IsVisible && pickAllowEmpty.IsChecked;
            item.PickEmptyHint = pickEmptyHint.IsVisible ? Value(pickEmptyHint) ?? "" : "";
            item.ConditionStateKey = Value(conditionKey) ?? "";
            item.ConditionOutputName = Value(conditionOutput) ?? "";
            item.ConditionMode = conditionModes[Math.Max(0, conditionMode.SelectedIndex)];
            item.ConditionReason = Value(conditionReason) ?? "";
            item.CompletionActionsJson = (stepActions.Text ?? "[]").ReplaceLineEndings("\n").Trim();
            item.ChoicePrompt = selected == "Choice" ? Value(choicePrompt) ?? "" : "";
            item.ChoicesJson = selected == "Choice"
                ? (choices.Text ?? "[]").ReplaceLineEndings("\n").Trim() : "[]";
            item.ReviewRulesJson = selected == "Review list"
                ? (reviewRules.Text ?? "[]").ReplaceLineEndings("\n").Trim() : "[]";
            item.ReviewButtonsJson = selected == "Review list"
                ? (reviewButtons.Text ?? "[]").ReplaceLineEndings("\n").Trim() : "[]";
            item.ReviewPromptLabel = selected == "Review list" ? Value(reviewPromptLabel) ?? "" : "";
            item.ReviewPromptTemplate = selected == "Review list"
                ? (reviewPromptTemplate.Text ?? "").ReplaceLineEndings("\n").Trim() : "";
            item.ReviewPromptField = selected == "Review list" ? Value(reviewPromptField) ?? "" : "";
            item.ReviewPromptValue = selected == "Review list" ? Value(reviewPromptValue) ?? "" : "";
            item.ReviewPromptNegate = selected == "Review list" && reviewPromptNegate.IsChecked;
            item.ReviewTargetItemKeyField = selected == "Review list"
                ? Value(reviewTargetItemKey) ?? "" : "";
            item.ReviewInitialItemsInput = selected == "Review list"
                ? Value(reviewInitialItemsInput) ?? "" : "";
            item.ReviewInitialCollectOutput = selected == "Review list"
                ? Value(reviewInitialCollectOutput) ?? "" : "";
            item.ReviewCompactLayout = selected == "Review list" && reviewCompactLayout.IsChecked;
            item.ReviewGroupField = selected == "Review list" ? Value(reviewGroupField) ?? "" : "";
            item.ReviewGroupsJson = selected == "Review list"
                ? (reviewGroups.Text ?? "[]").ReplaceLineEndings("\n").Trim() : "[]";
            item.ReviewDisplayFields = selected == "Review list"
                ? Value(reviewDisplayFields) ?? "" : "";
            item.ReviewHiddenFields = selected == "Review list"
                ? Value(reviewHiddenFields) ?? "" : "";
            item.JsonMappingsJson = selected == "Paste JSON"
                ? (jsonMappings.Text ?? "[]").ReplaceLineEndings("\n").Trim() : "[]";
            item.ItemQueryName = selected == "Read items" ? Value(itemQuery) ?? "" : "";
            item.ReadLimitField = selected == "Read items" ? Value(readLimitField) ?? "" : "";
            item.ReadLimitValue = selected == "Read items" ? Value(readLimitValue) ?? "" : "";
            item.ReadLimitCount = selected == "Read items" ? parsedReadLimit : 0;
            item.SectionsJson = selected == "Paste sections"
                ? DevWorkflowService.WritePasteSections(pasteSections)
                : "[]";
            item.ConfirmUrlTemplate = selected == "Check & confirm" ? Value(confirmUrl) ?? "" : "";
            item.ConfirmSuccessLabel = selected == "Check & confirm" ? Value(confirmSuccessLabel) ?? "Confirmed" : "Confirmed";
            item.ConfirmFailureLabel = selected == "Check & confirm" ? Value(confirmFailureLabel) ?? "Failed" : "Failed";
            item.ConfirmFailurePromptTemplate = selected == "Check & confirm"
                ? (confirmFailurePrompt.Text ?? "").ReplaceLineEndings("\n").Trim()
                : "";
            item.RequireGitUpToDate = (selected is "Run command" or "Vercel deploy" or "Deploy") && requireGit.IsChecked;
            if (current == null) _steps.Add(item);
            _editingStep = null;
            BuildUI();
        };
        var form = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                new Label { Text = current == null ? "Add Step" : "Edit Step", FontSize = 16, FontAttributes = FontAttributes.Bold },
                type, title, text, allRow, checkPicker, confirmUrl, confirmSuccessLabel,
                confirmFailureLabel, confirmFailurePrompt, requireGitRow, prefix, suffix,
                wrapTemplateOnlyRow, appendConstraintsRow,
                input, pickCount, includedGroups, pickMode, pickFilterField, pickFilterMode,
                pickGroupField, pickGroupLabels, pickGroupBadges,
                pickAllowSearchRow, pickAllowCreateRow, pickAllowEmptyRow, pickEmptyHint,
                listSaveState, listSaveMode, listExcludeState,
                listDisplayLabel, pickSourceState, pickExcludeState, pickBlockState, pickBlockLabel,
                pickBlockRemove, conditionKey, conditionOutput, conditionMode, conditionReason, stepActions,
                choicePrompt, choices, reviewRules, reviewButtons, reviewPromptLabel,
                reviewPromptTemplate, reviewPromptField, reviewPromptValue, reviewPromptNegateRow,
                reviewTargetItemKey, reviewInitialItemsInput, reviewInitialCollectOutput,
                reviewCompactLayoutRow, reviewGroupField, reviewGroups,
                reviewDisplayFields, reviewHiddenFields,
                jsonMappings, itemQuery, readLimitField, readLimitValue, readLimitCount,
                pasteSectionSettings, parser, begin, end, output, yes, no, apply
            }
        };
        if (current != null)
        {
            var cancel = Small("Cancel edit");
            cancel.Clicked += (_, _) => { _editingStep = null; BuildUI(); };
            form.Children.Add(cancel);
        }
        return Card(form);
    }

    private View BuildCompletionActionRow(DevWorkflowCompletionAction action)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6
        };
        string value = string.IsNullOrWhiteSpace(action.ValueTemplate)
            ? ""
            : $" · {action.ValueTemplate}";
        row.Add((new Label
        {
            Text = $"{action.Operation} {action.StateKey}{value}",
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
        var buttons = new HorizontalStackLayout { Spacing = 4 };
        var edit = Small("Edit");
        edit.Clicked += (_, _) => { _editingCompletionAction = action; BuildUI(); };
        var delete = Small("Delete", ThemeKey.ErrorButtonBackground);
        delete.Clicked += (_, _) =>
        {
            _completionActions.Remove(action);
            if (_editingCompletionAction == action) _editingCompletionAction = null;
            BuildUI();
        };
        buttons.Children.Add(edit);
        buttons.Children.Add(delete);
        row.Add(buttons, 1, 0);
        return Card(row);
    }

    private View BuildCompletionActionForm()
    {
        var current = _editingCompletionAction;
        string[] operations = ["set", "increment", "append log", "append list", "remove from list", "clear", "set item field", "invoke item action"];
        string[] kinds = ["text", "number", "list", "log"];
        var operation = new Picker
        {
            Title = "Operation",
            ItemsSource = operations,
            SelectedIndex = Math.Max(0, Array.IndexOf(operations, current?.Operation ?? "set"))
        }.ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1);
        var key = (new Entry
        {
            Placeholder = "State key",
            Text = current?.StateKey ?? ""
        }).ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
          .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var kind = new Picker
        {
            Title = "State kind",
            ItemsSource = kinds,
            SelectedIndex = Math.Max(0, Array.IndexOf(kinds, current?.StateKind ?? "text"))
        }.ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1);
        var value = new Editor
        {
            Placeholder = "Value template ({output.name}, {var.name}, {state.name})",
            Text = current?.ValueTemplate ?? "",
            MinimumHeightRequest = 80,
            AutoSize = EditorAutoSizeOption.TextChanges
        }.ThemeColor(InputView.TextColorProperty, ThemeKey.CardText1)
         .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3)
         .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var label = (new Entry
        {
            Placeholder = "Display label (optional)",
            Text = current?.DisplayLabel ?? ""
        }).ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
          .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var itemField = (new Entry
        {
            Placeholder = "Item field name",
            Text = current?.ItemFieldName ?? ""
        }).ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
          .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var itemAction = (new Entry
        {
            Placeholder = "Item action name",
            Text = current?.ItemActionName ?? ""
        }).ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
          .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var itemList = new Editor
        {
            Placeholder = "Optional list template, e.g. {output.selected}; leave empty for a Review item",
            Text = current?.ItemListTemplate ?? "",
            MinimumHeightRequest = 70,
            AutoSize = EditorAutoSizeOption.TextChanges
        }.ThemeColor(InputView.TextColorProperty, ThemeKey.CardText1)
         .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3)
         .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var show = new CheckBox { IsChecked = current?.ShowOnHeader == true };
        var showRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                show,
                (new Label { Text = "Show on project header", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        };
        void UpdateOperation()
        {
            string selected = operations[Math.Max(0, operation.SelectedIndex)];
            bool itemOperation = selected is "set item field" or "invoke item action";
            value.IsVisible = selected != "clear" && selected != "invoke item action";
            key.IsVisible = kind.IsVisible = showRow.IsVisible = !itemOperation;
            itemField.IsVisible = selected == "set item field";
            itemAction.IsVisible = selected == "invoke item action";
            itemList.IsVisible = itemOperation;
            kind.IsEnabled = selected == "set";
            if (selected == "increment") kind.SelectedIndex = Array.IndexOf(kinds, "number");
            else if (selected is "append list" or "remove from list")
                kind.SelectedIndex = Array.IndexOf(kinds, "list");
            else if (selected == "append log") kind.SelectedIndex = Array.IndexOf(kinds, "log");
        }
        operation.SelectedIndexChanged += (_, _) => UpdateOperation();
        UpdateOperation();
        var apply = Button(current == null ? "Add action" : "Update action",
            ThemeKey.SuccessButtonBackground);
        apply.Clicked += (_, _) =>
        {
            string selectedOperation = operations[Math.Max(0, operation.SelectedIndex)];
            string normalizedKey = (key.Text ?? "").ReplaceLineEndings("\n").Trim();
            string normalizedValue = (value.Text ?? "").ReplaceLineEndings("\n").Trim();
            bool itemOperation = selectedOperation is "set item field" or "invoke item action";
            string normalizedField = (itemField.Text ?? "").ReplaceLineEndings("\n").Trim();
            string normalizedAction = (itemAction.Text ?? "").ReplaceLineEndings("\n").Trim();
            if ((!itemOperation && !DevWorkflowService.IsValidVariableName(normalizedKey)) ||
                (selectedOperation is not ("clear" or "invoke item action") && normalizedValue.Length == 0) ||
                (selectedOperation == "set item field" && normalizedField.Length == 0) ||
                (selectedOperation == "invoke item action" && normalizedAction.Length == 0)) return;
            var action = current ?? new DevWorkflowCompletionAction();
            action.Operation = selectedOperation;
            action.StateKey = itemOperation ? "" : normalizedKey;
            action.StateKind = kinds[Math.Max(0, kind.SelectedIndex)];
            action.ValueTemplate = selectedOperation == "clear" ? "" : normalizedValue;
            action.DisplayLabel = (label.Text ?? "").ReplaceLineEndings("\n").Trim();
            action.ShowOnHeader = show.IsChecked;
            action.ItemFieldName = selectedOperation == "set item field" ? normalizedField : "";
            action.ItemActionName = selectedOperation == "invoke item action" ? normalizedAction : "";
            action.ItemListTemplate = itemOperation
                ? (itemList.Text ?? "").ReplaceLineEndings("\n").Trim()
                : "";
            if (current == null) _completionActions.Add(action);
            _editingCompletionAction = null;
            BuildUI();
        };
        var form = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                operation, key, kind, value, itemField, itemAction, itemList, label, showRow, apply
            }
        };
        if (current != null)
        {
            var cancel = Small("Cancel edit");
            cancel.Clicked += (_, _) => { _editingCompletionAction = null; BuildUI(); };
            form.Children.Add(cancel);
        }
        return Card(form);
    }

    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_draftName)) return;
        var workflow = _source ?? new DevWorkflow
        {
            Username = _username,
            SortOrder = (await _service.GetWorkflowsAsync(_username)).Count
        };
        if (_steps.Any(step => new[] { step.ApprovedNext, step.RejectedNext }.Any(target =>
            int.TryParse(target, out int number) && number > _steps.Count)))
        {
            _content.Children.Add((new Label { Text = "A transition points beyond the last step." }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
            return;
        }
        workflow.Name = _draftName.Trim();
        await _service.SaveWorkflowWithStepsAsync(workflow, _steps, _completionActions);
        await _service.SetLastUsedWorkflowIdAsync(workflow.Id);
        if (Saved != null) await Saved.Invoke(workflow);
    }

    private async Task DeleteAsync()
    {
        if (_source == null) return;
        if (!await ConfirmDeleteAsync()) return;
        await _service.DeleteWorkflowAsync(_source);
        await _service.SetLastUsedWorkflowIdAsync(null);
        if (Deleted != null) await Deleted.Invoke();
    }

    private async Task<bool> ConfirmDeleteAsync()
    {
        ModeThemedPage? page = null;
        for (Element? element = this; element != null; element = element.Parent)
        {
            if (element is not ModeThemedPage themedPage) continue;
            page = themedPage;
            break;
        }
        if (page == null) return false;
        var result = new TaskCompletionSource<bool>();
        var message = (new Label
        {
            Text = $"Delete '{_source!.Name}'?",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var title = (new Label
        {
            Text = "Delete Workflow",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var delete = Button("Delete", ThemeKey.ErrorButtonBackground);
        var cancel = Button("Cancel", ThemeKey.NeutralDarkButton);
        var buttons = new FlexLayout
        {
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
        };
        buttons.Children.Add(delete);
        buttons.Children.Add(cancel);
        ViewportPopupHandle? popup = null;
        void Complete(bool value)
        {
            if (!result.TrySetResult(value)) return;
            popup?.Close();
        }
        delete.Clicked += (_, _) => Complete(true);
        cancel.Clicked += (_, _) => Complete(false);
        popup = ViewportPopup.Show(
            page, message, buttons, title, maximumWidth: 620, maximumHeight: 420);
        return await result.Task;
    }

    private void Move(int from, int to)
    {
        var item = _steps[from];
        _steps.RemoveAt(from);
        _steps.Insert(to, item);
        BuildUI();
    }

    private static DevWorkflowStep Clone(DevWorkflowStep x) => new()
    {
        Id = x.Id, Username = x.Username, WorkflowId = x.WorkflowId,
        SortOrder = x.SortOrder, StepType = x.StepType, Title = x.Title, Text = x.Text,
        UseAllConstraints = x.UseAllConstraints, CheckKind = x.CheckKind,
        WrapPrefix = x.WrapPrefix, WrapSuffix = x.WrapSuffix,
        WrapTemplateOnly = x.WrapTemplateOnly,
        InputName = x.InputName, OutputName = x.OutputName, Parser = x.Parser, BeginMarker = x.BeginMarker,
        EndMarker = x.EndMarker, ApprovedNext = x.ApprovedNext, RejectedNext = x.RejectedNext,
        AppendConstraints = x.AppendConstraints, PickCount = x.PickCount,
        IncludedGroups = x.IncludedGroups, SectionsJson = x.SectionsJson, LinksJson = x.LinksJson,
        ConfirmUrlTemplate = x.ConfirmUrlTemplate, ConfirmSuccessLabel = x.ConfirmSuccessLabel,
        ConfirmFailureLabel = x.ConfirmFailureLabel,
        ConfirmFailurePromptTemplate = x.ConfirmFailurePromptTemplate,
        RequireGitUpToDate = x.RequireGitUpToDate,
        ListSaveStateKey = x.ListSaveStateKey, ListSaveMode = x.ListSaveMode,
        ListExcludeStateKey = x.ListExcludeStateKey,
        ListStateDisplayLabel = x.ListStateDisplayLabel,
        PickSourceStateKey = x.PickSourceStateKey,
        PickExcludeStateKey = x.PickExcludeStateKey,
        PickBlockStateKey = x.PickBlockStateKey,
        PickBlockDisplayLabel = x.PickBlockDisplayLabel,
        PickBlockRemoveLabel = x.PickBlockRemoveLabel,
        PickMode = x.PickMode,
        PickFilterField = x.PickFilterField,
        PickFilterMode = x.PickFilterMode,
        PickGroupField = x.PickGroupField,
        PickGroupLabelsJson = x.PickGroupLabelsJson,
        PickGroupBadgesJson = x.PickGroupBadgesJson,
        PickAllowSourceSearch = x.PickAllowSourceSearch,
        PickAllowSourceCreate = x.PickAllowSourceCreate,
        PickAllowEmpty = x.PickAllowEmpty,
        PickEmptyHint = x.PickEmptyHint,
        CompletionActionsJson = x.CompletionActionsJson,
        ConditionStateKey = x.ConditionStateKey,
        ConditionOutputName = x.ConditionOutputName,
        ConditionMode = x.ConditionMode,
        ConditionReason = x.ConditionReason,
        ChoicePrompt = x.ChoicePrompt,
        ChoicesJson = x.ChoicesJson,
        ReviewRulesJson = x.ReviewRulesJson,
        ReviewButtonsJson = x.ReviewButtonsJson,
        ReviewPromptLabel = x.ReviewPromptLabel,
        ReviewPromptTemplate = x.ReviewPromptTemplate,
        ReviewPromptField = x.ReviewPromptField,
        ReviewPromptValue = x.ReviewPromptValue,
        ReviewPromptNegate = x.ReviewPromptNegate,
        ReviewTargetItemKeyField = x.ReviewTargetItemKeyField,
        ReviewInitialItemsInput = x.ReviewInitialItemsInput,
        ReviewInitialCollectOutput = x.ReviewInitialCollectOutput,
        ReviewCompactLayout = x.ReviewCompactLayout,
        ReviewGroupField = x.ReviewGroupField,
        ReviewGroupsJson = x.ReviewGroupsJson,
        ReviewDisplayFields = x.ReviewDisplayFields,
        ReviewHiddenFields = x.ReviewHiddenFields,
        JsonMappingsJson = x.JsonMappingsJson,
        ItemQueryName = x.ItemQueryName,
        ReadLimitField = x.ReadLimitField,
        ReadLimitValue = x.ReadLimitValue,
        ReadLimitCount = x.ReadLimitCount
    };

    private static DevWorkflowCompletionAction Clone(DevWorkflowCompletionAction x) => new()
    {
        Id = x.Id,
        Username = x.Username,
        WorkflowId = x.WorkflowId,
        SortOrder = x.SortOrder,
        Operation = x.Operation,
        StateKey = x.StateKey,
        StateKind = x.StateKind,
        ValueTemplate = x.ValueTemplate,
        DisplayLabel = x.DisplayLabel,
        ShowOnHeader = x.ShowOnHeader,
        HeaderTemplate = x.HeaderTemplate,
        HeaderVisibilityKey = x.HeaderVisibilityKey,
        HeaderFallbackTemplate = x.HeaderFallbackTemplate,
        ItemFieldName = x.ItemFieldName,
        ItemActionName = x.ItemActionName,
        ItemListTemplate = x.ItemListTemplate,
        ItemFieldMappingsJson = x.ItemFieldMappingsJson
    };

    private static Frame Card(View content) => (new Frame(){ Content = content, Padding = 10, CornerRadius = 9, HasShadow = false }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    private static Button Button(string text, ThemeKey color) => (new Button(){ Text = text, FontSize = 12, CornerRadius = 6, HeightRequest = 36, Padding = new Thickness(10, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, color).ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
    private static Button Small(string text, ThemeKey color = ThemeKey.NeutralDarkButton) => (new Button(){ Text = text, FontSize = 10, CornerRadius = 5, HeightRequest = 30, Padding = new Thickness(7, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, color).ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
