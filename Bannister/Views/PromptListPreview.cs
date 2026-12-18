using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public static class PromptListPreview
{
    public static async Task<bool> ShowAsync(ModeThemedPage page, IReadOnlyList<PromptListItem> items,
        int? expectedCount = null, string action = "Accept list",
        Func<IReadOnlyList<PromptListItem>, string>? copyText = null,
        string copyFeedback = "List copied.")
    {
        items = items.Select(PromptListTextParser.WithoutDoNotMetadata)
            .Where(item => item.Prompt.Length > 0).ToList();
        var content = new VerticalStackLayout { Spacing = 8 };
        string count = $"Parsed {items.Count} items";
        if (expectedCount.HasValue && expectedCount.Value != items.Count)
            count += $" — expected {expectedCount.Value}. Check the split before continuing.";
        content.Children.Add((new Label { Text = count, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        for (int i = 0; i < items.Count; i++)
        {
            string preview = items[i].Prompt.ReplaceLineEndings("\n").Trim();
            if (preview.Length > 350) preview = preview[..350] + "…";
            content.Children.Add((new Label { Text = $"{i + 1}. {items[i].Title}\n{preview}",
                LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        }
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var accept = (new Button { Text = action, MinimumHeightRequest = 42 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancel = (new Button { Text = "Cancel", MinimumHeightRequest = 42 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        footer.Children.Add(accept);
        if (copyText != null)
        {
            var copy = (new Button { Text = "Copy", MinimumHeightRequest = 42 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            copy.Clicked += async (_, _) =>
                await ClipboardFeedback.CopyAsync(page, copyText(items), copyFeedback);
            footer.Children.Add(copy);
        }
        footer.Children.Add(cancel);
        var done = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        accept.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(true); };
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(false); };
        popup = ViewportPopup.Show(page, content, footer, null, 760, 720);
        return await done.Task;
    }
}
