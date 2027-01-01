using Microsoft.Extensions.Logging;
using CommunityToolkit.Maui;
using Bannister.Services;
using Bannister.Views;
using ConversationPractice.Services;
using ConversationPractice.Views;
using Microsoft.Maui.LifecycleEvents;


namespace Bannister;

public static class MauiProgram
{
    // The built container is available before pages acquire native handlers.
    internal static IServiceProvider? AppServices { get; private set; }

    public static MauiApp CreateMauiApp()
    {
        Microsoft.Maui.Handlers.EditorHandler.Mapper.AppendToMapping(nameof(Editor.TextColor),
            (handler, _) =>
            {
                var tint = AppColors.Get(ThemeKey.InputText).WithAlpha(0.28f);
                byte alpha = (byte)Math.Round(tint.Alpha * 255);
                byte red = (byte)Math.Round(tint.Red * 255);
                byte green = (byte)Math.Round(tint.Green * 255);
                byte blue = (byte)Math.Round(tint.Blue * 255);
#if ANDROID
                handler.PlatformView?.SetHighlightColor(Android.Graphics.Color.Argb(
                    alpha, red, green, blue));
#elif WINDOWS
                if (handler.PlatformView != null)
                    handler.PlatformView.SelectionHighlightColor =
                        new Microsoft.UI.Xaml.Media.SolidColorBrush(
                            Windows.UI.Color.FromArgb(alpha, red, green, blue));
#endif
            });
        Microsoft.Maui.Handlers.PickerHandler.Mapper.AppendToMapping(nameof(Picker.Title), (handler, _) =>
        {
            if (handler.VirtualView is Picker picker) ThemeColorExtensions.FixPickerHeader(picker);
        });
        Microsoft.Maui.Handlers.PickerHandler.Mapper.AppendToMapping(nameof(Picker.HeightRequest), (handler, _) =>
        {
            if (handler.VirtualView is Picker picker) ThemeColorExtensions.FixPickerHeader(picker);
        });
        Microsoft.Maui.Handlers.PickerHandler.Mapper.AppendToMapping(nameof(Picker.BackgroundColor), (handler, _) =>
        {
            if (handler.VirtualView is Picker picker) ThemeColorExtensions.FixPickerHeader(picker);
        });
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<AppMain>()
            .UseMauiCommunityToolkit()
            .UseMauiCommunityToolkitMediaElement();

#if WINDOWS
        Bannister.Platforms.Windows.NavigationBarTheme.Configure();
#endif

        // Set window to fullscreen/maximized
        builder.ConfigureLifecycleEvents(events =>
        {
#if WINDOWS
            events.AddWindows(windows => windows
                .OnWindowCreated(window =>
                {
                    IntPtr hWnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                    var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
                    var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);

                    var presenter = appWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter;
                    if (presenter != null)
                    {
                        var display = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                            windowId, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
                        var workArea = display.WorkArea;
                        appWindow.Resize(new Windows.Graphics.SizeInt32(workArea.Width - 350, workArea.Height));
                        appWindow.Move(new Windows.Graphics.PointInt32(workArea.X, workArea.Y));
                    }
                }));
#endif
        });



        // Services
        // NOTE: DeviceModeService must be registered before DatabaseService — DatabaseService
        // takes it as a constructor dependency to decide between master and secondary modes.
        builder.Services.AddSingleton<DeviceModeService>();
        builder.Services.AddSingleton<OperationQueueService>();
        builder.Services.AddSingleton<DatabaseService>();
        builder.Services.AddSingleton<SyncService>();
        builder.Services.AddSingleton<SyncCounterService>();
        builder.Services.AddSingleton<SharedActivityService>();
        builder.Services.AddSingleton<AuthService>();
        builder.Services.AddSingleton<OperationApplierService>();
        builder.Services.AddSingleton<PendingActivityIdeaService>();
        builder.Services.AddSingleton<GameService>();
        builder.Services.AddSingleton<EscalationHistoryService>();
        builder.Services.AddSingleton<ActivityService>();
        builder.Services.AddSingleton<CappedPossibleService>();
        builder.Services.AddSingleton<ActivitySuggestionService>();
        builder.Services.AddSingleton<ExpService>();
        builder.Services.AddSingleton<CapMonsterService>();
        builder.Services.AddSingleton<LevelMeaningService>();
        builder.Services.AddSingleton<ExpCalibrationService>();
        builder.Services.AddSingleton<ExpAuditService>();
        builder.Services.AddSingleton<InBetweenSpotService>();
        builder.Services.AddSingleton<BlindLevelAssessmentService>();
        builder.Services.AddSingleton<FocusContextService>();
        builder.Services.AddSingleton<ExpAwarder>();
        builder.Services.AddSingleton<EscalationCapService>();
        builder.Services.AddSingleton<OuterGameService>();
        builder.Services.AddSingleton<DragonService>();
        builder.Services.AddSingleton<AttemptService>();
        builder.Services.AddSingleton<BackupService>();
        builder.Services.AddSingleton<StreakService>();
        builder.Services.AddSingleton<StreakGoalService>();
        builder.Services.AddSingleton<NewHabitService>();
        builder.Services.AddSingleton<CountdownService>();
        builder.Services.AddSingleton<LearningService>();
        builder.Services.AddSingleton<PromptService>();
        builder.Services.AddSingleton<StoryProductionService>();
        builder.Services.AddSingleton<WritingExperimentService>();
        builder.Services.AddSingleton<ClipsExperimentService>();
        builder.Services.AddSingleton<VideoGenExperimentService>();
        builder.Services.AddSingleton<PromptTechniqueService>();
        builder.Services.AddSingleton<FFmpegService>();
        builder.Services.AddSingleton<TruncatePresetService>();
        builder.Services.AddSingleton<ShortsCutterProjectService>();
        builder.Services.AddSingleton<AppSettingsService>();
        builder.Services.AddSingleton<LastCalculatedLocationService>();
        builder.Services.AddSingleton<TimedPopupService>();
        builder.Services.AddSingleton(sp =>
        {
            var service = new DevWorkflowService(sp.GetRequiredService<DatabaseService>());
            DevWorkflowDefaults.Register(service);
            TaskDevWorkflowItemSource.Register(
                service,
                sp.GetRequiredService<SequenceTaskService>(),
                sp.GetRequiredService<TaskService>(),
                sp.GetRequiredService<TaskCompletionService>(),
                sp.GetRequiredService<AuthService>(),
                sp.GetRequiredService<IdeasService>());
            return service;
        });
        builder.Services.AddSingleton<CompanionService>();
        builder.Services.AddSingleton<ContextDataLinkService>();
        builder.Services.AddSingleton<AssetLibraryService>();
        builder.Services.AddSingleton<AssetThumbnailService>();
        builder.Services.AddSingleton<MusicProductionService>();
        builder.Services.AddSingleton<CustomPromptService>();
        builder.Services.AddSingleton<PromptLibraryService>();
        builder.Services.AddSingleton<PromptComparisonService>();
        builder.Services.AddSingleton<TaskService>();
        builder.Services.AddSingleton<TaskMetricService>();
        builder.Services.AddSingleton<TaskMetricScoringService>();
        builder.Services.AddSingleton<SequenceTaskService>();
        builder.Services.AddSingleton<WeeklyChallengeService>();
        builder.Services.AddSingleton<TaskCompletionService>();
        builder.Services.AddSingleton<IdeasService>();
        builder.Services.AddSingleton<IdeaLoggerService>(sp =>
            new IdeaLoggerService(
                sp.GetRequiredService<IdeasService>(),
                sp.GetRequiredService<DatabaseService>(),
                sp.GetRequiredService<AudioLibraryService>()));
        builder.Services.AddSingleton<SubActivityService>();
        builder.Services.AddSingleton<DailyCheckService>();
        builder.Services.AddSingleton<AudioLibraryService>();
        builder.Services.AddSingleton<ActivityGroupingService>();
        builder.Services.AddSingleton<DailyLoginPromptService>();
        builder.Services.AddSingleton<MoneyManagementService>();
        builder.Services.AddSingleton<RecurringExpenditureService>();
        builder.Services.AddSingleton<DesignationService>();
        builder.Services.AddSingleton<CommandsCasinoService>();
        builder.Services.AddSingleton<RoutineService>();
        builder.Services.AddSingleton<DeadlineService>();
        builder.Services.AddSingleton<ResetTimeService>();
        builder.Services.AddSingleton<MotivationService>();
        builder.Services.AddSingleton<DailyDeadlineService>();
        builder.Services.AddSingleton<AllowanceService>();
        builder.Services.AddSingleton<DailyChampionService>();
        builder.Services.AddSingleton<FeatService>();
        builder.Services.AddSingleton<PostponedTaskService>();
        builder.Services.AddSingleton<QuickAccessActionService>();
        builder.Services.AddSingleton<HookWordService>();
        builder.Services.AddSingleton<HookPrefixService>();
        builder.Services.AddSingleton<CropPresetService>();
        builder.Services.AddSingleton<GridCutPresetStore>();
#if ANDROID
        builder.Services.AddSingleton<IPanelSaver, Bannister.Platforms.Android.AndroidPanelSaver>();
#elif WINDOWS
        builder.Services.AddSingleton<IPanelSaver, Bannister.Platforms.Windows.WindowsPanelSaver>();
#endif
        builder.Services.AddSingleton<HomePopupPreferenceService>();
        builder.Services.AddSingleton<HomeQuickAccessService>();
        builder.Services.AddSingleton<HomeButtonVisibilityService>();
        builder.Services.AddSingleton<PrivacyModeService>();
        builder.Services.AddSingleton<ModeThemePublisher>();
        builder.Services.AddSingleton<IThemeContext, UserThemeContext>();
        builder.Services.AddSingleton<DailyReminderService>();
        builder.Services.AddSingleton<JournalService>();
        builder.Services.AddSingleton<LifePathService>();
        builder.Services.AddSingleton<JournalAnalysisService>();
        builder.Services.AddSingleton<IJournalAnalysisProvider, ClaudeJournalAnalysisProvider>();
        builder.Services.AddSingleton<ContextMenuOrderService>();
        builder.Services.AddSingleton<ListsService>();
        builder.Services.AddSingleton<CustomGameService>();
        builder.Services.AddSingleton<OpenAIKeyService>();
        builder.Services.AddSingleton<OpenAIImageService>();
        builder.Services.AddSingleton<OpenAIVisionService>();
        builder.Services.AddSingleton<OwnerModeService>();
        builder.Services.AddSingleton<WebsiteProjectService>();
        builder.Services.AddSingleton<WebsiteIdeaService>();
        builder.Services.AddSingleton<EmotionService>();
        builder.Services.AddSingleton<StatTrackerService>();


        // Conversation Practice Module
        // CHANGED: Uses a password provider that reads from DatabaseService at init time
        // (after user has logged in and DB password is set)
        var dbPath = Path.Combine(FileSystem.AppDataDirectory, "bannister.db");
        builder.Services.AddSingleton<ConversationService>(sp =>
        {
            var dbService = sp.GetRequiredService<DatabaseService>();
            return new ConversationService(dbPath, () => dbService.GetDbPassword());
        });

        // Pages
        builder.Services.AddTransient<LoginPage>();
        builder.Services.AddTransient<HomePage>();
        builder.Services.AddTransient<GamesListPage>();
        builder.Services.AddTransient<GameCatchUpPage>();
        builder.Services.AddTransient<ToBeTestedPage>();
        builder.Services.AddTransient<NewHabitsPage>();
        builder.Services.AddTransient<ActivityGamePage>();
        builder.Services.AddTransient<SetupGoalPage>();
        builder.Services.AddTransient<ActivityCreationPage>();
        builder.Services.AddTransient<BatchAddActivitiesPage>();
        builder.Services.AddTransient<ManageActivitiesPage>();
        builder.Services.AddTransient<LevelCapsPage>();
        builder.Services.AddTransient<AttemptsPage>();
        builder.Services.AddTransient<DragonAttemptsPage>();
        builder.Services.AddTransient<ActiveDragonsPage>();
        builder.Services.AddTransient<SlainDragonsPage>();
        builder.Services.AddTransient<ExpiredActivitiesPage>();
        builder.Services.AddTransient<ExpLogPage>();
        builder.Services.AddTransient<DragonTreePage>();
        builder.Services.AddTransient<HabitsHomePage>();
        builder.Services.AddTransient<LearningPage>();
        builder.Services.AddTransient<PromptsPage>();
        builder.Services.AddTransient<PromptsHubPage>();
        builder.Services.AddTransient<PromptsLibraryPage>();
        builder.Services.AddTransient<PromptComparisonsPage>();
        builder.Services.AddTransient<PromptsEditPage>();
        builder.Services.AddTransient<StoryProductionPage>();
        builder.Services.AddTransient<ClipsCreationPage>();
        builder.Services.AddTransient<AssetLibraryPage>();
        builder.Services.AddTransient<StoryBasedAssetDiscoveryPage>();
        builder.Services.AddTransient<MusicProductionHubPage>();
        builder.Services.AddTransient<MusicForStoriesPage>();
        builder.Services.AddTransient<ImageEditPage>();
        builder.Services.AddTransient<ImageGenerationHubPage>();
        builder.Services.AddTransient<ChatGptImageGenerationPage>();
        builder.Services.AddTransient<VideoProductionHubPage>();
        builder.Services.AddTransient<DevWorkflowPage>();
        builder.Services.AddTransient<VideoEditingHubPage>();
        builder.Services.AddTransient<TalkingHeadCutterPage>();
        builder.Services.AddTransient<ClipContinuationPickerPage>();
        builder.Services.AddTransient<PromptTechniqueLabPage>();
        builder.Services.AddTransient<SlideshowPage>();
        builder.Services.AddTransient<WebsiteBuilderPage>();
        builder.Services.AddTransient<WebsiteBuilderSetupGuidePage>();
        builder.Services.AddTransient<ZeroCountsPage>();
        builder.Services.AddTransient<EmotionalManagementHubPage>();
        builder.Services.AddTransient<ActiveEmotionsPage>();
        builder.Services.AddTransient<StatsPage>();

        // Conversation Practice Pages
        builder.Services.AddTransient<ConversationListPage>();
        builder.Services.AddTransient<AddScenarioPage>();
        builder.Services.AddTransient<SetAutoAwardPage>();
        builder.Services.AddTransient<AutoAwardConfirmationPage>();    
        builder.Services.AddTransient<StreakDashboardPage>();
        builder.Services.AddTransient<StreakAttemptsPage>();
        builder.Services.AddTransient<DatabasesPage>();
        builder.Services.AddTransient<DesignationsPage>();
        builder.Services.AddTransient<CommandsCasinoPage>();
        builder.Services.AddTransient<RoutinesPage>();
        builder.Services.AddTransient<DeadlinesHubPage>();
        builder.Services.AddTransient<DeadlinesPage>();
        builder.Services.AddTransient<AllowancesPage>();
        builder.Services.AddTransient<PostponedTasksManagementPage>();
        builder.Services.AddTransient<HookWordManagementPage>();
        builder.Services.AddTransient<HooksHubPage>();
        builder.Services.AddTransient<HooksFromRandomWordsPage>();
        builder.Services.AddTransient<TargetedHooksPage>();
        builder.Services.AddSingleton<DoNotService>();
        builder.Services.AddSingleton<ClipPromptTemplateService>();
        builder.Services.AddSingleton<TemplatePromptStore>();
        builder.Services.AddSingleton<OpeningClipImageSessionService>();
        builder.Services.AddSingleton<OpeningClipPromptGenerationService>();
        builder.Services.AddSingleton<AgentBatchService>();
        builder.Services.AddSingleton<LocalAgentBatchStore>();
        builder.Services.AddSingleton<StoryStripStore>();
        builder.Services.AddSingleton<AgentBatchStoreSelector>();
#if ANDROID
        builder.Services.AddSingleton<IAgentBatchFilePlatform, Bannister.Platforms.Android.AndroidAgentBatchFilePlatform>();
#elif WINDOWS
        builder.Services.AddSingleton<IAgentBatchFilePlatform, Bannister.Platforms.Windows.WindowsAgentBatchFilePlatform>();
#endif
        builder.Services.AddSingleton<ResetEnforcerService>();
        builder.Services.AddTransient<OpeningClipPromptPage>();
        builder.Services.AddTransient<GridCropperPage>();
        builder.Services.AddTransient<FullScreenImagePage>();
        builder.Services.AddTransient<HomePopupsSettingsPage>();
        builder.Services.AddTransient<MoneyManagementHubPage>();
        builder.Services.AddTransient<MoneyManagementPage>();
        builder.Services.AddTransient<AssetsPage>();
        builder.Services.AddTransient<ListsPage>();
        builder.Services.AddTransient<CustomGamesListPage>();
        builder.Services.AddTransient<CustomGameEditPage>();
        builder.Services.AddTransient<CustomGamePlayPage>();
        builder.Services.AddTransient<CustomGameTopScoresPage>();
        builder.Services.AddTransient<SyncSettingsPage>();
        builder.Services.AddTransient<DisciplineHubPage>();
        builder.Services.AddTransient<ConsequencesHubPage>();
        builder.Services.AddTransient<ResetsPage>();
        builder.Services.AddTransient<ResetEnforcerDetailPage>();
        builder.Services.AddTransient<EnforcerLevelsPage>();
        builder.Services.AddTransient<AllGamesTransferPage>();
        builder.Services.AddTransient<SharedActivitiesPage>();
        builder.Services.AddTransient<SharedActivitySelectionPage>();
        builder.Services.AddTransient<SharedManifestApprovalPage>();
        builder.Services.AddTransient<ContextMenuOrderPage>();
        builder.Services.AddTransient<PageVisibilityPage>();
        builder.Services.AddTransient<SortActivitiesPage>();
        builder.Services.AddTransient<SortGamesPage>();
        builder.Services.AddTransient<PrivacyLogPage>();
        builder.Services.AddTransient<DailyRemindersPage>();
        builder.Services.AddTransient<JournalPage>();
        builder.Services.AddTransient<LifePathsPage>();
        builder.Services.AddTransient<LifePathEditorPage>();
        builder.Services.AddTransient<JournalAnalysisPage>();
        builder.Services.AddTransient<BatchImageAssignPage>();
        builder.Services.AddTransient<ClipsExperimentPage>();
        builder.Services.AddTransient<FileSorterPage>();


#if DEBUG
        builder.Logging.AddDebug();
#endif

        var app = builder.Build();
        AppServices = app.Services;
        return app;
    }
}
