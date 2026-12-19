using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed record AgentBatchPromptOption(string Name, IReadOnlyList<PromptListItem> Items);

public sealed class AgentBatchRegistration
{
    public required string ContextKey { get; init; }
    public required string Title { get; init; }
    public required Func<Task<IReadOnlyList<AgentBatchPromptOption>>> GetPromptOptionsAsync { get; init; }
    public required Func<Task<IReadOnlyList<string>>> GetDoNotsAsync { get; init; }
    public IndexedPromptFields PromptFields { get; init; } =
        new("promptText", "promptTitle", "promptHook");
    public int? ExpectedPromptCount { get; init; }
    public Func<PromptListTextFormat, string> PromptFormatName { get; init; } = format => format switch
    {
        PromptListTextFormat.Delimited => "marked prompt list",
        PromptListTextFormat.IndexedAssignments => "indexed format",
        PromptListTextFormat.NumberedList => "numbered list",
        PromptListTextFormat.BlankLineBlocks => "blank-line blocks",
        PromptListTextFormat.Lines => "one per line",
        _ => "unknown format"
    };
    public string NoPromptsMessage { get; init; } = "No prompts found.";
    public string DefaultSettings { get; init; } = "10-second 9:16 480p clips";
    public int DefaultTargetPerImage { get; init; } = 10;
}

public class AgentBatchPage : ModeThemedPage
{
    private readonly string _username;
    private readonly IAgentBatchStore _store;
    private readonly IAgentBatchFilePlatform _files;
    private readonly AgentBatchRegistration _registration;
    private readonly ScrollView _scroll = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private VerticalStackLayout _content = CreateContent();
    private int _refreshRequest;
    private AgentBatch? _batch;
    private Entry? _name;
    private Entry? _settings;
    private Entry? _target;
    private Editor? _template;
    private readonly List<(AgentBatchImage Image, Entry Name)> _imageEditors = [];
    private int _imagePage;
    private const int ImagesPerPage = 8;

    public AgentBatchPage(
        string username,
        IAgentBatchStore store,
        IAgentBatchFilePlatform files,
        AgentBatchRegistration registration,
        AgentBatch? initialBatch = null)
    {
        _username = username;
        _store = store;
        _files = files;
        _registration = registration;
        _batch = initialBatch;
        Title = registration.Title;
        _scroll.Content = _content;
        Content = _scroll;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private Task RefreshAsync()
    {
        var request = Interlocked.Increment(ref _refreshRequest);
        return RefreshAsync(request);
    }

    private async Task RefreshAsync(int request)
    {
        await _refreshGate.WaitAsync();
        try
        {
            if (request != Volatile.Read(ref _refreshRequest)) return;
            var nextContent = CreateContent();
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                _content = nextContent;
                await BuildContentAsync();
                if (request == Volatile.Read(ref _refreshRequest))
                    _scroll.Content = nextContent;
            });
        }
        finally { _refreshGate.Release(); }
    }

    private async Task BuildContentAsync()
    {
        _imageEditors.Clear();
        _content.Children.Add(PageLabel(_registration.Title, 22, FontAttributes.Bold, ThemeKey.PageText1));
        _content.Children.Add(PageLabel(
            "Package images and prompt lists for one agent handoff.",
            12, FontAttributes.None, ThemeKey.PageText2));
        if (_store.IsDeviceLocalStore)
            _content.Children.Add(PageLabel(
                "Saved on this device only.",
                12, FontAttributes.Bold, ThemeKey.PageText2));

        var newBatch = Button("New batch", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        newBatch.Clicked += async (_, _) =>
        {
            _batch = await _store.CreateBatchAsync(
                _username,
                _registration.ContextKey,
                $"Agent batch {DateTime.Now:yyyy-MM-dd HH-mm}",
                _registration.DefaultSettings,
                _registration.DefaultTargetPerImage);
            await RefreshAsync();
        };
        _content.Children.Add(newBatch);

        if (_batch != null)
            _content.Children.Add(await BuildBatchEditorAsync(_batch));

        _content.Children.Add(await BuildHistoryAsync());
    }

    private static VerticalStackLayout CreateContent() => new()
    {
        Padding = new Thickness(14, 14, 14, 30),
        Spacing = 12
    };

    private async Task<View> BuildBatchEditorAsync(AgentBatch batch)
    {
        bool editable = _store.CanEdit(batch);
        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add(CardLabel($"{batch.Name} · {batch.CreatedAt.ToLocalTime():g}", 17, FontAttributes.Bold, ThemeKey.CardText1));
        if (_store.IsDeviceLocalStore)
            body.Children.Add(CardLabel(
                batch.IsDeviceLocal ? "This device · editable" : "Main device · read-only",
                11, FontAttributes.Bold, ThemeKey.CardText2));
        if (!editable)
            body.Children.Add(CardLabel(
                "Copy this batch to this device to edit or export it.",
                11, FontAttributes.Italic, ThemeKey.CardText3));
        _name = Input("Batch name", batch.Name);
        _settings = Input("Settings", batch.Settings);
        _target = Input("Target per image", batch.TargetPerImage.ToString(CultureInfo.InvariantCulture), Keyboard.Numeric);
        _template = Editor("Instruction template", batch.InstructionTemplate, 150);
        _name.IsReadOnly = !editable;
        _settings.IsReadOnly = !editable;
        _target.IsReadOnly = !editable;
        _template.IsReadOnly = !editable;
        body.Children.Add(CardLabel("Name", 11, FontAttributes.Bold, ThemeKey.CardText2));
        body.Children.Add(_name);
        body.Children.Add(CardLabel("Settings", 11, FontAttributes.Bold, ThemeKey.CardText2));
        body.Children.Add(_settings);
        body.Children.Add(CardLabel("Target count per image", 11, FontAttributes.Bold, ThemeKey.CardText2));
        body.Children.Add(_target);
        body.Children.Add(CardLabel("Instruction template · tokens: {settings}, {target}, {do-nots}", 11, FontAttributes.Bold, ThemeKey.CardText2));
        body.Children.Add(_template);

        var save = Button("Save batch settings", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        save.Clicked += async (_, _) =>
        {
            if (!await SaveBatchFieldsAsync()) return;
            await DisplayAlert("Saved", "Batch settings saved.", "OK");
        };
        save.IsVisible = editable;
        body.Children.Add(save);

        if (_store.CanCopyToDevice(batch))
        {
            var copy = Button("Copy to this device", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
            copy.Clicked += async (_, _) =>
            {
                _batch = await _store.CopyToDeviceAsync(batch);
                await RefreshAsync();
            };
            body.Children.Add(copy);
        }

        var addActions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var addImages = Button("Add images", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        addImages.Clicked += async (_, _) => await AddFilesAsync(await _files.PickImagesAsync());
        addActions.Children.Add(addImages);
        if (_files.SupportsImageFolder)
        {
            var addFolder = Button("Add folder", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
            addFolder.Clicked += async (_, _) => await AddFilesAsync(await _files.PickImageFolderAsync());
            addActions.Children.Add(addFolder);
        }
        addActions.IsVisible = editable;
        body.Children.Add(addActions);

        var images = await _store.GetImagesAsync(batch);
        if (images.Count == 0)
            body.Children.Add(CardLabel("No images yet. Originals are copied; they are never modified.", 12, FontAttributes.Italic, ThemeKey.CardText3));
        else
        {
            int pageCount = (images.Count + ImagesPerPage - 1) / ImagesPerPage;
            _imagePage = Math.Clamp(_imagePage, 0, pageCount - 1);
            if (pageCount > 1)
            {
                var paging = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                    AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
                var previous = Button("Previous images", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                var next = Button("Next images", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                previous.IsEnabled = _imagePage > 0;
                next.IsEnabled = _imagePage + 1 < pageCount;
                previous.Clicked += async (_, _) => await ChangeImagePageAsync(-1, editable);
                next.Clicked += async (_, _) => await ChangeImagePageAsync(1, editable);
                paging.Children.Add(previous);
                paging.Children.Add(CardLabel($"Images {_imagePage * ImagesPerPage + 1}–{Math.Min(images.Count, (_imagePage + 1) * ImagesPerPage)} of {images.Count}",
                    12, FontAttributes.None, ThemeKey.CardText2));
                paging.Children.Add(next);
                body.Children.Add(paging);
            }
            foreach (var image in images.Skip(_imagePage * ImagesPerPage).Take(ImagesPerPage))
                body.Children.Add(BuildImageEditor(batch, image, editable));
        }

        var export = Button("Export batch", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        export.Clicked += async (_, _) => await ExportAsync();
        export.IsVisible = editable;
        body.Children.Add(export);
        return Card(body);
    }

    private async Task ChangeImagePageAsync(int direction, bool editable)
    {
        if (editable && !await SaveBatchFieldsAsync()) return;
        _imagePage += direction;
        await RefreshAsync();
    }

    private View BuildImageEditor(AgentBatch batch, AgentBatchImage image, bool editable)
    {
        string path = _store.GetImagePath(image);
        bool exists = _store.ImageFileExists(image);
        string stripPath = _store.GetStripImagePath(image);
        bool stripExists = _store.StripImageFileExists(image);
        var body = new VerticalStackLayout { Spacing = 7 };
        var thumbnails = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(86)),
                new ColumnDefinition(new GridLength(86))
            },
            ColumnSpacing = 8
        };
        var startPreview = new VerticalStackLayout { Spacing = 2 };
        startPreview.Children.Add(CardLabel("Start frame", 10, FontAttributes.Bold, ThemeKey.CardText2));
        startPreview.Children.Add(new Image
        {
            Source = exists ? ImageSource.FromFile(path) : null,
            HeightRequest = 68,
            Aspect = Aspect.AspectFill
        });
        thumbnails.Add(startPreview, 0, 0);
        var stripPreview = new VerticalStackLayout { Spacing = 2 };
        stripPreview.Children.Add(CardLabel("Strip", 10, FontAttributes.Bold, ThemeKey.CardText2));
        stripPreview.Children.Add(new Image
        {
            Source = stripExists ? ImageSource.FromFile(stripPath) : null,
            HeightRequest = 68,
            Aspect = Aspect.AspectFill
        });
        thumbnails.Add(stripPreview, 1, 0);
        body.Children.Add(thumbnails);
        var name = Input("safe-name.jpg", image.SafeName);
        name.IsReadOnly = !editable;
        body.Children.Add(new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                name,
                CardLabel(exists ? image.OriginalFileName : "Image missing on this device — add images to replace it.",
                    10, exists ? FontAttributes.None : FontAttributes.Italic, ThemeKey.CardText3)
            }
        });
        if (stripExists)
            body.Children.Add(CardLabel(image.StripOriginalFileName, 10,
                FontAttributes.None, ThemeKey.CardText3));

        if (editable) _imageEditors.Add((image, name));
        var promptItems = AgentBatchService.ParsePromptItems(image.PromptsText);
        var promptList = new VerticalStackLayout { Spacing = 6 };
        promptList.IsVisible = false;
        if (promptItems.Count > 0)
        {
            string hint = promptItems.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Title))?.Title ?? "";
            string SummaryText(bool expanded) =>
                $"{promptItems.Count} prompts {(expanded ? "▾" : "▸")}" +
                (hint.Length == 0 ? "" : $" · {hint}");
            var promptSummary = Button(SummaryText(false), ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
            promptSummary.Clicked += (_, _) =>
            {
                bool expand = !promptList.IsVisible;
                if (expand)
                    for (int index = 0; index < promptItems.Count; index++)
                        promptList.Children.Add(BuildPromptItem(batch, image, promptItems, index, editable));
                else promptList.Children.Clear();
                promptList.IsVisible = expand;
                promptSummary.Text = SummaryText(promptList.IsVisible);
            };
            body.Children.Add(promptSummary);
            body.Children.Add(promptList);
        }

        var promptText = Editor(
            "Paste prompts: one per line, a numbered list, blank-line-separated blocks, or clip format",
            "",
            220);
        var formatsLink = CardLabel("Formats", 11, FontAttributes.Bold, ThemeKey.CardText2);
        formatsLink.TextDecorations = TextDecorations.Underline;
        var formatsTap = new TapGestureRecognizer();
        formatsTap.Tapped += async (_, _) => await ShowPromptFormatsAsync();
        formatsLink.GestureRecognizers.Add(formatsTap);
        var promptHeader = new HorizontalStackLayout
        {
            Spacing = 10,
            Children =
            {
                CardLabel("Prompt list", 11, FontAttributes.Bold, ThemeKey.CardText2),
                formatsLink
            }
        };
        var detection = CardLabel(_registration.NoPromptsMessage, 11, FontAttributes.None, ThemeKey.CardText2);
        var addPrompts = Button("Add prompts", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        addPrompts.IsEnabled = false;
        var replacePrompts = Button("Replace", ThemeKey.WarningBackground, ThemeKey.WarningText);
        replacePrompts.IsVisible = false;
        var appendPrompts = Button("Append", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        appendPrompts.IsVisible = false;
        var cancelPrompts = Button("Cancel", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        var promptTextActions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { addPrompts, replacePrompts, appendPrompts, cancelPrompts }
        };
        var promptTextBox = Card(new VerticalStackLayout
        {
            Spacing = 6,
            Children = { promptHeader, promptText, detection, promptTextActions }
        });
        promptTextBox.IsVisible = false;
        body.Children.Add(promptTextBox);

        PromptListParseResult DetectText()
        {
            string normalized = (promptText.Text ?? "").ReplaceLineEndings("\n");
            var result = PromptListTextParser.ParseDetailed(normalized, _registration.PromptFields);
            detection.Text = result.Items.Count == 0
                ? _registration.NoPromptsMessage
                : $"Detected: {result.Items.Count} prompts ({_registration.PromptFormatName(result.Format)})" +
                  (_registration.ExpectedPromptCount.HasValue &&
                   result.Items.Count != _registration.ExpectedPromptCount.Value
                    ? $" · Expected {_registration.ExpectedPromptCount.Value}; check the preview."
                    : "");
            addPrompts.IsVisible = true;
            addPrompts.IsEnabled = result.Items.Count > 0;
            replacePrompts.IsVisible = false;
            appendPrompts.IsVisible = false;
            return result;
        }

        void OpenPromptTextBox(string text)
        {
            promptText.Text = text.ReplaceLineEndings("\n");
            promptTextBox.IsVisible = true;
            DetectText();
            promptText.Focus();
        }

        promptText.TextChanged += (_, _) => DetectText();
        cancelPrompts.Clicked += (_, _) => promptTextBox.IsVisible = false;

        async Task SaveDetectedAsync(bool append)
        {
            var detected = DetectText();
            if (detected.Items.Count == 0) return;
            if (!await PromptListPreview.ShowAsync(this, detected.Items,
                _registration.ExpectedPromptCount, append ? "Append prompts" : "Replace prompts")) return;
            var replacement = append
                ? promptItems.Concat(detected.Items).ToList()
                : detected.Items.ToList();
            image.PromptsText = SerializePromptItems(replacement);
            await _store.UpdateImageAsync(batch, image);
            await RefreshAsync();
        }

        addPrompts.Clicked += async (_, _) =>
        {
            var detected = DetectText();
            if (detected.Items.Count == 0) return;
            if (promptItems.Count == 0)
            {
                await SaveDetectedAsync(false);
                return;
            }
            detection.Text = $"This image already has {promptItems.Count} prompts. Replace them or append the detected prompts?";
            addPrompts.IsVisible = false;
            replacePrompts.IsVisible = true;
            appendPrompts.IsVisible = true;
        };
        replacePrompts.Clicked += async (_, _) => await SaveDetectedAsync(false);
        appendPrompts.Clicked += async (_, _) => await SaveDetectedAsync(true);

        async Task SaveImageAsync()
        {
            image.SafeName = (name.Text ?? "").ReplaceLineEndings(" ").Trim();
            await _store.UpdateImageAsync(batch, image);
        }
        name.TextChanged += (_, args) =>
            image.SafeName = (args.NewTextValue ?? "").ReplaceLineEndings(" ").Trim();

        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            IsVisible = editable
        };
        var stripAction = Button(stripExists ? "Replace / remove strip image" : "Add strip image",
            ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        stripAction.Clicked += async (_, _) =>
        {
            if (stripExists)
            {
                string? choice = await MediaDialogs.ChooseAsync(this, "Strip image",
                    "Choose what to do with the strip image.", "Replace", "Remove");
                if (choice == null) return;
                if (choice == "Remove")
                {
                    await _store.SetStripImageAsync(batch, image, null);
                    await RefreshAsync();
                    return;
                }
            }
            var picked = await _files.PickSingleImageAsync();
            if (picked == null) return;
            await _store.SetStripImageAsync(batch, image, picked);
            await RefreshAsync();
        };
        var generated = Button("Use generated prompts", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        generated.Clicked += async (_, _) =>
        {
            var option = await ChoosePromptOptionAsync();
            if (option == null) return;
            image.PromptsText = SerializePromptItems(option.Items);
            await SaveImageAsync();
            await RefreshAsync();
        };
        var paste = Button("Paste list", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
        paste.Clicked += (_, _) => OpenPromptTextBox("");
        var editMode = Button("Edit as text", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        editMode.Clicked += (_, _) => OpenPromptTextBox(
            PromptListTextParser.Serialize(promptItems, _registration.PromptFields));
        var applyAll = Button("Apply this list to all images", ThemeKey.WarningBackground, ThemeKey.WarningText);
        applyAll.Clicked += async (_, _) =>
        {
            await SaveImageAsync();
            await ApplyPromptsToAllAsync(image.PromptsText);
        };
        var up = Button("↑", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        up.Clicked += async (_, _) => { await SaveImageAsync(); await _store.MoveImageAsync(batch, image, -1); await RefreshAsync(); };
        var down = Button("↓", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        down.Clicked += async (_, _) => { await SaveImageAsync(); await _store.MoveImageAsync(batch, image, 1); await RefreshAsync(); };
        var remove = Button("Remove", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
        remove.Clicked += async (_, _) =>
        {
            if (!await DisplayAlert("Remove image", $"Remove {image.SafeName} from this batch?", "Remove", "Cancel")) return;
            await _store.RemoveImageAsync(batch, image);
            await RefreshAsync();
        };
        actions.Children.Add(stripAction);
        actions.Children.Add(generated);
        actions.Children.Add(paste);
        actions.Children.Add(editMode);
        actions.Children.Add(applyAll);
        actions.Children.Add(up);
        actions.Children.Add(down);
        actions.Children.Add(remove);
        body.Children.Add(actions);
        return Card(body);
    }

    private View BuildPromptItem(
        AgentBatch batch,
        AgentBatchImage image,
        List<PromptListItem> items,
        int index,
        bool editable)
    {
        var item = items[index];
        string firstLine = item.Prompt.ReplaceLineEndings("\n").Split('\n')[0].Trim();
        var summary = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                CardLabel(string.IsNullOrWhiteSpace(item.Title)
                        ? $"{index + 1}."
                        : $"{index + 1}. {item.Title}",
                    12, FontAttributes.Bold, ThemeKey.CardText1),
                CardLabel(firstLine, 11, FontAttributes.None, ThemeKey.CardText2)
            }
        };
        var details = new VerticalStackLayout { Spacing = 4, IsVisible = false };
        if (!string.IsNullOrWhiteSpace(item.Hook))
            details.Children.Add(CardLabel(item.Hook, 11, FontAttributes.Italic, ThemeKey.CardText2));
        details.Children.Add(CardLabel(item.Prompt, 11, FontAttributes.None, ThemeKey.CardText1));

        var expand = Button("Expand", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        expand.Clicked += (_, _) =>
        {
            details.IsVisible = !details.IsVisible;
            expand.Text = details.IsVisible ? "Collapse" : "Expand";
        };
        var up = Button("↑", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        up.IsEnabled = index > 0;
        up.Clicked += async (_, _) =>
        {
            (items[index - 1], items[index]) = (items[index], items[index - 1]);
            await SavePromptItemsAsync(batch, image, items);
        };
        var down = Button("↓", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        down.IsEnabled = index + 1 < items.Count;
        down.Clicked += async (_, _) =>
        {
            (items[index + 1], items[index]) = (items[index], items[index + 1]);
            await SavePromptItemsAsync(batch, image, items);
        };
        var remove = Button("Remove", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
        remove.Clicked += async (_, _) =>
        {
            items.RemoveAt(index);
            await SavePromptItemsAsync(batch, image, items);
        };
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        actions.Children.Add(expand);
        if (editable)
        {
            actions.Children.Add(up);
            actions.Children.Add(down);
            actions.Children.Add(remove);
        }
        return Card(new VerticalStackLayout { Spacing = 5, Children = { summary, details, actions } });
    }

    private async Task SavePromptItemsAsync(
        AgentBatch batch,
        AgentBatchImage image,
        IEnumerable<PromptListItem> items)
    {
        image.PromptsText = SerializePromptItems(items);
        await _store.UpdateImageAsync(batch, image);
        await RefreshAsync();
    }

    private static string SerializePromptItems(IEnumerable<PromptListItem> items) =>
        PromptListTextParser.Serialize(items);

    private async Task ApplyPromptsToAllAsync(string text)
    {
        if (_batch == null) return;
        var items = AgentBatchService.ParsePromptItems(
            (text ?? "").ReplaceLineEndings("\n"));
        foreach (var image in await _store.GetImagesAsync(_batch))
        {
            image.PromptsText = SerializePromptItems(items);
            await _store.UpdateImageAsync(_batch, image);
        }
        await RefreshAsync();
    }

    private async Task AddFilesAsync(IReadOnlyList<AgentBatchInputFile> files)
    {
        if (_batch == null || files.Count == 0) return;
        if (!await SaveBatchFieldsAsync()) return;
        await _store.AddFilesAsync(_batch, files);
        _imagePage = Math.Max(0, ((await _store.GetImagesAsync(_batch)).Count - 1) / ImagesPerPage);
        await RefreshAsync();
    }

    private async Task<bool> SaveBatchFieldsAsync()
    {
        if (_batch == null || _name == null || _settings == null || _target == null || _template == null) return false;
        if (!_store.CanEdit(_batch)) return false;
        string targetText = (_target.Text ?? "").ReplaceLineEndings("\n").Trim();
        if (!int.TryParse(targetText, NumberStyles.None, CultureInfo.InvariantCulture, out int target) || target <= 0)
        {
            await DisplayAlert("Target required", "Enter a positive target count per image.", "OK");
            return false;
        }
        _batch.Name = (_name.Text ?? "").ReplaceLineEndings(" ").Trim();
        _batch.Settings = (_settings.Text ?? "").ReplaceLineEndings(" ").Trim();
        _batch.TargetPerImage = target;
        _batch.InstructionTemplate = (_template.Text ?? "").ReplaceLineEndings("\n").Trim();
        if (_batch.Name.Length == 0 || _batch.Settings.Length == 0 || _batch.InstructionTemplate.Length == 0)
        {
            await DisplayAlert("Missing settings", "Name, settings and instruction template are required.", "OK");
            return false;
        }
        foreach (var editor in _imageEditors)
        {
            editor.Image.SafeName = (editor.Name.Text ?? "").ReplaceLineEndings(" ").Trim();
            await _store.UpdateImageAsync(_batch, editor.Image);
        }
        await _store.UpdateBatchAsync(_batch);
        return true;
    }

    private async Task ExportAsync()
    {
        if (_batch == null || !await SaveBatchFieldsAsync()) return;
        var images = await _store.GetImagesAsync(_batch);
        if (images.Count == 0)
        {
            await DisplayAlert("Images required", "Add at least one image before exporting.", "OK");
            return;
        }
        var missing = images.Where(image => !_store.ImageFileExists(image) ||
            (!string.IsNullOrWhiteSpace(image.StripRelativePath) && !_store.StripImageFileExists(image))).ToList();
        if (missing.Count > 0)
        {
            await DisplayAlert(
                "Images missing",
                $"{missing.Count} entry image file(s) are missing on this device. Restore them before exporting.",
                "OK");
            return;
        }
        var doNots = await _registration.GetDoNotsAsync();
        var exported = await _store.ExportAsync(_batch, doNots);
        await ShowExportActionsAsync(exported);
    }

    private async Task ShowExportActionsAsync(AgentBatchExport exported)
    {
        var completion = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var message = (new Editor
        {
            Text = exported.Message,
            IsReadOnly = true,
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 240
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        var summary = CardLabel(
            $"{exported.ImageCount} images · {exported.PromptCount} prompts · target {exported.TargetPerImage} per image",
            12, FontAttributes.None, ThemeKey.CardText2);
        var content = new VerticalStackLayout { Spacing = 8, Children = { summary, message } };
        var copy = Button("Copy message", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        copy.Clicked += async (_, _) => await ClipboardFeedback.CopyAsync(this, exported.Message, "Message copied.");
        var share = Button("Share zip", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        share.Clicked += async (_, _) => await _files.ShareFileAsync(exported.ZipPath, "Share agent batch");
        var open = Button("Open folder", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        open.IsVisible = _files.CanOpenLastSavedFolder;
        open.Clicked += async (_, _) => await _files.OpenLastSavedFolderAsync();
        var save = Button("Save zip to…", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
        save.Clicked += async (_, _) =>
        {
            string? saved = await _files.SaveFileAsync(exported.ZipPath, Path.GetFileName(exported.ZipPath));
            if (saved != null)
            {
                open.IsVisible = _files.CanOpenLastSavedFolder;
                await DisplayAlert("Saved", $"Saved to:\n{saved}", "OK");
            }
        };
        var close = Button("Close", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        close.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(); };
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { copy, share, save, open, close } };
        var header = CardLabel("Batch exported", 18, FontAttributes.Bold, ThemeKey.CardText1);
        popup = ViewportPopup.Show(this, content, footer, header, 780, 720);
        await completion.Task;
    }

    private async Task<View> BuildHistoryAsync()
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(CardLabel("Batch history", 16, FontAttributes.Bold, ThemeKey.CardText1));
        var batches = await _store.GetBatchesAsync(_username, _registration.ContextKey);
        foreach (var batch in batches)
        {
            var details = new VerticalStackLayout
            {
                Spacing = 1,
                Children =
                {
                    CardLabel(batch.Name, 12, FontAttributes.Bold, ThemeKey.CardText1),
                    CardLabel(batch.CreatedAt.ToLocalTime().ToString("g"), 10, FontAttributes.None, ThemeKey.CardText3)
                }
            };
            if (_store.IsDeviceLocalStore)
                details.Children.Add(CardLabel(
                    batch.IsDeviceLocal ? "This device · editable" : "Main device · read-only",
                    10, FontAttributes.Bold, ThemeKey.CardText2));
            var open = Button("Open", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            open.Clicked += async (_, _) => { _batch = batch; await RefreshAsync(); };
            var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            actions.Children.Add(open);
            if (_store.CanEdit(batch))
            {
                var duplicate = Button("Duplicate", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                duplicate.Clicked += async (_, _) => { _batch = await _store.DuplicateAsync(batch); await RefreshAsync(); };
                var archive = Button("Archive", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
                archive.Clicked += async (_, _) =>
                {
                    await _store.ArchiveAsync(batch);
                    if (_batch != null && SameBatch(_batch, batch)) _batch = null;
                    await RefreshAsync();
                };
                actions.Children.Add(duplicate);
                actions.Children.Add(archive);
            }
            if (_store.CanCopyToDevice(batch))
            {
                var copy = Button("Copy to this device", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
                copy.Clicked += async (_, _) =>
                {
                    _batch = await _store.CopyToDeviceAsync(batch);
                    await RefreshAsync();
                };
                actions.Children.Add(copy);
            }
            body.Children.Add(Card(new VerticalStackLayout
            {
                Spacing = 5,
                Children = { details, actions }
            }));
        }
        if (batches.Count == 0)
            body.Children.Add(CardLabel("No batches yet.", 12, FontAttributes.Italic, ThemeKey.CardText3));
        return Card(body);
    }

    private static bool SameBatch(AgentBatch left, AgentBatch right) =>
        left.IsDeviceLocal == right.IsDeviceLocal &&
        string.Equals(left.StorageKey, right.StorageKey, StringComparison.Ordinal);

    private async Task ShowPromptFormatsAsync()
    {
        var completion = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var content = new VerticalStackLayout { Spacing = 9 };
        content.Children.Add(CardLabel(
            "Only clip format keeps titles and hooks. The other formats import prompt text only.",
            11, FontAttributes.None, ThemeKey.CardText2));
        foreach (var example in PromptListTextParser.GetFormatExamples(_registration.PromptFields))
        {
            var exampleText = CardLabel(example.Text, 10, FontAttributes.None, ThemeKey.CardText1);
            exampleText.FontFamily = "Consolas";
            var copy = Button("Copy example", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            copy.Clicked += async (_, _) => await ClipboardFeedback.CopyAsync(this, example.Text, "Example copied.");
            content.Children.Add(Card(new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    CardLabel(example.Name, 12, FontAttributes.Bold, ThemeKey.CardText1),
                    exampleText,
                    copy
                }
            }));
        }

        var close = Button("Close", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        close.Clicked += (_, _) =>
        {
            popup?.Close();
            completion.TrySetResult();
        };
        popup = ViewportPopup.Show(
            this,
            content,
            new FlexLayout
            {
                JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
                Children = { close }
            },
            CardLabel("Accepted prompt formats", 18, FontAttributes.Bold, ThemeKey.CardText1),
            720,
            720);
        await completion.Task;
    }

    private async Task<AgentBatchPromptOption?> ChoosePromptOptionAsync()
    {
        var options = await _registration.GetPromptOptionsAsync();
        if (options.Count == 0)
        {
            await DisplayAlert("No generated prompts", "Save a generated prompt list in the source feature first.", "OK");
            return null;
        }
        var completion = new TaskCompletionSource<AgentBatchPromptOption?>();
        ViewportPopupHandle? popup = null;
        var list = new VerticalStackLayout { Spacing = 6 };
        foreach (var option in options)
        {
            var captured = option;
            var select = Button($"{option.Name} ({option.Items.Count})", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            select.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(captured); };
            list.Children.Add(select);
        }
        var cancel = Button("Cancel", ThemeKey.DisabledButtonBackground, ThemeKey.ButtonPrimaryText);
        cancel.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(null); };
        popup = ViewportPopup.Show(
            this,
            list,
            new FlexLayout { JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End, Children = { cancel } },
            CardLabel("Choose saved generation", 18, FontAttributes.Bold, ThemeKey.CardText1),
            650,
            650);
        return await completion.Task;
    }

    private static Frame Card(View content) => (new Frame
    {
        Content = content,
        Padding = 11,
        CornerRadius = 9,
        HasShadow = false
    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
      .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);

    private static Label PageLabel(string text, double size, FontAttributes attributes, ThemeKey color) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color, color);

    private static Label CardLabel(string text, double size, FontAttributes attributes, ThemeKey color) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, color);

    private static Button Button(string text, ThemeKey background, ThemeKey foreground) =>
        (new Button { Text = text, FontSize = 11, CornerRadius = 7, HeightRequest = 36, Padding = new Thickness(10, 0) })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, foreground);

    private static Entry Input(string placeholder, string text, Keyboard? keyboard = null) =>
        (new Entry { Placeholder = placeholder, Text = text, Keyboard = keyboard ?? Keyboard.Default })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

    private static Editor Editor(string placeholder, string text, double height) =>
        (new Editor
        {
            Placeholder = placeholder,
            Text = text,
            HeightRequest = height,
            AutoSize = EditorAutoSizeOption.Disabled
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);
}
