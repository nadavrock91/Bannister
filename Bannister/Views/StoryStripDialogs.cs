using Bannister.Services;

namespace Bannister.Views;

internal static class StoryStripDialogs
{
    public static Label Label(string text, ThemeKey key = ThemeKey.CardText1, double size = 14) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, key);

    public static Button Button(string text, ThemeKey background = ThemeKey.SecondaryButtonBackground) =>
        (new Button { Text = text, MinimumHeightRequest = 42 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

    public static async Task<string?> TextAsync(ModeThemedPage page, string title, string value,
        bool multiline = false)
    {
        var done = new TaskCompletionSource<string?>();
        var editor = (new Editor { Text = value, AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = multiline ? 120 : 46 })
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(save);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(null); };
        save.Clicked += (_, _) => { popup?.Close(); done.TrySetResult((editor.Text ?? "").ReplaceLineEndings("\n").Trim()); };
        popup = ViewportPopup.Show(page, editor, footer, Label(title, ThemeKey.CardText1, 18), 650, 400);
        return await done.Task;
    }

    public static async Task<bool> ConfirmAsync(ModeThemedPage page, string title, string message,
        string action = "Continue")
    {
        var done = new TaskCompletionSource<bool>();
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        var proceed = Button(action, ThemeKey.WarningButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(proceed);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(false); };
        proceed.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(true); };
        popup = ViewportPopup.Show(page, Label(message), footer,
            Label(title, ThemeKey.CardText1, 18), 600, 400);
        return await done.Task;
    }

    public static async Task NoticeAsync(ModeThemedPage page, string title, string message)
    {
        var done = new TaskCompletionSource();
        var close = Button("OK", ThemeKey.InfoButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, Label(message), close,
            Label(title, ThemeKey.CardText1, 18), 600, 400);
        await done.Task;
    }
}
