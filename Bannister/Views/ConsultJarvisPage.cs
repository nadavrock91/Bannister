using System.Text;
using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

/// <summary>
/// Reusable LLM round trip for any page: discuss a topic with page context and data points, paste the conversation back, extract Context Game data points to a chosen game, and return an optional page recommendation. Use this instead of building a new prompt/paste/parse flow.
/// </summary>
/// <example>
/// <code>
/// await Navigation.PushAsync(new ConsultJarvisPage(new ConsultJarvisRequest(
///     Username: username, SessionKey: "my-page", Topic: "Choose a plan", Context: pageContext)));
/// </code>
/// </example>
public sealed record ConsultJarvisRequest(string Username, string SessionKey, string Topic, string Context,
    string? TargetGameId = null, string? RecommendationSchema = null,
    Func<JsonElement, string?>? ValidateRecommendation = null, Func<JsonElement, Task>? ApplyRecommendation = null,
    IReadOnlyList<int>? PointIds = null, string? EvidenceGameId = null, bool IncludeFocus = false);

/// <summary>
/// Reusable LLM round trip for any page: discuss a topic with page context and data points, paste the conversation back, extract Context Game data points to a chosen game, and return an optional page recommendation. Use this instead of building a new prompt/paste/parse flow.
/// </summary>
/// <example>
/// <code>
/// await Navigation.PushAsync(new ConsultJarvisPage(new ConsultJarvisRequest(
///     Username: username, SessionKey: "my-page", Topic: "Choose a plan", Context: pageContext)));
/// </code>
/// </example>
public sealed class ConsultJarvisPage : ModeThemedPage
{
    private readonly ConsultJarvisRequest _request;
    private readonly VerticalStackLayout _body = new() { Padding = 18, Spacing = 12 };
    private readonly Label _status = PageText("");
    private ConsultJarvisSession _draft = new();
    private Companion _persona = new();
    private CompanionInterview? _interview;
    private List<Game> _games = [];
    private List<CompanionDataPoint> _points = [];
    private Func<string, string> _redact = text => text;
    private ActivityDisplayMode _mode;
    private string _key = "";
    private bool _loading;
    private bool _initialized;
    private bool ReadOnly => ConsultJarvisFlow.Resolve<DatabaseService>(this).IsReadOnly;
    private CompanionService Service => ConsultJarvisFlow.Resolve<CompanionService>(this);
    private JsonElement? _apply;

    public ConsultJarvisPage(ConsultJarvisRequest request)
    {
        _request = request; Title = "Consult Jarvis";
        Content = new ScrollView { Content = _body };
        _body.Children.Add(_status);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loading) return;
        _loading = true;
        try
        {
            var mode = ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_request.Username);
            if (_initialized && mode == _mode) return;
            _mode = mode;
            string key = _request.SessionKey + ":" + _mode;
            if (_key != key) { _interview = null; _apply = null; }
            _key = key;
            _redact = await ConsultJarvisFlow.RedactorAsync(this, _request.Username);
            _draft = await ConsultJarvisSessionStore.ReadAsync(_request.Username, _key) ?? Fresh();
            var allGames = await ConsultJarvisFlow.GamesAsync(this, _request.Username);
            _games = GameDisplayRules.Apply(allGames, _mode);
            if (_draft.TargetGameId != null && !_games.Any(g => g.GameId == _draft.TargetGameId)) _draft.TargetGameId = null;
            try
            {
                _persona = (await Service.EnsureSinglePersonaAsync(_request.Username)).Persona;
                var byId = allGames.ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);
                _points = (await Service.GetPointsAsync(_request.Username, _persona.Id))
                    .Where(p => CompanionService.IsVisibleInDisplayMode(p, byId, _mode)).ToList();
            }
            catch (Exception ex) when (ex is not ConsultJarvisServiceException && ReadOnly)
            { _persona = new Companion { Nickname = "Context assistant" }; _points = []; }
            if (!_draft.EvidenceInitialized)
            { _draft.PointIds = _points.Select(p => p.Id).ToList(); _draft.EvidenceInitialized = true; }
            Render();
            _initialized = true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Consult Jarvis] Page initialization failed: {ex}");
            _status.Text = _redact(ex.Message);
        }
        finally { _loading = false; }
    }

    private ConsultJarvisSession Fresh() => new() { Topic = _redact(_request.Topic), Context = _redact(_request.Context),
        TargetGameId = _request.TargetGameId, SourceGame = _request.EvidenceGameId ?? "*", IncludeFocus = _request.IncludeFocus,
        PointIds = _request.PointIds?.ToList() ?? [], EvidenceInitialized = _request.PointIds != null };
    private async Task SaveAsync()
    {
        try { await ConsultJarvisSessionStore.SaveAsync(_request.Username, _key, _draft); }
        catch (Exception ex) { _status.Text = "Draft could not be saved: " + _redact(ex.Message); }
    }
    private List<CompanionDataPoint> SelectedPoints() => _points.Where(p => _draft.PointIds.Contains(p.Id) &&
        (_draft.SourceGame == "*" || (_draft.SourceGame.Length == 0 ? string.IsNullOrEmpty(p.GameId) : p.GameId == _draft.SourceGame))).ToList();

    private void Render()
    {
        _body.Children.Clear();
        _body.Children.Add(PageText("Consult Jarvis", 24)); _body.Children.Add(_status);
        _body.Children.Add(PageText(ReadOnly ? "Copy prompts and keep a local draft here. Import points and apply recommendations on the primary device." :
            "Discussion → conversation → extraction → review. Drafts are saved in app data.", 14));
        Field("Topic", _draft.Topic, value => _draft.Topic = value);
        Field("Page context", _draft.Context, value => _draft.Context = value);
        _body.Children.Add(Action("Refresh page context", async () => { _draft.Context = _redact(_request.Context); await SaveAsync(); Render(); }));
        var sourceIds = new[] { "*", "" }.Concat(_games.Select(g => g.GameId)).ToList();
        var source = Pick("Include data points from", new[] { "All visible systems", "No game" }.Concat(_games.Select(g => _redact(g.DisplayName))).ToArray(),
            Math.Max(0, sourceIds.IndexOf(_draft.SourceGame)));
        source.SelectedIndexChanged += async (_, _) => { _draft.SourceGame = sourceIds[Math.Max(0, source.SelectedIndex)]; await SaveAsync(); Render(); };
        var target = Pick("Import data points to", new[] { "No game" }.Concat(_games.Select(g => _redact(g.DisplayName))).ToArray(),
            Math.Max(0, _games.FindIndex(g => g.GameId == _draft.TargetGameId) + 1));
        target.SelectedIndexChanged += async (_, _) => { _draft.TargetGameId = target.SelectedIndex > 0 ? _games[target.SelectedIndex - 1].GameId : null; await SaveAsync(); };
        var focus = new CheckBox { IsChecked = _draft.IncludeFocus };
        focus.CheckedChanged += async (_, args) => { _draft.IncludeFocus = args.Value; await SaveAsync(); };
        _body.Children.Add(new HorizontalStackLayout { Children = { focus, PageText("Include active Focus Context (no per-point visibility)", 13) } });
        _body.Children.Add(PageText("Evidence checklist", 18));
        var all = Action("Check all visible points", async () =>
        { foreach (var p in ScopedPoints()) if (!_draft.PointIds.Contains(p.Id)) _draft.PointIds.Add(p.Id); await SaveAsync(); Render(); });
        var none = Action("Uncheck all", async () => { _draft.PointIds.Clear(); await SaveAsync(); Render(); });
        _body.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { all, none } });
        foreach (var point in ScopedPoints())
        {
            var check = new CheckBox { IsChecked = _draft.PointIds.Contains(point.Id) };
            check.CheckedChanged += async (_, args) =>
            { _draft.PointIds.Remove(point.Id); if (args.Value) _draft.PointIds.Add(point.Id); await SaveAsync(); };
            var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
            row.Add(check, 0, 0); row.Add(PageText(_redact($"DP{point.Id} · P{point.Priority} · {point.Text}"), 14), 1, 0);
            _body.Children.Add(row);
        }
        _body.Children.Add(Action("Step 1 · Copy discussion prompt", CopyDiscussionAsync));
        Field("Step 2 · Paste the complete conversation", _draft.Conversation, value => _draft.Conversation = value, 160);
        _body.Children.Add(Action("Copy extraction prompt", CopyExtractionAsync));
        Field("Paste extraction answer", _draft.Answer, value => _draft.Answer = value, 160);
        _body.Children.Add(Action("Review answer", ReviewAsync));
        if (_draft.DataSaved) _body.Children.Add(PageText("This session's data points have been saved. Start a new discussion to import more.", 14));
        _body.Children.Add(Action("Start a new discussion", async () =>
        {
            if (!await CheckModeAsync()) return;
            if (!await DisplayAlert("New discussion", "Replace this device's current draft with a new discussion?", "Start new", "Cancel")) return;
            if (!ReadOnly || _persona.Id > 0)
            {
                var gamesById = (await ConsultJarvisFlow.GamesAsync(this, _request.Username)).ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);
                _points = (await Service.GetPointsAsync(_request.Username, _persona.Id))
                    .Where(point => CompanionService.IsVisibleInDisplayMode(point, gamesById, _mode)).ToList();
            }
            _draft = Fresh(); _draft.PointIds = _request.PointIds?.Where(id => _points.Any(p => p.Id == id)).ToList() ?? _points.Select(p => p.Id).ToList(); _draft.EvidenceInitialized = true;
            _interview = null; await SaveAsync(); Render();
        }));
    }

    private IEnumerable<CompanionDataPoint> ScopedPoints() => _points.Where(p => _draft.SourceGame == "*" ||
        (_draft.SourceGame.Length == 0 ? string.IsNullOrEmpty(p.GameId) : p.GameId == _draft.SourceGame));

    private async Task<bool> CheckModeAsync()
    {
        if (ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_request.Username) == _mode)
        { _redact = await ConsultJarvisFlow.RedactorAsync(this, _request.Username); return true; }
        await DisplayAlert("Display mode changed", "Reopen this discussion to load the draft for the current display mode.", "OK"); return false;
    }

    private async Task CopyDiscussionAsync()
    {
        if (!await CheckModeAsync()) return;
        var text = new StringBuilder();
        text.AppendLine($"Discuss this topic with me: {_draft.Topic}\n{_draft.Context}");
        text.AppendLine("Ask me useful questions one at a time, then discuss alternatives, constraints and tradeoffs with me. Do not assume facts without evidence. Do not repeat facts already stated below.");
        text.AppendLine("Existing Context Game data points:");
        foreach (var p in SelectedPoints()) text.AppendLine($"DP{p.Id} [priority {p.Priority}]: {p.Text}");
        if (_draft.IncludeFocus)
        {
            text.AppendLine("Focus Context, current ordered strategy (context only; do not change it in this flow):");
            foreach (var p in await ConsultJarvisFlow.Resolve<FocusContextService>(this).GetPointsOrEmptyAsync(_request.Username))
                text.AppendLine($"FC{p.Id}: {p.Text}");
        }
        text.AppendLine("References such as [PRIVATE_REF:123] identify private activities; never infer or supply their names.");
        _draft.DiscussionPrompt = _redact(text.ToString());
        await SaveAsync(); await ClipboardFeedback.CopyAsync(this, _draft.DiscussionPrompt, "Discussion prompt copied.");
    }

    private async Task<CompanionInterview> InterviewAsync()
    {
        if (_interview != null) return _interview;
        if (_draft.InterviewId > 0)
            _interview = (await Service.GetInterviewsAsync(_request.Username, _persona.Id)).FirstOrDefault(i => i.Id == _draft.InterviewId);
        return _interview ??= new CompanionInterview { Username = _request.Username, CompanionId = _persona.Id, VisibilityMode = _mode.ToString() };
    }

    private async Task CopyExtractionAsync()
    {
        if (!await CheckModeAsync()) return;
        if (string.IsNullOrWhiteSpace(_draft.Conversation)) throw new InvalidOperationException("Paste the conversation first.");
        if (_draft.DataSaved) throw new InvalidOperationException("Start a new discussion before replacing a saved conversation.");
        var interview = await InterviewAsync();
        await ConsultJarvisFlow.Engine(this, _request.Username).CaptureConversationAsync(_persona, interview, _draft.Topic, _draft.Conversation);
        _draft.InterviewId = interview.Id;
        var prompt = CompanionService.BuildExtractionPrompt(_persona, interview, SelectedPoints(), _games);
        prompt += "\nDiscussion topic and page context:\n" + _draft.Topic + "\n" + _draft.Context;
        if (_request.RecommendationSchema != null)
            prompt += "\nAdditional page recommendation requirements and example:\n" + _request.RecommendationSchema +
                "\nAfter the data-point lines, return the recommendation in exactly this section, replacing the placeholder with one valid JSON object:\nBEGIN RECOMMENDATION\n<JSON object matching the requirements above>\nEND RECOMMENDATION\nUse double quotes, JSON arrays and numbers; no comments or trailing commas. Do not put explanations or data-point changes in the JSON block.";
        await SaveAsync(); await ClipboardFeedback.CopyAsync(this, _redact(prompt), "Extraction prompt copied.");
    }

    private async Task ReviewAsync()
    {
        if (!await CheckModeAsync()) return;
        await SaveAsync(); _apply = null;
        var options = new ConsultJarvisReviewOptions { ChooseTarget = true, TargetGameId = _draft.TargetGameId,
            TargetChanged = id => { _draft.TargetGameId = id; _ = SaveAsync(); }, ReadOnly = ReadOnly || _draft.DataSaved,
            AllowEmpty = _request.RecommendationSchema != null,
            PointScope = p => p.Status == "active" && SelectedPoints().Any(selected => selected.Id == p.Id),
            BeforeApply = async () =>
            {
                if (_draft.DataSaved) throw new InvalidOperationException("This session was already imported.");
                var interview = await InterviewAsync();
                if (interview.Id == 0) throw new InvalidOperationException("Copy the extraction prompt before importing its answer.");
                var stored = (await Service.GetInterviewsAsync(_request.Username, _persona.Id)).FirstOrDefault(i => i.Id == interview.Id);
                if (stored == null || !string.IsNullOrEmpty(stored.Notes)) throw new InvalidOperationException("This interview was already applied or removed.");
            } };
        if (_request.RecommendationSchema != null)
        {
            var card = new VerticalStackLayout { Spacing = 8 };
            card.Children.Add(CardText("Page recommendation", 18));
            if (ConsultJarvisSessionStore.TryRecommendation(_draft.Answer, out var recommendation, out string error))
            {
                recommendation = ConsultJarvisSessionStore.RedactRecommendation(recommendation, _redact);
                string? validation;
                try { validation = _request.ValidateRecommendation?.Invoke(recommendation); }
                catch (Exception ex) { validation = "Recommendation validation failed: " + _redact(ex.Message); }
                card.Children.Add(CardText(_redact(JsonSerializer.Serialize(recommendation, new JsonSerializerOptions { WriteIndented = true })), 14));
                if (validation != null) card.Children.Add(CardText(validation, 14));
                var apply = Action("Apply recommendation · review in the page form", async () =>
                { _apply = recommendation; if (options.CloseAsync != null) await options.CloseAsync(); });
                apply.IsEnabled = !ReadOnly && validation == null && _request.ApplyRecommendation != null;
                card.Children.Add(apply);
            }
            else card.Children.Add(CardText(error, 14));
            options.Recommendation = new Border { Content = card, Padding = 12 }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Border.StrokeProperty, ThemeKey.Separator);
        }
        var result = await ConsultJarvisFlow.Engine(this, _request.Username).ReviewAndApplyExtractionAsync(
            _persona, await InterviewAsync(), _draft.Topic, _games, _draft.Answer, options);
        if (result != null) { _draft.DataSaved = true; await SaveAsync(); Render(); }
        else if (_apply == null) Render();
        if (_apply is { } chosen && _request.ApplyRecommendation != null)
        {
            await Navigation.PopAsync();
            await _request.ApplyRecommendation(chosen);
        }
    }

    private void Field(string title, string value, Action<string> changed, double height = 65)
    {
        _body.Children.Add(PageText(title, 15));
        var editor = new Editor { Text = _redact(value), AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = height }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        editor.TextChanged += async (_, _) =>
        {
            string text = _redact(editor.Text ?? "");
            if (text != editor.Text) { editor.Text = text; return; }
            changed(text); await SaveAsync();
        };
        _body.Children.Add(editor);
    }
    private Picker Pick(string title, string[] values, int index)
    {
        _body.Children.Add(PageText(title, 15));
        var picker = new Picker { Title = title, ItemsSource = values, SelectedIndex = index }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        _body.Children.Add(picker); return picker;
    }
    private Button Action(string title, Func<Task> work)
    {
        var button = new Button { Text = title, MinimumHeightRequest = 44 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) => { button.IsEnabled = false; try { await work(); } catch (Exception ex) { _status.Text = _redact(ex.Message); } finally { button.IsEnabled = true; } };
        return button;
    }
    private static Label PageText(string text, double size = 14) => new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap }
        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
    private static Label CardText(string text, double size) => new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap }
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
}
