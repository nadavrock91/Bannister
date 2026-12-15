using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage : ModeThemedPage
{
    private readonly StoryStripProject _project;
    private readonly StoryStripStore _store;
    private readonly GridCutPresetStore _presets;
    private readonly IAgentBatchFilePlatform _files;
    private readonly IPanelSaver _panelSaver;
    private readonly HookPrefixService _prefixes;
    private readonly DatabaseService _database;
    private readonly QuickAccessActionService _quickAccess;
    private readonly Picker _stripPicker = new();
    private readonly Picker _pageSizePicker = new();
    private readonly Label _pageLabel = MediaDialogs.Label("", ThemeKey.PageText2, 12);
    private readonly Entry _goPage = MediaDialogs.StyleEntry(new Entry
        { Placeholder = "Page", Keyboard = Keyboard.Numeric, WidthRequest = 65 });
    private readonly CollectionView _frames;
    private readonly HorizontalStackLayout _slots = new() { Spacing = 6 };
    private readonly Label _stripTitle = MediaDialogs.Label("", ThemeKey.CardText1, 14);
    private readonly Button _chooseStart = MediaDialogs.Button("Choose start frame", ThemeKey.SuccessButtonBackground);
    private readonly HashSet<string> _selected = [];
    private ScrollView? _slotScroll;
    private List<StoryFrame> _pageFrames = [];
    private bool _updatingPicker;

    private StoryStrip ActiveStrip => _project.Strips.First(strip => strip.Id == _project.ActiveStripId);
    private StoryFrame? FrameAt(string? id) => id == null ? null : _project.Frames.FirstOrDefault(frame => frame.Id == id);

    public StoryBuilderProjectPage(StoryStripProject project, StoryStripStore store,
        GridCutPresetStore presets, IAgentBatchFilePlatform files, IPanelSaver panelSaver,
        HookPrefixService prefixes, DatabaseService database, QuickAccessActionService quickAccess)
    {
        _project = project; _store = store; _presets = presets; _files = files;
        _panelSaver = panelSaver; _prefixes = prefixes; _database = database; _quickAccess = quickAccess;
        Title = project.Name;
        if (_project.Strips.Count == 0) _project.Strips.Add(new StoryStrip { Name = "Story A" });
        if (_project.Rounds.Count == 0) _project.Rounds.Add(new StoryRound { Name = "Round 1" });
        if (_project.Strips.All(strip => strip.Id != _project.ActiveStripId))
            _project.ActiveStripId = _project.Strips[0].Id;
        if (_project.Rounds.All(round => round.Id != _project.ActiveRoundId))
            _project.ActiveRoundId = _project.Rounds[0].Id;

        _frames = new CollectionView
        {
            ItemsLayout = new GridItemsLayout(DeviceInfo.Idiom == DeviceIdiom.Phone ? 2 : 5,
                ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 6, VerticalItemSpacing = 6 },
            ItemTemplate = new DataTemplate(CreateTile),
            EmptyView = MediaDialogs.Label("No frames yet. Import a grid to start.", ThemeKey.PageText2)
        };
        var root = new Grid { Padding = new Thickness(8), RowSpacing = 6,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto) } };
        root.Add(BuildTopBar(), 0, 0);
        root.Add(_frames, 0, 1);
        root.Add(BuildStripBar(), 0, 2);
        Content = root;
        RefreshAll();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        // The cutter returns here after its OutputAsync has saved new frames.
        RefreshAll();
    }

    private View BuildTopBar()
    {
        var bar = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        void Add(string text, Func<Task> action, ThemeKey color = ThemeKey.SecondaryButtonBackground)
        {
            var button = MediaDialogs.Button(text, color);
            button.Clicked += async (_, _) => await RunAsync(action);
            bar.Children.Add(button);
        }
        Add("Import grids", ImportAsync, ThemeKey.SuccessButtonBackground);
        _stripPicker.Title = "Active strip";
        _stripPicker.WidthRequest = 175;
        MediaDialogs.StylePicker(_stripPicker);
        _stripPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_updatingPicker || _stripPicker.SelectedIndex < 0 ||
                _stripPicker.SelectedIndex >= _project.Strips.Count) return;
            _project.ActiveStripId = _project.Strips[_stripPicker.SelectedIndex].Id;
            _project.SelectedSlot = -1;
            await _store.SaveAsync(_project);
            RefreshStrip();
        };
        bar.Children.Add(_stripPicker);
        Add("+ Strip", async () =>
        {
            var strip = new StoryStrip { Name = $"Story {_project.Strips.Count + 1}" };
            _project.Strips.Add(strip);
            _project.ActiveStripId = strip.Id;
            _project.SelectedSlot = -1;
            await SaveRefreshAsync();
        });
        Add("← Prev", async () =>
        {
            _project.ReviewPage = Math.Max(1, _project.ReviewPage - 1);
            await SaveFramesAsync();
        });
        bar.Children.Add(_pageLabel);
        Add("Next →", async () => { _project.ReviewPage++; await SaveFramesAsync(); });
        _pageSizePicker.Title = "Page size";
        _pageSizePicker.WidthRequest = 95;
        _pageSizePicker.ItemsSource = new[] { "12", "24", "48", "96" };
        MediaDialogs.StylePicker(_pageSizePicker);
        _pageSizePicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_updatingPicker || !int.TryParse(_pageSizePicker.SelectedItem as string, out int size)) return;
            _project.ReviewPageSize = size;
            _project.ReviewPage = 1;
            await SaveFramesAsync();
        };
        bar.Children.Add(_pageSizePicker);
        bar.Children.Add(_goPage);
        Add("Go", async () =>
        {
            if (!int.TryParse((_goPage.Text ?? "").ReplaceLineEndings("\n"), out int page)) return;
            _project.ReviewPage = Math.Max(1, page);
            await SaveFramesAsync();
        });
        // Keep Quick Access anchored independently of the wrapping work controls.
        var header = new Grid { ColumnDefinitions =
            { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        header.Add(bar, 0, 0);
        header.Add(QuickAccessMenuButton.Create(this, _quickAccess, () => _project.Username), 1, 0);
        return header;
    }

    private View CreateTile()
    {
        var tile = new Grid { HeightRequest = DeviceInfo.Idiom == DeviceIdiom.Phone ? 275 : 320,
            RowSpacing = 3, RowDefinitions = { new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        var image = new Image { Aspect = Aspect.AspectFit };
        image.SetBinding(Image.SourceProperty, nameof(FrameTile.Thumbnail));
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (sender, _) =>
        {
            if ((sender as Image)?.BindingContext is FrameTile item)
                await RunAsync(() => ShowFrameAsync(item.Frame));
        };
        image.GestureRecognizers.Add(tap);
        tile.Add(image, 0, 0);
        var source = MediaDialogs.Label("", ThemeKey.PageText2, 11);
        source.SetBinding(Label.TextProperty, nameof(FrameTile.Source));
        tile.Add(source, 0, 1);
        var buttons = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
            new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 3 };
        var select = MediaDialogs.Button("Select");
        select.Clicked += (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is not FrameTile item) return;
            if (!_selected.Add(item.Frame.Id)) _selected.Remove(item.Frame.Id);
            select.Text = _selected.Contains(item.Frame.Id) ? "Selected" : "Select";
        };
        buttons.Add(select, 0, 0);
        var place = MediaDialogs.Button("Place", ThemeKey.SuccessButtonBackground);
        place.Clicked += async (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is FrameTile item)
                await RunAsync(() => PlaceAsync(item.Frame));
        };
        buttons.Add(place, 1, 0);
        tile.Add(buttons, 0, 2);
        return tile;
    }

    private View BuildStripBar()
    {
        var card = (new Frame { Padding = 7, CornerRadius = 8, HasShadow = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
        var body = new VerticalStackLayout { Spacing = 4 };
        body.Children.Add(_stripTitle);
        _chooseStart.Clicked += async (_, _) => await RunAsync(ChooseStartFrameAsync);
        body.Children.Add(_chooseStart);
        _slotScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal,
            HeightRequest = 135, Content = _slots };
        body.Children.Add(_slotScroll);
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        void Add(string text, Func<Task> action, ThemeKey color = ThemeKey.SecondaryButtonBackground)
        {
            var button = MediaDialogs.Button(text, color);
            button.Clicked += async (_, _) => await RunAsync(action);
            actions.Children.Add(button);
        }
        Add("Insert blank", async () =>
        {
            int slot = _project.SelectedSlot < 0 ? ActiveStrip.Slots.Count : _project.SelectedSlot;
            ActiveStrip.InsertSlot(slot, null);
            _project.SelectedSlot = slot;
            await SaveStripAsync();
        });
        Add("Remove", RemoveSelectedAsync);
        Add("Move ←", () => MoveSelectedAsync(-1));
        Add("Move →", () => MoveSelectedAsync(1));
        Add("Duplicate strip", async () =>
        {
            var original = ActiveStrip;
            var copy = new StoryStrip { Name = original.Name + " alternative", Notes = original.Notes,
                DerivedFromStripId = original.Id, Slots = [.. original.Slots],
                SlotCaptions = [.. original.SlotCaptions],
                StartImageFile = original.StartImageFile };
            _project.Strips.Add(copy); _project.ActiveStripId = copy.Id;
            await SaveRefreshAsync();
        });
        Add("Rename", async () =>
        {
            string? value = await MediaDialogs.TextAsync(this, "Strip name", ActiveStrip.Name);
            if (string.IsNullOrWhiteSpace(value)) return;
            ActiveStrip.Name = value; await SaveRefreshAsync();
        });
        Add("Notes", async () =>
        {
            string? value = await MediaDialogs.TextAsync(this, "Strip notes", ActiveStrip.Notes, true);
            if (value == null) return;
            ActiveStrip.Notes = value; await SaveRefreshAsync();
        });
        Add("Export strip", ExportStripAsync, ThemeKey.SuccessButtonBackground);
        Add("Copy video prompt", CopyVideoPromptAsync, ThemeKey.SuccessButtonBackground);
        Add("Edit video prompt template", EditVideoPromptTemplateAsync);
        body.Children.Add(actions);
        card.Content = body;
        return card;
    }

    private void RefreshAll()
    {
        _updatingPicker = true;
        _stripPicker.ItemsSource = _project.Strips.Select(strip => strip.Name).ToList();
        _stripPicker.SelectedIndex = _project.Strips.FindIndex(strip => strip.Id == _project.ActiveStripId);
        _pageSizePicker.SelectedItem = (_project.ReviewPageSize is 12 or 24 or 48 or 96
            ? _project.ReviewPageSize : 24).ToString();
        _updatingPicker = false;
        RefreshFrames();
        RefreshStrip();
    }

    private void RefreshFrames()
    {
        var gridDates = _project.Grids.ToDictionary(grid => grid.Id, grid => grid.ImportedUtc);
        var frames = _project.Frames.Select((frame, index) => (frame, index))
            .Where(item => item.frame.Review != "Rejected")
            .OrderByDescending(item => item.frame.ImportedUtc != default ? item.frame.ImportedUtc :
                gridDates.GetValueOrDefault(item.frame.GridId, DateTime.MinValue))
            .ThenByDescending(item => item.index)
            .Select(item => item.frame).ToList();
        int size = _project.ReviewPageSize is 12 or 24 or 48 or 96 ? _project.ReviewPageSize : 24;
        int pages = Math.Max(1, (frames.Count + size - 1) / size);
        _project.ReviewPage = Math.Clamp(_project.ReviewPage, 1, pages);
        _pageLabel.Text = $"Page {_project.ReviewPage} of {pages} · {frames.Count} frames";
        _pageFrames = frames.Skip((_project.ReviewPage - 1) * size).Take(size).ToList();
        _frames.ItemsSource = _pageFrames.Select(frame =>
        {
            string round = _project.Rounds.FirstOrDefault(item => item.Id == frame.RoundId)?.Name
                ?? "Imported frame";
            var grid = _project.Grids.FirstOrDefault(item => item.Id == frame.GridId);
            string source = grid == null ? round :
                $"{round} · {grid.OriginalName} · R{frame.Row + 1} C{frame.Column + 1}";
            return new FrameTile(frame, _store.ImagePath(_project, frame.ThumbnailFile), source);
        }).ToList();
    }

    private void RefreshStrip()
    {
        var strip = ActiveStrip;
        _stripTitle.Text = strip.DerivedFromStripId.Length == 0
            ? $"{strip.Name} · {strip.Slots.Count} slots"
            : $"{strip.Name} · from {_project.Strips.FirstOrDefault(other => other.Id == strip.DerivedFromStripId)?.Name ?? "another strip"} · {strip.Slots.Count} slots";
        _chooseStart.IsVisible = strip.Slots.Count == 0 || strip.Slots[0] == null;
        _slots.Children.Clear();
        for (int i = 0; i < strip.Slots.Count; i++)
        {
            int index = i;
            var frame = FrameAt(strip.Slots[i]);
            var slot = (new Frame { WidthRequest = 108, HeightRequest = 126,
                Padding = 4, CornerRadius = 7, HasShadow = false })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty,
                    _project.SelectedSlot == i ? ThemeKey.ButtonPrimaryBackground : ThemeKey.Separator);
            var content = new Grid { RowDefinitions = { new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto) } };
            if (frame != null)
                content.Add(new Image { Source = ImageSource.FromFile(_store.ImagePath(_project,
                    frame.ThumbnailFile)), Aspect = Aspect.AspectFit }, 0, 0);
            content.Add(MediaDialogs.Label(i == 0 ? "Start" : $"{i + 1}{(frame == null ? " · blank" : "")}",
                ThemeKey.CardText1, 11), 0, 1);
            if (strip.CaptionAt(i).Length > 0 && content.Children.OfType<Label>().FirstOrDefault() is { } slotLabel)
                slotLabel.Text += " · ✎";
            slot.Content = content;
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await RunAsync(() => ShowStripViewerAsync(index));
            slot.GestureRecognizers.Add(tap);
            _slots.Children.Add(slot);
        }
    }

    private async Task SaveFramesAsync()
    {
        RefreshFrames();
        await _store.SaveAsync(_project);
    }

    private async Task SaveRefreshAsync()
    {
        await _store.SaveAsync(_project);
        RefreshAll();
    }

    private async Task SaveStripAsync()
    {
        var start = ActiveStrip.Slots.Count > 0 ? FrameAt(ActiveStrip.Slots[0]) : null;
        ActiveStrip.StartImageFile = start?.FullResolutionFile is { Length: > 0 } full
            ? full : start?.ImageFile ?? "";
        await _store.SaveAsync(_project);
        RefreshStrip();
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { await MediaDialogs.NoticeAsync(this, "Story Builder", ex.Message); }
    }

    private sealed record FrameTile(StoryFrame Frame, string Thumbnail, string Source);
}
