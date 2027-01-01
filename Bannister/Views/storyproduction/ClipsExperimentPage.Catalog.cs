using Bannister.Models;
using Bannister.Services;
using System.Text.Json;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    // Stable lists are also captured by the Add/Consult Jarvis callbacks. Update them
    // in place when queue actions change the catalog, rather than replacing the form.
    private sealed class ExperimentCatalog
    {
        public List<ClipsExperimentItem> Items = [], Unrun = [], UpNext = [], Eventually = [], Queued = [];
        public List<CompanionDataPoint> Points = [];
        public List<ClipsPost> Posts = [];
        public ClipsExperimentQueueSettings Settings = new();
        public int Limit;
    }

    private sealed record ExperimentSnapshot(ClipsExperiment Parent, List<ClipsExperimentItem> Items,
        Dictionary<int, List<ClipsExperimentPrompt>> Prompts, ClipsExperimentQueueSettings Settings,
        List<ClipsExperimentItem> UpNext, List<ClipsExperimentItem> Eventually,
        List<ClipsPost> Posts, Dictionary<int, List<ClipsPostPlatformData>> Metrics,
        List<ClipsExperimentPlatform> Platforms, List<CompanionDataPoint> Points);

    private async Task<ExperimentSnapshot> ReadExperimentSnapshotAsync(ClipsExperiment parent, bool reuseLoadedPosts = false)
    {
        var items = await MeasureLoadAsync("load track experiment items", () => _service.GetExperimentItemsAsync(_auth.CurrentUsername, parent.Id));
        var prompts = await MeasureLoadAsync("load track prompts (batch)", () => _service.GetPromptsForExperimentAsync(
            _auth.CurrentUsername, parent.Id, items, _loadContext?.Token ?? default));
        var settings = await MeasureLoadAsync("load track queue settings", () => _service.GetQueueSettingsAsync(_auth.CurrentUsername, _track));
        int limit = Math.Max(0, settings.GetLimit(DateTime.Today.DayOfWeek));
        var queues = await MeasureLoadAsync("balance track queue", () => _service.BalanceQueueAsync(_auth.CurrentUsername, parent.Id, limit));
        var queued = queues.UpNext.Concat(queues.Eventually).ToDictionary(i => i.Id);
        items = items.Select(i => queued.GetValueOrDefault(i.Id) ?? i).ToList();
        var points = await MeasureLoadAsync("load track observations", () => _service.GetDataPointsAsync(_auth.CurrentUsername, parent.Id));
        var posts = reuseLoadedPosts ? _cachedPosts : await _service.GetPostsAsync(parent.Id);
        var metrics = reuseLoadedPosts ? _cachedPlatformData : (await _service.GetPlatformDataForExperimentAsync(parent.Id))
            .GroupBy(p => p.PostId).ToDictionary(g => g.Key, g => g.ToList());
        var platforms = reuseLoadedPosts ? _platforms : await _service.GetPlatformsAsync(parent.Id);
        return new(parent, items, prompts, settings, queues.UpNext, queues.Eventually, posts, metrics, platforms, points);
    }

    private static void ReplaceList<T>(List<T> target, IEnumerable<T> source)
    {
        if (ReferenceEquals(target, source)) return;
        var copy = source.ToList(); target.Clear(); target.AddRange(copy);
    }

    private ExperimentCatalog ApplyExperimentSnapshot(TabView view, ExperimentSnapshot snapshot)
    {
        var catalog = view.Catalog ??= new();
        ReplaceList(catalog.Items, snapshot.Items);
        ReplaceList(catalog.Unrun, snapshot.Items.Where(i => !i.IsDuplicate && i.Status == ClipsExperimentItemStatus.NotYetRun));
        ReplaceList(catalog.UpNext, snapshot.UpNext); ReplaceList(catalog.Eventually, snapshot.Eventually);
        ReplaceList(catalog.Queued, snapshot.UpNext.Concat(snapshot.Eventually));
        ReplaceList(catalog.Points, snapshot.Points);
        ReplaceList(catalog.Posts, snapshot.Posts);
        foreach (var property in typeof(ClipsExperimentQueueSettings).GetProperties().Where(p => p.CanWrite))
            property.SetValue(catalog.Settings, property.GetValue(snapshot.Settings));
        catalog.Limit = Math.Max(0, catalog.Settings.GetLimit(DateTime.Today.DayOfWeek));
        view._experimentItems = catalog.Items;
        view._cachedPosts = catalog.Posts; view._cachedPlatformData = snapshot.Metrics;
        ReplaceList(view._platforms, snapshot.Platforms);
        view._promptEntriesByItem = snapshot.Prompts;
        return catalog;
    }

    private void RenderCatalogRegion(string key, List<ClipsExperimentItem> items, Action render)
    {
        var signature = JsonSerializer.Serialize(new {
            items = items.Select(i => new { item = i, prompts = _promptEntriesByItem.GetValueOrDefault(i.Id),
                posts = _cachedPosts.Where(p => p.ExperimentItemId == i.Id).Select(p => new {
                    post = p, metrics = _cachedPlatformData.GetValueOrDefault(p.Id) }) }),
            platforms = _platforms, limit = ViewState.Catalog!.Limit, day = DateTime.Today
        });
        var regions = ViewState.Regions;
        if (regions.TryGetValue(key, out var existing) && existing.Signature == signature) return;
        var host = existing.Host ?? new ContentView();
        var outer = _content; var staged = new VerticalStackLayout { Spacing = 8 };
        _content = staged;
        try { render(); } finally { _content = outer; }
        host.Content = staged;
        if (!outer.Children.Contains(host)) outer.Children.Add(host);
        regions[key] = (host, signature);
    }

    private void RenderCatalogSections(bool includeCompleted = true)
    {
        var catalog = ViewState.Catalog!;
        if (_activeTab == "Lined up") {
            RenderCatalogRegion("up-next", catalog.UpNext, () => AddCompactExperimentSection("Up Next",
                $"Up Next ({catalog.UpNext.Count} of {catalog.Limit} today \u00b7 {DateTime.Today:dddd})", catalog.UpNext, catalog.Limit, true));
            RenderCatalogRegion("eventually", catalog.Eventually, () => AddCompactExperimentSection("Do Eventually",
                $"Do Eventually ({catalog.Eventually.Count}, {catalog.Eventually.Count(i => i.IsQueueParked)} parked)", catalog.Eventually, catalog.Limit));
            var duplicates = catalog.Items.Where(i => i.IsDuplicate).ToList();
            RenderCatalogRegion("duplicates", duplicates, () => AddCompactExperimentSection("Duplicates",
                $"Duplicates ({duplicates.Count})", duplicates, catalog.Limit));
            RenderCatalogRegion("unrun", catalog.Unrun, () => AddCompactExperimentSection("Not Yet Run",
                $"Not Yet Run ({catalog.Unrun.Count})", catalog.Unrun, catalog.Limit));
            var notRelevant = catalog.Items.Where(i => !i.IsDuplicate && i.Status == ClipsExperimentItemStatus.NotRelevant).ToList();
            RenderCatalogRegion("not-relevant", notRelevant, () => AddCompactExperimentSection("Not relevant",
                $"Not relevant ({notRelevant.Count})", notRelevant, catalog.Limit));
        }
        else {
            var running = catalog.Items.Where(i => !i.IsDuplicate && i.Status == ClipsExperimentItemStatus.Running).ToList();
            RenderCatalogRegion("running", running, () => BuildRunningExperimentSection(running, catalog.Limit));
            if (!includeCompleted) return;
            var completed = catalog.Items.Where(i => !i.IsDuplicate && i.Status == ClipsExperimentItemStatus.Completed)
                .OrderByDescending(i => i.EndDate ?? i.StartDate).ThenByDescending(i => i.CreatedDate).ToList();
            RenderCatalogRegion("completed", completed, () => AddCompactExperimentSection("Completed",
                $"Completed ({completed.Count})", completed, catalog.Limit));
        }
    }

    private void ResetLinedUpSections()
    {
        foreach (var section in ViewState.SectionExpansion)
            section.Value(section.Key == ExpansionKey("Up Next"));
    }

    private bool _patchingExperimentTabs, _patchExperimentTabsAgain;
    private async Task RefreshExperimentTabsAsync()
    {
        if (_patchingExperimentTabs) { _patchExperimentTabsAgain = true; return; }
        _patchingExperimentTabs = true;
        bool wasRefreshing = _refreshing; _refreshing = true;
        var active = _activeView; double y = active._contentScroll.ScrollY;
        try {
            do {
                _patchExperimentTabsAgain = false;
                var parent = await _service.GetActiveExperimentAsync(active._track);
                if (parent == null) return;
                var snapshot = await ReadExperimentSnapshotAsync(parent);
                var targets = _tabViews.Values.Where(v => v.Ready && v.ParentId == parent.Id &&
                    v._track == active._track && v._activeTab is "Posts" or "Experiments" or "Lined up").ToList();
                foreach (var view in targets) {
                    await PatchExperimentViewAsync(view, snapshot);
                    view.Dirty = false;
                }
            } while (_patchExperimentTabsAgain);
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Section refresh failed: {ex}");
            await DisplayAlert("Could not update Video Experiments", _redact(ex.Message), "OK");
        }
        finally {
            _refreshing = wasRefreshing; _patchingExperimentTabs = false;
            if (ReferenceEquals(active, _activeView)) RestoreScroll(y);
        }
    }

    private async Task PatchExperimentViewAsync(TabView view, ExperimentSnapshot snapshot)
    {
        var previous = _buildingView.Value; _buildingView.Value = view;
        try {
            if (view._activeTab == "Posts") {
                view._cachedPosts = snapshot.Posts; view._cachedPlatformData = snapshot.Metrics;
                ReplaceList(view._platforms, snapshot.Platforms);
                ReplaceList(view._experimentItems, snapshot.Items);
                var active = snapshot.Items.FirstOrDefault(i => !i.IsDuplicate && i.Status == ClipsExperimentItemStatus.Running);
                ReplaceList(view._visiblePostExperiments, GetPostsTabExperimentItems(snapshot.Items, active));
                var allIds = snapshot.Items.Select(i => i.Id).ToHashSet();
                var visibleIds = view._visiblePostExperiments.Select(i => i.Id).ToHashSet();
                view._visiblePosts = snapshot.Posts.Where(p => !p.ExperimentItemId.HasValue ||
                    !allIds.Contains(p.ExperimentItemId.Value) || visibleIds.Contains(p.ExperimentItemId.Value)).ToList();
                view.UpdatePlatformInputs?.Invoke();
                if (_postSummaryRegion != null) await RenderPostRegionAsync(_postSummaryRegion, () => {
                    BuildActiveItemBanner(active);
                    BuildExperimentSummaryTable(view._visiblePostExperiments, ClipsExperimentService.CalculateExperimentItemStatistics(
                        snapshot.Items, snapshot.Posts, snapshot.Platforms, snapshot.Metrics.Values.SelectMany(m => m).ToList()));
                    return Task.CompletedTask;
                });
                if (_postListRegion != null) await RenderPostRegionAsync(_postListRegion, () => {
                    BuildPostsSection(snapshot.Parent, _visiblePosts, _visiblePostExperiments, _experimentItems, _cachedPlatformData);
                    return Task.CompletedTask;
                });
                if (_postAveragesRegion != null) await RenderPostRegionAsync(_postAveragesRegion, () => BuildAveragesSectionAsync(snapshot.Parent, _visiblePosts));
            }
            else { ApplyExperimentSnapshot(view, snapshot); RenderCatalogSections(); }
        }
        finally { _buildingView.Value = previous; }
    }
}
