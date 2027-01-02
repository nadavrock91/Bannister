using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private Grid _pageHost = null!, _inputBlocker = null!;
    private View _loadingVisual = null!;
    private ActivityIndicator _loadingSpinner = null!;
    private Label _loadingText = null!;
    private VideoExperimentLoadCoordinator _loads = null!;
    // Async-local build state keeps an idle warm-up isolated from the visible tab's handlers.
    private readonly AsyncLocal<TabView?> _buildingView = new();
    private TabView _activeView = new();
    private TabView ViewState => _buildingView.Value ?? _activeView;
    private readonly Dictionary<(string Track, string Tab), TabView> _tabViews = new();
    private Grid _tabHost = null!;
    private Action<string> _timingLog = text => System.Diagnostics.Debug.WriteLine(text);
    private void OnVideoDataChanged(ClipsExperimentService.DataChange change)
    {
        // Read-time legacy reconciliation is already represented by its own build.
        if (_buildingView.Value != null) return;
        void Invalidate() {
            if (change.Kind.StartsWith("foundation:", StringComparison.Ordinal)) { _ = RefreshFoundationViewsAsync(); return; }
            if (change.Metrics is { } metrics && change.ExperimentId is int parent) {
                PublishPlatformMetrics(parent, metrics); _ = RefreshFoundationViewsAsync(); return;
            }
            if (change.Post is { } post) { PublishPostChange(post); return; }
            foreach (var view in _tabViews.Values) {
                if (ReferenceEquals(view, _activeView)) continue; // visible view patches itself
                if (change.ExperimentId is > 0 && view.ParentId != change.ExperimentId &&
                    !(change.Kind == "root" && view.ParentId == 0)) continue;
                if (change.Track != null && view._track != change.Track) continue;
                if (change.ItemId is int item && !view._experimentItems.Any(i => i.Id == item)) continue;
                bool affected = change.Kind switch {
                    "post" or "metrics" or "item" => view._activeTab is "Posts" or "Experiments" or "Lined up",
                    "prompt" or "queue" => view._activeTab is "Experiments" or "Lined up",
                    "correlation" => view._activeTab == "Suspected correlations",
                    "point" => view._activeTab is "Data Points" or "Experiments" or "Lined up",
                    "platform" => view._activeTab is "Posts" or "Experiments" or "Lined up",
                    _ => true
                };
                if (affected) view.Dirty = true;
            }
        }
        if (MainThread.IsMainThread) Invalidate(); else Dispatcher.Dispatch(Invalidate);
    }
    private CancellationTokenSource _pageLifetime = new();
    private VideoExperimentLoadCoordinator.Load? _loadContext { get => ViewState.Load; set => ViewState.Load = value; }
    private sealed class TabView
    {
        public Dictionary<string, Action<bool>> SectionExpansion = [];
        public Dictionary<string, Action<bool>> CardExpansion = [];
        public ExperimentCatalog? Catalog;
        public VideoFoundationSnapshot? Foundation;
        public DataGridView? SummaryGrid;
        public Dictionary<string, (ContentView Host, string Signature)> Regions = [];
        public Action? UpdatePlatformInputs;
        public VerticalStackLayout _content = new();
        public VerticalStackLayout? _experimentSummaryContainer;
        public ScrollView _contentScroll = new();
        public Editor _titleEntry = null!;
        public Editor _conceptEntry = null!;
        public DatePicker _datePicker = null!;
        public List<ClipsExperimentPlatform> _platforms = [];
        public List<ClipsExperimentItem> _experimentItems = [];
        public List<ClipsExperimentItem> _visiblePostExperiments = [];
        public Dictionary<int, List<ClipsExperimentPrompt>> _promptEntriesByItem = [];
        public HashSet<int> _selectedPostIds = [];
        public Button? _assignSelectedPostsButton;
        public bool _postSelectionMode = false;
        public string _activeTab = "Posts";
        public string _track = VideoExperimentTracks.VisualStories;
        public ContentView? _postSummaryRegion;
        public ContentView? _postListRegion;
        public ContentView? _postAveragesRegion;
        public List<ClipsPost> _visiblePosts = [];
        public List<ClipsPost> _cachedPosts = [];
        public Func<string, string> _redact = text => text;
        public Dictionary<int, List<ClipsPostPlatformData>> _cachedPlatformData = [];
        public VideoExperimentLoadCoordinator.Load? Load;
        public Task? Build;
        public bool Ready, Dirty;
        public int ParentId;
        public Action? SelectionChanged;
        public Action? OnActivate;
        public double RestoreY;
        public Task Presentation = Task.CompletedTask;
    }

    private bool _suppressTrackSelection;
    private bool _pageVisible;

    private void BuildLoadingHost()
    {
        _loadingText = new Label { FontSize = 16, HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        _loadingSpinner = new ActivityIndicator { WidthRequest = 38, HeightRequest = 38 }
            .ThemeColor(ActivityIndicator.ColorProperty, ThemeKey.ButtonPrimaryBackground);
        var panel = MakeCard(new VerticalStackLayout { Spacing = 12, Children = { _loadingSpinner, _loadingText } });
        panel.HorizontalOptions = panel.VerticalOptions = LayoutOptions.Center;
        panel.MaximumWidthRequest = 420;
        var shade = new BoxView().ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        _loadingVisual = new Grid { IsVisible = false, Padding = 16, Children = { shade, panel } };
        // A transparent barrier blocks input immediately; its visible panel is delayed.
        _inputBlocker = new Grid { IsVisible = false, InputTransparent = false, ZIndex = int.MaxValue,
            BackgroundColor = Colors.Transparent, Children = { _loadingVisual } };
        _pageHost = new Grid { Children = { _root, _inputBlocker } };
        Content = _pageHost;
        _loads = new VideoExperimentLoadCoordinator(locked => {
            _refreshing = locked;
            _root.IsEnabled = !locked; _inputBlocker.IsVisible = locked;
        }, label => {
            _loadingText.Text = label; _loadingSpinner.IsRunning = true; _loadingVisual.IsVisible = true;
        }, () => {
            _loadingSpinner.IsRunning = false; _loadingVisual.IsVisible = false;
        }, ShowViewLoadErrorAsync, text => _timingLog(text));
    }

    private async Task ShowViewLoadErrorAsync(Exception ex)
    {
        System.Diagnostics.Debug.WriteLine($"[Video Experiments] View load failed: {ex}");
        if (!_pageVisible) return;
        SynchronizeViewSelectors();
        if (_renderedTrack.Length == 0) {
            var retry = MakeButton("Retry", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
            retry.Clicked += async (_, _) => await RefreshAsync();
            _content.Children.Clear();
            _content.Children.Add(new Label { Text = "Video Experiments could not load. Retry when ready.", FontSize = 16 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
            _content.Children.Add(retry);
        }
        await DisplayAlert("Could not load Video Experiments", _redact(ex.Message), "OK");
    }

    private void SynchronizeViewSelectors()
    {
        _suppressTrackSelection = true;
        try { _trackPicker.SelectedIndex = _track == VideoExperimentTracks.Vlogs ? 1 : 0; BuildTabs(); }
        finally { _suppressTrackSelection = false; }
    }

    private async Task RequestViewAsync(string track, string tab, string label, bool userInitiated, bool refresh = false)
    {
        if (!MainThread.IsMainThread) {
            await MainThread.InvokeOnMainThreadAsync(() => RequestViewAsync(track, tab, label, userInitiated, refresh));
            return;
        }
        bool loading = _loads.IsLoading;
        if ((userInitiated && (loading || _busy || _pendingCorrelationWrites > 0 || _refreshing)) ||
            (!loading && (_busy || _pendingCorrelationWrites > 0 || _refreshing)))
        { SynchronizeViewSelectors(); return; }
        if (refresh && _tabViews.TryGetValue((track, tab), out var stale)) stale.Dirty = true;
        if (_tabViews.TryGetValue((track, tab), out var cached) && cached.Ready && !cached.Dirty && !loading) {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try {
                ActivateTab(cached);
                _timingLog($"[Video Experiments timing] {label}: cached visibility switch {watch.Elapsed.TotalMilliseconds:F1} ms (no queries/build/scroll restore)");
                StartWarmTabs(track);
            }
            catch (Exception ex) { await ShowViewLoadErrorAsync(ex); }
            return;
        }
        await _loads.RunAsync(label, async load => {
            var view = await GetTabAsync(track, tab, _pageLifetime.Token).WaitAsync(TimeSpan.FromSeconds(45), load.Token);
            load.Check();
            ActivateTab(view);
            // A frame yield is cancellable and bounded. ScrollToAsync can wait forever on
            // Windows when ChangeView produces no ViewChanged event (including 0 -> 0).
            await load.MeasureAsync("publish/layout frame", () => view.Presentation.WaitAsync(TimeSpan.FromSeconds(3), load.Token));
        });
        if (_pageVisible) StartWarmTabs(_track);
    }

    private void InvalidateCachedTabs()
    {
        foreach (var view in _tabViews.Values) view.Dirty = true;
    }

    private async Task<TabView> GetTabAsync(string track, string tab, CancellationToken token)
    {
        if (!_tabViews.TryGetValue((track, tab), out var view) || view.Dirty ||
            view.Build?.IsFaulted == true || view.Build?.IsCanceled == true) {
            double y = view?._contentScroll.ScrollY ?? 0;
            view = new TabView { _track = track, _activeTab = tab, RestoreY = y };
            view._content = new VerticalStackLayout { Spacing = 12 };
            view._contentScroll = new ScrollView { Content = view._content, IsVisible = false };
            _tabViews[(track, tab)] = view;
        }
        view.Build ??= BuildTabAsync(view, token);
        await view.Build;
        token.ThrowIfCancellationRequested();
        if (view.Dirty) return await GetTabAsync(track, tab, token);
        return view;
    }

    private async Task BuildTabAsync(TabView view, CancellationToken token)
    {
        _buildingView.Value = view;
        var timer = new VideoExperimentLoadCoordinator(_ => { }, _ => { }, () => { },
            ex => Task.FromException(ex), text => _timingLog(text));
        using var cancellation = token.Register(timer.Cancel);
        try {
            token.ThrowIfCancellationRequested();
            await timer.RunAsync($"{VideoExperimentTracks.Label(view._track)} / {view._activeTab} first build", async load => {
                view.Load = load;
                try { await BuildRequestedContentAsync(); load.Check(); }
                finally { view.Load = null; }
                await load.MeasureAsync("prepare hidden native handlers", () => {
                    if (!_tabHost.Children.Contains(view._contentScroll)) _tabHost.Children.Add(view._contentScroll);
                    return Task.CompletedTask;
                });
                view.Ready = true;
            });
            token.ThrowIfCancellationRequested();
            if (!view.Ready) throw new OperationCanceledException(token);
        }
        finally { _buildingView.Value = null; }
    }

    private void ActivateTab(TabView view)
    {
        MountVideoJarvisHost(view);
        if (ReferenceEquals(view, _activeView) && view._contentScroll.IsVisible) {
            if (view._activeTab == "Lined up") view.OnActivate?.Invoke();
            return;
        }
        var presentation = System.Diagnostics.Stopwatch.StartNew();
        var previous = _activeView;
        try {
            if (!_tabHost.Children.Contains(view._contentScroll)) _tabHost.Children.Add(view._contentScroll);
            foreach (var child in _tabHost.Children.OfType<View>()) child.IsVisible = ReferenceEquals(child, view._contentScroll);
            _activeView = view;
            CollapseExperimentCards(view);
            Preferences.Default.Set("video_experiments_track_" + _auth.CurrentUsername, _track == VideoExperimentTracks.Vlogs ? 1 : 0);
            view.OnActivate?.Invoke();
            SynchronizeViewSelectors();
        }
        catch {
            _activeView = previous;
            view._contentScroll.IsVisible = false; previous._contentScroll.IsVisible = true;
            SynchronizeViewSelectors();
            throw;
        }
        _renderedTrack = view._track;
        // Retire invalidated views once their replacement has successfully built.
        foreach (var old in _tabHost.Children.OfType<View>().Where(v => v != view._contentScroll &&
            !_tabViews.Values.Any(c => ReferenceEquals(c._contentScroll, v))).ToList()) _tabHost.Children.Remove(old);
        view.Presentation = RecordPresentationAsync(view, presentation);
        _ = ResumeVideoJarvisAsync(view);
    }

    private async Task RecordPresentationAsync(TabView view, System.Diagnostics.Stopwatch watch)
    {
        try {
#if WINDOWS
            var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Rendered(object? sender, object args) => frame.TrySetResult();
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Rendered;
            try { await frame.Task.WaitAsync(TimeSpan.FromSeconds(2), _pageLifetime.Token); }
            finally { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Rendered; }
            _timingLog($"[Video Experiments timing] {VideoExperimentTracks.Label(view._track)} / {view._activeTab} visible frame/layout: {watch.Elapsed.TotalMilliseconds:F1} ms; content height {view._content.Height:F0}");
#else
            await Task.Delay(16, _pageLifetime.Token);
            _timingLog($"[Video Experiments timing] {VideoExperimentTracks.Label(view._track)} / {view._activeTab} layout opportunity: {watch.Elapsed.TotalMilliseconds:F1} ms");
#endif
            if (view.RestoreY > 0) {
                double y = view.RestoreY; view.RestoreY = 0;
                await RestoreScrollSafelyAsync(view._contentScroll, y, _pageLifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { _timingLog("[Video Experiments timing] no rendered frame within 2s; input remains available"); }
        catch (Exception ex) { _timingLog($"[Video Experiments timing] presentation failed: {ex}"); }
    }

    private void StartWarmTabs(string track)
    {
        var token = _pageLifetime.Token;
        // Wait for the foreground tab to paint before idle work. Every warm build uses
        // its own state; it never locks input or attaches hidden controls to the page.
        _ = WarmTabsAsync(track, token);
    }

    private async Task WarmTabsAsync(string track, CancellationToken token)
    {
        try {
            await Task.Delay(100, token);
            foreach (var tab in new[] { "Posts", "Experiments", "Lined up", "Data Points", "Suspected correlations" }) {
                token.ThrowIfCancellationRequested();
                if (!_pageVisible || track != _activeView._track) return;
                await GetTabAsync(track, tab, token);
                await Task.Delay(16, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments timing] background tab preparation failed (retry on opening): {ex}");
        }
    }

    private static async Task RestoreScrollSafelyAsync(ScrollView scroll, double y, CancellationToken token)
    {
        try {
#if WINDOWS
            if (scroll.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ScrollViewer native) {
                if (Math.Abs(native.VerticalOffset - y) < 1) return;
                native.ChangeView(null, Math.Clamp(y, 0, native.ScrollableHeight), null, true);
                return;
            }
#endif
            if (Math.Abs(scroll.ScrollY - y) < 1) return;
            await scroll.ScrollToAsync(0, y, false).WaitAsync(TimeSpan.FromMilliseconds(500), token);
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { System.Diagnostics.Debug.WriteLine("[Video Experiments timing] scroll restore timed out; input remains available"); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Video Experiments timing] scroll restore failed: {ex}"); }
    }

    private Task<T> MeasureLoadAsync<T>(string step, Func<Task<T>> action) =>
        _loadContext is { } load ? load.MeasureAsync(step, action) : action();
    private Task MeasureLoadAsync(string step, Func<Task> action) =>
        _loadContext is { } load ? load.MeasureAsync(step, action) : action();
    private Task YieldLoadAsync() => _loadContext?.YieldAsync() ?? Task.CompletedTask;

    private Task<List<ClipsExperimentItemStatistics>> LoadStatisticsAsync(ClipsExperiment experiment) =>
        _loadContext is { } load ? load.MeasureAsync("calculate statistics from snapshot", () => Task.Run(() =>
            ClipsExperimentService.CalculateExperimentItemStatistics(_experimentItems, _cachedPosts, _platforms,
                _cachedPlatformData.Values.SelectMany(rows => rows).ToList()), load.Token)) :
            _service.GetExperimentItemStatisticsAsync(_auth.CurrentUsername, experiment.Id);
}
