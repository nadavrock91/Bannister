using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

/// <summary>Shows a private activity's image until its own reveal control is used.</summary>
internal static class ActivityNameView
{
    public static string Text(Activity? activity) => activity == null ? "Private activity" :
        activity.IsImageOnly ? "🔒 Private activity" : activity.Name;

    public static void ShowFullName(ContentPage page, string name)
    {
        var content = (new Label { Text = name, LineBreakMode = LineBreakMode.WordWrap,
            FontSize = 16 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var close = (new Button { Text = "Close", HorizontalOptions = LayoutOptions.End })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        ViewportPopupHandle? popup = null;
        EventHandler? hide = null;
        hide = (_, _) =>
        {
            popup?.Close();
            page.Disappearing -= hide;
        };
        page.Disappearing += hide;
        close.Clicked += (_, _) =>
        {
            popup?.Close();
            page.Disappearing -= hide;
        };
        popup = ViewportPopup.Show(page, content, close,
            (new Label { Text = "Activity name", FontSize = 18 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 480, 360);
    }

    public static View Create(ContentPage page, Activity activity, string prefix = "",
        double fontSize = 12, double imageSize = 50, double rowHeight = 56,
        double maximumWidth = 320, bool wrapName = false, bool compactImageOnly = false,
        string? displayName = null)
    {
        if (!activity.IsImageOnly)
        {
            var publicName = new Label { Text = prefix + (displayName ?? activity.Name), FontSize = fontSize,
                FontAttributes = fontSize > 12 ? FontAttributes.Bold : FontAttributes.None,
                LineBreakMode = wrapName ? LineBreakMode.WordWrap :
                    fontSize > 12 ? LineBreakMode.TailTruncation : LineBreakMode.WordWrap,
                HorizontalOptions = LayoutOptions.Fill };
            if (fontSize > 12 && !wrapName) publicName.MaxLines = 3;
            return publicName.ThemeColor(Label.TextColorProperty,
                ThemeKey.CardText1, ThemeKey.PageText1);
        }

        // The row has the same height before and after reveal. Auto columns collapse when
        // the image or full-name button is hidden, leaving the name the remaining width.
        var row = new Grid
        {
            HeightRequest = rowHeight,
            MaximumHeightRequest = rowHeight,
            MaximumWidthRequest = maximumWidth,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            ColumnSpacing = 4,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        var visual = DailyDeadlineViewHelper.BuildActivityVisual(activity);
        View privateVisual = visual is Image image && CanDecodeImage(image) ? image :
            (new Label { Text = "🔒", FontSize = imageSize * 0.44,
                HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty,
                    ThemeKey.CardText2, ThemeKey.PageText2);
        privateVisual.WidthRequest = imageSize;
        privateVisual.HeightRequest = imageSize;
        if (compactImageOnly)
        {
            var host = new Grid { HorizontalOptions = LayoutOptions.Fill };
            var hidden = new HorizontalStackLayout
            {
                Spacing = 8, HorizontalOptions = LayoutOptions.Start,
                VerticalOptions = LayoutOptions.Center
            };
            hidden.Children.Add(privateVisual);
            var show = (new Button { Text = "👁", WidthRequest = 44, HeightRequest = 40,
                Padding = 0, FontSize = 14, VerticalOptions = LayoutOptions.Center })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            hidden.Children.Add(show);
            host.Children.Add(hidden);

            var revealed = new Grid
            {
                IsVisible = false, HorizontalOptions = LayoutOptions.Fill,
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
                ColumnSpacing = 8
            };
            var revealedName = (new Label
            {
                Text = activity.Name, FontSize = fontSize, FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            revealed.Add(revealedName, 0, 0);
            var hideButton = (new Button { Text = "Hide", HeightRequest = 40,
                VerticalOptions = LayoutOptions.Center })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            revealed.Add(hideButton, 1, 0);
            host.Children.Add(revealed);
            void SetCompactRevealed(bool value)
            {
                hidden.IsVisible = !value;
                revealed.IsVisible = value;
            }
            show.Clicked += (_, _) => SetCompactRevealed(true);
            hideButton.Clicked += (_, _) => SetCompactRevealed(false);
            EventHandler onDisappear = (_, _) => SetCompactRevealed(false);
            host.Loaded += (_, _) => page.Disappearing += onDisappear;
            host.Unloaded += (_, _) => page.Disappearing -= onDisappear;
            return host;
        }
        row.Add(privateVisual, 0, 0);

        var name = (new Label
        {
            Text = activity.Name,
            IsVisible = false,
            FontSize = fontSize,
            FontAttributes = fontSize > 12 ? FontAttributes.Bold : FontAttributes.None,
            MaxLines = 3,
            LineBreakMode = LineBreakMode.TailTruncation,
            VerticalTextAlignment = TextAlignment.Center,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Fill
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        row.Add(name, 1, 0);

        var full = (new Button { Text = "⋯", IsVisible = false,
            WidthRequest = 32, HeightRequest = 34, Padding = 0 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        full.Clicked += (_, _) => ShowFullName(page, activity.Name);
        row.Add(full, 2, 0);

        var reveal = (new Button { Text = "👁", WidthRequest = 44,
            HeightRequest = 34, Padding = new Thickness(2, 0), FontSize = 12 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        row.Add(reveal, 3, 0);

        void SetRevealed(bool revealed)
        {
            name.IsVisible = revealed;
            privateVisual.IsVisible = !revealed;
            full.IsVisible = revealed;
            reveal.Text = revealed ? "Hide" : "👁";
        }
        reveal.Clicked += (_, _) => SetRevealed(!name.IsVisible);
        var nameTap = new TapGestureRecognizer();
        nameTap.Tapped += (_, _) => SetRevealed(false);
        name.GestureRecognizers.Add(nameTap);
        EventHandler hide = (_, _) => SetRevealed(false);
        page.Disappearing += hide;
        row.Loaded += (_, _) =>
        {
            page.Disappearing -= hide;
            page.Disappearing += hide;
        };
        row.Unloaded += (_, _) => page.Disappearing -= hide;

        if (string.IsNullOrEmpty(prefix)) return row;
        var wrapper = new Grid { RowDefinitions = { new(GridLength.Auto), new(new GridLength(rowHeight)) },
            MaximumWidthRequest = maximumWidth, HorizontalOptions = LayoutOptions.Fill };
        wrapper.Add((new Label { Text = prefix, MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText2), 0, 0);
        wrapper.Add(row, 0, 1);
        return wrapper;
    }

    private static bool CanDecodeImage(Image image)
    {
        if (image.Source is not FileImageSource source || string.IsNullOrWhiteSpace(source.File))
            return false;
        try
        {
            using var stream = File.OpenRead(source.File);
            using var codec = SkiaSharp.SKCodec.Create(stream);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
                return false;
            using var bitmap = new SkiaSharp.SKBitmap(codec.Info);
            return codec.GetPixels(bitmap.Info, bitmap.GetPixels()) ==
                SkiaSharp.SKCodecResult.Success;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Activity image could not be opened: {ex.Message}");
            return false;
        }
    }
}
