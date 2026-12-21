using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

/// <summary>Displays an activity without exposing image-only names until explicitly revealed.</summary>
internal static class ActivityNameView
{
    public static string Text(Activity? activity) => activity == null ? "Private activity" :
        activity.IsImageOnly ? "🔒 Private activity" : activity.Name;

    public static View Create(Page page, Activity activity, string prefix = "")
    {
        if (!activity.IsImageOnly)
            return (new Label { Text = prefix + activity.Name, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

        var row = new HorizontalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center };
        if (!string.IsNullOrEmpty(prefix))
            row.Children.Add((new Label { Text = prefix, VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var visual = DailyDeadlineViewHelper.BuildActivityVisual(activity);
        row.Children.Add(visual is Image ? visual :
            (new Label { Text = "🔒 Private activity", VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        var name = (new Label { Text = activity.Name, IsVisible = false,
            VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        row.Children.Add(name);
        var reveal = (new Button { Text = "👁", Padding = new Thickness(4, 0),
            MinimumWidthRequest = 32, HeightRequest = 32 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        reveal.Clicked += (_, _) => name.IsVisible = !name.IsVisible;
        EventHandler hide = (_, _) => name.IsVisible = false;
        page.Disappearing += hide;
        row.Unloaded += (_, _) => page.Disappearing -= hide;
        row.Children.Add(reveal);
        return row;
    }
}
