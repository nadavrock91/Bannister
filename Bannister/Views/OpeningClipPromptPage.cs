using Bannister.Models;
using Bannister.Services;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Bannister.Views;

public partial class OpeningClipPromptPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly CustomPromptService _customPrompts;
    private readonly DoNotService _doNotService;
    private readonly TemplatePromptStore _promptTemplateStore;
    private TemplatePromptWorkbench? _promptWorkbench;
    private readonly VerticalStackLayout _sharedTemplateSection = new() { Spacing = 7 };
    private readonly VerticalStackLayout _templatePickerHost = new() { Spacing = 4 };
    private Picker? _templatePicker;
    private List<PromptTemplateDefinition> _availableTemplates = [];
    private readonly OpeningClipFilteredBatchStore _filteredBatches = new();
    private readonly List<PromptListItem> _combinedFilteredItems = [];
    private int _requestedPromptCount = 30;
    private string _selectedTemplateExtraDoNots = "";
    private List<string> _lastDoNotReferences = [];
    private VerticalStackLayout _filteredBatchList = null!;
    private Button _copyCombinedButton = null!;
    private Button _sendCombinedButton = null!;
    private Label _filterStatus = null!;
    private Editor _generatedListEditor = null!;
    private ClipPromptTemplateService? _templateService;
    private OpeningClipImageSessionService? _imageSessionService;
    private OpeningClipPromptGenerationService? _generationService;
    private AgentBatchStoreSelector? _batchStores;
    private IAgentBatchFilePlatform? _batchFiles;

    private const string Area = "OpeningClipPrompts";
    private const string FoundationStorageKey_Prefix = "opening_clip_foundation_";
    private const string DoNotTagReferenceKeyPrefix = "opening_clip_tag_references_";
    private const string DefaultFoundation = "foe + movement";

    // Stage 1 — core foundation
    private Editor _foundationEditor = null!;

    // Stage 2 — do-nots
    private VerticalStackLayout _doNotContainer = null!;
    private List<DoNotItem> _doNotItems = new();

    // Stage 3 — build & copy
    private Button _buildButton = null!;
    private Label _outputStatusLabel = null!;

    // Stage 4 — paste response
    private Button _pasteResponseButton = null!;

    // Stage 5 — parsed prompts
    private VerticalStackLayout _promptsContainer = null!;
    private VerticalStackLayout _sessionStripContainer = null!;
    private VerticalStackLayout _activePromptImageContainer = null!;
    private readonly List<OpeningClipImageSessionItem> _sessionItems = new();

    private readonly List<string> _parsedPrompts = new();
    private readonly List<string> _parsedTitles = new();
    private readonly List<string> _parsedHooks = new();

    public OpeningClipPromptPage(
        AuthService auth,
        CustomPromptService customPrompts,
        DoNotService doNotService,
        ClipPromptTemplateService? templateService = null,
        OpeningClipImageSessionService? imageSessionService = null,
        TemplatePromptStore? promptTemplateStore = null)
    {
        _auth = auth;
        _customPrompts = customPrompts;
        _doNotService = doNotService;
        _templateService = templateService;
        _imageSessionService = imageSessionService;
        _promptTemplateStore = promptTemplateStore ?? new TemplatePromptStore();
        Title = "Opening Clip Prompts";

        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadFoundationAsync();
        await RefreshDoNotListAsync();
        await RefreshSharedTemplatesAsync();
        await RefreshTemplatePickerAsync();
        await SyncQuickAccessTemplatesAsync();
        await RefreshFilteredBatchesAsync();
        await RefreshImageSessionAsync();
    }

    private async Task<TemplatePromptWorkbench> GetPromptWorkbenchAsync()
    {
        if (_promptWorkbench != null) return _promptWorkbench;
        _templateService ??= Handler?.MauiContext?.Services.GetService<ClipPromptTemplateService>();
        _generationService ??= Handler?.MauiContext?.Services.GetService<OpeningClipPromptGenerationService>();
        if (_templateService == null) throw new InvalidOperationException("Prompt templates are unavailable.");
        var templates = _templateService;
        var generations = _generationService;
        bool readOnly = templates.IsReadOnly;
        _promptWorkbench = new TemplatePromptWorkbench(this, _promptTemplateStore, new TemplatePromptRegistration
        {
            Username = _auth.CurrentUsername,
            Kind = "clip prompts",
            Defaults = [new PromptTemplateDefinition { Id = "builtin:clip-prompts", Kind = "clip prompts",
                Name = "Default (built-in)", Body = BuildPromptTemplate(), IsBuiltIn = true }],
            CanEditTemplates = !readOnly,
            RefreshImports = true,
            LoadImportsAsync = async () => (await templates.GetAllTemplatesAsync()).Select(item =>
                new PromptTemplateDefinition { Kind = "clip prompts", Name = item.Name,
                    Body = item.PromptBody, ExtraDoNots = item.ExtraDoNots,
                    MigrationKey = $"clipdb:{item.Id}" }).ToList(),
            MirrorTemplateSaveAsync = async item =>
            {
                int.TryParse(item.MigrationKey.StartsWith("clipdb:", StringComparison.Ordinal)
                    ? item.MigrationKey[7..] : "", out int id);
                var legacy = new ClipPromptTemplate { Id = id, Name = item.Name,
                    PromptBody = item.Body, ExtraDoNots = item.ExtraDoNots };
                await templates.SaveTemplateAsync(legacy);
                return $"clipdb:{legacy.Id}";
            },
            MirrorTemplateDeleteAsync = async item =>
            {
                if (item.MigrationKey.StartsWith("clipdb:", StringComparison.Ordinal) &&
                    int.TryParse(item.MigrationKey[7..], out int id))
                    await templates.DeleteTemplateAsync(id);
            },
            TemplatesChangedAsync = async () =>
            {
                await RefreshTemplatePickerAsync();
                await SyncQuickAccessTemplatesAsync();
            },
            LoadGenerationsAsync = generations == null ? null : async () =>
                (await generations.GetAllAsync(_auth.CurrentUsername)).Select(item =>
                    new PromptGenerationDefinition { Kind = "clip prompts", Name = item.Name,
                        CreatedUtc = item.CreatedAt, Items = OpeningClipPromptGenerationService.ReadPromptItems(item),
                        MigrationKey = $"clipgen:{item.Id}" }).ToList(),
            MirrorGenerationSaveAsync = generations == null || readOnly ? null : async items =>
            {
                var active = _sessionItems.FirstOrDefault(item => item.IsActive);
                int? id = await generations.SaveAsync(_auth.CurrentUsername, active?.Id,
                    items.Select(item => item.Title).ToList(), items.Select(item => item.Hook).ToList(),
                    items.Select(item => item.Prompt).ToList());
                return id.HasValue ? $"clipgen:{id.Value}" : null;
            }
        });
        return _promptWorkbench;
    }

    private async Task RefreshSharedTemplatesAsync()
    {
        var workbench = await GetPromptWorkbenchAsync();
        if (_sharedTemplateSection.Children.Count == 0)
            _sharedTemplateSection.Children.Add(workbench.CreateManagerView());
        await workbench.RefreshManagerAsync();
    }

    // ─────────────────────────────────────────────────────────────────
    // UI
    // ─────────────────────────────────────────────────────────────────
    private void BuildUI()
    {
        var stack = new VerticalStackLayout { Padding = 20, Spacing = 16 };

        stack.Children.Add((new Label
        {
            Text = " Opening Clip Prompts",
            FontSize = 22,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        stack.Children.Add((new Label
        {
            Text = "Bannister builds a retention-optimised prompt for Grok " +
                   "video variations. Copy to clipboard, attach the image in " +
                   "Grok, paste and run.",
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));

        stack.Children.Add(BuildStageCard(
            "Stage 1 — Core Foundation", BuildStage1Content()));
        stack.Children.Add(BuildStageCard(
            "Stage 2 — Do Nots", BuildStage2Content()));
        stack.Children.Add(BuildStageCard(
            "Stage 3 — Build & Copy Prompt", BuildStage3Content()));
        stack.Children.Add(BuildStageCard(
            "Stage 4 — Paste LLM Response", BuildStage4Content()));
        stack.Children.Add(BuildStageCard(
            "Stage 5 — Generated Prompts", BuildStage5Content()));

        stack.Children.Insert(0, BuildStageCard(
            "Stage 0 — Prompt Templates", BuildStage0Content()));

        stack.Children.Insert(0, BuildImageSessionSection());
        Content = new ScrollView { Content = stack };
    }

    private View BuildImageSessionSection()
    {
        var reset = (new Button
        {
            Text = "Reset Session",
            CornerRadius = 8,
            HeightRequest = 36,
            HorizontalOptions = LayoutOptions.Start,
            Padding = new Thickness(12, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ErrorText);
        reset.Clicked += async (_, _) => await ResetImageSessionAsync();
        _sessionStripContainer = new VerticalStackLayout { Spacing = 8 };
        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                (new Label
                {
                    Text = "Image Session",
                    FontSize = 17,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                reset,
                _sessionStripContainer
            }
        };
    }

    private View BuildStage0Content()
    {
        var content = new VerticalStackLayout { Spacing = 8 };
        var sync = new Switch { IsToggled = Preferences.Default.Get(SyncSettingKey, false) };
        sync.Toggled += async (_, e) =>
        {
            Preferences.Default.Set(SyncSettingKey, e.Value);
            if (e.Value) await SyncQuickAccessTemplatesAsync();
        };
        content.Children.Add(new HorizontalStackLayout { Spacing = 8, Children =
        {
            (new Label { Text = "Sync prompt templates to Quick Access",
                VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), sync
        } });
        content.Children.Add(_sharedTemplateSection);
        return content;
    }

    private string SyncSettingKey => "opening_clip_quick_access_sync_" + _auth.CurrentUsername;

    private async Task RefreshTemplatePickerAsync()
    {
        if (_templatePickerHost == null) return;
        var workbench = await GetPromptWorkbenchAsync();
        var result = await workbench.CreatePickerAsync();
        _templatePicker = result.Picker;
        _availableTemplates = result.Templates;
        _templatePickerHost.Children.Clear();
        _templatePickerHost.Children.Add(_templatePicker);
    }

    private async Task SyncQuickAccessTemplatesAsync()
    {
        if (!Preferences.Default.Get(SyncSettingKey, false)) return;
        var quickAccess = Handler?.MauiContext?.Services.GetService<QuickAccessActionService>();
        if (quickAccess == null || quickAccess.IsReadOnly) return;
        try
        {
            var templates = await (await GetPromptWorkbenchAsync()).GetTemplatesAsync();
            await quickAccess.SyncTemplateActionsAsync(_auth.CurrentUsername,
                "opening-clip-template:", "Prompts Builder", templates);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OPENING CLIP] Template sync failed: {ex}");
        }
    }

    private static Frame BuildStageCard(string title, View content)
    {
        var inner = new VerticalStackLayout { Spacing = 10 };
        inner.Children.Add((new Label
        {
            Text = title,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText1));
        inner.Children.Add(content);
        return (new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            HasShadow = true,
            Content = inner
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    }

    // ── Stage 1: Foundation ───────────────────────────────────────────
    private View BuildStage1Content()
    {
        var v = new VerticalStackLayout { Spacing = 8 };
        v.Children.Add((new Label
        {
            Text = "The current retention hypothesis to keep constant across " +
                   "variations (e.g. \"foe + movement\"). Edit per experiment.",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        _foundationEditor = (new Editor
        {
            HeightRequest = 60,
            AutoSize = EditorAutoSizeOption.TextChanges,
            FontSize = 13,
            Placeholder = "e.g. foe + movement"
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText).ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
        _foundationEditor.TextChanged += async (_, e) =>
            await SaveFoundationAsync(e.NewTextValue ?? "");
        v.Children.Add(_foundationEditor);

        var resetBtn = (new Button
        {
            Text = "↺ Reset to Default",
            CornerRadius = 8,
            FontSize = 12,
            HeightRequest = 36,
            HorizontalOptions = LayoutOptions.Start,
            Padding = new Thickness(12, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        resetBtn.Clicked += async (_, _) =>
        {
            _foundationEditor.Text = DefaultFoundation;
            await SaveFoundationAsync(DefaultFoundation);
        };
        v.Children.Add(resetBtn);
        return v;
    }

    // ── Stage 2: Do Nots ──────────────────────────────────────────────
    private View BuildStage2Content()
    {
        var v = new VerticalStackLayout { Spacing = 10 };
        v.Children.Add((new Label
        {
            Text = "Exclusions used when filtering a generated list.",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        _doNotContainer = new VerticalStackLayout { Spacing = 6 };
        v.Children.Add(_doNotContainer);

        var addBtn = (new Button
        {
            Text = "+ Add Do Not",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 38,
            HorizontalOptions = LayoutOptions.Start,
            Padding = new Thickness(14, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessBackground).ThemeColor(Button.TextColorProperty, ThemeKey.SuccessText);
        addBtn.Clicked += async (_, _) => await AddDoNotAsync();
        v.Children.Add(addBtn);

        return v;
    }

    // ── Stage 3: Build & Copy ─────────────────────────────────────────
    private View BuildStage3Content()
    {
        var v = new VerticalStackLayout { Spacing = 8 };
        v.Children.Add(_templatePickerHost);
        v.Children.Add((new Label
        {
            Text = "Builds the prompt with your foundation. Attach the starting frame image in Grok/Claude " +
                   "after pasting.",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        _buildButton = (new Button
        {
            Text = " Build & Copy Prompt to Clipboard",
            CornerRadius = 8,
            FontSize = 14,
            HeightRequest = 44,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _buildButton.Clicked += async (_, _) => await BuildAndCopyPromptAsync();
        v.Children.Add(_buildButton);
        _outputStatusLabel = (new Label
        {
            Text = "",
            FontSize = 12,
            IsVisible = false,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText3);
        v.Children.Add(_outputStatusLabel);
        return v;
    }

    // ── Stage 4: Paste Response ───────────────────────────────────────
    private View BuildStage4Content()
    {
        var v = new VerticalStackLayout { Spacing = 8 };
        v.Children.Add((new Label
        {
            Text = "Paste a generated list, review Do Not tags, and save the items you keep. Repeat for more batches.",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        _generatedListEditor = (new Editor { Placeholder = "Paste generated list",
            MinimumHeightRequest = 140, AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText);
        v.Children.Add(_generatedListEditor);
        _pasteResponseButton = (new Button
        {
            Text = "Review and save batch",
            CornerRadius = 8,
            FontSize = 14,
            HeightRequest = 44
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteResponseButton.Clicked += async (_, _) =>
            await PasteLLMResponseAsync();
        v.Children.Add(_pasteResponseButton);
        _filterStatus = (new Label { LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        v.Children.Add(_filterStatus);
        _filteredBatchList = new VerticalStackLayout { Spacing = 6 };
        v.Children.Add(_filteredBatchList);
        var combine = (new Button { Text = "Combine filtered batches", MinimumHeightRequest = 42 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        combine.Clicked += async (_, _) => await CombineFilteredBatchesAsync();
        v.Children.Add(combine);
        _copyCombinedButton = (new Button { Text = "Copy combined list", MinimumHeightRequest = 42,
            IsVisible = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _copyCombinedButton.Clicked += async (_, _) =>
            await CopyFilteredItemsAsync(_combinedFilteredItems, "Combined list copied.");
        v.Children.Add(_copyCombinedButton);
        _sendCombinedButton = (new Button { Text = "Send combined list to agent batch",
            MinimumHeightRequest = 42, IsVisible = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _sendCombinedButton.Clicked += async (_, _) =>
            await SendFilteredItemsToAgentBatchAsync(_combinedFilteredItems, null);
        v.Children.Add(_sendCombinedButton);
        return v;
    }

    // ── Stage 5: Parsed Prompts ───────────────────────────────────────
    private View BuildStage5Content()
    {
        var v = new VerticalStackLayout { Spacing = 8 };
        v.Children.Add((new Label
        {
            Text = "Parsed prompts appear here. Skim the titles, " +
                   "tap Copy to send each to Grok.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        var batch = (new Button
        {
            Text = DeviceInfo.Idiom == DeviceIdiom.Phone
                ? "Agent batches"
                : "Batch prompt executions for agent",
            CornerRadius = 8,
            FontSize = 14,
            MinimumHeightRequest = 46,
            HorizontalOptions = LayoutOptions.Fill,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        batch.Clicked += async (_, _) => await OpenAgentBatchesAsync();
        v.Children.Add(batch);
        var saved = (new Button { Text = "Saved generations", MinimumHeightRequest = 40 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        saved.Clicked += async (_, _) =>
            await (await GetPromptWorkbenchAsync()).ShowSavedGenerationsAsync();
        v.Children.Add(saved);
        _activePromptImageContainer = new VerticalStackLayout { Spacing = 6 };
        v.Children.Add(_activePromptImageContainer);
        _promptsContainer = new VerticalStackLayout { Spacing = 12 };
        v.Children.Add(_promptsContainer);
        return v;
    }

    // ─────────────────────────────────────────────────────────────────
    // DO NOT LOGIC
    // ─────────────────────────────────────────────────────────────────
    private async Task RefreshDoNotListAsync()
    {
        _doNotItems = await _doNotService.GetItemsAsync(
            _auth.CurrentUsername, Area);
        RenderDoNotList();
    }

    private void RenderDoNotList()
    {
        _doNotContainer.Children.Clear();

        if (_doNotItems.Count == 0)
        {
            _doNotContainer.Children.Add((new Label
            {
                Text = "No exclusions added yet.",
                FontSize = 12,
                FontAttributes = FontAttributes.Italic
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3));
            return;
        }

        foreach (var item in _doNotItems)
        {
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(new GridLength(36)),
                    new ColumnDefinition(new GridLength(36))
                },
                ColumnSpacing = 6
            };

            row.Add((new Label
            {
                Text = item.Text,
                FontSize = 13,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);

            var editBtn = (new Button
            {
                Text = "✏",
                FontSize = 13,
                HeightRequest = 34,
                WidthRequest = 34,
                CornerRadius = 6,
                Padding = 0
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
            var capturedItem = item;
            editBtn.Clicked += async (_, _) =>
                await EditDoNotAsync(capturedItem);
            row.Add(editBtn, 1, 0);

            var delBtn = (new Button
            {
                Text = "✕",
                FontSize = 13,
                HeightRequest = 34,
                WidthRequest = 34,
                CornerRadius = 6,
                Padding = 0
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ErrorText);
            delBtn.Clicked += async (_, _) =>
                await DeleteDoNotAsync(capturedItem);
            row.Add(delBtn, 2, 0);

            _doNotContainer.Children.Add(row);
        }
    }

    private async Task AddDoNotAsync()
    {
        string? text = await DisplayPromptAsync(
            "Add Do Not",
            "What should the LLM avoid generating?",
            "Add", "Cancel",
            placeholder: "e.g. eyes coming out of the floor");
        if (string.IsNullOrWhiteSpace(text)) return;
        await _doNotService.AddItemAsync(
            _auth.CurrentUsername, Area, text.ReplaceLineEndings("\n").Trim());
        await RefreshDoNotListAsync();
    }

    private async Task EditDoNotAsync(DoNotItem item)
    {
        string? text = await DisplayPromptAsync(
            "Edit Do Not",
            "Edit this exclusion:",
            "Save", "Cancel",
            initialValue: item.Text);
        if (string.IsNullOrWhiteSpace(text)) return;
        item.Text = text.ReplaceLineEndings("\n").Trim();
        await _doNotService.UpdateItemAsync(item);
        await RefreshDoNotListAsync();
    }

    private async Task DeleteDoNotAsync(DoNotItem item)
    {
        bool confirm = await DisplayAlert(
            "Remove", $"Remove \"{item.Text}\"?", "Remove", "Cancel");
        if (!confirm) return;
        await _doNotService.DeleteItemAsync(item.Id);
        await RefreshDoNotListAsync();
    }

    // ─────────────────────────────────────────────────────────────────
    // BUILD PROMPT
    // ─────────────────────────────────────────────────────────────────
    private async Task BuildAndCopyPromptAsync()
    {
        var foundation = (_foundationEditor.Text ?? DefaultFoundation)
            .ReplaceLineEndings("\n").Trim();
        if (string.IsNullOrWhiteSpace(foundation))
            foundation = DefaultFoundation;

        var workbench = await GetPromptWorkbenchAsync();
        if (_templatePicker == null) await RefreshTemplatePickerAsync();
        int index = _templatePicker?.SelectedIndex ?? -1;
        var selected = index >= 0 && index < _availableTemplates.Count
            ? await workbench.ResolveTemplateAsync(_availableTemplates[index]) : null;
        if (selected == null) return;
        _selectedTemplateExtraDoNots = selected.ExtraDoNots.ReplaceLineEndings("\n");
        var generationTemplate = new PromptTemplateDefinition
        {
            Body = selected.Body, ExtraDoNots = ""
        };
        string prompt = TemplatePromptBuilder.Build(generationTemplate,
            new Dictionary<string, string> { ["foundation"] = foundation });
        var requested = Regex.Matches(prompt,
            @"(?i)\b(?:exactly|top|final)\s+(\d+)\s+(?:prompts|ideas)\b");
        if (requested.Count > 0 && int.TryParse(requested[requested.Count - 1].Groups[1].Value,
            out int count)
            && count > 0) _requestedPromptCount = count;
        _lastDoNotReferences = CurrentDoNotReferences();
        DeviceLocalTextStore.Set(DoNotTagReferenceKeyPrefix + _auth.CurrentUsername,
            JsonSerializer.Serialize(_lastDoNotReferences));
        prompt += "\n\nOUTPUT FORMAT AND AFTER-GENERATION TAGS\n" +
            PromptListTextParser.StrictFormatInstruction(_requestedPromptCount) +
            "\nGenerate the ideas freely. Only after each item is written, inspect it against " +
            "the numbered references below. These references are tags to report, not constraints " +
            "on what ideas to generate. Inside every marked item, after its Prompt and before " +
            "[[END PROMPT]], add exactly one metadata line: DoNots: [3, 7] with the numbers " +
            "of every matching reference, or DoNots: [] if none match. Do not put this metadata " +
            "inside the video prompt text.\n\nNumbered tag references (report only):\n" +
            (_lastDoNotReferences.Count == 0 ? "(none)" :
                string.Join("\n", _lastDoNotReferences.Select((item, index) => $"{index + 1}. {item}")));
        if (!await workbench.CopyBuiltAsync(prompt, "Opening clip prompt copied.")) return;

        _outputStatusLabel.Text =
            "✓ Prompt copied. Open Grok/Claude, attach the starting frame, " +
            "paste the prompt and run. Then paste the response in Stage 4.";
        _outputStatusLabel.IsVisible = true;

        var original = _buildButton.Text;
        _buildButton.Text = "✓ Copied!";
        await Task.Delay(1800);
        _buildButton.Text = original;
    }

    private static string BuildPromptTemplate()
    {
        return
            "I have a task for you but I need maximum variety because " +
            "you tend to repeat yourself when asked for multiple variations. " +
            "So before you do anything else, work through the following " +
            "steps in order.\n\n" +

            "Step 1 — Build your randomization engine:\n" +
            "Think about what kinds of lists would create genuine variety " +
            "in short-form hook video clip prompts. You decide everything: " +
            "how many lists to create, what each list contains, how many " +
            "items are in each list, and how to draw from and combine them. " +
            "Do not use any examples I might suggest — invent your own lists " +
            "from scratch. Randomly assign values from your lists to 100 " +
            "idea slots. Randomly shuffle the order of your process. " +
            "Show your work briefly.\n\n" +

            "Step 2 — Generate 100 raw hook ideas:\n" +
            "Apply your randomization engine to generate exactly 100 distinct " +
            "hook ideas for a 10-second AI-generated video clip starting from " +
            "the attached frame. For each idea write only a single sentence " +
            "describing what happens. Number them 1–100. Do not write full " +
            "prompts yet — just the raw ideas. Apply a different randomized " +
            "lens from Step 1 to each idea slot so no two ideas share the " +
            "same underlying mechanism.\n\n" +

            "Step 3 — Score and rank:\n" +
            "Review all 100 ideas. Score each one on viewer retention " +
            "potential (scroll-stopping power, curiosity gap, emotional " +
            "trigger, visual clarity, muted-viewer comprehension). " +
            "Select the top 30 highest-scoring ideas. These must be " +
            "genuinely diverse — if your top 30 share similar mechanisms, " +
            "replace the duplicates with the next highest-scoring " +
            "distinct idea.\n\n" +

            "Step 4 — Write the 30 Grok prompts:\n" +
            "For each of your top 30 selected ideas, write a detailed " +
            "Grok video-generation prompt of at least 100 words. " +
            "Preserve the current experiment's core foundation of {foundation}. " +
            "Every prompt must follow these mandatory requirements:\n" +
            "- Describe the full chronological action beat by beat from the " +
            "supplied first frame through to the final second of the clip.\n" +
            "- Specify FAST, EXPLOSIVE, REALISTIC movement throughout. " +
            "Characters and objects must move with real physical weight, " +
            "momentum, and speed. No slow motion. No floaty movement. " +
            "No generic cinematic drift. Every second of the clip must " +
            "contain visible, purposeful, fast motion.\n" +
            "- Describe the speed and physicality of each action explicitly: " +
            "e.g. 'instantly', 'slams', 'snaps', 'hurls', 'crashes', " +
            "'detonates', 'tears through', 'accelerates hard'. " +
            "Never use passive or slow verbs.\n" +
            "- Break the 10 seconds into at least 3 distinct beats or " +
            "sub-events so the clip has meaningful progression, not one " +
            "repeated action.\n" +
            "- Describe what the camera sees in concrete physical terms — " +
            "what moves, where it moves, how fast, what the result is.\n" +
            "- The viewer must be able to watch muted and immediately " +
            "understand an unfolding event with clear cause and consequence.\n" +
            "- End each prompt with a one-line technical note specifying: " +
            "cinematic realism, fast realistic motion, no dialogue, no text.\n" +
            "Keep each prompt practical and directly executable by " +
            "Grok video generation.\n\n" +

            "After completing all four steps, return ONLY the final " +
            "30 prompts in the marked format requested at the end of this prompt. " +
            "Each entry must have three parts:\n" +
            "- clipTitle: 8-12 words describing what actually happens in " +
            "the clip (the event, not a poetic label)\n" +
            "- clipHook: one sentence explaining why this is a hook " +
            "(what psychological mechanism makes the viewer need to see " +
            "what happens next)\n" +
            "- Prompt: the full Grok video generation prompt.";
    }

    // ─────────────────────────────────────────────────────────────────
    // PASTE & PARSE
    // ─────────────────────────────────────────────────────────────────
    private async Task RefreshImageSessionAsync()
    {
        _imageSessionService ??= Handler?.MauiContext?.Services
            .GetService<OpeningClipImageSessionService>();
        if (_imageSessionService == null) return;

        _sessionItems.Clear();
        _sessionItems.AddRange(await _imageSessionService.GetItemsAsync(
            _auth.CurrentUsername));
        RenderImageSessionStrip();
        RenderActivePromptImage();
    }

    private void RenderImageSessionStrip()
    {
        if (_sessionStripContainer == null) return;
        _sessionStripContainer.Children.Clear();
        if (_sessionItems.Count == 0)
        {
            _sessionStripContainer.Children.Add((new Label
            {
                Text = "No images in this session",
                FontSize = 13,
                FontAttributes = FontAttributes.Italic
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            return;
        }

        var row = new HorizontalStackLayout { Spacing = 10 };
        foreach (var item in _sessionItems)
        {
            string path = OpeningClipImageSessionService.ResolvePath(item.ImagePath);
            var card = (new Frame
            {
                WidthRequest = 116,
                Padding = 6,
                CornerRadius = 9,
                HasShadow = false,
                Content = new VerticalStackLayout
                {
                    Spacing = 4,
                    Children =
                    {
                        new Image
                        {
                            Source = File.Exists(path)
                                ? ImageSource.FromFile(path)
                                : null,
                            HeightRequest = 78,
                            Aspect = Aspect.AspectFill
                        },
                        (new Label
                        {
                            Text = $"{item.CopyCount} copied",
                            FontSize = 11,
                            FontAttributes = item.IsActive
                                ? FontAttributes.Bold
                                : FontAttributes.None,
                            HorizontalTextAlignment = TextAlignment.Center
                        }).ThemeColor(Label.TextColorProperty, item.IsActive ? ThemeKey.HighlightIndigoText : ThemeKey.CardText2, ThemeKey.PageText3)
                    }
                }
            }).ThemeColor(VisualElement.BackgroundColorProperty, item.IsActive ? ThemeKey.HighlightIndigo : ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, item.IsActive ? ThemeKey.HighlightIndigoText : ThemeKey.Separator);
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                if (_imageSessionService == null) return;
                await _imageSessionService.SetActiveAsync(
                    _auth.CurrentUsername, item.Id);
                await RefreshImageSessionAsync();
            };
            card.GestureRecognizers.Add(tap);
            row.Children.Add(card);
        }
        _sessionStripContainer.Children.Add(new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            Content = row
        });
    }

    private void RenderActivePromptImage()
    {
        if (_activePromptImageContainer == null) return;
        _activePromptImageContainer.Children.Clear();
        var active = _sessionItems.FirstOrDefault(item => item.IsActive);
        if (active == null) return;

        string path = OpeningClipImageSessionService.ResolvePath(active.ImagePath);
        var grid = (new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(110)),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 12,
            Padding = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo);
        grid.Add(new Image
        {
            Source = File.Exists(path) ? ImageSource.FromFile(path) : null,
            HeightRequest = 90,
            Aspect = Aspect.AspectFill
        }, 0, 0);
        grid.Add(new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                (new Label
                {
                    Text = "Active thumbnail",
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText3),
                (new Label
                {
                    Text = $"{active.CopyCount} copied",
                    FontSize = 14
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1)
            }
        }, 1, 0);
        _activePromptImageContainer.Children.Add(grid);
    }

    private async Task SelectAndAddSessionImageAsync()
    {
        if (_imageSessionService == null) return;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Select the active opening thumbnail",
                FileTypes = FilePickerFileType.Images
            });
            if (file == null) return;
            await _imageSessionService.AddImageAsync(
                _auth.CurrentUsername, file);
            await RefreshImageSessionAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Image Picker", ex.Message, "OK");
        }
    }

    private async Task ResetImageSessionAsync()
    {
        if (_sessionItems.Count == 0 || _imageSessionService == null) return;
        bool confirmed = await DisplayAlert(
            "Reset Session",
            "Clear all session thumbnails and copy counters? The copied image files will be deleted.",
            "Reset", "Cancel");
        if (!confirmed) return;
        await _imageSessionService.ResetAsync(_auth.CurrentUsername);
        await RefreshImageSessionAsync();
    }

    private async Task PrepareImageSessionForPasteAsync()
    {
        if (_imageSessionService == null)
            await RefreshImageSessionAsync();

        if (_sessionItems.Count == 0)
        {
            await SelectAndAddSessionImageAsync();
            return;
        }

        bool chooseNew = await DisplayAlert(
            "Opening Thumbnail",
            "Select a new thumbnail as the active image?",
            "Yes", "No");
        if (chooseNew)
            await SelectAndAddSessionImageAsync();
    }

    private async Task PasteLLMResponseAsync()
    {
        var result = PromptListTextParser.ParseDetailed(
            (_generatedListEditor.Text ?? "").ReplaceLineEndings("\n"),
            new IndexedPromptFields("clipPrompts", "clipTitle", "clipHook"));
        if (result.Items.Count == 0)
        {
            _filterStatus.Text = "No prompts were detected. Check the pasted format.";
            return;
        }
        _filterStatus.Text = $"Parsed {result.Items.Count} generated items" +
            (result.Items.Count == _requestedPromptCount ? "." :
                $"; expected {_requestedPromptCount}. Check the preview.");
        if (!await PromptListPreview.ShowAsync(this, result.Items, _requestedPromptCount,
            "Review Do Not tags")) return;
        var filtered = await ReviewTaggedItemsAsync(result);
        if (filtered == null) return;
        await _filteredBatches.AddAsync(_auth.CurrentUsername, filtered);
        _generatedListEditor.Text = "";
        await RefreshFilteredBatchesAsync();
        _filterStatus.Text = $"Saved {filtered.Count} of {result.Items.Count} parsed items as a filtered batch.";
    }

    private async Task OpenAgentBatchesAsync(AgentBatch? selectedBatch = null)
    {
        _generationService ??= Handler?.MauiContext?.Services
            .GetService<OpeningClipPromptGenerationService>();
        _batchStores ??= Handler?.MauiContext?.Services
            .GetService<AgentBatchStoreSelector>();
        _batchFiles ??= Handler?.MauiContext?.Services
            .GetService<IAgentBatchFilePlatform>();
        if (_generationService == null || _batchStores == null || _batchFiles == null)
        {
            await DisplayAlert("Batch unavailable", "Batch services are not available on this device.", "OK");
            return;
        }

        var registration = new AgentBatchRegistration
        {
            ContextKey = Area,
            Title = "Batch prompt executions for agent",
            DefaultSettings = "10-second 9:16 480p clips",
            DefaultTargetPerImage = 10,
            PromptFields = new IndexedPromptFields("clipPrompts", "clipTitle", "clipHook"),
            ExpectedPromptCount = _requestedPromptCount,
            PromptFormatName = format => format switch
            {
                PromptListTextFormat.Delimited => "marked prompt list",
                PromptListTextFormat.IndexedAssignments => "clip format",
                PromptListTextFormat.NumberedList => "numbered list",
                PromptListTextFormat.BlankLineBlocks => "blank-line-separated blocks",
                PromptListTextFormat.Lines => "one prompt per line",
                _ => "unknown format"
            },
            NoPromptsMessage = "No prompts found: expected clipPrompts[n] lines, a numbered list, blank-line-separated blocks or one prompt per line",
            GetPromptOptionsAsync = async () =>
            {
                var generations = await _generationService.GetAllAsync(_auth.CurrentUsername);
                var options = generations.Select(generation => new AgentBatchPromptOption(
                        generation.Name,
                        OpeningClipPromptGenerationService.ReadPromptItems(generation)))
                    .Where(option => option.Items.Count > 0)
                    .Cast<AgentBatchPromptOption>()
                    .ToList();
                var combined = await GetCombinedFilteredItemsAsync();
                if (combined.Count > 0)
                    options.Insert(0, new AgentBatchPromptOption("Combined filtered batches", combined));
                return options;
            },
            GetDoNotsAsync = async () =>
            {
                var items = await _doNotService.GetItemsAsync(_auth.CurrentUsername, Area);
                return items.Select(item => item.Text).ToList();
            }
        };
        await Navigation.PushAsync(new AgentBatchPage(
            _auth.CurrentUsername,
            _batchStores.Current,
            _batchFiles,
            registration,
            selectedBatch));
    }

    private void RenderParsedPrompts()
    {
        if (_promptWorkbench == null) return;
        var items = _parsedPrompts.Select((prompt, index) => new PromptListItem(prompt,
            index < _parsedTitles.Count ? _parsedTitles[index] : $"Hook {index + 1}",
            index < _parsedHooks.Count ? _parsedHooks[index] : "")).ToList();
        _promptWorkbench.RenderPrompts(_promptsContainer, items, async item =>
        {
            var active = _sessionItems.FirstOrDefault(session => session.IsActive);
            if (active == null || _imageSessionService == null) return;
            await _imageSessionService.RegisterPromptCopyAsync(active, item.Prompt);
            RenderImageSessionStrip(); RenderActivePromptImage();
        });
    }
    private async Task<string> ShowMultilineEditorAsync(
        string title, string message,
        string initialValue, string placeholder)
    {
        var tcs = new TaskCompletionSource<string>();
        ViewportPopupHandle? popup = null;
        var editor = (new Editor
        {
            Text = initialValue.ReplaceLineEndings("\n"),
            Placeholder = placeholder,
            HeightRequest = 300,
            AutoSize = EditorAutoSizeOption.Disabled,
            FontSize = 13
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
        var confirmBtn = (new Button
        {
            Text = "Done",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        void Finish(string value)
        {
            popup?.Close();
            tcs.TrySetResult(value);
        }
        confirmBtn.Clicked += (_, _) => Finish((editor.Text ?? "").ReplaceLineEndings("\n"));
        cancelBtn.Clicked += (_, _) => Finish("");
        var header = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                (new Label { Text = title, FontSize = 18, FontAttributes = FontAttributes.Bold })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                (new Label { Text = message, FontSize = 13, LineBreakMode = LineBreakMode.WordWrap })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2)
            }
        };
        var footer = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancelBtn, confirmBtn }
        };
        popup = ViewportPopup.Show(this, editor, footer, header, 700, 700);
        return await tcs.Task;
    }

    // ─────────────────────────────────────────────────────────────────
    // FOUNDATION PERSISTENCE
    // ─────────────────────────────────────────────────────────────────
    private string FoundationKey =>
        $"{FoundationStorageKey_Prefix}{_auth.CurrentUsername}";

    private async Task LoadFoundationAsync()
    {
        try
        {
            var stored = await SecureStorage.GetAsync(FoundationKey);
            _foundationEditor.Text =
                string.IsNullOrWhiteSpace(stored)
                    ? DefaultFoundation
                    : stored;
        }
        catch { _foundationEditor.Text = DefaultFoundation; }
    }

    private async Task SaveFoundationAsync(string value)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(value))
                SecureStorage.Remove(FoundationKey);
            else
                await SecureStorage.SetAsync(FoundationKey, value);
        }
        catch { }
    }
}
