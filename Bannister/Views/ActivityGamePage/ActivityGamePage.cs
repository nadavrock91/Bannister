using Bannister.Services;
using Bannister.Models;
using Bannister.ViewModels;
using Bannister.Helpers;
using Microsoft.Maui.Controls;
using ConversationPractice.Views;
using ConversationPractice.Services;

namespace Bannister.Views;

/// <summary>
/// Main game page for displaying and managing activities in a gamified interface
/// </summary>
[QueryProperty(nameof(GameId), "gameId")]
[QueryProperty(nameof(GroupingIdStr), "groupingId")]
[QueryProperty(nameof(TargetCategory), "targetCategory")]
[QueryProperty(nameof(TargetActivityId), "targetActivityId")]
public partial class ActivityGamePage : Bannister.Views.ModeThemedPage
{
    // Services
    private readonly AuthService _auth;
    private readonly GameService _games;
    private readonly ActivityService _activities;
    private readonly ExpService _exp;
    private readonly DragonService _dragons;
    private readonly AttemptService _attempts;
    private readonly DatabaseService _db;
    private readonly StreakService _streaks;
    private readonly StreakGoalService _streakGoals;
    private readonly DailyCheckService _dailyChecks;
    private readonly ActivityGroupingService? _groupingService;
    private readonly PendingActivityIdeaService _pendingIdeas;
    private readonly IdeasService _ideas;
    private readonly IdeaLoggerService? _ideaLogger;
    private readonly ActivitySuggestionService _activitySuggestions;
    private readonly LastCalculatedLocationService _lastCalculated;
    private readonly EscalationCapService _escalationCaps;

    // State
    private string _gameId = "";
    private int _groupingId = 0;
    private ActivityGrouping? _grouping;
    private bool _isGroupingMode = false;
    private Game? _game;
    private int _currentLevel = 1;
    private List<ActivityGameViewModel> _allActivities = new();
    private List<ActivityGameViewModel> _currentlyVisibleActivities = new();
    private List<string> _categories = new();  // All categories (for dropdown)
    private List<string> _navigableCategories = new();  // Categories with activities showing today (for arrows)
    private int _currentCategoryIndex = 0;
    private string? _tempNonNavigableCategory = null;  // Temporarily selected category from dropdown that has no activities today
    private string _currentMetaFilter = "All Activities";
    private bool _isInitialLoad = true; // Track if page has been loaded already
    private bool _isLoadInProgress = false;
    private bool _showAllActivities = false; // When true, bypass display day filtering
    private string _targetCategory = "";
    private int _targetActivityId;
    private bool _targetMessageShown;
    private readonly Dictionary<int, Frame> _activityCards = new();
    private Button btnShowAll;
    private Button btnLastCalculated = null!;

    // Chart data and views
    private GraphicsView? _expChartView;
    private GraphicsView? _levelChartView;
    private List<ChartDataPoint> _expChartData = new();
    private List<ChartDataPoint> _levelChartData = new();

    // UI Controls
    private Label lblGameTitle;
    private ExpBarView expBarView = null!;
    private Image imgDragon;
    private Label lblDragonTitle;
    private Label lblDragonSubtitle;
    private Label lblDragonDesc;
    private Button btnDefineDragon;
    private Button btnCalculateExp;
    private Button btnNextGame = null!;
    private Button btnHome = null!;
    private Button btnPrevPage;
    private Button btnNextPage;
    private Label lblPageInfo;
    private Picker categoryPicker;
    private Picker metaFilterPicker;
    private Picker sortPicker;
    private ScrollView activitiesCollection;
    private Button? btnAddPendingActivityIdea;
    private Button? btnProcessPendingIdeas;
    private Label? lblPendingActivityIdeas;
    private Button? btnSetDisplayDays;
    private Button? btnLevelCaps;
    private Grid? _busyOverlay;
    private Label? _busyOverlayLabel;

    public string GameId
    {
        get => _gameId;
        set
        {
            System.Diagnostics.Debug.WriteLine($">>> GameId SETTER called with value: '{value}'");
            _gameId = value;
            OnPropertyChanged();
        }
    }

    public string GroupingIdStr
    {
        get => _groupingId.ToString();
        set
        {
            if (int.TryParse(value, out int id) && id > 0)
            {
                System.Diagnostics.Debug.WriteLine($">>> GroupingId SETTER called with value: '{value}'");
                _groupingId = id;
                _isGroupingMode = true;
            }
            OnPropertyChanged();
        }
    }

    public string TargetCategory
    {
        get => _targetCategory;
        set => _targetCategory = Uri.UnescapeDataString(value ?? "");
    }

    public string TargetActivityId
    {
        get => _targetActivityId.ToString();
        set => _targetActivityId = int.TryParse(value, out int id) ? id : 0;
    }

    public ActivityGamePage(AuthService auth, GameService games, ActivityService activities,
        ExpService exp, DragonService dragons, AttemptService attempts, DatabaseService db, PrivacyModeService privacyMode, StreakService streaks,
        StreakGoalService streakGoals, DailyCheckService dailyChecks, ActivityGroupingService groupingService,
        PendingActivityIdeaService pendingIdeas, IdeasService ideas,
        ActivitySuggestionService activitySuggestions,
        LastCalculatedLocationService lastCalculated,
        EscalationCapService escalationCaps,
        CompanionService companionService)
    {
        _auth = auth;
        _games = games;
        _activities = activities;
        _exp = exp;
        _dragons = dragons;
        _attempts = attempts;
        _db = db;
        _privacyMode = privacyMode;
        _streaks = streaks;
        _streakGoals = streakGoals;
        _dailyChecks = dailyChecks;
        _groupingService = groupingService;
        _pendingIdeas = pendingIdeas;
        _ideas = ideas;
        _ideaLogger = Application.Current?.Handler?.MauiContext?.Services.GetService<IdeaLoggerService>();
        _activitySuggestions = activitySuggestions;
        _lastCalculated = lastCalculated;
        _escalationCaps = escalationCaps;
        _companionService = companionService;

        Title = "Game";


        try
        {
            BuildUI();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ERROR building UI: {ex.Message}");
            throw;
        }
    }

    private void BuildUI()
    {
        bool isMobile = DeviceInfo.Current.Idiom == DeviceIdiom.Phone || 
                        DeviceInfo.Current.Idiom == DeviceIdiom.Tablet;

        if (isMobile)
        {
            BuildMobileUI();
        }
        else
        {
            BuildDesktopUI();
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        
        try
        {
            // Only do full load on first appearance
            // When returning from modal pages (like SetMultiplier), skip reload
            if (_isInitialLoad && !_isLoadInProgress)
            {
                _isLoadInProgress = true;
                if (!_isGroupingMode && !_db.IsReadOnly &&
                    !EscalationCapDecisionCache.TryGet(_auth.CurrentUsername, GameId, out _))
                    SetBulkBusy(true, "Checking level caps…");
                try
                {
                    await LoadGameAsync();
                    await UpdateLastCalculatedButtonAsync();
                    await ShowActivitySuggestionsAsync();
                    InjectConversationButtonIfNeeded();
                    _isInitialLoad = false; // Mark as loaded
                }
                finally
                {
                    SetBulkBusy(false);
                    _isLoadInProgress = false;
                }
            }
            else if (_isLoadInProgress)
            {
                return;
            }
            else
            {
                if (_isGroupingMode && _groupingService != null)
                {
                    _grouping = await _groupingService.GetGroupingAsync(_groupingId);
                    if (_grouping == null || !ActivityDisplayRules.IsVisible(_grouping,
                        ActivityDisplayRules.GetGroupingFilter(_auth.CurrentUsername, _privacyMode)))
                    {
                        await Shell.Current.GoToAsync("..");
                        return;
                    }
                }
                // Just refresh EXP and activities without resetting category
                bool waitingForDecision = !_isGroupingMode && !_db.IsReadOnly &&
                    !EscalationCapDecisionCache.TryGet(_auth.CurrentUsername, GameId, out _);
                if (waitingForDecision)
                    SetBulkBusy(true, "Checking level caps…");
                try
                {
                    if (waitingForDecision && _game != null)
                        _game = await _games.GetGameAsync(_auth.CurrentUsername, _game.GameId) ?? _game;
                    bool capDecisionChanged = !_isGroupingMode && !_db.IsReadOnly &&
                        (waitingForDecision ||
                        !EscalationCapDecisionCache.TryGet(_auth.CurrentUsername, GameId,
                            out var readyDecision) ||
                        _lastCheckedEscalationState != new EscalationSetupState(
                            readyDecision!.Day, readyDecision.EffectiveLevel, readyDecision.StateKey));
                    if (capDecisionChanged)
                    {
                        await CheckTierCrossingAsync();
                        await CheckEscalationSetupOnReturnAsync();
                    }
                    await RefreshExpAsync();
                }
                finally
                {
                    SetBulkBusy(false);
                }
                await RefreshActivitiesAsync();
                await RefreshLevelCapsPanelAsync();
            }
            if (!_isGroupingMode && !_db.IsReadOnly && _game != null)
            {
                await CappedPossibleFlow.OfferRepairAsync(this, _auth.CurrentUsername, _game.GameId);
                await CappedPossibleFlow.OfferPendingAsync(this, _auth.CurrentUsername, _game.GameId);
                await CappedPossibleFlow.OfferReleaseAsync(this, _auth.CurrentUsername,
                    _game.GameId, automatic: true);
                await RefreshActivitiesAsync();
                await RefreshLevelCapsPanelAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ERROR in OnAppearing: {ex.Message}");
            await DisplayAlert("Error", $"Failed to load game: {ex.Message}", "OK");
            await Shell.Current.GoToAsync("..");
        }
    }

    private void InjectConversationButtonIfNeeded()
    {
        // Conversation Practice button removed - access now from HomePage
        // Method kept for compatibility but does nothing
    }

    private async Task ShowActivitySuggestionsAsync()
    {
        try
        {
            await Task.Delay(800);

            if (_isGroupingMode || _game == null)
                return;

            var suggestions = await _activitySuggestions
                .GetUnseenSuggestionsAsync(
                    _auth.CurrentUsername,
                    _game.GameId,
                    _game.DisplayName);
            if (suggestions.Count == 0) return;

            var suggestionPage = new ActivitySuggestionPage(
                suggestions, _game.GameId);
            await Navigation.PushAsync(suggestionPage);
            var selected = await suggestionPage.GetSelectedAsync();

            foreach (var suggestion in suggestions)
                await _activitySuggestions.MarkSeenAsync(
                    _auth.CurrentUsername,
                    _game.GameId,
                    suggestion.Id);

            foreach (var suggestion in selected)
            {
                await ActivityCreationPage.CreateActivityModalAsync(
                    Navigation,
                    _auth,
                    _activities,
                    _games,
                    _game.GameId,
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

    private VerticalStackLayout? FindButtonStack(Element element)
    {
        if (element is VerticalStackLayout vstack)
        {
            // Look for the button panel by finding "Clear Selection" button
            // (Calculate EXP was moved to dragon card, so we can't use that anymore)
            var hasClearButton = vstack.Children.OfType<Button>()
                .Any(b => b.Text?.Contains("Clear Selection") == true);
            
            if (hasClearButton)
                return vstack;
        }

        if (element is Layout layout)
        {
            foreach (var child in layout.Children)
            {
                if (child is Element childElement)
                {
                    var result = FindButtonStack(childElement);
                    if (result != null)
                        return result;
                }
            }
        }
        else if (element is ScrollView scrollView && scrollView.Content is Element scrollContent)
        {
            return FindButtonStack(scrollContent);
        }
        else if (element is ContentView contentView && contentView.Content is Element content)
        {
            return FindButtonStack(content);
        }
        else if (element is Frame frame && frame.Content is Element frameContent)
        {
            return FindButtonStack(frameContent);
        }

        return null;
    }
}
