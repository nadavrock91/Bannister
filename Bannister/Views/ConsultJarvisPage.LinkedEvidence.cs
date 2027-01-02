using Bannister.Services;

namespace Bannister.Views;

/// <summary>The provider must omit entries hidden in DisplayMode. The shared flow additionally redacts image-only activity names.</summary>
public sealed record ConsultJarvisEvidenceQuery(string Username, ActivityDisplayMode DisplayMode);

public sealed partial class ConsultJarvisPage
{
    private string PromptContext => (_draft.LinkedEvidence with {
        Sections = _draft.LinkedEvidence.Sections.Concat(_draft.ContextLinkSections).ToList()
    }).AppendTo(_draft.Context, _request.InputTitle ?? (HasInputSnippets ? "Your input" : null), _draft.Input);

    private void ValidateCallerInput()
    {
        if (_request.RequireInput && string.IsNullOrWhiteSpace(_draft.Input))
            throw new InvalidOperationException($"Enter {_request.InputTitle ?? "your input"} before copying the prompt.");
    }

    private async Task LoadLinkedEvidenceAsync(bool refresh = false)
    {
        await LoadContextLinksAsync();
        if (_request.EvidenceProvider == null) { _draft.LinkedEvidence = new([]); _draft.LinkedEvidenceLoaded = false; return; }
        if (!_draft.LinkedEvidenceLoaded || refresh || _draft.LinkedEvidenceVersion != _request.EvidenceVersion) {
            if (_loading) _loadingStep.Text = "Loading linked page data…";
            else TraceAction("Loading linked page data");
            var evidence = await _request.EvidenceProvider(new(_request.Username, _mode));
            if (!await ConfirmCopyModeAsync(_mode)) throw new InvalidOperationException("Display mode changed while loading linked data.");
            _draft.LinkedEvidence = evidence;
            _draft.LinkedEvidenceLoaded = true;
            _draft.LinkedEvidenceVersion = _request.EvidenceVersion;
        }
        var snapshot = _draft.LinkedEvidence;
        _draft.LinkedEvidence = snapshot with {
            Sections = snapshot.Sections.Select(s => s with { Label = _redact(s.Label), Text = _redact(s.Text) }).ToList(),
            PrivacyNotice = snapshot.PrivacyNotice == null ? null : _redact(snapshot.PrivacyNotice)
        };
    }

    private void RenderLinkedEvidence()
    {
        _body.Children.Add(PageText("Linked data", 17));
        RenderContextLinks();
        if (_request.EvidenceProvider == null) return;
        foreach (var section in _draft.LinkedEvidence.Sections)
            _body.Children.Add(PageText($"{section.Label}: {section.ItemCount} included" +
                (section.OmittedCount > 0 ? $" · {section.OmittedCount} omitted" : "")));
        _body.Children.Add(PageText(LinkedPrivacyNotice));
        if (_draft.LinkedEvidence.HiddenItems > 0) _body.Children.Add(Action("Switch display mode", SwitchPrivacyModeAsync));
        _body.Children.Add(Action("Refresh linked data", async () => { await LoadLinkedEvidenceAsync(true); await SaveAsync(); Render(); }));
    }

    private string LinkedPrivacyNotice => _draft.LinkedEvidence.HiddenItems > 0
        ? $"{_draft.LinkedEvidence.HiddenItems} linked items are hidden in {ConsultJarvisVisibilitySummary.ModeName(_mode)} mode and won't be included. " + _draft.LinkedEvidence.PrivacyNotice
        : _draft.LinkedEvidence.PrivacyNotice ?? "All linked data visible in this mode.";
}
