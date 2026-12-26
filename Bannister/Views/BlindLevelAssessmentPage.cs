using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class BlindLevelAssessmentPage : ModeThemedPage
{
    private readonly Game _game;
    private readonly BlindLevelAssessmentService _assessments;
    private readonly ExpService _exp;
    private readonly DatabaseService _db;
    private readonly ActivityService _activities;
    private readonly Label _status = PageText("Loading evidence…", 14);
    private readonly Label _count = PageText("", 14);
    private readonly VerticalStackLayout _ladderHost = new() { Spacing = 7 };
    private readonly VerticalStackLayout _pointHost = new() { Spacing = 7 };
    private readonly VerticalStackLayout _historyHost = new() { Spacing = 7 };
    private readonly HashSet<string> _selectedPoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _copy;
    private readonly Button _paste;
    private BlindEvidenceSnapshot? _evidence;
    private BlindEvidenceSnapshot? _copiedEvidence;
    private List<string> _imageOnlyNames = [];
    private bool _loading;

    public BlindLevelAssessmentPage(Game game, BlindLevelAssessmentService assessments,
        ExpService exp, DatabaseService db, ActivityService activities)
    {
        _game = game; _assessments = assessments; _exp = exp; _db = db; _activities = activities;
        Title = "Blind level assessment";
        var heading = PageText("Assess my level (blind)", 24);
        heading.FontAttributes = FontAttributes.Bold;
        _copy = Button("Copy assessment prompt", ThemeKey.InfoButtonBackground);
        _paste = Button("Paste assessment", ThemeKey.SuccessButtonBackground);
        _copy.IsEnabled = _paste.IsEnabled = !_db.IsReadOnly;
        _copy.Clicked += async (_, _) => await CopyAsync();
        _paste.Clicked += async (_, _) => await PasteAsync();
        var checkAll = Button("Points: Check all", ThemeKey.SecondaryButtonBackground);
        var uncheckAll = Button("Points: Uncheck all", ThemeKey.SecondaryButtonBackground);
        checkAll.Clicked += (_, _) => SetAllPoints(true);
        uncheckAll.Clicked += (_, _) => SetAllPoints(false);
        var pointActions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { checkAll, uncheckAll } };
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { _copy, _paste } };
        var content = new VerticalStackLayout { Padding = 20, Spacing = 12,
            Children = { heading, _status,
                PageText("The ladder is included in full so level meanings stay comparable. Untick any Context Game or Focus points you do not want sent. The ladder itself may have been written with your old level in mind.", 14),
                _count, actions, PageText("Level meaning ladder · 10 required tiers", 18),
                _ladderHost, PageText("Evidence points", 18), pointActions, _pointHost,
                PageText("Saved assessments", 18), _historyHost } };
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
            _imageOnlyNames = (await _activities.GetActivitiesIncludingInactiveAsync(_game.Username))
                .Where(item => item.IsImageOnly && !string.IsNullOrWhiteSpace(item.Name))
                .Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(item => item.Length).ToList();
            var history = await _assessments.GetHistoryAsync(_game.Username, _game.GameId);
            RenderHistory(history);
            _copiedEvidence ??= await _assessments.GetDraftAsync(_game.Username, _game.GameId);
            _evidence = await _assessments.GetEvidenceAsync(_game,
                FocusPlacementFlow.LinkedGameId(_game.Username));
            _copy.IsEnabled = !_db.IsReadOnly;
            _paste.IsEnabled = !_db.IsReadOnly;
            _selectedPoints.Clear();
            foreach (var point in _evidence.Points) _selectedPoints.Add(point.Reference);
            RenderEvidence();
            int current = (await _exp.GetProgressAsync(_game.Username, _game.GameId)).level;
            _status.Text = $"Current Lv {current}. The prompt omits this level, EXP, activities, completion counts and previous assessments." +
                (_db.IsReadOnly ? " View only on this secondary device." : "") +
                (_copiedEvidence != null ? " Paste uses the last copied evidence snapshot." : "");
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _copy.IsEnabled = false;
        }
        finally { _loading = false; }
    }

    private void RenderEvidence()
    {
        _ladderHost.Children.Clear();
        _pointHost.Children.Clear();
        if (_evidence == null) return;
        foreach (var tier in _evidence.Ladder)
            _ladderHost.Children.Add(Card($"LV{tier.StartLevel} · {tier.Title}\nIn real life: {tier.InRealLife}\nHow it feels: {tier.HowItFeels}\nExample: {tier.Example}\nNext difference: {tier.NextDifference}"));
        foreach (var point in _evidence.Points)
        {
            var check = new CheckBox { IsChecked = _selectedPoints.Contains(point.Reference),
                IsEnabled = !_db.IsReadOnly };
            check.CheckedChanged += (_, args) =>
            {
                if (args.Value) _selectedPoints.Add(point.Reference);
                else _selectedPoints.Remove(point.Reference);
                UpdateCount();
            };
            var label = Card($"{point.Reference} · {point.Source} · ID {point.Id}\n{point.Text}");
            var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) },
                ColumnSpacing = 8 };
            row.Add(check, 0, 0);
            row.Add(label, 1, 0);
            _pointHost.Children.Add(row);
        }
        if (_evidence.Points.Count == 0) _pointHost.Children.Add(Card("No visible data points for this game in the current display mode."));
        UpdateCount();
    }

    private void SetAllPoints(bool selected)
    {
        if (_db.IsReadOnly || _evidence == null) return;
        _selectedPoints.Clear();
        if (selected)
            foreach (var point in _evidence.Points) _selectedPoints.Add(point.Reference);
        RenderEvidence();
    }

    private void UpdateCount()
    {
        if (_evidence == null) return;
        int game = _evidence.Points.Count(item => item.Source == "Context Game" && _selectedPoints.Contains(item.Reference));
        int focus = _evidence.Points.Count(item => item.Source == "Focus Context" && _selectedPoints.Contains(item.Reference));
        _count.Text = $"10 ladder tiers · {game} Context Game points · {focus} Focus Context points selected";
    }

    private async Task CopyAsync()
    {
        if (_db.IsReadOnly || _evidence == null) return;
        try
        {
            var selected = new BlindEvidenceSnapshot
            {
                GameId = _evidence.GameId, GameName = _evidence.GameName,
                CapturedAtUtc = DateTime.UtcNow, LadderVersion = _evidence.LadderVersion,
                Ladder = _evidence.Ladder.ToList(),
                Points = _evidence.Points.Where(item => _selectedPoints.Contains(item.Reference)).ToList(),
                PrivateActivityNames = _evidence.PrivateActivityNames.ToList()
            };
            if (!await ClipboardFeedback.CopyAsync(this,
                BlindLevelAssessmentService.BuildPrompt(selected), "Blind assessment prompt copied.")) return;
            await _assessments.SaveDraftAsync(_game.Username, _game.GameId, selected);
            _copiedEvidence = selected;
            _status.Text = "Prompt copied. Paste the reply here; it will be matched to this evidence snapshot.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task PasteAsync()
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        var evidence = _copiedEvidence ?? await _assessments.GetDraftAsync(_game.Username, _game.GameId);
        if (evidence == null)
        { _status.Text = "Copy an assessment prompt first so the reply has an evidence snapshot."; return; }
        var editor = (new Editor { Placeholder = "Paste the complete LEVEL and REASON reply…",
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 220 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);
        var status = Card("Paste your reply, then select Parse assessment.");
        var results = new VerticalStackLayout { Spacing = 8 };
        var body = new VerticalStackLayout { Spacing = 8, Children =
            { Card("Expected LEVEL|min|max|likely|confidence and 3–10 cited REASON rows."), editor, status, results } };
        var cancel = Button("Cancel", ThemeKey.SecondaryButtonBackground);
        var parse = Button("Parse assessment", ThemeKey.InfoButtonBackground);
        var save = Button("Save assessment", ThemeKey.SuccessButtonBackground);
        save.IsEnabled = false;
        BlindAssessmentReply? parsed = null;
        string parsedRaw = "";
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { cancel, parse, save } };
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => popup?.Close();
        editor.TextChanged += (_, _) =>
        {
            parsed = null;
            save.IsEnabled = false;
            results.Children.Clear();
            status.Text = "Reply changed. Select Parse assessment to review it.";
        };
        parse.Clicked += (_, _) =>
        {
            parsed = null;
            save.IsEnabled = false;
            results.Children.Clear();
            parsedRaw = editor.Text ?? "";
            if (!BlindLevelAssessmentService.TryParse(parsedRaw, evidence, out var reply, out string parseError))
            { status.Text = SafeDisplay(parseError, evidence.PrivateActivityNames); return; }
            parsed = reply!;
            status.Text = "Parsed successfully. Review the assessment before saving.";
            results.Children.Add(Card($"Deserved Lv {parsed.MinLevel}–{parsed.MaxLevel} · likely {parsed.LikelyLevel} · {parsed.Confidence} confidence"));
            results.Children.Add(Card($"Evidence: {evidence.Ladder.Count} ladder tiers · {evidence.Points.Count} selected points · ladder version {evidence.LadderVersion[..Math.Min(12, evidence.LadderVersion.Length)]}"));
            foreach (var reason in parsed.Reasons)
                results.Children.Add(Card(SafeDisplay($"{reason.Number}. {reason.Citations}: {reason.Text}", evidence.PrivateActivityNames)));
            foreach (var warning in parsed.Warnings)
                results.Children.Add(Card("Warning: " + SafeDisplay(warning, evidence.PrivateActivityNames)));
            save.IsEnabled = true;
        };
        save.Clicked += async (_, _) =>
        {
            if (parsed == null || parsedRaw != (editor.Text ?? "")) return;
            save.IsEnabled = parse.IsEnabled = editor.IsEnabled = false;
            try
            {
                await _assessments.SaveAsync(_game, evidence, parsed, parsedRaw);
                popup?.Close();
                await LoadAsync();
            }
            catch (Exception ex)
            {
                status.Text = SafeDisplay(ex.Message, evidence.PrivateActivityNames);
                save.IsEnabled = parse.IsEnabled = editor.IsEnabled = true;
            }
        };
        popup = ViewportPopup.Show(this, body, footer, Card("Paste and review blind assessment"), 740, 760);
    }
    private void RenderHistory(IReadOnlyList<BlindLevelAssessment> history)
    {
        _historyHost.Children.Clear();
        if (history.Count == 0)
        { _historyHost.Children.Add(Card("No assessment yet.")); return; }
        foreach (var item in history)
        {
            var show = Button("Details", ThemeKey.SecondaryButtonBackground);
            show.Clicked += (_, _) => ShowHistory(item);
            var row = new VerticalStackLayout { Spacing = 5, Children =
                { Card($"{item.CreatedAt.ToLocalTime():g} · Lv {item.MinLevel}–{item.MaxLevel} · likely {item.LikelyLevel} · {item.Confidence}"), show } };
            _historyHost.Children.Add(row);
        }
    }

    private void ShowHistory(BlindLevelAssessment item)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Card($"{item.CreatedAt.ToLocalTime():g} · deserved Lv {item.MinLevel}–{item.MaxLevel} · likely {item.LikelyLevel} · {item.Confidence} confidence"));
        List<string> snapshotPrivateNames = [];
        try
        {
            var evidence = JsonSerializer.Deserialize<BlindEvidenceSnapshot>(item.EvidenceSnapshotJson);
            if (evidence != null)
            {
                snapshotPrivateNames = evidence.PrivateActivityNames;
                body.Children.Add(Card($"Evidence snapshot: {evidence.Ladder.Count} ladder tiers · {evidence.Points.Count} points · ladder version {item.LadderVersion[..Math.Min(12, item.LadderVersion.Length)]}"));
                foreach (var point in evidence.Points)
                    body.Children.Add(Card($"{point.Reference} · {point.Source} · ID {point.Id}: {SafeDisplay(point.Text, snapshotPrivateNames)}"));
            }
            var reasons = JsonSerializer.Deserialize<List<BlindAssessmentReason>>(item.ReasonsJson) ?? [];
            foreach (var reason in reasons)
                body.Children.Add(Card($"{reason.Number}. {reason.Citations}: {SafeDisplay(reason.Text, snapshotPrivateNames)}"));
        }
        catch (JsonException) { body.Children.Add(Card("Older evidence details could not be decoded.")); }
        body.Children.Add(Card("Raw reply"));
        body.Children.Add((new Editor { Text = SafeDisplay(item.RawReply, snapshotPrivateNames), IsReadOnly = true,
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 140 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText));
        var close = Button("Close", ThemeKey.SecondaryButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => popup?.Close();
        popup = ViewportPopup.Show(this, body, close, Card("Saved blind assessment"), 760, 760);
    }

    private string SafeDisplay(string text, IEnumerable<string>? extraNames = null)
    {
        foreach (string name in _imageOnlyNames.Concat(extraNames ?? [] )
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(name => name.Length))
            text = text.Replace(name, "🔒 Private activity", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private static Label PageText(string text, double size) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
    private static Label Card(string text) =>
        (new Label { Text = text, FontSize = 14, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
    private static Button Button(string text, ThemeKey color) =>
        (new Button { Text = text, MinimumHeightRequest = 42 })
        .ThemeColor(VisualElement.BackgroundColorProperty, color)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
}
