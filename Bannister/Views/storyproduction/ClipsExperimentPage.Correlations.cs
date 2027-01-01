using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private async Task BuildCorrelationsTabAsync(ClipsExperiment experiment)
    {
        _content.Children.Add(new Label { Text = $"Suspected correlations / {TrackLabel}", FontSize = 20,
            FontAttributes = FontAttributes.Bold }.ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        if (!_service.IsReadOnly)
        {
            var text = MediaDialogs.StyleEditor(new Editor { Placeholder = "What do you suspect?",
                MinimumHeightRequest = 100, AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14 });
            var add = MakeButton("Add suspicion", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
            add.Clicked += async (_, _) => {
                if (string.IsNullOrWhiteSpace(text.Text)) { await DisplayAlert("Suspicion required", "Enter a suspicion.", "OK"); return; }
                await ChangeCorrelationAsync(experiment.Id, () => _service.SaveCorrelationTextAsync(
                    _auth.CurrentUsername, experiment.Id, 0, text.Text));
            };
            _content.Children.Add(text); _content.Children.Add(add);
        }
        else _content.Children.Add(new Label { Text = "View only on this device. Update observations on your primary device.", FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
        var rows = await _service.GetCorrelationsAsync(_auth.CurrentUsername, experiment.Id);
        if (rows.Count == 0) _content.Children.Add(new Label { Text = "No suspicions recorded yet.", FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        foreach (var row in rows)
        {
            long total = (long)row.Happened + row.DidNotHappen;
            string ratio = total == 0 ? "Happened 0 of 0 (no observations yet)" :
                $"Happened {row.Happened:N0} of {total:N0} ({100d * row.Happened / total:0.#}%)";
            var body = new VerticalStackLayout { Spacing = 8, Children = {
                MediaDialogs.Label(_redact(row.Text), ThemeKey.CardText1, 17),
                MediaDialogs.Label(ratio, ThemeKey.CardText1, 15),
                MediaDialogs.Label($"Created {row.CreatedAtUtc.ToLocalTime():g} / Last counter update: " +
                    (row.LastCounterUpdateUtc?.ToLocalTime().ToString("g") ?? "Never"), ThemeKey.CardText2, 13) } };
            foreach (bool happened in new[] { true, false })
            {
                int count = happened ? row.Happened : row.DidNotHappen;
                string name = happened ? "Happened" : "Didn't happen";
                var counter = new Grid { ColumnSpacing = 6, ColumnDefinitions = {
                    new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) } };
                counter.Add(MediaDialogs.Label($"{name}: {count:N0}", ThemeKey.CardText1, 15), 0, 0);
                if (!_service.IsReadOnly)
                {
                    var plus = MakeButton("+", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                    var minus = MakeButton("\u2212", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                    plus.WidthRequest = minus.WidthRequest = 42;
                    plus.IsEnabled = count < int.MaxValue; minus.IsEnabled = count > 0;
                    plus.Clicked += async (_, _) => await ChangeCorrelationAsync(experiment.Id, () =>
                        _service.UpdateCorrelationCounterAsync(_auth.CurrentUsername, experiment.Id, row.Id, happened, 1, adjust: true));
                    minus.Clicked += async (_, _) => await ChangeCorrelationAsync(experiment.Id, () =>
                        _service.UpdateCorrelationCounterAsync(_auth.CurrentUsername, experiment.Id, row.Id, happened, -1, adjust: true));
                    var edit = MakeButton("Edit count", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                    edit.Clicked += (_, _) => EditCorrelationCount(row, happened, count);
                    counter.Add(plus, 1, 0); counter.Add(minus, 2, 0); counter.Add(edit, 3, 0);
                }
                body.Children.Add(counter);
            }
            if (!_service.IsReadOnly)
            {
                var edit = MakeButton("Edit text", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                edit.Clicked += async (_, _) => {
                    string? text = await MediaDialogs.TextAsync(this, "Edit suspicion", _redact(row.Text), multiline: true);
                    if (text != null) await ChangeCorrelationAsync(experiment.Id, () =>
                        _service.SaveCorrelationTextAsync(_auth.CurrentUsername, experiment.Id, row.Id, text));
                };
                var delete = MakeButton("Delete", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
                delete.Clicked += async (_, _) => {
                    if (await DisplayAlert("Delete suspicion?", _redact(row.Text), "Delete", "Cancel"))
                        await ChangeCorrelationAsync(experiment.Id, () => _service.DeleteCorrelationAsync(
                            _auth.CurrentUsername, experiment.Id, row.Id));
                };
                body.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { edit, delete } });
            }
            _content.Children.Add(MakeCard(body));
        }
    }

    private async Task ChangeCorrelationAsync(int experimentId, Func<Task> change)
    {
        if (_busy || _service.IsReadOnly) return;
        _busy = true; _trackPicker.IsEnabled = false;
        try {
            if ((await _service.GetActiveExperimentAsync(_track))?.Id != experimentId)
                throw new InvalidOperationException("Return to the original track before changing this suspicion.");
            await change();
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Correlation change failed: {ex}");
            await DisplayAlert("Could not update suspicion", _redact(ex.Message), "OK"); return;
        }
        finally { _busy = false; _trackPicker.IsEnabled = true; }
        await RefreshAsync();
    }

    private void EditCorrelationCount(ClipsSuspectedCorrelation row, bool happened, int count)
    {
        var editor = MediaDialogs.StyleEditor(new Editor { Text = count.ToString(CultureInfo.InvariantCulture),
            Keyboard = Keyboard.Numeric, MinimumHeightRequest = 60, AutoSize = EditorAutoSizeOption.TextChanges });
        var error = MediaDialogs.Label("Use digits only (0 to 2147483647).", ThemeKey.CardText2, 14);
        var body = new VerticalStackLayout { Spacing = 8, Children = { editor, error } };
        var save = MakeButton("Save count", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        var cancel = MakeButton("Cancel", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => popup?.Close();
        save.Clicked += async (_, _) => {
            string text = editor.Text ?? "";
            if (text.Length == 0 || !VideoPostLength.DigitsOnly(text) || !int.TryParse(text, out int value))
            { error.Text = "Enter a whole number from 0 to 2147483647. All pasted lines must form one valid number."; return; }
            if (popup != null) await popup.CloseAsync();
            await ChangeCorrelationAsync(row.ExperimentId, () => _service.UpdateCorrelationCounterAsync(
                _auth.CurrentUsername, row.ExperimentId, row.Id, happened, value));
        };
        popup = ViewportPopup.Show(this, body, new HorizontalStackLayout { Spacing = 8, Children = { save, cancel } },
            MediaDialogs.Label(happened ? "Happened / exact count" : "Didn't happen / exact count", ThemeKey.CardText1, 18), 500, 350);
    }
}
