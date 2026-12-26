using Bannister.Services;
using Bannister.Models;
using Bannister.Helpers;
using System.IO;

namespace Bannister.Views;

/// <summary>
/// Settings page accessible from HomePage.
/// Provides account management options like changing password.
/// </summary>
public class SettingsPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly DatabaseService _db;
    private readonly BackupService _backup;
    private readonly HomeButtonVisibilityService _buttonVisibility;
    private readonly PrivacyModeService _privacyMode;
    private readonly ContextMenuOrderService _contextMenuOrder;
    private readonly ActivityService _activityService;
    private readonly GameService _gameService;
    private readonly ResetTimeService _resetTime;
    private readonly AppSettingsService _appSettings;
    private readonly OwnerModeService _ownerMode;
    private Switch _calendarBeforeGamesSwitch;
    private Label _calendarBeforeGamesStatus;
    private Switch _websiteBuilderInterruptSwitch;
    private Label _websiteBuilderInterruptStatus;
    private Switch _habitScoldingSwitch;
    private Label _habitScoldingStatus;
    private Image _defaultScoldImage;
    private Button _resetDefaultScoldImageButton;
    private VerticalStackLayout _frequencyOverridesStack;
    private Switch _diceModeSwitch;
    private Label _diceModeStatus;
    private Switch _newGameEscalationCapsSwitch = null!;
    private Switch _cappedPossibleDefaultSwitch = null!;
    private Entry _renewalDaysEntry = null!;
    private Label _renewalDaysStatus = null!;
    private bool _loadingSettings;
    private Picker _dailyResetPicker = null!;
    private TimePicker _sleepTimePicker = null!;
    private Frame _syncDevicesSection = null!;

    public SettingsPage(AuthService auth, DatabaseService db, BackupService backup,
        HomeButtonVisibilityService buttonVisibility,
        PrivacyModeService? privacyMode = null,
        ContextMenuOrderService? contextMenuOrder = null,
        ActivityService? activityService = null,
        GameService? gameService = null,
        ResetTimeService? resetTime = null,
        AppSettingsService? appSettings = null,
        OwnerModeService? ownerMode = null)
    {
        _auth = auth;
        _db = db;
        _backup = backup;
        _buttonVisibility = buttonVisibility;
        _privacyMode = privacyMode
            ?? (PrivacyModeService?)Application.Current?.Handler?
                .MauiContext?.Services.GetService(
                    typeof(PrivacyModeService))
            ?? throw new InvalidOperationException(
                "PrivacyModeService is not registered.");
        _contextMenuOrder = contextMenuOrder
            ?? (ContextMenuOrderService?)Application.Current?.Handler?
                .MauiContext?.Services.GetService(
                    typeof(ContextMenuOrderService))
            ?? throw new InvalidOperationException(
                "ContextMenuOrderService is not registered.");
        _activityService = activityService
            ?? (ActivityService?)Application.Current?.Handler?
                .MauiContext?.Services.GetService(
                    typeof(ActivityService))
            ?? throw new InvalidOperationException(
                "ActivityService is not registered.");
        _gameService = gameService
            ?? (GameService?)Application.Current?.Handler?
                .MauiContext?.Services.GetService(
                    typeof(GameService))
            ?? throw new InvalidOperationException(
                "GameService is not registered.");
        _resetTime = resetTime
            ?? (ResetTimeService?)Application.Current?.Handler?
                .MauiContext?.Services.GetService(
                    typeof(ResetTimeService))
            ?? throw new InvalidOperationException(
                "ResetTimeService is not registered.");
        _appSettings = appSettings
            ?? (AppSettingsService?)Application.Current?.Handler?
                .MauiContext?.Services.GetService(
                    typeof(AppSettingsService))
            ?? throw new InvalidOperationException(
                "AppSettingsService is not registered.");
        _ownerMode = ownerMode
            ?? (OwnerModeService?)Application.Current?.Handler?
                .MauiContext?.Services.GetService(
                    typeof(OwnerModeService))
            ?? throw new InvalidOperationException(
                "OwnerModeService is not registered.");

        Title = "Settings";


        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _syncDevicesSection.IsVisible = await _ownerMode.IsUnlockedAsync();
        await LoadHomeSettingsAsync();
        _loadingSettings = true;
        string? escalationCaps = await _appSettings.GetAsync(
            _auth.CurrentUsername, AppSettingsService.EscalationCapsNewGamesKey);
        _newGameEscalationCapsSwitch.IsToggled = escalationCaps != "0";
        _newGameEscalationCapsSwitch.IsEnabled = !_db.IsReadOnly;
        _cappedPossibleDefaultSwitch.IsToggled =
            await _appSettings.GetAsync(_auth.CurrentUsername,
                AppSettingsService.MoveNewActivitiesToPossibleWhileCappedKey) != "0";
        _cappedPossibleDefaultSwitch.IsEnabled = !_db.IsReadOnly;
        string? renewalDays = await _appSettings.GetAsync(
            _auth.CurrentUsername, AppSettingsService.EscalationRenewalDaysKey);
        _renewalDaysEntry.Text = int.TryParse(renewalDays, out int configuredDays) &&
            configuredDays is >= 1 and <= 3650 ? configuredDays.ToString() : "90";
        _renewalDaysEntry.IsEnabled = !_db.IsReadOnly;
        _loadingSettings = false;
        if (_dailyResetPicker != null)
        {
            _loadingSettings = true;
            _dailyResetPicker.SelectedIndex =
                await _resetTime.GetResetHour(_auth.CurrentUsername);
            string? sleepTime = await _appSettings.GetAsync(
                _auth.CurrentUsername, "sleep_time");
            _sleepTimePicker.Time = TimeSpan.TryParseExact(
                sleepTime, @"hh\:mm", null, out var parsedSleepTime)
                ? parsedSleepTime
                : TimeSpan.FromHours(22);
            _loadingSettings = false;
        }
    }

    private void BuildUI()
    {
        var scrollView = new ScrollView();
        var mainStack = new VerticalStackLayout
        {
            Padding = 24,
            Spacing = 20
        };

        // Header
        mainStack.Children.Add((new Label
        {
            Text = "⚙️ Settings",
            FontSize = 28,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        var colorsButton = new Button { Text = "UI Colors", CornerRadius = 8, HeightRequest = 48, FontSize = 16 }
            .ThemeColor(BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        colorsButton.Clicked += async (_, _) => await Navigation.PushAsync(new UIColorsPage(_auth, _appSettings, _privacyMode));
        mainStack.Children.Add(colorsButton);

        // Account section
        var accountFrame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var accountStack = new VerticalStackLayout { Spacing = 16 };

        accountStack.Children.Add((new Label
        {
            Text = "Account",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        // Username display
        var userRow = new HorizontalStackLayout { Spacing = 8 };
        userRow.Children.Add((new Label
        {
            Text = "👤 Username:",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));
        userRow.Children.Add((new Label
        {
            Text = _auth.CurrentUsername,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        accountStack.Children.Add(userRow);

        // Change password button
        var btnChangePassword = (new Button
        {
            Text = "🔑 Change Password",
            CornerRadius = 8,
            HeightRequest = 48,
            FontSize = 16
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnChangePassword.Clicked += OnChangePasswordClicked;
        accountStack.Children.Add(btnChangePassword);

        accountFrame.Content = accountStack;
        mainStack.Children.Add(accountFrame);

        // Home section
        var homeFrame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var homeStack = new VerticalStackLayout { Spacing = 12 };

        homeStack.Children.Add((new Label
        {
            Text = "Home",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        var calendarGateRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };

        var calendarGateText = new VerticalStackLayout { Spacing = 4 };
        calendarGateText.Children.Add((new Label
        {
            Text = "Require Calendar Before Games",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        calendarGateText.Children.Add((new Label
        {
            Text = "Blocks Games from Home once per day until Calendar is opened.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        Grid.SetColumn(calendarGateText, 0);
        calendarGateRow.Children.Add(calendarGateText);

        _calendarBeforeGamesSwitch = new Switch
        {
            IsToggled = true,
            VerticalOptions = LayoutOptions.Center
        };
        _calendarBeforeGamesSwitch.Toggled += OnCalendarBeforeGamesToggled;
        Grid.SetColumn(_calendarBeforeGamesSwitch, 1);
        calendarGateRow.Children.Add(_calendarBeforeGamesSwitch);

        homeStack.Children.Add(calendarGateRow);

        _calendarBeforeGamesStatus = (new Label
        {
            Text = "",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        homeStack.Children.Add(_calendarBeforeGamesStatus);

        var escalationCapsRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };
        var escalationCapsText = new VerticalStackLayout { Spacing = 4 };
        escalationCapsText.Children.Add((new Label
        {
            Text = "Escalation level caps for new games",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        escalationCapsText.Children.Add((new Label
        {
            Text = "Preselect milestone caps when creating a new game. Existing games are unchanged.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        escalationCapsRow.Add(escalationCapsText, 0, 0);
        _newGameEscalationCapsSwitch = new Switch { IsToggled = true, VerticalOptions = LayoutOptions.Center };
        _newGameEscalationCapsSwitch.Toggled += async (_, args) =>
        {
            if (_loadingSettings || _db.IsReadOnly) return;
            await _appSettings.SetAsync(_auth.CurrentUsername,
                AppSettingsService.EscalationCapsNewGamesKey, args.Value ? "1" : "0");
        };
        escalationCapsRow.Add(_newGameEscalationCapsSwitch, 1, 0);
        homeStack.Children.Add(escalationCapsRow);
        var cappedPossibleRow = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            ColumnSpacing = 12
        };
        cappedPossibleRow.Add((new Label
        {
            Text = "Move new activities to Possible while a game is level-capped (default)",
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
        _cappedPossibleDefaultSwitch = new Switch { IsToggled = true };
        _cappedPossibleDefaultSwitch.Toggled += async (_, args) =>
        {
            if (_loadingSettings || _db.IsReadOnly) return;
            await _appSettings.SetAsync(_auth.CurrentUsername,
                AppSettingsService.MoveNewActivitiesToPossibleWhileCappedKey,
                args.Value ? "1" : "0");
        };
        cappedPossibleRow.Add(_cappedPossibleDefaultSwitch, 1, 0);
        homeStack.Children.Add(cappedPossibleRow);
        var privateImageRow = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 12
        };
        privateImageRow.Add((new Label
        {
            Text = "New private activities are image-only (default for games)",
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
        var privateImageSwitch = new Switch { IsToggled = ActivityService.PrivateImageOnlyDefault };
        privateImageSwitch.Toggled += (_, args) => ActivityService.PrivateImageOnlyDefault = args.Value;
        privateImageRow.Add(privateImageSwitch, 1, 0);
        homeStack.Children.Add(privateImageRow);
        var capSoundRow = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 12
        };
        capSoundRow.Add((new Label
        {
            Text = "Play sound when EXP is blocked by a level cap",
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 0, 0);
        var capSoundSwitch = new Switch { IsToggled = SoundHelper.CapBlockedSoundEnabled };
        capSoundSwitch.Toggled += (_, args) => SoundHelper.CapBlockedSoundEnabled = args.Value;
        capSoundRow.Add(capSoundSwitch, 1, 0);
        homeStack.Children.Add(capSoundRow);
        var renewalRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition { Width = 90 }
            },
            ColumnSpacing = 12
        };
        var renewalText = new VerticalStackLayout { Spacing = 4 };
        renewalText.Children.Add((new Label
        {
            Text = "Days before an untouched cap asks to be renewed",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        renewalText.Children.Add((new Label
        {
            Text = "Default 90 days. Reached or lifted caps do not expire.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        renewalRow.Add(renewalText, 0, 0);
        _renewalDaysEntry = (new Entry { Text = "90", Keyboard = Keyboard.Numeric })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        _renewalDaysEntry.Completed += async (_, _) => await SaveRenewalDaysAsync();
        renewalRow.Add(_renewalDaysEntry, 1, 0);
        homeStack.Children.Add(renewalRow);
        var saveRenewalDays = (new Button { Text = "Save renewal days", HeightRequest = 40 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        saveRenewalDays.IsEnabled = !_db.IsReadOnly;
        saveRenewalDays.Clicked += async (_, _) => await SaveRenewalDaysAsync();
        homeStack.Children.Add(saveRenewalDays);
        _renewalDaysStatus = (new Label { Text = "", FontSize = 12 })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        homeStack.Children.Add(_renewalDaysStatus);
        var manageEscalationGames = (new Button
        {
            Text = "Escalation caps by game",
            HeightRequest = 44,
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        manageEscalationGames.Clicked += async (_, _) => await Navigation.PushAsync(
            new EscalationCapsByGamePage(_auth, _gameService, _activityService,
                (ExpService?)Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(ExpService))
                    ?? throw new InvalidOperationException("ExpService is not registered."),
                _db, _privacyMode,
                (EscalationCapService?)Application.Current?.Handler?.MauiContext?.Services.GetService(typeof(EscalationCapService))
                    ?? throw new InvalidOperationException("EscalationCapService is not registered."),
                _appSettings));
        homeStack.Children.Add(manageEscalationGames);

        var changeMonster = (new Button { Text = "Change global cap monster",
            HeightRequest = 44, CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        changeMonster.Clicked += async (_, _) =>
        {
            var service = Application.Current?.Handler?.MauiContext?.Services
                .GetService<CapMonsterService>();
            if (service != null) await CapMonsterPicker.ShowAsync(this, service, null, _db.IsReadOnly);
        };
        homeStack.Children.Add(changeMonster);

        var designMonster = (new Button { Text = "Design your own monster",
            HeightRequest = 44, CornerRadius = 8, IsEnabled = !_db.IsReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        designMonster.Clicked += async (_, _) =>
        {
            var services = Application.Current?.Handler?.MauiContext?.Services;
            var monsters = services?.GetService<CapMonsterService>();
            var presets = services?.GetService<GridCutPresetStore>();
            if (monsters != null && presets != null)
                await Navigation.PushAsync(new CapMonsterWizardPage(monsters, presets, null, _db.IsReadOnly));
        };
        homeStack.Children.Add(designMonster);

        var btnHomePopups = (new Button
        {
            Text = " HomePage Popups",
            CornerRadius = 8,
            HeightRequest = 44,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        btnHomePopups.Clicked += OnHomePopupsSettingsClicked;
        homeStack.Children.Add(btnHomePopups);

        homeFrame.Content = homeStack;
        mainStack.Children.Add(homeFrame);

        // Games first-entry interrupts section
        var gamesInterruptFrame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var gamesInterruptStack = new VerticalStackLayout { Spacing = 12 };

        gamesInterruptStack.Children.Add((new Label
        {
            Text = "Games First Entry Interrupts",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        var websiteBuilderInterruptRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };

        var websiteBuilderInterruptText = new VerticalStackLayout { Spacing = 4 };
        websiteBuilderInterruptText.Children.Add((new Label
        {
            Text = "Website Builder daily interrupt",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        websiteBuilderInterruptText.Children.Add((new Label
        {
            Text = "When entering Games, remind you to do your Website Builder task first.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        Grid.SetColumn(websiteBuilderInterruptText, 0);
        websiteBuilderInterruptRow.Children.Add(websiteBuilderInterruptText);

        _websiteBuilderInterruptSwitch = new Switch
        {
            IsToggled = true,
            VerticalOptions = LayoutOptions.Center
        };
        _websiteBuilderInterruptSwitch.Toggled += OnWebsiteBuilderInterruptToggled;
        Grid.SetColumn(_websiteBuilderInterruptSwitch, 1);
        websiteBuilderInterruptRow.Children.Add(_websiteBuilderInterruptSwitch);

        gamesInterruptStack.Children.Add(websiteBuilderInterruptRow);

        _websiteBuilderInterruptStatus = (new Label
        {
            Text = "",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        gamesInterruptStack.Children.Add(_websiteBuilderInterruptStatus);

        gamesInterruptFrame.Content = gamesInterruptStack;
        mainStack.Children.Add(gamesInterruptFrame);

        mainStack.Children.Add(BuildHabitScoldingSection());
        mainStack.Children.Add(BuildDiceModeSection());

        // Sync & Devices section
        _syncDevicesSection = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var syncStack = new VerticalStackLayout { Spacing = 12 };

        syncStack.Children.Add((new Label
        {
            Text = "Sync & Devices",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        syncStack.Children.Add((new Label
        {
            Text = "Run Bannister on multiple devices with one as master (read/write) and others " +
                   "as secondary (read-only). The database is uploaded as an encrypted file.",
            FontSize = 13,
            LineHeight = 1.4
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));

        var btnSyncSettings = (new Button
        {
            Text = "🔄 Sync & Devices",
            CornerRadius = 8,
            HeightRequest = 48,
            FontSize = 16
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnSyncSettings.Clicked += OnSyncSettingsClicked;
        syncStack.Children.Add(btnSyncSettings);

        _syncDevicesSection.Content = syncStack;
        mainStack.Children.Add(_syncDevicesSection);

        // Security section
        var securityFrame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var securityStack = new VerticalStackLayout { Spacing = 12 };

        securityStack.Children.Add((new Label
        {
            Text = "Security",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        securityStack.Children.Add((new Label
        {
            Text = "🔒 Your database is encrypted with your login password.\n\n" +
                   "If you change your password, the database will be re-encrypted with the new password.\n\n" +
                   "Backups are also encrypted. To restore a backup on another device, " +
                   "log in with the same password that was active when the backup was created.",
            FontSize = 13,
            LineHeight = 1.4
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));

        securityFrame.Content = securityStack;
        mainStack.Children.Add(securityFrame);

        // Private Mode section
        var privateModeSection = new VerticalStackLayout
        {
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 16)
        };

        var menuOrderBtn = (new Button
        {
            Text = "☰ Customize Context Menu Order",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 40,
            HorizontalOptions = LayoutOptions.Fill,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        menuOrderBtn.Clicked += async (_, _) =>
            await Navigation.PushAsync(
                new ContextMenuOrderPage(
                    _contextMenuOrder, _auth));
        privateModeSection.Children.Add(menuOrderBtn);

        var privacyLogBtn = (new Button
        {
            Text = " Privacy Log",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 40,
            HorizontalOptions = LayoutOptions.Fill,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        privacyLogBtn.Clicked += async (_, _) =>
            await Navigation.PushAsync(new PrivacyLogPage(
                _activityService, _gameService, _auth));
        privateModeSection.Children.Add(privacyLogBtn);

        mainStack.Children.Add(privateModeSection);

        var resetSection = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
        var resetStack = new VerticalStackLayout { Spacing = 10 };
        resetStack.Children.Add((new Label
        {
            Text = "Daily reset time",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        resetStack.Children.Add((new Label
        {
            Text = "Choose when each daily deadline period resets.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        _dailyResetPicker = new Picker
        {
            Title = "Daily reset hour",
            ItemsSource = Enumerable.Range(0, 24)
                .Select(h => $"{h:00}:00").ToList()
        };
        _dailyResetPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (!_loadingSettings && _dailyResetPicker.SelectedIndex >= 0)
                await _resetTime.SetResetHour(
                    _auth.CurrentUsername,
                    _dailyResetPicker.SelectedIndex);
        };
        resetStack.Children.Add(_dailyResetPicker);

        resetStack.Children.Add((new Label
        {
            Text = "Sleep Time",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        resetStack.Children.Add((new Label
        {
            Text = "Used as the fixed reference time for scheduled reminders.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        _sleepTimePicker = new TimePicker
        {
            Format = "HH:mm",
            Time = TimeSpan.FromHours(22)
        };
        _sleepTimePicker.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName != nameof(TimePicker.Time) || _loadingSettings)
                return;

            await _appSettings.SetAsync(
                _auth.CurrentUsername,
                "sleep_time",
                _sleepTimePicker.Time.ToString(@"hh\:mm"));
        };
        resetStack.Children.Add(_sleepTimePicker);
        resetSection.Content = resetStack;
        mainStack.Children.Add(resetSection);

        var pageVisibilityBtn = (new Button
        {
            Text = " Page Visibility",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 40,
            HorizontalOptions = LayoutOptions.Fill,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        pageVisibilityBtn.Clicked += async (_, _) =>
            await Navigation.PushAsync(
                new PageVisibilityPage(
                    _buttonVisibility, _auth));
        mainStack.Children.Add(pageVisibilityBtn);

        var resetIntroBtn = (new Button
        {
            Text = "⟳ Reset Welcome Screen",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 40,
            HorizontalOptions = LayoutOptions.Fill,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        resetIntroBtn.Clicked += async (_, _) =>
        {
            try
            {
                SecureStorage.Remove($"intro_seen_{_auth.CurrentUsername}");
            }
            catch { }
            await DisplayAlert("Done", "Welcome screen will show on next app launch.", "OK");
        };
        mainStack.Children.Add(resetIntroBtn);

        mainStack.Children.Add((new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            HasShadow = false,
            Content = MagentaAutoCropSettingsView.Create(this)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));

        scrollView.Content = mainStack;
        Content = scrollView;
    }

    private Frame BuildHabitScoldingSection()
    {
        var frame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var stack = new VerticalStackLayout { Spacing = 14 };
        stack.Children.Add((new Label
        {
            Text = "Habit Scolding",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        var toggleRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };

        var toggleText = new VerticalStackLayout { Spacing = 4 };
        toggleText.Children.Add((new Label
        {
            Text = "Enable scolding popups",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        toggleText.Children.Add((new Label
        {
            Text = "Show a popup when a habit allowance is stuck at 1 too long.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        toggleRow.Add(toggleText, 0, 0);

        _habitScoldingSwitch = new Switch
        {
            IsToggled = true,
            VerticalOptions = LayoutOptions.Center
        };
        _habitScoldingSwitch.Toggled += OnHabitScoldingToggled;
        toggleRow.Add(_habitScoldingSwitch, 1, 0);
        stack.Children.Add(toggleRow);

        _habitScoldingStatus = (new Label
        {
            Text = "",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        stack.Children.Add(_habitScoldingStatus);

        var defaultRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 10
        };

        _defaultScoldImage = new Image
        {
            WidthRequest = 60,
            HeightRequest = 60,
            Aspect = Aspect.AspectFit
        };
        defaultRow.Add(_defaultScoldImage, 0, 0);

        defaultRow.Add((new Label
        {
            Text = "Default scold image",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true), 1, 0);

        var changeButton = (new Button
        {
            Text = "Change",
            CornerRadius = 8,
            Padding = new Thickness(10, 6)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessBackground).ThemeColor(Button.TextColorProperty, ThemeKey.SuccessText);
        changeButton.Clicked += OnChangeDefaultScoldImageClicked;
        defaultRow.Add(changeButton, 2, 0);

        _resetDefaultScoldImageButton = (new Button
        {
            Text = "Reset",
            CornerRadius = 8,
            Padding = new Thickness(10, 6)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _resetDefaultScoldImageButton.Clicked += OnResetDefaultScoldImageClicked;
        defaultRow.Add(_resetDefaultScoldImageButton, 3, 0);
        stack.Children.Add(defaultRow);

        stack.Children.Add((new Label
        {
            Text = "Per-frequency overrides",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        _frequencyOverridesStack = new VerticalStackLayout { Spacing = 8 };
        stack.Children.Add(_frequencyOverridesStack);

        frame.Content = stack;
        return frame;
    }

    private Frame BuildDiceModeSection()
    {
        var frame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var stack = new VerticalStackLayout { Spacing = 14 };
        stack.Children.Add((new Label
        {
            Text = "Habit Week Concluded: Dice Mode",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        var toggleRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };

        var toggleText = new VerticalStackLayout { Spacing = 4 };
        toggleText.Children.Add((new Label
        {
            Text = "Enable dice mode for forgot-to-apply",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        toggleText.Children.Add((new Label
        {
            Text = "When enabled, forgetting to apply rolls a dice instead of automatic allowance loss. More missed days = higher chance of losing.",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        toggleRow.Add(toggleText, 0, 0);

        _diceModeSwitch = new Switch
        {
            IsToggled = false,
            VerticalOptions = LayoutOptions.Center
        };
        _diceModeSwitch.Toggled += OnDiceModeToggled;
        toggleRow.Add(_diceModeSwitch, 1, 0);
        stack.Children.Add(toggleRow);

        _diceModeStatus = (new Label
        {
            Text = "Strict mode: forgot to apply = automatic loss",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        stack.Children.Add(_diceModeStatus);

        frame.Content = stack;
        return frame;
    }

    private async void OnDiceModeToggled(object? sender, ToggledEventArgs e)
    {
        if (_loadingSettings) return;
        await NewHabitService.SetDiceModeEnabledAsync(_auth.CurrentUsername, e.Value);
        _diceModeStatus.Text = e.Value
            ? "Dice mode: forgot to apply = random chance based on missed days"
            : "Strict mode: forgot to apply = automatic loss";
    }

    private async void OnChangePasswordClicked(object? sender, EventArgs e)
    {
        var page = new ChangePasswordPage(_auth, _db, _backup);
        await Navigation.PushAsync(page);
    }

    private async void OnSyncSettingsClicked(object? sender, EventArgs e)
    {
        if (!await _ownerMode.IsUnlockedAsync())
        {
            await DisplayAlert(
                "Owner Mode Locked",
                "Sync & Devices is only available when Owner Mode is unlocked.",
                "OK");
            return;
        }
        await Shell.Current.GoToAsync("syncsettings");
    }

    private async void OnHomePopupsSettingsClicked(object? sender, EventArgs e)
    {
        var service = Application.Current?.Handler?.MauiContext?.Services
            .GetService(typeof(HomePopupPreferenceService)) as HomePopupPreferenceService;
        if (service == null)
        {
            await DisplayAlert("Unavailable", "HomePage popup settings are unavailable.", "OK");
            return;
        }

        await Navigation.PushAsync(new HomePopupsSettingsPage(_auth, service));
    }

    private async Task LoadHomeSettingsAsync()
    {
        _loadingSettings = true;
        bool enabled = await GetCalendarBeforeGamesBlockEnabledAsync();
        _calendarBeforeGamesSwitch.IsToggled = enabled;
        UpdateCalendarBeforeGamesStatus(enabled);

        bool websiteBuilderInterruptEnabled = await GetWebsiteBuilderInterruptEnabledAsync();
        _websiteBuilderInterruptSwitch.IsToggled = websiteBuilderInterruptEnabled;
        UpdateWebsiteBuilderInterruptStatus(websiteBuilderInterruptEnabled);

        await LoadHabitScoldingSettingsAsync();

        var diceModeEnabled = await NewHabitService.IsDiceModeEnabledAsync(_auth.CurrentUsername);
        _diceModeSwitch.IsToggled = diceModeEnabled;
        _diceModeStatus.Text = diceModeEnabled
            ? "Dice mode: forgot to apply = random chance based on missed days"
            : "Strict mode: forgot to apply = automatic loss";

        _loadingSettings = false;
    }

    private async void OnCalendarBeforeGamesToggled(object? sender, ToggledEventArgs e)
    {
        if (_loadingSettings)
            return;

        await SetCalendarBeforeGamesBlockEnabledAsync(e.Value);
        UpdateCalendarBeforeGamesStatus(e.Value);
    }

    private async void OnWebsiteBuilderInterruptToggled(object? sender, ToggledEventArgs e)
    {
        if (_loadingSettings)
            return;

        await SetWebsiteBuilderInterruptEnabledAsync(e.Value);
        UpdateWebsiteBuilderInterruptStatus(e.Value);
    }

    private async void OnHabitScoldingToggled(object? sender, ToggledEventArgs e)
    {
        if (_loadingSettings)
            return;

        await NewHabitService.SetScoldingMasterEnabledAsync(_auth.CurrentUsername, e.Value);
        UpdateHabitScoldingStatus(e.Value);
    }

    private async Task LoadHabitScoldingSettingsAsync()
    {
        bool enabled = await NewHabitService.IsScoldingMasterEnabledAsync(_auth.CurrentUsername);
        _habitScoldingSwitch.IsToggled = enabled;
        UpdateHabitScoldingStatus(enabled);

        var defaultPath = await NewHabitService.GetDefaultScoldImagePathAsync(_auth.CurrentUsername);
        bool hasDefault = !string.IsNullOrWhiteSpace(defaultPath) && File.Exists(defaultPath);
        _defaultScoldImage.Source = hasDefault ? ImageSource.FromFile(defaultPath!) : "scold_default.png";
        _resetDefaultScoldImageButton.IsVisible = hasDefault;

        await LoadFrequencyOverrideRowsAsync();
    }

    private void UpdateHabitScoldingStatus(bool enabled)
    {
        _habitScoldingStatus.Text = enabled
            ? "Enabled. Stagnant habit allowances can trigger one scolding popup per day."
            : "Disabled. Stagnant habit allowances will not show scolding popups.";
    }

    private async Task LoadFrequencyOverrideRowsAsync()
    {
        _frequencyOverridesStack.Children.Clear();
        var habitService = Application.Current?.Handler?.MauiContext?.Services.GetService<NewHabitService>();
        if (habitService == null)
            return;

        foreach (var frequency in new[] { "Daily", "Weekly", "Monthly" })
        {
            try
            {
                var allowance = await habitService.GetOrCreateAllowanceAsync(_auth.CurrentUsername, frequency);
                _frequencyOverridesStack.Children.Add(CreateFrequencyOverrideRow(habitService, allowance));
            }
            catch
            {
                _frequencyOverridesStack.Children.Add((new Label
                {
                    Text = $"{frequency}: unavailable",
                    FontSize = 13
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));
            }
        }
    }

    private View CreateFrequencyOverrideRow(NewHabitService habitService, HabitAllowance allowance)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            Padding = new Thickness(0, 8),
            ColumnSpacing = 12
        };

        row.Add((new Label
        {
            Text = allowance.Frequency,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true), 0, 0);

        string status = allowance.ScoldingDisabled
            ? "Disabled"
            : !string.IsNullOrWhiteSpace(allowance.ScoldImagePath) && File.Exists(allowance.ScoldImagePath)
                ? "Custom image"
                : "(default)";

        row.Add((new Label
        {
            Text = status,
            FontSize = 12,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, allowance.ScoldingDisabled ? ThemeKey.ErrorText : ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true), 1, 0);

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (s, e) => await ShowFrequencyScoldingOptionsAsync(habitService, allowance);
        row.GestureRecognizers.Add(tap);
        return row;
    }

    private async Task ShowFrequencyScoldingOptionsAsync(NewHabitService habitService, HabitAllowance allowance)
    {
        var actions = new List<string> { "Change image" };
        bool hasCustom = !string.IsNullOrWhiteSpace(allowance.ScoldImagePath);
        if (hasCustom)
            actions.Add("Clear custom image");
        actions.Add(allowance.ScoldingDisabled ? "Enable scolding" : "Disable scolding");

        string result = await DisplayActionSheet(
            $"{allowance.Frequency} scolding",
            "Cancel",
            null,
            actions.ToArray());

        if (result == "Change image")
        {
            var path = await PickAndCopyScoldImageAsync($"scold_habit_{allowance.Id}");
            if (!string.IsNullOrWhiteSpace(path))
                await habitService.SetScoldImageAsync(allowance.Id, path);
        }
        else if (result == "Clear custom image")
        {
            await habitService.SetScoldImageAsync(allowance.Id, "");
        }
        else if (result == "Enable scolding")
        {
            await habitService.SetScoldingDisabledAsync(allowance.Id, false);
        }
        else if (result == "Disable scolding")
        {
            await habitService.SetScoldingDisabledAsync(allowance.Id, true);
        }

        await LoadHabitScoldingSettingsAsync();
    }

    private async void OnChangeDefaultScoldImageClicked(object? sender, EventArgs e)
    {
        var path = await PickAndCopyScoldImageAsync("scold_habit_default_user");
        if (!string.IsNullOrWhiteSpace(path))
        {
            await NewHabitService.SetDefaultScoldImagePathAsync(_auth.CurrentUsername, path);
            await LoadHabitScoldingSettingsAsync();
        }
    }

    private async void OnResetDefaultScoldImageClicked(object? sender, EventArgs e)
    {
        await NewHabitService.SetDefaultScoldImagePathAsync(_auth.CurrentUsername, null);
        await LoadHabitScoldingSettingsAsync();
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

    private void UpdateCalendarBeforeGamesStatus(bool enabled)
    {
        _calendarBeforeGamesStatus.Text = enabled
            ? "Enabled. Games will require a Calendar visit first each day."
            : "Disabled. Games can be opened directly from Home.";
    }

    private void UpdateWebsiteBuilderInterruptStatus(bool enabled)
    {
        _websiteBuilderInterruptStatus.Text = enabled
            ? "Enabled. Games will remind you about the Website Builder task once per day."
            : "Disabled. Games will not show the Website Builder daily reminder.";
    }

    private async Task<bool> GetCalendarBeforeGamesBlockEnabledAsync()
    {
        string? value = await _appSettings.GetAsync(
            _auth.CurrentUsername, GetCalendarBeforeGamesBlockStorageKey());
        return value != "false";
    }

    private async Task SetCalendarBeforeGamesBlockEnabledAsync(bool enabled)
    {
        await _appSettings.SetAsync(
            _auth.CurrentUsername, GetCalendarBeforeGamesBlockStorageKey(),
            enabled ? "true" : "false");
    }

    private string GetCalendarBeforeGamesBlockStorageKey() => $"home_block_games_until_calendar_{_auth.CurrentUsername}";

    private async Task<bool> GetWebsiteBuilderInterruptEnabledAsync()
    {
        string? value = await _appSettings.GetAsync(
            _auth.CurrentUsername, GetWebsiteBuilderInterruptEnabledKey());
        return value != "0";
    }

    private async Task SetWebsiteBuilderInterruptEnabledAsync(bool enabled)
    {
        await _appSettings.SetAsync(
            _auth.CurrentUsername, GetWebsiteBuilderInterruptEnabledKey(),
            enabled ? "1" : "0");
    }

    private string GetWebsiteBuilderInterruptEnabledKey() => $"website_builder_interrupt_enabled_{_auth.CurrentUsername}";

    private async Task SaveRenewalDaysAsync()
    {
        if (_loadingSettings || _db.IsReadOnly) return;
        string value = (_renewalDaysEntry.Text ?? "").ReplaceLineEndings("\n").Trim();
        if (!int.TryParse(value, out int days) || days is < 1 or > 3650)
        {
            _renewalDaysStatus.Text = "Enter 1 to 3650 days.";
            return;
        }
        await _appSettings.SetAsync(_auth.CurrentUsername,
            AppSettingsService.EscalationRenewalDaysKey, days.ToString());
        EscalationCapDecisionCache.InvalidateUser(_auth.CurrentUsername);
        _renewalDaysStatus.Text = $"Untouched caps renew after {days} days.";
    }
}
