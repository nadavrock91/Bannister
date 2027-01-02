using System.Text.Json;
using Bannister.Services;

namespace Bannister.Views;

public sealed partial class ConsultJarvisPage
{
    private Button? _wizardNext;
    private Label? _wizardReason, _wizardCopyResult;
    private bool WizardDirect => _draft.WizardPath == "direct";
    private int WizardCount => WizardDirect ? 4 : 6;

    private void InitializeWizard()
    {
        if (!_request.AllowDiscussion) _draft.WizardPath = "direct";
        if (!_draft.WizardInitialized) {
            bool hasAnswer = !string.IsNullOrWhiteSpace(_draft.Answer);
            bool hasConversation = !string.IsNullOrWhiteSpace(_draft.Conversation);
            _draft.WizardPath = !_request.AllowDiscussion || _draft.UsedDirectPrompt ? "direct" :
                hasConversation || !string.IsNullOrWhiteSpace(_draft.DiscussionPrompt) ? "discussion" : _request.PreferDirect ? "direct" : "discussion";
            _draft.WizardStep = hasAnswer ? WizardCount - 1 : hasConversation && !WizardDirect
                ? (_draft.ExtractionCopiedCharacters > 0 ? 4 : 3)
                : _draft.UsedDirectPrompt && _draft.DirectCopiedCharacters > 0 || !WizardDirect && _draft.DiscussionCopiedCharacters > 0 ? 2
                : !string.IsNullOrEmpty(_draft.DirectPrompt) || !string.IsNullOrEmpty(_draft.DiscussionPrompt) ? 1 : 0;
            _draft.WizardInitialized = true;
        }
        _draft.WizardStep = Math.Clamp(_draft.WizardStep, 0, WizardCount - 1);
    }

    private void RenderWizard()
    {
        InitializeWizard(); _renderVersion++; _body.Children.Clear(); _wizardCopyResult = null;
        _body.IsVisible = true; _loadingPanel.IsVisible = false; _spinner.IsRunning = false;
        int step = _draft.WizardStep;
        _body.Children.Add(PageText($"Step {step + 1} of {WizardCount}", 19));
        _body.Children.Add(new ProgressBar { Progress = (step + 1d) / WizardCount }
            .ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.ButtonPrimaryBackground));
        string[] instructions = WizardDirect
            ? ["Check the context and evidence you want included.", "Copy the prompt, paste it into ChatGPT, then come back with its answer.", "Paste the complete answer from the LLM below.", "Review the proposed changes and apply the ones you want to keep."]
            : ["Check the context and evidence you want included.", "Copy the discussion prompt into ChatGPT and talk through the topic.", "Paste the whole conversation, including your replies and the LLM's replies.", "Copy this extraction prompt into ChatGPT to turn the conversation into an import.", "Paste the complete extraction answer from the LLM below.", "Review the proposed changes and apply the ones you want to keep."];
        _body.Children.Add(PageText(instructions[step], 16));
        if (_restoredAt is { } restored) _body.Children.Add(PageText($"Restored draft from {restored.ToLocalTime():g}"));
        if (step == 0) {
            if (_request.AllowDiscussion) _body.Children.Add(Action(WizardDirect ? "I want to discuss it first" : "Get a direct answer instead", async () => {
                _draft.WizardPath = WizardDirect ? "discussion" : "direct"; _draft.WizardStep = 0;
                _draft.DirectCopiedCharacters = _draft.DiscussionCopiedCharacters = _draft.ExtractionCopiedCharacters = 0;
                await SaveAsync(); Render();
            }));
            RenderIncluded();
            _body.Children.Add(Action("Start a new session", StartNewDiscussionAsync));
            _body.Children.Add(Action("Session history", ShowSessionHistoryAsync));
        }
        else if (step == 1 || !WizardDirect && step == 3) {
            var kind = step == 3 ? ConsultJarvisPromptKind.Extraction : WizardDirect ? ConsultJarvisPromptKind.Direct : ConsultJarvisPromptKind.Discussion;
            _body.Children.Add(Action("Copy prompt", kind switch {
                ConsultJarvisPromptKind.Extraction => CopyExtractionAsync,
                ConsultJarvisPromptKind.Direct => CopyDirectAsync, _ => CopyDiscussionAsync }));
            int count = CopiedCount(kind);
            _wizardCopyResult = PageText(count > 0 ? $"Copied ({count:N0} characters). Paste it into ChatGPT and come back." : "The prompt has not been copied yet.", 15);
            _body.Children.Add(_wizardCopyResult);
        }
        else if (!WizardDirect && step == 2)
            Field("Your conversation", _draft.Conversation, value => _draft.Conversation = value, 250, true);
        else if (step == WizardCount - 2)
            Field("Your answer", _draft.Answer, value => _draft.Answer = value, 250, true);
        else {
            if (_request.RecommendationSchema != null || _request.ResponseFormat != null) {
                if (TryPageRecommendation(out var recommendation, out string error)) {
                    if (_request.RecommendationList is { } list && recommendation.TryGetProperty(list.ItemsProperty, out var items) && items.ValueKind == JsonValueKind.Array)
                        _body.Children.Add(PageText($"{items.GetArrayLength()} proposed item(s) are ready for review."));
                    else _body.Children.Add(PageText("The answer is ready for review."));
                }
                else _body.Children.Add(PageText(error));
            }
            _body.Children.Add(Action(ReadOnly ? "View review (read-only)" : "Review and apply", ReviewAsync));
            if (ReadOnly) _body.Children.Add(PageText("Apply changes on your primary device."));
        }
        var back = Action("Back", async () => { _draft.WizardStep--; await SaveAsync(); Render(); }); back.IsEnabled = step > 0;
        _wizardNext = Action("Next", async () => {
            if (WizardBlockReason() is { } why) { Notice(why); return; }
            _draft.WizardStep++; await SaveAsync(); Render();
        });
        _wizardNext.IsVisible = step < WizardCount - 1;
        _wizardReason = PageText("");
        _body.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { back, _wizardNext, _wizardReason } });
        UpdateWizardNavigation();
    }

    private string? WizardBlockReason() => _draft.WizardStep switch {
        0 when string.IsNullOrWhiteSpace(_draft.Topic) => "Enter a topic first.",
        0 when _request.RequireInput && string.IsNullOrWhiteSpace(_draft.Input) => "Enter " + (_request.InputTitle ?? "your input") + " first.",
        1 when CopiedCount(WizardDirect ? ConsultJarvisPromptKind.Direct : ConsultJarvisPromptKind.Discussion) == 0 => "Copy the prompt first.",
        2 when !WizardDirect && string.IsNullOrWhiteSpace(_draft.Conversation) => "Paste the conversation first.",
        3 when !WizardDirect && _draft.ExtractionCopiedCharacters == 0 => "Copy the extraction prompt first.",
        _ when _draft.WizardStep == WizardCount - 2 && string.IsNullOrWhiteSpace(_draft.Answer) => "Paste the answer first.",
        _ => null
    };

    private int CopiedCount(ConsultJarvisPromptKind kind) => kind switch {
        ConsultJarvisPromptKind.Direct => _draft.DirectCopiedCharacters,
        ConsultJarvisPromptKind.Discussion => _draft.DiscussionCopiedCharacters, _ => _draft.ExtractionCopiedCharacters };
    private void RecordWizardCopy(ConsultJarvisPromptKind kind, int length)
    {
        if (kind == ConsultJarvisPromptKind.Direct) { _draft.DirectCopiedCharacters = length; _draft.WizardPath = "direct"; }
        else if (kind == ConsultJarvisPromptKind.Discussion) { _draft.DiscussionCopiedCharacters = length; _draft.WizardPath = "discussion"; }
        else _draft.ExtractionCopiedCharacters = length;
        if (IsQuick) _draft.WizardInitialized = false;
        if (_wizardCopyResult != null) _wizardCopyResult.Text = $"Copied ({length:N0} characters). Paste it into ChatGPT and come back.";
        UpdateWizardNavigation();
    }

    private void WizardFieldChanged(string title)
    {
        if (title is "Topic" or "Page context" || title == _request.InputTitle) {
            _draft.DirectCopiedCharacters = _draft.DiscussionCopiedCharacters = _draft.ExtractionCopiedCharacters = 0;
        }
        if (title is "Your conversation" || title.Contains("Paste the complete conversation", StringComparison.Ordinal)) _draft.ExtractionCopiedCharacters = 0;
        if (IsQuick) _draft.WizardInitialized = false;
        UpdateWizardNavigation();
    }
    private void UpdateWizardNavigation()
    {
        if (IsQuick || _wizardNext == null || _wizardReason == null) return;
        string? reason = WizardBlockReason(); _wizardNext.IsEnabled = reason == null; _wizardReason.Text = reason ?? "";
    }
    private bool TryPageRecommendation(out JsonElement recommendation, out string error)
    {
        if (_request.ResponseFormat == null) return ConsultJarvisSessionStore.TryRecommendation(_draft.Answer, out recommendation, out error);
        try {
            var parsed = _request.ResponseFormat.Parse(_draft.Answer);
            if (parsed.Value is JsonElement value && value.ValueKind == JsonValueKind.Object) { recommendation = value; error = ""; return true; }
            error = parsed.Error ?? "The import could not be read.";
        }
        catch (Exception ex) { LogFailure("Parse page import", ex); error = SafeError(ex); }
        recommendation = default; return false;
    }

    private async Task ReturnToCallerAfterReviewAsync()
    {
        // MAUI can finish PopModalAsync before WinUI has detached the modal's focus
        // scope. Do not pop another page from inside that modal button continuation.
#if WINDOWS
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Rendered(object? sender, object args) => frame.TrySetResult();
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Rendered;
        try { await frame.Task.WaitAsync(TimeSpan.FromMilliseconds(350)); }
        catch (TimeoutException) { }
        finally { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Rendered; }
#else
        await Task.Delay(16);
#endif
        if (Navigation.NavigationStack.LastOrDefault() == this) await Navigation.PopAsync(animated: false);
    }
}
