using Bannister.Services;

namespace Bannister.Views;

internal static class TextFlagPrompt
{
    public static Task<string?> ChooseAsync(ContentPage page, string title,
        IEnumerable<string> choices, View? contextView = null)
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 6 };
        ViewportPopupHandle? popup = null;
        foreach (string choice in choices)
        {
            var button = (new Button { Text = choice, HorizontalOptions = LayoutOptions.Fill,
                LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(choice); };
            body.Children.Add(button);
        }
        var cancel = (new Button { Text = "Cancel", HorizontalOptions = LayoutOptions.End })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        cancel.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(null); };
        var header = new VerticalStackLayout { Spacing = 4 };
        header.Children.Add((new Label { Text = title, FontSize = 18 })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        if (contextView != null) header.Children.Add(contextView);
        popup = ViewportPopup.Show(page, body, cancel, header, 520, 520);
        return result.Task;
    }

    public static Task<(string Text, bool Flag)?> ShowAsync(ContentPage page, string title,
        string textLabel, string initialText, string flagLabel, bool initialFlag,
        bool showFlag = true)
    {
        var result = new TaskCompletionSource<(string, bool)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = (new Editor { Text = initialText, AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 72, MaximumHeightRequest = 140 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText);
        var flag = new Switch { IsToggled = initialFlag, IsVisible = showFlag };
        var flagRow = new HorizontalStackLayout { Spacing = 8, IsVisible = showFlag };
        flagRow.Children.Add(flag);
        flagRow.Children.Add((new Label { Text = flagLabel, VerticalOptions = LayoutOptions.Center })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add((new Label { Text = textLabel })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        body.Children.Add(input);
        body.Children.Add(flagRow);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var save = (new Button { Text = "Save" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(null); };
        save.Clicked += (_, _) =>
        {
            string text = (input.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (string.IsNullOrWhiteSpace(text)) return;
            popup?.Close();
            result.TrySetResult((text, flag.IsToggled));
        };
        popup = ViewportPopup.Show(page, body, footer,
            (new Label { Text = title, FontSize = 18 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
            520, 420);
        return result.Task;
    }
}
