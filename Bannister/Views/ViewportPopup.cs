using Bannister.Services;

namespace Bannister.Views;

public sealed class ViewportPopupHandle
{
    private readonly Grid _host;
    private readonly Grid _overlay;

    internal ViewportPopupHandle(Grid host, Grid overlay)
    {
        _host = host;
        _overlay = overlay;
    }

    public void Close() => _host.Children.Remove(_overlay);

    // Use when closing a popup is followed by navigation or another large layout change.
    // The next operation must not run inside the button click that removes the overlay.
    public Task CloseAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.Dispatcher.Dispatch(() =>
        {
            Close();
            _host.Dispatcher.Dispatch(() => done.TrySetResult());
        });
        return done.Task;
    }
}

public static class ViewportPopup
{
    // Use for dialogs opened without a direct button tap. Start the guard when the
    // footer is actually displayed, so a slow layout cannot consume the delay.
    public static void GuardInitialActions(View actions)
    {
        bool wasEnabled = actions.IsEnabled;
        actions.IsEnabled = false;
        actions.Opacity = 0.5;
        EventHandler? loaded = null;
        loaded = async (_, _) =>
        {
            actions.Loaded -= loaded;
            await Task.Delay(600);
            actions.IsEnabled = wasEnabled;
            actions.Opacity = 1;
        };
        actions.Loaded += loaded;
    }

    public static ViewportPopupHandle Show(
        ContentPage page,
        View scrollContent,
        View? footer = null,
        View? header = null,
        double maximumWidth = 900,
        double maximumHeight = 760)
    {
        var host = EnsureOverlayHost(page);
        var overlay = (new Grid
        {
            Padding = new Thickness(20),
            ZIndex = 1000
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

        var layout = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            },
            RowSpacing = 10,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };

        if (header != null)
        {
            Grid.SetRow(header, 0);
            layout.Children.Add(header);
        }

        var scroll = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            Content = scrollContent
        };
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);

        if (footer != null)
        {
            Grid.SetRow(footer, 2);
            layout.Children.Add(footer);
        }

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            MaximumWidthRequest = maximumWidth,
            MaximumHeightRequest = maximumHeight,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            Content = layout
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
          .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator);
        overlay.Children.Add(card);
        host.Children.Add(overlay);
        return new ViewportPopupHandle(host, overlay);
    }

    private static Grid EnsureOverlayHost(ContentPage page)
    {
        // A popup must not participate in an existing content grid's auto-sized rows.
        // Keep overlays in a separate, single-cell grid covering the page.
        if (page.Content is Grid grid && grid.RowDefinitions.Count == 0 &&
            grid.ColumnDefinitions.Count == 0) return grid;

        var existing = page.Content;
        var host = new Grid();
        page.Content = null;
        if (existing != null) host.Children.Add(existing);
        page.Content = host;
        return host;
    }
}
