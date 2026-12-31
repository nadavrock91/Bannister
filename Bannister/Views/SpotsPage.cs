using Bannister.Models;
using Bannister.Services;
using CommunityToolkit.Maui.Behaviors;

namespace Bannister.Views;

public sealed partial class SpotsPage : ModeThemedPage
{
    private readonly string _username;
    private readonly InBetweenSpotService _store;
    private bool IsReadOnly => _store.IsReadOnly || DeviceInfo.Platform == DevicePlatform.Android;
    private readonly PrivacyModeService _privacy;
    private readonly VerticalStackLayout _host = new() { Padding = 16, Spacing = 12 };
    private readonly Label _status = PageText("");
    private List<InBetweenSpot> _spots = [];
    private List<InBetweenAssignment> _assignments = [];
    private List<Choice> _choices = [];
    private List<Activity> _allActivities = [];
    private bool _loading;
    private bool _pageVisible;
    private readonly ContentView _nextHost = new();
    private Microsoft.Maui.Dispatching.IDispatcherTimer? _clock;
    private DateTime _loadedDate;
    private string _breakdownView = "Breakdown";
    private bool _hasDoneHistory;
    private HashSet<(int Spot, int Assignment, int Occurrence, string Day)> _weekCompleted = [];
    private static DateTime WeekStart => DateTime.Today.AddDays(-(int)DateTime.Today.DayOfWeek);
    private static string DayKey(DateTime date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private string ViewPreference => "in_between_breakdown_view_" + _username;
    private int _selectedDay = (int)DateTime.Today.DayOfWeek;
    private bool _revealPrivate;
    private event EventHandler? PrivateRevealChanged;
    private readonly List<VerticalStackLayout> _managers = [];
    private readonly HashSet<(int Spot, int Day)> _expanded = [];
    private HashSet<(int Spot, int Assignment, int Occurrence)> _completed = [];
    private sealed record Choice(string Kind, int Id, string Label, Activity? Activity = null, bool Assignable = true);
    private static T Resolve<T>() where T : notnull => Application.Current!.Handler!.MauiContext!.Services.GetRequiredService<T>();

    public SpotsPage(string username)
    {
        _username = username;
        _kindFilter = Preferences.Default.Get("spots_kind_" + username, "All");
        _store = Resolve<InBetweenSpotService>();
        _privacy = Resolve<PrivacyModeService>();
        string saved = Preferences.Default.Get(ViewPreference, "Breakdown");
        _breakdownView = new[] { "Breakdown", "Timeline", "By capability" }.Contains(saved) ? saved : "Breakdown";
        Title = "Spots";
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);
        _status.Text = "Loading spots…";
        _host.Children.Add(_status);
        Content = new ScrollView { Content = _host };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _pageVisible = true;
        await LoadAsync();
        await ReclassifyAsync();
        if (!_pageVisible) return;
        if (_clock == null)
        {
            _clock = Dispatcher.CreateTimer();
            _clock.Interval = TimeSpan.FromMinutes(1);
            _clock.Tick += async (_, _) =>
            {
                if (!_pageVisible || _loading) return;
                if (_loadedDate != DateTime.Today) await LoadAsync();
                else if (_nextHost.Parent != null) _nextHost.Content = NextSpotCard(VisibleSpots());
            };
        }
        _clock.Start();
    }

    protected override void OnDisappearing()
    {
        _pageVisible = false;
        _clock?.Stop();
        _revealPrivate = false;
        PrivateRevealChanged?.Invoke(this, EventArgs.Empty);
        base.OnDisappearing();
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            _spots = await _store.ReadAsync<InBetweenSpot>(_username);
            _assignments = await _store.ReadAsync<InBetweenAssignment>(_username);
            _designations = (await _store.ReadAsync<InBetweenDesignation>(_username)).OrderByDescending(d => d.Id).ToList();
            _exceptions = await _store.ReadAsync<InBetweenDesignationException>(_username);
            _adherence = await _store.ReadAsync<InBetweenDesignationDay>(_username);
            _hasPossibleDesignations = await _store.HasPossibleDesignationSchemaAsync();
            _possibleDesignations = _hasPossibleDesignations ? await _store.ReadAsync<PossibleSpotDesignation>(_username) : [];
            _possibleExceptions = _hasPossibleDesignations ? await _store.ReadAsync<PossibleSpotDesignationException>(_username) : [];
            _activeDesignation = _designations.FirstOrDefault(d => d.ActualEndDay.Length == 0 &&
                d.EndDay.CompareTo(DayKey(DateTime.Today)) >= 0 && d.StartDay.CompareTo(DayKey(DateTime.Today)) <= 0);
            _hasActivityLinks = await _store.HasActivityLinksSchemaAsync();
            _activityLinks = _hasActivityLinks ? await _store.ReadAsync<SpotActivityLink>(_username) : [];
            _activityApplications = _hasActivityLinks ? await _store.ReadActivityApplicationsAsync(_username, DayKey(WeekStart), DayKey(WeekStart.AddDays(6))) : [];
            _activityDone = _activityApplications.Select(a => (a.SpotId, a.OccurrenceNumber, a.Day)).ToHashSet();
            _hasDoneHistory = await _store.HasCompletionHistoryAsync();
            var history = await _store.ReadWeekCompletionsAsync(_username, DayKey(WeekStart), DayKey(WeekStart.AddDays(6)));
            _weekCompleted = history.Select(c => (c.SpotId, c.AssignmentId, c.OccurrenceNumber, c.Day)).ToHashSet();
            _completed = history.Where(c => c.Day == DayKey(DateTime.Today))
                .Select(c => (c.SpotId, c.AssignmentId, c.OccurrenceNumber)).ToHashSet();
            await LoadChoicesAsync();
            _loadedDate = DateTime.Today;
            Render();
            if (!IsReadOnly) foreach (var designation in ActiveDesignations) await PromptYesterdayAsync(designation);
        }
        catch (Exception ex) { _status.Text = "Could not load spots: " + ex.Message; }
        finally { _loading = false; }
    }

    private async Task LoadChoicesAsync()
    {
        _choices = [];
        var mode = _privacy.GetDisplayMode(_username);
        var games = GameDisplayRules.Apply(await Resolve<GameService>().GetGamesAsync(_username), mode)
            .Select(game => game.GameId).ToHashSet();
        _allActivities = await Resolve<ActivityService>().GetActivitiesIncludingInactiveAsync(_username);
        var activities = _allActivities.Where(activity => games.Contains(activity.Game) && ActivityDisplayRules.IsVisible(activity, mode)).ToList();
        foreach (var activity in activities)
            _choices.Add(new("Activity", activity.Id, ActivityNameView.Text(activity), activity));
        foreach (var habit in await _store.ReadAsync<NewHabit>(_username))
            if (activities.FirstOrDefault(activity => activity.Id == habit.PositiveActivityId) is { } activity)
                _choices.Add(new("Habit", habit.Id, ActivityNameView.Text(activity), activity, habit.Status is "active" or "pending"));
        foreach (var task in await _store.ReadAsync<TaskItem>(_username))
            if (GameDisplayRules.AllowsVisibility(task.IsPrivate ? 0 : 1, mode))
                _choices.Add(new("Task", task.Id, Safe(task.Title), Assignable: !task.IsCompleted));
        foreach (var audio in await _store.ReadAsync<AudioItem>(_username))
            _choices.Add(new("Audio", audio.Id, Safe(InBetweenSpotService.AudioTitle(audio))));
        foreach (var prompt in await _store.ReadAsync<QuickAccessAction>(_username))
            if (prompt.ActionType is "prompt_wrap" or "copy_to_clipboard")
                _choices.Add(new("Prompt", prompt.Id, Safe(prompt.Title)));
    }

    private string Safe(string value)
    {
        foreach (var activity in _allActivities.Where(a => a.IsImageOnly && !string.IsNullOrWhiteSpace(a.Name)).OrderByDescending(a => a.Name.Length))
        {
            value = value.Replace(activity.Name, "🔒 Private activity", StringComparison.OrdinalIgnoreCase);
            string normalized = activity.Name.Replace('_', ' ');
            if (!string.Equals(normalized, activity.Name, StringComparison.Ordinal))
                value = value.Replace(normalized, "🔒 Private activity", StringComparison.OrdinalIgnoreCase);
        }
        return value;
    }

    private Choice? Find(InBetweenAssignment assignment) => _choices.FirstOrDefault(choice =>
        choice.Kind == assignment.Kind && choice.Id == assignment.ReferenceId);
    private bool Visible(InBetweenAssignment assignment) => assignment.Kind is "Text" or "Designation" || Find(assignment) != null;

    private List<InBetweenSpot> VisibleSpots() => _spots.Where(spot =>
        GameDisplayRules.AllowsVisibility(spot.Visibility, _privacy.GetDisplayMode(_username)) && (_kindFilter == "All" || spot.Kind == _kindFilter)).ToList();

    private void Render()
    {
        _host.Children.Clear();
        _host.Spacing = 22;
        var visible = VisibleSpots();
        var header = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 12 };
        var back = Link("‹", async () =>
        {
            if (Navigation.ModalStack.LastOrDefault() == this) await Navigation.PopModalAsync();
            else if (Navigation.NavigationStack.Count > 1) await Navigation.PopAsync();
        });
        back.FontSize = 28;
        back.WidthRequest = 40; back.HeightRequest = 44; back.VerticalOptions = LayoutOptions.Center;
        back.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.PageBackground);
        back.ThemeColor(Button.TextColorProperty, ThemeKey.PageText1);
        SemanticProperties.SetDescription(back, "Back");
        header.Add(back, 0, 0);
        var title = PageText("Spots", 26); title.FontAttributes = FontAttributes.Bold;
        title.VerticalOptions = LayoutOptions.Center;
        header.Add(title, 1, 0);
        var actions = new HorizontalStackLayout { Spacing = 10, HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Center };
        var edit = Action(IsReadOnly ? "View spots" : "Edit spots", ShowManageAsync);
        edit.BorderWidth = 1;
        edit.ThemeColor(Button.BorderColorProperty, ThemeKey.Separator)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.PageBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.PageText1);
        var add = Action("+ Add spot", () => EditSpotAsync(null));
        edit.Margin = add.Margin = 0;
        add.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground);
        add.IsEnabled = !IsReadOnly;
        actions.Children.Add(edit); actions.Children.Add(add);
        // On phones keep the title readable and put the header actions on the next line.
        _host.Children.Add(Responsive(() => { header.Add(actions, 2, 0); return header; }, () =>
        {
            if (actions.Parent is Grid parent) parent.Children.Remove(actions);
            return new VerticalStackLayout { Spacing = 8, Children = { header, actions } };
        }, 720, () =>
        {
            if (header.Parent is Layout layout) layout.Children.Remove(header);
            if (actions.Parent is Layout actionParent) actionParent.Children.Remove(actions);
        }));
        _status.Text = IsReadOnly ? "View only on this phone or secondary device." : "";
        if (!_hasActivityLinks) _status.Text += " Linked activities need a fresh sync from your primary device.";
        _status.IsVisible = IsReadOnly || !_hasActivityLinks;
        _host.Children.Add(_status);
        _host.Children.Add(KindFilter());
        _host.Children.Add(DesignationHeader());
        _nextHost.Content = NextSpotCard(visible);
        _host.Children.Add(_nextHost);
        DateTime start = DateTime.Today.AddDays(-(int)DateTime.Today.DayOfWeek);
        var section = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceBetween };
        section.Children.Add(PageText("Minutes by day", 20));
        section.Children.Add(PageText(start.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) + " – " +
            start.AddDays(6).ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), 14));
        _host.Children.Add(section);
        _host.Children.Add(new HorizontalStackLayout { Spacing = 18, Children =
            { Legend("Assigned", false), Legend("Unassigned", true) } });
        _host.Children.Add(DayTiles(visible));
        _host.Children.Add(SummaryStrip(visible));
        _host.Children.Add(WeekOverview(visible));
        var suggestions = Suggestions(visible);
        if (suggestions != null) _host.Children.Add(suggestions);
        var selected = visible.Where(s => (s.Days & (1 << _selectedDay)) != 0)
            .OrderBy(s => s.MinuteOfDay ?? int.MaxValue).ThenBy(s => s.Name).ToList();
        long available = selected.Sum(s => (long)s.Times * s.Minutes);
        long assigned = selected.Sum(s => (long)s.Minutes * AssignedOccurrences(s, _selectedDay));
        var breakdownTitle = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceBetween };
        var titleLine = new HorizontalStackLayout { Spacing = 10, Children = { PageText($"{(DayOfWeek)_selectedDay} breakdown", 21) } };
        if (_selectedDay == (int)DateTime.Today.DayOfWeek)
        {
            var badge = Text("Today", 12).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryBackground);
            titleLine.Children.Add(PrimaryTint(new ContentView { Content = badge, Padding = new Thickness(9, 4) }, 0.12, 12));
        }
        breakdownTitle.Children.Add(titleLine);
        breakdownTitle.Children.Add(PageText($"{assigned:N0} of {available:N0} min assigned", 14));
        _host.Children.Add(breakdownTitle);
        var switcher = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (string view in new[] { "Breakdown", "Timeline", "By capability" })
            switcher.Children.Add(Chip(view, () =>
            { _breakdownView = view; Preferences.Default.Set(ViewPreference, view); Render(); return Task.CompletedTask; }, view == _breakdownView));
        _host.Children.Add(switcher);
        _host.Children.Add(_breakdownView == "Timeline" ? Timeline(selected) :
            _breakdownView == "By capability" ? ByCapability(selected) :
            Responsive(() => BreakdownTable(selected, false), () => BreakdownTable(selected, true), 1000));
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceBetween };
        var reveal = Link(_revealPrivate ? "👁 Hide private activities" : "👁 Reveal private activities", () =>
        {
            _revealPrivate = !_revealPrivate;
            PrivateRevealChanged?.Invoke(this, EventArgs.Empty);
            Render(); return Task.CompletedTask;
        });
        reveal.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.PageBackground);
        reveal.ThemeColor(Button.TextColorProperty, ThemeKey.PageText1);
        footer.Children.Add(reveal);
        footer.Children.Add(PageText("✓ Mark an activity done to earn XP", 13));
        _host.Children.Add(footer);
        foreach (var manager in _managers.ToList()) RenderManager(manager);
    }

    private View NextSpotCard(List<InBetweenSpot> spots)
    {
        int today = (int)DateTime.Today.DayOfWeek;
        int now = (int)DateTime.Now.TimeOfDay.TotalMinutes;
        var scheduled = spots.Where(s => (s.Days & (1 << today)) != 0).ToList();
        var remaining = scheduled.SelectMany(spot => Enumerable.Range(1, spot.Times).Select(number =>
            (Spot: spot, Number: number, Items: OccurrenceAssignments(spot, today, number).Where(Visible).ToList())))
            .Where(slot => !ActivityDone(slot.Spot.Id, slot.Number, DayKey(DateTime.Today)) &&
                (slot.Items.Count == 0 || slot.Items.Any(item => !SlotDone(slot.Spot.Id, item.Id, slot.Number))))
            .OrderBy(slot => InBetweenSpotService.NextPriority(slot.Spot.MinuteOfDay, now))
            .ThenBy(slot => slot.Spot.MinuteOfDay ?? int.MaxValue).ThenBy(slot => slot.Number).ToList();
        var body = new VerticalStackLayout { Spacing = 9 };
        if (remaining.Count == 0)
        {
            body.Children.Add(Text(scheduled.Count == 0 ? "No spots scheduled for today" : "All spots done for today", 20));
            if (!IsReadOnly && _activeDesignation is { LinkKind: "Ideas" } ideaDesignation)
                body.Children.Add(Chip("Log idea", () => LogDesignationIdeaAsync(ideaDesignation)));
            if (!IsReadOnly && _activeDesignation is { LinkKind: "Prompt" } promptDesignation)
                body.Children.Add(Chip("Open linked prompt", () => OpenDesignationPromptAsync(promptDesignation)));
            return Card(body);
        }
        var next = remaining[0];
        bool overdue = next.Spot.MinuteOfDay.HasValue && next.Spot.MinuteOfDay < now;
        string time = next.Spot.MinuteOfDay.HasValue ? TimeSpan.FromMinutes(next.Spot.MinuteOfDay.Value).ToString(@"hh\:mm") : "Anytime";
        body.Children.Add(Text($"{(overdue ? "LEFT TODAY" : "NEXT")} · {time} · {next.Spot.Minutes} min · occurrence {next.Number}/{next.Spot.Times}", 13));
        body.Children.Add(SpotHeading(next.Spot, true));
        body.Children.Add(CapabilityChips(next.Spot.Allows));
        if (overdue) body.Children.Add(Text("This timed spot is still unfinished. Untimed spots follow the timed ones.", 12));
        if (next.Items.Count == 0) body.Children.Add(Text("Unassigned", 14));
        foreach (var item in next.Items) body.Children.Add(CompactAssignment(item));
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        if (!IsReadOnly)
        {
            foreach (var item in next.Items.Where(item => CanComplete(item) && !SlotDone(next.Spot.Id, item.Id, next.Number)))
            {
                var assignment = item;
                Activity? activity = item.Kind == "Activity" ? Find(item)?.Activity : null;
                actions.Children.Add(Chip("✓ Done" + (activity == null ? "" : " +XP"),
                    () => CompleteOccurrenceAsync(next.Spot, assignment, today, next.Number, activity), true));
            }
            if (next.Items.Count == 0) actions.Children.Add(Chip("+ Assign", () => EditAssignmentAsync(next.Spot, null, today, next.Number)));
            if (ActiveDesignations.FirstOrDefault(d => Covers(d, next.Spot)) is { LinkKind: "Ideas" } ideaDesignation)
                actions.Children.Add(Chip("Log idea", () => LogDesignationIdeaAsync(ideaDesignation)));
            if (ActiveDesignations.FirstOrDefault(d => Covers(d, next.Spot)) is { LinkKind: "Prompt" } promptDesignation)
                actions.Children.Add(Chip("Open linked prompt", () => OpenDesignationPromptAsync(promptDesignation)));
        }
        actions.Children.Add(Link(IsReadOnly ? "View spot" : "Edit spot", () => ShowSpotDayAsync(next.Spot, today)));
        body.Children.Add(actions);
        body.Children.Add(Text($"{remaining.Count} occurrence(s) still have something left today.", 12));
        return Card(body);
    }

    private bool UsedOccurrence(InBetweenSpot spot, int day, int number) =>
        ActivityDone(spot.Id, number, DayKey(WeekStart.AddDays(day))) || OccurrenceAssignments(spot, day, number).Where(Visible).Any(item =>
            _weekCompleted.Contains((spot.Id, item.Id, number, DayKey(WeekStart.AddDays(day)))));

    private static View WeekMark(string glyph, string kind, bool small = false)
    {
        var label = Text(glyph, small ? 17 : 24);
        label.FontAttributes = FontAttributes.Bold;
        label.HorizontalTextAlignment = TextAlignment.Center;
        label.VerticalTextAlignment = TextAlignment.Center;
        View mark;
        if (kind == "done")
        {
            label.ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryBackground);
            mark = PrimaryTint(label, 0.12, 9);
        }
        else
        {
            label.ThemeColor(Label.TextColorProperty, kind == "missed" ? ThemeKey.ErrorText :
                kind == "unassigned" ? ThemeKey.CardText1 : kind == "unscheduled" ? ThemeKey.CardText3 : ThemeKey.CardText2);
            mark = new Border { Content = label, Padding = 0, StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 9 } }
                .ThemeColor(VisualElement.BackgroundColorProperty, kind == "missed" ? ThemeKey.ErrorBackground :
                    kind == "unassigned" ? ThemeKey.WarningBackground : kind == "unscheduled" ? ThemeKey.CardBackground : ThemeKey.SecondarySurface);
        }
        mark.WidthRequest = small ? 28 : 40; mark.HeightRequest = small ? 28 : 36;
        mark.HorizontalOptions = mark.VerticalOptions = LayoutOptions.Center;
        return mark;
    }

    private View WeekOverview(List<InBetweenSpot> spots)
    {
        int today = (int)DateTime.Today.DayOfWeek;
        int assigned = 0, used = 0, missed = 0;
        foreach (var spot in spots)
            for (int day = 0; day <= today; day++) if ((spot.Days & (1 << day)) != 0)
                for (int number = 1; number <= spot.Times; number++)
                    if (OccurrenceAssignments(spot, day, number).Any(Visible) || UsedOccurrence(spot, day, number))
                    {
                        assigned++;
                        if (UsedOccurrence(spot, day, number)) used++;
                        else if (day < today) missed++;
                    }
        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add(Text("Week overview", 20));
        body.Children.Add(Text(_hasDoneHistory ? $"{used} of {assigned} used · {(assigned == 0 ? 0 : 100.0 * used / assigned):F0}% · {missed} missed" :
            "Done history is not available in this snapshot.", 16));
        body.Children.Add(Text("Through today; future days are excluded from the rate. A used occurrence has at least one assignment done.", 12));
        var legend = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var entry in new[] { ("✓", "Done", "done"), ("+", "Unassigned", "unassigned"),
            ("·", "Assigned, not done", "pending"), ("–", "Not scheduled", "unscheduled"), ("·", "Missed", "missed") })
            legend.Children.Add(new HorizontalStackLayout { Spacing = 5, Margin = new Thickness(0, 0, 14, 4),
                Children = { WeekMark(entry.Item1, entry.Item3, true), Text(entry.Item2, 12) } });
        body.Children.Add(legend);
        View MakeGrid(bool narrow)
        {
            const double spotWidth = 160;
            const double gap = 4;
            var grid = new Grid { ColumnSpacing = gap, RowSpacing = 0 };
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(spotWidth)));
            for (int day = 0; day < 7; day++) grid.ColumnDefinitions.Add(new ColumnDefinition(narrow ? new GridLength(78) : GridLength.Star));
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var spotHeading = Text("SPOT", 12); spotHeading.Margin = new Thickness(8, 0); spotHeading.VerticalOptions = LayoutOptions.Center;
            grid.Add(spotHeading, 0, 0);
            for (int day = 0; day < 7; day++)
            {
                var heading = Text(((DayOfWeek)day).ToString()[..3] + (day == today ? "\nToday" : ""), 13);
                heading.HorizontalTextAlignment = TextAlignment.Center;
                heading.VerticalTextAlignment = TextAlignment.Center;
                heading.FontAttributes = FontAttributes.Bold;
                heading.HeightRequest = 44;
                if (day == today) heading.ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryBackground);
                grid.Add(day == today ? PrimaryTint(heading, 0.10, 0) : heading, day + 1, 0);
            }
            for (int row = 0; row < spots.Count; row++)
            {
                var spot = spots[row];
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var name = Text(Safe(spot.Name) + (_kindFilter == "All" ? " · " + spot.Kind : ""), 13);
                name.Margin = new Thickness(8, 5); name.VerticalOptions = LayoutOptions.Center;
                grid.Add(name, 0, row + 1);
                for (int day = 0; day < 7; day++)
                {
                    int selectedDay = day;
                    bool scheduled = (spot.Days & (1 << day)) != 0;
                    int allocated = scheduled ? AssignedOccurrences(spot, day) : 0;
                    int done = scheduled && _hasDoneHistory ? Enumerable.Range(1, spot.Times).Count(n => UsedOccurrence(spot, day, n)) : 0;
                    allocated = Math.Max(allocated, done);
                    int empty = scheduled ? spot.Times - allocated : 0;
                    int lost = _hasDoneHistory && day < today ? allocated - done : 0;
                    string state = !scheduled ? "–" : empty > 0 ? "+" : done == allocated && allocated > 0 ? "✓" : "·";
                    string kind = !scheduled ? "unscheduled" : lost > 0 ? "missed" : empty > 0 ? "unassigned" : state == "✓" ? "done" : "pending";
                    var cell = new Grid { MinimumHeightRequest = 48 };
                    var mark = WeekMark(state, kind); mark.InputTransparent = true;
                    cell.Children.Add(mark);
                    var select = Link("", () => { _selectedDay = selectedDay; Render(); return Task.CompletedTask; });
                    select.MinimumHeightRequest = 48; select.Padding = select.Margin = 0;
                    select.HorizontalOptions = select.VerticalOptions = LayoutOptions.Fill;
                    select.ThemeColor(VisualElement.BackgroundColorProperty, (ThemeKey?)null);
                    string hint = $"{Safe(spot.Name)}, {WeekStart.AddDays(day):ddd d MMM}: " +
                        (!scheduled ? "not scheduled" : $"{done} used, {allocated} assigned, {empty} unassigned, {lost} missed" + (!_hasDoneHistory ? "; done history unavailable" : ""));
                    ToolTipProperties.SetText(select, hint); SemanticProperties.SetDescription(select, hint);
                    cell.Children.Add(select);
                    grid.Add(day == today ? PrimaryTint(cell, 0.06, 0) : cell, day + 1, row + 1);
                }
            }
            if (!narrow) return grid;
            grid.WidthRequest = spotWidth + 7 * 78 + 7 * gap;
            return new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = grid };
        }
        body.Children.Add(Responsive(() => MakeGrid(false), () => MakeGrid(true), 720));        return Card(body);
    }

    private sealed record Suggestion(Choice Item, int Rank, int Requires, string Why);

    private List<Suggestion> SuggestedItems(InBetweenSpot spot)
    {
        var candidates = new List<Suggestion>();
        bool phone = (spot.Allows & 8) != 0;
        bool write = (spot.Allows & 32) != 0;
        foreach (var item in _choices.Where(c => c.Assignable))
        {
            if (phone && item.Kind == "Prompt")
                candidates.Add(new(item, spot.Kind == "Whilst" ? 4 : 0, 8, "Phone OK · prompt"));
            else if (item.Kind == "Task")
            {
                bool writing = System.Text.RegularExpressions.Regex.IsMatch(item.Label,
                    @"\b(write|writing|type|typing|journal|journaling)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                bool vocabulary = System.Text.RegularExpressions.Regex.IsMatch(item.Label,
                    @"\b(vocab\w*|words?|flashcards?|language)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (phone && vocabulary && (!writing || write))
                    candidates.Add(new(item, 1, 8 | (writing ? 32 : 0), "Phone OK · vocabulary"));
                else if (write) candidates.Add(new(item, phone ? 1 : 0, 32, "Can write · task"));
            }
            else if (item.Kind == "Audio" && (spot.Allows & (1 | 4)) != 0)
                candidates.Add(new(item, spot.Kind == "Whilst" ? -1 : phone ? 2 : 0, 4, (spot.Allows & 4) != 0 ? "Audio only · audio" : "Hands free · audio"));
        }
        var ordered = candidates.Where(c => FitWarning(spot, c.Requires).Length == 0)
            .OrderBy(c => c.Rank).ThenBy(c => c.Item.Label, StringComparer.OrdinalIgnoreCase).ToList();
        // Offer variety while keeping phone-friendly choices ahead of audio when phone use is allowed.
        var first = ordered.GroupBy(c => c.Item.Kind).Select(group => group.First()).Take(3).ToList();
        return first.Concat(ordered.Where(candidate => !first.Contains(candidate))).Take(3).OrderBy(c => c.Rank).ToList();
    }

    private View? Suggestions(List<InBetweenSpot> spots)
    {
        var unassigned = spots.DistinctBy(s => s.Id).Where(spot => Enumerable.Range(0, 7)
            .Any(day => (spot.Days & (1 << day)) != 0 && AssignedOccurrences(spot, day) < spot.Times)).ToList();
        if (unassigned.Count == 0) return null;
        var cards = new VerticalStackLayout { Spacing = 10 };
        foreach (var spot in unassigned)
        {
            var candidates = SuggestedItems(spot);
            var body = new VerticalStackLayout { Spacing = 5 };
            var title = PreviewText(Safe(spot.Name), 15); title.FontAttributes = FontAttributes.Bold;
            body.Children.Add(title);
            body.Children.Add(PreviewText(candidates.Count == 0 ? "Choose an item that fits this spot" :
                string.Join(" · ", candidates.Select(c => c.Why).Distinct()), 12));
            foreach (var suggestion in candidates)
            {
                var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
                row.Add(PreviewText(suggestion.Item.Label, 13), 0, 0);
                if (!IsReadOnly)
                    row.Add(Link("Assign", async () =>
                    {
                        int count = await _store.AssignSuggestedAsync(_username, spot.Id, suggestion.Item.Kind, suggestion.Item.Id, suggestion.Requires);
                        if (count == 0) await DisplayAlert("No empty occurrences", "Existing assignments were kept. Use Browse more to review weekdays and occurrences.", "OK");
                        await LoadAsync();
                    }), 1, 0);
                body.Children.Add(row);
            }
            if (candidates.Count == 0) body.Children.Add(Text("No suitable items available yet.", 12));
            if (!IsReadOnly)
            {
                string kind = candidates.FirstOrDefault()?.Item.Kind ?? ((spot.Allows & 8) != 0 ? "Prompt" :
                    (spot.Allows & (1 | 4)) != 0 ? "Audio" : (spot.Allows & 32) != 0 ? "Task" : "Text");
                int requires = candidates.FirstOrDefault()?.Requires ?? 0;
                body.Children.Add(Link("Browse more", () => EditAssignmentAsync(spot, null,
                    suggestedKind: kind, suggestedRequires: requires)));
            }
            var card = Card(body); card.Padding = 10; cards.Children.Add(card);
        }
        return new VerticalStackLayout { Spacing = 8, Children =
        {
            PageText("Suggestions for unassigned spots", 20),
            PageText("Assign fills empty occurrences across the spot's scheduled weekdays and keeps existing assignments. Browse more lets you choose the scope.", 12),
            new ScrollView { Content = cards, MaximumHeightRequest = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Always }
        } };
    }
    private View Timeline(List<InBetweenSpot> spots)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        foreach (var spot in spots)
        {
            var row = new Grid { ColumnDefinitions = { new(new GridLength(66)), new(new GridLength(15)), new(GridLength.Star) }, ColumnSpacing = 8 };
            row.Add(PageText(spot.MinuteOfDay.HasValue ? TimeSpan.FromMinutes(spot.MinuteOfDay.Value).ToString(@"hh\:mm") : "Anytime", 13), 0, 0);
            var line = new Grid();
            line.Children.Add(new BoxView { WidthRequest = 1 }.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator));
            line.Children.Add(new Border { WidthRequest = 9, HeightRequest = 9, VerticalOptions = LayoutOptions.Start, StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 } }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground));
            row.Add(line, 1, 0); row.Add(BreakdownRow(spot, _selectedDay, true), 2, 0); body.Children.Add(row);
        }
        if (spots.Count == 0) body.Children.Add(PageText("No spots scheduled for this day."));
        return body;
    }

    private View ByCapability(List<InBetweenSpot> spots)
    {
        var body = new VerticalStackLayout { Spacing = 12 };
        body.Children.Add(PageText("Spots can appear in several groups. Totals count each occurrence once.", 12));
        foreach (int capability in new[] { 2, 0, 3, 1, 4, 5, -1 })
        {
            var group = spots.Where(s => capability < 0 ? s.Allows == 0 : (s.Allows & (1 << capability)) != 0).ToList();
            if (group.Count == 0) continue;
            body.Children.Add(PageText(capability < 0 ? "No capability specified" : InBetweenSpotService.Capabilities[capability], 18));
            body.Children.Add(Responsive(() => BreakdownTable(group, false), () => BreakdownTable(group, true), 1000));
        }
        return body;
    }
    private static View Responsive(Func<View> wide, Func<View> narrow, double breakpoint, System.Action? detach = null)
    {
        var host = new ContentView { HorizontalOptions = LayoutOptions.Fill };
        bool? previous = null;
        bool updating = false;
        void Fit()
        {
            if (updating || host.Width <= 0) return;
            bool isWide = host.Width >= breakpoint;
            if (previous == isWide) return;
            updating = true;
            try { previous = isWide; host.Content = null; detach?.Invoke(); host.Content = isWide ? wide() : narrow(); }
            finally { updating = false; }
        }
        host.SizeChanged += (_, _) => Fit(); host.Loaded += (_, _) => Fit();
        return host;
    }

    // Compositing theme-bound layers keeps tints live without fixed color values.
    private static Border PrimaryTint(View? content, double strength, double radius = 3, bool outlined = false)
    {
        var layers = new Grid().ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
        layers.Children.Add(new BoxView { Opacity = strength, InputTransparent = true }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground));
        if (content != null) layers.Children.Add(content);
        return new Border { Content = layers, Padding = 0, StrokeThickness = outlined ? 1 : 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = radius } }
            .ThemeColor(Border.StrokeProperty, ThemeKey.Separator);
    }

    private static View Legend(string caption, bool unassigned)
    {
        View swatch = unassigned ? PrimaryTint(null, 0.24, 2, true) :
            new BoxView().ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground);
        swatch.WidthRequest = swatch.HeightRequest = 12;
        swatch.VerticalOptions = LayoutOptions.Center;
        return new HorizontalStackLayout { Spacing = 6, Children = { swatch, PageText(caption, 12) } };
    }

    private View DayTiles(List<InBetweenSpot> visible)
    {
        int today = (int)DateTime.Today.DayOfWeek;
        long[] available = Enumerable.Range(0, 7).Select(day => visible.Where(s => (s.Days & (1 << day)) != 0)
            .Sum(s => (long)s.Times * s.Minutes)).ToArray();
        long maximum = Math.Max(1, available.Max());
        var tiles = new Grid { ColumnSpacing = 8 };
        for (int day = 0; day < 7; day++)
        {
            int choice = day;
            tiles.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            long assigned = visible.Where(s => (s.Days & (1 << day)) != 0).Sum(s => (long)s.Minutes * AssignedOccurrences(s, day));
            var content = new VerticalStackLayout { Spacing = 10, Padding = 8 };
            var name = Text(((DayOfWeek)day).ToString() + (day == today ? " · Today" : ""), 13);
            name.HeightRequest = 36;
            name.VerticalTextAlignment = TextAlignment.Center;
            name.HorizontalTextAlignment = TextAlignment.Center;
            content.Children.Add(name);
            var bar = new Grid { HeightRequest = 110, WidthRequest = 32, HorizontalOptions = LayoutOptions.Center };
            double height = 100.0 * available[day] / maximum;
            var capacity = PrimaryTint(null, 0.24, 2, true);
            capacity.WidthRequest = 28;
            capacity.HeightRequest = available[day] == 0 ? 2 : height;
            capacity.VerticalOptions = LayoutOptions.End;
            bar.Children.Add(capacity);
            if (assigned > 0) bar.Children.Add(new BoxView { WidthRequest = 28,
                HeightRequest = 100.0 * assigned / maximum, VerticalOptions = LayoutOptions.End }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground));
            // A card-colored plotting surface keeps the solid primary visible on today's primary tile.
            content.Children.Add(new Border { Content = bar, Padding = 4, StrokeThickness = 0,
                HorizontalOptions = LayoutOptions.Center,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 } }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));
            var amount = Text($"{assigned:N0} / {available[day]:N0} min", 12);
            amount.HorizontalTextAlignment = TextAlignment.Center;
            content.Children.Add(amount);
            if (day == today)
            {
                name.ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText);
                amount.ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText);
            }
            var tile = new Border { Content = content, StrokeThickness = day == _selectedDay ? 2 : 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 } }
                .ThemeColor(Border.StrokeProperty, ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(VisualElement.BackgroundColorProperty, day == today ? ThemeKey.ButtonPrimaryBackground : ThemeKey.CardBackground);
            var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => { _selectedDay = choice; Render(); };
            tile.GestureRecognizers.Add(tap);
            SemanticProperties.SetDescription(tile, $"{(DayOfWeek)day}: {assigned} of {available[day]} minutes assigned. Select day.");
            tiles.Add(tile, day, 0);
        }
        var viewport = new Grid();
        var scroll = new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never };
        bool? wide = null; bool pending = false; bool fitting = false; int revision = 0;
        void Position()
        {
            if (wide != false || !pending || scroll.Width <= 0 || tiles.Width < tiles.WidthRequest - 1) return;
            pending = false; int version = revision;
            scroll.Dispatcher.Dispatch(async () => { if (wide == false && revision == version)
                await scroll.ScrollToAsync(_selectedDay * 112, 0, false); });
        }
        void Fit()
        {
            if (fitting || viewport.Width <= 0) return;
            bool next = viewport.Width >= 720;
            if (wide != next)
            {
                fitting = true;
                try
                {
                    wide = next; revision++; pending = !next;
                    scroll.Content = null; viewport.Children.Clear();
                    foreach (var column in tiles.ColumnDefinitions) column.Width = next ? GridLength.Star : new GridLength(104);
                    tiles.WidthRequest = next ? -1 : 104 * 7 + 48;
                    if (next) viewport.Children.Add(tiles); else { scroll.Content = tiles; viewport.Children.Add(scroll); }
                }
                finally { fitting = false; }
            }
            Position();
        }
        viewport.SizeChanged += (_, _) => Fit(); viewport.Loaded += (_, _) => Fit();
        tiles.SizeChanged += (_, _) => Position(); scroll.SizeChanged += (_, _) => Position();
        return Card(viewport);
    }

    private View SummaryStrip(List<InBetweenSpot> visible)
    {
        long total = 0, assigned = 0;
        foreach (var spot in visible)
            for (int day = 0; day < 7; day++) if ((spot.Days & (1 << day)) != 0)
            { total += (long)spot.Times * spot.Minutes; assigned += (long)spot.Minutes * AssignedOccurrences(spot, day); }
        double ratio = total == 0 ? 0 : (double)assigned / total;
        View Metrics()
        {
            var metrics = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 16 };
            string[] names = ["Weekly capacity", "Assigned", "Unassigned"];
            long[] values = [total, assigned, total - assigned];
            for (int index = 0; index < 3; index++)
            {
                var value = Text($"{values[index]:N0} min", 21); value.FontAttributes = FontAttributes.Bold;
                if (index == 1) value.ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryBackground);
                metrics.Add(new VerticalStackLayout { Spacing = 5, Children = { Text(names[index], 12), value } }, index, 0);
            }
            return new VerticalStackLayout { Spacing = 10, Children = { metrics,
                new ProgressBar { Progress = ratio, HeightRequest = 6 }.ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.ButtonPrimaryBackground)
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface), Text($"{ratio:P0} assigned", 12) } };
        }
        View Needs()
        {
            var box = new VerticalStackLayout { Spacing = 8, Children = { Text("Needs an assignment", 14) } };
            var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            foreach (var spot in visible.Where(s => Enumerable.Range(0, 7).Any(day => (s.Days & (1 << day)) != 0 && AssignedOccurrences(s, day) < s.Times)))
                chips.Children.Add(Chip(Safe(spot.Name) + " +", () => IsReadOnly
                    ? ShowSpotDayAsync(spot, FirstDay(spot.Days)) : EditAssignmentAsync(spot, null)));
            box.Children.Add(chips.Children.Count > 0 ? chips : Text(visible.Count == 0 ? "No spots yet" : "All spots have an assignment.", 12));
            return box;
        }
        return Card(Responsive(() =>
        {
            var grid = new Grid { ColumnDefinitions = { new(new GridLength(2, GridUnitType.Star)), new(GridLength.Star) }, ColumnSpacing = 28 };
            grid.Add(Metrics(), 0, 0); grid.Add(Needs(), 1, 0); return grid;
        }, () => new VerticalStackLayout { Spacing = 18, Children = { Metrics(), Needs() } }, 800));
    }

    private static Grid TableGrid() => new Grid { ColumnSpacing = 14, Padding = new Thickness(14, 14),
        ColumnDefinitions = { new(new GridLength(2.1, GridUnitType.Star)), new(new GridLength(0.9, GridUnitType.Star)),
            new(new GridLength(1.3, GridUnitType.Star)), new(new GridLength(1.5, GridUnitType.Star)),
            new(new GridLength(2.2, GridUnitType.Star)), new(new GridLength(1.2, GridUnitType.Star)), new(new GridLength(0.5, GridUnitType.Star)) } };

    private View BreakdownTable(List<InBetweenSpot> spots, bool narrow)
    {
        var list = new VerticalStackLayout { Spacing = narrow ? 12 : 0 };
        if (!narrow)
        {
            var header = TableGrid();
            string[] titles = ["SPOT", "TIME", "DAILY MINUTES", "CAPABILITY", "ASSIGNMENT", "ACTION", "EDIT"];
            for (int index = 0; index < titles.Length; index++) header.Add(Text(titles[index], 11), index, 0);
            list.Children.Add(header);
        }
        foreach (var spot in spots) list.Children.Add(BreakdownRow(spot, _selectedDay, narrow));
        if (spots.Count == 0) list.Children.Add(Text("No spots scheduled for this day."));
        if (narrow) return list;
        return Card(list);
    }

    private View BreakdownRow(InBetweenSpot spot, int day, bool narrow)
    {
        var container = new VerticalStackLayout { Spacing = 0 };
        var spotCell = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 12, VerticalOptions = LayoutOptions.Center };
        string imagePath = Path.IsPathRooted(spot.ImagePath) ? spot.ImagePath : Path.Combine(FileSystem.AppDataDirectory, spot.ImagePath);
        View visual = spot.ImagePath.Length > 0 && File.Exists(imagePath)
            ? new Image { Source = imagePath, WidthRequest = 32, HeightRequest = 32, Aspect = Aspect.AspectFit }
            : Text(spot.Icon.Length > 0 ? Safe(spot.Icon) : "◷", 25);
        visual.HorizontalOptions = visual.VerticalOptions = LayoutOptions.Center;
        spotCell.Add(new Border { Content = visual, Padding = 8, WidthRequest = 52, HeightRequest = 52, StrokeThickness = 0, VerticalOptions = LayoutOptions.Center,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 } }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface), 0, 0);
        var spotName = Text(Safe(spot.Name) + (_kindFilter == "All" ? " · " + spot.Kind : ""), 15); spotName.FontAttributes = FontAttributes.Bold;
        spotCell.Add(new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children = { spotName, Text(ShortDays(spot.Days), 12) } }, 1, 0);
        string time = spot.MinuteOfDay.HasValue ? TimeSpan.FromMinutes(spot.MinuteOfDay.Value).ToString(@"hh\:mm") : "Anytime";
        var timeCell = Text(time, 13);
        var minutes = Text(spot.Times > 1 ? $"{spot.Times} × {spot.Minutes} = {spot.Times * spot.Minutes} min" : $"{spot.Minutes} min", 13);
        var capability = CapabilityChips(spot.Allows);
        var items = DayAssignments(spot, 1 << day).ToList();
        var assignment = new VerticalStackLayout { Spacing = 5 };
        foreach (var item in items.Take(2)) assignment.Children.Add(CompactAssignment(item));
        if (items.Count == 0) assignment.Children.Add(Text("Unassigned", 13).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        if (items.Count > 2) assignment.Children.Add(Text($"+{items.Count - 2} more · expand row", 11));
        if (items.Any(i => i.OccurrenceNumber.HasValue)) assignment.Children.Add(Text($"{AssignedOccurrences(spot, day)} of {spot.Times} assigned", 11));
        var actions = new VerticalStackLayout { Spacing = 3 };
        if (!IsReadOnly && day == (int)DateTime.Today.DayOfWeek)
        {
            if (PendingCompletions(spot, day).Count > 0) actions.Children.Add(Chip("✓ Done", () => CompleteNextAsync(spot, day), true));
            if (AssignedOccurrences(spot, day) < spot.Times) actions.Children.Add(Chip("+ Assign", () => EditAssignmentAsync(spot, null, day)));
            if (actions.Children.Count == 0 && items.Any(CanComplete)) actions.Children.Add(Text("✓ Done", 12));
        }
        var edit = Link("✎", () => ShowSpotDayAsync(spot, day));
        edit.WidthRequest = edit.HeightRequest = 40;
        edit.MinimumWidthRequest = edit.MinimumHeightRequest = 32;
        edit.FontSize = 22; edit.Padding = 0; edit.VerticalOptions = LayoutOptions.Center;
        SemanticProperties.SetDescription(edit, IsReadOnly ? "View spot" : "Edit spot");
        if (narrow)
        {
            var top = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 8 };
            top.Add(spotCell, 0, 0);
            top.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { timeCell, minutes } }, 1, 0); top.Add(edit, 2, 0);
            var bottom = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10, Margin = new Thickness(0, 10, 0, 0) };
            bottom.Add(new VerticalStackLayout { Spacing = 7, Children = { capability, assignment } }, 0, 0);
            actions.VerticalOptions = LayoutOptions.Center;
            bottom.Add(actions, 1, 0); container.Children.Add(top); container.Children.Add(bottom);
        }
        else
        {
            var row = TableGrid();
            View[] cells = [spotCell, timeCell, minutes, capability, assignment, actions, edit];
            for (int index = 0; index < cells.Length; index++)
            { cells[index].VerticalOptions = LayoutOptions.Center; row.Add(cells[index], index, 0); }
            container.Children.Add(row);
        }
        var details = new VerticalStackLayout { Spacing = 10, Padding = 12, IsVisible = false };
        container.Children.Add(details);
        bool built = false;
        void Toggle()
        {
            if (!built)
            {
                built = true;
                for (int number = 1; number <= spot.Times; number++)
                {
                    int occurrence = number;
                    var slot = new VerticalStackLayout { Spacing = 4, Children = { Text($"Occurrence {number} · {spot.Minutes} min", 13) } };
                    var slotItems = OccurrenceAssignments(spot, day, number);
                    foreach (var item in slotItems) slot.Children.Add(AssignmentView(spot, item, day, false, occurrence: number));
                    if (slotItems.Count == 0) slot.Children.Add(Text("Unassigned", 12));
                    if (!IsReadOnly && slotItems.All(i => i.Kind != "Designation"))
                        slot.Children.Add(Link("+ Assign here", () => EditAssignmentAsync(spot, null, day, occurrence)));
                    details.Children.Add(slot);
                }
                details.Children.Add(Link(IsReadOnly ? "Spot details" : "Edit spot / assignments", () => ShowSpotDayAsync(spot, day)));
            }
            details.IsVisible = !details.IsVisible;
            if (details.IsVisible) _expanded.Add((spot.Id, day)); else _expanded.Remove((spot.Id, day));
        }
        foreach (var view in new View[] { spotCell, timeCell, minutes })
        {
            var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => Toggle(); view.GestureRecognizers.Add(tap);
        }
        if (_expanded.Contains((spot.Id, day))) Toggle();
        if (narrow) return Card(container);
        container.Children.Add(new BoxView { HeightRequest = 1 }.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator));
        return container;
    }

    private static string ShortDays(int mask)
    {
        if (mask == 127) return "Every day";
        var ranges = new List<string>();
        for (int day = 0; day < 7; day++) if ((mask & (1 << day)) != 0)
        {
            int first = day;
            while (day < 6 && (mask & (1 << (day + 1))) != 0) day++;
            string start = ((DayOfWeek)first).ToString()[..3];
            ranges.Add(first == day ? start : start + " – " + ((DayOfWeek)day).ToString()[..3]);
        }
        return string.Join(", ", ranges);
    }

    private Task ShowManageAsync()
    {
        var list = new VerticalStackLayout { Spacing = 12 };
        _managers.Add(list); RenderManager(list);
        ViewportPopupHandle? popup = null;
        var close = Link("Close", () => { popup?.Close(); _managers.Remove(list); return Task.CompletedTask; });
        popup = ViewportPopup.Show(this, list, close, Text(IsReadOnly ? "View spots" : "Edit spots", 22), 800, 800);
        return Task.CompletedTask;
    }

    private void RenderManager(VerticalStackLayout list)
    {
        list.Children.Clear();
        foreach (var spot in VisibleSpots().OrderBy(s => s.Name)) list.Children.Add(ManagementCard(spot));
        if (list.Children.Count == 0) list.Children.Add(Text("No spots yet"));
    }

    private View PageActivityName(Activity activity, bool compact = false)
    {
        if (!activity.IsImageOnly) return ActivityNameView.Create(this, activity, fontSize: compact ? 12 : 14, wrapName: true);
        var host = new ContentView();
        void Refresh(object? sender, EventArgs args) => host.Content = _revealPrivate
            ? Text(activity.Name, compact ? 12 : 14)
            : ActivityNameView.Create(this, activity, fontSize: compact ? 12 : 14, imageSize: compact ? 24 : 40, compactImageOnly: true);
        Refresh(null, EventArgs.Empty);
        host.Loaded += (_, _) => { PrivateRevealChanged -= Refresh; PrivateRevealChanged += Refresh; Refresh(null, EventArgs.Empty); };
        host.Unloaded += (_, _) => PrivateRevealChanged -= Refresh;
        return host;
    }
    private IEnumerable<InBetweenAssignment> DayAssignments(InBetweenSpot spot, int day)
    {
        int weekday = Enumerable.Range(0, 7).First(i => (day & (1 << i)) != 0);
        string date = DayKey(WeekStart.AddDays(weekday));
        var designation = _designations.FirstOrDefault(d => InBetweenSpotService.Applies(d, date) && Covers(d, spot));
        if (designation != null && !_exceptions.Any(e => e.DesignationId == designation.Id && e.SpotId == spot.Id))
            return [new InBetweenAssignment { Id = -designation.Id, Username = _username, SpotId = spot.Id,
                Kind = "Designation", Text = designation.Text, Days = spot.Days }];
        return _assignments.Where(a => a.SpotId == spot.Id && (a.Days & spot.Days & day) != 0 &&
            (!a.OccurrenceNumber.HasValue || a.OccurrenceNumber is > 0 && a.OccurrenceNumber <= spot.Times));
    }

    private static int FirstDay(int days) => Enumerable.Range(0, 7).FirstOrDefault(day => (days & (1 << day)) != 0);

    private List<InBetweenAssignment> OccurrenceAssignments(InBetweenSpot spot, int day, int occurrence) =>
        DayAssignments(spot, 1 << day).Where(a => InBetweenSpotService.AppliesToOccurrence(a, occurrence)).ToList();

    private int AssignedOccurrences(InBetweenSpot spot, int day) => Enumerable.Range(1, spot.Times)
        .Count(number => OccurrenceAssignments(spot, day, number).Any(Visible));

    private View SpotHeading(InBetweenSpot spot, bool compact = false)
    {
        var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10 };
        string imagePath = Path.IsPathRooted(spot.ImagePath) ? spot.ImagePath : Path.Combine(FileSystem.AppDataDirectory, spot.ImagePath);
        if (!string.IsNullOrWhiteSpace(spot.ImagePath) && File.Exists(imagePath))
            row.Add(new Image { Source = imagePath, WidthRequest = 44, HeightRequest = 44, Aspect = Aspect.AspectFit }, 0, 0);
        else if (!string.IsNullOrWhiteSpace(spot.Icon)) row.Add(Text(Safe(spot.Icon), 24), 0, 0);
        var name = Text(Safe(spot.Name) + (_kindFilter == "All" ? " · " + spot.Kind : ""), compact ? 16 : 18);
        name.FontAttributes = FontAttributes.Bold;
        row.Add(name, 1, 0);
        return row;
    }

    private View CompactAssignment(InBetweenAssignment item)
    {
        if (item.Kind == "Designation") return DesignationAssignmentView(item, true);
        var choice = Find(item);
        if (choice?.Activity is { } activity)
        {
            var view = PageActivityName(activity, true);
            if (view is Label label)
            { label.MaxLines = 1; label.LineBreakMode = LineBreakMode.TailTruncation; ToolTipProperties.SetText(label, ActivityNameView.Text(activity)); }
            return view;
        }
        return PreviewText(item.Kind == "Text" ? Safe(item.Text) : choice?.Label ?? "🔒 Hidden or unavailable", 12);
    }

    private static Label PreviewText(string value, double size)
    {
        var label = Text(value, size);
        label.MaxLines = 1; label.LineBreakMode = LineBreakMode.TailTruncation;
        ToolTipProperties.SetText(label, value);
        return label;
    }

    private View CapabilityIcons(int mask, bool compact = false)
    {
        string[] icons = ["✋", "👁", "🎧", "📱", "🗣", "✍"];
        var row = new HorizontalStackLayout { Spacing = compact ? 3 : 8, VerticalOptions = LayoutOptions.Center };
        for (int index = 0; index < icons.Length; index++)
            if ((mask & (1 << index)) != 0)
            {
                string description = InBetweenSpotService.Capabilities[index];
                var label = Text(icons[index], compact ? 12 : 17);
                ToolTipProperties.SetText(label, description);
                SemanticProperties.SetDescription(label, description);
#if ANDROID
                label.Behaviors.Add(new TouchBehavior { LongPressDuration = 500,
                    LongPressCommand = new Command(() => Android.Widget.Toast.MakeText(
                        Android.App.Application.Context, description, Android.Widget.ToastLength.Short)?.Show()) });
#endif
                row.Children.Add(label);
            }
        if (mask == 0 && !compact) row.Children.Add(Text("No capabilities specified", 12));
        return row;
    }

    private static View CapabilityChips(int mask)
    {
        string[] icons = ["✋", "👁", "🎧", "📱", "🗣", "✍"];
        string[] labels = ["Hands free", "Eyes free", "Audio only", "Phone OK", "Talk", "Write"];
        int count = Enumerable.Range(0, icons.Length).Count(index => (mask & (1 << index)) != 0);
        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        for (int index = 0; index < icons.Length; index++)
            if ((mask & (1 << index)) != 0)
            {
                string description = InBetweenSpotService.Capabilities[index];
                var caption = Text(icons[index] + (count <= 2 ? " " + labels[index] : ""), count <= 2 ? 11 : 14);
                var chip = new Border { Content = caption, Padding = new Thickness(5, 3), Margin = new Thickness(0, 0, 4, 4),
                    StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 7 } }
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface);
                ToolTipProperties.SetText(chip, description);
                SemanticProperties.SetDescription(chip, description);
#if ANDROID
                chip.Behaviors.Add(new TouchBehavior { LongPressDuration = 500,
                    LongPressCommand = new Command(() => Android.Widget.Toast.MakeText(
                        Android.App.Application.Context, description, Android.Widget.ToastLength.Short)?.Show()) });
#endif
                chips.Children.Add(chip);
            }
        if (count == 0) chips.Children.Add(Text("—", 12));
        return chips;
    }

    private bool CanComplete(InBetweenAssignment item) => item.Kind is "Text" or "Designation" || Find(item) is { } choice &&
        (choice.Kind != "Activity" || choice.Activity is { IsActive: true, IsPossible: false });

    private List<(InBetweenAssignment Item, int Occurrence, Activity? Target)> PendingCompletions(InBetweenSpot spot, int day)
    {
        var pending = new List<(InBetweenAssignment, int, Activity?)>();
        if (day != (int)DateTime.Today.DayOfWeek) return pending;
        for (int number = 1; number <= spot.Times; number++)
            foreach (var item in OccurrenceAssignments(spot, day, number))
                if (!SlotDone(spot.Id, item.Id, number) && CanComplete(item))
                    pending.Add((item, number, item.Kind == "Activity" ? Find(item)?.Activity : null));
        return pending;
    }

    private async Task CompleteNextAsync(InBetweenSpot spot, int day)
    {
        var next = PendingCompletions(spot, day).GroupBy(p => p.Item.Id).Select(group => group.First()).ToList();
        if (next.Count == 0) return;
        if (next.Count == 1) { var item = next[0]; await CompleteOccurrenceAsync(spot, item.Item, day, item.Occurrence, item.Target); return; }
        var body = new VerticalStackLayout { Spacing = 6 };
        ViewportPopupHandle? popup = null;
        foreach (var item in next)
        {
            body.Children.Add(CompactAssignment(item.Item));
            body.Children.Add(Link($"Done{(item.Target == null ? "" : " +XP")} · occurrence {item.Occurrence}", async () =>
            { popup?.Close(); await CompleteOccurrenceAsync(spot, item.Item, day, item.Occurrence, item.Target); }));
        }
        popup = ViewportPopup.Show(this, body, Link("Cancel", () => { popup?.Close(); return Task.CompletedTask; }), Text("Complete one assignment"), 480, 600);
    }

    private async Task CompleteOccurrenceAsync(InBetweenSpot spot, InBetweenAssignment item, int day, int occurrence, Activity? target)
    {
        if (IsReadOnly || day != (int)DateTime.Today.DayOfWeek) return;
        if (!await DisplayAlert("Complete occurrence", $"Record occurrence {occurrence} as done?" +
            (target == null ? " This records spot use; the linked item stays unchanged." : " The activity's normal EXP rules apply."), "Complete", "Cancel")) return;
        var completion = new InBetweenCompletion { Username = _username, SpotId = spot.Id,
            AssignmentId = item.Id, OccurrenceNumber = occurrence, Day = DayKey(DateTime.Today) };
        if (target == null)
        {
            bool recorded = await _store.RecordDoneAsync(completion);
            await DisplayAlert("Occurrence recorded", recorded ? "✓ Done" : "Already done for this occurrence today.", "OK");
            await LoadAsync();
            return;
        }
        var result = await ExpAwarder.Current.AwardAsync(_username, target, gameId: target.Game, loggedAt: DateTime.Now,
            markAward: connection => InBetweenSpotService.MarkCompletion(connection, completion),
            spotTarget: new SpotAwardTarget(spot.Id, item.Id, occurrence, completion.Day));
        await DisplayAlert(result.Succeeded ? "Occurrence recorded" : "Completion failed",
            result.AlreadyAwarded ? "This assignment was already completed for this occurrence today." :
            result.Succeeded ? $"{result.ExpAwarded:+#;-#;0} EXP" + (result.CapBlock != null ? " · level cap applied" : "") : "The award could not be applied.", "OK");
        await LoadAsync();
    }

    private static Button Link(string title, Func<Task> action)
    {
        var button = Action(title, action);
        button.FontSize = 12; button.MinimumHeightRequest = 32; button.MinimumWidthRequest = 0;
        button.Padding = new Thickness(2); button.Margin = 0; button.CornerRadius = 0;
        return button.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
    }

    private static View Chip(string title, Func<Task> action, bool primary = false)
    {
        var button = Link(title, action);
        button.CornerRadius = 14; button.Padding = new Thickness(10, 4);
        button.VerticalOptions = LayoutOptions.Center;
        if (primary)
        {
            button.ThemeColor(VisualElement.BackgroundColorProperty, (ThemeKey?)null)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryBackground);
            var tint = PrimaryTint(button, 0.12, 14);
            tint.Margin = new Thickness(0, 0, 5, 5);
            return tint;
        }
        button.Margin = new Thickness(0, 0, 5, 5);
        button.BorderWidth = 1;
        return button.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground)
            .ThemeColor(Button.BorderColorProperty, ThemeKey.WarningText)
            .ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
    }
    private View AssignmentView(InBetweenSpot spot, InBetweenAssignment item, int day, bool manage,
        System.Action? refresh = null, int? occurrence = null)
    {
        var choice = Find(item);
        var row = new VerticalStackLayout { Spacing = 5 };
        if (item.Kind == "Designation") row.Children.Add(DesignationAssignmentView(item, false));
        else if (choice?.Activity is { } activity) row.Children.Add(PageActivityName(activity));
        else row.Children.Add(Text(item.Kind == "Text" ? Safe(item.Text) : choice?.Label ?? "🔒 Assignment hidden or unavailable", 14));
        if (manage && item.Kind != "Designation") row.Children.Add(Text($"{item.Kind} · {DayNames(item.Days & spot.Days)} · " +
            (item.OccurrenceNumber.HasValue ? $"occurrence {item.OccurrenceNumber}" : "all occurrences"), 12));
        string warning = FitWarning(spot, item.Requires);
        if (warning.Length > 0) row.Children.Add(Text("⚠ " + warning, 12));
        if (!IsReadOnly)
        {
            var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            if (manage && item.Kind != "Designation")
            {
                actions.Children.Add(Action("Edit assignment", async () =>
                { await EditAssignmentAsync(spot, item, day); refresh?.Invoke(); }));
                actions.Children.Add(Action("Remove", async () =>
                {
                    if (await DisplayAlert("Remove assignment", "Remove this assignment from the spot?", "Remove", "Cancel"))
                    { await _store.DeleteAsync(item); await LoadAsync(); refresh?.Invoke(); }
                }));
            }
            if (day == (int)DateTime.Today.DayOfWeek && CanComplete(item))
            {
                Activity? target = item.Kind == "Activity" ? choice?.Activity : null;
                int? number = occurrence ?? Enumerable.Range(1, spot.Times)
                    .Where(n => InBetweenSpotService.AppliesToOccurrence(item, n) && !SlotDone(spot.Id, item.Id, n))
                    .Select(n => (int?)n).FirstOrDefault();
                if (!number.HasValue || SlotDone(spot.Id, item.Id, number.Value))
                    actions.Children.Add(Text("✓ Done today", 12));
                else actions.Children.Add(Link("Done", () => CompleteOccurrenceAsync(spot, item, day, number.Value, target)));
            }
            row.Children.Add(actions);
        }
        return row;
    }

    private View ManagementCard(InBetweenSpot spot)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(SpotHeading(spot));
        body.Children.Add(LinkedActivitiesView(spot));
        body.Children.Add(Text($"{DayNames(spot.Days)} · {spot.Times} × {spot.Minutes} min"));
        body.Children.Add(CapabilityIcons(spot.Allows));
        if (spot.Notes.Length > 0) body.Children.Add(Text(Safe(spot.Notes)));
        if (ActiveDesignations.FirstOrDefault(d => Covers(d, spot)) is { } current && !_exceptions.Any(e => e.DesignationId == current.Id && e.SpotId == spot.Id))
            body.Children.Add(Text("Per-spot assignments paused for this designation.", 12));
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        actions.Children.Add(Action(IsReadOnly ? "View details" : "Edit", () => IsReadOnly
            ? ShowSpotDayAsync(spot, FirstDay(spot.Days)) : EditSpotAsync(spot)));
        if (!IsReadOnly)
        {
            actions.Children.Add(Action("Assign", () => EditAssignmentAsync(spot, null)));
            actions.Children.Add(Action("Delete", async () =>
            {
                if (await DisplayAlert("Delete spot", "Delete this spot and its assignments?", "Delete", "Cancel"))
                { await _store.DeleteAsync(spot); await LoadAsync(); }
            }));
        }
        actions.Children.Add(Action("Applications / history", () => SpotApplicationHistoryAsync(spot)));
        body.Children.Add(actions);
        return Card(body);
    }

    private async Task ShowSpotDayAsync(InBetweenSpot spot, int day)
    {
        if (!IsReadOnly) { await EditSpotAsync(spot, day); return; }
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(SpotHeading(spot));
        body.Children.Add(LinkedActivitiesView(spot));
        body.Children.Add(Text($"{(DayOfWeek)day} · {spot.Times} × {spot.Minutes} min"));
        body.Children.Add(Text(CapabilityNames(spot.Allows)));
        body.Children.Add(Text(Safe(spot.Notes)));
        foreach (var item in DayAssignments(spot, 1 << day)) body.Children.Add(AssignmentView(spot, item, day, false));
        ViewportPopupHandle? popup = null;
        var close = Action("Close", () => { popup?.Close(); return Task.CompletedTask; });
        popup = ViewportPopup.Show(this, body, close, Text("Spot details", 20), 680, 760);
    }
    private async Task EditSpotAsync(InBetweenSpot? existing, int? day = null)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        if (day.HasValue) body.Children.Add(Text($"{(DayOfWeek)day.Value} · recurring spot settings apply to all scheduled days."));
        var kind = Picker(body, "Kind", ["In-between", "Whilst"], existing?.Kind == "Whilst" ? 1 : 0);
        body.Children.Add(Text(KindHints, 12));
        var name = Field(body, "Name", existing?.Name ?? "");
        var icon = Field(body, "Icon (optional emoji)", existing?.Icon ?? "");
        string imagePath = existing?.ImagePath ?? "";
        var imageStatus = Text(imagePath.Length == 0 ? "No image" : "Image selected");
        body.Children.Add(imageStatus);
        body.Children.Add(Action("Browse image", async () =>
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { FileTypes = FilePickerFileType.Images });
            if (file == null) return;
            string folder = Path.Combine(FileSystem.AppDataDirectory, "InBetweenSpots");
            Directory.CreateDirectory(folder);
            string destination = Path.Combine(folder, Guid.NewGuid().ToString("N") + Path.GetExtension(file.FileName));
            await using (var input = await file.OpenReadAsync())
            await using (var output = File.Create(destination)) await input.CopyToAsync(output);
            imagePath = "InBetweenSpots/" + Path.GetFileName(destination); imageStatus.Text = "Image selected";
        }));
        body.Children.Add(Action("Remove image", () => { imagePath = ""; imageStatus.Text = "No image"; return Task.CompletedTask; }));
        var days = Checklist(body, "Occurrence days", Enum.GetNames<DayOfWeek>(), existing?.Days ?? 127, true);
        var times = Field(body, "Times per occurrence day (1–100)", (existing?.Times ?? 1).ToString());
        var minutes = Field(body, "Productive minutes each time (1–1440)", (existing?.Minutes ?? 5).ToString());
        var useTime = new CheckBox { IsChecked = existing?.MinuteOfDay.HasValue == true };
        body.Children.Add(new HorizontalStackLayout { Children = { useTime, Text("Approximate time of day") } });
        var time = new TimePicker { Time = TimeSpan.FromMinutes(existing?.MinuteOfDay ?? 480) }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(TimePicker.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(time);
        var allows = Checklist(body, "What this spot allows", InBetweenSpotService.Capabilities, existing?.Allows ?? 0);
        var notes = Field(body, "Notes", existing?.Notes ?? "");
        var visibility = Picker(body, "Visibility", ["Private", "Public", "Both"], existing?.Visibility ?? 0);
        var linkedIds = _activityLinks.Where(l => l.SpotId == existing?.Id).Select(l => l.ActivityId).ToHashSet();
        body.Children.Add(LinkedActivitiesEditor(linkedIds));
        if (existing != null) body.Children.Add(Action("Applications / history", () => SpotApplicationHistoryAsync(existing)));
        if (existing != null)
        {
            if (ActiveDesignations.FirstOrDefault(d => Covers(d, existing)) is { } current && !_exceptions.Any(e => e.DesignationId == current.Id && e.SpotId == existing.Id))
                body.Children.Add(Text("These per-spot assignments are paused while the single designation is active.", 13));
            body.Children.Add(Text("Assignments for " + (day.HasValue ? ((DayOfWeek)day.Value).ToString() : "all days"), 18));
            body.Children.Add(Text("Assignments save independently of the recurring spot settings.", 12));
            var assignmentHost = new VerticalStackLayout { Spacing = 10 };
            void RefreshAssignments()
            {
                assignmentHost.Children.Clear();
                var items = _assignments.Where(a => a.SpotId == existing.Id &&
                    (a.Days & existing.Days & (day.HasValue ? 1 << day.Value : 127)) != 0).ToList();
                foreach (var item in items) assignmentHost.Children.Add(AssignmentView(existing, item, day ?? -1, true, RefreshAssignments));
                if (items.Count == 0) assignmentHost.Children.Add(Text("Unassigned"));
            }
            RefreshAssignments();
            body.Children.Add(assignmentHost);
            body.Children.Add(Action("Assign something", async () =>
            { await EditAssignmentAsync(existing, null, day); RefreshAssignments(); }));
        }
        await EditorPopupAsync(body, existing == null ? "Add spot" : "Edit spot", async () =>
        {
            if (!int.TryParse(times.Text, out int count) || !int.TryParse(minutes.Text, out int duration))
                throw new InvalidOperationException("Times and minutes must be whole numbers.");
            await _store.SaveAsync(new InBetweenSpot { Id = existing?.Id ?? 0, Username = _username,
                Kind = kind.SelectedIndex == 1 ? "Whilst" : "In-between", Name = name.Text?.Trim() ?? "", Icon = icon.Text?.Trim() ?? "", ImagePath = imagePath,
                Days = days(), Times = count, Minutes = duration,
                MinuteOfDay = useTime.IsChecked ? (int)time.Time.TotalMinutes : null,
                Allows = allows(), Notes = notes.Text ?? "", Visibility = visibility.SelectedIndex }, _hasActivityLinks ? linkedIds : null);
        });
    }

    private async Task EditAssignmentAsync(InBetweenSpot spot, InBetweenAssignment? existing, int? day = null, int? occurrence = null,
        string? suggestedKind = null, string? suggestedFilter = null, int suggestedRequires = 0)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        string[] kinds = ["Activity", "Task", "Habit", "Audio", "Prompt", "Text"];
        var type = Picker(body, "Assignment type", kinds, Math.Max(0, Array.IndexOf(kinds, existing?.Kind ?? suggestedKind ?? "Activity")));
        var filter = Field(body, "Search (activities with hidden names use IDs)", suggestedFilter ?? "");
        var list = new VerticalStackLayout { Spacing = 6 };
        body.Children.Add(list);
        Choice? selected = existing == null ? null : Find(existing);
        var selection = new ContentView(); body.Children.Add(selection);
        void ShowSelection()
        {
            selection.Content = selected?.Activity is { } activity ? PageActivityName(activity)
                : Text(selected?.Label ?? "Choose an item below (or free text)");
        }
        void Search()
        {
            list.Children.Clear();
            string kind = kinds[type.SelectedIndex];
            string search = filter.Text?.Trim() ?? "";
            var matches = _choices.Where(c => c.Assignable && c.Kind == kind &&
                (c.Label.Contains(search, StringComparison.OrdinalIgnoreCase) || c.Id.ToString() == search)).ToList();
            foreach (var candidate in matches.Take(60))
            {
                var row = new VerticalStackLayout();
                if (candidate.Activity is { } activity) row.Children.Add(PageActivityName(activity));
                else row.Children.Add(Text(candidate.Label));
                row.Children.Add(Action($"Choose {candidate.Kind} #{candidate.Id}", () =>
                { selected = candidate; ShowSelection(); return Task.CompletedTask; }));
                list.Children.Add(row);
            }
            if (matches.Count > 60) list.Children.Add(Text("Showing 60 results. Type to narrow the list."));
            if (matches.Count == 0 && kind != "Text") list.Children.Add(Text("No visible matches."));
        }
        filter.TextChanged += (_, _) => Search();
        type.SelectedIndexChanged += (_, _) => { selected = null; ShowSelection(); Search(); };
        var freeText = Field(body, "Free text (used for Text assignments)", existing?.Text ?? "");
        var days = Checklist(body, "Assignment weekdays (only occurrence days count)", Enum.GetNames<DayOfWeek>(),
            existing?.Days ?? (day is >= 0 and <= 6 ? 1 << day.Value : spot.Days), true);
        var scope = Picker(body, "Occurrences", new[] { "All occurrences" }.Concat(
            Enumerable.Range(1, spot.Times).Select(n => $"Occurrence {n}")).ToArray(),
            Math.Clamp(existing != null ? existing.OccurrenceNumber ?? 0 : occurrence ?? 0, 0, spot.Times));
        var requirements = Checklist(body, "What this assignment needs", InBetweenSpotService.Capabilities, existing?.Requires ?? suggestedRequires);
        ShowSelection(); Search();
        await EditorPopupAsync(body, "Assign to " + Safe(spot.Name), async () =>
        {
            string kind = kinds[type.SelectedIndex];
            if (kind != "Text" && (selected == null || selected.Kind != kind))
                throw new InvalidOperationException("Choose a visible item first.");
            if ((days() & spot.Days) == 0) throw new InvalidOperationException("Choose at least one day when the spot occurs.");
            int needed = requirements();
            if (kind == "Audio") needed |= 4;
            if (kind == "Prompt") needed |= 8;
            string assignmentLabel = kind == "Text" ? freeText.Text ?? "" : selected?.Label ?? "";
            if (System.Text.RegularExpressions.Regex.IsMatch(assignmentLabel,
                @"\b(write|writing|type|typing|journal|journaling)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                needed |= 32;
            string warning = FitWarning(spot, needed);
            if (warning.Length > 0 && !await DisplayAlert("Assignment may not fit", warning, "Assign anyway", "Cancel"))
                throw new InvalidOperationException("Adjust the assignment requirements or the spot's allowed capabilities.");
            await _store.SaveAsync(new InBetweenAssignment { Id = existing?.Id ?? 0, Username = _username,
                SpotId = spot.Id, Kind = kind, ReferenceId = kind == "Text" ? 0 : selected!.Id,
                Text = kind == "Text" ? freeText.Text ?? "" : "", Days = days(), Requires = needed,
                OccurrenceNumber = scope.SelectedIndex == 0 ? null : scope.SelectedIndex });
        });
    }

    private async Task<bool> EditorPopupAsync(VerticalStackLayout body, string title, Func<Task> save)
    {
        var error = Text(""); body.Children.Insert(0, error);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        var cancel = Action("Cancel", () => { popup?.Close(); done.TrySetResult(false); return Task.CompletedTask; });
        var apply = Action("Save", async () =>
        {
            try { await save(); await LoadAsync(); popup?.Close(); done.TrySetResult(true); }
            catch (Exception ex) { error.Text = Safe(ex.Message); }
        });
        popup = ViewportPopup.Show(this, body, new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { cancel, apply } }, Text(title, 20), 760, 800);
        return await done.Task;
    }

    private static string DayNames(int days) => days == 127 ? "Every day" : string.Join(", ",
        Enum.GetValues<DayOfWeek>().Where(day => (days & InBetweenSpotService.DayBit(day)) != 0));
    private static string CapabilityNames(int mask) => mask == 0 ? "none specified" : string.Join(", ",
        InBetweenSpotService.Capabilities.Where((_, index) => (mask & (1 << index)) != 0));
    private static string FitWarning(InBetweenSpot spot, int requires)
    {
        int missing = requires & ~spot.Allows;
        // Listening also fits a hands-free spot, even when Audio only wasn't explicitly selected.
        if ((spot.Allows & 1) != 0) missing &= ~4;
        return missing == 0 ? "" : "Needs " + CapabilityNames(missing) + "; this spot does not allow these. Review before doing it.";
    }
    private static Func<int> Checklist(VerticalStackLayout body, string title, string[] labels, int selected, bool all = false)
    {
        body.Children.Add(Text(title, 16));
        if (all)
        {
            int mask = selected;
            var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            var buttons = new List<Button>();
            void Refresh()
            {
                for (int index = 0; index < buttons.Count; index++)
                {
                    bool on = (mask & (1 << index)) != 0;
                    buttons[index].Text = (on ? "✓ " : "") + labels[index][..3];
                    buttons[index].ThemeColor(VisualElement.BackgroundColorProperty,
                        on ? ThemeKey.ButtonPrimaryBackground : ThemeKey.SecondaryButtonBackground);
                    SemanticProperties.SetDescription(buttons[index], labels[index] + (on ? ", selected" : ", not selected"));
                }
            }
            for (int index = 0; index < labels.Length; index++)
            {
                int bit = 1 << index;
                var chip = Action(labels[index], () => { mask ^= bit; Refresh(); return Task.CompletedTask; });
                buttons.Add(chip); chips.Children.Add(chip);
            }
            body.Children.Add(chips);
            body.Children.Add(Action("Every day", () => { mask = 127; Refresh(); return Task.CompletedTask; }));
            Refresh();
            return () => mask;
        }
        var boxes = labels.Select((_, index) => new CheckBox { IsChecked = (selected & (1 << index)) != 0 }).ToArray();
        for (int index = 0; index < labels.Length; index++) body.Children.Add(new HorizontalStackLayout
            { Children = { boxes[index], Text(labels[index]) } });
        return () => boxes.Select((box, index) => box.IsChecked ? 1 << index : 0).Aggregate(0, (a, b) => a | b);
    }
    private static Editor Field(VerticalStackLayout body, string title, string value)
    {
        body.Children.Add(Text(title));
        var editor = new Editor { Text = value, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 48 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(editor); return editor;
    }
    private static Picker Picker(VerticalStackLayout body, string title, string[] values, int index)
    {
        body.Children.Add(Text(title));
        var picker = new Picker { Title = title, ItemsSource = values, SelectedIndex = index }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Microsoft.Maui.Controls.Picker.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(picker); return picker;
    }
    private static Label Text(string value, double size = 14) => new Label { Text = value, FontSize = size,
        LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
    private static Label PageText(string value, double size = 14) => new Label { Text = value, FontSize = size,
        LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
    private static Border Card(View content) => new Border { Content = content, Padding = 12, StrokeThickness = 1,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 } }
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
        .ThemeColor(Border.StrokeProperty, ThemeKey.Separator);
    private static Button Action(string title, Func<Task> action)
    {
        var button = new Button { Text = title, MinimumHeightRequest = 44, Margin = new Thickness(0, 0, 6, 6), CornerRadius = 16 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) =>
        {
            if (!button.IsEnabled) return;
            button.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Spots: {ex}");
                if (Application.Current?.MainPage is { } page) await page.DisplayAlert("Spots", "The action could not be completed. Please try again.", "OK"); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
}
