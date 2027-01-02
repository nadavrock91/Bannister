using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    // These rows share the page's vertical scroll. A bounded CollectionView here
    // cannot grow when an experiment or its posts expand.
    private static VerticalStackLayout NaturalRows<T>(IReadOnlyList<T> rows, Func<T, View> makeRow)
    {
        var list = new VerticalStackLayout { Spacing = 6 };
        foreach (var row in rows) list.Children.Add(makeRow(row));
        return list;
    }

    private string ExpansionKey(string key) => $"{_track}:{key}";

    // Each body is constructed at most once per rendered view. Toggling only changes
    // visibility and the existing header, retaining editors, prompt controls and scroll.
    private View LocalExperimentExpander(string key, View header, Action<bool> updateHeader, Func<View> createBody, bool card = false)
    {
        key = ExpansionKey(key);
        bool expanded = _expandedExperimentSections.Contains(key);
        var body = new ContentView { IsVisible = expanded };
        bool built = false;
        void EnsureBody() { if (!built) { body.Content = createBody(); built = true; } }
        void SetExpanded(bool value, bool retainScroll)
        {
            if (expanded == value) return;
            double y = _contentScroll.ScrollY;
            expanded = value;
            if (expanded) { EnsureBody(); _expandedExperimentSections.Add(key); }
            else _expandedExperimentSections.Remove(key);
            body.IsVisible = expanded; updateHeader(expanded);
            if (retainScroll) RestoreScroll(y);
        }
        async Task ToggleAsync() {
            try { SetExpanded(!expanded, retainScroll: true); }
            catch (Exception ex) { await StepActionErrorAsync("Could not expand experiment", ex); }
        }
        if (card) ViewState.CardExpansion[key] = value => SetExpanded(value, retainScroll: false);
        else if (_activeTab == "Lined up") ViewState.SectionExpansion[key] = value => SetExpanded(value, retainScroll: false);
        if (header is Button button) button.Clicked += async (_, _) => await ToggleAsync();
        else {
            var tap = new TapGestureRecognizer(); tap.Tapped += async (_, _) => await ToggleAsync();
            header.GestureRecognizers.Add(tap);
        }
        if (expanded) EnsureBody();
        updateHeader(expanded);
        return new VerticalStackLayout { Spacing = 5, Children = { header, body } };
    }

    private void AddCompactExperimentSection(string key, string heading, List<ClipsExperimentItem> items,
        int? upNextLimit, bool showSettings = false)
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
                if (items.Count > 0) rows.Children.Add(NaturalRows(items, item => BuildCompactExperimentCard(item, items, upNextLimit)));
                return rows;
            });
        _content.Children.Add(section);
    }

    private void BuildRunningExperimentSection(List<ClipsExperimentItem> running, int? upNextLimit)
    {
        _content.Children.Add(new Label { Text = $"Currently Running ({running.Count})", FontSize = 17,
            FontAttributes = FontAttributes.Bold }.ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        if (running.Count == 0) { _content.Children.Add(MediaDialogs.Label("No active experiment", ThemeKey.PageText2, 14)); return; }
        _content.Children.Add(NaturalRows(running, item => BuildCompactExperimentCard(item, running, upNextLimit)));
    }

    private View BuildCompactExperimentCard(ClipsExperimentItem item, List<ClipsExperimentItem> siblings, int? limit)
    {
        var title = new Label { Text = _redact($"Exp {item.Number} \u00b7 {item.Title}"), FontSize = 15,
            FontAttributes = FontAttributes.Bold, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation }
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        string status = item.IsDuplicate ? "Duplicate" : item.Status;
        if (item.Status == ClipsExperimentItemStatus.Running && item.EndDate?.Date < DateTime.Today) status += " / past planned end date";
        var meta = MediaDialogs.Label($"{FormatDateRange(item)} / {status} / Posts completed: {_cachedPosts.Count(p => p.ExperimentItemId == item.Id)}", ThemeKey.CardText2, 12);
        if (item.ParentExperimentItemId is int parentId) {
            var parent = _experimentItems.FirstOrDefault(i => i.Id == parentId);
            meta.Text += $" / Iteration {item.IterationNumber} · from {(parent == null ? "missing experiment" : "Exp " + parent.Number)}";
        }
        var arrow = MediaDialogs.Label("", ThemeKey.CardText1, 16); arrow.WidthRequest = 24;
        var header = new Grid { ColumnSpacing = 6, Padding = 8,
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        header.Add(new VerticalStackLayout { Spacing = 3, Children = { title, meta } }, 0, 0); header.Add(arrow, 1, 0);
        SemanticProperties.SetDescription(header, $"Exp {item.Number}. Tap to expand or collapse.");
        return MakeCard(LocalExperimentExpander($"card:{item.Id}", header,
            open => arrow.Text = open ? "\u25bc" : "\u25b6", () => BuildExperimentCardBody(item, siblings, limit), card: true));
    }

    private void CollapseExperimentCards(TabView view)
    {
        foreach (var expand in view.CardExpansion.Values.ToList()) expand(false);
        _expandedExperimentSections.RemoveWhere(key => key.StartsWith(view._track + ":card:", StringComparison.Ordinal));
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
        try {
            if (_service.IsReadOnly) throw new ReadOnlyDatabaseException("Change experiments on your primary device. This device is read-only.");
            if (_busy || _refreshing) throw new InvalidOperationException("Video Experiments is updating. Wait for it to finish, then try again.");
            await action();
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Experiment action failed: {ex}");
            await DisplayAlert("Could not update experiment", _redact(ex.Message), "OK");
        }
    }

    private static void AppendCompactTools(View tools, FlexLayout row)
    {
        var source = tools as FlexLayout ?? (tools as Layout)?.Children.OfType<FlexLayout>().FirstOrDefault();
        if (source == null) return;
        foreach (var child in source.Children.ToList()) {
            source.Children.Remove(child);
            if (child is Button button) StyleSmallExperimentButton(button);
            row.Children.Add(child);
        }
    }

    private View BuildExperimentCardBody(ClipsExperimentItem item, List<ClipsExperimentItem> siblings, int? upNextLimit)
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
        async Task MoveToSection(string section) {
            int? confirmed = null;
            if (item.Status is ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.Completed) {
                if (!await DisplayAlert("Move experiment?", _redact($"Move Exp {item.Number} · {item.Title} from {item.Status} to {SectionLabel(section)}?"), "Move", "Cancel")) return;
                confirmed = item.Id;
            }
            var operation = await WithUpNextConsentAsync(consent => _service.ReorganizeExperimentsAsync(_auth.CurrentUsername, item.ExperimentId, _track,
                [new(item.Id, section, 1)], manualMove: true, consent: consent, confirmedProtectedMoveId: confirmed));
            if (!operation.Applied) return;
            await RefreshExperimentTabsAsync();
        }
        async Task Move(string placement) {
            await MoveToSection(placement == ClipsExperimentQueuePlacement.UpNext ? "upNext" : "doEventually");
        }
        async Task ChangeStatus(string status) {
            item.Status = status; await _service.SaveExperimentItemAsync(item, allowStateChange: true); await RefreshAsync();
        }
        if (!_service.IsReadOnly)
        {
            bool queued = item.Status == ClipsExperimentItemStatus.Queued && !item.IsDuplicate;
            bool running = item.Status == ClipsExperimentItemStatus.Running;
            bool unrun = item.Status == ClipsExperimentItemStatus.NotYetRun && !item.IsDuplicate;
            if (queued || unrun)
            {
                async Task Reorder(int direction) {
                    int index = siblings.FindIndex(row => row.Id == item.Id), destination = index + direction;
                    if (index < 0 || destination < 0 || destination >= siblings.Count) return;
                    (siblings[index], siblings[destination]) = (siblings[destination], siblings[index]);
                    if (queued) await _service.SaveQueueListOrderAsync(siblings, item.QueuePlacement);
                    else await _service.SaveLineupOrderAsync(siblings);
                    await RefreshAsync();
                }
                var up = SmallExperimentButton("\u2191", () => Reorder(-1)); up.WidthRequest = 36;
                var down = SmallExperimentButton("\u2193", () => Reorder(1)); down.WidthRequest = 36;
                up.IsEnabled = siblings.FindIndex(row => row.Id == item.Id) > 0;
                down.IsEnabled = siblings.FindIndex(row => row.Id == item.Id) < siblings.Count - 1;
                actions.Children.Add(up); actions.Children.Add(down);
            }
            if (item.IsDuplicate || unrun || running || queued && item.QueuePlacement != ClipsExperimentQueuePlacement.UpNext) {
                var upNext = SmallExperimentButton("Move to Up Next", () => Move(ClipsExperimentQueuePlacement.UpNext));
                actions.Children.Add(upNext);
            }
            if (item.IsDuplicate || unrun || running || queued && item.QueuePlacement != ClipsExperimentQueuePlacement.Eventually)
                actions.Children.Add(SmallExperimentButton("Move to Do Eventually", () => Move(ClipsExperimentQueuePlacement.Eventually)));
            if (unrun || queued)
                actions.Children.Add(SmallExperimentButton("Start", () => MoveToCurrentlyRunningAsync(item)));
            if (!item.IsDuplicate && (item.Status is ClipsExperimentItemStatus.Running or ClipsExperimentItemStatus.NotYetRun))
                actions.Children.Add(SmallExperimentButton("Complete", () => ChangeStatus(ClipsExperimentItemStatus.Completed)));
            actions.Children.Add(SmallExperimentButton("Edit", () => EditExperimentItemAsync(item)));
            menu.Add(("Move to Up Next", () => MoveToSection("upNext")));
            menu.Add(("Move to Do Eventually", () => MoveToSection("doEventually")));
            menu.Add(("Move to Not Yet Run", () => MoveToSection("notYetRun")));
            menu.Add(("Move to Not relevant", () => MoveToSection("notRelevant")));
            menu.Add(("Duplicate", () => DuplicateExperimentItemAsync(item)));
            if (queued) menu.Add(("Remove from Queue", () => MoveToSection("notYetRun")));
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
        body.Children.Add(BuildAutopilotCard(item));
        return body;
    }
}
