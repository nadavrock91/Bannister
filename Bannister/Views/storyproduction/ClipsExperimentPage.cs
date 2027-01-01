using Bannister.Models;
using Bannister.Services;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Bannister.Views;

public partial class ClipsExperimentPage : Bannister.Views.ModeThemedPage
{
    private readonly ClipsExperimentService _service;
    private readonly AuthService _auth;
    private Grid _root = null!;
    private VerticalStackLayout _content = null!;
    private ScrollView _contentScroll = null!;
    private HorizontalStackLayout _tabs = null!;
    private Editor _nameEntry = null!;
    private Editor _totalPostsEntry = null!;
    private Editor _titleEntry = null!;
    private Editor _conceptEntry = null!;
    private DatePicker _datePicker = null!;
    private List<ClipsExperimentPlatform> _platforms = new();
    private List<ClipsExperimentItem> _experimentItems = new();
    private readonly HashSet<string> _expandedPostGroups = new();
    private readonly HashSet<string> _expandedExperimentSections = new();
    private readonly HashSet<int> _expandedExperimentPrompts = new();
    private readonly HashSet<string> _expandedPromptSteps = new(StringComparer.Ordinal);
    private Dictionary<int, List<ClipsExperimentPrompt>> _promptEntriesByItem = new();
    private readonly HashSet<int> _selectedPostIds = new();
    private Button? _assignSelectedPostsButton;
    private VerticalStackLayout? _experimentSummaryContainer;
    private bool _postSelectionMode;
    private string _activeTab = "Posts";
    private bool _busy;
    private bool _refreshing;
    private readonly Dictionary<(string Track, string Tab), double> _viewScroll = new();
    private string _renderedTrack = "", _renderedTab = "";
    private ContentView? _postSummaryRegion, _postListRegion, _postAveragesRegion;
    private List<ClipsPost> _visiblePosts = [];
    private List<ClipsExperimentItem> _visiblePostExperiments = [];
    private event Action? PostSelectionChanged;
    private bool _returningFromConsult;
    private string _track = VideoExperimentTracks.VisualStories;
    private Picker _trackPicker = null!;
    private string TrackLabel => VideoExperimentTracks.Label(_track);
    private string TrackContext(string text) => _redact($"Video Experiments - track: {TrackLabel}. Use only this track's evidence.\n\n{text}");
    private Func<string, string> _redact = text => text;
    private List<ClipsPost> _cachedPosts = [];
    private Dictionary<int, List<ClipsPostPlatformData>> _cachedPlatformData = [];
    private readonly HashSet<int> _expandedExperimentPosts = [];

    private void RestoreScroll(double y) => Dispatcher.Dispatch(async () =>
    { await Task.Yield(); await _contentScroll.ScrollToAsync(0, y, false); });

    private View ExperimentLabelCell(ClipsExperimentItem item, bool outlier)
    {
        var cell = new Grid { WidthRequest = 340, MaximumWidthRequest = 340, Padding = 7,
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
        Label Part(string text) => new Label { Text = text, FontSize = 12, MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center }
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        cell.Add(Part($"Exp {item.Number} · "), 0, 0);
        cell.Add(Part(Regex.Replace(_redact(item.Title), @"\s+", " ").Trim()), 1, 0);
        cell.Add(Part(outlier ? " · outlier" : ""), 2, 0);
        ToolTipProperties.SetText(cell, _redact(item.Title));
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            ViewportPopupHandle? popup = null;
            var close = MakeButton("Close", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
            close.Clicked += (_, _) => popup?.Close();
            popup = ViewportPopup.Show(this, new Label { Text = _redact(item.Title + "\n\n" + item.Description),
                LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                close, new Label { Text = $"Exp {item.Number}", FontSize = 18 }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 700, 700);
        };
        cell.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(cell, $"Exp {item.Number}. Tap for the full step chain.");
        return cell;
    }

    private string ExperimentCaption(ClipsExperimentItem item, bool outlier)
    {
        string name = Regex.Replace(_redact(item.Title), @"\s+", " ").Trim();
        if (name.Length > 45) name = name[..45] + "…";
        return $"Exp {item.Number} · {name}" + (outlier ? " · outlier" : "");
    }

    private View WideGrid(View grid)
    {
        // The rows have natural height inside the one vertical page scroll. This viewer
        // owns horizontal scrolling only; no fixed height or nested vertical viewport.
        var horizontal = new ScrollView { Orientation = ScrollOrientation.Horizontal,
            HorizontalOptions = LayoutOptions.Fill, HorizontalScrollBarVisibility = ScrollBarVisibility.Always,
            VerticalScrollBarVisibility = ScrollBarVisibility.Never, Content = grid };
#if WINDOWS
        Microsoft.UI.Xaml.UIElement? wheelSource = null;
        Microsoft.UI.Xaml.Input.PointerEventHandler wheel = (_, args) =>
        {
            if (_contentScroll.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.ScrollViewer page ||
                horizontal.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.ScrollViewer wide) return;
            var properties = args.GetCurrentPoint(wheelSource).Properties;
            double delta = properties.MouseWheelDelta;
            bool across = properties.IsHorizontalMouseWheel ||
                (args.KeyModifiers & global::Windows.System.VirtualKeyModifiers.Shift) != 0;
            if (across)
                wide.ChangeView(Math.Clamp(wide.HorizontalOffset + (properties.IsHorizontalMouseWheel ? delta : -delta),
                    0, wide.ScrollableWidth), null, null, true);
            else
                page.ChangeView(null, Math.Clamp(page.VerticalOffset - delta, 0, page.ScrollableHeight), null, true);
            args.Handled = true;
        };
        void Detach()
        {
            wheelSource?.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, wheel);
            wheelSource = null;
        }
        void Attach()
        {
            Detach();
            wheelSource = grid.Handler?.PlatformView as Microsoft.UI.Xaml.UIElement;
            // Listen on the grid content, before the enclosing horizontal ScrollViewer
            // consumes the bubbling wheel event. Handled child events must reach us too.
            wheelSource?.AddHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, wheel, true);
            if (horizontal.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ScrollViewer wide)
            {
                wide.VerticalScrollMode = Microsoft.UI.Xaml.Controls.ScrollMode.Disabled;
                wide.VerticalScrollBarVisibility = Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Disabled;
                wide.IsVerticalScrollChainingEnabled = true;
            }
        }
        grid.HandlerChanging += (_, _) => Detach();
        grid.HandlerChanged += (_, _) => Attach();
        horizontal.HandlerChanged += (_, _) => Attach();
        grid.Loaded += (_, _) => Attach();
        grid.Unloaded += (_, _) => Detach();
#endif
        return horizontal;
    }

    private View ExperimentPosts(ClipsExperimentItem item)
    {
        var host = new VerticalStackLayout { Spacing = 6 };
        var posts = _cachedPosts.Where(p => p.ExperimentItemId == item.Id).OrderByDescending(p => p.PostedDate).ToList();
        bool expanded = _expandedExperimentPosts.Contains(item.Id), built = false;
        var toggle = MakeButton("", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
        var details = new VerticalStackLayout { Spacing = 8 };
        void Update()
        {
            toggle.Text = $"{(expanded ? "▼" : "▶")} Posts ({posts.Count})";
            if (expanded && !built)
            {
                foreach (var post in posts) details.Children.Add(BuildPostCard(post, _experimentItems, _cachedPlatformData));
                if (posts.Count == 0) details.Children.Add(new Label { Text = "No posts recorded yet." }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                built = true;
            }
            details.IsVisible = expanded;
        }
        toggle.Clicked += (_, _) =>
        {
            double y = _contentScroll.ScrollY;
            expanded = !expanded;
            if (expanded) _expandedExperimentPosts.Add(item.Id); else _expandedExperimentPosts.Remove(item.Id);
            Update(); RestoreScroll(y);
        };
        host.Children.Add(toggle); host.Children.Add(details); Update();
        return host;
    }
    private int? _scrollToExperimentItemId;

    public ClipsExperimentPage(ClipsExperimentService service, AuthService auth)
    {
        _service = service;
        _auth = auth;
        Title = "Video Experiments";
        _track = Preferences.Default.Get("video_experiments_track_" + _auth.CurrentUsername, 0) == 1
            ? VideoExperimentTracks.Vlogs : VideoExperimentTracks.VisualStories;

        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Keep unsaved experiment fields and popup editors intact across the round trip.
        if (_returningFromConsult) { _returningFromConsult = false; return; }
        await RefreshAsync();
    }

    private void BuildUI()
    {
        _root = new Grid
        {
            Padding = 20,
            RowSpacing = 12,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
        };
        _trackPicker = new Picker { Title = "Track", ItemsSource = new[] { "Visual stories", "Vlogs" },
            SelectedIndex = _track == VideoExperimentTracks.Vlogs ? 1 : 0 };
        _trackPicker.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        _trackPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (_busy || _refreshing || _pendingCorrelationWrites > 0)
            { _trackPicker.SelectedIndex = _track == VideoExperimentTracks.Vlogs ? 1 : 0; return; }
            _track = _trackPicker.SelectedIndex == 1 ? VideoExperimentTracks.Vlogs : VideoExperimentTracks.VisualStories;
            Preferences.Default.Set("video_experiments_track_" + _auth.CurrentUsername, _trackPicker.SelectedIndex);
            _selectedPostIds.Clear(); _expandedPostGroups.Clear(); _expandedExperimentSections.Clear();
            _expandedExperimentPrompts.Clear(); _expandedPromptSteps.Clear(); _expandedExperimentPosts.Clear();
            _experimentItems.Clear(); _promptEntriesByItem.Clear(); _cachedPosts.Clear(); _cachedPlatformData.Clear();
            _postSelectionMode = false; _scrollToExperimentItemId = null;
            await RefreshAsync();
        };
        _root.Add(new VerticalStackLayout { Spacing = 4, Children = {
            new Label { Text = "Compare video experiments within separate tracks.", FontSize = 14 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1), _trackPicker } }, 0, 0);
        _tabs = new HorizontalStackLayout { Spacing = 6 };
        BuildTabs();
        _root.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _tabs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Always }, 0, 1);
        _content = new VerticalStackLayout { Spacing = 12 };
        _contentScroll = new ScrollView
        {
            Content = _content
        };
        _root.Add(_contentScroll, 0, 2);
        Content = _root;
    }

    private void BuildTabs()
    {
        if (_tabs.Children.Count > 0)
        {
            foreach (var button in _tabs.Children.OfType<Button>())
                button.ThemeColor(VisualElement.BackgroundColorProperty, button.Text == _activeTab ? ThemeKey.ButtonPrimaryBackground : ThemeKey.Separator)
                    .ThemeColor(Button.TextColorProperty, button.Text == _activeTab ? ThemeKey.ButtonPrimaryText : ThemeKey.CardText2);
            return;
        }
        foreach (var tab in new[] { "Posts", "Data Points", "Experiments", "Suspected correlations" })
        {
            var selectedTab = tab;
            var button = MakeButton(
                tab,
                tab == _activeTab ? ThemeKey.ButtonPrimaryBackground : ThemeKey.Separator,
                tab == _activeTab ? ThemeKey.ButtonPrimaryText : ThemeKey.CardText2);
            button.Clicked += async (_, _) =>
            {
                if (_refreshing || _busy || _pendingCorrelationWrites > 0) return;
                _activeTab = selectedTab;
                BuildTabs();
                await RefreshAsync();
            };
            _tabs.Children.Add(button);
        }
    }

    private async Task RefreshAsync()
    {
        if (_busy || _refreshing || _pendingCorrelationWrites > 0) return;
        if (_renderedTrack.Length > 0) _viewScroll[(_renderedTrack, _renderedTab)] = _contentScroll.ScrollY;
        // Build offscreen while the old content remains attached; commit one ready view.
        _refreshing = true; _trackPicker.IsEnabled = _tabs.IsEnabled = _contentScroll.IsEnabled = false;
        _content = new VerticalStackLayout { Spacing = 12 };
        _postSummaryRegion = _postListRegion = _postAveragesRegion = null;
        try
        {
            await _service.InitAsync();
            if (!await _service.HasTrackSchemaAsync())
            {
                _content.Children.Clear();
                _content.Children.Add(new Label { Text = "Video Experiments needs a fresh sync from your primary device.", FontSize = 16 }
                    .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
                return;
            }
            var experiment = await _service.GetActiveExperimentAsync(_track);
            _platforms = experiment != null ? await _service.GetPlatformsAsync(experiment.Id) : new();
            _content.Children.Clear();
            _experimentSummaryContainer = null;

            if (experiment == null)
            {
                BuildCreateExperimentSection();
                return;
            }

            _redact = await ConsultJarvisFlow.RedactorAsync(this, _auth.CurrentUsername);
            var posts = await _service.GetPostsAsync(experiment.Id);
            _cachedPosts = posts;
            _cachedPlatformData = (await _service.GetPlatformDataForExperimentAsync(experiment.Id)).GroupBy(d => d.PostId).ToDictionary(g => g.Key, g => g.ToList());
            BuildHeader(experiment, posts);
            if (_activeTab == "Data Points")
            {
                await BuildDataPointsTabAsync(experiment);
            }
            else if (_activeTab == "Suspected correlations")
            {
                await BuildCorrelationsTabAsync(experiment);
            }
            else if (_activeTab == "Experiments")
            {
                await BuildExperimentsTabAsync(experiment, posts);
            }
            else
            {
                _experimentItems = await _service.GetExperimentItemsAsync(_auth.CurrentUsername, experiment.Id);
                var experimentItems = _experimentItems;
                var activeItem = await _service.GetActiveExperimentItemAsync(_auth.CurrentUsername, experiment.Id);
                var postsTabExperimentItems = GetPostsTabExperimentItems(experimentItems, activeItem);
                var allExperimentIds = experimentItems.Select(item => item.Id).ToHashSet();
                var postsTabExperimentIds = postsTabExperimentItems.Select(item => item.Id).ToHashSet();
                var postsTabPosts = posts.Where(post =>
                        !post.ExperimentItemId.HasValue ||
                        !allExperimentIds.Contains(post.ExperimentItemId.Value) ||
                        postsTabExperimentIds.Contains(post.ExperimentItemId.Value))
                    .ToList();
                var allPlatformData = _cachedPlatformData.Values.SelectMany(rows => rows).ToList();
                var platformDataByPost = allPlatformData
                    .GroupBy(data => data.PostId)
                    .ToDictionary(group => group.Key, group => group.ToList());
                _visiblePosts = postsTabPosts;
                _visiblePostExperiments = postsTabExperimentItems;
                var experimentStatistics = await _service.GetExperimentItemStatisticsAsync(_auth.CurrentUsername, experiment.Id);
                _postSummaryRegion = new ContentView();
                _content.Children.Add(_postSummaryRegion);
                await RenderPostRegionAsync(_postSummaryRegion, () => {
                    BuildActiveItemBanner(activeItem);
                    BuildExperimentSummaryTable(postsTabExperimentItems, experimentStatistics);
                    return Task.CompletedTask;
                });
                BuildNewPostSection(experiment, postsTabExperimentItems);
                _postListRegion = new ContentView(); _content.Children.Add(_postListRegion);
                await RenderPostRegionAsync(_postListRegion, () => {
                    BuildPostsSection(experiment, postsTabPosts, postsTabExperimentItems, experimentItems, platformDataByPost);
                    return Task.CompletedTask;
                });
                _postAveragesRegion = new ContentView(); _content.Children.Add(_postAveragesRegion);
                await RenderPostRegionAsync(_postAveragesRegion, () => BuildAveragesSectionAsync(experiment, postsTabPosts));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Load failed: {ex}");
            _content.Children.Clear();
            _content.Children.Add(new Label { Text = "Could not load Video Experiments. " + _redact(ex.Message), FontSize = 16 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        }
        finally {
            _contentScroll.Content = _content;
            _renderedTrack = _track; _renderedTab = _activeTab;
            _refreshing = false;
            _trackPicker.IsEnabled = _tabs.IsEnabled = _contentScroll.IsEnabled = true;
            RestoreScroll(_viewScroll.GetValueOrDefault((_track, _activeTab)));
        }
    }

    private async Task ConsultTrackAsync(string key, string topic, string context,
        string replyFormat, Func<string, string?> validate, Func<string, Task> apply)
    {
        string track = _track;
        string? Validate(JsonElement result) => result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("response", out var response) ||
            response.ValueKind != JsonValueKind.String ? "The recommendation needs a response string." :
            validate(response.GetString() ?? "");
        _returningFromConsult = true;
        try
        {
        await Navigation.PushAsync(new ConsultJarvisPage(new ConsultJarvisRequest(
            Username: _auth.CurrentUsername, SessionKey: $"video-experiments:{track}:{key}",
            Topic: $"Video Experiments / {TrackLabel}: {topic}", Context: TrackContext(context),
            PointIds: [], IncludeFocus: false,
            RecommendationSchema: "Return a JSON object with a response string. Its contents must follow this format:\n" + replyFormat,
            ValidateRecommendation: Validate,
            FormatRecommendation: result => new[] { _redact(result.GetProperty("response").GetString() ?? "") },
            ApplyRecommendationLabel: "Review in Video Experiments",
            ApplyRecommendation: async result =>
            {
                if (_service.IsReadOnly || _track != track)
                    throw new InvalidOperationException("Return to the original track on your primary device to apply this recommendation.");
                await apply(result.GetProperty("response").GetString() ?? "");
            })));
        }
        catch { _returningFromConsult = false; throw; }
    }

    private void BuildActiveItemBanner(ClipsExperimentItem? activeItem)
    {
        _content.Children.Add((new Label
        {
            Text = "Currently Running:",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 4)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        _content.Children.Add((new Label
        {
            Text = activeItem?.Title ?? "No active experiment",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, activeItem == null ? ThemeKey.CardText2 : ThemeKey.InfoText, ThemeKey.PageText1));
        if (activeItem != null)
        {
            _content.Children.Add((new Label
            {
                Text = FormatDateRange(activeItem),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
            AddPastEndDateNote(_content, activeItem, onCard: false);
        }
    }

    private static List<ClipsExperimentItem> GetPostsTabExperimentItems(
        IEnumerable<ClipsExperimentItem> experimentItems,
        ClipsExperimentItem? activeItem)
    {
        return experimentItems
            .Where(item =>
                item.Status == ClipsExperimentItemStatus.Running ||
                item.Status == ClipsExperimentItemStatus.Completed)
            .OrderByDescending(item => item.Id == activeItem?.Id)
            .ThenByDescending(item => item.StartDate.HasValue || item.EndDate.HasValue)
            .ThenByDescending(item => item.StartDate ?? item.EndDate)
            .ThenByDescending(item => item.CreatedDate)
            .ToList();
    }

    private void BuildExperimentSummaryTable(
        IReadOnlyList<ClipsExperimentItem> experimentItems,
        IReadOnlyList<ClipsExperimentItemStatistics> statistics,
        VerticalStackLayout? existingContainer = null)
    {
        var container = existingContainer ?? new VerticalStackLayout { Spacing = 4 };
        container.Children.Clear();
        if (existingContainer == null)
        {
            _experimentSummaryContainer = container;
            _content.Children.Add(container);
        }
        container.Children.Add((new Label
        {
            Text = "Experiment Summary",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 4)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        var visibleIds = experimentItems.Select(item => item.Id).ToHashSet();
        var statisticsByExperiment = statistics
            .Where(item => visibleIds.Contains(item.Experiment.Id))
            .ToDictionary(item => item.Experiment.Id);
        var platforms = statisticsByExperiment.Values
            .SelectMany(item => item.Platforms)
            .Select(item => item.Platform)
            .GroupBy(platform => platform.Id)
            .Select(group => group.First())
            .OrderBy(platform => platform.SortOrder)
            .ThenBy(platform => platform.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var summaryRows = experimentItems
            .OrderByDescending(item => item.StartDate.HasValue || item.EndDate.HasValue)
            .ThenByDescending(item => item.StartDate ?? item.EndDate)
            .ThenByDescending(item => item.CreatedDate)
            .Select(item =>
            {
                statisticsByExperiment.TryGetValue(item.Id, out var itemStatistics);
                var platformStats = itemStatistics?.Platforms
                    .ToDictionary(platform => platform.Platform.Id)
                    ?? new Dictionary<int, ClipsExperimentPlatformStatistics>();
                var platformsWithViews = platformStats.Values
                    .Where(platform => platform.AllPosts.PostsWithViews > 0)
                    .ToList();
                long? totalViews = platformsWithViews.Count == 0
                    ? null
                    : platformsWithViews.Sum(platform => platform.AllPosts.TotalViews);
                double? averageViews = totalViews.HasValue && itemStatistics?.PostCount > 0
                    ? totalViews.Value / (double)itemStatistics.PostCount
                    : null;
                var retentionValues = platformStats.Values
                    .Where(platform => platform.AllPosts.AverageRetention10s.HasValue)
                    .Select(platform => platform.AllPosts.AverageRetention10s!.Value)
                    .ToList();
                return new ExperimentSummaryRow(
                    item,
                    itemStatistics?.PostCount ?? 0,
                    totalViews,
                    averageViews,
                    retentionValues.Count == 0 ? null : retentionValues.Average(),
                    platformStats,
                    platformStats.Values.Any(platform => platform.Outliers.Count > 0));
            })
            .ToList();

        var headers = new List<string>
        {
            "Experiment",
            "Dates",
            "Posts",
            "Total views",
            "Avg views per post",
            "Avg 10s retention"
        };
        foreach (var platform in platforms)
        {
            headers.Add($"{platform.Name} views");
            headers.Add($"{platform.Name} 10s");
        }

        var rows = summaryRows.Select(row =>
        {
            var values = new List<string>
            {
                ExperimentCaption(row.Experiment, row.HasOutlier),
                FormatDateRange(row.Experiment),
                row.PostCount.ToString(CultureInfo.InvariantCulture),
                FormatGridNumber(row.TotalViews),
                FormatGridNumber(row.AverageViewsPerPost),
                FormatGridPercent(row.AverageRetention10s)
            };
            foreach (var platform in platforms)
            {
                row.Platforms.TryGetValue(platform.Id, out var platformStatistics);
                values.Add(platformStatistics?.AllPosts.PostsWithViews > 0
                    ? platformStatistics.AllPosts.TotalViews.ToString("N0")
                    : "");
                values.Add(FormatGridPercent(platformStatistics?.AllPosts.AverageRetention10s));
            }
            return values;
        }).ToList();

        var builder = DataGridView.Create(headers, rows)
            .WithHeaderStyle(
                ThemeKey.ButtonPrimaryBackground,
                ThemeKey.ButtonPrimaryText)
            .WithAlternateRowColor(AppColors.Get(ThemeKey.RowAltBackground))
            .WithColumnWidths(90, 240)
            .WithWrappedColumn("Experiment", 340)
            .WithCellView((row, column) => column == 0 ? ExperimentLabelCell(summaryRows[row].Experiment,
                summaryRows[row].HasOutlier) : null)
            .WithCellPadding(7)
            .WithFontSize(12, 12)
            .WithPageSize(0)
            .WithSortableNumberColumn("Experiment", index => summaryRows[index].Experiment.Number)
            .WithSortableDateColumn("Dates", index =>
                summaryRows[index].Experiment.StartDate ?? summaryRows[index].Experiment.EndDate)
            .WithSortableNumberColumn("Posts", index => summaryRows[index].PostCount)
            .WithSortableNumberColumn("Total views", index => summaryRows[index].TotalViews)
            .WithSortableNumberColumn("Avg views per post", index => summaryRows[index].AverageViewsPerPost)
            .WithSortableNumberColumn("Avg 10s retention", index => summaryRows[index].AverageRetention10s);
        foreach (var platform in platforms)
        {
            var platformId = platform.Id;
            builder.WithSortableNumberColumn($"{platform.Name} views", index =>
                summaryRows[index].Platforms.TryGetValue(platformId, out var value) &&
                value.AllPosts.PostsWithViews > 0
                    ? value.AllPosts.TotalViews
                    : null);
            builder.WithSortableNumberColumn($"{platform.Name} 10s", index =>
                summaryRows[index].Platforms.TryGetValue(platformId, out var value)
                    ? value.AllPosts.AverageRetention10s
                    : null);
        }

        var dataGrid = builder.Build();
        container.Children.Add(WideGrid(dataGrid.GridView));
    }

    private async Task RefreshExperimentSummaryAsync()
    {
        if (_experimentSummaryContainer == null || _activeTab != "Posts") return;
        var experiment = await _service.GetActiveExperimentAsync(_track);
        if (experiment == null) return;
        var experimentItems = await _service.GetExperimentItemsAsync(
            _auth.CurrentUsername,
            experiment.Id);
        var activeItem = await _service.GetActiveExperimentItemAsync(
            _auth.CurrentUsername,
            experiment.Id);
        var visibleItems = GetPostsTabExperimentItems(experimentItems, activeItem);
        var statistics = await _service.GetExperimentItemStatisticsAsync(
            _auth.CurrentUsername,
            experiment.Id);
        double y = _contentScroll.ScrollY;
        if (_postSummaryRegion != null)
            await RenderPostRegionAsync(_postSummaryRegion, () => {
                BuildActiveItemBanner(activeItem); BuildExperimentSummaryTable(visibleItems, statistics);
                return Task.CompletedTask;
            });
        else BuildExperimentSummaryTable(visibleItems, statistics, _experimentSummaryContainer);
        RestoreScroll(y);
    }

    private static string FormatGridNumber(double? value) =>
        value.HasValue ? value.Value.ToString("N1").TrimEnd('0').TrimEnd('.') : "";

    private static string FormatGridNumber(long? value) =>
        value.HasValue ? value.Value.ToString("N0") : "";

    private static string FormatGridPercent(double? value) =>
        value.HasValue ? $"{value.Value:0.#}%" : "";

    private void BuildCreateExperimentSection()
    {
        _content.Children.Add((new Label
        {
            Text = "No active experiment",
            FontSize = 17,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        _nameEntry = MakeEntry("Experiment name, e.g. Hook Concepts Q4");
        _totalPostsEntry = MakeEntry("Target posts", true);
        _content.Children.Add(_nameEntry);
        _content.Children.Add(_totalPostsEntry);
        var create = MakeButton("Create Experiment", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        create.Clicked += async (_, _) =>
        {
            if (_busy || string.IsNullOrWhiteSpace(_nameEntry.Text)) return;
            int total = int.TryParse(_totalPostsEntry.Text, out var parsed) && parsed > 0 ? parsed : 10;
            _busy = true;
            try
            {
                await _service.SaveExperimentAsync(new ClipsExperiment
                {
                    Track = _track,
                    Name = _nameEntry.Text.Trim(),
                    TotalPosts = total,
                    CreatedDate = DateTime.UtcNow
                });
            }
            finally { _busy = false; }
            await RefreshAsync();
        };
        create.IsVisible = !_service.IsReadOnly;
        _nameEntry.IsReadOnly = _service.IsReadOnly; _totalPostsEntry.IsReadOnly = _service.IsReadOnly;
        _content.Children.Add(create);
    }

    private void BuildHeader(ClipsExperiment experiment, List<ClipsPost> posts)
    {
        int completed = posts.Count(IsComplete);
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        header.Add(new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                (new Label { Text = experiment.Name, FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                (new Label { Text = $"{completed} of {experiment.TotalPosts} posts completed", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2)
            }
        }, 0, 0);
        if (completed >= experiment.TotalPosts && experiment.TotalPosts > 0)
        {
            var archive = MakeButton("Archive", ThemeKey.Separator, ThemeKey.CardText2);
            archive.Clicked += async (_, _) =>
            {
                if (!await DisplayAlert("Archive Experiment", "Archive this clips experiment?", "Archive", "Cancel")) return;
                experiment.IsArchived = true;
                await _service.SaveExperimentAsync(experiment);
                await RefreshAsync();
            };
            header.Add(archive, 1, 0);
        }
        _content.Children.Add(header);

        var platformRow = new HorizontalStackLayout { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var platform in _platforms)
        {
            var currentPlatform = platform;
            var chip = MakeButton(currentPlatform.Name, ThemeKey.InfoBackground, ThemeKey.InfoText);
            chip.FontSize = 11;
            chip.HeightRequest = 30;
            chip.Clicked += async (_, _) =>
            {
                if (!await DisplayAlert(
                        "Remove Platform",
                        $"Remove '{currentPlatform.Name}' and all its data?",
                        "Remove",
                        "Cancel")) return;
                await _service.DeletePlatformAsync(currentPlatform.Id);
                await RefreshAsync();
            };
            platformRow.Children.Add(chip);
        }
        var addPlatformButton = MakeButton("+ Platform", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        addPlatformButton.FontSize = 11;
        addPlatformButton.HeightRequest = 30;
        addPlatformButton.Clicked += async (_, _) =>
        {
            var name = await DisplayPromptAsync(
                "Add Platform",
                "Platform name (e.g. YouTube, TikTok):",
                initialValue: "YouTube");
            if (string.IsNullOrWhiteSpace(name)) return;
            await _service.SavePlatformAsync(new ClipsExperimentPlatform
            {
                ExperimentId = experiment.Id,
                Name = name.Trim(),
                SortOrder = _platforms.Count,
                CreatedDate = DateTime.UtcNow
            });
            await RefreshAsync();
        };
        platformRow.Children.Add(addPlatformButton);
        _content.Children.Add(platformRow);
    }

    private void BuildNewPostSection(
        ClipsExperiment experiment,
        List<ClipsExperimentItem> assignableExperimentItems)
    {
        if (_service.IsReadOnly) return;
        _content.Children.Add((new Label
        {
            Text = "New Post",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        _titleEntry = MakeEntry("Post title");
        _conceptEntry = MakeEntry("Hook concept");
        _datePicker = new DatePicker { Date = DateTime.Today, Format = "dd MMM yyyy", HorizontalOptions = LayoutOptions.Start };
        _content.Children.Add(_titleEntry);
        _content.Children.Add(_conceptEntry);
        _content.Children.Add(_datePicker);
        var lengthFields = CreateVideoLengthFields(null);
        _content.Children.Add(lengthFields.Body);

        // Per-platform stat entries
        var platformStatRows = new Dictionary<int, (Editor r10, Editor r20, Editor r30, Editor views)>();
        foreach (var platform in _platforms)
        {
            _content.Children.Add((new Label
            {
                Text = platform.Name,
                FontSize = 12,
                Margin = new Thickness(0, 6, 0, 0)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
            var row = new HorizontalStackLayout { Spacing = 6 };
            var r10 = MakeEntry("10s%", true);
            var r20 = MakeEntry("20s%", true);
            var r30 = MakeEntry("30s%", true);
            var views = MakeEntry("Views", true);
            foreach (var e in new[] { r10, r20, r30, views })
            {
                e.WidthRequest = 80;
                row.Children.Add(e);
            }
            _content.Children.Add(row);
            platformStatRows[platform.Id] = (r10, r20, r30, views);
        }

        // Assign experiment inline
        var assignLabel = (new Label
        {
            Text = "No experiment assigned",
            FontSize = 11,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);
        var assignBtn = MakeButton("Assign Experiment", ThemeKey.InfoBackground, ThemeKey.InfoText);
        assignBtn.FontSize = 12;
        assignBtn.Clicked += async (_, _) =>
        {
            var selected = await ChooseExperimentAsync(assignableExperimentItems);
            if (selected == null) return;
            if (_busy || string.IsNullOrWhiteSpace(_titleEntry.Text) || string.IsNullOrWhiteSpace(_conceptEntry.Text))
            {
                assignLabel.Text = "Fill in title and concept first";
                return;
            }
            if (!lengthFields.TryRead(out var videoLength)) return;
            _busy = true;
            try
            {
                var post = new ClipsPost
                {
                    ExperimentId = experiment.Id,
                    Title = _titleEntry.Text.Trim(),
                    Concept = _conceptEntry.Text.Trim(),
                    VideoLengthSeconds = videoLength,
                    PostedDate = _datePicker.Date,
                    ExperimentItemId = selected.Id
                };
                await _service.SavePostAsync(post);
                foreach (var platform in _platforms)
                {
                    if (!platformStatRows.TryGetValue(platform.Id, out var row)) continue;
                    double? Parse(Editor e) => double.TryParse(e.Text, out var v) ? v : null;
                    var r10v = Parse(row.r10);
                    var r20v = Parse(row.r20);
                    var r30v = Parse(row.r30);
                    var viewsv = Parse(row.views);
                    if (r10v == null && r20v == null && r30v == null && viewsv == null) continue;
                    await _service.SavePostPlatformDataAsync(new ClipsPostPlatformData
                    {
                        PostId = post.Id,
                        PlatformId = platform.Id,
                        Retention10s = r10v,
                        Retention20s = r20v,
                        Retention30s = r30v,
                        TotalViews = (int?)viewsv
                    });
                }
            }
            finally { _busy = false; }
            _titleEntry.Text = _conceptEntry.Text = "";
            _datePicker.Date = DateTime.Today;
            lengthFields.Reset();
            foreach (var fields in platformStatRows.Values)
                fields.r10.Text = fields.r20.Text = fields.r30.Text = fields.views.Text = "";
            assignLabel.Text = "No experiment assigned";
            await RefreshPostSectionsAsync();
        };
        assignBtn.IsVisible = !_service.IsReadOnly;
        _content.Children.Add(assignBtn);
        _content.Children.Add(assignLabel);
    }

    private void BuildPostsSection(
        ClipsExperiment experiment,
        List<ClipsPost> posts,
        List<ClipsExperimentItem> visibleExperimentItems,
        List<ClipsExperimentItem> allExperimentItems,
        Dictionary<int, List<ClipsPostPlatformData>> platformDataByPost)
    {
        _content.Children.Add((new Label
        {
            Text = $"Posts ({posts.Count})",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        if (posts.Count == 0)
        {
            _content.Children.Add((new Label { Text = "No posts recorded yet.", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
        }

        _content.Children.Add(BuildPostsOverview(posts, allExperimentItems, platformDataByPost));

        var toggleSelection = MakeButton(
            _postSelectionMode ? "Exit Selection" : "Select Posts",
            _postSelectionMode ? ThemeKey.NeutralButtonBackground : ThemeKey.InfoBackground,
            _postSelectionMode ? ThemeKey.CardText2 : ThemeKey.InfoText);
        toggleSelection.HorizontalOptions = LayoutOptions.Start;
        toggleSelection.Clicked += async (_, _) =>
        {
            _postSelectionMode = !_postSelectionMode;
            _selectedPostIds.Clear();
            await RefreshPostListAsync();
        };
        _content.Children.Add(toggleSelection);

        if (_postSelectionMode)
        {
            var selectAll = MakeButton("Select All", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
            selectAll.HorizontalOptions = LayoutOptions.Start;
            selectAll.Clicked += async (_, _) =>
            {
                foreach (var post in posts)
                    _selectedPostIds.Add(post.Id);
                PostSelectionChanged?.Invoke();
                UpdateAssignSelectedPostsButton();
                await Task.CompletedTask;
            };
            _content.Children.Add(selectAll);

            _assignSelectedPostsButton = MakeButton("Assign 0 Posts to Experiment", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
            _assignSelectedPostsButton.IsEnabled = false;
            _assignSelectedPostsButton.Clicked += async (_, _) =>
            {
                var selectedExperiment = await ChooseExperimentAsync(visibleExperimentItems);
                if (selectedExperiment == null) return;

                var selectedPosts = posts.Where(post => _selectedPostIds.Contains(post.Id)).ToList();
                foreach (var selectedPost in selectedPosts)
                {
                    selectedPost.ExperimentItemId = selectedExperiment.Id;
                    await _service.SavePostAsync(selectedPost);
                }

                _selectedPostIds.Clear();
                _postSelectionMode = false;
                await RefreshPostSectionsAsync();
            };
            _content.Children.Add(_assignSelectedPostsButton);
            UpdateAssignSelectedPostsButton();
        }
        else
        {
            _assignSelectedPostsButton = null;
        }

        var knownExperimentIds = allExperimentItems.Select(item => item.Id).ToHashSet();
        var orderedItems = visibleExperimentItems
            .OrderByDescending(item => item.StartDate.HasValue || item.EndDate.HasValue)
            .ThenByDescending(item => item.StartDate ?? item.EndDate)
            .ToList();
        foreach (var experimentItem in orderedItems)
        {
            var assignedPosts = posts
                .Where(post => post.ExperimentItemId == experimentItem.Id)
                .OrderByDescending(post => post.PostedDate)
                .ToList();
            if (assignedPosts.Count > 0)
            {
                // Compute stats for this experiment's posts across all platforms
                var groupPosts = posts
                    .Where(post => post.ExperimentItemId == experimentItem.Id)
                    .ToList();
                var groupPostIds = groupPosts.Select(post => post.Id).ToHashSet();
                var groupData = platformDataByPost
                    .Where(item => groupPostIds.Contains(item.Key))
                    .SelectMany(item => item.Value)
                    .ToList();

                var statParts = new List<string>();
                foreach (var platform in _platforms)
                {
                    var platformData = groupData
                        .Where(data => data.PlatformId == platform.Id)
                        .ToList();
                    if (platformData.Count == 0) continue;
                    var avg10 = platformData
                        .Where(data => data.Retention10s.HasValue)
                        .Select(data => data.Retention10s!.Value)
                        .DefaultIfEmpty(0)
                        .Average();
                    var totalViews = platformData
                        .Where(data => data.TotalViews.HasValue)
                        .Sum(data => data.TotalViews!.Value);
                    var parts = new List<string>();
                    if (avg10 > 0) parts.Add($"10s:{avg10:F0}%");
                    if (totalViews > 0) parts.Add($"Views:{totalViews}");
                    if (parts.Count > 0)
                        statParts.Add($"{platform.Name} {string.Join(" ", parts)}");
                }

                var dateRow = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Auto),
                        new ColumnDefinition(GridLength.Star)
                    },
                    ColumnSpacing = 12,
                    Margin = new Thickness(0, 14, 0, 8)
                };
                dateRow.Add((new Label
                {
                    Text = FormatDateRange(experimentItem),
                    FontSize = 16,
                    FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1), 0, 0);
                if (statParts.Count > 0)
                {
                    dateRow.Add((new Label
                    {
                        Text = string.Join("  ·  ", statParts),
                        FontSize = 16,
                        FontAttributes = FontAttributes.Bold,
                        VerticalOptions = LayoutOptions.Center,
                        HorizontalOptions = LayoutOptions.Fill,
                        LineBreakMode = LineBreakMode.WordWrap
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1), 1, 0);
                }
                _content.Children.Add(dateRow);
            }
            AddPostGroup($"experiment:{experimentItem.Id}", experimentItem.Title, assignedPosts, visibleExperimentItems, platformDataByPost);
        }

        var unassignedPosts = posts
            .Where(post => !post.ExperimentItemId.HasValue || !knownExperimentIds.Contains(post.ExperimentItemId.Value))
            .OrderByDescending(post => post.PostedDate)
            .ToList();
        if (unassignedPosts.Count > 0)
            AddPostGroup("unassigned", "Unassigned", unassignedPosts, visibleExperimentItems, platformDataByPost);
    }

    private void AddPostGroup(
        string groupKey,
        string title,
        List<ClipsPost> posts,
        List<ClipsExperimentItem> experimentItems,
        Dictionary<int, List<ClipsPostPlatformData>> platformDataByPost)
    {
        string compactTitle = groupKey.StartsWith("experiment:", StringComparison.Ordinal) &&
            int.TryParse(groupKey["experiment:".Length..], out int itemId)
                ? "Exp " + (experimentItems.FirstOrDefault(item => item.Id == itemId)?.Number.ToString() ?? "?") : title;
        var isExpanded = _expandedPostGroups.Contains(groupKey);
        var header = MakeButton(
            $"{(isExpanded ? "▼" : "▶")} {compactTitle} ({posts.Count})",
            ThemeKey.NeutralButtonBackground,
            ThemeKey.CardText1);
        header.HorizontalOptions = LayoutOptions.Fill;
        ToolTipProperties.SetText(header, _redact(title));
        _content.Children.Add(header);
        var details = new VerticalStackLayout { Spacing = 12 };
        _content.Children.Add(details);
        bool built = false;
        void Update()
        {
            header.Text = $"{(isExpanded ? "▼" : "▶")} {compactTitle} ({posts.Count})";
            if (isExpanded && !built)
            {
                foreach (var post in posts) details.Children.Add(BuildPostCard(post, experimentItems, platformDataByPost));
                built = true;
            }
            details.IsVisible = isExpanded;
        }
        header.Clicked += (_, _) =>
        {
            double y = _contentScroll.ScrollY;
            isExpanded = !isExpanded;
            if (isExpanded) _expandedPostGroups.Add(groupKey); else _expandedPostGroups.Remove(groupKey);
            Update(); RestoreScroll(y);
        };
        Update();
    }

    private View BuildPostCard(
        ClipsPost post,
        List<ClipsExperimentItem> experimentItems,
        Dictionary<int, List<ClipsPostPlatformData>> platformDataByPost)
    {
        bool complete = IsComplete(post);
        var stack = new VerticalStackLayout { Spacing = 4 };
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        var title = (new Label
        {
            Text = $"{post.Title}\n{post.Concept}",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, complete ? ThemeKey.CardText2 : ThemeKey.CardText1, ThemeKey.PageText1);
        header.Add(title, 0, 0);
        if (complete)
        {
            header.Add((new Label
            {
                Text = "✓ Complete",
                FontSize = 11,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText3), 1, 0);
        }
        else
        {
            var datePicker = new DatePicker
            {
                Date = post.PostedDate,
                IsEnabled = !_service.IsReadOnly,
                Format = "dd MMM yyyy",
                FontSize = 11,
                HorizontalOptions = LayoutOptions.End,
                VerticalOptions = LayoutOptions.Center
            };
            bool updatingDate = false;
            ObservePost(datePicker, changed => {
                if (changed.Id != post.Id || datePicker.Date == changed.PostedDate) return;
                updatingDate = true;
                post.PostedDate = datePicker.Date = changed.PostedDate;
                updatingDate = false;
            });
            datePicker.DateSelected += async (_, args) =>
            {
                if (updatingDate || _service.IsReadOnly) return;
                var previous = post.PostedDate;
                try {
                    post.PostedDate = datePicker.Date;
                    await _service.SavePostAsync(post);
                    PublishPostChange(post);
                }
                catch (Exception ex) {
                    updatingDate = true; post.PostedDate = datePicker.Date = previous; updatingDate = false;
                    System.Diagnostics.Debug.WriteLine($"[Video Experiments] Post date save failed: {ex}");
                    await DisplayAlert("Could not save post date", _redact(ex.Message), "OK");
                }
            };
            header.Add(datePicker, 1, 0);
        }
        stack.Children.Add(header);
        stack.Children.Add(BuildPostLengthEditor(post));
        var matchingExperiment = FindExperimentForPost(post, experimentItems);
        if (matchingExperiment != null)
        {
            stack.Children.Add((new Label
            {
                Text = matchingExperiment.Title,
                FontSize = 11,
                FontAttributes = FontAttributes.Italic
            }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText3));
        }
        var assignExperiment = MakeButton("Assign Experiment", ThemeKey.InfoBackground, ThemeKey.InfoText);
        assignExperiment.FontSize = 10;
        assignExperiment.HeightRequest = 32;
        assignExperiment.HorizontalOptions = LayoutOptions.Start;
        assignExperiment.Clicked += async (_, _) =>
        {
            var selectedExperiment = await ChooseExperimentAsync(experimentItems);
            if (selectedExperiment == null) return;
            post.ExperimentItemId = selectedExperiment.Id;
            await _service.SavePostAsync(post);
            await RefreshPostSectionsAsync();
        };
        if (!_postSelectionMode && !_service.IsReadOnly)
            stack.Children.Add(assignExperiment);

        var postData = platformDataByPost.TryGetValue(post.Id, out var loadedData)
            ? loadedData
            : new List<ClipsPostPlatformData>();
        var dataByPlatformId = postData.ToDictionary(data => data.PlatformId);

        foreach (var platform in _platforms)
        {
            dataByPlatformId.TryGetValue(platform.Id, out var existing);
            var r10 = MakeEntry("10s%", true, existing?.Retention10s);
            var r20 = MakeEntry("20s%", true, existing?.Retention20s);
            var r30 = MakeEntry("30s%", true, existing?.Retention30s);
            var views = MakeEntry(
                "Views",
                true,
                existing?.TotalViews.HasValue == true ? existing.TotalViews.Value : null);
            foreach (var input in new[] { r10, r20, r30, views }) input.IsReadOnly = _service.IsReadOnly;

            var pid = platform.Id;
            var existingId = existing?.Id ?? 0;
            CancellationTokenSource? autoSaveDebounce = null;

            async Task AutoSaveAsync()
            {
                if (_service.IsReadOnly) return;
                autoSaveDebounce?.Cancel();
                autoSaveDebounce?.Dispose();
                autoSaveDebounce = new CancellationTokenSource();
                var cancellationToken = autoSaveDebounce.Token;
                try
                {
                    await Task.Delay(300, cancellationToken);
                }
                catch (TaskCanceledException)
                {
                    return;
                }

                if (_busy) return;
                _busy = true;
                try
                {
                    var data = new ClipsPostPlatformData
                    {
                        Id = existingId,
                        PostId = post.Id,
                        PlatformId = pid,
                        Retention10s = ParseScore(r10.Text),
                        Retention20s = ParseScore(r20.Text),
                        Retention30s = ParseScore(r30.Text),
                        TotalViews = int.TryParse(views.Text, out var v) ? v : null,
                        UpdatedDate = DateTime.UtcNow
                    };
                    await _service.SavePostPlatformDataAsync(data);
                    existingId = data.Id;
                }
                finally { _busy = false; }
                await RefreshExperimentSummaryAsync();
            }

            r10.TextChanged += async (_, _) => await AutoSaveAsync();
            r20.TextChanged += async (_, _) => await AutoSaveAsync();
            r30.TextChanged += async (_, _) => await AutoSaveAsync();
            views.TextChanged += async (_, _) => await AutoSaveAsync();

            var platformLabel = (new Label
            {
                Text = platform.Name,
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                Margin = new Thickness(0, 6, 0, 2)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText3);
            var fieldsRow = new HorizontalStackLayout
            {
                Spacing = 6,
                Children = { r10, r20, r30, views }
            };
            stack.Children.Add(platformLabel);
            stack.Children.Add(fieldsRow);
        }

        var deletePost = MakeButton("Delete Post", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
        deletePost.FontSize = 10;
        deletePost.HeightRequest = 30;
        deletePost.HorizontalOptions = LayoutOptions.Start;
        deletePost.Clicked += async (_, _) =>
        {
            if (!await DisplayAlert("Delete Post", $"Delete '{post.Title}'?", "Delete", "Cancel")) return;
            await _service.DeletePostAsync(post.Id);
            await RefreshPostSectionsAsync();
        };
        deletePost.IsVisible = !_service.IsReadOnly;
        stack.Children.Add(deletePost);

        View cardContent = stack;
        if (_postSelectionMode && _activeTab == "Posts")
        {
            var checkBox = new CheckBox
            {
                IsChecked = _selectedPostIds.Contains(post.Id),
                VerticalOptions = LayoutOptions.Start
            };
            void SyncSelection() {
                bool selected = _selectedPostIds.Contains(post.Id);
                if (checkBox.IsChecked != selected) checkBox.IsChecked = selected;
            }
            checkBox.Loaded += (_, _) => PostSelectionChanged += SyncSelection;
            checkBox.Unloaded += (_, _) => PostSelectionChanged -= SyncSelection;
            checkBox.CheckedChanged += (_, args) =>
            {
                if (args.Value)
                    _selectedPostIds.Add(post.Id);
                else
                    _selectedPostIds.Remove(post.Id);
                UpdateAssignSelectedPostsButton();
            };
            var selectionGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star)
                },
                ColumnSpacing = 8
            };
            selectionGrid.Add(checkBox, 0, 0);
            selectionGrid.Add(stack, 1, 0);
            cardContent = selectionGrid;
        }
        return (new Frame
        {
            Content = cardContent,
            Padding = 12,
            CornerRadius = 8,
            HasShadow = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, complete ? ThemeKey.SecondarySurface : ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
    }

    private async Task<ClipsExperimentItem?> ChooseExperimentAsync(List<ClipsExperimentItem> experimentItems)
    {
        if (experimentItems.Count == 0)
        {
            await DisplayAlert("Assign Experiment", "No experiment items are available.", "OK");
            return null;
        }

        var completion = new TaskCompletionSource<ClipsExperimentItem?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;

        void Complete(ClipsExperimentItem? selectedItem)
        {
            popup?.Close();
            completion.TrySetResult(selectedItem);
        }

        var items = new VerticalStackLayout
        {
            Padding = new Thickness(12, 8),
            Spacing = 8
        };
        var active = experimentItems
            .Where(item =>
                item.Status == ClipsExperimentItemStatus.Running ||
                item.Status == ClipsExperimentItemStatus.Completed)
            .OrderByDescending(item => item.Status == ClipsExperimentItemStatus.Running)
            .ThenByDescending(e => e.CreatedDate)
            .ToList();
        var ideas = experimentItems
            .Where(item =>
                item.Status != ClipsExperimentItemStatus.Running &&
                item.Status != ClipsExperimentItemStatus.Completed)
            .OrderByDescending(e => e.CreatedDate)
            .ToList();

        void AddItemButton(ClipsExperimentItem item)
        {
            if (item.StartDate.HasValue)
            {
                var dateLabel = (new Label
                {
                    Text = item.StartDate.Value.ToString("MMM d, yyyy"),
                    FontSize = 11,
                    Margin = new Thickness(4, 4, 0, 0)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);
                items.Children.Add(dateLabel);
            }
            var button = (new Button
            {
                Text = item.Title,
                FontSize = 14,
                CornerRadius = 7,
                Padding = new Thickness(12, 10),
                HorizontalOptions = LayoutOptions.Fill,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground);
            button.Clicked += (_, _) => Complete(item);
            items.Children.Add(button);
        }

        foreach (var item in active)
            AddItemButton(item);

        if (active.Any() && ideas.Any())
        {
            items.Children.Add((new BoxView
            {
                HeightRequest = 1,
                Margin = new Thickness(0, 6)
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground));
            items.Children.Add((new Label
            {
                Text = "Ideas",
                FontSize = 11,
                Margin = new Thickness(4, 0, 0, 4)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3));
        }

        foreach (var item in ideas)
            AddItemButton(item);

        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancel.Clicked += (_, _) => Complete(null);
        var header = (new Label
        {
            Text = "Assign Experiment",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel }
        };
        popup = ViewportPopup.Show(
            this,
            items,
            actions,
            header,
            maximumWidth: 520,
            maximumHeight: 600);
        return await completion.Task;
    }

    private void UpdateAssignSelectedPostsButton()
    {
        if (_assignSelectedPostsButton == null) return;
        var count = _selectedPostIds.Count;
        _assignSelectedPostsButton.Text = $"Assign {count} Posts to Experiment";
        _assignSelectedPostsButton.IsEnabled = count > 0;
    }

    private async Task BuildDataPointsTabAsync(ClipsExperiment experiment)
    {
        var cards = new VerticalStackLayout { Spacing = 12 };
        var heading = new Label { FontSize = 16, FontAttributes = FontAttributes.Bold }
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
        var empty = new Label { Text = "No data points recorded yet.", FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2);
        void UpdateCount() { heading.Text = $"Data Points ({cards.Children.Count})"; empty.IsVisible = cards.Children.Count == 0; }
        View Card(ClipsDataPoint point)
        {
            var body = new VerticalStackLayout { Spacing = 6, Children = {
                MediaDialogs.Label(_redact(point.Text), ThemeKey.CardText1, 14),
                MediaDialogs.Label(point.CreatedDate.ToLocalTime().ToString("dd MMM yyyy HH:mm"), ThemeKey.CardText2, 12) } };
            var card = MakeCard(body);
            if (!_service.IsReadOnly)
            {
                var delete = MakeButton("Delete", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
                delete.Clicked += async (_, _) => {
                    if (_busy || !await DisplayAlert("Delete Data Point", "Delete this observation?", "Delete", "Cancel")) return;
                    _busy = true;
                    try { await _service.DeleteDataPointAsync(point.Id); cards.Children.Remove(card); UpdateCount(); }
                    catch (Exception ex) {
                        System.Diagnostics.Debug.WriteLine($"[Video Experiments] Delete observation failed: {ex}");
                        await DisplayAlert("Could not delete observation", _redact(ex.Message), "OK");
                    }
                    finally { _busy = false; }
                };
                body.Children.Add(delete);
            }
            return card;
        }
        if (!_service.IsReadOnly)
        {
            _content.Children.Add(new Label { Text = "Add Data Point", FontSize = 16 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
            var editor = MediaDialogs.StyleEditor(new Editor { Placeholder = "Write an observation about clip performance...",
                MinimumHeightRequest = 100, AutoSize = EditorAutoSizeOption.TextChanges });
            var save = MakeButton("Save Data Point", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
            save.Clicked += async (_, _) => {
                if (_busy || string.IsNullOrWhiteSpace(editor.Text)) return;
                _busy = true;
                try {
                    var point = new ClipsDataPoint { Username = _auth.CurrentUsername, ExperimentId = experiment.Id,
                        Text = editor.Text.Trim(), CreatedDate = DateTime.UtcNow };
                    await _service.SaveDataPointAsync(point);
                    cards.Children.Insert(0, Card(point)); editor.Text = ""; UpdateCount();
                }
                catch (Exception ex) {
                    System.Diagnostics.Debug.WriteLine($"[Video Experiments] Save observation failed: {ex}");
                    await DisplayAlert("Could not save observation", _redact(ex.Message), "OK");
                }
                finally { _busy = false; }
            };
            _content.Children.Add(editor); _content.Children.Add(save);
        }
        foreach (var point in await _service.GetDataPointsAsync(_auth.CurrentUsername, experiment.Id)) cards.Children.Add(Card(point));
        UpdateCount(); _content.Children.Add(heading); _content.Children.Add(empty); _content.Children.Add(cards);
    }

    private void BuildQueuedExperimentSection(
        string sectionKey,
        string heading,
        List<ClipsExperimentItem> items,
        int upNextLimit,
        bool isUpNext,
        bool showSettingsButton)
    {
        var isExpanded = _expandedExperimentSections.Contains(sectionKey);
        var toggle = MakeButton(
            $"{(isExpanded ? "▼" : "▶")} {heading}",
            ThemeKey.NeutralButtonBackground,
            ThemeKey.CardText1);
        toggle.HorizontalOptions = LayoutOptions.Fill;


        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Margin = new Thickness(0, 12, 0, 0)
        };
        header.Add(toggle, 0, 0);
        if (showSettingsButton)
        {
            var settings = MakeButton(
                "Up Next per day",
                ThemeKey.InfoBackground,
                ThemeKey.InfoText);
            settings.FontSize = 11;
            settings.Clicked += async (_, _) => await ShowUpNextPerDayPopupAsync();
            header.Add(settings, 1, 0);
        }
        _content.Children.Add(header);

        var details = new VerticalStackLayout { Spacing = 12, IsVisible = isExpanded };
        _content.Children.Add(details);
        bool built = false;
        void BuildRows()
        {
            if (built) return;
            built = true;
            if (items.Count == 0)
            {
                details.Children.Add((new Label { Text = "None.", FontSize = 13 })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
                return;
            }

            foreach (var item in items)
            {
                var stack = new VerticalStackLayout { Spacing = 6 };
                stack.Children.Add((new Label
                {
                    Text = item.Title,
                    FontSize = 14,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
                AddExperimentModeBadge(stack, item);
                if (item.IsQueueParked)
                {
                    stack.Children.Add((new Label
                    {
                        Text = "parked",
                        FontSize = 11,
                        FontAttributes = FontAttributes.Bold,
                        Padding = new Thickness(8, 3),
                        HorizontalOptions = LayoutOptions.Start
                    })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.CardText2)
                        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground));
                }
                stack.Children.Add((new Label
                {
                    Text = FormatDateRange(item),
                    FontSize = 11
                }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText3));
                stack.Children.Add(CreateExperimentStepSection(item));
                stack.Children.Add(ExperimentPosts(item));
                if (isUpNext)
                    AddDynamicExperimentControls(stack, item);

                var index = items.IndexOf(item);
                var reorderRow = new HorizontalStackLayout { Spacing = 6 };
                var up = MakeButton("↑", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
                up.FontSize = 12;
                up.HeightRequest = 30;
                up.WidthRequest = 40;
                up.IsEnabled = index > 0;
                up.Clicked += async (_, _) =>
                {
                    if (index <= 0) return;
                    (items[index - 1], items[index]) =
                        (items[index], items[index - 1]);
                    await _service.SaveQueueListOrderAsync(
                        items,
                        isUpNext
                            ? ClipsExperimentQueuePlacement.UpNext
                            : ClipsExperimentQueuePlacement.Eventually);
                    await RefreshAsync();
                };
                reorderRow.Children.Add(up);

                var down = MakeButton("↓", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
                down.FontSize = 12;
                down.HeightRequest = 30;
                down.WidthRequest = 40;
                down.IsEnabled = index >= 0 && index < items.Count - 1;
                down.Clicked += async (_, _) =>
                {
                    if (index < 0 || index >= items.Count - 1) return;
                    (items[index + 1], items[index]) =
                        (items[index], items[index + 1]);
                    await _service.SaveQueueListOrderAsync(
                        items,
                        isUpNext
                            ? ClipsExperimentQueuePlacement.UpNext
                            : ClipsExperimentQueuePlacement.Eventually);
                    await RefreshAsync();
                };
                reorderRow.Children.Add(down);
                stack.Children.Add(reorderRow);

                var moveAcrossBoundary = MakeButton(
                    isUpNext ? "Move to Do Eventually" : "Move to Up Next",
                    ThemeKey.NeutralButtonBackground,
                    ThemeKey.CardText1);
                moveAcrossBoundary.HorizontalOptions = LayoutOptions.Start;
                moveAcrossBoundary.IsEnabled = isUpNext || upNextLimit > 0;
                moveAcrossBoundary.Clicked += async (_, _) =>
                {
                    await PlaceExperimentInQueueAsync(
                        item,
                        upNextLimit,
                        isUpNext
                            ? ClipsExperimentQueuePlacement.Eventually
                            : ClipsExperimentQueuePlacement.UpNext,
                        parked: isUpNext,
                        atTopOfEventually: isUpNext);
                    await RefreshAsync();
                };
                stack.Children.Add(moveAcrossBoundary);

                if (isUpNext)
                {
                    var startExperiment = MakeButton(
                        "Move to Currently Running",
                        ThemeKey.SuccessButtonBackground,
                        ThemeKey.ButtonPrimaryText);
                    startExperiment.HorizontalOptions = LayoutOptions.Start;
                    startExperiment.Clicked += async (_, _) => await MoveToCurrentlyRunningAsync(item);
                    stack.Children.Add(startExperiment);
                }

                var removeFromQueue = MakeButton(
                    "Remove from Queue",
                    ThemeKey.WarningBackground,
                    ThemeKey.WarningText);
                removeFromQueue.HorizontalOptions = LayoutOptions.Start;
                removeFromQueue.Clicked += async (_, _) =>
                {
                    item.Status = ClipsExperimentItemStatus.NotYetRun;
                    await _service.SaveExperimentItemAsync(item);
                    await RefreshAsync();
                };
                stack.Children.Add(removeFromQueue);

                var edit = MakeButton("Edit", ThemeKey.InfoBackground, ThemeKey.InfoText);
                edit.HorizontalOptions = LayoutOptions.Start;
                edit.Clicked += async (_, _) => await EditExperimentItemAsync(item);
                stack.Children.Add(edit);
                stack.Children.Add(CreateDuplicateExperimentButton(item));
                details.Children.Add(MakeCard(stack));
            }
        }
        toggle.Clicked += (_, _) =>
        {
            double y = _contentScroll.ScrollY;
            isExpanded = !isExpanded;
            if (isExpanded) _expandedExperimentSections.Add(sectionKey); else _expandedExperimentSections.Remove(sectionKey);
            toggle.Text = $"{(isExpanded ? "▼" : "▶")} {heading}";
            if (isExpanded) BuildRows();
            details.IsVisible = isExpanded;
            RestoreScroll(y);
        };
        if (isExpanded) BuildRows();
    }
    private Task PlaceExperimentInQueueAsync(
        ClipsExperimentItem item,
        int upNextLimit,
        string placement,
        bool parked,
        bool atTopOfEventually = false) =>
        _service.PlaceInQueueAsync(
            item,
            _auth.CurrentUsername,
            item.ExperimentId,
            upNextLimit,
            placement,
            parked,
            atTopOfEventually);

    private async Task ShowUpNextPerDayPopupAsync()
    {
        var settings = await _service.GetQueueSettingsAsync(_auth.CurrentUsername, _track);
        var days = new[]
        {
            (DayOfWeek.Sunday, "Sunday"),
            (DayOfWeek.Monday, "Monday"),
            (DayOfWeek.Tuesday, "Tuesday"),
            (DayOfWeek.Wednesday, "Wednesday"),
            (DayOfWeek.Thursday, "Thursday"),
            (DayOfWeek.Friday, "Friday"),
            (DayOfWeek.Saturday, "Saturday")
        };
        var entries = new List<Editor>();
        var form = new VerticalStackLayout { Spacing = 8 };
        foreach (var (day, label) in days)
        {
            var entry = MakeEntry("0 or more");
            entry.Keyboard = Keyboard.Numeric;
            entry.Text = settings.GetLimit(day).ToString(CultureInfo.InvariantCulture);
            entries.Add(entry);
            form.Children.Add(CreateFieldLabel(label));
            form.Children.Add(entry);
        }

        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void Complete(bool saved)
        {
            popup?.Close();
            completion.TrySetResult(saved);
        }

        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancel.Clicked += (_, _) => Complete(false);
        var save = MakeButton("Save", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        save.Clicked += async (_, _) =>
        {
            var values = new int[entries.Count];
            for (var index = 0; index < entries.Count; index++)
            {
                var text = (entries[index].Text ?? "").ReplaceLineEndings("\n").Trim();
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out values[index]) ||
                    values[index] < 0)
                {
                    await DisplayAlert(
                        "Invalid Number",
                        $"Enter a whole number of 0 or more for {days[index].Item2}.",
                        "OK");
                    return;
                }
            }

            settings.Sunday = values[0];
            settings.Monday = values[1];
            settings.Tuesday = values[2];
            settings.Wednesday = values[3];
            settings.Thursday = values[4];
            settings.Friday = values[5];
            settings.Saturday = values[6];
            await _service.SaveQueueSettingsAsync(settings, _track);
            Complete(true);
        };
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel, save }
        };
        var header = (new Label
        {
            Text = "Up Next per day",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        popup = ViewportPopup.Show(
            this,
            form,
            actions,
            header,
            maximumWidth: 520,
            maximumHeight: 720);
        if (await completion.Task)
            await RefreshAsync();
    }

    private async Task BuildExperimentsTabAsync(ClipsExperiment experiment, List<ClipsPost> posts)
    {
        var dataPoints = await _service.GetDataPointsAsync(_auth.CurrentUsername, experiment.Id);
        var allItems = await _service.GetExperimentItemsAsync(_auth.CurrentUsername, experiment.Id);
        _experimentItems = allItems;
        _promptEntriesByItem = new Dictionary<int, List<ClipsExperimentPrompt>>();
        foreach (var experimentItem in allItems)
            _promptEntriesByItem[experimentItem.Id] = await _service.GetPromptsAsync(experimentItem);
        var unrunItems = await _service.GetUnrunExperimentItemsAsync(_auth.CurrentUsername, experiment.Id);
        var queueSettings = await _service.GetQueueSettingsAsync(_auth.CurrentUsername, _track);
        var upNextLimit = Math.Max(0, queueSettings.GetLimit(DateTime.Today.DayOfWeek));
        var queueLists = await _service.BalanceQueueAsync(
            _auth.CurrentUsername,
            experiment.Id,
            upNextLimit);
        var upNextItems = queueLists.UpNext;
        var eventualItems = queueLists.Eventually;
        var queuedItems = upNextItems.Concat(eventualItems).ToList();
        var activeItem = await _service.GetActiveExperimentItemAsync(_auth.CurrentUsername, experiment.Id);
        BuildQueuedExperimentSection(
            "Up Next",
            $"Up Next ({upNextItems.Count} of {upNextLimit} today · {DateTime.Today:dddd})",
            upNextItems,
            upNextLimit,
            isUpNext: true,
            showSettingsButton: true);
        BuildQueuedExperimentSection(
            "Do Eventually",
            $"Do Eventually ({eventualItems.Count}, {eventualItems.Count(item => item.IsQueueParked)} parked)",
            eventualItems,
            upNextLimit,
            isUpNext: false,
            showSettingsButton: false);

        _content.Children.Add((new Label
        {
            Text = "Currently Running:",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        var activeStack = new VerticalStackLayout { Spacing = 4 };
        activeStack.Children.Add((new Label
        {
            Text = activeItem?.Title ?? "No active experiment",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, activeItem == null ? ThemeKey.CardText2 : ThemeKey.InfoText, ThemeKey.PageText1));
        if (activeItem != null)
        {
            AddExperimentModeBadge(activeStack, activeItem);
            activeStack.Children.Add((new Label
            {
                Text = FormatDateRange(activeItem),
                FontSize = 12
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
            AddPastEndDateNote(activeStack, activeItem, onCard: true);
            activeStack.Children.Add(CreateExperimentStepSection(activeItem));
            activeStack.Children.Add(ExperimentPosts(activeItem));
            AddDynamicExperimentControls(activeStack, activeItem);
            var activeButtons = new FlexLayout
            {
                Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                Direction = Microsoft.Maui.Layouts.FlexDirection.Row
            };
            var moveToNotRun = MakeButton("Move to Not Yet Run", ThemeKey.WarningBackground, ThemeKey.WarningText);
            moveToNotRun.Clicked += async (_, _) =>
            {
                await _service.UnmarkExperimentItemRunAsync(activeItem.Id);
                await RefreshAsync();
            };
            activeButtons.Children.Add(moveToNotRun);
            var moveToCompleted = MakeButton("Move to Completed", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
            moveToCompleted.Clicked += async (_, _) =>
            {
                await _service.MarkExperimentItemRunAsync(activeItem.Id);
                await RefreshAsync();
            };
            activeButtons.Children.Add(moveToCompleted);
            var edit = MakeButton("Edit", ThemeKey.InfoBackground, ThemeKey.InfoText);
            edit.Clicked += async (_, _) => await EditExperimentItemAsync(activeItem);
            activeButtons.Children.Add(edit);
            activeButtons.Children.Add(CreateDuplicateExperimentButton(activeItem));
            activeStack.Children.Add(activeButtons);
        }
        _content.Children.Add(MakeCard(activeStack));

        var addExperimentHeader = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto)
            },
            Margin = new Thickness(0, 12, 0, 0)
        };
        addExperimentHeader.Add((new Label
        {
            Text = "Add Experiment",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
        _content.Children.Add(addExperimentHeader);
        var (titleEntry, stepsEditor, promptsEditor, startDatePicker, endDatePicker) =
            CreateExperimentItemFields();
        _content.Children.Add(titleEntry);
        _content.Children.Add(CreateFieldLabel("Steps in process"));
        _content.Children.Add(stepsEditor);
        _content.Children.Add(CreateStepsLlmButtons(titleEntry, stepsEditor));
        _content.Children.Add(CreateFieldLabel("Prompts"));
        _content.Children.Add(promptsEditor);
        var (noDatesYet, noDatesRow, dateFields) = CreateOptionalDateFields(
            startDatePicker,
            endDatePicker,
            noDatesInitially: false);
        var modePicker = CreateExperimentModePicker(
            queueSettings.LastExperimentMode,
            startDatePicker,
            endDatePicker,
            noDatesYet,
            applyInitialDefaults: true);
        _content.Children.Add(CreateFieldLabel("Mode"));
        _content.Children.Add(modePicker);
        _content.Children.Add(noDatesRow);
        _content.Children.Add(dateFields);
        var addButtons = new HorizontalStackLayout { Spacing = 8 };

        var addToNotYetRun = MakeButton("Add to Not Yet Run", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
        addToNotYetRun.Clicked += async (_, _) =>
        {
            if (_busy || !await ValidateExperimentItemFieldsAsync(
                    titleEntry, startDatePicker, endDatePicker, noDatesYet.IsChecked)) return;
            _busy = true;
            try
            {
                var item = new ClipsExperimentItem
                {
                    Username = _auth.CurrentUsername,
                    ExperimentId = experiment.Id,
                    Title = titleEntry.Text.Trim(),
                    Description = (stepsEditor.Text ?? "").ReplaceLineEndings("\n").Trim(),
                    Prompts = (promptsEditor.Text ?? "").ReplaceLineEndings("\n").Trim(),
                    Mode = GetSelectedExperimentMode(modePicker),
                    StartDate = noDatesYet.IsChecked ? null : startDatePicker.Date.Date,
                    EndDate = noDatesYet.IsChecked ? null : endDatePicker.Date.Date,
                    Status = ClipsExperimentItemStatus.NotYetRun,
                    CreatedDate = DateTime.UtcNow
                };
                await _service.SaveExperimentItemAsync(item);
                queueSettings.LastExperimentMode = item.Mode;
                await _service.SaveQueueSettingsAsync(queueSettings, _track);
            }
            finally { _busy = false; }
            await RefreshAsync();
        };

        var addToQueue = MakeButton("Add to Queue", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        addToQueue.Clicked += async (_, _) =>
        {
            if (_busy || !await ValidateExperimentItemFieldsAsync(
                    titleEntry, startDatePicker, endDatePicker, noDatesYet.IsChecked)) return;
            _busy = true;
            try
            {
                var item = new ClipsExperimentItem
                {
                    Username = _auth.CurrentUsername,
                    ExperimentId = experiment.Id,
                    Title = titleEntry.Text.Trim(),
                    Description = (stepsEditor.Text ?? "").ReplaceLineEndings("\n").Trim(),
                    Prompts = (promptsEditor.Text ?? "").ReplaceLineEndings("\n").Trim(),
                    Mode = GetSelectedExperimentMode(modePicker),
                    StartDate = noDatesYet.IsChecked ? null : startDatePicker.Date.Date,
                    EndDate = noDatesYet.IsChecked ? null : endDatePicker.Date.Date,
                    Status = ClipsExperimentItemStatus.Queued,
                    CreatedDate = DateTime.UtcNow
                };
                await PlaceExperimentInQueueAsync(
                    item,
                    upNextLimit,
                    ClipsExperimentQueuePlacement.Eventually,
                    parked: false);
                queueSettings.LastExperimentMode = item.Mode;
                await _service.SaveQueueSettingsAsync(queueSettings, _track);
            }
            finally { _busy = false; }
            await RefreshAsync();
        };

        addButtons.Children.Add(addToNotYetRun);
        addButtons.Children.Add(addToQueue);
        _content.Children.Add(addButtons);

        var promptButtons = new VerticalStackLayout { Spacing = 8 };
        var ideas = MakeButton("Get LLM Experiment Ideas", ThemeKey.HighlightVioletText, ThemeKey.ButtonPrimaryText);
        async Task ConsultIdeasAsync()
        {
            var statistics = await _service.GetExperimentItemStatisticsAsync(_auth.CurrentUsername, experiment.Id);
            await ConsultTrackAsync($"{experiment.Id}:ideas", "Suggest experiments",
                BuildExperimentIdeasPrompt(experiment, GetExperimentResultStatistics(statistics), posts,
                    dataPoints, allItems, unrunItems, upNextItems, eventualItems),
                "Use the newExperiment indexed assignments requested in the context.",
                text => ParseExperimentIdeas(text).Count == 0 ? "No newExperiment entries found." : null,
                async text => { await ShowExperimentIdeaApprovalsAsync(experiment, ParseExperimentIdeas(text), allItems); await RefreshAsync(); });
        }
        ideas.Clicked += async (_, _) => await ConsultIdeasAsync();
        var importIdeas = MakeButton("Import Experiment Ideas", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        importIdeas.Clicked += async (_, _) => await ConsultIdeasAsync();
        var ranking = MakeButton("Export for LLM Priority Ranking", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        async Task ConsultRankingAsync() => await ConsultTrackAsync($"{experiment.Id}:ranking", "Prioritize experiments",
            BuildPriorityRankingPrompt(posts, dataPoints, allItems, unrunItems),
            "Use the priority indexed assignments requested in the context.",
            text => ParsePriorityRanking(text).Count == 0 ? "No priority entries found." : null,
            async text => {
                var ranking = ParsePriorityRanking(text);
                if (await ShowPriorityApprovalAsync(ranking)) await ApplyPriorityRankingAsync(ranking, unrunItems);
                await RefreshAsync();
            });
        ranking.Clicked += async (_, _) => await ConsultRankingAsync();
        var importRanking = MakeButton("Import Priority Ranking", ThemeKey.InfoBackground, ThemeKey.InfoText);
        importRanking.Clicked += async (_, _) => await ConsultRankingAsync();

        var exportDataPoints = MakeButton("Export Stats for Data Points", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        async Task ConsultDataPointsAsync()
        {
            var allPlatformData = await _service.GetPlatformDataForExperimentAsync(experiment.Id);
            var platforms = await _service.GetPlatformsAsync(experiment.Id);
            var platformMap = platforms.ToDictionary(platform => platform.Id, platform => platform.Name);
            var dataByPost = allPlatformData.GroupBy(data => data.PostId)
                .ToDictionary(group => group.Key, group => group.ToList());

            var builder = new StringBuilder();
            builder.AppendLine("Here is my short-video clip experiment data. Based on the retention and views statistics, generate 5–10 insightful data point observations I can add to my experiment log.");
            builder.AppendLine();
            builder.AppendLine($"Experiment: {experiment.Name}");
            builder.AppendLine();
            builder.AppendLine("Posts and platform stats:");
            foreach (var post in posts)
            {
                builder.AppendLine($"- \"{post.Title}\" | Hook: {post.Concept} | Length: {VideoPostLength.Format(post.VideoLengthSeconds)} | Date: {post.PostedDate:dd MMM yyyy}");
                if (dataByPost.TryGetValue(post.Id, out var platformDataItems))
                {
                    foreach (var platformData in platformDataItems)
                    {
                        if (!platformMap.TryGetValue(platformData.PlatformId, out var platformName)) continue;
                        var parts = new List<string>();
                        if (platformData.Retention10s.HasValue) parts.Add($"10s:{platformData.Retention10s.Value:F0}%");
                        if (platformData.Retention20s.HasValue) parts.Add($"20s:{platformData.Retention20s.Value:F0}%");
                        if (platformData.Retention30s.HasValue) parts.Add($"30s:{platformData.Retention30s.Value:F0}%");
                        if (platformData.TotalViews.HasValue) parts.Add($"Views:{platformData.TotalViews.Value}");
                        if (parts.Count > 0)
                            builder.AppendLine($"    {platformName}: {string.Join(" · ", parts)}");
                    }
                }
            }
            builder.AppendLine();
            builder.AppendLine("Existing data points (do not repeat these):");
            foreach (var dataPoint in dataPoints)
                builder.AppendLine($"- [{dataPoint.CreatedDate.ToLocalTime():yyyy-MM-dd}] {dataPoint.Text}");
            builder.AppendLine();
            builder.AppendLine("Return new observations only, each as a single sentence. Return them in this exact format:");
            builder.AppendLine("dataPoint[1] = \"Observation here\";");
            builder.AppendLine("dataPoint[2] = \"Observation here\";");
            builder.AppendLine("(continue for all observations)");

            await ConsultTrackAsync($"{experiment.Id}:observations", "Extract observations", builder.ToString(),
                "dataPoint[1] = \"Observation here\"; (continue with consecutive indices)",
                text => ParseDataPoints(text).Count == 0 ? "No dataPoint entries found." : null,
                async text => {
                    var points = ParseDataPoints(text);
                    if (!await DisplayAlert("Review observations", _redact(string.Join("\n\n", points.Select(p => p.Text))), "Save", "Cancel")) return;
                    foreach (var point in points) await _service.SaveDataPointAsync(new ClipsDataPoint {
                        Username = _auth.CurrentUsername, ExperimentId = experiment.Id,
                        Text = point.Text, CreatedDate = DateTime.UtcNow });
                    await RefreshAsync();
                });
        }
        exportDataPoints.Clicked += async (_, _) => await ConsultDataPointsAsync();
        var importDataPoints = MakeButton("Resume observations review", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        importDataPoints.Clicked += async (_, _) => await ConsultDataPointsAsync();

        var exportAllStats = MakeButton("Export All Stats & Data Points", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
        exportAllStats.Clicked += async (_, _) =>
        {
            var allPlatformData = await _service.GetPlatformDataForExperimentAsync(experiment.Id);
            var platforms = await _service.GetPlatformsAsync(experiment.Id);
            var platformMap = platforms.ToDictionary(platform => platform.Id, platform => platform.Name);
            var dataByPost = allPlatformData.GroupBy(data => data.PostId)
                .ToDictionary(group => group.Key, group => group.ToList());

            var export = new StringBuilder();
            export.AppendLine($"=== {experiment.Name} ===");
            export.AppendLine();
            export.AppendLine("POSTS & STATS:");
            foreach (var post in posts)
            {
                export.AppendLine($"- \"{post.Title}\" | Hook: {post.Concept} | Length: {VideoPostLength.Format(post.VideoLengthSeconds)} | {post.PostedDate:dd MMM yyyy}");
                if (dataByPost.TryGetValue(post.Id, out var platformDataItems))
                {
                    foreach (var platformData in platformDataItems)
                    {
                        if (!platformMap.TryGetValue(platformData.PlatformId, out var platformName)) continue;
                        var parts = new List<string>();
                        if (platformData.Retention10s.HasValue) parts.Add($"10s:{platformData.Retention10s.Value:F0}%");
                        if (platformData.Retention20s.HasValue) parts.Add($"20s:{platformData.Retention20s.Value:F0}%");
                        if (platformData.Retention30s.HasValue) parts.Add($"30s:{platformData.Retention30s.Value:F0}%");
                        if (platformData.TotalViews.HasValue) parts.Add($"Views:{platformData.TotalViews.Value}");
                        if (parts.Count > 0)
                            export.AppendLine($"    {platformName}: {string.Join(" · ", parts)}");
                    }
                }
            }
            export.AppendLine();
            export.AppendLine("DATA POINTS:");
            foreach (var dataPoint in dataPoints)
                export.AppendLine($"- [{dataPoint.CreatedDate.ToLocalTime():yyyy-MM-dd}] {dataPoint.Text}");

            await ClipboardFeedback.CopyAsync(this, TrackContext(export.ToString()));
            await DisplayAlert("Copied", "All stats and data points copied to clipboard.", "OK");
        };

        var exportExperimentStats = MakeButton(
            "Export Experiment Stats",
            ThemeKey.InfoBackground,
            ThemeKey.InfoText);
        exportExperimentStats.Clicked += async (_, _) =>
        {
            var statistics = await _service.GetExperimentItemStatisticsAsync(
                _auth.CurrentUsername,
                experiment.Id);
            var resultStatistics = GetExperimentResultStatistics(statistics);
            if (resultStatistics.Count == 0)
            {
                await DisplayAlert(
                    "No Experiment Stats",
                    "No running or completed experiments have posts logged to them.",
                    "OK");
                return;
            }

            await ClipboardFeedback.CopyAsync(this, TrackContext(BuildExperimentStatsReport(experiment, resultStatistics)));
            await DisplayAlert(
                "Copied",
                $"Experiment stats for {resultStatistics.Count} experiment(s) copied to the clipboard.",
                "OK");
        };

        promptButtons.Children.Add(ideas);
        promptButtons.Children.Add(importIdeas);
        promptButtons.Children.Add(ranking);
        promptButtons.Children.Add(importRanking);
        promptButtons.Children.Add(exportDataPoints);
        promptButtons.Children.Add(importDataPoints);
        promptButtons.Children.Add(exportAllStats);
        promptButtons.Children.Add(exportExperimentStats);
        _content.Children.Add(promptButtons);

        var editPriority = MakeButton("✏️ Edit Priority Order", ThemeKey.HighlightYellow, ThemeKey.HighlightYellowText);
        editPriority.HorizontalOptions = LayoutOptions.Fill;
        editPriority.Clicked += async (_, _) =>
        {
            if (queuedItems.Count == 0)
            {
                await DisplayAlert("Edit Priority Order", "There are no queued experiments to reorder.", "OK");
                return;
            }
            var currentRanking = queuedItems.Select((item, index) => new ParsedPriorityItem
            {
                Index = index + 1,
                Title = item.Title,
                Reason = string.IsNullOrWhiteSpace(item.Description) ? "No steps in process." : item.Description
            }).ToList();
            if (!await ShowPriorityApprovalAsync(
                    currentRanking,
                    upNextItems.Count,
                    upNextLimit)) return;
            await ApplyPriorityRankingAsync(currentRanking, queuedItems);
            await RefreshAsync();
        };
        var editUpNextPerDay = MakeButton(
            "Up Next per day",
            ThemeKey.InfoBackground,
            ThemeKey.InfoText);
        editUpNextPerDay.HorizontalOptions = LayoutOptions.Fill;
        editUpNextPerDay.Clicked += async (_, _) => await ShowUpNextPerDayPopupAsync();
        var experimentActions = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { editPriority, editUpNextPerDay }
        };
        _content.Children.Add(experimentActions);

        BuildExperimentItemsSection("Not Yet Run", unrunItems, true, upNextLimit);
        BuildExperimentItemsSection(
            "Completed",
            allItems
                .Where(item => item.Status == ClipsExperimentItemStatus.Completed)
                .OrderByDescending(item => item.StartDate.HasValue || item.EndDate.HasValue)
                .ThenByDescending(item => item.EndDate ?? item.StartDate)
                .ThenByDescending(item => item.CreatedDate)
                .ToList(),
            false);
    }

    private void BuildExperimentItemsSection(
        string heading,
        List<ClipsExperimentItem> items,
        bool canMarkRun,
        int upNextLimit = 0)
    {
        var isExpanded = _expandedExperimentSections.Contains(heading);
        var sectionToggle = MakeButton(
            $"{(isExpanded ? "▼" : "▶")} {heading} ({items.Count})",
            ThemeKey.NeutralButtonBackground,
            ThemeKey.CardText1);
        sectionToggle.HorizontalOptions = LayoutOptions.Fill;
        sectionToggle.Margin = new Thickness(0, 12, 0, 0);

        _content.Children.Add(sectionToggle);
        var details = new VerticalStackLayout { Spacing = 12, IsVisible = isExpanded };
        _content.Children.Add(details);
        bool built = false;
        void BuildRows()
        {
            if (built) return;
            built = true;

            if (items.Count == 0)
            {
                details.Children.Add((new Label { Text = "None.", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
                return;
            }

            foreach (var item in items)
            {
                var stack = new VerticalStackLayout { Spacing = 6 };
                stack.Children.Add((new Label
                {
                    Text = item.Title,
                    FontSize = 14,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
                AddExperimentModeBadge(stack, item);
                stack.Children.Add((new Label
                {
                    Text = FormatDateRange(item),
                    FontSize = 11
                }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText3));
                stack.Children.Add(CreateExperimentStepSection(item));
                stack.Children.Add(ExperimentPosts(item));
                stack.Children.Add((new Label
                {
                    Text = item.CreatedDate.ToLocalTime().ToString("dd MMM yyyy"),
                    FontSize = 11
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3));
                var buttons = new FlexLayout
                {
                    Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                    Direction = Microsoft.Maui.Layouts.FlexDirection.Row
                };
                if (canMarkRun)
                {
                    var startExperiment = MakeButton(
                        "Move to Currently Running",
                        ThemeKey.SuccessButtonBackground,
                        ThemeKey.ButtonPrimaryText);
                    startExperiment.Clicked += async (_, _) => await MoveToCurrentlyRunningAsync(item);
                    buttons.Children.Add(startExperiment);
                    var markRun = MakeButton("Move to Completed", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
                    markRun.Clicked += async (_, _) =>
                    {
                        await _service.MarkExperimentItemRunAsync(item.Id);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(markRun);
                    var addToUpNext = MakeButton(
                        "Add to Up Next",
                        ThemeKey.SuccessBackground,
                        ThemeKey.SuccessText);
                    addToUpNext.IsEnabled = upNextLimit > 0;
                    addToUpNext.Clicked += async (_, _) =>
                    {
                        await PlaceExperimentInQueueAsync(
                            item,
                            upNextLimit,
                            ClipsExperimentQueuePlacement.UpNext,
                            parked: false);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(addToUpNext);

                    var addToEventually = MakeButton(
                        "Add to Do Eventually",
                        ThemeKey.NeutralButtonBackground,
                        ThemeKey.CardText1);
                    addToEventually.Clicked += async (_, _) =>
                    {
                        await PlaceExperimentInQueueAsync(
                            item,
                            upNextLimit,
                            ClipsExperimentQueuePlacement.Eventually,
                            parked: true);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(addToEventually);
                }
                else
                {
                    var moveToNotRun = MakeButton("Move to Not Yet Run", ThemeKey.WarningBackground, ThemeKey.WarningText);
                    moveToNotRun.Clicked += async (_, _) =>
                    {
                        await _service.UnmarkExperimentItemRunAsync(item.Id);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(moveToNotRun);
                    var editDates = MakeButton("Edit Dates", ThemeKey.InfoBackground, ThemeKey.InfoText);
                    editDates.Clicked += async (_, _) => await EditExperimentDatesAsync(item);
                    buttons.Children.Add(editDates);
                }
                var edit = MakeButton("Edit", ThemeKey.InfoBackground, ThemeKey.InfoText);
                edit.Clicked += async (_, _) => await EditExperimentItemAsync(item);
                buttons.Children.Add(edit);
                buttons.Children.Add(CreateDuplicateExperimentButton(item));
                var delete = MakeButton("Delete", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
                delete.Clicked += async (_, _) =>
                {
                    if (!await DisplayAlert("Delete Experiment", $"Delete '{item.Title}'?", "Delete", "Cancel")) return;
                    await _service.DeleteExperimentItemAsync(item.Id);
                    await RefreshAsync();
                };
                buttons.Children.Add(delete);
                if (canMarkRun)
                {
                    var idx = items.IndexOf(item);
                    var reorderRow = new HorizontalStackLayout { Spacing = 6 };

                    var upBtn = MakeButton("↑", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
                    upBtn.FontSize = 12;
                    upBtn.HeightRequest = 30;
                    upBtn.WidthRequest = 40;
                    upBtn.IsEnabled = idx > 0;
                    upBtn.Clicked += async (_, _) =>
                    {
                        var prev = items[idx - 1];
                        (item.SortOrder, prev.SortOrder) = (prev.SortOrder == item.SortOrder)
                            ? (item.SortOrder - 1, prev.SortOrder)
                            : (prev.SortOrder, item.SortOrder);
                        await _service.SaveExperimentItemAsync(item);
                        await _service.SaveExperimentItemAsync(prev);
                        await RefreshAsync();
                    };

                    var downBtn = MakeButton("↓", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
                    downBtn.FontSize = 12;
                    downBtn.HeightRequest = 30;
                    downBtn.WidthRequest = 40;
                    downBtn.IsEnabled = idx < items.Count - 1;
                    downBtn.Clicked += async (_, _) =>
                    {
                        var next = items[idx + 1];
                        (item.SortOrder, next.SortOrder) = (item.SortOrder == next.SortOrder)
                            ? (item.SortOrder, next.SortOrder + 1)
                            : (next.SortOrder, item.SortOrder);
                        await _service.SaveExperimentItemAsync(item);
                        await _service.SaveExperimentItemAsync(next);
                        await RefreshAsync();
                    };

                    reorderRow.Children.Add(upBtn);
                    reorderRow.Children.Add(downBtn);
                    stack.Children.Add(reorderRow);
                }
                stack.Children.Add(buttons);

                var card = MakeCard(stack);
                details.Children.Add(card);
                if (_scrollToExperimentItemId == item.Id)
                {
                    _scrollToExperimentItemId = null;
                    Dispatcher.Dispatch(async () =>
                    {
                        await Task.Yield();
                        await _contentScroll.ScrollToAsync(card, ScrollToPosition.Center, true);
                    });
                }
            }
        }
        sectionToggle.Clicked += (_, _) =>
        {
            double y = _contentScroll.ScrollY;
            isExpanded = !isExpanded;
            if (isExpanded) _expandedExperimentSections.Add(heading); else _expandedExperimentSections.Remove(heading);
            sectionToggle.Text = $"{(isExpanded ? "▼" : "▶")} {heading} ({items.Count})";
            if (isExpanded) BuildRows();
            details.IsVisible = isExpanded;
            RestoreScroll(y);
        };
        if (isExpanded) BuildRows();
    }
    private static (Editor title, Editor steps, Editor prompts, DatePicker start, DatePicker end)
        CreateExperimentItemFields(ClipsExperimentItem? item = null)
    {
        var title = MakeEntry("Experiment title");
        title.Text = item?.Title ?? "";
        var steps = MakeEditor("1. …  2. …  (the steps of this experiment's process)");
        steps.Text = item?.Description ?? "";
        var prompts = MakeEditor("Exact prompts used in this experiment");
        prompts.Text = item?.Prompts ?? "";
        var start = new DatePicker
        {
            Date = item?.StartDate ?? DateTime.Today,
            Format = "dd MMM yyyy",
            HorizontalOptions = LayoutOptions.Start
        };
        var end = new DatePicker
        {
            Date = item?.EndDate ?? DateTime.Today.AddDays(6),
            Format = "dd MMM yyyy",
            HorizontalOptions = LayoutOptions.Start
        };
        return (title, steps, prompts, start, end);
    }

    private static readonly string[] ExperimentModeChoices =
        ["No mode", "Daily", "Weekly", "Monthly", "Dynamic"];

    private Picker CreateExperimentModePicker(
        string? currentMode,
        DatePicker start,
        DatePicker end,
        CheckBox noDates,
        bool applyInitialDefaults = false)
    {
        var normalizedMode = NormalizeExperimentMode(currentMode);
        var picker = (new Picker
            {
                Title = "Choose a mode",
                ItemsSource = ExperimentModeChoices,
                SelectedIndex = Array.FindIndex(
                    ExperimentModeChoices,
                    value => string.Equals(value, normalizedMode, StringComparison.OrdinalIgnoreCase))
            })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        if (picker.SelectedIndex < 0)
            picker.SelectedIndex = 0;

        if (applyInitialDefaults && normalizedMode != "No mode")
        {
            var (defaultStart, defaultEnd) = GetDefaultExperimentDates(normalizedMode);
            noDates.IsChecked = false;
            start.Date = defaultStart;
            end.Date = defaultEnd;
        }

        var selectedIndex = picker.SelectedIndex;
        var datesChangedManually = false;
        var applyingDefaults = false;
        start.DateSelected += (_, _) =>
        {
            if (!applyingDefaults)
                datesChangedManually = true;
        };
        end.DateSelected += (_, _) =>
        {
            if (!applyingDefaults)
                datesChangedManually = true;
        };
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0 || picker.SelectedIndex == selectedIndex)
                return;

            var requestedIndex = picker.SelectedIndex;
            picker.IsEnabled = false;
            try
            {
                var requestedMode = requestedIndex <= 0 || requestedIndex >= ExperimentModeChoices.Length
                    ? ""
                    : ExperimentModeChoices[requestedIndex];
                if (string.IsNullOrEmpty(requestedMode))
                {
                    selectedIndex = requestedIndex;
                    datesChangedManually = false;
                    return;
                }

                if (datesChangedManually)
                {
                    var overwrite = await DisplayAlert(
                        "Replace Dates?",
                        "You changed the dates after selecting the last mode. Replace them with the new mode's default dates?",
                        "Replace",
                        "Keep current mode");
                    if (!overwrite)
                    {
                        picker.SelectedIndex = selectedIndex;
                        return;
                    }
                }

                selectedIndex = requestedIndex;
                var (defaultStart, defaultEnd) = GetDefaultExperimentDates(requestedMode);
                applyingDefaults = true;
                noDates.IsChecked = false;
                start.Date = defaultStart;
                end.Date = defaultEnd;
                datesChangedManually = false;
            }
            finally
            {
                applyingDefaults = false;
                picker.IsEnabled = true;
            }
        };
        return picker;
    }

    private static string GetSelectedExperimentMode(Picker picker) =>
        picker.SelectedIndex <= 0 || picker.SelectedIndex >= ExperimentModeChoices.Length
            ? ""
            : ExperimentModeChoices[picker.SelectedIndex];

    private static string NormalizeExperimentMode(string? mode) =>
        ExperimentModeChoices.FirstOrDefault(value =>
            value != "No mode" &&
            string.Equals(value, mode?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "No mode";

    private static (DateTime Start, DateTime End) GetDefaultExperimentDates(string mode)
    {
        var today = DateTime.Today;
        return mode switch
        {
            "Daily" => (today, today),
            "Monthly" => (today, today.AddMonths(1).AddDays(-1)),
            "Dynamic" => (today, today),
            _ => (today, today.AddDays(6))
        };
    }

    private static void AddExperimentModeBadge(
        VerticalStackLayout stack,
        ClipsExperimentItem item)
    {
        var mode = NormalizeExperimentMode(item.Mode);
        if (mode == "No mode") return;

        var text = mode;
        if (mode == "Dynamic" && item.StartDate.HasValue)
        {
            var day = Math.Max(1, (DateTime.Today - item.StartDate.Value.Date).Days + 1);
            text = $"Dynamic · day {day}";
        }

        var badge = (new Label
        {
            Text = text,
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            Padding = new Thickness(8, 3),
            HorizontalOptions = LayoutOptions.Start
        })
            .ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.CardText2)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground);
        stack.Children.Add(badge);
    }

    private static void AddPastEndDateNote(
        VerticalStackLayout stack,
        ClipsExperimentItem item,
        bool onCard)
    {
        if (item.Status != ClipsExperimentItemStatus.Running ||
            !item.EndDate.HasValue ||
            item.EndDate.Value.Date >= DateTime.Today)
            return;

        stack.Children.Add((new Label
        {
            Text = "past end date",
            FontSize = 11,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(
            Label.TextColorProperty,
            ThemeKey.WarningText,
            onCard ? ThemeKey.CardText2 : ThemeKey.PageText2));
    }

    private void AddDynamicExperimentControls(
        VerticalStackLayout stack,
        ClipsExperimentItem item)
    {
        if (NormalizeExperimentMode(item.Mode) != "Dynamic") return;

        var buttons = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row
        };
        var addDay = MakeButton("+1 day", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
        addDay.Margin = new Thickness(0, 0, 6, 6);
        addDay.Clicked += async (_, _) => await ExtendDynamicExperimentAsync(item, 1);
        buttons.Children.Add(addDay);

        var addWeek = MakeButton("+1 week", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
        addWeek.Margin = new Thickness(0, 0, 6, 6);
        addWeek.Clicked += async (_, _) => await ExtendDynamicExperimentAsync(item, 7);
        buttons.Children.Add(addWeek);

        var extendTo = MakeButton("Extend to…", ThemeKey.InfoBackground, ThemeKey.InfoText);
        extendTo.Margin = new Thickness(0, 0, 6, 6);
        extendTo.Clicked += async (_, _) => await ShowDynamicEndDatePopupAsync(item);
        buttons.Children.Add(extendTo);

        var endToday = MakeButton("End today", ThemeKey.WarningBackground, ThemeKey.WarningText);
        endToday.Margin = new Thickness(0, 0, 0, 6);
        endToday.Clicked += async (_, _) => await SaveDynamicEndDateAsync(item, DateTime.Today);
        buttons.Children.Add(endToday);
        stack.Children.Add(buttons);
    }

    private async Task ExtendDynamicExperimentAsync(ClipsExperimentItem item, int days)
    {
        var today = DateTime.Today;
        var from = item.EndDate.HasValue && item.EndDate.Value.Date >= today
            ? item.EndDate.Value.Date
            : today;
        await SaveDynamicEndDateAsync(item, from.AddDays(days));
    }

    private async Task SaveDynamicEndDateAsync(ClipsExperimentItem item, DateTime endDate)
    {
        if (item.StartDate.HasValue && endDate.Date < item.StartDate.Value.Date)
        {
            await DisplayAlert("Invalid Date", "End date must be on or after the start date.", "OK");
            return;
        }

        item.EndDate = endDate.Date;
        await _service.SaveExperimentItemAsync(item);
        await RefreshAsync();
    }

    private async Task ShowDynamicEndDatePopupAsync(ClipsExperimentItem item)
    {
        var minimumDate = DateTime.Today;
        if (item.StartDate.HasValue && item.StartDate.Value.Date > minimumDate)
            minimumDate = item.StartDate.Value.Date;
        if (item.EndDate.HasValue && item.EndDate.Value.Date > minimumDate)
            minimumDate = item.EndDate.Value.Date;
        var picker = new DatePicker
        {
            Date = minimumDate,
            MinimumDate = minimumDate,
            Format = "dd MMM yyyy",
            HorizontalOptions = LayoutOptions.Start
        };
        var completion = new TaskCompletionSource<DateTime?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;

        void Complete(DateTime? date)
        {
            popup?.Close();
            completion.TrySetResult(date);
        }

        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancel.Clicked += (_, _) => Complete(null);
        var save = MakeButton("Save", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        save.Clicked += (_, _) => Complete(picker.Date.Date);
        var form = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                CreateFieldLabel("New end date"),
                picker
            }
        };
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel, save }
        };
        var header = (new Label
        {
            Text = "Extend Dynamic Experiment",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        popup = ViewportPopup.Show(this, form, actions, header, maximumWidth: 520, maximumHeight: 520);

        var chosenDate = await completion.Task;
        if (chosenDate.HasValue)
            await SaveDynamicEndDateAsync(item, chosenDate.Value);
    }

    private static (CheckBox noDates, View toggleRow, VerticalStackLayout dateFields)
        CreateOptionalDateFields(
            DatePicker start,
            DatePicker end,
            bool noDatesInitially)
    {
        var noDates = new CheckBox
        {
            IsChecked = noDatesInitially,
            VerticalOptions = LayoutOptions.Center
        };
        var noDatesLabel = (new Label
        {
            Text = "No dates yet",
            FontSize = 12,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);
        var toggleRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { noDates, noDatesLabel }
        };
        var dateFields = new VerticalStackLayout
        {
            Spacing = 6,
            IsVisible = !noDatesInitially,
            Children =
            {
                (new Label { Text = "Start date", FontSize = 12 })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                start,
                (new Label { Text = "End date", FontSize = 12 })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                end
            }
        };
        noDates.CheckedChanged += (_, args) => dateFields.IsVisible = !args.Value;
        return (noDates, toggleRow, dateFields);
    }

    private static Label CreateFieldLabel(string text) =>
        (new Label
        {
            Text = text,
            FontSize = 12,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);

    private static View CreateStepsDisplay(string steps) =>
        new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                (new Label
                {
                    Text = "Steps in process",
                    FontSize = 11,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2),
                (new Label
                {
                    Text = string.IsNullOrWhiteSpace(steps) ? "Not defined." : steps,
                    FontSize = 13,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1)
            }
        };

    private View CreateExperimentStepSection(ClipsExperimentItem item)
    {
        var section = new VerticalStackLayout { Spacing = 6 };
        void Render()
        {
            section.Children.Clear();
            section.Children.Add(CreateStepsLlmButtons(item, RefreshSectionAsync));
            AddExperimentPromptCards(section, item);
        }
        async Task RefreshSectionAsync()
        {
            double scrollY = _contentScroll.ScrollY;
            _promptEntriesByItem[item.Id] = await _service.GetPromptsAsync(item);
            Render();
            Dispatcher.Dispatch(async () =>
                await _contentScroll.ScrollToAsync(0, scrollY, false));
        }
        Render();
        return section;
    }

    private void AddExperimentPromptCards(VerticalStackLayout stack, ClipsExperimentItem item,
        Editor? editableSteps = null, View? stepTools = null, Func<Task>? refreshStructure = null)
    {
        var steps = ClipsExperimentService.StepTexts(editableSteps?.Text ?? item.Description);
        var groupRenderers = new List<Action>();
        async Task RefreshGroupsAsync()
        {
            _promptEntriesByItem[item.Id] = await _service.GetPromptsAsync(item);
            foreach (var render in groupRenderers) render();
        }
        void SaveSteps()
        {
            if (editableSteps != null)
                editableSteps.Text = string.Join("\n", steps.Select((text, number) =>
                    $"{number + 1}. {text.ReplaceLineEndings(" ")}"));
        }
        stack.Children.Add(CreateFieldLabel("Steps and prompts"));
        for (int index = 0; index < steps.Count; index++)
        {
            int current = index;
            View stepText;
            if (editableSteps == null)
                stepText = (new Label { Text = steps[index], FontSize = 13,
                    VerticalTextAlignment = TextAlignment.Center,
                    LineBreakMode = LineBreakMode.WordWrap })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            else
            {
                var entry = MakeEntry("Step text");
                entry.Text = steps[index];
                entry.TextChanged += (_, _) =>
                {
                    steps[current] = (entry.Text ?? "").ReplaceLineEndings(" ");
                    SaveSteps();
                };
                entry.Unfocused += async (_, _) => await RefreshGroupsAsync();
                stepText = entry;
            }
            AddGroup(() => steps[current], stepText, index + 1, false);
        }
        if (editableSteps != null)
        {
            var addStep = MakeButton("Add step", ThemeKey.InfoBackground, ThemeKey.InfoText);
            addStep.Clicked += async (_, _) =>
            {
                steps.Add("New step");
                SaveSteps();
                if (refreshStructure != null) await refreshStructure();
            };
            stack.Children.Add(addStep);
            if (stepTools != null) stack.Children.Add(stepTools);
        }
        AddGroup(() => "", (new Label { Text = "Unassigned prompts",
            LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, true);

        void AddGroup(Func<string> getStep, View stepText, int number, bool unassigned)
        {
            var header = new Grid { ColumnSpacing = 4,
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto) } };
            if (number > 0) header.Add(CreateFieldLabel($"{number}."), 0, 0);
            header.Add(stepText, 1, 0);
            var toggle = MakeButton("", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
            toggle.Padding = new Thickness(5, 0);
            header.Add(toggle, 2, 0);
            if (!_service.IsReadOnly)
            {
                var add = MakeButton("+", ThemeKey.InfoBackground, ThemeKey.InfoText);
                add.WidthRequest = 38;
                add.Padding = new Thickness(0);
                add.Clicked += async (_, _) => await AddStepPromptAsync(item, getStep(),
                    RefreshGroupsAsync, steps);
                header.Add(add, 3, 0);
                if (editableSteps != null && !unassigned)
                {
                    var remove = MakeButton("\u2715", ThemeKey.ErrorButtonBackground,
                        ThemeKey.ButtonPrimaryText);
                    remove.WidthRequest = 38;
                    remove.Padding = new Thickness(0);
                    remove.Clicked += async (_, _) =>
                    {
                        if (!await MediaDialogs.ConfirmAsync(this, "Remove step",
                            $"Remove step {number}? Its prompts will become unassigned after saving.",
                            "Remove")) return;
                        steps.RemoveAt(number - 1);
                        SaveSteps();
                        if (refreshStructure != null) await refreshStructure();
                    };
                    header.Add(remove, 4, 0);
                }
            }
            var promptRows = new VerticalStackLayout { Spacing = 4,
                Padding = new Thickness(15, 4, 0, 0) };
            var body = new VerticalStackLayout { Spacing = 4,
                Children = { header, promptRows } };
            var card = (new Frame { Padding = 8, CornerRadius = 8,
                HasShadow = false, Content = body })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
            stack.Children.Add(card);
            string Key() => unassigned ? $"{item.Id}:unassigned" : $"{item.Id}:{getStep()}";
            (int Id, string Title, string Text, string Step)[]? renderedItems = null;
            bool renderedExpanded = false;
            void Render()
            {
                var all = _promptEntriesByItem.GetValueOrDefault(item.Id) ?? [];
                var attached = unassigned
                    ? all.Where(prompt => string.IsNullOrWhiteSpace(prompt.StepText) ||
                        !steps.Contains(prompt.StepText, StringComparer.OrdinalIgnoreCase)).ToList()
                    : all.Where(prompt => string.Equals(prompt.StepText, getStep(),
                        StringComparison.OrdinalIgnoreCase)).ToList();
                toggle.Text = $"\U0001F4CB {attached.Count}";
                bool expanded = _expandedPromptSteps.Contains(Key());
                var currentItems = attached.Select(prompt =>
                    (prompt.Id, prompt.Title, prompt.PromptText, prompt.StepText ?? "")).ToArray();
                if (renderedItems != null && renderedExpanded == expanded &&
                    renderedItems.SequenceEqual(currentItems)) return;
                renderedItems = currentItems;
                renderedExpanded = expanded;
                promptRows.IsVisible = expanded;
                promptRows.Children.Clear();
                if (!expanded) return;
                foreach (var prompt in attached)
                    AddCompactPromptRow(promptRows, prompt, steps, RefreshGroupsAsync);
            }
            toggle.Clicked += (_, _) =>
            {
                if (!_expandedPromptSteps.Add(Key())) _expandedPromptSteps.Remove(Key());
                Render();
            };
            groupRenderers.Add(Render);
            Render();
        }
    }

    private void AddCompactPromptRow(VerticalStackLayout parent, ClipsExperimentPrompt prompt,
        IReadOnlyList<string> steps, Func<Task> refreshGroups)
    {
        var row = new Grid { ColumnSpacing = 4,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto) } };
        row.Add((new Label { Text = prompt.Title, FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
        var copy = MakeButton("Copy", ThemeKey.InfoBackground, ThemeKey.InfoText);
        copy.Padding = new Thickness(5, 0);
        copy.Clicked += async (_, _) => await ClipboardFeedback.CopyAsync(this,
            TrackContext(prompt.PromptText), "Prompt copied.");
        row.Add(copy, 1, 0);
        if (!_service.IsReadOnly)
        {
            var edit = MakeButton("Edit", ThemeKey.NeutralButtonBackground,
                ThemeKey.CardText1);
            edit.Padding = new Thickness(5, 0);
            edit.Clicked += async (_, _) => await EditStepPromptAsync(prompt, refreshGroups);
            row.Add(edit, 2, 0);
            var remove = MakeButton("\u2715", ThemeKey.ErrorButtonBackground,
                ThemeKey.ButtonPrimaryText);
            remove.WidthRequest = 38;
            remove.Padding = new Thickness(0);
            remove.Clicked += async (_, _) =>
            {
                if (!await MediaDialogs.ConfirmAsync(this, "Remove prompt",
                    $"Remove {prompt.Title}?", "Remove")) return;
                await _service.DeletePromptAsync(prompt);
                await refreshGroups();
            };
            row.Add(remove, 3, 0);
        }
        parent.Children.Add(row);
        if (_service.IsReadOnly || !string.IsNullOrWhiteSpace(prompt.StepText) &&
            steps.Contains(prompt.StepText, StringComparer.OrdinalIgnoreCase)) return;
        var move = MakeButton("Move to step…", ThemeKey.SecondaryButtonBackground,
            ThemeKey.ButtonPrimaryText);
        move.HorizontalOptions = LayoutOptions.Start;
        move.Clicked += async (_, _) => await MoveStepPromptAsync(prompt, steps, refreshGroups);
        parent.Children.Add(move);
    }

    private async Task<(string Title, string Content)?> EditPromptFieldsAsync(
        string initialTitle, string initialContent)
    {
        var title = MediaDialogs.StyleEditor(new Editor { Text = initialTitle,
            Placeholder = "Short title" });
        var content = MediaDialogs.StyleEditor(new Editor { Text = initialContent,
            Placeholder = "Prompt content", MinimumHeightRequest = 210,
            AutoSize = EditorAutoSizeOption.TextChanges });
        var body = new VerticalStackLayout { Spacing = 7,
            Children = { MediaDialogs.Label("Title"), title,
                MediaDialogs.Label("Content"), content } };
        var footer = new HorizontalStackLayout { Spacing = 8,
            HorizontalOptions = LayoutOptions.End };
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var save = MediaDialogs.Button("Save", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        void UpdateSave() => save.IsEnabled = !string.IsNullOrWhiteSpace(
            (title.Text ?? "").ReplaceLineEndings(" ")) && !string.IsNullOrWhiteSpace(
            (content.Text ?? "").ReplaceLineEndings("\n"));
        title.TextChanged += (_, _) => UpdateSave();
        content.TextChanged += (_, _) => UpdateSave();
        UpdateSave();
        var done = new TaskCompletionSource<(string Title, string Content)?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        save.Clicked += async (_, _) =>
        {
            content.Unfocus();
            string name = (title.Text ?? "").ReplaceLineEndings(" ").Trim();
            string text = (content.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (name.Length == 0 || text.Length == 0) return;
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult((name, text));
        };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Prompt", ThemeKey.CardText1, 18), 700, 650);
        return await done.Task;
    }

    private async Task AddStepPromptAsync(ClipsExperimentItem item, string step,
        Func<Task> refreshSection, IReadOnlyList<string> steps)
    {
        var existingUnassigned = (_promptEntriesByItem.GetValueOrDefault(item.Id) ?? [])
            .Where(prompt => string.IsNullOrWhiteSpace(prompt.StepText) ||
                !steps.Contains(prompt.StepText, StringComparer.OrdinalIgnoreCase)).ToList();
        string? source = await MediaDialogs.ChooseAsync(this, "Add prompt",
            "Create a prompt or copy an existing prompt.",
            existingUnassigned.Count > 0 && step.Length > 0
                ? ["New prompt", "Copy from Unassigned", "Copy from Quick Access"]
                : ["New prompt", "Copy from Quick Access"]);
        if (source == null) return;
        string title;
        string text;
        if (source == "Copy from Unassigned")
        {
            var choices = existingUnassigned.Select((prompt, index) =>
                $"{index + 1}. {prompt.Title}").ToArray();
            string? choice = await MediaDialogs.ChooseAsync(this, "Copy unassigned prompt",
                "Choose a prompt to copy. The original stays unassigned.", choices);
            int selected = Array.IndexOf(choices, choice);
            if (selected < 0) return;
            title = existingUnassigned[selected].Title;
            text = existingUnassigned[selected].PromptText;
        }
        else if (source == "Copy from Quick Access")
        {
            var quickAccess = Handler?.MauiContext?.Services.GetService<QuickAccessActionService>();
            if (quickAccess == null) return;
            var actions = (await quickAccess.GetAllAsync(_auth.CurrentUsername))
                .Where(action => action.ActionType is "copy_to_clipboard" or "prompt_wrap")
                .OrderBy(action => action.Title, StringComparer.OrdinalIgnoreCase).ToList();
            if (actions.Count == 0)
            {
                await MediaDialogs.NoticeAsync(this, "No Quick Access prompts",
                    "Create a Quick Access prompt first, or choose New prompt.");
                return;
            }
            var choices = actions.Select((action, index) => $"{index + 1}. {action.Title}").ToArray();
            string? choice = await MediaDialogs.ChooseAsync(this, "Copy Quick Access prompt",
                "Choose a prompt to copy into this experiment.", choices);
            int selected = Array.IndexOf(choices, choice);
            if (selected < 0) return;
            title = actions[selected].Title;
            text = actions[selected].PromptText ?? "";
        }
        else
        {
            var fields = await EditPromptFieldsAsync("", "");
            if (fields == null) return;
            title = fields.Value.Title;
            text = fields.Value.Content;
        }
        await _service.SavePromptAsync(new ClipsExperimentPrompt
        {
            ExperimentItemId = item.Id, Username = item.Username,
            StepText = step, Title = title, PromptText = text,
            SortOrder = (_promptEntriesByItem.GetValueOrDefault(item.Id)?.Count ?? 0) + 1
        });
        _expandedPromptSteps.Add(string.IsNullOrWhiteSpace(step) ? $"{item.Id}:unassigned" : $"{item.Id}:{step}");
        await refreshSection();
    }

    private async Task EditStepPromptAsync(ClipsExperimentPrompt prompt, Func<Task> refreshSection)
    {
        var fields = await EditPromptFieldsAsync(prompt.Title, prompt.PromptText);
        if (fields == null) return;
        prompt.Title = fields.Value.Title;
        prompt.PromptText = fields.Value.Content;
        await _service.SavePromptAsync(prompt);
        await refreshSection();
    }

    private async Task MoveStepPromptAsync(ClipsExperimentPrompt prompt, IReadOnlyList<string> steps,
        Func<Task> refreshSection)
    {
        string[] choices = ["Unassigned", .. steps.Select((step, index) => $"{index + 1}. {step}")];
        string? choice = await MediaDialogs.ChooseAsync(this, "Move to step",
            "Choose the destination for this prompt.", choices);
        if (choice == null) return;
        int index = Array.IndexOf(choices, choice);
        if (index < 0) return;
        prompt.StepText = index == 0 ? "" : steps[index - 1];
        await _service.SavePromptAsync(prompt);
        await refreshSection();
    }

    private View CreateStepsLlmButtons(
        Editor titleEntry,
        Editor stepsEditor,
        ClipsExperimentItem? existingItem = null,
        Func<Task>? afterExistingItemSaved = null)
        => CreateStepsLlmButtons(
            () => titleEntry.Text ?? "",
            () => stepsEditor.Text ?? "",
            async importedSteps =>
            {
                stepsEditor.Text = importedSteps;
                if (existingItem == null) return;

                existingItem.Description = importedSteps;
                await _service.SaveExperimentItemAsync(existingItem);
                await DisplayAlert("Steps Saved", "The experiment's steps in process were saved.", "OK");
                if (afterExistingItemSaved != null)
                    await afterExistingItemSaved();
            },
            titleEntry,
            existingItem,
            revised => stepsEditor.Text = revised,
            afterExistingItemSaved);

    private View CreateStepsLlmButtons(ClipsExperimentItem item,
        Func<Task>? afterSaved = null)
        => CreateStepsLlmButtons(
            () => item.Title,
            () => item.Description,
            async importedSteps =>
            {
                item.Description = importedSteps;
                await _service.SaveExperimentItemAsync(item);
                await DisplayAlert("Steps Saved", "The experiment's steps in process were saved.", "OK");
                if (afterSaved != null) await afterSaved();
            },
            existingItem: item,
            afterRevisionApplied: afterSaved);

    private View CreateStepsLlmButtons(
        Func<string> getTitle,
        Func<string> getSteps,
        Func<string, Task> applyStepsAsync,
        Editor? titleEntry = null,
        ClipsExperimentItem? existingItem = null,
        Action<string>? setVisibleSteps = null,
        Func<Task>? afterRevisionApplied = null)
    {
        var define = MakeButton(
            "Define Steps with LLM",
            ThemeKey.SuccessBackground,
            ThemeKey.SuccessText);
        var import = MakeButton(
            "Import Steps",
            ThemeKey.InfoBackground,
            ThemeKey.InfoText);
        import.IsVisible = !_service.IsReadOnly;
        var revise = MakeButton("Revise steps with LLM", ThemeKey.InfoBackground,
            ThemeKey.InfoText);
        revise.IsVisible = existingItem != null;
        revise.Clicked += async (_, _) =>
        {
            if (existingItem != null)
                await ReviseStepsWithLlmAsync(existingItem, getTitle(), getSteps(),
                    setVisibleSteps, afterRevisionApplied);
        };

        void UpdateDefineState() =>
            define.IsEnabled = !string.IsNullOrWhiteSpace(getTitle());

        UpdateDefineState();
        if (titleEntry != null)
            titleEntry.TextChanged += (_, _) => UpdateDefineState();
        async Task ConsultStepsAsync() => await ConsultTrackAsync(
            $"{existingItem?.Id.ToString() ?? "new"}:steps", "Define experiment steps",
            BuildDefineStepsPrompt(getTitle().ReplaceLineEndings("\n").Trim(), getSteps().ReplaceLineEndings("\n").Trim()),
            "BEGIN EXPERIMENT STEPS\n1. First step\n2. Second step\nEND EXPERIMENT STEPS",
            text => TryExtractExperimentSteps(text, out _) ? null : "No valid numbered experiment steps found.",
            async text => {
                TryExtractExperimentSteps(text, out var steps);
                if (await DisplayAlert("Preview steps", _redact(steps), "Use steps", "Cancel")) await applyStepsAsync(steps);
            });
        define.Clicked += async (_, _) => await ConsultStepsAsync();
        import.Clicked += async (_, _) => await ConsultStepsAsync();

        return new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children = { define, revise, import }
        };
    }

    private static string RevisionNotesKey(ClipsExperimentItem item) =>
        $"clips_experiment_revision_notes_{item.Username}_{item.Id}";

    private static string RevisionIdsKey(ClipsExperimentItem item) =>
        $"clips_experiment_revision_ids_{item.Username}_{item.Id}";

    private static string RevisionNextIdKey(ClipsExperimentItem item) =>
        $"clips_experiment_revision_next_id_{item.Username}_{item.Id}";

    private static string RevisionStateKey(ClipsExperimentItem item) =>
        $"clips_experiment_revision_state_{item.Username}_{item.Id}";

    private sealed class RevisionState
    {
        public RevisionState() { }
        public string Notes { get; set; } = "";
        public List<string[]> Ids { get; set; } = [];
        public int NextId { get; set; } = 1;
    }

    private static RevisionState LoadRevisionState(ClipsExperimentItem item)
    {
        string json = DeviceLocalTextStore.Get(RevisionStateKey(item));
        if (json.Length > 0)
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<RevisionState>(json) ?? new();
                loaded.Ids ??= [];
                loaded.Notes ??= "";
                loaded.NextId = Math.Max(1, loaded.NextId);
                return loaded;
            }
            catch (JsonException ex)
            {
                System.Diagnostics.Debug.WriteLine($"Experiment revision file is invalid: {ex}");
            }
        }
        var state = new RevisionState();
        try { state.Notes = Preferences.Default.Get(RevisionNotesKey(item), ""); }
        catch (Exception ex)
        { System.Diagnostics.Debug.WriteLine($"Legacy revision notes could not be read: {ex}"); }
        try
        {
            state.Ids = JsonSerializer.Deserialize<List<string[]>>(
                Preferences.Default.Get(RevisionIdsKey(item), "[]")) ?? [];
        }
        catch (Exception ex)
        { System.Diagnostics.Debug.WriteLine($"Legacy revision IDs could not be read: {ex}"); }
        try { state.NextId = Math.Max(1, Preferences.Default.Get(RevisionNextIdKey(item), 1)); }
        catch (Exception ex)
        { System.Diagnostics.Debug.WriteLine($"Legacy revision ID counter could not be read: {ex}"); }
        SaveRevisionState(item, state);
        foreach (string key in new[] { RevisionNotesKey(item), RevisionIdsKey(item),
                     RevisionNextIdKey(item) })
        {
            try { Preferences.Default.Remove(key); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Legacy revision setting could not be removed: {ex}");
            }
        }
        return state;
    }

    private static void SaveRevisionState(ClipsExperimentItem item, RevisionState state) =>
        DeviceLocalTextStore.Set(RevisionStateKey(item), JsonSerializer.Serialize(state));

    private static void SaveRevisionIds(ClipsExperimentItem item,
        IReadOnlyList<(string Id, string Text)> identities)
    {
        var state = LoadRevisionState(item);
        state.Ids = identities.Select(step => new[] { step.Id, step.Text }).ToList();
        int highest = identities.Select(step => int.TryParse(step.Id[1..], out int id)
            ? id : 0).DefaultIfEmpty(0).Max();
        state.NextId = Math.Max(highest + 1, state.NextId);
        SaveRevisionState(item, state);
    }

    private static List<(string Id, string Text)> GetRevisionIds(ClipsExperimentItem item,
        IReadOnlyList<string> steps)
    {
        var state = LoadRevisionState(item);
        List<string[]> saved = state.Ids;
        var available = saved.Where(row => row != null && row.Length >= 2 &&
            row[0] != null && row[1] != null &&
            Regex.IsMatch(row[0], @"^S\d+$", RegexOptions.IgnoreCase)).ToList();
        int next = Math.Max(state.NextId,
            available.Select(row => int.TryParse(row[0][1..], out int id) ? id : 0)
                .DefaultIfEmpty(0).Max() + 1);
        var identities = new List<(string Id, string Text)>();
        foreach (string step in steps)
        {
            int match = available.FindIndex(row => string.Equals(row[1], step,
                StringComparison.OrdinalIgnoreCase));
            string id = match >= 0 ? available[match][0].ToUpperInvariant() : $"S{next++}";
            if (match >= 0) available.RemoveAt(match);
            identities.Add((id, step));
        }
        SaveRevisionIds(item, identities);
        return identities;
    }

    private string BuildReviseStepsPrompt(string title,
        IReadOnlyList<(string Id, string Text)> steps,
        IReadOnlyList<ClipsExperimentPrompt> prompts, string notes)
    {
        var text = new StringBuilder();
        text.AppendLine("Experiment: " + title.ReplaceLineEndings(" ").Trim());
        text.AppendLine();
        text.AppendLine("Current steps (IDs identify the existing steps):");
        foreach (var step in steps)
        {
            text.AppendLine($"[{step.Id}] {step.Text}");
            var titles = prompts.Where(prompt => string.Equals(prompt.StepText, step.Text,
                StringComparison.OrdinalIgnoreCase)).Select(prompt => prompt.Title).ToList();
            if (titles.Count > 0)
                text.AppendLine("  Attached prompt titles (context only): " +
                    string.Join("; ", titles));
        }
        text.AppendLine();
        text.AppendLine("How I actually ran this experiment:");
        text.AppendLine(notes.ReplaceLineEndings("\n").Trim());
        text.AppendLine();
        text.AppendLine("Rewrite the step list so it matches how I actually ran the experiment. " +
            "Remove steps I did not do, edit steps that changed, add missing steps, and reorder " +
            "steps into the real order. Keep each step one concise, concrete instruction in " +
            "the same style. The attached prompt titles are context only; do not make them " +
            "steps unless my notes say I did them.");
        text.AppendLine("Return ONLY the revised list, one step per line in order. " +
            "For each existing step you keep or edit, use its original ID in this exact format: " +
            "[S3] <text>. For every added step use: [NEW] <text>. Omit removed steps. " +
            "No commentary, headings, or code fences.");
        return TrackContext(text.ToString());
    }

    private static bool TryParseRevisedSteps(string response,
        IReadOnlyList<(string Id, string Text)> existing,
        out List<(string Id, string Text)> revised, out string error)
    {
        revised = [];
        error = "";
        var known = existing.Select(step => step.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in response.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal)) continue;
            line = line.TrimStart('*', '_').TrimStart();
            line = Regex.Replace(line, @"^(?:(?:[-*+]\s+)|(?:#\s*\d+[.)]?\s*)|(?:\d+[.)]\s*))+", "");
            var match = Regex.Match(line,
                @"^(?:\*\*|__)?\[\s*(S\d+|NEW)\s*\](?:\*\*|__)?\s*(?:[-:]\s*)?(.+?)\s*$",
                RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                if (line.Contains("[S", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("[NEW", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"This step line is not in [S3] or [NEW] format: {raw.Trim()}";
                    return false;
                }
                continue;
            }
            string id = match.Groups[1].Value.ToUpperInvariant();
            string stepText = match.Groups[2].Value.Trim().Trim('*', '_', '`', ' ');
            if (stepText.Length == 0)
            {
                error = $"The {id} line has no step text.";
                return false;
            }
            if (id != "NEW" && !known.Contains(id))
            {
                error = $"{id} is not an ID in the current steps. Copy a fresh revision prompt.";
                return false;
            }
            if (id != "NEW" && !used.Add(id))
            {
                error = $"{id} appears more than once. Each existing step can appear once.";
                return false;
            }
            revised.Add((id, stepText));
        }
        if (revised.Count > 0) return true;
        error = "No valid [S3] or [NEW] step lines were found. Paste the LLM's revised list.";
        return false;
    }

    private async Task ReviseStepsWithLlmAsync(ClipsExperimentItem item,
        string title, string currentSteps, Action<string>? setVisibleSteps,
        Func<Task>? afterApplied)
    {
        var identities = GetRevisionIds(item, ClipsExperimentService.StepTexts(currentSteps));
        var prompts = await _service.GetPromptsAsync(item);
        var state = LoadRevisionState(item);
        await ConsultTrackAsync($"{item.Id}:revise", "Revise experiment steps",
            BuildReviseStepsPrompt(title, identities, prompts, state.Notes),
            "Return the complete revised [S3] / [NEW] step list in the response string, preserving stable IDs for existing steps.",
            text => TryParseRevisedSteps(text, identities, out _, out var error) ? null : error,
            async text => {
                TryParseRevisedSteps(text, identities, out var revised, out _);
                await ReviewRevisedStepsAsync(item, identities, revised, async description => {
                    setVisibleSteps?.Invoke(description);
                    if (afterApplied != null) await afterApplied();
                });
            });
    }

    private async Task ReviewRevisedStepsAsync(ClipsExperimentItem item,
        IReadOnlyList<(string Id, string Text)> oldSteps,
        IReadOnlyList<(string Id, string Text)> revised,
        Func<string, Task> afterApplied)
    {
        var oldById = oldSteps.Select((step, index) => (step, index))
            .ToDictionary(row => row.step.Id, StringComparer.OrdinalIgnoreCase);
        var review = new VerticalStackLayout { Spacing = 7 };
        int number = 0;
        foreach (var step in revised)
        {
            number++;
            string status;
            if (step.Id == "NEW") status = "New";
            else
            {
                var old = oldById[step.Id];
                bool edited = !string.Equals(old.step.Text, step.Text, StringComparison.Ordinal);
                bool moved = old.index != number - 1;
                status = edited && moved ? "Edited · moved" : edited ? "Edited" :
                    moved ? "Moved" : "Unchanged";
            }
            string label = step.Id == "NEW" ? $"{number}. [NEW] {step.Text}" :
                $"{number}. [{step.Id}] {step.Text}";
            review.Children.Add(MediaDialogs.Label($"{status}: {label}"));
            if (step.Id != "NEW" && !string.Equals(oldById[step.Id].step.Text,
                step.Text, StringComparison.Ordinal))
                review.Children.Add(MediaDialogs.Label(
                    $"Old: {oldById[step.Id].step.Text} → New: {step.Text}",
                    ThemeKey.CardText2, 12));
        }
        var kept = revised.Where(step => step.Id != "NEW")
            .Select(step => step.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = oldSteps.Where(step => !kept.Contains(step.Id)).ToList();
        review.Children.Add(MediaDialogs.Label($"Removed steps · {removed.Count}"));
        foreach (var step in removed)
            review.Children.Add(MediaDialogs.Label($"[{step.Id}] {step.Text}"));
        if (_service.IsReadOnly)
            review.Children.Add(MediaDialogs.Label("View only on this device. Apply on the primary device."));
        var footer = new HorizontalStackLayout { Spacing = 8,
            HorizontalOptions = LayoutOptions.End };
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var apply = MediaDialogs.Button("Apply", ThemeKey.SuccessButtonBackground);
        apply.IsVisible = !_service.IsReadOnly;
        footer.Children.Add(cancel);
        footer.Children.Add(apply);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult();
        };
        apply.Clicked += async (_, _) =>
        {
            apply.IsEnabled = false;
            try
            {
                var newById = revised.Where(step => step.Id != "NEW")
                    .ToDictionary(step => step.Id, step => step.Text,
                        StringComparer.OrdinalIgnoreCase);
                var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var step in oldSteps)
                {
                    string replacement = newById.GetValueOrDefault(step.Id) ?? "";
                    if (changes.TryGetValue(step.Text, out string? previous) &&
                        !string.Equals(previous, replacement, StringComparison.Ordinal))
                    {
                        await MediaDialogs.NoticeAsync(this, "Cannot apply revision",
                            "Two current steps have identical text but different revisions. " +
                            "Rename one current step before revising.");
                        return;
                    }
                    changes[step.Text] = replacement;
                }
                string description = string.Join("\n", revised.Select((step, index) =>
                    $"{index + 1}. {step.Text}"));
                await _service.ApplyRevisedStepsAsync(item, description, changes);
                int nextId = LoadRevisionState(item).NextId;
                var newIds = revised.Select(step =>
                    (step.Id == "NEW" ? $"S{nextId++}" : step.Id, step.Text)).ToList();
                SaveRevisionIds(item, newIds);
                foreach (var step in oldSteps)
                    if (newById.TryGetValue(step.Id, out string? replacement) &&
                        _expandedPromptSteps.Remove($"{item.Id}:{step.Text}"))
                        _expandedPromptSteps.Add($"{item.Id}:{replacement}");
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult();
                await afterApplied(description);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Step revision failed: {ex}");
                await MediaDialogs.NoticeAsync(this, "Could not apply revised steps", ex.Message);
            }
            finally { apply.IsEnabled = true; }
        };
        popup = ViewportPopup.Show(this, review, footer,
            MediaDialogs.Label("Review revised steps", ThemeKey.CardText1, 18), 720, 720);
        await done.Task;
    }

    private string BuildDefineStepsPrompt(string title, string currentSteps)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine($"I'm running a short-form video experiment titled: {title}.");
        if (!string.IsNullOrWhiteSpace(currentSteps))
        {
            prompt.AppendLine("Current draft of the steps:");
            prompt.AppendLine(currentSteps);
        }
        prompt.AppendLine("Your job is to find out exactly what the steps of this experiment's process are. Ask me one question at a time. Keep asking clarifying questions until every step is unambiguous: what is done, with which tool or model, how many of what, in which order, how results are selected, and what is posted where. Do not stop or summarize until it is fully clear.");
        prompt.AppendLine("When it is clear, reply only with this block and nothing else:");
        prompt.AppendLine("BEGIN EXPERIMENT STEPS");
        prompt.AppendLine("1. <step>");
        prompt.AppendLine("2. <step>");
        prompt.AppendLine("...");
        prompt.Append("END EXPERIMENT STEPS");
        return TrackContext(prompt.ToString());
    }

    private static bool TryExtractExperimentSteps(string response, out string steps)
    {
        var normalized = response.ReplaceLineEndings("\n");
        var lines = normalized.Split('\n');
        var beginIndex = Array.FindIndex(
            lines,
            line => line.Trim().Equals("BEGIN EXPERIMENT STEPS", StringComparison.OrdinalIgnoreCase));
        var endIndex = beginIndex < 0
            ? -1
            : Array.FindIndex(
                lines,
                beginIndex + 1,
                line => line.Trim().Equals("END EXPERIMENT STEPS", StringComparison.OrdinalIgnoreCase));
        if (beginIndex < 0 || endIndex <= beginIndex)
        {
            steps = "";
            return false;
        }

        var numberedSteps = new List<string>();
        for (var index = beginIndex + 1; index < endIndex; index++)
        {
            var match = Regex.Match(lines[index], "^\\s*(\\d+)\\.\\s+(.+?)\\s*$");
            if (!match.Success) continue;
            numberedSteps.Add($"{match.Groups[1].Value}. {match.Groups[2].Value.Trim()}");
        }

        steps = string.Join("\n", numberedSteps);
        return numberedSteps.Count > 0;
    }

    private async Task<bool> ValidateExperimentItemFieldsAsync(
        Editor title,
        DatePicker start,
        DatePicker end,
        bool noDatesYet = false)
    {
        if (string.IsNullOrWhiteSpace(title.Text))
        {
            await DisplayAlert("Title Required", "Enter an experiment title.", "OK");
            return false;
        }
        if (!noDatesYet && end.Date.Date < start.Date.Date)
        {
            await DisplayAlert(
                "Invalid Dates",
                "End date must be on or after the start date.",
                "OK");
            return false;
        }
        return true;
    }

    private async Task EditExperimentItemAsync(ClipsExperimentItem item)
    {
        if (_service.IsReadOnly) return;
        var (title, steps, prompts, start, end) =
            CreateExperimentItemFields(item);
        _promptEntriesByItem[item.Id] = await _service.GetPromptsAsync(item);
        var promptSection = new VerticalStackLayout { Spacing = 5 };
        View stepsLlmButtons = null!;
        stepsLlmButtons = CreateStepsLlmButtons(
            title,
            steps,
            item,
            RefreshPromptSectionAsync);
        async Task RefreshPromptSectionAsync()
        {
            _promptEntriesByItem[item.Id] = await _service.GetPromptsAsync(item);
            promptSection.Children.Clear();
            AddExperimentPromptCards(promptSection, item, steps,
                stepsLlmButtons, RefreshPromptSectionAsync);
        }
        AddExperimentPromptCards(promptSection, item, steps,
            stepsLlmButtons, RefreshPromptSectionAsync);
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        var (noDatesYet, noDatesRow, dateFields) = CreateOptionalDateFields(
            start,
            end,
            noDatesInitially: !item.StartDate.HasValue && !item.EndDate.HasValue);
        var modePicker = CreateExperimentModePicker(
            item.Mode,
            start,
            end,
            noDatesYet);

        void Complete(bool saved)
        {
            popup?.Close();
            completion.TrySetResult(saved);
        }

        var save = MakeButton("Save", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        save.Clicked += async (_, _) =>
        {
            if (_busy || !await ValidateExperimentItemFieldsAsync(
                    title, start, end, noDatesYet.IsChecked)) return;

            _busy = true;
            try
            {
                item.Title = title.Text.Trim();
                item.Description = (steps.Text ?? "").ReplaceLineEndings("\n").Trim();
                item.Mode = GetSelectedExperimentMode(modePicker);
                item.StartDate = noDatesYet.IsChecked ? null : start.Date.Date;
                item.EndDate = noDatesYet.IsChecked ? null : end.Date.Date;
                await _service.SaveExperimentItemAsync(item);
            }
            finally
            {
                _busy = false;
            }
            Complete(true);
        };
        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancel.Clicked += (_, _) => Complete(false);
        var duplicate = CreateDuplicateExperimentButton(item, () => Complete(false));
        var form = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                title,
                promptSection,
                CreateFieldLabel("Mode"),
                modePicker,
                noDatesRow,
                dateFields
            }
        };
        var header = (new Label
        {
            Text = "Edit Experiment",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { duplicate, cancel, save }
        };
        popup = ViewportPopup.Show(
            this,
            form,
            actions,
            header,
            maximumWidth: 720,
            maximumHeight: 760);
        bool saved = await completion.Task;
        if (saved) await RefreshAsync();
    }

    private Button CreateDuplicateExperimentButton(
        ClipsExperimentItem item,
        Action? beforeDuplicate = null)
    {
        var duplicate = MakeButton(
            "Duplicate",
            ThemeKey.NeutralButtonBackground,
            ThemeKey.CardText1);
        duplicate.HorizontalOptions = LayoutOptions.Start;
        duplicate.IsVisible = !_service.IsReadOnly;
        duplicate.Clicked += async (_, _) =>
        {
            beforeDuplicate?.Invoke();
            await DuplicateExperimentItemAsync(item);
        };
        return duplicate;
    }

    private async Task DuplicateExperimentItemAsync(ClipsExperimentItem item)
    {
        var nameEntry = MakeEntry("New experiment name");
        nameEntry.Text = $"{item.Title} (copy)";
        var completion = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;

        void Complete(string? title)
        {
            popup?.Close();
            completion.TrySetResult(title);
        }

        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancel.Clicked += (_, _) => Complete(null);
        var create = MakeButton("Duplicate", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        create.Clicked += async (_, _) =>
        {
            var title = (nameEntry.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                await DisplayAlert("Name Required", "Enter a name for the duplicated experiment.", "OK");
                return;
            }
            Complete(title);
        };
        var form = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                CreateFieldLabel("New name"),
                nameEntry
            }
        };
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel, create }
        };
        var header = (new Label
        {
            Text = "Duplicate Experiment",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        popup = ViewportPopup.Show(
            this,
            form,
            actions,
            header,
            maximumWidth: 560,
            maximumHeight: 480);

        var newTitle = await completion.Task;
        if (newTitle == null) return;

        _busy = true;
        ClipsExperimentItem duplicated;
        try
        {
            duplicated = await _service.DuplicateExperimentItemAsync(item, newTitle);
        }
        finally
        {
            _busy = false;
        }

        _expandedExperimentSections.Add("Not Yet Run");
        _scrollToExperimentItemId = duplicated.Id;
        await RefreshAsync();
    }

    private async Task EditExperimentDatesAsync(ClipsExperimentItem item)
    {
        var startText = await DisplayPromptAsync(
            "Set Start Date",
            "Enter the start date (MM/dd/yyyy).",
            initialValue: (item.StartDate ?? DateTime.Today).ToString("MM/dd/yyyy"));
        if (startText == null) return;

        var endText = await DisplayPromptAsync(
            "Set End Date",
            "Enter the end date (MM/dd/yyyy).",
            initialValue: (item.EndDate ?? DateTime.Today.AddDays(6)).ToString("MM/dd/yyyy"));
        if (endText == null) return;

        startText = startText.ReplaceLineEndings("\n").Trim();
        endText = endText.ReplaceLineEndings("\n").Trim();

        if (!DateTime.TryParseExact(startText, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startDate) ||
            !DateTime.TryParseExact(endText, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate))
        {
            await DisplayAlert("Invalid Dates", "Enter both dates in MM/dd/yyyy format.", "OK");
            return;
        }
        if (endDate < startDate)
        {
            await DisplayAlert("Invalid Dates", "End date must be on or after the start date.", "OK");
            return;
        }

        item.StartDate = startDate.Date;
        item.EndDate = endDate.Date;
        await _service.SaveExperimentItemAsync(item);
        await RefreshAsync();
    }

    private async Task MoveToCurrentlyRunningAsync(ClipsExperimentItem item)
    {
        var current = await _service.GetActiveExperimentItemAsync(
            _auth.CurrentUsername,
            item.ExperimentId);
        if (current != null && current.Id != item.Id)
        {
            var replaceCurrent = await DisplayAlert(
                "Change Currently Running",
                $"Move '{current.Title}' back to Not Yet Run and start '{item.Title}'?",
                "Start",
                "Cancel");
            if (!replaceCurrent) return;

            current.Status = ClipsExperimentItemStatus.NotYetRun;
            await _service.SaveExperimentItemAsync(current);
        }

        item.Status = ClipsExperimentItemStatus.Running;
        await _service.SaveExperimentItemAsync(item);
        await RefreshAsync();
    }


    private async Task ShowExperimentIdeaApprovalsAsync(
        ClipsExperiment experiment,
        List<ParsedExperimentIdea> ideas,
        List<ClipsExperimentItem> existingItems)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        var cards = new VerticalStackLayout { Padding = new Thickness(4), Spacing = 10 };
        var remaining = ideas.Count;
        var nextSortOrder = existingItems.Count == 0 ? 0 : existingItems.Max(item => item.SortOrder) + 1;

        foreach (var idea in ideas)
        {
            var approvalCard = (new Frame
            {
                Padding = 12,
                CornerRadius = 8,
                HasShadow = false
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
            var add = MakeButton("Add", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
            var skip = MakeButton("Skip", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
            var handled = false;
            async Task ResolveAsync(bool shouldAdd)
            {
                if (handled) return;
                handled = true;
                add.IsEnabled = false;
                skip.IsEnabled = false;
                if (shouldAdd)
                {
                    await _service.SaveExperimentItemAsync(new ClipsExperimentItem
                    {
                        Username = _auth.CurrentUsername,
                        ExperimentId = experiment.Id,
                        Title = idea.Title,
                        Description = idea.Description,
                        Status = ClipsExperimentItemStatus.NotYetRun,
                        SortOrder = nextSortOrder++,
                        CreatedDate = DateTime.UtcNow
                    });
                }
                cards.Children.Remove(approvalCard);
                remaining--;
                if (remaining == 0)
                {
                    popup?.Close();
                    completion.TrySetResult();
                }
            }
            add.Clicked += async (_, _) => await ResolveAsync(true);
            skip.Clicked += async (_, _) => await ResolveAsync(false);
            approvalCard.Content = new VerticalStackLayout
            {
                Spacing = 7,
                Children =
                {
                    (new Label { Text = idea.Title, FontSize = 15, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    CreateStepsDisplay(idea.Description),
                    new HorizontalStackLayout { Spacing = 8, Children = { add, skip } }
                }
            };
            cards.Children.Add(approvalCard);
        }

        var header = (new Label
        {
            Text = "Approve Experiment Ideas",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        popup = ViewportPopup.Show(
            this,
            cards,
            header: header,
            maximumWidth: 720,
            maximumHeight: 680);
        await completion.Task;
    }

    private async Task<bool> ShowPriorityApprovalAsync(
        List<ParsedPriorityItem> ranking,
        int? upNextCutoff = null,
        int? upNextDailyLimit = null)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        var list = new VerticalStackLayout { Padding = new Thickness(4), Spacing = 10 };
        void RenderRanking()
        {
            list.Children.Clear();
            if (upNextCutoff.HasValue && upNextCutoff.Value <= 0)
            {
                list.Children.Add((new Label
                {
                    Text = "Up Next cut-off: no items today",
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText2));
            }
            for (var index = 0; index < ranking.Count; index++)
            {
                var currentIndex = index;
                var item = ranking[index];
                var details = new VerticalStackLayout
                {
                    Spacing = 4,
                    Children =
                    {
                        (new Label { Text = $"{index + 1}. {item.Title}", FontSize = 14, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                        (new Label { Text = item.Reason, FontSize = 12, LineBreakMode = LineBreakMode.WordWrap }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3)
                    }
                };
                var up = MakeButton("↑", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
                up.WidthRequest = 42;
                var isFirstEventuallyItem = upNextCutoff.HasValue && index == upNextCutoff.Value;
                up.IsEnabled = index > 0 && !isFirstEventuallyItem;
                up.Clicked += (_, _) =>
                {
                    if (currentIndex <= 0 ||
                        (upNextCutoff.HasValue && currentIndex == upNextCutoff.Value)) return;
                    (ranking[currentIndex - 1], ranking[currentIndex]) =
                        (ranking[currentIndex], ranking[currentIndex - 1]);
                    RenderRanking();
                };
                var down = MakeButton("↓", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
                down.WidthRequest = 42;
                var isLastUpNextItem = upNextCutoff.HasValue && index + 1 == upNextCutoff.Value;
                down.IsEnabled = index < ranking.Count - 1 && !isLastUpNextItem;
                down.Clicked += (_, _) =>
                {
                    if (currentIndex >= ranking.Count - 1 ||
                        (upNextCutoff.HasValue && currentIndex + 1 == upNextCutoff.Value)) return;
                    (ranking[currentIndex + 1], ranking[currentIndex]) =
                        (ranking[currentIndex], ranking[currentIndex + 1]);
                    RenderRanking();
                };
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    ColumnSpacing = 6
                };
                row.Add(details, 0, 0);
                row.Add(up, 1, 0);
                row.Add(down, 2, 0);
                list.Children.Add(MakeCard(row));
                if (upNextCutoff.HasValue &&
                    upNextCutoff.Value > 0 &&
                    index + 1 == upNextCutoff.Value &&
                    index + 1 < ranking.Count)
                {
                    list.Children.Add((new Label
                    {
                        Text = "Up Next ends here today · Do Eventually starts below",
                        FontSize = 12,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalTextAlignment = TextAlignment.Center
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText2));
                }
            }
            if (upNextCutoff.HasValue && upNextCutoff.Value >= ranking.Count && ranking.Count > 0)
            {
                list.Children.Add((new Label
                {
                    Text = $"All queued items are Up Next today (daily limit {upNextDailyLimit ?? upNextCutoff.Value}).",
                    FontSize = 12,
                    HorizontalTextAlignment = TextAlignment.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            }
        }
        RenderRanking();

        void Complete(bool approved)
        {
            popup?.Close();
            completion.TrySetResult(approved);
        }
        var approve = MakeButton("Approve New Order", ThemeKey.SuccessButtonBackground, ThemeKey.ButtonPrimaryText);
        approve.Clicked += (_, _) => Complete(true);
        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        cancel.Clicked += (_, _) => Complete(false);
        var header = (new Label
        {
            Text = "Proposed Priority Order",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel, approve }
        };
        popup = ViewportPopup.Show(
            this,
            list,
            actions,
            header,
            maximumWidth: 720,
            maximumHeight: 680);
        return await completion.Task;
    }

    private async Task ApplyPriorityRankingAsync(
        List<ParsedPriorityItem> ranking,
        List<ClipsExperimentItem> unrunItems)
    {
        var rankByTitle = ranking
            .Select((item, index) => new { item.Title, Rank = index + 1 })
            .GroupBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Rank, StringComparer.OrdinalIgnoreCase);
        var nextUnrankedPosition = ranking.Count + 1;
        foreach (var item in unrunItems)
        {
            item.SortOrder = rankByTitle.TryGetValue(item.Title, out var rank)
                ? rank
                : nextUnrankedPosition++;
            await _service.SaveExperimentItemAsync(item);
        }
    }

    private static List<ParsedExperimentIdea> ParseExperimentIdeas(string response)
    {
        var normalized = response.ReplaceLineEndings("\n").Replace("\"\"", "\"");
        var parsed = new Dictionary<int, ParsedExperimentIdea>();
        foreach (Match match in Regex.Matches(
                     normalized,
                     "newExperiment\\[(\\d+)\\]\\.(title|steps|description)\\s*=\\s*\"((?:\\\\.|[^\"\\\\])*)\"\\s*;",
                     RegexOptions.IgnoreCase))
        {
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!parsed.TryGetValue(index, out var idea))
            {
                idea = new ParsedExperimentIdea { Index = index };
                parsed[index] = idea;
            }
            var value = DecodeLlmValue(match.Groups[3].Value);
            if (match.Groups[2].Value.Equals("title", StringComparison.OrdinalIgnoreCase))
                idea.Title = value;
            else
                idea.Description = value;
        }
        return parsed.Values
            .Where(idea => !string.IsNullOrWhiteSpace(idea.Title) && !string.IsNullOrWhiteSpace(idea.Description))
            .OrderBy(idea => idea.Index)
            .ToList();
    }

    private static List<ParsedPriorityItem> ParsePriorityRanking(string response)
    {
        var normalized = response.Replace("\"\"", "\"");
        var parsed = new Dictionary<int, ParsedPriorityItem>();
        foreach (Match match in Regex.Matches(
                     normalized,
                     "priority\\[(\\d+)\\]\\.(title|reason)\\s*=\\s*\"((?:\\\\.|[^\"\\\\])*)\"\\s*;",
                     RegexOptions.IgnoreCase))
        {
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!parsed.TryGetValue(index, out var item))
            {
                item = new ParsedPriorityItem { Index = index };
                parsed[index] = item;
            }
            var value = DecodeLlmValue(match.Groups[3].Value);
            if (match.Groups[2].Value.Equals("title", StringComparison.OrdinalIgnoreCase))
                item.Title = value;
            else
                item.Reason = value;
        }
        return parsed.Values
            .Where(item => !string.IsNullOrWhiteSpace(item.Title) && !string.IsNullOrWhiteSpace(item.Reason))
            .OrderBy(item => item.Index)
            .ToList();
    }

    private static List<ParsedDataPoint> ParseDataPoints(string response)
    {
        var normalized = response.Replace("\"\"", "\"");
        var parsed = new Dictionary<int, ParsedDataPoint>();
        foreach (Match match in Regex.Matches(
                     normalized,
                     "dataPoint\\[(\\d+)\\]\\s*=\\s*\"((?:\\\\.|[^\"\\\\])*)\"\\s*;",
                     RegexOptions.IgnoreCase))
        {
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var text = DecodeLlmValue(match.Groups[2].Value);
            if (index > 0 && !string.IsNullOrWhiteSpace(text))
                parsed[index] = new ParsedDataPoint { Index = index, Text = text };
        }

        return parsed.Values
            .OrderBy(item => item.Index)
            .ToList();
    }

    private static string DecodeLlmValue(string value)
        => value.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();

    private string BuildExperimentIdeasPrompt(
        ClipsExperiment container,
        IReadOnlyList<ClipsExperimentItemStatistics> statistics,
        List<ClipsPost> posts,
        List<ClipsDataPoint> dataPoints,
        List<ClipsExperimentItem> experimentItems,
        List<ClipsExperimentItem> unrunItems,
        List<ClipsExperimentItem> upNextItems,
        List<ClipsExperimentItem> eventualItems)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("Here are my video experiment results. Suggest 10 new experiments I haven't tried yet, ordered by expected impact. Build on what performed best and avoid repeating what underperformed.");
        prompt.AppendLine();
        prompt.AppendLine("Experiment results:");
        if (statistics.Count == 0)
        {
            prompt.AppendLine("No running or completed experiments have stats yet. Falling back to the current post-based context:");
            AppendPosts(prompt, posts, experimentItems);
        }
        else
        {
            prompt.AppendLine(BuildExperimentStatsReport(container, statistics));
        }
        prompt.AppendLine();
        prompt.AppendLine("Data points (observations):");
        AppendDataPoints(prompt, dataPoints);
        prompt.AppendLine();
        prompt.AppendLine("Not Yet Run experiments (do not repeat these):");
        if (unrunItems.Count == 0)
            prompt.AppendLine("None.");
        else
            foreach (var item in unrunItems)
                prompt.AppendLine($"- {item.Title}");
        prompt.AppendLine();
        prompt.AppendLine("Up Next experiments (do not repeat these):");
        if (upNextItems.Count == 0)
            prompt.AppendLine("None.");
        else
            foreach (var item in upNextItems)
                prompt.AppendLine($"- {item.Title}");
        prompt.AppendLine();
        prompt.AppendLine("Do Eventually experiments (do not repeat these):");
        if (eventualItems.Count == 0)
            prompt.AppendLine("None.");
        else
            foreach (var item in eventualItems)
                prompt.AppendLine($"- {item.Title}");
        prompt.AppendLine();
        prompt.AppendLine("Return each suggestion as:");
        prompt.AppendLine("Title: [short name]");
        prompt.AppendLine("Steps in process: [numbered steps for how to run the experiment]");
        prompt.AppendLine();
        prompt.AppendLine("Return your suggestions in this exact C# parseable format:");
        prompt.AppendLine("newExperiment[1].title = \"Title here\";");
        prompt.AppendLine("newExperiment[1].steps = \"1. First step\\n2. Second step\";");
        prompt.AppendLine("newExperiment[2].title = \"Title here\";");
        prompt.AppendLine("newExperiment[2].steps = \"1. First step\\n2. Second step\";");
        prompt.Append("(continue for all suggestions)");
        return TrackContext(prompt.ToString());
    }

    private static List<ClipsExperimentItemStatistics> GetExperimentResultStatistics(
        IEnumerable<ClipsExperimentItemStatistics> statistics) =>
        statistics
            .Where(item =>
                item.Experiment.Status == ClipsExperimentItemStatus.Running ||
                item.Experiment.Status == ClipsExperimentItemStatus.Completed)
            .ToList();

    private string BuildPriorityRankingPrompt(
        List<ClipsPost> posts,
        List<ClipsDataPoint> dataPoints,
        List<ClipsExperimentItem> experimentItems,
        List<ClipsExperimentItem> unrunItems)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("Here is my video experiment data. Rank the following unrun experiments by priority based on my performance data.");
        prompt.AppendLine();
        prompt.AppendLine("Posts with retention scores:");
        AppendPosts(prompt, posts, experimentItems);
        prompt.AppendLine();
        prompt.AppendLine("Data points:");
        AppendDataPoints(prompt, dataPoints);
        prompt.AppendLine();
        prompt.AppendLine("Unrun experiments to rank:");
        if (unrunItems.Count == 0)
            prompt.AppendLine("None.");
        else
            for (var index = 0; index < unrunItems.Count; index++)
            {
                prompt.AppendLine($"{index + 1}. {unrunItems[index].Title}");
                prompt.AppendLine("Steps in process:");
                prompt.AppendLine(string.IsNullOrWhiteSpace(unrunItems[index].Description)
                    ? "Not defined."
                    : unrunItems[index].Description);
            }
        prompt.AppendLine();
        prompt.AppendLine("Return the experiments ranked 1 to N with a one-sentence reason for each ranking.");
        prompt.AppendLine();
        prompt.AppendLine("Return the re-ranked list in this exact C# parseable format:");
        prompt.AppendLine("priority[1].title = \"Exact experiment title\";");
        prompt.AppendLine("priority[1].reason = \"One sentence reason\";");
        prompt.AppendLine("priority[2].title = \"Exact experiment title\";");
        prompt.AppendLine("priority[2].reason = \"One sentence reason\";");
        prompt.Append("(continue for all unrun experiments in priority order)");
        return TrackContext(prompt.ToString());
    }

    private static void AppendPosts(
        StringBuilder prompt,
        List<ClipsPost> posts,
        List<ClipsExperimentItem> experimentItems)
    {
        if (posts.Count == 0)
        {
            prompt.AppendLine("None.");
            return;
        }

        var groupedPosts = posts
            .Select(post => new
            {
                Post = post,
                Experiment = FindExperimentForPost(post, experimentItems)
            })
            .GroupBy(item => item.Experiment?.Id)
            .OrderByDescending(group =>
                group.First().Experiment?.StartDate.HasValue == true ||
                group.First().Experiment?.EndDate.HasValue == true)
            .ThenByDescending(group =>
                group.First().Experiment?.StartDate ?? group.First().Experiment?.EndDate)
            .ToList();

        foreach (var group in groupedPosts)
        {
            var experiment = group.First().Experiment;
            prompt.AppendLine(experiment == null
                ? "No matching experiment:"
                : $"{experiment.Title} ({FormatDateRange(experiment)}):");
            foreach (var item in group)
            {
                var post = item.Post;
                prompt.AppendLine($"- {post.Title} | Hook: {post.Concept} | Length: {VideoPostLength.Format(post.VideoLengthSeconds)}");
            }
        }
    }

    private static ClipsExperimentItem? FindExperimentForPost(
        ClipsPost post,
        IEnumerable<ClipsExperimentItem> experimentItems)
    {
        if (!post.ExperimentItemId.HasValue) return null;
        return experimentItems.FirstOrDefault(item => item.Id == post.ExperimentItemId.Value);
    }

    private static string BuildExperimentStatsReport(
        ClipsExperiment container,
        IReadOnlyList<ClipsExperimentItemStatistics> statistics)
    {
        var report = new StringBuilder();
        report.AppendLine("AI CLIPS EXPERIMENT STATS");
        report.AppendLine($"Collection: {container.Name}");
        report.AppendLine($"Experiments with posts: {statistics.Count}");
        report.AppendLine();

        foreach (var experimentStats in statistics)
        {
            var item = experimentStats.Experiment;
            report.AppendLine($"=== {item.Title} ===");
            report.AppendLine($"Mode: {NormalizeExperimentMode(item.Mode)}");
            report.AppendLine("Steps in process:");
            report.AppendLine(string.IsNullOrWhiteSpace(item.Description) ? "Not defined" : item.Description.Trim());
            report.AppendLine("Prompts:");
            report.AppendLine(string.IsNullOrWhiteSpace(item.Prompts) ? "Not defined" : item.Prompts.Trim());
            report.AppendLine($"Date range: {FormatDateRange(item)}");
            report.AppendLine($"Status: {FormatExperimentStatus(item)}");
            report.AppendLine($"Posts: {experimentStats.PostCount}");

            if (experimentStats.Platforms.Count == 0)
            {
                report.AppendLine("Platform data: None recorded");
            }
            else
            {
                foreach (var platformStats in experimentStats.Platforms)
                {
                    report.AppendLine();
                    report.AppendLine($"{platformStats.Platform.Name}:");
                    AppendPlatformAggregate(report, platformStats.AllPosts, "  ");
                    if (platformStats.Outliers.Count == 0) continue;

                    report.AppendLine("  Outliers:");
                    foreach (var outlier in platformStats.Outliers)
                    {
                        var postName = string.IsNullOrWhiteSpace(outlier.Post.Title)
                            ? $"Post #{outlier.Post.Id}"
                            : outlier.Post.Title.Trim();
                        report.AppendLine(
                            $"    - {postName} | {outlier.Post.PostedDate:yyyy-MM-dd} | " +
                            $"{outlier.Views:N0} views | viral outlier");
                    }

                    report.AppendLine("  Excluding outliers:");
                    AppendPlatformAggregate(report, platformStats.ExcludingOutliers!, "    ");
                }
            }

            report.AppendLine();
        }

        report.AppendLine("CROSS-EXPERIMENT SUMMARY");
        report.AppendLine("Experiment | Posts | Average views per platform excluding outliers | Average 10s retention per platform | Outliers");
        foreach (var experimentStats in statistics)
        {
            var averageViews = experimentStats.Platforms.Count == 0
                ? "-"
                : string.Join("; ", experimentStats.Platforms.Select(platform =>
                {
                    var aggregate = platform.ExcludingOutliers ?? platform.AllPosts;
                    return $"{platform.Platform.Name}: {FormatNumber(aggregate.AverageViews)}";
                }));
            var averageRetention = experimentStats.Platforms.Count == 0
                ? "-"
                : string.Join("; ", experimentStats.Platforms.Select(platform =>
                    $"{platform.Platform.Name}: {FormatPercent(platform.AllPosts.AverageRetention10s)}"));
            var outlierCount = experimentStats.Platforms.Sum(platform => platform.Outliers.Count);
            var title = experimentStats.Experiment.Title.Replace("|", "/").Trim();
            report.AppendLine(
                $"{title} | {experimentStats.PostCount} | {averageViews} | {averageRetention} | {outlierCount}");
        }

        return report.ToString().TrimEnd();
    }

    private static void AppendPlatformAggregate(
        StringBuilder report,
        ClipsExperimentPlatformAggregate aggregate,
        string indent)
    {
        report.AppendLine($"{indent}Posts with data: {aggregate.PostsWithData}");
        if (aggregate.PostsWithViews == 0)
        {
            report.AppendLine($"{indent}Views: Not recorded");
        }
        else
        {
            report.AppendLine(
                $"{indent}Views ({aggregate.PostsWithViews} posts): total {aggregate.TotalViews:N0}; " +
                $"average {FormatNumber(aggregate.AverageViews)}; median {FormatNumber(aggregate.MedianViews)}; " +
                $"min {aggregate.MinimumViews:N0}; max {aggregate.MaximumViews:N0}");
        }

        report.AppendLine(
            $"{indent}Average retention: 10s {FormatPercent(aggregate.AverageRetention10s)}; " +
            $"20s {FormatPercent(aggregate.AverageRetention20s)}; " +
            $"30s {FormatPercent(aggregate.AverageRetention30s)}");
    }

    private static string FormatExperimentStatus(ClipsExperimentItem item)
        => item.Status switch
        {
            ClipsExperimentItemStatus.Queued => "Queued",
            ClipsExperimentItemStatus.Running => "Currently running",
            ClipsExperimentItemStatus.Completed => "Completed",
            _ => "Not yet run"
        };

    private static string FormatNumber(double? value) =>
        value.HasValue ? value.Value.ToString("N2").TrimEnd('0').TrimEnd('.') : "-";

    private static string FormatPercent(double? value) =>
        value.HasValue ? $"{value.Value:0.##}%" : "-";

    private static string FormatDateRange(ClipsExperimentItem item)
    {
        if (!item.StartDate.HasValue && !item.EndDate.HasValue)
            return "No dates set";
        if (!item.StartDate.HasValue)
            return $"Through {item.EndDate!.Value:MMM d, yyyy}";
        if (!item.EndDate.HasValue)
            return $"From {item.StartDate.Value:MMM d, yyyy}";

        var start = item.StartDate.Value;
        var end = item.EndDate.Value;
        return start.Year == end.Year
            ? $"{start:MMM d} – {end:MMM d, yyyy}"
            : $"{start:MMM d, yyyy} – {end:MMM d, yyyy}";
    }

    private static void AppendDataPoints(StringBuilder prompt, List<ClipsDataPoint> dataPoints)
    {
        if (dataPoints.Count == 0)
        {
            prompt.AppendLine("None.");
            return;
        }

        foreach (var dataPoint in dataPoints)
            prompt.AppendLine($"- {dataPoint.CreatedDate.ToLocalTime():yyyy-MM-dd}: {dataPoint.Text}");
    }

    private async Task BuildAveragesSectionAsync(ClipsExperiment experiment, List<ClipsPost> posts)
    {
        var averages = await _service.GetConceptAveragesByPlatformAsync(
            experiment.Id,
            posts.Select(post => post.Id).ToList());
        _content.Children.Add((new Label
        {
            Text = "Concept Averages",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        if (averages.Count == 0)
        {
            _content.Children.Add((new Label { Text = "Averages appear after posts are added.", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
            return;
        }

        var allPlatforms = averages.Values
            .SelectMany(byPlatform => byPlatform.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(platform => platform)
            .ToList();

        foreach (var platformName in allPlatforms)
        {
            _content.Children.Add((new Label
            {
                Text = platformName,
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                Margin = new Thickness(0, 8, 0, 0)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText1));

            var platformStats = averages
                .Where(item => item.Value.ContainsKey(platformName))
                .ToDictionary(item => item.Key, item => item.Value[platformName]);

            if (platformStats.Count == 0) continue;

            double best10 = platformStats.Values.Max(value => value.avg10);
            double best20 = platformStats.Values.Max(value => value.avg20);
            double best30 = platformStats.Values.Max(value => value.avg30);
            int bestViews = platformStats.Values.Max(value => value.totalViews);

            var grid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto)
                },
                RowSpacing = 5,
                ColumnSpacing = 8
            };
            AddCell(grid, "Concept", 0, 0, true);
            AddCell(grid, "10s", 1, 0, true);
            AddCell(grid, "20s", 2, 0, true);
            AddCell(grid, "30s", 3, 0, true);
            AddCell(grid, "Views", 4, 0, true);
            AddCell(grid, "Posts", 5, 0, true);

            int row = 1;
            foreach (var item in platformStats.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
            {
                var value = item.Value;
                AddCell(grid, item.Key, 0, row, false);
                AddCell(grid, FormatAverage(value.avg10, best10), 1, row, value.avg10 == best10 && best10 > 0);
                AddCell(grid, FormatAverage(value.avg20, best20), 2, row, value.avg20 == best20 && best20 > 0);
                AddCell(grid, FormatAverage(value.avg30, best30), 3, row, value.avg30 == best30 && best30 > 0);
                AddCell(grid, value.totalViews > 0 ? value.totalViews.ToString() : "-", 4, row, value.totalViews == bestViews && bestViews > 0);
                AddCell(grid, value.count.ToString(), 5, row, false);
                row++;
            }
            _content.Children.Add((new Frame { Content = grid, Padding = 10, HasShadow = false }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
        }
    }

    private static void AddCell(Grid grid, string text, int column, int row, bool highlight)
    {
        var label = (new Label
        {
            Text = text,
            FontSize = 11,
            FontAttributes = highlight ? FontAttributes.Bold : FontAttributes.None,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, highlight ? ThemeKey.SuccessText : ThemeKey.CardText1, ThemeKey.PageText3);
        grid.Add(label, column, row);
    }

    private static string FormatAverage(double value, double best)
        => value == best && best > 0 ? $"{value:F1}% ★" : $"{value:F1}%";

    private static Editor MakeEditor(string placeholder)
        => (new Editor(){
            Placeholder = placeholder,
            FontSize = 13,
            MinimumHeightRequest = 90,
            AutoSize = EditorAutoSizeOption.TextChanges
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);

    private static Frame MakeCard(View content)
        => (new Frame(){
            Content = content,
            Padding = 12,
            CornerRadius = 8,
            HasShadow = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);

    private static Editor MakeEntry(string placeholder, bool numeric = false, double? value = null)
        => (new Editor(){
            Placeholder = placeholder,
            Text = value.HasValue ? value.Value.ToString("0.##") : "",
            Keyboard = numeric ? Keyboard.Numeric : Keyboard.Default,
            FontSize = 13,
            MinimumHeightRequest = 48, AutoSize = EditorAutoSizeOption.TextChanges
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);

    private static Button MakeButton(string text, ThemeKey background, ThemeKey foreground)
        => (new Button(){
            Text = text,
            CornerRadius = 7,
            HeightRequest = 38,
            FontSize = 12,
            Padding = new Thickness(12, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, background).ThemeColor(Button.TextColorProperty, foreground);

    private static double? ParseScore(string? text)
    {
        if (!double.TryParse(text, out var value)) return null;
        return Math.Clamp(value, 0, 100);
    }

    private static bool IsComplete(ClipsPost post) => false;

    private sealed record ExperimentSummaryRow(
        ClipsExperimentItem Experiment,
        int PostCount,
        long? TotalViews,
        double? AverageViewsPerPost,
        double? AverageRetention10s,
        IReadOnlyDictionary<int, ClipsExperimentPlatformStatistics> Platforms,
        bool HasOutlier);

    private sealed class ParsedExperimentIdea
    {
        public int Index { get; set; }
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
    }

    private sealed class ParsedPriorityItem
    {
        public int Index { get; set; }
        public string Title { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    private sealed class ParsedDataPoint
    {
        public int Index { get; set; }
        public string Text { get; set; } = "";
    }
}
