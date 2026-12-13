using Bannister.Services;

namespace Bannister.Views;

/// <summary>
/// Configure Secondary Device Mode: pick master/secondary, set server URL + credentials,
/// trigger manual upload/download, and view last sync status.
/// </summary>
public class SyncSettingsPage : Bannister.Views.ModeThemedPage
{
    private const string QueuePromptSnoozedUntilKey = "queue_prompt_snoozed_until";
    private readonly DeviceModeService _deviceMode;
    private readonly SyncService _sync;
    private readonly SyncCounterService _syncCounter;
    private readonly DatabaseService _db;
    private readonly AuthService _auth;
    private readonly OperationApplierService _applier;
    private readonly ActivityService _activities;
    private readonly GameService _games;
    private readonly PendingActivityIdeaService _pendingIdeas;
    private readonly SharedActivityService _sharedActivityService;
    private readonly ExpService _expService;
    private readonly StreakService _streakService;
    private readonly IdeasService _ideas;
    private readonly OperationQueueService _operationQueue;

    private RadioButton _rbMaster;
    private RadioButton _rbSecondary;
    private Entry _txtServerUrl;
    private Entry _txtUsername;
    private Entry _txtPassword;
    private Label _lblLastSync;
    private Label _lblLastOperation;
    private Label _lblSyncCounter;
    private Label _lblStatus;
    private Button _btnRegister;
    private Button _btnSaveCreds;
    private Button _btnDownload;
    private Button _btnRevert;
    private Button _btnUpload;
    private Button _btnApplyQueuedOps;
    private HorizontalStackLayout _queueReminderRow;
    private Label _lblQueueReminder;
    private Button _btnResetQueueReminder;
    private ActivityIndicator _busyIndicator;
    private bool _loadingSettings;
    private bool _isBusy;

    public SyncSettingsPage(
        DeviceModeService deviceMode,
        SyncService sync,
        SyncCounterService syncCounter,
        DatabaseService db,
        AuthService auth,
        OperationApplierService applier,
        ActivityService activities,
        GameService games,
        PendingActivityIdeaService pendingIdeas,
        SharedActivityService sharedActivityService,
        ExpService expService,
        StreakService streakService,
        IdeasService ideas,
        OperationQueueService operationQueue)
    {
        _deviceMode = deviceMode;
        _sync = sync;
        _syncCounter = syncCounter;
        _db = db;
        _auth = auth;
        _applier = applier;
        _activities = activities;
        _games = games;
        _pendingIdeas = pendingIdeas;
        _sharedActivityService = sharedActivityService;
        _expService = expService;
        _streakService = streakService;
        _ideas = ideas;
        _operationQueue = operationQueue;

        Title = "Sync & Devices";


        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            await LoadSettingsAsync();
            await RefreshSyncCounterLabelAsync();
            RefreshRevertButtonState();
        }
        catch (Exception ex)
        {
            _lblStatus.Text = _db.IsReadOnly && DatabaseService.IsMissingSnapshotSchema(ex)
                ? "This device needs a fresh sync for some newer features. Download a new snapshot below."
                : ex.Message;
            _db.MarkNeedsFreshSync();
        }
    }

    private void BuildUI()
    {
        var scroll = new ScrollView();
        var main = new VerticalStackLayout
        {
            Padding = 24,
            Spacing = 20
        };

        // Header
        main.Children.Add((new Label
        {
            Text = "🔄 Sync & Devices",
            FontSize = 28,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        main.Children.Add((new Label
        {
            Text = "Run Bannister on multiple devices with one device as master (read/write) " +
                   "and others as secondary (read-only). The database is SQLCipher-encrypted before " +
                   "leaving your device.",
            FontSize = 13,
            LineHeight = 1.4
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));

        // ===== Mode section =====
        main.Children.Add(BuildModeFrame());

        // ===== Server section =====
        main.Children.Add(BuildServerFrame());

        // ===== Sync section =====
        main.Children.Add(BuildSyncFrame());

        scroll.Content = main;
        Content = scroll;
    }

    private Frame BuildModeFrame()
    {
        var frame = NewSectionFrame();
        var stack = new VerticalStackLayout { Spacing = 12 };

        stack.Children.Add((new Label
        {
            Text = "Device Mode",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        _rbMaster = new RadioButton
        {
            Content = "Master  —  this device can read AND write",
            GroupName = "DeviceMode",
            FontSize = 14
        };
        _rbMaster.CheckedChanged += OnModeChanged;
        stack.Children.Add(_rbMaster);

        _rbSecondary = new RadioButton
        {
            Content = "Secondary  —  this device is READ-ONLY",
            GroupName = "DeviceMode",
            FontSize = 14
        };
        _rbSecondary.CheckedChanged += OnModeChanged;
        stack.Children.Add(_rbSecondary);

        stack.Children.Add((new Label
        {
            Text = "Only one device should be master. Secondary devices show data but block edits.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3, classifyPageText: true));

        frame.Content = stack;
        return frame;
    }

    private Frame BuildServerFrame()
    {
        var frame = NewSectionFrame();
        var stack = new VerticalStackLayout { Spacing = 12 };

        stack.Children.Add((new Label
        {
            Text = "Sync Server",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        stack.Children.Add((new Label
        {
            Text = "Server URL",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText1, classifyPageText: true));
        _txtServerUrl = (new Entry
        {
            Placeholder = "https://yourdomain.com/bannister/sync.php",
            FontSize = 14
        }).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText).ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        _txtServerUrl.Unfocused += (s, e) => SaveServerUrl();
        stack.Children.Add(_txtServerUrl);

        stack.Children.Add((new Label
        {
            Text = "Username",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText1, classifyPageText: true));
        _txtUsername = (new Entry
        {
            Placeholder = "sync username",
            FontSize = 14
        }).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText).ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        stack.Children.Add(_txtUsername);

        stack.Children.Add((new Label
        {
            Text = "Password (stored as a hash)",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText1, classifyPageText: true));
        _txtPassword = (new Entry
        {
            Placeholder = "sync password",
            IsPassword = true,
            FontSize = 14
        }).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText).ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        stack.Children.Add(_txtPassword);

        stack.Children.Add((new Label
        {
            Text = "First time? Tap Register. Already have an account? Tap Save Credentials.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));

        var buttonRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 10
        };

        _btnRegister = (new Button
        {
            Text = "Register New Account",
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnRegister.Clicked += OnRegisterClicked;
        buttonRow.Add(_btnRegister, 0, 0);

        _btnSaveCreds = (new Button
        {
            Text = "💾 Save Credentials",
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnSaveCreds.Text = "Save Credentials";
        _btnSaveCreds.Clicked += OnSaveCredentialsClicked;
        buttonRow.Add(_btnSaveCreds, 1, 0);

        stack.Children.Add(buttonRow);

        frame.Content = stack;
        return frame;
    }

    private Frame BuildSyncFrame()
    {
        var frame = NewSectionFrame();
        var stack = new VerticalStackLayout { Spacing = 12 };

        var headingRow = new HorizontalStackLayout
        {
            Spacing = 10,
            VerticalOptions = LayoutOptions.Center
        };

        headingRow.Children.Add((new Label
        {
            Text = "Sync Now",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        _lblSyncCounter = (new Label
        {
            Text = "Sync #0",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            Padding = new Thickness(10, 4),
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1, classifyPageText: true).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo);
        headingRow.Children.Add(_lblSyncCounter);

        _lblLastOperation = (new Label
        {
            Text = "",
            FontSize = 12,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        headingRow.Children.Add(_lblLastOperation);
        stack.Children.Add(headingRow);

        _lblLastSync = (new Label
        {
            Text = "Last sync: never",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true);
        stack.Children.Add(_lblLastSync);

        _btnUpload = (new Button
        {
            Text = "⬆️ Upload to Server  (master only)",
            CornerRadius = 8,
            HeightRequest = 48
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnUpload.Clicked += OnUploadClicked;
        stack.Children.Add(_btnUpload);

        _btnDownload = (new Button
        {
            Text = "⬇️ Download from Server",
            CornerRadius = 8,
            HeightRequest = 48
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnDownload.Clicked += OnDownloadClicked;
        stack.Children.Add(_btnDownload);

        _btnRevert = (new Button
        {
            Text = "↩ Revert to Backup",
            CornerRadius = 8,
            HeightRequest = 48,
            IsEnabled = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnRevert.Clicked += OnRevertClicked;
        stack.Children.Add(_btnRevert);

        _btnApplyQueuedOps = (new Button
        {
            Text = "Apply Queued Operations from Secondaries",
            CornerRadius = 8,
            HeightRequest = 48,
            IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnApplyQueuedOps.Clicked += OnApplyQueuedOperationsClicked;
        stack.Children.Add(_btnApplyQueuedOps);

        var queueAuditButton = (new Button
        {
            Text = "Queue Audit",
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        queueAuditButton.Clicked += async (_, _) =>
            await Navigation.PushAsync(new QueueAuditPage(
                _auth,
                _ideas,
                _sync,
                _db));
        stack.Children.Add(queueAuditButton);

        var sharedBtn = (new Button
        {
            Text = " Shared Activities",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 40,
            HorizontalOptions = LayoutOptions.Fill,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        sharedBtn.Clicked += async (_, _) =>
            await Navigation.PushAsync(new SharedActivitiesPage(
                _sharedActivityService,
                _activities,
                _games,
                _auth,
                _sync,
                _expService,
                _db,
                _streakService));
        stack.Children.Add(sharedBtn);

        _lblQueueReminder = (new Label
        {
            Text = "",
            FontSize = 13,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.FillAndExpand
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true);

        _btnResetQueueReminder = (new Button
        {
            Text = "Reset",
            CornerRadius = 8,
            HeightRequest = 38,
            Padding = new Thickness(14, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _btnResetQueueReminder.Clicked += OnResetQueueReminderClicked;

        _queueReminderRow = new HorizontalStackLayout
        {
            Spacing = 10,
            IsVisible = false,
            Children = { _lblQueueReminder, _btnResetQueueReminder }
        };
        stack.Children.Add(_queueReminderRow);

        _busyIndicator = (new ActivityIndicator
        {
            IsVisible = false,
            IsRunning = false,
            VerticalOptions = LayoutOptions.Center,
            WidthRequest = 24,
            HeightRequest = 24
        }).ThemeColor(ActivityIndicator.ColorProperty, ThemeKey.HighlightIndigoText);

        _lblStatus = (new Label
        {
            Text = "",
            FontSize = 13,
            LineBreakMode = LineBreakMode.WordWrap,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true);
        stack.Children.Add(new HorizontalStackLayout
        {
            Spacing = 8,
            Children = { _busyIndicator, _lblStatus }
        });

        frame.Content = stack;
        return frame;
    }

    private Frame NewSectionFrame() => (new Frame
    {
        Padding = 20,
        CornerRadius = 12,
        HasShadow = true,
        BorderColor = Colors.Transparent
    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

    // ===== Behaviour =====

    private async Task LoadSettingsAsync()
    {
        _loadingSettings = true;

        if (_deviceMode.CurrentMode == DeviceModeService.Mode.Master)
            _rbMaster.IsChecked = true;
        else
            _rbSecondary.IsChecked = true;

        _txtServerUrl.Text = _deviceMode.ServerUrl;
        var (user, passwordHash) = await _deviceMode.GetSyncCredentialsAsync();
        _txtUsername.Text =
            !string.IsNullOrWhiteSpace(user) && !string.IsNullOrWhiteSpace(passwordHash)
                ? user
                : "";
        // Don't restore the password — it's only a hash on disk. Leave the field blank.
        _txtPassword.Text = "";

        UpdateLastSyncLabel();
        UpdateButtonsForMode();
        UpdateQueueReminderSnoozeRow();

        _loadingSettings = false;
    }

    private void UpdateLastSyncLabel()
    {
        var last = _deviceMode.LastSyncUtc;
        _lblLastSync.Text = last.HasValue
            ? $"Last sync: {last.Value.ToLocalTime():MMM d, yyyy HH:mm}"
            : "Last sync: never";
        UpdateLastOperationLabel();
    }

    private void UpdateLastOperationLabel()
    {
        if (_lblLastOperation == null) return;
        var upload = _deviceMode.LastUploadUtc;
        var download = _deviceMode.LastDownloadUtc;
        if (upload == null && download == null)
        {
            _lblLastOperation.Text = "";
            return;
        }
        if (upload.HasValue && (!download.HasValue || upload > download))
            _lblLastOperation.Text = $"Uploaded at: {upload.Value.ToLocalTime():MMM d, yyyy HH:mm}";
        else
            _lblLastOperation.Text = $"Downloaded at: {download.Value.ToLocalTime():MMM d, yyyy HH:mm}";
    }

    private async Task RefreshSyncCounterLabelAsync()
    {
        if (_lblSyncCounter == null) return;

        var username = await GetSyncUsernameAsync();
        var counter = await _syncCounter.GetCounterAsync(username);
        _lblSyncCounter.Text = $"Sync #{counter}";
    }

    private async Task<string> GetSyncUsernameAsync()
    {
        var username = _txtUsername?.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(username))
            return username;

        var (storedUsername, _) = await _deviceMode.GetSyncCredentialsAsync();
        return storedUsername ?? "";
    }

    private void UpdateButtonsForMode()
    {
        bool isMaster = _deviceMode.CurrentMode == DeviceModeService.Mode.Master;
        _btnUpload.IsEnabled = isMaster && !_isBusy;
        _btnUpload.Opacity = isMaster && !_isBusy ? 1.0 : 0.5;
        _btnApplyQueuedOps.IsVisible = isMaster;
        _btnApplyQueuedOps.IsEnabled = isMaster && !_isBusy;
        _btnApplyQueuedOps.Opacity = isMaster && !_isBusy ? 1.0 : 0.5;
    }

    private void UpdateQueueReminderSnoozeRow()
    {
        bool isMaster = !_db.IsReadOnly;
        if (!isMaster || !Preferences.Default.ContainsKey(QueuePromptSnoozedUntilKey))
        {
            _queueReminderRow.IsVisible = false;
            return;
        }

        var raw = Preferences.Default.Get(QueuePromptSnoozedUntilKey, "");
        if (!DateTime.TryParseExact(
                raw,
                "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var snoozeDate) ||
            snoozeDate <= DateTime.Today)
        {
            _queueReminderRow.IsVisible = false;
            return;
        }

        _lblQueueReminder.Text = $"Queue reminder snoozed until {snoozeDate:MMM d, yyyy}.";
        _queueReminderRow.IsVisible = true;
    }

    private void SetBusy(bool isBusy, string statusText = "")
    {
        _isBusy = isBusy;

        _rbMaster.IsEnabled = !isBusy;
        _rbSecondary.IsEnabled = !isBusy;
        _txtServerUrl.IsEnabled = !isBusy;
        _txtUsername.IsEnabled = !isBusy;
        _txtPassword.IsEnabled = !isBusy;

        _btnRegister.IsEnabled = !isBusy;
        _btnSaveCreds.IsEnabled = !isBusy;
        _btnDownload.IsEnabled = !isBusy;
        _btnRevert.IsEnabled = !isBusy &&
            File.Exists(GetBackupPath());
        _btnResetQueueReminder.IsEnabled = !isBusy;

        _busyIndicator.IsVisible = isBusy;
        _busyIndicator.IsRunning = isBusy;

        if (!string.IsNullOrWhiteSpace(statusText))
        {
            _lblStatus.Text = statusText;
            _lblStatus.ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1, classifyPageText: true);
        }

        UpdateButtonsForMode();
    }

    private async void OnModeChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (_isBusy) return;
        if (_loadingSettings || _isBusy) return;
        if (!e.Value) return; // only react to the newly-checked button

        var newMode = _rbMaster.IsChecked
            ? DeviceModeService.Mode.Master
            : DeviceModeService.Mode.Secondary;

        if (_deviceMode.CurrentMode == newMode) return;

        bool confirm = await DisplayAlert(
            "Switch Device Mode?",
            newMode == DeviceModeService.Mode.Secondary
                ? "Switch this device to READ-ONLY mode?\n\n" +
                  "All edits will be blocked until you switch back. The current database will be " +
                  "reopened in read-only mode. You will not lose any data."
                : "Switch this device to MASTER mode?\n\n" +
                  "Make sure no other device is currently the master, otherwise their changes will " +
                  "be overwritten on the next sync.",
            "Switch",
            "Cancel");

        if (!confirm)
        {
            // Revert the radio without re-firing the handler
            _loadingSettings = true;
            if (_deviceMode.CurrentMode == DeviceModeService.Mode.Master)
                _rbMaster.IsChecked = true;
            else
                _rbSecondary.IsChecked = true;
            _loadingSettings = false;
            return;
        }

        _deviceMode.SetMode(newMode);

        // Reinitialize the DB connection so it opens with the right flags.
        try
        {
            await _db.ReinitializeAsync();
            UpdateButtonsForMode();
            UpdateQueueReminderSnoozeRow();
            await DisplayAlert("Mode Switched",
                newMode == DeviceModeService.Mode.Secondary
                    ? "This device is now in READ-ONLY mode."
                    : "This device is now in MASTER mode.",
                "OK");
        }
        catch (Exception ex)
        {
            // Likely: switching to Secondary on a device that has no .db file yet.
            await DisplayAlert("Note", ex.Message + "\n\nDownload the latest database to begin.", "OK");
        }
    }

    private void SaveServerUrl()
    {
        if (_loadingSettings) return;
        _deviceMode.ServerUrl = _txtServerUrl.Text?.Trim() ?? "";
    }

    private async void OnSaveCredentialsClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_txtUsername.Text) ||
            string.IsNullOrWhiteSpace(_txtPassword.Text))
        {
            await DisplayAlert("Missing", "Enter both a username and password.", "OK");
            return;
        }

        SetBusy(true, "Saving credentials...");
        try
        {
            _deviceMode.ServerUrl = _txtServerUrl.Text?.Trim() ?? "";
            await _deviceMode.SetSyncCredentialsAsync(_txtUsername.Text.Trim(), _txtPassword.Text);
            _txtPassword.Text = "";

            await DisplayAlert("Saved",
                "Credentials saved. The password is hashed and stored in SecureStorage. " +
                "It is not sent in plaintext over the network when using HTTPS.",
                "OK");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnRegisterClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_txtUsername.Text) ||
            string.IsNullOrWhiteSpace(_txtPassword.Text))
        {
            await DisplayAlert("Missing", "Enter both a username and password.", "OK");
            return;
        }

        var username = _txtUsername.Text.Trim().ToLowerInvariant();
        bool confirm = await DisplayAlert(
            "Register New Account?",
            $"Register new account '{username}' on the server? You'll use these credentials to sync between devices.",
            "Register",
            "Cancel");

        if (!confirm) return;
        SetBusy(true, "Registering...");
        try
        {
            _deviceMode.ServerUrl = _txtServerUrl.Text?.Trim() ?? "";
            var result = await _sync.RegisterAsync(username, _txtPassword.Text);

            if (result.Success)
            {
                _txtPassword.Text = "";
                _lblStatus.Text = result.Message;
                _lblStatus.ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1, classifyPageText: true);
                await DisplayAlert("Registered", result.Message, "OK");
                return;
            }

            _lblStatus.Text = result.Message;
            _lblStatus.ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true);
            await DisplayAlert("Registration Failed", result.Message, "OK");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnUploadClicked(object? sender, EventArgs e)
    {
        SetBusy(true, "Uploading...");
        try
        {
        _lblStatus.Text = "Uploading…";
        _lblStatus.ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1, classifyPageText: true);
        // Increment before upload so the new counter value is included in the uploaded DB
        var counter = await _syncCounter.IncrementAsync(await GetSyncUsernameAsync());
        _lblSyncCounter.Text = $"Sync #{counter}";
        var result = await _sync.UploadAsync();
        _lblStatus.Text = result.Message;
        _lblStatus.ThemeColor(Label.TextColorProperty, result.Success ? ThemeKey.SuccessText : ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true);
        if (result.Success)
        {
            // Counter was already incremented before upload — just refresh display
            await RefreshSyncCounterLabelAsync();
        }
        else
        {
            // Roll back the counter increment since upload failed
            await _syncCounter.DecrementAsync(await GetSyncUsernameAsync());
            await RefreshSyncCounterLabelAsync();
        }
        UpdateLastSyncLabel();
        if (result.Success)
        {
            _deviceMode.LastUploadUtc = DateTime.UtcNow;
            UpdateLastOperationLabel();
        }
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnDownloadClicked(object? sender, EventArgs e)
    {
        bool confirm = await DisplayAlert(
            "Download Database?",
            "This will REPLACE the current database on this device with the latest copy from " +
            "the server. Local changes that haven't been uploaded will be lost.\n\nContinue?",
            "Download",
            "Cancel");
        if (!confirm) return;

        SetBusy(true, "Downloading...");
        try
        {
            // Check if BannisterTools is running and holding the database
            var toolsProc = System.Diagnostics.Process.GetProcessesByName("BannisterTools")
                .FirstOrDefault();
            bool shouldReLaunchTools = false;
            string? toolsExePath = null;

            if (toolsProc != null)
            {
                bool closeTools = await DisplayAlert(
                    "BannisterTools is Running",
                    "BannisterTools has the database open and must be closed before downloading. " +
                    "Close BannisterTools now and continue with the download?",
                    "Close & Download", "Cancel");
                if (!closeTools) { SetBusy(false); return; }

                try { toolsExePath = toolsProc.MainModule?.FileName; } catch { }
                shouldReLaunchTools = toolsExePath != null;
            }

            string backupPath = GetBackupPath();
            try
            {
                File.Copy(
                    DatabaseService.DatabasePath,
                    backupPath,
                    overwrite: true);
            }
            catch (Exception backupEx)
            {
                await DisplayAlert(
                    "Backup Warning",
                    $"Could not create a backup before downloading: {backupEx.Message}\n\nThe download will continue.",
                    "Continue");
            }

            var result = await _sync.DownloadAsync(
                beforeReplace: () =>
                {
                    if (toolsProc != null && !toolsProc.HasExited)
                    {
                        try { toolsProc.Kill(); toolsProc.WaitForExit(3000); } catch { }
                    }

                    return Task.CompletedTask;
                },
                afterReplace: () =>
                {
                    if (shouldReLaunchTools && toolsExePath != null)
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(
                                new System.Diagnostics.ProcessStartInfo
                                {
                                    FileName = toolsExePath,
                                    UseShellExecute = true
                                });
                        }
                        catch { /* best-effort relaunch */ }
                    }

                    return Task.CompletedTask;
                });
            _lblStatus.Text = result.Message;
            _lblStatus.ThemeColor(Label.TextColorProperty, result.Success ? ThemeKey.SuccessText : ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true);
            UpdateLastSyncLabel();

            if (result.Success)
            {
                var sessionUsername = await SecureStorage.GetAsync("session_user");
                var sessionPassword = await SecureStorage.GetAsync("session_password");

                bool reauthenticated = false;
                if (!string.IsNullOrEmpty(sessionUsername) &&
                    !string.IsNullOrEmpty(sessionPassword))
                {
                    reauthenticated = await _auth.LoginAsync(sessionUsername, sessionPassword);
                    if (!reauthenticated)
                    {
                        SecureStorage.Remove("session_user");
                        SecureStorage.Remove("session_password");
                    }
                }

                if (!reauthenticated)
                {
                    await Shell.Current.GoToAsync("//login");
                    return;
                }

                // Re-authentication succeeded; remain on the current sync settings page.
                _deviceMode.LastDownloadUtc = DateTime.UtcNow;
                UpdateLastOperationLabel();
                var counter = await _syncCounter.IncrementAsync(await GetSyncUsernameAsync());
                _lblSyncCounter.Text = $"Sync #{counter}";
                await DisplayAlert("Downloaded",
                    "Database installed. You may need to restart the app or navigate away and back " +
                    "for all pages to reflect the new data.",
                    "OK");
            }

            RefreshRevertButtonState();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string GetBackupPath()
        => Path.Combine(
            FileSystem.AppDataDirectory,
            "bannister_backup.db");

    private void RefreshRevertButtonState()
    {
        if (_btnRevert == null) return;
        _btnRevert.IsEnabled = File.Exists(GetBackupPath());
    }

    private async void OnRevertClicked(object? sender, EventArgs e)
    {
        string backupPath = GetBackupPath();
        if (!File.Exists(backupPath))
        {
            RefreshRevertButtonState();
            return;
        }

        bool confirm = await DisplayAlert(
            "Revert to Backup",
            "Revert to backup? This will replace the current database with the pre-download backup.",
            "Revert",
            "Cancel");
        if (!confirm) return;

        SetBusy(true, "Reverting...");
        try
        {
            await _db.ReplaceDatabaseFromAsync(backupPath);
            await DisplayAlert(
                "Reverted",
                "Reverted to backup.",
                "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Revert Error", ex.Message, "OK");
        }
        finally
        {
            SetBusy(false);
            RefreshRevertButtonState();
        }
    }

    private async void OnApplyQueuedOperationsClicked(object? sender, EventArgs e)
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

    private async void OnResetQueueReminderClicked(object? sender, EventArgs e)
    {
        bool reset = await DisplayAlert(
            "Reset Queue Reminder?",
            "Reset queue reminder so you'll be prompted again on next app launch?",
            "Yes",
            "No");

        if (!reset) return;

        Preferences.Default.Remove(QueuePromptSnoozedUntilKey);
        UpdateQueueReminderSnoozeRow();
    }

    private async void OnDownloadClickedLegacy(object? sender, EventArgs e)
    {
        bool confirm = await DisplayAlert(
            "Download Database?",
            "This will REPLACE the current database on this device with the latest copy from " +
            "the server. Local changes that haven't been uploaded will be lost.\n\nContinue?",
            "Download",
            "Cancel");
        if (!confirm) return;

        _lblStatus.Text = "Downloading…";
        _lblStatus.ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1, classifyPageText: true);
        var result = await _sync.DownloadAsync();
        _lblStatus.Text = result.Message;
        _lblStatus.ThemeColor(Label.TextColorProperty, result.Success ? ThemeKey.SuccessText : ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true);
        UpdateLastSyncLabel();

        if (result.Success)
        {
            await DisplayAlert("Downloaded",
                "Database installed. You may need to restart the app or navigate away and back " +
                "for all pages to reflect the new data.",
                "OK");
        }
    }
}
