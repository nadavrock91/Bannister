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
        void Details(ClipsPost post) {
            ViewportPopupHandle? popup = null;
            var close = MakeButton("Close", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
            close.Clicked += (_, _) => popup?.Close();
            popup = ViewportPopup.Show(this, BuildPostCard(post, items, platformData), close,
                MediaDialogs.Label("Post details", ThemeKey.CardText1, 18), 850, 740);
        }
        View MakeRow(ClipsPost post) {
            var row = new Grid { Padding = 6, ColumnSpacing = 8, ColumnDefinitions = {
                new(new GridLength(230)), new(new GridLength(230)), new(new GridLength(100)),
                new(new GridLength(135)), new(new GridLength(120)) } }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
            row.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var title = new Label { Text = _redact(post.Title), FontSize = 13,
                LineBreakMode = LineBreakMode.WordWrap, Padding = 6 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            var open = new TapGestureRecognizer(); open.Tapped += (_, _) => Details(post);
            title.GestureRecognizers.Add(open);
            SemanticProperties.SetDescription(title, "Open post details");
            row.Add(title, 0);
            row.Add(new Label { Text = _redact(post.Concept), FontSize = 13,
                LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 1);
            var length = MediaDialogs.Label(VideoPostLength.Format(post.VideoLengthSeconds), ThemeKey.CardText1, 13);
            var date = MediaDialogs.Label(post.PostedDate.ToString("dd MMM yyyy"), ThemeKey.CardText1, 13);
            row.Add(length, 2); row.Add(date, 3);
            row.Add(MediaDialogs.Label(FindExperimentForPost(post, items) is { } item ? $"Exp {item.Number}" : "Unassigned", ThemeKey.CardText1, 13), 4);
            ObservePost(row, changed => {
                if (changed.Id != post.Id) return;
                post.VideoLengthSeconds = changed.VideoLengthSeconds; post.PostedDate = changed.PostedDate;
                length.Text = VideoPostLength.Format(changed.VideoLengthSeconds);
                date.Text = changed.PostedDate.ToString("dd MMM yyyy");
            });
            // Hidden pages retain their rows. Refresh visible date/length labels when
            // a row reattaches after an edit made on a different grid page.
            row.Loaded += (_, _) => {
                length.Text = VideoPostLength.Format(post.VideoLengthSeconds);
                date.Text = post.PostedDate.ToString("dd MMM yyyy");
            };
            return row;
        }
        var list = new VerticalStackLayout { Spacing = 6 };
        var builtRows = new Dictionary<int, View>();
        List<ClipsPost> sorted = ordered;
        int page = 0, pageSize = 25;
        var previous = MakeButton("Previous", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        var next = MakeButton("Next", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        var status = MediaDialogs.Label("", ThemeKey.PageText1, 13);
        var size = new Picker { ItemsSource = new[] { "25", "50", "100", "All" }, SelectedIndex = 0 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        SemanticProperties.SetDescription(size, "Posts per grid page");
        void RenderRows(bool retainScroll = true) {
            double y = _contentScroll.ScrollY;
            int pages = Math.Max(1, (sorted.Count + pageSize - 1) / pageSize);
            page = Math.Clamp(page, 0, pages - 1);
            list.Children.Clear();
            foreach (var post in sorted.Skip(page * pageSize).Take(pageSize)) {
                if (!builtRows.TryGetValue(post.Id, out var row)) builtRows[post.Id] = row = MakeRow(post);
                list.Children.Add(row);
            }
            previous.IsEnabled = page > 0; next.IsEnabled = page + 1 < pages;
            status.Text = sorted.Count == 0 ? "No posts" :
                $"{page * pageSize + 1}–{Math.Min(sorted.Count, (page + 1) * pageSize)} of {sorted.Count} posts";
            if (retainScroll) RestoreScroll(y);
        }
        previous.Clicked += (_, _) => { page--; RenderRows(); };
        next.Clicked += (_, _) => { page++; RenderRows(); };
        size.SelectedIndexChanged += (_, _) => {
            pageSize = size.SelectedIndex switch { 1 => 50, 2 => 100, 3 => Math.Max(1, sorted.Count), _ => 25 };
            page = 0; RenderRows();
        };
        var pager = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children = { previous, status, next, MediaDialogs.Label("Rows:", ThemeKey.PageText1, 13), size } };
        var header = new Grid { ColumnSpacing = 8, Padding = 6, ColumnDefinitions = {
            new(new GridLength(230)), new(new GridLength(230)), new(new GridLength(100)),
            new(new GridLength(135)), new(new GridLength(120)) } };
        int sortColumn = 3; bool descending = true;
        var captions = new[] { "Post", "Concept", "Length", "Date", "Experiment" };
        for (int n = 0; n < captions.Length; n++) {
            int column = n;
            var button = MakeButton(captions[n] + " \u2195", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
            button.FontSize = 12;
            button.Clicked += (_, _) => {
                descending = sortColumn == column ? !descending : false; sortColumn = column;
                Func<ClipsPost, IComparable> key = column switch {
                    0 => p => _redact(p.Title), 1 => p => _redact(p.Concept),
                    2 => p => p.VideoLengthSeconds ?? -1, 3 => p => p.PostedDate,
                    _ => p => FindExperimentForPost(p, items)?.Number ?? -1 };
                sorted = descending ? ordered.OrderByDescending(key).ToList() : ordered.OrderBy(key).ToList();
                page = 0; RenderRows();
            };
            header.Add(button, n);
        }
        RenderRows(retainScroll: false);
        // Only horizontal scrolling lives here; every displayed row has natural height.
        return new VerticalStackLayout { Spacing = 6, Children = { pager,
            WideGrid(new VerticalStackLayout { WidthRequest = 875, Spacing = 0, Children = { header, list } }) } };
    }
}
