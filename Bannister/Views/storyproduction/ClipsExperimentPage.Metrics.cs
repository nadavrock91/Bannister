using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private sealed record SummaryMetric(string Name, Func<ClipsExperimentPlatformAggregate, double?> Value, bool Percent = false, bool Watch = false);
    private static readonly SummaryMetric[] PlatformSummaryMetrics = [
        new("3s", a => a.AverageRetention3s, Percent: true), new("10s", a => a.AverageRetention10s, Percent: true),
        new("20s", a => a.AverageRetention20s, Percent: true), new("30s", a => a.AverageRetention30s, Percent: true),
        new("60s", a => a.AverageRetention60s, Percent: true), new("avg watch", a => a.AverageWatchSeconds, Watch: true),
        new("completion", a => a.AverageCompletionPercent, Percent: true), new("avg shares", a => a.AverageShares),
        new("shares/1k", a => a.AverageSharesPerThousand), new("avg followers", a => a.AverageFollowersGained),
        new("followers/1k", a => a.AverageFollowersPerThousand) ];
    private static string FormatSummaryMetric(SummaryMetric metric, ClipsExperimentPlatformAggregate? aggregate)
    {
        double? value = aggregate == null ? null : metric.Value(aggregate);
        return metric.Watch ? VideoPlatformMetrics.WatchTime(value) : value == null ? "–" :
            metric.Percent ? FormatGridPercent(value) : VideoPlatformMetrics.Number(value);
    }
    private delegate bool ReadPlatformMetrics(out ClipsPostPlatformData data);
    private static List<string> DescribePlatformMetrics(ClipsPostPlatformData data)
    {
        var result = new List<string>();
        void Add(string name, double? value, string suffix = "") { if (value.HasValue) result.Add(name + ":" + VideoPlatformMetrics.Number(value) + suffix); }
        Add("3s", data.Retention3s, "%"); Add("10s", data.Retention10s, "%"); Add("20s", data.Retention20s, "%");
        Add("30s", data.Retention30s, "%"); Add("60s", data.Retention60s, "%"); Add("Completion", data.CompletionPercent, "%");
        if (data.AverageWatchSeconds.HasValue) result.Add("Average watch:" + VideoPlatformMetrics.WatchTime(data.AverageWatchSeconds));
        Add("Views", data.TotalViews); Add("Shares", data.Shares); Add("Followers gained", data.FollowersGained);
        if (data.Shares.HasValue) result.Add("Shares/1000 views:" + VideoPlatformMetrics.Number(VideoPlatformMetrics.PerThousand(data.Shares, data.TotalViews)));
        if (data.FollowersGained.HasValue) result.Add("Followers/1000 views:" + VideoPlatformMetrics.Number(VideoPlatformMetrics.PerThousand(data.FollowersGained, data.TotalViews)));
        return result;
    }
    private sealed record PlatformMetricFields(View Body, ReadPlatformMetrics TryRead, Action Reset);
    private event Action<ClipsPostPlatformData>? PlatformMetricsChanged;

    private PlatformMetricFields CreatePlatformMetricFields(ClipsPostPlatformData? initial, bool onCard,
        ClipsPost? post = null, int platformId = 0)
    {
        bool updating = false, dirty = false, observing = false;
        int revision = 0, savedId = initial?.Id ?? 0;
        var gate = new SemaphoreSlim(1, 1); CancellationTokenSource? debounce = null;
        var fields = new Dictionary<string, Editor>();
        var body = new VerticalStackLayout { Spacing = 5 };
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var error = MediaDialogs.Label("", ThemeKey.ErrorText, 14); error.IsVisible = false;
        var status = MediaDialogs.Label("", onCard ? ThemeKey.CardText2 : ThemeKey.PageText1, 13);
        var sharesRate = MediaDialogs.Label("", onCard ? ThemeKey.CardText2 : ThemeKey.PageText1, 13);
        var followersRate = MediaDialogs.Label("", onCard ? ThemeKey.CardText2 : ThemeKey.PageText1, 13);
        string Num(double? n) => n?.ToString("0.################", CultureInfo.CurrentCulture) ?? "";
        void Part(string key, string label, string value) {
            var editor = MediaDialogs.StyleEditor(new Editor { Text = value, WidthRequest = 105,
                MinimumHeightRequest = 48, AutoSize = EditorAutoSizeOption.TextChanges, Keyboard = Keyboard.Numeric,
                FontSize = 14, IsReadOnly = _service.IsReadOnly });
            SemanticProperties.SetDescription(editor, label);
            fields[key] = editor;
            row.Children.Add(new VerticalStackLayout { Spacing = 2, Margin = new Thickness(0, 0, 8, 5), Children = {
                MediaDialogs.Label(label, onCard ? ThemeKey.CardText2 : ThemeKey.PageText1, 13), editor } });
        }
        Part("r3", "3s retention (%)", Num(initial?.Retention3s)); Part("r10", "10s retention (%)", Num(initial?.Retention10s));
        Part("r20", "20s retention (%)", Num(initial?.Retention20s)); Part("r30", "30s retention (%)", Num(initial?.Retention30s));
        Part("r60", "60s retention (%)", Num(initial?.Retention60s));
        Part("wm", "Watch minutes", (initial?.AverageWatchSeconds / 60)?.ToString() ?? "");
        Part("ws", "Watch seconds", (initial?.AverageWatchSeconds % 60)?.ToString() ?? "");
        Part("completion", "Completion (%)", Num(initial?.CompletionPercent));
        Part("views", "Views", initial?.TotalViews?.ToString() ?? ""); Part("shares", "Shares", initial?.Shares?.ToString() ?? "");
        Part("followers", "Followers gained", initial?.FollowersGained?.ToString() ?? "");
        var watch = MediaDialogs.Label("", onCard ? ThemeKey.CardText2 : ThemeKey.PageText1, 13);
        var save = MediaDialogs.Button("Save metrics", ThemeKey.ButtonPrimaryBackground);
        save.IsVisible = post != null && !_service.IsReadOnly;
        bool Read(out ClipsPostPlatformData data) {
            string Text(string key) => fields[key].Text ?? "";
            bool valid = VideoPlatformMetrics.TryParse(new(Text("r3"), Text("r10"), Text("r20"), Text("r30"), Text("r60"),
                Text("wm"), Text("ws"), Text("completion"), Text("views"), Text("shares"), Text("followers")), out data, out string message);
            error.Text = message; error.IsVisible = !valid; save.IsEnabled = valid;
            sharesRate.Text = "Shares per 1,000 views: " + VideoPlatformMetrics.Number(valid ? VideoPlatformMetrics.PerThousand(data.Shares, data.TotalViews) : null);
            followersRate.Text = "Followers per 1,000 views: " + VideoPlatformMetrics.Number(valid ? VideoPlatformMetrics.PerThousand(data.FollowersGained, data.TotalViews) : null);
            watch.Text = "Average watch time: " + VideoPlatformMetrics.WatchTime(valid ? data.AverageWatchSeconds : null);
            return valid;
        }
        async Task SaveAsync(int version) {
            if (post == null || _service.IsReadOnly) return;
            await gate.WaitAsync();
            try {
                if (version != revision || !Read(out var data)) return;
                data.Id = savedId; data.PostId = post.Id; data.PlatformId = platformId;
                status.Text = "Saving…";
                await _service.SavePostPlatformDataAsync(data); savedId = data.Id;
                if (version == revision) { dirty = false; status.Text = "Saved"; }
            }
            catch (Exception ex) {
                status.Text = "Not saved. Correct the fields or use Save metrics to retry.";
                await StepActionErrorAsync("Could not save platform metrics", ex);
            }
            finally { gate.Release(); }
        }
        async Task ChangedAsync() {
            if (updating) return;
            dirty = true; int version = ++revision;
            debounce?.Cancel(); debounce = new(); var token = debounce.Token;
            if (!Read(out _)) { if (post != null) status.Text = "Not saved. Correct the highlighted value."; return; }
            if (post == null || _service.IsReadOnly) return;
            try { await Task.Delay(350, token); await SaveAsync(version); }
            catch (OperationCanceledException) { }
        }
        foreach (var editor in fields.Values) editor.TextChanged += async (_, _) => await ChangedAsync();
        save.Clicked += async (_, _) => { debounce?.Cancel(); await SaveAsync(++revision); };
        void Sync(ClipsPostPlatformData data) {
            if (post == null || data.PostId != post.Id || data.PlatformId != platformId || dirty || fields.Values.Any(e => e.IsFocused)) return;
            savedId = data.Id; updating = true;
            try {
                fields["r3"].Text = Num(data.Retention3s); fields["r10"].Text = Num(data.Retention10s); fields["r20"].Text = Num(data.Retention20s);
                fields["r30"].Text = Num(data.Retention30s); fields["r60"].Text = Num(data.Retention60s);
                fields["wm"].Text = (data.AverageWatchSeconds / 60)?.ToString() ?? ""; fields["ws"].Text = (data.AverageWatchSeconds % 60)?.ToString() ?? "";
                fields["completion"].Text = Num(data.CompletionPercent); fields["views"].Text = data.TotalViews?.ToString() ?? "";
                fields["shares"].Text = data.Shares?.ToString() ?? ""; fields["followers"].Text = data.FollowersGained?.ToString() ?? "";
                Read(out _);
            }
            finally { updating = false; }
        }
        body.Loaded += (_, _) => {
            if (post == null) return;
            if (!observing) { PlatformMetricsChanged += Sync; observing = true; }
            var latest = _cachedPlatformData.GetValueOrDefault(post.Id)?.Where(d => d.PlatformId == platformId).OrderByDescending(d => d.UpdatedDate).FirstOrDefault();
            if (latest != null) Sync(latest);
        };
        body.Unloaded += (_, _) => { if (observing) { PlatformMetricsChanged -= Sync; observing = false; } };
        body.Children.Add(row); body.Children.Add(error); body.Children.Add(watch); body.Children.Add(sharesRate); body.Children.Add(followersRate);
        body.Children.Add(status); body.Children.Add(save); Read(out _);
        void Reset() {
            updating = true; try { foreach (var editor in fields.Values) editor.Text = ""; savedId = 0; dirty = false; Read(out _); }
            finally { updating = false; }
        }
        return new(body, Read, Reset);
    }

    private readonly HashSet<int> _pendingMetricSummaries = [];
    private bool _metricSummaryRunning;
    private void PublishPlatformMetrics(int parentId, ClipsPostPlatformData data)
    {
        foreach (var view in _tabViews.Values.Where(v => v.ParentId == parentId)) {
            if (!view._cachedPlatformData.TryGetValue(data.PostId, out var rows)) view._cachedPlatformData[data.PostId] = rows = [];
            rows.RemoveAll(d => d.PlatformId == data.PlatformId); rows.Add(data);
        }
        PlatformMetricsChanged?.Invoke(data);
        _pendingMetricSummaries.Add(parentId);
        _ = UpdateMetricSummariesAsync();
    }
    private async Task UpdateMetricSummariesAsync()
    {
        if (_metricSummaryRunning) return;
        _metricSummaryRunning = true;
        try {
            await Task.Yield();
            while (_pendingMetricSummaries.Count > 0) {
                int parent = _pendingMetricSummaries.First(); _pendingMetricSummaries.Remove(parent);
                foreach (var view in _tabViews.Values.Where(v => v.Ready && v.ParentId == parent && v._activeTab == "Posts").ToList()) {
                    if (view._experimentSummaryContainer == null) continue;
                    double scrollY = view._contentScroll.ScrollY;
                    var previous = _buildingView.Value; _buildingView.Value = view;
                    try {
                        var stats = ClipsExperimentService.CalculateExperimentItemStatistics(view._experimentItems, view._cachedPosts,
                            view._platforms, view._cachedPlatformData.Values.SelectMany(rows => rows).ToList());
                        BuildExperimentSummaryTable(view._visiblePostExperiments, stats, view._experimentSummaryContainer);
                    }
                    finally { _buildingView.Value = previous; }
                    if (ReferenceEquals(view, _activeView) && scrollY > 0)
                        await RestoreScrollSafelyAsync(view._contentScroll, scrollY, _pageLifetime.Token);
                }
            }
        }
        catch (OperationCanceledException) when (_pageLifetime.IsCancellationRequested) { }
        catch (Exception ex) { await StepActionErrorAsync("Could not refresh metric summary", ex); }
        finally { _metricSummaryRunning = false; }
    }
}
