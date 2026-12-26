using SkiaSharp;
using Microsoft.Maui.Graphics.Platform;
using IGraphicsImage = Microsoft.Maui.Graphics.IImage;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class GridCuttingOptions
{
    public string Title { get; init; } = "Grid cutting";
    public string Username { get; init; } = "";
    public int MaximumRows { get; init; } = 30;
    public int MaximumColumns { get; init; } = 30;
    public int MinimumRows { get; init; } = 1;
    public int MinimumColumns { get; init; } = 1;
    public bool SelectAllInitially { get; init; }
    public int AutoCropInitialSourcesExpectedCells { get; init; }
    public bool RequireExactAutoCellCount { get; init; }
    public bool StayOnFailedCrop { get; init; }
    public bool AllowSourceDeletion { get; init; } = true;
    public bool ShowQueueSummary { get; init; } = true;
    public bool ShowSuccessAlert { get; init; } = true;
    public bool CloseAfterLastSource { get; init; }
    public bool ShowSpacingOptions { get; init; }
    public string CropButtonText { get; init; } = "✂️ Crop & Save Selected Panels";
    public View? ExtraFields { get; init; }
    public string ExtraFieldsTitle { get; init; } = "Options";
    public IReadOnlyList<GridCuttingSource> InitialSources { get; init; } = [];
    public IReadOnlyList<GridCutPreset> ImportedPresets { get; init; } = [];
    public GridCutPreset? InitialPreset { get; init; }
    public Func<Task<IReadOnlyList<GridCuttingSource>>> PickSourcesAsync { get; init; } =
        () => Task.FromResult<IReadOnlyList<GridCuttingSource>>([]);
    public Func<Task<IReadOnlyList<GridCuttingSource>>>? PickDeletableSourcesAsync { get; init; }
    public Func<IReadOnlyList<GridCuttingSource>, Task<IReadOnlyList<GridSourceDeleteResult>>>?
        DeleteSourcesAsync { get; init; }
    public IAgentBatchFilePlatform? SourceFolderPlatform { get; init; }
    public Func<Task>? InitializeAsync { get; init; }
    public Func<Task<string?>>? BeforeCropAsync { get; init; }
    public Action<GridCutPreset>? OnPresetSelected { get; init; }
    public Func<GridCutPreset, GridCutPreset>? CustomizeSavedPreset { get; init; }
    public Func<GridCuttingResult, Task<string>> OutputAsync { get; init; } =
        _ => Task.FromResult("");
    public Func<GridCuttingPage, GridCuttingResult, Task>? AfterCropAsync { get; init; }
    public Func<GridCuttingResult, bool>? AllOutputsSaved { get; init; }
}

public class GridCuttingPage : ModeThemedPage
{
    private GridCuttingSource? _source;
    private byte[]? _sourceBytes;
    private IReadOnlyList<GridCuttingSource> _sources = [];
    private int _sourceIndex;
    private bool _initialApplied;
    private bool _initialAutoStarted;
    private bool _presetsLoaded;
    private SKBitmap? _sourceBitmap;
    private int _imagePixelW;
    private int _imagePixelH;
    private byte[]? _gridImageBytes;
    private byte[]? _cleanImageBytes;
    private int _cellW = 100;
    private int _cellH = 100;
    private int _step = 5;
    private bool _hasSavedCellDefault;
    private bool _deleteSources;
    private bool _busy;
    private bool _viewerOpening;
    private bool _pageVisible;
    private bool _settingSize;
    private int _previewVersion;
    private int _gridsCropped;
    private int _panelsSaved;
    private int _autoCropped;
    private int _manualCropped;
    private bool _autoMode;
    private bool _processingAuto;
    private int _expectedCells;
    private IReadOnlyList<IReadOnlyList<SKRectI>>? _autoRects;
    private int _sourcesDeleted;
    private readonly List<string> _failures = [];
    private readonly List<GridCuttingSource> _pendingSourceDeletes = [];
    private readonly List<GridSourceDeleteResult> _sourceDeleteResults = [];
    private readonly List<GridSourceActionResult> _folderActionResults = [];
    private GridSourceFolder? _sourceFolder;
    private GridSourceAfterCrop _folderAction;
    private Label _folderLabel = null!;
    private Entry _widthEntry = null!;
    private Entry _heightEntry = null!;
    private Entry _stepEntry = null!;
    private Switch _deleteSourceSwitch = null!;
    private Button _skipButton = null!;
    private Button _cancelQueueButton = null!;
    private int _margin;
    private int _gutter;
    private int _rows;
    private bool _separateBottomRow = false;
    private int _bottomCols = 4;
    private int _bottomCellH = 100;
    private int _bottomCellW = 100;
    private int[]? _colEdges;
    private int[][]? _rowColEdges;
    private int[]? _rowEdges;
    private int? _bottomTop;
    private int[]? _bottomColEdges;
    private Button _pickButton = null!;
    private Label _imageInfoLabel = null!;
    private Slider _widthSlider = null!;
    private Slider _heightSlider = null!;
    private Label _widthValueLabel = null!;
    private Label _heightValueLabel = null!;
    private GraphicsView _previewImage = null!;
    private GraphicsView _gridPreviewImage = null!;
    private readonly GridCutPreviewDrawable _cellDrawable = new() { CellOnly = true };
    private readonly GridCutPreviewDrawable _gridDrawable = new();
    private IGraphicsImage? _drawingImage;
    private readonly List<IGraphicsImage> _retiredDrawingImages = [];
    private Label _gridPreviewLabel = null!;
    private Label _cropPreviewHint = null!;
    private Label _gridPreviewHint = null!;
    private Label _gridHeaderLabel = null!;
    private Label _previewLabel = null!;
    private Button _cropButton = null!;
    private Label _statusLabel = null!;
    private Picker _presetPicker = null!;
    private List<GridCutPreset> _presets = new();
    private readonly GridCutPresetStore _presetService;
    private readonly string _username;
    private readonly GridCuttingOptions _options;
    private int _cols;
    private bool[,] _selected = new bool[0, 0];
    private Button[,] _selectionButtons = new Button[0, 0];
    private Grid _selectionGrid = null!;
    private Label _descLabel = null!;
    private Picker _colsPicker = null!;
    private Picker _rowsPicker = null!;
    private Entry? _marginField;
    private Entry? _gutterField;
    private Label _selectionHeader = null!;
    private HorizontalStackLayout _selectAllRow = null!;
    private Label _selectionHintLabel = null!;

    public GridCuttingPage(GridCuttingOptions options, GridCutPresetStore presetService)
    {
        _options = options;
        _username = options.Username;
        _presetService = presetService;
        var defaultSize = presetService.GetDefaultGridSize();
        _rows = Math.Clamp(defaultSize.Rows, options.MinimumRows, options.MaximumRows);
        _cols = Math.Clamp(defaultSize.Columns, options.MinimumColumns, options.MaximumColumns);
        _hasSavedCellDefault = Preferences.Default.ContainsKey("grid_cut_default_width") &&
            Preferences.Default.ContainsKey("grid_cut_default_height");
        if (_hasSavedCellDefault)
        {
            _cellW = Math.Clamp(Preferences.Default.Get("grid_cut_default_width", 100), 10, 10000);
            _cellH = Math.Clamp(Preferences.Default.Get("grid_cut_default_height", 100), 10, 10000);
        }
        _step = Math.Clamp(Preferences.Default.Get("grid_cut_step", 5), 1, 1000);
        _deleteSources = options.AllowSourceDeletion &&
            Preferences.Default.Get("grid_cut_delete_sources", false);
        _folderAction = Enum.TryParse<GridSourceAfterCrop>(Preferences.Default.Get("grid_cut_folder_action", "MoveToCropped"), out var action)
            ? action : GridSourceAfterCrop.MoveToCropped;
        Title = options.Title;

        BuildUI();
    }

    private GridGeometry BuildGeometry()
    {
        var g = new GridGeometry
        {
            Cols = _cols, Rows = _rows, CellW = _cellW, CellH = _cellH,
            Margin = _margin, Gutter = _gutter,
            SeparateBottom = _separateBottomRow, BottomCols = _bottomCols,
            BottomCellW = _bottomCellW, BottomCellH = _bottomCellH
        };
        if (_colEdges != null) g.ColEdges = (int[])_colEdges.Clone();
        if (_rowColEdges != null) g.RowColEdges = _rowColEdges.Select(edges => (int[])edges.Clone()).ToArray();
        if (_rowEdges != null) g.RowEdges = (int[])_rowEdges.Clone();
        if (_bottomTop != null) g.BottomTop = _bottomTop.Value;
        if (_bottomColEdges != null) g.BottomColEdges = (int[])_bottomColEdges.Clone();
        if (_sourceBitmap != null)
            g.EnsureEdges(_sourceBitmap.Width, _sourceBitmap.Height);
        return g;
    }

    private void ResetEdges()
    {
        _colEdges = null;
        _rowColEdges = null;
        _rowEdges = null;
        _bottomTop = null;
        _bottomColEdges = null;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _pageVisible = true;
        _viewerOpening = false;
        try
        {
            if (!_presetsLoaded)
            {
                await LoadPresetsAsync();
                _presetsLoaded = true;
            }
            if (!_initialApplied && _options.InitialPreset is { } initial)
            {
                if (initial.Columns >= _options.MinimumColumns) _colsPicker.SelectedItem = initial.Columns.ToString();
                if (initial.Rows >= _options.MinimumRows) _rowsPicker.SelectedItem = initial.Rows.ToString();
                if (initial.W > 0) _cellW = initial.W;
                if (initial.H > 0) _cellH = initial.H;
                _margin = initial.Margin;
                _gutter = initial.Gutter;
                if (_marginField != null) _marginField.Text = _margin.ToString();
                if (_gutterField != null) _gutterField.Text = _gutter.ToString();
            }
            _initialApplied = true;
            if (_options.InitializeAsync != null) await _options.InitializeAsync();
            if (_options.SourceFolderPlatform != null)
            {
                try { _sourceFolder = await _options.SourceFolderPlatform.GetGridSourceFolderAsync(); }
                catch (GridSourceFolderAccessException) { _sourceFolder = null; }
                UpdateFolderLabel();
            }
            if (_source == null && _options.InitialSources.Count > 0)
            {
                _sources = _options.InitialSources;
                await LoadSourceAsync(0);
            }
            if (!_initialAutoStarted && _options.AutoCropInitialSourcesExpectedCells > 0 &&
                _source != null)
            {
                _initialAutoStarted = true;
                _autoMode = true;
                _expectedCells = _options.AutoCropInitialSourcesExpectedCells;
                await ProcessAutoCurrentAsync();
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = ex.Message;
            _statusLabel.IsVisible = true;
            _statusLabel.ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText,
                ThemeKey.PageText1, classifyPageText: true);
            await MediaDialogs.NoticeAsync(this, "Cannot load grid cutter", ex.Message);
        }
    }

    private void BuildUI()
    {
        var stack = new VerticalStackLayout { Padding = 20, Spacing = 16 };
        if (_options.ExtraFields != null)
            stack.Children.Add(BuildSectionCard(_options.ExtraFieldsTitle, _options.ExtraFields));
        stack.Children.Add((new Label { Text = _options.Title, FontSize = 22, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        _descLabel = (new Label
        {
            Text = $"Pick a {_cols}×{_rows} grid image. Set cell size with the sliders, then tap the grid preview to fine-tune each line. Tap Crop to save selected panels.",
            FontSize = 14,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true);
        stack.Children.Add(_descLabel);
        stack.Children.Add(BuildGridSizeRow());
        if (_options.ShowSpacingOptions)
            stack.Children.Add(BuildSpacingRow());
        var autoOptions = MediaDialogs.Button("Auto-crop magenta grids · options",
            ThemeKey.InfoButtonBackground);
        autoOptions.Clicked += async (_, _) => await ShowAutoCropOptionsAsync();
        stack.Children.Add(autoOptions);
        stack.Children.Add(BuildSectionCard("Step 1 — Pick the grid image", BuildStep1Content()));
        stack.Children.Add(BuildSectionCard("Step 2 — Set cell size", BuildStep2Content()));
        stack.Children.Add(BuildSectionCard("Step 3 — Preview & Crop", BuildStep3Content()));
        _statusLabel = (new Label { Text = "", FontSize = 13, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1, classifyPageText: true);
        stack.Children.Add(_statusLabel);
        Content = new ScrollView { Content = stack };
    }

    private static Frame BuildSectionCard(string title, View content)
    {
        var inner = new VerticalStackLayout { Spacing = 10 };
        inner.Children.Add((new Label { Text = title, FontSize = 15, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText1, classifyPageText: true));
        inner.Children.Add(content);
        return (new Frame { Padding = 16, CornerRadius = 12, HasShadow = true, Content = inner }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    }

    private View BuildGridSizeRow()
    {
        _colsPicker = new Picker
        {
            WidthRequest = 70
        };
        _colsPicker.ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.CardText2)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        foreach (int value in Enumerable.Range(_options.MinimumColumns,
            Math.Max(1, _options.MaximumColumns - _options.MinimumColumns + 1)))
            _colsPicker.Items.Add(value.ToString());
        _colsPicker.SelectedItem = _cols.ToString();

        _rowsPicker = new Picker
        {
            WidthRequest = 70
        };
        _rowsPicker.ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.CardText2)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        foreach (int value in Enumerable.Range(_options.MinimumRows,
            Math.Max(1, _options.MaximumRows - _options.MinimumRows + 1)))
            _rowsPicker.Items.Add(value.ToString());
        _rowsPicker.SelectedItem = _rows.ToString();

        _colsPicker.SelectedIndexChanged += (_, _) =>
        {
            ResetEdges();
            if (_colsPicker.SelectedItem is not string s) return;
            if (!int.TryParse(s, out int v)) return;
            _cols = v;
            RebuildSelectionGrid();
            if (_sourceBitmap != null) RequestPreview();
            _descLabel.Text = $"Pick a {_cols}×{_rows} grid image. Set cell size with the sliders, then tap the grid preview to fine-tune each line. Tap Crop to save selected panels.";
        };
        _rowsPicker.SelectedIndexChanged += (_, _) =>
        {
            ResetEdges();
            if (_rowsPicker.SelectedItem is not string s) return;
            if (!int.TryParse(s, out int v)) return;
            _rows = v;
            RebuildSelectionGrid();
            if (_sourceBitmap != null) RequestPreview();
            _descLabel.Text = $"Pick a {_cols}×{_rows} grid image. Set cell size with the sliders, then tap the grid preview to fine-tune each line. Tap Crop to save selected panels.";
        };

        var columns = new HorizontalStackLayout { Spacing = 6, Margin = new Thickness(0, 0, 8, 0),
            Children =
            {
                (new Label { Text = "Cols:", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1),
                _colsPicker
            } };
        var rows = new HorizontalStackLayout { Spacing = 6, Margin = new Thickness(0, 0, 8, 0),
            Children =
            {
                (new Label { Text = "Rows:", VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1),
                _rowsPicker
            } };
        var saveDefault = (new Button { Text = "Set as default", MinimumHeightRequest = 40,
            FontSize = 12 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        var feedback = (new Label { IsVisible = false, FontSize = 12 })
            .ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1);
        saveDefault.Clicked += async (_, _) =>
        {
            _presetService.SetDefaultGridSize(_cols, _rows);
            string message = $"Default saved: {_cols} columns × {_rows} rows";
            feedback.Text = message;
            feedback.IsVisible = true;
            await Task.Delay(1800);
            if (feedback.Text == message) feedback.IsVisible = false;
        };
        return new VerticalStackLayout { Spacing = 4, Children =
        {
            new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
                Children = { columns, rows, saveDefault } },
            feedback
        } };
    }

    private View BuildSpacingRow()
    {
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        Entry Field(string title, int initial, Action<int> update)
        {
            var group = new HorizontalStackLayout { Spacing = 5, Margin = new Thickness(0, 0, 12, 0) };
            group.Children.Add((new Label { Text = title, VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
            var field = (new Entry { Text = initial.ToString(), Keyboard = Keyboard.Numeric, WidthRequest = 76 })
                .ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
                .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
            field.TextChanged += (_, _) =>
            {
                if (!int.TryParse((field.Text ?? "").ReplaceLineEndings("\n"), out int value) ||
                    value is < 0 or > 10000) return;
                update(value);
                ResetEdges();
                if (_sourceBitmap != null) RequestPreview();
            };
            group.Children.Add(field);
            row.Children.Add(group);
            return field;
        }
        _marginField = Field("Outer margin (px)", _margin, value => _margin = value);
        _gutterField = Field("Gutter (px)", _gutter, value => _gutter = value);
        return row;
    }

    private View BuildStep1Content()
    {
        var v = new VerticalStackLayout { Spacing = 8 };
        _pickButton = (new Button { Text = "Load grids", CornerRadius = 8, FontSize = 14, HeightRequest = 44 }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pickButton.Clicked += async (_, _) => await PickImageAsync();
        v.Children.Add(_pickButton);
        _imageInfoLabel = (new Label { Text = "No image selected.", FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        v.Children.Add(_imageInfoLabel);
        if (_options.SourceFolderPlatform != null)
        {
            var choose = (new Button { Text = "Choose / change source folder" })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
            choose.Clicked += async (_, _) => await ChooseSourceFolderAsync();
            var load = (new Button { Text = "Load from folder" })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            load.Clicked += async (_, _) => await LoadFromFolderAsync();
            v.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { choose, load } });
            _folderLabel = (new Label { Text = "No source folder chosen.", LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
            v.Children.Add(_folderLabel);
            v.Children.Add((new Label { Text = "After cropping a folder image" })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
            var actionPicker = MediaDialogs.StylePicker(new Picker { Title = "After cropping" });
            actionPicker.Items.Add("Move to cropped subfolder");
            actionPicker.Items.Add("Delete");
            actionPicker.Items.Add("Keep");
            actionPicker.SelectedIndex = _folderAction switch
            {
                GridSourceAfterCrop.Delete => 1, GridSourceAfterCrop.Keep => 2, _ => 0
            };
            actionPicker.SelectedIndexChanged += (_, _) =>
            {
                _folderAction = actionPicker.SelectedIndex switch
                {
                    1 => GridSourceAfterCrop.Delete, 2 => GridSourceAfterCrop.Keep,
                    _ => GridSourceAfterCrop.MoveToCropped
                };
                Preferences.Default.Set("grid_cut_folder_action", _folderAction.ToString());
            };
            v.Children.Add(actionPicker);
        }
        _deleteSourceSwitch = new Switch { IsToggled = _deleteSources,
            IsEnabled = _options.AllowSourceDeletion };
        _deleteSourceSwitch.Toggled += async (_, _) =>
        {
            if (!_options.AllowSourceDeletion) return;
            _deleteSources = _deleteSourceSwitch.IsToggled;
            Preferences.Default.Set("grid_cut_delete_sources", _deleteSources);
            if (_deleteSources && _options.PickDeletableSourcesAsync != null &&
                _source != null && _source.ContentUri == null && _gridsCropped == 0)
            {
                _imageInfoLabel.Text = "Choose the grids again so Android can request deletion after cropping.";
                await PickImageAsync();
            }
        };
        v.Children.Add(new HorizontalStackLayout { Spacing = 8,
            IsVisible = _options.AllowSourceDeletion, Children =
        {
            _deleteSourceSwitch,
            (new Label { Text = "Delete each source image after its panels are saved", VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
        }});
        _skipButton = (new Button { Text = "Skip grid" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        _skipButton.Clicked += async (_, _) => await SkipGridAsync();
        _cancelQueueButton = (new Button { Text = "Cancel queue" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        _cancelQueueButton.Clicked += async (_, _) => await FinishQueueAsync(true);
        v.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { _skipButton, _cancelQueueButton } });
        return v;
    }

    private View BuildStep2Content()
    {
        var v = new VerticalStackLayout { Spacing = 10 };
        var wRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(60)),
                new ColumnDefinition(new GridLength(38)),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(38)),
                new ColumnDefinition(new GridLength(60))
            },
            ColumnSpacing = 8
        };
        wRow.Add((new Label { Text = "Width", FontSize = 13, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true), 0, 0);
        var widthMinusBtn = (new Button
        {
            Text = "−",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 36,
            WidthRequest = 36,
            CornerRadius = 6,
            Padding = 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        widthMinusBtn.Clicked += (_, _) =>
        {
            _widthSlider.Value = Math.Max(
                _widthSlider.Minimum,
                _widthSlider.Value - ReadStep());
        };
        wRow.Add(widthMinusBtn, 1, 0);
        _widthSlider = new Slider { Minimum = 10, Maximum = 1000, Value = 100, IsEnabled = false };
        _widthSlider.ValueChanged += OnSliderChanged;
        wRow.Add(_widthSlider, 2, 0);
        var widthPlusBtn = (new Button
        {
            Text = "+",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 36,
            WidthRequest = 36,
            CornerRadius = 6,
            Padding = 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        widthPlusBtn.Clicked += (_, _) =>
        {
            _widthSlider.Value = Math.Min(
                _widthSlider.Maximum,
                _widthSlider.Value + ReadStep());
        };
        wRow.Add(widthPlusBtn, 3, 0);
        _widthValueLabel = (new Label { Text = $"{_cellW} px", FontSize = 12, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText3, classifyPageText: true);
        wRow.Add(_widthValueLabel, 4, 0);
        v.Children.Add(wRow);
        var hRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(60)),
                new ColumnDefinition(new GridLength(38)),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(38)),
                new ColumnDefinition(new GridLength(60))
            },
            ColumnSpacing = 8
        };
        hRow.Add((new Label { Text = "Height", FontSize = 13, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true), 0, 0);
        var heightMinusBtn = (new Button
        {
            Text = "−",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 36,
            WidthRequest = 36,
            CornerRadius = 6,
            Padding = 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        heightMinusBtn.Clicked += (_, _) =>
        {
            _heightSlider.Value = Math.Max(
                _heightSlider.Minimum,
                _heightSlider.Value - ReadStep());
        };
        hRow.Add(heightMinusBtn, 1, 0);
        _heightSlider = new Slider { Minimum = 10, Maximum = 1000, Value = 100, IsEnabled = false };
        _heightSlider.ValueChanged += OnSliderChanged;
        hRow.Add(_heightSlider, 2, 0);
        var heightPlusBtn = (new Button
        {
            Text = "+",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            HeightRequest = 36,
            WidthRequest = 36,
            CornerRadius = 6,
            Padding = 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        heightPlusBtn.Clicked += (_, _) =>
        {
            _heightSlider.Value = Math.Min(
                _heightSlider.Maximum,
                _heightSlider.Value + ReadStep());
        };
        hRow.Add(heightPlusBtn, 3, 0);
        _heightValueLabel = (new Label { Text = $"{_cellH} px", FontSize = 12, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText3, classifyPageText: true);
        hRow.Add(_heightValueLabel, 4, 0);
        v.Children.Add(hRow);

        Entry SizeEntry(string text, Action<int> apply)
        {
            var entry = (new Entry { Text = text, Keyboard = Keyboard.Numeric, WidthRequest = 84 })
                .ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
                .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
            entry.Completed += (_, _) =>
            {
                if (int.TryParse((entry.Text ?? "").ReplaceLineEndings("\n"), out int value) &&
                    value is >= 1 and <= 10000) apply(value);
                else entry.Text = text;
            };
            return entry;
        }
        _widthEntry = SizeEntry(_cellW.ToString(), value => SetCellSize(value, _cellH));
        _heightEntry = SizeEntry(_cellH.ToString(), value => SetCellSize(_cellW, value));
        _stepEntry = SizeEntry(_step.ToString(), value =>
        {
            _step = value;
            Preferences.Default.Set("grid_cut_step", value);
        });
        var sizeFields = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        sizeFields.Children.Add((new Label { Text = "Width px" }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        sizeFields.Children.Add(_widthEntry);
        sizeFields.Children.Add((new Label { Text = "Height px" }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        sizeFields.Children.Add(_heightEntry);
        sizeFields.Children.Add((new Label { Text = "Step px" }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        sizeFields.Children.Add(_stepEntry);
        var saveDefault = (new Button { Text = "Save as default" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        saveDefault.Clicked += (_, _) =>
        {
            if (!int.TryParse((_widthEntry.Text ?? "").ReplaceLineEndings("\n"), out int width) ||
                !int.TryParse((_heightEntry.Text ?? "").ReplaceLineEndings("\n"), out int height) ||
                width is < 1 or > 10000 || height is < 1 or > 10000) return;
            SetCellSize(width, height);
            ReadStep();
            Preferences.Default.Set("grid_cut_default_width", _cellW);
            Preferences.Default.Set("grid_cut_default_height", _cellH);
            _hasSavedCellDefault = true;
            _statusLabel.Text = $"Default cell size saved: {_cellW} × {_cellH} px.";
            _statusLabel.IsVisible = true;
        };
        sizeFields.Children.Add(saveDefault);
        v.Children.Add(sizeFields);

        // Preset row
        var presetRow = new HorizontalStackLayout { Spacing = 8 };

        _presetPicker = (new Picker
        {
            Title = "No presets saved",
            HorizontalOptions = LayoutOptions.FillAndExpand
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.CardText2);
        _presetPicker.SelectedIndexChanged += (_, _) =>
        {
            ResetEdges();
            if (_presetPicker.SelectedIndex < 0 ||
                _presetPicker.SelectedIndex >= _presets.Count) return;
            var p = _presets[_presetPicker.SelectedIndex];
            // Apply preset values to sliders (clamp to current max)
            if (p.Columns >= _options.MinimumColumns) _colsPicker.SelectedItem = p.Columns.ToString();
            if (p.Rows >= _options.MinimumRows) _rowsPicker.SelectedItem = p.Rows.ToString();
            int width = p.W > 0 ? p.W : _sourceBitmap == null ? _cellW :
                Math.Max(1, (_sourceBitmap.Width - 2 * p.Margin - (Math.Max(1, p.Columns) - 1) * p.Gutter) / Math.Max(1, p.Columns));
            int height = p.H > 0 ? p.H : _sourceBitmap == null ? _cellH :
                Math.Max(1, (_sourceBitmap.Height - 2 * p.Margin - (Math.Max(1, p.Rows) - 1) * p.Gutter) / Math.Max(1, p.Rows));
            SetCellSize(width, height);
            // If image not yet picked, just store the values for later
            _cellW = width;
            _cellH = height;
            _margin = p.Margin;
            _gutter = p.Gutter;
            if (_marginField != null) _marginField.Text = _margin.ToString();
            if (_gutterField != null) _gutterField.Text = _gutter.ToString();
            _widthValueLabel.Text = $"{_cellW} px";
            _heightValueLabel.Text = $"{_cellH} px";
            _options.OnPresetSelected?.Invoke(p);
            RequestPreview();
        };
        presetRow.Children.Add(_presetPicker);

        var savePresetBtn = (new Button
        {
            Text = " Save Preset",
            CornerRadius = 8,
            FontSize = 12,
            HeightRequest = 38,
            Padding = new Thickness(10, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        savePresetBtn.Clicked += async (_, _) =>
        {
            string? name = await MediaDialogs.TextAsync(this,
                $"Save preset for {_cellW} × {_cellH}", "");
            if (string.IsNullOrWhiteSpace(name)) return;

            var saved = new GridCutPreset
            {
                Name = name.Trim(), W = _cellW, H = _cellH, Rows = _rows, Columns = _cols,
                Margin = _margin, Gutter = _gutter
            };
            await _presetService.UpsertPresetAsync(_username,
                _options.CustomizeSavedPreset?.Invoke(saved) ?? saved);
            await LoadPresetsAsync();
        };
        presetRow.Children.Add(savePresetBtn);

        var deletePresetBtn = (new Button
        {
            Text = "✕",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 38,
            WidthRequest = 38,
            Padding = 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ErrorText);
        deletePresetBtn.Clicked += async (_, _) =>
        {
            if (_presetPicker.SelectedIndex < 0 ||
                _presetPicker.SelectedIndex >= _presets.Count)
            {
                await MediaDialogs.NoticeAsync(this, "No preset selected",
                    "Select a preset from the list first.");
                return;
            }
            var p = _presets[_presetPicker.SelectedIndex];
            bool confirm = await MediaDialogs.ConfirmAsync(this, "Delete Preset",
                $"Delete '{p.Name}'?", "Delete");
            if (!confirm) return;
            await _presetService.DeletePresetAsync(_username, p.Id);
            await LoadPresetsAsync();
        };
        presetRow.Children.Add(deletePresetBtn);

        v.Children.Add(presetRow);

        v.Children.Add((new Label { Text = "Sliders activate after an image is picked.", FontSize = 11, FontAttributes = FontAttributes.Italic }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true));
        return v;
    }

    private View BuildStep3Content()
    {
        var v = new VerticalStackLayout { Spacing = 14 };

        var cellCol = new VerticalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.Center
        };
        cellCol.Children.Add((new Label
        {
            Text = "Cell preview (top-left panel):",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        _previewLabel = (new Label
        {
            Text = "Pick an image and adjust sliders to see the crop preview.",
            FontSize = 12,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        cellCol.Children.Add(_previewLabel);
        _previewImage = new GraphicsView
        {
            HeightRequest = 260,
            Drawable = _cellDrawable,
            IsVisible = false,
            HorizontalOptions = LayoutOptions.Fill
        };
        _previewImage.SizeChanged += (_, _) =>
        {
            if (_previewImage.Width <= 0 || _previewImage.Height <= 0) return;
            _cellDrawable.Viewport = new Microsoft.Maui.Graphics.RectF(0, 0,
                (float)_previewImage.Width, (float)_previewImage.Height);
            _previewImage.Invalidate();
        };
        var cropTap = new TapGestureRecognizer();
        cropTap.Tapped += async (_, _) =>
        {
            if (_busy || _viewerOpening || _sourceBitmap == null || !_previewImage.IsVisible) return;
            _viewerOpening = true;
            try
            {
                var cell = BuildGeometry().MainCellRect(0, 0, _sourceBitmap.Width, _sourceBitmap.Height);
                if (cell.Width <= 0 || cell.Height <= 0)
                {
                    _viewerOpening = false;
                    return;
                }
                using var cropped = new SKBitmap(cell.Width, cell.Height);
                using (var canvas = new SKCanvas(cropped))
                    canvas.DrawBitmap(_sourceBitmap, cell,
                        new SKRect(0, 0, cell.Width, cell.Height));
                using var image = SKImage.FromBitmap(cropped);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                var bytes = data.ToArray();
                await Navigation.PushAsync(new FullScreenImagePage(
                    ImageSource.FromStream(() => new MemoryStream(bytes))));
            }
            catch (Exception ex) { _viewerOpening = false; await MediaDialogs.NoticeAsync(this, "Cannot open preview", ex.Message); }
        };
        _previewImage.GestureRecognizers.Add(cropTap);
        cellCol.Children.Add(_previewImage);
        _cropPreviewHint = (new Label
        {
            Text = "Tap to fullscreen",
            FontSize = 11,
            FontAttributes = FontAttributes.Italic,
            HorizontalOptions = LayoutOptions.Center,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true);
        cellCol.Children.Add(_cropPreviewHint);
        v.Children.Add(cellCol);

        // ── GRID PREVIEW (full width, as before) ──────────────────────
        _gridHeaderLabel = (new Label
        {
            Text = "Grid preview (full image with numbered cells):",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true);
        v.Children.Add(_gridHeaderLabel);

        _gridPreviewLabel = (new Label
        {
            Text = "",
            FontSize = 12,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        v.Children.Add(_gridPreviewLabel);

        _gridPreviewImage = new GraphicsView
        {
            HeightRequest = 760,
            Drawable = _gridDrawable,
            IsVisible = false,
            HorizontalOptions = LayoutOptions.Fill
        };
        _gridPreviewImage.SizeChanged += (_, _) =>
        {
            if (_gridPreviewImage.Width <= 0 || _gridPreviewImage.Height <= 0) return;
            _gridDrawable.Viewport = new Microsoft.Maui.Graphics.RectF(0, 0,
                (float)_gridPreviewImage.Width, (float)_gridPreviewImage.Height);
            _gridPreviewImage.Invalidate();
        };
        var gridTap = new TapGestureRecognizer();
        gridTap.Tapped += async (_, _) =>
        {
            if (_busy || _viewerOpening || _drawingImage == null || !_gridPreviewImage.IsVisible) return;
            _viewerOpening = true;
            int sourceIndex = _sourceIndex;
            try { await Navigation.PushAsync(new FullScreenImagePage(
                _cleanImageBytes ?? _gridImageBytes ?? Array.Empty<byte>(),
                _selected,
                _imagePixelW,
                _imagePixelH,
                BuildGeometry(),
                updatedSelection =>
                {
                    if (sourceIndex != _sourceIndex || updatedSelection.GetLength(0) != _selected.GetLength(0) ||
                        updatedSelection.GetLength(1) != _selected.GetLength(1)) return;
                    for (int r = 0; r < _selected.GetLength(0); r++)
                        for (int c = 0; c < _selected.GetLength(1); c++)
                            _selected[r, c] = updatedSelection[r, c];
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        for (int r = 0; r < _selected.GetLength(0); r++)
                            for (int c = 0; c < _selected.GetLength(1); c++)
                                if (_selectionButtons[r, c] != null)
                                    ApplyButtonStyle(_selectionButtons[r, c], _selected[r, c]);
                        UpdateSelectionHint();
                    });
                },
                geo =>
                {
                    if (sourceIndex != _sourceIndex) return;
                    _colEdges = geo.ColEdges;
                    _rowColEdges = geo.RowColEdges;
                    _rowEdges = geo.RowEdges;
                    _bottomTop = geo.SeparateBottom ? geo.BottomTop : null;
                    _bottomColEdges = geo.SeparateBottom ? geo.BottomColEdges : null;
                    MainThread.BeginInvokeOnMainThread(RequestPreview);
                })); }
            catch (Exception ex) { _viewerOpening = false; await MediaDialogs.NoticeAsync(this, "Cannot open preview", ex.Message); }
        };
        _gridPreviewImage.GestureRecognizers.Add(gridTap);
        v.Children.Add(_gridPreviewImage);
        _gridPreviewHint = (new Label
        {
            Text = "Tap to fullscreen",
            FontSize = 11,
            FontAttributes = FontAttributes.Italic,
            HorizontalOptions = LayoutOptions.Center,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true);
        v.Children.Add(_gridPreviewHint);

        // ── SELECTION GRID ────────────────────────────────────────────
        _selectionHeader = (new Label
        {
            Text = "Select panels to crop:",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true);
        v.Children.Add(_selectionHeader);

        _selectionGrid = new Grid { ColumnSpacing = 4, RowSpacing = 4, IsVisible = false };
        RebuildSelectionGrid();
        v.Children.Add(_selectionGrid);

        _selectAllRow = new HorizontalStackLayout { Spacing = 8, IsVisible = false };

        var selectAllBtn = (new Button
        {
            Text = "Select All",
            CornerRadius = 8,
            FontSize = 12,
            HeightRequest = 36,
            Padding = new Thickness(12, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        selectAllBtn.Clicked += (_, _) =>
        {
            for (int r = 0; r < _selected.GetLength(0); r++)
                for (int c = 0; c < _selected.GetLength(1); c++)
                {
                    if (_selectionButtons[r, c] == null) continue;
                    _selected[r, c] = true;
                    ApplyButtonStyle(_selectionButtons[r, c], true);
                }
            UpdateSelectionHint();
        };
        _selectAllRow.Children.Add(selectAllBtn);

        var deselectAllBtn = (new Button
        {
            Text = "Clear",
            CornerRadius = 8,
            FontSize = 12,
            HeightRequest = 36,
            Padding = new Thickness(12, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        deselectAllBtn.Clicked += (_, _) =>
        {
            for (int r = 0; r < _selected.GetLength(0); r++)
                for (int c = 0; c < _selected.GetLength(1); c++)
                {
                    if (_selectionButtons[r, c] == null) continue;
                    _selected[r, c] = false;
                    ApplyButtonStyle(_selectionButtons[r, c], false);
                }
            UpdateSelectionHint();
        };
        _selectAllRow.Children.Add(deselectAllBtn);
        v.Children.Add(_selectAllRow);

        _selectionHintLabel = (new Label
        {
            Text = "No panels selected.",
            FontSize = 12,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true);
        v.Children.Add(_selectionHintLabel);

        _cropButton = (new Button
        {
            Text = "✂️ Crop & Save Selected Panels",
            CornerRadius = 8,
            FontSize = 14,
            HeightRequest = 44,
            FontAttributes = FontAttributes.Bold,
            IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _cropButton.Text = _options.CropButtonText;
        _cropButton.Clicked += async (_, _) => await CropAndSaveAsync();
        v.Children.Add(_cropButton);

        return v;
    }

    private void RebuildSelectionGrid()
    {
        var g = BuildGeometry();
        int mainRows = g.MainRows;
        int totalRows = g.SeparateBottom ? mainRows + 1 : mainRows;

        _selected = new bool[totalRows, Math.Max(_cols, _bottomCols)];
        _selectionButtons = new Button[totalRows, Math.Max(_cols, _bottomCols)];

        _selectionGrid.Children.Clear();
        _selectionGrid.RowDefinitions.Clear();
        _selectionGrid.ColumnDefinitions.Clear();

        int gridCols = _separateBottomRow ? Math.Max(_cols, _bottomCols) : _cols;
        for (int c = 0; c < gridCols; c++)
            _selectionGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (int r = 0; r < totalRows; r++)
            _selectionGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (int r = 0; r < mainRows; r++)
        {
            for (int c = 0; c < _cols; c++)
            {
                int panelNumber = r * _cols + c + 1;
                int capturedR = r, capturedC = c;
                var btn = (new Button
                {
                    Text = panelNumber.ToString(),
                    FontSize = 16,
                    FontAttributes = FontAttributes.Bold,
                    HeightRequest = 64,
                    CornerRadius = 8,
                    Padding = 0,
                    HorizontalOptions = LayoutOptions.Fill
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
                _selected[r, c] = _options.SelectAllInitially;
                ApplyButtonStyle(btn, _selected[r, c]);
                btn.Clicked += (_, _) =>
                {
                    _selected[capturedR, capturedC] = !_selected[capturedR, capturedC];
                    ApplyButtonStyle(btn, _selected[capturedR, capturedC]);
                    UpdateSelectionHint();
                };
                _selectionButtons[r, c] = btn;
                _selectionGrid.Add(btn, c, r);
            }
        }

        if (_separateBottomRow)
        {
            int stripOffset = mainRows * _cols;
            for (int c = 0; c < _bottomCols; c++)
            {
                int panelNumber = stripOffset + c + 1;
                int capturedC = c;
                var btn = (new Button
                {
                    Text = $"B{panelNumber}",
                    FontSize = 14, FontAttributes = FontAttributes.Bold,
                    HeightRequest = 64, CornerRadius = 8, Padding = 0,
                    HorizontalOptions = LayoutOptions.Fill
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
                btn.Clicked += (_, _) =>
                {
                    _selected[mainRows, capturedC] = !_selected[mainRows, capturedC];
                    ApplyButtonStyle(btn, _selected[mainRows, capturedC]);
                    UpdateSelectionHint();
                };
                _selectionButtons[mainRows, c] = btn;
                _selectionGrid.Add(btn, c, mainRows);
            }
        }

        UpdateSelectionHint();
    }

    private async Task PickImageAsync()
    {
        if (_busy || _viewerOpening) return;
        if (_pendingSourceDeletes.Count > 0 || _source?.SourceFolderId != null)
        {
            await MediaDialogs.NoticeAsync(this, "Finish this queue",
                "Finish or cancel the current queue before loading new grids, so saved sources can be processed together.");
            return;
        }
        if (!await ConfigureAutoCropAsync()) return;
        _busy = true;
        try
        {
            var sources = _deleteSources && _options.PickDeletableSourcesAsync != null
                ? await _options.PickDeletableSourcesAsync()
                : await _options.PickSourcesAsync();
            if (sources.Count == 0) return;
            _gridsCropped = _panelsSaved = _sourcesDeleted = _autoCropped = _manualCropped = 0;
            _failures.Clear();
            _pendingSourceDeletes.Clear();
            _sourceDeleteResults.Clear();
            _folderActionResults.Clear();
            _sources = sources;
            await LoadSourceAsync(0);
        }
        catch (Exception ex) { await MediaDialogs.NoticeAsync(this, "Error", $"Failed to open image: {ex.Message}"); }
        finally { _busy = false; RequestPreview(); }
        if (_autoMode && _source != null && _sources.Count > 0)
            await ProcessAutoCurrentAsync();
    }

    private void UpdateFolderLabel()
    {
        if (_folderLabel != null)
            _folderLabel.Text = _sourceFolder == null ? "No source folder chosen." :
                $"Source folder: {_sourceFolder.Name}";
    }

    private async Task ChooseSourceFolderAsync()
    {
        if (_busy || _options.SourceFolderPlatform == null) return;
        try
        {
            var folder = await _options.SourceFolderPlatform.ChooseGridSourceFolderAsync();
            if (folder != null) { _sourceFolder = folder; UpdateFolderLabel(); }
        }
        catch (Exception ex) { await MediaDialogs.NoticeAsync(this, "Source folder", ex.Message); }
    }

    private async Task LoadFromFolderAsync()
    {
        if (_busy || _options.SourceFolderPlatform == null) return;
        if (_pendingSourceDeletes.Count > 0 || _source?.SourceFolderId != null)
        {
            await MediaDialogs.NoticeAsync(this, "Finish this queue",
                "Finish or cancel the current queue before loading another folder.");
            return;
        }
        if (!await ConfigureAutoCropAsync()) return;
        _busy = true;
        try
        {
            try { _sourceFolder ??= await _options.SourceFolderPlatform.GetGridSourceFolderAsync(); }
            catch (GridSourceFolderAccessException) { _sourceFolder = null; }
            if (_sourceFolder == null)
                _sourceFolder = await _options.SourceFolderPlatform.ChooseGridSourceFolderAsync();
            if (_sourceFolder == null) return;
            IReadOnlyList<GridCuttingSource> sources;
            try { sources = await _options.SourceFolderPlatform.LoadGridSourceFolderAsync(_sourceFolder); }
            catch (GridSourceFolderAccessException)
            {
                _sourceFolder = null;
                await MediaDialogs.NoticeAsync(this, "Source folder", "Folder access was lost. Choose the folder again.");
                _sourceFolder = await _options.SourceFolderPlatform.ChooseGridSourceFolderAsync();
                if (_sourceFolder == null) return;
                sources = await _options.SourceFolderPlatform.LoadGridSourceFolderAsync(_sourceFolder);
            }
            UpdateFolderLabel();
            if (sources.Count == 0)
            {
                await MediaDialogs.NoticeAsync(this, "Source folder", "No JPG, JPEG, PNG or WEBP images are in this folder.");
                return;
            }
            _gridsCropped = _panelsSaved = _sourcesDeleted = _autoCropped = _manualCropped = 0;
            _failures.Clear(); _pendingSourceDeletes.Clear(); _sourceDeleteResults.Clear(); _folderActionResults.Clear();
            _sources = sources;
            await LoadSourceAsync(0);
            _folderLabel.Text = $"{_sourceFolder.Name}: {sources.Count} images queued, oldest first.";
        }
        catch (Exception ex) { await MediaDialogs.NoticeAsync(this, "Source folder", ex.Message); }
        finally { _busy = false; RequestPreview(); }
        if (_autoMode && _source != null && _sources.Count > 0)
            await ProcessAutoCurrentAsync();
    }

    private async Task<bool> ConfigureAutoCropAsync()
    {
        string mode = MagentaAutoCropPreferences.DefaultAnswer;
        string? choice = mode == MagentaAutoCropPreferences.AlwaysAuto ? "Yes" :
            mode == MagentaAutoCropPreferences.AlwaysManual ||
            !MagentaAutoCropPreferences.AskWhenLoading ? "No" :
            await AskAutoCropChoiceAsync();
        if (choice == null) return false;
        if (choice == "No, and don't ask again")
        {
            MagentaAutoCropPreferences.AskWhenLoading = false;
            MagentaAutoCropPreferences.DefaultAnswer = MagentaAutoCropPreferences.AlwaysManual;
            choice = "No";
        }
        _autoMode = choice == "Yes";
        _autoRects = null;
        if (!_autoMode) return true;
        int last = Math.Clamp(Preferences.Default.Get("grid_cut_magenta_expected_cells", 20), 1, 1000);
        string? answer = await MediaDialogs.TextAsync(this, "How many images per grid?", last.ToString());
        if (answer == null) return false;
        if (!int.TryParse(answer.ReplaceLineEndings("\n"), out int expected) || expected is < 1 or > 1000)
        {
            await MediaDialogs.NoticeAsync(this, "Invalid image count", "Enter a whole number from 1 to 1000.");
            return false;
        }
        _expectedCells = expected;
        Preferences.Default.Set("grid_cut_magenta_expected_cells", expected);
        return true;
    }

    private async Task<string?> AskAutoCropChoiceAsync()
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 9 };
        body.Children.Add(MediaDialogs.Label(MagentaAutoCropPreferences.Explanation,
            ThemeKey.CardText2, 12));
        var copy = MediaDialogs.Button("Copy instruction", ThemeKey.InfoButtonBackground);
        copy.Clicked += async (_, _) => await ClipboardFeedback.CopyAsync(this,
            MagentaAutoCropPreferences.GeneratorInstruction, "Instruction copied.");
        body.Children.Add(copy);
        string group = "magenta-choice-" + Guid.NewGuid().ToString("N");
        var yes = new RadioButton { GroupName = group, IsChecked = true };
        var no = new RadioButton { GroupName = group };
        var never = new RadioButton { GroupName = group };
        void AddChoice(RadioButton radio, string label)
        {
            var text = MediaDialogs.Label(label);
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => radio.IsChecked = true;
            text.GestureRecognizers.Add(tap);
            body.Children.Add(new HorizontalStackLayout { Spacing = 8,
                Children = { radio, text } });
        }
        AddChoice(yes, "Yes");
        AddChoice(no, "No");
        AddChoice(never, "No, and don't ask again");
        var footer = new HorizontalStackLayout { Spacing = 8,
            HorizontalOptions = LayoutOptions.End };
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var proceed = MediaDialogs.Button("Continue", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel);
        footer.Children.Add(proceed);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            completion.TrySetResult(null);
        };
        proceed.Clicked += async (_, _) =>
        {
            string answer = never.IsChecked ? "No, and don't ask again" : no.IsChecked ? "No" : "Yes";
            if (popup != null) await popup.CloseAsync();
            completion.TrySetResult(answer);
        };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Auto-crop using magenta lines?", ThemeKey.CardText1, 18), 620, 560);
        return await completion.Task;
    }

    private async Task ShowAutoCropOptionsAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            completion.TrySetResult();
        };
        popup = ViewportPopup.Show(this, MagentaAutoCropSettingsView.Create(this), close,
            MediaDialogs.Label("Auto-crop magenta grids", ThemeKey.CardText1, 18), 650, 600);
        await completion.Task;
    }

    private async Task ProcessAutoCurrentAsync()
    {
        if (!_autoMode || _processingAuto || _sourceBitmap == null || _source == null) return;
        _processingAuto = true;
        try
        {
            _busy = true;
            SKBitmap bitmap = _sourceBitmap;
            var detected = await Task.Run(() => MagentaGridDetector.Detect(bitmap));
            _busy = false;
            bool useAuto = detected.CellCount == _expectedCells;
            if (!useAuto)
            {
                if (_options.RequireExactAutoCellCount)
                {
                    if (detected.CellCount > 0) PreplaceDetectedLines(detected);
                    RequestPreview();
                    await MediaDialogs.NoticeAsync(this, "Cell count differs",
                        $"Found {detected.CellCount} cells, expected {_expectedCells}. Adjust the pre-placed lines and crop manually. This sheet will not auto-crop with the wrong count.");
                    return;
                }
                string? choice = await MediaDialogs.ChooseAsync(this, "Cell count differs",
                    $"Found {detected.CellCount} cells, expected {_expectedCells}. Use auto anyway or crop manually?",
                    "Use auto anyway", "Crop manually");
                if (choice == null || choice == "Crop manually")
                {
                    if (detected.CellCount > 0) PreplaceDetectedLines(detected);
                    RequestPreview();
                    return;
                }
                useAuto = detected.CellCount > 0;
            }
            if (!useAuto)
            {
                await MediaDialogs.NoticeAsync(this, "No cells found",
                    "No separator lines were found. Use the manual cropper for this image.");
                return;
            }
            _autoRects = detected.Rows;
            await CropAndSaveAsync();
        }
        catch (Exception ex)
        {
            _busy = false;
            _autoRects = null;
            await MediaDialogs.NoticeAsync(this, "Auto-crop unavailable",
                $"{_source?.Name}: {ex.Message}. Crop this image manually.");
        }
        finally { _busy = false; _processingAuto = false; }
    }

    private void PreplaceDetectedLines(MagentaGridDetector.Result detected)
    {
        int rows = detected.Rows.Count;
        int cols = detected.Rows.Max(row => row.Count);
        if (rows < _options.MinimumRows || rows > _options.MaximumRows ||
            cols < _options.MinimumColumns || cols > _options.MaximumColumns) return;
        _colsPicker.SelectedItem = cols.ToString();
        _rowsPicker.SelectedItem = rows.ToString();
        _separateBottomRow = false;
        _cols = cols;
        _rows = rows;
        RebuildSelectionGrid();
        var widths = detected.HorizontalLines.Select(line => line.End - line.Start)
            .Concat(detected.VerticalLines.SelectMany(lines => lines.Select(line => line.End - line.Start)))
            .OrderBy(width => width).ToList();
        _gutter = widths.Count == 0 ? 0 : widths[widths.Count / 2];
        if (_gutterField != null) _gutterField.Text = _gutter.ToString();
        _rowEdges = new int[rows + 1];
        _rowEdges[0] = detected.Rows[0][0].Top;
        for (int row = 1; row < rows; row++)
            _rowEdges[row] = (detected.Rows[row - 1][0].Bottom + detected.Rows[row][0].Top) / 2;
        _rowEdges[rows] = detected.Rows[^1][0].Bottom;
        _rowColEdges = detected.Rows.Select(row =>
        {
            var edges = new int[row.Count + 1];
            edges[0] = row[0].Left;
            for (int col = 1; col < row.Count; col++)
                edges[col] = (row[col - 1].Right + row[col].Left) / 2;
            edges[^1] = row[^1].Right;
            return edges;
        }).ToArray();
        _colEdges = (int[])_rowColEdges[0].Clone();
        if (_colEdges.Length != cols + 1)
            _colEdges = Enumerable.Range(0, cols + 1)
                .Select(col => col * _sourceBitmap!.Width / cols).ToArray();
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
            {
                bool valid = col < detected.Rows[row].Count;
                _selected[row, col] = valid;
                _selectionButtons[row, col].IsEnabled = valid;
                ApplyButtonStyle(_selectionButtons[row, col], valid);
            }
        UpdateSelectionHint();
    }

    private async Task LoadSourceAsync(int index)
    {
        _sourceIndex = index;
        _source = _sources[index];
        await using var stream = await _source.OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        _sourceBytes = memory.ToArray();
        var decoded = SKBitmap.Decode(_sourceBytes) ??
            throw new InvalidOperationException($"Could not decode {_source.Name}.");
        var oldBitmap = _sourceBitmap;
        _sourceBitmap = decoded;
        oldBitmap?.Dispose();
        ResetEdges();
        RebuildSelectionGrid();
        RebuildSelectionGrid();
        using (var cleanImage = SKImage.FromBitmap(_sourceBitmap))
        using (var cleanData = cleanImage.Encode(SKEncodedImageFormat.Png, 100))
            _cleanImageBytes = cleanData.ToArray();
        using (var displayStream = new MemoryStream(_cleanImageBytes))
        {
            var nextImage = PlatformImage.FromStream(displayStream);
            var previousImage = _drawingImage;
            _drawingImage = nextImage;
            _cellDrawable.Image = nextImage;
            _gridDrawable.Image = nextImage;
            if (previousImage != null) _retiredDrawingImages.Add(previousImage);
            _gridDrawable.DrawCompleted = () =>
            {
                foreach (var image in _retiredDrawingImages) image.Dispose();
                _retiredDrawingImages.Clear();
            };
            _previewImage.Invalidate();
            _gridPreviewImage.Invalidate();
        }
        int imgW = _sourceBitmap.Width;
        int imgH = _sourceBitmap.Height;
        if (!_hasSavedCellDefault && index == 0 && _options.InitialPreset is { W: <= 0 } initial && initial.Columns >= 1)
            _cellW = Math.Max(1, (imgW - 2 * initial.Margin - (initial.Columns - 1) * initial.Gutter) / initial.Columns);
        if (!_hasSavedCellDefault && index == 0 && _options.InitialPreset is { H: <= 0 } initialRows && initialRows.Rows >= 1)
            _cellH = Math.Max(1, (imgH - 2 * initialRows.Margin - (initialRows.Rows - 1) * initialRows.Gutter) / initialRows.Rows);
        _imageInfoLabel.Text = $"{_source.Name} — {imgW} × {imgH} px" +
            (_sources.Count > 1 ? $" — image {index + 1} of {_sources.Count}" : "");
        _imageInfoLabel.Text += $" · Grid {index + 1} of {_sources.Count}";
        _widthSlider.Maximum = imgW;
        _heightSlider.Maximum = imgH;
        SetCellSize(Math.Min(_cellW, imgW), Math.Min(_cellH, imgH));
        _widthSlider.IsEnabled = true;
        _heightSlider.IsEnabled = true;
        _skipButton.IsEnabled = true;
        _cancelQueueButton.IsEnabled = true;
        RequestPreview();
    }

    private void OnSliderChanged(object? sender, ValueChangedEventArgs e)
    {
        if (_settingSize) return;
        ResetEdges();
        _cellW = (int)Math.Round(_widthSlider.Value);
        _cellH = (int)Math.Round(_heightSlider.Value);
        _widthValueLabel.Text = $"{_cellW} px";
        _heightValueLabel.Text = $"{_cellH} px";
        _widthEntry.Text = _cellW.ToString();
        _heightEntry.Text = _cellH.ToString();
        RequestPreview();
    }

    private void SetCellSize(int width, int height)
    {
        _settingSize = true;
        try
        {
            _cellW = Math.Clamp(width, 1, 10000);
            _cellH = Math.Clamp(height, 1, 10000);
            if (_sourceBitmap != null)
            {
                _widthSlider.Value = Math.Clamp(_cellW, _widthSlider.Minimum, _widthSlider.Maximum);
                _heightSlider.Value = Math.Clamp(_cellH, _heightSlider.Minimum, _heightSlider.Maximum);
            }
            _widthEntry.Text = _cellW.ToString();
            _heightEntry.Text = _cellH.ToString();
            _widthValueLabel.Text = $"{_cellW} px";
            _heightValueLabel.Text = $"{_cellH} px";
            ResetEdges();
        }
        finally { _settingSize = false; }
        RequestPreview();
    }

    private int ReadStep()
    {
        if (int.TryParse((_stepEntry.Text ?? "").ReplaceLineEndings("\n"), out int value) &&
            value is >= 1 and <= 1000 && value != _step)
        {
            _step = value;
            Preferences.Default.Set("grid_cut_step", value);
        }
        return _step;
    }

    private void RequestPreview()
    {
        int version = ++_previewVersion;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(70), () =>
        {
            if (version != _previewVersion || !_pageVisible || _busy ||
                _viewerOpening || _sourceBitmap == null) return;
            try { UpdatePreview(); }
            catch (Exception ex)
            {
                _statusLabel.Text = "Could not redraw grid: " + ex.Message;
                _statusLabel.IsVisible = true;
            }
        });
    }

    private void UpdatePreview()
    {
        if (_sourceBitmap == null || _drawingImage == null) return;
        int imgW = _sourceBitmap.Width;
        int imgH = _sourceBitmap.Height;
        var geometry = BuildGeometry();
        var cell = geometry.MainCellRect(0, 0, imgW, imgH);
        bool validCell = cell.Width > 0 && cell.Height > 0;

        _imagePixelW = imgW;
        _imagePixelH = imgH;
        _cellDrawable.Geometry = geometry;
        _gridDrawable.Geometry = geometry;
        _previewImage.IsVisible = validCell;
        _gridPreviewImage.IsVisible = true;
        _previewImage.Invalidate();
        _gridPreviewImage.Invalidate();
        _cropPreviewHint.IsVisible = validCell;
        _gridPreviewHint.IsVisible = true;
        _previewLabel.Text = validCell
            ? $"Top-left panel: {cell.Width} × {cell.Height} px"
            : "Cuts are outside the image. Reduce spacing or cell size.";
        _gridPreviewLabel.Text =
            $"Full grid: {imgW}×{imgH} px — {_cols}×{geometry.MainRows} main" +
            (geometry.SeparateBottom ? $" + {_bottomCols} bottom strip" : "");
        _gridPreviewLabel.IsVisible = true;
        _gridHeaderLabel.IsVisible = true;
        _selectionHeader.IsVisible = true;
        _selectionGrid.IsVisible = true;
        _selectAllRow.IsVisible = true;
        _selectionHintLabel.IsVisible = true;
        UpdateSelectionHint();
        _statusLabel.IsVisible = false;
    }
    private async Task CropAndSaveAsync()
    {
        if (_busy || _viewerOpening || _sourceBitmap == null || _source == null || _sourceBytes == null) return;
        _busy = true;
        ++_previewVersion;
        bool advancedToNext = false;

        var autoRects = _autoRects;
        var g = BuildGeometry();
        if (autoRects != null)
        {
            g.Rows = autoRects.Count;
            g.Cols = autoRects.Max(row => row.Count);
            g.SeparateBottom = false;
        }
        int mainRows = g.MainRows;
        int totalRows = g.SeparateBottom ? mainRows + 1 : mainRows;
        int selectedCount = autoRects?.Sum(row => row.Count) ?? 0;
        if (autoRects == null)
            for (int r = 0; r < totalRows; r++)
                for (int c = 0; c < _selected.GetLength(1); c++)
                    if (_selected[r, c]) selectedCount++;
        if (selectedCount == 0)
        {
            await MediaDialogs.NoticeAsync(this, "Nothing to crop", "Select at least one panel first.");
            _autoRects = null;
            _busy = false;
            return;
        }

        string? validationError = null;
        try
        {
            if (_options.BeforeCropAsync != null)
                validationError = await _options.BeforeCropAsync();
        }
        catch (Exception ex) { validationError = ex.Message; }
        if (validationError != null)
        {
            await MediaDialogs.NoticeAsync(this, "Cannot crop", validationError);
            _autoRects = null;
            _busy = false;
            return;
        }

        _cropButton.IsEnabled = false;
        _skipButton.IsEnabled = false;
        _pickButton.IsEnabled = false;
        _cropButton.Text = "Cropping…";
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        try
        {
            using var cropCopy = autoRects == null ? _sourceBitmap.Copy() : null;
            var cropSource = cropCopy ?? _sourceBitmap;
            var selection = (bool[,])_selected.Clone();
            var panels = await Task.Run(() =>
            {
                var result = new List<GridCutPanel>();
                if (autoRects != null)
                {
                    int number = 0;
                    for (int row = 0; row < autoRects.Count; row++)
                        for (int col = 0; col < autoRects[row].Count; col++)
                        {
                            var rect = autoRects[row][col];
                            if (rect.Width <= 0 || rect.Height <= 0) continue;
                            using var cropped = new SKBitmap(rect.Width, rect.Height);
                            using var canvas = new SKCanvas(cropped);
                            canvas.DrawBitmap(cropSource, rect,
                                new SKRect(0, 0, rect.Width, rect.Height));
                            using var image = SKImage.FromBitmap(cropped);
                            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                            result.Add(new GridCutPanel(row, col,
                                $"panel_{++number:D2}_{timestamp}.png", encoded.ToArray(), rect));
                        }
                    return result;
                }
                for (int row = 0; row < mainRows; row++)
                {
                    for (int col = 0; col < g.Cols; col++)
                    {
                        if (!selection[row, col]) continue;

                        int panelNumber = row * g.Cols + col + 1;
                        var srcRect = g.MainCellRect(row, col, cropSource.Width, cropSource.Height);
                        int x = srcRect.Left;
                        int y = srcRect.Top;
                        int right = srcRect.Right;
                        int bottom = srcRect.Bottom;
                        int actualW = right - x;
                        int actualH = bottom - y;
                        if (actualW <= 0 || actualH <= 0) continue;

                        using var cropped = new SKBitmap(actualW, actualH);
                        using var cropCanvas = new SKCanvas(cropped);
                        cropCanvas.DrawBitmap(cropSource, srcRect,
                            new SKRect(0, 0, actualW, actualH));

                        using var image = SKImage.FromBitmap(cropped);
                        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                        result.Add(new GridCutPanel(row, col,
                            $"panel_{panelNumber:D2}_{timestamp}.png", encoded.ToArray(), srcRect));
                    }
                }

                if (g.SeparateBottom)
                {
                    int stripOffset = mainRows * g.Cols;
                    for (int col = 0; col < g.BottomCols; col++)
                    {
                        if (!selection[mainRows, col]) continue;
                        int panelNumber = stripOffset + col + 1;
                        int x = Math.Clamp(g.BottomColEdges[col], 0, cropSource.Width);
                        int y = Math.Clamp(g.BottomTop, 0, cropSource.Height);
                        int right = Math.Clamp(g.BottomColEdges[col + 1], 0, cropSource.Width);
                        int actualW = right - x;
                        int actualH = cropSource.Height - y;
                        if (actualW <= 0 || actualH <= 0) continue;
                        var srcRect = new SKRectI(x, y, right, cropSource.Height);
                        using var cropped = new SKBitmap(actualW, actualH);
                        using var cropCanvas = new SKCanvas(cropped);
                        cropCanvas.DrawBitmap(cropSource, srcRect, new SKRect(0, 0, actualW, actualH));
                        using var image = SKImage.FromBitmap(cropped);
                        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                        result.Add(new GridCutPanel(mainRows, col,
                            $"strip_{panelNumber:D2}_{timestamp}.png", encoded.ToArray(), srcRect));
                    }
                }
                return result;
            });

            if (panels.Count == 0)
            {
                await MediaDialogs.NoticeAsync(this, "Nothing to crop", "No valid panels could be cropped.");
                return;
            }

            var output = new GridCuttingResult(_source, _sourceBytes, g.Clone(), panels);
            string savedLocation = await _options.OutputAsync(output);

            _statusLabel.Text = $"✓ {panels.Count} panels saved to:\n{savedLocation}";
            _statusLabel.ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1, classifyPageText: true);
            _statusLabel.IsVisible = true;

            if (_options.ShowSuccessAlert && _sources.Count == 1)
                await MediaDialogs.NoticeAsync(this, "Done", $"{panels.Count} panels saved to:\n{savedLocation}");
            if (_options.AfterCropAsync != null) await _options.AfterCropAsync(this, output);
            _gridsCropped++;
            _panelsSaved += panels.Count;
            if (autoRects != null) _autoCropped++;
            else if (_autoMode) _manualCropped++;
            if (autoRects != null)
            {
                var feedback = ViewportPopup.Show(this,
                    MediaDialogs.Label($"Image {_sourceIndex + 1}/{_sources.Count}: {panels.Count} cells cut",
                        ThemeKey.SuccessText), maximumWidth: 420, maximumHeight: 110);
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(850), feedback.Close);
            }
            if (_source.SourceFolderId != null && _options.SourceFolderPlatform != null)
            {
                if (_options.AllOutputsSaved?.Invoke(output) ?? true)
                {
                    var outcome = await _options.SourceFolderPlatform.ProcessGridSourceAsync(_source, _folderAction);
                    _folderActionResults.Add(outcome);
                    if (outcome.Status == GridSourceActionStatus.Deleted) _sourcesDeleted++;
                }
                else _folderActionResults.Add(new(_source, GridSourceActionStatus.Failed,
                    "some panels were not saved; source left in place"));
            }
            else if (_deleteSources && (_options.AllOutputsSaved?.Invoke(output) ?? true))
            {
                if (_options.DeleteSourcesAsync != null)
                {
                    if (_source.ContentUri != null) _pendingSourceDeletes.Add(_source);
                    else _sourceDeleteResults.Add(new GridSourceDeleteResult(_source,
                        GridSourceDeleteStatus.NotPossible, "the selected image has no deletable content URI"));
                }
                else TryDeleteSource(_source);
            }
            else if (_deleteSources)
                _sourceDeleteResults.Add(new GridSourceDeleteResult(_source,
                    GridSourceDeleteStatus.NotPossible, "some panels were not saved"));
            if (_sourceIndex + 1 < _sources.Count)
            {
                await LoadSourceAsync(_sourceIndex + 1);
                advancedToNext = true;
                _statusLabel.Text = autoRects != null
                    ? $"Image {_sourceIndex}/{_sources.Count}: {panels.Count} cells cut"
                    : $"Grid {_sourceIndex + 1} of {_sources.Count}: adjust cut lines, then crop.";
                _statusLabel.IsVisible = true;
            }
            else await FinishQueueAsync(false);
        }
        catch (Exception ex)
        {
            _failures.Add($"{_source?.Name ?? "Grid"}: {ex.Message}");
            if (_source?.SourceFolderId != null)
                _folderActionResults.Add(new(_source, GridSourceActionStatus.Failed, "crop or save failed; source left in place"));
            else if (_deleteSources && _source != null)
                _sourceDeleteResults.Add(new GridSourceDeleteResult(_source,
                    GridSourceDeleteStatus.NotPossible, "crop or save failed"));
            _statusLabel.Text = $"Error: {ex.Message}";
            _statusLabel.ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true);
            _statusLabel.IsVisible = true;
            await MediaDialogs.NoticeAsync(this, "Error", ex.Message);
            if (!_options.StayOnFailedCrop)
            {
                if (_sourceIndex + 1 < _sources.Count) await LoadSourceAsync(_sourceIndex + 1);
                else await FinishQueueAsync(false);
            }
        }
        finally
        {
            _autoRects = null;
            _cropButton.IsEnabled = true;
            _cropButton.Text = _options.CropButtonText;
            _skipButton.IsEnabled = true;
            _pickButton.IsEnabled = true;
            _busy = false;
            RequestPreview();
            if ((!_options.StayOnFailedCrop || advancedToNext) &&
                _autoMode && _source != null && _sources.Count > 0 &&
                _sourceIndex > 0 && _sourceIndex < _sources.Count)
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(autoRects != null ? 900 : 1),
                    async () => await ProcessAutoCurrentAsync());
        }
    }

    private void TryDeleteSource(GridCuttingSource source)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(source.OriginalPath) ||
                !File.Exists(source.OriginalPath))
                throw new IOException("the picker did not provide a deletable file path");
            File.Delete(source.OriginalPath);
            _sourcesDeleted++;
            _sourceDeleteResults.Add(new GridSourceDeleteResult(source, GridSourceDeleteStatus.Deleted));
        }
        catch (Exception ex)
        {
            _sourceDeleteResults.Add(new GridSourceDeleteResult(source,
                GridSourceDeleteStatus.NotPossible, ex.Message));
        }
    }

    private async Task SkipGridAsync()
    {
        if (_busy || _viewerOpening || _source == null) return;
        _busy = true;
        ++_previewVersion;
        try
        {
            if (_source.SourceFolderId != null)
                _folderActionResults.Add(new(_source, GridSourceActionStatus.Kept, "skipped"));
            else if (_deleteSources)
                _sourceDeleteResults.Add(new GridSourceDeleteResult(_source,
                    GridSourceDeleteStatus.NotPossible, "skipped"));
            if (_sourceIndex + 1 < _sources.Count) await LoadSourceAsync(_sourceIndex + 1);
            else await FinishQueueAsync(false);
        }
        catch (Exception ex)
        {
            _failures.Add($"{_source?.Name ?? "Grid"}: {ex.Message}");
            await MediaDialogs.NoticeAsync(this, "Cannot load next grid", ex.Message);
        }
        finally
        {
            _busy = false;
            RequestPreview();
            if (_autoMode && _source != null && _sources.Count > 0 &&
                _sourceIndex > 0 && _sourceIndex < _sources.Count)
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(1),
                    async () => await ProcessAutoCurrentAsync());
        }
    }

    private async Task FinishQueueAsync(bool cancelled)
    {
        if (_busy && cancelled) return;
        if (cancelled) _busy = true;
        if (cancelled && _deleteSources)
            for (int index = _sourceIndex; index < _sources.Count; index++)
                if (_sources[index].SourceFolderId == null)
                    _sourceDeleteResults.Add(new GridSourceDeleteResult(_sources[index],
                        GridSourceDeleteStatus.NotPossible, "queue cancelled before cropping"));
        if (cancelled)
            for (int index = _sourceIndex; index < _sources.Count; index++)
                if (_sources[index].SourceFolderId != null)
                    _folderActionResults.Add(new(_sources[index], GridSourceActionStatus.Kept, "queue cancelled"));
        if (_pendingSourceDeletes.Count > 0 && _options.DeleteSourcesAsync != null)
        {
            var pending = _pendingSourceDeletes
                .DistinctBy(source => source.ContentUri, StringComparer.Ordinal).ToList();
            try
            {
                var outcomes = await _options.DeleteSourcesAsync(pending);
                _sourceDeleteResults.AddRange(outcomes);
                _sourcesDeleted += outcomes.Count(item => item.Status == GridSourceDeleteStatus.Deleted);
            }
            catch (Exception ex)
            {
                foreach (var source in pending)
                    _sourceDeleteResults.Add(new GridSourceDeleteResult(source,
                        GridSourceDeleteStatus.NotPossible, ex.Message));
            }
            _pendingSourceDeletes.Clear();
        }
        string summary = (_autoMode
            ? $"{(cancelled ? _sourceIndex : _sources.Count)} images processed · " +
              $"{_autoCropped} auto-cropped · {_manualCropped} manual · {_panelsSaved} cells saved · "
            : "") + $"{_gridsCropped} grids cropped · {_panelsSaved} panels saved · " +
            $"{_sourcesDeleted} sources deleted · {_failures.Count} failures";
        if (_failures.Count > 0) summary += "\n" + string.Join("\n", _failures);
        if (_deleteSources || _sourceDeleteResults.Count > 0)
            summary += "\n" + string.Join("\n", _sourceDeleteResults.Select(result =>
                $"{result.Source.Name}: {result.Status.ToString().ToLowerInvariant()}" +
                (result.Detail.Length == 0 ? "" : $" — {result.Detail}")));
        if (_folderActionResults.Count > 0)
            summary += "\n" + string.Join("\n", _folderActionResults.Select(result =>
                $"{result.Source.Name}: {result.Status.ToString().ToLowerInvariant()}" +
                (result.Detail.Length == 0 ? "" : $" — {result.Detail}")));
        int sourceFailures = _folderActionResults.Count(result => result.Status == GridSourceActionStatus.Failed);
        if (sourceFailures > 0) summary += $"\n{sourceFailures} source actions failed; those originals were kept.";
        if (_sourceDeleteResults.Any(result => result.Status == GridSourceDeleteStatus.NotPossible))
            summary += "\nIf an individually picked image could not be deleted, use a source folder instead.";
        _statusLabel.Text = summary;
        _statusLabel.IsVisible = true;
        if (_options.ShowQueueSummary)
            await MediaDialogs.NoticeAsync(this, cancelled ? "Queue cancelled" : "Queue complete", summary);
        if (cancelled || _options.CloseAfterLastSource) await Navigation.PopAsync();
        else
        {
            _source = null;
            _sources = [];
            _sourceBitmap?.Dispose();
            _sourceBitmap = null;
            _cropButton.IsVisible = false;
            _skipButton.IsEnabled = false;
            _cancelQueueButton.IsEnabled = false;
        }
        if (cancelled) _busy = false;
    }

    private static void ApplyButtonStyle(Button btn, bool selected)
    {
        btn.ThemeColor(VisualElement.BackgroundColorProperty, selected ? ThemeKey.ButtonPrimaryBackground : ThemeKey.Separator);
        btn.ThemeColor(Button.TextColorProperty, selected ? ThemeKey.ButtonPrimaryText : ThemeKey.CardText1);
    }

    private void UpdateSelectionHint()
    {
        int count = 0;
        for (int r = 0; r < _selected.GetLength(0); r++)
            for (int c = 0; c < _selected.GetLength(1); c++)
                if (_selected[r, c]) count++;

        if (_selectionHintLabel == null || _cropButton == null) return;

        _selectionHintLabel.Text = count == 0
            ? "No panels selected."
            : $"{count} panel{(count == 1 ? "" : "s")} selected.";
        _selectionHintLabel.ThemeColor(Label.TextColorProperty, count == 0 ? ThemeKey.CardText3 : ThemeKey.InfoText, ThemeKey.PageText1, classifyPageText: true);
        _cropButton.IsVisible = count > 0;
    }

    private async Task LoadPresetsAsync()
    {
        _presets = await _presetService.GetPresetsAsync(_username, _options.ImportedPresets);
        RefreshPresetPicker();
    }

    private void RefreshPresetPicker()
    {
        _presetPicker.Items.Clear();
        foreach (var p in _presets)
            _presetPicker.Items.Add($"{p.Name} ({p.W}×{p.H})");
        _presetPicker.Title = _presets.Count == 0
            ? "No presets saved"
            : "Load a preset…";
        _presetPicker.SelectedIndex = -1;
    }

    protected override void OnDisappearing()
    {
        _pageVisible = false;
        ++_previewVersion;
        base.OnDisappearing();
        // Do not dispose here — navigation to sub-pages (e.g. fullscreen)
        // triggers OnDisappearing and would destroy the bitmap.
        // Bitmap is disposed when a new image is picked or page is GC'd.
    }

}
