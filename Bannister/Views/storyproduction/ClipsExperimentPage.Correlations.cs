using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private readonly SemaphoreSlim _correlationWrites = new(1, 1);
    private int _pendingCorrelationWrites;

    private async Task BuildCorrelationsTabAsync(ClipsExperiment experiment)
    {
        _content.Children.Add(new Label { Text = $"Suspected correlations / {TrackLabel}", FontSize = 20,
            FontAttributes = FontAttributes.Bold }.ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        var cards = new VerticalStackLayout { Spacing = 12 };
        var empty = new Label { Text = "No suspicions recorded yet.", FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
        if (!_service.IsReadOnly)
        {
            var text = MediaDialogs.StyleEditor(new Editor { Placeholder = "What do you suspect?",
                MinimumHeightRequest = 100, AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14 });
            var add = MakeButton("Add suspicion", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
            add.Clicked += async (_, _) => {
                string draft = text.Text ?? "";
                if (string.IsNullOrWhiteSpace(draft)) { await DisplayAlert("Suspicion required", "Enter a suspicion.", "OK"); return; }
                add.IsEnabled = false;
                try { await ChangeCorrelationAsync(experiment.Id, () => _service.SaveCorrelationTextAsync(
                    _auth.CurrentUsername, experiment.Id, 0, draft), saved => {
                        cards.Children.Insert(0, BuildCorrelationCard(saved, cards, empty));
                        empty.IsVisible = false;
                        if (text.Text == draft) text.Text = "";
                    }); }
                finally { add.IsEnabled = true; }
            };
            _content.Children.Add(text); _content.Children.Add(add);
        }
        else _content.Children.Add(new Label { Text = "View only on this device. Update observations on your primary device.", FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
        // Reorder retained cards only when the tab is reopened, never while tapping.
        ViewState.OnActivate = () => {
            var sorted = cards.Children.OfType<View>().OrderByDescending(v => (v.BindingContext as ClipsSuspectedCorrelation)?.UpdatedAtUtc)
                .ThenByDescending(v => (v.BindingContext as ClipsSuspectedCorrelation)?.Id).ToList();
            for (int index = 0; index < sorted.Count; index++) {
                if (ReferenceEquals(cards.Children[index], sorted[index])) continue;
                cards.Children.Remove(sorted[index]); cards.Children.Insert(index, sorted[index]);
            }
        };
        // Order is read only on tab opening/refresh. Updates never move existing cards.
        var rows = await MeasureLoadAsync("load track correlations", () => _service.GetCorrelationsAsync(_auth.CurrentUsername, experiment.Id));
        empty.IsVisible = rows.Count == 0;
        _content.Children.Add(empty); _content.Children.Add(cards);
        var renderWatch = System.Diagnostics.Stopwatch.StartNew();
        int rendered = 0;
        foreach (var row in rows) {
            cards.Children.Add(BuildCorrelationCard(row, cards, empty));
            if (++rendered % 24 == 0) await YieldLoadAsync();
        }
        _loadContext?.Record("render correlation cards", renderWatch.Elapsed.TotalMilliseconds);
    }

    private View BuildCorrelationCard(ClipsSuspectedCorrelation initial,
        VerticalStackLayout cards, Label empty)
    {
        var row = initial;
        View? card = null;
        var textLabel = MediaDialogs.Label(_redact(row.Text), ThemeKey.CardText1, 17);
        var ratio = MediaDialogs.Label("", ThemeKey.CardText1, 15);
        var dates = MediaDialogs.Label("", ThemeKey.CardText2, 13);
        var body = new VerticalStackLayout { Spacing = 8, Children = { textLabel, ratio, dates } };
        var controls = new Dictionary<bool, (Label Count, Button? Plus, Button? Minus)>();
        void Update(ClipsSuspectedCorrelation saved)
        {
            row = saved;
            if (card != null) card.BindingContext = saved;
            textLabel.Text = _redact(row.Text);
            long total = (long)row.Happened + row.DidNotHappen;
            ratio.Text = total == 0 ? "Happened 0 of 0 (no observations yet)" :
                $"Happened {row.Happened:N0} of {total:N0} ({100d * row.Happened / total:0.#}%)";
            dates.Text = $"Created {row.CreatedAtUtc.ToLocalTime():g} / Last counter update: " +
                (row.LastCounterUpdateUtc?.ToLocalTime().ToString("G") ?? "Never");
            foreach (var pair in controls)
            {
                int count = pair.Key ? row.Happened : row.DidNotHappen;
                pair.Value.Count.Text = $"{(pair.Key ? "Happened" : "Didn't happen")}: {count:N0}";
                if (pair.Value.Plus != null) pair.Value.Plus.IsEnabled = count < int.MaxValue;
                if (pair.Value.Minus != null) pair.Value.Minus.IsEnabled = count > 0;
            }
        }
        foreach (bool happened in new[] { true, false })
        {
            var counter = new Grid { ColumnSpacing = 6, ColumnDefinitions = {
                new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) } };
            var count = MediaDialogs.Label("", ThemeKey.CardText1, 15);
            counter.Add(count, 0, 0);
            Button? plus = null, minus = null;
            if (!_service.IsReadOnly)
            {
                plus = MakeButton("+", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                minus = MakeButton("\u2212", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                plus.WidthRequest = minus.WidthRequest = 42;
                plus.Clicked += async (_, _) => await ChangeCorrelationAsync(row.ExperimentId, () =>
                    _service.UpdateCorrelationCounterAsync(_auth.CurrentUsername, row.ExperimentId, row.Id, happened, 1, adjust: true), Update);
                minus.Clicked += async (_, _) => await ChangeCorrelationAsync(row.ExperimentId, () =>
                    _service.UpdateCorrelationCounterAsync(_auth.CurrentUsername, row.ExperimentId, row.Id, happened, -1, adjust: true), Update);
                var edit = MakeButton("Edit count", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                edit.Clicked += (_, _) => EditCorrelationCount(row, happened, Update);
                counter.Add(plus, 1, 0); counter.Add(minus, 2, 0); counter.Add(edit, 3, 0);
            }
            controls[happened] = (count, plus, minus);
            body.Children.Add(counter);
        }
        card = MakeCard(body);
        if (!_service.IsReadOnly)
        {
            var edit = MakeButton("Edit text", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
            edit.Clicked += async (_, _) => {
                string? text = await MediaDialogs.TextAsync(this, "Edit suspicion", _redact(row.Text), multiline: true);
                if (text != null) await ChangeCorrelationAsync(row.ExperimentId, () =>
                    _service.SaveCorrelationTextAsync(_auth.CurrentUsername, row.ExperimentId, row.Id, text), Update);
            };
            var delete = MakeButton("Delete", ThemeKey.ErrorBackground, ThemeKey.ErrorText);
            delete.Clicked += async (_, _) => {
                if (await DisplayAlert("Delete suspicion?", _redact(row.Text), "Delete", "Cancel"))
                    await ChangeCorrelationAsync(row.ExperimentId, async () => {
                        await _service.DeleteCorrelationAsync(_auth.CurrentUsername, row.ExperimentId, row.Id);
                        return row;
                    }, _ => { cards.Children.Remove(card); empty.IsVisible = cards.Children.Count == 0; });
            };
            body.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { edit, delete } });
        }
        Update(initial);
        return card;
    }

    private async Task ChangeCorrelationAsync(int experimentId, Func<Task<ClipsSuspectedCorrelation>> change,
        Action<ClipsSuspectedCorrelation> update)
    {
        if (_service.IsReadOnly) return;
        // Queue rapid clicks rather than dropping them behind the page-wide busy flag.
        _pendingCorrelationWrites++;
        await _correlationWrites.WaitAsync();
        try {
            if (_service.IsReadOnly || (await _service.GetActiveExperimentAsync(_track))?.Id != experimentId)
                throw new InvalidOperationException("Return to the original track on your primary device before changing this suspicion.");
            var saved = await change();
            update(saved); // Existing controls only: no RefreshAsync, list query or scroll operation.
        }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Correlation change failed: {ex}");
            await DisplayAlert("Could not update suspicion", _redact(ex.Message), "OK");
        }
        finally {
            _correlationWrites.Release();
            _pendingCorrelationWrites--;
        }
    }

    private void EditCorrelationCount(ClipsSuspectedCorrelation row, bool happened, Action<ClipsSuspectedCorrelation> update)
    {
        var editor = MediaDialogs.StyleEditor(new Editor { Text = (happened ? row.Happened : row.DidNotHappen).ToString(CultureInfo.InvariantCulture),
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
            save.IsEnabled = false;
            if (popup != null) await popup.CloseAsync();
            await ChangeCorrelationAsync(row.ExperimentId, () => _service.UpdateCorrelationCounterAsync(
                _auth.CurrentUsername, row.ExperimentId, row.Id, happened, value), update);
        };
        popup = ViewportPopup.Show(this, body, new HorizontalStackLayout { Spacing = 8, Children = { save, cancel } },
            MediaDialogs.Label(happened ? "Happened / exact count" : "Didn't happen / exact count", ThemeKey.CardText1, 18), 500, 350);
    }
}
