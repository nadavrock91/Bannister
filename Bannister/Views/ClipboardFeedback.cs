using Bannister.Services;

namespace Bannister.Views;

internal static class ClipboardFeedback
{
    public static async Task<bool> CopyAsync(
        ModeThemedPage page,
        string text,
        string successMessage = "Copied to clipboard.", bool verifyText = false, bool showFeedback = true)
    {
        bool copied;
        string? error = null;
        try
        {
            await Clipboard.Default.SetTextAsync(text);
            if (verifyText && !string.Equals(await Clipboard.Default.GetTextAsync(), text, StringComparison.Ordinal))
                throw new InvalidOperationException("The clipboard did not retain the complete prompt. Please retry copying.");
            copied = true;
        }
        catch (Exception ex)
        {
            copied = false;
            error = ex.Message;
        }

        if (!showFeedback) return copied;
        var label = (new Label
        {
            Text = copied ? successMessage : $"Could not copy to the clipboard: {error}",
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, copied ? ThemeKey.SuccessText : ThemeKey.ErrorText);

        var popup = ViewportPopup.Show(page, label, maximumWidth: 450, maximumHeight: 110);
        page.Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(copied ? 1.8 : 2.5), popup.Close);
        return copied;
    }
}
