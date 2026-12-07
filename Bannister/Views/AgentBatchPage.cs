using System.Globalization;
using System.Text;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed record AgentBatchPromptOption(string Name, IReadOnlyList<string> Prompts);

public sealed class AgentBatchRegistration
{
    public required string ContextKey { get; init; }
    public required string Title { get; init; }
    public required Func<Task<IReadOnlyList<AgentBatchPromptOption>>> GetPromptOptionsAsync { get; init; }
    public required Func<Task<IReadOnlyList<string>>> GetDoNotsAsync { get; init; }
    public string DefaultSettings { get; init; } = "10-second 9:16 480p clips";
    public int DefaultTargetPerImage { get; init; } = 10;
}

public class AgentBatchPage : ModeThemedPage
{
    private sealed record CsvResultRow(string File, int Row, string Prompt, string Status);

    private readonly string _username;
    private readonly AgentBatchService _service;
    private readonly IAgentBatchFilePlatform _files;
    private readonly AgentBatchRegistration _registration;
    private readonly VerticalStackLayout _content;
    private AgentBatch? _batch;
    private Entry? _name;
    private Entry? _settings;
    private Entry? _target;
    private Editor? _template;
    private readonly List<(AgentBatchImage Image, Entry Name, Editor Prompts)> _imageEditors = [];

    public AgentBatchPage(
        string username,
        AgentBatchService service,
        IAgentBatchFilePlatform files,
        AgentBatchRegistration registration)
    {
        _username = username;
        _service = service;
        _files = files;
        _registration = registration;
        Title = registration.Title;
        _content = new VerticalStackLayout
        {
            Padding = new Thickness(14, 14, 14, 30),
            Spacing = 12
        };
        Content = new ScrollView { Content = _content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _content.Children.Clear();
        _imageEditors.Clear();
        _content.Children.Add(PageLabel(_registration.Title, 22, FontAttributes.Bold, ThemeKey.PageText1));
        _content.Children.Add(PageLabel(
            "Package images and prompt lists for one agent handoff, then import the returned CSV statuses.",
            12, FontAttributes.None, ThemeKey.PageText2));

        var newBatch = Button("New batch", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        newBatch.Clicked += async (_, _) =>
        {
            _batch = await _service.CreateBatchAsync(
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

        _content.Children.Add(await BuildResultsAsync());
        _content.Children.Add(await BuildHistoryAsync());
    }

    private async Task<View> BuildBatchEditorAsync(AgentBatch batch)
    {
        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add(CardLabel($"{batch.Name} · {batch.CreatedAt.ToLocalTime():g}", 17, FontAttributes.Bold, ThemeKey.CardText1));
        _name = Input("Batch name", batch.Name);
        _settings = Input("Settings", batch.Settings);
        _target = Input("Target per image", batch.TargetPerImage.ToString(CultureInfo.InvariantCulture), Keyboard.Numeric);
        _template = Editor("Instruction template", batch.InstructionTemplate, 150);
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
        body.Children.Add(save);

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
        body.Children.Add(addActions);

        var images = await _service.GetImagesAsync(batch.Id);
        if (images.Count == 0)
            body.Children.Add(CardLabel("No images yet. Originals are copied; they are never modified.", 12, FontAttributes.Italic, ThemeKey.CardText3));
        else
        {
            var flagged = await _service.GetFlaggedHashesAsync(_username, _registration.ContextKey);
            foreach (var image in images)
                body.Children.Add(BuildImageEditor(image, flagged));
        }

        var export = Button("Export batch", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        export.Clicked += async (_, _) => await ExportAsync();
        var importPaste = Button("Paste returned CSV", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        importPaste.Clicked += async (_, _) => await ImportResultsAsync(null);
        var importFile = Button("Pick returned CSV", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
        importFile.Clicked += async (_, _) =>
        {
            var file = await _files.PickCsvAsync();
            if (file == null) return;
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            await ImportResultsAsync((await reader.ReadToEndAsync()).ReplaceLineEndings("\n"));
        };
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { export, importPaste, importFile } };
        body.Children.Add(actions);
        return Card(body);
    }

    private View BuildImageEditor(AgentBatchImage image, HashSet<string> flagged)
    {
        string path = AgentBatchService.ResolvePath(image.RelativePath);
        bool exists = image.RelativePath.Length > 0 && File.Exists(path);
        var body = new VerticalStackLayout { Spacing = 7 };
        var top = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(78)),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 8
        };
        top.Add(new Image
        {
            Source = exists ? ImageSource.FromFile(path) : null,
            HeightRequest = 68,
            Aspect = Aspect.AspectFill
        }, 0, 0);
        var name = Input("safe-name.jpg", image.SafeName);
        top.Add(new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                name,
                CardLabel(exists ? image.OriginalFileName : "Image missing on this device — add images to replace it.",
                    10, exists ? FontAttributes.None : FontAttributes.Italic, ThemeKey.CardText3)
            }
        }, 1, 0);
        body.Children.Add(top);

        var prompts = Editor("One prompt per line", image.PromptsText, 150);
        _imageEditors.Add((image, name, prompts));
        var promptLines = AgentBatchService.ParsePromptLines(image.PromptsText);
        var flaggedRows = promptLines.Select((prompt, index) => (prompt, index))
            .Where(item => flagged.Contains(AgentBatchService.PromptHash(item.prompt)))
            .Select(item => (item.index + 1).ToString(CultureInfo.InvariantCulture))
            .ToList();
        if (flaggedRows.Count > 0)
            body.Children.Add(CardLabel($"⚠ Moderation-prone rows: {string.Join(", ", flaggedRows)}", 11, FontAttributes.Bold, ThemeKey.WarningText));
        body.Children.Add(prompts);

        async Task SaveImageAsync()
        {
            image.SafeName = (name.Text ?? "").ReplaceLineEndings(" ").Trim();
            image.PromptsText = (prompts.Text ?? "").ReplaceLineEndings("\n").Trim();
            await _service.UpdateImageAsync(image);
        }
        name.TextChanged += (_, args) =>
            image.SafeName = (args.NewTextValue ?? "").ReplaceLineEndings(" ").Trim();
        prompts.TextChanged += (_, args) =>
            image.PromptsText = (args.NewTextValue ?? "").ReplaceLineEndings("\n").Trim();

        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var generated = Button("Use generated prompts", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
        generated.Clicked += async (_, _) =>
        {
            var option = await ChoosePromptOptionAsync();
            if (option == null) return;
            prompts.Text = string.Join("\n", option.Prompts);
            await SaveImageAsync();
            await RefreshAsync();
        };
        var paste = Button("Paste list", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
        paste.Clicked += async (_, _) =>
        {
            string text = (await Clipboard.GetTextAsync() ?? "").ReplaceLineEndings("\n").Trim();
            if (text.Length == 0) return;
            prompts.Text = text;
            await SaveImageAsync();
        };
        var applyAll = Button("Apply this list to all images", ThemeKey.WarningBackground, ThemeKey.WarningText);
        applyAll.Clicked += async (_, _) =>
        {
            await SaveImageAsync();
            await ApplyPromptsToAllAsync(image.PromptsText);
        };
        var up = Button("↑", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        up.Clicked += async (_, _) => { await SaveImageAsync(); await _service.MoveImageAsync(image, -1); await RefreshAsync(); };
        var down = Button("↓", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        down.Clicked += async (_, _) => { await SaveImageAsync(); await _service.MoveImageAsync(image, 1); await RefreshAsync(); };
        var remove = Button("Remove", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
        remove.Clicked += async (_, _) =>
        {
            if (!await DisplayAlert("Remove image", $"Remove {image.SafeName} from this batch?", "Remove", "Cancel")) return;
            await _service.RemoveImageAsync(image);
            await RefreshAsync();
        };
        actions.Children.Add(generated);
        actions.Children.Add(paste);
        actions.Children.Add(applyAll);
        actions.Children.Add(up);
        actions.Children.Add(down);
        actions.Children.Add(remove);
        body.Children.Add(actions);
        return Card(body);
    }

    private async Task ApplyPromptsToAllAsync(string text)
    {
        if (_batch == null) return;
        var flagged = await _service.GetFlaggedHashesAsync(_username, _registration.ContextKey);
        var lines = AgentBatchService.ParsePromptLines(text);
        if (lines.Any(prompt => flagged.Contains(AgentBatchService.PromptHash(prompt))))
        {
            bool include = await DisplayAlert(
                "Moderation-prone prompts",
                "Include prompts flagged as moderation-prone?",
                "Include flagged",
                "Leave them out");
            if (!include)
                lines = lines.Where(prompt => !flagged.Contains(AgentBatchService.PromptHash(prompt))).ToList();
        }
        foreach (var image in await _service.GetImagesAsync(_batch.Id))
        {
            image.PromptsText = string.Join("\n", lines);
            await _service.UpdateImageAsync(image);
        }
        await RefreshAsync();
    }

    private async Task AddFilesAsync(IReadOnlyList<AgentBatchInputFile> files)
    {
        if (_batch == null || files.Count == 0) return;
        await SaveBatchFieldsAsync();
        await _service.AddFilesAsync(_batch, files);
        await RefreshAsync();
    }

    private async Task<bool> SaveBatchFieldsAsync()
    {
        if (_batch == null || _name == null || _settings == null || _target == null || _template == null) return false;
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
            editor.Image.PromptsText = (editor.Prompts.Text ?? "").ReplaceLineEndings("\n").Trim();
            await _service.UpdateImageAsync(editor.Image);
        }
        await _service.UpdateBatchAsync(_batch);
        return true;
    }

    private async Task ExportAsync()
    {
        if (_batch == null || !await SaveBatchFieldsAsync()) return;
        var images = await _service.GetImagesAsync(_batch.Id);
        if (images.Count == 0)
        {
            await DisplayAlert("Images required", "Add at least one image before exporting.", "OK");
            return;
        }
        var missing = images.Where(image => image.RelativePath.Length == 0 ||
            !File.Exists(AgentBatchService.ResolvePath(image.RelativePath))).ToList();
        if (missing.Count > 0)
        {
            await DisplayAlert(
                "Images missing",
                $"{missing.Count} image file(s) are missing on this device. Re-add them before exporting.",
                "OK");
            return;
        }
        var doNots = await _registration.GetDoNotsAsync();
        var exported = await _service.ExportAsync(_batch, doNots);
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
        copy.Clicked += async (_, _) => await Clipboard.SetTextAsync(exported.Message);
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

    private async Task ImportResultsAsync(string? csvText)
    {
        if (_batch == null) return;
        var expected = (await _service.GetRowsAsync(_batch.Id))
            .ToDictionary(row => $"{row.FileName}\n{row.RowNumber}", StringComparer.OrdinalIgnoreCase);
        await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<CsvResultRow>
        {
            BuildPrompt = _ => "",
            SkipPromptStep = true,
            InitialResponse = csvText,
            CopiedMessage = "",
            PasteTitle = "Import returned prompts.csv",
            PasteInstructions = "Paste the CSV including file,row,prompt,status. Status must be done, moderated or failed.",
            Parse = text => ParseCsvResults(text, expected),
            ShowReview = true,
            ReviewTitle = "Review batch results",
            ReviewPrimaryText = row => $"{row.File} row {row.Row} · {row.Status}",
            ReviewSecondaryText = row => row.Prompt,
            ApplyButtonText = "Save statuses",
            ApplyAsync = async rows =>
            {
                await _service.ApplyStatusesAsync(_batch.Id,
                    rows.Select(row => (row.File, row.Row, row.Prompt, row.Status)).ToList());
                await RefreshAsync();
            }
        });
    }

    private static LlmTableParseResult<CsvResultRow> ParseCsvResults(
        string text,
        IReadOnlyDictionary<string, AgentBatchPromptRow> expected)
    {
        var records = ParseCsv(text.ReplaceLineEndings("\n"));
        var rows = new List<CsvResultRow>();
        var errors = new List<string>();
        int start = records.Count > 0 && records[0].Count >= 4 &&
                    string.Equals(records[0][0].Trim(), "file", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        for (int index = start; index < records.Count; index++)
        {
            var fields = records[index];
            if (fields.Count == 0 || fields.All(string.IsNullOrWhiteSpace)) continue;
            if (fields.Count < 4 || !int.TryParse(fields[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int rowNumber))
            {
                errors.Add($"CSV row {index + 1}: expected file,row,prompt,status.");
                continue;
            }
            string status = AgentBatchService.NormalizeStatus(fields[3]);
            if (string.IsNullOrWhiteSpace(fields[3])) continue;
            if (status.Length == 0)
            {
                errors.Add($"CSV row {index + 1}: status must be done, moderated or failed.");
                continue;
            }
            string file = fields[0].Trim();
            string key = $"{file}\n{rowNumber}";
            if (!expected.ContainsKey(key))
            {
                errors.Add($"CSV row {index + 1}: {file} row {rowNumber} is not in this batch.");
                continue;
            }
            if (!string.Equals(
                    expected[key].Prompt.ReplaceLineEndings("\n").Trim(),
                    fields[2].ReplaceLineEndings("\n").Trim(),
                    StringComparison.Ordinal))
            {
                errors.Add($"CSV row {index + 1}: prompt text does not match {file} row {rowNumber}.");
                continue;
            }
            rows.Add(new CsvResultRow(file, rowNumber, fields[2].Trim(), status));
        }
        return new(rows, errors);
    }

    private static List<List<string>> ParseCsv(string text)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (quoted)
            {
                if (character == '"' && index + 1 < text.Length && text[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (character == '"') quoted = false;
                else field.Append(character);
            }
            else if (character == '"') quoted = true;
            else if (character == ',') { record.Add(field.ToString()); field.Clear(); }
            else if (character == '\n')
            {
                record.Add(field.ToString());
                field.Clear();
                records.Add(record);
                record = [];
            }
            else field.Append(character);
        }
        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }
        return records;
    }

    private async Task<View> BuildResultsAsync()
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(CardLabel("Prompt results across all batches", 16, FontAttributes.Bold, ThemeKey.CardText1));
        var stats = await _service.GetStatisticsAsync(_username, _registration.ContextKey);
        var displayRows = stats.Select(item => new List<string>
        {
            item.Prompt,
            item.Tried.ToString(CultureInfo.InvariantCulture),
            item.Done.ToString(CultureInfo.InvariantCulture),
            item.Moderated.ToString(CultureInfo.InvariantCulture),
            item.Failed.ToString(CultureInfo.InvariantCulture),
            item.ModerationRate.ToString("0.0", CultureInfo.InvariantCulture) + "%",
            item.IsModerationProne ? "Yes" : "No"
        }).ToList();
        var grid = DataGridView.Create(
                ["Prompt", "Tried", "Done", "Moderated", "Failed", "Rate", "Flagged"],
                displayRows)
            .WithSorting()
            .WithWrappedColumn("Prompt", 280)
            .WithColumnWidths(65, 280)
            .WithPageSize(10)
            .WithSortableTextColumn("Prompt", index => stats[index].Prompt)
            .WithSortableNumberColumn("Tried", index => stats[index].Tried)
            .WithSortableNumberColumn("Done", index => stats[index].Done)
            .WithSortableNumberColumn("Moderated", index => stats[index].Moderated)
            .WithSortableNumberColumn("Failed", index => stats[index].Failed)
            .WithSortableNumberColumn("Rate", index => stats[index].ModerationRate)
            .WithSortableTextColumn("Flagged", index => stats[index].IsModerationProne ? "Yes" : "No")
            .OnCellTapped(async (_, args) =>
            {
                if (args.ColumnName != "Flagged" || args.OriginalRowIndex < 0 || args.OriginalRowIndex >= stats.Count) return;
                var item = stats[args.OriginalRowIndex];
                await _service.SetModerationProneAsync(
                    _username, _registration.ContextKey, item.Prompt, !item.IsModerationProne);
                await RefreshAsync();
            })
            .Build();
        body.Children.Add(grid);
        return Card(body);
    }

    private async Task<View> BuildHistoryAsync()
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(CardLabel("Batch history", 16, FontAttributes.Bold, ThemeKey.CardText1));
        var batches = await _service.GetBatchesAsync(_username, _registration.ContextKey);
        foreach (var batch in batches)
        {
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 5
            };
            row.Add(new VerticalStackLayout
            {
                Spacing = 1,
                Children =
                {
                    CardLabel(batch.Name, 12, FontAttributes.Bold, ThemeKey.CardText1),
                    CardLabel(batch.CreatedAt.ToLocalTime().ToString("g"), 10, FontAttributes.None, ThemeKey.CardText3)
                }
            }, 0, 0);
            var open = Button("Open", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
            open.Clicked += async (_, _) => { _batch = batch; await RefreshAsync(); };
            row.Add(open, 1, 0);
            var duplicate = Button("Duplicate", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
            duplicate.Clicked += async (_, _) => { _batch = await _service.DuplicateAsync(batch); await RefreshAsync(); };
            row.Add(duplicate, 2, 0);
            var archive = Button("Archive", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
            archive.Clicked += async (_, _) => { await _service.ArchiveAsync(batch); if (_batch?.Id == batch.Id) _batch = null; await RefreshAsync(); };
            row.Add(archive, 3, 0);
            body.Children.Add(row);
        }
        if (batches.Count == 0)
            body.Children.Add(CardLabel("No batches yet.", 12, FontAttributes.Italic, ThemeKey.CardText3));
        return Card(body);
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
            var select = Button($"{option.Name} ({option.Prompts.Count})", ThemeKey.InfoButtonBackground, ThemeKey.ButtonPrimaryText);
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
