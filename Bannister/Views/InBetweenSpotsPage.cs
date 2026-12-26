using Bannister.Models;
using Bannister.Services;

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
                    if (DayAssignments(spot, 1 << day).Any(Visible))
                    { assigned += minutes; assignedOccurrences += spot.Times; }
                }
        var summary = new VerticalStackLayout { Spacing = 10 };
        summary.Children.Add(Text($"{total:N0} productive minutes / week", 21));
        summary.Children.Add(Text($"Assigned {assigned:N0} min · Unassigned {total - assigned:N0} min"));
        summary.Children.Add(new ProgressBar { Progress = total == 0 ? 0 : (double)assigned / total,
            HeightRequest = 8 }.ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.Accent)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface));
        summary.Children.Add(Text($"{occurrences:N0} weekly occurrences · {assignedOccurrences:N0} assigned · {occurrences - assignedOccurrences:N0} unassigned"));
        summary.Children.Add(Text("Capacity is counted once per spot/day; several assignments share it.", 12));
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
        _assignments.Where(a => a.SpotId == spot.Id && (a.Days & spot.Days & day) != 0);

    private static int FirstDay(int days) => Enumerable.Range(0, 7).FirstOrDefault(day => (days & (1 << day)) != 0);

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
            long allocated = spots.Where(s => DayAssignments(s, bit).Any(Visible)).Sum(s => (long)s.Minutes * s.Times);
            var column = new VerticalStackLayout { Spacing = 10, Padding = 6 };
            var heading = Text((day == today ? "Today · " : "") + (DayOfWeek)day, 18);
            heading.FontAttributes = FontAttributes.Bold;
            var header = new VerticalStackLayout { Spacing = 4, Children =
                { heading, Text($"{available:N0} min available", 13), Text($"{allocated:N0} min assigned", 13) } };
            column.Children.Add(Card(header));
            foreach (var spot in spots)
                for (int occurrence = 0; occurrence < spot.Times; occurrence++)
                    column.Children.Add(OccurrenceCard(spot, day, occurrence));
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

    private View OccurrenceCard(InBetweenSpot spot, int day, int occurrence)
    {
        var body = new VerticalStackLayout { Spacing = 7 };
        body.Children.Add(SpotHeading(spot, true));
        string time = spot.MinuteOfDay.HasValue ? TimeSpan.FromMinutes(spot.MinuteOfDay.Value).ToString(@"hh\:mm") : "Flexible time";
        body.Children.Add(Text($"{time} · {spot.Minutes} min" + (spot.Times > 1 ? $" · {occurrence + 1}/{spot.Times}" : ""), 13));
        body.Children.Add(CapabilityIcons(spot.Allows));
        var items = DayAssignments(spot, 1 << day).ToList();
        if (items.Count == 0)
        {
            body.Children.Add(Text("Unassigned", 14));
            if (!_store.IsReadOnly) body.Children.Add(Action("Assign", () => EditAssignmentAsync(spot, null, day)));
        }
        foreach (var item in items) body.Children.Add(AssignmentView(spot, item, day, false));
        var card = Card(body);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            try { await ShowSpotDayAsync(spot, day); }
            catch (Exception ex) { _status.Text = Safe(ex.Message); }
        };
        card.GestureRecognizers.Add(tap);
        SemanticProperties.SetHint(card, "Open spot details for " + (DayOfWeek)day);
        return card;
    }

    private View CapabilityIcons(int mask)
    {
        string[] icons = ["✋", "👁", "🎧", "📱", "🗣", "✍"];
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        for (int index = 0; index < icons.Length; index++)
            if ((mask & (1 << index)) != 0)
            {
                var label = Text(icons[index], 17);
                label.Margin = new Thickness(0, 0, 8, 0);
                ToolTipProperties.SetText(label, InBetweenSpotService.Capabilities[index]);
                SemanticProperties.SetDescription(label, InBetweenSpotService.Capabilities[index]);
                row.Children.Add(label);
            }
        if (mask == 0) row.Children.Add(Text("No capabilities specified", 12));
        return row;
    }

    private View AssignmentView(InBetweenSpot spot, InBetweenAssignment item, int day, bool manage, System.Action? refresh = null)
    {
        var choice = Find(item);
        var row = new VerticalStackLayout { Spacing = 5 };
        if (choice?.Activity is { } activity) row.Children.Add(ActivityNameView.Create(this, activity));
        else row.Children.Add(Text(item.Kind == "Text" ? Safe(item.Text) : choice?.Label ?? "🔒 Assignment hidden or unavailable", 14));
        if (manage) row.Children.Add(Text($"{item.Kind} · {DayNames(item.Days & spot.Days)}", 12));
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
                actions.Children.Add(Action("Done", () => CompleteAsync(target)));
            row.Children.Add(actions);
        }
        return row;
    }

    private async Task CompleteAsync(Activity target)
    {
        if (!await DisplayAlert("Complete activity", "Record one completion and apply its normal EXP rules?", "Complete", "Cancel")) return;
        var result = await ExpAwarder.Current.AwardAsync(_username, target, gameId: target.Game);
        await DisplayAlert(result.Succeeded ? "Completion recorded" : "Completion failed",
            result.Succeeded ? $"{result.ExpAwarded:+#;-#;0} EXP" + (result.CapBlock != null ? " · level cap applied" : "") : "The award could not be applied.", "OK");
        await LoadAsync();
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

    private async Task EditAssignmentAsync(InBetweenSpot spot, InBetweenAssignment? existing, int? day = null)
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
                Text = kind == "Text" ? freeText.Text ?? "" : "", Days = days(), Requires = needed });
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
