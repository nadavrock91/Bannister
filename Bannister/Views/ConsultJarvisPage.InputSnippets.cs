using System.Security.Cryptography;
using System.Text;
using Bannister.Services;

namespace Bannister.Views;

public sealed partial class ConsultJarvisPage
{
    private bool HasInputSnippets => _request.InputSnippets is { Count: > 0 };
    private string SnippetPreferenceKey(string id)
    {
        string scope = _request.InputSnippetScope ?? _request.InputSettingsScope ?? _request.SessionKey;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_request.Username + "\n" + scope + "\n" + id)));
        return "jarvis_input_snippet_" + hash;
    }
    private bool SnippetEnabled(ConsultJarvisInputSnippet snippet) => Preferences.Default.Get(SnippetPreferenceKey(snippet.Id), snippet.DefaultEnabled);

    private void SetCallerInput(string text)
    {
        ConsultJarvisSnippetText.Observe(_draft.Input, text, _draft.InputSnippetInsertions);
        _draft.Input = text;
    }
    private bool InitializeInputSnippets()
    {
        if (!HasInputSnippets) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string before = _draft.Input;
        foreach (var snippet in _request.InputSnippets!) {
            if (string.IsNullOrWhiteSpace(snippet.Id) || !ids.Add(snippet.Id))
                throw new ArgumentException("Input snippets need unique, non-empty IDs within the caller.");
            _draft.Input = ConsultJarvisSnippetText.SetEnabled(_draft.Input, snippet.Id, _redact(snippet.Text), SnippetEnabled(snippet), _draft.InputSnippetInsertions);
        }
        if (before == _draft.Input) return false;
        WizardFieldChanged(_request.InputTitle ?? "Page context");
        return true;
    }
    private void RenderCallerInput(double height, bool clearable = false)
    {
        int version = _renderVersion;
        Editor? editor = null;
        foreach (var snippet in _request.InputSnippets ?? []) {
            var check = new CheckBox { IsChecked = SnippetEnabled(snippet) }.ThemeColor(CheckBox.ColorProperty, ThemeKey.ButtonPrimaryBackground);
            SemanticProperties.SetDescription(check, _redact(snippet.Label));
            var label = IsQuick ? CardText(_redact(snippet.Label), 14) : PageText(_redact(snippet.Label), 14);
            label.VerticalOptions = LayoutOptions.Center;
            _body.Children.Add(new HorizontalStackLayout { Spacing = 6, Children = { check, label } });
            check.CheckedChanged += async (_, _) => {
                if (_loading || version != _renderVersion || _draft.FinishedAtUtc != null || editor == null) return;
                await RunActionAsync("Change input snippet", async () => {
                    Preferences.Default.Set(SnippetPreferenceKey(snippet.Id), check.IsChecked);
                    string before = _draft.Input;
                    _draft.Input = ConsultJarvisSnippetText.SetEnabled(before, snippet.Id, _redact(snippet.Text), check.IsChecked, _draft.InputSnippetInsertions);
                    if (_draft.Input != before) {
                        WizardFieldChanged(_request.InputTitle ?? "Page context");
                        editor.Text = _draft.Input;
                    }
                    await SaveAsync();
                });
            };
        }
        editor = Field(_request.InputTitle ?? "Your input", _draft.Input, SetCallerInput, height, clearable);
    }
}
