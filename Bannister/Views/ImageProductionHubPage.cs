using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Bannister.Views;

public class ImageProductionHubPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly DatabaseService _db;

    public ImageProductionHubPage(AuthService auth, DatabaseService db)
    {
        _auth = auth;
        _db = db;

        Title = "Image Production";


        var stack = new VerticalStackLayout
        {
            Padding = 20,
            Spacing = 16,
            Children =
            {
                (new Label
                {
                    Text = "🎨 Image Production",
                    FontSize = 26,
                    FontAttributes = FontAttributes.Bold,
                    HorizontalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true),
                CreateHubCard(
                    "Project Images",
                    "Project-based image prompt workflows (Hook First Frame, Clip Start Frame)",
                    OnProjectImagesTapped),
                CreateHubCard(
                    "Hooks Creation",
                    "Standalone scroll-stopping hook image prompt generator",
                    OnHooksCreationTapped)
            }
        };

        Content = new ScrollView { Content = stack };
    }

    private Frame CreateHubCard(string title, string subtitle, EventHandler<TappedEventArgs> tapped)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };

        var textStack = new VerticalStackLayout { Spacing = 4 };
        textStack.Children.Add((new Label
        {
            Text = title,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        textStack.Children.Add((new Label
        {
            Text = subtitle,
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));

        grid.Add(textStack, 0, 0);
        grid.Add((new Label
        {
            Text = "→",
            FontSize = 24,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true), 1, 0);

        var frame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            Content = grid
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
        var tap = new TapGestureRecognizer();
        tap.Tapped += tapped;
        frame.GestureRecognizers.Add(tap);
        return frame;
    }

    private async void OnProjectImagesTapped(object? sender, TappedEventArgs e)
    {
        await Navigation.PushAsync(new ImageProductionPage(_auth, new ImageProductionService(_db)));
    }

    private async void OnHooksCreationTapped(object? sender, TappedEventArgs e)
    {
        var services = Application.Current?.Handler?.MauiContext?.Services
            ?? throw new InvalidOperationException("Services not available.");
        var hookWordService = services.GetService<HookWordService>()
            ?? throw new InvalidOperationException("HookWordService not available.");
        var customPrompts = services.GetService<CustomPromptService>()
            ?? throw new InvalidOperationException("CustomPromptService not available.");
        var cropPresets = services.GetService<CropPresetService>()
            ?? throw new InvalidOperationException("CropPresetService not available.");
        var panelSaver = services.GetService<IPanelSaver>()
            ?? throw new InvalidOperationException("IPanelSaver not available.");
        var doNotService = services.GetService<DoNotService>()
            ?? throw new InvalidOperationException(
                "DoNotService not available.");
        var hookPrefixes = services.GetService<HookPrefixService>()
            ?? throw new InvalidOperationException(
                "HookPrefixService not available.");
        var appSettings = services.GetService<AppSettingsService>()
            ?? throw new InvalidOperationException(
                "AppSettingsService not available.");
        var files = services.GetService<IAgentBatchFilePlatform>()
            ?? throw new InvalidOperationException("Image picker service not available.");
        await Navigation.PushAsync(
            new HooksHubPage(
                _auth,
                hookWordService,
                customPrompts,
                cropPresets,
                panelSaver,
                doNotService,
                hookPrefixes,
                appSettings,
                files));
    }
}
