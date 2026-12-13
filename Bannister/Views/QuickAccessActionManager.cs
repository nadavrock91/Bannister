using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

// Shared management UI for Quick Access actions.
internal static class QuickAccessActionManager
{
    private static Label TextLabel(string text, int size = 13) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

    private static Button ActionButton(string text, ThemeKey background = ThemeKey.SecondaryButtonBackground) =>
        (new Button { Text = text, MinimumHeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Button.TextColorProperty, background == ThemeKey.NeutralButtonBackground
            ? ThemeKey.NeutralButtonText : ThemeKey.ButtonPrimaryText);

    public static async Task ShowAsync(ModeThemedPage page, QuickAccessActionService service, string username)
    {
        var list = new VerticalStackLayout { Spacing = 7 };
        var body = new VerticalStackLayout { Spacing = 8,
            Children = { TextLabel("Edit and organize your Quick Access actions here."), list } };
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var close = ActionButton("Close", ThemeKey.NeutralButtonBackground);
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };

        async Task RefreshAsync()
        {
            list.Children.Clear();
            var actions = await service.GetAllAsync(username);
            if (actions.Count == 0) list.Children.Add(TextLabel("No Quick Access actions yet."));
            for (int index = 0; index < actions.Count; index++)
            {
                var action = actions[index];
                var row = (new Frame { Padding = 8, CornerRadius = 8, HasShadow = false })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                    .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator);
                var contents = new VerticalStackLayout { Spacing = 5 };
                contents.Children.Add(TextLabel($"{action.Title} ({action.ActionType})", 14));
                var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                if (!service.IsReadOnly)
                {
                    if (action.ActionType is "prompt_wrap" or "copy_to_clipboard")
                    {
                        var edit = ActionButton("Edit prompt");
                        edit.Clicked += async (_, _) =>
                        {
                            await EditAsync(page, service, username, action);
                            await RefreshAsync();
                        };
                        buttons.Children.Add(edit);
                    }
                    if (index > 0)
                    {
                        var up = ActionButton("Move up");
                        up.Clicked += async (_, _) => { await service.MoveUpAsync(action.Id); await RefreshAsync(); };
                        buttons.Children.Add(up);
                    }
                    if (index < actions.Count - 1)
                    {
                        var down = ActionButton("Move down");
                        down.Clicked += async (_, _) => { await service.MoveDownAsync(action.Id); await RefreshAsync(); };
                        buttons.Children.Add(down);
                    }
                    var delete = ActionButton("Delete", ThemeKey.ErrorButtonBackground);
                    delete.Clicked += async (_, _) =>
                    {
                        if (!await ConfirmDeleteAsync(page, action.Title)) return;
                        await service.DeleteAsync(action.Id);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(delete);
                }
                contents.Children.Add(buttons);
                row.Content = contents;
                list.Children.Add(row);
            }
        }

        await RefreshAsync();
        popup = ViewportPopup.Show(page, body, close, TextLabel("Manage Quick Access actions", 18), 750, 760);
        await done.Task;
    }

    private static async Task EditAsync(ModeThemedPage page, QuickAccessActionService service,
        string username, QuickAccessAction action)
    {
        var title = (new Entry { Text = action.Title, Placeholder = "Action name" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);
        var prompt = (new Editor { Text = action.PromptText, Placeholder = "Prompt text",
            MinimumHeightRequest = 220, AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);
        var body = new VerticalStackLayout { Spacing = 7,
            Children = { TextLabel("Name"), title, TextLabel("Prompt text"), prompt } };
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("Cancel", ThemeKey.NeutralButtonBackground);
        var save = ActionButton("Save", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(save);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        save.Clicked += async (_, _) =>
        {
            string name = (title.Text ?? "").ReplaceLineEndings(" ").Trim();
            string text = (prompt.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (name.Length == 0 || text.Length == 0) return;
            if (!await service.UpdatePromptAsync(action.Id, username, name, text)) return;
            popup?.Close(); done.TrySetResult();
        };
        popup = ViewportPopup.Show(page, body, footer, TextLabel("Edit Quick Access prompt", 18), 700, 700);
        await done.Task;
    }

    private static async Task<bool> ConfirmDeleteAsync(ModeThemedPage page, string title)
    {
        var done = new TaskCompletionSource<bool>();
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("Cancel", ThemeKey.NeutralButtonBackground);
        var delete = ActionButton("Delete", ThemeKey.ErrorButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(delete);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(false); };
        delete.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(true); };
        popup = ViewportPopup.Show(page, TextLabel($"Delete '{title}'?"), footer,
            TextLabel("Delete Quick Access action", 18), 540, 350);
        return await done.Task;
    }
}
