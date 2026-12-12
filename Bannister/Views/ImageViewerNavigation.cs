using Bannister.Services;

namespace Bannister.Views;

// Image, paging controls and input wiring shared by image viewers. Callers supply what gestures do.
internal sealed class ImageViewerNavigation
{
    private readonly Func<Task> _swipeLeft;
    private readonly Func<Task> _swipeRight;
    public Image Image { get; }
    public Button PreviousButton { get; }
    public Button NextButton { get; }
#if WINDOWS
    public Entry KeyboardInput { get; }
#endif

    public ImageViewerNavigation(Func<Task> previous, Func<Task> next,
        Func<Task> swipeLeft, Func<Task> swipeRight
#if WINDOWS
        , Func<Windows.System.VirtualKey, Task<bool>>? shortcut = null
#endif
        )
    {
        _swipeLeft = swipeLeft;
        _swipeRight = swipeRight;
        Image = new Image { Aspect = Aspect.AspectFit,
            HeightRequest = DeviceInfo.Idiom == DeviceIdiom.Phone ? 520 : 680 };
        AttachSwipes(Image);
        PreviousButton = CreateButton("← Prev", previous);
        NextButton = CreateButton("Next →", next);
#if WINDOWS
        KeyboardInput = (new Entry { Placeholder = "Keyboard shortcuts here", WidthRequest = 190 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);
        KeyboardInput.HandlerChanged += (_, _) =>
        {
            if (KeyboardInput.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox native)
                native.PreviewKeyDown += async (_, args) =>
                {
                    bool handled;
                    if (args.Key == Windows.System.VirtualKey.Left)
                    {
                        await previous(); handled = true;
                    }
                    else if (args.Key == Windows.System.VirtualKey.Right)
                    {
                        await next(); handled = true;
                    }
                    else handled = shortcut != null && await shortcut(args.Key);
                    args.Handled = handled;
                };
        };
#endif
    }

    public void SetBounds(int index, int count)
    {
        PreviousButton.IsEnabled = index > 0;
        NextButton.IsEnabled = index < count - 1;
    }

    public void AttachSwipes(View target)
    {
        target.GestureRecognizers.Add(new SwipeGestureRecognizer { Direction = SwipeDirection.Left,
            Command = new Command(async () => await _swipeLeft()) });
        target.GestureRecognizers.Add(new SwipeGestureRecognizer { Direction = SwipeDirection.Right,
            Command = new Command(async () => await _swipeRight()) });
    }

    private static Button CreateButton(string title, Func<Task> action)
    {
        var button = (new Button { Text = title, MinimumHeightRequest = 42 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) => await action();
        return button;
    }
}
