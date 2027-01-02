using Bannister.Services;

namespace Bannister.Views;

public enum ConsultJarvisPresentation { Full, Quick, Instant }

public sealed partial class ConsultJarvisPage
{
    private static readonly BindableProperty QuickFlowActiveProperty = BindableProperty.CreateAttached(
        "QuickFlowActive", typeof(bool), typeof(ConsultJarvisPage), false);
    public static bool IsQuickOpen(ModeThemedPage owner) => (bool)owner.GetValue(QuickFlowActiveProperty);
    private ModeThemedPage? _quickOwner;
    private ViewportPopupHandle? _quickPopup;
    private readonly TaskCompletionSource _quickClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool IsQuick => _quickOwner != null;
    private ModeThemedPage HostPage => _quickOwner ?? this;

    /// <summary>Opens the shared flow in a page or a compact sheet. Quick and full use the same session, copy, privacy and review handlers.</summary>
    public static async Task OpenAsync(ModeThemedPage caller, ConsultJarvisRequest request)
    {
        if (request.Presentation == ConsultJarvisPresentation.Instant) { await OpenInstantAsync(caller, request); return; }
        var flow = new ConsultJarvisPage(request);
        if (request.Presentation == ConsultJarvisPresentation.Full) { await caller.Navigation.PushAsync(flow); return; }
        flow._quickOwner = caller;
        await flow.ShowQuickAsync();
        await flow._quickClosed.Task;
    }

    private static void Detach(View view)
    {
        if (view.Parent is Layout parent) parent.Children.Remove(view);
        else if (view.Parent is ContentView content) content.Content = null;
        else if (view.Parent is ScrollView scroll) scroll.Content = null;
    }

    private async Task ShowQuickAsync()
    {
        foreach (var view in new View[] { _body, _loadingPanel, _status, _actionProgress, _actionSpinner }) Detach(view);
        var content = new VerticalStackLayout { Spacing = 10, Children = { _loadingPanel, _body } };
        var footer = new VerticalStackLayout { Spacing = 6, Children = {
            new HorizontalStackLayout { Spacing = 8, Children = { _actionSpinner, _actionProgress } }, _status,
            new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = {
                Action("Open full Jarvis", OpenFullFromQuickAsync), Action("Close · keep draft", CloseQuickAsync) } } } };
        _status.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        _actionProgress.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        _loadingStep.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        _quickPopup = ViewportPopup.Show(HostPage, content, footer, CardText("Consult Jarvis · quick", 20), 820, 820);
        HostPage.SetValue(QuickFlowActiveProperty, true);
        HostPage.NavigatedFrom += QuickOwnerNavigatedFrom;
        await InitializeAsync();
    }

    private async void QuickOwnerNavigatedFrom(object? sender, NavigatedFromEventArgs args)
    {
        // Modal review does not navigate away from the owner. Leaving the owner saves the draft.
        if (HostPage.Navigation.ModalStack.Count > 0) return;
        try { await CloseQuickAsync(); } catch (Exception ex) { LogFailure("Close quick draft", ex); }
    }

    private async Task CloseQuickAsync()
    {
        if (IsInstant) { await CloseInstantAsync(); return; }
        _saveDelay?.Cancel();
        if (_initialized && !await SaveAsync()) return;
        ClosePrivacyChoice(null);
        HostPage.NavigatedFrom -= QuickOwnerNavigatedFrom;
        if (_quickPopup != null) { await _quickPopup.CloseAsync(); _quickPopup = null; }
        HostPage.SetValue(QuickFlowActiveProperty, false);
        _quickClosed.TrySetResult();
    }

    private async Task OpenFullFromQuickAsync()
    {
        _saveDelay?.Cancel();
        _draft.WizardInitialized = false;
        if (!await SaveAsync()) return;
        HostPage.NavigatedFrom -= QuickOwnerNavigatedFrom;
        if (_quickPopup != null) { await _quickPopup.CloseAsync(); _quickPopup = null; }
        HostPage.SetValue(QuickFlowActiveProperty, false);
        await HostPage.Navigation.PushAsync(new ConsultJarvisPage(_request with { Presentation = ConsultJarvisPresentation.Full }));
        _quickClosed.TrySetResult();
    }

    private void RenderQuick()
    {
        _renderVersion++;
        _body.Children.Clear(); _body.Padding = 0;
        _body.IsVisible = true; _loadingPanel.IsVisible = false; _spinner.IsRunning = false;
        _body.Children.Add(CardText(_redact(_draft.Topic), 17));
        _body.Children.Add(CardText(ReadOnly ? "Copy and review here. Apply on your primary device." : "Copy the prompt, paste the LLM's answer below, then review before applying."));
        if (_restoredAt is { } restored) _body.Children.Add(CardText($"Restored draft · {restored.ToLocalTime():g}"));
        RenderInputChoice();
        if (_request.InputTitle != null) Field(_request.InputTitle, _draft.Input, value => _draft.Input = value, 140, true);
        RenderLinkedEvidence();
        if (_request.AllowEvidence) {
            _body.Children.Add(CardText($"{_evidenceTotal} matching Context Game points · {_draft.PointIds.Count} individually selected"));
            _body.Children.Add(CardText(_visibility.EvidenceNotice(_mode)));
            _body.Children.Add(CardText("Open full Jarvis to choose evidence or change the import game."));
        }
        if (FocusEvidenceRequested) _body.Children.Add(CardText("Focus Context has no privacy filter."));
        _body.Children.Add(Action("Copy prompt", CopyDirectAsync));
        Field("Paste LLM answer", _draft.Answer, value => _draft.Answer = value, 150, true);
        _body.Children.Add(Action("Review answer", ReviewAsync));
        _body.Children.Add(Action("Start a new session", StartNewDiscussionAsync));
        // Page labels sit on a card in this presentation. Inputs keep their input roles.
        void ThemeLabels(Element root) {
            if (root is Label label) label.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            foreach (var child in ((IElementController)root).LogicalChildren) ThemeLabels(child);
        }
        ThemeLabels(_body);
    }
}
