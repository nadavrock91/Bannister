using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

// Reusable Quick Access entry point. Its caller supplies only the hosting page and user.
internal static class QuickAccessMenuButton
{
    private static Button Button(string text, ThemeKey color = ThemeKey.SecondaryButtonBackground) =>
        (new Button { Text = text, MinimumHeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, color)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty,
            color == ThemeKey.NeutralButtonBackground ? ThemeKey.NeutralButtonText : ThemeKey.ButtonPrimaryText);

    private static Label Label(string text) =>
        (new Label { Text = text, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, ThemeKey.CardText1);

    public static Button Create(ModeThemedPage page, QuickAccessActionService service, Func<string> username)
    {
        var button = (new Button
        {
            Text = "⋮", FontSize = 24, FontAttributes = FontAttributes.Bold,
            CornerRadius = 22, WidthRequest = 44, HeightRequest = 44,
            Padding = new Thickness(0), VerticalOptions = LayoutOptions.Center
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
            .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) =>
        {
            try { await ShowAsync(page, service, username()); }
            catch (Exception ex) { await NoticeAsync(page, "Quick Access", ex.Message); }
        };
        return button;
    }

    private static async Task ShowAsync(ModeThemedPage page, QuickAccessActionService service, string username)
    {
        var actions = await service.GetAllAsync(username);
        var list = new VerticalStackLayout { Spacing = 6 };
        var done = new TaskCompletionSource<Func<Task>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void Add(string name, Func<Task> run)
        {
            var button = Button(name);
            button.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(run);
            };
            list.Children.Add(button);
        }
        Add("➕ Add new quick access action", () => AddAsync(page, service, username));
        if (actions.Count > 0)
            Add("⚙️ Manage actions", () => QuickAccessActionManager.ShowAsync(page, service, username));
        foreach (var action in actions)
        {
            var current = action;
            Add(current.Title, () => ExecuteAsync(page, service, current));
        }
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(page, list, cancel, Label("Quick Access"), 560, 700);
        var selected = await done.Task;
        if (selected != null) await selected();
    }

    private static async Task<string?> ChooseAsync(ModeThemedPage page, string title, params string[] choices)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 6 };
        ViewportPopupHandle? popup = null;
        foreach (var choice in choices)
        {
            var button = Button(choice);
            button.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(choice);
            };
            body.Children.Add(button);
        }
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(page, body, cancel, Label(title), 560, 600);
        return await done.Task;
    }

    private static async Task<string?> InputAsync(ModeThemedPage page, string title, string hint, bool multiline)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Label(hint));
        InputView input;
        if (multiline)
            input = new Editor { AutoSize = EditorAutoSizeOption.Disabled, HeightRequest = 260,
                Placeholder = "Paste or type text here" };
        else
            input = new Entry { Placeholder = "Name" };
        input.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(input);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        save.Clicked += async (_, _) =>
        {
            string value = (input.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(value);
        };
        footer.Children.Add(cancel); footer.Children.Add(save);
        popup = ViewportPopup.Show(page, body, footer, Label(title), 600, multiline ? 580 : 300);
        return await done.Task;
    }

    private static async Task AddAsync(ModeThemedPage page, QuickAccessActionService service, string username)
    {
        if (service.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        string? kind = await ChooseAsync(page, "Action type", "Open video", "Prompt wrap (prefix)",
            "Prompt wrap (suffix)", "Copy to clipboard");
        if (kind == null) return;
        string? title = await InputAsync(page, "Action title", "Give this action a display name:", false);
        if (string.IsNullOrWhiteSpace(title)) return;
        if (kind == "Open video")
        {
            var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                [DevicePlatform.WinUI] = [".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".m4v"],
                [DevicePlatform.Android] = ["video/*"],
                [DevicePlatform.iOS] = ["public.movie"]
            });
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Pick video file", FileTypes = types });
            if (file == null) return;
            if (!File.Exists(file.FullPath)) { await NoticeAsync(page, "File not found", "That file does not exist."); return; }
            await service.CreateAsync(username, title, "open_video", file.FullPath);
        }
        else
        {
            bool wrap = kind.StartsWith("Prompt wrap", StringComparison.Ordinal);
            string? prompt = await InputAsync(page, wrap ? "Fixed prompt text" : "Clipboard text",
                wrap ? "Enter the text to add before or after pasted content:" : "Enter the text to copy when tapped:", true);
            if (string.IsNullOrWhiteSpace(prompt)) return;
            await service.CreateAsync(username, title, wrap ? "prompt_wrap" : "copy_to_clipboard", "",
                kind == "Prompt wrap (prefix)" ? "prefix" : kind == "Prompt wrap (suffix)" ? "suffix" : null, prompt);
        }
        await NoticeAsync(page, "Added", $"Quick access action '{title}' saved.");
    }

    private static async Task ExecuteAsync(ModeThemedPage page, QuickAccessActionService service, QuickAccessAction action)
    {
        if (action.ActionType == "copy_to_clipboard")
        {
            if (string.IsNullOrWhiteSpace(action.PromptText))
                await NoticeAsync(page, "Action broken", "This copy action has no text. Delete and recreate it.");
            else await ClipboardFeedback.CopyAsync(page, action.PromptText);
        }
        else if (action.ActionType == "prompt_wrap")
        {
            if (string.IsNullOrWhiteSpace(action.PromptText))
                await NoticeAsync(page, "Action broken", "This wrap action has no fixed prompt text. Delete and recreate it.");
            else await WrapAsync(page, action);
        }
        else if (action.ActionType == "open_video")
        {
            if (!File.Exists(action.FilePath))
            {
                string? choice = await ChooseAsync(page, $"The file for '{action.Title}' is missing. Delete this action?", "Delete", "Keep");
                if (choice == "Delete") await service.DeleteAsync(action.Id);
                return;
            }
            try { await Launcher.OpenAsync(new OpenFileRequest(action.Title, new ReadOnlyFile(action.FilePath))); }
            catch (Exception ex) { await NoticeAsync(page, "Open failed", ex.Message); }
        }
        else await NoticeAsync(page, "Unsupported action", $"Action type '{action.ActionType}' is not supported.");
    }

    private static async Task WrapAsync(ModeThemedPage page, QuickAccessAction action)
    {
        string key = $"prompt_wrap_last_input_{action.Username}_{action.Id}";
        string last = Preferences.Default.Get(key, "");
        var input = (new Editor { AutoSize = EditorAutoSizeOption.Disabled, HeightRequest = 220,
            Placeholder = "Paste content to wrap here" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Label($"Fixed {action.PromptType}: {action.PromptText}"));
        body.Children.Add(input);
        var tools = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var paste = Button("Paste from Clipboard");
        paste.Clicked += async (_, _) =>
        {
            try { input.Text = await Clipboard.Default.GetTextAsync() ?? ""; }
            catch (Exception ex) { await NoticeAsync(page, "Paste failed", ex.Message); }
        };
        var clear = Button("Clear"); clear.Clicked += (_, _) => input.Text = "";
        var restore = Button("Restore Last"); restore.IsVisible = last.Length > 0;
        restore.Clicked += (_, _) => input.Text = last;
        tools.Children.Add(paste); tools.Children.Add(clear); tools.Children.Add(restore);
        body.Children.Add(tools);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var close = Button("Close", ThemeKey.NeutralButtonBackground);
        var copy = Button("Wrap and Copy", ThemeKey.SuccessButtonBackground);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        copy.Clicked += async (_, _) =>
        {
            string text = (input.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (text.Length == 0) { await NoticeAsync(page, "Nothing to wrap", "Paste or type something first."); return; }
            Preferences.Default.Set(key, text);
            string wrapped = action.PromptType == "prefix" ? $"{action.PromptText}\n\n{text}" : $"{text}\n\n{action.PromptText}";
            await ClipboardFeedback.CopyAsync(page, wrapped);
        };
        footer.Children.Add(close); footer.Children.Add(copy);
        popup = ViewportPopup.Show(page, body, footer, Label(action.Title), 600, 650);
        await done.Task;
    }

    private static async Task NoticeAsync(ModeThemedPage page, string title, string message)
    {
        var done = new TaskCompletionSource();
        var close = Button("OK", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, Label(message), close, Label(title), 560, 400);
        await done.Task;
    }
}
