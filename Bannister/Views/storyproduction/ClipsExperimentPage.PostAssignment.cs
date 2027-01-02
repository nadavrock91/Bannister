using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private static string AssignmentSection(ClipsExperimentItem item) => ClipsExperimentService.ExperimentSectionCode(item) switch {
        "running" => "Currently Running", "completed" => "Completed", var section => SectionLabel(section) };

    private async Task<ClipsExperimentItem?> ChooseExperimentAsync(int parentId)
    {
        var candidates = await _service.GetAssignmentCandidatesAsync(_auth.CurrentUsername, parentId, _track);
        var done = new TaskCompletionSource<ClipsExperimentItem?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        async Task Choose(ClipsExperimentItem? item) {
            if (done.Task.IsCompleted) return;
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(item);
        }
        var search = MediaDialogs.StyleEditor(new Editor { Placeholder = "Search experiment number or title",
            MinimumHeightRequest = 52, AutoSize = EditorAutoSizeOption.TextChanges });
        var rows = new VerticalStackLayout { Spacing = 5 };
        void Render()
        {
            rows.Children.Clear(); string query = (search.Text ?? "").Trim();
            int count = 0;
            foreach (string section in new[] { "running", "upNext", "doEventually", "notYetRun", "notRelevant", "completed" }) {
                var matches = candidates.Where(i => ClipsExperimentService.ExperimentSectionCode(i) == section &&
                    (query.Length == 0 || _redact($"Exp {i.Number} {i.Title}").Contains(query, StringComparison.OrdinalIgnoreCase))).OrderBy(i => i.SortOrder).ThenBy(i => i.Number).ToList();
                if (matches.Count == 0) continue;
                rows.Children.Add(MediaDialogs.Label(AssignmentSection(matches[0]), ThemeKey.CardText2, 14));
                foreach (var item in matches) {
                    string title = _redact($"Exp {item.Number} · {item.Title}");
                    var label = MediaDialogs.Label(title, ThemeKey.CardText1, 15);
                    label.MaxLines = 1; label.LineBreakMode = LineBreakMode.TailTruncation;
                    label.VerticalOptions = LayoutOptions.Center; ToolTipProperties.SetText(label, title);
                    var tap = new TapGestureRecognizer(); tap.Tapped += async (_, _) => await Choose(item); label.GestureRecognizers.Add(tap);
                    var info = MediaDialogs.Button("ⓘ", ThemeKey.NeutralButtonBackground);
                    info.WidthRequest = 40; info.HeightRequest = 40; info.Padding = 0;
                    ToolTipProperties.SetText(info, "Show full title");
                    info.Clicked += async (_, _) => await MediaDialogs.NoticeAsync(this, "Experiment title", title);
                    var row = new Grid { Padding = 7, ColumnSpacing = 8, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
                    row.Add(label, 0, 0); row.Add(info, 1, 0);
                    rows.Children.Add(new Border { Padding = 0, Content = row }
                        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Border.StrokeProperty, ThemeKey.Separator));
                    count++;
                }
            }
            if (count == 0) rows.Children.Add(MediaDialogs.Label("No matching experiments.", ThemeKey.CardText2));
        }
        search.TextChanged += (_, _) => Render(); Render();
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground); cancel.Clicked += async (_, _) => await Choose(null);
        popup = ViewportPopup.Show(this, new VerticalStackLayout { Spacing = 10, Children = { search, rows } }, cancel,
            MediaDialogs.Label("Assign Experiment", ThemeKey.CardText1, 18), 640, 680);
        return await done.Task;
    }

    private async Task<bool?> AskStartAssignedExperimentAsync(ClipsExperimentItem selected)
    {
        if (selected.Status == ClipsExperimentItemStatus.Running) return false;
        string section = AssignmentSection(selected), keep = "Keep in " + section;
        string? choice = await MediaDialogs.ChooseAsync(this, "Assigned experiment",
            $"Exp {selected.Number} is in {section}. Move it to Currently Running?", "Yes", keep);
        return choice == null ? null : choice == "Yes";
    }

    private async Task AssignExistingPostsAsync(IReadOnlyList<ClipsPost> posts)
    {
        if (_service.IsReadOnly) throw new ReadOnlyDatabaseException("Assign posts on your primary device.");
        if (posts.Count == 0) return;
        string track = _track;
        var selected = await ChooseExperimentAsync(posts[0].ExperimentId);
        if (selected == null) return;
        bool? start = await AskStartAssignedExperimentAsync(selected);
        if (start == null) return;
        if (_track != track) throw new InvalidOperationException("Return to the original track before assigning posts.");
        await _service.AssignPostsAsync(_auth.CurrentUsername, track, selected.Id, posts.Select(p => p.Id).ToArray(), start.Value);
        foreach (var post in posts) { post.ExperimentItemId = selected.Id; PublishPostChange(post); }
        _selectedPostIds.Clear(); _postSelectionMode = false;
        await RefreshPostSectionsAsync();
    }

    private async Task RepairExperimentDatesAsync()
    {
        string track = _track;
        var changes = await _service.PreviewDateRepairAsync(_auth.CurrentUsername, track);
        if (changes.Count == 0) { await MediaDialogs.NoticeAsync(this, "Repair experiment dates", "No repair needed. Stored dates already match posts; experiments without dated posts are left unchanged."); return; }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add(MediaDialogs.Label($"{changes.Count} experiments in {VideoExperimentTracks.Label(track)} will get their earliest and latest post dates. Status, queues and posts stay unchanged. Previous stored dates are preserved in a repair history record.", ThemeKey.CardText1, 15));
        foreach (var change in changes) {
            body.Children.Add(MediaDialogs.Label(_redact($"Exp {change.Number} · {change.Title}"), ThemeKey.CardText1, 16));
            body.Children.Add(MediaDialogs.Label($"Current: {ClipsExperimentService.FormatDatePair(change.OldStart, change.OldEnd)}\nNew: {ClipsExperimentService.FormatDatePair(change.NewStart, change.NewEnd)} · {change.Posts} posts", ThemeKey.CardText2, 14));
        }
        ViewportPopupHandle? popup = null;
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(); };
        var apply = MediaDialogs.Button("Apply", ThemeKey.ButtonPrimaryBackground);
        apply.Clicked += async (_, _) => {
            apply.IsEnabled = cancel.IsEnabled = false;
            try {
                if (_track != track) throw new InvalidOperationException("Return to the original track before applying this repair.");
                await _service.ApplyDateRepairAsync(_auth.CurrentUsername, track, changes);
                if (popup != null) await popup.CloseAsync(); done.TrySetResult();
                await RefreshExperimentTabsAsync();
            }
            catch (Exception ex) { await StepActionErrorAsync("Could not repair experiment dates", ex); }
            finally { apply.IsEnabled = cancel.IsEnabled = true; }
        };
        popup = ViewportPopup.Show(this, body, new HorizontalStackLayout { Spacing = 8, Children = { cancel, apply } },
            MediaDialogs.Label("Repair experiment dates from posts", ThemeKey.CardText1, 18), 760, 760);
        await done.Task;
    }
}
