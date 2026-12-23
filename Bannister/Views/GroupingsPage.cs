using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

/// <summary>
/// Page for managing custom activity groupings.
/// Shows all groupings with activity counts, allows creating/renaming/deleting,
/// and tapping a grouping opens ActivityGamePage in grouping mode.
/// </summary>
public class GroupingsPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly ActivityGroupingService _groupingService;
    private readonly PrivacyModeService _privacyMode;
    private readonly DatabaseService _db;
    private VerticalStackLayout _listContainer;

    public GroupingsPage(AuthService auth, ActivityGroupingService groupingService,
        PrivacyModeService privacyMode, DatabaseService db)
    {
        _auth = auth;
        _groupingService = groupingService;
        _privacyMode = privacyMode;
        _db = db;

        Title = "Groupings";


        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadGroupingsAsync();
    }

    private void BuildUI()
    {
        var scrollView = new ScrollView();
        var mainStack = new VerticalStackLayout
        {
            Padding = 24,
            Spacing = 16
        };

        mainStack.Children.Add((new Label
        {
            Text = "📂 Activity Groupings",
            FontSize = 28,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true));

        mainStack.Children.Add((new Label
        {
            Text = "Custom views across all games",
            FontSize = 14
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigo, ThemeKey.PageText1, classifyPageText: true));

        _listContainer = new VerticalStackLayout { Spacing = 10 };
        mainStack.Children.Add(_listContainer);

        // Add grouping button
        var btnAdd = (new Button
        {
            Text = "+ Add Grouping",
            CornerRadius = 8,
            HeightRequest = 50,
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 10, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        btnAdd.Clicked += OnAddGroupingClicked;
        btnAdd.IsEnabled = !_db.IsReadOnly;
        mainStack.Children.Add(btnAdd);

        scrollView.Content = mainStack;
        Content = scrollView;
    }

    private async Task LoadGroupingsAsync()
    {
        _listContainer.Children.Clear();

        var mode = _privacyMode.GetDisplayMode(_auth.CurrentUsername);
        var groupings = (await _groupingService.GetGroupingsAsync(_auth.CurrentUsername))
            .Where(grouping => ActivityDisplayRules.IsVisible(grouping, mode)).ToList();

        if (groupings.Count == 0)
        {
            _listContainer.Children.Add((new Label
            {
                Text = "No groupings yet.\n\nCreate a grouping, then assign activities to it\nfrom the ⋮ menu on any activity card.",
                FontSize = 15,
                HorizontalTextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 40, 0, 0)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigo, ThemeKey.PageText1, classifyPageText: true));
            return;
        }

        foreach (var grouping in groupings)
        {
            _listContainer.Children.Add(BuildGroupingCard(grouping));
        }
    }

    private Frame BuildGroupingCard(ActivityGrouping grouping)
    {
        var frame = (new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            BorderColor = Colors.Transparent,
            HasShadow = true
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };

        // Left: name + count
        var infoStack = new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center
        };

        infoStack.Children.Add((new Label
        {
            Text = (grouping.IsPrivate ? "🔒 " : "") + grouping.Name,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        infoStack.Children.Add((new Label
        {
            Text = $"{grouping.ActivityCount} activities",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));

        Grid.SetColumn(infoStack, 0);
        grid.Children.Add(infoStack);

        // Right: 3-dot menu
        var btnMenu = (new Button
        {
            Text = "⋮",
            FontSize = 22,
            BackgroundColor = Colors.Transparent,
            WidthRequest = 44,
            HeightRequest = 44,
            Padding = 0,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        int capturedId = grouping.Id;
        btnMenu.IsEnabled = !_db.IsReadOnly;
        btnMenu.Clicked += async (s, e) => await ShowGroupingMenuAsync(grouping);
        Grid.SetColumn(btnMenu, 1);
        grid.Children.Add(btnMenu);

        // Tap card to open
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (s, e) =>
        {
            await Shell.Current.GoToAsync($"activitygrid?groupingId={capturedId}");
        };
        frame.GestureRecognizers.Add(tap);

        frame.Content = grid;
        return frame;
    }

    private async Task ShowGroupingMenuAsync(ActivityGrouping grouping)
    {
        if (_db.IsReadOnly) return;
        int groupingId = grouping.Id;
        string name = grouping.Name;
        string? action = await TextFlagPrompt.ChooseAsync(this, name,
            ["✏️ Rename", grouping.IsPrivate ? "Make public" : "Make private", "🗑️ Delete"]);

        if (string.IsNullOrEmpty(action) || action == "Cancel") return;

        if (action == "✏️ Rename")
        {
            var edited = await TextFlagPrompt.ShowAsync(this, "Rename Grouping",
                "Grouping name", name, "Private", grouping.IsPrivate, showFlag: false);
            string? newName = edited?.Text;

            if (!string.IsNullOrWhiteSpace(newName))
            {
                await _groupingService.RenameGroupingAsync(groupingId, newName);
                await LoadGroupingsAsync();
            }
        }
        else if (action == "Make private" || action == "Make public")
        {
            await _groupingService.SetGroupingPrivateAsync(groupingId, action == "Make private");
            await LoadGroupingsAsync();
        }
        else if (action == "🗑️ Delete")
        {
            bool confirm = await DisplayAlert("Delete Grouping",
                $"Delete '{name}'?\n\nThis won't delete the activities themselves, just the grouping.",
                "Delete", "Cancel");

            if (confirm)
            {
                await _groupingService.DeleteGroupingAsync(groupingId);
                await LoadGroupingsAsync();
            }
        }
    }

    private async void OnAddGroupingClicked(object? sender, EventArgs e)
    {
        if (_db.IsReadOnly) return;
        var choice = await TextFlagPrompt.ShowAsync(this, "New Grouping",
            "Grouping name", "", "Private", false);
        string? name = choice?.Text;

        if (!string.IsNullOrWhiteSpace(name))
        {
            await _groupingService.CreateGroupingAsync(_auth.CurrentUsername, name, choice!.Value.Flag);
            await LoadGroupingsAsync();
        }
    }
}
