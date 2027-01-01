using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private delegate bool ReadVideoLength(out long? seconds);
    private sealed record VideoLengthFields(View Body, ReadVideoLength TryRead, Action<long?> SetSavedValue, Action Reset);
    private event Action<ClipsPost>? PostChanged;

    private void ObservePost(View owner, Action<ClipsPost> update)
    {
        // Subscribe only while attached; expanded cards/popups must not leak after navigation.
        bool observing = false;
        owner.Loaded += (_, _) => { if (!observing) { PostChanged += update; observing = true; } };
        owner.Unloaded += (_, _) => { if (observing) { PostChanged -= update; observing = false; } };
    }

    private void PublishPostChange(ClipsPost post)
    {
        if (_cachedPosts.FirstOrDefault(p => p.Id == post.Id) is { } cached && !ReferenceEquals(cached, post))
        {
            cached.VideoLengthSeconds = post.VideoLengthSeconds; cached.PostedDate = post.PostedDate;
            cached.ExperimentItemId = post.ExperimentItemId;
        }
        PostChanged?.Invoke(post);
    }

    private static VideoLengthFields CreateVideoLengthFields(long? totalSeconds)
    {
        Editor Part(string placeholder, long? value) => MediaDialogs.StyleEditor(new Editor {
            Placeholder = placeholder, Text = value?.ToString(CultureInfo.InvariantCulture) ?? "",
            Keyboard = Keyboard.Numeric, WidthRequest = 76, MinimumHeightRequest = 48,
            AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14 });
        var hours = Part("Hours", totalSeconds / 3600);
        var minutes = Part("Minutes", totalSeconds / 60 % 60);
        var seconds = Part("Seconds", totalSeconds % 60);
        var error = new Label { FontSize = 13, LineBreakMode = LineBreakMode.WordWrap }
            .ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText);
        bool Read(out long? value)
        {
            bool valid = VideoPostLength.TryParse(hours.Text ?? "", minutes.Text ?? "", seconds.Text ?? "",
                out value, out string message);
            error.Text = message; error.IsVisible = !valid;
            return valid;
        }
        // Preserve the complete paste, including all lines. Never filter it down to a
        // misleading partial number: invalid content stays visible and cannot be saved.
        foreach (var editor in new[] { hours, minutes, seconds }) editor.TextChanged += (_, _) => Read(out _);
        var fields = new HorizontalStackLayout { Spacing = 6 };
        foreach (var (label, editor) in new[] { ("Hours", hours), ("Minutes", minutes), ("Seconds", seconds) })
            fields.Children.Add(new VerticalStackLayout { Spacing = 2, Children = {
                new Label { Text = label, FontSize = 12 }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2), editor } });
        Read(out _);
        long? lastSaved = totalSeconds;
        void SetSaved(long? value)
        {
            if (!hours.IsFocused && !minutes.IsFocused && !seconds.IsFocused && Read(out var current) && current == lastSaved)
            {
                hours.Text = (value / 3600)?.ToString(CultureInfo.InvariantCulture) ?? "";
                minutes.Text = (value / 60 % 60)?.ToString(CultureInfo.InvariantCulture) ?? "";
                seconds.Text = (value % 60)?.ToString(CultureInfo.InvariantCulture) ?? "";
            }
            lastSaved = value;
        }
        void Reset() { hours.Text = minutes.Text = seconds.Text = ""; lastSaved = null; Read(out _); }
        return new VideoLengthFields(new VerticalStackLayout { Spacing = 5, Children = {
            new Label { Text = "Video length (optional)", FontSize = 14 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), fields, error } }, Read, SetSaved, Reset);
    }

    private View BuildPostLengthEditor(ClipsPost post)
    {
        var label = new Label { Text = "Length: " + (VideoPostLength.Format(post.VideoLengthSeconds) is { Length: > 0 } text ? text : "Not set"), FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var body = new VerticalStackLayout { Spacing = 5, Children = { label } };
        if (_service.IsReadOnly) return body;
        var fields = CreateVideoLengthFields(post.VideoLengthSeconds);
        var save = MakeButton("Save length", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        save.HorizontalOptions = LayoutOptions.Start;
        save.Clicked += async (_, _) => {
            if (_busy || _refreshing || !fields.TryRead(out var length)) return;
            _busy = true; _trackPicker.IsEnabled = false; long? previous = post.VideoLengthSeconds;
            try {
                post.VideoLengthSeconds = length;
                await _service.SavePostAsync(post);
                fields.SetSavedValue(length);
                label.Text = "Length: " + (VideoPostLength.Format(length) is { Length: > 0 } value ? value : "Not set");
                PublishPostChange(post);
            }
            catch (Exception ex) {
                post.VideoLengthSeconds = previous;
                System.Diagnostics.Debug.WriteLine($"[Video Experiments] Save length failed: {ex}");
                await DisplayAlert("Could not save length", _redact(ex.Message), "OK"); return;
            }
            finally { _busy = false; _trackPicker.IsEnabled = true; }

        };
        ObservePost(body, changed => {
            if (changed.Id != post.Id) return;
            post.VideoLengthSeconds = changed.VideoLengthSeconds;
            label.Text = "Length: " + (VideoPostLength.Format(changed.VideoLengthSeconds) is { Length: > 0 } value ? value : "Not set");
            fields.SetSavedValue(changed.VideoLengthSeconds);
        });
        body.Children.Add(fields.Body); body.Children.Add(save);
        return body;
    }

    private async Task RenderPostRegionAsync(ContentView host, Func<Task> render)
    {
        var outer = _content;
        var staged = new VerticalStackLayout { Spacing = 12 };
        _content = staged;
        try { await render(); }
        finally { _content = outer; }
        host.Content = staged;
    }

    private async Task RefreshPostListAsync()
    {
        if (_postListRegion == null) { await RefreshAsync(); return; }
        var experiment = await _service.GetActiveExperimentAsync(_track);
        if (experiment == null) { await RefreshAsync(); return; }
        double y = _contentScroll.ScrollY;
        await RenderPostRegionAsync(_postListRegion, () => {
            BuildPostsSection(experiment, _visiblePosts, _visiblePostExperiments, _experimentItems, _cachedPlatformData);
            return Task.CompletedTask;
        });
        RestoreScroll(y);
    }

    private async Task RefreshPostSectionsAsync()
    {
        if (_activeTab != "Posts" || _postListRegion == null || _postSummaryRegion == null || _postAveragesRegion == null)
        { await RefreshAsync(); return; }
        if (_busy || _refreshing) return;
        _refreshing = true; _trackPicker.IsEnabled = _tabs.IsEnabled = _contentScroll.IsEnabled = false;
        double y = _contentScroll.ScrollY;
        try {
            var experiment = await _service.GetActiveExperimentAsync(_track);
            if (experiment == null) return;
            _cachedPosts = await _service.GetPostsAsync(experiment.Id);
            _experimentItems = await _service.GetExperimentItemsAsync(_auth.CurrentUsername, experiment.Id);
            var active = await _service.GetActiveExperimentItemAsync(_auth.CurrentUsername, experiment.Id);
            _visiblePostExperiments = GetPostsTabExperimentItems(_experimentItems, active);
            var allIds = _experimentItems.Select(i => i.Id).ToHashSet();
            var visibleIds = _visiblePostExperiments.Select(i => i.Id).ToHashSet();
            _visiblePosts = _cachedPosts.Where(p => !p.ExperimentItemId.HasValue || !allIds.Contains(p.ExperimentItemId.Value) || visibleIds.Contains(p.ExperimentItemId.Value)).ToList();
            _cachedPlatformData = (await _service.GetPlatformDataForExperimentAsync(experiment.Id)).GroupBy(p => p.PostId).ToDictionary(g => g.Key, g => g.ToList());
            var statistics = await _service.GetExperimentItemStatisticsAsync(_auth.CurrentUsername, experiment.Id);
            await RenderPostRegionAsync(_postSummaryRegion, () => {
                BuildActiveItemBanner(active); BuildExperimentSummaryTable(_visiblePostExperiments, statistics);
                return Task.CompletedTask;
            });
            await RenderPostRegionAsync(_postListRegion, () => {
                BuildPostsSection(experiment, _visiblePosts, _visiblePostExperiments, _experimentItems, _cachedPlatformData);
                return Task.CompletedTask;
            });
            await RenderPostRegionAsync(_postAveragesRegion, () => BuildAveragesSectionAsync(experiment, _visiblePosts));
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Post regions refresh failed: {ex}");
            await DisplayAlert("Could not refresh posts", _redact(ex.Message), "OK");
        }
        finally {
            _refreshing = false; _trackPicker.IsEnabled = _tabs.IsEnabled = _contentScroll.IsEnabled = true;
            RestoreScroll(y);
        }
    }

    private View BuildPostsOverview(List<ClipsPost> posts, List<ClipsExperimentItem> items,
        Dictionary<int, List<ClipsPostPlatformData>> platformData)
    {
        var ordered = posts.OrderByDescending(p => p.PostedDate).ThenByDescending(p => p.Id).ToList();
        var rows = ordered.Select(post => new List<string> { _redact(post.Title), _redact(post.Concept),
            VideoPostLength.Format(post.VideoLengthSeconds), post.PostedDate.ToString("dd MMM yyyy"),
            FindExperimentForPost(post, items) is { } item ? $"Exp {item.Number}" : "Unassigned" }).ToList();
        var grid = DataGridView.Create(new List<string> { "Post", "Concept", "Length", "Date", "Experiment" }, rows)
            .WithHeaderStyle(ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText)
            .WithAlternateRowColor(AppColors.Get(ThemeKey.RowAltBackground))
            .WithColumnWidths(90, 230).WithWrappedColumn("Post", 230).WithWrappedColumn("Concept", 230)
            .WithFontSize(13, 13).WithPageSize(0)
            .WithSortableNumberColumn("Length", index => ordered[index].VideoLengthSeconds)
            .WithSortableDateColumn("Date", index => ordered[index].PostedDate)
            .WithCellView((row, column) => {
                if (column != 0) return null;
                var button = MakeButton(_redact(ordered[row].Title), ThemeKey.CardBackground, ThemeKey.CardText1);
                button.Clicked += (_, _) => {
                    ViewportPopupHandle? popup = null;
                    var close = MakeButton("Close", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                    close.Clicked += (_, _) => popup?.Close();
                    popup = ViewportPopup.Show(this, BuildPostCard(ordered[row], items, platformData), close,
                        MediaDialogs.Label("Post details", ThemeKey.CardText1, 18), 850, 740);
                };
                return button;
            }).Build();
        ObservePost(grid.GridView, changed => {
            int index = ordered.FindIndex(post => post.Id == changed.Id);
            if (index < 0) return;
            ordered[index].VideoLengthSeconds = changed.VideoLengthSeconds;
            ordered[index].PostedDate = changed.PostedDate;
            grid.UpdateOriginalCellDisplay(index, 2, VideoPostLength.Format(changed.VideoLengthSeconds));
            grid.UpdateOriginalCellDisplay(index, 3, changed.PostedDate.ToString("dd MMM yyyy"));
        });
        return WideGrid(grid.GridView);
    }
}
