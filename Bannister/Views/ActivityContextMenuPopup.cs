using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class ActivityContextMenuPopup
{
    private readonly TaskCompletionSource<string?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ViewportPopupHandle _popup;

    public ActivityContextMenuPopup(ContentPage page, Activity activity,
        IEnumerable<string> options, string? subtitle = null)
    {
        var header = new VerticalStackLayout { Spacing = 4 };
        header.Children.Add(ActivityNameView.Create(page, activity));
        if (!string.IsNullOrWhiteSpace(subtitle))
            header.Children.Add((new Label { Text = subtitle, FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));

        var body = new VerticalStackLayout { Spacing = 3 };
        foreach (string option in options)
        {
            var button = (new Button { Text = option, HorizontalOptions = LayoutOptions.Fill,
                LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) => Complete(option);
            body.Children.Add(button);
        }

        var cancel = (new Button { Text = "Cancel", HorizontalOptions = LayoutOptions.End })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        cancel.Clicked += (_, _) => Complete(null);
        _popup = ViewportPopup.Show(page, body, cancel, header, 520, 760);
    }

    private void Complete(string? answer)
    {
        _popup.Close();
        _result.TrySetResult(answer);
    }

    public Task<string?> GetResultAsync() => _result.Task;
}
