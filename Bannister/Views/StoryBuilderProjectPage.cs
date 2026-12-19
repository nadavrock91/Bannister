using Bannister.Services;
using CommunityToolkit.Maui.Behaviors;
using System.Collections.ObjectModel;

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
    private readonly bool _compact;
    private readonly Picker _stripPicker = new();
    private readonly Button _importTarget = MediaDialogs.Button("Importing to: Start frame");
    private readonly Picker _pageSizePicker = new();
    private readonly Label _pageLabel = MediaDialogs.Label("", ThemeKey.PageText2, 12);
    private readonly Entry _goPage = MediaDialogs.StyleEntry(new Entry
        { Placeholder = "Page", Keyboard = Keyboard.Numeric, WidthRequest = 65 });
    private readonly CollectionView _frames;
    private readonly HorizontalStackLayout _folderChips = new() { Spacing = 5 };
    private readonly Label _candidateStatus = (new Label { Text = "", FontSize = 12,
        HeightRequest = 18 }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText);
    private readonly HorizontalStackLayout _slots = new() { Spacing = 6 };
    private readonly Label _stripTitle = MediaDialogs.Label("", ThemeKey.CardText1, 14);
    private readonly Button _chooseStart = MediaDialogs.Button("Choose start frame", ThemeKey.SuccessButtonBackground);
    private readonly Label _quotaStart = MediaDialogs.Label("", ThemeKey.CardText2, 12);
    private readonly Label _quotaFrames = MediaDialogs.Label("", ThemeKey.CardText2, 12);
    private readonly Label _quotaAttempts = MediaDialogs.Label("", ThemeKey.CardText2, 12);
    private View? _quotaBar;
    private View? _quotaStartControls;
    private View? _quotaAttemptControls;
    private ScrollView? _slotScroll;
    private List<StoryFrame> _pageFrames = [];
    private ObservableCollection<FrameTile> _visibleTiles = [];
    private int _visibleFrameCount;
    private bool _updatingPicker;
    private bool _stripCollapsed;
    private int _pageCount = 1;

    private StoryStrip ActiveStrip => _project.Strips.First(strip => strip.Id == _project.ActiveStripId);
    private StoryFrame? FrameAt(string? id) => id == null ? null : _project.Frames.FirstOrDefault(frame => frame.Id == id);

    public StoryBuilderProjectPage(StoryStripProject project, StoryStripStore store,
        GridCutPresetStore presets, IAgentBatchFilePlatform files, IPanelSaver panelSaver,
        HookPrefixService prefixes, DatabaseService database, QuickAccessActionService quickAccess)
    {
        _project = project; _store = store; _presets = presets; _files = files;
        _panelSaver = panelSaver; _prefixes = prefixes; _database = database; _quickAccess = quickAccess;
        _compact = DeviceInfo.Idiom == DeviceIdiom.Phone ||
            DeviceDisplay.MainDisplayInfo.Width / DeviceDisplay.MainDisplayInfo.Density < 600;
        Title = project.Name;
        if (_project.Strips.Count == 0)
            _project.Strips.Add(_store.NewStripWithLastQuotaChoice(_project, "Story A"));
        if (_project.Rounds.Count == 0) _project.Rounds.Add(new StoryRound { Name = "Round 1" });
        if (_project.Strips.All(strip => strip.Id != _project.ActiveStripId))
            _project.ActiveStripId = _project.Strips[0].Id;
        if (_project.Rounds.All(round => round.Id != _project.ActiveRoundId))
            _project.ActiveRoundId = _project.Rounds[0].Id;
        if (!_project.ReviewFolderInitialized)
        {
            _project.ReviewTargetStripId = ActiveStrip.Id;
            _project.ReviewTargetPosition = SelectedImportTargetPosition;
            _project.ReviewFolderInitialized = true;
        }

        _frames = new CollectionView
        {
            ItemsLayout = new GridItemsLayout(_compact ? 2 : 5,
                ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 6, VerticalItemSpacing = 6 },
            ItemTemplate = new DataTemplate(CreateTile),
            EmptyView = MediaDialogs.Label("No frames yet. Import a grid to start.", ThemeKey.PageText2)
        };
        var root = new Grid { Padding = new Thickness(8), RowSpacing = 6,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        root.Add(BuildTopBar(), 0, 0);
        root.Add(new VerticalStackLayout { Spacing = 2, Children =
        {
            new ScrollView { Orientation = ScrollOrientation.Horizontal,
                HeightRequest = _compact ? 42 : 46, Content = _folderChips },
            _candidateStatus
        } }, 0, 1);
        root.Add(_frames, 0, 2);
        root.Add(BuildStripBar(), 0, 3);
        Content = root;
        RefreshAll();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RunAsync(() => _store.EnsureCandidateCopiesAsync(_project));
        // The cutter returns here after its OutputAsync has saved new frames.
        RefreshAll();
    }

    private View BuildTopBar()
    {
        if (_compact) return BuildCompactTopBar();
        var bar = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        void Add(string text, Func<Task> action, ThemeKey color = ThemeKey.SecondaryButtonBackground)
        {
            var button = MediaDialogs.Button(text, color);
            button.Clicked += async (_, _) => await RunAsync(action);
            bar.Children.Add(button);
        }
        Add("Import grids", ImportAsync, ThemeKey.SuccessButtonBackground);
        _importTarget.Clicked += async (_, _) => await RunAsync(ShowImportTargetAsync);
        bar.Children.Add(_importTarget);
        _stripPicker.Title = "Active strip";
        _stripPicker.WidthRequest = 175;
        MediaDialogs.StylePicker(_stripPicker);
        _stripPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_updatingPicker || _stripPicker.SelectedIndex < 0 ||
                _stripPicker.SelectedIndex >= _project.Strips.Count) return;
            _project.ActiveStripId = _project.Strips[_stripPicker.SelectedIndex].Id;
            _project.SelectedSlot = -1;
            _store.ApplyLastQuotaChoice(_project, ActiveStrip);
            SelectImportTargetFolder();
            await _store.SaveAsync(_project);
            RefreshStrip(); RefreshFrames();
        };
        bar.Children.Add(_stripPicker);
        Add("+ Strip", AddStripAsync);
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

    private View BuildCompactTopBar()
    {
        var import = MediaDialogs.Button("Import grids", ThemeKey.SuccessButtonBackground);
        import.Padding = new Thickness(8, 0);
        import.Clicked += async (_, _) => await RunAsync(ImportAsync);
        _importTarget.Text = "To: Start frame ▾";
        _importTarget.FontSize = 12;
        _importTarget.Padding = new Thickness(5, 0);
        _importTarget.Clicked += async (_, _) => await RunAsync(ShowImportTargetAsync);
        _stripPicker.Title = "Active strip";
        _stripPicker.HorizontalOptions = LayoutOptions.Fill;
        MediaDialogs.StylePicker(_stripPicker);
        _stripPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_updatingPicker || _stripPicker.SelectedIndex < 0 ||
                _stripPicker.SelectedIndex >= _project.Strips.Count) return;
            _project.ActiveStripId = _project.Strips[_stripPicker.SelectedIndex].Id;
            _project.SelectedSlot = -1;
            _store.ApplyLastQuotaChoice(_project, ActiveStrip);
            SelectImportTargetFolder();
            await _store.SaveAsync(_project);
            RefreshStrip(); RefreshFrames();
        };
        var top = new Grid { ColumnSpacing = 5, ColumnDefinitions =
        {
            new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star),
            new ColumnDefinition(GridLength.Auto)
        } };
        top.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        top.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        top.Add(import, 0, 0);
        top.Add(_importTarget, 1, 0);
        top.Add(QuickAccessMenuButton.Create(this, _quickAccess, () => _project.Username), 2, 0);
        top.Add(_stripPicker, 0, 1);
        Grid.SetColumnSpan(_stripPicker, 3);

        var previous = MediaDialogs.Button("←", ThemeKey.NeutralButtonBackground);
        var next = MediaDialogs.Button("→", ThemeKey.NeutralButtonBackground);
        var options = MediaDialogs.Button("⋯", ThemeKey.NeutralButtonBackground);
        foreach (var button in new[] { previous, next, options })
        { button.WidthRequest = 44; button.Padding = new Thickness(0); }
        _pageLabel.HorizontalTextAlignment = TextAlignment.Center;
        _pageLabel.VerticalTextAlignment = TextAlignment.Center;
        previous.Clicked += async (_, _) => await RunAsync(async () =>
        {
            _project.ReviewPage = Math.Max(1, _project.ReviewPage - 1);
            await SaveFramesAsync();
        });
        next.Clicked += async (_, _) => await RunAsync(async () =>
        {
            _project.ReviewPage = Math.Min(_pageCount, _project.ReviewPage + 1);
            await SaveFramesAsync();
        });
        options.Clicked += async (_, _) => await RunAsync(ShowCompactPageOptionsAsync);
        var paging = new Grid { ColumnSpacing = 5, ColumnDefinitions =
        {
            new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star),
            new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto)
        } };
        paging.Add(previous, 0, 0); paging.Add(_pageLabel, 1, 0);
        paging.Add(next, 2, 0); paging.Add(options, 3, 0);
        return new VerticalStackLayout { Spacing = 4, Children = { top, paging } };
    }

    private async Task ShowCompactPageOptionsAsync()
    {
        var pageSizePicker = MediaDialogs.StylePicker(new Picker { Title = "Page size",
            ItemsSource = new[] { "12", "24", "48", "96" } });
        pageSizePicker.SelectedItem = (_project.ReviewPageSize is 12 or 24 or 48 or 96
            ? _project.ReviewPageSize : 24).ToString();
        var goPage = MediaDialogs.StyleEntry(new Entry { Placeholder = "Page",
            Keyboard = Keyboard.Numeric, Text = _project.ReviewPage.ToString() });
        var body = new VerticalStackLayout { Spacing = 8, Children =
        {
            MediaDialogs.Label("Page size", ThemeKey.CardText1), pageSizePicker,
            MediaDialogs.Label("Go to page", ThemeKey.CardText1), goPage
        } };
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var apply = MediaDialogs.Button("Apply", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(apply);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(false); };
        apply.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(true); };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Pages", ThemeKey.CardText1, 18), 420, 380);
        if (!await done.Task) return;
        if (int.TryParse(pageSizePicker.SelectedItem as string, out int size))
            _project.ReviewPageSize = size;
        if (int.TryParse((goPage.Text ?? "").ReplaceLineEndings("\n"), out int page))
            _project.ReviewPage = Math.Max(1, page);
        await SaveFramesAsync();
    }

    private static Button FrameIconButton(string icon, string description,
        ThemeKey background = ThemeKey.SecondaryButtonBackground)
    {
        var button = MediaDialogs.Button(icon, background);
        button.FontSize = 17;
        button.Padding = new Thickness(0);
        button.MinimumWidthRequest = 0;
        button.MinimumHeightRequest = 0;
        button.HeightRequest = 32;
        ToolTipProperties.SetText(button, description);
#if WINDOWS
        button.FontFamily = "Segoe UI Emoji";
#endif
#if ANDROID
        button.Behaviors.Add(new TouchBehavior
        {
            LongPressDuration = 500,
            LongPressCommand = new Command(() =>
            {
                Android.Widget.Toast.MakeText(Android.App.Application.Context,
                    description, Android.Widget.ToastLength.Short)?.Show();
            })
        });
#endif
        return button;
    }

    private View CreateTile()
    {
        var tile = new Grid { HeightRequest = _compact ? 152 : 220,
            RowSpacing = 3, RowDefinitions = { new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) } };
        var surround = (new Frame { Padding = 2, CornerRadius = 7, HasShadow = false,
            Content = tile }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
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
        var badge = (new Label { Text = "\u2605 Candidate", Padding = new Thickness(5, 2),
            FontSize = 11, IsVisible = false, HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
            .ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText);
        tile.Add(badge, 0, 0);
        var globalBadge = (new Label { Text = "\u25C6 Global", Padding = new Thickness(5, 2),
            FontSize = 11, IsVisible = false, HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo)
            .ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText);
        tile.Add(globalBadge, 0, 0);
        var source = MediaDialogs.Label("", ThemeKey.PageText2, 11);
        source.MaxLines = 1;
        source.LineBreakMode = LineBreakMode.TailTruncation;
        source.SetBinding(Label.TextProperty, nameof(FrameTile.Source));
        tile.Add(source, 0, 1);
        var buttons = new Grid { ColumnSpacing = 2,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) } };
        var place = FrameIconButton("\u2935", "Place into strip", ThemeKey.SuccessButtonBackground);
        var candidate = FrameIconButton("\u2606", "Frame candidate");
        var global = FrameIconButton("\u2606\u2606", "Global candidate", ThemeKey.HighlightIndigo);
        global.ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        global.FontSize = _compact ? 11 : 14;
        var replace = FrameIconButton("\U0001F504", "Replace a slot", ThemeKey.InfoButtonBackground);
        var branch = FrameIconButton("\U0001F33F", "Branch: new strip with this frame",
            ThemeKey.SuccessButtonBackground);
        void UpdateTileVisual(FrameTile item)
        {
            bool marked = IsCandidate(item.Frame, CandidateActionPositionFor(item.Frame));
            bool globalMarked = IsGlobalCandidate(item.Frame);
            bool canPlace = CanOfferPlace();
            place.IsVisible = canPlace;
            buttons.ColumnDefinitions[0].Width = canPlace ? GridLength.Star : new GridLength(0);
            candidate.Text = marked ? "\u2605" : "\u2606";
            global.Text = globalMarked ? "\u2605\u2605" : "\u2606\u2606";
            replace.IsEnabled = ActiveStrip.Slots.Count > 0;
            badge.IsVisible = marked;
            globalBadge.IsVisible = globalMarked;
            surround.ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty,
                globalMarked ? ThemeKey.HighlightIndigo :
                marked ? ThemeKey.WarningText : ThemeKey.Separator);
        }
        surround.BindingContextChanged += (_, _) =>
        {
            if (surround.BindingContext is FrameTile item)
            {
                item.RefreshVisual = () =>
                {
                    if (ReferenceEquals(surround.BindingContext, item)) UpdateTileVisual(item);
                };
                UpdateTileVisual(item);
            }
        };
        place.BindingContextChanged += (_, _) =>
        {
            if (place.BindingContext is FrameTile item) UpdateTileVisual(item);
        };
        place.Clicked += async (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is FrameTile item)
                await RunAsync(async () =>
                {
                    await PlaceAsync(item.Frame);
                    item.RefreshVisual?.Invoke();
                });
        };
        candidate.BindingContextChanged += (_, _) =>
        {
            if (candidate.BindingContext is FrameTile item) UpdateTileVisual(item);
        };
        candidate.Clicked += async (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is FrameTile item)
                await RunAsync(async () =>
                {
                    await ToggleCandidateAsync(item.Frame);
                    item.RefreshVisual?.Invoke();
                });
        };
        global.BindingContextChanged += (_, _) =>
        {
            if (global.BindingContext is FrameTile item) UpdateTileVisual(item);
        };
        global.Clicked += async (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is FrameTile item)
                await RunAsync(async () =>
                {
                    await ToggleGlobalCandidateAsync(item.Frame);
                    item.RefreshVisual?.Invoke();
                });
        };
        replace.Clicked += async (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is FrameTile item)
                await RunAsync(async () => { await PlaceAsync(item.Frame, replaceOnly: true); });
        };
        branch.Clicked += async (sender, _) =>
        {
            if ((sender as Button)?.BindingContext is FrameTile item)
                await RunAsync(async () => { await BranchAsync(item.Frame); });
        };
        buttons.Add(place, 0, 0);
        buttons.Add(candidate, 1, 0);
        buttons.Add(global, 2, 0);
        buttons.Add(replace, 3, 0);
        buttons.Add(branch, 4, 0);
        tile.Add(buttons, 0, 2);
        return surround;
    }

    private View BuildStripBar()
    {
        if (_compact) return BuildCompactStripBar();
        var card = (new Frame { Padding = 7, CornerRadius = 8, HasShadow = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
        var body = new VerticalStackLayout { Spacing = 4 };
        body.Children.Add(_stripTitle);
        _chooseStart.Clicked += async (_, _) => await RunAsync(ChooseStartFrameAsync);
        body.Children.Add(_chooseStart);
        body.Children.Add(BuildQuotaBar());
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
        Add("Insert blank", InsertBlankAsync);
        Add("Remove", RemoveSelectedAsync);
        Add("Move ←", () => MoveSelectedAsync(-1));
        Add("Move →", () => MoveSelectedAsync(1));
        Add("Duplicate strip", DuplicateStripAsync);
        Add("Rename", RenameStripAsync);
        Add("Notes", EditStripNotesAsync);
        Add("Quota preset", ShowQuotaPresetsAsync);
        Add("Export strip", ExportStripAsync, ThemeKey.SuccessButtonBackground);
        Add("Copy video prompt", CopyVideoPromptAsync, ThemeKey.SuccessButtonBackground);
        Add("Edit video prompt template", EditVideoPromptTemplateAsync);
        body.Children.Add(actions);
        card.Content = body;
        return card;
    }

    private async Task InsertBlankAsync()
    {
        var strip = ActiveStrip;
        int selected = _project.SelectedSlot;
        bool hasSelected = selected >= 0 && selected < strip.Slots.Count;
        var choices = new VerticalStackLayout { Spacing = 5 };
        var done = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void AddChoice(string text, int index, bool enabled, ThemeKey color)
        {
            var button = MediaDialogs.Button(text, color);
            button.IsEnabled = enabled;
            button.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(index);
            };
            choices.Children.Add(button);
        }
        AddChoice("At end", strip.Slots.Count, true, ThemeKey.SuccessButtonBackground);
        AddChoice("Before selected", selected, hasSelected, ThemeKey.SecondaryButtonBackground);
        AddChoice("After selected", selected + 1, hasSelected, ThemeKey.SecondaryButtonBackground);
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(this, choices, cancel,
            MediaDialogs.Label("Insert blank slot", ThemeKey.CardText1, 18), 420, 360);
        int? chosen = await done.Task;
        if (chosen == null) return;
        int slot = chosen.Value;
        int oldCount = strip.Slots.Count;
        int pendingAttempts = slot == oldCount && slot > 0 ? TargetAttempts(slot) : 0;
        if (slot < oldCount)
        {
            foreach (int position in strip.FrameGridAttempts.Keys
                .Where(position => position >= slot).OrderByDescending(position => position).ToList())
            {
                strip.FrameGridAttempts[position + 1] = strip.FrameGridAttempts[position];
                strip.FrameGridAttempts.Remove(position);
            }
            if (strip.ImportTargetPosition >= slot) strip.ImportTargetPosition++;
            if (_project.ReviewTargetStripId == strip.Id && _project.ReviewTargetPosition >= slot)
                _project.ReviewTargetPosition++;
        }
        strip.InsertSlot(slot, null);
        if (slot == oldCount && slot > 0)
        {
            strip.SetAttempts(slot, pendingAttempts);
            strip.FrameGridAttempts[slot] = pendingAttempts;
            strip.CurrentFrameAttempts = strip.FrameGridAttempts.GetValueOrDefault(NextEmptyPosition(strip));
        }
        _project.SelectedSlot = slot;
        await SaveStripAsync();
    }

    private async Task AddStripAsync()
    {
        var strip = _store.NewStripWithLastQuotaChoice(_project,
            $"Story {_project.Strips.Count + 1}");
        _project.Strips.Add(strip);
        _project.ActiveStripId = strip.Id;
        _project.SelectedSlot = -1;
        SelectImportTargetFolder();
        await SaveRefreshAsync();
    }

    private async Task DuplicateStripAsync()
    {
        var original = ActiveStrip;
        var copy = CopyStripContents(original, original.Name + " alternative");
        var defaults = _store.LastQuotaChoice(_project.Username);
        copy.QuotaPresetId = _project.QuotaPresets.Any(item => item.Id == defaults.PresetId)
            ? defaults.PresetId : "";
        copy.BlockPlacingUntilQuota = defaults.BlockPlacing;
        copy.HasQuotaChoice = true;
        _project.Strips.Add(copy); _project.ActiveStripId = copy.Id;
        SelectImportTargetFolder();
        await SaveRefreshAsync();
    }

    private static StoryStrip CopyStripContents(StoryStrip original, string name) => new()
    {
        Name = name, Notes = original.Notes, DerivedFromStripId = original.Id,
        GeneratedFromGridId = original.GeneratedFromGridId,
        Slots = [.. original.Slots], SlotCaptions = [.. original.SlotCaptions],
        SlotAttempts = [.. original.SlotAttempts], StartGridCount = original.StartGridCount,
        FrameQuotaExtra = original.FrameQuotaExtra,
        CurrentFrameAttempts = original.CurrentFrameAttempts,
        ImportTargetPosition = original.ImportTargetPosition,
        FrameGridAttempts = new Dictionary<int, int>(original.FrameGridAttempts),
        StartImageFile = original.StartImageFile,
        QuotaPresetId = original.QuotaPresetId,
        BlockPlacingUntilQuota = original.BlockPlacingUntilQuota,
        HasQuotaChoice = original.HasQuotaChoice
    };

    private async Task RenameStripAsync()
    {
        string? value = await MediaDialogs.TextAsync(this, "Strip name", ActiveStrip.Name);
        if (string.IsNullOrWhiteSpace(value)) return;
        ActiveStrip.Name = value;
        await SaveRefreshAsync();
    }

    private async Task EditStripNotesAsync()
    {
        string? value = await MediaDialogs.TextAsync(this, "Strip notes", ActiveStrip.Notes, true);
        if (value == null) return;
        ActiveStrip.Notes = value;
        await SaveRefreshAsync();
    }

    private View BuildCompactStripBar()
    {
        var card = (new Frame { Padding = 6, CornerRadius = 8, HasShadow = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
        var body = new VerticalStackLayout { Spacing = 4 };
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        _stripTitle.FontSize = 14;
        var toggle = new TapGestureRecognizer();
        toggle.Tapped += (_, _) =>
        {
            _stripCollapsed = !_stripCollapsed;
            if (_slotScroll != null) _slotScroll.IsVisible = !_stripCollapsed;
            actions.IsVisible = !_stripCollapsed;
            RefreshStrip();
        };
        _stripTitle.GestureRecognizers.Add(toggle);
        body.Children.Add(_stripTitle);
        body.Children.Add(BuildQuotaBar());
        _slotScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal,
            HeightRequest = 82, Content = _slots };
        body.Children.Add(_slotScroll);
        void Add(string title, Func<Task> run, ThemeKey color = ThemeKey.SecondaryButtonBackground)
        {
            var button = MediaDialogs.Button(title, color);
            button.FontSize = 12;
            button.Padding = new Thickness(7, 0);
            button.Clicked += async (_, _) => await RunAsync(run);
            actions.Children.Add(button);
        }
        Add("Export strip", ExportStripAsync, ThemeKey.SuccessButtonBackground);
        Add("Copy video prompt", CopyVideoPromptAsync, ThemeKey.SuccessButtonBackground);
        Add("More", ShowStripMoreAsync, ThemeKey.NeutralButtonBackground);
        body.Children.Add(actions);
        card.Content = body;
        return card;
    }

    private async Task ShowStripMoreAsync()
    {
        var items = new List<(string Title, Func<Task> Run)>
        {
            ("+ Strip", AddStripAsync),
            ("Insert blank", InsertBlankAsync),
            ("Remove", RemoveSelectedAsync),
            ("Move ←", () => MoveSelectedAsync(-1)),
            ("Move →", () => MoveSelectedAsync(1)),
            ("Duplicate strip", DuplicateStripAsync),
            ("Rename", RenameStripAsync),
            ("Notes", EditStripNotesAsync),
            ("Quota preset", ShowQuotaPresetsAsync),
            ("Edit video prompt template", EditVideoPromptTemplateAsync)
        };
        if (_chooseStart.IsVisible) items.Insert(1, ("Choose start frame", ChooseStartFrameAsync));
        var body = new VerticalStackLayout { Spacing = 5 };
        var done = new TaskCompletionSource<Func<Task>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        foreach (var (title, run) in items)
        {
            var button = MediaDialogs.Button(title);
            button.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(run);
            };
            body.Children.Add(button);
        }
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        close.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(this, body, close,
            MediaDialogs.Label("Strip actions", ThemeKey.CardText1, 18), 440, 600);
        var selected = await done.Task;
        if (selected != null) await selected();
    }

    private void RefreshAll()
    {
        RefreshStripPicker();
        RefreshFrames();
        RefreshStrip();
    }

    private void RefreshStripPicker()
    {
        _updatingPicker = true;
        _stripPicker.ItemsSource = _project.Strips.Select(strip => strip.Name).ToList();
        _stripPicker.SelectedIndex = _project.Strips.FindIndex(strip => strip.Id == _project.ActiveStripId);
        RefreshImportTargetButton();
        _pageSizePicker.SelectedItem = (_project.ReviewPageSize is 12 or 24 or 48 or 96
            ? _project.ReviewPageSize : 24).ToString();
        _updatingPicker = false;
    }

    private void RefreshFrames()
    {
        RefreshFrameFolders(preserveSelection: true);
        var gridDates = _project.Grids.ToDictionary(grid => grid.Id, grid => grid.ImportedUtc);
        var liveSourceIds = _project.Frames.Where(frame => !frame.IsCandidateCopy)
            .Select(frame => frame.Id).ToHashSet();
        var frames = _project.Frames.Select((frame, index) => (frame, index))
            .Where(item => item.frame.Review != "Rejected")
            .Where(item => _project.ReviewCandidatesOnly
                ? item.frame.IsCandidateCopy &&
                  HasCandidateKey(item.frame, _project.ReviewTargetPosition)
                : (!item.frame.IsCandidateCopy ||
                   !liveSourceIds.Contains(item.frame.CandidateSourceFrameId)) &&
                  (_project.ReviewTargetStripId.Length == 0 ||
                   item.frame.TargetStripId == _project.ReviewTargetStripId &&
                   item.frame.TargetPosition == _project.ReviewTargetPosition))
            .OrderByDescending(item => item.frame.ImportedUtc != default ? item.frame.ImportedUtc :
                gridDates.GetValueOrDefault(item.frame.GridId, DateTime.MinValue))
            .ThenByDescending(item => item.index)
            .Select(item => item.frame).ToList();
        int size = _project.ReviewPageSize is 12 or 24 or 48 or 96 ? _project.ReviewPageSize : 24;
        int pages = Math.Max(1, (frames.Count + size - 1) / size);
        _pageCount = pages;
        _project.ReviewPage = Math.Clamp(_project.ReviewPage, 1, pages);
        _visibleFrameCount = frames.Count;
        UpdatePageLabel();
        _pageFrames = frames.Skip((_project.ReviewPage - 1) * size).Take(size).ToList();
        _visibleTiles = new ObservableCollection<FrameTile>(_pageFrames.Select(frame =>
        {
            string target = frame.TargetPosition < 0 ? "Unsorted" :
                ImportTargetName(frame.TargetPosition);
            string source = $"{target} · R{frame.Row + 1} C{frame.Column + 1}";
            return new FrameTile(frame, _store.ImagePath(_project, frame.ThumbnailFile), source);
        }));
        _frames.ItemsSource = _visibleTiles;
    }

    private void UpdatePageLabel() =>
        _pageLabel.Text = _compact
            ? $"{_project.ReviewPage}/{_pageCount} · {_visibleFrameCount}"
            : $"Page {_project.ReviewPage} of {_pageCount} · {_visibleFrameCount} frames";

    private void RefreshVisibleTile(StoryFrame frame) =>
        _visibleTiles.FirstOrDefault(item => item.Frame.Id == frame.Id)?.RefreshVisual?.Invoke();

    private void RemoveVisibleTile(StoryFrame frame)
    {
        var tile = _visibleTiles.FirstOrDefault(item => item.Frame.Id == frame.Id);
        if (tile == null) return;
        _visibleTiles.Remove(tile);
        _pageFrames.RemoveAll(item => item.Id == frame.Id);
        _visibleFrameCount = Math.Max(0, _visibleFrameCount - 1);
        UpdatePageLabel();
    }

    private void SelectImportTargetFolder()
    {
        _project.ReviewTargetStripId = ActiveStrip.Id;
        _project.ReviewTargetPosition = SelectedImportTargetPosition;
        _project.ReviewCandidatesOnly = false;
        _project.ReviewPage = 1;
    }

    private void RefreshFrameFolders(bool preserveSelection = false)
    {
        var liveSourceIds = _project.Frames.Where(frame => !frame.IsCandidateCopy)
            .Select(frame => frame.Id).ToHashSet();
        var positions = _project.Frames.Where(frame => frame.Review != "Rejected" &&
                frame.TargetStripId == ActiveStrip.Id && frame.TargetPosition >= 0 &&
                (!frame.IsCandidateCopy || !liveSourceIds.Contains(frame.CandidateSourceFrameId)))
            .Select(frame => frame.TargetPosition).Distinct().OrderBy(position => position).ToList();
        if (!positions.Contains(SelectedImportTargetPosition))
            positions.Add(SelectedImportTargetPosition);
        if (preserveSelection && _project.ReviewTargetStripId == ActiveStrip.Id &&
            _project.ReviewTargetPosition >= 0 &&
            !positions.Contains(_project.ReviewTargetPosition))
            positions.Add(_project.ReviewTargetPosition);
        var candidateCounts = _project.Frames.Where(frame => frame.IsCandidateCopy &&
                frame.Review != "Rejected" && frame.TargetStripId == ActiveStrip.Id &&
                frame.TargetPosition >= 0 && HasCandidateKey(frame, frame.TargetPosition))
            .GroupBy(frame => frame.TargetPosition)
            .ToDictionary(group => group.Key, group => group.Count());
        int globalCount = _project.Frames.Count(frame => frame.IsCandidateCopy &&
            frame.TargetStripId == ActiveStrip.Id && frame.Review != "Rejected" &&
            HasCandidateKey(frame, StoryStripStore.GlobalCandidatePosition));
        if (_project.ReviewTargetStripId == ActiveStrip.Id && !_project.ReviewCandidatesOnly &&
            !positions.Contains(_project.ReviewTargetPosition))
        {
            _project.ReviewTargetStripId = "";
            _project.ReviewTargetPosition = -1;
            _project.ReviewCandidatesOnly = false;
        }
        _folderChips.Children.Clear();
        void AddChip(string text, string stripId, int position, bool candidates = false,
            bool global = false)
        {
            bool selected = _project.ReviewTargetStripId == stripId &&
                _project.ReviewTargetPosition == position &&
                _project.ReviewCandidatesOnly == candidates;
            var button = MediaDialogs.Button(text, global ? ThemeKey.HighlightIndigo :
                selected ? ThemeKey.ButtonPrimaryBackground : ThemeKey.SecondaryButtonBackground);
            if (global)
            {
                button.ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
                button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
            }
            button.FontSize = 12;
            button.Padding = new Thickness(8, 0);
            button.HeightRequest = _compact ? 38 : 42;
            button.Clicked += async (_, _) =>
            {
                _project.ReviewTargetStripId = stripId;
                _project.ReviewTargetPosition = position;
                _project.ReviewCandidatesOnly = candidates;
                _project.ReviewPage = 1;
                await SaveFramesAsync();
            };
            _folderChips.Children.Add(button);
        }
        AddChip("All", "", -1);
        if (globalCount > 0)
            AddChip($"◆ Global {globalCount}", ActiveStrip.Id,
                StoryStripStore.GlobalCandidatePosition, true, true);
        foreach (int position in positions.Union(candidateCounts.Keys).OrderBy(value => value))
        {
            string title = position == 0 ? "Start frame" : $"Frame {position + 1}";
            if (positions.Contains(position)) AddChip(title, ActiveStrip.Id, position);
            if (candidateCounts.TryGetValue(position, out int count) && count > 0)
                AddChip($"{title} ★ {count}", ActiveStrip.Id, position, true);
        }
        if (_project.ReviewTargetStripId == ActiveStrip.Id &&
            _project.ReviewTargetPosition >= 0)
            AddChip(_project.ReviewCandidatesOnly ? "★ Candidates only · On" :
                "☆ Candidates only", ActiveStrip.Id, _project.ReviewTargetPosition,
                !_project.ReviewCandidatesOnly);
    }

    private void RefreshStrip()
    {
        var strip = ActiveStrip;
        RefreshImportTargetButton();
        _stripTitle.Text = strip.DerivedFromStripId.Length == 0
            ? $"{strip.Name} · {strip.Slots.Count} slots"
            : $"{strip.Name} · from {_project.Strips.FirstOrDefault(other => other.Id == strip.DerivedFromStripId)?.Name ?? "another strip"} · {strip.Slots.Count} slots";
        if (_compact) _stripTitle.Text += _stripCollapsed ? " ▾" : " ▴";
        _chooseStart.IsVisible = strip.Slots.Count == 0 || strip.Slots[0] == null;
        RefreshQuotaBar();
        _slots.Children.Clear();
        for (int i = 0; i < strip.Slots.Count; i++)
        {
            int index = i;
            var frame = FrameAt(strip.Slots[i]);
            var slot = (new Frame { WidthRequest = _compact ? 68 : 108,
                HeightRequest = _compact ? 76 : 126,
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
            if (strip.AttemptsAt(i) > 0 && content.Children.OfType<Label>().FirstOrDefault() is { } attemptsLabel)
                attemptsLabel.Text += $" · {strip.AttemptsAt(i)} tries";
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
        RefreshFrames();
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { await MediaDialogs.NoticeAsync(this, "Story Builder", ex.Message); }
    }

    private sealed record FrameTile(StoryFrame Frame, string Thumbnail, string Source)
    {
        public Action? RefreshVisual { get; set; }
    }
}
