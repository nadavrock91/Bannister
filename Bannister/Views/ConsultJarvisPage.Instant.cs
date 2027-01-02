using Bannister.Services;

namespace Bannister.Views;

public sealed partial class ConsultJarvisPage
{
    private static readonly BindableProperty InstantControllerProperty = BindableProperty.CreateAttached(
        "InstantController", typeof(ConsultJarvisPage), typeof(ConsultJarvisPage), null);
    private static readonly BindableProperty InstantGateProperty = BindableProperty.CreateAttached(
        "InstantGate", typeof(SemaphoreSlim), typeof(ConsultJarvisPage), null);
    private ContentView? _instantHost;
    private bool _instantDeparted, _instantSettingsOpen, _instantClosed;
    private int _instantHidden;
    private Button? _instantSwitch;
    private bool IsInstant => _instantHost != null;
    private bool RemembersInput => IsInstant || _request.RememberInput || _request.Presentation == ConsultJarvisPresentation.Instant;
    private string InputSettingsKey => (_request.InputSettingsScope ?? _request.SessionKey) + ":" + _mode;

    public static bool HasInstantPanel(ContentView host) => host.GetValue(InstantControllerProperty) is ConsultJarvisPage { _instantClosed: false };

    public static async Task<ConsultJarvisSession?> PendingInstantAsync(string username, string sessionKey, ActivityDisplayMode mode)
    {
        var draft = await ConsultJarvisSessionStore.ReadAsync(username, sessionKey + ":" + mode);
        return draft is { InlinePending: true, FinishedAtUtc: null, DataSaved: false } ? draft : null;
    }

    private static async Task OpenInstantAsync(ModeThemedPage caller, ConsultJarvisRequest request)
    {
        var host = request.InlineHost ?? throw new ArgumentException("Instant Jarvis requires an InlineHost on the calling page.");
        var gate = host.GetValue(InstantGateProperty) as SemaphoreSlim ?? new(1, 1);
        host.SetValue(InstantGateProperty, gate);
        if (!await gate.WaitAsync(0)) return;
        try {
            if (request.RestoreInstantDraft && await PendingInstantAsync(request.Username, request.SessionKey,
                ConsultJarvisFlow.Resolve<PrivacyModeService>(caller).GetDisplayMode(request.Username)) == null) return;
            if (host.GetValue(InstantControllerProperty) is ConsultJarvisPage previous) {
                if (previous._actionRunning) { previous.Notice("Please finish the current Jarvis action first."); return; }
                await previous.CloseInstantAsync();
                if (!previous._instantClosed) return;
            }
            var flow = new ConsultJarvisPage(request) { _quickOwner = caller, _instantHost = host };
            host.SetValue(InstantControllerProperty, flow);
            flow.MountInstant();
            caller.NavigatedFrom += flow.InstantNavigatedFrom;
            caller.NavigatedTo += flow.InstantNavigatedTo;
            await flow.InitializeAsync();
            if (!flow._initialized) return;
            flow._draft.InlinePending = true;
            flow._draft.Context = flow._redact(request.Context);
            if (!await flow.SaveAsync()) return;
            if (!request.RestoreInstantDraft && !request.RequireInput && !request.InputBeforeCopy)
                await flow.RunActionAsync("Copy instant prompt", flow.CopyDirectAsync);
        }
        finally { gate.Release(); }
    }

    private void MountInstant()
    {
        foreach (var view in new View[] { _body, _loadingPanel, _status, _actionProgress, _actionSpinner }) Detach(view);
        _status.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        _actionProgress.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        _loadingStep.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        _instantSwitch = Action("Switch mode", SwitchPrivacyModeAsync); _instantSwitch.IsVisible = false;
        var status = new VerticalStackLayout { Spacing = 4, Children = { _status, _instantSwitch } };
        _instantHost!.Content = new Border { Padding = 14, Content = new VerticalStackLayout { Spacing = 8, Children = {
            CardText("Consult Jarvis", 18), _loadingPanel, status, _body,
            new HorizontalStackLayout { Spacing = 6, Children = { _actionSpinner, _actionProgress } } } } }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Border.StrokeProperty, ThemeKey.Separator);
        _instantHost.IsVisible = true;
    }

    private void RenderInstant()
    {
        if (_instantClosed) return;
        _renderVersion++; _body.Children.Clear(); _body.Padding = 0;
        _body.IsVisible = true; _loadingPanel.IsVisible = false; _spinner.IsRunning = false;
        _body.Children.Add(CardText(_redact(_draft.Topic), 16));
        if (_request.RequireInput || _request.InputBeforeCopy || HasInputSnippets) {
            RenderInputChoice();
            RenderCallerInput(120);
            var copy = Action("Copy prompt", CopyInstantAgainAsync);
            if (_request.OfferDiscussFirst && _request.AllowDiscussion)
                _body.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = {
                    copy, Action("Discuss first", OpenDiscussionFromInstantAsync) } });
            else _body.Children.Add(copy);
        }
        Field("Paste LLM answer", _draft.Answer, value => _draft.Answer = value, 140);
        _body.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = {
            Action("Review", ReviewInstantAsync), Action("Copy again", CopyInstantAgainAsync), Action("Cancel", CloseInstantAsync),
            Action("⚙ Jarvis settings", OpenInstantSettingsAsync) } });
        ThemeInstantLabels(_body);
    }

    private static void ThemeInstantLabels(Element root)
    {
        if (root is Label label) label.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        foreach (var child in ((IElementController)root).LogicalChildren) ThemeInstantLabels(child);
    }

    private async Task CopyInstantAgainAsync()
    {
        await LoadLinkedEvidenceAsync(refresh: true);
        await CopyDirectAsync();
    }

    private bool _instantDiscussionOpen;
    private async Task OpenDiscussionFromInstantAsync()
    {
        if (!_request.AllowDiscussion) throw new InvalidOperationException("This task does not support a discussion. Use Copy prompt instead.");
        if (!await CheckModeAsync()) return;
        ValidateCallerInput();
        _saveDelay?.Cancel();
        _draft.WizardPath = "discussion"; _draft.WizardInitialized = true; _draft.WizardStep = 1;
        _draft.UsedDirectPrompt = false;
        _draft.DiscussionCopiedCharacters = _draft.ExtractionCopiedCharacters = 0;
        if (!await SaveAsync()) return;
        // Keep the caller's inline controller and cached view alive for Back/Apply.
        _instantDiscussionOpen = true; _instantSettingsOpen = true;
        HostPage.SetValue(QuickFlowActiveProperty, true);
        try {
            await HostPage.Navigation.PushAsync(new ConsultJarvisPage(_request with {
                Presentation = ConsultJarvisPresentation.Full, PreferDirect = false, RememberInput = true }));
        }
        catch {
            _instantDiscussionOpen = false; HostPage.SetValue(QuickFlowActiveProperty, false); throw;
        }
        finally { _instantSettingsOpen = false; }
    }

    private async Task ReviewInstantAsync()
    {
        HostPage.SetValue(QuickFlowActiveProperty, true);
        try { await ReviewAsync(); }
        finally { HostPage.SetValue(QuickFlowActiveProperty, false); }
    }

    private void ShowInstantCopied(int length, bool saved)
    {
        string mode = ConsultJarvisVisibilitySummary.ModeName(_mode);
        string hiddenKind = _mode == ActivityDisplayMode.PublicOnly ? "private points" : _mode == ActivityDisplayMode.PrivateOnly ? "public points" : "points";
        string message = $"Copied {_redact(_request.InstantTaskLabel ?? _draft.Topic)} prompt ({length:N0} characters). Paste the answer below.";
        if (_instantHidden > 0) message += $" {_instantHidden} {hiddenKind} excluded ({mode} mode).";
        if (FocusEvidenceRequested) message += " Focus Context has no privacy filter.";
        if (!saved) message += " The draft could not be saved; retry before leaving.";
        Notice(message);
        if (_instantSwitch != null) _instantSwitch.IsVisible = _instantHidden > 0;
        HostPage.Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(8), () => {
            if (_status.Text != message || _instantClosed) return;
            _status.Text = ""; if (_instantSwitch != null) _instantSwitch.IsVisible = false;
        });
    }

    private async Task OpenInstantSettingsAsync()
    {
        _saveDelay?.Cancel();
        if (!await SaveAsync()) return;
        _instantSettingsOpen = true;
        try {
            await OpenAsync(HostPage, _request with { Presentation = ConsultJarvisPresentation.Quick,
                RestoreInstantDraft = false, RememberInput = true });
        }
        finally { _instantSettingsOpen = false; }
        if (HostPage.Navigation.NavigationStack.LastOrDefault() == HostPage) await ReloadInstantAsync();
    }

    private async void InstantNavigatedFrom(object? sender, NavigatedFromEventArgs args)
    {
        if (HostPage.Navigation.ModalStack.Count > 0) return;
        _instantDeparted = true; _saveDelay?.Cancel();
        if (_instantSettingsOpen || !_initialized || _instantClosed) return;
        try { await SaveAsync(); } catch (Exception ex) { LogFailure("Keep inline draft", ex); }
    }

    private async void InstantNavigatedTo(object? sender, NavigatedToEventArgs args)
    {
        if (_instantDiscussionOpen) { _instantDiscussionOpen = false; HostPage.SetValue(QuickFlowActiveProperty, false); }
        _instantDeparted = false;
        if (_instantSettingsOpen || _instantClosed || _actionRunning) return;
        try { await ReloadInstantAsync(); } catch (Exception ex) { await ReportFailureAsync("Resume inline draft", ex); }
    }

    private async Task ReloadInstantAsync()
    {
        if (_instantClosed) return;
        var mode = ConsultJarvisFlow.Resolve<PrivacyModeService>(HostPage).GetDisplayMode(_request.Username);
        var saved = await ConsultJarvisSessionStore.ReadAsync(_request.Username, _request.SessionKey + ":" + mode);
        if (saved is { FinishedAtUtc: not null } || saved?.DataSaved == true || saved is { InlinePending: false }) {
            DetachInstant(); return;
        }
        _initialized = false; await InitializeAsync();
    }

    private async Task CloseInstantAsync()
    {
        _saveDelay?.Cancel();
        if (_initialized) {
            _draft.InlinePending = false;
            if (!await SaveAsync()) { _draft.InlinePending = true; return; }
        }
        DetachInstant();
    }

    private void DetachInstant()
    {
        if (_instantDiscussionOpen) { _instantDiscussionOpen = false; HostPage.SetValue(QuickFlowActiveProperty, false); }
        _instantClosed = true;
        HostPage.NavigatedFrom -= InstantNavigatedFrom; HostPage.NavigatedTo -= InstantNavigatedTo;
        if (_instantHost?.GetValue(InstantControllerProperty) == this) {
            _instantHost.Content = null; _instantHost.IsVisible = false; _instantHost.ClearValue(InstantControllerProperty);
        }
    }
}
