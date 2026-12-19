using Bannister.Models;
using Bannister.Services;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bannister.Views;

/// <summary>
/// Focus settings for categorical learning discipline
/// </summary>
public class FocusSettings
{
    public bool IsActive { get; set; } = false;
    public string Category { get; set; } = "";
    public int FocusedRequired { get; set; } = 2;  // e.g., 2 in 3
    public int TotalWindow { get; set; } = 3;      // e.g., 2 in 3
    public int GoalCount { get; set; } = 100;      // total to complete
    public int CompletedInCategory { get; set; } = 0;
    public int FocusedInWindow { get; set; } = 0;  // current window progress
    public int TotalInWindow { get; set; } = 0;    // current window progress
    public int StreakDays { get; set; } = 0;
    public DateTime? LastCompletedDate { get; set; }
    public DateTime? StreakStartDate { get; set; }
    public int CreatorMonthlyLimit { get; set; } = 10;  // max videos per creator per month
    public int CreatorThreeMonthLimit { get; set; } = 20;
    public int CreatorSixMonthLimit { get; set; } = 30;
    public int CreatorYearlyLimit { get; set; } = 50;
}

/// <summary>
/// Learning hub page with Books and Videos sections
/// </summary>
public class LearningPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly LearningService _learning;
    private readonly HttpClient _httpClient;
    
    // UI Controls
    private VerticalStackLayout _booksStack;
    private VerticalStackLayout _videosStack;
    private Button _btnBooks;
    private Button _btnVideos;
    private Frame _booksFrame;
    private Frame _videosFrame;
    private string _currentTab = "Books";
    
    // Filters
    private Picker _categoryPicker;
    private Picker _channelPicker;
    private Picker _statusPicker;
    private string _selectedCategory = "All";
    private string _selectedChannel = "All";
    private string _selectedStatus = "Pending";
    private bool _isUpdatingPicker = false;
    
    // Pagination
    private const int PageSize = 20;
    private int _currentVideoPage = 0;
    private int _totalVideoPages = 0;
    private List<LearningVideo> _filteredVideos = new();
    private Label _pageInfoLabel;
    private Button _prevPageBtn;
    private Button _nextPageBtn;
    private Dictionary<string, int> _creatorMonthlyCounts = new();
    private HashSet<string> _lockedCreators = new();
    private FocusSettings _currentFocus;

    // Filter shortcut buttons
    private Button _shortcut1Btn;
    private Button _shortcut2Btn;
    private Button _shortcut3Btn;

    private sealed class CreatorLimitStatus
    {
        public int MonthlyCount { get; set; }
        public int ThreeMonthCount { get; set; }
        public int SixMonthCount { get; set; }
        public int YearlyCount { get; set; }
        public string? LockedWindow { get; set; }
        public int LockedCount { get; set; }
        public int LockedLimit { get; set; }
        public bool IsLocked => LockedWindow != null;
    }
    
    // Focus system UI
    private Frame _videoFocusFrame;
    private Frame _bookFocusFrame;
    private Label _videoFocusStatusLabel;
    private Label _bookFocusStatusLabel;
    
    // Services for learning game activities
    private readonly ActivityService _activities;
    private readonly GameService _games;

    public LearningPage(AuthService auth, LearningService learning, ActivityService activities, GameService games)
    {
        _auth = auth;
        _learning = learning;
        _activities = activities;
        _games = games;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        
        Title = "Learning";

        
        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        
        // Ensure Learning game exists (but don't auto-create activities)
        await EnsureLearningGameExistsAsync();
        
        await RestoreFiltersOnAppearAsync();
        
        await RefreshDataAsync();
        await UpdateShortcutLabelsAsync();
    }

    private async Task RestoreFiltersOnAppearAsync()
    {
        string categoryFilter;
        string statusFilter;

        try
        {
            var lastCategory = await SecureStorage.GetAsync(GetLastCategoryKey());
            var lastStatus = await SecureStorage.GetAsync(GetLastStatusKey());

            if (!string.IsNullOrWhiteSpace(lastCategory))
                categoryFilter = lastCategory;
            else
                categoryFilter = await SecureStorage.GetAsync(GetDefaultCategoryKey()) ?? "All";

            if (!string.IsNullOrWhiteSpace(lastStatus))
                statusFilter = lastStatus;
            else
                statusFilter = await SecureStorage.GetAsync(GetDefaultStatusKey()) ?? "All";
        }
        catch
        {
            categoryFilter = "All";
            statusFilter = "All";
        }

        _selectedCategory = categoryFilter;
        _selectedChannel = "All";
        _selectedStatus = statusFilter;
        _currentVideoPage = 0;
    }

    private string GetLastCategoryKey() => $"learning_last_category_{_auth.CurrentUsername}";
    private string GetLastStatusKey() => $"learning_last_status_{_auth.CurrentUsername}";
    private string GetDefaultCategoryKey() => $"learning_default_category_{_auth.CurrentUsername}";
    private string GetDefaultStatusKey() => $"learning_default_status_{_auth.CurrentUsername}";

    private string GetShortcutKey(int index) => $"learning_shortcut_{index}_{_auth.CurrentUsername}";

    private async Task<(string Category, string Status)> GetShortcutAsync(int index)
    {
        try
        {
            var value = await SecureStorage.GetAsync(GetShortcutKey(index));
            if (!string.IsNullOrWhiteSpace(value))
            {
                var parts = value.Split('|');
                if (parts.Length == 2) return (parts[0], parts[1]);
            }
        }
        catch { }

        // Defaults
        return index switch
        {
            1 => ("All", "Pending"),
            2 => ("All", "Top Picks"),
            3 => ("All", "To Watch"),
            _ => ("All", "All")
        };
    }

    private async Task SaveShortcutAsync(int index, string category, string status)
    {
        try { await SecureStorage.SetAsync(GetShortcutKey(index), $"{category}|{status}"); } catch { }
    }

    private static string ShortcutLabel(string category, string status)
    {
        string catPart = category == "All" ? "" : category;
        string statusPart = status == "All" ? "" : status;
        if (!string.IsNullOrEmpty(catPart) && !string.IsNullOrEmpty(statusPart))
            return $"{catPart} / {statusPart}";
        if (!string.IsNullOrEmpty(catPart)) return catPart;
        if (!string.IsNullOrEmpty(statusPart)) return statusPart;
        return "All / All";
    }

    private async Task SaveLastFiltersAsync()
    {
        try
        {
            await SecureStorage.SetAsync(GetLastCategoryKey(), _selectedCategory ?? "");
            await SecureStorage.SetAsync(GetLastStatusKey(), _selectedStatus ?? "");
        }
        catch { }
    }

    private async Task ApplyShortcutAsync(int index)
    {
        var (category, status) = await GetShortcutAsync(index);

        _selectedCategory = category;
        _selectedStatus = status;

        _isUpdatingPicker = true;
        try
        {
            int catIdx = _categoryPicker.Items.IndexOf(category);
            if (catIdx >= 0) _categoryPicker.SelectedIndex = catIdx;

            int statusIdx = _statusPicker.Items.IndexOf(status);
            if (statusIdx >= 0) _statusPicker.SelectedIndex = statusIdx;
        }
        finally
        {
            _isUpdatingPicker = false;
        }

        _ = SaveLastFiltersAsync();
        await RefreshVideosAsync();
    }

    private async Task EditShortcutAsync(int index)
    {
        var (currentCat, currentStatus) = await GetShortcutAsync(index);

        // Build category options from current picker items
        var categories = new List<string>();
        for (int i = 0; i < _categoryPicker.Items.Count; i++)
            categories.Add(_categoryPicker.Items[i]);

        if (categories.Count == 0) categories.Add("All");

        string chosenCategory = await DisplayActionSheet(
            $"Shortcut {index}: Choose Category (current: {currentCat})",
            "Cancel", null, categories.ToArray());

        if (string.IsNullOrEmpty(chosenCategory) || chosenCategory == "Cancel") return;

        // Build status options from current picker items
        var statuses = new List<string>();
        for (int i = 0; i < _statusPicker.Items.Count; i++)
            statuses.Add(_statusPicker.Items[i]);

        if (statuses.Count == 0) statuses.Add("All");

        string chosenStatus = await DisplayActionSheet(
            $"Shortcut {index}: Choose Status (current: {currentStatus})",
            "Cancel", null, statuses.ToArray());

        if (string.IsNullOrEmpty(chosenStatus) || chosenStatus == "Cancel") return;

        await SaveShortcutAsync(index, chosenCategory, chosenStatus);
        await UpdateShortcutLabelsAsync();
    }

    private async Task UpdateShortcutLabelsAsync()
    {
        var (cat1, status1) = await GetShortcutAsync(1);
        _shortcut1Btn.Text = ShortcutLabel(cat1, status1);

        var (cat2, status2) = await GetShortcutAsync(2);
        _shortcut2Btn.Text = ShortcutLabel(cat2, status2);

        var (cat3, status3) = await GetShortcutAsync(3);
        _shortcut3Btn.Text = ShortcutLabel(cat3, status3);
    }
    
    /// <summary>
    /// Ensure Learning game exists (activities are created on-demand when focus is completed)
    /// </summary>
    private async Task EnsureLearningGameExistsAsync()
    {
        var games = await _games.GetGamesAsync(_auth.CurrentUsername);
        var learningGame = games.FirstOrDefault(g => 
            string.Equals(g.DisplayName, "Learning", StringComparison.OrdinalIgnoreCase));
        
        // Create Learning game if it doesn't exist
        if (learningGame == null)
        {
            await _games.CreateGameAsync(_auth.CurrentUsername, "Learning");
        }
    }

    private void BuildUI()
    {
        var mainStack = new VerticalStackLayout
        {
            Padding = 16,
            Spacing = 16
        };

        // Header
        var headerLabel = (new Label
        {
            Text = "📚 Learning Center",
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        mainStack.Children.Add(headerLabel);

        // Tab buttons
        var tabGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 12
        };

        _btnBooks = (new Button
        {
            Text = "📖 Books",
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 50
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnBooks.Clicked += (s, e) => SwitchTab("Books");
        Grid.SetColumn(_btnBooks, 0);
        tabGrid.Children.Add(_btnBooks);

        _btnVideos = (new Button
        {
            Text = "🎬 Videos",
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 50
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        _btnVideos.Clicked += (s, e) => SwitchTab("Videos");
        Grid.SetColumn(_btnVideos, 1);
        tabGrid.Children.Add(_btnVideos);

        mainStack.Children.Add(tabGrid);

        var speakersBtn = (new Button
        {
            Text = "Speakers",
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 42
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        speakersBtn.Clicked += async (s, e) => await Navigation.PushAsync(new LearningSpeakersPage(_auth, _learning));
        mainStack.Children.Add(speakersBtn);

        // Books Section
        _booksFrame = (new Frame
        {
            Padding = 0,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent,
            IsVisible = true
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        var booksContainer = new VerticalStackLayout { Spacing = 0 };
        
        // Button row: Add Book + Settings
        var bookButtonRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 8,
            Margin = new Thickness(12, 12, 12, 8)
        };
        
        var addBookBtn = (new Button
        {
            Text = "+ Add Book",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        addBookBtn.Clicked += OnAddBookClicked;
        Grid.SetColumn(addBookBtn, 0);
        bookButtonRow.Children.Add(addBookBtn);
        
        var bookSettingsBtn = (new Button
        {
            Text = "⚙️",
            WidthRequest = 50,
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        bookSettingsBtn.Clicked += OnBookSettingsClicked;
        Grid.SetColumn(bookSettingsBtn, 1);
        bookButtonRow.Children.Add(bookSettingsBtn);
        
        booksContainer.Children.Add(bookButtonRow);

        // Book Focus Panel
        _bookFocusFrame = (new Frame
        {
            Padding = 10,
            Margin = new Thickness(12, 0, 12, 8),
            CornerRadius = 8,
            HasShadow = false,
            IsVisible = false
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.SuccessBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.SuccessButtonBackground);
        
        var bookFocusStack = new VerticalStackLayout { Spacing = 6 };
        
        _bookFocusStatusLabel = (new Label
        {
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1);
        bookFocusStack.Children.Add(_bookFocusStatusLabel);
        
        var bookFocusBtnRow = new HorizontalStackLayout { Spacing = 8 };
        
        var editBookFocusBtn = (new Button
        {
            Text = "✏️ Edit",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        editBookFocusBtn.Clicked += async (s, e) => await SetupBookFocusAsync();
        bookFocusBtnRow.Children.Add(editBookFocusBtn);
        
        var editBookNumbersBtn = (new Button
        {
            Text = "🔢 Numbers",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        editBookNumbersBtn.Clicked += async (s, e) => await EditBookFocusNumbersAsync();
        bookFocusBtnRow.Children.Add(editBookNumbersBtn);
        
        var resetBookStreakBtn = (new Button
        {
            Text = "🔄 Reset Streak",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        resetBookStreakBtn.Clicked += async (s, e) => await ResetBookFocusStreakAsync();
        bookFocusBtnRow.Children.Add(resetBookStreakBtn);
        
        var clearBookFocusBtn = (new Button
        {
            Text = "❌ Clear Focus",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ErrorButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        clearBookFocusBtn.Clicked += async (s, e) => await ClearBookFocusAsync();
        bookFocusBtnRow.Children.Add(clearBookFocusBtn);
        
        bookFocusStack.Children.Add(bookFocusBtnRow);
        _bookFocusFrame.Content = bookFocusStack;
        booksContainer.Children.Add(_bookFocusFrame);

        var booksScroll = new ScrollView { HeightRequest = 400 };
        _booksStack = new VerticalStackLayout { Spacing = 8, Padding = 12 };
        booksScroll.Content = _booksStack;
        booksContainer.Children.Add(booksScroll);

        _booksFrame.Content = booksContainer;
        mainStack.Children.Add(_booksFrame);

        // Videos Section
        _videosFrame = (new Frame
        {
            Padding = 0,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent,
            IsVisible = false
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        var videosContainer = new VerticalStackLayout { Spacing = 0 };
        
        // Button row: Add + Import
        var buttonRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 8,
            Margin = new Thickness(12, 12, 12, 8)
        };

        var addVideoBtn = (new Button
        {
            Text = "+ Add Video",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        addVideoBtn.Clicked += OnAddVideoClicked;
        Grid.SetColumn(addVideoBtn, 0);
        buttonRow.Children.Add(addVideoBtn);

        var importBtn = (new Button
        {
            Text = "📋 Import Links",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        importBtn.Clicked += OnImportLinksClicked;
        Grid.SetColumn(importBtn, 1);
        buttonRow.Children.Add(importBtn);

        videosContainer.Children.Add(buttonRow);

        // Filter row 1: Category and Channel
        var filterRow1 = new HorizontalStackLayout
        {
            Spacing = 12,
            Padding = new Thickness(12, 0, 12, 4)
        };

        // Category filter
        filterRow1.Children.Add((new Label
        {
            Text = "Category:",
            VerticalOptions = LayoutOptions.Center,
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        _categoryPicker = (new Picker
        {
            Title = "All",
            WidthRequest = 120
        }).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground);
        _categoryPicker.SelectedIndexChanged += async (s, e) =>
        {
            if (_isUpdatingPicker) return;
            if (_categoryPicker.SelectedIndex >= 0)
            {
                _selectedCategory = _categoryPicker.Items[_categoryPicker.SelectedIndex];
                _ = SaveLastFiltersAsync();
                await RefreshVideosAsync();
            }
        };
        filterRow1.Children.Add(_categoryPicker);

        // Channel filter
        filterRow1.Children.Add((new Label
        {
            Text = "Channel:",
            VerticalOptions = LayoutOptions.Center,
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        _channelPicker = (new Picker
        {
            Title = "All",
            WidthRequest = 150
        }).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground);
        _channelPicker.SelectedIndexChanged += async (s, e) =>
        {
            if (_isUpdatingPicker) return;
            if (_channelPicker.SelectedIndex >= 0)
            {
                _selectedChannel = _channelPicker.Items[_channelPicker.SelectedIndex];
                await RefreshVideosAsync();
            }
        };
        filterRow1.Children.Add(_channelPicker);

        // Filter shortcut buttons row
        var shortcutRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(12, 4, 12, 4)
        };

        _shortcut1Btn = (new Button
        {
            Text = "...",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _shortcut1Btn.Clicked += async (_, _) => await ApplyShortcutAsync(1);
        var shortcut1Dots = (new Button
        {
            Text = "⋮",
            BackgroundColor = Colors.Transparent,
            WidthRequest = 30,
            HeightRequest = 36,
            FontSize = 16,
            Padding = new Thickness(0)
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText3);
        shortcut1Dots.Clicked += async (_, _) => await EditShortcutAsync(1);

        _shortcut2Btn = (new Button
        {
            Text = "...",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessBackground).ThemeColor(Button.TextColorProperty, ThemeKey.SuccessText);
        _shortcut2Btn.Clicked += async (_, _) => await ApplyShortcutAsync(2);
        var shortcut2Dots = (new Button
        {
            Text = "⋮",
            BackgroundColor = Colors.Transparent,
            WidthRequest = 30,
            HeightRequest = 36,
            FontSize = 16,
            Padding = new Thickness(0)
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText3);
        shortcut2Dots.Clicked += async (_, _) => await EditShortcutAsync(2);

        _shortcut3Btn = (new Button
        {
            Text = "...",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        _shortcut3Btn.Clicked += async (_, _) => await ApplyShortcutAsync(3);
        var shortcut3Dots = (new Button
        {
            Text = "⋮",
            BackgroundColor = Colors.Transparent,
            WidthRequest = 30,
            HeightRequest = 36,
            FontSize = 16,
            Padding = new Thickness(0)
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText3);
        shortcut3Dots.Clicked += async (_, _) => await EditShortcutAsync(3);

        shortcutRow.Children.Add(_shortcut1Btn);
        shortcutRow.Children.Add(shortcut1Dots);
        shortcutRow.Children.Add(_shortcut2Btn);
        shortcutRow.Children.Add(shortcut2Dots);
        shortcutRow.Children.Add(_shortcut3Btn);
        shortcutRow.Children.Add(shortcut3Dots);

        videosContainer.Children.Add(shortcutRow);
        videosContainer.Children.Add(filterRow1);

        // Filter row 2: Status and Settings
        var filterRow2 = new HorizontalStackLayout
        {
            Spacing = 12,
            Padding = new Thickness(12, 0, 12, 8)
        };

        // Status filter
        filterRow2.Children.Add((new Label
        {
            Text = "Status:",
            VerticalOptions = LayoutOptions.Center,
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        _statusPicker = (new Picker
        {
            Title = "Pending",
            WidthRequest = 120
        }).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground);
        _statusPicker.Items.Add("All");
        _statusPicker.Items.Add("To Watch");
        _statusPicker.Items.Add("Locked");
        _statusPicker.Items.Add("Watching");
        _statusPicker.Items.Add("Pending");
        _statusPicker.Items.Add("Top Picks");
        _statusPicker.Items.Add("Read Summary");
        _statusPicker.Items.Add("Watched");
        _statusPicker.SelectedIndex = 4; // Default to "Pending"
        _statusPicker.SelectedIndexChanged += async (s, e) =>
        {
            if (_isUpdatingPicker) return;
            if (_statusPicker.SelectedIndex >= 0)
            {
                _selectedStatus = _statusPicker.Items[_statusPicker.SelectedIndex];
                _ = SaveLastFiltersAsync();
                await RefreshVideosAsync();
            }
        };
        filterRow2.Children.Add(_statusPicker);

        // Settings button
        var settingsBtn = (new Button
        {
            Text = "⚙️ Settings",
            HeightRequest = 35,
            CornerRadius = 6,
            Padding = new Thickness(10, 0),
            FontSize = 12
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        settingsBtn.Clicked += OnVideoSettingsClicked;
        filterRow2.Children.Add(settingsBtn);

        var creatorCountsBtn = (new Button
        {
            Text = "Creator Counts",
            HeightRequest = 35,
            CornerRadius = 6,
            Padding = new Thickness(10, 0),
            FontSize = 12
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralDarkButton).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        creatorCountsBtn.Clicked += async (s, e) => await ShowCreatorMonthlyStatsAsync();
        filterRow2.Children.Add(creatorCountsBtn);

        var setDefaultsBtn = (new Button
        {
            Text = "Set current as defaults",
            HeightRequest = 32,
            CornerRadius = 6,
            Padding = new Thickness(10, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        setDefaultsBtn.Clicked += OnSetFilterDefaultsClicked;
        filterRow2.Children.Add(setDefaultsBtn);

        videosContainer.Children.Add(filterRow2);

        // Video Focus Panel
        _videoFocusFrame = (new Frame
        {
            Padding = 10,
            Margin = new Thickness(12, 0, 12, 8),
            CornerRadius = 8,
            HasShadow = false,
            IsVisible = false
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.InfoButtonBackground);
        
        var focusStack = new VerticalStackLayout { Spacing = 6 };
        
        _videoFocusStatusLabel = (new Label
        {
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText1);
        focusStack.Children.Add(_videoFocusStatusLabel);
        
        var focusBtnRow = new HorizontalStackLayout { Spacing = 8 };
        
        var editFocusBtn = (new Button
        {
            Text = "✏️ Edit",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        editFocusBtn.Clicked += async (s, e) => await SetupVideoFocusAsync();
        focusBtnRow.Children.Add(editFocusBtn);
        
        var editNumbersBtn = (new Button
        {
            Text = "🔢 Numbers",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        editNumbersBtn.Clicked += async (s, e) => await EditVideoFocusNumbersAsync();
        focusBtnRow.Children.Add(editNumbersBtn);
        
        var resetStreakBtn = (new Button
        {
            Text = "🔄 Reset Streak",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        resetStreakBtn.Clicked += async (s, e) => await ResetVideoFocusStreakAsync();
        focusBtnRow.Children.Add(resetStreakBtn);
        
        var clearFocusBtn = (new Button
        {
            Text = "❌ Clear Focus",
            HeightRequest = 30,
            CornerRadius = 4,
            Padding = new Thickness(8, 0),
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ErrorButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        clearFocusBtn.Clicked += async (s, e) => await ClearVideoFocusAsync();
        focusBtnRow.Children.Add(clearFocusBtn);
        
        focusStack.Children.Add(focusBtnRow);
        _videoFocusFrame.Content = focusStack;
        videosContainer.Children.Add(_videoFocusFrame);

        // Pagination controls
        var paginationRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            Margin = new Thickness(12, 8, 12, 4)
        };

        _prevPageBtn = (new Button
        {
            Text = "◀ Prev",
            HeightRequest = 32,
            CornerRadius = 6,
            FontSize = 12,
            Padding = new Thickness(12, 0),
            IsEnabled = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _prevPageBtn.Clicked += OnPrevPageClicked;
        Grid.SetColumn(_prevPageBtn, 0);
        paginationRow.Children.Add(_prevPageBtn);

        _pageInfoLabel = (new Label
        {
            Text = "Page 1 of 1",
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);
        Grid.SetColumn(_pageInfoLabel, 1);
        paginationRow.Children.Add(_pageInfoLabel);

        _nextPageBtn = (new Button
        {
            Text = "Next ▶",
            HeightRequest = 32,
            CornerRadius = 6,
            FontSize = 12,
            Padding = new Thickness(12, 0),
            IsEnabled = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _nextPageBtn.Clicked += OnNextPageClicked;
        Grid.SetColumn(_nextPageBtn, 2);
        paginationRow.Children.Add(_nextPageBtn);

        videosContainer.Children.Add(paginationRow);

        var videosScroll = new ScrollView { HeightRequest = 400 };
        _videosStack = new VerticalStackLayout { Spacing = 8, Padding = 12 };
        videosScroll.Content = _videosStack;
        videosContainer.Children.Add(videosScroll);

        _videosFrame.Content = videosContainer;
        mainStack.Children.Add(_videosFrame);

        var scrollView = new ScrollView { Content = mainStack };
        Content = scrollView;
    }

    private void SwitchTab(string tab)
    {
        _currentTab = tab;
        
        if (tab == "Books")
        {
            _btnBooks.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground);
            _btnBooks.ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            _btnVideos.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator);
            _btnVideos.ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
            _booksFrame.IsVisible = true;
            _videosFrame.IsVisible = false;
        }
        else
        {
            _btnVideos.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground);
            _btnVideos.ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            _btnBooks.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator);
            _btnBooks.ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
            _booksFrame.IsVisible = false;
            _videosFrame.IsVisible = true;
        }
    }

    private async Task RefreshDataAsync()
    {
        await RefreshBooksAsync();
        await RefreshVideosAsync();
    }

    private async Task RefreshBooksAsync()
    {
        _booksStack.Children.Clear();
        
        // Update focus panel
        UpdateBookFocusPanel();
        
        var books = await _learning.GetBooksAsync(_auth.CurrentUsername);
        
        if (books.Count == 0)
        {
            _booksStack.Children.Add((new Label
            {
                Text = "No books added yet.\nTap '+ Add Book' to start your reading list!",
                HorizontalOptions = LayoutOptions.Center,
                HorizontalTextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 20)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
            return;
        }

        int order = 1;
        foreach (var book in books)
        {
            var card = BuildBookCard(book, order++);
            _booksStack.Children.Add(card);
        }
    }

    private Frame BuildBookCard(LearningBook book, int order)
    {
        var frame = (new Frame
        {
            Padding = 12,
            CornerRadius = 8,
            HasShadow = false
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, book.Status == "Completed" ? ThemeKey.SuccessBackground : book.Status == "InProgress" ? ThemeKey.WarningBackground : ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = 40 },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 12
        };

        // Order number
        var orderLabel = (new Label
        {
            Text = $"#{order}",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1);
        Grid.SetColumn(orderLabel, 0);
        grid.Children.Add(orderLabel);

        // Book info
        var infoStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        
        var titleLabel = (new Label
        {
            Text = book.Title,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        infoStack.Children.Add(titleLabel);

        if (!string.IsNullOrEmpty(book.Author))
        {
            var authorLabel = (new Label
            {
                Text = $"by {book.Author}",
                FontSize = 12
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);
            infoStack.Children.Add(authorLabel);
        }

        var statusLabel = (new Label
        {
            Text = book.Status == "Completed" ? "✅ Completed" 
                 : book.Status == "InProgress" ? "📖 Reading" 
                 : "📚 To Read",
            FontSize = 11
        }).ThemeColor(Label.TextColorProperty, book.Status == "Completed" ? ThemeKey.SuccessButtonBackground : book.Status == "InProgress" ? ThemeKey.WarningButtonBackground : ThemeKey.CardText3, ThemeKey.PageText3);
        infoStack.Children.Add(statusLabel);

        Grid.SetColumn(infoStack, 1);
        grid.Children.Add(infoStack);

        // Action buttons
        var buttonStack = new HorizontalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };

        var menuBtn = (new Button
        {
            Text = "⋮",
            BackgroundColor = Colors.Transparent,
            FontSize = 18,
            WidthRequest = 36,
            HeightRequest = 36,
            Padding = 0
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        menuBtn.Clicked += async (s, e) => await ShowBookMenuAsync(book);
        buttonStack.Children.Add(menuBtn);

        Grid.SetColumn(buttonStack, 2);
        grid.Children.Add(buttonStack);

        frame.Content = grid;
        return frame;
    }

    private async Task ShowBookMenuAsync(LearningBook book)
    {
        var options = new List<string>();
        
        if (book.Status != "InProgress")
            options.Add("📖 Mark as Reading");
        if (book.Status != "Completed")
            options.Add("✅ Mark as Completed");
        if (book.Status != "NotStarted")
            options.Add("📚 Mark as To Read");
        
        options.Add("⬆️ Move Up");
        options.Add("⬇️ Move Down");
        options.Add("✏️ Edit");
        options.Add("🗑️ Delete");

        var result = await DisplayActionSheet($"📖 {book.Title}", "Cancel", null, options.ToArray());

        if (result == null || result == "Cancel") return;

        if (result == "📖 Mark as Reading")
        {
            book.Status = "InProgress";
            await _learning.UpdateBookAsync(book);
        }
        else if (result == "✅ Mark as Completed")
        {
            await _learning.CompleteBookAsync(book.Id);
            await RecordBookFocusCompletionAsync(book.Category ?? "Unsorted");
        }
        else if (result == "📚 Mark as To Read")
        {
            book.Status = "NotStarted";
            book.CompletedAt = null;
            await _learning.UpdateBookAsync(book);
        }
        else if (result == "⬆️ Move Up")
        {
            await _learning.MoveBookUpAsync(_auth.CurrentUsername, book.Id);
        }
        else if (result == "⬇️ Move Down")
        {
            await _learning.MoveBookDownAsync(_auth.CurrentUsername, book.Id);
        }
        else if (result == "✏️ Edit")
        {
            await EditBookAsync(book);
        }
        else if (result == "🗑️ Delete")
        {
            bool confirm = await DisplayAlert("Delete Book", $"Delete '{book.Title}' from your list?", "Delete", "Cancel");
            if (confirm)
            {
                await _learning.DeleteBookAsync(book.Id);
            }
        }

        await RefreshBooksAsync();
    }

    private async void OnBookSettingsClicked(object sender, EventArgs e)
    {
        var focus = GetBookFocusSettings();
        string focusOption = focus.IsActive 
            ? $"🎯 Focus Mode: {focus.Category} ({focus.CompletedInCategory}/{focus.GoalCount})"
            : "🎯 Set Focus Mode";
        
        var result = await DisplayActionSheet(
            "⚙️ Book Settings",
            "Done",
            null,
            focusOption);

        if (result == null || result == "Done") return;

        if (result == focusOption)
        {
            await SetupBookFocusAsync();
        }
    }

    private async void OnAddBookClicked(object sender, EventArgs e)
    {
        string title = await DisplayPromptAsync("Add Book", "Enter book title:");
        if (string.IsNullOrWhiteSpace(title)) return;

        string author = await DisplayPromptAsync("Add Book", "Enter author (optional):", initialValue: "");
        
        var book = new LearningBook
        {
            Username = _auth.CurrentUsername,
            Title = title.Trim(),
            Author = author?.Trim() ?? ""
        };

        await _learning.AddBookAsync(book);
        await RefreshBooksAsync();
    }

    private async Task EditBookAsync(LearningBook book)
    {
        string title = await DisplayPromptAsync("Edit Book", "Title:", initialValue: book.Title);
        if (string.IsNullOrWhiteSpace(title)) return;

        string author = await DisplayPromptAsync("Edit Book", "Author:", initialValue: book.Author ?? "");

        book.Title = title.Trim();
        book.Author = author?.Trim() ?? "";
        await _learning.UpdateBookAsync(book);
    }

    private async Task RefreshVideosAsync()
    {
        // Reset to first page when filters change
        _currentVideoPage = 0;
        await LoadVideosPageAsync();
    }

    /// <summary>
    /// Load videos with pagination - only renders current page
    /// </summary>
    private async Task LoadVideosPageAsync()
    {
        _videosStack.Children.Clear();
        
        // Update focus panel
        UpdateVideoFocusPanel();
        
        var allVideos = await _learning.GetVideosAsync(_auth.CurrentUsername);
        _currentFocus = GetVideoFocusSettings();
        
        // Update all pickers (only on page 0 to avoid flicker)
        if (_currentVideoPage == 0)
        {
            await UpdateFilterPickersAsync(allVideos);
        }
        
        // Get locked creators (those at any creator rotation limit in focus category)
        _lockedCreators = (await GetLockedCreatorsAsync()).ToHashSet();
        
        // Calculate creator monthly watch counts for display (in focus category only)
        var monthStart = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        _creatorMonthlyCounts = new Dictionary<string, int>();
        
        if (_currentFocus.IsActive)
        {
            _creatorMonthlyCounts = allVideos
                .Where(v => v.Status == "Completed" && 
                           v.CompletedAt >= monthStart &&
                           (v.Category ?? "Unsorted") == _currentFocus.Category)
                .GroupBy(v => v.Creator ?? "Unknown")
                .ToDictionary(g => g.Key, g => g.Count());
        }
        
        // Apply filters
        var videos = allVideos.AsEnumerable();
        
        // Category filter
        if (_selectedCategory != "All")
            videos = videos.Where(v => (v.Category ?? "Unsorted") == _selectedCategory);
        
        // Channel filter
        if (_selectedChannel != "All")
            videos = videos.Where(v => (v.Creator ?? "Unknown") == _selectedChannel);
        
        // Status filter - special handling for Locked
        if (_selectedStatus == "Locked")
        {
            // Show only unwatched videos from locked creators in focus category
            if (_currentFocus.IsActive && _selectedCategory == _currentFocus.Category)
            {
                videos = videos.Where(v => 
                    v.Status == "NotStarted" && 
                    _lockedCreators.Contains(v.Creator ?? "Unknown"));
            }
            else
            {
                // No locked videos outside focus category
                videos = Enumerable.Empty<LearningVideo>();
            }
        }
        else if (_selectedStatus == "To Watch")
        {
            // Exclude locked creators when showing "To Watch" in focus category
            if (_currentFocus.IsActive && _selectedCategory == _currentFocus.Category)
            {
                videos = videos.Where(v => 
                    v.Status == "NotStarted" && 
                    !_lockedCreators.Contains(v.Creator ?? "Unknown"));
            }
            else
            {
                videos = videos.Where(v => v.Status == "NotStarted");
            }
        }
        else if (_selectedStatus != "All")
        {
            videos = _selectedStatus switch
            {
                "Watching" => videos.Where(v => v.Status == "InProgress"),
                "Pending" => videos.Where(v => v.Status == "PendingWatched"),
                "Top Picks" => videos.Where(v => v.Status == "TopPicks"),
                "Read Summary" => videos.Where(v => v.Status == "ReadSummary"),
                "Watched" => videos.Where(v => v.Status == "Completed"),
                _ => videos
            };
        }
        
        _filteredVideos = videos.ToList();
        
        // Calculate pagination
        _totalVideoPages = (_filteredVideos.Count + PageSize - 1) / PageSize;
        if (_totalVideoPages == 0) _totalVideoPages = 1;
        if (_currentVideoPage >= _totalVideoPages) _currentVideoPage = _totalVideoPages - 1;
        
        // Update pagination controls
        UpdatePaginationControls();
        
        if (_filteredVideos.Count == 0)
        {
            string message = allVideos.Count == 0
                ? "No videos added yet.\nTap '+ Add Video' or '📋 Import Links' to start!"
                : _selectedStatus == "Locked" 
                    ? "No locked creators.\nCreators get locked when any creator rotation limit is reached."
                    : "No videos match the current filters.";
                
            _videosStack.Children.Add((new Label
            {
                Text = message,
                HorizontalOptions = LayoutOptions.Center,
                HorizontalTextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 20)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
            return;
        }

        // Show locked count header if viewing focus category (only on first page)
        if (_currentVideoPage == 0 && _currentFocus.IsActive && _selectedCategory == _currentFocus.Category && _lockedCreators.Count > 0 && _selectedStatus != "Locked")
        {
            var lockedHeader = (new Frame
            {
                Padding = 8,
                CornerRadius = 6,
                HasShadow = false,
                Margin = new Thickness(0, 0, 0, 8),
                Content = (new Label
                {
                    Text = $"🔒 {_lockedCreators.Count} creator(s) locked by rotation limits (select 'Locked' filter to view)",
                    FontSize = 11
                }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText3)
            }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.ErrorBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.ErrorText);
            _videosStack.Children.Add(lockedHeader);
        }

        // Get current page of videos
        var pageVideos = _filteredVideos
            .Skip(_currentVideoPage * PageSize)
            .Take(PageSize)
            .ToList();

        foreach (var video in pageVideos)
        {
            int creatorCount = _creatorMonthlyCounts.GetValueOrDefault(video.Creator ?? "Unknown", 0);
            bool isLocked = _lockedCreators.Contains(video.Creator ?? "Unknown");
            var card = BuildVideoCard(video, creatorCount, _currentFocus.CreatorMonthlyLimit, isLocked);
            _videosStack.Children.Add(card);
        }
    }

    /// <summary>
    /// Update pagination button states and label
    /// </summary>
    private void UpdatePaginationControls()
    {
        _prevPageBtn.IsEnabled = _currentVideoPage > 0;
        _nextPageBtn.IsEnabled = _currentVideoPage < _totalVideoPages - 1;
        
        int totalCount = _filteredVideos.Count;
        int startItem = _currentVideoPage * PageSize + 1;
        int endItem = Math.Min((_currentVideoPage + 1) * PageSize, totalCount);
        
        _pageInfoLabel.Text = totalCount > 0 
            ? $"{startItem}-{endItem} of {totalCount}"
            : "No items";
    }

    /// <summary>
    /// Previous page button handler
    /// </summary>
    private async void OnPrevPageClicked(object sender, EventArgs e)
    {
        if (_currentVideoPage > 0)
        {
            _currentVideoPage--;
            await LoadVideosPageAsync();
        }
    }

    /// <summary>
    /// Next page button handler
    /// </summary>
    private async void OnNextPageClicked(object sender, EventArgs e)
    {
        if (_currentVideoPage < _totalVideoPages - 1)
        {
            _currentVideoPage++;
            await LoadVideosPageAsync();
        }
    }

    private async Task UpdateFilterPickersAsync(List<LearningVideo> videos)
    {
        _isUpdatingPicker = true;
        
        try
        {
            // Reset selections before clearing
            _categoryPicker.SelectedIndex = -1;
            _channelPicker.SelectedIndex = -1;
            
            // Update category picker
            var categories = videos
                .Select(v => v.Category ?? "Unsorted")
                .Distinct()
                .OrderBy(c => c == "Unsorted" ? "ZZZ" : c)
                .ToList();
            
            _categoryPicker.Items.Clear();
            _categoryPicker.Items.Add("All");
            foreach (var cat in categories)
                _categoryPicker.Items.Add(cat);
            
            int catIndex = _categoryPicker.Items.IndexOf(_selectedCategory);
            _categoryPicker.SelectedIndex = catIndex >= 0 ? catIndex : 0;
            
            // Update channel picker
            var channels = videos
                .Select(v => v.Creator ?? "Unknown")
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct()
                .OrderBy(c => c)
                .ToList();
            
            _channelPicker.Items.Clear();
            _channelPicker.Items.Add("All");
            foreach (var channel in channels)
                _channelPicker.Items.Add(channel);
            
            int channelIndex = _channelPicker.Items.IndexOf(_selectedChannel);
            _channelPicker.SelectedIndex = channelIndex >= 0 ? channelIndex : 0;

            var statusIndex = _statusPicker.Items.IndexOf(_selectedStatus);
            _statusPicker.SelectedIndex = statusIndex >= 0 ? statusIndex : 0;
        }
        finally
        {
            _isUpdatingPicker = false;
        }
    }

    private Frame BuildVideoCard(LearningVideo video, int creatorMonthlyCount = 0, int creatorMonthlyLimit = 10, bool isCreatorLocked = false)
    {
        var frame = (new Frame
        {
            Padding = 0,
            CornerRadius = 10,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, isCreatorLocked && video.Status == "NotStarted" ? ThemeKey.ErrorBackground : video.Status == "Completed" ? ThemeKey.SuccessBackground : video.Status == "TopPicks" ? ThemeKey.HighlightYellow : video.Status == "ReadSummary" ? ThemeKey.InfoBackground : video.Status == "PendingWatched" ? ThemeKey.HighlightViolet : ThemeKey.CardBackground);
        if (isCreatorLocked && video.Status == "NotStarted")
            frame.ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.ErrorText);

        var mainGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = 120 },  // Thumbnail
                new ColumnDefinition { Width = GridLength.Star },  // Info
                new ColumnDefinition { Width = GridLength.Auto }  // Buttons
            }
        };

        // Thumbnail - tappable to watch
        var thumbnailFrame = new Frame
        {
            Padding = 0,
            CornerRadius = 10,
            IsClippedToBounds = true,
            HasShadow = false,
            BorderColor = Colors.Transparent
        };

        var thumbnailTap = new TapGestureRecognizer();
        thumbnailTap.Tapped += async (s, e) => await OpenVideoAsync(video);
        thumbnailFrame.GestureRecognizers.Add(thumbnailTap);

        string thumbnailUrl = !string.IsNullOrEmpty(video.VideoId)
            ? $"https://img.youtube.com/vi/{video.VideoId}/mqdefault.jpg"
            : "";

        if (!string.IsNullOrEmpty(thumbnailUrl))
        {
            var thumbnailGrid = new Grid();
            
            var thumbnail = new Image
            {
                Source = thumbnailUrl,
                Aspect = Aspect.AspectFill,
                HeightRequest = 68,
                WidthRequest = 120
            };
            thumbnailGrid.Children.Add(thumbnail);
            
            // Play overlay
            var playOverlay = (new Label
            {
                Text = "▶",
                FontSize = 24,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Shadow = new Shadow
                {
                    Brush = AppColors.Get(ThemeKey.Overlay),
                    Offset = new Point(1, 1),
                    Radius = 3
                }
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
            thumbnailGrid.Children.Add(playOverlay);
            
            thumbnailFrame.Content = thumbnailGrid;
        }
        else
        {
            // Placeholder for non-YouTube videos
            thumbnailFrame.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator);
            thumbnailFrame.Content = new Label
            {
                Text = "🎬",
                FontSize = 24,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            };
        }

        Grid.SetColumn(thumbnailFrame, 0);
        mainGrid.Children.Add(thumbnailFrame);

        // Video info - tappable to watch
        var infoStack = new VerticalStackLayout 
        { 
            Spacing = 4, 
            Padding = new Thickness(12, 8),
            VerticalOptions = LayoutOptions.Center 
        };
        
        var infoTap = new TapGestureRecognizer();
        infoTap.Tapped += async (s, e) => await OpenVideoAsync(video);
        infoStack.GestureRecognizers.Add(infoTap);
        
        // Title
        var titleLabel = (new Label
        {
            Text = video.Title,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        infoStack.Children.Add(titleLabel);

        int daysSinceAdded = Math.Max(0, (int)(DateTime.Today - video.CreatedAt.Date).TotalDays);
        infoStack.Children.Add((new Label
        {
            Text = $"Added: {video.CreatedAt:MMM d, yyyy} ({daysSinceAdded} days ago)",
            FontSize = 10
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        infoStack.Children.Add((new Label
        {
            Text = $"Watched: {video.TimesWatched} time(s)",
            FontSize = 10
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        if (video.Status == "Completed" && video.CompletedAt.HasValue)
        {
            infoStack.Children.Add((new Label
            {
                Text = $"Last watched: {video.CompletedAt.Value:MMM d, yyyy}",
                FontSize = 10
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        }

        // Channel name with monthly watch count
        if (!string.IsNullOrEmpty(video.Creator))
        {
            var creatorRow = new HorizontalStackLayout { Spacing = 6 };
            
            // Locked icon if creator is locked
            if (isCreatorLocked && video.Status == "NotStarted")
            {
                creatorRow.Children.Add(new Label
                {
                    Text = "🔒",
                    FontSize = 11,
                    VerticalOptions = LayoutOptions.Center
                });
            }
            
            var creatorLabel = (new Label
            {
                Text = video.Creator,
                FontSize = 11,
                LineBreakMode = LineBreakMode.TailTruncation
            }).ThemeColor(Label.TextColorProperty, isCreatorLocked ? ThemeKey.ErrorText : ThemeKey.CardText2, ThemeKey.PageText3);
            creatorRow.Children.Add(creatorLabel);
            
            // Show creator monthly count badge (only in focus category context)
            if (creatorMonthlyCount > 0)
            {
                bool atLimit = creatorMonthlyCount >= creatorMonthlyLimit;
                bool nearLimit = creatorMonthlyCount >= creatorMonthlyLimit - 2;
                
                var countBadge = (new Frame
                {
                    Padding = new Thickness(4, 1),
                    CornerRadius = 8,
                    BorderColor = Colors.Transparent,
                    HasShadow = false,
                    Content = (new Label
                    {
                        Text = $"{creatorMonthlyCount}/{creatorMonthlyLimit}",
                        FontSize = 9
                    }).ThemeColor(Label.TextColorProperty, atLimit ? ThemeKey.ErrorText : nearLimit ? ThemeKey.WarningButtonBackground : ThemeKey.CardText2, ThemeKey.PageText3)
                }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, atLimit ? ThemeKey.ErrorBackground : nearLimit ? ThemeKey.HighlightYellow : ThemeKey.Separator);
                creatorRow.Children.Add(countBadge);
            }
            
            infoStack.Children.Add(creatorRow);
        }

        // Status row
        var statusRow = new HorizontalStackLayout { Spacing = 8 };
        
        var statusLabel = (new Label
        {
            Text = video.Status == "Completed" ? "✅ Watched" 
                 : video.Status == "TopPicks" ? "⭐ Top Picks"
                 : video.Status == "ReadSummary" ? "📖 Read Summary"
                 : video.Status == "PendingWatched" ? "👀 Pending"
                 : video.Status == "InProgress" ? "▶️ Watching" 
                 : "🎬 To Watch",
            FontSize = 10
        }).ThemeColor(Label.TextColorProperty, video.Status == "Completed" ? ThemeKey.SuccessButtonBackground : video.Status == "TopPicks" ? ThemeKey.WarningButtonBackground : video.Status == "ReadSummary" ? ThemeKey.InfoButtonBackground : video.Status == "PendingWatched" ? ThemeKey.HighlightVioletText : video.Status == "InProgress" ? ThemeKey.WarningButtonBackground : ThemeKey.CardText3, ThemeKey.PageText3);
        statusRow.Children.Add(statusLabel);

        var durationText = FormatDurationFromSeconds(video.DurationSeconds);
        if (!string.IsNullOrEmpty(durationText))
        {
            statusRow.Children.Add((new Label
            {
                Text = durationText,
                FontSize = 10,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        }

        // Category badge
        var categoryText = video.Category ?? "Unsorted";
        var categoryLabel = (new Label
        {
            Text = $"📁 {categoryText}",
            FontSize = 9,
            Padding = new Thickness(4, 2)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3).ThemeColor(Label.BackgroundColorProperty, ThemeKey.SecondarySurface);
        statusRow.Children.Add(categoryLabel);

        infoStack.Children.Add(statusRow);

        Grid.SetColumn(infoStack, 1);
        mainGrid.Children.Add(infoStack);

        // Action buttons column
        var buttonStack = new VerticalStackLayout
        {
            Spacing = 4,
            Padding = new Thickness(8, 4),
            VerticalOptions = LayoutOptions.Center
        };

        // Row 1: Watch + Transcript + Watched + Pending buttons
        var row1 = new HorizontalStackLayout { Spacing = 4 };
        
        // Watch button
        var watchBtn = CreateHoverButton("▶", ThemeKey.InfoButtonBackground, ThemeKey.InfoButtonBackground, 12, "Watch Video");
        watchBtn.Clicked += async (s, e) => await OpenVideoAsync(video);
        row1.Children.Add(watchBtn);

        // Transcript button (only for YouTube videos)
        if (!string.IsNullOrEmpty(video.VideoId))
        {
            var transcriptBtn = CreateHoverButton("📝", ThemeKey.WarningButtonBackground, ThemeKey.WarningButtonBackground, 11, "Get Transcript");
            transcriptBtn.Clicked += async (s, e) => await HandleTranscriptAsync(video);
            row1.Children.Add(transcriptBtn);
        }

        // Mark as watched button (only if not already watched)
        if (video.Status != "Completed")
        {
            var watchedBtn = CreateHoverButton("✓", ThemeKey.SuccessButtonBackground, ThemeKey.SuccessButtonBackground, 14, "Mark as Watched");
            watchedBtn.Clicked += async (s, e) =>
            {
                await _learning.CompleteVideoAsync(video.Id);
                await RecordVideoFocusCompletionAsync(video.Category ?? "Unsorted");
                await RefreshVideosAsync();
            };
            row1.Children.Add(watchedBtn);
        }

        // Mark as pending button (only if not already pending or watched)
        if (video.Status != "PendingWatched" && video.Status != "Completed" && video.Status != "ReadSummary")
        {
            var pendingBtn = CreateHoverButton("👀", ThemeKey.HighlightVioletText, ThemeKey.HighlightVioletText, 11, "Mark as Pending Watched");
            pendingBtn.Clicked += async (s, e) =>
            {
                if (!await EnsureCanSetVideoPendingAsync(video))
                    return;

                video.Status = "PendingWatched";
                await _learning.UpdateVideoAsync(video);
                await RefreshVideosAsync();
            };
            row1.Children.Add(pendingBtn);
        }

        // Mark as top pick button (only if not already top pick or watched)
        if (video.Status != "TopPicks" && video.Status != "Completed")
        {
            var topPicksBtn = CreateHoverButton("⭐", ThemeKey.WarningButtonBackground, ThemeKey.WarningButtonBackground, 11, "Mark as Top Picks");
            topPicksBtn.Clicked += async (s, e) =>
            {
                video.Status = "TopPicks";
                video.CompletedAt = null;
                await _learning.UpdateVideoAsync(video);
                await RefreshVideosAsync();
            };
            row1.Children.Add(topPicksBtn);
        }

        buttonStack.Children.Add(row1);

        // Row 2: Category + Read Summary + Delete + Menu buttons
        var row2 = new HorizontalStackLayout { Spacing = 4 };

        // Category button
        var categoryBtn = CreateHoverButton("📁", ThemeKey.NeutralDarkButton, ThemeKey.NeutralDarkButton, 11, "Change Category");
        categoryBtn.Clicked += async (s, e) => await ChangeCategoryAsync(video);
        row2.Children.Add(categoryBtn);

        // Read Summary button (only if not already read summary)
        if (video.Status != "ReadSummary" && video.Status != "Completed")
        {
            var readSummaryBtn = CreateHoverButton("📖", ThemeKey.InfoButtonBackground, ThemeKey.InfoButtonBackground, 11, "Mark as Read Summary");
            readSummaryBtn.Clicked += async (s, e) =>
            {
                video.Status = "ReadSummary";
                await _learning.UpdateVideoAsync(video);
                await RefreshVideosAsync();
            };
            row2.Children.Add(readSummaryBtn);
        }

        // Delete button
        var deleteBtn = CreateHoverButton("🗑", ThemeKey.ErrorButtonBackground, ThemeKey.ErrorButtonBackground, 11, "Delete Video");
        deleteBtn.Clicked += async (s, e) =>
        {
            bool confirm = await DisplayAlert("Delete Video", $"Delete '{video.Title}'?", "Delete", "Cancel");
            if (confirm)
            {
                await _learning.DeleteVideoAsync(video.Id);
                await RefreshVideosAsync();
            }
        };
        row2.Children.Add(deleteBtn);

        // More menu button
        var menuBtn = CreateHoverButton("⋮", ThemeKey.DisabledButtonBackground, ThemeKey.NeutralDarkButton, 14, "More Options");
        menuBtn.Clicked += async (s, e) => await ShowVideoMenuAsync(video);
        row2.Children.Add(menuBtn);

        buttonStack.Children.Add(row2);

        Grid.SetColumn(buttonStack, 2);
        mainGrid.Children.Add(buttonStack);

        frame.Content = mainGrid;
        return frame;
    }

    /// <summary>
    /// Create a button with hover effect for desktop
    /// </summary>
    /// <summary>
    /// Create a button with hover effect and tooltip for desktop
    /// </summary>
    private Button CreateHoverButton(string text, ThemeKey normalColor, ThemeKey hoverColor, int fontSize, string? tooltip = null)
    {
        var btn = (new Button
        {
            Text = text,
            FontSize = fontSize,
            WidthRequest = 36,
            HeightRequest = 32,
            Padding = 0,
            CornerRadius = 6
        }).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText)
            .ThemeColor(Button.BackgroundColorProperty, normalColor);
        
        // Set tooltip if provided
        if (!string.IsNullOrEmpty(tooltip))
        {
            ToolTipProperties.SetText(btn, tooltip);
        }

        // Add hover effect using PointerGestureRecognizer (works on desktop)
        var pointerGesture = new PointerGestureRecognizer();
        pointerGesture.PointerEntered += (s, e) => btn.ThemeColor(Button.BackgroundColorProperty, hoverColor);
        pointerGesture.PointerExited += (s, e) => btn.ThemeColor(Button.BackgroundColorProperty, normalColor);
        btn.GestureRecognizers.Add(pointerGesture);

        return btn;
    }

    private async Task OpenVideoAsync(LearningVideo video)
    {
        // Check focus mode restrictions
        if (!await CheckVideoFocusAllowedAsync(video.Category ?? "Unsorted"))
            return;
        
        // Check creator rotation limits (only in focus category)
        var focus = GetVideoFocusSettings();
        if (focus.IsActive && (video.Category ?? "Unsorted") == focus.Category)
        {
            var limitStatus = await GetCreatorLimitStatusAsync(video.Creator, focus.Category);
            if (limitStatus.IsLocked)
            {
                await DisplayAlert(
                    "🔒 Creator Locked",
                    $"You've watched {limitStatus.LockedCount} videos from '{video.Creator}' in '{focus.Category}' for the {limitStatus.LockedWindow} window.\n\n" +
                    $"{GetCreatorLimitSummary(limitStatus, focus)}",
                    "OK");
                return;
            }
        }
        
        if (string.IsNullOrEmpty(video.Url) && string.IsNullOrEmpty(video.VideoId))
        {
            await DisplayAlert("No Link", "This video doesn't have a URL.", "OK");
            return;
        }

        string url = !string.IsNullOrEmpty(video.VideoId)
            ? $"https://www.youtube.com/watch?v={video.VideoId}"
            : video.Url;

        try
        {
            // Check if user wants speed script copied
            bool copySpeedScript = Preferences.Get("CopySpeedScript", false);
            
            if (copySpeedScript)
            {
                double speed = Preferences.Get("VideoPlaybackSpeed", 2.3);
                string script = $"setInterval(() => {{ const video = document.querySelector('video'); if (video && video.playbackRate !== {speed}) {{ video.playbackRate = {speed}; }} }}, 500);";
                await Clipboard.SetTextAsync(script);
            }

            await Launcher.OpenAsync(new Uri(url));
            
            // Move to PendingWatched if not already watched
            if (video.Status != "Completed" && video.Status != "PendingWatched" && video.Status != "ReadSummary" && video.Status != "TopPicks")
            {
                if (!await EnsureCanSetVideoPendingAsync(video))
                    return;

                video.Status = "PendingWatched";
                await _learning.UpdateVideoAsync(video);
                await RefreshVideosAsync();
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Could not open video: {ex.Message}", "OK");
        }
    }

    private async Task ShowVideoMenuAsync(LearningVideo video)
    {
        var options = new List<string>();
        
        if (!string.IsNullOrEmpty(video.Url) || !string.IsNullOrEmpty(video.VideoId))
            options.Add("▶️ Watch Video");
        
        // Transcript option for YouTube videos
        if (!string.IsNullOrEmpty(video.VideoId))
            options.Add("📝 Get Transcript & Summarize");
        
        if (video.Status != "Completed")
            options.Add("✅ Mark as Watched");
        options.Add("✓ Mark Watched (no stats)");
        if (video.Status != "ReadSummary")
            options.Add("📖 Mark as Read Summary");
        if (video.Status != "PendingWatched" && video.Status != "Completed" && video.Status != "ReadSummary")
            options.Add("👀 Mark as Pending Watched");
        if (video.Status != "TopPicks" && video.Status != "Completed")
            options.Add("⭐ Mark as Top Picks");
        if (video.Status != "InProgress")
            options.Add("🔄 Mark as Watching");
        if (video.Status != "NotStarted")
            options.Add("🎬 Mark as To Watch");
        
        options.Add("⬆️ Move Up");
        options.Add("⬇️ Move Down");
        options.Add("✏️ Edit");
        options.Add("Change Creator");
        options.Add("📁 Change Category");
        options.Add("🗑️ Delete");

        var result = await DisplayActionSheet($"🎬 {video.Title}", "Cancel", null, options.ToArray());

        if (result == null || result == "Cancel") return;
        if (result == "✓ Mark Watched (no stats)")
        {
            await _learning.MarkWatchedSilentAsync(video.Id);
            await RefreshVideosAsync();
            return;
        }

        if (result == "Change Creator")
        {
            await ChangeVideoCreatorAsync(video);
            return;
        }


        if (result == "▶️ Watch Video")
        {
            await OpenVideoAsync(video);
        }
        else if (result == "📝 Get Transcript & Summarize")
        {
            await HandleTranscriptAsync(video);
        }
        else if (result == "✅ Mark as Watched")
        {
            await _learning.CompleteVideoAsync(video.Id);
            await RecordVideoFocusCompletionAsync(video.Category ?? "Unsorted");
        }
        else if (result == "📖 Mark as Read Summary")
        {
            video.Status = "ReadSummary";
            await _learning.UpdateVideoAsync(video);
        }
        else if (result == "👀 Mark as Pending Watched")
        {
            if (!await EnsureCanSetVideoPendingAsync(video))
                return;

            video.Status = "PendingWatched";
            await _learning.UpdateVideoAsync(video);
        }
        else if (result == "⭐ Mark as Top Picks")
        {
            video.Status = "TopPicks";
            video.CompletedAt = null;
            await _learning.UpdateVideoAsync(video);
        }
        else if (result == "🔄 Mark as Watching")
        {
            video.Status = "InProgress";
            await _learning.UpdateVideoAsync(video);
        }
        else if (result == "🎬 Mark as To Watch")
        {
            video.Status = "NotStarted";
            video.CompletedAt = null;
            await _learning.UpdateVideoAsync(video);
        }
        else if (result == "📁 Change Category")
        {
            await ChangeCategoryAsync(video);
        }
        else if (result == "⬆️ Move Up")
        {
            await _learning.MoveVideoUpAsync(_auth.CurrentUsername, video.Id);
        }
        else if (result == "⬇️ Move Down")
        {
            await _learning.MoveVideoDownAsync(_auth.CurrentUsername, video.Id);
        }
        else if (result == "✏️ Edit")
        {
            await EditVideoAsync(video);
        }
        else if (result == "🗑️ Delete")
        {
            bool confirm = await DisplayAlert("Delete Video", $"Delete '{video.Title}' from your list?", "Delete", "Cancel");
            if (confirm)
            {
                await _learning.DeleteVideoAsync(video.Id);
            }
        }

        await RefreshVideosAsync();
    }

    private async void OnAddVideoClicked(object sender, EventArgs e)
    {
        // First, ask for YouTube URL
        string url = await DisplayPromptAsync(
            "Add YouTube Video", 
            "Paste YouTube video URL:",
            placeholder: "https://youtube.com/watch?v=...",
            initialValue: "");

        if (string.IsNullOrWhiteSpace(url)) return;

        // Extract video ID
        string? videoId = ExtractYouTubeVideoId(url.Trim());
        
        if (string.IsNullOrEmpty(videoId))
        {
            await DisplayAlert("Invalid URL", "Could not extract video ID from the URL. Please paste a valid YouTube link.", "OK");
            return;
        }

        var existingVideo = await _learning.FindVideoByVideoIdAsync(_auth.CurrentUsername, videoId);
        if (existingVideo != null)
        {
            bool updated = await ShowDuplicateVideoStatusSheetAsync(existingVideo);
            if (updated)
            {
                await DisplayAlert("Updated", $"Updated status of {existingVideo.Title}", "OK");
                await RefreshVideosAsync();
            }
            return;
        }

        // Show loading indicator
        var loadingLabel = (new Label
        {
            Text = "⏳ Fetching video info...",
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 20)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);
        _videosStack.Children.Add(loadingLabel);

        // Fetch video info from YouTube
        var (title, channelName) = await FetchYouTubeVideoInfoAsync(videoId);
        
        _videosStack.Children.Remove(loadingLabel);

        // If fetch failed (generic title or channel), prompt user for info
        bool needsManualInput = 
            string.IsNullOrEmpty(title) || title == "Video" || title == "Unknown Title" ||
            string.IsNullOrEmpty(channelName) || channelName == "YouTube" || channelName == "Unknown Channel";
        
        if (needsManualInput)
        {
            var existingVideos = await _learning.GetVideosAsync(_auth.CurrentUsername);
            var existingChannels = existingVideos
                .Select(v => v.Creator)
                .Where(c => !string.IsNullOrEmpty(c) && c != "YouTube" && c != "Unknown Channel")
                .Distinct()
                .OrderBy(c => c)
                .ToList();
            
            (title, channelName) = await PromptForVideoInfoAsync(title, channelName, existingChannels);
        }

        // Show confirmation with fetched info
        bool confirm = await DisplayAlert(
            "Add Video?",
            $"📺 {title}\n👤 {channelName}",
            "Add",
            "Cancel");

        if (!confirm) return;

        string? destination = await DisplayActionSheet(
            "Add Video To",
            "Cancel",
            null,
            "To Watch",
            "Pending",
            "Top Picks");

        if (string.IsNullOrWhiteSpace(destination) || destination == "Cancel")
            return;

        // Check for channel mapping
        string category = GetCategoryForChannel(channelName);
        
        // If no channel mapping exists, show categorization flow
        if (category == "Unsorted")
        {
            category = await ShowNewVideoCategorizeFlowAsync(channelName);
            if (category == null) return; // User cancelled
        }

        if (destination == "Pending" && !await EnsureCanSetVideoPendingAsync(channelName, category, fallbackToWatchOnAdd: true))
            destination = "To Watch";
        
        // Create the video
        var video = new LearningVideo
        {
            Username = _auth.CurrentUsername,
            Title = title,
            Url = url.Trim(),
            VideoId = videoId,
            Creator = channelName,
            Category = category,
            DurationSeconds = 0,
            Status = destination == "Pending" ? "PendingWatched"
                : destination == "Top Picks" ? "TopPicks"
                : "NotStarted"
        };

        await _learning.AddVideoAsync(video);
        
        if (category != "Unsorted")
        {
            await DisplayAlert("Added", $"Video added to '{category}' as {destination}", "OK");
        }
        
        await RefreshVideosAsync();
    }

    /// <summary>
    /// Show categorization flow for new video when no channel mapping exists
    /// Returns category name or null if cancelled
    /// </summary>
    private async Task<string?> ShowNewVideoCategorizeFlowAsync(string channelName)
    {
        var tcs = new TaskCompletionSource<string?>();
        
        var categories = GetCategories().Where(c => c != "Unsorted").OrderBy(c => c).ToList();
        
        var contentStack = (new VerticalStackLayout
        {
            Spacing = 16,
            Padding = 24
        }).ThemeColor(VerticalStackLayout.BackgroundColorProperty, ThemeKey.CardBackground);
        
        // Header
        contentStack.Children.Add((new Label
        {
            Text = "Categorize Video",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        // Channel info
        contentStack.Children.Add((new Label
        {
            Text = $"No mapping exists for channel:\n👤 {channelName}",
            FontSize = 14,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        // Option 1: Choose existing category
        contentStack.Children.Add((new Label
        {
            Text = "Choose Category:",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        var categoryPicker = (new Picker
        {
            Title = "Select category..."
        }).ThemeColor(Picker.TextColorProperty, ThemeKey.InputText).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground);
        foreach (var cat in categories)
        {
            categoryPicker.Items.Add(cat);
        }
        contentStack.Children.Add(categoryPicker);
        
        var btnUseSelected = (new Button
        {
            Text = "Use Selected Category",
            CornerRadius = 8,
            HeightRequest = 44,
            IsEnabled = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        categoryPicker.SelectedIndexChanged += (s, e) =>
        {
            btnUseSelected.IsEnabled = categoryPicker.SelectedIndex >= 0;
        };
        contentStack.Children.Add(btnUseSelected);
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1,
            Margin = new Thickness(0, 8)
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        // Option 2: Type new category
        contentStack.Children.Add((new Label
        {
            Text = "Or Create New Category:",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        var newCategoryEntry = (new Entry
        {
            Placeholder = "Type new category name..."
        }).ThemeColor(Entry.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
        contentStack.Children.Add(newCategoryEntry);
        
        var btnCreateNew = (new Button
        {
            Text = "Create & Use New Category",
            CornerRadius = 8,
            HeightRequest = 44,
            IsEnabled = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        newCategoryEntry.TextChanged += (s, e) =>
        {
            btnCreateNew.IsEnabled = !string.IsNullOrWhiteSpace(newCategoryEntry.Text);
        };
        contentStack.Children.Add(btnCreateNew);
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1,
            Margin = new Thickness(0, 8)
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        // Option 3: Create channel mapping
        contentStack.Children.Add((new Label
        {
            Text = "Or Map This Channel:",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        var btnMapChannel = (new Button
        {
            Text = $"🔗 Create Channel Mapping for '{channelName}'",
            CornerRadius = 8,
            HeightRequest = 44,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        contentStack.Children.Add(btnMapChannel);
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1,
            Margin = new Thickness(0, 8)
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        // Bottom buttons
        var bottomRow = new HorizontalStackLayout
        {
            Spacing = 12,
            HorizontalOptions = LayoutOptions.Center
        };
        
        var btnUnsorted = (new Button
        {
            Text = "Leave Unsorted",
            CornerRadius = 8,
            WidthRequest = 130,
            HeightRequest = 44
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        bottomRow.Children.Add(btnUnsorted);
        
        var btnCancel = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8,
            WidthRequest = 100,
            HeightRequest = 44
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        bottomRow.Children.Add(btnCancel);
        
        contentStack.Children.Add(bottomRow);
        
        // Wire up buttons
        btnUseSelected.Clicked += async (s, e) =>
        {
            var selectedCategory = categoryPicker.Items[categoryPicker.SelectedIndex];
            await Navigation.PopModalAsync(false);
            tcs.TrySetResult(selectedCategory);
        };
        
        btnCreateNew.Clicked += async (s, e) =>
        {
            var newCategory = newCategoryEntry.Text.Trim();
            // Add to categories list
            var cats = GetCategories();
            if (!cats.Contains(newCategory))
            {
                cats.Add(newCategory);
                SaveCategories(cats);
            }
            await Navigation.PopModalAsync(false);
            tcs.TrySetResult(newCategory);
        };
        
        btnMapChannel.Clicked += async (s, e) =>
        {
            await Navigation.PopModalAsync(false);
            // Show channel mapping flow
            var mappedCategory = await ShowChannelMappingFlowAsync(channelName);
            tcs.TrySetResult(mappedCategory);
        };
        
        btnUnsorted.Clicked += async (s, e) =>
        {
            await Navigation.PopModalAsync(false);
            tcs.TrySetResult("Unsorted");
        };
        
        btnCancel.Clicked += async (s, e) =>
        {
            await Navigation.PopModalAsync(false);
            tcs.TrySetResult(null);
        };
        
        var popup = (new Frame
        {
            CornerRadius = 16,
            Padding = 0,
            HasShadow = true,
            WidthRequest = 380,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new ScrollView { Content = contentStack, MaximumHeightRequest = 600 }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);
        
        var overlayPage = (new ContentPage
        {
            Content = popup
        }).ThemeColor(ContentPage.BackgroundColorProperty, ThemeKey.Overlay);
        
        await Navigation.PushModalAsync(overlayPage, false);
        
        return await tcs.Task;
    }

    /// <summary>
    /// Show channel mapping flow - map channel to category, then ask whether to use it for this video
    /// </summary>
    private async Task<string?> ShowChannelMappingFlowAsync(string channelName)
    {
        var tcs = new TaskCompletionSource<string?>();
        
        var categories = GetCategories().Where(c => c != "Unsorted").OrderBy(c => c).ToList();
        
        var contentStack = (new VerticalStackLayout
        {
            Spacing = 16,
            Padding = 24
        }).ThemeColor(VerticalStackLayout.BackgroundColorProperty, ThemeKey.CardBackground);
        
        // Header
        contentStack.Children.Add((new Label
        {
            Text = "Map Channel to Category",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        contentStack.Children.Add((new Label
        {
            Text = $"👤 {channelName}",
            FontSize = 16,
            HorizontalOptions = LayoutOptions.Center,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1));
        
        contentStack.Children.Add((new Label
        {
            Text = "All future videos from this channel will be auto-categorized.",
            FontSize = 12,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3));
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        // Choose category
        contentStack.Children.Add((new Label
        {
            Text = "Map to Existing Category:",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        var categoryPicker = (new Picker
        {
            Title = "Select category..."
        }).ThemeColor(Picker.TextColorProperty, ThemeKey.InputText).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground);
        foreach (var cat in categories)
        {
            categoryPicker.Items.Add(cat);
        }
        contentStack.Children.Add(categoryPicker);
        
        var btnMapToExisting = (new Button
        {
            Text = "Map to Selected",
            CornerRadius = 8,
            HeightRequest = 44,
            IsEnabled = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        categoryPicker.SelectedIndexChanged += (s, e) =>
        {
            btnMapToExisting.IsEnabled = categoryPicker.SelectedIndex >= 0;
        };
        contentStack.Children.Add(btnMapToExisting);
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1,
            Margin = new Thickness(0, 8)
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        // Or create new
        contentStack.Children.Add((new Label
        {
            Text = "Or Create New Category & Map:",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        var newCategoryEntry = (new Entry
        {
            Placeholder = "Type new category name..."
        }).ThemeColor(Entry.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
        contentStack.Children.Add(newCategoryEntry);
        
        var btnMapToNew = (new Button
        {
            Text = "Create & Map",
            CornerRadius = 8,
            HeightRequest = 44,
            IsEnabled = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        newCategoryEntry.TextChanged += (s, e) =>
        {
            btnMapToNew.IsEnabled = !string.IsNullOrWhiteSpace(newCategoryEntry.Text);
        };
        contentStack.Children.Add(btnMapToNew);
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1,
            Margin = new Thickness(0, 8)
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        // Cancel
        var btnCancel = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        contentStack.Children.Add(btnCancel);
        
        // Wire up buttons
        btnMapToExisting.Clicked += async (s, e) =>
        {
            var selectedCategory = categoryPicker.Items[categoryPicker.SelectedIndex];
            // Save channel mapping
            var mappings = GetChannelMappings();
            mappings[channelName] = selectedCategory;
            SaveChannelMappings(mappings);
            
            await Navigation.PopModalAsync(false);
            
            // Ask whether to use mapping or choose different category for this video
            var useMapping = await AskUseChannelMappingAsync(channelName, selectedCategory);
            tcs.TrySetResult(useMapping);
        };
        
        btnMapToNew.Clicked += async (s, e) =>
        {
            var newCategory = newCategoryEntry.Text.Trim();
            // Add to categories list
            var cats = GetCategories();
            if (!cats.Contains(newCategory))
            {
                cats.Add(newCategory);
                SaveCategories(cats);
            }
            // Save channel mapping
            var mappings = GetChannelMappings();
            mappings[channelName] = newCategory;
            SaveChannelMappings(mappings);
            
            await Navigation.PopModalAsync(false);
            
            // Ask whether to use mapping or choose different category for this video
            var useMapping = await AskUseChannelMappingAsync(channelName, newCategory);
            tcs.TrySetResult(useMapping);
        };
        
        btnCancel.Clicked += async (s, e) =>
        {
            await Navigation.PopModalAsync(false);
            // Go back to the first categorization dialog
            var category = await ShowNewVideoCategorizeFlowAsync(channelName);
            tcs.TrySetResult(category);
        };
        
        var popup = (new Frame
        {
            CornerRadius = 16,
            Padding = 0,
            HasShadow = true,
            WidthRequest = 380,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new ScrollView { Content = contentStack, MaximumHeightRequest = 500 }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);
        
        var overlayPage = (new ContentPage
        {
            Content = popup
        }).ThemeColor(ContentPage.BackgroundColorProperty, ThemeKey.Overlay);
        
        await Navigation.PushModalAsync(overlayPage, false);
        
        return await tcs.Task;
    }

    /// <summary>
    /// After creating channel mapping, ask whether to use it for this video or choose different category
    /// </summary>
    private async Task<string?> AskUseChannelMappingAsync(string channelName, string mappedCategory)
    {
        var tcs = new TaskCompletionSource<string?>();
        
        var categories = GetCategories().Where(c => c != "Unsorted").OrderBy(c => c).ToList();
        
        var contentStack = (new VerticalStackLayout
        {
            Spacing = 16,
            Padding = 24
        }).ThemeColor(VerticalStackLayout.BackgroundColorProperty, ThemeKey.CardBackground);
        
        // Header
        contentStack.Children.Add((new Label
        {
            Text = "✅ Channel Mapped!",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessButtonBackground, ThemeKey.PageText1));
        
        contentStack.Children.Add((new Label
        {
            Text = $"'{channelName}' → '{mappedCategory}'",
            FontSize = 14,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        
        contentStack.Children.Add((new BoxView
        {
            HeightRequest = 1
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        contentStack.Children.Add((new Label
        {
            Text = "For THIS video, do you want to:",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        // Use the mapping
        var btnUseMapping = (new Button
        {
            Text = $"✓ Use '{mappedCategory}'",
            CornerRadius = 8,
            HeightRequest = 48,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        contentStack.Children.Add(btnUseMapping);
        
        contentStack.Children.Add((new Label
        {
            Text = "— or —",
            FontSize = 12,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3));
        
        // Choose different category
        contentStack.Children.Add((new Label
        {
            Text = "Choose Different Category:",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
        
        var categoryPicker = (new Picker
        {
            Title = "Select category..."
        }).ThemeColor(Picker.TextColorProperty, ThemeKey.InputText).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground);
        foreach (var cat in categories)
        {
            categoryPicker.Items.Add(cat);
        }
        contentStack.Children.Add(categoryPicker);
        
        var btnUseDifferent = (new Button
        {
            Text = "Use Selected Instead",
            CornerRadius = 8,
            HeightRequest = 44,
            IsEnabled = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        categoryPicker.SelectedIndexChanged += (s, e) =>
        {
            btnUseDifferent.IsEnabled = categoryPicker.SelectedIndex >= 0;
        };
        contentStack.Children.Add(btnUseDifferent);
        
        // Wire up buttons
        btnUseMapping.Clicked += async (s, e) =>
        {
            await Navigation.PopModalAsync(false);
            tcs.TrySetResult(mappedCategory);
        };
        
        btnUseDifferent.Clicked += async (s, e) =>
        {
            var selectedCategory = categoryPicker.Items[categoryPicker.SelectedIndex];
            await Navigation.PopModalAsync(false);
            tcs.TrySetResult(selectedCategory);
        };
        
        var popup = (new Frame
        {
            CornerRadius = 16,
            Padding = 0,
            HasShadow = true,
            WidthRequest = 360,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new ScrollView { Content = contentStack, MaximumHeightRequest = 500 }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);
        
        var overlayPage = (new ContentPage
        {
            Content = popup
        }).ThemeColor(ContentPage.BackgroundColorProperty, ThemeKey.Overlay);
        
        await Navigation.PushModalAsync(overlayPage, false);
        
        return await tcs.Task;
    }

    private async Task EditVideoAsync(LearningVideo video)
    {
        string title = await DisplayPromptAsync("Edit Video", "Title:", initialValue: video.Title);
        if (string.IsNullOrWhiteSpace(title)) return;

        string creator = await DisplayPromptAsync("Edit Video", "Channel/Creator:", initialValue: video.Creator ?? "");

        video.Title = title.Trim();
        video.Creator = creator?.Trim() ?? "";
        await _learning.UpdateVideoAsync(video);
    }

    private async Task ChangeVideoCreatorAsync(LearningVideo video)
    {
        var allVideos = await _learning.GetVideosAsync(_auth.CurrentUsername);
        var existingCreators = allVideos
            .Select(v => v.Creator ?? "")
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var options = new List<string>(existingCreators) { "New creator..." };

        var pick = await DisplayActionSheet(
            $"Change creator for {video.Title}",
            "Cancel",
            null,
            options.ToArray());

        if (string.IsNullOrWhiteSpace(pick) || pick == "Cancel") return;

        string newName;
        if (pick == "New creator...")
        {
            var typed = await DisplayPromptAsync(
                "New creator",
                "Enter the creator's channel name:",
                initialValue: video.Creator ?? "");
            if (string.IsNullOrWhiteSpace(typed)) return;
            newName = typed.Trim();
        }
        else
        {
            newName = pick.Trim();
        }

        if (string.Equals(newName, video.Creator, StringComparison.Ordinal))
            return;

        video.Creator = newName;
        await _learning.UpdateVideoAsync(video);
        await RefreshVideosAsync();
    }

    private static string FormatDurationFromSeconds(int totalSeconds)
    {
        if (totalSeconds <= 0) return "";

        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds % 3600) / 60;
        int seconds = totalSeconds % 60;

        return hours > 0
            ? $"{hours}:{minutes:00}:{seconds:00}"
            : $"{minutes}:{seconds:00}";
    }

    private async Task<bool> ShowDuplicateVideoStatusSheetAsync(LearningVideo existing)
    {
        string? choice = await DisplayActionSheet(
            $"Already in your library: {existing.Title}\nCurrent status: {existing.Status}. Change it?",
            "Cancel",
            null,
            "Not Started",
            "In Progress",
            "Pending Watched",
            "Top Picks",
            "Read Summary",
            "Watched");

        string? status = choice switch
        {
            "Not Started" => "NotStarted",
            "In Progress" => "InProgress",
            "Pending Watched" => "PendingWatched",
            "Top Picks" => "TopPicks",
            "Read Summary" => "ReadSummary",
            "Watched" => "Completed",
            _ => null
        };

        if (status == null)
            return false;

        existing.Status = status;
        existing.CompletedAt = status == "Completed" ? DateTime.Now : null;
        await _learning.UpdateVideoAsync(existing);
        return true;
    }

    #region YouTube Helpers

    /// <summary>
    /// Extract video ID from various YouTube URL formats
    /// </summary>
    private string? ExtractYouTubeVideoId(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        try
        {
            url = url.Trim();

            // youtu.be format
            if (url.Contains("youtu.be/"))
            {
                var parts = url.Split("youtu.be/");
                if (parts.Length > 1)
                {
                    var id = parts[1].Split('?')[0].Split('&')[0].Split('/')[0];
                    if (id.Length == 11) return id;
                }
            }

            // youtube.com/watch?v= format
            if (url.Contains("v="))
            {
                var uri = new Uri(url);
                var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                var id = query["v"];
                if (!string.IsNullOrEmpty(id) && id.Length == 11) return id;
            }

            // youtube.com/embed/ format
            if (url.Contains("/embed/"))
            {
                var parts = url.Split("/embed/");
                if (parts.Length > 1)
                {
                    var id = parts[1].Split('?')[0].Split('&')[0].Split('/')[0];
                    if (id.Length == 11) return id;
                }
            }

            // youtube.com/shorts/ format
            if (url.Contains("/shorts/"))
            {
                var parts = url.Split("/shorts/");
                if (parts.Length > 1)
                {
                    var id = parts[1].Split('?')[0].Split('&')[0].Split('/')[0];
                    if (id.Length == 11) return id;
                }
            }

            // If it's just the video ID itself (11 characters)
            if (url.Length == 11 && !url.Contains("/") && !url.Contains("."))
            {
                return url;
            }
        }
        catch
        {
            // Failed to parse
        }

        return null;
    }

    /// <summary>
    /// Fetch video title and channel name from YouTube using oEmbed API (no API key required)
    /// </summary>
    private async Task<(string title, string channelName)> FetchYouTubeVideoInfoAsync(string videoId)
    {
        try
        {
            string videoUrl = $"https://www.youtube.com/watch?v={videoId}";
            string oEmbedUrl = $"https://www.youtube.com/oembed?url={Uri.EscapeDataString(videoUrl)}&format=json";

            System.Diagnostics.Debug.WriteLine($"[YOUTUBE] Fetching: {oEmbedUrl}");

            var response = await _httpClient.GetAsync(oEmbedUrl);
            
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                System.Diagnostics.Debug.WriteLine($"[YOUTUBE] Response: {json}");

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string title = root.TryGetProperty("title", out var titleProp) 
                    ? titleProp.GetString() ?? "Unknown Title" 
                    : "Unknown Title";
                    
                string channelName = root.TryGetProperty("author_name", out var authorProp) 
                    ? authorProp.GetString() ?? "Unknown Channel" 
                    : "Unknown Channel";

                return (title, channelName);
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"[YOUTUBE] Failed: {response.StatusCode}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[YOUTUBE] Error: {ex.Message}");
        }

        return ("Video", "YouTube");
    }

    #endregion

    #region Transcript Helpers

    /// <summary>
    /// Handle transcript workflow: try to fetch, copy prompt, open AI tool
    /// </summary>
    private async Task HandleTranscriptAsync(LearningVideo video)
    {
        if (string.IsNullOrEmpty(video.VideoId))
        {
            await DisplayAlert("Error", "No video ID available for this video.", "OK");
            return;
        }

        // First, ask user what they want to do
        var action = await DisplayActionSheet(
            "📝 Transcript",
            "Cancel",
            null,
            "🔍 Auto-fetch transcript",
            "🌐 Open transcript website",
            "📋 Create summary prompt");

        if (action == null || action == "Cancel") return;

        if (action == "🔍 Auto-fetch transcript")
        {
            await TryFetchTranscriptAsync(video);
        }
        else if (action == "🌐 Open transcript website")
        {
            await OpenTranscriptToolAsync(video);
        }
        else if (action == "📋 Create summary prompt")
        {
            await CreateSummaryPromptAsync(video);
        }
    }

    /// <summary>
    /// Try to fetch transcript using a free API (tactiq)
    /// </summary>
    private async Task TryFetchTranscriptAsync(LearningVideo video)
    {
        try
        {
            // Show loading
            await DisplayAlert("Fetching...", "Trying to get transcript. This may take a moment...", "OK");

            // Try using a transcript API
            string transcriptUrl = $"https://tactiq-apps-prod.tactiq.io/transcript?videoId={video.VideoId}";
            
            var response = await _httpClient.GetAsync(transcriptUrl);
            
            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("captions", out var captions) && captions.GetArrayLength() > 0)
                {
                    // Extract transcript text
                    var transcriptBuilder = new System.Text.StringBuilder();
                    foreach (var caption in captions.EnumerateArray())
                    {
                        if (caption.TryGetProperty("text", out var textProp))
                        {
                            transcriptBuilder.AppendLine(textProp.GetString());
                        }
                    }

                    string transcript = transcriptBuilder.ToString().Trim();
                    
                    if (!string.IsNullOrEmpty(transcript))
                    {
                        // Create and copy the summary prompt
                        string prompt = $"Summarize this YouTube video transcript:\n\nVideo: {video.Title}\nChannel: {video.Creator}\n\n---TRANSCRIPT---\n{transcript}\n---END TRANSCRIPT---\n\nPlease provide:\n1. A brief summary (2-3 sentences)\n2. Key points (bullet list)\n3. Main takeaways";

                        await Clipboard.SetTextAsync(prompt);
                        
                        bool openAI = await DisplayAlert(
                            "✅ Transcript Copied!",
                            $"Summary prompt copied to clipboard!\n\nTranscript length: {transcript.Length} characters\n\nOpen an AI assistant to paste?",
                            "Open AI Tool",
                            "Done");

                        if (openAI)
                        {
                            await OpenAIToolAsync();
                        }
                        return;
                    }
                }
            }

            // If we get here, automatic fetch failed
            bool openTool = await DisplayAlert(
                "❌ Transcript Not Available",
                "Could not fetch transcript automatically. The video may not have captions enabled.\n\nWould you like to open a transcript tool website instead?",
                "Open Tool",
                "Cancel");

            if (openTool)
            {
                await OpenTranscriptToolAsync(video);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TRANSCRIPT] Error: {ex.Message}");
            
            bool openTool = await DisplayAlert(
                "❌ Error",
                $"Failed to fetch transcript: {ex.Message}\n\nWould you like to open a transcript tool website instead?",
                "Open Tool",
                "Cancel");

            if (openTool)
            {
                await OpenTranscriptToolAsync(video);
            }
        }
    }

    /// <summary>
    /// Open a transcript tool website
    /// </summary>
    private async Task OpenTranscriptToolAsync(LearningVideo video)
    {
        // Get configured transcript services
        var services = GetTranscriptServices();
        
        if (services.Count == 0)
        {
            await DisplayAlert("No Services", "No transcript services configured. Add one in settings.", "OK");
            return;
        }

        var options = services.Select(s => $"📄 {s.Name}").ToList();
        options.Add("⚙️ Manage Services");

        var tool = await DisplayActionSheet(
            "Choose Transcript Tool",
            "Cancel",
            null,
            options.ToArray());

        if (tool == null || tool == "Cancel") return;

        if (tool == "⚙️ Manage Services")
        {
            await ManageTranscriptServicesAsync();
            return;
        }

        // Find selected service
        string selectedName = tool.Replace("📄 ", "");
        var service = services.FirstOrDefault(s => s.Name == selectedName);
        
        if (service == null) return;

        string videoUrl = $"https://www.youtube.com/watch?v={video.VideoId}";
        
        // Copy video URL to clipboard for easy pasting
        await Clipboard.SetTextAsync(videoUrl);
        
        try
        {
            await Launcher.OpenAsync(new Uri(service.Url));
            
            // Ask if they want to create summary prompt after getting transcript
            bool createPrompt = await DisplayAlert(
                "Link Copied!",
                "Video URL copied to clipboard. Paste it on the website.\n\nAfter copying the transcript, create a summary prompt?",
                "Create Prompt",
                "Done");

            if (createPrompt)
            {
                await CreateSummaryPromptAsync(video);
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Could not open browser: {ex.Message}", "OK");
        }
    }

    /// <summary>
    /// Get list of transcript services from preferences
    /// </summary>
    private List<TranscriptService> GetTranscriptServices()
    {
        string json = DeviceLocalTextStore.Get("TranscriptServices");
        
        if (string.IsNullOrEmpty(json))
        {
            // Default service
            var defaults = new List<TranscriptService>
            {
                new TranscriptService { Name = "Downsub", Url = "https://downsub.com/" }
            };
            SaveTranscriptServices(defaults);
            return defaults;
        }

        try
        {
            return JsonSerializer.Deserialize<List<TranscriptService>>(json) ?? new List<TranscriptService>();
        }
        catch
        {
            return new List<TranscriptService>();
        }
    }

    /// <summary>
    /// Save transcript services to preferences
    /// </summary>
    private void SaveTranscriptServices(List<TranscriptService> services)
    {
        string json = JsonSerializer.Serialize(services);
        DeviceLocalTextStore.Set("TranscriptServices", json);
    }

    /// <summary>
    /// Manage transcript services (add/remove)
    /// </summary>
    private async Task ManageTranscriptServicesAsync()
    {
        var services = GetTranscriptServices();
        
        var options = new List<string>();
        foreach (var service in services)
        {
            options.Add($"❌ Remove: {service.Name}");
        }
        options.Add("➕ Add New Service");

        var result = await DisplayActionSheet("Manage Transcript Services", "Done", null, options.ToArray());

        if (result == null || result == "Done") return;

        if (result == "➕ Add New Service")
        {
            string name = await DisplayPromptAsync("Add Service", "Service name:", placeholder: "e.g., Tactiq");
            if (string.IsNullOrWhiteSpace(name)) return;

            string url = await DisplayPromptAsync("Add Service", "Service URL:", placeholder: "https://...", initialValue: "https://");
            if (string.IsNullOrWhiteSpace(url)) return;

            services.Add(new TranscriptService { Name = name.Trim(), Url = url.Trim() });
            SaveTranscriptServices(services);
            
            await DisplayAlert("Added", $"'{name}' has been added.", "OK");
        }
        else if (result.StartsWith("❌ Remove:"))
        {
            string nameToRemove = result.Replace("❌ Remove: ", "");
            services.RemoveAll(s => s.Name == nameToRemove);
            SaveTranscriptServices(services);
            
            await DisplayAlert("Removed", $"'{nameToRemove}' has been removed.", "OK");
        }

        // Show menu again
        await ManageTranscriptServicesAsync();
    }

    /// <summary>
    /// Simple class for transcript service
    /// </summary>
    private class TranscriptService
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
    }

    /// <summary>
    /// Create a summary prompt for pasting into AI tools
    /// </summary>
    private async Task CreateSummaryPromptAsync(LearningVideo video)
    {
        // Get transcript from clipboard or prompt user to paste it
        string? clipboardContent = await Clipboard.GetTextAsync();
        
        bool useClipboard = false;
        if (!string.IsNullOrEmpty(clipboardContent) && clipboardContent.Length > 100)
        {
            useClipboard = await DisplayAlert(
                "Use Clipboard?",
                $"Found {clipboardContent.Length} characters in clipboard. Use this as the transcript?",
                "Yes, Use It",
                "No, I'll Paste Later");
        }

        string prompt;
        if (useClipboard && !string.IsNullOrEmpty(clipboardContent))
        {
            prompt = $"Summarize this YouTube video transcript:\n\nVideo: {video.Title}\nChannel: {video.Creator}\n\n---TRANSCRIPT---\n{clipboardContent}\n---END TRANSCRIPT---\n\nPlease provide:\n1. A brief summary (2-3 sentences)\n2. Key points (bullet list)\n3. Main takeaways";
        }
        else
        {
            prompt = $"Summarize this YouTube video transcript:\n\nVideo: {video.Title}\nChannel: {video.Creator}\n\n---TRANSCRIPT---\n[PASTE YOUR TRANSCRIPT HERE]\n---END TRANSCRIPT---\n\nPlease provide:\n1. A brief summary (2-3 sentences)\n2. Key points (bullet list)\n3. Main takeaways";
        }

        await Clipboard.SetTextAsync(prompt);

        bool openAI = await DisplayAlert(
            "📋 Prompt Copied!",
            "Summary prompt has been copied to clipboard.\n\nOpen an AI assistant to paste?",
            "Open AI Tool",
            "Done");

        if (openAI)
        {
            await OpenAIToolAsync();
        }
    }

    /// <summary>
    /// Open an AI tool for summarization
    /// </summary>
    private async Task OpenAIToolAsync()
    {
        var tool = await DisplayActionSheet(
            "Choose AI Tool",
            "Cancel",
            null,
            "🤖 Claude (claude.ai)",
            "🤖 ChatGPT (chat.openai.com)",
            "🤖 Gemini (gemini.google.com)",
            "🤖 Perplexity (perplexity.ai)");

        if (tool == null || tool == "Cancel") return;

        string toolUrl = tool switch
        {
            "🤖 Claude (claude.ai)" => "https://claude.ai",
            "🤖 ChatGPT (chat.openai.com)" => "https://chat.openai.com",
            "🤖 Gemini (gemini.google.com)" => "https://gemini.google.com",
            "🤖 Perplexity (perplexity.ai)" => "https://perplexity.ai",
            _ => ""
        };

        if (!string.IsNullOrEmpty(toolUrl))
        {
            try
            {
                await Launcher.OpenAsync(new Uri(toolUrl));
            }
            catch (Exception ex)
            {
                await DisplayAlert("Error", $"Could not open browser: {ex.Message}", "OK");
            }
        }
    }

    #endregion

    #region Category Management

    /// <summary>
    /// Change category for a video
    /// </summary>
    private async Task ChangeCategoryAsync(LearningVideo video)
    {
        var categories = GetCategories()
            .OrderBy(c => c == "Unsorted" ? "ZZZ" : c) // Unsorted at end
            .ToList();
        
        var options = new List<string>();
        foreach (var cat in categories)
        {
            string prefix = (video.Category ?? "Unsorted") == cat ? "✓ " : "";
            options.Add($"{prefix}{cat}");
        }
        options.Add("➕ New Category");

        var result = await DisplayActionSheet("Select Category", "Cancel", null, options.ToArray());

        if (result == null || result == "Cancel") return;

        if (result == "➕ New Category")
        {
            string newCat = await DisplayPromptAsync("New Category", "Enter category name:");
            if (string.IsNullOrWhiteSpace(newCat)) return;

            newCat = newCat.Trim();
            AddCategory(newCat);
            video.Category = newCat;
        }
        else
        {
            video.Category = result.Replace("✓ ", "");
        }

        await _learning.UpdateVideoAsync(video);
        await RefreshVideosAsync();
    }

    /// <summary>
    /// Get list of categories from preferences
    /// </summary>
    private List<string> GetCategories()
    {
        string json = DeviceLocalTextStore.Get("VideoCategories");
        
        if (string.IsNullOrEmpty(json))
        {
            var defaults = new List<string> { "Unsorted" };
            SaveCategories(defaults);
            return defaults;
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string> { "Unsorted" };
        }
        catch
        {
            return new List<string> { "Unsorted" };
        }
    }

    /// <summary>
    /// Save categories to preferences
    /// </summary>
    private void SaveCategories(List<string> categories)
    {
        string json = JsonSerializer.Serialize(categories);
        DeviceLocalTextStore.Set("VideoCategories", json);
    }

    /// <summary>
    /// Add a new category
    /// </summary>
    private void AddCategory(string category)
    {
        var categories = GetCategories();
        if (!categories.Contains(category))
        {
            categories.Add(category);
            SaveCategories(categories);
        }
    }

    /// <summary>
    /// Manage categories (add/remove)
    /// </summary>
    private async void OnManageCategoriesClicked(object sender, EventArgs e)
    {
        var categories = GetCategories();
        
        var options = new List<string>();
        foreach (var cat in categories)
        {
            if (cat != "Unsorted") // Can't remove Unsorted
                options.Add($"❌ Remove: {cat}");
        }
        options.Add("➕ Add New Category");

        var result = await DisplayActionSheet("Manage Categories", "Done", null, options.ToArray());

        if (result == null || result == "Done") return;

        if (result == "➕ Add New Category")
        {
            string name = await DisplayPromptAsync("Add Category", "Category name:");
            if (!string.IsNullOrWhiteSpace(name))
            {
                AddCategory(name.Trim());
                await DisplayAlert("Added", $"'{name}' has been added.", "OK");
            }
        }
        else if (result.StartsWith("❌ Remove:"))
        {
            string catToRemove = result.Replace("❌ Remove: ", "");
            
            // Move videos in this category to Unsorted
            var videos = await _learning.GetVideosAsync(_auth.CurrentUsername);
            foreach (var video in videos.Where(v => v.Category == catToRemove))
            {
                video.Category = "Unsorted";
                await _learning.UpdateVideoAsync(video);
            }
            
            categories.Remove(catToRemove);
            SaveCategories(categories);
            
            await DisplayAlert("Removed", $"'{catToRemove}' removed. Videos moved to Unsorted.", "OK");
            await RefreshVideosAsync();
        }

        // Show menu again
        OnManageCategoriesClicked(sender, e);
    }

    /// <summary>
    /// Video settings menu
    /// </summary>
    private async void OnVideoSettingsClicked(object sender, EventArgs e)
    {
        var focus = GetVideoFocusSettings();
        string focusOption = focus.IsActive 
            ? $"🎯 Focus Mode: {focus.Category} ({focus.CompletedInCategory}/{focus.GoalCount})"
            : "🎯 Set Focus Mode";
        
        string creatorLimitOption = $"👤 Creator Monthly Limit: {focus.CreatorMonthlyLimit}";
        string creatorThreeMonthLimitOption = $"👤 Creator 3-Month Limit: {focus.CreatorThreeMonthLimit}";
        string creatorSixMonthLimitOption = $"👤 Creator 6-Month Limit: {focus.CreatorSixMonthLimit}";
        string creatorYearlyLimitOption = $"👤 Creator 1-Year Limit: {focus.CreatorYearlyLimit}";
        
        var result = await DisplayActionSheet(
            "⚙️ Video Settings",
            "Done",
            null,
            focusOption,
            "📊 Creator Rotation Stats",
            creatorLimitOption,
            creatorThreeMonthLimitOption,
            creatorSixMonthLimitOption,
            creatorYearlyLimitOption,
            "📁 Manage Categories",
            "🔗 Channel → Category Mappings",
            "🔄 Reset Filters");

        if (result == null || result == "Done") return;

        if (result == focusOption)
        {
            await SetupVideoFocusAsync();
        }
        else if (result == "📊 Creator Rotation Stats")
        {
            await ShowCreatorMonthlyStatsAsync();
        }
        else if (result == creatorLimitOption)
        {
            await SetCreatorLimitAsync(
                "Creator Monthly Limit",
                "Max videos to watch per creator per calendar month:",
                focus.CreatorMonthlyLimit,
                (settings, limit) => { settings.CreatorMonthlyLimit = limit; return settings; },
                "month");
        }
        else if (result == creatorThreeMonthLimitOption)
        {
            await SetCreatorLimitAsync(
                "Creator 3-Month Limit",
                "Max videos to watch per creator over the last 90 days:",
                focus.CreatorThreeMonthLimit,
                (settings, limit) => { settings.CreatorThreeMonthLimit = limit; return settings; },
                "3 months");
        }
        else if (result == creatorSixMonthLimitOption)
        {
            await SetCreatorLimitAsync(
                "Creator 6-Month Limit",
                "Max videos to watch per creator over the last 180 days:",
                focus.CreatorSixMonthLimit,
                (settings, limit) => { settings.CreatorSixMonthLimit = limit; return settings; },
                "6 months");
        }
        else if (result == creatorYearlyLimitOption)
        {
            await SetCreatorLimitAsync(
                "Creator 1-Year Limit",
                "Max videos to watch per creator over the last 365 days:",
                focus.CreatorYearlyLimit,
                (settings, limit) => { settings.CreatorYearlyLimit = limit; return settings; },
                "year");
        }
        else if (result == "📁 Manage Categories")
        {
            await ManageCategoriesAsync();
        }
        else if (result == "🔗 Channel → Category Mappings")
        {
            await ManageChannelMappingsAsync();
        }
        else if (result == "🔄 Reset Filters")
        {
            _selectedCategory = "All";
            _selectedChannel = "All";
            _selectedStatus = "All";
            _statusPicker.SelectedIndex = 0;
            await RefreshVideosAsync();
        }
    }

    private async void OnSetFilterDefaultsClicked(object? sender, EventArgs e)
    {
        try
        {
            await SecureStorage.SetAsync(GetDefaultCategoryKey(), _selectedCategory ?? "All");
            await SecureStorage.SetAsync(GetDefaultStatusKey(), _selectedStatus ?? "All");
            await DisplayAlert(
                "Defaults saved",
                $"Category = {_selectedCategory}, Status = {_selectedStatus} will be the defaults on first open of a fresh session.",
                "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Could not save defaults", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Manage categories
    /// </summary>
    private async Task ManageCategoriesAsync()
    {
        var categories = GetCategories();
        
        var options = new List<string>();
        foreach (var cat in categories)
        {
            if (cat != "Unsorted")
                options.Add($"❌ Remove: {cat}");
        }
        options.Add("➕ Add New Category");

        var result = await DisplayActionSheet("Manage Categories", "Done", null, options.ToArray());

        if (result == null || result == "Done") return;

        if (result == "➕ Add New Category")
        {
            string name = await DisplayPromptAsync("Add Category", "Category name:");
            if (!string.IsNullOrWhiteSpace(name))
            {
                AddCategory(name.Trim());
                await DisplayAlert("Added", $"'{name}' has been added.", "OK");
            }
        }
        else if (result.StartsWith("❌ Remove:"))
        {
            string catToRemove = result.Replace("❌ Remove: ", "");
            
            var videos = await _learning.GetVideosAsync(_auth.CurrentUsername);
            foreach (var video in videos.Where(v => v.Category == catToRemove))
            {
                video.Category = "Unsorted";
                await _learning.UpdateVideoAsync(video);
            }
            
            categories.Remove(catToRemove);
            SaveCategories(categories);
            
            await DisplayAlert("Removed", $"'{catToRemove}' removed. Videos moved to Unsorted.", "OK");
            await RefreshVideosAsync();
        }

        await ManageCategoriesAsync();
    }

    /// <summary>
    /// Manage channel to category mappings
    /// </summary>
    private async Task ManageChannelMappingsAsync()
    {
        var mappings = GetChannelMappings();
        var categories = GetCategories()
            .OrderBy(c => c == "Unsorted" ? "ZZZ" : c)
            .ToList();
        
        var options = new List<string>();
        options.Add("➕ Add Channel Mapping");
        
        foreach (var mapping in mappings.OrderBy(m => m.Key))
        {
            options.Add($"❌ {mapping.Key} → {mapping.Value}");
        }

        var result = await DisplayActionSheet("Channel → Category Mappings", "Done", null, options.ToArray());

        if (result == null || result == "Done") return;

        if (result == "➕ Add Channel Mapping")
        {
            // Get list of channels from existing videos
            var videos = await _learning.GetVideosAsync(_auth.CurrentUsername);
            var channels = videos
                .Select(v => v.Creator)
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct()
                .OrderBy(c => c)
                .ToList();

            if (channels.Count == 0)
            {
                await DisplayAlert("No Channels", "Add some videos first to see available channels.", "OK");
                return;
            }

            // Select channel
            var channelOptions = channels.Select(c => c!).ToArray();
            var selectedChannel = await DisplayActionSheet("Select Channel", "Cancel", null, channelOptions);
            
            if (selectedChannel == null || selectedChannel == "Cancel") return;

            // Select category (already sorted alphabetically)
            var categoryOptions = categories.ToArray();
            var selectedCategory = await DisplayActionSheet($"Category for '{selectedChannel}'", "Cancel", null, categoryOptions);
            
            if (selectedCategory == null || selectedCategory == "Cancel") return;

            // Save mapping
            mappings[selectedChannel] = selectedCategory;
            SaveChannelMappings(mappings);
            
            // Ask to apply to existing videos
            bool applyExisting = await DisplayAlert(
                "Apply to Existing?",
                $"Move all existing videos from '{selectedChannel}' to '{selectedCategory}'?",
                "Yes",
                "No");

            if (applyExisting)
            {
                foreach (var video in videos.Where(v => v.Creator == selectedChannel))
                {
                    video.Category = selectedCategory;
                    await _learning.UpdateVideoAsync(video);
                }
                await RefreshVideosAsync();
            }

            await DisplayAlert("Saved", $"'{selectedChannel}' will be auto-categorized as '{selectedCategory}'", "OK");
        }
        else if (result.StartsWith("❌"))
        {
            // Remove mapping
            var parts = result.Substring(2).Split(" → ");
            if (parts.Length == 2)
            {
                mappings.Remove(parts[0].Trim());
                SaveChannelMappings(mappings);
                await DisplayAlert("Removed", "Channel mapping removed.", "OK");
            }
        }

        await ManageChannelMappingsAsync();
    }

    /// <summary>
    /// Get channel to category mappings
    /// </summary>
    private Dictionary<string, string> GetChannelMappings()
    {
        string json = DeviceLocalTextStore.Get("ChannelCategoryMappings");
        
        if (string.IsNullOrEmpty(json))
            return new Dictionary<string, string>();

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    /// <summary>
    /// Save channel to category mappings
    /// </summary>
    private void SaveChannelMappings(Dictionary<string, string> mappings)
    {
        string json = JsonSerializer.Serialize(mappings);
        DeviceLocalTextStore.Set("ChannelCategoryMappings", json);
    }

    /// <summary>
    /// Get category for a channel based on mappings
    /// </summary>
    private string GetCategoryForChannel(string? channel)
    {
        if (string.IsNullOrEmpty(channel))
            return "Unsorted";

        var mappings = GetChannelMappings();
        return mappings.TryGetValue(channel, out var category) ? category : "Unsorted";
    }

    /// <summary>
    /// Show creator monthly stats - how many videos watched per creator this month in focus category
    /// </summary>
    private async Task ShowCreatorMonthlyStatsAsync()
    {
        var focus = GetVideoFocusSettings();
        
        if (!focus.IsActive)
        {
            await DisplayAlert("No Focus Category", "Enable focus mode first to see creator counts.", "OK");
            return;
        }
        
        var videos = await _learning.GetVideosAsync(_auth.CurrentUsername);
        
        // Count completed videos per creator in focus category across all rotation windows.
        var focusVideos = videos
            .Where(v => v.Status == "Completed" &&
                       v.CompletedAt.HasValue &&
                       (v.Category ?? "Unsorted") == focus.Category)
            .ToList();

        var creatorCounts = focusVideos
            .GroupBy(v => v.Creator ?? "Unknown")
            .Select(g => new { Creator = g.Key, Status = CalculateCreatorLimitStatus(focusVideos, g.Key, focus.Category, focus) })
            .OrderByDescending(x => x.Status.YearlyCount)
            .ThenBy(x => x.Creator)
            .ToList();
        
        if (creatorCounts.Count == 0)
        {
            await DisplayAlert("Creator Counts", "No videos completed in focus category.", "OK");
            return;
        }
        
        // Build display with limit indicators
        var tcs = new TaskCompletionSource<bool>();
        
        var contentStack = new VerticalStackLayout { Spacing = 8, Padding = 16 };
        
        contentStack.Children.Add((new Label
        {
            Text = "Creator Counts (Focus Category)",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        
        contentStack.Children.Add((new Label
        {
            Text = $"Focus: {focus.Category} - Limits: {focus.CreatorMonthlyLimit}/{focus.CreatorThreeMonthLimit}/{focus.CreatorSixMonthLimit}/{focus.CreatorYearlyLimit}",
            FontSize = 12,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        
        contentStack.Children.Add((new BoxView { HeightRequest = 1 }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
        
        var scroll = new ScrollView { HeightRequest = 400 };
        var statsStack = new VerticalStackLayout { Spacing = 6 };
        
        foreach (var item in creatorCounts)
        {
            bool atLimit = item.Status.IsLocked;
            bool nearLimit = !atLimit &&
                (item.Status.MonthlyCount >= Math.Ceiling(focus.CreatorMonthlyLimit * 0.8) ||
                 item.Status.ThreeMonthCount >= Math.Ceiling(focus.CreatorThreeMonthLimit * 0.8) ||
                 item.Status.SixMonthCount >= Math.Ceiling(focus.CreatorSixMonthLimit * 0.8) ||
                 item.Status.YearlyCount >= Math.Ceiling(focus.CreatorYearlyLimit * 0.8));
            var rowColor = atLimit
                ? ThemeKey.ErrorText
                : nearLimit
                    ? ThemeKey.WarningText
                    : ThemeKey.CardText1;
            
            var row = new HorizontalStackLayout { Spacing = 8 };
            
            row.Children.Add(new Label
            {
                Text = atLimit ? "🔒" : nearLimit ? "🟡" : "🟢",
                FontSize = 14,
                VerticalOptions = LayoutOptions.Center
            });
            
            row.Children.Add((new Label
            {
                Text = $"{item.Creator}:",
                FontSize = 14,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, rowColor));
            
            row.Children.Add((new Label
            {
                Text = $"M {item.Status.MonthlyCount}/{focus.CreatorMonthlyLimit} | 3M {item.Status.ThreeMonthCount}/{focus.CreatorThreeMonthLimit} | 6M {item.Status.SixMonthCount}/{focus.CreatorSixMonthLimit} | 1Y {item.Status.YearlyCount}/{focus.CreatorYearlyLimit}",
                FontSize = 12,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, rowColor));
            
            if (atLimit)
            {
                row.Children.Add((new Label
                {
                    Text = "LOCKED",
                    FontSize = 10,
                    FontAttributes = FontAttributes.Bold,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText3));
            }
            
            statsStack.Children.Add(row);
        }
        
        scroll.Content = statsStack;
        contentStack.Children.Add(scroll);
        
        var closeBtn = (new Button
        {
            Text = "Close",
            CornerRadius = 8,
            Margin = new Thickness(0, 12, 0, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        closeBtn.Clicked += (s, e) => tcs.TrySetResult(true);
        contentStack.Children.Add(closeBtn);
        
        var overlayPage = (new ContentPage
        {
            Title = "Creator Counts",
            Content = contentStack
        }).ThemeColor(ContentPage.BackgroundColorProperty, ThemeKey.CardBackground);
        
        await Navigation.PushModalAsync(overlayPage, false);
        await tcs.Task;
        await Navigation.PopModalAsync(false);
    }

    /// <summary>
    /// Set one of the creator rotation limits.
    /// </summary>
    private async Task SetCreatorLimitAsync(
        string title,
        string message,
        int currentValue,
        Func<FocusSettings, int, FocusSettings> applyLimit,
        string savedWindowLabel)
    {
        string? result = await DisplayPromptAsync(
            title,
            message,
            initialValue: currentValue.ToString(),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrEmpty(result)) return;

        if (int.TryParse(result, out int limit) && limit > 0)
        {
            var focus = applyLimit(GetVideoFocusSettings(), limit);
            SaveVideoFocusSettings(focus);
            await DisplayAlert("Saved", $"Creator limit set to {limit} videos per {savedWindowLabel}.", "OK");
        }
        else
        {
            await DisplayAlert("Invalid", "Enter a positive number.", "OK");
        }
    }

    /// <summary>
    /// Get watch count for a creator this month within a specific category.
    /// </summary>
    private async Task<int> GetCreatorMonthlyWatchCountAsync(string? creator, string? category = null)
    {
        var status = await GetCreatorLimitStatusAsync(creator, category);
        return status.MonthlyCount;
    }

    /// <summary>
    /// Check if creator has reached any active creator rotation limit in focus category.
    /// </summary>
    private async Task<bool> CheckCreatorLimitAsync(string? creator, string? category = null)
    {
        var status = await GetCreatorLimitStatusAsync(creator, category);
        return status.IsLocked;
    }

    private async Task<bool> EnsureCanSetVideoPendingAsync(LearningVideo video)
    {
        return await EnsureCanSetVideoPendingAsync(video.Creator, video.Category ?? "Unsorted");
    }

    private async Task<bool> EnsureCanSetVideoPendingAsync(string? creator, string? category, bool fallbackToWatchOnAdd = false)
    {
        var focus = GetVideoFocusSettings();
        var normalizedCategory = category ?? "Unsorted";

        if (!focus.IsActive || normalizedCategory != focus.Category)
            return true;

        var limitStatus = await GetCreatorLimitStatusAsync(creator, focus.Category);
        if (!limitStatus.IsLocked)
            return true;
        string fallbackMessage = fallbackToWatchOnAdd
            ? "\n\nThe video will be added to To Watch instead."
            : "";

        await DisplayAlert(
            "Channel Locked",
            $"This channel has reached its {limitStatus.LockedWindow} watch limit and is locked. You cannot set its videos to pending.{fallbackMessage}\n\n" +
            $"Channel: {creator ?? "Unknown"}\n" +
            $"{GetCreatorLimitSummary(limitStatus, focus)}",
            "OK");
        return false;
    }
    
    /// <summary>
    /// Get set of locked creators (at any creator rotation limit) for the focus category
    /// </summary>
    private async Task<HashSet<string>> GetLockedCreatorsAsync()
    {
        var focus = GetVideoFocusSettings();
        if (!focus.IsActive) return new HashSet<string>();
        
        var videos = await _learning.GetVideosAsync(_auth.CurrentUsername);
        var lockedCreators = videos
            .Where(v => v.Status == "Completed" &&
                       v.CompletedAt.HasValue &&
                       (v.Category ?? "Unsorted") == focus.Category)
            .GroupBy(v => v.Creator ?? "Unknown")
            .Where(g => CalculateCreatorLimitStatus(g, g.Key, focus.Category, focus).IsLocked)
            .Select(g => g.Key)
            .ToHashSet();
        
        return lockedCreators;
    }

    private async Task<CreatorLimitStatus> GetCreatorLimitStatusAsync(string? creator, string? category = null)
    {
        var focus = GetVideoFocusSettings();
        var videos = await _learning.GetVideosAsync(_auth.CurrentUsername);
        return CalculateCreatorLimitStatus(videos, creator, category, focus);
    }

    private CreatorLimitStatus CalculateCreatorLimitStatus(
        IEnumerable<LearningVideo> videos,
        string? creator,
        string? category,
        FocusSettings focus)
    {
        var status = new CreatorLimitStatus();
        if (string.IsNullOrEmpty(creator))
            return status;

        var normalizedCategory = category ?? "Unsorted";
        var now = DateTime.Now;

        // Monthly: first of current month (already calendar-based)
        var monthStart = new DateTime(now.Year, now.Month, 1);

        // 3-month: first of the current quarter (Jan/Apr/Jul/Oct 1st)
        int quarterMonth = ((now.Month - 1) / 3) * 3 + 1;
        var threeMonthStart = new DateTime(now.Year, quarterMonth, 1);

        // 6-month: Jan 1st or Jul 1st of current year
        int halfMonth = now.Month <= 6 ? 1 : 7;
        var sixMonthStart = new DateTime(now.Year, halfMonth, 1);

        // Yearly: Jan 1st of current year
        var yearlyStart = new DateTime(now.Year, 1, 1);

        foreach (var video in videos)
        {
            if (video.Status != "Completed" ||
                !video.CompletedAt.HasValue ||
                (video.Creator ?? "Unknown") != creator ||
                (!string.IsNullOrEmpty(category) && (video.Category ?? "Unsorted") != normalizedCategory))
            {
                continue;
            }

            var completedAt = video.CompletedAt.Value;
            if (completedAt >= monthStart)
                status.MonthlyCount++;
            if (completedAt.Date >= threeMonthStart)
                status.ThreeMonthCount++;
            if (completedAt.Date >= sixMonthStart)
                status.SixMonthCount++;
            if (completedAt.Date >= yearlyStart)
                status.YearlyCount++;
        }

        if (status.MonthlyCount >= focus.CreatorMonthlyLimit)
        {
            status.LockedWindow = "monthly";
            status.LockedCount = status.MonthlyCount;
            status.LockedLimit = focus.CreatorMonthlyLimit;
        }
        else if (status.ThreeMonthCount >= focus.CreatorThreeMonthLimit)
        {
            status.LockedWindow = "3-month";
            status.LockedCount = status.ThreeMonthCount;
            status.LockedLimit = focus.CreatorThreeMonthLimit;
        }
        else if (status.SixMonthCount >= focus.CreatorSixMonthLimit)
        {
            status.LockedWindow = "6-month";
            status.LockedCount = status.SixMonthCount;
            status.LockedLimit = focus.CreatorSixMonthLimit;
        }
        else if (status.YearlyCount >= focus.CreatorYearlyLimit)
        {
            status.LockedWindow = "1-year";
            status.LockedCount = status.YearlyCount;
            status.LockedLimit = focus.CreatorYearlyLimit;
        }

        return status;
    }

    private static string GetCreatorLimitSummary(CreatorLimitStatus status, FocusSettings focus)
    {
        return
            $"Monthly: {status.MonthlyCount}/{focus.CreatorMonthlyLimit}\n" +
            $"3-month: {status.ThreeMonthCount}/{focus.CreatorThreeMonthLimit}\n" +
            $"6-month: {status.SixMonthCount}/{focus.CreatorSixMonthLimit}\n" +
            $"1-year: {status.YearlyCount}/{focus.CreatorYearlyLimit}";
    }

    #endregion

    #region Import Links

    /// <summary>
    /// Import videos by extracting YouTube links from any text
    /// </summary>
    private async void OnImportLinksClicked(object sender, EventArgs e)
    {
        // Create custom popup with multi-line Editor
        var tcs = new TaskCompletionSource<string?>();
        
        var editor = (new Editor
        {
            Placeholder = "Paste text with YouTube URLs...",
            HeightRequest = 200,
            FontSize = 12
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground);
        
        // Remove line breaks as user types/pastes
        editor.TextChanged += (s, args) =>
        {
            if (args.NewTextValue != null && (args.NewTextValue.Contains('\n') || args.NewTextValue.Contains('\r')))
            {
                editor.Text = args.NewTextValue.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ");
            }
        };

        var importBtn = (new Button
        {
            Text = "Import",
            CornerRadius = 8,
            WidthRequest = 100
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        
        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8,
            WidthRequest = 100
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        var popup = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            HasShadow = true,
            WidthRequest = 500,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    (new Label
                    {
                        Text = "Import YouTube Links",
                        FontSize = 18,
                        FontAttributes = FontAttributes.Bold
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    (new Label
                    {
                        Text = "Paste any text containing YouTube links:",
                        FontSize = 13
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2),
                    (new Frame
                    {
                        Padding = 2,
                        CornerRadius = 6,
                        HasShadow = false,
                        Content = editor
                    }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator),
                    new HorizontalStackLayout
                    {
                        Spacing = 12,
                        HorizontalOptions = LayoutOptions.End,
                        Children = { cancelBtn, importBtn }
                    }
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        // Create overlay with tap to dismiss background
        var backgroundTap = new TapGestureRecognizer();
        backgroundTap.Tapped += (s, args) => tcs.TrySetResult(null);
        
        var overlay = (new ContentView
        {
            Content = popup
        }).ThemeColor(ContentView.BackgroundColorProperty, ThemeKey.Overlay);
        overlay.GestureRecognizers.Add(backgroundTap);

        // Prevent popup tap from dismissing
        var popupTap = new TapGestureRecognizer();
        popupTap.Tapped += (s, args) => { }; // Do nothing, just consume the tap
        popup.GestureRecognizers.Add(popupTap);

        importBtn.Clicked += (s, args) => tcs.TrySetResult(editor.Text);
        cancelBtn.Clicked += (s, args) => tcs.TrySetResult(null);

        // Show overlay using Navigation
        var overlayPage = (new ContentPage
        {
            Content = popup
        }).ThemeColor(ContentPage.BackgroundColorProperty, ThemeKey.Overlay);

        await Navigation.PushModalAsync(overlayPage, false);
        
        string? input = await tcs.Task;
        
        await Navigation.PopModalAsync(false);

        if (string.IsNullOrWhiteSpace(input)) return;

        await ProcessImportAsync(input);
    }

    /// <summary>
    /// Process the import after getting input
    /// </summary>
    private async Task ProcessImportAsync(string input)
    {

        // Extract all YouTube URLs from the text
        var urlPattern = new Regex(
            @"(https?://)?(www\.)?(youtube\.com/watch\?v=|youtu\.be/|youtube\.com/shorts/)([a-zA-Z0-9_-]{11})",
            RegexOptions.IgnoreCase);

        var matches = urlPattern.Matches(input);
        var videoIds = new HashSet<string>(); // Use HashSet to avoid duplicates
        
        foreach (Match match in matches)
        {
            string videoId = match.Groups[4].Value;
            if (videoId.Length == 11)
            {
                videoIds.Add(videoId);
            }
        }

        if (videoIds.Count == 0)
        {
            await DisplayAlert("No Videos Found", "Could not find any YouTube links in the pasted text.", "OK");
            return;
        }

        bool confirm = await DisplayAlert(
            "Import Videos",
            $"Found {videoIds.Count} YouTube video(s).\n\nImport and categorize them?",
            "Import",
            "Cancel");

        if (!confirm) return;

        // Get existing channels for fallback selection
        var existingVideos = await _learning.GetVideosAsync(_auth.CurrentUsername);
        var existingChannels = existingVideos
            .Select(v => v.Creator)
            .Where(c => !string.IsNullOrEmpty(c) && c != "YouTube" && c != "Unknown Channel")
            .Distinct()
            .OrderBy(c => c)
            .ToList();

        // Show loading
        var loadingLabel = (new Label
        {
            Text = $"⏳ Importing {videoIds.Count} videos...",
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 20)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);
        _videosStack.Children.Add(loadingLabel);

        var duplicateVideos = new List<LearningVideo>();
        var newVideoIds = new List<string>();
        foreach (var videoId in videoIds)
        {
            var existingVideo = await _learning.FindVideoByVideoIdAsync(_auth.CurrentUsername, videoId);
            if (existingVideo != null)
                duplicateVideos.Add(existingVideo);
            else
                newVideoIds.Add(videoId);
        }

        if (newVideoIds.Count == 0)
        {
            _videosStack.Children.Remove(loadingLabel);
            bool reviewOnlyDuplicates = await DisplayAlert(
                "Import complete",
                $"Import complete. Added 0 new videos. Found {duplicateVideos.Count} duplicates already in your library.",
                "Review duplicates",
                "OK");

            if (reviewOnlyDuplicates)
                await ReviewDuplicateVideosAsync(duplicateVideos);

            await RefreshVideosAsync();
            return;
        }

        // Import all new videos
        var importedVideos = new List<LearningVideo>();
        int count = 0;
        int autoMapped = 0;
        
        foreach (var videoId in newVideoIds)
        {
            count++;
            loadingLabel.Text = $"⏳ Fetching video {count}/{newVideoIds.Count}...";
            
            // Fetch video info
            var (title, channelName) = await FetchYouTubeVideoInfoAsync(videoId);
            
            // If fetch failed (generic title or channel), prompt user for info
            bool needsManualInput = 
                string.IsNullOrEmpty(title) || title == "Video" || title == "Unknown Title" ||
                string.IsNullOrEmpty(channelName) || channelName == "YouTube" || channelName == "Unknown Channel";
            
            if (needsManualInput)
            {
                (title, channelName) = await PromptForVideoInfoAsync(title, channelName, existingChannels);
                
                // Add to existing channels if it's a new one
                if (!string.IsNullOrEmpty(channelName) && 
                    channelName != "YouTube" && 
                    !existingChannels.Contains(channelName))
                {
                    existingChannels.Add(channelName);
                    existingChannels = existingChannels.OrderBy(c => c).ToList();
                }
            }
            
            // Check for channel mapping
            string category = GetCategoryForChannel(channelName);
            if (category != "Unsorted") autoMapped++;
            
            var video = new LearningVideo
            {
                Username = _auth.CurrentUsername,
                Title = title,
                Url = $"https://www.youtube.com/watch?v={videoId}",
                VideoId = videoId,
                Creator = channelName,
                Category = category
            };

            var importedVideo = await _learning.AddVideoAsync(video);
            importedVideos.Add(importedVideo);
        }

        _videosStack.Children.Remove(loadingLabel);

        if (duplicateVideos.Count == 0)
        {
            string message = autoMapped > 0
                ? $"Imported {importedVideos.Count} videos!\n({autoMapped} auto-categorized by channel)"
                : $"Successfully imported {importedVideos.Count} videos!";
            await DisplayAlert("Imported", message, "OK");
        }
        else
        {
            bool reviewDuplicates = await DisplayAlert(
                "Import complete",
                $"Import complete. Added {importedVideos.Count} new videos. Found {duplicateVideos.Count} duplicates already in your library.",
                "Review duplicates",
                "OK");

            if (reviewDuplicates)
                await ReviewDuplicateVideosAsync(duplicateVideos);
        }

        await PromptImportedTopPicksAsync(importedVideos);

        // Only ask to categorize if there are unsorted videos
        var unsortedVideos = importedVideos.Where(v => v.Category == "Unsorted").ToList();
        if (unsortedVideos.Count > 0)
        {
            bool categorize = await DisplayAlert(
                "Categorize?",
                $"{unsortedVideos.Count} videos are unsorted. Categorize now?",
                "Yes",
                "Later");

            if (categorize)
            {
                await CategorizeVideosSequentiallyAsync(unsortedVideos);
            }
        }
        
        await RefreshVideosAsync();
    }

    private async Task ReviewDuplicateVideosAsync(List<LearningVideo> duplicateVideos)
    {
        foreach (var duplicate in duplicateVideos)
        {
            await ShowDuplicateVideoStatusSheetAsync(duplicate);
        }

        await DisplayAlert("Done", "Done reviewing duplicates.", "OK");
    }

    private async Task PromptImportedTopPicksAsync(List<LearningVideo> importedVideos)
    {
        if (importedVideos.Count == 0)
        {
            return;
        }

        List<LearningVideo> selectedVideos;
        if (importedVideos.Count == 1)
        {
            var video = importedVideos[0];
            string title = string.IsNullOrWhiteSpace(video.Title) ? "Imported video" : video.Title;
            string? action = await DisplayActionSheet(
                $"{title}\n\nMark as Top Picks?",
                "No",
                null,
                "Yes");

            if (action != "Yes")
            {
                return;
            }

            selectedVideos = new List<LearningVideo> { video };
        }
        else
        {
            selectedVideos = await ShowImportedTopPicksSelectionAsync(importedVideos);
            if (selectedVideos.Count == 0)
            {
                return;
            }
        }

        foreach (var video in selectedVideos)
        {
            video.Status = "TopPicks";
            video.CompletedAt = null;
            await _learning.UpdateVideoAsync(video);
        }
    }

    private async Task<List<LearningVideo>> ShowImportedTopPicksSelectionAsync(List<LearningVideo> importedVideos)
    {
        var tcs = new TaskCompletionSource<List<LearningVideo>?>();
        var selectedByVideo = new Dictionary<LearningVideo, CheckBox>();
        bool isClosing = false;

        var rows = new VerticalStackLayout
        {
            Spacing = 8
        };

        foreach (var video in importedVideos)
        {
            var checkBox = new CheckBox
            {
                IsChecked = false,
                InputTransparent = true,
                VerticalOptions = LayoutOptions.Center
            };

            var titleLabel = (new Label
            {
                Text = $"{(string.IsNullOrWhiteSpace(video.Title) ? "Imported video" : video.Title)}{(string.IsNullOrWhiteSpace(video.Creator) ? "" : $" — {video.Creator}")}",
                FontSize = 14,
                LineBreakMode = LineBreakMode.WordWrap,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);

            var row = (new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = GridLength.Star }
                },
                Padding = new Thickness(8)
            }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.RowAltBackground);

            row.Children.Add(checkBox);
            Grid.SetColumn(titleLabel, 1);
            row.Children.Add(titleLabel);

            row.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() => checkBox.IsChecked = !checkBox.IsChecked)
            });

            selectedByVideo[video] = checkBox;
            rows.Children.Add(row);
        }

        var markButton = (new Button
        {
            Text = "Mark Selected as Top Picks",
            CornerRadius = 8,
            Padding = new Thickness(16, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        var skipButton = (new Button
        {
            Text = "Skip",
            CornerRadius = 8,
            Padding = new Thickness(16, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            HasShadow = true,
            WidthRequest = 560,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    (new Label
                    {
                        Text = "Top Picks from Import?",
                        FontSize = 20,
                        FontAttributes = FontAttributes.Bold
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    (new Label
                    {
                        Text = "Select any videos you want to mark as Top Picks.",
                        FontSize = 13,
                        LineBreakMode = LineBreakMode.WordWrap
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2),
                    new ScrollView
                    {
                        HeightRequest = 420,
                        Content = rows
                    },
                    new HorizontalStackLayout
                    {
                        Spacing = 12,
                        HorizontalOptions = LayoutOptions.End,
                        Children = { skipButton, markButton }
                    }
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        var overlayPage = (new ContentPage
        {
            Content = new Grid
            {
                Padding = 24,
                Children = { card }
            }
        }).ThemeColor(ContentPage.BackgroundColorProperty, ThemeKey.Overlay);

        async Task CloseAsync(List<LearningVideo>? result)
        {
            if (isClosing)
            {
                return;
            }

            isClosing = true;
            await Navigation.PopModalAsync(false);
            tcs.TrySetResult(result);
        }

        markButton.Clicked += async (s, e) =>
        {
            var selected = selectedByVideo
                .Where(pair => pair.Value.IsChecked)
                .Select(pair => pair.Key)
                .ToList();

            await CloseAsync(selected);
        };

        skipButton.Clicked += async (s, e) => await CloseAsync(null);

        await Navigation.PushModalAsync(overlayPage, false);
        return await tcs.Task ?? new List<LearningVideo>();
    }

    /// <summary>
    /// Prompt user to select a channel when auto-fetch fails
    /// </summary>
    private async Task<string> PromptForChannelSelectionAsync(string videoTitle, List<string> existingChannels)
    {
        // Build options list
        var options = new List<string>();
        foreach (var channel in existingChannels)
        {
            options.Add(channel);
        }
        options.Add("➕ Enter New Channel");
        options.Add("⏭️ Skip (leave as YouTube)");
        
        string displayTitle = videoTitle.Length > 50 ? videoTitle.Substring(0, 47) + "..." : videoTitle;
        
        var result = await DisplayActionSheet(
            $"Select Channel for:\n{displayTitle}",
            null,
            null,
            options.ToArray());
        
        if (result == null || result == "⏭️ Skip (leave as YouTube)")
        {
            return "YouTube";
        }
        else if (result == "➕ Enter New Channel")
        {
            string newChannel = await DisplayPromptAsync("New Channel", "Enter channel name:");
            return string.IsNullOrWhiteSpace(newChannel) ? "YouTube" : newChannel.Trim();
        }
        else
        {
            return result;
        }
    }

    /// <summary>
    /// Prompt user for both title and channel when auto-fetch fails
    /// </summary>
    private async Task<(string title, string channel)> PromptForVideoInfoAsync(string defaultTitle, string defaultChannel, List<string> existingChannels)
    {
        string title = defaultTitle;
        string channel = defaultChannel;
        
        // If title is generic, ask user to enter it
        if (string.IsNullOrEmpty(title) || title == "Video" || title == "Unknown Title")
        {
            string? enteredTitle = await DisplayPromptAsync(
                "Video Title",
                "Could not fetch title. Please enter it:",
                placeholder: "Enter video title");
            
            if (!string.IsNullOrWhiteSpace(enteredTitle))
            {
                title = enteredTitle.Trim();
            }
        }
        
        // If channel is generic, ask user to select/enter it
        if (string.IsNullOrEmpty(channel) || channel == "YouTube" || channel == "Unknown Channel")
        {
            channel = await PromptForChannelSelectionAsync(title, existingChannels);
        }
        
        return (title, channel);
    }

    /// <summary>
    /// Categorize imported videos one by one
    /// </summary>
    private async Task CategorizeVideosSequentiallyAsync(List<LearningVideo> videos)
    {
        var categories = GetCategories()
            .OrderBy(c => c == "Unsorted" ? "ZZZ" : c)
            .ToList();
        int current = 0;
        int total = videos.Count;

        foreach (var video in videos)
        {
            current++;
            
            // Build category options
            var options = new List<string>();
            foreach (var cat in categories)
            {
                options.Add(cat);
            }
            options.Add("➕ New Category");
            options.Add("⏭️ Skip");
            options.Add("⏹️ Stop");

            // Use custom modal to show full title
            var tcs = new TaskCompletionSource<string?>();
            
            var contentStack = (new VerticalStackLayout
            { 
                Spacing = 12, 
                Padding = 20
            }).ThemeColor(VerticalStackLayout.BackgroundColorProperty, ThemeKey.CardBackground);
            
            // Progress header
            contentStack.Children.Add((new Label
            {
                Text = $"Categorize Videos ({current}/{total})",
                FontSize = 16,
                FontAttributes = FontAttributes.Bold,
                HorizontalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
            
            // Full video title - wrapped
            contentStack.Children.Add((new Frame
            {
                Padding = 12,
                CornerRadius = 8,
                HasShadow = false,
                Content = (new Label
                {
                    Text = video.Title,
                    FontSize = 14,
                    LineBreakMode = LineBreakMode.WordWrap,
                    MaxLines = 5
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1)
            }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.SecondarySurface).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
            
            // Creator info
            if (!string.IsNullOrEmpty(video.Creator))
            {
                contentStack.Children.Add((new Label
                {
                    Text = $"👤 {video.Creator}",
                    FontSize = 12,
                    HorizontalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
            }
            
            contentStack.Children.Add((new BoxView
            { 
                HeightRequest = 1, 
                Margin = new Thickness(0, 4)
            }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator));
            
            // Category buttons in a scrollable area
            var categoryScroll = new ScrollView { HeightRequest = 250 };
            var categoryStack = new VerticalStackLayout { Spacing = 6 };
            
            foreach (var option in options)
            {
                bool isAction = option.StartsWith("➕") || option.StartsWith("⏭️") || option.StartsWith("⏹️");
                
                var btn = (new Button
                {
                    Text = option,
                    CornerRadius = 8,
                    HeightRequest = 44,
                    FontSize = 14
                }).ThemeColor(Button.BackgroundColorProperty, isAction ? (option.StartsWith("⏹️") ? ThemeKey.ErrorButtonBackground : option.StartsWith("⏭️") ? ThemeKey.DisabledButtonBackground : ThemeKey.SuccessButtonBackground) : ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
                btn.Clicked += (s, e) => tcs.TrySetResult(option);
                categoryStack.Children.Add(btn);
            }
            
            categoryScroll.Content = categoryStack;
            contentStack.Children.Add(categoryScroll);
            
            var popup = (new Frame
            {
                CornerRadius = 16,
                Padding = 0,
                HasShadow = true,
                WidthRequest = 450,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Content = contentStack
            }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

            var overlayPage = (new ContentPage
            {
                Content = popup
            }).ThemeColor(ContentPage.BackgroundColorProperty, ThemeKey.Overlay);

            await Navigation.PushModalAsync(overlayPage, false);
            
            string? result = await tcs.Task;
            
            await Navigation.PopModalAsync(false);

            if (result == "⏹️ Stop")
            {
                break;
            }
            else if (result == "⏭️ Skip" || result == null)
            {
                continue;
            }
            else if (result == "➕ New Category")
            {
                string newCat = await DisplayPromptAsync("New Category", "Enter category name:");
                if (!string.IsNullOrWhiteSpace(newCat))
                {
                    newCat = newCat.Trim();
                    AddCategory(newCat);
                    categories = GetCategories()
                        .OrderBy(c => c == "Unsorted" ? "ZZZ" : c)
                        .ToList();
                    video.Category = newCat;
                    await _learning.UpdateVideoAsync(video);
                }
            }
            else
            {
                video.Category = result;
                await _learning.UpdateVideoAsync(video);
            }
        }
    }

    #endregion

    #region Focus System

    /// <summary>
    /// Get video focus settings
    /// </summary>
    private FocusSettings GetVideoFocusSettings()
    {
        string json = DeviceLocalTextStore.Get("VideoFocusSettings");
        if (string.IsNullOrEmpty(json))
            return new FocusSettings();
        
        try
        {
            return JsonSerializer.Deserialize<FocusSettings>(json) ?? new FocusSettings();
        }
        catch
        {
            return new FocusSettings();
        }
    }

    /// <summary>
    /// Save video focus settings
    /// </summary>
    private void SaveVideoFocusSettings(FocusSettings settings)
    {
        string json = JsonSerializer.Serialize(settings);
        DeviceLocalTextStore.Set("VideoFocusSettings", json);
    }

    /// <summary>
    /// Get book focus settings
    /// </summary>
    private FocusSettings GetBookFocusSettings()
    {
        string json = DeviceLocalTextStore.Get("BookFocusSettings");
        if (string.IsNullOrEmpty(json))
            return new FocusSettings();
        
        try
        {
            return JsonSerializer.Deserialize<FocusSettings>(json) ?? new FocusSettings();
        }
        catch
        {
            return new FocusSettings();
        }
    }

    /// <summary>
    /// Save book focus settings
    /// </summary>
    private void SaveBookFocusSettings(FocusSettings settings)
    {
        string json = JsonSerializer.Serialize(settings);
        DeviceLocalTextStore.Set("BookFocusSettings", json);
    }

    /// <summary>
    /// Update video focus panel display
    /// </summary>
    private void UpdateVideoFocusPanel()
    {
        var focus = GetVideoFocusSettings();
        
        if (!focus.IsActive)
        {
            _videoFocusFrame.IsVisible = false;
            return;
        }
        
        _videoFocusFrame.IsVisible = true;
        
        // Calculate if user can watch non-focus video
        bool canWatchOther = CanWatchNonFocusVideo(focus);
        string statusIcon = canWatchOther ? "✅" : "🔒";
        
        // Update streak
        UpdateFocusStreak(focus, "video");
        
        _videoFocusStatusLabel.Text = 
            $"🎯 Focus: {focus.Category} | " +
            $"📊 {focus.CompletedInCategory}/{focus.GoalCount} | " +
            $"⚖️ {focus.FocusedInWindow}/{focus.FocusedRequired} in {focus.TotalInWindow}/{focus.TotalWindow} {statusIcon} | " +
            $"🔥 {focus.StreakDays} day streak";
    }

    /// <summary>
    /// Update book focus panel display
    /// </summary>
    private void UpdateBookFocusPanel()
    {
        var focus = GetBookFocusSettings();
        
        if (!focus.IsActive)
        {
            _bookFocusFrame.IsVisible = false;
            return;
        }
        
        _bookFocusFrame.IsVisible = true;
        
        bool canReadOther = CanWatchNonFocusVideo(focus);
        string statusIcon = canReadOther ? "✅" : "🔒";
        
        UpdateFocusStreak(focus, "book");
        
        _bookFocusStatusLabel.Text = 
            $"🎯 Focus: {focus.Category} | " +
            $"📊 {focus.CompletedInCategory}/{focus.GoalCount} | " +
            $"⚖️ {focus.FocusedInWindow}/{focus.FocusedRequired} in {focus.TotalInWindow}/{focus.TotalWindow} {statusIcon} | " +
            $"🔥 {focus.StreakDays} day streak";
    }

    /// <summary>
    /// Check if user can watch/read non-focus content
    /// </summary>
    private bool CanWatchNonFocusVideo(FocusSettings focus)
    {
        if (!focus.IsActive) return true;
        
        // Check if goal is complete
        if (focus.CompletedInCategory >= focus.GoalCount) return true;
        
        // Check ratio: if we've watched enough focused content in the window
        // e.g., 2 in 3: after watching 2 focused, can watch 1 non-focused
        // The window resets after TotalWindow items
        
        if (focus.TotalInWindow >= focus.TotalWindow)
        {
            // Window complete, check if ratio was met
            return focus.FocusedInWindow >= focus.FocusedRequired;
        }
        
        // Mid-window: can watch non-focus if we've met the requirement already
        return focus.FocusedInWindow >= focus.FocusedRequired;
    }

    /// <summary>
    /// Update streak based on last activity date
    /// </summary>
    private void UpdateFocusStreak(FocusSettings focus, string type)
    {
        if (focus.LastCompletedDate == null) return;
        
        var today = DateTime.Today;
        var lastDate = focus.LastCompletedDate.Value.Date;
        
        // If last activity was today, streak is current
        if (lastDate == today) return;
        
        // If last activity was yesterday, streak continues (will be updated on next completion)
        if (lastDate == today.AddDays(-1)) return;
        
        // If more than 1 day gap, streak should have been reset
        // (This would be caught when they violated)
    }

    /// <summary>
    /// Record a video completion for focus tracking
    /// </summary>
    private async Task RecordVideoFocusCompletionAsync(string category)
    {
        var focus = GetVideoFocusSettings();
        if (!focus.IsActive) return;
        
        // Check if "Videos by Focus" activity exists, if not prompt to create
        await EnsureVideosFocusActivityExistsAsync();
        
        bool isFocusCategory = category == focus.Category;
        
        focus.TotalInWindow++;
        if (isFocusCategory)
        {
            focus.FocusedInWindow++;
            focus.CompletedInCategory++;
        }
        
        // Reset window if complete
        if (focus.TotalInWindow >= focus.TotalWindow)
        {
            // Check if ratio was violated
            if (focus.FocusedInWindow < focus.FocusedRequired)
            {
                // Violated! Reset streak
                focus.StreakDays = 0;
                focus.StreakStartDate = null;
            }
            
            // Reset window
            focus.TotalInWindow = 0;
            focus.FocusedInWindow = 0;
        }
        
        // Update streak
        var today = DateTime.Today;
        if (focus.LastCompletedDate?.Date != today)
        {
            if (focus.LastCompletedDate?.Date == today.AddDays(-1))
            {
                focus.StreakDays++;
            }
            else if (focus.StreakStartDate == null)
            {
                focus.StreakDays = 1;
                focus.StreakStartDate = today;
            }
        }

        focus.LastCompletedDate = DateTime.Now;
        
        SaveVideoFocusSettings(focus);
        UpdateVideoFocusPanel();
    }
    
    /// <summary>
    /// Ensure Videos by Focus activity exists, prompt to create if not
    /// </summary>
    private async Task EnsureVideosFocusActivityExistsAsync()
    {
        var games = await _games.GetGamesAsync(_auth.CurrentUsername);
        var learningGame = games.FirstOrDefault(g => 
            string.Equals(g.DisplayName, "Learning", StringComparison.OrdinalIgnoreCase));
        if (learningGame == null) return;
        
        var activities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, learningGame.GameId);
        bool hasVideosActivity = activities.Any(a => a.Name == "Videos by Focus");
        
        if (!hasVideosActivity)
        {
            bool create = await DisplayAlert(
                "Create Activity",
                "The 'Videos by Focus' activity doesn't exist yet. Create it now to track EXP?",
                "Create",
                "Skip");
            
            if (create)
            {
                await ActivityCreationPage.CreateActivityModalAsync(
                    Navigation,
                    _auth,
                    _activities,
                    _games,
                    learningGame.GameId,
                    prefillName: "Videos by Focus");
            }
        }
    }

    /// <summary>
    /// Record a book completion for focus tracking
    /// </summary>
    private async Task RecordBookFocusCompletionAsync(string category)
    {
        var focus = GetBookFocusSettings();
        if (!focus.IsActive) return;
        
        // Check if "Books by Focus" activity exists, if not prompt to create
        await EnsureBooksFocusActivityExistsAsync();
        
        bool isFocusCategory = category == focus.Category;
        
        focus.TotalInWindow++;
        if (isFocusCategory)
        {
            focus.FocusedInWindow++;
            focus.CompletedInCategory++;
        }
        
        if (focus.TotalInWindow >= focus.TotalWindow)
        {
            if (focus.FocusedInWindow < focus.FocusedRequired)
            {
                focus.StreakDays = 0;
                focus.StreakStartDate = null;
            }
            focus.TotalInWindow = 0;
            focus.FocusedInWindow = 0;
        }
        
        var today = DateTime.Today;
        if (focus.LastCompletedDate?.Date != today)
        {
            if (focus.LastCompletedDate?.Date == today.AddDays(-1))
            {
                focus.StreakDays++;
            }
            else if (focus.StreakStartDate == null)
            {
                focus.StreakDays = 1;
                focus.StreakStartDate = today;
            }
        }
        focus.LastCompletedDate = DateTime.Now;
        
        SaveBookFocusSettings(focus);
        UpdateBookFocusPanel();
    }
    
    /// <summary>
    /// Ensure Books by Focus activity exists, prompt to create if not
    /// </summary>
    private async Task EnsureBooksFocusActivityExistsAsync()
    {
        var games = await _games.GetGamesAsync(_auth.CurrentUsername);
        var learningGame = games.FirstOrDefault(g => 
            string.Equals(g.DisplayName, "Learning", StringComparison.OrdinalIgnoreCase));
        if (learningGame == null) return;
        
        var activities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, learningGame.GameId);
        bool hasBooksActivity = activities.Any(a => a.Name == "Books by Focus");
        
        if (!hasBooksActivity)
        {
            bool create = await DisplayAlert(
                "Create Activity",
                "The 'Books by Focus' activity doesn't exist yet. Create it now to track EXP?",
                "Create",
                "Skip");
            
            if (create)
            {
                await ActivityCreationPage.CreateActivityModalAsync(
                    Navigation,
                    _auth,
                    _activities,
                    _games,
                    learningGame.GameId,
                    prefillName: "Books by Focus");
            }
        }
    }

    /// <summary>
    /// Check if user can open a video (blocking if focus violated)
    /// </summary>
    private async Task<bool> CheckVideoFocusAllowedAsync(string category)
    {
        var focus = GetVideoFocusSettings();
        if (!focus.IsActive) return true;
        if (focus.CompletedInCategory >= focus.GoalCount) return true;
        if (category == focus.Category) return true;
        
        if (!CanWatchNonFocusVideo(focus))
        {
            int needed = focus.FocusedRequired - focus.FocusedInWindow;
            await DisplayAlert(
                "🔒 Focus Mode Active",
                $"Watch {needed} more '{focus.Category}' video(s) before watching other categories.\n\n" +
                $"Current: {focus.FocusedInWindow}/{focus.FocusedRequired} in window of {focus.TotalInWindow}/{focus.TotalWindow}",
                "OK");
            return false;
        }
        
        return true;
    }

    /// <summary>
    /// Check if user can open a book (blocking if focus violated)
    /// </summary>
    private async Task<bool> CheckBookFocusAllowedAsync(string category)
    {
        var focus = GetBookFocusSettings();
        if (!focus.IsActive) return true;
        if (focus.CompletedInCategory >= focus.GoalCount) return true;
        if (category == focus.Category) return true;
        
        if (!CanWatchNonFocusVideo(focus))
        {
            int needed = focus.FocusedRequired - focus.FocusedInWindow;
            await DisplayAlert(
                "🔒 Focus Mode Active",
                $"Complete {needed} more '{focus.Category}' book(s) before reading other categories.\n\n" +
                $"Current: {focus.FocusedInWindow}/{focus.FocusedRequired} in window of {focus.TotalInWindow}/{focus.TotalWindow}",
                "OK");
            return false;
        }
        
        return true;
    }

    /// <summary>
    /// Setup video focus mode
    /// </summary>
    private async Task SetupVideoFocusAsync()
    {
        var categories = GetCategories()
            .Where(c => c != "Unsorted")
            .OrderBy(c => c)
            .ToList();
        
        if (categories.Count == 0)
        {
            await DisplayAlert("No Categories", "Create some categories first before setting up focus mode.", "OK");
            return;
        }
        
        // Select category
        var categoryOptions = categories.ToArray();
        var selectedCategory = await DisplayActionSheet("Select Focus Category", "Cancel", null, categoryOptions);
        if (selectedCategory == null || selectedCategory == "Cancel") return;
        
        // Select ratio
        var ratioOptions = new[] { "1 in 2", "2 in 3", "3 in 4", "4 in 5", "5 in 6", "1 in 3", "1 in 4", "2 in 5", "3 in 5" };
        var selectedRatio = await DisplayActionSheet($"Ratio for '{selectedCategory}'", "Cancel", null, ratioOptions);
        if (selectedRatio == null || selectedRatio == "Cancel") return;
        
        // Parse ratio
        var parts = selectedRatio.Split(" in ");
        int focused = int.Parse(parts[0]);
        int total = int.Parse(parts[1]);
        
        // Select goal
        string goalStr = await DisplayPromptAsync(
            "Focus Goal",
            $"How many '{selectedCategory}' videos to complete?",
            initialValue: "100",
            keyboard: Keyboard.Numeric);
        if (string.IsNullOrEmpty(goalStr)) return;
        if (!int.TryParse(goalStr, out int goal) || goal <= 0)
        {
            await DisplayAlert("Invalid", "Enter a positive number.", "OK");
            return;
        }
        
        var focus = GetVideoFocusSettings();
        focus.IsActive = true;
        focus.Category = selectedCategory;
        focus.FocusedRequired = focused;
        focus.TotalWindow = total;
        focus.GoalCount = goal;
        
        // Reset progress if category changed
        if (focus.Category != selectedCategory)
        {
            focus.CompletedInCategory = 0;
            focus.FocusedInWindow = 0;
            focus.TotalInWindow = 0;
            focus.StreakDays = 0;
            focus.StreakStartDate = null;
        }
        
        SaveVideoFocusSettings(focus);
        UpdateVideoFocusPanel();
        
        await DisplayAlert("Focus Set", 
            $"Focus mode active!\n\n" +
            $"Category: {selectedCategory}\n" +
            $"Ratio: {focused} in {total}\n" +
            $"Goal: {goal} videos", 
            "OK");
    }

    /// <summary>
    /// Setup book focus mode
    /// </summary>
    private async Task SetupBookFocusAsync()
    {
        // For books, we'll use a simple text prompt for category since books don't have categories yet
        string category = await DisplayPromptAsync(
            "Focus Category",
            "Enter the category/genre to focus on:",
            placeholder: "e.g., Business, Self-Help, Psychology");
        if (string.IsNullOrWhiteSpace(category)) return;
        
        var ratioOptions = new[] { "1 in 2", "2 in 3", "3 in 4", "4 in 5", "5 in 6", "1 in 3", "1 in 4", "2 in 5", "3 in 5" };
        var selectedRatio = await DisplayActionSheet($"Ratio for '{category}'", "Cancel", null, ratioOptions);
        if (selectedRatio == null || selectedRatio == "Cancel") return;
        
        var parts = selectedRatio.Split(" in ");
        int focused = int.Parse(parts[0]);
        int total = int.Parse(parts[1]);
        
        string goalStr = await DisplayPromptAsync(
            "Focus Goal",
            $"How many '{category}' books to complete?",
            initialValue: "20",
            keyboard: Keyboard.Numeric);
        if (string.IsNullOrEmpty(goalStr)) return;
        if (!int.TryParse(goalStr, out int goal) || goal <= 0)
        {
            await DisplayAlert("Invalid", "Enter a positive number.", "OK");
            return;
        }
        
        var focus = new FocusSettings
        {
            IsActive = true,
            Category = category.Trim(),
            FocusedRequired = focused,
            TotalWindow = total,
            GoalCount = goal
        };
        
        SaveBookFocusSettings(focus);
        UpdateBookFocusPanel();
        
        await DisplayAlert("Focus Set", 
            $"Focus mode active!\n\n" +
            $"Category: {category}\n" +
            $"Ratio: {focused} in {total}\n" +
            $"Goal: {goal} books", 
            "OK");
    }

    /// <summary>
    /// Reset video focus streak
    /// </summary>
    private async Task ResetVideoFocusStreakAsync()
    {
        bool confirm = await DisplayAlert(
            "Reset Streak",
            "Reset your focus streak to 0 days?\n\nDo this if you violated the focus rule.",
            "Reset",
            "Cancel");
        
        if (!confirm) return;
        
        var focus = GetVideoFocusSettings();
        focus.StreakDays = 0;
        focus.StreakStartDate = null;
        focus.FocusedInWindow = 0;
        focus.TotalInWindow = 0;
        SaveVideoFocusSettings(focus);
        UpdateVideoFocusPanel();
    }

    /// <summary>
    /// Reset book focus streak
    /// </summary>
    private async Task ResetBookFocusStreakAsync()
    {
        bool confirm = await DisplayAlert(
            "Reset Streak",
            "Reset your focus streak to 0 days?\n\nDo this if you violated the focus rule.",
            "Reset",
            "Cancel");
        
        if (!confirm) return;
        
        var focus = GetBookFocusSettings();
        focus.StreakDays = 0;
        focus.StreakStartDate = null;
        focus.FocusedInWindow = 0;
        focus.TotalInWindow = 0;
        SaveBookFocusSettings(focus);
        UpdateBookFocusPanel();
    }

    /// <summary>
    /// Clear video focus mode
    /// </summary>
    private async Task ClearVideoFocusAsync()
    {
        bool confirm = await DisplayAlert(
            "Clear Focus",
            "Disable focus mode? Your progress will be saved.",
            "Clear",
            "Cancel");
        
        if (!confirm) return;
        
        var focus = GetVideoFocusSettings();
        focus.IsActive = false;
        SaveVideoFocusSettings(focus);
        UpdateVideoFocusPanel();
    }

    /// <summary>
    /// Clear book focus mode
    /// </summary>
    private async Task ClearBookFocusAsync()
    {
        bool confirm = await DisplayAlert(
            "Clear Focus",
            "Disable focus mode? Your progress will be saved.",
            "Clear",
            "Cancel");
        
        if (!confirm) return;
        
        var focus = GetBookFocusSettings();
        focus.IsActive = false;
        SaveBookFocusSettings(focus);
        UpdateBookFocusPanel();
    }

    /// <summary>
    /// Edit video focus numbers manually
    /// </summary>
    private async Task EditVideoFocusNumbersAsync()
    {
        var focus = GetVideoFocusSettings();
        if (!focus.IsActive) return;
        
        var options = new[]
        {
            $"📊 Completed in Category: {focus.CompletedInCategory}",
            $"🎯 Goal Count: {focus.GoalCount}",
            $"⚖️ Focused in Window: {focus.FocusedInWindow}",
            $"📦 Total in Window: {focus.TotalInWindow}",
            $"🔥 Streak Days: {focus.StreakDays}"
        };
        
        var result = await DisplayActionSheet("Edit Focus Numbers", "Done", null, options);
        
        if (result == null || result == "Done") return;
        
        string? newValue = null;
        
        if (result.StartsWith("📊"))
        {
            newValue = await DisplayPromptAsync("Completed in Category", 
                $"Videos completed in '{focus.Category}':", 
                initialValue: focus.CompletedInCategory.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.CompletedInCategory = val;
        }
        else if (result.StartsWith("🎯"))
        {
            newValue = await DisplayPromptAsync("Goal Count", 
                "Total goal:", 
                initialValue: focus.GoalCount.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val > 0)
                focus.GoalCount = val;
        }
        else if (result.StartsWith("⚖️"))
        {
            newValue = await DisplayPromptAsync("Focused in Window", 
                $"Focused videos in current window (max {focus.FocusedRequired}):", 
                initialValue: focus.FocusedInWindow.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.FocusedInWindow = Math.Min(val, focus.TotalWindow);
        }
        else if (result.StartsWith("📦"))
        {
            newValue = await DisplayPromptAsync("Total in Window", 
                $"Total videos in current window (max {focus.TotalWindow}):", 
                initialValue: focus.TotalInWindow.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.TotalInWindow = Math.Min(val, focus.TotalWindow);
        }
        else if (result.StartsWith("🔥"))
        {
            newValue = await DisplayPromptAsync("Streak Days", 
                "Days without violating focus:", 
                initialValue: focus.StreakDays.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.StreakDays = val;
        }
        
        SaveVideoFocusSettings(focus);
        UpdateVideoFocusPanel();
        
        // Show menu again
        await EditVideoFocusNumbersAsync();
    }

    /// <summary>
    /// Edit book focus numbers manually
    /// </summary>
    private async Task EditBookFocusNumbersAsync()
    {
        var focus = GetBookFocusSettings();
        if (!focus.IsActive) return;
        
        var options = new[]
        {
            $"📊 Completed in Category: {focus.CompletedInCategory}",
            $"🎯 Goal Count: {focus.GoalCount}",
            $"⚖️ Focused in Window: {focus.FocusedInWindow}",
            $"📦 Total in Window: {focus.TotalInWindow}",
            $"🔥 Streak Days: {focus.StreakDays}"
        };
        
        var result = await DisplayActionSheet("Edit Focus Numbers", "Done", null, options);
        
        if (result == null || result == "Done") return;
        
        string? newValue = null;
        
        if (result.StartsWith("📊"))
        {
            newValue = await DisplayPromptAsync("Completed in Category", 
                $"Books completed in '{focus.Category}':", 
                initialValue: focus.CompletedInCategory.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.CompletedInCategory = val;
        }
        else if (result.StartsWith("🎯"))
        {
            newValue = await DisplayPromptAsync("Goal Count", 
                "Total goal:", 
                initialValue: focus.GoalCount.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val > 0)
                focus.GoalCount = val;
        }
        else if (result.StartsWith("⚖️"))
        {
            newValue = await DisplayPromptAsync("Focused in Window", 
                $"Focused books in current window (max {focus.FocusedRequired}):", 
                initialValue: focus.FocusedInWindow.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.FocusedInWindow = Math.Min(val, focus.TotalWindow);
        }
        else if (result.StartsWith("📦"))
        {
            newValue = await DisplayPromptAsync("Total in Window", 
                $"Total books in current window (max {focus.TotalWindow}):", 
                initialValue: focus.TotalInWindow.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.TotalInWindow = Math.Min(val, focus.TotalWindow);
        }
        else if (result.StartsWith("🔥"))
        {
            newValue = await DisplayPromptAsync("Streak Days", 
                "Days without violating focus:", 
                initialValue: focus.StreakDays.ToString(),
                keyboard: Keyboard.Numeric);
            if (int.TryParse(newValue, out int val) && val >= 0)
                focus.StreakDays = val;
        }
        
        SaveBookFocusSettings(focus);
        UpdateBookFocusPanel();
        
        // Show menu again
        await EditBookFocusNumbersAsync();
    }

    #endregion
}
public class LearningSpeakersPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly LearningService _learning;
    private VerticalStackLayout _speakersStack;

    public LearningSpeakersPage(AuthService auth, LearningService learning)
    {
        _auth = auth;
        _learning = learning;
        Title = "Speakers";

        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadSpeakersAsync();
    }

    private void BuildUI()
    {
        var mainStack = new VerticalStackLayout
        {
            Padding = 16,
            Spacing = 12
        };

        var headerRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };

        headerRow.Add((new Label
        {
            Text = "Speakers",
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);

        var addBtn = (new Button
        {
            Text = "+ Add",
            CornerRadius = 8,
            HeightRequest = 40,
            Padding = new Thickness(16, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        addBtn.Clicked += async (s, e) => await AddSpeakerAsync();
        headerRow.Add(addBtn, 1, 0);

        var importBtn = (new Button
        {
            Text = "Import",
            CornerRadius = 8,
            HeightRequest = 40,
            Padding = new Thickness(16, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        importBtn.Clicked += async (s, e) => await ImportSpeakersAsync();
        headerRow.Add(importBtn, 2, 0);
        mainStack.Children.Add(headerRow);

        _speakersStack = new VerticalStackLayout { Spacing = 8 };
        mainStack.Children.Add(_speakersStack);

        Content = new ScrollView { Content = mainStack };
    }

    private async Task LoadSpeakersAsync()
    {
        _speakersStack.Children.Clear();
        var speakers = await _learning.GetSpeakersAsync(_auth.CurrentUsername);

        if (speakers.Count == 0)
        {
            _speakersStack.Children.Add((new Label
            {
                Text = "No speakers added yet.",
                FontSize = 14,
                HorizontalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 20)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
            return;
        }

        foreach (var speaker in speakers)
            _speakersStack.Children.Add(BuildSpeakerCard(speaker));
    }

    private View BuildSpeakerCard(LearningSpeaker speaker)
    {
        var frame = (new Frame
        {
            Padding = 12,
            CornerRadius = 8,
            HasShadow = false
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 10
        };

        var textStack = new VerticalStackLayout { Spacing = 4 };
        textStack.Children.Add((new Label
        {
            Text = speaker.Name,
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1));
        textStack.Children.Add((new Label
        {
            Text = GetSearchStatusText(speaker),
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        if (!string.IsNullOrWhiteSpace(speaker.Notes))
        {
            textStack.Children.Add((new Label
            {
                Text = speaker.Notes,
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        }

        grid.Add(textStack, 0, 0);

        var buttonStack = new VerticalStackLayout { Spacing = 4 };

        var searchBtn = (new Button
        {
            Text = "Search",
            FontSize = 12,
            WidthRequest = 76,
            HeightRequest = 32,
            CornerRadius = 6,
            Padding = 0
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ErrorButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        searchBtn.Clicked += async (s, e) => await SearchSpeakerAsync(speaker);
        buttonStack.Children.Add(searchBtn);

        var menuBtn = (new Button
        {
            Text = "...",
            FontSize = 12,
            WidthRequest = 76,
            HeightRequest = 30,
            CornerRadius = 6,
            Padding = 0
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        menuBtn.Clicked += async (s, e) => await ShowSpeakerMenuAsync(speaker);
        buttonStack.Children.Add(menuBtn);

        grid.Add(buttonStack, 1, 0);
        frame.Content = grid;

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (s, e) => await SearchSpeakerAsync(speaker);
        frame.GestureRecognizers.Add(tap);

        return frame;
    }

    private async Task AddSpeakerAsync()
    {
        string? name = await DisplayPromptAsync("Add Speaker", "Speaker name:", "Add", "Cancel", placeholder: "Name...");
        if (string.IsNullOrWhiteSpace(name))
            return;

        string? notes = await DisplayPromptAsync("Notes", "Optional notes:", "Save", "Skip", initialValue: "");
        await _learning.AddSpeakerAsync(_auth.CurrentUsername, name.Trim(), notes ?? "");
        await LoadSpeakersAsync();
    }

    private async Task ImportSpeakersAsync()
    {
        string? input = await ShowImportSpeakersPopupAsync();
        if (string.IsNullOrWhiteSpace(input))
            return;

        var names = input
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (names.Count == 0)
            return;

        foreach (var name in names)
            await _learning.AddSpeakerAsync(_auth.CurrentUsername, name);

        await DisplayAlert("Imported", $"Imported {names.Count} speaker(s).", "OK");
        await LoadSpeakersAsync();
    }

    private async Task<string?> ShowImportSpeakersPopupAsync()
    {
        var tcs = new TaskCompletionSource<string?>();
        var originalContent = Content;
        var wrapper = new Grid();
        Content = wrapper;
        wrapper.Children.Add(originalContent);

        var overlay = (new Grid
        {
            Padding = 20
        }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);

        var card = (new Frame
        {
            BorderColor = Colors.Transparent,
            CornerRadius = 12,
            Padding = 16,
            WidthRequest = 520,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        var stack = new VerticalStackLayout { Spacing = 10 };
        stack.Children.Add((new Label
        {
            Text = "Import Speakers",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        stack.Children.Add((new Label
        {
            Text = "Paste a list of speaker names separated by commas.",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));

        var editor = (new Editor
        {
            Placeholder = "Jordan Peterson, Andrew Huberman, Lex Fridman",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 160,
            FontSize = 14
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground);
        stack.Children.Add(editor);

        var buttons = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.End
        };

        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8,
            Padding = new Thickness(16, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var importBtn = (new Button
        {
            Text = "Import",
            CornerRadius = 8,
            Padding = new Thickness(16, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(importBtn);
        stack.Children.Add(buttons);

        card.Content = stack;
        overlay.Children.Add(card);
        wrapper.Children.Add(overlay);

        void Close(string? result)
        {
            wrapper.Children.Remove(overlay);
            wrapper.Children.Remove(originalContent);
            Content = originalContent;
            tcs.TrySetResult(result);
        }

        cancelBtn.Clicked += (s, e) => Close(null);
        importBtn.Clicked += (s, e) => Close(editor.Text);

        await Task.Delay(50);
        editor.Focus();
        return await tcs.Task;
    }

    private async Task SearchSpeakerAsync(LearningSpeaker speaker)
    {
        await _learning.MarkSpeakerSearchedAsync(speaker);
        string url = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(speaker.Name)}";
        await Launcher.OpenAsync(new Uri(url));
        await LoadSpeakersAsync();
    }

    private async Task ShowSpeakerMenuAsync(LearningSpeaker speaker)
    {
        string action = await DisplayActionSheet(speaker.Name, "Cancel", null, "Edit Name", "Edit Notes", "Delete");
        if (action == "Edit Name")
        {
            string? name = await DisplayPromptAsync("Edit Speaker", "Speaker name:", "Save", "Cancel", initialValue: speaker.Name);
            if (!string.IsNullOrWhiteSpace(name))
            {
                speaker.Name = name.Trim();
                await _learning.UpdateSpeakerAsync(speaker);
                await LoadSpeakersAsync();
            }
        }
        else if (action == "Edit Notes")
        {
            string? notes = await DisplayPromptAsync("Edit Notes", "Notes:", "Save", "Cancel", initialValue: speaker.Notes ?? "");
            if (notes != null)
            {
                speaker.Notes = notes.Trim();
                await _learning.UpdateSpeakerAsync(speaker);
                await LoadSpeakersAsync();
            }
        }
        else if (action == "Delete")
        {
            if (await DisplayAlert("Delete speaker?", $"Delete \"{speaker.Name}\"?", "Delete", "Cancel"))
            {
                await _learning.DeleteSpeakerAsync(speaker.Id);
                await LoadSpeakersAsync();
            }
        }
    }

    private static string GetSearchStatusText(LearningSpeaker speaker)
    {
        if (!speaker.LastSearchedAt.HasValue)
            return "Never searched";

        var elapsed = DateTime.Now - speaker.LastSearchedAt.Value;
        string ago = FormatElapsed(elapsed);
        return $"Last searched {ago} ago | {speaker.SearchCount} search(es)";
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalMinutes < 1) return "just now";
        if (elapsed.TotalHours < 1) return $"{(int)elapsed.TotalMinutes} minute(s)";
        if (elapsed.TotalDays < 1) return $"{(int)elapsed.TotalHours} hour(s)";
        if (elapsed.TotalDays < 30) return $"{(int)elapsed.TotalDays} day(s)";
        if (elapsed.TotalDays < 365) return $"{(int)(elapsed.TotalDays / 30)} month(s)";
        return $"{(int)(elapsed.TotalDays / 365)} year(s)";
    }
}

