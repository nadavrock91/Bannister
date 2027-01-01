using Bannister.Services;
using System.Diagnostics;

namespace Bannister.Views;

public sealed partial class ConsultJarvisPage
{
    private ConsultJarvisVisibilitySummary _visibility = new(0, 0, 0, 0);
    private readonly Label _evidencePrivacyNotice = PageText("All points visible in this mode.");
    private readonly Label _focusPrivacyNotice = PageText("Focus Context has no privacy filter.");
    private ViewportPopupHandle? _privacyPopup;
    private TaskCompletionSource<string?>? _privacyChoice;

    private async Task RefreshEvidencePrivacyAsync(ConsultJarvisTiming timing)
    {
        _visibility = _persona.Id == 0 ? new(0, 0, 0, 0) :
            await timing.MeasureAsync("scoped visibility counts (no hidden text)", () => Task.Run(() =>
                Service.GetConsultEvidenceVisibilityAsync(_request.Username, _persona.Id, _mode,
                    _draft.SourceGame, RequestedEvidenceIds)));
        _evidencePrivacyNotice.Text = _visibility.EvidenceNotice(_mode);
        timing.Info($"visible points={_visibility.Visible}; points hidden by mode={_visibility.Hidden}");
    }

    private async Task<bool> ConfirmEvidencePrivacyAsync(bool extraction, bool direct = false)
    {
        TraceAction("Checking evidence visibility before copying");
        using var timing = new ConsultJarvisTiming(extraction ? "extraction privacy notice" : "discussion privacy notice");
        await LoadContextLinksAsync();
        if (_request.AllowEvidence) await RefreshEvidencePrivacyAsync(timing);
        else _visibility = new(0, 0, 0, 0);
        if (!await ConfirmCopyModeAsync(_mode)) return false;
        int hidden = _visibility.Hidden + _draft.LinkedEvidence.HiddenItems + _contextLinks.Sum(l => l.Hidden);
        if (IsInstant) {
            _instantHidden = _visibility.Hidden + _draft.LinkedEvidence.HiddenItems +
                _contextLinks.SelectMany(l => l.HiddenPrivateIds.Concat(l.HiddenPublicIds)).Distinct().Count();
            return true;
        }
        if (hidden == 0 && !FocusEvidenceRequested) return true;
        string message = _request.AllowEvidence ? _visibility.CopyNotice(_mode) : "";
        int privateContext = _contextLinks.SelectMany(l => l.HiddenPrivateIds).Distinct().Count();
        int publicContext = _contextLinks.SelectMany(l => l.HiddenPublicIds).Distinct().Count();
        if (privateContext + publicContext > 0) message += $"\n\n{privateContext + publicContext} {(publicContext == 0 ? "private " : privateContext == 0 ? "public " : "")}points won't be included because you're in {ConsultJarvisVisibilitySummary.ModeName(_mode)} mode.";
        if (_request.EvidenceProvider != null) message += "\n\n" + LinkedPrivacyNotice;
        if (_draft.IncludeFocus)
            message += "\n\nFocus Context has no privacy filter. " + (extraction
                ? "Active Focus Context points and any Focus Context text in the pasted conversation will be included."
                : "Active Focus Context points will be included.");
        string copy = hidden > 0 ? "Copy anyway" : "Copy prompt";
        string? choice = await PrivacyChoiceAsync(direct ? "Copy direct prompt?" : extraction ? "Copy extraction prompt?" : "Copy discussion prompt?",
            message, hidden > 0 ? [copy, "Switch mode"] : [copy]);
        if (choice == "Switch mode") { await SwitchPrivacyModeAsync(); return false; }
        if (choice == copy) { TraceAction("Privacy confirmation accepted"); return true; }
        Notice("Copy canceled. Nothing was copied.");
        return false;
    }

    private async Task SwitchPrivacyModeAsync()
    {
        string[] modes = _mode switch
        {
            ActivityDisplayMode.PublicOnly => ["Private", "All"],
            ActivityDisplayMode.PrivateOnly => ["Public", "All"],
            _ => ["Public", "Private"]
        };
        string? choice = await PrivacyChoiceAsync("Switch display mode",
            "Each mode has its own saved draft. Nothing is copied automatically. Review the evidence and press Copy again after switching.", modes);
        if (choice == null) { Notice("Mode switch canceled. Nothing was copied."); return; }
        var next = choice switch { "Public" => ActivityDisplayMode.PublicOnly, "Private" => ActivityDisplayMode.PrivateOnly, _ => ActivityDisplayMode.All };
        _saveDelay?.Cancel();
        if (!await SaveAsync()) return;
        var privacy = ConsultJarvisFlow.Resolve<PrivacyModeService>(this);
        privacy.SetDisplayMode(_request.Username, next);
        if (privacy.GetDisplayMode(_request.Username) != next)
        { _status.Text = "The display mode could not be changed. Please try again from Settings."; return; }
        _initialized = false;
        await InitializeAsync();
        if (_initialized) _status.Text = $"Switched to {choice} mode. Review the evidence before copying.";
    }

    private Task<string?> PrivacyChoiceAsync(string title, string message, params string[] choices)
    {
        ClosePrivacyChoice(null);
        _privacyChoice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = _privacyChoice;
        var body = new VerticalStackLayout { Spacing = 10, Children = { CardText(message, 15) } };
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (string? choice in choices.Cast<string?>().Append(null))
        {
            var button = new Button { Text = choice ?? "Cancel", MinimumHeightRequest = 44, Margin = new Thickness(0, 0, 8, 4) }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) => ClosePrivacyChoice(choice);
            footer.Children.Add(button);
        }
        TraceAction("Waiting for " + title.ToLowerInvariant());
        try { _privacyPopup = ViewportPopup.Show(HostPage, body, footer, CardText(title, 20), 650, 480); }
        catch { ClosePrivacyChoice(null); throw; }
        Debug.WriteLine("[Consult Jarvis] Privacy confirmation displayed in the permanent page overlay host");
        return completion.Task;
    }

    private void ClosePrivacyChoice(string? result)
    {
        if (_privacyChoice != null) Debug.WriteLine($"[Consult Jarvis] Privacy choice: {result ?? "canceled/dismissed"}");
        _privacyPopup?.Close(); _privacyPopup = null;
        var completion = _privacyChoice; _privacyChoice = null;
        completion?.TrySetResult(result);
    }
}
