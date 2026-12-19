using Bannister.Services;

namespace Bannister.Views;

internal static class MediaDialogs
{
    public static Label Label(string text, ThemeKey key = ThemeKey.CardText1, double size = 14) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, key);

    public static Button Button(string text, ThemeKey background = ThemeKey.SecondaryButtonBackground) =>
        (new Button { Text = text, MinimumHeightRequest = 42 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty,
            background == ThemeKey.NeutralButtonBackground ? ThemeKey.NeutralButtonText : ThemeKey.ButtonPrimaryText);

    public static Picker StylePicker(Picker picker) => picker
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);

    public static Entry StyleEntry(Entry entry) => entry
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);

    public static Editor StyleEditor(Editor editor) => editor
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);

    public static async Task<string?> ChooseAsync(ModeThemedPage page, string title,
        string message, params string[] choices)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Label(message));
        ViewportPopupHandle? popup = null;
        foreach (string choice in choices)
        {
            var option = Button(choice);
            option.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(choice);
            };
            body.Children.Add(option);
        }
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(page, body, cancel,
            Label(title, ThemeKey.CardText1, 18), 620, 540);
        return await done.Task;
    }

    public static async Task<string?> TextAsync(ModeThemedPage page, string title, string value,
        bool multiline = false, string cancelText = "Cancel")
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = StyleEditor(new Editor { Text = value, AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = multiline ? 120 : 46 });
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = Button(cancelText, ThemeKey.NeutralButtonBackground);
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(save);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        save.Clicked += async (_, _) =>
        {
            string text = (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(text);
        };
        popup = ViewportPopup.Show(page, editor, footer, Label(title, ThemeKey.CardText1, 18), 650, 400);
        return await done.Task;
    }

    public static async Task<bool> ConfirmAsync(ModeThemedPage page, string title, string message,
        string action = "Continue", string cancelText = "Cancel")
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = Button(cancelText, ThemeKey.NeutralButtonBackground);
        var proceed = Button(action, ThemeKey.WarningButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(proceed);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(false); };
        proceed.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(true); };
        popup = ViewportPopup.Show(page, Label(message), footer,
            Label(title, ThemeKey.CardText1, 18), 600, 400);
        return await done.Task;
    }

    public static async Task NoticeAsync(ModeThemedPage page, string title, string message)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var close = Button("OK", ThemeKey.InfoButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, Label(message), close,
            Label(title, ThemeKey.CardText1, 18), 600, 400);
        await done.Task;
    }
}
