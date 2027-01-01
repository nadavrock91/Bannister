using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private CollectionView VirtualRows<T>(IReadOnlyList<T> rows, Func<T, View> makeRow, double rowHeight = 85)
    {
        var state = ViewState;
        var list = new CollectionView {
            ItemsSource = rows, SelectionMode = SelectionMode.None,
            // A real bounded viewport is required for virtualization inside the page scroll.
            HeightRequest = Math.Min(600, Math.Max(70, rows.Count * rowHeight)),
            ItemSizingStrategy = ItemSizingStrategy.MeasureAllItems,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 6 },
            ItemTemplate = new DataTemplate(() => {
                var holder = new ContentView();
                holder.BindingContextChanged += (_, _) => {
                    if (holder.BindingContext is not T item) { holder.Content = null; return; }
                    var previous = _buildingView.Value;
                    _buildingView.Value = state;
                    try { holder.Content = makeRow(item); }
                    finally { _buildingView.Value = previous; }
                };
                return holder;
            })
        };
        return list;
    }

    private string ExpansionKey(string key) => $"{_track}:{key}";

    // Each body is constructed at most once per rendered view. Toggling only changes
    // visibility and the existing header, retaining editors, prompt controls and scroll.
    private View LocalExperimentExpander(string key, View header, Action<bool> updateHeader, Func<View> createBody)
    {
        key = ExpansionKey(key);
        bool expanded = _expandedExperimentSections.Contains(key);
        var body = new ContentView { IsVisible = expanded };
        bool built = false;
        void EnsureBody() { if (!built) { body.Content = createBody(); built = true; } }
        void Toggle()
        {
            double y = _contentScroll.ScrollY;
            expanded = !expanded;
            if (expanded) { EnsureBody(); _expandedExperimentSections.Add(key); }
            else _expandedExperimentSections.Remove(key);
            body.IsVisible = expanded; updateHeader(expanded); RestoreScroll(y);
        }
        if (header is Button button) button.Clicked += (_, _) => Toggle();
        else {
            var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => Toggle();
            header.GestureRecognizers.Add(tap);
        }
        if (expanded) EnsureBody();
        updateHeader(expanded);
        return new VerticalStackLayout { Spacing = 5, Children = { header, body } };
    }

    private void AddCompactExperimentSection(string key, string heading, List<ClipsExperimentItem> items,
        int upNextLimit, bool showSettings = false)
    {
        var toggle = MakeButton("", ThemeKey.NeutralButtonBackground, ThemeKey.CardText1);
        toggle.HorizontalOptions = LayoutOptions.Fill;
        var section = LocalExperimentExpander(key, toggle,
            expanded => toggle.Text = $"{(expanded ? "\u25bc" : "\u25b6")} {heading}", () => {
                var rows = new VerticalStackLayout { Spacing = 8 };
                if (showSettings && !_service.IsReadOnly) {
                    var settings = SmallExperimentButton("Up Next per day", ShowUpNextPerDayPopupAsync);
                    rows.Children.Add(settings);
                }
                if (items.Count == 0) rows.Children.Add(MediaDialogs.Label("None.", ThemeKey.CardText2, 13));
                if (items.Count > 0) rows.Children.Add(VirtualRows(items, item => BuildCompactExperimentCard(item, items, upNextLimit), 160));
                return rows;
            });
        _content.Children.Add(section);
    }

    private void BuildRunningExperimentSection(List<ClipsExperimentItem> running, int upNextLimit)
    {
        _content.Children.Add(new Label { Text = $"Currently Running ({running.Count})", FontSize = 17,
            FontAttributes = FontAttributes.Bold }.ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        if (running.Count == 0) { _content.Children.Add(MediaDialogs.Label("No active experiment", ThemeKey.PageText2, 14)); return; }
        _content.Children.Add(VirtualRows(running, item =>
        {
            var title = new Label { Text = _redact(item.Title), FontSize = 15, FontAttributes = FontAttributes.Bold,
                MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation }
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            string status = item.EndDate.HasValue && item.EndDate.Value.Date < DateTime.Today ? "Running / past end date" : "Running";
            int posts = _cachedPosts.Count(p => p.ExperimentItemId == item.Id);
            var meta = MediaDialogs.Label($"{FormatDateRange(item)} / {status} / Posts completed: {posts}", ThemeKey.CardText2, 12);
            ToolTipProperties.SetText(meta, "Posts recorded against this experiment");
            var arrow = MediaDialogs.Label("", ThemeKey.CardText1, 16); arrow.WidthRequest = 24;
            var header = new Grid { ColumnSpacing = 6, Padding = 8,
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
            header.Add(new VerticalStackLayout { Spacing = 3, Children = { title, meta } }, 0, 0);
            header.Add(arrow, 1, 0);
            SemanticProperties.SetDescription(header, $"Exp {item.Number}. Tap to expand or collapse.");
            var expanded = LocalExperimentExpander($"running:{item.Id}", header,
                open => arrow.Text = open ? "\u25bc" : "\u25b6",
                () => BuildCompactExperimentCard(item, running, upNextLimit, framed: false));
            return MakeCard(expanded);
        }));
    }

    private static void StyleSmallExperimentButton(Button button)
    {
        button.FontSize = 11; button.HeightRequest = 36; button.MinimumHeightRequest = 36;
        button.Padding = new Thickness(8, 0); button.Margin = new Thickness(0, 0, 5, 5);
        button.HorizontalOptions = LayoutOptions.Start;
    }

    private Button SmallExperimentButton(string text, Func<Task> action)
    {
        var button = MakeButton(text, ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
        StyleSmallExperimentButton(button);
        button.Clicked += async (_, _) => await RunExperimentActionAsync(action);
        return button;
    }

    private async Task RunExperimentActionAsync(Func<Task> action)
    {
        if (_service.IsReadOnly || _busy || _refreshing) return;
        try { await action(); }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Experiment action failed: {ex}");
            await DisplayAlert("Could not update experiment", _redact(ex.Message), "OK");
        }
    }

    private static void AppendCompactTools(View tools, FlexLayout row)
    {
        if (tools is not FlexLayout source) return;
        foreach (var child in source.Children.ToList()) {
            source.Children.Remove(child);
            if (child is Button button) StyleSmallExperimentButton(button);
            row.Children.Add(child);
        }
    }

    private View BuildCompactExperimentCard(ClipsExperimentItem item, List<ClipsExperimentItem> siblings, int upNextLimit, bool framed = true)
    {
        var body = new VerticalStackLayout { Spacing = 5, Children = {
            MediaDialogs.Label(_redact(item.Title), ThemeKey.CardText1, 16),
            MediaDialogs.Label(FormatDateRange(item), ThemeKey.CardText2, 12) } };
        AddExperimentModeBadge(body, item);
        AddPastEndDateNote(body, item, onCard: true);
        if (item.IsQueueParked) body.Children.Add(MediaDialogs.Label("Parked", ThemeKey.WarningText, 12));
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        var menu = new List<(string Label, Func<Task> Action)>();
        async Task Move(string placement) {
            await PlaceExperimentInQueueAsync(item, upNextLimit, placement,
                parked: placement == ClipsExperimentQueuePlacement.Eventually);
            await RefreshAsync();
        }
        async Task ChangeStatus(string status) {
            item.Status = status; await _service.SaveExperimentItemAsync(item); await RefreshAsync();
        }
        if (!_service.IsReadOnly)
        {
            bool queued = item.Status == ClipsExperimentItemStatus.Queued && !item.IsDuplicate;
            bool unrun = item.Status == ClipsExperimentItemStatus.NotYetRun && !item.IsDuplicate;
            if (queued || unrun)
            {
                async Task Reorder(int direction) {
                    int index = siblings.FindIndex(row => row.Id == item.Id), destination = index + direction;
                    if (index < 0 || destination < 0 || destination >= siblings.Count) return;
                    (siblings[index], siblings[destination]) = (siblings[destination], siblings[index]);
                    if (queued) await _service.SaveQueueListOrderAsync(siblings, item.QueuePlacement);
                    else for (int n = 0; n < siblings.Count; n++) { siblings[n].SortOrder = n; await _service.SaveExperimentItemAsync(siblings[n]); }
                    await RefreshAsync();
                }
                var up = SmallExperimentButton("\u2191", () => Reorder(-1)); up.WidthRequest = 36;
                var down = SmallExperimentButton("\u2193", () => Reorder(1)); down.WidthRequest = 36;
                up.IsEnabled = siblings.FindIndex(row => row.Id == item.Id) > 0;
                down.IsEnabled = siblings.FindIndex(row => row.Id == item.Id) < siblings.Count - 1;
                actions.Children.Add(up); actions.Children.Add(down);
            }
            if (item.IsDuplicate || unrun || queued && item.QueuePlacement != ClipsExperimentQueuePlacement.UpNext) {
                var upNext = SmallExperimentButton("Move to Up Next", () => Move(ClipsExperimentQueuePlacement.UpNext));
                upNext.IsEnabled = upNextLimit > 0; actions.Children.Add(upNext);
            }
            if (item.IsDuplicate || unrun || queued && item.QueuePlacement != ClipsExperimentQueuePlacement.Eventually)
                actions.Children.Add(SmallExperimentButton("Move to Do Eventually", () => Move(ClipsExperimentQueuePlacement.Eventually)));
            if (unrun || queued && item.QueuePlacement == ClipsExperimentQueuePlacement.UpNext)
                actions.Children.Add(SmallExperimentButton("Start", () => MoveToCurrentlyRunningAsync(item)));
            if (!item.IsDuplicate && (item.Status is ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.NotYetRun))
                actions.Children.Add(SmallExperimentButton("Complete", () => ChangeStatus(ClipsExperimentItemStatus.Completed)));
            actions.Children.Add(SmallExperimentButton("Edit", () => EditExperimentItemAsync(item)));
            menu.Add(("Duplicate", () => DuplicateExperimentItemAsync(item)));
            if (queued) menu.Add(("Remove from Queue", () => ChangeStatus(ClipsExperimentItemStatus.NotYetRun)));
            if (item.Status is ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.Completed)
                menu.Add(("Move to Not Yet Run", () => ChangeStatus(ClipsExperimentItemStatus.NotYetRun)));
            menu.Add(("Edit dates", () => EditExperimentDatesAsync(item)));
            if (NormalizeExperimentMode(item.Mode) == "Dynamic" && !item.IsDuplicate &&
                (item.Status == ClipsExperimentItemStatus.Running || queued && item.QueuePlacement == ClipsExperimentQueuePlacement.UpNext)) {
                menu.Add(("Extend +1 day", () => ExtendDynamicExperimentAsync(item, 1)));
                menu.Add(("Extend +1 week", () => ExtendDynamicExperimentAsync(item, 7)));
                menu.Add(("Extend to...", () => ShowDynamicEndDatePopupAsync(item)));
                menu.Add(("End today", () => SaveDynamicEndDateAsync(item, DateTime.Today)));
            }
            menu.Add(("Delete", async () => {
                if (!await DisplayAlert("Delete experiment?", _redact(item.Title), "Delete", "Cancel")) return;
                await _service.DeleteExperimentItemAsync(item.Id); await RefreshAsync();
            }));
        }
        body.Children.Add(actions);
        body.Children.Add(CreateExperimentStepSection(item, actions));
        if (menu.Count > 0) actions.Children.Add(SmallExperimentButton("\u22ef", async () => {
            string? selected = await MediaDialogs.ChooseAsync(this, "Experiment actions", "Choose an action.", menu.Select(m => m.Label).ToArray());
            if (selected != null) await menu.First(m => m.Label == selected).Action();
        }));
        body.Children.Add(ExperimentPosts(item));
        return framed ? MakeCard(body) : body;
    }
}
