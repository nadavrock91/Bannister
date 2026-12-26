using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class ExpAuditPage : ModeThemedPage
{
    private readonly Game _game;
    private readonly ExpAuditService _audit;
    private readonly ExpCalibrationService _calibration;
    private readonly DatabaseService _db;
    private readonly Func<IReadOnlyList<ExpCalibrationChange>, Task> _review;
    private readonly Func<Task> _pasteReply;
    private readonly Dictionary<int, ExpCalibrationChange> _changes = [];
    private readonly Label _status = PageText("Loading EXP audit…", 14);
    private readonly VerticalStackLayout _summary = new() { Spacing = 8 };
    private readonly VerticalStackLayout _rows = new() { Spacing = 7 };
    private readonly Picker _sort;
    private readonly Button _apply;
    private ExpAuditSnapshot? _snapshot;
    private bool _loading;

    public ExpAuditPage(Game game, ExpAuditService audit, ExpCalibrationService calibration,
        DatabaseService db, Func<IReadOnlyList<ExpCalibrationChange>, Task> review,
        Func<Task> pasteReply,
        ExpCalibrationPreview? initialPreview = null)
    {
        _game = game; _audit = audit; _calibration = calibration; _db = db;
        _review = review; _pasteReply = pasteReply;
        if (initialPreview != null)
            foreach (var change in initialPreview.Changes) _changes[change.ActivityId] = change;
        Title = "EXP audit";
        var heading = PageText("EXP audit", 24);
        heading.FontAttributes = FontAttributes.Bold;
        _sort = new Picker { Title = "Sort activities" };
        foreach (string option in new[] { "EXP", "Share", "Change", "Completions" })
            _sort.Items.Add(option);
        _sort.SelectedIndex = initialPreview == null ? 0 : 2;
        _sort.SelectedIndexChanged += (_, _) => RenderRows();
        _sort.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        var explain = Button("Explain the gap with an LLM · Copy prompt", ThemeKey.InfoButtonBackground);
        explain.Clicked += async (_, _) => await CopyExplanationAsync();
        var paste = Button("Paste explanation reply · Full calibration review", ThemeKey.InfoButtonBackground);
        paste.IsEnabled = !_db.IsReadOnly;
        paste.Clicked += async (_, _) =>
        {
            await Navigation.PopAsync();
            await _pasteReply();
        };
        _apply = Button("Apply what-if changes · normal review", ThemeKey.SuccessButtonBackground);
        _apply.IsEnabled = !_db.IsReadOnly && _changes.Count > 0;
        _apply.Clicked += async (_, _) =>
        {
            if (_db.IsReadOnly || _changes.Count == 0) return;
            var changes = _changes.Values.OrderBy(item => item.ActivityId).ToList();
            await Navigation.PopAsync();
            await _review(changes);
        };
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { explain, paste, _apply } };
        var summaryCard = (new Frame { Content = _summary, Padding = 12 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
        var content = new VerticalStackLayout { Padding = 20, Spacing = 12,
            Children = { heading, _status, summaryCard, actions, _sort, _rows } };
        Content = new ScrollView { Content = content };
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
            _status.Text = "Computing the audit from recorded awards…";
            ExpCalibrationPreview? preview = _changes.Count == 0 ? null :
                await _calibration.PreviewAsync(_game, _changes.Values.ToList(), "EXP audit what-if");
            _snapshot = await _audit.BuildAsync(_game, preview);
            _status.Text = _db.IsReadOnly ? "View only on this secondary device." :
                "What-if changes stay in memory until you send them through the normal calibration review.";
            _apply.IsEnabled = !_db.IsReadOnly && _changes.Count > 0;
            RenderSummary();
            RenderRows();
        }
        catch (Exception ex)
        {
            _status.Text = _db.IsReadOnly ? "EXP audit not available from this snapshot: " + ex.Message : ex.Message;
            _summary.Children.Clear();
            _rows.Children.Clear();
        }
        finally { _loading = false; }
    }

    private void RenderSummary()
    {
        _summary.Children.Clear();
        if (_snapshot is not { } audit) return;
        _summary.Children.Add(Card($"Current stored Lv {audit.Summary.CurrentStoredLevel} · effective Lv {audit.Summary.CurrentEffectiveLevel} · {audit.CurrentStoredExp:N0} stored EXP"));
        _summary.Children.Add(Card($"Held EXP {Math.Max(0, audit.CurrentStoredExp - audit.CurrentEffectiveExp):N0} · recorded cap-blocked awards {audit.RecordedBlockedAwardsExp:N0}"));
        if (audit.CapTotalsEstimated)
            _summary.Children.Add(Card("Cap totals are estimated from fields available in this secondary snapshot."));
        if (audit.HasProposal)
        {
            _summary.Children.Add(Card($"Projected stored Lv {audit.Summary.ProjectedStoredLevel} · effective Lv {audit.Summary.ProjectedEffectiveLevel} · {audit.ProjectedStoredExp:N0} stored EXP"));
            _summary.Children.Add(Card($"Projected held EXP {Math.Max(0, audit.ProjectedStoredExp - audit.ProjectedEffectiveExp):N0} · replay cap clamp {audit.ProjectedReplayBlockedExp:N0} estimated (not additive to recorded blocked awards)"));
        }
        _summary.Children.Add(Card(audit.Summary.Gap));
        _summary.Children.Add(Card($"Unattributed starting EXP: {audit.UnattributedExp:N0}. Activity shares use the game's stored total. Completion counters are current activity state, not reconstructed from award rows."));
        _summary.Children.Add(Card("Award types come from recorded descriptions. Multiplier cases and legacy rows are estimates; cap-blocked amounts include recorded entries and any parseable older markers."));
        if (audit.Coverage is { } coverage)
            _summary.Children.Add(Card($"Replay coverage for selected activities: {coverage.RecalculatedRows:N0} rows recalculated ({coverage.RecalculatedRecordedExp:N0} recorded EXP); {coverage.RetainedRows:N0} retained or estimated ({coverage.RetainedRecordedExp:N0} recorded EXP). Other activities remain unselected."));
        _summary.Children.Add(CardHeading("Top drivers"));
        if (audit.Summary.TopDrivers.Count == 0) _summary.Children.Add(Card("No positive EXP drivers in this comparison."));
        foreach (var driver in audit.Summary.TopDrivers)
            AddDriver(driver, audit.HasProposal);
        _summary.Children.Add(CardHeading("Largest negative contributors"));
        if (audit.Summary.NegativeDrivers.Count == 0) _summary.Children.Add(Card("None recorded."));
        foreach (var driver in audit.Summary.NegativeDrivers)
            AddDriver(driver, audit.HasProposal);
        _summary.Children.Add(CardHeading("Possible overlap · review manually"));
        if (audit.Overlaps.Count == 0) _summary.Children.Add(Card("No strong candidates from category, wording and same-day patterns."));
        foreach (var overlap in audit.Overlaps)
        {
            var group = new VerticalStackLayout { Spacing = 4,
                Children = { Card($"Combined {overlap.CombinedExp:N0} EXP · {overlap.Share:F1}% · {overlap.Evidence}") } };
            foreach (int id in overlap.ActivityIds)
                if (audit.Rows.FirstOrDefault(item => item.Activity.Id == id) is { } row)
                    group.Children.Add(ActivityNameView.Create(this, row.Activity));
            _summary.Children.Add(group);
        }
        void AddDriver(ExpAuditDriver driver, bool proposed)
        {
            var row = audit.Rows.FirstOrDefault(item => item.Activity.Id == driver.ActivityId);
            if (row == null) return;
            var group = new VerticalStackLayout { Spacing = 3,
                Children = { ActivityNameView.Create(this, row.Activity),
                    Card(proposed ? $"{driver.CurrentExp:N0} EXP · change {driver.Change:+#,0;-#,0;0}"
                        : $"{driver.CurrentExp:N0} EXP · {row.CurrentShare:F1}% share") } };
            _summary.Children.Add(group);
        }
    }

    private void RenderRows()
    {
        _rows.Children.Clear();
        if (_snapshot is not { } audit) return;
        _rows.Children.Add(PageText($"All {audit.Rows.Count} activities · sort by {_sort.SelectedItem ?? "EXP"}", 18));
        IEnumerable<ExpAuditRow> sorted = _sort.SelectedIndex switch
        {
            1 => audit.Rows.OrderByDescending(item => audit.HasProposal ? item.ProposedShare : item.CurrentShare),
            2 => audit.Rows.OrderByDescending(item => Math.Abs(item.Change)),
            3 => audit.Rows.OrderByDescending(item => item.CompletionCounter),
            _ => audit.Rows.OrderByDescending(item => Math.Abs(item.CurrentExp))
        };
        foreach (var row in sorted)
        {
            var content = new VerticalStackLayout { Spacing = 5 };
            content.Children.Add(ActivityNameView.Create(this, row.Activity));
            if (row.Activity.RewardType == "Fixed")
                content.Children.Add(Card($"Meaningful until Lv {row.Activity.MeaningfulUntilLevel} · " +
                    $"{row.Activity.ExpGain} EXP per completion · " +
                    (row.Activity.IsCustomExpOverride || !ExpAwarder.UsesMeaningfulLevelFormula(row.Activity)
                        ? "Set explicitly / legacy amount" : "Derived from level") +
                    $" · stops at {(row.Activity.StopsContributingAtLevel?.ToString() ?? "none")}"));
            content.Children.Add(Card($"{row.AwardRows:N0} recorded award rows · {row.CompletionCounter:N0} current completion counter"));
            content.Children.Add(Card($"Current {row.CurrentExp:N0} EXP · {row.CurrentShare:F1}%" +
                (audit.HasProposal ? $" → proposed {row.ProposedExp:N0} EXP · {row.ProposedShare:F1}% · change {row.Change:+#,0;-#,0;0}" : "")));
            content.Children.Add(Card($"Normal {row.NormalExp:N0} · Auto {row.AutoExp:N0} · Bonus/streak {row.BonusExp:N0} · multiplier candidates {row.MultiplierCandidateExp:N0} estimated · penalties {row.PenaltyExp:N0}"));
            content.Children.Add(Card($"Cap-blocked recorded {row.BlockedExp:N0}" +
                (audit.HasProposal ? $" · replay clamp {row.ProjectedBlockedExp:N0} estimated" : "") +
                $" · not exactly replayable {row.RetainedRows:N0} rows / {row.RetainedExp:N0} EXP estimated" +
                (row.UnselectedRows > 0 ? $" · unselected {row.UnselectedRows:N0} rows / {row.UnselectedExp:N0} EXP" : "")));
            if (!_db.IsReadOnly && !row.Activity.IsCalibrationLocked)
            {
                var whatIf = Button(_changes.ContainsKey(row.Activity.Id) ? "Edit what-if" : "Try what-if", ThemeKey.SecondaryButtonBackground);
                whatIf.Clicked += (_, _) => ShowWhatIf(row.Activity);
                content.Children.Add(whatIf);
            }
            else if (row.Activity.IsCalibrationLocked)
                content.Children.Add(Card("Locked from calibration; audit only."));
            _rows.Children.Add((new Frame { Content = content, Padding = 10 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
        }
    }

    private void ShowWhatIf(Activity activity)
    {
        _changes.TryGetValue(activity.Id, out var current);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(ActivityNameView.Create(this, activity));
        body.Children.Add(Card("Leave a field blank to keep its current value. The stop level accepts 1–100, NONE, or KEEP. Exclude from history sets this activity's recorded EXP to zero in the projection and leaves future reward settings unchanged."));
        string suggestedLevel = "Keep current";
        string suggestedCustom = "Keep current";
        if (current is { ExcludeFromHistory: false, PreserveRewardFields: false } &&
            current.RewardType == "Fixed")
        {
            string[] directive = current.FixedRewardDirective.Split(':');
            if (directive.Length == 3 && directive[0].Equals("CUSTOM", StringComparison.OrdinalIgnoreCase))
            { suggestedLevel = directive[1]; suggestedCustom = directive[2]; }
            else suggestedLevel = current.FixedRewardDirective;
        }
        var meaningful = Field("Meaningful until level (1–100)", suggestedLevel);
        var stop = Field("Stops giving EXP at level", current?.StopLevelDirective ?? "KEEP");
        var custom = Field("Custom EXP per completion", suggestedCustom);
        var exclude = new CheckBox { IsChecked = current?.ExcludeFromHistory == true };
        body.Children.Add(new HorizontalStackLayout { Spacing = 6,
            Children = { exclude, Card("Exclude this activity from history") } });
        var error = Card(""); body.Children.Add(error);
        var cancel = Button("Cancel", ThemeKey.SecondaryButtonBackground);
        var clear = Button("Clear this what-if", ThemeKey.SecondaryButtonBackground);
        var tryIt = Button("Try and update projection", ThemeKey.SuccessButtonBackground);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { cancel, clear, tryIt } };
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => popup?.Close();
        clear.Clicked += async (_, _) => { _changes.Remove(activity.Id); popup?.Close(); await LoadAsync(); };
        tryIt.Clicked += async (_, _) =>
        {
            string levelText = (meaningful.Text ?? "").Trim();
            string customText = (custom.Text ?? "").Trim();
            string stopText = (stop.Text ?? "").Trim();
            if (levelText.Length > 0 && (!int.TryParse(levelText, out int level) || level is < 1 or > 100))
            { error.Text = "Meaningful until level must be 1–100."; return; }
            if (customText.Length > 0 && !int.TryParse(customText, out _))
            { error.Text = "Custom EXP must be a whole number."; return; }
            stopText = stopText.Length == 0 ? "KEEP" : stopText.ToUpperInvariant();
            var change = new ExpCalibrationChange
            {
                ActivityId = activity.Id, ActivityName = ExpCalibrationService.ActivityDisplayName(activity),
                RewardType = activity.RewardType, PercentOfLevel = activity.PercentOfLevel,
                PercentCutoffLevel = activity.PercentCutoffLevel, Multiplier = activity.Multiplier,
                FixedRewardDirective = activity.RewardType == "Fixed"
                    ? activity.IsCustomExpOverride || !ExpAwarder.UsesMeaningfulLevelFormula(activity)
                        ? $"CUSTOM:{Math.Clamp(activity.MeaningfulUntilLevel, 1, 100)}:{activity.ExpGain}"
                        : Math.Clamp(activity.MeaningfulUntilLevel, 1, 100).ToString(CultureInfo.InvariantCulture)
                    : "NONE",
                StopLevelDirective = stopText, TargetLevel = Math.Clamp(_snapshot?.Summary.ProjectedEffectiveLevel ?? 1, 1, 100),
                Reason = "EXP audit what-if; review before applying.",
                ExcludeFromHistory = exclude.IsChecked,
                PreserveRewardFields = levelText.Length == 0 && customText.Length == 0
            };
            if (!change.ExcludeFromHistory && !change.PreserveRewardFields)
            {
                int proposedLevel = levelText.Length > 0 ? int.Parse(levelText, CultureInfo.InvariantCulture) :
                    Math.Clamp(activity.MeaningfulUntilLevel, 1, 100);
                change.RewardType = "Fixed";
                change.PercentOfLevel = 0;
                change.PercentCutoffLevel = 100;
                change.FixedRewardDirective = customText.Length > 0
                    ? $"CUSTOM:{proposedLevel}:{customText}" : proposedLevel.ToString(CultureInfo.InvariantCulture);
                if (activity.ExpGain < 0 && customText.Length == 0)
                { error.Text = "A penalty needs an explicit negative Custom EXP value."; return; }
            }
            if (change.ExcludeFromHistory || !change.PreserveRewardFields || stopText != "KEEP")
                _changes[activity.Id] = change;
            else _changes.Remove(activity.Id);
            popup?.Close();
            await LoadAsync();
        };
        popup = ViewportPopup.Show(this, body, footer, Card("EXP what-if"), 600, 720);
        Editor Field(string label, string value)
        {
            body.Children.Add(Card(label));
            var editor = (new Editor { Text = value == "Keep current" ? "" : value,
                Placeholder = value == "Keep current" ? value : "", AutoSize = EditorAutoSizeOption.TextChanges,
                MinimumHeightRequest = 48, Keyboard = Keyboard.Text })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
                .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);
            body.Children.Add(editor);
            return editor;
        }
    }

    private async Task CopyExplanationAsync()
    {
        if (_snapshot == null) return;
        try
        {
            string prompt = await _audit.BuildExplanationPromptAsync(_game, _snapshot);
            if (await ClipboardFeedback.CopyAsync(this, prompt, "EXP gap explanation prompt copied."))
                _status.Text = "Prompt copied. Paste its EXP rows into the normal Full calibration review.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private static Label PageText(string text, double size) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
    private static Label Card(string text) =>
        (new Label { Text = text, FontSize = 14, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
    private static Label CardHeading(string text) =>
        (new Label { Text = text, FontSize = 18, FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
    private static Button Button(string text, ThemeKey color) =>
        (new Button { Text = text, MinimumHeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, color)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
