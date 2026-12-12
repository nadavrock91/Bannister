using System.Collections.ObjectModel;
using System.ComponentModel;
using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage : ModeThemedPage
{
    private readonly StoryStripProject _project;
    private readonly StoryStripStore _store;
    private readonly GridCutPresetStore _gridCutPresets;
    private readonly IAgentBatchFilePlatform _files;
    private readonly IPanelSaver _panelSaver;
    private readonly HookPrefixService _prefixes;
    private readonly DatabaseService _database;
    private ObservableCollection<StoryTile> _tiles = [];
    private readonly Picker _roundPicker = new();
    private readonly Picker _stripPicker = new();
    private readonly Picker _filterPicker = new();
    private readonly Label _counts = StoryStripDialogs.Label("", ThemeKey.PageText2, 12);
    private readonly Label _stripTitle = StoryStripDialogs.Label("", ThemeKey.CardText1, 14);
    private readonly HorizontalStackLayout _slots = new() { Spacing = 6 };
    private readonly CollectionView _reviewGrid;
    private readonly VerticalStackLayout _stripContents = new() { Spacing = 5 };
    private bool _updatingPickers;
    private bool _reviewOpen;
    private int _reviewIndex;
    private int _dragSlot = -1;
    private readonly Stack<(string FrameId, string Previous)> _undo = new();

    private StoryRound ActiveRound => _project.Rounds.First(r => r.Id == _project.ActiveRoundId);
    private StoryStrip ActiveStrip => _project.Strips.First(s => s.Id == _project.ActiveStripId);
    private StoryFrame? SelectedFrame => _reviewGrid.SelectedItems?.OfType<StoryTile>().FirstOrDefault()?.Frame;

    public StoryStripWorkspacePage(StoryStripProject project, StoryStripStore store,
        GridCutPresetStore gridCutPresets, IAgentBatchFilePlatform files,
        IPanelSaver panelSaver, HookPrefixService prefixes, DatabaseService database)
    {
        _project = project; _store = store; _gridCutPresets = gridCutPresets; _files = files;
        _panelSaver = panelSaver; _prefixes = prefixes; _database = database;
        Title = project.Name;
        if (_project.Rounds.All(r => r.Id != _project.ActiveRoundId))
            _project.ActiveRoundId = _project.Rounds[0].Id;
        if (_project.Strips.All(s => s.Id != _project.ActiveStripId))
            _project.ActiveStripId = _project.Strips[0].Id;

        _reviewGrid = new CollectionView
        {
            ItemsSource = _tiles,
            SelectionMode = SelectionMode.Multiple,
            ItemsLayout = new GridItemsLayout(DeviceInfo.Idiom == DeviceIdiom.Phone ? 2 : 5,
                ItemsLayoutOrientation.Vertical) { VerticalItemSpacing = 5, HorizontalItemSpacing = 5 },
            ItemTemplate = new DataTemplate(CreateTile)
        };
        var root = new Grid { Padding = new Thickness(8), RowSpacing = 6,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        var top = BuildTop(); Grid.SetRow(top, 0); root.Children.Add(top);
        var actions = BuildActions(); Grid.SetRow(actions, 1); root.Children.Add(actions);
        var review = BuildReview(); Grid.SetRow(review, 2); root.Children.Add(review);
        var strip = BuildStripBar(); Grid.SetRow(strip, 3); root.Children.Add(strip);
        Content = root;
        RefreshPickers(); RefreshReview(); RefreshStrip();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_project.ActiveView == "Review" && !_reviewOpen) await ShowReviewAsync();
    }

    private View BuildTop()
    {
        var stack = new VerticalStackLayout { Spacing = 4 };
        stack.Children.Add(StoryStripDialogs.Label(_project.Name, ThemeKey.PageText1, 19));
        var selectors = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        _roundPicker.Title = "Round"; _roundPicker.WidthRequest = 180;
        StoryStripDialogs.StylePicker(_roundPicker);
        _roundPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_updatingPickers || _roundPicker.SelectedIndex < 0) return;
            _project.ActiveRoundId = _project.Rounds[_roundPicker.SelectedIndex].Id;
            _project.ReviewFilter = "Unreviewed";
            await SaveRefreshAsync();
        };
        selectors.Children.Add(_roundPicker);
        var addRound = StoryStripDialogs.Button("+ Round");
        addRound.Clicked += async (_, _) => await NewRoundAsync();
        selectors.Children.Add(addRound);
        var renameRound = StoryStripDialogs.Button("Rename round");
        renameRound.Clicked += async (_, _) =>
        {
            string? name = await StoryStripDialogs.TextAsync(this, "Round name", ActiveRound.Name);
            if (name == null || name.Length == 0) return;
            ActiveRound.Name = name; await SaveRefreshAsync();
        };
        selectors.Children.Add(renameRound);
        _stripPicker.Title = "Active strip"; _stripPicker.WidthRequest = 180;
        StoryStripDialogs.StylePicker(_stripPicker);
        _stripPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_updatingPickers || _stripPicker.SelectedIndex < 0) return;
            _project.ActiveStripId = _project.Strips[_stripPicker.SelectedIndex].Id;
            _project.SelectedSlot = -1;
            await SaveStripAsync();
        };
        selectors.Children.Add(_stripPicker);
        var addStrip = StoryStripDialogs.Button("+ Strip");
        addStrip.Clicked += async (_, _) =>
        {
            var strip = new StoryStrip { Name = $"Story {_project.Strips.Count + 1}" };
            _project.Strips.Add(strip); _project.ActiveStripId = strip.Id;
            await SaveRefreshAsync();
        };
        selectors.Children.Add(addStrip);
        stack.Children.Add(selectors);
        return stack;
    }

    private View BuildActions()
    {
        var stack = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        void Add(string label, Func<Task> action, ThemeKey color = ThemeKey.SecondaryButtonBackground)
        {
            var button = StoryStripDialogs.Button(label, color);
            button.Clicked += async (_, _) => await RunAsync(action);
            stack.Children.Add(button);
        }
        Add("Import grids", ImportAsync, ThemeKey.SuccessButtonBackground);
        Add("Make grid", MakeGridAsync, ThemeKey.InfoButtonBackground);
        Add("Export next", () => ExportContextAsync(false));
        Add("Export alternatives", () => ExportContextAsync(true));
        Add("Final composite", () => ExportFinalAsync(false));
        Add("Final references", () => ExportFinalAsync(true));
        Add("Other rounds", ShowOtherRoundsAsync);
        Add("Extract", ExtractAsync);
        if (_files.SupportsImageFolder) Add("Open exports folder", _files.OpenLastSavedFolderAsync);
        return stack;
    }

    private View BuildReview()
    {
        var grid = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto),
            new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) }, RowSpacing = 4 };
        var header = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        header.Children.Add(_counts);
        _filterPicker.ItemsSource = new[] { "Unreviewed", "Candidates", "Winners", "Rejected", "All" };
        _filterPicker.WidthRequest = 145;
        StoryStripDialogs.StylePicker(_filterPicker);
        _filterPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_updatingPickers || _filterPicker.SelectedItem is not string filter) return;
            _project.ReviewFilter = filter;
            await _store.SaveAsync(_project); RefreshReview();
        };
        header.Children.Add(_filterPicker);
        var reviewOne = StoryStripDialogs.Button("Review one");
        reviewOne.Clicked += async (_, _) => await ShowReviewAsync();
        header.Children.Add(reviewOne);
        Grid.SetRow(header, 0); grid.Children.Add(header);
        var bulk = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var (name, status) in new[] { ("Candidate", "Candidate"), ("Winner", "Winner"),
                     ("Reject", "Rejected"), ("Unreviewed", "Unreviewed") })
        {
            var button = StoryStripDialogs.Button(name);
            button.Clicked += async (_, _) =>
            {
                var frames = _reviewGrid.SelectedItems?.OfType<StoryTile>().Select(t => t.Frame).ToList() ?? [];
                foreach (var frame in frames) { _undo.Push((frame.Id, frame.Review)); frame.Review = status; }
                await _store.SaveAsync(_project);
                foreach (var frame in frames) UpdateReviewTile(frame);
            };
            bulk.Children.Add(button);
        }
        var undo = StoryStripDialogs.Button("Undo");
        undo.Clicked += async (_, _) => await UndoReviewAsync();
        bulk.Children.Add(undo);
        Grid.SetRow(bulk, 1); grid.Children.Add(bulk);
        Grid.SetRow(_reviewGrid, 2); grid.Children.Add(_reviewGrid);
        return grid;
    }

    private View CreateTile()
    {
        var tile = new Grid { HeightRequest = DeviceInfo.Idiom == DeviceIdiom.Phone ? 240 : 265,
            RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        var image = new Image { Aspect = Aspect.AspectFit };
        image.SetBinding(Image.SourceProperty, nameof(StoryTile.Path));
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (sender, _) =>
        {
            if ((sender as Image)?.BindingContext is StoryTile item)
            {
                _reviewIndex = _project.Frames.Where(f => f.RoundId == ActiveRound.Id).ToList().FindIndex(f => f.Id == item.Frame.Id);
                await ShowReviewAsync();
            }
        };
        image.GestureRecognizers.Add(tap);
        tile.Children.Add(image);
        var bottom = new HorizontalStackLayout { Spacing = 2 };
        var status = StoryStripDialogs.Label("", ThemeKey.PageText2, 10);
        status.SetBinding(Label.TextProperty, nameof(StoryTile.Caption));
        bottom.Children.Add(status);
        var place = StoryStripDialogs.Button("+", ThemeKey.SuccessButtonBackground);
        place.Clicked += async (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is StoryTile item)
                await PlaceAsync(item.Frame);
        };
        bottom.Children.Add(place);
        Grid.SetRow(bottom, 1); tile.Children.Add(bottom);
        return tile;
    }

    private View BuildStripBar()
    {
        var card = (new Frame { Padding = 7, CornerRadius = 8, HasShadow = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
        var outer = new VerticalStackLayout { Spacing = 3 };
        var header = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        header.Children.Add(_stripTitle);
        if (DeviceInfo.Idiom == DeviceIdiom.Phone)
        {
            _stripContents.IsVisible = false;
            var expand = StoryStripDialogs.Button("Show / hide strip");
            expand.Clicked += (_, _) => _stripContents.IsVisible = !_stripContents.IsVisible;
            header.Children.Add(expand);
        }
        outer.Children.Add(header);
        var scroll = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _slots,
            HeightRequest = 160 };
        _stripContents.Children.Add(scroll);
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        void Add(string text, Func<Task> action)
        {
            var button = StoryStripDialogs.Button(text); button.Clicked += async (_, _) => await RunAsync(action);
            actions.Children.Add(button);
        }
        Add("Insert blank", async () =>
        {
            ActiveStrip.Slots.Insert(_project.SelectedSlot < 0 ? ActiveStrip.Slots.Count : _project.SelectedSlot, null);
            await SaveStripAsync();
        });
        Add("Remove", async () =>
        {
            if (_project.SelectedSlot < 0 || _project.SelectedSlot >= ActiveStrip.Slots.Count) return;
            ActiveStrip.Slots.RemoveAt(_project.SelectedSlot); _project.SelectedSlot = -1;
            await SaveStripAsync();
        });
        Add("← Move", () => MoveSlotAsync(-1)); Add("Move →", () => MoveSlotAsync(1));
        Add("Duplicate strip", async () =>
        {
            var source = ActiveStrip;
            var copy = new StoryStrip { Name = source.Name + " alternative", Notes = source.Notes,
                DerivedFromStripId = source.Id, Slots = [.. source.Slots] };
            _project.Strips.Add(copy); _project.ActiveStripId = copy.Id; await SaveRefreshAsync();
        });
        Add("Rename", async () =>
        {
            string? name = await StoryStripDialogs.TextAsync(this, "Strip name", ActiveStrip.Name);
            if (name == null || name.Length == 0) return;
            ActiveStrip.Name = name; await SaveRefreshAsync();
        });
        Add("Notes", async () =>
        {
            string? notes = await StoryStripDialogs.TextAsync(this, "Strip notes", ActiveStrip.Notes, true);
            if (notes == null) return;
            ActiveStrip.Notes = notes; await SaveRefreshAsync();
        });
        _stripContents.Children.Add(actions);
        outer.Children.Add(_stripContents); card.Content = outer;
        return card;
    }

    private async Task NewRoundAsync(string? stripId = null, int position = -1)
    {
        var round = new StoryRound { Name = $"Round {_project.Rounds.Count + 1}",
            TargetStripId = stripId ?? "", TargetPosition = position };
        _project.Rounds.Add(round); _project.ActiveRoundId = round.Id;
        _project.ReviewFilter = "Unreviewed";
        await SaveRefreshAsync();
    }

    private async Task PlaceAsync(StoryFrame frame)
    {
        var strip = ActiveStrip;
        int slot = _project.SelectedSlot;
        if (slot is >= 0 && slot < strip.Slots.Count) strip.Slots[slot] = frame.Id;
        else if (ActiveRound.TargetStripId == strip.Id && ActiveRound.TargetPosition >= 0 &&
                 ActiveRound.TargetPosition < strip.Slots.Count)
            strip.Slots[ActiveRound.TargetPosition] = frame.Id;
        else strip.Slots.Add(frame.Id);
        await SaveStripAsync();
    }

    private async Task MoveSlotAsync(int direction)
    {
        int old = _project.SelectedSlot, next = old + direction;
        if (old < 0 || next < 0 || next >= ActiveStrip.Slots.Count) return;
        (ActiveStrip.Slots[old], ActiveStrip.Slots[next]) = (ActiveStrip.Slots[next], ActiveStrip.Slots[old]);
        _project.SelectedSlot = next;
        await SaveStripAsync();
    }

    private void RefreshPickers()
    {
        _updatingPickers = true;
        _roundPicker.ItemsSource = _project.Rounds.Select(r => r.Name).ToList();
        _roundPicker.SelectedIndex = _project.Rounds.FindIndex(r => r.Id == _project.ActiveRoundId);
        _stripPicker.ItemsSource = _project.Strips.Select(s => s.Name).ToList();
        _stripPicker.SelectedIndex = _project.Strips.FindIndex(s => s.Id == _project.ActiveStripId);
        _filterPicker.SelectedItem = _project.ReviewFilter;
        _updatingPickers = false;
    }

    private void RefreshReview()
    {
        var frames = _project.Frames.Where(f => f.RoundId == ActiveRound.Id).ToList();
        UpdateCounts();
        _tiles = new ObservableCollection<StoryTile>(frames.Where(MatchesFilter)
            .Select(frame => new StoryTile(frame, _store.ImagePath(_project, frame.ThumbnailFile))));
        _reviewGrid.ItemsSource = _tiles;
    }

    private bool MatchesFilter(StoryFrame frame) => frame.RoundId == ActiveRound.Id &&
        (_project.ReviewFilter == "All" || frame.Review == (_project.ReviewFilter switch
        {
            "Candidates" => "Candidate", "Winners" => "Winner", "Rejected" => "Rejected",
            _ => "Unreviewed"
        }));

    private void UpdateCounts()
    {
        var frames = _project.Frames.Where(f => f.RoundId == ActiveRound.Id).ToList();
        _counts.Text = $"{ActiveRound.Name}: {frames.Count} frames · {frames.Count(f => f.Review == "Unreviewed")} to review · {frames.Count(f => f.Review == "Candidate")} candidates · {frames.Count(f => f.Review == "Winner")} winners";
    }

    private void UpdateReviewTile(StoryFrame frame)
    {
        var existing = _tiles.FirstOrDefault(t => t.Frame.Id == frame.Id);
        if (!MatchesFilter(frame))
        {
            if (existing != null) _tiles.Remove(existing);
        }
        else if (existing != null) existing.Refresh();
        else
        {
            int framePosition = _project.Frames.FindIndex(f => f.Id == frame.Id);
            int insertion = _tiles.Count(t => _project.Frames.FindIndex(f => f.Id == t.Frame.Id) < framePosition);
            _tiles.Insert(insertion, new StoryTile(frame, _store.ImagePath(_project, frame.ThumbnailFile)));
        }
        UpdateCounts();
    }

    private void RefreshStrip()
    {
        var strip = ActiveStrip;
        string origin = strip.DerivedFromStripId.Length == 0 ? "" :
            $" · from {_project.Strips.FirstOrDefault(s => s.Id == strip.DerivedFromStripId)?.Name ?? "another strip"}";
        _stripTitle.Text = $"{strip.Name}{origin} · {strip.Slots.Count} slots";
        _slots.Children.Clear();
        for (int i = 0; i < strip.Slots.Count; i++)
        {
            int index = i;
            var frame = _project.Frames.FirstOrDefault(f => f.Id == strip.Slots[index]);
            var slot = (new Frame
            {
                WidthRequest = 108, HeightRequest = 150, Padding = 4,
                CornerRadius = 8, HasShadow = false
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty,
                    _project.SelectedSlot == i ? ThemeKey.ButtonPrimaryBackground : ThemeKey.Separator);
            var contents = new Grid
            {
                RowDefinitions = { new RowDefinition(GridLength.Star),
                    new RowDefinition(GridLength.Auto) }
            };
            if (frame != null)
            {
                contents.Add(new Image
                {
                    Source = ImageSource.FromFile(_store.ImagePath(_project, frame.ThumbnailFile)),
                    Aspect = Aspect.AspectFit
                }, 0, 0);
            }
            contents.Add(StoryStripDialogs.Label(
                $"{i + 1}{(frame == null ? " · empty" : "")}", ThemeKey.CardText1, 11), 0, 1);
            slot.Content = contents;
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                _project.SelectedSlot = _project.SelectedSlot == index ? -1 : index;
                await _store.SaveAsync(_project); RefreshStrip();
            };
            slot.GestureRecognizers.Add(tap);
            var drag = new DragGestureRecognizer();
            drag.DragStarting += (_, _) => _dragSlot = index;
            slot.GestureRecognizers.Add(drag);
            var drop = new DropGestureRecognizer();
            drop.Drop += async (_, _) =>
            {
                if (_dragSlot < 0 || _dragSlot >= strip.Slots.Count || _dragSlot == index) return;
                string? moved = strip.Slots[_dragSlot];
                strip.Slots.RemoveAt(_dragSlot);
                strip.Slots.Insert(index, moved);
                _project.SelectedSlot = index; _dragSlot = -1;
                await SaveStripAsync();
            };
            slot.GestureRecognizers.Add(drop);
            _slots.Children.Add(slot);
        }
        var end = StoryStripDialogs.Button("+ end");
        end.Clicked += async (_, _) => { _project.SelectedSlot = -1; await _store.SaveAsync(_project); RefreshStrip(); };
        _slots.Children.Add(end);
    }

    private async Task SaveRefreshAsync()
    {
        await _store.SaveAsync(_project);
        RefreshPickers(); RefreshReview(); RefreshStrip();
    }

    private async Task SaveStripAsync()
    {
        await _store.SaveAsync(_project);
        RefreshStrip();
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { await StoryStripDialogs.NoticeAsync(this, "Story strips", ex.Message); }
    }

    private sealed class StoryTile(StoryFrame frame, string path) : INotifyPropertyChanged
    {
        public StoryFrame Frame { get; } = frame;
        public string Path { get; } = path;
        public string Caption => $"R{Frame.Row + 1} C{Frame.Column + 1} · {Frame.Review}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Caption)));
    }
}
