using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

/// <summary>
/// Page for handling broken streak decisions - one activity at a time
/// </summary>
public class StreakBrokenPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly ActivityService _activities;
    private readonly ExpService _exp;
    private readonly StreakService _streaks;
    private readonly string _gameId;
    private readonly string _gameName;
    
    private List<(Activity activity, int brokenStreak, int penalty)> _brokenStreaks;
    private int _currentIndex = 0;
    
    // Track results
    private int _totalPenalty = 0;
    private List<string> _penaltyDetails = new();
    private List<(Activity activity, int fromLevel, int toLevel, int expLost)> _levelDowns = new();
    
    // UI elements
    private Label _progressLabel;
    private Label _gameNameLabel;
    private VerticalStackLayout _activityVisualContainer = new();
    private Label _streakInfoLabel;
    private Label _missedDateLabel;
    private Label _penaltyLabel;
    private Button _acceptButton;
    private Button _dayDidntCountButton;
    private Button _dayDidntCountWeeklyButton;
    private Button _forgotButton;
    private Frame _levelDownWarning;
    private Label _levelDownLabel;
    
    // Loading state
    private bool _isProcessing = false;
    
    // Result
    private TaskCompletionSource<bool> _tcs = new();

    public StreakBrokenPage(
        AuthService auth, 
        ActivityService activities, 
        ExpService exp,
        StreakService streaks,
        string gameId,
        string gameName,
        List<(Activity activity, int brokenStreak, int penalty)> brokenStreaks)
    {
        _auth = auth;
        _activities = activities;
        _exp = exp;
        _streaks = streaks;
        _gameId = gameId;
        _gameName = gameName;
        _brokenStreaks = brokenStreaks;
        
        Title = "Streak Broken";

        
        BuildUI();
        ShowCurrentStreak();
    }

    public Task<bool> GetResultAsync() => _tcs.Task;

    private bool _initialTapGuardStarted;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_initialTapGuardStarted) return;
        _initialTapGuardStarted = true;
        SetButtonsEnabled(false);
        await Task.Delay(600);
        SetButtonsEnabled(true);
    }

    public int TotalPenalty => _totalPenalty;
    public List<string> PenaltyDetails => _penaltyDetails;
    public List<(Activity activity, int fromLevel, int toLevel, int expLost)> LevelDowns => _levelDowns;

    private void BuildUI()
    {
        var mainStack = new VerticalStackLayout
        {
            Padding = 24,
            Spacing = 20
        };

        // Progress indicator
        _progressLabel = (new Label
        {
            Text = "1 of 1",
            FontSize = 14,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true);
        mainStack.Children.Add(_progressLabel);

        // Warning header
        var headerFrame = (new Frame
        {
            Padding = 20,
            CornerRadius = 12,
            HasShadow = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.ErrorButtonBackground);

        var headerStack = new VerticalStackLayout { Spacing = 8 };
        
        headerStack.Children.Add((new Label
        {
            Text = "⚠️ Streak Broken",
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true));

        headerStack.Children.Add((new Label
        {
            Text = "Your streak was broken. Choose how to handle it.",
            FontSize = 14,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true));

        headerFrame.Content = headerStack;
        mainStack.Children.Add(headerFrame);

        // Activity info card
        var activityFrame = (new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var activityStack = new VerticalStackLayout { Spacing = 12 };

        _gameNameLabel = (new Label
        {
            Text = _gameName,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true);
        activityStack.Children.Add(_gameNameLabel);

        _activityVisualContainer = new VerticalStackLayout { Spacing = 4 };
        activityStack.Children.Add(_activityVisualContainer);

        _streakInfoLabel = (new Label
        {
            Text = "🔥 7 day streak was broken",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningButtonBackground, ThemeKey.PageText1, classifyPageText: true);
        activityStack.Children.Add(_streakInfoLabel);

        _missedDateLabel = (new Label
        {
            Text = "Missed: March 14, 2026",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true);
        activityStack.Children.Add(_missedDateLabel);

        _penaltyLabel = (new Label
        {
            Text = "Penalty: -14 EXP",
            FontSize = 14
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorButtonBackground, ThemeKey.PageText1, classifyPageText: true);
        activityStack.Children.Add(_penaltyLabel);

        activityFrame.Content = activityStack;
        mainStack.Children.Add(activityFrame);

        // Level down warning (hidden by default)
        _levelDownWarning = (new Frame
        {
            Padding = 12,
            CornerRadius = 8,
            HasShadow = false,
            IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.WarningText);

        _levelDownLabel = (new Label
        {
            Text = "⚠️ Accepting will also LEVEL DOWN to level X",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText1, classifyPageText: true);
        _levelDownWarning.Content = _levelDownLabel;
        mainStack.Children.Add(_levelDownWarning);

        // Options
        var optionsLabel = (new Label
        {
            Text = "Choose an option:",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 10, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true);
        mainStack.Children.Add(optionsLabel);

        // Accept Penalty button
        _acceptButton = (new Button
        {
            Text = "✅ Accept Penalty",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 50
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _acceptButton.Clicked += OnAcceptPenaltyClicked;
        mainStack.Children.Add(_acceptButton);

        // Day before yesterday didn't count button
        _dayDidntCountButton = (new Button
        {
            Text = "📅 That Day Didn't Count",
            FontSize = 16,
            CornerRadius = 8,
            HeightRequest = 50
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _dayDidntCountButton.Clicked += OnDayDidntCountClicked;
        mainStack.Children.Add(_dayDidntCountButton);

        // Add explanation
        mainStack.Children.Add((new Label
        {
            Text = "Use if the missed day was an exception (sick, travel, etc.)",
            FontSize = 11,
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, -12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));

        // Day didn't count + change to weekly button
        _dayDidntCountWeeklyButton = (new Button
        {
            Text = "📅 Didn't Count + Change to Weekly",
            FontSize = 16,
            CornerRadius = 8,
            HeightRequest = 50
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightTealText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _dayDidntCountWeeklyButton.Clicked += OnDayDidntCountWeeklyClicked;
        mainStack.Children.Add(_dayDidntCountWeeklyButton);

        // Add explanation
        mainStack.Children.Add((new Label
        {
            Text = "Restore streak + set this activity to only display once a week",
            FontSize = 11,
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, -12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));

        // Forgot to click button
        _forgotButton = (new Button
        {
            Text = "🔄 Forgot to Log That Day",
            FontSize = 16,
            CornerRadius = 8,
            HeightRequest = 50
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _forgotButton.Clicked += OnForgotToClickClicked;
        mainStack.Children.Add(_forgotButton);

        // Add explanation
        mainStack.Children.Add((new Label
        {
            Text = "Use if you did the activity but forgot to log it",
            FontSize = 11,
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, -12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));

        var scrollView = new ScrollView { Content = mainStack };
        Content = scrollView;
    }

    private async void ShowCurrentStreak()
    {
        if (_currentIndex >= _brokenStreaks.Count)
        {
            // All done
            _tcs.TrySetResult(true);
            await Navigation.PopModalAsync();
            return;
        }

        var (activity, brokenStreak, penalty) = _brokenStreaks[_currentIndex];

        _progressLabel.Text = $"{_currentIndex + 1} of {_brokenStreaks.Count}";
        _activityVisualContainer.Children.Clear();
        _activityVisualContainer.Children.Add(BuildActivityVisual(activity));
        _streakInfoLabel.Text = $"🔥 {brokenStreak} day streak was broken";
        
        // The missed day is yesterday
        var missedDate = DateTime.Now.AddDays(-1);
        _missedDateLabel.Text = $"Missed: {missedDate:dddd, MMMM d}";
        
        _penaltyLabel.Text = $"Penalty: {penalty} EXP";

        // Check for level down
        if (activity.HasLevelCap && activity.LevelDownOnStreakBreak)
        {
            var (currentLevel, _, _) = await _exp.GetProgressAsync(_auth.CurrentUsername, _gameId);
            if (currentLevel > activity.LevelCapAt)
            {
                _levelDownWarning.IsVisible = true;
                _levelDownLabel.Text = $"⚠️ Accepting will also LEVEL DOWN to level {activity.LevelCapAt}";
                _acceptButton.Text = $"✅ Accept Penalty + Level Down";
                _acceptButton.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground);
            }
            else
            {
                _levelDownWarning.IsVisible = false;
                _acceptButton.Text = "✅ Accept Penalty";
                _acceptButton.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground);
            }
        }
        else
        {
            _levelDownWarning.IsVisible = false;
            _acceptButton.Text = "✅ Accept Penalty";
            _acceptButton.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground);
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        _isProcessing = !enabled;
        _acceptButton.IsEnabled = enabled;
        _dayDidntCountButton.IsEnabled = enabled;
        _dayDidntCountWeeklyButton.IsEnabled = enabled;
        _forgotButton.IsEnabled = enabled;
        
        // Visual feedback - dim buttons when disabled
        _acceptButton.Opacity = enabled ? 1.0 : 0.6;
        _dayDidntCountButton.Opacity = enabled ? 1.0 : 0.6;
        _dayDidntCountWeeklyButton.Opacity = enabled ? 1.0 : 0.6;
        _forgotButton.Opacity = enabled ? 1.0 : 0.6;
    }

    private View BuildActivityVisual(Activity activity)
    {
        if (activity.IsImageOnly)
            return ActivityNameView.Create(this, activity, fontSize: 26,
                imageSize: 96, rowHeight: 112, maximumWidth: 600);

        var visual = DailyDeadlineViewHelper.BuildActivityVisual(activity, preferImage: true);
        View thumbnail = visual is Image ? visual :
            (new Label { Text = "🖼", FontSize = 44,
                VerticalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        thumbnail.WidthRequest = 96;
        thumbnail.HeightRequest = 96;
        var row = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) },
            ColumnSpacing = 12,
            MinimumHeightRequest = 108
        };
        row.Add(thumbnail, 0, 0);
        row.Add(ActivityNameView.Create(this, activity, fontSize: 26), 1, 0);
        return row;
    }

    private async void OnAcceptPenaltyClicked(object sender, EventArgs e)
    {
        if (_isProcessing) return;
        SetButtonsEnabled(false);
        
        try
        {
            var (activity, brokenStreak, penalty) = _brokenStreaks[_currentIndex];

            // Apply penalty
            if (penalty < 0)
            {
                await ExpAwarder.Current.ApplyAdjustmentAsync(_auth.CurrentUsername, _gameId, $"{activity.Name} (Streak Broken)", penalty, activity.Id);
                _totalPenalty += penalty;
                _penaltyDetails.Add($"{ActivityNameView.Text(activity)}: {brokenStreak} day streak → {penalty} EXP");
            }

            // Check for level down
            if (activity.HasLevelCap && activity.LevelDownOnStreakBreak)
            {
                var levelDownResult = await ExpAwarder.Current.ApplyStreakBreakLevelDownAsync(
                    _auth.CurrentUsername, 
                    _gameId, 
                    activity);

                if (levelDownResult.leveledDown)
                {
                    _levelDowns.Add((activity, levelDownResult.fromLevel, levelDownResult.toLevel, levelDownResult.expLost));
                }
            }

            MoveToNext();
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    private async void OnDayDidntCountClicked(object sender, EventArgs e)
    {
        if (_isProcessing) return;
        SetButtonsEnabled(false);
        
        try
        {
            var (activity, brokenStreak, _) = _brokenStreaks[_currentIndex];

            // Restore the DisplayDayStreak - the missed day was yesterday but it was an exception
            // Set LastDisplayDayUsed to yesterday so today continues the streak
            activity.DisplayDayStreak = brokenStreak;
            activity.LastDisplayDayUsed = DateTime.Now.AddDays(-1);
            
            // Also restore HabitStreak if it exists (to prevent reset on next use)
            // We don't know the original value, but keeping current value prevents unwanted reset
            // The HabitStreak only resets when RecordHabitCompletionAsync detects a gap,
            // so we update LastHabitDate to yesterday to prevent that
            if (activity.HabitType != "None" && activity.LastHabitDate.HasValue)
            {
                activity.LastHabitDate = DateTime.Now.AddDays(-1);
            }
            
            await _activities.UpdateActivityAsync(activity);

            // Also restore any broken StreakAttempt for this activity
            await RestoreStreakAttemptIfBroken(activity);

            string missedDate = DateTime.Now.AddDays(-1).ToString("MMM dd");
            await ShowActivityNoticeAsync(activity, "Streak Restored",
                $"The {brokenStreak}-day streak has been restored.\n\nReason: {missedDate} excluded");

            MoveToNext();
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    private async void OnForgotToClickClicked(object sender, EventArgs e)
    {
        if (_isProcessing) return;
        SetButtonsEnabled(false);
        
        try
        {
            var (activity, brokenStreak, _) = _brokenStreaks[_currentIndex];

            // Restore the DisplayDayStreak - user did the activity yesterday but forgot to log
            // Set LastDisplayDayUsed to yesterday so today continues the streak
            activity.DisplayDayStreak = brokenStreak;
            activity.LastDisplayDayUsed = DateTime.Now.AddDays(-1);
            
            // Also restore HabitStreak - update LastHabitDate to yesterday to prevent reset
            if (activity.HabitType != "None")
            {
                activity.LastHabitDate = DateTime.Now.AddDays(-1);
                // Increment HabitStreak since they claim they did it yesterday
                activity.HabitStreak++;
            }
            
            await _activities.UpdateActivityAsync(activity);
            
            // Also restore any broken StreakAttempt for this activity
            await RestoreStreakAttemptIfBroken(activity);
            
            // Award the EXP for the missed day (since they claim they did it)
            int expAmount = activity.ExpGain;
            string missedDate = DateTime.Now.AddDays(-1).ToString("MMM dd");
            
            if (expAmount > 0)
            {
                await ExpAwarder.Current.ApplyAdjustmentAsync(
                    _auth.CurrentUsername, 
                    _gameId, 
                    $"{activity.Name} (Retroactive {missedDate})", 
                    expAmount, 
                    activity.Id);
                    
                await ShowActivityNoticeAsync(activity, "Streak Restored + EXP Awarded",
                    $"The {brokenStreak}-day streak has been restored.\n\n+{expAmount} EXP awarded for {missedDate}");
            }
            else
            {
                await ShowActivityNoticeAsync(activity, "Streak Restored",
                    $"The {brokenStreak}-day streak has been restored.\n\nReason: Retroactive log for {missedDate}");
            }

            MoveToNext();
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    private async void OnDayDidntCountWeeklyClicked(object sender, EventArgs e)
    {
        if (_isProcessing) return;
        SetButtonsEnabled(false);

        try
        {
            var (activity, brokenStreak, _) = _brokenStreaks[_currentIndex];

            // Ask which day of the week
            string[] days = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };
            string[] dayAbbrevs = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
            
            string? picked = await TextFlagPrompt.ChooseAsync(this,
                "Display on which day?", days, ActivityNameView.Create(this, activity));

            if (string.IsNullOrEmpty(picked) || picked == "Cancel")
            {
                SetButtonsEnabled(true);
                return;
            }

            int dayIndex = Array.IndexOf(days, picked);
            string dayAbbrev = dayAbbrevs[dayIndex];

            // 1. Restore the streak (same as "Day Didn't Count")
            activity.DisplayDayStreak = brokenStreak;
            activity.LastDisplayDayUsed = DateTime.Now.AddDays(-1);
            
            if (activity.HabitType != "None" && activity.LastHabitDate.HasValue)
            {
                activity.LastHabitDate = DateTime.Now.AddDays(-1);
            }

            // 2. Change display days to only the selected day
            activity.DisplayDaysOfWeek = dayAbbrev;
            activity.DisplayDayOfMonth = 0; // Clear any day-of-month setting

            await _activities.UpdateActivityAsync(activity);

            // 3. Restore any broken StreakAttempt
            await RestoreStreakAttemptIfBroken(activity);

            string missedDate = DateTime.Now.AddDays(-1).ToString("MMM dd");
            await ShowActivityNoticeAsync(activity, "Streak Restored + Changed to Weekly",
                $"The {brokenStreak}-day streak was restored.\n\nNow displays only on {picked}s.");

            MoveToNext();
        }
        finally
        {
            SetButtonsEnabled(true);
        }
    }

    /// <summary>
    /// Check if there's a recently broken StreakAttempt for this activity and reactivate it.
    /// This handles the case where StreakService.CheckAndBreakExpiredStreaksAsync already broke the streak.
    /// </summary>
    private async Task RestoreStreakAttemptIfBroken(Activity activity)
    {
        if (!activity.IsStreakTracked) return;
        
        var attempts = await _streaks.GetStreakAttemptsAsync(_auth.CurrentUsername, _gameId, activity.Id);
        
        // Check if there's an active streak - if so, nothing to restore
        var activeStreak = attempts.FirstOrDefault(a => a.IsActive);
        if (activeStreak != null) return;
        
        // Find the most recent ended streak (should be the one that just broke)
        var recentBroken = attempts
            .Where(a => !a.IsActive && a.EndedAt.HasValue)
            .OrderByDescending(a => a.EndedAt)
            .FirstOrDefault();
        
        if (recentBroken != null)
        {
            // Check if it was broken recently (within last 2 days)
            var daysSinceBroken = (DateTime.UtcNow - recentBroken.EndedAt.Value).TotalDays;
            if (daysSinceBroken <= 2)
            {
                // Reactivate this streak
                await _streaks.ReactivateStreakAsync(recentBroken.Id);
                System.Diagnostics.Debug.WriteLine($"[STREAK BROKEN PAGE] Reactivated streak attempt #{recentBroken.AttemptNumber} for {activity.Name}");
            }
        }
    }

    private Task ShowActivityNoticeAsync(Activity activity, string title, string message)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var header = new VerticalStackLayout { Spacing = 5 };
        header.Children.Add((new Label { Text = title, FontSize = 18,
            FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        header.Children.Add(ActivityNameView.Create(this, activity));
        var okay = (new Button { Text = "OK", HorizontalOptions = LayoutOptions.End })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        ViewportPopupHandle? popup = null;
        okay.Clicked += (_, _) => { popup?.Close(); completion.TrySetResult(); };
        popup = ViewportPopup.Show(this,
            (new Label { Text = message, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
            okay, header, 520, 460);
        return completion.Task;
    }

    private void MoveToNext()
    {
        _currentIndex++;
        ShowCurrentStreak();
    }

    protected override bool OnBackButtonPressed()
    {
        // Prevent back button - must make a choice
        return true;
    }
}
