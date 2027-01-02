using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private async Task ShowVideoMenuAsync()
    {
        if (_busy || _refreshing) return;
        try {
            var choices = new List<string> { "Add ideas with Jarvis", "Manage platforms\u2026", "Custom metrics…", "Inspect experiment state\u2026" };
            if (!_service.IsReadOnly) {
                choices.Add("Context Game for this track");
                choices.Add("Log existing experiments as Ideas");
                choices.Add("Reorganize with Jarvis");
                choices.Add("Repair experiment dates from posts");
            }
            string? choice = await MediaDialogs.ChooseAsync(this, "Video Experiments", "Track: " + TrackLabel, choices.ToArray());
            if (choice == "Add ideas with Jarvis") await AddIdeasWithJarvisAsync();
            else if (choice == "Custom metrics…") await ManageCustomMetricsAsync();
            else if (choice == "Context Game for this track") await ChangeTrackContextGameAsync();
            else if (choice == "Log existing experiments as Ideas") await BackfillExperimentIdeasAsync();
            else if (choice == "Reorganize with Jarvis") await ReorganizeWithJarvisAsync();
            else if (choice == "Inspect experiment state\u2026") await InspectExperimentStateAsync();
            else if (choice == "Repair experiment dates from posts") await RepairExperimentDatesAsync();
            else if (choice != null) await ShowManagePlatformsAsync();
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Menu failed: {ex}");
            await DisplayAlert("Could not open menu", _redact(ex.Message), "OK");
        }
    }

    private async Task InspectExperimentStateAsync()
    {
        string? value = await MediaDialogs.TextAsync(this, "Inspect experiment state", "63", multiline: true);
        if (value == null) return;
        if (!int.TryParse(value.Trim(), out int number) || number <= 0) {
            await DisplayAlert("Experiment number", "Enter the displayed Exp number, such as 63.", "OK"); return;
        }
        var rows = await _service.InspectExperimentStateAsync(_auth.CurrentUsername, _track, number);
        string message = rows.Count == 0 ? "No experiment with that number was found in this track." :
            string.Join("\n\n", rows.Select(i => $"Exp {i.Number} / VE-EXP{i.Id}: {i.Title}\nStored status: {i.Status}\nQueue: {i.QueuePlacement}\nDuplicate: {i.IsDuplicate} · IsQueued: {i.IsQueued} · IsRun: {i.IsRun}\nExplicitly Not Yet Run: {i.IsExplicitlyNotYetRun}\nSeries: {i.ExperimentId} · archived series: {i.IsArchived}\nLinked Idea: {i.IdeaId?.ToString() ?? "none"}"));
        await DisplayAlert("Experiment state (read-only)", _redact(message) + "\n\nThis is the current stored state, not a record of who changed it. No data was changed.", "OK");
    }

    private async Task BackfillExperimentIdeasAsync()
    {
        if (_service.IsReadOnly) return;
        string track = _track;
        var preview = await _service.PreviewIdeaBackfillAsync(_auth.CurrentUsername, track);
        if (!await DisplayAlert("Log existing experiments", $"{preview.Pending} experiments will be logged as Ideas in {ClipsExperimentService.ExperimentIdeaCategory(track)}.\n{preview.Skipped} already linked or in Duplicates will be skipped. No EXP is awarded.", "Copy", "Cancel")) return;
        var result = await _service.BackfillIdeasAsync(_auth.CurrentUsername, track);
        await RefreshExperimentTabsAsync();
        await DisplayAlert("Ideas backfill", $"Created: {result.Created} · Skipped: {result.Skipped} · Failed: {result.Failed}", "OK");
    }

    private async Task ShowManagePlatformsAsync()
    {
        string track = _track;
        var parent = await _service.GetActiveExperimentAsync(track);
        if (parent == null) {
            await DisplayAlert("No series yet", "Create this track's initial series before managing its platforms.", "OK"); return;
        }
        var rows = new VerticalStackLayout { Spacing = 8 };
        var name = MediaDialogs.StyleEditor(new Editor { Placeholder = "Platform name", MinimumHeightRequest = 60,
            AutoSize = EditorAutoSizeOption.TextChanges });
        var add = MakeButton("Add platform", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        bool saving = false;
        async Task ChangeAsync(Func<Task> change)
        {
            if (saving) return;
            saving = true;
            try {
                if (_service.IsReadOnly) throw new ReadOnlyDatabaseException("Manage platforms on your primary device.");
                if (_track != track) throw new InvalidOperationException("Return to the original track before editing its platforms.");
                await change();
                await RefreshExperimentTabsAsync();
                await RenderAsync();
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"[Video Experiments] Platform change failed: {ex}");
                await DisplayAlert("Could not update platform", _redact(ex.Message), "OK");
            }
            finally { saving = false; }
        }
        async Task RenderAsync()
        {
            var platforms = await _service.GetPlatformsAsync(parent.Id);
            rows.Children.Clear();
            if (platforms.Count == 0) rows.Children.Add(MediaDialogs.Label("No platforms for this track.", ThemeKey.CardText2, 14));
            foreach (var platform in platforms) {
                var label = MediaDialogs.Label(_redact(platform.Name), ThemeKey.CardText1, 15);
                var row = new VerticalStackLayout { Spacing = 4, Children = { label } };
                if (!_service.IsReadOnly) {
                    var rename = MakeButton("Rename", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                    rename.Clicked += async (_, _) => {
                        var value = await MediaDialogs.TextAsync(this, "Rename platform", _redact(platform.Name), multiline: true);
                        if (value == null || value == _redact(platform.Name)) return;
                        if (string.IsNullOrWhiteSpace(value)) { await DisplayAlert("Name required", "Enter a platform name.", "OK"); return; }
                        await ChangeAsync(async () => {
                            platform.Name = value.Trim(); await _service.SavePlatformAsync(platform);
                        });
                    };
                    var remove = MakeButton("Remove", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
                    remove.Clicked += async (_, _) => {
                        if (!await DisplayAlert("Remove platform?", _redact($"Remove '{platform.Name}' and its recorded platform statistics? Posts are kept."), "Remove", "Cancel")) return;
                        await ChangeAsync(() => _service.DeletePlatformAsync(platform.Id));
                    };
                    row.Children.Add(new HorizontalStackLayout { Spacing = 6, Children = { rename, remove } });
                }
                rows.Children.Add(row);
            }
        }
        add.Clicked += async (_, _) => {
            if (string.IsNullOrWhiteSpace(name.Text)) { await DisplayAlert("Name required", "Enter a platform name.", "OK"); return; }
            string value = name.Text.Trim();
            await ChangeAsync(async () => {
                var platforms = await _service.GetPlatformsAsync(parent.Id);
                await _service.SavePlatformAsync(new ClipsExperimentPlatform { ExperimentId = parent.Id,
                    Name = value, SortOrder = platforms.Count });
                name.Text = "";
            });
        };
        var body = new VerticalStackLayout { Spacing = 12, Children = { rows } };
        if (!_service.IsReadOnly) { body.Children.Add(name); body.Children.Add(add); }
        else body.Children.Add(MediaDialogs.Label("View only on this device. Manage platforms on your primary device.", ThemeKey.CardText2, 14));
        await RenderAsync();
        ViewportPopupHandle? popup = null;
        var close = MakeButton("Done", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        close.Clicked += (_, _) => popup?.Close();
        popup = ViewportPopup.Show(this, body, close,
            MediaDialogs.Label("Manage platforms \u00b7 " + TrackLabel, ThemeKey.CardText1, 18), 560, 650);
    }
}
