using Bannister.Services;
using Bannister.Models;

namespace Bannister.Views;

// ViewModel for Games List with level info
public class GameListViewModel
{
    public Game Game { get; set; }
    public bool VisitedToday { get; set; }
    public int Level { get; set; }
    public string DisplayName => Game.DisplayName;
    public string LevelDisplay => $"Level {Level}";
    
    // NOT visited = highlighted (white with colored border), Visited = greyed out
    public Color BackgroundColor => VisitedToday ? AppColors.Get(ThemeKey.SecondarySurface) : AppColors.Get(ThemeKey.ButtonPrimaryText);
    public Color BorderColor => VisitedToday ? AppColors.Get(ThemeKey.Separator) : AppColors.Get(ThemeKey.HighlightIndigoText);
    public Color TextColor => VisitedToday ? AppColors.Get(ThemeKey.CardText3) : AppColors.Get(ThemeKey.HighlightIndigoText);
    public double CardOpacity => VisitedToday ? 0.6 : 1.0;
}

public class GamesListPage : Bannister.Views.ModeThemedPage
{
    private Button _privateModeToggleBtn = null!;
    private readonly AuthService _auth;
    private readonly GameService _games;
    private readonly ActivityService _activities;
    private readonly ExpService _exp;
    private readonly DatabaseService _db;
    private readonly ActivityGroupingService _groupingService;
    private readonly PrivacyModeService _privacyMode;
    private readonly ActivitySuggestionService _activitySuggestions;
    private readonly LastCalculatedLocationService _lastCalculated;
    private readonly AppSettingsService _appSettings;
    private readonly EscalationCapService _escalationCaps;
    private bool _isNavigating = false;
    
    private FlexLayout _gamesGrid;
    private VerticalStackLayout _groupingsContainer;
    private Picker _groupingFilter = null!;
    private Grid _loadingOverlay;
    private Button _restoreBtn;
    private Button _lastCalculatedButton = null!;

    public GamesListPage(AuthService auth, GameService games, ActivityService activities, ExpService exp, DatabaseService db,
        ActivityGroupingService groupingService,
        PrivacyModeService privacyMode,
        ActivitySuggestionService activitySuggestions,
        LastCalculatedLocationService lastCalculated,
        AppSettingsService appSettings,
        EscalationCapService escalationCaps)
    {
        _auth = auth;
        _games = games;
        _activities = activities;
        _exp = exp;
        _db = db;
        _groupingService = groupingService;
        _privacyMode = privacyMode;
        _activitySuggestions = activitySuggestions;
        _lastCalculated = lastCalculated;
        _appSettings = appSettings;
        _escalationCaps = escalationCaps;
        
        Title = "Games";

        
        BuildUI();
    }

    private void BuildUI()
    {
        var mainGrid = new Grid();
        
        // Main content
        var scrollView = new ScrollView();
        var mainStack = new VerticalStackLayout
        {
            Padding = 24,
            Spacing = 16
        };

        // Header
        var headerGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };

        var titleStack = new VerticalStackLayout { Spacing = 2 };
        titleStack.Children.Add((new Label
        {
            Text = "Games",
            FontSize = 28,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true));
        titleStack.Children.Add((new Label
        {
            Text = "Select a game to play",
            Opacity = 0.9
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true));
        headerGrid.Add(titleStack, 0, 0);

        _privateModeToggleBtn = (new Button
        {
            Text = "🌐 Public",
            FontSize = 12,
            BackgroundColor = Colors.Transparent,
            BorderWidth = 1,
            CornerRadius = 8,
            HeightRequest = 44,
            WidthRequest = 90,
            Padding = new Thickness(6, 0),
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Button.BorderColorProperty, ThemeKey.ButtonPrimaryText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _privateModeToggleBtn.Clicked += async (_, _) =>
            await CycleDisplayModeAsync();
        headerGrid.Add(_privateModeToggleBtn, 1, 0);

        mainStack.Children.Add(headerGrid);

        _lastCalculatedButton = (new Button
        {
            IsVisible = false,
            CornerRadius = 8,
            HeightRequest = 48,
            Margin = new Thickness(0, 16, 0, 0),
            HorizontalOptions = LayoutOptions.Fill
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        _lastCalculatedButton.Clicked += async (_, _) => await GoToLastCalculatedAsync();

        // Games grid container using FlexLayout for wrapping
        _gamesGrid = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start,
            AlignContent = Microsoft.Maui.Layouts.FlexAlignContent.Start,
            Margin = new Thickness(0, 16, 0, 0)
        };
        mainStack.Children.Add(_gamesGrid);

        mainStack.Children.Add(_lastCalculatedButton);

        // Add Game button
        var btnAddGame = (new Button
        {
            Text = "+ Add Game",
            CornerRadius = 8,
            HeightRequest = 48,
            Margin = new Thickness(0, 16, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        btnAddGame.Clicked += OnAddGameClicked;
        mainStack.Children.Add(btnAddGame);

        var btnTransfer = (new Button
        {
            Text = " Export / Import Activities",
            CornerRadius = 8,
            HeightRequest = 44,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightYellow).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightYellowText);
        btnTransfer.Clicked += async (_, _) =>
            await Navigation.PushAsync(
                new AllGamesTransferPage(_games, _activities, _auth));
        mainStack.Children.Add(btnTransfer);

        var btnSort = (new Button
        {
            Text = " Sort Activities",
            CornerRadius = 8,
            HeightRequest = 44,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        btnSort.Clicked += async (_, _) =>
            await Navigation.PushAsync(
                new SortActivitiesPage(
                    _activities, _games, _auth));
        mainStack.Children.Add(btnSort);

        var btnBatchImage = (new Button
        {
            Text = " Batch Image Assign",
            CornerRadius = 8,
            HeightRequest = 44,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        btnBatchImage.Clicked += async (_, _) =>
            await Navigation.PushAsync(
                new BatchImageAssignPage(
                    _activities, _games, _auth));
        mainStack.Children.Add(btnBatchImage);

        var btnSortGames = (new Button
        {
            Text = " Sort Games",
            CornerRadius = 8,
            HeightRequest = 44,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        btnSortGames.Clicked += async (_, _) =>
            await Navigation.PushAsync(
                new SortGamesPage(_games, _activities, _auth));
        mainStack.Children.Add(btnSortGames);

        var btnLevelCaps = (new Button
        {
            Text = " Level Caps",
            CornerRadius = 8,
            HeightRequest = 44,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnLevelCaps.Clicked += async (_, _) =>
            await Navigation.PushAsync(
                new LevelCapsPage(_auth, _games, _activities, _exp, _db, _privacyMode, _escalationCaps));
        mainStack.Children.Add(btnLevelCaps);

        var btnEscalations = (new Button { Text = "Escalations", CornerRadius = 8,
            HeightRequest = 44, Margin = new Thickness(0, 4, 0, 0) })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnEscalations.Clicked += async (_, _) =>
        {
            var history = Application.Current?.Handler?.MauiContext?.Services.GetService<EscalationHistoryService>();
            if (history != null)
                await Navigation.PushAsync(new EscalationsPage(_auth, _games, _activities,
                    _privacyMode, history, _db));
        };
        mainStack.Children.Add(btnEscalations);

        // ===== GROUPINGS SECTION =====
        mainStack.Children.Add((new BoxView
        {
            HeightRequest = 1,
            Margin = new Thickness(0, 20, 0, 8)
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.SecondaryButtonBackground));

        var groupingsHeader = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };

        groupingsHeader.Children.Add((new Label
        {
            Text = "📂 Groupings",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true));

        var btnAddGrouping = (new Button
        {
            Text = "+ New",
            CornerRadius = 6,
            HeightRequest = 34,
            FontSize = 13,
            Padding = new Thickness(12, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        btnAddGrouping.Clicked += OnAddGroupingClicked;
        btnAddGrouping.IsEnabled = !_db.IsReadOnly;
        Grid.SetColumn(btnAddGrouping, 1);
        groupingsHeader.Children.Add(btnAddGrouping);

        mainStack.Children.Add(groupingsHeader);

        _groupingFilter = new Picker { Title = "Show groupings" };
        _groupingFilter.Items.Add("Public");
        _groupingFilter.Items.Add("Private");
        _groupingFilter.Items.Add("Both");
        _groupingFilter.ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        _groupingFilter.SelectedIndexChanged += OnGroupingFilterChanged;
        mainStack.Children.Add(_groupingFilter);

        _groupingsContainer = new VerticalStackLayout { Spacing = 8 };
        mainStack.Children.Add(_groupingsContainer);

        // Restore Game button
        _restoreBtn = (new Button
        {
            Text = "🔄 Restore Game",
            CornerRadius = 8,
            HeightRequest = 44,
            Margin = new Thickness(0, 8, 0, 0),
            IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        _restoreBtn.Clicked += OnRestoreGameClicked;
        mainStack.Children.Add(_restoreBtn);

        scrollView.Content = mainStack;
        mainGrid.Children.Add(scrollView);

        // Loading overlay
        _loadingOverlay = (new Grid
        {
            IsVisible = false,
            InputTransparent = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

        var loadingStack = new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            Spacing = 16
        };

        loadingStack.Children.Add((new ActivityIndicator
        {
            IsRunning = true,
            WidthRequest = 50,
            HeightRequest = 50
        }).ThemeColor(ActivityIndicator.ColorProperty, ThemeKey.ButtonPrimaryText));

        loadingStack.Children.Add((new Label
        {
            Text = "Loading game...",
            FontSize = 16,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true));

        _loadingOverlay.Children.Add(loadingStack);
        mainGrid.Children.Add(_loadingOverlay);

        Content = mainGrid;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _ = EscalationCapDecisionCache.WarmAllAsync(
            _auth.CurrentUsername, _games, _exp, _escalationCaps);

        var mode = _privacyMode.GetDisplayMode(
            _auth.CurrentUsername);
        UpdateModeVisuals(mode);
        
        _isNavigating = false;
        _loadingOverlay.IsVisible = false;
        
        await LoadGamesAsync();
        SetGroupingFilterSelection();
        await LoadGroupingsAsync();
        await UpdateLastCalculatedButtonAsync();
    }

    private async Task UpdateLastCalculatedButtonAsync()
    {
        var location = await _lastCalculated.GetAsync(_auth.CurrentUsername);
        if (location == null) { _lastCalculatedButton.IsVisible = false; return; }
        var game = await _games.GetGameAsync(_auth.CurrentUsername, location.GameId);
        var activity = location.ActivityId > 0 ? await _activities.GetActivityAsync(location.ActivityId) : null;
        _lastCalculatedButton.Text = location.GetButtonText(game, activity,
            _privacyMode.GetDisplayMode(_auth.CurrentUsername));
        _lastCalculatedButton.IsVisible = true;
    }

    private async Task GoToLastCalculatedAsync()
    {
        var location = await _lastCalculated.GetAsync(_auth.CurrentUsername);
        if (location == null) { _lastCalculatedButton.IsVisible = false; return; }
        var game = await _games.GetGameAsync(_auth.CurrentUsername, location.GameId);
        if (game == null)
        {
            await DisplayAlert("Last calculated", "The saved game no longer exists.", "OK");
            return;
        }
        await _lastCalculated.NavigateAsync(
            location,
            () => NavigateToGameWithCatchUpAsync(game));
    }

    private async Task CycleDisplayModeAsync()
    {
        var newMode = _privacyMode.CycleMode(
            _auth.CurrentUsername);
        UpdateModeVisuals(newMode);
        await LoadGamesAsync();
        SetGroupingFilterSelection();
        await LoadGroupingsAsync();
    }

    private void UpdateModeVisuals(ActivityDisplayMode mode)
    {
        _privateModeToggleBtn.SetDynamicResource(Button.TextColorProperty, "ModeAccent");
        _privateModeToggleBtn.SetDynamicResource(Button.BorderColorProperty, "ModeAccent");
        switch (mode)
        {
            case ActivityDisplayMode.PublicOnly:
                _privateModeToggleBtn.Text = " Public";
                break;
            case ActivityDisplayMode.PrivateOnly:
                _privateModeToggleBtn.Text = " Private";
                break;
            default: // All
                _privateModeToggleBtn.Text = " All";
                break;
        }
    }

    private async Task LoadGamesAsync()
    {
        _gamesGrid.Children.Clear();
        
        var games = await _games.GetGamesAsync(_auth.CurrentUsername);

        var gameDisplayMode = _privacyMode.GetDisplayMode(
            _auth.CurrentUsername);
        games = GameDisplayRules.Apply(games, gameDisplayMode);

        if (games.Count == 0)
        {
            // Check if there are inactive games first before creating defaults
            var inactiveGames = await _games.GetInactiveGamesAsync(_auth.CurrentUsername);
            if (inactiveGames.Count == 0)
            {
                await _games.CreateGameAsync(_auth.CurrentUsername, "Diet");
                games = await _games.GetGamesAsync(_auth.CurrentUsername);
                games = GameDisplayRules.Apply(games, gameDisplayMode);
            }
        }

        var gamesVisitedToday = await _games.GetGamesVisitedTodayAsync(_auth.CurrentUsername);

        foreach (var game in games)
        {
            var progress = await _exp.GetProgressAsync(_auth.CurrentUsername, game.GameId);
            var viewModel = new GameListViewModel
            {
                Game = game,
                VisitedToday = gamesVisitedToday.Contains(game.GameId),
                Level = progress.level
            };

            var frame = CreateGameCard(viewModel);
            _gamesGrid.Children.Add(frame);
        }

        // Show restore button if there are inactive games
        var inactive = await _games.GetInactiveGamesAsync(_auth.CurrentUsername);
        _restoreBtn.IsVisible = inactive.Count > 0;
        if (inactive.Count > 0)
        {
            _restoreBtn.Text = $"🔄 Restore Game ({inactive.Count} hidden)";
        }
    }

    private Frame CreateGameCard(GameListViewModel vm)
    {
        var frame = new Frame
        {
            BackgroundColor = vm.BackgroundColor,
            Padding = 12,
            CornerRadius = 12,
            BorderColor = vm.BorderColor,
            HasShadow = !vm.VisitedToday,
            WidthRequest = 140,
            HeightRequest = 100,
            Margin = new Thickness(6),
            Opacity = vm.CardOpacity
        };

        // Use Grid to overlay menu button
        var grid = new Grid();

        var stack = new VerticalStackLayout 
        { 
            Spacing = 6,
            VerticalOptions = LayoutOptions.Center
        };

        stack.Children.Add(new Label
        {
            Text = vm.DisplayName,
            TextColor = vm.TextColor,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2
        });

        // Level display with checkmark if visited today
        stack.Children.Add((new Label
        {
            Text = vm.VisitedToday ? $"Level {vm.Level} ✓" : $"Level {vm.Level}",
            FontSize = 12,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, vm.VisitedToday ? ThemeKey.CardText3 : ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));

        // Level progress indicator
        var levelColor = GetLevelColor(vm.Level);
        stack.Children.Add((new BoxView
        {
            HeightRequest = 4,
            CornerRadius = 2,
            HorizontalOptions = LayoutOptions.Fill,
            Margin = new Thickness(10, 4, 10, 0)
        }).ThemeColor(BoxView.ColorProperty, levelColor));

        grid.Children.Add(stack);

        // Menu button (3 dots) in top-right corner
        var menuBtn = (new Button
        {
            Text = "⋮",
            BackgroundColor = Colors.Transparent,
            FontSize = 16,
            WidthRequest = 28,
            HeightRequest = 28,
            Padding = 0,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, -8, -8, 0)
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText3);
        var capturedVm = vm;
        menuBtn.Clicked += async (s, e) => await ShowGameMenuAsync(capturedVm);
        grid.Children.Add(menuBtn);

        frame.Content = grid;

        var cardMode = _privacyMode.GetDisplayMode(
            _auth.CurrentUsername);
        if (cardMode != ActivityDisplayMode.All)
        {
            frame.ThemeColor(VisualElement.BackgroundColorProperty, cardMode ==
                ActivityDisplayMode.PublicOnly ? ThemeKey.MediaBackground : ThemeKey.MediaBackground);
            frame.ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, cardMode ==
                ActivityDisplayMode.PublicOnly ? ThemeKey.Accent : ThemeKey.HighlightVioletText);
            foreach (var child in grid.Children)
            {
                if (child is VerticalStackLayout vsl)
                    foreach (var c in vsl.Children)
                        if (c is Label lbl)
                            lbl.ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true);
            }
        }

        var tapGesture = new TapGestureRecognizer();
        tapGesture.Tapped += async (s, e) => await OnGameTapped(vm);
        frame.GestureRecognizers.Add(tapGesture);

        return frame;
    }

    private async Task ShowGameMenuAsync(GameListViewModel vm)
    {
        var action = await DisplayActionSheet(
            vm.DisplayName,
            "Cancel",
            null,
            "Remove Game");

        if (action == "Remove Game")
        {
            bool confirm = await DisplayAlert(
                "Remove Game?",
                $"Remove \"{vm.DisplayName}\" from your games list?\n\nThis will NOT delete your activities or progress. You can restore it later.",
                "Remove",
                "Cancel");

            if (confirm)
            {
                await _games.RemoveGameAsync(vm.Game.Id);
                await LoadGamesAsync();
            }
        }
    }

    private async void OnRestoreGameClicked(object? sender, EventArgs e)
    {
        var inactiveGames = await _games.GetInactiveGamesAsync(_auth.CurrentUsername);
        
        if (inactiveGames.Count == 0)
        {
            await DisplayAlert("No Games", "No hidden games to restore.", "OK");
            return;
        }

        var gameNames = inactiveGames.Select(g => g.DisplayName).ToArray();
        var selected = await DisplayActionSheet("Restore Game", "Cancel", null, gameNames);

        if (!string.IsNullOrEmpty(selected) && selected != "Cancel")
        {
            var game = inactiveGames.FirstOrDefault(g => g.DisplayName == selected);
            if (game != null)
            {
                await _games.RestoreGameAsync(game.Id);
                await LoadGamesAsync();
            }
        }
    }

    private ThemeKey GetLevelColor(int level)
    {
        // Color gradient based on level
        if (level >= 50) return ThemeKey.HighlightVioletText; // Purple - high level
        if (level >= 30) return ThemeKey.InfoText; // Blue
        if (level >= 15) return ThemeKey.SuccessButtonBackground; // Green
        if (level >= 5) return ThemeKey.WarningText;  // Orange
        return ThemeKey.DisabledButtonBackground; // Gray - low level
    }

    private async Task OnGameTapped(GameListViewModel vm)
    {
        if (_isNavigating) return;

        try
        {
            _isNavigating = true;
            _loadingOverlay.IsVisible = true;

            await Task.Delay(50);
            await NavigateToGameWithCatchUpAsync(vm.Game);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Navigation Error", ex.Message, "OK");
        }
        finally
        {
            _isNavigating = false;
            _loadingOverlay.IsVisible = false;
        }
    }

    private async Task NavigateToGameWithCatchUpAsync(Game game)
    {
        string encodedGameId = Uri.EscapeDataString(game.GameId);

        if (GameService.ShouldShowCatchUp(game, DateTime.Today, out _))
        {
            bool hasEligibleRows = await GameCatchUpPage.HasEligibleCatchUpActivitiesAsync(
                _auth.CurrentUsername,
                game,
                _activities,
                _exp);

            if (hasEligibleRows)
            {
                await Shell.Current.GoToAsync($"gamecatchup?gameId={encodedGameId}");
                return;
            }
        }

        await _games.UpdateLastVisitedAtAsync(_auth.CurrentUsername, game.GameId, DateTime.Now);
        await Shell.Current.GoToAsync($"activitygrid?gameId={encodedGameId}");
    }

    private async void OnAddGameClicked(object sender, EventArgs e)
    {
        string name = await DisplayPromptAsync(
            "New Game",
            "Enter game name:",
            "Create",
            "Cancel",
            placeholder: "e.g. Exercise, Learning");

        if (!string.IsNullOrWhiteSpace(name))
        {
            string visibility = await DisplayActionSheet(
                "Set Visibility",
                "Cancel",
                null,
                "Public",
                "Private",
                "Both");
            if (visibility == "Cancel" || string.IsNullOrWhiteSpace(visibility))
                return;

            int gameVisibility = visibility switch
            {
                "Public" => 1,
                "Private" => 0,
                "Both" => 2,
                _ => -1
            };
            if (gameVisibility < 0) return;

            string? escalationDefault = await _appSettings.GetAsync(
                _auth.CurrentUsername, AppSettingsService.EscalationCapsNewGamesKey);
            bool useEscalationCaps = await PromptEscalationCapsChoiceAsync(escalationDefault != "0");

            var game = await _games.CreateGameAsync(
                _auth.CurrentUsername,
                name.Trim());
            game.GameVisibility = gameVisibility;
            game.UseEscalationCaps = useEscalationCaps;
            await _games.UpdateGameAsync(game);
            if (useEscalationCaps)
            {
                var cap = await _escalationCaps.EnsurePlaceholderAsync(
                    _auth.CurrentUsername, game.GameId, 10);
                await EscalationCapSetupPopup.ShowAsync(this, _escalationCaps, _activities, cap);
            }
            await ShowActivitySuggestionsAsync(game);
            await LoadGamesAsync();
        }
    }

    private Task<bool> PromptEscalationCapsChoiceAsync(bool initialValue)
    {
        var completion = new TaskCompletionSource<bool>();
        var toggle = new Switch { IsToggled = initialValue };
        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add((new Label
        {
            Text = "Use escalation caps",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        body.Children.Add((new Label
        {
            Text = "Adds milestone caps at Lv 10, 20, 30, and onward. You can change this later.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        body.Children.Add(toggle);
        var continueButton = (new Button { Text = "Continue", CornerRadius = 8 })
            .ThemeColor(BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        ViewportPopupHandle? popup = null;
        continueButton.Clicked += (_, _) =>
        {
            popup?.Close();
            completion.TrySetResult(toggle.IsToggled);
        };
        popup = ViewportPopup.Show(this, body, continueButton,
            (new Label { Text = "New game", FontSize = 19, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 520, 420);
        return completion.Task;
    }

    private async Task ShowActivitySuggestionsAsync(Game game)
    {
        try
        {
            var suggestions = await _activitySuggestions
                .GetUnseenSuggestionsAsync(
                    _auth.CurrentUsername,
                    game.GameId,
                    game.DisplayName);
            if (suggestions.Count == 0) return;

            var suggestionPage = new ActivitySuggestionPage(
                suggestions, game.GameId);
            await Navigation.PushAsync(suggestionPage);
            var selected = await suggestionPage.GetSelectedAsync();

            foreach (var suggestion in suggestions)
                await _activitySuggestions.MarkSeenAsync(
                    _auth.CurrentUsername,
                    game.GameId,
                    suggestion.Id);

            foreach (var suggestion in selected)
            {
                await ActivityCreationPage.CreateActivityModalAsync(
                    Navigation,
                    _auth,
                    _activities,
                    _games,
                    game.GameId,
                    prefillName: suggestion.Name,
                    prefillCategory: suggestion.Category,
                    prefillLevel: suggestion.PrefillLevel,
                    isNegative: suggestion.PrefillIsNegative,
                    prefillRewardType: suggestion.PrefillRewardType,
                    prefillPercent: suggestion.PrefillPercent,
                    prefillStreakTracked: suggestion.PrefillStreakTracked,
                    prefillStartDate: suggestion.PrefillStartDateNow ? DateTime.Now : null,
                    prefillEndDate: suggestion.PrefillEndDateOneYear ? DateTime.Now.AddYears(1) : null);
                await Task.Delay(500);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Error showing activity suggestions: {ex.Message}");
        }
    }

    private async Task LoadGroupingsAsync()
    {
        _groupingsContainer.Children.Clear();

        var mode = ActivityDisplayRules.GetGroupingFilter(_auth.CurrentUsername, _privacyMode);
        var allGroupings = await _groupingService.GetGroupingsAsync(_auth.CurrentUsername);
        var groupings = allGroupings
            .Where(grouping => ActivityDisplayRules.IsVisible(grouping, mode)).ToList();

        if (groupings.Count == 0)
        {
            _groupingsContainer.Children.Add((new Label
            {
                Text = allGroupings.Count == 0
                    ? "No groupings yet. Create one to view activities across games."
                    : "No groupings match this filter. Choose Both to see every grouping.",
                FontSize = 13,
                Margin = new Thickness(0, 4, 0, 0)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.TimelinePrimary, ThemeKey.PageText1, classifyPageText: true));
            return;
        }

        foreach (var grouping in groupings)
        {
            _groupingsContainer.Children.Add(BuildGroupingCard(grouping));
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
            Padding = new Thickness(16, 12),
            CornerRadius = 10,
            BorderColor = Colors.Transparent,
            HasShadow = true
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 8
        };

        var nameLabel = (new Label
        {
            Text = $"{(ActivityDisplayRules.EffectiveVisibility(grouping) == 0 ? "🔒 " : "")}{grouping.Name} ({grouping.ActivityCount})",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1, classifyPageText: true);
        Grid.SetColumn(nameLabel, 0);
        grid.Children.Add(nameLabel);

        // 3-dot menu
        var btnMenu = (new Button
        {
            Text = "⋮",
            FontSize = 20,
            BackgroundColor = Colors.Transparent,
            WidthRequest = 36,
            HeightRequest = 36,
            Padding = 0,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        int capturedId = grouping.Id;
        btnMenu.IsEnabled = !_db.IsReadOnly;
        btnMenu.Clicked += async (s, e) => await ShowGroupingMenuAsync(grouping);
        Grid.SetColumn(btnMenu, 2);
        grid.Children.Add(btnMenu);

        // Tap to open
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (s, e) =>
        {
            if (_isNavigating) return;
            _isNavigating = true;
            _loadingOverlay.IsVisible = true;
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
                $"Delete '{name}'?\n\nThis won't delete the activities, just the grouping.",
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
