using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class InBetweenSpotsPage : ModeThemedPage
{
    private readonly string _username;
    private readonly InBetweenSpotService _store;
    private readonly PrivacyModeService _privacy;
    private readonly VerticalStackLayout _host = new() { Padding = 16, Spacing = 12 };
    private readonly Label _status = Text("");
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
        _host.Children.Add(Text("In-between spots", 24));
        _host.Children.Add(_status);
        _status.Text = _store.IsReadOnly ? "View only on this secondary device." : "Plan productive uses for recurring short time segments.";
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
                    if (_assignments.Any(a => a.SpotId == spot.Id && Visible(a) && (a.Days & (1 << day)) != 0))
                    { assigned += minutes; assignedOccurrences += spot.Times; }
                }
        _host.Children.Add(Text($"Weekly capacity: {total:N0} productive minutes · assigned {assigned:N0} · unassigned {total - assigned:N0}", 18));
        _host.Children.Add(Text($"{occurrences:N0} weekly occurrences · {assignedOccurrences:N0} assigned · {occurrences - assignedOccurrences:N0} unassigned"));
        _host.Children.Add(Text("Assigned minutes count each spot/day once, even with several assignments. Totals follow the current display mode."));
        var empty = visible.Where(spot => !_assignments.Any(a => a.SpotId == spot.Id && Visible(a) && (a.Days & spot.Days) != 0)).ToList();
        _host.Children.Add(Text("Spots without assignments: " + (empty.Count == 0 ? "none" : string.Join(", ", empty.Select(s => Safe(s.Name))))));
        _host.Children.Add(Text("Today", 21));
        int today = InBetweenSpotService.DayBit(DateTime.Today.DayOfWeek);
        var todays = visible.Where(spot => (spot.Days & today) != 0).OrderBy(s => s.MinuteOfDay ?? int.MaxValue).ToList();
        foreach (var spot in todays) _host.Children.Add(SpotCard(spot, today));
        if (todays.Count == 0) _host.Children.Add(Text("No spots scheduled today."));
        _host.Children.Add(Text("All spots", 21));
        foreach (var spot in visible.OrderBy(s => s.Name)) _host.Children.Add(SpotCard(spot, null));
        if (visible.Count == 0) _host.Children.Add(Text("No spots yet"));
    }

    private View SpotCard(InBetweenSpot spot, int? day)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        string imagePath = Path.IsPathRooted(spot.ImagePath) ? spot.ImagePath : Path.Combine(FileSystem.AppDataDirectory, spot.ImagePath);
        if (!string.IsNullOrWhiteSpace(spot.ImagePath) && File.Exists(imagePath))
            body.Children.Add(new Image { Source = imagePath, HeightRequest = 90, Aspect = Aspect.AspectFit, HorizontalOptions = LayoutOptions.Start });
        body.Children.Add(Text($"{Safe(spot.Icon)} {Safe(spot.Name)}", 19));
        body.Children.Add(Text($"{DayNames(spot.Days)} · {spot.Times} × {spot.Minutes} min · " +
            (spot.MinuteOfDay.HasValue ? TimeSpan.FromMinutes(spot.MinuteOfDay.Value).ToString(@"hh\:mm") : "time flexible")));
        body.Children.Add(Text("Allows: " + CapabilityNames(spot.Allows)));
        if (spot.Notes.Length > 0) body.Children.Add(Text(Safe(spot.Notes)));
        if (!_assignments.Any(a => a.SpotId == spot.Id && (a.Days & spot.Days & (day ?? 127)) != 0))
            body.Children.Add(Text("No assignment for " + (day.HasValue ? "today." : "this spot.")));
        foreach (var item in _assignments.Where(a => a.SpotId == spot.Id && (a.Days & spot.Days & (day ?? 127)) != 0))
        {
            var choice = Find(item);
            var row = new VerticalStackLayout { Spacing = 5 };
            if (choice?.Activity is { } activity) row.Children.Add(ActivityNameView.Create(this, activity));
            else row.Children.Add(Text(item.Kind == "Text" ? Safe(item.Text) : choice?.Label ?? "🔒 Assignment hidden or unavailable", 16));
            row.Children.Add(Text($"{item.Kind} · {DayNames(item.Days & spot.Days)}"));
            string warning = FitWarning(spot, item.Requires);
            if (warning.Length > 0) row.Children.Add(Text("⚠ " + warning));
            var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            if (!_store.IsReadOnly)
            {
                actions.Children.Add(Action("Edit assignment", () => EditAssignmentAsync(spot, item)));
                actions.Children.Add(Action("Remove", async () =>
                {
                    if (await DisplayAlert("Remove assignment", "Remove this assignment from the spot?", "Remove", "Cancel"))
                    { await _store.DeleteAsync(item); await LoadAsync(); }
                }));
                if (day.HasValue && choice?.Kind == "Activity" && choice.Activity is { IsActive: true, IsPossible: false } target)
                    actions.Children.Add(Action("Complete · award EXP", async () =>
                    {
                        if (!await DisplayAlert("Complete activity", "Record one completion and apply its normal EXP rules?", "Complete", "Cancel")) return;
                        var result = await ExpAwarder.Current.AwardAsync(_username, target, gameId: target.Game);
                        await DisplayAlert(result.Succeeded ? "Completion recorded" : "Completion failed",
                            result.Succeeded ? $"{result.ExpAwarded:+#;-#;0} EXP" + (result.CapBlock != null ? " · level cap applied" : "") : "The award could not be applied.", "OK");
                        await LoadAsync();
                    }));
            }
            row.Children.Add(actions);
            body.Children.Add(row);
        }
        if (!_store.IsReadOnly && !day.HasValue)
        {
            var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            actions.Children.Add(Action("Assign something", () => EditAssignmentAsync(spot, null)));
            actions.Children.Add(Action("Edit spot", () => EditSpotAsync(spot)));
            actions.Children.Add(Action("Delete spot", async () =>
            {
                if (await DisplayAlert("Delete spot", "Delete this spot and its assignments?", "Delete", "Cancel"))
                { await _store.DeleteAsync(spot); await LoadAsync(); }
            }));
            body.Children.Add(actions);
        }
        return new Border { Padding = 12, Content = body }.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    }

    private async Task EditSpotAsync(InBetweenSpot? existing)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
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

    private async Task EditAssignmentAsync(InBetweenSpot spot, InBetweenAssignment? existing)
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
        var days = Checklist(body, "Assignment weekdays (only occurrence days count)", Enum.GetNames<DayOfWeek>(), existing?.Days ?? spot.Days, true);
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
            try { await save(); popup?.Close(); done.TrySetResult(); await LoadAsync(); }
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
        var boxes = labels.Select((_, index) => new CheckBox { IsChecked = (selected & (1 << index)) != 0 }).ToArray();
        if (all) body.Children.Add(Action("Every day", () => { foreach (var box in boxes) box.IsChecked = true; return Task.CompletedTask; }));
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
        LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    private static Button Action(string title, Func<Task> action)
    {
        var button = new Button { Text = title, MinimumHeightRequest = 44 }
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
