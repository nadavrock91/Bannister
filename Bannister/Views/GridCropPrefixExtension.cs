using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

// Caller-owned prefix policy for the generic grid cutter.
public sealed class GridCropPrefixExtension
{
    private readonly string _username;
    private readonly HookPrefixService _prefixes;
    private readonly bool _isReadOnly;
    private readonly Switch _required = new();
    private readonly Entry _prefixText;
    private HookCropperSettings? _settings;
    private HookPrefixSession? _activeSession;
    private bool _loading;
    private bool _initialized;
    private string? _settingsError;

    public View View { get; }

    public GridCropPrefixExtension(string username, HookPrefixService prefixes, bool isReadOnly)
    {
        _username = username;
        _prefixes = prefixes;
        _isReadOnly = isReadOnly;
        _required.IsEnabled = !isReadOnly;
        _prefixText = (new Entry
        {
            Placeholder = "Prefix from the active hook session",
            IsEnabled = !isReadOnly
        }).ThemeColor(Entry.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var content = new VerticalStackLayout { Spacing = 8 };
        content.Children.Add(new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                _required,
                (new Label { Text = "Require prefix before crop",
                    VerticalOptions = LayoutOptions.Center })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
            }
        });
        content.Children.Add((new Label
        {
            Text = "Prefix text (requires an active hook session when required)",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        content.Children.Add(_prefixText);
        View = content;
        _required.Toggled += async (_, _) =>
        {
            if (_loading || _settings == null || _isReadOnly) return;
            _settings.RequirePrefixBeforeCrop = _required.IsToggled;
            try
            {
                await _prefixes.SaveSettingsAsync(_settings);
                _settingsError = null;
            }
            catch (Exception ex) { _settingsError = ex.Message; }
        };
    }

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _loading = true;
        try
        {
            try { _settings = await _prefixes.GetSettingsAsync(_username); }
            catch (Exception ex) when (_isReadOnly)
            {
                throw new InvalidOperationException(
                    "This secondary device needs a fresh sync before prefix tracking can be shown.", ex);
            }
            _required.IsToggled = _settings.RequirePrefixBeforeCrop;
            _prefixText.Text = _settings.LastPrefixText;
            _initialized = true;
        }
        finally { _loading = false; }
    }

    public async Task<string?> ValidateAsync()
    {
        if (_settingsError != null) return _settingsError;
        if (_settings == null) await InitializeAsync();
        try { _activeSession = await _prefixes.GetActiveSessionAsync(_username); }
        catch (Exception ex) when (_isReadOnly)
        {
            throw new InvalidOperationException(
                "This secondary device needs a fresh sync before prefix tracking can be shown.", ex);
        }
        string text = (_prefixText.Text ?? "").ReplaceLineEndings("\n").Trim();
        if (_required.IsToggled && (_activeSession == null || text.Length == 0))
            return "Start a prefix session and enter its prefix before cropping, or turn off Require prefix before crop.";
        if (!_isReadOnly && _settings != null && _settings.LastPrefixText != text)
        {
            _settings.LastPrefixText = text;
            await _prefixes.SaveSettingsAsync(_settings);
        }
        if (_activeSession != null && text.Length > 0)
        {
            _activeSession.PrefixText = text;
            if (!_isReadOnly) await _prefixes.SaveSessionAsync(_activeSession);
        }
        return null;
    }

    public async Task RecordCropAsync(GridCuttingPage page, int count)
    {
        if (_activeSession == null || _isReadOnly || count == 0) return;
        await _prefixes.UpdateSessionCropResultAsync(_activeSession.Id,
            count, _activeSession.TotalExtraordinary ?? 0);
        string? answer = await page.DisplayPromptAsync(
            $"How many of the {count} cropped were extraordinary?",
            "Enter a number:", "Save", "Skip", keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(answer)) return;
        if (!int.TryParse(answer.ReplaceLineEndings("\n"), out int extraordinary) || extraordinary < 0)
        {
            await page.DisplayAlert("Invalid Count", "Enter a valid number.", "OK");
            return;
        }
        await _prefixes.UpdateSessionCropResultAsync(_activeSession.Id, count, extraordinary);
    }
}
