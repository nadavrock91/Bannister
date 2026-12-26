using Bannister.Models;
using Bannister.Services;
using CommunityToolkit.Maui.Behaviors;

namespace Bannister.Views;

public sealed class InBetweenSpotsPage : ModeThemedPage
{
    private readonly string _username;
    private readonly InBetweenSpotService _store;
    private readonly PrivacyModeService _privacy;
    private readonly VerticalStackLayout _host = new() { Padding = 16, Spacing = 12 };
    private readonly Label _status = PageText("");
    private List<InBetweenSpot> _spots = [];
    private List<InBetweenAssignment> _assignments = [];
    private List<Choice> _choices = [];
    private List<Activity> _allActivities = [];
    private bool _loading;
    private readonly HashSet<(int Spot, int Day)> _expanded = [];
    private HashSet<(int Spot, int Assignment, int Occurrence)> _completed = [];
    private sealed record Choice(string Kind, int Id, string Label, Activity? Activity = null);
    private static T Resolve<T>() where T : notnull => Application.Current!.Handler!.MauiContext!.Services.GetRequiredService<T>();

    public InBetweenSpotsPage(string username)
    {
        _username = username;
        _store = Resolve<InBetweenSpotService>();
        _privacy = Resolve<PrivacyModeService>();
        Title = "In-between spots";
        _status.Text = "Loading spots…";
        _host.Children.Add(_status);
        Content = new ScrollView { Content = _host };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            _spots = await _store.ReadAsync<InBetweenSpot>(_username);
            _assignments = await _store.ReadAsync<InBetweenAssignment>(_username);
            _completed = (await _store.ReadCompletionsAsync(_username, DateTime.Today.ToString("yyyy-MM-dd")))
                .Select(c => (c.SpotId, c.AssignmentId, c.OccurrenceNumber)).ToHashSet();
            if (_spots.Count > 0) await LoadChoicesAsync();
            else _choices = [];
            Render();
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
            if (habit.Status is "active" or "pending" && activities.FirstOrDefault(activity => activity.Id == habit.PositiveActivityId) is { } activity)
                _choices.Add(new("Habit", habit.Id, ActivityNameView.Text(activity), activity));
        foreach (var task in await _store.ReadAsync<TaskItem>(_username))
            if (!task.IsCompleted && GameDisplayRules.AllowsVisibility(task.IsPrivate ? 0 : 1, mode))
                _choices.Add(new("Task", task.Id, Safe(task.Title)));
        foreach (var audio in await _store.ReadAsync<AudioItem>(_username))
            _choices.Add(new("Audio", audio.Id, Safe(audio.Text)));
        foreach (var prompt in await _store.ReadAsync<QuickAccessAction>(_username))
            if (prompt.ActionType is "prompt_wrap" or "copy_to_clipboard")
                _choices.Add(new("Prompt", prompt.Id, Safe(prompt.Title)));
    }

    private string Safe(string value)
    {
        foreach (var activity in _allActivities.Where(a => a.IsImageOnly && !string.IsNullOrWhiteSpace(a.Name)).OrderByDescending(a => a.Name.Length))
            value = value.Replace(activity.Name, "🔒 Private activity", StringComparison.OrdinalIgnoreCase);
        return value;
    }

    private Choice? Find(InBetweenAssignment assignment) => _choices.FirstOrDefault(choice =>
        choice.Kind == assignment.Kind && choice.Id == assignment.ReferenceId);
    private bool Visible(InBetweenAssignment assignment) => assignment.Kind == "Text" || Find(assignment) != null;

    private void Render()
    {
        _host.Children.Clear();
        _host.Children.Add(PageText("In-between spots", 26));
        _host.Children.Add(_status);
        _status.Text = _store.IsReadOnly ? "Recurring short time segments · view only on this device."
            : "Make room for productive things in the short spaces in your day.";
        var visible = _spots.Where(spot => GameDisplayRules.AllowsVisibility(spot.Visibility, _privacy.GetDisplayMode(_username))).ToList();
        if (!_store.IsReadOnly) _host.Children.Add(Action("Add spot", () => EditSpotAsync(null)));
        long total = 0, assigned = 0, occurrences = 0, assignedOccurrences = 0;
        foreach (var spot in visible)
            for (int day = 0; day < 7; day++)
                if ((spot.Days & (1 << day)) != 0)
                {
                    long minutes = (long)spot.Minutes * spot.Times;
                    total += minutes;
                    occurrences += spot.Times;
                    int count = AssignedOccurrences(spot, day);
                    assigned += (long)count * spot.Minutes;
                    assignedOccurrences += count;
                }
        var summary = new VerticalStackLayout { Spacing = 10 };
        summary.Children.Add(Text($"{total:N0} productive minutes / week", 21));
        summary.Children.Add(Text($"Assigned {assigned:N0} min · Unassigned {total - assigned:N0} min"));
        summary.Children.Add(new ProgressBar { Progress = total == 0 ? 0 : (double)assigned / total,
            HeightRequest = 8 }.ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.Accent)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface));
        summary.Children.Add(Text($"{occurrences:N0} weekly occurrences · {assignedOccurrences:N0} assigned · {occurrences - assignedOccurrences:N0} unassigned"));
        summary.Children.Add(Text("Capacity is counted once per occurrence; several assignments share it.", 12));
        summary.Children.Add(Text("Spots without assignments", 16));
        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var empty = visible.Where(spot => !_assignments.Any(a => a.SpotId == spot.Id && Visible(a) && (a.Days & spot.Days) != 0)).ToList();
        foreach (var spot in empty)
            chips.Children.Add(Action(Safe(spot.Name), () => _store.IsReadOnly
                ? ShowSpotDayAsync(spot, FirstDay(spot.Days)) : EditAssignmentAsync(spot, null)));
        summary.Children.Add(visible.Count == 0 ? Text("No spots yet") :
            empty.Count == 0 ? Text("All spots have an assignment.") : chips);
        _host.Children.Add(Card(summary));
        _host.Children.Add(PageText("Your week", 21));
        _host.Children.Add(WeekView(visible));
        _host.Children.Add(PageText("All spots", 21));
        foreach (var spot in visible.OrderBy(s => s.Name)) _host.Children.Add(ManagementCard(spot));
        if (visible.Count == 0) _host.Children.Add(PageText("No spots yet"));
    }

    private IEnumerable<InBetweenAssignment> DayAssignments(InBetweenSpot spot, int day) =>
        _assignments.Where(a => a.SpotId == spot.Id && (a.Days & spot.Days & day) != 0 &&
            (!a.OccurrenceNumber.HasValue || a.OccurrenceNumber is > 0 && a.OccurrenceNumber <= spot.Times));

    private static int FirstDay(int days) => Enumerable.Range(0, 7).FirstOrDefault(day => (days & (1 << day)) != 0);

    private List<InBetweenAssignment> OccurrenceAssignments(InBetweenSpot spot, int day, int occurrence) =>
        DayAssignments(spot, 1 << day).Where(a => InBetweenSpotService.AppliesToOccurrence(a, occurrence)).ToList();

    private int AssignedOccurrences(InBetweenSpot spot, int day) => Enumerable.Range(1, spot.Times)
        .Count(number => OccurrenceAssignments(spot, day, number).Any(Visible));

    private View WeekView(List<InBetweenSpot> visible)
    {
        int today = (int)DateTime.Today.DayOfWeek;
        var week = new Grid { ColumnSpacing = 10 };
        for (int day = 0; day < 7; day++)
        {
            week.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(260)));
            int bit = 1 << day;
            var spots = visible.Where(s => (s.Days & bit) != 0).OrderBy(s => s.MinuteOfDay ?? int.MaxValue).ThenBy(s => s.Name).ToList();
            long available = spots.Sum(s => (long)s.Minutes * s.Times);
            long allocated = spots.Sum(s => (long)s.Minutes * AssignedOccurrences(s, day));
            var column = new VerticalStackLayout { Spacing = 10, Padding = 6 };
            var heading = Text((day == today ? "Today · " : "") + (DayOfWeek)day, 18);
            heading.FontAttributes = FontAttributes.Bold;
            var header = new VerticalStackLayout { Spacing = 4, Children =
                { heading, Text($"{available:N0} min available", 13), Text($"{allocated:N0} min assigned", 13) } };
            column.Children.Add(Card(header));
            foreach (var spot in spots) column.Children.Add(CompactSpotRow(spot, day));
            if (spots.Count == 0) column.Children.Add(PageText("No spots scheduled.", 14));
            var outline = new Border { Content = column, StrokeThickness = day == today ? 2 : 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                VerticalOptions = LayoutOptions.Start }
                .ThemeColor(Border.StrokeProperty, day == today ? ThemeKey.Accent : ThemeKey.Separator);
            week.Add(outline, day, 0);
        }
        var viewport = new Grid { HorizontalOptions = LayoutOptions.Fill };
        var scroll = new ScrollView { Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Always };
        const double minimumDayWidth = 150;
        const double scrollingDayWidth = 260;
        double gaps = week.ColumnSpacing * 6;
        bool? wideMode = null;
        bool pendingToday = false;
        bool fitting = false;
        int modeVersion = 0;
        void PositionToday()
        {
            if (wideMode != false || !pendingToday || scroll.Width <= 0 || week.Width < week.WidthRequest - 1) return;
            pendingToday = false;
            int version = modeVersion;
            scroll.Dispatcher.Dispatch(async () =>
            {
                // A resize may have switched to the grid since this was queued.
                if (wideMode == false && version == modeVersion)
                    await scroll.ScrollToAsync(today * (scrollingDayWidth + week.ColumnSpacing), 0, false);
            });
        }
        void Fit()
        {
            if (fitting || viewport.Width <= 0) return;
            bool wide = viewport.Width >= minimumDayWidth * 7 + gaps;
            if (wideMode != wide)
            {
                fitting = true;
                try
                {
                    wideMode = wide;
                    modeVersion++;
                    pendingToday = !wide;
                    // Detach before reparenting: wide mode has no ScrollView at all.
                    scroll.Content = null;
                    viewport.Children.Clear();
                    foreach (var column in week.ColumnDefinitions)
                        column.Width = wide ? GridLength.Star : new GridLength(scrollingDayWidth);
                    week.WidthRequest = wide ? -1 : scrollingDayWidth * 7 + gaps;
                    if (wide) viewport.Children.Add(week);
                    else
                    {
                        scroll.Content = week;
                        viewport.Children.Add(scroll);
                    }
                }
                finally { fitting = false; }
            }
            PositionToday();
        }
        viewport.SizeChanged += (_, _) => Fit();
        viewport.Loaded += (_, _) => Fit();
        scroll.SizeChanged += (_, _) => PositionToday();
        week.SizeChanged += (_, _) => PositionToday();
        return viewport;
    }

    private View SpotHeading(InBetweenSpot spot, bool compact = false)
    {
        var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 10 };
        string imagePath = Path.IsPathRooted(spot.ImagePath) ? spot.ImagePath : Path.Combine(FileSystem.AppDataDirectory, spot.ImagePath);
        if (!string.IsNullOrWhiteSpace(spot.ImagePath) && File.Exists(imagePath))
            row.Add(new Image { Source = imagePath, WidthRequest = 44, HeightRequest = 44, Aspect = Aspect.AspectFit }, 0, 0);
        else if (!string.IsNullOrWhiteSpace(spot.Icon)) row.Add(Text(Safe(spot.Icon), 24), 0, 0);
        var name = Text(Safe(spot.Name), compact ? 16 : 18);
        name.FontAttributes = FontAttributes.Bold;
        row.Add(name, 1, 0);
        return row;
    }

    private View CompactSpotRow(InBetweenSpot spot, int day)
    {
        var body = new VerticalStackLayout { Spacing = 2 };
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 5 };
        string path = Path.IsPathRooted(spot.ImagePath) ? spot.ImagePath : Path.Combine(FileSystem.AppDataDirectory, spot.ImagePath);
        if (spot.ImagePath.Length > 0 && File.Exists(path))
            top.Add(new Image { Source = path, WidthRequest = 22, HeightRequest = 22, Aspect = Aspect.AspectFit }, 0, 0);
        else if (spot.Icon.Length > 0) top.Add(Text(Safe(spot.Icon), 17), 0, 0);
        var name = PreviewText(Safe(spot.Name), 14);
        name.FontAttributes = FontAttributes.Bold;
        top.Add(name, 1, 0);
        var chevron = Text("▸", 13); top.Add(chevron, 2, 0);
        body.Children.Add(top);
        string minutes = spot.Times > 1 ? $"×{spot.Times} · {spot.Minutes} min each = {spot.Times * spot.Minutes} min" : $"{spot.Minutes} min";
        if (spot.MinuteOfDay.HasValue) minutes += " · " + TimeSpan.FromMinutes(spot.MinuteOfDay.Value).ToString(@"hh\:mm");
        var details = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        details.Children.Add(Text(minutes + "  ", 11));
        details.Children.Add(CapabilityIcons(spot.Allows, true));
        body.Children.Add(details);
        var assignments = DayAssignments(spot, 1 << day).ToList();
        int assigned = AssignedOccurrences(spot, day);
        bool varies = assignments.Any(a => a.OccurrenceNumber.HasValue);
        var assignmentRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 4 };
        if (assignments.Count > 0)
        {
            var first = assignments.FirstOrDefault(Visible) ?? assignments[0];
            assignmentRow.Add(CompactAssignment(first), 0, 0);
            if (varies || assignments.Count > 1)
                body.Children.Add(Text(varies ? $"{assigned} of {spot.Times} assigned" : $"{assignments.Count} assignments", 11));
        }
        else assignmentRow.Add(Text("Unassigned", 12), 0, 0);
        if (!_store.IsReadOnly)
        {
            if (assigned < spot.Times)
                assignmentRow.Add(Link("+ Assign", () => EditAssignmentAsync(spot, null, day)), 1, 0);
            else if (PendingCompletions(spot, day).Count > 0)
                assignmentRow.Add(Link("Done ×1", () => CompleteNextAsync(spot, day)), 1, 0);
        }
        body.Children.Add(assignmentRow);
        // A partially assigned spot can still have a next completion.
        if (!_store.IsReadOnly && assigned < spot.Times && PendingCompletions(spot, day).Count > 0)
            body.Children.Add(Link("Done ×1", () => CompleteNextAsync(spot, day)));
        var expanded = new VerticalStackLayout { Spacing = 8, IsVisible = false };
        body.Children.Add(expanded);
        bool built = false;
        void Toggle()
        {
            bool show = !expanded.IsVisible;
            if (show && !built)
            {
                built = true;
                for (int number = 1; number <= spot.Times; number++)
                {
                    int occurrence = number;
                    var slot = new VerticalStackLayout { Spacing = 3 };
                    slot.Children.Add(Text($"Occurrence {number} · {spot.Minutes} min", 12));
                    var items = OccurrenceAssignments(spot, day, number);
                    if (items.Count == 0) slot.Children.Add(Text("Unassigned", 12));
                    foreach (var item in items) slot.Children.Add(AssignmentView(spot, item, day, false, occurrence: number));
                    if (!_store.IsReadOnly) slot.Children.Add(Link("+ Assign here", () => EditAssignmentAsync(spot, null, day, occurrence)));
                    expanded.Children.Add(slot);
                }
                expanded.Children.Add(Link(_store.IsReadOnly ? "Spot details" : "Edit spot / assignments", () => ShowSpotDayAsync(spot, day)));
            }
            expanded.IsVisible = show;
            chevron.Text = show ? "▾" : "▸";
            if (show) _expanded.Add((spot.Id, day)); else _expanded.Remove((spot.Id, day));
        }
        var card = Card(body); card.Padding = 7;
        // Keep assignment reveal controls and action buttons out of the expand gesture.
        var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => Toggle();
        top.GestureRecognizers.Add(tap);
        var detailTap = new TapGestureRecognizer(); detailTap.Tapped += (_, _) => Toggle();
        details.GestureRecognizers.Add(detailTap);
        SemanticProperties.SetHint(top, "Expand or collapse occurrences");
        if (_expanded.Contains((spot.Id, day))) Toggle();
        return card;
    }

    private View CompactAssignment(InBetweenAssignment item)
    {
        var choice = Find(item);
        if (choice?.Activity is { } activity)
        {
            var view = ActivityNameView.Create(this, activity, fontSize: 12, imageSize: 22,
                rowHeight: 28, compactImageOnly: true);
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

    private List<(InBetweenAssignment Item, int Occurrence, Activity Target)> PendingCompletions(InBetweenSpot spot, int day)
    {
        var pending = new List<(InBetweenAssignment, int, Activity)>();
        if (day != (int)DateTime.Today.DayOfWeek) return pending;
        for (int number = 1; number <= spot.Times; number++)
            foreach (var item in OccurrenceAssignments(spot, day, number))
                if (!_completed.Contains((spot.Id, item.Id, number)) && Find(item) is { Kind: "Activity", Activity: { IsActive: true, IsPossible: false } activity })
                    pending.Add((item, number, activity));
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
            body.Children.Add(ActivityNameView.Create(this, item.Target));
            body.Children.Add(Link($"Done · occurrence {item.Occurrence}", async () =>
            { popup?.Close(); await CompleteOccurrenceAsync(spot, item.Item, day, item.Occurrence, item.Target); }));
        }
        popup = ViewportPopup.Show(this, body, Link("Cancel", () => { popup?.Close(); return Task.CompletedTask; }), Text("Complete one assignment"), 480, 600);
    }

    private async Task CompleteOccurrenceAsync(InBetweenSpot spot, InBetweenAssignment item, int day, int occurrence, Activity target)
    {
        if (_store.IsReadOnly || day != (int)DateTime.Today.DayOfWeek) return;
        if (!await DisplayAlert("Complete occurrence", $"Record occurrence {occurrence} and apply the activity's normal EXP rules?", "Complete", "Cancel")) return;
        var completion = new InBetweenCompletion { Username = _username, SpotId = spot.Id,
            AssignmentId = item.Id, OccurrenceNumber = occurrence, Day = DateTime.Today.ToString("yyyy-MM-dd") };
        var result = await ExpAwarder.Current.AwardAsync(_username, target, gameId: target.Game,
            markAward: connection => InBetweenSpotService.MarkCompletion(connection, completion));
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
            .ThemeColor(Button.TextColorProperty, ThemeKey.Accent);
    }
    private View AssignmentView(InBetweenSpot spot, InBetweenAssignment item, int day, bool manage,
        System.Action? refresh = null, int? occurrence = null)
    {
        var choice = Find(item);
        var row = new VerticalStackLayout { Spacing = 5 };
        if (choice?.Activity is { } activity) row.Children.Add(ActivityNameView.Create(this, activity));
        else row.Children.Add(Text(item.Kind == "Text" ? Safe(item.Text) : choice?.Label ?? "🔒 Assignment hidden or unavailable", 14));
        if (manage) row.Children.Add(Text($"{item.Kind} · {DayNames(item.Days & spot.Days)} · " +
            (item.OccurrenceNumber.HasValue ? $"occurrence {item.OccurrenceNumber}" : "all occurrences"), 12));
        string warning = FitWarning(spot, item.Requires);
        if (warning.Length > 0) row.Children.Add(Text("⚠ " + warning, 12));
        if (!_store.IsReadOnly)
        {
            var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            if (manage)
            {
                actions.Children.Add(Action("Edit assignment", async () =>
                { await EditAssignmentAsync(spot, item, day); refresh?.Invoke(); }));
                actions.Children.Add(Action("Remove", async () =>
                {
                    if (await DisplayAlert("Remove assignment", "Remove this assignment from the spot?", "Remove", "Cancel"))
                    { await _store.DeleteAsync(item); await LoadAsync(); refresh?.Invoke(); }
                }));
            }
            if (day == (int)DateTime.Today.DayOfWeek && choice?.Kind == "Activity" &&
                choice.Activity is { IsActive: true, IsPossible: false } target)
            {
                int? number = occurrence ?? Enumerable.Range(1, spot.Times)
                    .Where(n => InBetweenSpotService.AppliesToOccurrence(item, n) && !_completed.Contains((spot.Id, item.Id, n)))
                    .Select(n => (int?)n).FirstOrDefault();
                if (!number.HasValue || _completed.Contains((spot.Id, item.Id, number.Value)))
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
        body.Children.Add(Text($"{DayNames(spot.Days)} · {spot.Times} × {spot.Minutes} min"));
        body.Children.Add(CapabilityIcons(spot.Allows));
        if (spot.Notes.Length > 0) body.Children.Add(Text(Safe(spot.Notes)));
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        actions.Children.Add(Action(_store.IsReadOnly ? "View details" : "Edit", () => _store.IsReadOnly
            ? ShowSpotDayAsync(spot, FirstDay(spot.Days)) : EditSpotAsync(spot)));
        if (!_store.IsReadOnly)
        {
            actions.Children.Add(Action("Assign", () => EditAssignmentAsync(spot, null)));
            actions.Children.Add(Action("Delete", async () =>
            {
                if (await DisplayAlert("Delete spot", "Delete this spot and its assignments?", "Delete", "Cancel"))
                { await _store.DeleteAsync(spot); await LoadAsync(); }
            }));
        }
        body.Children.Add(actions);
        return Card(body);
    }

    private async Task ShowSpotDayAsync(InBetweenSpot spot, int day)
    {
        if (!_store.IsReadOnly) { await EditSpotAsync(spot, day); return; }
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(SpotHeading(spot));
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
        if (existing != null)
        {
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
                Name = name.Text?.Trim() ?? "", Icon = icon.Text?.Trim() ?? "", ImagePath = imagePath,
                Days = days(), Times = count, Minutes = duration,
                MinuteOfDay = useTime.IsChecked ? (int)time.Time.TotalMinutes : null,
                Allows = allows(), Notes = notes.Text ?? "", Visibility = visibility.SelectedIndex });
        });
    }

    private async Task EditAssignmentAsync(InBetweenSpot spot, InBetweenAssignment? existing, int? day = null, int? occurrence = null)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        string[] kinds = ["Activity", "Task", "Habit", "Audio", "Prompt", "Text"];
        var type = Picker(body, "Assignment type", kinds, Math.Max(0, Array.IndexOf(kinds, existing?.Kind ?? "Activity")));
        var filter = Field(body, "Search (activities with hidden names use IDs)", "");
        var list = new VerticalStackLayout { Spacing = 6 };
        body.Children.Add(list);
        Choice? selected = existing == null ? null : Find(existing);
        var selection = new ContentView(); body.Children.Add(selection);
        void ShowSelection()
        {
            selection.Content = selected?.Activity is { } activity ? ActivityNameView.Create(this, activity)
                : Text(selected?.Label ?? "Choose an item below (or free text)");
        }
        void Search()
        {
            list.Children.Clear();
            string kind = kinds[type.SelectedIndex];
            string search = filter.Text?.Trim() ?? "";
            var matches = _choices.Where(c => c.Kind == kind &&
                (c.Label.Contains(search, StringComparison.OrdinalIgnoreCase) || c.Id.ToString() == search)).ToList();
            foreach (var candidate in matches.Take(60))
            {
                var row = new VerticalStackLayout();
                if (candidate.Activity is { } activity) row.Children.Add(ActivityNameView.Create(this, activity));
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
        var requirements = Checklist(body, "What this assignment needs", InBetweenSpotService.Capabilities, existing?.Requires ?? 0);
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

    private async Task EditorPopupAsync(VerticalStackLayout body, string title, Func<Task> save)
    {
        var error = Text(""); body.Children.Insert(0, error);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        var cancel = Action("Cancel", () => { popup?.Close(); done.TrySetResult(); return Task.CompletedTask; });
        var apply = Action("Save", async () =>
        {
            try { await save(); await LoadAsync(); popup?.Close(); done.TrySetResult(); }
            catch (Exception ex) { error.Text = Safe(ex.Message); }
        });
        popup = ViewportPopup.Show(this, body, new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { cancel, apply } }, Text(title, 20), 760, 800);
        await done.Task;
    }

    private static string DayNames(int days) => days == 127 ? "Every day" : string.Join(", ",
        Enum.GetValues<DayOfWeek>().Where(day => (days & InBetweenSpotService.DayBit(day)) != 0));
    private static string CapabilityNames(int mask) => mask == 0 ? "none specified" : string.Join(", ",
        InBetweenSpotService.Capabilities.Where((_, index) => (mask & (1 << index)) != 0));
    private static string FitWarning(InBetweenSpot spot, int requires)
    {
        int missing = requires & ~spot.Allows;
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
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"In-between spots: {ex}");
                if (Application.Current?.MainPage is { } page) await page.DisplayAlert("In-between spots", "The action could not be completed. Please try again.", "OK"); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
}
