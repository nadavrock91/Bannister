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
    private Picker _groupingFilter = null!;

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
        SetGroupingFilterSelection();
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

        _groupingFilter = new Picker { Title = "Show groupings" };
        _groupingFilter.Items.Add("Public");
        _groupingFilter.Items.Add("Private");
        _groupingFilter.Items.Add("Both");
        _groupingFilter.ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        _groupingFilter.SelectedIndexChanged += OnGroupingFilterChanged;
        mainStack.Children.Add(_groupingFilter);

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

        var mode = ActivityDisplayRules.GetGroupingFilter(_auth.CurrentUsername, _privacyMode);
        var allGroupings = await _groupingService.GetGroupingsAsync(_auth.CurrentUsername);
        var groupings = allGroupings
            .Where(grouping => ActivityDisplayRules.IsVisible(grouping, mode)).ToList();

        if (groupings.Count == 0)
        {
            _listContainer.Children.Add((new Label
            {
                Text = allGroupings.Count == 0
                    ? "No groupings yet. Create a grouping, then assign activities to it."
                    : "No groupings match this filter. Choose Both to see every grouping.",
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

    private void SetGroupingFilterSelection()
    {
        var mode = ActivityDisplayRules.GetGroupingFilter(_auth.CurrentUsername, _privacyMode);
        int index = mode switch
        {
            ActivityDisplayMode.PublicOnly => 0,
            ActivityDisplayMode.PrivateOnly => 1,
            _ => 2
        };
        if (_groupingFilter.SelectedIndex == index) return;
        _groupingFilter.SelectedIndexChanged -= OnGroupingFilterChanged;
        _groupingFilter.SelectedIndex = index;
        _groupingFilter.SelectedIndexChanged += OnGroupingFilterChanged;
    }

    private async void OnGroupingFilterChanged(object? sender, EventArgs e)
    {
        if (_groupingFilter.SelectedIndex < 0) return;
        ActivityDisplayRules.SetGroupingFilter(_auth.CurrentUsername,
            _groupingFilter.SelectedIndex switch
            {
                0 => ActivityDisplayMode.PublicOnly,
                1 => ActivityDisplayMode.PrivateOnly,
                _ => ActivityDisplayMode.All
            });
        await LoadGroupingsAsync();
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
            Text = (ActivityDisplayRules.EffectiveVisibility(grouping) == 0 ? "🔒 " : "") + grouping.Name,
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
        int visibility = ActivityDisplayRules.EffectiveVisibility(grouping);
        string label = visibility switch { 0 => "Private", 2 => "All", _ => "Public" };
        string visibilityAction = "Visibility: " + label;
        string? action = await TextFlagPrompt.ChooseAsync(this, name,
            ["✏️ Rename", visibilityAction, "🗑️ Delete"]);

        if (string.IsNullOrEmpty(action) || action == "Cancel") return;

        if (action == "✏️ Rename")
        {
            var edited = await TextFlagPrompt.ShowAsync(this, "Rename Grouping",
                "Grouping name", name, "Private", visibility == 0, showFlag: false);
            string? newName = edited?.Text;

            if (!string.IsNullOrWhiteSpace(newName))
            {
                await _groupingService.RenameGroupingAsync(groupingId, newName);
                await LoadGroupingsAsync();
            }
        }
        else if (action == visibilityAction)
        {
            string? chosen = await TextFlagPrompt.ChooseAsync(this, "Grouping visibility",
                ["Public", "Private", "All"]);
            if (chosen == null) return;
            await _groupingService.SetGroupingVisibilityAsync(groupingId,
                chosen switch { "Private" => 0, "All" => 2, _ => 1 });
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
