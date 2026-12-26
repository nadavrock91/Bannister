using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bannister.Services;

namespace Bannister.Views;

public sealed class CapMonsterWizardPage : ModeThemedPage
{
    private const string DesignTemplate = """
Create the result as a single 9:16 vertical concept sheet containing 20 numbered variations arranged in an exact 4-column × 5-row grid of equal-sized panels.
Separate the panels with solid, flat, pure magenta (#FF00FF) lines approximately 16 pixels thick, running perfectly straight and edge to edge across the entire sheet, horizontally and vertically. Include the same solid magenta border around the entire sheet. All separators and borders must be uniformly bright magenta with no gradient, shadow, texture, glow, transparency, or pattern. No image content or numbers may overlap or bleed into them. Do not use magenta or hot pink anywhere inside the panels. The magenta separators must be clearly defined for automatic panel detection and cropping.
Each panel must show a completely different idea, composition, story moment, camera angle, environment, mood, and visual hook. Prioritize variety of ideas over small visual changes. Avoid repetitive concepts, similar compositions, or minor variations of the same scene.
Large, clearly visible numbers 1–20, placed inside the upper-left corner of each panel, numbered sequentially from left to right, top to bottom.
Cinematic realism, ultra-high detail, strong visual storytelling, easy side-by-side comparison. No text except the numbers.
""";

    private const string FullScalePrompt = "I'm uploading 100 cropped panels of one creature at levels 1–100. Identify each image's level from its FILE NAME (level_001 through level_100), not from numbers drawn inside the image. Process the images in file-name order, from level_001 to level_100. For each image, create a full-scale, high-quality version that keeps the creature, pose and composition, but removes all numbers, text, magenta lines and borders. Keep the same file name for each output (level_001 through level_100). When finished, put all 100 results in zip files (split into several zips if needed) and give me the download links.";

    public sealed class WizardState
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FolderName { get; set; } = "";
        public int Step { get; set; } = 1;
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Style { get; set; } = "";
        public int ChosenDesign { get; set; }
        public string SheetBatchId { get; set; } = "";
        public List<string> SheetStoredNames { get; set; } = [];
        public List<int> SheetOrder { get; set; } = [];
        public List<string> SheetOriginalNames { get; set; } = [];
        public string PanelBatchId { get; set; } = "";
        public List<int> CroppedSheets { get; set; } = [];
        public bool FinalImagesReady { get; set; }
        public string FinalSetId { get; set; } = "";
    }

    private readonly CapMonsterService _monsters;
    private readonly GridCutPresetStore _presets;
    private readonly string? _gameId;
    private readonly bool _readOnly;
    private readonly string _statePath;
    private WizardState _state;
    private int _previewVersion;
    private bool _initialized;

    private string WorkRoot => Path.Combine(FileSystem.AppDataDirectory, "Monsters",
        string.IsNullOrWhiteSpace(_state.FolderName) ? _state.Id : _state.FolderName);
    private string SheetsFolder => Path.Combine(WorkRoot, "sheets", _state.SheetBatchId);
    private string PanelsFolder => Path.Combine(WorkRoot, "panels", _state.PanelBatchId);

    public CapMonsterWizardPage(CapMonsterService monsters, GridCutPresetStore presets,
        string? gameId, bool readOnly)
    {
        _monsters = monsters;
        _presets = presets;
        _gameId = gameId;
        _readOnly = readOnly;
        string key = string.IsNullOrWhiteSpace(gameId) ? "global" :
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(gameId)))[..16];
        _statePath = Path.Combine(FileSystem.AppDataDirectory, "Monsters", "wizard_" + key + ".json");
        _state = Load();
        ResetLegacyPanelNames();
        Title = "Design your own monster";
        Render();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_initialized) Render();
        _initialized = true;
    }

    protected override void OnDisappearing()
    {
        Save();
        base.OnDisappearing();
    }

    private WizardState Load()
    {
        try
        {
            if (File.Exists(_statePath))
                return JsonSerializer.Deserialize<WizardState>(File.ReadAllText(_statePath)) ?? new();
        }
        catch (Exception ex) { Debug.WriteLine($"Monster wizard state: {ex}"); }
        return new();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        string temporary = _statePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_state));
        File.Move(temporary, _statePath, true);
    }

    private Label Text(string value, int size = 14, bool bold = false, bool onCard = false) =>
        (new Label { Text = value, FontSize = size, FontAttributes = bold ?
            FontAttributes.Bold : FontAttributes.None, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, onCard ? ThemeKey.CardText1 : ThemeKey.PageText1);

    private Button Action(string title, Func<Task> action, bool allowReadOnly = false)
    {
        var button = (new Button { Text = title, IsEnabled = !_readOnly || allowReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) =>
        {
            try { await action(); }
            catch (Exception ex) { await DisplayAlert("Monster wizard", ex.Message, "OK"); }
        };
        return button;
    }

    private Editor Input(string placeholder, string value, Action<string> changed, int height = 90)
    {
        var editor = (new Editor { Placeholder = placeholder, Text = value,
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = height,
            IsReadOnly = _readOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);
        editor.TextChanged += (_, _) => { changed(editor.Text ?? ""); Save(); };
        return editor;
    }

    private void Render()
    {
        int step = Math.Clamp(_state.Step, 1, 5);
        _state.Step = step;
        var body = new VerticalStackLayout { Padding = 18, Spacing = 12 };
        body.Children.Add(Text($"Step {step} of 5 · " + new[] {
            "Describe", "Design prompt", "Crop", "Full-scale prompt", "Import final images" }[step - 1], 20, true));
        body.Children.Add(new ProgressBar { Progress = step / 5d,
            ProgressColor = AppColors.Get(ThemeKey.InfoText) });
        switch (step)
        {
            case 1: RenderDescribe(body); break;
            case 2: RenderDesignPrompt(body); break;
            case 3: RenderCrop(body); break;
            case 4: RenderFullScale(body); break;
            case 5: RenderFinal(body); break;
        }
        var nav = new HorizontalStackLayout { Spacing = 8 };
        if (step > 1) nav.Children.Add(Action("Back", () => GoAsync(step - 1)));
        if (step < 5) nav.Children.Add(Action("Next", () => NextAsync()));
        body.Children.Add(nav);
        Content = new ScrollView { Content = body };
    }

    private void RenderDescribe(VerticalStackLayout body)
    {
        body.Children.Add(Text("Name this monster set", 15, true));
        body.Children.Add(Input("Monster name", _state.Name, text => _state.Name = text, 56));
        body.Children.Add(Text("Describe your monster", 15, true));
        body.Children.Add(Input("Describe your monster", _state.Description,
            text =>
            {
                if (_state.Description != text) InvalidateAfterDescription();
                _state.Description = text;
            }, 150));
        body.Children.Add(Text("Optional style note"));
        body.Children.Add(Input("Style note", _state.Style, text =>
        {
            if (_state.Style != text) InvalidateAfterDescription();
            _state.Style = text;
        }));
    }

    private string DesignPrompt() =>
        _state.Description.Trim() +
        (string.IsNullOrWhiteSpace(_state.Style) ? "" : "\nStyle note: " + _state.Style.Trim()) +
        "\n\n" + DesignTemplate + "\n\n" +
        "The panel numbers help me check the order. Bannister assigns levels from sheet order and panel position even if the numbers are absent.\n" +
        "After showing the sheet, stop and ask me which design I like: reply with a number 1–20, or \"try again\" for a new sheet of 20.\n" +
        "When I reply with a number, use that exact design as the creature and create 5 more sheets in the same grid format (4×5, the same magenta separators and border), together showing levels 1–100 of that creature leveling up: sheet 1 = levels 1–20, sheet 2 = 21–40, sheet 3 = 41–60, sheet 4 = 61–80, sheet 5 = 81–100. The creature keeps its identity while it grows and evolves gradually (size, power, features, aura) like a creature leveling up; each panel's number is its level number (1–100), clearly visible in the upper-left corner. Then provide the 5 sheets together in one zip file to download.";

    private void RenderDesignPrompt(VerticalStackLayout body)
    {
        body.Children.Add(Text("Copy this prompt into ChatGPT. It should show 20 designs, ask for a number or ‘try again’, then make five numbered level sheets and a ZIP.", 14));
        body.Children.Add(Action("Copy prompt", async () =>
            await ClipboardFeedback.CopyAsync(this, DesignPrompt(), "Monster design prompt copied.")));
        body.Children.Add(Action("Open ChatGPT", async () =>
            await Launcher.OpenAsync("https://chatgpt.com/")));
        body.Children.Add(Text("Chosen design number (1–20)", 15, true));
        body.Children.Add(Input("Number 1–20", _state.ChosenDesign == 0 ? "" :
            _state.ChosenDesign.ToString(), value =>
            {
                int chosen = int.TryParse(value.Trim(), out int n) ? n : 0;
                if (_state.ChosenDesign != chosen)
                {
                    _state.SheetBatchId = "";
                    _state.PanelBatchId = "";
                    _state.CroppedSheets.Clear();
                    _state.FinalImagesReady = false;
                    _state.FinalSetId = "";
                }
                _state.ChosenDesign = chosen;
            }, 55));
    }

    private void RenderCrop(VerticalStackLayout body)
    {
        int sheets = SheetPaths().Count;
        int panels = PanelCount();
        body.Children.Add(Text("Import the ZIP containing five sheets, or choose their extracted folder. Each sheet must have 20 panels in a 4 × 5 magenta grid."));
        body.Children.Add(Action("Import ZIP", ImportZipAsync));
        body.Children.Add(Action("Import extracted folder", ImportSheetFolderAsync));
        body.Children.Add(Text($"Sheets ready: {sheets}/5 · cropped panels: {panels}/100"));
        if (sheets == 5)
        {
            EnsureSheetOrder();
            body.Children.Add(Text("Check the sheet order before cropping. Levels come from this order and each panel's position, even when no numbers are drawn in the images."));
            for (int slot = 0; slot < 5; slot++)
            {
                int imported = _state.SheetOrder[slot];
                string path = ImportedSheetPath(imported);
                var card = (new Border { Padding = 10, StrokeThickness = 1 })
                    .ThemeColor(Border.StrokeProperty, ThemeKey.Separator)
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
                var content = new VerticalStackLayout { Spacing = 7 };
                content.Children.Add(Text($"Levels {slot * 20 + 1}–{(slot + 1) * 20}", 16, true, onCard: true));
                content.Children.Add(Text(_state.SheetOriginalNames.ElementAtOrDefault(imported - 1)
                    ?? $"Imported sheet {imported}", 14, onCard: true));
                var size = SheetThumbnailSize(path);
                content.Children.Add(new Image { Source = ImageSource.FromFile(path),
                    WidthRequest = size.Width, HeightRequest = size.Height,
                    HorizontalOptions = LayoutOptions.Center, Aspect = Aspect.AspectFit });
                var buttons = new HorizontalStackLayout { Spacing = 8 };
                int captured = slot;
                if (slot > 0) buttons.Children.Add(Action("Move up", () => MoveSheetAsync(captured, -1)));
                if (slot < 4) buttons.Children.Add(Action("Move down", () => MoveSheetAsync(captured, 1)));
                content.Children.Add(buttons);
                card.Content = content;
                body.Children.Add(card);
            }
            body.Children.Add(Action("Crop sheets", OpenCropperAsync));
        }
        if (panels > 0)
        {
            body.Children.Add(Text($"Cropped result: {panels}/100 panels", 16, true));
            body.Children.Add(BuildPanelGrid());
            body.Children.Add(FolderPathView(PanelsFolder));
#if ANDROID
            body.Children.Add(Text("On Android, Open folder shares the panels as a ZIP so another app can access them."));
#endif
        }
    }

    private static (double Width, double Height) SheetThumbnailSize(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            using var codec = SkiaSharp.SKCodec.Create(input);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
                return (220, 390);
            double screenWidth = DeviceDisplay.Current.MainDisplayInfo.Width /
                DeviceDisplay.Current.MainDisplayInfo.Density;
            double availableWidth = Math.Clamp(screenWidth - 80, 160, 320);
            double scale = Math.Min(availableWidth / codec.Info.Width,
                420d / codec.Info.Height);
            return (codec.Info.Width * scale, codec.Info.Height * scale);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Monster sheet dimensions: {ex}");
            return (220, 390);
        }
    }

    private View BuildPanelGrid()
    {
        double screenWidth = DeviceDisplay.Current.MainDisplayInfo.Width /
            DeviceDisplay.Current.MainDisplayInfo.Density;
        int columns = screenWidth < 600 ? 5 : 10;
        var grid = new Grid { ColumnSpacing = 3, RowSpacing = 3 };
        for (int col = 0; col < columns; col++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int row = 0; row < 100 / columns; row++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int level = 1; level <= 100; level++)
        {
            string path = Path.Combine(PanelsFolder, $"level_{level:000}.png");
            bool exists = File.Exists(path);
            var tile = (new Border { Padding = 2, StrokeThickness = 1 })
                .ThemeColor(Border.StrokeProperty, exists ? ThemeKey.Separator : ThemeKey.ErrorText)
                .ThemeColor(VisualElement.BackgroundColorProperty,
                    exists ? ThemeKey.CardBackground : ThemeKey.ErrorBackground);
            tile.Content = new VerticalStackLayout { Spacing = 1, Children =
            {
                new Image { Source = exists ? ImageSource.FromFile(path) :
                    CapMonsterService.BlackFallback(), HeightRequest = 56,
                    Aspect = Aspect.AspectFit },
                Text(level.ToString("000"), 10, onCard: true)
            }};
            grid.Add(tile, (level - 1) % columns, (level - 1) / columns);
        }
        return grid;
    }

    private View FolderPathView(string path)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Children.Add(Text("Panels folder", 15, true));
        stack.Children.Add((new Editor
        {
            Text = path,
            IsReadOnly = true,
            FontSize = 14,
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 68
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText));
        var actions = new HorizontalStackLayout { Spacing = 8 };
        actions.Children.Add(Action("Open folder", () => OpenFolderAsync(path), allowReadOnly: true));
        actions.Children.Add(Action("Copy path", async () =>
            await ClipboardFeedback.CopyAsync(this, path, "Folder path copied."),
            allowReadOnly: true));
        stack.Children.Add(actions);
        return stack;
    }

    private string ImportedSheetPath(int imported) => Path.Combine(SheetsFolder,
        _state.SheetStoredNames.ElementAtOrDefault(imported - 1) ?? $"sheet_{imported:00}.png");

    private void EnsureSheetOrder()
    {
        if (_state.SheetOrder.Count == 5 &&
            _state.SheetOrder.OrderBy(value => value).SequenceEqual(Enumerable.Range(1, 5))) return;
        _state.SheetOrder = Enumerable.Range(1, 5).ToList();
        Save();
    }

    private Task MoveSheetAsync(int slot, int change)
    {
        EnsureSheetOrder();
        int other = slot + change;
        if (other is < 0 or > 4) return Task.CompletedTask;
        (_state.SheetOrder[slot], _state.SheetOrder[other]) =
            (_state.SheetOrder[other], _state.SheetOrder[slot]);
        _state.PanelBatchId = Guid.NewGuid().ToString("N");
        _state.CroppedSheets.Clear();
        _state.FinalImagesReady = false;
        _state.FinalSetId = "";
        Save();
        Render();
        return Task.CompletedTask;
    }

    private void RenderFullScale(VerticalStackLayout body)
    {
        body.Children.Add(Text("Copy this for an image agent, then upload the 100 cropped panels. The agent should return full-scale images without panel numbers or magenta lines."));
        body.Children.Add(Action("Copy prompt", async () =>
            await ClipboardFeedback.CopyAsync(this, FullScalePrompt, "Full-scale prompt copied.")));
        body.Children.Add(FolderPathView(PanelsFolder));
#if ANDROID
        body.Children.Add(Text("On Android, Open folder shares the panels as a ZIP."));
#endif
        body.Children.Add(Action("I have downloaded the final images", () =>
        {
            _state.FinalImagesReady = true;
            Save();
            return GoAsync(5);
        }));
    }

    private void RenderFinal(VerticalStackLayout body)
    {
        body.Children.Add(Text("Choose the folder containing level_001 through level_100. Missing levels use the nearest lower image, or a black square if none exists."));
        body.Children.Add(Action("Import final image folder", async () =>
        {
            var set = await _monsters.ImportFolderAsync();
            if (set == null) return;
            _monsters.RenameSet(set, _state.Name);
            _state.FinalSetId = set.Id;
            Save();
            Render();
        }));
        var levels = (new Picker { Title = "Individual level",
            ItemsSource = Enumerable.Range(1, 100).Select(n => $"Level {n}").ToList(),
            SelectedIndex = 0 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        body.Children.Add(levels);
        body.Children.Add(Action("Browse & copy this level", async () =>
        {
            var picked = await FilePicker.PickAsync(new PickOptions { PickerTitle = "Choose level image",
                FileTypes = FilePickerFileType.Images });
            if (picked == null) return;
            var set = _monsters.GetSet(_state.FinalSetId);
            if (set == null)
            {
                set = _monsters.CreateSet(_state.Name);
                _state.FinalSetId = set.Id;
            }
            await _monsters.CopyLevelAsync(set, levels.SelectedIndex + 1, picked);
            Save();
            Render();
        }));
        var current = _monsters.GetSet(_state.FinalSetId);
        if (current == null) return;
        body.Children.Add(Text($"{current.Name}: {current.Levels.Count}/100 levels"));
        var grid = new Grid { ColumnSpacing = 2, RowSpacing = 2 };
        for (int i = 0; i < 10; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        body.Children.Add(grid);
        int version = ++_previewVersion;
        _ = FillPreviewAsync(grid, current, version);
        var scope = (new Picker { Title = "Use monster for", ItemsSource =
            string.IsNullOrWhiteSpace(_gameId) ? new List<string> { "Globally" } :
                new List<string> { "This game", "Globally" }, SelectedIndex = 0 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        body.Children.Add(scope);
        body.Children.Add(Action("Use this monster", async () =>
        {
            _monsters.SetSelectedSetId(scope.SelectedIndex == 1 ? null : _gameId, current.Id);
            Save();
            await DisplayAlert("Cap monster", "This monster is active.", "OK");
        }));
    }

    private async Task FillPreviewAsync(Grid grid, CapMonsterService.MonsterSet set, int version)
    {
        for (int level = 1; level <= 100; level++)
        {
            if (version != _previewVersion) return;
            var image = await _monsters.GetImageForSetAsync(set, level);
            bool exact = await _monsters.HasExactImageAsync(set, level);
            var tile = (new Border { Padding = 2, StrokeThickness = 1 })
                .ThemeColor(Border.StrokeProperty, exact ? ThemeKey.Separator : ThemeKey.ErrorText)
                .ThemeColor(VisualElement.BackgroundColorProperty, exact ?
                    ThemeKey.CardBackground : ThemeKey.ErrorBackground);
            tile.Content = new VerticalStackLayout { Spacing = 1, Children =
            {
                new Image { Source = image, WidthRequest = 34, HeightRequest = 34,
                    Aspect = Aspect.AspectFit },
                Text(level.ToString(), 10, onCard: true)
            }};
            grid.Add(tile, (level - 1) % 10, (level - 1) / 10);
        }
    }

    private async Task NextAsync()
    {
        if (_state.Step == 1 && (string.IsNullOrWhiteSpace(_state.Name) ||
            string.IsNullOrWhiteSpace(_state.Description)))
        {
            await DisplayAlert("Describe", "Enter a monster name and description first.", "OK");
            return;
        }
        if (_state.Step == 1 && string.IsNullOrWhiteSpace(_state.FolderName))
        {
            string stem = new string(_state.Name.Trim().Take(48).Select(character =>
                char.IsLetterOrDigit(character) ? character : '_').ToArray()).Trim('_');
            _state.FolderName = (string.IsNullOrWhiteSpace(stem) ? "monster" : stem) +
                "_" + _state.Id[..6];
        }
        if (_state.Step == 2 && _state.ChosenDesign is < 1 or > 20)
        {
            await DisplayAlert("Choose design", "Enter the design number you chose, 1–20.", "OK");
            return;
        }
        if (_state.Step == 3 && (_state.CroppedSheets.Distinct().Count() != 5 || PanelCount() != 100))
        {
            await DisplayAlert("Crop", "Crop all five sheets into 100 panels first.", "OK");
            return;
        }
        if (_state.Step == 4 && !_state.FinalImagesReady)
        {
            await DisplayAlert("Full-scale images",
                "Download the finished images, then choose ‘I have downloaded the final images’.", "OK");
            return;
        }
        await GoAsync(_state.Step + 1);
    }

    private void InvalidateAfterDescription()
    {
        _state.ChosenDesign = 0;
        _state.SheetBatchId = "";
        _state.PanelBatchId = "";
        _state.CroppedSheets.Clear();
        _state.FinalImagesReady = false;
        _state.FinalSetId = "";
    }

    private Task GoAsync(int step)
    {
        _state.Step = Math.Clamp(step, 1, 5);
        Save();
        Render();
        return Task.CompletedTask;
    }

    private List<string> SheetPaths() => string.IsNullOrWhiteSpace(_state.SheetBatchId) ? [] :
        Enumerable.Range(1, 5).Select(ImportedSheetPath)
            .Where(File.Exists).ToList();

    private int PanelCount() => string.IsNullOrWhiteSpace(_state.PanelBatchId) ||
        !Directory.Exists(PanelsFolder) ? 0 : Enumerable.Range(1, 100)
            .Count(level => File.Exists(Path.Combine(PanelsFolder, $"level_{level:000}.png")));

    private void ResetLegacyPanelNames()
    {
        if (string.IsNullOrWhiteSpace(_state.PanelBatchId) || !Directory.Exists(PanelsFolder) ||
            !Directory.EnumerateFiles(PanelsFolder, "sheet_*_pos_*_level_*.png").Any()) return;
        _state.Step = 3;
        _state.PanelBatchId = Guid.NewGuid().ToString("N");
        _state.CroppedSheets.Clear();
        _state.FinalImagesReady = false;
        _state.FinalSetId = "";
        Save();
    }

    private async Task ImportZipAsync()
    {
        var picked = await FilePicker.PickAsync(new PickOptions { PickerTitle = "Choose five-sheet ZIP" });
        if (picked == null) return;
        if (!picked.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a ZIP file.");
        await using var input = await picked.OpenReadAsync();
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        var entries = archive.Entries.Where(entry => IsImage(entry.Name) && entry.Length > 0)
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (entries.Count != 5) throw new InvalidOperationException(
            $"The ZIP contains {entries.Count} images; expected exactly five sheets.");
        if (entries.Any(entry => entry.Length > 100_000_000))
            throw new InvalidOperationException("A sheet exceeds 100 MB.");
        var files = entries.Select(entry => (
            File: new AgentBatchInputFile(entry.Name,
                () => Task.FromResult<Stream>(entry.Open())),
            ExpectedLength: (long?)entry.Length)).ToList();
        await StoreSheetsAsync(files);
    }

    private async Task ImportSheetFolderAsync()
    {
        IReadOnlyList<AgentBatchInputFile> files;
#if ANDROID
        files = await Bannister.Platforms.Android.AndroidCapMonsterFolderPicker.PickAsync();
#else
        var result = await CommunityToolkit.Maui.Storage.FolderPicker.Default.PickAsync(CancellationToken.None);
        if (!result.IsSuccessful) return;
        files = Directory.EnumerateFiles(result.Folder.Path).Where(IsImage)
            .Select(path => new AgentBatchInputFile(Path.GetFileName(path),
                () => Task.FromResult<Stream>(File.OpenRead(path)), path)).ToList();
#endif
        await StoreSheetsAsync(files.Where(file => IsImage(file.FileName))
            .Select(file => (File: file,
                ExpectedLength: file.OriginalPath is { } path && File.Exists(path)
                    ? (long?)new FileInfo(path).Length : null)).ToList());
    }

    private static bool IsImage(string name) =>
        new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" }
            .Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private async Task StoreSheetsAsync(
        IReadOnlyList<(AgentBatchInputFile File, long? ExpectedLength)> sources)
    {
        if (sources.Count != 5) throw new InvalidOperationException(
            $"Found {sources.Count} images; expected exactly five sheets.");
        string batch = Guid.NewGuid().ToString("N");
        string folder = Path.Combine(WorkRoot, "sheets", batch);
        Directory.CreateDirectory(folder);
        int sheet = 0;
        var imported = sources.OrderBy(item => item.File.FileName,
            StringComparer.OrdinalIgnoreCase).ToList();
        var storedNames = new List<string>();
        int expectedWidth = 0, expectedHeight = 0;
        foreach (var source in imported)
        {
            sheet++;
            string storedName = $"sheet_{sheet:00}{Path.GetExtension(source.File.FileName).ToLowerInvariant()}";
            string destination = Path.Combine(folder, storedName);
            var dimensions = await CopyAndValidateSheetAsync(source.File, destination,
                sheet, source.ExpectedLength, expectedWidth, expectedHeight);
            if (sheet == 1) (expectedWidth, expectedHeight) = dimensions;
            storedNames.Add(storedName);
        }
        _state.SheetBatchId = batch;
        _state.SheetStoredNames = storedNames;
        _state.SheetOrder = Enumerable.Range(1, 5).ToList();
        _state.SheetOriginalNames = imported.Select(item => item.File.FileName).ToList();
        _state.PanelBatchId = Guid.NewGuid().ToString("N");
        _state.CroppedSheets.Clear();
        _state.FinalImagesReady = false;
        _state.FinalSetId = "";
        Save();
        Render();
    }

    private static async Task<(int Width, int Height)> CopyAndValidateSheetAsync(
        AgentBatchInputFile source, string destination, int number,
        long? expectedLength, int expectedWidth, int expectedHeight)
    {
        try
        {
            await using (var input = await source.OpenReadAsync())
            {
                if (input.CanSeek) expectedLength ??= input.Length;
                await using var output = File.Create(destination);
                await input.CopyToAsync(output);
                await output.FlushAsync();
            }
            long copiedLength = new FileInfo(destination).Length;
            if (copiedLength == 0 || expectedLength is { } length && copiedLength != length)
                throw new InvalidDataException($"copied {copiedLength:N0} bytes; expected {expectedLength:N0}");
            await using var sourceAgain = await source.OpenReadAsync();
            await using var copyAgain = File.OpenRead(destination);
            byte[] sourceHash = await SHA256.HashDataAsync(sourceAgain);
            byte[] copyHash = await SHA256.HashDataAsync(copyAgain);
            if (!sourceHash.AsSpan().SequenceEqual(copyHash))
                throw new InvalidDataException("the copied bytes differ from the source");
            using var bitmap = SkiaSharp.SKBitmap.Decode(await File.ReadAllBytesAsync(destination));
            if (bitmap == null)
                throw new InvalidDataException("the image cannot be decoded");
            if (bitmap.Width < 400 || bitmap.Height < 600 ||
                expectedWidth > 0 && bitmap.Width < expectedWidth * .75 ||
                expectedHeight > 0 && bitmap.Height < expectedHeight * .75)
                throw new InvalidDataException($"decoded as {bitmap.Width}×{bitmap.Height}px; expected a full 4×5 sheet" +
                    (expectedWidth > 0 ? $" near {expectedWidth}×{expectedHeight}px" : ""));
            Debug.WriteLine($"Monster sheet {number}: {copiedLength:N0} bytes, " +
                $"{bitmap.Width}×{bitmap.Height}px, SHA-256 matched source.");
            return (bitmap.Width, bitmap.Height);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Sheet {number} looks incomplete: {ex.Message}", ex);
        }
    }

    private async Task OpenCropperAsync()
    {
        if (SheetPaths().Count != 5) throw new InvalidOperationException("Import five sheets first.");
        EnsureSheetOrder();
        var sources = _state.SheetOrder.Select((imported, index) =>
        {
            string path = ImportedSheetPath(imported);
            return new GridCuttingSource($"sheet_{index + 1:00}",
                () => Task.FromResult<Stream>(File.OpenRead(path)), path);
        }).ToList();
        var options = new GridCuttingOptions
        {
            Title = "Monster level sheets",
            InitialPreset = new GridCutPreset { Name = "Monster sheets",
                Columns = 4, Rows = 5 },
            SelectAllInitially = true,
            InitialSources = sources,
            AutoCropInitialSourcesExpectedCells = 20,
            RequireExactAutoCellCount = true,
            StayOnFailedCrop = true,
            AllowSourceDeletion = false,
            ShowQueueSummary = false,
            CloseAfterLastSource = true,
            ShowSuccessAlert = false,
            OutputAsync = async output =>
            {
                int sheet = int.Parse(output.Source.Name[6..]);
                if (output.Panels.Count != 20 || output.Panels.Any(panel =>
                    panel.Row is < 0 or > 4 || panel.Column is < 0 or > 3) ||
                    output.Panels.Select(panel => panel.Row * 4 + panel.Column).Distinct().Count() != 20)
                    throw new InvalidOperationException("Each sheet must yield exactly 20 panels in a 4 × 5 grid.");
                Directory.CreateDirectory(PanelsFolder);
                foreach (var panel in output.Panels)
                {
                    int position = panel.Row * 4 + panel.Column + 1;
                    int level = (sheet - 1) * 20 + position;
                    string file = $"level_{level:000}.png";
                    await File.WriteAllBytesAsync(Path.Combine(PanelsFolder, file), panel.Bytes);
                }
                if (!_state.CroppedSheets.Contains(sheet)) _state.CroppedSheets.Add(sheet);
                Save();
                return PanelsFolder;
            }
        };
        await Navigation.PushAsync(new GridCuttingPage(options, _presets));
    }

    private async Task OpenFolderAsync(string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
#if ANDROID
        string zipPath = Path.Combine(WorkRoot, "cropped_panels.zip");
        if (File.Exists(zipPath)) File.Delete(zipPath);
        ZipFile.CreateFromDirectory(folder, zipPath);
        await Share.RequestAsync(new ShareFileRequest { Title = "Share monster panels",
            File = new ShareFile(zipPath) });
#else
        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        await Task.CompletedTask;
#endif
    }
}
