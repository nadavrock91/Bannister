using Bannister.Services;
using Bannister.Models;
using ConversationPractice.Services;
using ConversationPractice.Views;
using System.Globalization;
using System.IO;

namespace Bannister.Views;

public class HomePage : Bannister.Views.ModeThemedPage
{
    private sealed record HomeNavButton(string Id, Button SourceButton);

    /// <summary>
    /// All nav button IDs in the order they are defined.
    /// Populated once during BuildUI(). Used by SettingsPage
    /// for visibility toggles without needing a HomePage reference.
    /// </summary>
    public static IReadOnlyList<string> AllButtonIds { get; private set; }
        = Array.Empty<string>();

    private readonly AuthService _auth;
    private readonly HomeQuickAccessService _homeQuickAccess;
    private readonly HomeButtonVisibilityService _buttonVisibility;
    private readonly PrivacyModeService _privacyMode;
    private readonly GameService _games;
    private readonly DragonService _dragons;
    private readonly BackupService _backup;
    private readonly AttemptService _attempts;
    private readonly StreakService _streaks;
    private readonly DatabaseService _db;
    private readonly ExpService _exp;
    private readonly CountdownService _countdowns;
    private readonly LearningService _learning;
    private readonly ActivityService _activities;
    private readonly PromptService _prompts;
    private readonly StoryProductionService _storyProduction;
    private readonly MusicProductionService _musicProduction;
    private readonly CustomPromptService _customPrompts;
    private readonly PromptLibraryService _promptLibraryService;
    private readonly PromptComparisonService _promptComparisonService;
    private readonly TaskService _taskService;
    private readonly WeeklyChallengeService _challengeService;
    private readonly SequenceTaskService _sequenceTaskService;
    private readonly IdeasService _ideas;
    private readonly IdeaLoggerService _ideaLogger;
    private readonly OperationQueueService _operationQueue;
    private readonly SyncService _sync;
    private readonly ConversationService _conversationService;
    private readonly SubActivityService _subActivityService;
    private readonly AudioLibraryService _audioLibService;
    private readonly DailyLoginPromptService _dailyLoginPrompts;
    private readonly DailyCheckService _dailyChecks;
    private readonly MoneyManagementService _moneyManagement;
    private readonly RecurringExpenditureService _recurringExpenditureService;
    private readonly DesignationService _designationService;
    private readonly ListsService _listsService;
    private readonly CommandsCasinoService _commandsCasino;
    private readonly RoutineService _routineService;
    private readonly DeadlineService _deadlineService;
    private readonly DailyDeadlineService _dailyDeadlineService;
    private readonly FeatService _featService;
    private readonly ResetTimeService _resetTime;
    private readonly MotivationService _motivationService;
    private readonly AllowanceService _allowanceService;
    private readonly PostponedTaskService _postponedTaskService;
    private readonly QuickAccessActionService _quickAccessService;
    private readonly CustomGameService _customGames;
    private readonly OperationApplierService _applier;
    private readonly PendingActivityIdeaService _pendingIdeas;
    private readonly OpenAIKeyService _openAIKeyService;
    private readonly OpenAIImageService _openAIImageService;
    private readonly OwnerModeService _ownerMode;
    private readonly WebsiteProjectService _websiteProjects;
    private readonly WebsiteIdeaService _websiteIdeas;
    private readonly AssetLibraryService _assetLibraryService;
    private readonly AssetThumbnailService _assetThumbnailService;
    private readonly HomePopupPreferenceService _popupPreferences;
    private readonly DeviceModeService _deviceMode;
    private readonly EmotionService _emotionService;
    private readonly StatTrackerService _statTracker;
    private readonly ResetEnforcerService _resetEnforcerService;
    private readonly VideoGenExperimentService _videoGenExperimentService;
    private readonly PromptTechniqueService _promptTechniqueService;
    private readonly FFmpegService _ffmpegService;
    private readonly TruncatePresetService _truncatePresetService;
    private readonly ShortsCutterProjectService _shortsCutterProjects;
    private readonly AppSettingsService _appSettings;
    private readonly DevWorkflowService _devWorkflowService;
    private readonly CompanionService _companionService;
    private bool _introChecked = false;
    private bool _queueCheckCompleted = false;
    private bool _expiredActivitiesPromptChecked = false;
    private bool _dailyHabitAllowancePromptChecked = false;
    private bool _weeklyCommitmentsPromptChecked = false;
    private bool _subActivityDailyPromptChecked = false;
    private bool _deadlineCheckInChecked = false;
    private bool _allowanceDailyPromptChecked = false;
    private bool _isHomeVisible = false;
    private bool _isNavigating;
    private int _homePromptRunId = 0;
    private bool _homePromptSequenceRunning = false;
    private const string QueuePromptSnoozedUntilKey = "queue_prompt_snoozed_until";

    // UI Controls
    private Label _lblWelcome;
    private Button _btnGames;
    private Button _btnNewHabits;
    private Button _btnCharts;
    private Button _btnProgress;
    private Button _btnAllowances;
    private Button _btnCommandsCasino;
    private Button _btnConversationPractice;
    private Button _btnCustomGames;
    private Button _btnPrompts;
    private Button _btnIdeas;
    private Button _btnImageEdit;
    private Button _btnImageGeneration;
    private Button _btnStoryProduction;
    private Button _btnMusicProduction;
    private Button _btnImageProduction;
    private Button _btnSubActivities;
    private Button _btnTasks;
    private Button _btnLearning;
    private Button _btnDatabases;
    private Button _btnDeadlines;
    private Button _btnDailyDeadlines;
    private Button _btnDailyChampions;
    private Button _btnMotivation;
    private Button _btnDesignations;
    private Button _btnDiscipline;
    private Button _btnDragons;
    private Button _btnEmotionalManagement;
    private Button _btnStatsTracker;
    private Button _btnStreaks;
    private Button _btnCountdowns;
    private Button _btnCalendar;
    private Button _btnSettings;
    private Button _btnAudioLibrary;
    private Button _btnMoneyManagement;
    private Button _btnOrganization = null!;
    private Button _btnLists;
    private Button _displayModeBtn = null!;
    private Button _btnJournal = null!;
    private Button _btnLifePaths = null!;
    private Button _btnToBeTested;
    private Button _btnVideoProduction;
    private Button _btnVideoEditing;
    private Button _btnWebsiteBuilder;
    private Button _btnZeroCounts;
    private Button _btnFileSorter = null!;
    private Button _btnDevWorkflow = null!;
    private Button _btnCompanions = null!;
    private Button _quickAccessBtn = null!;
    private Button _secondaryQueueActionsBtn = null!;
    private readonly ToolbarItem _secondaryQueueToolbarItem;
    private VerticalStackLayout _buttonSectionsStack;
    private List<HomeNavButton> _allHomeNavButtons = new();
    private List<HomeNavButton> _homeNavButtons = new();
    private HashSet<string> _quickAccessCache =
        new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _enabledButtonsCache =
        new(StringComparer.OrdinalIgnoreCase);
    private Grid _loadingOverlay;
    private Label _loadingOverlayLabel;
    private Label _ownerModeStatusLabel;
    private Button _lockOwnerModeButton;
    private bool _isOwnerModeUnlocked;
    private int _ownerModeTapCount;
    private DateTime _ownerModeFirstTapAt = DateTime.MinValue;

    public HomePage(AuthService auth, GameService games, DragonService dragons,
        BackupService backup, AttemptService attempts, StreakService streaks, DatabaseService db, ExpService exp,
        CountdownService countdowns, LearningService learning, ActivityService activities, PromptService prompts,
         StoryProductionService storyProduction, MusicProductionService musicProduction, TaskService taskService, WeeklyChallengeService challengeService, SequenceTaskService sequenceTaskService,
        IdeasService ideas, IdeaLoggerService ideaLogger, ConversationService conversationService,
        SubActivityService subActivityService, AudioLibraryService audioLibService,
        DailyLoginPromptService dailyLoginPrompts, DailyCheckService dailyChecks, MoneyManagementService moneyManagement, RecurringExpenditureService recurringExpenditureService, ListsService listsService,
        OperationQueueService operationQueue, SyncService sync, OperationApplierService applier,
        PendingActivityIdeaService pendingIdeas, CustomPromptService customPrompts, PromptLibraryService promptLibraryService, PromptComparisonService promptComparisonService, DesignationService designationService,
         CommandsCasinoService commandsCasino, RoutineService routineService, DeadlineService deadlineService,
         DailyDeadlineService dailyDeadlineService, FeatService featService, ResetTimeService resetTime, MotivationService motivationService,
        AllowanceService allowanceService, PostponedTaskService postponedTaskService, QuickAccessActionService quickAccessService, CustomGameService customGames, OpenAIKeyService openAIKeyService,
        OpenAIImageService openAIImageService, OwnerModeService ownerMode, WebsiteProjectService websiteProjects,
        WebsiteIdeaService websiteIdeas, AssetLibraryService assetLibraryService, AssetThumbnailService assetThumbnailService,
        HomePopupPreferenceService popupPreferences, HomeQuickAccessService homeQuickAccess, DeviceModeService deviceMode, EmotionService emotionService,
        StatTrackerService statTracker, ResetEnforcerService resetEnforcerService,
        HomeButtonVisibilityService buttonVisibility,
        PrivacyModeService privacyMode,
        VideoGenExperimentService videoGenExperimentService,
        PromptTechniqueService promptTechniqueService,
        FFmpegService ffmpegService,
        TruncatePresetService truncatePresetService,
        ShortsCutterProjectService shortsCutterProjects,
        AppSettingsService appSettings,
        DevWorkflowService devWorkflowService,
        CompanionService companionService)
    {
        _auth = auth;
        _videoGenExperimentService = videoGenExperimentService;
        _promptTechniqueService = promptTechniqueService;
        _ffmpegService = ffmpegService;
        _truncatePresetService = truncatePresetService;
        _shortsCutterProjects = shortsCutterProjects;
        _appSettings = appSettings;
        _devWorkflowService = devWorkflowService;
        _companionService = companionService;
        _games = games;
        _dragons = dragons;
        _backup = backup;
        _attempts = attempts;
        _streaks = streaks;
        _db = db;
        _exp = exp;
        _countdowns = countdowns;
        _learning = learning;
        _activities = activities;
        _prompts = prompts;
        _storyProduction = storyProduction;
        _musicProduction = musicProduction;
        _customPrompts = customPrompts;
        _promptLibraryService = promptLibraryService;
        _promptComparisonService = promptComparisonService;
        _taskService = taskService;
        _challengeService = challengeService;
        _sequenceTaskService = sequenceTaskService;
        _ideas = ideas;
        _ideaLogger = ideaLogger;
        _operationQueue = operationQueue;
        _sync = sync;
        _applier = applier;
        _pendingIdeas = pendingIdeas;
        _conversationService = conversationService;
        _subActivityService = subActivityService;
        _audioLibService = audioLibService;
        _dailyLoginPrompts = dailyLoginPrompts;
        _dailyChecks = dailyChecks;
        _moneyManagement = moneyManagement;
        _recurringExpenditureService = recurringExpenditureService;
        _designationService = designationService;
        _listsService = listsService;
        _commandsCasino = commandsCasino;
        _routineService = routineService;
        _deadlineService = deadlineService;
        _dailyDeadlineService = dailyDeadlineService;
        _featService = featService;
        _resetTime = resetTime;
        _motivationService = motivationService;
        _allowanceService = allowanceService;
        _postponedTaskService = postponedTaskService;
        _quickAccessService = quickAccessService;
        _customGames = customGames;
        _openAIKeyService = openAIKeyService;
        _openAIImageService = openAIImageService;
        _ownerMode = ownerMode;
        _websiteProjects = websiteProjects;
        _websiteIdeas = websiteIdeas;
        _assetLibraryService = assetLibraryService;
        _assetThumbnailService = assetThumbnailService;
        _popupPreferences = popupPreferences;
        _homeQuickAccess = homeQuickAccess;
        _buttonVisibility = buttonVisibility;
        _privacyMode = privacyMode;
        _deviceMode = deviceMode;
        _emotionService = emotionService;
        _statTracker = statTracker;
        _resetEnforcerService = resetEnforcerService;

        _secondaryQueueToolbarItem = new ToolbarItem
        {
            Text = "⋮",
            Order = ToolbarItemOrder.Secondary,
            Priority = 0
        };
        _secondaryQueueToolbarItem.Clicked += OnSecondaryQueueToolbarClicked;

        Title = "Bannister";


        BuildUI();
        _ = RefreshOwnerModeUiAsync();
    }

    private void BuildUI()
    {
        var mainGrid = new Grid();

        // Main Content ScrollView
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
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 8
        };

        var headerLabel = (new Label
        {
            Text = "Home",
            FontSize = 28,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
        Grid.SetColumn(headerLabel, 0);
        headerGrid.Children.Add(headerLabel);

        _displayModeBtn = (new Button
        {
            Text = "\u26A1 All",
            FontSize = 12,
            BackgroundColor = Colors.Transparent,
            BorderWidth = 1,
            CornerRadius = 8,
            HeightRequest = 44,
            WidthRequest = 90,
            Padding = new Thickness(6, 0),
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Button.BorderColorProperty, ThemeKey.Accent).ThemeColor(Button.TextColorProperty, ThemeKey.Accent);
        _displayModeBtn.Clicked += async (_, _) =>
            await CycleDisplayModeAsync();
        Grid.SetColumn(_displayModeBtn, 1);
        headerGrid.Children.Add(_displayModeBtn);

        _quickAccessBtn = (new Button
        {
            Text = "⋮",
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 22,
            WidthRequest = 44,
            HeightRequest = 44,
            Padding = new Thickness(0),
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _quickAccessBtn.Clicked += OnQuickAccessClicked;
        Grid.SetColumn(_quickAccessBtn, 2);
        headerGrid.Children.Add(_quickAccessBtn);

        _secondaryQueueActionsBtn = (new Button
        {
            Text = "⋮",
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 22,
            WidthRequest = 44,
            HeightRequest = 44,
            Padding = new Thickness(0),
            VerticalOptions = LayoutOptions.Center,
            IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _secondaryQueueActionsBtn.Clicked += OnSecondaryQueueActionsClicked;
        Grid.SetColumn(_secondaryQueueActionsBtn, 3);
        headerGrid.Children.Add(_secondaryQueueActionsBtn);

        var btnHomeMenu = (new Button
        {
            Text = "⋮",
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 22,
            WidthRequest = 44,
            HeightRequest = 44,
            Padding = new Thickness(0),
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnHomeMenu.Clicked += OnHomeMenuClicked;
        Grid.SetColumn(btnHomeMenu, 4);
        headerGrid.Children.Add(btnHomeMenu);

        mainStack.Children.Add(headerGrid);

        _lblWelcome = (new Label
        {
            Text = "Welcome, user"
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
        mainStack.Children.Add(_lblWelcome);

        // Build all navigation buttons, then sort alphabetically before adding
        var navButtons = new List<(string sortKey, Button btn)>();

        _btnAllowances = CreateButton("Allowances", ThemeKey.HighlightTeal, ThemeKey.HighlightTealText);
        _btnAllowances.Clicked += OnAllowancesClicked;
        navButtons.Add(("Allowances", _btnAllowances));

        _btnCalendar = CreateButton("📅 Calendar", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        _btnCalendar.Clicked += OnCalendarClicked;
        navButtons.Add(("Calendar", _btnCalendar));

        _btnCharts = CreateButton("📊 Charts", ThemeKey.InfoBackground, ThemeKey.InfoText);
        _btnCharts.Clicked += OnChartsClicked;
        navButtons.Add(("Charts", _btnCharts));

        _btnProgress = CreateButton(" Progress", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        _btnProgress.Clicked += OnProgressClicked;
        navButtons.Add(("Progress", _btnProgress));

        _btnCommandsCasino = CreateButton("Commands Casino", ThemeKey.WarningBackground, ThemeKey.WarningText);
        _btnCommandsCasino.Clicked += OnCommandsCasinoClicked;
        navButtons.Add(("Commands Casino", _btnCommandsCasino));

        _btnConversationPractice = CreateButton("💬 Conversation Practice", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        _btnConversationPractice.Clicked += OnConversationPracticeClicked;
        navButtons.Add(("Conversation Practice", _btnConversationPractice));

        _btnCompanions = CreateButton("The Context Game", ThemeKey.HighlightIndigo, ThemeKey.HighlightVioletText);
        _btnCompanions.Clicked += OnCompanionsClicked;
        navButtons.Add(("Companions", _btnCompanions));

        _btnCustomGames = CreateButton("🎲 Custom Games", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        _btnCustomGames.Clicked += OnCustomGamesClicked;
        navButtons.Add(("Custom Games", _btnCustomGames));

        _btnCountdowns = CreateButton("⏳ Countdowns (0)", ThemeKey.HighlightIndigo, ThemeKey.InfoText);
        _btnCountdowns.Clicked += OnCountdownsClicked;
        navButtons.Add(("Countdowns", _btnCountdowns));

        _btnDatabases = CreateButton("🗄️ Databases", ThemeKey.NeutralButtonBackground, ThemeKey.CardText2);
        _btnDatabases.Clicked += OnDatabasesClicked;
        navButtons.Add(("Databases", _btnDatabases));

        _btnDeadlines = CreateButton("Deadlines", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        _btnDeadlines.Clicked += OnDeadlinesClicked;
        navButtons.Add(("Deadlines", _btnDeadlines));

        _btnDevWorkflow = CreateButton("Dev Workflow", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        _btnDevWorkflow.Clicked += OnDevWorkflowClicked;
        navButtons.Add(("Dev Workflow", _btnDevWorkflow));

        _btnDailyDeadlines = CreateButton("Daily Deadlines", ThemeKey.WarningBackground, ThemeKey.WarningText);
        _btnDailyDeadlines.Clicked += OnDailyDeadlinesClicked;
        navButtons.Add(("Daily Deadlines", _btnDailyDeadlines));

        _btnDailyChampions = CreateButton("Dates Competition", ThemeKey.HighlightYellow, ThemeKey.WarningText);
        _btnDailyChampions.Clicked += OnDailyChampionsClicked;
        navButtons.Add(("Dates Competition", _btnDailyChampions));

        _btnMotivation = CreateButton("Motivation", ThemeKey.WarningBackground, ThemeKey.WarningText);
        _btnMotivation.Clicked += OnMotivationClicked;
        navButtons.Add(("Motivation", _btnMotivation));

        _btnDesignations = CreateButton("Designations", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        _btnDesignations.Clicked += OnDesignationsClicked;
        navButtons.Add(("Designations", _btnDesignations));

        _btnDiscipline = CreateButton("Discipline");
        _btnDiscipline.Clicked += OnDisciplineClicked;
        navButtons.Add(("Discipline", _btnDiscipline));

        _btnDragons = CreateButton("🐉 Dragons (0)", ThemeKey.CardBackground, ThemeKey.HighlightIndigoText);
        _btnDragons.Clicked += OnDragonsClicked;
        navButtons.Add(("Dragons", _btnDragons));

        _btnEmotionalManagement = CreateButton("\U0001F9E0 Emotional Management", ThemeKey.WarningBackground, ThemeKey.WarningText);
        _btnEmotionalManagement.Clicked += OnEmotionalManagementClicked;
        navButtons.Add(("Emotional Management", _btnEmotionalManagement));

        _btnGames = CreateButton("🎮 Games (0)", ThemeKey.CardBackground, ThemeKey.HighlightIndigoText, 56, true);
        _btnGames.Clicked += OnGamesClicked;
        navButtons.Add(("Games", _btnGames));

        _btnNewHabits = CreateButton("🌱 Habits", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        _btnNewHabits.Clicked += OnNewHabitsClicked;
        navButtons.Add(("Habits", _btnNewHabits));

        _btnIdeas = CreateButton("💡 Ideas", ThemeKey.HighlightYellow, ThemeKey.WarningText);
        _btnIdeas.Clicked += OnIdeasClicked;
        navButtons.Add(("Ideas", _btnIdeas));

        _btnImageProduction = CreateButton("🎨 Image Production", ThemeKey.HighlightPink, ThemeKey.ErrorText);
        _btnImageProduction.Clicked += OnImageProductionClicked;
        navButtons.Add(("Image Production", _btnImageProduction));

        _btnImageEdit = CreateButton("Image Edit", ThemeKey.HighlightTeal, ThemeKey.HighlightTealText);
        _btnImageEdit.Clicked += OnImageEditClicked;
        navButtons.Add(("Image Edit", _btnImageEdit));

        _btnImageGeneration = CreateButton("Image Generation", ThemeKey.HighlightPink, ThemeKey.HighlightPinkText);
        _btnImageGeneration.Clicked += OnImageGenerationClicked;
        navButtons.Add(("Image Generation", _btnImageGeneration));

        _btnLearning = CreateButton("📚 Learning (Books & Videos)", ThemeKey.HighlightPink, ThemeKey.HighlightPinkText);
        _btnLearning.Clicked += OnLearningClicked;
        navButtons.Add(("Learning", _btnLearning));

        _btnLists = CreateButton("Lists", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        _btnLists.Clicked += OnListsClicked;
        navButtons.Add(("Lists", _btnLists));

        _btnJournal = CreateButton(
            "Journal",
            ThemeKey.HighlightYellow,
            ThemeKey.WarningText);
        _btnJournal.Clicked += OnJournalClicked;
        navButtons.Add(("Journal", _btnJournal));

        _btnLifePaths = CreateButton(
            "Life Paths",
            ThemeKey.HighlightIndigo,
            ThemeKey.HighlightIndigoText);
        _btnLifePaths.Clicked += OnLifePathsClicked;
        navButtons.Add(("Life Paths", _btnLifePaths));

        _btnMoneyManagement = CreateButton("Money Management", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        _btnMoneyManagement.Clicked += OnMoneyManagementClicked;
        navButtons.Add(("Money Management", _btnMoneyManagement));

        _btnMusicProduction = CreateButton("Music Production", ThemeKey.HighlightIndigo, ThemeKey.HighlightIndigoText);
        _btnMusicProduction.Clicked += OnMusicProductionClicked;
        navButtons.Add(("Music Production", _btnMusicProduction));

        _btnOrganization = CreateButton("️ Organization", ThemeKey.SuccessBackground, ThemeKey.SuccessText);
        _btnOrganization.Clicked += OnOrganizationClicked;
        navButtons.Add(("Organization", _btnOrganization));

        _btnPrompts = CreateButton("✨ Prompts", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        _btnPrompts.Clicked += OnPromptsClicked;
        navButtons.Add(("Prompts", _btnPrompts));

        _btnSettings = CreateButton("⚙️ Settings", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
        _btnSettings.Clicked += OnSettingsClicked;
        navButtons.Add(("Settings", _btnSettings));

        _btnStatsTracker = CreateButton("\U0001F4CA Stats Tracker", ThemeKey.InfoBackground, ThemeKey.InfoText);
        _btnStatsTracker.Clicked += OnStatsTrackerClicked;
        navButtons.Add(("Stats Tracker", _btnStatsTracker));

        _btnStoryProduction = CreateButton("🎬 Story Production", ThemeKey.HighlightYellow, ThemeKey.WarningText);
        _btnStoryProduction.Clicked += OnStoryProductionClicked;
        navButtons.Add(("Story Production", _btnStoryProduction));

        _btnStreaks = CreateButton("🔥 Streaks (0 active)", ThemeKey.WarningBackground, ThemeKey.WarningText);
        _btnStreaks.Clicked += OnStreaksClicked;
        navButtons.Add(("Streaks", _btnStreaks));

        _btnSubActivities = CreateButton("🔢 SubActivities", ThemeKey.HighlightTeal, ThemeKey.HighlightTealText);
        _btnSubActivities.Clicked += OnSubActivitiesClicked;
        navButtons.Add(("SubActivities", _btnSubActivities));

        _btnTasks = CreateButton("📋 Tasks", ThemeKey.InfoBackground, ThemeKey.InfoText);
        _btnTasks.Clicked += OnTasksClicked;
        navButtons.Add(("Tasks", _btnTasks));

        _btnToBeTested = CreateButton("To Be Tested", ThemeKey.HighlightYellow, ThemeKey.WarningText);
        _btnToBeTested.Clicked += OnToBeTestedClicked;
        navButtons.Add(("To Be Tested", _btnToBeTested));

        _btnVideoProduction = CreateButton("Video Production", ThemeKey.HighlightPink, ThemeKey.HighlightPinkText);
        _btnVideoProduction.Clicked += OnVideoProductionClicked;
        navButtons.Add(("Video Production", _btnVideoProduction));

        _btnVideoEditing = CreateButton("Video Editing", ThemeKey.HighlightTeal, ThemeKey.HighlightTealText);
        _btnVideoEditing.Clicked += OnVideoEditingClicked;
        navButtons.Add(("Video Editing", _btnVideoEditing));

        _btnAudioLibrary = CreateButton("🔊 Audio Library", ThemeKey.HighlightViolet, ThemeKey.HighlightVioletText);
        _btnAudioLibrary.Clicked += OnAudioLibraryClicked;
        navButtons.Add(("Audio Library", _btnAudioLibrary));

        _btnWebsiteBuilder = CreateButton("Website Builder", ThemeKey.HighlightIndigo, ThemeKey.InfoText);
        _btnWebsiteBuilder.Clicked += OnWebsiteBuilderClicked;
        navButtons.Add(("Website Builder", _btnWebsiteBuilder));

        _btnZeroCounts = CreateButton("Zero Counts", ThemeKey.HighlightTeal, ThemeKey.HighlightTealText);
        _btnZeroCounts.Clicked += OnZeroCountsClicked;
        navButtons.Add(("Zero Counts", _btnZeroCounts));

        _btnFileSorter = CreateButton("File Sorter", ThemeKey.HighlightTeal, ThemeKey.HighlightTealText);
        _btnFileSorter.Clicked += OnFileSorterClicked;
        navButtons.Add(("File Sorter", _btnFileSorter));

        _allHomeNavButtons = navButtons
            .Select(item => new HomeNavButton(item.sortKey, item.btn))
            .ToList();
        AllButtonIds = _allHomeNavButtons.Select(b => b.Id).ToList();
        _homeNavButtons = GetVisibleHomeNavButtons();

        _buttonSectionsStack = new VerticalStackLayout
        {
            Spacing = 10,
            Margin = new Thickness(0, 16, 0, 0)
        };
        mainStack.Children.Add(_buttonSectionsStack);
        RefreshButtonsLayout();

        // Logout (always last)
        var btnLogout = CreateButton("Logout", ThemeKey.CardBackground, ThemeKey.CardText1);
        btnLogout.Margin = new Thickness(0, 16, 0, 0);
        btnLogout.Clicked += OnLogoutClicked;
        mainStack.Children.Add(btnLogout);
        mainStack.Children.Add(CreateOwnerModeSection());

        scrollView.Content = mainStack;
        mainGrid.Children.Add(scrollView);

        // Loading Overlay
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
        }).ThemeColor(ActivityIndicator.ColorProperty, ThemeKey.HighlightIndigoText));

        _loadingOverlayLabel = (new Label
        {
            Text = "Loading...",
            FontSize = 16,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        loadingStack.Children.Add(_loadingOverlayLabel);

        _loadingOverlay.Children.Add((new Frame
        {
            CornerRadius = 12,
            Padding = 24,
            WidthRequest = 280,
            HasShadow = true,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            Content = loadingStack
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));
        mainGrid.Children.Add(_loadingOverlay);

        Content = mainGrid;
    }

    private Label CreateSectionLabel(string text)
    {
        return (new Label
        {
            Text = text,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 16, 0, 8)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
    }

    private Button CreateButton(string text) =>
        CreateButton(
            text,
            ThemeKey.HighlightIndigo,
            ThemeKey.HighlightIndigoText);

    private Button CreateButton(string text, ThemeKey bgColor, ThemeKey textColor, int height = 48, bool bold = true)
    {
        return (new Button
        {
            Text = text,
            CornerRadius = 8,
            HeightRequest = height,
            FontSize = bold && height > 48 ? 18 : 16,
            FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None
        }).ThemeColor(VisualElement.BackgroundColorProperty, bgColor).ThemeColor(Button.TextColorProperty, textColor);
    }

    private View CreateOwnerModeSection()
    {
        _ownerModeStatusLabel = (new Label
        {
            Text = "Owner Mode: Locked",
            FontSize = 13,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);

        _lockOwnerModeButton = (new Button
        {
            Text = "Lock Owner Mode",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _lockOwnerModeButton.Clicked += async (_, _) => await LockOwnerModeAsync();

        var statusGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 10
        };
        statusGrid.Add(_ownerModeStatusLabel, 0, 0);
        statusGrid.Add(_lockOwnerModeButton, 1, 0);

        var versionLabel = (new Label
        {
            Text = $"Bannister v{AppInfo.Current.VersionString}",
            FontSize = 12,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigo, ThemeKey.PageText3);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await HandleOwnerModeVersionTapAsync();
        versionLabel.GestureRecognizers.Add(tap);

        return new VerticalStackLayout
        {
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
            Children =
            {
                statusGrid,
                versionLabel
            }
        };
    }

    private List<HomeNavButton> GetVisibleHomeNavButtons()
    {
        return _allHomeNavButtons
            .Where(button => _isOwnerModeUnlocked || button.Id != "Image Generation")
            .ToList();
    }

    private async Task RefreshOwnerModeUiAsync()
    {
        _isOwnerModeUnlocked = await _ownerMode.IsUnlockedAsync();
        _homeNavButtons = GetVisibleHomeNavButtons();

        if (_ownerModeStatusLabel != null)
        {
            _ownerModeStatusLabel.Text = _isOwnerModeUnlocked
                ? "Owner Mode: Unlocked"
                : "Owner Mode: Locked";
            _ownerModeStatusLabel.ThemeColor(Label.TextColorProperty, _isOwnerModeUnlocked ? ThemeKey.SuccessBackground : ThemeKey.NeutralButtonText, ThemeKey.PageText1);
        }

        if (_lockOwnerModeButton != null)
            _lockOwnerModeButton.IsVisible = _isOwnerModeUnlocked;

        if (_secondaryQueueActionsBtn != null)
            _secondaryQueueActionsBtn.IsVisible = _isOwnerModeUnlocked && _deviceMode.IsReadOnly;

        bool showSecondaryToolbar = _deviceMode.IsReadOnly;
        if (showSecondaryToolbar && !ToolbarItems.Contains(_secondaryQueueToolbarItem))
            ToolbarItems.Add(_secondaryQueueToolbarItem);
        else if (!showSecondaryToolbar && ToolbarItems.Contains(_secondaryQueueToolbarItem))
            ToolbarItems.Remove(_secondaryQueueToolbarItem);

        RefreshButtonsLayout();
    }

    private void OnOwnerModeStateChanged(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_isHomeVisible) await RefreshOwnerModeUiAsync();
        });
    }

    private async Task HandleOwnerModeVersionTapAsync()
    {
        var now = DateTime.UtcNow;
        if (_ownerModeTapCount == 0 || (now - _ownerModeFirstTapAt).TotalSeconds > 3)
        {
            _ownerModeFirstTapAt = now;
            _ownerModeTapCount = 1;
            return;
        }

        _ownerModeTapCount++;
        if (_ownerModeTapCount < 7)
            return;

        _ownerModeTapCount = 0;
        _ownerModeFirstTapAt = DateTime.MinValue;
        await ShowOwnerModeUnlockPromptAsync();
    }

    private async Task ShowOwnerModeUnlockPromptAsync()
    {
        var passphrase = await OwnerPassphrasePromptPage.ShowAsync(Navigation);
        if (passphrase == null)
            return;

        if (await _ownerMode.TryUnlockAsync(passphrase))
        {
            await DisplayAlert("Owner Mode", "Owner Mode unlocked.", "OK");
            await RefreshOwnerModeUiAsync();
        }
        else
        {
            await DisplayAlert("Owner Mode", "Incorrect passphrase.", "OK");
        }
    }

    private async Task LockOwnerModeAsync()
    {
        await _ownerMode.LockAsync();
        await RefreshOwnerModeUiAsync();
    }

    private string GetPromptWrapLastInputKey(int actionId) => $"prompt_wrap_last_input_{_auth.CurrentUsername}_{actionId}";

    private HashSet<string> GetQuickAccessButtons()
    {
        return _quickAccessCache;
    }

    private async void ToggleQuickAccess(string buttonId)
    {
        await _homeQuickAccess.TogglePinAsync(
            _auth.CurrentUsername, buttonId);
        _quickAccessCache = await _homeQuickAccess
            .GetPinnedButtonsAsync(_auth.CurrentUsername, AllButtonIds);
        RefreshButtonsLayout();
    }

    private void RefreshButtonsLayout()
    {
        if (_buttonSectionsStack == null || _homeNavButtons.Count == 0)
        {
            return;
        }

        _buttonSectionsStack.Children.Clear();
        var quickAccess = GetQuickAccessButtons();
        var sortedButtons = _homeNavButtons
            .OrderBy(button => button.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _buttonSectionsStack.Children.Add(CreateButtonSectionHeader("Quick Access"));

        var quickButtons = sortedButtons
            .Where(button => quickAccess.Contains(button.Id))
            .ToList();

        if (quickButtons.Count == 0)
        {
            _buttonSectionsStack.Children.Add((new Label
            {
                Text = "Use the three-dot menu (⋮) on any button below to add it here.",
                FontSize = 13,
                Margin = new Thickness(0, -4, 0, 8)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigo, ThemeKey.PageText1));
        }
        else
        {
            foreach (var button in quickButtons)
            {
                bool isSettings = button.Id.Equals("Settings",
                    StringComparison.OrdinalIgnoreCase);
                if (!isSettings &&
                    !_enabledButtonsCache.Contains(button.Id))
                    continue;
                _buttonSectionsStack.Children.Add(CreateNavButtonWrapper(button, quickAccess.Contains(button.Id)));
            }
        }

        _buttonSectionsStack.Children.Add(CreateButtonSectionHeader("All Buttons"));

        foreach (var range in new[] { "A-E", "F-J", "K-O", "P-T", "U-Z" })
        {
            var groupButtons = sortedButtons
                .Where(button => GetButtonRange(button.Id) == range)
                .ToList();

            if (groupButtons.Count == 0)
            {
                continue;
            }

            _buttonSectionsStack.Children.Add(CreateButtonRangeHeader(range));
            foreach (var button in groupButtons)
            {
                bool isSettings = button.Id.Equals("Settings",
                    StringComparison.OrdinalIgnoreCase);
                if (!isSettings &&
                    !_enabledButtonsCache.Contains(button.Id))
                    continue;
                _buttonSectionsStack.Children.Add(CreateNavButtonWrapper(button, quickAccess.Contains(button.Id)));
            }
        }
    }

    private Label CreateButtonSectionHeader(string text)
    {
        return (new Label
        {
            Text = text,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 10, 0, 2)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
    }

    private Label CreateButtonRangeHeader(string text)
    {
        return (new Label
        {
            Text = text,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(2, 8, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigo, ThemeKey.PageText1);
    }

    private View CreateNavButtonWrapper(HomeNavButton navButton, bool isQuickAccess)
    {
        var source = navButton.SourceButton;
        var button = CreateButton(
            source.Text,
            ThemeKey.HighlightIndigo,
            ThemeKey.HighlightIndigoText,
            (int)source.HeightRequest,
            source.FontAttributes.HasFlag(FontAttributes.Bold))
            .CopyThemeColorsFrom(source, VisualElement.BackgroundColorProperty, Button.TextColorProperty);
        button.Clicked += GetHomeNavClickedHandler(navButton.Id);

        var menuButton = (new Button
        {
            Text = "⋮",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            WidthRequest = 34,
            HeightRequest = 34,
            Padding = new Thickness(0),
            CornerRadius = 17,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, 7, 7, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        menuButton.Clicked += async (_, _) => await ShowQuickAccessMenuAsync(navButton.Id, isQuickAccess);

        var wrapper = new Grid();
        wrapper.Children.Add(button);
        wrapper.Children.Add(menuButton);
        return wrapper;
    }

    private async Task ShowQuickAccessMenuAsync(string buttonId, bool isQuickAccess)
    {
        string option = isQuickAccess ? "Remove from Quick Access" : "Add to Quick Access";
        string action = await DisplayActionSheet(buttonId, "Cancel", null, option);
        if (action == option)
        {
            ToggleQuickAccess(buttonId);
        }
    }

    private string GetButtonRange(string buttonId)
    {
        char first = buttonId.FirstOrDefault(c => char.IsLetter(c));
        if (first == default)
        {
            return "U-Z";
        }

        first = char.ToUpperInvariant(first);
        if (first <= 'E') return "A-E";
        if (first <= 'J') return "F-J";
        if (first <= 'O') return "K-O";
        if (first <= 'T') return "P-T";
        return "U-Z";
    }

    private EventHandler GetHomeNavClickedHandler(string buttonId)
    {
        return buttonId switch
        {
            "Allowances" => OnAllowancesClicked,
            "Audio Library" => OnAudioLibraryClicked,
            "Calendar" => OnCalendarClicked,
            "Charts" => OnChartsClicked,
            "Progress" => OnProgressClicked,
            "Commands Casino" => OnCommandsCasinoClicked,
            "Conversation Practice" => OnConversationPracticeClicked,
            "Companions" => OnCompanionsClicked,
            "Custom Games" => OnCustomGamesClicked,
            "Countdowns" => OnCountdownsClicked,
            "Databases" => OnDatabasesClicked,
            "Deadlines" => OnDeadlinesClicked,
            "Dev Workflow" => OnDevWorkflowClicked,
            "Daily Deadlines" => OnDailyDeadlinesClicked,
            "Dates Competition" => OnDailyChampionsClicked,
            "Motivation" => OnMotivationClicked,
            "Designations" => OnDesignationsClicked,
            "Discipline" => OnDisciplineClicked,
            "Dragons" => OnDragonsClicked,
            "Emotional Management" => OnEmotionalManagementClicked,
            "File Sorter" => OnFileSorterClicked,
            "Games" => OnGamesClicked,
            "Habits" => OnNewHabitsClicked,
            "Ideas" => OnIdeasClicked,
            "Image Edit" => OnImageEditClicked,
            "Image Generation" => OnImageGenerationClicked,
            "Image Production" => OnImageProductionClicked,
            "Learning" => OnLearningClicked,
            "Lists" => OnListsClicked,
            "Journal" => OnJournalClicked,
            "Life Paths" => OnLifePathsClicked,
            "Money Management" => OnMoneyManagementClicked,
            "Music Production" => OnMusicProductionClicked,
            "Organization" => OnOrganizationClicked,
            "Prompts" => OnPromptsClicked,
            "Settings" => OnSettingsClicked,
            "Stats Tracker" => OnStatsTrackerClicked,
            "Story Production" => OnStoryProductionClicked,
            "Streaks" => OnStreaksClicked,
            "SubActivities" => OnSubActivitiesClicked,
            "Tasks" => OnTasksClicked,
            "To Be Tested" => OnToBeTestedClicked,
            "Video Editing" => OnVideoEditingClicked,
            "Video Production" => OnVideoProductionClicked,
            "Website Builder" => OnWebsiteBuilderClicked,
            "Zero Counts" => OnZeroCountsClicked,
            _ => (_, _) => { }
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        System.Diagnostics.Debug.WriteLine($"[HomePage] OnAppearing fired, sequence-running={_homePromptSequenceRunning}, run-id-before={_homePromptRunId}, is-visible-before={_isHomeVisible}");
        if (!_isHomeVisible) _ownerMode.StateChanged += OnOwnerModeStateChanged;
        _isHomeVisible = true;
        await RefreshOwnerModeUiAsync();

        var currentMode = _privacyMode.GetDisplayMode(
            _auth.CurrentUsername);
        UpdateModeVisuals(currentMode);

        // Clear Learning's "last filter" keys whenever the user returns to Home.
        // The next LearningPage entry will fall back to the user's saved learning_default_* filters.
        await ClearLearningLastFiltersAsync();

        if (_homePromptSequenceRunning)
        {
            System.Diagnostics.Debug.WriteLine($"[HomePage] OnAppearing returning because prompt sequence is already running, run-id={_homePromptRunId}");
            return;
        }

        _homePromptSequenceRunning = true;
        int promptRunId = ++_homePromptRunId;
        System.Diagnostics.Debug.WriteLine($"[HomePage] OnAppearing started prompt sequence, promptRunId={promptRunId}");

        try
        {
            // Auto-backup on login
            await _backup.AutoBackupAsync("login");
            if (!IsHomePromptRunActive(promptRunId)) return;

            _loadingOverlay.IsVisible = false;

            _lblWelcome.Text = $"Welcome, {_auth.CurrentUsername}";

            // Migrate from Preferences on first load (one-time)
            string legacyPref = Preferences.Default.Get(
                $"home_quick_access_{_auth.CurrentUsername}", "");
            string normalizedLegacyPref = string.Join(",",
                legacyPref.Split(',', StringSplitOptions.RemoveEmptyEntries |
                                      StringSplitOptions.TrimEntries)
                    .Select(id => id.Equals("Video Generation",
                        StringComparison.OrdinalIgnoreCase)
                        ? "Video Production"
                        : id)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
            if (!string.Equals(legacyPref, normalizedLegacyPref,
                    StringComparison.Ordinal))
            {
                Preferences.Default.Set(
                    $"home_quick_access_{_auth.CurrentUsername}",
                    normalizedLegacyPref);
            }
            await _homeQuickAccess.MigrateFromPreferencesAsync(
                _auth.CurrentUsername, normalizedLegacyPref);

            // Load pinned buttons from SQLite
            _quickAccessCache = await _homeQuickAccess
                .GetPinnedButtonsAsync(
                    _auth.CurrentUsername,
                    AllButtonIds);

            _enabledButtonsCache = await _buttonVisibility
                .GetEnabledButtonsAsync(
                    _auth.CurrentUsername,
                    AllButtonIds);
            RefreshButtonsLayout();

            await LoadDataAsync();
            if (!IsHomePromptRunActive(promptRunId)) return;
            // Let UI fully render before showing prompts
            await Task.Delay(800);
            if (!IsHomePromptRunActive(promptRunId)) return;
            bool homePromptShown = await ShowHomePromptManagerIfNeededAsync(promptRunId);
            if (!IsHomePromptRunActive(promptRunId)) return;
            if (!homePromptShown)
            {
                await CheckAndShowHabitScoldingPopupAsync();
                if (!IsHomePromptRunActive(promptRunId)) return;
            }

            // Life path check-ins now handled by HomePromptDefinition
            // entries in CreateHomePromptDefinitionsAsync().

            if (!_introChecked)
            {
                _introChecked = true;

                if (!await HasSeenIntroAsync())
                {
                    await ShowWelcomePageVisibilityOverlayAsync();
                    await DisplayAlert(
                        "Page Visibility",
                        "You can change page visibility anytime in Settings → Page Visibility",
                        "OK");
                    bool goToDiet = await DisplayAlert(
                        "Get Started",
                        "A Diet game has been created for you. Want to go in now?",
                        "Go to Diet",
                        "Skip");
                    if (goToDiet)
                        await NavigateToGameWithCatchUpAsync("diet");
                }
            }

            // Check if unencrypted legacy database file still exists
            await CheckLegacyUnencryptedDbAsync();

            _ = CheckQueuedOperationsPromptAsync();
        }
        finally
        {
            _homePromptSequenceRunning = false;
            System.Diagnostics.Debug.WriteLine($"[HomePage] OnAppearing prompt sequence finished/reset, promptRunId={promptRunId}, current-run-id={_homePromptRunId}, is-visible={_isHomeVisible}");
        }
    }

    private async Task RunLifePathCheckInPromptsAsync()
    {
        try
        {
            var deviceRole = _deviceMode.IsReadOnly
                ? "secondary" : "primary";
            if (!await _popupPreferences.IsEnabledAsync(
                    _auth.CurrentUsername,
                    "life_path_checkin",
                    deviceRole))
                return;
            if (await _popupPreferences.IsSeenTodayAsync(
                    _auth.CurrentUsername,
                    "life_path_checkin"))
                return;

            var lifePathService = Application.Current?.Handler
                ?.MauiContext?.Services
                .GetService<LifePathService>();
            if (lifePathService == null) return;

            var username = _auth.CurrentUsername;
            if (string.IsNullOrWhiteSpace(username)) return;

            var allBlocks = await lifePathService
                .GetAllBlocksAsync(username);
            var toPrompt = allBlocks
                .Where(b => b.HomePromptEnabled &&
                    !b.EndDate.HasValue)
                .ToList();

            foreach (var block in toPrompt)
            {
                int days = (int)(DateTime.Now - block.StartDate).TotalDays;
                string dayStr = days == 1 ? "1 day" : $"{days} days";
                bool ongoing = await DisplayAlert(
                    "Focus Check-in",
                    $"\"{block.Label}\"\n\n" +
                    $"Started {block.StartDate:dd MMM yyyy} ({dayStr} ago)\n\n" +
                    "Is this focus still ongoing?",
                    "Still Ongoing", "Direction Deviated");

                if (!ongoing)
                {
                    block.EndDate = DateTime.Today;
                    await lifePathService.UpdateAsync(block);
                }
            }

            if (toPrompt.Count > 0)
                await _popupPreferences.SetSeenTodayAsync(
                    _auth.CurrentUsername,
                    "life_path_checkin",
                    true);
        }
        catch { }
    }

    private async Task ClearLearningLastFiltersAsync()
    {
        var username = _auth?.CurrentUsername;
        if (string.IsNullOrWhiteSpace(username)) return;

        var categoryKey = $"learning_last_category_{username}";
        var statusKey = $"learning_last_status_{username}";

        try
        {
            SecureStorage.Remove(categoryKey);
            SecureStorage.Remove(statusKey);
        }
        catch
        {
            try { await SecureStorage.SetAsync(categoryKey, ""); } catch { }
            try { await SecureStorage.SetAsync(statusKey, ""); } catch { }
        }

        await Task.CompletedTask;
    }

    protected override void OnDisappearing()
    {
        System.Diagnostics.Debug.WriteLine($"[HomePage] OnDisappearing fired, sequence-running={_homePromptSequenceRunning}, run-id={_homePromptRunId}, is-visible-before={_isHomeVisible}");
        _isHomeVisible = false;
        _ownerMode.StateChanged -= OnOwnerModeStateChanged;
        base.OnDisappearing();
    }

    private bool IsHomePromptRunActive(int promptRunId)
    {
        return _isHomeVisible && promptRunId == _homePromptRunId;
    }

    protected override bool OnBackButtonPressed()
    {
        return _loadingOverlay.IsVisible || base.OnBackButtonPressed();
    }

    private async Task CheckQueuedOperationsPromptAsync()
    {
        if (_db.IsReadOnly) return;
        if (_queueCheckCompleted) return;
        if (IsQueuePromptSnoozed()) return;

        _queueCheckCompleted = true;

        List<QueuedOperation> operations;
        try
        {
            operations = await _sync.DownloadQueueAsync();
        }
        catch
        {
            return;
        }

        if (operations.Count == 0) return;

        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var action = await DisplayActionSheet(
                $"Apply {operations.Count} queued operations?",
                null,
                null,
                "Apply now",
                "Remind me later",
                "Don't remind me until...");

            switch (action)
            {
                case "Apply now":
                    await Navigation.PushAsync(new QueuedOperationsPage(
                        _sync,
                        _applier,
                        _db,
                        _auth,
                        _activities,
                        _games,
                        _pendingIdeas,
                        _operationQueue));
                    break;
                case "Don't remind me until...":
                    var selectedDate = await QueueSnoozeDatePage.ShowAsync(Navigation);
                    if (selectedDate.HasValue)
                    {
                        Preferences.Default.Set(
                            QueuePromptSnoozedUntilKey,
                            selectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    }
                    break;
            }
        });
    }

    private static bool IsQueuePromptSnoozed()
    {
        if (!Preferences.Default.ContainsKey(QueuePromptSnoozedUntilKey))
            return false;

        var raw = Preferences.Default.Get(QueuePromptSnoozedUntilKey, "");
        return DateTime.TryParseExact(
                raw,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var snoozeDate) &&
            DateTime.Today < snoozeDate;
    }

    private async Task ApplyQueuedOperationsFromHomeAsync(List<QueuedOperation> operations)
    {
        try
        {
            ShowHomeOverlay("Applying queued operations...");
            var result = await _applier.ApplyAllAsync(operations);

            _loadingOverlayLabel.Text = "Clearing server...";
            var clearResult = await _sync.ClearAppliedFromServerAsync(result.UuidsToClear);
            if (!clearResult.Success)
                throw new InvalidOperationException(clearResult.Message);

            Preferences.Default.Remove(QueuePromptSnoozedUntilKey);
            HideHomeOverlay();

            await DisplayAlert(
                "Queue Applied",
                $"Applied {result.AppliedCount}, skipped {result.SkippedCount} (already applied), failed {result.FailedCount}. Cleared from server.",
                "OK");
        }
        catch (Exception ex)
        {
            HideHomeOverlay();
            await DisplayAlert("Apply Failed", ex.Message, "OK");
        }
    }

    private void ShowHomeOverlay(string status)
    {
        _loadingOverlayLabel.Text = status;
        _loadingOverlay.IsVisible = true;
    }

    private void HideHomeOverlay()
    {
        _loadingOverlay.IsVisible = false;
    }

    private async Task<bool> ShowHomePromptManagerIfNeededAsync(int promptRunId)
    {
        try
        {
            var username = _auth.CurrentUsername;
            if (!string.IsNullOrWhiteSpace(username))
            {
                var deviceRole = _deviceMode.IsReadOnly ? "secondary" : "primary";
                if (!await _popupPreferences.IsEnabledAsync(username, "pending_prompts", deviceRole))
                    return false;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking pending prompts popup preference: {ex.Message}");
        }

        bool promptShown = false;
        while (IsHomePromptRunActive(promptRunId))
        {
            var pendingPrompts = await GetPendingHomePromptDefinitionsAsync(promptRunId);
            if (pendingPrompts.Count == 0)
                return promptShown;

            var result = await HomePromptManagerPage.ShowAsync(Navigation, pendingPrompts);
            promptShown = true;
            if (result == null)
                return true;

            if (!IsHomePromptRunActive(promptRunId))
                return true;

            if (result.Action == HomePromptManagerResult.AddressAll)
            {
                foreach (var queuedPrompt in pendingPrompts)
                {
                    if (!IsHomePromptRunActive(promptRunId))
                        return true;

                    var currentPrompt = (await GetPendingHomePromptDefinitionsAsync(promptRunId))
                        .FirstOrDefault(p => p.Id == queuedPrompt.Id);
                    if (currentPrompt == null)
                        continue;

                    await currentPrompt.AddressAsync();
                }

                continue;
            }

            if (result.Action == HomePromptManagerResult.Address && !string.IsNullOrWhiteSpace(result.PromptId))
            {
                var currentPrompt = (await GetPendingHomePromptDefinitionsAsync(promptRunId))
                    .FirstOrDefault(p => p.Id == result.PromptId);
                if (currentPrompt != null)
                {
                    await currentPrompt.AddressAsync();
                }
            }
        }

        return promptShown;
    }

    private async Task CheckAndShowHabitScoldingPopupAsync()
    {
        try
        {
            if (!await NewHabitService.IsScoldingMasterEnabledAsync(_auth.CurrentUsername))
                return;

            var habitService = Application.Current?.Handler?.MauiContext?.Services.GetService<NewHabitService>();
            if (habitService == null)
                return;

            var stagnantAllowances = await habitService.GetStagnantAllowancesAsync(_auth.CurrentUsername);
            if (stagnantAllowances.Count == 0)
                return;

            var allowance = stagnantAllowances[0];
            await ShowHabitScoldingOverlayAsync(habitService, allowance);
            await habitService.MarkScoldedAsync(allowance.Id);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking habit scolding popup: {ex.Message}");
        }
    }

    private async Task ShowHabitScoldingOverlayAsync(NewHabitService habitService, HabitAllowance allowance)
    {
        if (Content is not Grid root)
            return;

        var overlay = await BuildHabitScoldingOverlayAsync(habitService, allowance);
        root.Children.Add(overlay);
    }

    private async Task<Grid> BuildHabitScoldingOverlayAsync(NewHabitService habitService, HabitAllowance allowance)
    {
        var overlay = (new Grid
        {
            InputTransparent = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

        var title = $"Stuck on {allowance.Frequency} habits";
        int daysAtOne = allowance.CapAtOneSince.HasValue
            ? (int)(DateTime.UtcNow.Date - allowance.CapAtOneSince.Value.Date).TotalDays
            : 0;

        var image = new Image
        {
            Source = await ResolveHabitScoldImageSourceAsync(allowance),
            WidthRequest = 240,
            HeightRequest = 240,
            Aspect = Aspect.AspectFit,
            HorizontalOptions = LayoutOptions.Center
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };

        headerGrid.Add((new Label
        {
            Text = title,
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);

        var menuButton = (new Button
        {
            Text = "⋮",
            FontSize = 20,
            BackgroundColor = Colors.Transparent,
            Padding = 0,
            WidthRequest = 36,
            HeightRequest = 36
        }).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        headerGrid.Add(menuButton, 1, 0);

        var okButton = (new Button
        {
            Text = "OK",
            CornerRadius = 8,
            HeightRequest = 46
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        var stack = new VerticalStackLayout
        {
            Spacing = 16,
            Children =
            {
                headerGrid,
                image,
                (new Label
                {
                    Text = $"Your {allowance.Frequency} habit allowance has been stuck at 1 for {daysAtOne} days. Time to break the cycle.",
                    FontSize = 14,
                    HorizontalTextAlignment = TextAlignment.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                okButton
            }
        };

        var card = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            WidthRequest = 360,
            HasShadow = true,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            Content = stack
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);

        okButton.Clicked += (s, e) => RemoveHomeOverlay(overlay);
        menuButton.Clicked += async (s, e) =>
        {
            string disableLabel = $"Disable scolding for {allowance.Frequency}";
            string result = await DisplayActionSheet(
                "Scolding options",
                "Cancel",
                null,
                "Change image for this allowance",
                "Set as new default scold image",
                disableLabel);

            if (result == "Change image for this allowance")
            {
                var path = await PickAndCopyScoldImageAsync($"scold_habit_{allowance.Id}");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    await habitService.SetScoldImageAsync(allowance.Id, path);
                    allowance.ScoldImagePath = path;
                    RemoveHomeOverlay(overlay);
                    if (Content is Grid root)
                        root.Children.Add(await BuildHabitScoldingOverlayAsync(habitService, allowance));
                }
            }
            else if (result == "Set as new default scold image")
            {
                var path = await PickAndCopyScoldImageAsync("scold_habit_default_user");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    await NewHabitService.SetDefaultScoldImagePathAsync(_auth.CurrentUsername, path);
                    RemoveHomeOverlay(overlay);
                    if (Content is Grid root)
                        root.Children.Add(await BuildHabitScoldingOverlayAsync(habitService, allowance));
                }
            }
            else if (result == disableLabel)
            {
                await habitService.SetScoldingDisabledAsync(allowance.Id, true);
                RemoveHomeOverlay(overlay);
            }
        };

        return overlay;
    }

    private async Task<ImageSource> ResolveHabitScoldImageSourceAsync(HabitAllowance allowance)
    {
        if (!string.IsNullOrWhiteSpace(allowance.ScoldImagePath) && File.Exists(allowance.ScoldImagePath))
            return ImageSource.FromFile(allowance.ScoldImagePath);

        var defaultPath = await NewHabitService.GetDefaultScoldImagePathAsync(_auth.CurrentUsername);
        if (!string.IsNullOrWhiteSpace(defaultPath) && File.Exists(defaultPath))
            return ImageSource.FromFile(defaultPath);

        return "scold_default.png";
    }

    private async Task<string?> PickAndCopyScoldImageAsync(string filePrefix)
    {
        try
        {
            var result = await FilePicker.PickAsync(new PickOptions
            {
                PickerTitle = "Pick scold image",
                FileTypes = FilePickerFileType.Images
            });

            if (result == null)
                return null;

            var extension = Path.GetExtension(result.FileName);
            var fileName = $"{filePrefix}_{Guid.NewGuid().ToString().Substring(0, 8)}{extension}";
            var destination = Path.Combine(FileSystem.AppDataDirectory, fileName);

            using var source = await result.OpenReadAsync();
            using var target = File.Create(destination);
            await source.CopyToAsync(target);
            return destination;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error picking scold image: {ex.Message}");
            return null;
        }
    }

    private static void RemoveHomeOverlay(Grid overlay)
    {
        if (overlay.Parent is Grid root)
            root.Children.Remove(overlay);
    }

    private async Task<List<HomePromptDefinition>> GetPendingHomePromptDefinitionsAsync(int promptRunId)
    {
        var definitions = await CreateHomePromptDefinitionsAsync(promptRunId);
        var pending = new List<HomePromptDefinition>();

        foreach (var definition in definitions)
        {
            try
            {
                if (await definition.IsPendingAsync())
                {
                    pending.Add(definition);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error checking prompt '{definition.Id}': {ex.Message}");
            }
        }

        return pending;
    }

    private async Task<List<HomePromptDefinition>> CreateHomePromptDefinitionsAsync(int promptRunId)
    {
        var definitions = new List<HomePromptDefinition>
        {
            new(
                "daily_login",
                "Daily Login Prompts",
                "Review your configured daily login reminders.",
                IsDailyLoginPromptPendingAsync,
                () => ShowDailyLoginPromptsIfNeededAsync(promptRunId),
                SkipDailyLoginPromptsTodayAsync),
            new(
                "subactivity",
                "Sub-Activities Check-In",
                "Check off any sub-activity steps you completed today.",
                IsSubActivityDailyPromptPendingAsync,
                () => CheckSubActivityDailyPromptAsync(promptRunId),
                SkipSubActivityDailyPromptTodayAsync),
            new(
                "allowance",
                "Allowance Check-In",
                "Report success or failure for your adaptive allowances.",
                IsAllowanceDailyPromptPendingAsync,
                () => CheckAllowanceDailyPromptAsync(promptRunId),
                SkipAllowanceDailyPromptTodayAsync),
            new(
                "deadline",
                "Deadline Check-In",
                "Resolve overdue deadlines that need a completion decision.",
                IsDeadlineCheckInPendingAsync,
                () => CheckDeadlineCheckInAsync(promptRunId),
                SkipDeadlineCheckInTodayAsync),
            new(
                "expired",
                "Expired Activities",
                "Review activities whose end date has passed.",
                IsExpiredActivitiesPromptPendingAsync,
                async () =>
                {
                    await CheckExpiredActivitiesAsync(promptRunId);
                    await SkipExpiredActivitiesPromptTodayAsync();
                },
                SkipExpiredActivitiesPromptTodayAsync),
            new(
                "weekly_commitments",
                "Weekly Commitments",
                "Designate enough focus tasks before the week resets.",
                IsWeeklyCommitmentsPromptPendingAsync,
                () => CheckWeeklyCommitmentsAsync(promptRunId),
                SkipWeeklyCommitmentsPromptTodayAsync),
            new(
                "daily_habit_allowance",
                "Daily Habit Slots",
                "Fill required daily habit slots before the week resets.",
                IsDailyHabitAllowancePromptPendingAsync,
                () => CheckDailyHabitAllowanceAsync(promptRunId),
                SkipDailyHabitAllowancePromptTodayAsync),
            new(
                "weekly_habit_allowance",
                "Weekly Habit Slots",
                "Fill required weekly habit slots for the month.",
                IsWeeklyHabitAllowancePromptPendingAsync,
                () => CheckWeeklyHabitAllowanceAsync(promptRunId),
                SkipWeeklyHabitAllowancePromptThisMonthAsync),
            new(
                "monthly_habit_allowance",
                "Monthly Habit Slots",
                "Fill required monthly habit slots for the month.",
                IsMonthlyHabitAllowancePromptPendingAsync,
                () => CheckMonthlyHabitAllowanceAsync(promptRunId),
                SkipMonthlyHabitAllowancePromptThisMonthAsync)
        };

        try
        {
            var weekEndResult = await _challengeService
                .GetPendingWeekEndResultAsync(
                    _auth.CurrentUsername);
            if (weekEndResult.HasPendingResult)
            {
                string description = weekEndResult.WasSuccessful
                    ? $"✅ Week complete! Focus: {weekEndResult.CompletedFocus}/{weekEndResult.FocusTarget} ✓ Free: {weekEndResult.CompletedFree}/{weekEndResult.FreeTarget} ✓\n" +
                      $"Streak: {weekEndResult.NewStreak} weeks. " +
                      (weekEndResult.AllowanceIncreased
                          ? $"Allowance increased to {weekEndResult.NewAllowance}"
                          : $"Allowance: {weekEndResult.NewAllowance}")
                    : $"❌ Week incomplete. Focus: {weekEndResult.CompletedFocus}/{weekEndResult.FocusTarget} Free: {weekEndResult.CompletedFree}/{weekEndResult.FreeTarget}\n" +
                      $"Streak reset. Allowance reduced to {weekEndResult.NewAllowance}.";

                definitions.Add(new HomePromptDefinition(
                    Id: "weekly_challenge_conclusion",
                    DisplayName: "Weekly Challenge Result",
                    Description: description,
                    IsPendingAsync: async () =>
                        (await _challengeService
                            .GetPendingWeekEndResultAsync(
                                _auth.CurrentUsername))
                        .HasPendingResult,
                    AddressAsync: async () =>
                        await _challengeService
                            .ApproveWeekEndAsync(
                                _auth.CurrentUsername),
                    SkipTodayAsync: () =>
                        Task.CompletedTask));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Error checking weekly challenge conclusion: {ex.Message}");
        }

        try
        {
            var lifePathService = Application.Current?.Handler
                ?.MauiContext?.Services
                .GetService<LifePathService>();
            var username = _auth.CurrentUsername;
            var deviceRole = _deviceMode.IsReadOnly
                ? "secondary" : "primary";

            if (lifePathService != null &&
                !string.IsNullOrWhiteSpace(username) &&
                await _popupPreferences.IsEnabledAsync(
                    username, "life_path_checkin", deviceRole))
            {
                var allBlocks = await lifePathService
                    .GetAllBlocksAsync(username);
                var checkInBlocks = allBlocks
                    .Where(b => b.HomePromptEnabled &&
                        !b.EndDate.HasValue)
                    .ToList();

                foreach (var block in checkInBlocks)
                {
                    var capturedBlock = block;
                    var capturedService = lifePathService;
                    int days = (int)(DateTime.Now -
                        capturedBlock.StartDate).TotalDays;
                    string dayStr = days == 1
                        ? "1 day" : $"{days} days";
                    string blockId =
                        $"life_path_checkin_{capturedBlock.Id}";

                    definitions.Add(new HomePromptDefinition(
                        Id: blockId,
                        DisplayName: "Focus Check-in",
                        Description:
                            $"\"{capturedBlock.Label}\" — started " +
                            $"{capturedBlock.StartDate:dd MMM yyyy} " +
                            $"({dayStr} ago). Is this still ongoing?",
                        IsPendingAsync: async () =>
                        {
                            // Skip if already seen today
                            if (await _popupPreferences
                                .IsSeenTodayAsync(
                                    username, blockId))
                                return false;
                            var fresh = await capturedService
                                .GetAllBlocksAsync(username);
                            return fresh.Any(b =>
                                b.Id == capturedBlock.Id &&
                                !b.EndDate.HasValue);
                        },
                        AddressAsync: async () =>
                        {
                            bool ongoing = await DisplayAlert(
                                "Focus Check-in",
                                $"\"{capturedBlock.Label}\"\n\n" +
                                $"Started {capturedBlock.StartDate:dd MMM yyyy} " +
                                $"({dayStr} ago)\n\n" +
                                "Is this focus still ongoing?",
                                "Still Ongoing",
                                "Direction Deviated");
                            if (!ongoing)
                            {
                                capturedBlock.EndDate = DateTime.Today;
                                await capturedService.UpdateAsync(
                                    capturedBlock);
                            }
                            // Mark as seen today regardless of answer
                            await _popupPreferences
                                .SetSeenTodayAsync(
                                    username, blockId, true);
                        },
                        SkipTodayAsync: async () =>
                        {
                            await _popupPreferences.SetSeenTodayAsync(
                                username, blockId, true);
                        }));
                }
            }
        }
        catch { }

        return definitions;
    }

    private async Task<bool> IsDailyLoginPromptPendingAsync()
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string shownKey = $"daily_login_prompts_shown_{_auth.CurrentUsername}";
        if (await _dailyChecks.GetAsync(shownKey) == today)
            return false;

        var prompts = await _dailyLoginPrompts.GetPromptsAsync(_auth.CurrentUsername, activeOnly: true);
        return prompts.Count > 0;
    }

    private async Task<bool> IsSubActivityDailyPromptPendingAsync()
    {
        if (_db.IsReadOnly)
            return false;

        var username = _auth.CurrentUsername;
        var deviceRole = _deviceMode.IsReadOnly ? "secondary" : "primary";
        if (!await _popupPreferences.IsEnabledAsync(username, "subactivity", deviceRole))
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (await ReadSecureStorageAsync($"subactivity_daily_prompt_{username}") == today)
            return false;

        var processes = await _subActivityService.GetDailyPromptProcessesAsync(username);
        return processes.Count > 0;
    }

    private async Task<bool> IsAllowanceDailyPromptPendingAsync()
    {
        if (_db.IsReadOnly)
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (await _dailyChecks.GetAsync($"allowance_daily_prompt_{_auth.CurrentUsername}") == today)
            return false;

        var allowances = await _allowanceService.GetDailyPromptAllowancesAsync(_auth.CurrentUsername);
        return allowances.Count > 0;
    }

    private async Task<bool> IsDeadlineCheckInPendingAsync()
    {
        if (_db.IsReadOnly)
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (await ReadSecureStorageAsync($"deadlines_checkin_{_auth.CurrentUsername}") == today)
            return false;

        var overdue = await _deadlineService.GetOverdueActiveDeadlinesAsync(_auth.CurrentUsername);
        return overdue.Count > 0;
    }

    private async Task<bool> IsExpiredActivitiesPromptPendingAsync()
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (await ReadSecureStorageAsync($"expired_activities_prompt_{_auth.CurrentUsername}") == today)
            return false;

        var expired = await _activities.GetExpiredActivitiesAsync(_auth.CurrentUsername);
        return expired.Count > 0;
    }

    private async Task<bool> IsDailyHabitAllowancePromptPendingAsync()
    {
        if (DateTime.Today.DayOfWeek != DayOfWeek.Saturday)
            return false;

        var habitService = Application.Current?.Handler?.MauiContext?.Services
            .GetService<NewHabitService>();
        if (habitService == null)
            return false;

        var (needsAlert, _, _) = await habitService.CheckDailyHabitAlertAsync(_auth.CurrentUsername);
        if (!needsAlert)
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return await ReadSecureStorageAsync($"daily_habit_allowance_prompt_{_auth.CurrentUsername}") != today;
    }

    private async Task<bool> IsWeeklyHabitAllowancePromptPendingAsync()
    {
        if (DateTime.Today.Day != 1)
            return false;

        var habitService = Application.Current?.Handler?.MauiContext?.Services
            .GetService<NewHabitService>();
        if (habitService == null)
            return false;

        var (needsAlert, _, _) = await habitService.CheckWeeklyHabitAlertAsync(_auth.CurrentUsername);
        if (!needsAlert)
            return false;

        string thisMonth = DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return await ReadSecureStorageAsync($"weekly_habit_allowance_prompt_{_auth.CurrentUsername}") != thisMonth;
    }

    private async Task<bool> IsMonthlyHabitAllowancePromptPendingAsync()
    {
        if (DateTime.Today.Day != 1)
            return false;

        var habitService = Application.Current?.Handler?.MauiContext?.Services
            .GetService<NewHabitService>();
        if (habitService == null)
            return false;

        var (needsAlert, _, _) = await habitService.CheckMonthlyHabitAlertAsync(_auth.CurrentUsername);
        if (!needsAlert)
            return false;

        string thisMonth = DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return await ReadSecureStorageAsync($"monthly_habit_allowance_prompt_{_auth.CurrentUsername}") != thisMonth;
    }

    private async Task<bool> IsWeeklyCommitmentsPromptPendingAsync()
    {
        if (DateTime.Today.DayOfWeek != DayOfWeek.Friday)
            return false;

        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        if (challenge == null)
            return false;

        var commitments = await _challengeService.GetCurrentWeekCommitmentsAsync(challenge.Id);
        if (commitments.Count >= challenge.CurrentAllowance)
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return await _dailyChecks.GetAsync($"weekly_commitment_prompt_{_auth.CurrentUsername}") != today;
    }

    private Task SkipDailyLoginPromptsTodayAsync() =>
        _dailyChecks.SetAsync($"daily_login_prompts_shown_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private Task SkipSubActivityDailyPromptTodayAsync() =>
        WriteSecureStorageAsync($"subactivity_daily_prompt_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private Task SkipAllowanceDailyPromptTodayAsync() =>
        _dailyChecks.SetAsync($"allowance_daily_prompt_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private Task SkipDeadlineCheckInTodayAsync() =>
        WriteSecureStorageAsync($"deadlines_checkin_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private Task SkipExpiredActivitiesPromptTodayAsync() =>
        WriteSecureStorageAsync($"expired_activities_prompt_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private Task SkipDailyHabitAllowancePromptTodayAsync() =>
        WriteSecureStorageAsync($"daily_habit_allowance_prompt_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private Task SkipWeeklyCommitmentsPromptTodayAsync() =>
        _dailyChecks.SetAsync($"weekly_commitment_prompt_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private Task SkipWeeklyHabitAllowancePromptThisMonthAsync() =>
        WriteSecureStorageAsync($"weekly_habit_allowance_prompt_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture));

    private Task SkipMonthlyHabitAllowancePromptThisMonthAsync() =>
        WriteSecureStorageAsync($"monthly_habit_allowance_prompt_{_auth.CurrentUsername}", DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture));

    private static async Task<string?> ReadSecureStorageAsync(string key)
    {
        try
        {
            return await SecureStorage.GetAsync(key);
        }
        catch
        {
            return null;
        }
    }

    private static async Task WriteSecureStorageAsync(string key, string value)
    {
        try
        {
            await SecureStorage.SetAsync(key, value);
        }
        catch { }
    }

    private async Task ShowDailyLoginPromptsIfNeededAsync(int promptRunId)
    {
        System.Diagnostics.Debug.WriteLine($"[DailyLogin] Entry, promptRunId={promptRunId}, current-run-id={_homePromptRunId}, is-visible={_isHomeVisible}, sequence-running={_homePromptSequenceRunning}");
        string today = DateTime.Today.ToString("yyyy-MM-dd");
        string shownKey = $"daily_login_prompts_shown_{_auth.CurrentUsername}";
        System.Diagnostics.Debug.WriteLine($"[DailyLogin] Today={today}, shownKey={shownKey}");
        string lastShown = await _dailyChecks.GetAsync(shownKey);
        System.Diagnostics.Debug.WriteLine($"[DailyLogin] DailyCheck read succeeded, stored marker={(string.IsNullOrEmpty(lastShown) ? "null" : lastShown)}");

        if (lastShown == today)
        {
            System.Diagnostics.Debug.WriteLine("[DailyLogin] Stored marker matches today; skipping prompts.");
            return;
        }

        var prompts = await _dailyLoginPrompts.GetPromptsAsync(_auth.CurrentUsername, activeOnly: true);
        System.Diagnostics.Debug.WriteLine($"[DailyLogin] Retrieved {prompts.Count} active prompts.");
        if (prompts.Count == 0)
        {
            bool active = IsHomePromptRunActive(promptRunId);
            System.Diagnostics.Debug.WriteLine($"[DailyLogin] No prompts. Active-run before marker write={active}, promptRunId={promptRunId}, current-run-id={_homePromptRunId}, is-visible={_isHomeVisible}");
            if (!active) return;
            System.Diagnostics.Debug.WriteLine($"[DailyLogin] Writing marker for no-prompt case: {shownKey}={today}");
            await _dailyChecks.SetAsync(shownKey, today);
            System.Diagnostics.Debug.WriteLine("[DailyLogin] DailyCheck marker write succeeded for no-prompt case.");
            return;
        }

        for (int i = 0; i < prompts.Count; i++)
        {
            bool activeBeforePrompt = IsHomePromptRunActive(promptRunId);
            System.Diagnostics.Debug.WriteLine($"[DailyLogin] Prompt {i + 1}/{prompts.Count} about to display, id={prompts[i].Id}, sort={prompts[i].SortOrder}, active-before={activeBeforePrompt}, promptRunId={promptRunId}, current-run-id={_homePromptRunId}, is-visible={_isHomeVisible}");
            if (!activeBeforePrompt) return;
            await DailyLoginPromptDisplayPage.ShowAsync(Navigation, prompts[i], i + 1, prompts.Count);
            bool activeAfterPrompt = IsHomePromptRunActive(promptRunId);
            System.Diagnostics.Debug.WriteLine($"[DailyLogin] Prompt {i + 1}/{prompts.Count} returned, active-after={activeAfterPrompt}, promptRunId={promptRunId}, current-run-id={_homePromptRunId}, is-visible={_isHomeVisible}, sequence-running={_homePromptSequenceRunning}");
            if (!activeAfterPrompt) return;
        }

        System.Diagnostics.Debug.WriteLine($"[DailyLogin] All prompts returned. Writing marker: {shownKey}={today}");
        await _dailyChecks.SetAsync(shownKey, today);
        System.Diagnostics.Debug.WriteLine("[DailyLogin] DailyCheck marker write succeeded after prompts.");
    }

    private async Task CheckSubActivityDailyPromptAsync(int promptRunId)
    {
        if (_subActivityDailyPromptChecked) return;
        _subActivityDailyPromptChecked = true;

        try
        {
            if (_db.IsReadOnly) return;

            string today = DateTime.Today.ToString("yyyy-MM-dd");
            string lastPromptKey = $"subactivity_daily_prompt_{_auth.CurrentUsername}";
            string lastPrompt = await _dailyChecks.GetAsync(lastPromptKey);

            if (lastPrompt == today) return;

            while (IsHomePromptRunActive(promptRunId))
            {
                var processes = await _subActivityService.GetDailyPromptProcessesAsync(_auth.CurrentUsername);
                if (processes.Count == 0) break;

                var currentProcess = await _subActivityService.GetByIdAsync(processes[0].Id);
                if (currentProcess == null) continue;

                if (!IsHomePromptRunActive(promptRunId)) return;
                await SubActivityDailyPromptPage.ShowAsync(Navigation, _subActivityService, currentProcess);
                if (!IsHomePromptRunActive(promptRunId)) return;

                var refreshed = await _subActivityService.GetByIdAsync(currentProcess.Id);
                if (refreshed?.LastSubmissionDate?.Date != DateTime.Today)
                    break;
            }

            var remaining = await _subActivityService.GetDailyPromptProcessesAsync(_auth.CurrentUsername);
            if (remaining.Count == 0)
            {
                try { await SecureStorage.SetAsync(lastPromptKey, today); } catch { }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking sub-activity daily prompts: {ex.Message}");
        }
        finally
        {
            _subActivityDailyPromptChecked = false;
        }
    }

    private async Task CheckDeadlineCheckInAsync(int promptRunId)
    {
        if (_deadlineCheckInChecked) return;
        _deadlineCheckInChecked = true;

        try
        {
            if (_db.IsReadOnly) return;

            string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string lastPromptKey = $"deadlines_checkin_{_auth.CurrentUsername}";
            string? lastPrompt = null;
            try { lastPrompt = await SecureStorage.GetAsync(lastPromptKey); } catch { }

            if (lastPrompt == today) return;

            var overdue = await _deadlineService.GetOverdueActiveDeadlinesAsync(_auth.CurrentUsername);
            if (overdue.Count == 0) return;

            foreach (var deadline in overdue)
            {
                if (!IsHomePromptRunActive(promptRunId)) return;
                bool completed = await DisplayAlert(
                    "Deadline Check-In",
                    $"Did you complete \"{deadline.Title}\"? ({DeadlineService.BucketName(deadline.Bucket)})",
                    "Yes",
                    "No");
                if (!IsHomePromptRunActive(promptRunId)) return;

                await _deadlineService.SetStateAsync(
                    deadline.Id,
                    completed ? DeadlineService.StateArchived : DeadlineService.StateFailed);
            }

            await _dailyChecks.SetAsync(lastPromptKey, today);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking deadline prompts: {ex.Message}");
        }
        finally
        {
            _deadlineCheckInChecked = false;
        }
    }

    private async Task CheckAllowanceDailyPromptAsync(int promptRunId)
    {
        if (_allowanceDailyPromptChecked) return;
        _allowanceDailyPromptChecked = true;

        try
        {
            if (_db.IsReadOnly) return;

            string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string lastPromptKey = $"allowance_daily_prompt_{_auth.CurrentUsername}";
            string lastPrompt = await _dailyChecks.GetAsync(lastPromptKey);

            if (lastPrompt == today) return;

            var allowances = await _allowanceService.GetDailyPromptAllowancesAsync(_auth.CurrentUsername);
            if (allowances.Count == 0) return;

            foreach (var allowance in allowances)
            {
                if (!IsHomePromptRunActive(promptRunId)) return;
                int previousCap = allowance.Total;
                bool success = await DisplayAlert(
                    "Daily Allowance Check-In",
                    $"Success with \"{allowance.Title}\" today? Cap is {allowance.Total}, streak is {allowance.SuccessStreak}/3.",
                    "Success",
                    "Failure");
                if (!IsHomePromptRunActive(promptRunId)) return;

                bool recorded = await _allowanceService.RecordOutcomeAsync(allowance.Id, success);
                if (!recorded)
                    continue;

                var refreshedAllowance = (await _allowanceService.GetDailyPromptAllowancesAsync(_auth.CurrentUsername))
                    .FirstOrDefault(a => a.Id == allowance.Id);
                if (refreshedAllowance == null || refreshedAllowance.Total == previousCap)
                    continue;

                if (refreshedAllowance.Total > previousCap)
                    await DisplayAlert("Allowance Promoted", $"Cap raised to {refreshedAllowance.Total}.", "OK");
                else
                    await DisplayAlert("Allowance Demoted", $"Cap lowered to {refreshedAllowance.Total}.", "OK");
            }

            await _dailyChecks.SetAsync(lastPromptKey, today);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking allowance daily prompts: {ex.Message}");
        }
        finally
        {
            _allowanceDailyPromptChecked = false;
        }
    }

    private async Task CheckDailyHabitAllowanceAsync(int promptRunId)
    {
        if (_dailyHabitAllowancePromptChecked) return;
        _dailyHabitAllowancePromptChecked = true;

        try
        {
            // Only check on Saturday (last day to fill before week resets on Sunday)
            if (DateTime.Today.DayOfWeek != DayOfWeek.Saturday) return;

            var habitService = Application.Current?.Handler?.MauiContext?.Services
                .GetService<NewHabitService>();

            if (habitService == null) return;

            var (needsAlert, active, required) = await habitService.CheckDailyHabitAlertAsync(_auth.CurrentUsername);
            
            if (!needsAlert) return;

            // Only prompt once per day
            string lastPromptKey = $"daily_habit_allowance_prompt_{_auth.CurrentUsername}";
            string? lastPrompt = null;
            try { lastPrompt = await SecureStorage.GetAsync(lastPromptKey); } catch { }
            
            string today = DateTime.Today.ToString("yyyy-MM-dd");
            if (lastPrompt == today) return; // Already prompted today

            if (!IsHomePromptRunActive(promptRunId)) return;
            bool goToHabits = await DisplayAlert(
                "⚠️ Daily Habit Slots Unfilled",
                $"You have {active}/{required} daily habit slots filled this week.\n\n" +
                $"Today is your last chance! If you don't fill all {required} slot(s) by end of day, " +
                $"you'll lose 1 allowance (currently {required}).\n\n" +
                "Would you like to add daily habits now?",
                "Yes, Go to Daily Habits",
                "Later");
            if (!IsHomePromptRunActive(promptRunId)) return;

            // Mark as prompted today
            try { await SecureStorage.SetAsync(lastPromptKey, today); } catch { }

            if (goToHabits)
            {
                await Shell.Current.GoToAsync("newhabits?frequency=Daily");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking daily habit allowance: {ex.Message}");
        }
        finally
        {
            _dailyHabitAllowancePromptChecked = false;
        }
    }

    private async Task CheckWeeklyHabitAllowanceAsync(int promptRunId)
    {
        try
        {
            if (DateTime.Today.Day != 1) return;

            var habitService = Application.Current?.Handler?.MauiContext?.Services
                .GetService<NewHabitService>();

            if (habitService == null) return;

            var (needsAlert, active, required) = await habitService.CheckWeeklyHabitAlertAsync(_auth.CurrentUsername);

            if (!needsAlert) return;

            string lastPromptKey = $"weekly_habit_allowance_prompt_{_auth.CurrentUsername}";
            string? lastPrompt = null;
            try { lastPrompt = await SecureStorage.GetAsync(lastPromptKey); } catch { }

            string thisMonth = DateTime.Today.ToString("yyyy-MM");
            if (lastPrompt == thisMonth) return;

            if (!IsHomePromptRunActive(promptRunId)) return;
            bool goToHabits = await DisplayAlert(
                "Weekly Habit Slots Unfilled",
                $"You have {active}/{required} weekly habit slots filled this month. Go to Weekly Habits to designate which weekly habits you'll pursue?",
                "Yes, Go to Weekly Habits",
                "Later");
            if (!IsHomePromptRunActive(promptRunId)) return;

            try { await SecureStorage.SetAsync(lastPromptKey, thisMonth); } catch { }

            if (goToHabits)
            {
                await Shell.Current.GoToAsync("newhabits?frequency=Weekly");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking weekly habit allowance: {ex.Message}");
        }
    }

    private async Task CheckMonthlyHabitAllowanceAsync(int promptRunId)
    {
        try
        {
            if (DateTime.Today.Day != 1) return;

            var habitService = Application.Current?.Handler?.MauiContext?.Services
                .GetService<NewHabitService>();

            if (habitService == null) return;

            var (needsAlert, active, required) = await habitService.CheckMonthlyHabitAlertAsync(_auth.CurrentUsername);

            if (!needsAlert) return;

            string lastPromptKey = $"monthly_habit_allowance_prompt_{_auth.CurrentUsername}";
            string? lastPrompt = null;
            try { lastPrompt = await SecureStorage.GetAsync(lastPromptKey); } catch { }

            string thisMonth = DateTime.Today.ToString("yyyy-MM");
            if (lastPrompt == thisMonth) return;

            if (!IsHomePromptRunActive(promptRunId)) return;
            bool goToHabits = await DisplayAlert(
                "Monthly Habit Slots Unfilled",
                $"You have {active}/{required} monthly habit slots filled this month. Go to Monthly Habits to designate which monthly habits you'll pursue?",
                "Yes, Go to Monthly Habits",
                "Later");
            if (!IsHomePromptRunActive(promptRunId)) return;

            try { await SecureStorage.SetAsync(lastPromptKey, thisMonth); } catch { }

            if (goToHabits)
            {
                await Shell.Current.GoToAsync("newhabits?frequency=Monthly");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking monthly habit allowance: {ex.Message}");
        }
    }

    private async Task CheckWeeklyCommitmentsAsync(int promptRunId)
    {
        if (_weeklyCommitmentsPromptChecked) return;
        _weeklyCommitmentsPromptChecked = true;

        try
        {
            // Only check on Friday (last day to designate — Saturday is too late)
            if (DateTime.Today.DayOfWeek != DayOfWeek.Friday) return;

            var challengeService = Application.Current?.Handler?.MauiContext?.Services
                .GetService<WeeklyChallengeService>();

            if (challengeService == null) return;

            var challenge = await challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
            if (challenge == null) return;

            // Get current week's commitments
            var commitments = await challengeService.GetCurrentWeekCommitmentsAsync(challenge.Id);
            int committed = commitments.Count;
            int required = challenge.CurrentAllowance;

            // If we've already committed enough, no need to prompt
            if (committed >= required) return;

            // Only prompt once per day
            string lastPromptKey = $"weekly_commitment_prompt_{_auth.CurrentUsername}";
            string lastPrompt = await _dailyChecks.GetAsync(lastPromptKey);
            
            string today = DateTime.Today.ToString("yyyy-MM-dd");
            if (lastPrompt == today) return; // Already prompted today

            if (!IsHomePromptRunActive(promptRunId)) return;
            bool goToTasks = await DisplayAlert(
                "⚠️ Last Day to Designate Tasks",
                $"You have designated {committed}/{required} tasks for your focus '{challenge.FocusCategory}' this week.\n\n" +
                $"Today (Friday) is your last chance! If you don't designate {required} " +
                $"task(s) by end of today, Saturday will be too late and you'll lose allowance " +
                $"(currently {challenge.CurrentAllowance}).\n\n" +
                "Would you like to designate tasks now?",
                "Yes, Go to Tasks",
                "Later");
            if (!IsHomePromptRunActive(promptRunId)) return;

            // Mark as prompted today
            await _dailyChecks.SetAsync(lastPromptKey, today);

            if (goToTasks)
            {
                await Shell.Current.GoToAsync("tasks");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking weekly commitments: {ex.Message}");
        }
        finally
        {
            _weeklyCommitmentsPromptChecked = false;
        }
    }

    private async Task<bool> HasSeenIntroAsync()
    {
        try
        {
            var seen = await SecureStorage.GetAsync($"intro_seen_{_auth.CurrentUsername}");
            return seen == "true";
        }
        catch
        {
            return false;
        }
    }

    private async Task MarkIntroSeenAsync()
    {
        try
        {
            await SecureStorage.SetAsync($"intro_seen_{_auth.CurrentUsername}", "true");
        }
        catch { }
    }

    private async Task ShowWelcomePageVisibilityOverlayAsync()
    {
        if (Content is not Grid root) return;

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overlay = (new Grid
        {
            ZIndex = 100
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        var pageSwitches = new Dictionary<string, Switch>(
            StringComparer.OrdinalIgnoreCase);
        var pageRows = new VerticalStackLayout
        {
            Spacing = 6,
            Padding = new Thickness(2)
        };

        foreach (var buttonId in AllButtonIds)
        {
            bool isSettings = buttonId.Equals(
                "Settings", StringComparison.OrdinalIgnoreCase);
            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 12,
                Padding = new Thickness(4, 2)
            };
            row.Add((new Label
            {
                Text = buttonId,
                FontSize = 14,
                VerticalOptions = LayoutOptions.Center
            }).ThemeColor(Label.TextColorProperty, isSettings ? ThemeKey.CardText3 : ThemeKey.CardText1, ThemeKey.PageText2), 0, 0);
            var toggle = new Switch
            {
                IsToggled = true,
                IsEnabled = !isSettings,
                VerticalOptions = LayoutOptions.Center
            };
            pageSwitches[buttonId] = toggle;
            row.Add(toggle, 1, 0);
            pageRows.Children.Add(row);
        }

        var getStarted = (new Button
        {
            Text = "Get Started",
            CornerRadius = 8,
            HeightRequest = 46
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        getStarted.Clicked += async (_, _) =>
        {
            getStarted.IsEnabled = false;
            foreach (var (buttonId, toggle) in pageSwitches)
            {
                if (!toggle.IsToggled)
                {
                    await _buttonVisibility.SetButtonEnabledAsync(
                        _auth.CurrentUsername, buttonId, false);
                }
            }

            await MarkIntroSeenAsync();
            _enabledButtonsCache = await _buttonVisibility
                .GetEnabledButtonsAsync(_auth.CurrentUsername, AllButtonIds);
            RefreshButtonsLayout();
            root.Children.Remove(overlay);
            completion.TrySetResult();
        };

        var cardContent = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                (new Label
                {
                    Text = "Welcome to Bannister",
                    FontSize = 22,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                (new Label
                {
                    Text = "Choose which pages you want to see on the Home screen. You can change this later in Settings.",
                    FontSize = 13,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2),
                new ScrollView
                {
                    Content = pageRows,
                    MaximumHeightRequest = 480
                },
                getStarted
            }
        };
        overlay.Children.Add((new Frame
        {
            Content = cardContent,
            Padding = 18,
            CornerRadius = 12,
            MaximumWidthRequest = 620,
            MaximumHeightRequest = 720,
            Margin = new Thickness(20),
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            HasShadow = true
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));
        root.Children.Add(overlay);
        await completion.Task;
    }

    private async Task CycleDisplayModeAsync()
    {
        var newMode = _privacyMode.CycleMode(
            _auth.CurrentUsername);
        UpdateModeVisuals(newMode);
        RefreshButtonsLayout();
        await LoadDataAsync();
    }

    private void UpdateModeVisuals(ActivityDisplayMode mode)
    {
        _displayModeBtn.SetDynamicResource(Button.TextColorProperty, "ModeAccent");
        _displayModeBtn.SetDynamicResource(Button.BorderColorProperty, "ModeAccent");
        switch (mode)
        {
            case ActivityDisplayMode.PublicOnly:
                _displayModeBtn.Text = " Public";
                break;

            case ActivityDisplayMode.PrivateOnly:
                _displayModeBtn.Text = " Private";
                break;

            default:
                _displayModeBtn.Text = "\u26A1 All";
                break;
        }
    }

    private async Task LoadDataAsync()
    {
        var games = await _games.GetGamesAsync(_auth.CurrentUsername);

        if (games.Count == 0)
        {
            // Create default games
            await _games.CreateGameAsync(_auth.CurrentUsername, "Diet");
            await _games.CreateGameAsync(_auth.CurrentUsername, "Learning");
            games = await _games.GetGamesAsync(_auth.CurrentUsername);
        }

        // Update games button with count
        _btnGames.Text = $"🎮 Games ({games.Count})";

        // Get all dragons count
        var activeDragons = await _dragons.GetActiveDragonsAsync(_auth.CurrentUsername);
        var slainDragons = await _dragons.GetSlainDragonsAsync(_auth.CurrentUsername);
        var irrelevantDragons = await _dragons.GetIrrelevantDragonsAsync(_auth.CurrentUsername);
        int totalDragons = activeDragons.Count + slainDragons.Count + irrelevantDragons.Count;

        _btnDragons.Text = $"🐉 Dragons ({activeDragons.Count} active)";

        // Count active streaks across all games
        int activeStreaksCount = 0;
        foreach (var game in games)
        {
            var streaks = await _streaks.GetActiveStreaksAsync(_auth.CurrentUsername, game.GameId);
            activeStreaksCount += streaks.Count;
        }
        _btnStreaks.Text = $"🔥 Streaks ({activeStreaksCount} active)";

        // Count active countdowns
        var activeCountdowns = await _countdowns.GetActiveCountdownsAsync(_auth.CurrentUsername);
        var expiredCountdowns = await _countdowns.GetExpiredCountdownsAsync(_auth.CurrentUsername);
        if (expiredCountdowns.Count > 0)
        {
            _btnCountdowns.Text = $"⏳ Countdowns ({activeCountdowns.Count} active, {expiredCountdowns.Count} need resolution!)";
            _btnCountdowns.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground);
            _btnCountdowns.ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        }
        else
        {
            _btnCountdowns.Text = $"⏳ Countdowns ({activeCountdowns.Count} active)";
        }

        // Update learning button with stats
        var (totalBooks, completedBooks, totalVideos, completedVideos) = await _learning.GetStatsAsync(_auth.CurrentUsername);
        int pendingBooks = totalBooks - completedBooks;
        int pendingVideos = totalVideos - completedVideos;

        if (totalBooks == 0 && totalVideos == 0)
        {
            _btnLearning.Text = "📚 Learning (Books & Videos)";
        }
        else
        {
            _btnLearning.Text = $"📚 Learning ({pendingBooks} books, {pendingVideos} videos to go)";
        }

        // Update prompts button with pack count
        var packNames = await _prompts.GetPackNamesAsync();
        _btnPrompts.Text = $"✨ Prompts ({packNames.Count} packs)";

        // Update story production button with project count (exclude drafts)
        var allProjects = await _storyProduction.GetActiveProjectsAsync(_auth.CurrentUsername);
        var originalProjects = allProjects.Where(p => p.ParentProjectId == null).ToList();
        if (originalProjects.Count > 0)
        {
            _btnStoryProduction.Text = $"🎬 Story Production ({originalProjects.Count} projects)";
        }
        else
        {
            _btnStoryProduction.Text = "🎬 Story Production";
        }
        
        var musicProjects = await _musicProduction.GetActiveProjectsAsync(_auth.CurrentUsername);
        var originalMusicProjects = musicProjects.Where(p => p.ParentProjectId == null).ToList();
        _btnMusicProduction.Text = originalMusicProjects.Count > 0
            ? $"Music Production ({originalMusicProjects.Count} projects)"
            : "Music Production";

        // Update tasks button with count
        var (activeTasks, overdueTasks, dueTodayTasks, urgentTasks) = await _taskService.GetStatsAsync(_auth.CurrentUsername);
        if (urgentTasks > 0)
        {
            _btnTasks.Text = $"📋 Tasks ({activeTasks}, {urgentTasks} urgent!)";
            _btnTasks.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightViolet);
            _btnTasks.ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
        }
        else if (overdueTasks > 0)
        {
            _btnTasks.Text = $"📋 Tasks ({activeTasks}, {overdueTasks} overdue!)";
            _btnTasks.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorBackground);
            _btnTasks.ThemeColor(Button.TextColorProperty, ThemeKey.ErrorText);
        }
        else if (activeTasks > 0)
        {
            _btnTasks.Text = $"📋 Tasks ({activeTasks})";
            _btnTasks.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground);
            _btnTasks.ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        }
        else
        {
            _btnTasks.Text = "📋 Tasks";
            _btnTasks.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground);
            _btnTasks.ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        }

        RefreshButtonsLayout();
    }

    private async Task CheckLegacyUnencryptedDbAsync()
    {
        try
        {
            if (!DatabaseService.LegacyUnencryptedFileExists)
                return;

            // Only prompt once per day
            string promptKey = $"legacy_db_prompted_{_auth.CurrentUsername}";
            string? prompted = null;
            try { prompted = await SecureStorage.GetAsync(promptKey); } catch { }
            
            string today = DateTime.Today.ToString("yyyy-MM-dd");
            if (prompted == today) return;

            bool delete = await DisplayAlert(
                "🔒 Unencrypted Database Found",
                "An old unencrypted copy of your database still exists on disk " +
                "(bannister_unencrypted.db).\n\n" +
                "Your data has been migrated to an encrypted database. " +
                "It is recommended to delete the old unencrypted file for security.\n\n" +
                "Delete the unencrypted copy now?",
                "Delete It",
                "Keep For Now");

            try { await SecureStorage.SetAsync(promptKey, today); } catch { }

            if (delete)
            {
                bool deleted = DatabaseService.DeleteLegacyUnencryptedFile();
                if (deleted)
                    await DisplayAlert("Deleted", "The unencrypted database copy has been removed.", "OK");
                else
                    await DisplayAlert("Error", "Could not delete the file. You can manually delete 'bannister_unencrypted.db' from the app data folder.", "OK");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking legacy DB: {ex.Message}");
        }
    }

    private async Task CheckExpiredActivitiesAsync(int promptRunId)
    {
        if (_expiredActivitiesPromptChecked) return;
        _expiredActivitiesPromptChecked = true;

        try
        {
            var activityService = Application.Current?.Handler?.MauiContext?.Services
                .GetService<ActivityService>();

            if (activityService == null) return;

            var expired = await activityService.GetExpiredActivitiesAsync(_auth.CurrentUsername);

            if (expired.Count > 0)
            {
                if (!IsHomePromptRunActive(promptRunId)) return;
                bool handle = await DisplayAlert(
                    "Expired Activities",
                    $"You have {expired.Count} expired activity(ies). Would you like to review them?",
                    "Yes",
                    "Later");
                if (!IsHomePromptRunActive(promptRunId)) return;

                if (handle)
                {
                    await Shell.Current.GoToAsync("expiredactivities");
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error checking expired activities: {ex.Message}");
        }
        finally
        {
            _expiredActivitiesPromptChecked = false;
        }
    }

    private async void OnGamesClicked(object? sender, EventArgs e)
    {
        if (await ShouldBlockGamesUntilCalendarVisitAsync())
        {
            string action = await DisplayActionSheet(
                "Visit Calendar First",
                "Cancel",
                null,
                "Open Calendar",
                "Disable Block And Open Games");

            if (action == "Open Calendar")
            {
                await OpenCalendarFromHomeAsync();
                return;
            }

            if (action == "Disable Block And Open Games")
            {
                await SetCalendarBeforeGamesBlockEnabledAsync(false);
            }
            else
            {
                return;
            }
        }

        if (await ShouldBlockGamesUntilDatesCompetitionVisitAsync())
        {
            string action = await DisplayActionSheet(
                "Visit Dates Competition First",
                "Cancel",
                null,
                "Open Dates Competition",
                "Disable Block And Open Games");

            if (action == "Open Dates Competition")
            {
                OnDailyChampionsClicked(sender, e);
                return;
            }
            if (action == "Disable Block And Open Games")
                await SetDatesCompetitionBeforeGamesBlockEnabledAsync(false);
            else
                return;
        }

        if (await ShowWebsiteBuilderDailyInterruptAsync())
            return;

        await Shell.Current.GoToAsync("gameslist");
    }

    private async Task<bool> ShowWebsiteBuilderDailyInterruptAsync()
    {
        if (!await GetWebsiteBuilderInterruptEnabledAsync())
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string tokenKey = GetWebsiteBuilderInterruptShownKey(today);
        string? token = null;
        token = await _appSettings.GetAsync(_auth.CurrentUsername, tokenKey);
        if (!string.IsNullOrWhiteSpace(token))
            return false;

        var game = await GetWebsiteBuildingGameAsync();
        if (game == null)
            return false;

        var activities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, game.GameId);
        var activity = activities.FirstOrDefault(a =>
            a.Name.Equals("Daily Website Task till 1000", StringComparison.OrdinalIgnoreCase));

        if (activity == null || IsActivityCompletedToday(activity))
            return false;

        bool goNow = await DisplayAlert(
            "Daily Website Task",
            "Your daily website task isn't done yet. Go to Website Builder first?",
            "Go now",
            "Later");

        await _appSettings.SetAsync(_auth.CurrentUsername, tokenKey, "1");

        if (!goNow)
            return false;

        var page = new WebsiteBuilderPage(
            _auth, _websiteProjects, _websiteIdeas, _devWorkflowService);
        await Navigation.PushAsync(page);
        return true;
    }

    private async Task<Game?> GetWebsiteBuildingGameAsync()
    {
        var games = await _games.GetGamesAsync(_auth.CurrentUsername);
        return games.FirstOrDefault(g => g.DisplayName.Equals("Website Building", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsActivityCompletedToday(Activity activity)
    {
        var today = DateTime.Today;
        return (activity.LastHabitDate.HasValue && activity.LastHabitDate.Value.Date == today)
            || (activity.LastDisplayDayUsed.HasValue && activity.LastDisplayDayUsed.Value.Date == today);
    }

    private async Task NavigateToGameWithCatchUpAsync(string gameId)
    {
        var game = await _games.GetGameAsync(_auth.CurrentUsername, gameId);
        string encodedGameId = Uri.EscapeDataString(gameId);

        if (game != null && GameService.ShouldShowCatchUp(game, DateTime.Today, out _))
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

        if (game != null)
            await _games.UpdateLastVisitedAtAsync(_auth.CurrentUsername, game.GameId, DateTime.Now);

        await Shell.Current.GoToAsync($"activitygrid?gameId={encodedGameId}");
    }

    private async void OnNewHabitsClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("habits");
    }

    private async void OnChartsClicked(object? sender, EventArgs e)
    {
        var page = new ChartsHubPage(_auth, _games, _exp, _db);
        await Navigation.PushAsync(page);
    }

    private async void OnProgressClicked(object? sender, EventArgs e)
    {
        var page = new ProgressHubPage(_auth, _games, _exp, _db);
        await Navigation.PushAsync(page);
    }

    private async void OnConversationPracticeClicked(object? sender, EventArgs e)
    {
        // Navigate to Conversation Practice scenarios page
        var page = new ConversationListPage(_conversationService, _auth.CurrentUsername);
        await Navigation.PushAsync(page);
    }

    private async void OnCommandsCasinoClicked(object? sender, EventArgs e)
    {
        var page = new CommandsCasinoPage(_auth, _commandsCasino);
        await Navigation.PushAsync(page);
    }

    private async void OnCustomGamesClicked(object? sender, EventArgs e)
    {
        var page = new CustomGamesListPage(_auth, _customGames);
        await Navigation.PushAsync(page);
    }

    private async void OnPromptsClicked(object? sender, EventArgs e)
    {
        var page = new PromptsHubPage(_auth, _customPrompts, _prompts, _ideaLogger, _ideas, _promptLibraryService, _promptComparisonService);
        await Navigation.PushAsync(page);
    }

    private async void OnIdeasClicked(object? sender, EventArgs e)
    {
        var page = new IdeasPage(_auth, _ideas, _ideaLogger, _db, _operationQueue, _sync);
        await Navigation.PushAsync(page);
    }

    private async void OnStoryProductionClicked(object? sender, EventArgs e)
    {
        var page = new StoryProductionHubPage(_auth, _storyProduction, _assetLibraryService, _assetThumbnailService, _ideas, _ideaLogger, _subActivityService, _customPrompts, videoGenExperimentService: _videoGenExperimentService);
        await Navigation.PushAsync(page);
    }

    private async void OnStatsTrackerClicked(object? sender, EventArgs e)
    {
        var page = new StatsPage(_auth, _statTracker);
        await Navigation.PushAsync(page);
    }

    private async void OnMusicProductionClicked(object? sender, EventArgs e)
    {
        var page = new MusicProductionHubPage(_auth, _musicProduction, _db, _ideas, _customPrompts);
        await Navigation.PushAsync(page);
    }

    private async void OnDisciplineClicked(object? sender, EventArgs e)
    {
        if (_isNavigating) return;
        _isNavigating = true;
        try
        {
            await Navigation.PushAsync(
                new DisciplineHubPage(_auth, _resetEnforcerService));
        }
        finally { _isNavigating = false; }
    }

    private async void OnImageProductionClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new ImageProductionHubPage(_auth, _db));
    }

    private async void OnImageEditClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new ImageEditPage());
    }

    private async void OnImageGenerationClicked(object? sender, EventArgs e)
    {
        if (!await _ownerMode.IsUnlockedAsync())
        {
            await DisplayAlert("Owner Mode Locked", "This feature is available only when Owner Mode is unlocked.", "OK");
            return;
        }

        await Navigation.PushAsync(new ImageGenerationHubPage(_openAIKeyService, _openAIImageService, _ownerMode));
    }

    private async void OnVideoProductionClicked(object? sender, EventArgs e)
    {
        var page = Application.Current?.Handler?.MauiContext?.Services.GetService<VideoProductionHubPage>()
            ?? throw new InvalidOperationException("Video Production is unavailable.");
        await Navigation.PushAsync(page);
    }

    private async void OnDevWorkflowClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new DevWorkflowPage(
            _auth, _devWorkflowService));
    }

    private async void OnCompanionsClicked(object? sender, EventArgs e)
    {
        try
        {
            await OuterGameGatePage.OpenAsync(Navigation, _auth, _games, _activities, CompanionService.Requirements,
                () => new CompanionsPage(_auth, _companionService, _games, _privacyMode));
        }
        catch (Exception ex)
        {
            await DisplayAlert("The Context Game", ex.Message, "OK");
        }
    }

    private async void OnVideoEditingClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new VideoEditingHubPage(_auth, _ffmpegService, _truncatePresetService, _shortsCutterProjects));
    }

    private async void OnCalendarClicked(object? sender, EventArgs e)
    {
        await OpenCalendarFromHomeAsync();
    }

    private async void OnSubActivitiesClicked(object? sender, EventArgs e)
    {
        var page = new SubActivitiesPage(_auth, _subActivityService);
        await Navigation.PushAsync(page);
    }

    private async void OnLearningClicked(object? sender, EventArgs e)
    {
        var page = new LearningPage(_auth, _learning, _activities, _games);
        await Navigation.PushAsync(page);
    }

    private async void OnDatabasesClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("databases");
    }

    private async void OnOrganizationClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new OrganizationPage(_db, _auth));
    }

    private async void OnAllowancesClicked(object? sender, EventArgs e)
    {
        var page = new AllowancesPage(_auth, _allowanceService);
        await Navigation.PushAsync(page);
    }

    private async void OnDeadlinesClicked(object? sender, EventArgs e)
    {
        var page = new DeadlinesHubPage(_auth, _deadlineService);
        await Navigation.PushAsync(page);
    }

    private async void OnDailyDeadlinesClicked(object? sender, EventArgs e)
    {
        var page = new DailyDeadlinesPage(
            _auth, _dailyDeadlineService, _activities,
            _privacyMode, _games);
        await Navigation.PushAsync(page);
    }

    private async void OnDailyChampionsClicked(object? sender, EventArgs e)
    {
        await MarkDatesCompetitionVisitedTodayAsync();
        var page = new DailyChampionsPage(_auth, _featService);
        await Navigation.PushAsync(page);
    }

    private async void OnMotivationClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(
            new MotivationHubPage(_auth, _motivationService));
    }

    private async void OnDesignationsClicked(object? sender, EventArgs e)
    {
        var page = new DesignationsPage(_auth, _designationService);
        await Navigation.PushAsync(page);
    }

    private async void OnDragonsClicked(object? sender, EventArgs e)
    {
        var page = new DragonsHubPage(_auth, _dragons, _attempts);
        await Navigation.PushAsync(page);
    }

    private async void OnEmotionalManagementClicked(object? sender, EventArgs e)
    {
        var page = new EmotionalManagementHubPage(_auth, _emotionService, _ideas);
        await Navigation.PushAsync(page);
    }

    private async void OnStreaksClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("streakdashboard");
    }

    private async void OnTasksClicked(object? sender, EventArgs e)
    {
        var page = new TasksPage(_auth, _taskService, _challengeService, _sequenceTaskService, _ideas, _db);
        await Navigation.PushAsync(page);
    }

    private async void OnToBeTestedClicked(object? sender, EventArgs e)
    {
        var page = new ToBeTestedPage(_auth, _activities, _games, _exp);
        await Navigation.PushAsync(page);
    }

    private async void OnCountdownsClicked(object? sender, EventArgs e)
    {
        var page = new CountdownsHomePage(_auth, _countdowns);
        await Navigation.PushAsync(page);
    }

    private async void OnSettingsClicked(object? sender, EventArgs e)
    {
        await NavigateToSettingsAsync();
    }

    private async void OnAudioLibraryClicked(object? sender, EventArgs e)
    {
        var page = new AudioLibraryPage(_auth, _audioLibService);
        await Navigation.PushAsync(page);
    }

    private async void OnMoneyManagementClicked(object? sender, EventArgs e)
    {
        var page = new MoneyManagementHubPage(_auth, _moneyManagement, _recurringExpenditureService);
        await Navigation.PushAsync(page);
    }

    private async void OnListsClicked(object? sender, EventArgs e)
    {
        var page = new ListsPage(_auth, _listsService);
        await Navigation.PushAsync(page);
    }

    private async void OnJournalClicked(object? sender, EventArgs e)
    {
        var journalService =
            Application.Current?.Handler?.MauiContext?
            .Services.GetService<JournalService>();
        if (journalService == null)
            return;
        var page = new JournalPage(
            _auth, journalService, _ideaLogger);
        await Navigation.PushAsync(page);
    }

    private async void OnLifePathsClicked(object? sender, EventArgs e)
    {
        var lifePathService =
            Application.Current?.Handler
                ?.MauiContext?.Services
                .GetService<LifePathService>();
        var privacyMode =
            Application.Current?.Handler
                ?.MauiContext?.Services
                .GetService<PrivacyModeService>();
        var page = new LifePathsPage(
            _auth,
            _games,
            _db,
            lifePathService,
            privacyMode);
        await Navigation.PushAsync(page);
    }

    private async void OnWebsiteBuilderClicked(object? sender, EventArgs e)
    {
        var page = new WebsiteBuilderPage(
            _auth, _websiteProjects, _websiteIdeas, _devWorkflowService);
        await Navigation.PushAsync(page);
    }

    private async void OnZeroCountsClicked(object? sender, EventArgs e)
    {
        var page = new ZeroCountsPage(_auth, _activities, _games);
        await Navigation.PushAsync(page);
    }

    private async void OnFileSorterClicked(object? sender, EventArgs e)
    {
        var page = Application.Current?.Handler?.MauiContext?.Services
            .GetService<FileSorterPage>();
        if (page != null)
            await Navigation.PushAsync(page);
    }

    private async void OnLogoutClicked(object? sender, EventArgs e)
    {
        await LogoutAsync();
    }

    private async void OnHomeMenuClicked(object? sender, EventArgs e)
    {
        string action = await DisplayActionSheet(
            "Home",
            "Cancel",
            null,
            "Refresh",
            "Manual Backup",
            "Daily Login Prompts",
            "Settings",
            "Logout");

        if (string.IsNullOrEmpty(action) || action == "Cancel") return;

        switch (action)
        {
            case "Refresh":
                await LoadDataAsync();
                break;
            case "Manual Backup":
                var result = await _backup.ManualBackupAsync();
                await DisplayAlert(result.success ? "Backup Created" : "Backup Failed", result.message, "OK");
                break;
            case "Daily Login Prompts":
                await Navigation.PushAsync(new DailyLoginPromptsPage(_auth, _dailyLoginPrompts));
                break;
            case "Settings":
                await NavigateToSettingsAsync();
                break;
            case "Logout":
                await LogoutAsync();
                break;
        }
    }

    private async void OnSecondaryQueueActionsClicked(object? sender, EventArgs e)
    {
        if (!await _ownerMode.IsUnlockedAsync())
        {
            await RefreshOwnerModeUiAsync();
            return;
        }

        var action = await SecondaryQueueActionsPage.ShowAsync(Navigation);
        switch (action)
        {
            case SecondaryQueueAction.LogIdea:
                await _ideaLogger.LogIdeaAsync(
                    new IdeaLogRequest { Username = _auth.CurrentUsername },
                    IdeaLogMode.Interactive,
                    this);
                break;

            case SecondaryQueueAction.AddPendingActivityIdea:
                await ShowQueuePendingActivityIdeaAsync();
                break;
        }
    }

    private async void OnSecondaryQueueToolbarClicked(object? sender, EventArgs e)
    {
        if (!_deviceMode.IsReadOnly)
        {
            await RefreshOwnerModeUiAsync();
            return;
        }

        var action = await DisplayActionSheet(
            "Secondary Queue",
            "Cancel",
            null,
            "Sync Queued Operations");

        if (action == "Sync Queued Operations")
        {
            await Navigation.PushAsync(new QueuedOperationsPage(
                _sync,
                _applier,
                _db,
                _auth,
                _activities,
                _games,
                _pendingIdeas,
                _operationQueue));
        }
    }

    private async Task ShowQueuePendingActivityIdeaAsync()
    {
        var games = await _games.GetGamesAsync(_auth.CurrentUsername);
        if (games.Count == 0)
        {
            await DisplayAlert("No Games", "Create an active game before adding a pending activity idea.", "OK");
            return;
        }

        var input = await QueuePendingActivityIdeaPage.ShowAsync(
            Navigation,
            games.Select(game => game.DisplayName).ToList());
        if (input == null)
            return;

        await _operationQueue.EnqueueAsync("pending_activity_idea_added", new
        {
            username = _auth.CurrentUsername.Trim(),
            game = input.GameName.Trim(),
            activity_name = input.ActivityName.Trim(),
            activity_category = input.Category.Trim(),
            created_at = DateTime.UtcNow
        });

        await DisplayAlert("Activity Idea Queued", $"{input.ActivityName} was added to the secondary queue.", "OK");
    }

    private enum SecondaryQueueAction
    {
        None,
        LogIdea,
        AddPendingActivityIdea
    }

    private sealed class SecondaryQueueActionsPage : ContentPage
    {
        private readonly TaskCompletionSource<SecondaryQueueAction> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private SecondaryQueueActionsPage()
        {
            Title = "Secondary Queue Actions";
            this.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

            var logIdeaButton = CreateActionButton("💡 Log Idea");
            logIdeaButton.Clicked += async (_, _) => await CompleteAsync(SecondaryQueueAction.LogIdea);

            var pendingActivityButton = CreateActionButton("➕ Add Pending Activity Idea");
            pendingActivityButton.Clicked += async (_, _) => await CompleteAsync(SecondaryQueueAction.AddPendingActivityIdea);

            var cancelButton = (new Button
            {
                Text = "Cancel",
                CornerRadius = 8
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
            cancelButton.Clicked += async (_, _) => await CompleteAsync(SecondaryQueueAction.None);

            Content = new Grid
            {
                Padding = 24,
                Children =
                {
                    (new Frame
                    {
                        CornerRadius = 16,
                        Padding = 24,
                        HasShadow = true,
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center,
                        MaximumWidthRequest = 480,
                        Content = new VerticalStackLayout
                        {
                            Spacing = 14,
                            Children =
                            {
                                (new Label
                                {
                                    Text = "Secondary Queue Actions",
                                    FontSize = 22,
                                    FontAttributes = FontAttributes.Bold,
                                    HorizontalTextAlignment = TextAlignment.Center
                                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                                (new Label
                                {
                                    Text = "Queue an operation for the master device without changing this device's mode.",
                                    FontSize = 13,
                                    HorizontalTextAlignment = TextAlignment.Center
                                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2),
                                logIdeaButton,
                                pendingActivityButton,
                                cancelButton
                            }
                        }
                    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                }
            };
        }

        private static Button CreateActionButton(string text) => (new Button(){
            Text = text,
            CornerRadius = 8,
            HeightRequest = 50
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        private async Task CompleteAsync(SecondaryQueueAction action)
        {
            await Navigation.PopModalAsync();
            _completion.TrySetResult(action);
        }

        protected override bool OnBackButtonPressed()
        {
            _completion.TrySetResult(SecondaryQueueAction.None);
            return base.OnBackButtonPressed();
        }

        public static async Task<SecondaryQueueAction> ShowAsync(INavigation navigation)
        {
            var page = new SecondaryQueueActionsPage();
            await navigation.PushModalAsync(page);
            return await page._completion.Task;
        }
    }

    private sealed record QueuePendingActivityIdeaInput(
        string GameName,
        string ActivityName,
        string Category);

    private sealed class QueuePendingActivityIdeaPage : ContentPage
    {
        private readonly TaskCompletionSource<QueuePendingActivityIdeaInput?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Picker _gamePicker;
        private readonly Entry _activityNameEntry;
        private readonly Entry _categoryEntry;

        private QueuePendingActivityIdeaPage(List<string> gameNames)
        {
            Title = "Add Pending Activity Idea";
            this.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

            _gamePicker = (new Picker
            {
                Title = "Select game",
                ItemsSource = gameNames
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
            if (gameNames.Count > 0)
                _gamePicker.SelectedIndex = 0;

            _activityNameEntry = (new Entry
            {
                Placeholder = "Activity name"
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
            _categoryEntry = (new Entry
            {
                Placeholder = "Category"
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);

            var saveButton = (new Button
            {
                Text = "Save to Queue",
                CornerRadius = 8
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            saveButton.Clicked += OnSaveClicked;

            var cancelButton = (new Button
            {
                Text = "Cancel",
                CornerRadius = 8
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
            cancelButton.Clicked += async (_, _) => await CompleteAsync(null);

            Content = new Grid
            {
                Padding = 24,
                Children =
                {
                    (new Frame
                    {
                        CornerRadius = 16,
                        Padding = 24,
                        HasShadow = true,
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center,
                        MaximumWidthRequest = 520,
                        Content = new VerticalStackLayout
                        {
                            Spacing = 12,
                            Children =
                            {
                                (new Label
                                {
                                    Text = "Add Pending Activity Idea",
                                    FontSize = 22,
                                    FontAttributes = FontAttributes.Bold
                                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                                _gamePicker,
                                _activityNameEntry,
                                _categoryEntry,
                                saveButton,
                                cancelButton
                            }
                        }
                    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                }
            };
        }

        private async void OnSaveClicked(object? sender, EventArgs e)
        {
            if (_gamePicker.SelectedItem is not string gameName ||
                string.IsNullOrWhiteSpace(_activityNameEntry.Text) ||
                string.IsNullOrWhiteSpace(_categoryEntry.Text))
            {
                await DisplayAlert("Missing Information", "Select a game and enter an activity name and category.", "OK");
                return;
            }

            await CompleteAsync(new QueuePendingActivityIdeaInput(
                gameName,
                _activityNameEntry.Text,
                _categoryEntry.Text));
        }

        private async Task CompleteAsync(QueuePendingActivityIdeaInput? result)
        {
            await Navigation.PopModalAsync();
            _completion.TrySetResult(result);
        }

        protected override bool OnBackButtonPressed()
        {
            _completion.TrySetResult(null);
            return base.OnBackButtonPressed();
        }

        public static async Task<QueuePendingActivityIdeaInput?> ShowAsync(
            INavigation navigation,
            List<string> gameNames)
        {
            var page = new QueuePendingActivityIdeaPage(gameNames);
            await navigation.PushModalAsync(page);
            return await page._completion.Task;
        }
    }

    private async void OnQuickAccessClicked(object? sender, EventArgs e)
    {
        var actions = await _quickAccessService.GetAllAsync(_auth.CurrentUsername);
        var options = new List<string> { "➕ Add new quick access action" };
        if (actions.Count > 0)
            options.Add("⚙️ Manage actions");

        options.AddRange(actions.Select(a => a.Title));

        var pick = await DisplayActionSheet(
            "Quick Access",
            "Cancel",
            null,
            options.ToArray());

        if (string.IsNullOrWhiteSpace(pick) || pick == "Cancel") return;

        if (pick == "➕ Add new quick access action")
        {
            await ShowAddQuickAccessActionFlowAsync();
            return;
        }

        if (pick == "⚙️ Manage actions")
        {
            await ShowManageActionsModalAsync();
            return;
        }

        var action = actions.FirstOrDefault(a => a.Title == pick);
        if (action == null) return;

        await ExecuteQuickAccessActionAsync(action);
    }

    private async Task ShowAddQuickAccessActionFlowAsync()
    {
        var actionType = await DisplayActionSheet(
            "Action type:",
            "Cancel",
            null,
            "Open video",
            "Prompt wrap (prefix)",
            "Prompt wrap (suffix)",
            "Copy to clipboard");

        if (actionType == "Cancel" || string.IsNullOrWhiteSpace(actionType)) return;

        if (actionType == "Open video")
        {
            var title = await DisplayPromptAsync(
                "Action title",
                "Give this action a display name:",
                initialValue: "");

            if (string.IsNullOrWhiteSpace(title)) return;

            var fileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.WinUI, new[] { ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".m4v" } },
                { DevicePlatform.Android, new[] { "video/*" } },
                { DevicePlatform.iOS, new[] { "public.movie" } }
            });

            var pickOptions = new PickOptions
            {
                PickerTitle = "Pick video file",
                FileTypes = fileTypes
            };

            FileResult? result;
            try
            {
                result = await FilePicker.Default.PickAsync(pickOptions);
            }
            catch (Exception ex)
            {
                await DisplayAlert("Picker error", $"Could not open file picker:\n{ex.Message}", "OK");
                return;
            }

            if (result == null) return;

            var filePath = result.FullPath;

            if (!File.Exists(filePath))
            {
                await DisplayAlert("File not found", "That file does not exist.", "OK");
                return;
            }

            await _quickAccessService.CreateAsync(_auth.CurrentUsername, title.Trim(), "open_video", filePath);
            await DisplayAlert("Added", $"Quick access action '{title.Trim()}' saved.", "OK");
        }

        if (actionType == "Prompt wrap (prefix)" || actionType == "Prompt wrap (suffix)")
        {
            var promptType = actionType == "Prompt wrap (prefix)" ? "prefix" : "suffix";

            var title = await DisplayPromptAsync(
                "Action title",
                "Give this action a display name:",
                initialValue: "");

            if (string.IsNullOrWhiteSpace(title)) return;

            var promptText = await ShowFixedPromptEditorAsync(
                $"{(promptType == "prefix" ? "Prefix" : "Suffix")} prompt text",
                $"Enter the fixed prompt that will be {(promptType == "prefix" ? "prepended to" : "appended to")} the pasted content:",
                "");

            if (string.IsNullOrWhiteSpace(promptText)) return;

            await _quickAccessService.CreateAsync(
                _auth.CurrentUsername,
                title.Trim(),
                "prompt_wrap",
                "",
                promptType,
                promptText);

            await DisplayAlert("Added", $"Quick access action '{title.Trim()}' saved.", "OK");
        }

        if (actionType == "Copy to clipboard")
        {
            var title = await DisplayPromptAsync(
                "Action title",
                "Give this action a display name:",
                initialValue: "");

            if (string.IsNullOrWhiteSpace(title)) return;

            var text = await ShowFixedPromptEditorAsync(
                "Clipboard text",
                "Enter the text this action will copy to clipboard when tapped:",
                "");

            if (string.IsNullOrWhiteSpace(text)) return;

            await _quickAccessService.CreateAsync(
                _auth.CurrentUsername,
                title.Trim(),
                "copy_to_clipboard",
                "",
                promptType: null,
                promptText: text);

            await DisplayAlert("Added", $"Quick access action '{title.Trim()}' saved.", "OK");
        }
    }

    private async Task<string?> ShowFixedPromptEditorAsync(string title, string instruction, string initialText)
    {
        var tcs = new TaskCompletionSource<string?>();
        var parent = Content as Grid;
        if (parent == null) return null;

        var overlay = (new Grid { }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

        var editor = (new Editor
        {
            Text = initialText,
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 300,
            Placeholder = "Paste or type the fixed prompt text here..."
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);

        var saveBtn = (new Button
        {
            Text = "Save"
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        var cancelBtn = (new Button
        {
            Text = "Cancel"
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        saveBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(editor.Text ?? "");
        };

        cancelBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(null);
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 520,
            MinimumHeightRequest = 420,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    new Label { Text = title, FontSize = 18, FontAttributes = FontAttributes.Bold },
                    (new Label { Text = instruction, FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2),
                    editor,
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        HorizontalOptions = LayoutOptions.End,
                        Children = { cancelBtn, saveBtn }
                    }
                }
            }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        return await tcs.Task;
    }

    private async Task ExecuteQuickAccessActionAsync(QuickAccessAction action)
    {
        if (action.ActionType == "open_video")
        {
            if (!File.Exists(action.FilePath))
            {
                var delete = await DisplayAlert(
                    "File not found",
                    $"The file for '{action.Title}' is missing:\n{action.FilePath}\n\nDelete this action?",
                    "Delete",
                    "Keep");
                if (delete)
                {
                    await _quickAccessService.DeleteAsync(action.Id);
                }
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = action.FilePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                await DisplayAlert("Open failed", $"Could not open the file:\n{ex.Message}", "OK");
            }
        }
        else if (action.ActionType == "prompt_wrap")
        {
            if (string.IsNullOrWhiteSpace(action.PromptText))
            {
                await DisplayAlert("Action broken", "This wrap action has no fixed prompt text. Delete and recreate it.", "OK");
                return;
            }

            await ShowPromptWrapModalAsync(action);
        }
        else if (action.ActionType == "copy_to_clipboard")
        {
            if (string.IsNullOrWhiteSpace(action.PromptText))
            {
                await DisplayAlert("Action broken", "This copy action has no text. Delete and recreate it.", "OK");
                return;
            }

            try
            {
                await Clipboard.SetTextAsync(action.PromptText);
                await DisplayAlert("Copied", "Text copied to clipboard.", "OK");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Copy failed", ex.Message, "OK");
            }
        }
        else
        {
            await DisplayAlert("Unsupported action", $"Action type '{action.ActionType}' is not supported.", "OK");
        }
    }

    private async Task ShowPromptWrapModalAsync(QuickAccessAction action)
    {
        var tcs = new TaskCompletionSource<bool>();
        var parent = Content as Grid;
        if (parent == null) return;

        var overlay = (new Grid { }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

        // Load last input from Preferences
        string lastInput = Preferences.Default.Get(GetPromptWrapLastInputKey(action.Id), "");

        var userEditor = new Editor
        {
            AutoSize = EditorAutoSizeOption.Disabled,
#if ANDROID
            HeightRequest = 150,
#else
            HeightRequest = 300,
#endif
            FontSize = 14,
            Placeholder = "Paste content to wrap here, or use the button below...",
            Text = ""
        };
        userEditor.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);

        // Status label for feedback
        var statusLabel = (new Label
        {
            Text = "",
            FontSize = 12,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText3);

        var pasteButton = (new Button
        {
            Text = " Paste from Clipboard",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        pasteButton.Clicked += async (_, _) =>
        {
            try
            {
                if (Clipboard.HasText)
                {
                    var text = await Clipboard.GetTextAsync();
                    if (!string.IsNullOrEmpty(text))
                        userEditor.Text = text;
                }
            }
            catch { }
        };

        var clearButton = (new Button
        {
            Text = "️ Clear",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ErrorText);
        clearButton.Clicked += (_, _) =>
        {
            userEditor.Text = "";
        };

        var restoreButton = (new Button
        {
            Text = "↩️ Restore Last",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13,
            IsVisible = !string.IsNullOrWhiteSpace(lastInput)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        restoreButton.Clicked += (_, _) =>
        {
            userEditor.Text = lastInput;
            statusLabel.Text = "Restored last input.";
            statusLabel.IsVisible = true;
        };

        var wrapAndCopyButton = (new Button
        {
            Text = "✅ Wrap and Copy",
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 44,
            FontSize = 14
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        wrapAndCopyButton.Clicked += async (_, _) =>
        {
            var userText = userEditor.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(userText))
            {
                statusLabel.Text = "Nothing to wrap — paste or type something first.";
                statusLabel.ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1);
                statusLabel.IsVisible = true;
                return;
            }

            // Save to Preferences for next time
            Preferences.Default.Set(GetPromptWrapLastInputKey(action.Id), userText);

            string wrapped;
            if (action.PromptType == "prefix")
                wrapped = $"{action.PromptText}\n\n{userText}";
            else
                wrapped = $"{userText}\n\n{action.PromptText}";

            try
            {
                await Clipboard.SetTextAsync(wrapped);
                statusLabel.Text = "Copied to clipboard!";
                statusLabel.ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1);
                statusLabel.IsVisible = true;
            }
            catch (Exception ex)
            {
                statusLabel.Text = $"Copy failed: {ex.Message}";
                statusLabel.ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1);
                statusLabel.IsVisible = true;
            }
        };

        var closeButton = (new Button
        {
            Text = "Close",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        closeButton.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(true);
        };

        var promptPreview = (new Label
        {
            Text = $"Fixed {action.PromptType}: {(action.PromptText?.Length > 80 ? action.PromptText[..80] + "..." : action.PromptText)}",
            FontSize = 11,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);

        var buttonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Children = { pasteButton, clearButton, restoreButton }
        };

        var card = new Frame
        {
            CornerRadius = 12,
            Padding = 16,
#if ANDROID
            WidthRequest = 340,
#else
            WidthRequest = 560,
#endif
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new ScrollView
            {
                Content = new VerticalStackLayout
                {
                    Spacing = 10,
                    Children =
                    {
                        (new Label
                        {
                            Text = action.Title,
                            FontSize = 18,
                            FontAttributes = FontAttributes.Bold
                        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                        promptPreview,
                        userEditor,
                        buttonRow,
                        statusLabel,
                        wrapAndCopyButton,
                        closeButton
                    }
                }
            }
        };

        card.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        await tcs.Task;
    }

    /*
    private async Task ShowPromptWrapModalAsync_Old(QuickAccessAction action)
    {
        var tcs = new TaskCompletionSource<bool>();
        var parent = Content as Grid;
        if (parent == null) return;

        var overlay = new Grid { BackgroundColor = AppColors.Get(ThemeKey.Overlay) };

        var isPrefix = action.PromptType == "prefix";
        var typeLabel = isPrefix ? "prefix" : "suffix";

        var userEditor = new Editor
        {
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 300,
            BackgroundColor = AppColors.Get(ThemeKey.SecondarySurface),
            Placeholder = "Paste content to wrap here, or use the button below..."
        };

        var pasteBtn = new Button
        {
            Text = " Paste from clipboard",
            BackgroundColor = AppColors.Get(ThemeKey.InfoButtonBackground),
            TextColor = AppColors.Get(ThemeKey.ButtonPrimaryText),
            CornerRadius = 8
        };

        pasteBtn.Clicked += async (_, _) =>
        {
            try
            {
                var clip = await Clipboard.GetTextAsync();
                if (!string.IsNullOrWhiteSpace(clip))
                    userEditor.Text = clip;
            }
            catch (Exception ex)
            {
                await DisplayAlert("Clipboard error", ex.Message, "OK");
            }
        };

        var wrapBtn = new Button
        {
            Text = "✂️ Wrap and copy",
            BackgroundColor = AppColors.Get(ThemeKey.SuccessButtonBackground),
            TextColor = AppColors.Get(ThemeKey.ButtonPrimaryText),
            CornerRadius = 8
        };

        wrapBtn.Clicked += async (_, _) =>
        {
            var userText = (userEditor.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(userText))
            {
                await DisplayAlert("Nothing to wrap", "Paste or type some text first.", "OK");
                return;
            }

            var fixedText = action.PromptText ?? "";
            var separator = "\n\n";
            var wrapped = isPrefix
                ? $"{fixedText}{separator}{userText}"
                : $"{userText}{separator}{fixedText}";

            try
            {
                await Clipboard.SetTextAsync(wrapped);
                parent.Children.Remove(overlay);
                tcs.TrySetResult(true);
                await DisplayAlert("Copied", "Wrapped text copied to clipboard.", "OK");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Copy failed", ex.Message, "OK");
            }
        };

        var cancelBtn = new Button
        {
            Text = "Cancel",
            BackgroundColor = AppColors.Get(ThemeKey.DisabledButtonBackground),
            TextColor = AppColors.Get(ThemeKey.ButtonPrimaryText),
            CornerRadius = 8
        };

        cancelBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(false);
        };

        var buttonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.End,
            Children = { cancelBtn, pasteBtn, wrapBtn }
        };

        var card = new Frame
        {
            BackgroundColor = AppColors.Get(ThemeKey.CardBackground),
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 560,
            MinimumHeightRequest = 460,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    new Label { Text = action.Title, FontSize = 18, FontAttributes = FontAttributes.Bold },
                    new Label
                    {
                        Text = $"Type: {typeLabel} — paste content and tap Wrap and copy.",
                        FontSize = 12,
                        TextColor = AppColors.Get(ThemeKey.CardText2),
                        FontAttributes = FontAttributes.Italic
                    },
                    userEditor,
                    buttonRow
                }
            }
        };

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        await tcs.Task;
    }

    */
    private async Task ShowManageActionsModalAsync()
    {
        var tcs = new TaskCompletionSource<bool>();
        var parent = Content as Grid;
        if (parent == null) return;

        var overlay = (new Grid { }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        var listStack = new VerticalStackLayout { Spacing = 6 };

        async Task RebuildListAsync()
        {
            listStack.Children.Clear();
            var actions = await _quickAccessService.GetAllAsync(_auth.CurrentUsername);
            if (actions.Count == 0)
            {
                listStack.Children.Add((new Label
                {
                    Text = "No actions to manage.",
                    FontSize = 13,
                    FontAttributes = FontAttributes.Italic,
                    HorizontalOptions = LayoutOptions.Center,
                    Margin = new Thickness(0, 20)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
                return;
            }

            for (var i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                var isFirst = i == 0;
                var isLast = i == actions.Count - 1;

                var row = (new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = GridLength.Auto }
                    },
                    Padding = new Thickness(8, 6)
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface);

                var titleLabel = new Label
                {
                    Text = $"{a.Title} ({TypeToDisplay(a.ActionType)})",
                    FontSize = 14,
                    VerticalOptions = LayoutOptions.Center
                };

                var upBtn = (new Button
                {
                    Text = "⬆️",
                    FontSize = 14,
                    WidthRequest = 36,
                    HeightRequest = 32,
                    IsEnabled = !isFirst
                }).ThemeColor(VisualElement.BackgroundColorProperty, isFirst ? ThemeKey.NeutralButtonBackground : ThemeKey.InfoBackground);

                var downBtn = (new Button
                {
                    Text = "⬇️",
                    FontSize = 14,
                    WidthRequest = 36,
                    HeightRequest = 32,
                    IsEnabled = !isLast
                }).ThemeColor(VisualElement.BackgroundColorProperty, isLast ? ThemeKey.NeutralButtonBackground : ThemeKey.InfoBackground);

                var delBtn = (new Button
                {
                    Text = "🗑️",
                    FontSize = 14,
                    WidthRequest = 36,
                    HeightRequest = 32
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorBackground);

                upBtn.Clicked += async (_, _) =>
                {
                    await _quickAccessService.MoveUpAsync(a.Id);
                    await RebuildListAsync();
                };

                downBtn.Clicked += async (_, _) =>
                {
                    await _quickAccessService.MoveDownAsync(a.Id);
                    await RebuildListAsync();
                };

                delBtn.Clicked += async (_, _) =>
                {
                    var confirm = await DisplayAlert(
                        "Delete action?",
                        $"Delete '{a.Title}'? This cannot be undone.",
                        "Delete",
                        "Cancel");
                    if (!confirm) return;
                    await _quickAccessService.DeleteAsync(a.Id);
                    await RebuildListAsync();
                };

                var buttonRow = new HorizontalStackLayout
                {
                    Spacing = 4,
                    Children = { upBtn, downBtn, delBtn }
                };

                row.Add(titleLabel, 0, 0);
                row.Add(buttonRow, 1, 0);
                listStack.Children.Add(row);
            }
        }

        await RebuildListAsync();

        var closeBtn = (new Button
        {
            Text = "Close",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        closeBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(true);
        };

        var scroll = new ScrollView
        {
            HeightRequest = 400,
            Content = listStack
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 520,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    new Label { Text = "⚙️ Manage quick access actions", FontSize = 18, FontAttributes = FontAttributes.Bold },
                    (new Label
                    {
                        Text = "Reorder with ⬆️/⬇️, delete with 🗑️. Order controls how they appear in the quick access menu.",
                        FontSize = 12
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                    scroll,
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        HorizontalOptions = LayoutOptions.End,
                        Children = { closeBtn }
                    }
                }
            }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        await tcs.Task;
    }

    private static string TypeToDisplay(string actionType) => actionType switch
    {
        "open_video" => "video",
        "prompt_wrap" => "wrap",
        "copy_to_clipboard" => "copy",
        _ => actionType
    };

    private async Task NavigateToSettingsAsync()
    {
        var page = new SettingsPage(
            _auth, _db, _backup, _buttonVisibility,
            resetTime: _resetTime,
            appSettings: _appSettings,
            ownerMode: _ownerMode);
        await Navigation.PushAsync(page);
    }

    private async Task OpenCalendarFromHomeAsync()
    {
        await MarkCalendarVisitedTodayAsync();
        var page = new CalendarPage(_auth, _taskService, _ideas, _db, routineService: _routineService, postponedTaskService: _postponedTaskService);
        await Navigation.PushAsync(page);
    }

    private async Task<bool> ShouldBlockGamesUntilCalendarVisitAsync()
    {
        if (!await GetCalendarBeforeGamesBlockEnabledAsync())
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? lastVisited = null;
        lastVisited = await _appSettings.GetAsync(
            _auth.CurrentUsername, GetCalendarVisitedStorageKey());
        return lastVisited != today;
    }

    private async Task MarkCalendarVisitedTodayAsync()
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await _appSettings.SetAsync(
            _auth.CurrentUsername, GetCalendarVisitedStorageKey(), today);
    }

    private async Task<bool> GetCalendarBeforeGamesBlockEnabledAsync()
    {
        string? value = null;
        value = await _appSettings.GetAsync(
            _auth.CurrentUsername, GetCalendarBeforeGamesBlockStorageKey());
        return value != "false";
    }

    private async Task SetCalendarBeforeGamesBlockEnabledAsync(bool enabled)
    {
        await _appSettings.SetAsync(
            _auth.CurrentUsername, GetCalendarBeforeGamesBlockStorageKey(),
            enabled ? "true" : "false");
    }

    private string GetCalendarVisitedStorageKey() => $"home_calendar_visited_{_auth.CurrentUsername}";

    private string GetCalendarBeforeGamesBlockStorageKey() => $"home_block_games_until_calendar_{_auth.CurrentUsername}";

    private async Task<bool> ShouldBlockGamesUntilDatesCompetitionVisitAsync()
    {
        if (!await GetDatesCompetitionBeforeGamesBlockEnabledAsync())
            return false;

        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? lastVisited = null;
        lastVisited = await _appSettings.GetAsync(
            _auth.CurrentUsername, GetDatesCompetitionVisitedStorageKey());
        return lastVisited != today;
    }

    private async Task MarkDatesCompetitionVisitedTodayAsync()
    {
        string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await _appSettings.SetAsync(
            _auth.CurrentUsername, GetDatesCompetitionVisitedStorageKey(), today);
    }

    private async Task<bool> GetDatesCompetitionBeforeGamesBlockEnabledAsync()
    {
        string? value = null;
        value = await _appSettings.GetAsync(
            _auth.CurrentUsername, GetDatesCompetitionBeforeGamesBlockStorageKey());
        return value != "false";
    }

    private async Task SetDatesCompetitionBeforeGamesBlockEnabledAsync(bool enabled)
    {
        await _appSettings.SetAsync(
            _auth.CurrentUsername, GetDatesCompetitionBeforeGamesBlockStorageKey(),
            enabled ? "true" : "false");
    }

    private string GetDatesCompetitionVisitedStorageKey() => $"home_dates_competition_visited_{_auth.CurrentUsername}";

    private string GetDatesCompetitionBeforeGamesBlockStorageKey() => $"home_block_games_until_dates_competition_{_auth.CurrentUsername}";

    private async Task<bool> GetWebsiteBuilderInterruptEnabledAsync()
    {
        string? value = null;
        value = await _appSettings.GetAsync(
            _auth.CurrentUsername, GetWebsiteBuilderInterruptEnabledKey());
        return value != "0";
    }

    private string GetWebsiteBuilderInterruptEnabledKey() => $"website_builder_interrupt_enabled_{_auth.CurrentUsername}";

    private string GetWebsiteBuilderInterruptShownKey(string date) => $"website_builder_interrupt_shown_{_auth.CurrentUsername}_{date}";

    private async Task LogoutAsync()
    {
        await _backup.AutoBackupAsync("logout");

        _auth.Logout();

        // RESET STACK — ANDROID REQUIRED
        await Shell.Current.GoToAsync("//login");
    }

    private sealed class OwnerPassphrasePromptPage : ContentPage
    {
        private readonly TaskCompletionSource<string?> _completion = new();
        private readonly Entry _entry;
        private bool _isClosing;

        private OwnerPassphrasePromptPage()
        {
            Title = "Owner Mode";
            this.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

            _entry = (new Entry
            {
                Placeholder = "Passphrase",
                IsPassword = true
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText).ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText2);

            var saveButton = (new Button
            {
                Text = "Unlock",
                CornerRadius = 8,
                HeightRequest = 44
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            saveButton.Clicked += async (_, _) => await CloseAsync(_entry.Text ?? string.Empty);

            var cancelButton = (new Button
            {
                Text = "Cancel",
                CornerRadius = 8,
                HeightRequest = 44
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
            cancelButton.Clicked += async (_, _) => await CloseAsync(null);

            var buttons = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = GridLength.Star }
                },
                ColumnSpacing = 10
            };
            buttons.Add(cancelButton, 0, 0);
            buttons.Add(saveButton, 1, 0);

            Content = new Grid
            {
                Padding = 24,
                Children =
                {
                    (new Frame
                    {
                        CornerRadius = 12,
                        Padding = 20,
                        HasShadow = true,
                        VerticalOptions = LayoutOptions.Center,
                        HorizontalOptions = LayoutOptions.Fill,
                        Content = new VerticalStackLayout
                        {
                            Spacing = 14,
                            Children =
                            {
                                (new Label
                                {
                                    Text = "Enter Owner Passphrase",
                                    FontSize = 20,
                                    FontAttributes = FontAttributes.Bold
                                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                                _entry,
                                buttons
                            }
                        }
                    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                }
            };
        }

        protected override bool OnBackButtonPressed()
        {
            _ = CloseAsync(null);
            return true;
        }

        private async Task CloseAsync(string? result)
        {
            if (_isClosing)
                return;

            _isClosing = true;
            await Navigation.PopModalAsync();
            _completion.TrySetResult(result);
        }

        public static async Task<string?> ShowAsync(INavigation navigation)
        {
            var page = new OwnerPassphrasePromptPage();
            await navigation.PushModalAsync(page);
            return await page._completion.Task;
        }
    }

    private sealed class QueueSnoozeDatePage : ContentPage
    {
        private readonly TaskCompletionSource<DateTime?> _completion = new();
        private readonly DatePicker _datePicker;

        private QueueSnoozeDatePage()
        {
            Title = "Queue Reminder";
            this.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);

            _datePicker = (new DatePicker
            {
                Date = DateTime.Today.AddDays(7),
                MinimumDate = DateTime.Today.AddDays(1),
                MaximumDate = DateTime.Today.AddDays(90),
                HorizontalOptions = LayoutOptions.Fill
            }).ThemeColor(DatePicker.TextColorProperty, ThemeKey.InputText).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);

            var okButton = (new Button
            {
                Text = "OK",
                CornerRadius = 8,
                HeightRequest = 44
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            okButton.Clicked += async (_, _) =>
            {
                _completion.TrySetResult(_datePicker.Date);
                await Navigation.PopModalAsync();
            };

            var cancelButton = (new Button
            {
                Text = "Cancel",
                CornerRadius = 8,
                HeightRequest = 44
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
            cancelButton.Clicked += async (_, _) =>
            {
                _completion.TrySetResult(null);
                await Navigation.PopModalAsync();
            };

            var buttonGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = GridLength.Star }
                },
                ColumnSpacing = 10
            };
            buttonGrid.Add(cancelButton, 0, 0);
            buttonGrid.Add(okButton, 1, 0);

            Content = new Grid
            {
                Padding = 24,
                Children =
                {
                    (new Frame
                    {
                        CornerRadius = 12,
                        Padding = 20,
                        HasShadow = true,
                        VerticalOptions = LayoutOptions.Center,
                        HorizontalOptions = LayoutOptions.Fill,
                        Content = new VerticalStackLayout
                        {
                            Spacing = 16,
                            Children =
                            {
                                (new Label
                                {
                                    Text = "Don't remind me until",
                                    FontSize = 20,
                                    FontAttributes = FontAttributes.Bold
                                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                                _datePicker,
                                buttonGrid
                            }
                        }
                    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                }
            };
        }

        protected override bool OnBackButtonPressed()
        {
            _completion.TrySetResult(null);
            return base.OnBackButtonPressed();
        }

        public static async Task<DateTime?> ShowAsync(INavigation navigation)
        {
            var page = new QueueSnoozeDatePage();
            await navigation.PushModalAsync(page);
            return await page._completion.Task;
        }
    }
}
