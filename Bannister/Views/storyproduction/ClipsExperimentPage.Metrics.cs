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

    private static bool ReadMetric(string key, string text, out ClipsPostPlatformData data)
    {
        var input = key switch {
            "r3" => new VideoPlatformMetrics.Input(R3: text), "r10" => new(R10: text), "r20" => new(R20: text),
            "r30" => new(R30: text), "r60" => new(R60: text), "completion" => new(Completion: text),
            "wm" => new(WatchMinutes: text), "ws" => new(WatchSeconds: text),
            "views" => new(Views: text), "shares" => new(Shares: text), "followers" => new(Followers: text),
            _ => throw new ArgumentException("Unknown platform metric.") };
        return VideoPlatformMetrics.TryParse(input, out data, out _);
    }
    private static string? MetricError(string key, string text) => ReadMetric(key, text, out _) ? null : key switch {
        "r3" or "r10" or "r20" or "r30" or "r60" or "completion" => "0\u2013100, or blank",
        "ws" => "Seconds 0\u201359", "wm" => "Whole minutes; time too large or invalid",
        "views" => "Whole digits 0\u20132,147,483,647", _ => "Whole digits only; count too large or invalid" };
    private static string MetricColumn(string key) => key switch {
        "r3" => nameof(ClipsPostPlatformData.Retention3s), "r10" => nameof(ClipsPostPlatformData.Retention10s),
        "r20" => nameof(ClipsPostPlatformData.Retention20s), "r30" => nameof(ClipsPostPlatformData.Retention30s),
        "r60" => nameof(ClipsPostPlatformData.Retention60s), "completion" => nameof(ClipsPostPlatformData.CompletionPercent),
        "views" => nameof(ClipsPostPlatformData.TotalViews), "shares" => nameof(ClipsPostPlatformData.Shares),
        "followers" => nameof(ClipsPostPlatformData.FollowersGained), _ => throw new ArgumentException("Unknown scalar metric.") };

    private PlatformMetricFields CreatePlatformMetricFields(ClipsPostPlatformData? initial, bool onCard,
        ClipsPost? post = null, int platformId = 0)
    {
        bool observing = false;
        var fields = new Dictionary<string, NumericField>();
        var body = new VerticalStackLayout { Spacing = 5 };
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        string Num(double? n) => n?.ToString("0.################", CultureInfo.CurrentCulture) ?? "";
        string Text(string key) => fields[key].Input.Text ?? "";
        async Task SaveAsync(string key, string text)
        {
            if (post == null) return;
            if (_service.IsReadOnly) throw new ReadOnlyDatabaseException("Edit platform metrics on your primary device.");
            if (!ReadMetric(key, text, out var value)) throw new ArgumentException(MetricError(key, text));
            bool clearWatch = Text("wm").Length == 0 && Text("ws").Length == 0;
            var gate = FieldWriteGate(post.Id, platformId);
            await gate.WaitAsync();
            try {
                if (key is "wm" or "ws")
                    await _service.SavePostWatchPartAsync(post.Id, platformId,
                        key == "wm" ? ClipsExperimentService.TimePart.Minutes : ClipsExperimentService.TimePart.Seconds,
                        key == "wm" ? value.AverageWatchSeconds / 60 : value.AverageWatchSeconds, clearWatch);
                else await _service.SavePostMetricAsync(post.Id, platformId, MetricColumn(key), value);
            }
            finally { gate.Release(); }
        }
        void Part(string key, string label, string value)
        {
            var field = new NumericField(label, value, 105, onCard, _service.IsReadOnly,
                text => MetricError(key, text), post == null ? null : text => SaveAsync(key, text),
                ex => StepActionErrorAsync("Could not save " + label, ex));
            fields[key] = field;
            field.Body.Margin = new Thickness(0, 0, 8, 5); row.Children.Add(field.Body);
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
        var sharesRate = MediaDialogs.Label("", onCard ? ThemeKey.CardText2 : ThemeKey.PageText1, 13);
        var followersRate = MediaDialogs.Label("", onCard ? ThemeKey.CardText2 : ThemeKey.PageText1, 13);
        void Derived()
        {
            bool viewsKnown = ReadMetric("views", Text("views"), out var views);
            bool sharesKnown = ReadMetric("shares", Text("shares"), out var shares);
            bool followersKnown = ReadMetric("followers", Text("followers"), out var followers);
            sharesRate.Text = "Shares per 1,000 views: " + VideoPlatformMetrics.Number(viewsKnown && sharesKnown ? VideoPlatformMetrics.PerThousand(shares.Shares, views.TotalViews) : null);
            followersRate.Text = "Followers per 1,000 views: " + VideoPlatformMetrics.Number(viewsKnown && followersKnown ? VideoPlatformMetrics.PerThousand(followers.FollowersGained, views.TotalViews) : null);
            bool valid = VideoPlatformMetrics.TryParse(new(WatchMinutes: Text("wm"), WatchSeconds: Text("ws")), out var time, out _);
            watch.Text = "Average watch time: " + VideoPlatformMetrics.WatchTime(valid ? time.AverageWatchSeconds : null);
        }
        bool Read(out ClipsPostPlatformData data)
        {
            bool valid = true;
            foreach (var field in fields.Values) valid &= field.Validate();
            bool parsed = VideoPlatformMetrics.TryParse(new(Text("r3"), Text("r10"), Text("r20"), Text("r30"), Text("r60"),
                Text("wm"), Text("ws"), Text("completion"), Text("views"), Text("shares"), Text("followers")), out data, out _);
            if (valid && !parsed) fields["wm"].Error("Watch time too large");
            Derived(); return valid && parsed;
        }
        foreach (var field in fields.Values) field.Changed += Derived;
        void Sync(ClipsPostPlatformData data)
        {
            if (post == null || data.PostId != post.Id || data.PlatformId != platformId) return;
            fields["r3"].Sync(Num(data.Retention3s)); fields["r10"].Sync(Num(data.Retention10s)); fields["r20"].Sync(Num(data.Retention20s));
            fields["r30"].Sync(Num(data.Retention30s)); fields["r60"].Sync(Num(data.Retention60s));
            fields["wm"].Sync((data.AverageWatchSeconds / 60)?.ToString() ?? ""); fields["ws"].Sync((data.AverageWatchSeconds % 60)?.ToString() ?? "");
            fields["completion"].Sync(Num(data.CompletionPercent)); fields["views"].Sync(data.TotalViews?.ToString() ?? "");
            fields["shares"].Sync(data.Shares?.ToString() ?? ""); fields["followers"].Sync(data.FollowersGained?.ToString() ?? "");
            Derived();
        }
        body.Loaded += (_, _) => {
            if (post == null) return;
            if (!observing) { PlatformMetricsChanged += Sync; observing = true; }
            var latest = _cachedPlatformData.GetValueOrDefault(post.Id)?.Where(d => d.PlatformId == platformId).OrderByDescending(d => d.UpdatedDate).FirstOrDefault();
            if (latest != null) Sync(latest);
        };
        body.Unloaded += (_, _) => { if (observing) { PlatformMetricsChanged -= Sync; observing = false; } };
        body.Children.Add(row); body.Children.Add(watch); body.Children.Add(sharesRate); body.Children.Add(followersRate); Derived();
        void Reset() { foreach (var field in fields.Values) field.Set(""); Derived(); }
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
