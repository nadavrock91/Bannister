using System.Globalization;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class LevelCapsPage : ModeThemedPage
{
    private sealed record CapRow(
        Activity Activity,
        string GameName,
        int CurrentLevel,
        LevelCapEvaluation Evaluation);

    private readonly AuthService _auth;
    private readonly GameService _gamesService;
    private readonly ActivityService _activitiesService;
    private readonly ExpService _exp;
    private readonly DatabaseService _db;
    private readonly PrivacyModeService _privacyMode;
    private readonly string? _initialGameId;

    private readonly Picker _gameFilter = new();
    private readonly Switch _blockingOnly = new();
    private readonly VerticalStackLayout _gridHost = new() { Spacing = 8 };
    private readonly VerticalStackLayout _noCapsContent = new() { Spacing = 4, IsVisible = false };
    private readonly Label _summary;
    private readonly Label _readOnlyNotice;
    private readonly Button _addButton;
    private readonly Button _editButton;
    private readonly Button _removeButton;
    private readonly Button _toggleButton;

    private List<Game> _games = [];
    private List<Activity> _allActivities = [];
    private List<CapRow> _visibleRows = [];
    private Activity? _selectedActivity;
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
        PrivacyModeService privacyMode)
        : this(auth, gamesService, activitiesService, exp, db, privacyMode, null)
    {
    }

    public LevelCapsPage(
        AuthService auth,
        GameService gamesService,
        ActivityService activitiesService,
        ExpService exp,
        DatabaseService db,
        PrivacyModeService privacyMode,
        string? initialGameId)
    {
        _auth = auth;
        _gamesService = gamesService;
        _activitiesService = activitiesService;
        _exp = exp;
        _db = db;
        _privacyMode = privacyMode;
        _initialGameId = initialGameId;
        Title = "Level Caps";

        _summary = PageText("Loading level caps...", 13, ThemeKey.PageText2);
        _readOnlyNotice = PageText(
            "View only on this secondary device. Make changes on the primary device and sync again.",
            13,
            ThemeKey.PageText2);
        _readOnlyNotice.IsVisible = _db.IsReadOnly;

        _addButton = ActionButton("Add cap", ThemeKey.SuccessButtonBackground);
        _editButton = ActionButton("Edit", ThemeKey.SecondaryButtonBackground);
        _removeButton = ActionButton("Remove cap", ThemeKey.ErrorButtonBackground);
        _toggleButton = ActionButton("Enable activity", ThemeKey.WarningButtonBackground);

        _addButton.Clicked += (_, _) => ShowCapEditor(null);
        _editButton.Clicked += (_, _) => ShowCapEditor(_selectedActivity);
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
        await LoadAsync();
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
        blockingStack.Children.Add(PageText("Blocking only", 12, ThemeKey.PageText2, FontAttributes.Bold));
        _blockingOnly.Toggled += (_, _) => RebuildGrid();
        blockingStack.Children.Add(_blockingOnly);
        filters.Add(blockingStack, 1, 0);
        content.Children.Add(filters);
        content.Children.Add(_summary);

        var gridScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Both,
            Content = _gridHost
        };
        content.Children.Add(gridScroll);

        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
        };
        actions.Children.Add(_addButton);
        actions.Children.Add(_editButton);
        actions.Children.Add(_removeButton);
        actions.Children.Add(_toggleButton);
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
        _isLoading = false;
        RebuildGrid();
    }

    private void RebuildGrid()
    {
        if (_isLoading)
            return;

        int rebuildVersion = ++_rebuildVersion;
        _ = RebuildGridAsync(rebuildVersion);
    }

    private async Task RebuildGridAsync(int rebuildVersion)
    {
        string? gameId = SelectedGameId();
        var relevantGames = string.IsNullOrWhiteSpace(gameId)
            ? _games
            : _games.Where(game => string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase)).ToList();

        var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in relevantGames)
            levels[game.GameId] = (await _exp.GetProgressAsync(_auth.CurrentUsername, game.GameId)).level;

        var gameNames = relevantGames.ToDictionary(game => game.GameId, game => game.DisplayName, StringComparer.OrdinalIgnoreCase);
        var gameOrder = relevantGames
            .Select((game, index) => (game.GameId, index))
            .ToDictionary(item => item.GameId, item => item.index, StringComparer.OrdinalIgnoreCase);
        var visibleRows = _allActivities
            .Where(activity => activity.HasLevelCap && gameNames.ContainsKey(activity.Game))
            .Select(activity =>
            {
                int level = levels.GetValueOrDefault(activity.Game, 1);
                return new CapRow(activity, gameNames[activity.Game], level, ExpService.EvaluateLevelCap(activity, level));
            })
            .Where(row => !_blockingOnly.IsToggled || row.Evaluation.IsBlocking)
            .OrderBy(row => gameOrder[row.Activity.Game])
            .ThenBy(row => row.Activity.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (rebuildVersion != _rebuildVersion)
            return;

        _visibleRows = visibleRows;

        _selectedActivity = null;
        _gridHost.Children.Clear();
        _summary.Text = _visibleRows.Count == 0 && !string.IsNullOrWhiteSpace(gameId)
            ? "No level caps in this game yet"
            : _visibleRows.Count == 1 ? "1 cap" : $"{_visibleRows.Count} caps";

        var headers = new List<string>
        {
            "Game", "Activity", "Active", "Cap level", "Required streak",
            "Current game level", "Current displayed streak", "Status"
        };
        var rows = _visibleRows.Select(row => new List<string>
        {
            row.GameName,
            row.Activity.Name,
            row.Activity.IsActive ? "Yes" : "No",
            row.Activity.LevelCapAt.ToString(CultureInfo.InvariantCulture),
            row.Activity.LevelCapStreakRequired.ToString(CultureInfo.InvariantCulture),
            row.CurrentLevel.ToString(CultureInfo.InvariantCulture),
            row.Activity.DisplayDayStreak.ToString(CultureInfo.InvariantCulture),
            StatusText(row)
        }).ToList();

        var grid = DataGridView.Create(headers, rows)
            .WithSorting()
            .WithSortableTextColumn("Game", index => _visibleRows[index].GameName)
            .WithSortableTextColumn("Activity", index => _visibleRows[index].Activity.Name)
            .WithSortableTextColumn("Active", index => _visibleRows[index].Activity.IsActive ? "Yes" : "No")
            .WithSortableNumberColumn("Cap level", index => _visibleRows[index].Activity.LevelCapAt)
            .WithSortableNumberColumn("Required streak", index => _visibleRows[index].Activity.LevelCapStreakRequired)
            .WithSortableNumberColumn("Current game level", index => _visibleRows[index].CurrentLevel)
            .WithSortableNumberColumn("Current displayed streak", index => _visibleRows[index].Activity.DisplayDayStreak)
            .WithSortableTextColumn("Status", index => StatusText(_visibleRows[index]))
            .WithWrappedColumn("Status", 360)
            .WithWrappedColumn("Activity", 260)
            .WithRowBackgroundColor(index => _visibleRows[index].Evaluation.IsBlocking
                ? AppColors.Get(ThemeKey.ErrorBackground)
                : null)
            .OnCellTapped((_, args) =>
            {
                if (args.OriginalRowIndex >= 0 && args.OriginalRowIndex < _visibleRows.Count)
                    _selectedActivity = _visibleRows[args.OriginalRowIndex].Activity;
                UpdateActionState();
            })
            .Build();
        _gridHost.Children.Add(grid);

        BuildNoCapsList(relevantGames);
        UpdateActionState();
    }

    private void BuildNoCapsList(IEnumerable<Game> relevantGames)
    {
        _noCapsContent.Children.Clear();
        var cappedGameIds = _allActivities
            .Where(activity => activity.HasLevelCap)
            .Select(activity => activity.Game)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var noCaps = relevantGames
            .Where(game => !cappedGameIds.Contains(game.GameId))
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
        LevelCapState.Blocking => $"Blocking now — Lv {row.Activity.LevelCapAt} reached, streak {row.Activity.DisplayDayStreak} of {row.Activity.LevelCapStreakRequired}",
        LevelCapState.WillBlock => $"Will block at Lv {row.Activity.LevelCapAt}",
        LevelCapState.Satisfied => "Satisfied",
        _ => "Inactive"
    };

    private string? SelectedGameId()
    {
        int gameIndex = _gameFilter.SelectedIndex - 1;
        return gameIndex >= 0 && gameIndex < _games.Count ? _games[gameIndex].GameId : null;
    }

    private void UpdateActionState()
    {
        bool canWrite = !_db.IsReadOnly;
        bool hasSelection = _selectedActivity != null;
        _addButton.IsEnabled = canWrite;
        _editButton.IsEnabled = canWrite && hasSelection;
        _removeButton.IsEnabled = canWrite && hasSelection;
        _toggleButton.IsEnabled = canWrite && hasSelection;
        _toggleButton.Text = _selectedActivity?.IsActive == true ? "Disable activity" : "Enable activity";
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

            void RefreshActivities()
            {
                int index = gamePicker.SelectedIndex;
                string? selectedGame = index >= 0 && index < _games.Count ? _games[index].GameId : null;
                candidates = _allActivities
                    .Where(activity => string.Equals(activity.Game, selectedGame, StringComparison.OrdinalIgnoreCase) && !activity.HasLevelCap)
                    .OrderBy(activity => activity.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                activityPicker.ItemsSource = candidates.Select(activity => activity.Name).ToList();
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
        if (!EnsureWritable() || _selectedActivity == null)
            return;

        Activity target = _selectedActivity;
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(CardText(
            $"Remove the cap from {target.Name}? The saved cap level and required streak values will be kept.",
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
            target.HasLevelCap = false;
            await _activitiesService.UpdateActivityAsync(target);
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
        if (!EnsureWritable() || _selectedActivity == null)
            return;
        _selectedActivity.IsActive = !_selectedActivity.IsActive;
        await _activitiesService.UpdateActivityAsync(_selectedActivity);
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
