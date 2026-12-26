using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class LevelCapsPage : ModeThemedPage
{
    private sealed record CapRow(
        Activity? Activity,
        EscalationCapProgress? Escalation,
        string GameName,
        int CurrentLevel,
        int TotalExp,
        LevelCapEvaluation Evaluation,
        LevelCapStatus? Timing,
        string GuardTitle = "")
    {
        public int Level => Activity?.LevelCapAt ?? Escalation!.Cap.Level;
        public string RequirementType => Activity != null ? "Streak" : Escalation!.Cap.RequirementType switch
        {
            LevelCapRequirementType.NotSetUp => "Not set up",
            LevelCapRequirementType.UnlockOnce => "Unlock once",
            LevelCapRequirementType.TotalAmount => "Total amount",
            LevelCapRequirementType.TotalDays => "Total days",
            _ => "Streak"
        };
        public Activity? RequirementActivity => Activity ?? Escalation?.TargetActivity;
        public string Requirement => RequirementActivity?.IsImageOnly == true
            ? ActivityNameView.Text(RequirementActivity)
            : Activity?.Name ?? EscalationCapService.PlainRequirementText(Escalation!.Cap, Escalation.TargetActivity);
        public string Progress => Activity != null
            ? $"streak {Activity.DisplayDayStreak} / {Activity.LevelCapStreakRequired}"
            : Escalation!.ProgressText;
        public bool IsEscalation => Escalation != null;
        public string Guards => IsEscalation && !string.IsNullOrWhiteSpace(GuardTitle)
            ? $"Lv {Level} unlock: becoming {GuardTitle}" : "";
    }

    private readonly AuthService _auth;
    private readonly GameService _gamesService;
    private readonly ActivityService _activitiesService;
    private readonly ExpService _exp;
    private readonly DatabaseService _db;
    private readonly PrivacyModeService _privacyMode;
    private readonly EscalationCapService _escalationCaps;
    private readonly string? _initialGameId;

    private readonly Picker _gameFilter = new();
    private readonly Switch _blockingOnly = new();
    private readonly Switch _escalationEnabled = new();
    private readonly Grid _escalationToggleRow = new() { IsVisible = false };
    private readonly Switch _cappedPossibleEnabled = new();
    private readonly Grid _cappedPossibleRow = new() { IsVisible = false };
    private readonly Button _waitingFromCap = new() { IsVisible = false };
    private bool _updatingCappedPossible;
    private readonly VerticalStackLayout _renewalOverrideRow = new() { Spacing = 4, IsVisible = false };
    private readonly Entry _renewalOverrideEntry = new() { Keyboard = Keyboard.Numeric };
    private readonly Label _renewalOverrideStatus;
    private readonly VerticalStackLayout _retirementHistory = new() { Spacing = 6 };
    private readonly VerticalStackLayout _gridHost = new() { Spacing = 8 };
    private DataGridView? _grid;
    private readonly VerticalStackLayout _noCapsContent = new() { Spacing = 4, IsVisible = false };
    private readonly Label _summary;
    private readonly Label _readOnlyNotice;
    private readonly Button _addButton;
    private readonly Button _addLegacyButton;
    private readonly Button _editButton;
    private readonly Button _removeButton;
    private readonly Button _toggleButton;
    private readonly Button _byGameButton;
    private readonly Button _unusualExpButton;

    private List<Game> _games = [];
    private List<Activity> _allActivities = [];
    private List<CapRow> _visibleRows = [];
    private HashSet<string> _gamesWithCaps = new(StringComparer.OrdinalIgnoreCase);
    private CapRow? _selectedRow;
    private bool _loadedInitialFilter;
    private bool _noCapsExpanded;
    private bool _isLoading;
    private bool _subscribedToModeChanges;
    private int _loadVersion;
    private int _rebuildVersion;

    public LevelCapsPage(
        AuthService auth,
        GameService gamesService,
        ActivityService activitiesService,
        ExpService exp,
        DatabaseService db,
        PrivacyModeService privacyMode,
        EscalationCapService escalationCaps)
        : this(auth, gamesService, activitiesService, exp, db, privacyMode, escalationCaps, null)
    {
    }

    public LevelCapsPage(
        AuthService auth,
        GameService gamesService,
        ActivityService activitiesService,
        ExpService exp,
        DatabaseService db,
        PrivacyModeService privacyMode,
        EscalationCapService escalationCaps,
        string? initialGameId)
    {
        _auth = auth;
        _gamesService = gamesService;
        _activitiesService = activitiesService;
        _exp = exp;
        _db = db;
        _privacyMode = privacyMode;
        _escalationCaps = escalationCaps;
        _initialGameId = initialGameId;
        Title = "Level Caps";

        _summary = PageText("Loading level caps...", 13, ThemeKey.PageText2);
        _renewalOverrideStatus = PageText("", 12, ThemeKey.PageText2);
        _readOnlyNotice = PageText(
            "View only on this secondary device. Make changes on the primary device and sync again.",
            13,
            ThemeKey.PageText2);
        _readOnlyNotice.IsVisible = _db.IsReadOnly;

        _addButton = ActionButton("Add cap", ThemeKey.SuccessButtonBackground);
        _addLegacyButton = ActionButton("Add legacy streak cap", ThemeKey.SecondaryButtonBackground);
        _editButton = ActionButton("Edit", ThemeKey.SecondaryButtonBackground);
        _removeButton = ActionButton("Remove cap", ThemeKey.ErrorButtonBackground);
        _toggleButton = ActionButton("Enable activity", ThemeKey.WarningButtonBackground);
        _byGameButton = ActionButton("Escalation caps by game", ThemeKey.InfoButtonBackground);
        _unusualExpButton = ActionButton("Activities with unusual EXP settings",
            ThemeKey.SecondaryButtonBackground);
        _unusualExpButton.Clicked += (_, _) => ShowUnusualExpSettings();
        _byGameButton.Clicked += async (_, _) => await Navigation.PushAsync(new EscalationCapsByGamePage(
            _auth, _gamesService, _activitiesService, _exp, _db, _privacyMode, _escalationCaps,
            ResolveSettings()));

        _addButton.Clicked += (_, _) => ShowEscalationAddEditor();
        _addLegacyButton.Clicked += (_, _) => ShowCapEditor(null);
        _editButton.Clicked += (_, _) => EditSelectedCap();
        _removeButton.Clicked += (_, _) => ShowRemoveConfirmation();
        _toggleButton.Clicked += async (_, _) => await ToggleActivityAsync();

        BuildUi();
        UpdateActionState();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_subscribedToModeChanges)
        {
            PrivacyModeService.ModeChanged += OnDisplayModeChanged;
            _subscribedToModeChanges = true;
        }
        try
        {
            await LoadAsync();
        }
        catch (InvalidOperationException ex) when (_db.IsReadOnly && ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert("Fresh sync required", ex.Message, "OK");
        }
    }

    protected override void OnDisappearing()
    {
        if (_subscribedToModeChanges)
        {
            PrivacyModeService.ModeChanged -= OnDisplayModeChanged;
            _subscribedToModeChanges = false;
        }
        base.OnDisappearing();
    }

    private void OnDisplayModeChanged(object? sender, DisplayModeChangedEventArgs args)
    {
        if (!string.Equals(args.Username, _auth.CurrentUsername, StringComparison.OrdinalIgnoreCase))
            return;

        Dispatcher.Dispatch(async () => await LoadAsync());
    }

    private void ShowUnusualExpSettings()
    {
        string? selectedGame = SelectedGameId();
        var visibleGames = _games.ToDictionary(game => game.GameId,
            game => game.DisplayName, StringComparer.OrdinalIgnoreCase);
        var unusual = _allActivities
            .Where(activity => visibleGames.ContainsKey(activity.Game) &&
                (selectedGame == null || string.Equals(activity.Game, selectedGame,
                    StringComparison.OrdinalIgnoreCase)))
            .Select(activity => (Activity: activity,
                Reason: ExpAwarder.ValidateExpSettings(activity.RewardType, activity.ExpGain,
                    activity.PercentOfLevel, activity.PercentCutoffLevel, activity.Multiplier,
                    activity.StopsContributingAtLevel)))
            .Where(item => item.Reason != null)
            .OrderBy(item => visibleGames[item.Activity.Game], StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Activity.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var body = new VerticalStackLayout { Spacing = 9 };
        body.Children.Add(CardText($"{unusual.Count} unusual activit{(unusual.Count == 1 ? "y" : "ies")} " +
            $"in {(selectedGame == null ? "visible games" : "this game")}. Read only; no settings were changed.",
            13, ThemeKey.CardText2));
        foreach (var item in unusual)
        {
            var activity = item.Activity;
            body.Children.Add(CardText(visibleGames[activity.Game] +
                (activity.IsActive ? "" : " (inactive)"), 14, ThemeKey.CardText1,
                FontAttributes.Bold));
            body.Children.Add(ActivityNameView.Create(this, activity));
            body.Children.Add(CardText(
                $"{activity.RewardType}: flat {activity.ExpGain}, percent {activity.PercentOfLevel}, " +
                $"cutoff Lv {activity.PercentCutoffLevel}, multiplier {activity.Multiplier}, " +
                $"stop {(activity.StopsContributingAtLevel?.ToString() ?? "none")}. {item.Reason}",
                12, ThemeKey.CardText2));
        }
        var close = ActionButton("Close", ThemeKey.SecondaryButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => popup?.Close();
        popup = ViewportPopup.Show(this, body, close,
            CardText("Activities with unusual EXP settings", 18, ThemeKey.CardText1,
                FontAttributes.Bold), 760, 760);
    }

    private void BuildUi()
    {
        var content = new VerticalStackLayout
        {
            Padding = 20,
            Spacing = 14
        };

        content.Children.Add(PageText("Level Caps", 28, ThemeKey.PageText1, FontAttributes.Bold));
        content.Children.Add(PageText(
            "Caps affect future positive EXP only. Editing a cap never changes existing EXP.",
            13,
            ThemeKey.PageText2));
        content.Children.Add(_readOnlyNotice);

        var filters = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };

        var gameFilterStack = new VerticalStackLayout { Spacing = 4 };
        gameFilterStack.Children.Add(PageText("Game", 12, ThemeKey.PageText2, FontAttributes.Bold));
        _gameFilter.Title = "All games";
        _gameFilter.ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        _gameFilter.SelectedIndexChanged += (_, _) => RebuildGrid();
        gameFilterStack.Children.Add(_gameFilter);
        filters.Add(gameFilterStack, 0, 0);

        var blockingStack = new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.End
        };
        blockingStack.Children.Add(PageText("Blocking EXP now only", 12, ThemeKey.PageText2, FontAttributes.Bold));
        _blockingOnly.Toggled += (_, _) => RebuildGrid();
        ModeThemedPage.HideNativeSwitchLabels(_blockingOnly);
        blockingStack.Children.Add(_blockingOnly);
        filters.Add(blockingStack, 1, 0);
        var blockingHint = PageText("Hides holding, satisfied, and inactive caps.", 10, ThemeKey.PageText2);
        blockingHint.HorizontalOptions = LayoutOptions.End;
        filters.Add(blockingHint, 0, 1);
        filters.SetColumnSpan(blockingHint, 2);
        content.Children.Add(filters);
        _escalationToggleRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _escalationToggleRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _escalationToggleRow.ColumnSpacing = 12;
        _escalationToggleRow.Add(PageText("Use escalation caps for this game", 13, ThemeKey.PageText1, FontAttributes.Bold), 0, 0);
        _escalationEnabled.Toggled += OnEscalationEnabledToggled;
        ModeThemedPage.HideNativeSwitchLabels(_escalationEnabled);
        _escalationToggleRow.Add(_escalationEnabled, 1, 0);
        content.Children.Add(_escalationToggleRow);
        _cappedPossibleRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _cappedPossibleRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _cappedPossibleRow.ColumnSpacing = 12;
        _cappedPossibleRow.Add(PageText("Move new activities to Possible while capped",
            13, ThemeKey.PageText1, FontAttributes.Bold), 0, 0);
        _cappedPossibleEnabled.Toggled += OnCappedPossibleToggled;
        ModeThemedPage.HideNativeSwitchLabels(_cappedPossibleEnabled);
        _cappedPossibleRow.Add(_cappedPossibleEnabled, 1, 0);
        content.Children.Add(_cappedPossibleRow);
        _waitingFromCap.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _waitingFromCap.Clicked += async (_, _) =>
        {
            string? gameId = SelectedGameId();
            if (gameId == null) return;
            await CappedPossibleFlow.OfferReleaseAsync(this, _auth.CurrentUsername, gameId);
            await LoadAsync();
        };
        content.Children.Add(_waitingFromCap);
        _renewalOverrideRow.Children.Add(PageText(
            "Renew untouched caps after this many days (empty uses the global setting)",
            12, ThemeKey.PageText2));
        _renewalOverrideEntry.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        _renewalOverrideEntry.Placeholder = "Use global setting";
        _renewalOverrideRow.Children.Add(_renewalOverrideEntry);
        var saveRenewalOverride = ActionButton("Save renewal days", ThemeKey.SecondaryButtonBackground);
        saveRenewalOverride.IsEnabled = !_db.IsReadOnly;
        saveRenewalOverride.Clicked += async (_, _) => await SaveRenewalOverrideAsync();
        _renewalOverrideRow.Children.Add(saveRenewalOverride);
        _renewalOverrideRow.Children.Add(_renewalOverrideStatus);
        content.Children.Add(_renewalOverrideRow);
        content.Children.Add(_summary);

        var gridScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Both,
            Content = _gridHost
        };
        content.Children.Add(gridScroll);
        content.Children.Add(_retirementHistory);

        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
        };
        actions.Children.Add(_addButton);
        actions.Children.Add(_addLegacyButton);
        actions.Children.Add(_editButton);
        actions.Children.Add(_removeButton);
        actions.Children.Add(_toggleButton);
        actions.Children.Add(_byGameButton);
        actions.Children.Add(_unusualExpButton);
        content.Children.Add(actions);

        var noCapsFrame = (new Frame
        {
            Padding = 12,
            CornerRadius = 10,
            HasShadow = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
          .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
        var noCapsStack = new VerticalStackLayout { Spacing = 8 };
        var noCapsToggle = ActionButton("No caps ▸", ThemeKey.SecondaryButtonBackground);
        noCapsToggle.HorizontalOptions = LayoutOptions.Fill;
        noCapsToggle.Clicked += (_, _) =>
        {
            _noCapsExpanded = !_noCapsExpanded;
            _noCapsContent.IsVisible = _noCapsExpanded;
            noCapsToggle.Text = _noCapsExpanded ? "No caps ▾" : "No caps ▸";
        };
        noCapsStack.Children.Add(noCapsToggle);
        noCapsStack.Children.Add(_noCapsContent);
        noCapsFrame.Content = noCapsStack;
        content.Children.Add(noCapsFrame);

        Content = new ScrollView { Content = content };
    }

    private async Task LoadAsync()
    {
        int loadVersion = ++_loadVersion;
        _rebuildVersion++;
        _isLoading = true;
        string? selectedGameId = SelectedGameId();
        var games = await _gamesService.GetGamesAsync(_auth.CurrentUsername);
        var mode = _privacyMode.GetDisplayMode(_auth.CurrentUsername);
        var visibleGames = GameDisplayRules.Apply(games, mode);
        var activities = await _activitiesService.GetActivitiesIncludingInactiveAsync(_auth.CurrentUsername);
        if (loadVersion != _loadVersion)
            return;

        _games = visibleGames;
        _allActivities = activities;

        _gameFilter.ItemsSource = new[] { "All games" }
            .Concat(_games.Select(game => game.DisplayName))
            .ToList();

        if (!_loadedInitialFilter)
        {
            selectedGameId = _initialGameId;
            _loadedInitialFilter = true;
        }

        int selectedIndex = string.IsNullOrWhiteSpace(selectedGameId)
            ? 0
            : _games.FindIndex(game => string.Equals(game.GameId, selectedGameId, StringComparison.OrdinalIgnoreCase)) + 1;
        _gameFilter.SelectedIndex = Math.Max(0, selectedIndex);
        UpdateEscalationToggle();
        await LoadCappedPossibleSettingAsync();
        await UpdateWaitingFromCapAsync();
        await LoadRenewalOverrideAsync();
        _isLoading = false;
        int rebuildVersion = ++_rebuildVersion;
        await RebuildGridAsync(rebuildVersion);
        if (!_db.IsReadOnly && SelectedGameId() is string gameId)
        {
            await CappedPossibleFlow.OfferReleaseAsync(this, _auth.CurrentUsername,
                gameId, automatic: true);
            await UpdateWaitingFromCapAsync();
        }
    }

    private void RebuildGrid()
    {
        if (_isLoading)
            return;

        int rebuildVersion = ++_rebuildVersion;
        _ = RebuildGridAsync(rebuildVersion);
        UpdateEscalationToggle();
        _ = LoadCappedPossibleSettingAsync();
        _ = UpdateWaitingFromCapAsync();
        _ = LoadRenewalOverrideAsync();
    }

    private void UpdateEscalationToggle()
    {
        string? gameId = SelectedGameId();
        var game = _games.FirstOrDefault(item => item.GameId == gameId);
        _escalationToggleRow.IsVisible = game != null;
        _cappedPossibleRow.IsVisible = game != null;
        _waitingFromCap.IsVisible = false;
        _renewalOverrideRow.IsVisible = game != null;
        if (game != null)
        {
            _escalationEnabled.IsEnabled = !_db.IsReadOnly;
            _escalationEnabled.IsToggled = game.UseEscalationCaps;
        }
    }

    private async Task LoadCappedPossibleSettingAsync()
    {
        string? gameId = SelectedGameId();
        var game = _games.FirstOrDefault(item => item.GameId == gameId);
        if (game == null) return;
        string? global = await ResolveSettings().GetAsync(_auth.CurrentUsername,
            AppSettingsService.MoveNewActivitiesToPossibleWhileCappedKey);
        if (gameId != SelectedGameId()) return;
        _updatingCappedPossible = true;
        _cappedPossibleEnabled.IsToggled = game.MoveNewActivitiesToPossibleWhileCapped ?? global != "0";
        _cappedPossibleEnabled.IsEnabled = !_db.IsReadOnly;
        _updatingCappedPossible = false;
    }

    private async void OnCappedPossibleToggled(object? sender, ToggledEventArgs e)
    {
        if (_updatingCappedPossible || _isLoading || _db.IsReadOnly) return;
        var game = _games.FirstOrDefault(item => item.GameId == SelectedGameId());
        if (game == null) return;
        game.MoveNewActivitiesToPossibleWhileCapped = e.Value;
        await _gamesService.UpdateGameAsync(game);
    }

    private async Task UpdateWaitingFromCapAsync()
    {
        string? gameId = SelectedGameId();
        if (gameId == null || _db.IsReadOnly) return;
        int count = await CappedPossibleFlow.ReleasedCountAsync(this, _auth.CurrentUsername, gameId);
        if (gameId != SelectedGameId()) return;
        _waitingFromCap.Text = $"{count} activities waiting from cap";
        _waitingFromCap.IsVisible = count > 0;
    }

    private async Task LoadRenewalOverrideAsync()
    {
        string? gameId = SelectedGameId();
        if (gameId == null) return;
        string? value = await ResolveSettings().GetAsync(_auth.CurrentUsername,
            AppSettingsService.EscalationRenewalDaysGameKey(gameId));
        if (gameId != SelectedGameId()) return;
        _renewalOverrideEntry.Text = value ?? "";
        _renewalOverrideEntry.IsEnabled = !_db.IsReadOnly;
        _renewalOverrideStatus.Text = value is { Length: > 0 }
            ? $"This game renews after {value} days." : "Using the global renewal setting.";
    }

    private async Task SaveRenewalOverrideAsync()
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        string? gameId = SelectedGameId();
        if (gameId == null) return;
        string value = (_renewalOverrideEntry.Text ?? "").ReplaceLineEndings("\n").Trim();
        if (value.Length > 0 &&
            (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int days) ||
             days is < 1 or > 3650))
        {
            _renewalOverrideStatus.Text = "Enter 1 to 3650 days, or leave empty.";
            return;
        }
        await ResolveSettings().SetAsync(_auth.CurrentUsername,
            AppSettingsService.EscalationRenewalDaysGameKey(gameId), value);
        EscalationCapDecisionCache.Invalidate(_auth.CurrentUsername, gameId);
        _renewalOverrideStatus.Text = value.Length == 0
            ? "Using the global renewal setting." : $"This game renews after {value} days.";
        RebuildGrid();
    }

    private async void OnEscalationEnabledToggled(object? sender, ToggledEventArgs e)
    {
        if (_isLoading || _db.IsReadOnly) return;
        string? gameId = SelectedGameId();
        var game = _games.FirstOrDefault(item => item.GameId == gameId);
        if (game == null || game.UseEscalationCaps == e.Value) return;
        game.UseEscalationCaps = e.Value;
        await _gamesService.UpdateGameAsync(game);
        if (e.Value)
        {
            int level = (await _exp.GetProgressAsync(_auth.CurrentUsername, game.GameId)).level;
            var pending = (await _escalationCaps.GetCapsAsync(_auth.CurrentUsername, game.GameId))
                .FirstOrDefault(item => !item.LiftedAt.HasValue && item.Level <= level &&
                    item.RequirementType == LevelCapRequirementType.NotSetUp);
            var cap = await _escalationCaps.EnsurePlaceholderAsync(
                _auth.CurrentUsername, game.GameId, pending?.Level ?? EscalationCapService.NextMilestone(level));
            await EscalationCapSetupPopup.ShowAsync(this, _escalationCaps, _activitiesService, cap);
        }
        await LoadAsync();
    }

    private async Task RebuildGridAsync(int rebuildVersion)
    {
        string? gameId = SelectedGameId();
        var relevantGames = string.IsNullOrWhiteSpace(gameId)
            ? _games
            : _games.Where(game => string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase)).ToList();

        var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var totals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var timings = new Dictionary<string, Dictionary<LevelCapKey, LevelCapStatus>>(StringComparer.OrdinalIgnoreCase);
        var meanings = new Dictionary<string, Dictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
        var meaningService = (LevelMeaningService?)Application.Current?.Handler?.MauiContext?.Services
            .GetService(typeof(LevelMeaningService))
            ?? throw new InvalidOperationException("Level meaning service is unavailable.");
        foreach (var game in relevantGames)
        {
            int totalExp = await _exp.GetTotalExpAsync(_auth.CurrentUsername, game.GameId);
            totals[game.GameId] = totalExp;
            levels[game.GameId] = ExpEngine.GetLevelFromTotalExp(totalExp);
            timings[game.GameId] = (await _exp.GetLevelCapStatusesAsync(_auth.CurrentUsername, game.GameId))
                .ToDictionary(status => status.CapKey);
            meanings[game.GameId] = (await meaningService.GetTiersAsync(_auth.CurrentUsername, game.GameId))
                .ToDictionary(tier => tier.StartLevel, tier => tier.Title);
        }

        var gameNames = relevantGames.ToDictionary(game => game.GameId, game => game.DisplayName, StringComparer.OrdinalIgnoreCase);
        var gameOrder = relevantGames
            .Select((game, index) => (game.GameId, index))
            .ToDictionary(item => item.GameId, item => item.index, StringComparer.OrdinalIgnoreCase);
        var visibleRows = _allActivities
            .Where(activity => activity.HasLevelCap && gameNames.ContainsKey(activity.Game))
            .Select(activity =>
            {
                int level = levels.GetValueOrDefault(activity.Game, 1);
                int totalExp = totals.GetValueOrDefault(activity.Game);
                return new CapRow(activity, null, gameNames[activity.Game], level, totalExp,
                    ExpService.EvaluateLevelCap(activity, level, totalExp),
                    timings[activity.Game].GetValueOrDefault(activity.CapKey));
            })
            .ToList();

        foreach (var game in relevantGames)
        {
            int level = levels.GetValueOrDefault(game.GameId, 1);
            var escalationRows = await _escalationCaps.GetProgressAsync(
                _auth.CurrentUsername, game.GameId, level, game.UseEscalationCaps);
            visibleRows.AddRange(escalationRows.Select(progress =>
                new CapRow(null, progress, game.DisplayName, level, totals.GetValueOrDefault(game.GameId), progress.Evaluation,
                    timings[game.GameId].GetValueOrDefault(progress.Cap.CapKey),
                    meanings[game.GameId].GetValueOrDefault(LevelMeaningService.TierStart(progress.Cap.Level)) ?? "")));
        }

        int totalCaps = visibleRows.Count;
        var gamesWithCaps = visibleRows
            .Select(row => row.Activity?.Game ?? row.Escalation!.Cap.GameId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        visibleRows = visibleRows
            .Where(row => !_blockingOnly.IsToggled || row.Evaluation.IsBlocking)
            .OrderBy(row => gameOrder[row.Activity?.Game ?? row.Escalation!.Cap.GameId])
            .ThenBy(row => row.Level)
            .ThenBy(row => row.Requirement, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (rebuildVersion != _rebuildVersion)
            return;

        await BuildRetirementHistoryAsync(relevantGames);
        if (rebuildVersion != _rebuildVersion)
            return;
        _visibleRows = visibleRows;
        _gamesWithCaps = gamesWithCaps;

        _selectedRow = null;
        _summary.Text = totalCaps == 0 && !string.IsNullOrWhiteSpace(gameId)
            ? "No level caps in this game yet"
            : $"{_visibleRows.Count} of {totalCaps} {(totalCaps == 1 ? "cap" : "caps")} shown";
        var capLosses = new List<(string GameName, CapLossTotals Loss)>();
        foreach (var game in relevantGames)
            capLosses.Add((game.DisplayName,
                await _exp.GetCapLossTotalsAsync(_auth.CurrentUsername, game.GameId)));
        foreach (var (gameName, loss) in capLosses.Where(item => item.Loss.TotalLost > 0))
            _summary.Text += $"\n{gameName}: {loss.Summary}\n{loss.Breakdown}";

        var headers = new List<string>
        {
            "Game", "Cap level", "Requirement type", "Requirement",
            "Progress", "Status", "Renews in", "Days capped", "Tier guarded", "Marker"
        };
        var rows = _visibleRows.Select(row => new List<string>
        {
            row.GameName,
            row.Level.ToString(CultureInfo.InvariantCulture),
            row.RequirementType,
            row.Requirement,
            row.Progress,
            StatusText(row),
            row.Escalation?.RenewalText ?? "",
            row.Timing?.DurationText ?? "",
            row.Guards,
            row.IsEscalation ? "Escalation" : "Legacy"
        }).ToList();

        if (_grid != null)
        {
            _grid.SetData(headers, rows);
            BuildNoCapsList(relevantGames);
            UpdateActionState();
            return;
        }

        var grid = DataGridView.Create(headers, rows)
            .WithSorting()
            .WithSortableTextColumn("Game", index => _visibleRows[index].GameName)
            .WithSortableNumberColumn("Cap level", index => _visibleRows[index].Level)
            .WithSortableTextColumn("Requirement type", index => _visibleRows[index].RequirementType)
            .WithSortableTextColumn("Requirement", index => _visibleRows[index].Requirement)
            .WithSortableTextColumn("Progress", index => _visibleRows[index].Progress)
            .WithSortableTextColumn("Status", index => StatusText(_visibleRows[index]))
            .WithSortableNumberColumn("Renews in", index => _visibleRows[index].Escalation is { } cap
                ? (cap.IsStale ? 0 : cap.RenewalDaysRemaining ?? -1) : -1)
            .WithSortableNumberColumn("Days capped", index => _visibleRows[index].Timing?.DaysCapped ?? -1)
            .WithSortableTextColumn("Tier guarded", index => _visibleRows[index].Guards)
            .WithSortableTextColumn("Marker", index => _visibleRows[index].IsEscalation ? "Escalation" : "Legacy")
            .WithWrappedColumn("Status", 360)
            .WithWrappedColumn("Requirement", 300)
            .WithCellView((index, column) => column == 3 && _visibleRows[index].RequirementActivity?.IsImageOnly == true
                ? ActivityNameView.Create(this, _visibleRows[index].RequirementActivity!) : null)
            .WithFillColumn("Requirement")
            .WithRowBackgroundColor(index => _visibleRows[index].Evaluation.IsBlocking
                ? AppColors.Get(ThemeKey.ErrorBackground)
                : _visibleRows[index].Escalation?.IsStale == true
                    ? AppColors.Get(ThemeKey.WarningBackground) : null)
            .OnCellTapped((_, args) =>
            {
                if (args.OriginalRowIndex >= 0 && args.OriginalRowIndex < _visibleRows.Count)
                    _selectedRow = _visibleRows[args.OriginalRowIndex];
                UpdateActionState();
            })
            .Build();
        _grid = grid;
        void SizeGrid() => grid.WidthRequest = Math.Max(720, Width - 40);
        SizeGrid();
        EventHandler sizeHandler = (_, _) => SizeGrid();
        SizeChanged += sizeHandler;
        grid.Unloaded += (_, _) => SizeChanged -= sizeHandler;
        _gridHost.Children.Add(grid);

        BuildNoCapsList(relevantGames);
        UpdateActionState();
    }

    private void BuildNoCapsList(IEnumerable<Game> relevantGames)
    {
        _noCapsContent.Children.Clear();
        var noCaps = relevantGames
            .Where(game => !_gamesWithCaps.Contains(game.GameId))
            .OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (noCaps.Count == 0)
        {
            _noCapsContent.Children.Add(CardText("Every listed game has at least one cap.", 12, ThemeKey.CardText2));
            return;
        }

        foreach (var game in noCaps)
            _noCapsContent.Children.Add(CardText(game.DisplayName, 13, ThemeKey.CardText1));
    }

    private static string StatusText(CapRow row) => row.Evaluation.State switch
    {
        LevelCapState.Blocking or LevelCapState.WillBlock =>
            ExpService.CapStatusText(row.Level, row.TotalExp) +
            (row.IsEscalation && row.Escalation!.Cap.RequirementType == LevelCapRequirementType.NotSetUp
                ? " · Set up requirement" : row.Escalation?.IsStale == true
                    ? " · Stale: review requirement" : ""),
        LevelCapState.Satisfied => row.IsEscalation ? "Lifted" : "Satisfied",
        _ => "Inactive"
    };

    private async Task BuildRetirementHistoryAsync(IEnumerable<Game> games)
    {
        var records = new List<(Game Game, EscalationCapRetirement Retirement)>();
        foreach (var game in games)
            records.AddRange((await _escalationCaps.GetRetirementsAsync(_auth.CurrentUsername, game.GameId))
                .Select(retirement => (game, retirement)));
        _retirementHistory.Children.Clear();
        _retirementHistory.IsVisible = records.Count > 0;
        if (records.Count == 0) return;
        _retirementHistory.Children.Add(PageText("Expired escalation requirements", 18,
            ThemeKey.PageText1, FontAttributes.Bold));
        foreach (var item in records.OrderByDescending(item => item.Retirement.ExpiredAtUtc))
        {
            var old = item.Retirement;
            var card = (new Frame { Padding = 10, CornerRadius = 8, HasShadow = false })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
            card.Content = CardText(
                $"{item.Game.DisplayName} · Lv {old.Level}: {old.RequirementText} · {old.ProgressText}\n" +
                $"Expired after {old.ExpiredAfterDays} days on {old.ExpiredAtUtc.ToLocalTime():d}",
                12, ThemeKey.CardText1);
            _retirementHistory.Children.Add(card);
        }
    }

    private string? SelectedGameId()
    {
        int gameIndex = _gameFilter.SelectedIndex - 1;
        return gameIndex >= 0 && gameIndex < _games.Count ? _games[gameIndex].GameId : null;
    }

    private void UpdateActionState()
    {
        bool canWrite = !_db.IsReadOnly;
        bool hasSelection = _selectedRow != null;
        _addButton.IsEnabled = canWrite;
        _addLegacyButton.IsEnabled = canWrite;
        _editButton.IsEnabled = canWrite && hasSelection;
        _removeButton.IsEnabled = canWrite && hasSelection;
        _toggleButton.IsEnabled = canWrite && _selectedRow?.Activity != null;
        _toggleButton.Text = _selectedRow?.Activity?.IsActive == true ? "Disable activity" : "Enable activity";
    }

    private void EditSelectedCap()
    {
        if (_selectedRow?.Activity != null)
        {
            ShowCapEditor(_selectedRow.Activity);
            return;
        }
        if (_selectedRow?.Escalation != null)
            _ = EditEscalationAsync(_selectedRow.Escalation.Cap);
    }

    private async Task EditEscalationAsync(EscalationLevelCap cap)
    {
        if (!EnsureWritable()) return;
        await EscalationCapSetupPopup.ShowAsync(this, _escalationCaps, _activitiesService, cap);
        await LoadAsync();
    }

    private void ShowEscalationAddEditor()
    {
        if (!EnsureWritable()) return;
        var body = new VerticalStackLayout { Spacing = 10 };
        var gamePicker = InputPicker("Choose a game");
        gamePicker.ItemsSource = _games.Select(game => game.DisplayName).ToList();
        int gameIndex = _games.FindIndex(game => game.GameId == SelectedGameId());
        gamePicker.SelectedIndex = gameIndex >= 0 ? gameIndex : (_games.Count > 0 ? 0 : -1);
        var levelEntry = InputEntry("10");
        var validation = CardText("", 12, ThemeKey.CardText2);
        body.Children.Add(CardText("Game", 12, ThemeKey.CardText2, FontAttributes.Bold));
        body.Children.Add(gamePicker);
        body.Children.Add(CardText("Cap level", 12, ThemeKey.CardText2, FontAttributes.Bold));
        body.Children.Add(levelEntry);
        body.Children.Add(validation);
        var next = ActionButton("Next", ThemeKey.SuccessButtonBackground);
        var cancel = ActionButton("Cancel", ThemeKey.SecondaryButtonBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        footer.Children.Add(cancel);
        footer.Children.Add(next);
        ViewportPopupHandle? popup = null;
        void Validate()
        {
            bool valid = gamePicker.SelectedIndex >= 0 && int.TryParse(
                (levelEntry.Text ?? "").ReplaceLineEndings("\n").Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) &&
                level is >= 10 and <= 100 && level % 10 == 0;
            next.IsEnabled = valid;
            validation.Text = valid ? "Ready." : "Choose a game and enter a multiple of 10 from 10 to 100.";
        }
        gamePicker.SelectedIndexChanged += (_, _) => Validate();
        levelEntry.TextChanged += (_, _) => Validate();
        cancel.Clicked += (_, _) => popup?.Close();
        next.Clicked += async (_, _) =>
        {
            int index = gamePicker.SelectedIndex;
            int.TryParse((levelEntry.Text ?? "").ReplaceLineEndings("\n").Trim(), out int level);
            var game = _games[index];
            var existing = await _escalationCaps.GetCapAsync(_auth.CurrentUsername, game.GameId, level);
            if (existing != null)
            {
                validation.Text = "An escalation cap already exists at that level.";
                return;
            }
            var cap = await _escalationCaps.EnsurePlaceholderAsync(_auth.CurrentUsername, game.GameId, level);
            popup?.Close();
            await EscalationCapSetupPopup.ShowAsync(this, _escalationCaps, _activitiesService, cap);
            await LoadAsync();
        };
        popup = ViewportPopup.Show(this, body, footer,
            CardText("Add escalation cap", 19, ThemeKey.CardText1, FontAttributes.Bold), 520, 500);
        Validate();
    }

    private void ShowCapEditor(Activity? existing)
    {
        if (!EnsureWritable())
            return;

        var body = new VerticalStackLayout { Spacing = 10 };
        var validation = CardText("", 12, ThemeKey.CardText2);
        var levelEntry = InputEntry(existing?.LevelCapAt.ToString(CultureInfo.InvariantCulture) ?? "10");
        var streakEntry = InputEntry(existing?.LevelCapStreakRequired.ToString(CultureInfo.InvariantCulture) ?? "7");
        Picker? gamePicker = null;
        Picker? activityPicker = null;
        List<Activity> candidates = [];

        if (existing == null)
        {
            body.Children.Add(CardText("Game", 12, ThemeKey.CardText2, FontAttributes.Bold));
            gamePicker = InputPicker("Choose a game");
            gamePicker.ItemsSource = _games.Select(game => game.DisplayName).ToList();
            int filteredGameIndex = _games.FindIndex(game => string.Equals(game.GameId, SelectedGameId(), StringComparison.OrdinalIgnoreCase));
            gamePicker.SelectedIndex = filteredGameIndex >= 0 ? filteredGameIndex : (_games.Count > 0 ? 0 : -1);
            body.Children.Add(gamePicker);

            body.Children.Add(CardText("Activity", 12, ThemeKey.CardText2, FontAttributes.Bold));
            activityPicker = InputPicker("Choose an activity");
            body.Children.Add(activityPicker);
            var activityVisual = new VerticalStackLayout { Spacing = 3 };
            body.Children.Add(activityVisual);
            activityPicker.SelectedIndexChanged += (_, _) =>
            {
                activityVisual.Children.Clear();
                int selected = activityPicker.SelectedIndex;
                if (selected >= 0 && selected < candidates.Count)
                    activityVisual.Children.Add(ActivityNameView.Create(this, candidates[selected]));
            };

            void RefreshActivities()
            {
                int index = gamePicker.SelectedIndex;
                string? selectedGame = index >= 0 && index < _games.Count ? _games[index].GameId : null;
                candidates = _allActivities
                    .Where(activity => string.Equals(activity.Game, selectedGame, StringComparison.OrdinalIgnoreCase) && !activity.HasLevelCap)
                    .OrderBy(activity => activity.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                activityPicker.ItemsSource = candidates.Select(activity => ActivityNameView.Text(activity)).ToList();
                activityPicker.SelectedIndex = candidates.Count > 0 ? 0 : -1;
            }

            gamePicker.SelectedIndexChanged += (_, _) => RefreshActivities();
            RefreshActivities();
        }
        else
        {
            string gameName = _games.FirstOrDefault(game => string.Equals(game.GameId, existing.Game, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? existing.Game;
            body.Children.Add(CardText($"{gameName} — {existing.Name}", 15, ThemeKey.CardText1, FontAttributes.Bold));
        }

        body.Children.Add(CardText("Cap level (1–100)", 12, ThemeKey.CardText2, FontAttributes.Bold));
        body.Children.Add(levelEntry);
        body.Children.Add(CardText("Required displayed streak (1 or more)", 12, ThemeKey.CardText2, FontAttributes.Bold));
        body.Children.Add(streakEntry);
        body.Children.Add(validation);

        var save = ActionButton(existing == null ? "Add cap" : "Save", ThemeKey.SuccessButtonBackground);
        var cancel = ActionButton("Cancel", ThemeKey.SecondaryButtonBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        ViewportPopupHandle? popup = null;

        bool Validate(out Activity? target, out int capLevel, out int requiredStreak)
        {
            target = existing;
            capLevel = 0;
            requiredStreak = 0;
            if (existing == null)
            {
                int selected = activityPicker?.SelectedIndex ?? -1;
                target = selected >= 0 && selected < candidates.Count ? candidates[selected] : null;
                if (target == null)
                {
                    validation.Text = "Choose an activity that does not already have a cap.";
                    return false;
                }
            }
            if (!int.TryParse(levelEntry.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out capLevel) || capLevel is < 1 or > 100)
            {
                validation.Text = "Cap level must be from 1 to 100.";
                return false;
            }
            if (!int.TryParse(streakEntry.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out requiredStreak) || requiredStreak < 1)
            {
                validation.Text = "Required streak must be 1 or more.";
                return false;
            }
            validation.Text = "Ready to save.";
            return true;
        }

        void RefreshValidation() => save.IsEnabled = Validate(out _, out _, out _);
        levelEntry.TextChanged += (_, _) => RefreshValidation();
        streakEntry.TextChanged += (_, _) => RefreshValidation();
        if (activityPicker != null) activityPicker.SelectedIndexChanged += (_, _) => RefreshValidation();

        cancel.Clicked += (_, _) => popup?.Close();
        save.Clicked += async (_, _) =>
        {
            if (!Validate(out Activity? target, out int capLevel, out int requiredStreak) || target == null)
                return;
            if (!EnsureWritable())
                return;
            try
            {
                target.HasLevelCap = true;
                target.LevelCapAt = capLevel;
                target.LevelCapStreakRequired = requiredStreak;
                await _activitiesService.UpdateActivityAsync(target);
                popup?.Close();
                await LoadAsync();
            }
            catch (Exception ex)
            {
                validation.Text = $"Could not save: {ex.Message}";
            }
        };

        popup = ViewportPopup.Show(
            this,
            body,
            footer,
            CardText(existing == null ? "Add level cap" : "Edit level cap", 19, ThemeKey.CardText1, FontAttributes.Bold),
            maximumWidth: 560,
            maximumHeight: 640);
        RefreshValidation();
    }

    private void ShowRemoveConfirmation()
    {
        if (!EnsureWritable() || _selectedRow == null)
            return;

        CapRow selected = _selectedRow;
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(CardText(
            $"Remove the Lv {selected.Level} cap for {selected.Requirement}?",
            14,
            ThemeKey.CardText1));
        var remove = ActionButton("Remove cap", ThemeKey.ErrorButtonBackground);
        var cancel = ActionButton("Cancel", ThemeKey.SecondaryButtonBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        footer.Children.Add(cancel);
        footer.Children.Add(remove);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => popup?.Close();
        remove.Clicked += async (_, _) =>
        {
            if (!EnsureWritable()) return;
            if (selected.Activity != null)
            {
                selected.Activity.HasLevelCap = false;
                await _activitiesService.UpdateActivityAsync(selected.Activity);
            }
            else if (selected.Escalation != null)
            {
                await _escalationCaps.RemoveAsync(selected.Escalation.Cap);
            }
            popup?.Close();
            await LoadAsync();
        };
        popup = ViewportPopup.Show(
            this,
            body,
            footer,
            CardText("Remove level cap", 19, ThemeKey.CardText1, FontAttributes.Bold),
            maximumWidth: 520,
            maximumHeight: 420);
    }

    private async Task ToggleActivityAsync()
    {
        if (!EnsureWritable() || _selectedRow?.Activity == null)
            return;
        _selectedRow.Activity.IsActive = !_selectedRow.Activity.IsActive;
        await _activitiesService.UpdateActivityAsync(_selectedRow.Activity);
        await LoadAsync();
    }

    private bool EnsureWritable()
    {
        if (!_db.IsReadOnly)
            return true;
        ReadOnlyModeNotifier.ShowBlockedWriteMessage();
        return false;
    }

    private static Label PageText(string text, double size, ThemeKey color, FontAttributes attributes = FontAttributes.None) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes })
        .ThemeColor(Label.TextColorProperty, color, color, classifyPageText: true);

    private static AppSettingsService ResolveSettings() =>
        (AppSettingsService?)Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(AppSettingsService))
        ?? throw new InvalidOperationException("AppSettingsService is not registered.");

    private static Label CardText(string text, double size, ThemeKey color, FontAttributes attributes = FontAttributes.None) =>
        (new Label { Text = text, FontSize = size, FontAttributes = attributes })
        .ThemeColor(Label.TextColorProperty, color);

    private static Button ActionButton(string text, ThemeKey background) =>
        (new Button
        {
            Text = text,
            CornerRadius = 8,
            HeightRequest = 42,
            Margin = new Thickness(0, 2, 8, 2),
            Padding = new Thickness(14, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, background)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

    private static Entry InputEntry(string text) =>
        (new Entry
        {
            Text = text,
            Keyboard = Keyboard.Numeric
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);

    private static Picker InputPicker(string title) =>
        (new Picker { Title = title })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
}
