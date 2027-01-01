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
    private VideoExperimentLoadCoordinator.Load? _loadContext;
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
        }, ShowViewLoadErrorAsync);
    }

    private async Task ShowViewLoadErrorAsync(Exception ex)
    {
        System.Diagnostics.Debug.WriteLine($"[Video Experiments] View load failed: {ex}");
        if (!_pageVisible) return;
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

    private Task RequestViewAsync(string track, string tab, string label, bool userInitiated)
    {
        bool loading = _loads.IsLoading;
        if ((userInitiated && (loading || _busy || _pendingCorrelationWrites > 0 || _refreshing)) ||
            (!loading && (_busy || _pendingCorrelationWrites > 0 || _refreshing)))
        { SynchronizeViewSelectors(); return Task.CompletedTask; }
        return _loads.RunAsync(label, load => RenderRequestedViewAsync(track, tab, load));
    }

    private Action CaptureViewRollback()
    {
        var track = _track; var tab = _activeTab; var content = _content;
        var platforms = _platforms; var items = _experimentItems; var prompts = _promptEntriesByItem;
        var posts = _cachedPosts; var metrics = _cachedPlatformData; var redact = _redact;
        var summary = _experimentSummaryContainer; var summaryRegion = _postSummaryRegion;
        var listRegion = _postListRegion; var averagesRegion = _postAveragesRegion;
        var visiblePosts = _visiblePosts; var visibleItems = _visiblePostExperiments;
        var name = _nameEntry; var total = _totalPostsEntry; var title = _titleEntry;
        var concept = _conceptEntry; var date = _datePicker; var assign = _assignSelectedPostsButton;
        var selectionMode = _postSelectionMode; var selected = _selectedPostIds.ToArray();
        return () => {
            _track = track; _activeTab = tab; _content = content;
            _platforms = platforms; _experimentItems = items; _promptEntriesByItem = prompts;
            _cachedPosts = posts; _cachedPlatformData = metrics; _redact = redact;
            _experimentSummaryContainer = summary; _postSummaryRegion = summaryRegion;
            _postListRegion = listRegion; _postAveragesRegion = averagesRegion;
            _visiblePosts = visiblePosts; _visiblePostExperiments = visibleItems;
            _nameEntry = name; _totalPostsEntry = total; _titleEntry = title;
            _conceptEntry = concept; _datePicker = date; _assignSelectedPostsButton = assign;
            _postSelectionMode = selectionMode; _selectedPostIds.Clear(); _selectedPostIds.UnionWith(selected);
            SynchronizeViewSelectors();
        };
    }

    private async Task RenderRequestedViewAsync(string track, string tab, VideoExperimentLoadCoordinator.Load load)
    {
        load.Check();
        var rollback = CaptureViewRollback();
        bool committed = false;
        if (_renderedTrack.Length > 0) _viewScroll[(_renderedTrack, _renderedTab)] = _contentScroll.ScrollY;
        bool trackChanged = track != _track;
        _track = track; _activeTab = tab;
        if (trackChanged) { _selectedPostIds.Clear(); _postSelectionMode = false; }
        _content = new VerticalStackLayout { Spacing = 12 };
        _postSummaryRegion = _postListRegion = _postAveragesRegion = null;
        _experimentSummaryContainer = null;
        _platforms = []; _experimentItems = []; _promptEntriesByItem = [];
        _cachedPosts = []; _cachedPlatformData = []; _visiblePosts = []; _visiblePostExperiments = [];
        _loadContext = load;
        SynchronizeViewSelectors();
        try {
            await BuildRequestedContentAsync();
            load.Check();
            _contentScroll.Content = _content; committed = true;
            _renderedTrack = track; _renderedTab = tab;
            Preferences.Default.Set("video_experiments_track_" + _auth.CurrentUsername, track == VideoExperimentTracks.Vlogs ? 1 : 0);
            await load.MeasureAsync("present content and restore scroll", async () => {
                // Allow native handlers/layout to attach before releasing the input lock.
                var shown = _content;
                if (!shown.IsLoaded) {
                    var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Ready(object? sender, EventArgs args) => loaded.TrySetResult();
                    shown.Loaded += Ready;
                    try {
                        if (shown.IsLoaded) loaded.TrySetResult();
                        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3), load.Token);
                    }
                    finally { shown.Loaded -= Ready; }
                }
                await Task.Delay(16, load.Token); load.Check();
                await _contentScroll.ScrollToAsync(0, _viewScroll.GetValueOrDefault((track, tab)), false);
                await Task.Delay(16, load.Token); load.Check();
            });
        }
        catch { if (!committed) rollback(); throw; }
        finally { _loadContext = null; }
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
