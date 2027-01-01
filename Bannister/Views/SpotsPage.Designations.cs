using Bannister.Models;
using Bannister.Services;
using System.Text;
using System.Text.Json;

namespace Bannister.Views;

public sealed partial class SpotsPage
{
    private List<InBetweenDesignation> _designations = [];
    private List<InBetweenDesignationException> _exceptions = [];
    private List<InBetweenDesignationDay> _adherence = [];
    private InBetweenDesignation? _activeDesignation;

    private static string DateLabel(string day) => DateTime.TryParse(day, out var date)
        ? date.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture) : day;

    private (int Kept, int Deviated, int Unknown, int Current, int Longest, string CurrentStart) Stats(InBetweenDesignation designation, IReadOnlyList<InBetweenDesignationDay>? history = null)
    {
        var first = DateTime.ParseExact(designation.StartDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var last = DateTime.ParseExact(designation.ActualEndDay.Length > 0 ? designation.ActualEndDay : designation.EndDay,
            "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (last >= DateTime.Today) last = DateTime.Today.AddDays(-1);
        var records = (history ?? _adherence).Where(d => d.DesignationId == designation.Id).ToDictionary(d => d.Day);
        int kept = 0, deviated = 0, unknown = 0, run = 0, longest = 0;
        string runStart = designation.StartDay;
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            if (!records.TryGetValue(DayKey(day), out var record)) unknown++;
            else if (record.Kept) { if (run == 0) runStart = DayKey(day); kept++; run++; longest = Math.Max(longest, run); }
            else { deviated++; run = 0; }
        }
        if (records.TryGetValue(DayKey(DateTime.Today), out var today) && today.Kept &&
            InBetweenSpotService.Applies(designation, DayKey(DateTime.Today)))
        { if (run == 0) runStart = DayKey(DateTime.Today); kept++; run++; longest = Math.Max(longest, run); }
        else if (today != null && !today.Kept) { deviated++; run = 0; }
        return (kept, deviated, unknown, run, longest, runStart);
    }

    private View SingleDesignationHeader(InBetweenDesignation? selected)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Text("Mode", 15).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        var mode = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        mode.Children.Add(Chip("Per-spot assignments", () => selected == null
            ? Task.CompletedTask : EndDesignationDialogAsync(selected), selected == null));
        mode.Children.Add(Chip("Single designation", () => IsReadOnly
            ? Task.CompletedTask : StartDesignationDialogAsync(), selected != null));
        body.Children.Add(mode);
        body.Children.Add(Chip("Consult Jarvis about designation", ConsultJarvisDesignationAsync));
        if (selected is { } active)
        {
            var stats = Stats(active);
            body.Children.Add(Text((active.Scope + " spots: ") + Safe(active.Text) + " · until " + DateLabel(active.EndDay), 20));
            int left = Math.Max(0, (DateTime.Parse(active.EndDay) - DateTime.Today).Days);
            body.Children.Add(Text($"🔥 {stats.Current} days kept · started {DateLabel(stats.CurrentStart)} · {left} days left", 17));
            body.Children.Add(Text($"Longest streak: {stats.Longest} days · {stats.Kept} kept · {stats.Deviated} deviated · {stats.Unknown} unknown", 13));
            body.Children.Add(Text("Per-spot assignments are paused except for chosen exceptions.", 13));
            if (!IsReadOnly)
            {
                var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                actions.Children.Add(Chip("I deviated", () => AdherenceDialogAsync(active, DayKey(DateTime.Today), false)));
                actions.Children.Add(Chip("End early", () => EndDesignationDialogAsync(selected)));
                actions.Children.Add(Chip("Replace", StartDesignationDialogAsync));
                var park = Chip("Move to Possible", () => MoveDesignationToPossibleAsync(active));
                park.IsEnabled = _hasPossibleDesignations; actions.Children.Add(park);
                body.Children.Add(actions);
            }
        }
        else if (_designations.FirstOrDefault() is { } latest && latest.ActualEndDay.Length == 0 && latest.EndDay.CompareTo(DayKey(DateTime.Today)) < 0)
        {
            var stats = Stats(latest);
            body.Children.Add(Text("Designation completed: " + Safe(latest.Text), 20));
            body.Children.Add(Text($"{stats.Kept} kept · {stats.Deviated} deviated · {stats.Unknown} unknown · longest streak {stats.Longest} days"));
            if (!IsReadOnly)
            {
                body.Children.Add(Chip("Extend", () => ExtendDialogAsync(latest)));
                body.Children.Add(Chip("Start new", StartDesignationDialogAsync));
                body.Children.Add(Text("Per-spot assignments are active again.", 13));
            }
        }
        else if (!IsReadOnly) body.Children.Add(Chip("Start a designation", StartDesignationDialogAsync));
        body.Children.Add(Link("Designation history", ShowDesignationHistoryAsync));
        return Card(body);
    }

    private View DesignationAssignmentView(InBetweenAssignment item, bool compact)
    {
        var body = new VerticalStackLayout { Spacing = 3 };
        body.Children.Add(Text(Safe(item.Text), compact ? 12 : 14));
        var designation = _designations.FirstOrDefault(d => d.Id == -item.Id);
        if (designation?.LinkKind == "Activity" && _allActivities.FirstOrDefault(a => a.Id == designation.LinkId) is { } activity)
            body.Children.Add(PageActivityName(activity, compact));
        else if (designation?.LinkKind == "Prompt" && _choices.FirstOrDefault(c => c.Kind == "Prompt" && c.Id == designation.LinkId) is { } prompt)
            body.Children.Add(Text("Quick Access: " + prompt.Label, compact ? 11 : 13));
        else if (designation?.LinkKind == "Ideas") body.Children.Add(Text("Linked to Ideas logger", compact ? 11 : 13));
        return body;
    }

    private Task<bool> StartDesignationDialogAsync() => StartDesignationDialogAsync(null);

    private Task<bool> StartDesignationDialogAsync(JsonElement? recommendation) => DesignationEditorAsync(recommendation, null, false);

    private async Task<bool> DesignationEditorAsync(JsonElement? recommendation, PossibleSpotDesignation? possible, bool saveToPossible)
    {
        if (IsReadOnly) return false;
        if ((saveToPossible || possible != null) && !_hasPossibleDesignations)
        { await DisplayAlert("Possible designations", "Possible designations need a fresh sync from your primary device.", "OK"); return false; }
        var body = new VerticalStackLayout { Spacing = 8 };
        string selectedScope = possible?.Scope ?? (recommendation.HasValue && recommendation.Value.TryGetProperty("scope", out var recommendedScope)
            ? recommendedScope.GetString() ?? "All" : _kindFilter == "All" && saveToPossible ? "In-between" : _kindFilter);
        var scope = Picker(body, "Applies to", ["All", "In-between", "Whilst"], Math.Max(0, Array.IndexOf(new[] { "All", "In-between", "Whilst" }, selectedScope)));
        var text = Field(body, "What these spots are for", recommendation.HasValue ? Safe(recommendation.Value.GetProperty("designation").GetString()!) : Safe(possible?.Text ?? ""));
        body.Children.Add(Text(saveToPossible ? "Save a duration; this designation will not start until you activate it." : "Start: " + DateLabel(DayKey(DateTime.Today))));
        var durations = Picker(body, "End date", ["1 month", "3 months", "6 months", "1 year", "Custom"], recommendation.HasValue || possible != null ? 4 : 3);
        int? savedDays = recommendation.HasValue ? recommendation.Value.GetProperty("durationDays").GetInt32() : possible?.DurationDays;
        var endDate = new DatePicker { Date = savedDays.HasValue ? DateTime.Today.AddDays(Math.Clamp(savedDays.Value - 1, 0, (DateTime.MaxValue.Date - DateTime.Today).Days)) : DateTime.Today.AddYears(1), MinimumDate = DateTime.Today }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(DatePicker.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(endDate);
        var durationText = Text(""); body.Children.Add(durationText);
        void ShowDuration() => durationText.Text = $"Duration: {(endDate.Date.Date - DateTime.Today).Days + 1} days";
        endDate.DateSelected += (_, _) => ShowDuration(); ShowDuration();
        durations.SelectedIndexChanged += (_, _) =>
        {
            endDate.Date = durations.SelectedIndex switch { 0 => DateTime.Today.AddMonths(1), 1 => DateTime.Today.AddMonths(3),
                2 => DateTime.Today.AddMonths(6), 3 => DateTime.Today.AddYears(1), _ => endDate.Date };
        };
        var linkChoices = new List<(string Label, string Kind, int Id)> { ("None", "", 0), ("Ideas logger", "Ideas", 0) };
        linkChoices.AddRange(_choices.Where(c => c.Kind is "Activity" or "Prompt").Select(c =>
            (c.Activity?.IsImageOnly == true ? "🔒 Private activity #" + c.Id : c.Label, c.Kind, c.Id)));
        if (possible != null && !linkChoices.Any(c => c.Kind == possible.LinkKind && c.Id == possible.LinkId))
            linkChoices.Add(("🔒 Hidden or unavailable link", possible.LinkKind, possible.LinkId));
        var link = Picker(body, "Optional link", linkChoices.Select(c => c.Label).ToArray(),
            possible == null ? 0 : Math.Max(0, linkChoices.FindIndex(c => c.Kind == possible.LinkKind && c.Id == possible.LinkId)));
        var linkVisual = new ContentView(); body.Children.Add(linkVisual);
        link.SelectedIndexChanged += (_, _) =>
        {
            var selected = linkChoices[Math.Max(0, link.SelectedIndex)];
            linkVisual.Content = selected.Kind == "Activity" && _choices.FirstOrDefault(c => c.Kind == "Activity" && c.Id == selected.Id)?.Activity is { } activity
                ? PageActivityName(activity) : null;
        };
        body.Children.Add(Text("Exceptions: these spots keep their per-spot assignments"));
        var exceptionBoxes = new List<(int Id, CheckBox Box)>();
        var savedExemptions = recommendation.HasValue ? recommendation.Value.GetProperty("exemptSpotIds").EnumerateArray().Select(id => id.GetInt32()).ToHashSet() :
            _possibleExceptions.Where(e => e.PossibleDesignationId == possible?.Id).Select(e => e.SpotId).ToHashSet();
        var visibleSpots = AllVisibleSpots().OrderBy(s => s.Name).ToList();
        foreach (var option in visibleSpots.Select(s => (s.Id, Label: Safe(s.Name))).Concat(savedExemptions
            .Where(id => !visibleSpots.Any(s => s.Id == id)).Select(id => (Id: id, Label: $"🔒 Private or unavailable spot #{id} (keep exemption)"))))
        {
            var box = new CheckBox { IsChecked = savedExemptions.Contains(option.Id) };
            var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
            row.Add(box, 0, 0); row.Add(Text(option.Label), 1, 0); body.Children.Add(row);
            exceptionBoxes.Add((option.Id, box));
        }
        Editor? reason = saveToPossible ? null : Field(body, "Reason if replacing an overlapping designation", possible == null ? "" : "Activating a possible designation");
        if (recommendation.HasValue)
            body.Children.Add(Text("Suggested reasons (review before confirming):\n" + string.Join("\n", recommendation.Value.GetProperty("reasons").EnumerateArray().Select(r => Safe(r.GetString()!)))));
        return await EditorPopupAsync(body, saveToPossible ? (possible?.Id > 0 ? "Edit possible designation" : "Add possible designation") :
            possible == null ? "Single designation" : "Activate possible designation", async () =>
        {
            var selected = linkChoices[Math.Max(0, link.SelectedIndex)];
            var exemptions = exceptionBoxes.Where(x => x.Box.IsChecked).Select(x => x.Id).ToList();
            string chosenScope = scope.SelectedItem?.ToString() ?? "All";
            if (saveToPossible)
            {
                await _store.SavePossibleDesignationAsync(new PossibleSpotDesignation { Id = possible?.Id ?? 0, Username = _username,
                    Scope = chosenScope, Text = text.Text ?? "", DurationDays = (endDate.Date.Date - DateTime.Today).Days + 1,
                    LinkKind = selected.Kind, LinkId = selected.Id }, exemptions);
                return;
            }
            var current = await _store.ReadAsync<InBetweenDesignation>(_username);
            bool overlaps = current.Any(d => d.ActualEndDay.Length == 0 && d.EndDay.CompareTo(DayKey(DateTime.Today)) >= 0 && Overlaps(d.Scope, chosenScope));
            bool replace = overlaps && await DisplayAlert("Replace designation", "End the overlapping designation and activate this one?", "Replace", "Cancel");
            if (overlaps && !replace) throw new InvalidOperationException("Activation canceled. Nothing changed.");
            await _store.StartDesignationAsync(new InBetweenDesignation { Username = _username, Scope = chosenScope, Text = text.Text ?? "",
                StartDay = DayKey(DateTime.Today), EndDay = DayKey(endDate.Date), LinkKind = selected.Kind, LinkId = selected.Id },
                exemptions, reason?.Text ?? "", replace, possible?.Id);
        });
    }

    private async Task ConsultJarvisDesignationAsync()
    {
        using var opening = new ConsultJarvisTiming("designation navigation");
        var visible = AllVisibleSpots();
        var assignments = _assignments.ToList(); var choices = _choices.ToList();
        var designations = _designations.ToList(); var exceptions = _exceptions.ToList(); var adherence = _adherence.ToList();
        var privateNames = _allActivities.Where(a => a.IsImageOnly).Select(a => (a.Id, a.Name)).ToArray();
        var activeIds = ActiveDesignations.Select(d => d.Id).ToHashSet();
        string BuildContext()
        {
            var redact = ConsultJarvisRedactor.Create(privateNames);
            var context = new StringBuilder("Help me choose a productive designations for my spots; recommend a scope of All, In-between, or Whilst. Do not assume that past designations worked. Use the adherence stats and explain tradeoffs.\nVisible spots (stable IDs):\n");
            foreach (var spot in visible)
            {
                long weekly = Enumerable.Range(0, 7).Count(day => (spot.Days & (1 << day)) != 0) * (long)spot.Times * spot.Minutes;
                context.AppendLine($"SPOT {spot.Id} ({spot.Kind}): {redact(spot.Name)} | {DayNames(spot.Days)} | {spot.Times} times/day | {spot.Minutes} productive minutes each | {weekly} minutes/week | {(spot.MinuteOfDay.HasValue ? TimeSpan.FromMinutes(spot.MinuteOfDay.Value).ToString(@"hh\:mm") : "Anytime")} | {CapabilityNames(spot.Allows)} | {redact(spot.Notes)}");
                foreach (var assignment in assignments.Where(a => a.SpotId == spot.Id))
                {
                    var choice = choices.FirstOrDefault(c => c.Kind == assignment.Kind && c.Id == assignment.ReferenceId);
                    string label = assignment.Kind == "Text" ? redact(assignment.Text) : choice?.Label ?? "Hidden or unavailable assignment";
                    context.AppendLine($"  Assignment: {assignment.Kind} | {redact(label)} | {DayNames(assignment.Days)} | occurrence {assignment.OccurrenceNumber?.ToString() ?? "all"}");
                }
            }
            context.AppendLine("Current and past designations; unknown days are not evidence of success:");
            foreach (var designation in designations)
            {
                var stats = Stats(designation, adherence);
                context.AppendLine($"Designation #{designation.Id} ({designation.Scope}) {(activeIds.Contains(designation.Id) ? "CURRENT" : "PAST")}: {redact(designation.Text)} | {designation.StartDay} to {designation.EndDay} planned | ended {designation.ActualEndDay} | {stats.Kept} kept, {stats.Deviated} deviated, {stats.Unknown} unknown | current streak {stats.Current}, longest {stats.Longest} | outcome {redact(designation.Outcome)} | end reason {redact(designation.EndReason)}");
                context.AppendLine("Exempt spot IDs: " + string.Join(",", exceptions.Where(e => e.DesignationId == designation.Id && visible.Any(s => s.Id == e.SpotId)).Select(e => e.SpotId)));
                foreach (var day in adherence.Where(a => a.DesignationId == designation.Id).OrderBy(a => a.Day))
                    context.AppendLine($"  {day.Day}: {(day.Kept ? "kept" : "deviated")} | {redact(day.Note)}");
            }
            return redact(context.ToString());
        }
        IReadOnlyList<string> Format(JsonElement json)
        {
            string Value(string key) => json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? "" : "Not supplied";
            var lines = new List<string> { "Scope: " + Value("scope"), "Designation: " + Value("designation") };
            if (json.TryGetProperty("durationDays", out var duration) && duration.ValueKind == JsonValueKind.Number && duration.TryGetInt32(out int days) && days is >= 1 and <= 3650)
                lines.Add($"Duration: {days} {(days == 1 ? "day" : "days")} (ends {DateLabel(DayKey(DateTime.Today.AddDays(days - 1)))})");
            else lines.Add("Duration: Not supplied or invalid");
            var names = new List<string>();
            if (json.TryGetProperty("exemptSpotIds", out var exemptions) && exemptions.ValueKind == JsonValueKind.Array)
                foreach (var id in exemptions.EnumerateArray())
                    if (id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out int spotId))
                        names.Add(visible.FirstOrDefault(s => s.Id == spotId) is { } spot ? spot.Name : $"Unknown spot #{spotId}");
            lines.Add("Exempt spots: " + (names.Count == 0 ? "None" : string.Join(", ", names)));
            if (json.TryGetProperty("reasons", out var reasons) && reasons.ValueKind == JsonValueKind.Array)
            {
                lines.Add("Reasons:");
                foreach (var reason in reasons.EnumerateArray())
                    if (reason.ValueKind == JsonValueKind.String) lines.Add("• " + reason.GetString());
            }
            return lines;
        }
        string? Validate(JsonElement json)
        {
            if (!json.TryGetProperty("scope", out var scopeValue) || scopeValue.ValueKind != JsonValueKind.String || scopeValue.GetString() is not ("All" or "In-between" or "Whilst")) return "scope must be All, In-between or Whilst.";
            if (!json.TryGetProperty("designation", out var text) || text.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(text.GetString()))
                return "A designation string is required.";
            if (!json.TryGetProperty("durationDays", out var duration) || duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out int days) || days is < 1 or > 3650)
                return "durationDays must be an integer from 1 to 3650.";
            if (!json.TryGetProperty("exemptSpotIds", out var exemptions) || exemptions.ValueKind != JsonValueKind.Array ||
                exemptions.EnumerateArray().Any(id => id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int value) || value <= 0))
                return "exemptSpotIds must contain positive integer SPOT IDs.";
            if (!json.TryGetProperty("reasons", out var reasons) || reasons.ValueKind != JsonValueKind.Array || reasons.GetArrayLength() is < 1 or > 10 ||
                reasons.EnumerateArray().Any(reason => reason.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(reason.GetString())))
                return "Return 1–10 nonempty reasons.";
            return null;
        }
        await Navigation.PushAsync(new ConsultJarvisPage(new ConsultJarvisRequest(_username,
            "in-between-designation", "What should I designate my spots for?", "", AllowEvidence: true,
            RecommendationSchema: "{\"scope\":\"All\",\"designation\":\"one clear designation\",\"durationDays\":90,\"exemptSpotIds\":[1,2],\"reasons\":[\"evidence-based reason\"]}\nUse only SPOT IDs provided above; an empty exemption array is allowed. durationDays is an integer, 1–3650. Recommend the duration, exemptions and reasons from evidence, not from these example numbers.",
            ValidateRecommendation: Validate, TryApplyRecommendation: async json =>
            { if (IsReadOnly) return false; await LoadAsync(); return await StartDesignationDialogAsync(json); },
            LoadContext: () => Task.Run(BuildContext), FormatRecommendation: Format,
            TrySaveRecommendation: async json => { if (IsReadOnly) return false; await LoadAsync(); return await EditPossibleDesignationAsync(null, json); },
            ApplyRecommendationLabel: "Apply now", SaveRecommendationLabel: "Save to Possible")));
    }

    private async Task EndDesignationDialogAsync(InBetweenDesignation? selected = null)
    {
        if ((selected ?? _activeDesignation) is not { } designation || IsReadOnly) return;
        var body = new VerticalStackLayout { Spacing = 8 };
        var reason = Field(body, "Why end this designation early?", "");
        await EditorPopupAsync(body, "Return to per-spot assignments", async () =>
        {
            if (!await DisplayAlert("End designation", "End the current designation?", "End", "Cancel"))
                throw new InvalidOperationException("Ending cancelled.");
            await _store.EndDesignationAsync(designation, reason.Text ?? "");
        });
    }

    private async Task ExtendDialogAsync(InBetweenDesignation designation)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Text("Choose a new end date"));
        var date = new DatePicker { Date = DateTime.Today.AddYears(1), MinimumDate = DateTime.Today.AddDays(1) };
        body.Children.Add(date);
        await EditorPopupAsync(body, "Extend designation", () => _store.ExtendDesignationAsync(designation, DayKey(date.Date)));
    }

    private Task PromptYesterdayAsync(InBetweenDesignation? selected = null)
    {
        var designation = selected ?? _activeDesignation!;
        string yesterday = DayKey(DateTime.Today.AddDays(-1));
        string key = $"in_between_prompt_{_username}_{designation.Id}";
        if (!InBetweenSpotService.Applies(designation, yesterday) ||
            _adherence.Any(d => d.DesignationId == designation.Id && d.Day == yesterday) ||
            Preferences.Default.Get(key, "") == DayKey(DateTime.Today)) return Task.CompletedTask;
        Preferences.Default.Set(key, DayKey(DateTime.Today));
        return AdherenceDialogAsync(designation, yesterday, null);
    }

    private Task AdherenceDialogAsync(InBetweenDesignation designation, string day, bool? initial)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Text("Did you keep your spots for " + Safe(designation.Text) +
            (day == DayKey(DateTime.Today.AddDays(-1)) ? " yesterday?" : " on " + DateLabel(day) + "?"), 17));
        var note = Field(body, "Optional note", _adherence.FirstOrDefault(d => d.DesignationId == designation.Id && d.Day == day)?.Note ?? "");
        ViewportPopupHandle? popup = null;
        async Task Save(bool kept)
        {
            await _store.SetAdherenceAsync(designation, day, kept, note.Text ?? "");
            popup?.Close();
            await LoadAsync();
        }
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        actions.Children.Add(Action("Kept", () => Save(true)));
        actions.Children.Add(Action("Deviated", () => Save(false)));
        actions.Children.Add(Action("Later", () => { popup?.Close(); return Task.CompletedTask; }));
        popup = ViewportPopup.Show(this, body, actions, Text(initial == false ? "Record deviation" : "Daily adherence", 20), 600, 600);
        return Task.CompletedTask;
    }

    private async Task ShowDesignationHistoryAsync()
    {
        if (!await _store.HasDesignationHistorySchemaAsync())
        {
            await DisplayAlert("Designation history", "Designation history needs a fresh sync from your primary device.", "OK");
            return;
        }
        var body = new VerticalStackLayout { Spacing = 12 };
        ViewportPopupHandle? popup = null;
        void RefreshHistory()
        {
            body.Children.Clear();
            foreach (var designation in _designations)
            {
                var stats = Stats(designation);
                var card = new VerticalStackLayout { Spacing = 5 };
                card.Children.Add(Text(designation.Scope + ": " + Safe(designation.Text), 17));
                string actual = designation.ActualEndDay.Length > 0 ? designation.ActualEndDay :
                    designation.EndDay.CompareTo(DayKey(DateTime.Today)) < 0 ? designation.EndDay : DayKey(DateTime.Today);
                string outcome = designation.Outcome.Length > 0 ? designation.Outcome :
                    designation.EndDay.CompareTo(DayKey(DateTime.Today)) < 0 ? "Completed" : "Active";
                var plannedDays = Math.Max(0, (DateTime.Parse(designation.EndDay) - DateTime.Parse(designation.StartDay)).Days + 1);
                var actualDays = Math.Max(0, (DateTime.Parse(actual) - DateTime.Parse(designation.StartDay)).Days + 1);
                card.Children.Add(Text($"{DateLabel(designation.StartDay)} – {DateLabel(designation.EndDay)} planned ({plannedDays} days) · through {DateLabel(actual)} actual ({actualDays} days) · {outcome}"));
                card.Children.Add(Text($"{stats.Kept} kept · {stats.Deviated} deviated · {stats.Unknown} unknown · longest streak {stats.Longest} days"));
                if (designation.EndReason.Length > 0) card.Children.Add(Text("Reason: " + Safe(designation.EndReason)));
                var first = DateTime.ParseExact(designation.StartDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var last = DateTime.ParseExact(actual, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                if (last >= DateTime.Today && !_adherence.Any(d => d.DesignationId == designation.Id && d.Day == DayKey(DateTime.Today)))
                    last = DateTime.Today.AddDays(-1);
                for (var date = first; date <= last; date = date.AddDays(1))
                {
                    string day = DayKey(date);
                    var record = _adherence.FirstOrDefault(d => d.DesignationId == designation.Id && d.Day == day);
                    var row = new HorizontalStackLayout { Spacing = 8 };
                    row.Children.Add(Text(DateLabel(day) + " · " + (record == null ? "Unknown" : record.Kept ? "Kept" : "Deviated"), 12));
                    if (record?.Note.Length > 0) row.Children.Add(Text(Safe(record.Note), 12));
                    if (!IsReadOnly) row.Children.Add(Link(record == null ? "Answer" : "Edit", () =>
                    { popup?.Close(); return AdherenceDialogAsync(designation, day, null); }));
                    card.Children.Add(row);
                }
                if (!IsReadOnly && InBetweenSpotService.IsFinished(designation, DateTime.Today))
                    card.Children.Add(Link("Delete", async () =>
                    {
                        int records = _adherence.Count(d => d.DesignationId == designation.Id);
                        if (!await DisplayAlert("Delete designation history",
                            $"Delete this designation and its {records} day records from history? This can't be undone.", "Delete", "Cancel")) return;
                        try
                        {
                            await _store.DeleteDesignationHistoryAsync(_username, designation.Id, records);
                            await LoadAsync();
                            RefreshHistory();
                        }
                        catch (InvalidOperationException ex)
                        {
                            await LoadAsync();
                            RefreshHistory();
                            await DisplayAlert("Designation history", Safe(ex.Message), "OK");
                        }
                    }));
                body.Children.Add(Card(card));
            }
            if (_designations.Count == 0) body.Children.Add(Text("No designation history yet."));
        }
        RefreshHistory();
        popup = ViewportPopup.Show(this, body, Action("Close", () => { popup?.Close(); return Task.CompletedTask; }),
            Text("Designation history", 20), 800, 800);
    }

    private async Task LogDesignationIdeaAsync(InBetweenDesignation designation)
    {
        if (IsReadOnly) return;
        var body = new VerticalStackLayout { Spacing = 8 };
        var idea = Field(body, "Idea", "");
        await EditorPopupAsync(body, "Log idea", async () =>
        {
            if (string.IsNullOrWhiteSpace(idea.Text)) throw new InvalidOperationException("Enter an idea.");
            await Resolve<IdeaLoggerService>().LogIdeaAsync(new IdeaLogRequest { Username = _username,
                Body = idea.Text, Title = idea.Text.Split('\n').First(line => !string.IsNullOrWhiteSpace(line)).Trim(),
                Category = "Spots" }, IdeaLogMode.Silent);
        });
    }

    private async Task OpenDesignationPromptAsync(InBetweenDesignation designation)
    {
        var prompt = (await _store.ReadAsync<QuickAccessAction>(_username))
            .FirstOrDefault(action => action.Id == designation.LinkId);
        if (prompt == null) { await DisplayAlert("Linked prompt", "This prompt is no longer available.", "OK"); return; }
        await QuickAccessMenuButton.ExecuteLinkedAsync(this, Resolve<QuickAccessActionService>(), prompt);
    }
}
