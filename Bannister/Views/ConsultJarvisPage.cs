using System.Text;
using System.Text.Json;
using System.Diagnostics;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

/// <summary>A draft-backed caller choice whose instructions apply to every prompt route.</summary>
public sealed record ConsultJarvisInputChoice(string Label, IReadOnlyList<ConsultJarvisChoice> Choices,
    string DefaultValue, Func<string, string> Instructions);
public sealed record ConsultJarvisParsedResponse(JsonElement? Value, string? Error = null);
/// <summary>An existing caller import format, adapted into the shared recommendation review.</summary>
public sealed record ConsultJarvisResponseFormat(string Instructions, Func<string, ConsultJarvisParsedResponse> Parse);
/// <summary>Optional editable input text; Id is stable within the caller's InputSnippetScope.</summary>
public sealed record ConsultJarvisInputSnippet(string Id, string Label, string Text, bool DefaultEnabled = false);

/// <summary>
/// Reusable LLM round trip for any page: discuss a topic with page context and data points, paste the conversation back, extract Context Game data points to a chosen game, and return an optional page recommendation. Use this instead of building a new prompt/paste/parse flow.
/// </summary>
/// <example>
/// <code>
/// await Navigation.PushAsync(new ConsultJarvisPage(new ConsultJarvisRequest(
///     Username: username, SessionKey: "my-page", Topic: "Choose a plan", Context: pageContext)));
/// </code>
/// </example>
/// <remarks>Supply EvidenceProvider for caller-owned, visibility-filtered sections. Context Game evidence is opt-in via AllowEvidence.
/// Use OpenAsync with Presentation = Quick for a sheet, or Instant with an InlineHost for automatic copying and inline review.
/// RequireInput keeps the input editor before Copy; InputSettingsScope remembers guidance per caller and track.
/// InputSnippets adds optional editable lines; use a stable InputSnippetScope to share checkbox choices across sessions.</remarks>
public sealed record ConsultJarvisRequest(string Username, string SessionKey, string Topic, string Context,
    string? TargetGameId = null, string? RecommendationSchema = null,
    Func<JsonElement, string?>? ValidateRecommendation = null, Func<JsonElement, Task>? ApplyRecommendation = null,
    IReadOnlyList<int>? PointIds = null, string? EvidenceGameId = null, bool IncludeFocus = false,
    Func<Task<string>>? LoadContext = null,
    Func<JsonElement, IReadOnlyList<string>>? FormatRecommendation = null,
    Func<JsonElement, Task>? SaveRecommendation = null,
    string ApplyRecommendationLabel = "Apply recommendation · review in the page form",
    string SaveRecommendationLabel = "Save recommendation",
    Func<JsonElement, Task<bool>>? TryApplyRecommendation = null,
    Func<JsonElement, Task<bool>>? TrySaveRecommendation = null,
    ConsultJarvisRecommendationList? RecommendationList = null,
    // Highlight the direct route without removing discussion. Disable evidence for
    // recommendation-only tasks; this also prevents restored drafts including it.
    bool PreferDirect = false, string? DirectInstructions = null, bool AllowEvidence = false,
    Func<ConsultJarvisEvidenceQuery, Task<ConsultJarvisLinkedEvidence>>? EvidenceProvider = null,
    ConsultJarvisPresentation Presentation = ConsultJarvisPresentation.Full,
    string? InputTitle = null, string InitialInput = "", bool RequireInput = false,
    string? ContextLinkScope = null, Func<Task<IReadOnlyList<ContextGameDataLink>>>? AutomaticContextLinks = null,
    string EvidenceVersion = "", ConsultJarvisInputChoice? InputChoice = null,
    // Caller owns atomic Apply-time artifact/session logging; review does not persist an interview.
    Func<JsonElement, ConsultJarvisSession, Task<bool>>? TryApplySessionRecommendation = null,
    ContentView? InlineHost = null, bool RestoreInstantDraft = false, bool RememberInput = false,
    Func<bool>? InlineIsActive = null, string? InstantTaskLabel = null, string? InputSettingsScope = null,
    bool AllowDiscussion = true, ConsultJarvisResponseFormat? ResponseFormat = null, bool InputBeforeCopy = false,
    IReadOnlyList<ConsultJarvisInputSnippet>? InputSnippets = null, string? InputSnippetScope = null,
    bool OfferDiscussFirst = false, string? DiscussionInstructions = null, string? ExtractionInstructions = null);

/// <summary>
/// Reusable LLM round trip for any page: discuss a topic with page context and data points, paste the conversation back, extract Context Game data points to a chosen game, and return an optional page recommendation. Use this instead of building a new prompt/paste/parse flow.
/// </summary>
/// <example>
/// <code>
/// await Navigation.PushAsync(new ConsultJarvisPage(new ConsultJarvisRequest(
///     Username: username, SessionKey: "my-page", Topic: "Choose a plan", Context: pageContext)));
/// </code>
/// </example>
public sealed partial class ConsultJarvisPage : ModeThemedPage
{
    private readonly ConsultJarvisRequest _request;
    private readonly VerticalStackLayout _body = new() { Padding = 18, Spacing = 12 };
    private readonly Label _status = PageText("");
    private readonly Grid _popupHost = new();
    private readonly Label _actionProgress = PageText("");
    private readonly ActivityIndicator _actionSpinner = new() { WidthRequest = 22, HeightRequest = 22, IsVisible = false };
    private bool _actionRunning;
    private string _actionStage = "idle";
    private readonly Label _loadingStep = PageText("Loading session...", 16);
    private readonly ProgressBar _progress = new();
    private readonly ActivityIndicator _spinner = new() { IsRunning = true };
    private readonly VerticalStackLayout _loadingPanel = new() { Spacing = 10 };
    private Button _retry = null!;
    private const int EvidencePageSize = 30;
    private int _evidencePage = 1;
    private int _evidenceTotal;
    private Dictionary<int, string> _evidenceText = [];
    private CancellationTokenSource? _saveDelay;
    private readonly SemaphoreSlim _draftWrites = new(1, 1);
    private readonly Stopwatch _shellWatch = Stopwatch.StartNew();
    private bool _reportedShell;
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
    private bool _saveRecommendation;
    private DateTime? _restoredAt;
    private int _renderVersion;

    public ConsultJarvisPage(ConsultJarvisRequest request)
    {
        using var timing = new ConsultJarvisTiming("page constructor");
        _request = request; Title = "Consult Jarvis";
        _progress.ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.ButtonPrimaryBackground);
        _spinner.ThemeColor(ActivityIndicator.ColorProperty, ThemeKey.PageText1);
        _retry = Action("Retry", InitializeAsync); _retry.IsVisible = false;
        _loadingPanel.Children.Add(_loadingStep); _loadingPanel.Children.Add(_progress);
        _loadingPanel.Children.Add(_spinner); _loadingPanel.Children.Add(_retry);
        _body.IsVisible = false;
        // Keep an overlay host from construction. Opening a confirmation or toast must
        // never detach and reattach the editors or cancel the pending privacy choice.
        var layout = new Grid { Padding = 16, RowSpacing = 10,
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        layout.Add(PageText("Consult Jarvis", 24), 0, 0);
        layout.Add(new ScrollView { Content = new VerticalStackLayout { Spacing = 12,
            Children = { _loadingPanel, _body } } }, 0, 1);
        _actionSpinner.ThemeColor(ActivityIndicator.ColorProperty, ThemeKey.PageText1);
        var activity = new HorizontalStackLayout { Spacing = 8, Children = { _actionSpinner, _actionProgress } };
        layout.Add(new VerticalStackLayout { Spacing = 4, Children = { activity, _status } }, 0, 2);
        _popupHost.Children.Add(layout);
        Content = _popupHost;
        _loadingStep.Loaded += (_, _) =>
        {
            if (_reportedShell) return;
            _reportedShell = true;
            Debug.WriteLine($"[Consult Jarvis timing] loading shell Loaded: {_shellWatch.Elapsed.TotalMilliseconds:F1} ms since construction");
        };
        timing.Info("shell constructed; no database, prompt or image loading in constructor");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await InitializeAsync();
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        ClosePrivacyChoice(null);
        _saveDelay?.Cancel();
        if (_initialized) await SaveAsync();
    }

    private void Loading(string step, double progress)
    {
        _body.IsVisible = false; _loadingPanel.IsVisible = true; _retry.IsVisible = false;
        _spinner.IsRunning = true; _spinner.IsVisible = true;
        _progress.IsVisible = true; _progress.Progress = progress;
        _loadingStep.Text = $"Step {Math.Clamp((int)Math.Round(progress * 6) + 1, 1, 6)} of 6: {step}";
    }

    private void LoadError(Exception ex)
    {
        LogFailure("Loading", ex);
        _body.IsVisible = false; _loadingPanel.IsVisible = true;
        _spinner.IsRunning = false; _spinner.IsVisible = false; _progress.IsVisible = false;
        _loadingStep.Text = "Consult Jarvis could not finish loading. Please retry.";
        _status.Text = ex is ConsultJarvisServiceException || ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase)
            ? SafeError(ex) : "Loading failed. Your saved draft has been kept.";
        _retry.IsVisible = true;
    }

    private async Task InitializeAsync()
    {
        if (_loading) return;
        _loading = true;
        using var timing = new ConsultJarvisTiming(_request.SessionKey == "in-between-designation" ? "designation open" :
            _request.SessionKey.StartsWith("context-game-interview", StringComparison.Ordinal) ? "Context interview open" : "page open");
        try
        {
            var mode = ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_request.Username);
            if (_initialized && mode == _mode) return;
            Loading("Loading session...", 0);
            // Yield one frame before dispatching any I/O or CPU work.
            await Task.Delay(16);
            _mode = mode;
            string key = _request.SessionKey + ":" + _mode;
            if (_key != key) { _interview = null; _apply = null; }
            _key = key;
            var saved = await timing.MeasureAsync("session draft load", () => Task.Run(() =>
                ConsultJarvisSessionStore.ReadAsync(_request.Username, _key)));
            // The former general Context Game entry reused one key across target filters.
            // Recover its draft only when it belongs to this exact target/evidence scope.
            if (saved == null && _request.SessionKey.StartsWith("context-game-interview:filter:", StringComparison.Ordinal))
            {
                var legacy = await ConsultJarvisSessionStore.ReadAsync(_request.Username, "context-game-interview:" + _mode);
                if (legacy?.TargetGameId == _request.TargetGameId && legacy?.SourceGame == (_request.EvidenceGameId ?? "*")) saved = legacy;
            }
            if (saved?.FinishedAtUtc != null || saved?.DataSaved == true) saved = null;
            _restoredAt = saved != null && (saved.WizardInitialized || saved.UsedDirectPrompt || !string.IsNullOrEmpty(saved.DiscussionPrompt) || !string.IsNullOrEmpty(saved.Input) || !string.IsNullOrEmpty(saved.Conversation) || !string.IsNullOrEmpty(saved.Answer)) ? saved.UpdatedAtUtc : null;
            _draft = saved ?? Fresh();
            if (saved == null && RemembersInput) {
                var input = await ConsultJarvisSessionStore.ReadInputAsync(_request.Username, InputSettingsKey);
                if (input != null) {
                    if (string.IsNullOrWhiteSpace(_request.InitialInput)) _draft.Input = input.Input;
                    _draft.InputChoice = input.Choice;
                    if (ConsultJarvisSnippetText.Normalize(_draft.Input) == ConsultJarvisSnippetText.Normalize(input.Input))
                        _draft.InputSnippetInsertions = input.SnippetInsertions?.ToList() ?? [];
                }
            }
            if (!_request.AllowEvidence) {
                _draft.ExpandEvidence = false;
                _draft.SelectAllEvidence = false; _draft.PointIds.Clear(); _draft.ExcludedPointIds.Clear();
            }
            Loading("Preparing privacy...", 0.15);
            _redact = await timing.MeasureAsync("privacy snapshot", () => ConsultJarvisFlow.RedactorAsync(this, _request.Username));
            if (saved == null && _request.LoadContext != null)
            {
                Loading("Preparing page context...", 0.25);
                _draft.Context = await timing.MeasureAsync("page context generation", _request.LoadContext);
            }
            await timing.MeasureAsync("redact saved fields", () => Task.Run(() =>
            {
                _draft.Topic = _redact(_draft.Topic); _draft.Context = _redact(_draft.Context);
                _draft.Conversation = _redact(_draft.Conversation); _draft.Answer = _redact(_draft.Answer);
                SetCallerInput(_redact(_draft.Input));
                _draft.InputSnippetInsertions = _draft.InputSnippetInsertions.Select(e => e with { Text = _redact(e.Text) }).ToList();
                return true;
            }));
            if (InitializeInputSnippets()) await SaveAsync();
            await LoadLinkedEvidenceAsync(refresh: IsInstant);
            Loading("Loading systems...", 0.35);
            bool recommendationOnly = IsInstant && _request.TryApplySessionRecommendation != null && !_request.AllowEvidence && (_request.RecommendationSchema != null || _request.ResponseFormat != null) && !FocusEvidenceRequested;
            var allGames = recommendationOnly ? new List<Game>() : await timing.MeasureAsync("game metadata query", () => Task.Run(() => ConsultJarvisFlow.GamesAsync(this, _request.Username)));
            _games = GameDisplayRules.Apply(allGames, _mode);
            if (_draft.SourceGame is not ("*" or "") && !_games.Any(g => g.GameId == _draft.SourceGame))
                _draft.SourceGame = "*";
            timing.Info($"game metadata={allGames.Count}; visible={_games.Count}; image/thumbnail decodes=0; Focus Context deferred until Copy");
            if (_draft.TargetGameId != null && !_games.Any(g => g.GameId == _draft.TargetGameId)) _draft.TargetGameId = null;
            Loading("Loading Context Game...", 0.5);
            try
            {
                _persona = recommendationOnly ? new Companion { Nickname = "Context assistant" } :
                    (await timing.MeasureAsync("Context Game persona", () => Task.Run(() => Service.EnsureSinglePersonaAsync(_request.Username)))).Persona;
                timing.Info($"persona avatar bytes read={_persona.AvatarImage?.Length ?? 0}; avatar not decoded or displayed");
            }
            catch (Exception ex) when (ex is not ConsultJarvisServiceException && ReadOnly)
            { LogFailure("Read-only Context Game data", ex); _persona = new Companion { Nickname = "Context assistant" }; }
            if (!_draft.EvidenceInitialized)
            { _draft.SelectAllEvidence = _request.PointIds == null; _draft.EvidenceInitialized = true; }
            await FetchEvidenceAsync(1, timing);
            if (ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_request.Username) != _mode)
                throw new InvalidOperationException("Display mode changed during loading.");
            timing.Measure("build controls and evidence rows", Render);
            _initialized = true; _status.Text = "";
        }
        catch (Exception ex) { _initialized = false; LoadError(ex); }
        finally { _loading = false; }
    }

    private bool ContextEvidenceRequested => _request.AllowEvidence && (RequestedEvidenceIds == null || RequestedEvidenceIds.Count > 0);
    private bool FocusEvidenceRequested => _draft.IncludeFocus;

    private IReadOnlyList<int>? RequestedEvidenceIds => _draft.ExpandEvidence ? null : _request.PointIds;

    private async Task FetchEvidenceAsync(int page, ConsultJarvisTiming timing)
    {
        Loading("Loading data points...", 0.65);
        if (!_request.AllowEvidence) { _points = []; _evidenceTotal = 0; _evidenceText = []; return; }
        var result = _persona.Id == 0 ? (Points: new List<CompanionDataPoint>(), Total: 0) :
            await timing.MeasureAsync("scoped evidence query", () => Task.Run(() => Service.GetConsultEvidencePageAsync(
                _request.Username, _persona.Id, _mode, _draft.SourceGame, page, EvidencePageSize, RequestedEvidenceIds)));
        _points = result.Points; _evidenceTotal = result.Total;
        await RefreshEvidencePrivacyAsync(timing);
        _evidencePage = Math.Clamp(page, 1, Math.Max(1, (_evidenceTotal + EvidencePageSize - 1) / EvidencePageSize));
        timing.Info($"points fetched={_points.Count}; matching={_evidenceTotal}; systems in page={_points.Select(p => p.GameId).Distinct().Count()}; scoped={_draft.SourceGame != "*"}; restricted IDs={RequestedEvidenceIds?.Count ?? -1}");
        Loading($"Preparing evidence ({_points.Count} of {_evidenceTotal})...", 0.85);
        _evidenceText = await timing.MeasureAsync("visibility-filtered evidence redaction", () => Task.Run(() =>
            _points.ToDictionary(p => p.Id, p => _redact($"DP{p.Id} / P{p.Priority}: {p.Text}"))));
    }

    private async Task LoadEvidenceAsync(int page)
    {
        if (_loading) { Notice("Evidence is still loading. Please wait before changing pages."); return; }
        _loading = true;
        using var timing = new ConsultJarvisTiming("evidence page/filter");
        try
        {
            await FetchEvidenceAsync(page, timing);
            if (ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_request.Username) != _mode)
                throw new InvalidOperationException("Display mode changed during loading.");
            timing.Measure("build evidence UI", Render);
        }
        catch (Exception ex) { _initialized = false; LoadError(ex); }
        finally { _loading = false; }
    }

    private ConsultJarvisSession Fresh() => new() { Topic = _redact(_request.Topic), Context = _redact(_request.Context), Input = _redact(_request.InitialInput),
        InlinePending = IsInstant || _request.InlineHost != null,
        TargetGameId = _request.TargetGameId, SourceGame = _request.EvidenceGameId ?? "*", IncludeFocus = _request.IncludeFocus,
        PointIds = _request.PointIds?.ToList() ?? [], SelectAllEvidence = _request.PointIds == null, EvidenceInitialized = true };
    private async Task<bool> SaveAsync()
    {
        await _draftWrites.WaitAsync();
        try {
            var snapshot = _draft.Snapshot(); var key = _key; var inputKey = InputSettingsKey;
            await Task.Run(async () => {
                await ConsultJarvisSessionStore.SaveAsync(_request.Username, key, snapshot);
                if (RemembersInput) await ConsultJarvisSessionStore.SaveInputAsync(_request.Username, inputKey, new(snapshot.Input, snapshot.InputChoice, snapshot.InputSnippetInsertions));
            });
            return true;
        }
        catch (Exception ex) { LogFailure("Save draft", ex); _status.Text = "Draft could not be saved: " + SafeError(ex); return false; }
        finally { _draftWrites.Release(); }
    }
    private async Task<List<CompanionDataPoint>> SelectedPointsAsync(ConsultJarvisTiming timing)
    {
        var selected = new List<CompanionDataPoint>();
        if (!ContextEvidenceRequested) return selected;
        IReadOnlyList<int>? ids = _draft.SelectAllEvidence ? RequestedEvidenceIds :
            (RequestedEvidenceIds == null ? _draft.PointIds.ToArray() : _draft.PointIds.Intersect(RequestedEvidenceIds).ToArray());
        var excluded = _draft.ExcludedPointIds.ToHashSet();
        int page = 1, total;
        do
        {
            var result = await timing.MeasureAsync("selected evidence prompt batch", () => Task.Run(() =>
                Service.GetConsultEvidencePageAsync(_request.Username, _persona.Id, _mode, _draft.SourceGame, page, 200, ids)));
            total = result.Total;
            selected.AddRange(result.Points.Where(p => !_draft.SelectAllEvidence || !excluded.Contains(p.Id)));
            page++;
        } while ((page - 1) * 200 < total);
        timing.Info($"prompt points={selected.Count}; systems={selected.Select(p => p.GameId).Distinct().Count()}");
        return selected.Where(p => !_linkedContextPointIds.Contains(p.Id)).ToList();
    }

    private void Render()
    {
        if (IsInstant) { RenderInstant(); return; }
        if (IsQuick) { RenderQuick(); return; }
        RenderWizard();
    }

    private void RenderIncluded()
    {
        _draft.DirectCopiedCharacters = _draft.DiscussionCopiedCharacters = _draft.ExtractionCopiedCharacters = 0;
        Field("Topic", _draft.Topic, value => _draft.Topic = value);
        Field("Page context", _draft.Context, value => _draft.Context = value);
        RenderInputChoice();
        if (_request.InputTitle != null || HasInputSnippets) RenderCallerInput(160, true);
        RenderLinkedEvidence();
        _body.Children.Add(Action("Refresh page context", async () =>
        {
            using var timing = new ConsultJarvisTiming("refresh page context");
            string context = _request.LoadContext == null ? _request.Context : await timing.MeasureAsync("page context generation", _request.LoadContext);
            _draft.Context = await Task.Run(() => _redact(context)); await SaveAsync(); Render();
        }));
        if (_request.AllowEvidence) {
            var sourceIds = new[] { "*", "" }.Concat(_games.Select(g => g.GameId)).ToList();
            var source = Pick("Use data points from", new[] { "All visible systems", "No game" }.Concat(_games.Select(g => _redact(g.DisplayName))).ToArray(),
                Math.Max(0, sourceIds.IndexOf(_draft.SourceGame)));
            source.SelectedIndexChanged += async (_, _) => { _draft.SourceGame = sourceIds[Math.Max(0, source.SelectedIndex)]; await SaveAsync(); await LoadEvidenceAsync(1); };
            var target = Pick("Save new data points to", new[] { "No game" }.Concat(_games.Select(g => _redact(g.DisplayName))).ToArray(),
                Math.Max(0, _games.FindIndex(g => g.GameId == _draft.TargetGameId) + 1));
            target.SelectedIndexChanged += async (_, _) => { _draft.TargetGameId = target.SelectedIndex > 0 ? _games[target.SelectedIndex - 1].GameId : null; await SaveAsync(); };
            _body.Children.Add(PageText($"Evidence checklist / {_evidenceTotal} matching points", 18));
            _body.Children.Add(_evidencePrivacyNotice);
            if (_visibility.Hidden > 0)
                _body.Children.Add(Action(_mode == ActivityDisplayMode.PublicOnly ? "Switch to Private / All" : "Switch to Public / All", SwitchPrivacyModeAsync));
            _focusPrivacyNotice.IsVisible = _draft.IncludeFocus;
            _body.Children.Add(_focusPrivacyNotice);
            if (_request.PointIds != null)
            {
                var expand = new CheckBox { IsChecked = _draft.ExpandEvidence };
                expand.CheckedChanged += async (_, args) => { _draft.ExpandEvidence = args.Value; await SaveAsync(); await LoadEvidenceAsync(1); };
                _body.Children.Add(new HorizontalStackLayout { Children = { expand, PageText("Show all points in the chosen system", 14) } });
            }
            var all = Action("Check all matching points", async () =>
            { _draft.SelectAllEvidence = true; _draft.ExcludedPointIds.Clear(); _draft.PointIds.Clear(); await SaveAsync(); Render(); });
            var none = Action("Uncheck all", async () =>
            { _draft.SelectAllEvidence = false; _draft.PointIds.Clear(); _draft.ExcludedPointIds.Clear(); await SaveAsync(); Render(); });
            _body.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { all, none } });
            var checkedIds = _draft.PointIds.ToHashSet(); var excludedIds = _draft.ExcludedPointIds.ToHashSet();
            foreach (var point in _points)
            {
                var check = new CheckBox { IsChecked = _draft.SelectAllEvidence ? !excludedIds.Contains(point.Id) : checkedIds.Contains(point.Id) };
                check.CheckedChanged += async (_, args) =>
                {
                    _draft.PointIds.Remove(point.Id); _draft.ExcludedPointIds.Remove(point.Id);
                    if (_draft.SelectAllEvidence && !args.Value) _draft.ExcludedPointIds.Add(point.Id);
                    else if (!_draft.SelectAllEvidence && args.Value) _draft.PointIds.Add(point.Id);
                    await SaveAsync();
                };
                var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
                row.Add(check, 0, 0); row.Add(PageText(_evidenceText[point.Id], 14), 1, 0);
                _body.Children.Add(row);
            }
            var paging = new HorizontalStackLayout { Spacing = 8 };
            // Native disabled buttons override text colors on Windows. Keep the themed
            // controls and explain boundary taps instead of presenting unreadable text.
            var previous = Action("Previous points", () => NavigateEvidenceAsync(-1));
            var next = Action("Next points", () => NavigateEvidenceAsync(1));
            previous.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground);
            next.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground);
            var pageNumber = PageText($"Page {_evidencePage} of {Math.Max(1, (_evidenceTotal + EvidencePageSize - 1) / EvidencePageSize)}", 15);
            pageNumber.VerticalOptions = LayoutOptions.Center;
            paging.Children.Add(previous); paging.Children.Add(pageNumber); paging.Children.Add(next);
            _body.Children.Add(paging);
        }
    }

    private async Task ShowSessionHistoryAsync()
    {
        var history = await ConsultJarvisSessionStore.HistoryAsync(_request.Username, _key);
        var content = new VerticalStackLayout { Padding = 16, Spacing = 12 };
        if (history.Count == 0) content.Children.Add(PageText("No finished sessions for this caller yet."));
        foreach (var session in history)
        {
            content.Children.Add(PageText($"Finished {session.FinishedAtUtc?.ToLocalTime():g}", 18));
            content.Children.Add(PageText(_redact(session.Topic)));
            content.Children.Add(PageText(session.UsedDirectPrompt ? "Direct prompt" : "Conversation", 16));
            content.Children.Add(PageText(_redact(session.UsedDirectPrompt ? session.DirectPrompt : session.Conversation)));
            content.Children.Add(PageText("LLM answer", 16));
            content.Children.Add(PageText(_redact(session.Answer)));
        }
        await HostPage.Navigation.PushAsync(new ModeThemedPage { Title = "Session history", Content = new ScrollView { Content = content } });
    }

    private async Task StartNewDiscussionAsync()
    {
        if (!await CheckModeAsync()) return;
        if (_draft.FinishedAtUtc == null && (_draft.UsedDirectPrompt || !string.IsNullOrEmpty(_draft.Input) || !string.IsNullOrEmpty(_draft.Conversation) || !string.IsNullOrEmpty(_draft.Answer)) &&
            !await HostPage.DisplayAlert("New session", "Clear the current prompt, conversation and extraction answer?", "Clear", "Cancel")) return;
        _saveDelay?.Cancel();
        var previous = _draft;
        _draft = Fresh(); _interview = null; _apply = null; _restoredAt = null;
        if (ConsultJarvisSnippetText.Normalize(previous.Input) == ConsultJarvisSnippetText.Normalize(_draft.Input))
            _draft.InputSnippetInsertions = previous.InputSnippetInsertions.ToList();
        InitializeInputSnippets();
        await LoadLinkedEvidenceAsync();
        if (_request.LoadContext != null) _draft.Context = _redact(await _request.LoadContext());
        await SaveAsync(); await LoadEvidenceAsync(1);
    }

    private async Task FinishSessionAsync()
    {
        _saveDelay?.Cancel();
        _draft.FinishedAtUtc = DateTime.UtcNow;
        _draft.InlinePending = false;
        _restoredAt = null;
        if (!await SaveAsync()) throw new InvalidOperationException("Changes were saved, but the finished discussion could not be recorded. Please retry saving the draft.");
        if (_request.InlineHost?.GetValue(InstantControllerProperty) is ConsultJarvisPage inline &&
            inline != this && inline._request.SessionKey == _request.SessionKey) inline.DetachInstant();
    }

    private async Task<bool> CheckModeAsync()
    {
        if (ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_request.Username) == _mode)
        { _redact = await ConsultJarvisFlow.RedactorAsync(this, _request.Username); return true; }
        Notice("Display mode changed. Reopen this discussion to load the draft for the current mode.");
        if (IsInstant) {
            if (!await SaveAsync()) return false;
            _initialized = false; await InitializeAsync();
            Notice("Display mode changed. Review this mode's draft and press Copy again."); return false;
        }
        await HostPage.DisplayAlert("Display mode changed", _status.Text, "OK"); return false;
    }

    private async Task CopyDiscussionAsync()
    {
        TraceAction("Checking discussion prerequisites");
        if (!await CheckModeAsync()) return;
        ValidateCallerInput();
        if (!await ConfirmEvidencePrivacyAsync(extraction: false)) return;
        var copyMode = _mode;
        using var timing = new ConsultJarvisTiming("copy discussion");
        var points = await SelectedPointsAsync(timing);
        var focusPoints = FocusEvidenceRequested
            ? await timing.MeasureAsync("Focus Context load", () => Task.Run(() => ConsultJarvisFlow.Resolve<FocusContextService>(this).GetPointsOrEmptyAsync(_request.Username)))
            : [];
        _draft.DiscussionPrompt = await timing.MeasureAsync("prompt text generation and privacy", () => Task.Run(() =>
            _redact(ConsultJarvisPromptBuilder.Discussion(_draft.Topic, PromptContext, points, focusPoints,
                ContextEvidenceRequested, FocusEvidenceRequested, _request.RecommendationSchema, PromptInstructionsFor(ConsultJarvisPromptKind.Discussion), _request.ResponseFormat?.Instructions))));
        _draft.UsedDirectPrompt = false;
        if (!await ConfirmCopyModeAsync(copyMode)) return;
        bool saved = await SaveAsync();
        await CopyPreparedPromptAsync(_draft.DiscussionPrompt, ConsultJarvisPromptKind.Discussion, saved);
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
        TraceAction("Checking the conversation");
        Debug.WriteLine($"[Consult Jarvis] Extraction state: conversation chars={_draft.Conversation?.Length ?? 0}, imported={_draft.DataSaved}");
        if (!await CheckModeAsync()) return;
        ValidateCallerInput();
        var copyMode = _mode;
        if (string.IsNullOrWhiteSpace(_draft.Conversation)) throw new InvalidOperationException("Paste the complete conversation into Step 2 before copying the extraction prompt.");
        if (_draft.DataSaved) throw new InvalidOperationException("This discussion's data points have already been saved. Use Start a new discussion before copying another extraction prompt.");
        if (!await ConfirmEvidencePrivacyAsync(extraction: true)) return;
        using var timing = new ConsultJarvisTiming("copy extraction");
        TraceAction("Loading the selected evidence");
        var selected = await SelectedPointsAsync(timing);
        TraceAction("Building the extraction prompt");
        var focus = FocusEvidenceRequested
            ? await ConsultJarvisFlow.Resolve<FocusContextService>(this).GetPointsOrEmptyAsync(_request.Username) : [];
        var safePrompt = await timing.MeasureAsync("extraction prompt generation and privacy", () => Task.Run(() =>
            _redact(ConsultJarvisPromptBuilder.Final(_draft.Topic, PromptContext, _draft.Conversation, _persona,
                selected, focus, _games, _request.RecommendationSchema, ContextEvidenceRequested, FocusEvidenceRequested,
                direct: false, directInstructions: PromptInstructionsFor(ConsultJarvisPromptKind.Extraction), responseFormat: _request.ResponseFormat?.Instructions))));
        _draft.UsedDirectPrompt = false;
        if (!await ConfirmCopyModeAsync(copyMode)) return;
        bool saved = await SaveAsync();
        await CopyPreparedPromptAsync(safePrompt, ConsultJarvisPromptKind.Extraction, saved);
    }

    private async Task CopyDirectAsync()
    {
        TraceAction("Checking direct prompt prerequisites");
        if (!await CheckModeAsync()) return;
        ValidateCallerInput();
        if (_draft.DataSaved || _draft.FinishedAtUtc != null)
            throw new InvalidOperationException("This session was already saved. Start a new session before copying another direct prompt.");
        if (!await ConfirmEvidencePrivacyAsync(extraction: false, direct: true)) return;
        var copyMode = _mode;
        using var timing = new ConsultJarvisTiming("copy direct");
        var points = await SelectedPointsAsync(timing);
        var focus = FocusEvidenceRequested
            ? await ConsultJarvisFlow.Resolve<FocusContextService>(this).GetPointsOrEmptyAsync(_request.Username) : [];
        var prompt = await timing.MeasureAsync("direct prompt generation and privacy", () => Task.Run(() =>
            _redact(ConsultJarvisPromptBuilder.Final(_draft.Topic, PromptContext, "", _persona, points, focus, _games,
                _request.RecommendationSchema, ContextEvidenceRequested, FocusEvidenceRequested, direct: true, directInstructions: PromptInstructions, responseFormat: _request.ResponseFormat?.Instructions))));
        if (!await ConfirmCopyModeAsync(copyMode)) return;
        _draft.DirectPrompt = prompt; _draft.UsedDirectPrompt = true;
        bool saved = await SaveAsync();
        await CopyPreparedPromptAsync(prompt, ConsultJarvisPromptKind.Direct, saved);
    }

    private async Task PrepareReviewInterviewAsync()
    {
        if (_request.TryApplySessionRecommendation != null) return;
        // Clipboard actions must not depend on database writes or Ideas logging.
        // Prepare the same interview record when the user actually reviews the answer.
        if (_draft.DataSaved || _draft.FinishedAtUtc != null) return;
        string transcript = _draft.UsedDirectPrompt
            ? $"Direct request (no discussion)\nTopic: {_draft.Topic}\nPage context:\n{PromptContext}"
            : _draft.Conversation;
        if (string.IsNullOrWhiteSpace(transcript)) return;
        TraceAction("Preparing the review interview and Ideas log");
        var interview = await InterviewAsync();
        await ConsultJarvisFlow.Engine(HostPage, _request.Username).CaptureConversationAsync(_persona, interview, _draft.Topic, _redact(transcript));
        _draft.InterviewId = interview.Id;
    }

    private async Task<bool> ConfirmCopyModeAsync(ActivityDisplayMode expected)
    {
        if (ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_request.Username) == expected) return true;
        Notice("Nothing was copied. Reopen Consult Jarvis to load evidence for the current mode.");
        if (IsInstant) return false;
        await HostPage.DisplayAlert("Display mode changed", _status.Text, "OK");
        return false;
    }

    private async Task ReviewAsync()
    {
        TraceAction("Checking the extraction answer");
        if (string.IsNullOrWhiteSpace(_draft.Answer))
            throw new InvalidOperationException("Paste the extraction answer into Paste extraction answer before opening Review answer.");
        if (!await CheckModeAsync()) return;
        await PrepareReviewInterviewAsync();
        await SaveAsync(); _apply = null; _saveRecommendation = false;
        using var timing = new ConsultJarvisTiming("review answer");
        var selectedIds = (await SelectedPointsAsync(timing)).Select(p => p.Id).Concat(_linkedContextPointIds).ToHashSet();
        var options = new ConsultJarvisReviewOptions { ChooseTarget = true, TargetGameId = _draft.TargetGameId,
            TargetChanged = id => { _draft.TargetGameId = id; _ = SaveAsync(); }, ReadOnly = ReadOnly || _draft.DataSaved,
            AllowEmpty = _request.RecommendationSchema != null || _request.ResponseFormat != null || _draft.UsedDirectPrompt,
            PointScope = p => p.Status == "active" && selectedIds.Contains(p.Id),
            BeforeApply = async () =>
            {
                if (_draft.DataSaved) throw new InvalidOperationException("This session was already imported.");
                var interview = await InterviewAsync();
                if (interview.Id == 0) throw new InvalidOperationException("Copy a direct prompt or the extraction prompt before importing its answer.");
                var stored = (await Service.GetInterviewsAsync(_request.Username, _persona.Id)).FirstOrDefault(i => i.Id == interview.Id);
                if (stored == null || !string.IsNullOrEmpty(stored.Notes)) throw new InvalidOperationException("This interview was already applied or removed.");
            } };
        if (_request.RecommendationSchema != null || _request.ResponseFormat != null)
        {
            var card = new VerticalStackLayout { Spacing = 8 };
            card.Children.Add(CardText("Proposed changes", 18));
            AddAssumptions(card);
            if (TryPageRecommendation(out var recommendation, out string error))
            {
                recommendation = ConsultJarvisSessionStore.RedactRecommendation(recommendation, _redact);
                string? validation;
                try { validation = _request.ValidateRecommendation?.Invoke(recommendation); }
                catch (Exception ex) { LogFailure("Validate recommendation", ex); validation = "Recommendation validation failed: " + SafeError(ex); }
                if (_request.RecommendationList is { } list) {
                    card.Children.Add(ConsultJarvisListReview.Build(recommendation, list, _redact,
                        ReadOnly || validation != null || _draft.FinishedAtUtc != null ||
                        (_request.ApplyRecommendation == null && _request.TryApplyRecommendation == null && _request.TryApplySessionRecommendation == null),
                        async selected => {
                            _apply = selected; _saveRecommendation = false;
                            if (options.CloseAsync != null) await options.CloseAsync();
                        }));
                    if (validation != null) card.Children.Add(CardText(validation, 14));
                }
                else {
                    card.Children.Add(ConsultJarvisReviewPage.RecommendationDetails(recommendation, _request.FormatRecommendation, _redact));
                    if (validation != null) card.Children.Add(CardText(validation, 14));
                    var apply = Action(_request.ApplyRecommendationLabel, async () =>
                    { _apply = recommendation; _saveRecommendation = false; if (options.CloseAsync != null) await options.CloseAsync(); }, allowDuringReview: true);
                    apply.IsEnabled = !ReadOnly && validation == null && (_request.ApplyRecommendation != null || _request.TryApplyRecommendation != null || _request.TryApplySessionRecommendation != null);
                    card.Children.Add(apply);
                    if (_request.SaveRecommendation != null || _request.TrySaveRecommendation != null)
                    {
                        var save = Action(_request.SaveRecommendationLabel, async () =>
                        { _apply = recommendation; _saveRecommendation = true; if (options.CloseAsync != null) await options.CloseAsync(); }, allowDuringReview: true);
                        save.IsEnabled = !ReadOnly && validation == null;
                        card.Children.Add(save);
                    }
                }
            }
            else card.Children.Add(CardText(_redact(error), 14));
            options.Recommendation = new Border { Content = card, Padding = 12 }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Border.StrokeProperty, ThemeKey.Separator);
        }
        if (_request.RecommendationSchema == null && _request.ResponseFormat == null && ConsultJarvisSessionStore.Assumptions(_draft.Answer).Count > 0) {
            var assumptions = new VerticalStackLayout { Spacing = 6 }; AddAssumptions(assumptions);
            options.Recommendation = assumptions;
        }
        // The modal blocks input itself. Keep the underlying focus scope valid while
        // WinUI restores focus on close; action reentrancy is still guarded.
        _body.IsEnabled = true;
        var result = await ConsultJarvisFlow.Engine(HostPage, _request.Username).ReviewAndApplyExtractionAsync(
            _persona, await InterviewAsync(), _draft.Topic, _games, _draft.Answer, options);
        if (result != null) { _draft.DataSaved = true; await FinishSessionAsync(); if (IsQuick) await CloseQuickAsync(); else await StartNewDiscussionAsync(); }
        else if (_apply == null) { Notice("Review closed. No changes were applied."); Render(); }
        var recommendationAction = _saveRecommendation ? _request.SaveRecommendation : _request.ApplyRecommendation;
        var tryRecommendation = _saveRecommendation ? _request.TrySaveRecommendation : _request.TryApplyRecommendation;
        if (!_saveRecommendation && _request.TryApplySessionRecommendation is { } applySession)
            tryRecommendation = chosen => applySession(chosen, _draft.Snapshot());
        if (_apply is { } chosen && (recommendationAction != null || tryRecommendation != null))
        {
            if (!IsQuick) await ReturnToCallerAfterReviewAsync();
            bool succeeded;
            if (tryRecommendation != null) succeeded = await tryRecommendation(chosen);
            else { await recommendationAction!(chosen); succeeded = true; }
            if (succeeded) { await FinishSessionAsync(); if (IsQuick) await CloseQuickAsync(); }
        }
    }

    private void AddAssumptions(VerticalStackLayout card)
    {
        var assumptions = ConsultJarvisSessionStore.Assumptions(_draft.Answer);
        if (assumptions.Count == 0) return;
        card.Children.Add(CardText("Assumptions", 16));
        foreach (string assumption in assumptions) card.Children.Add(CardText(_redact(assumption), 14));
    }

    private Editor Field(string title, string value, Action<string> changed, double height = 65, bool clearable = false)
    {
        int version = _renderVersion;
        var editor = new Editor { Text = _redact(value), AutoSize = EditorAutoSizeOption.Disabled, HeightRequest = height, MinimumHeightRequest = height }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        editor.TextChanged += async (_, _) =>
        {
            if (_loading || version != _renderVersion || _draft.FinishedAtUtc != null) return;
            try
            {
                string text = _redact(editor.Text ?? "");
                // Commit the model even when sanitizing the paste causes a nested or
                // delayed native TextChanged event. The button reads the model.
                changed(text);
                WizardFieldChanged(title);
                if (text != editor.Text) editor.Text = text;
                _saveDelay?.Cancel();
                var pending = _saveDelay = new CancellationTokenSource();
                try { await Task.Delay(350, pending.Token); await SaveAsync(); }
                catch (OperationCanceledException) { }
                finally { if (_saveDelay == pending) _saveDelay = null; pending.Dispose(); }
            }
            catch (Exception ex) { await ReportFailureAsync("Editing " + title, ex); }
        };
        if (clearable)
            _body.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { PageText(title, 15), Action("Clear", async () =>
            {
                if (string.IsNullOrEmpty(editor.Text)) return;
                if (!await HostPage.DisplayAlert("Clear text", "Clear this box's unsaved text?", "Clear", "Cancel")) return;
                editor.Text = ""; changed(""); _restoredAt = null; await SaveAsync();
            }) } });
        else _body.Children.Add(PageText(title, 15));
        _body.Children.Add(editor);
        return editor;
    }
    private string? PromptInstructions => string.Join("\n", new[] { _request.DirectInstructions,
        _request.InputChoice?.Instructions(InputChoiceValue) }.Where(s => !string.IsNullOrWhiteSpace(s)));
    private string PromptInstructionsFor(ConsultJarvisPromptKind kind) => string.Join("\n", new[] {
        PromptInstructions, kind == ConsultJarvisPromptKind.Discussion ? _request.DiscussionInstructions :
            kind == ConsultJarvisPromptKind.Extraction ? _request.ExtractionInstructions : null
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    private string InputChoiceValue => _request.InputChoice is { } choice &&
        choice.Choices.Any(c => c.Value == _draft.InputChoice) ? _draft.InputChoice : _request.InputChoice?.DefaultValue ?? "";
    private void RenderInputChoice()
    {
        if (_request.InputChoice is not { } choice) return;
        var values = choice.Choices.ToList();
        var picker = Pick(choice.Label, values.Select(c => c.Label).ToArray(), values.FindIndex(c => c.Value == InputChoiceValue));
        picker.SelectedIndexChanged += async (_, _) => {
            if (picker.SelectedIndex < 0) return;
            await RunActionAsync("Change input choice", async () => {
                _draft.InputChoice = values[picker.SelectedIndex].Value;
                WizardFieldChanged(_request.InputTitle ?? "Page context");
                await SaveAsync();
            });
        };
    }
    private Picker Pick(string title, string[] values, int index)
    {
        _body.Children.Add(PageText(title, 15));
        // The external page-colored label is the only visible header. Native Picker.Title
        // creates a second header on Windows with a different text-color role.
        var picker = new Picker { ItemsSource = values, SelectedIndex = index }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        SemanticProperties.SetDescription(picker, title);
        _body.Children.Add(picker); return picker;
    }
    private Button Action(string title, Func<Task> work, bool allowDuringReview = false)
    {
        var button = new Button { Text = title, MinimumHeightRequest = 44 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) => await RunActionAsync(title, work, allowDuringReview);
        return button;
    }

    private async Task NavigateEvidenceAsync(int direction)
    {
        int target = _evidencePage + direction;
        int last = Math.Max(1, (_evidenceTotal + EvidencePageSize - 1) / EvidencePageSize);
        if (target < 1 || target > last)
        {
            Notice(direction < 0 ? "Already on the first evidence page." : "Already on the last evidence page.");
            return;
        }
        TraceAction($"Loading evidence page {target}");
        await LoadEvidenceAsync(target);
        if (_initialized) Notice($"Evidence page {_evidencePage} of {last} loaded.");
    }

    private async Task CopyPreparedPromptAsync(string prompt, ConsultJarvisPromptKind kind, bool draftSaved = true)
    {
        if (_request.RecommendationList != null && string.IsNullOrWhiteSpace(_request.RecommendationSchema))
            throw new InvalidOperationException("This page's list recommendation schema is missing. Nothing was copied. Please update Bannister.");
        ConsultJarvisPromptBuilder.EnsureComplete(prompt, kind, _request.RecommendationSchema is { } schema ? _redact(schema) : null,
            _request.ResponseFormat == null && (_request.RecommendationSchema == null || ContextEvidenceRequested || FocusEvidenceRequested),
            _request.ResponseFormat is { } format ? _redact(format.Instructions) : null);
        if (!await ConfirmCopyModeAsync(_mode)) return;
        if (IsInstant && (_instantDeparted || _request.InlineIsActive?.Invoke() == false)) {
            Notice("Copy canceled because the calling view changed. Return to this panel and press Copy again."); return;
        }
        Debug.WriteLine($"[Consult Jarvis] {kind} prompt validated: chars={prompt.Length}; recommendation={_request.RecommendationSchema != null}; list={_request.RecommendationList != null}");
        TraceAction($"Copying {kind.ToString().ToLowerInvariant()} prompt to the clipboard");
        if (!await ClipboardFeedback.CopyAsync(HostPage, prompt, $"Copied {kind.ToString().ToLowerInvariant()} prompt ({prompt.Length:N0} characters)", verifyText: true, showFeedback: IsQuick && !IsInstant))
            throw new InvalidOperationException("The clipboard copy failed. Please try again. Your conversation has been kept.");
        Debug.WriteLine($"[Consult Jarvis] {kind} prompt clipboard read-back matched ({prompt.Length} characters)");
        RecordWizardCopy(kind, prompt.Length);
        draftSaved = await SaveAsync() && draftSaved;
        if (IsInstant) ShowInstantCopied(prompt.Length, draftSaved);
        else Notice($"Copied · {kind} prompt ({prompt.Length:N0} characters)." + (draftSaved ? "" : " The draft could not be saved; keep this page open and retry saving."));
    }

    private void TraceAction(string stage)
    {
        _actionStage = stage;
        _actionProgress.Text = stage;
        Debug.WriteLine($"[Consult Jarvis] {stage}");
    }

    private void Notice(string message)
    {
        _status.Text = message;
        Debug.WriteLine($"[Consult Jarvis] {message}");
    }

    private string SafeError(Exception ex)
    {
        try { return _redact(ex.Message); }
        catch { return "Private text could not be prepared. Please retry."; }
    }

    private void LogFailure(string action, Exception ex) =>
        Debug.WriteLine($"[Consult Jarvis] {action} failed at '{_actionStage}': {ex.GetType().Name}: {SafeError(ex)}\n{ex.StackTrace}");

    private async Task ReportFailureAsync(string action, Exception ex)
    {
        LogFailure(action, ex);
        string message = $"{action}: {SafeError(ex)}";
        _status.Text = message;
        if (IsInstant) return;
        try
        {
            var visible = HostPage.Navigation.ModalStack.LastOrDefault() ?? HostPage;
            await visible.DisplayAlert("Consult Jarvis", message, "OK");
        }
        catch (Exception alertError)
        {
            Debug.WriteLine($"[Consult Jarvis] Could not show the error dialog: {alertError.GetType().Name}. The message remains in the fixed page status.");
        }
    }

    private async Task RunActionAsync(string title, Func<Task> work, bool allowDuringReview = false)
    {
        bool ownsAction = !_actionRunning;
        if (!ownsAction && !allowDuringReview)
        { Notice($"Please finish the current action first: {_actionStage}."); return; }
        if (ownsAction)
        {
            _actionRunning = true; _body.IsEnabled = false;
            _actionSpinner.IsVisible = true; _actionSpinner.IsRunning = true;
            _status.Text = "";
        }
        TraceAction(title + " started");
        try
        {
            await Task.Yield();
            await work();
            if (string.IsNullOrEmpty(_status.Text)) Notice(title + " finished.");
            Debug.WriteLine($"[Consult Jarvis] {title} handler completed");
        }
        catch (Exception ex) { await ReportFailureAsync(title, ex); }
        finally
        {
            if (ownsAction)
            {
                _actionRunning = false; _body.IsEnabled = true;
                _actionSpinner.IsRunning = false; _actionSpinner.IsVisible = false;
                _actionProgress.Text = ""; _actionStage = "idle";
            }
        }
    }
    private static Label PageText(string text, double size = 14) => new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap }
        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
    private static Label CardText(string text, double size = 14) => new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap }
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
}
