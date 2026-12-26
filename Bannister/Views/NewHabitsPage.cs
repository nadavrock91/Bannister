using Bannister.Models;
using Bannister.Services;
using Microsoft.Maui.Layouts;
using System.Text.RegularExpressions;

namespace Bannister.Views;

[QueryProperty(nameof(Frequency), "frequency")]
public class NewHabitsPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly GameService _games;
    private readonly NewHabitService _newHabits;
    private readonly ActivityService _activities;
    private readonly ExpService _exp;
    private readonly DatabaseService _db;
    private Dictionary<int, Activity> _habitActivities = [];
    private readonly Dictionary<int, string> _unlockingDisplayNames = [];
    private readonly HashSet<int> _blockingUnlockingIds = [];

    private static string ReadableActivityName(Activity activity, string? condition = null)
    {
        string name = activity.Name.Trim();
        if (!Regex.IsMatch(name, @"^[a-z0-9]+(?:_[a-z0-9]+)+$")) return name;
        if (!string.IsNullOrWhiteSpace(condition) && condition.Contains(' '))
            return condition.Trim();
        if (name.StartsWith("daily_deadlines_", StringComparison.OrdinalIgnoreCase))
            name = name["daily_deadlines_".Length..];
        string readable = name.Replace('_', ' ');
        return readable.Length == 0 ? "Activity" :
            char.ToUpperInvariant(readable[0]) + readable[1..];
    }

    private string DisplayName(Activity activity) =>
        _unlockingDisplayNames.TryGetValue(activity.Id, out var name)
            ? name : ReadableActivityName(activity);

    private string HabitDisplayName(NewHabit habit) =>
        _habitActivities.TryGetValue(habit.PositiveActivityId, out var activity)
            ? activity.IsImageOnly ? ActivityNameView.Text(activity) : DisplayName(activity)
            : "Unavailable activity";

    private View HabitNameView(NewHabit habit) =>
        _habitActivities.TryGetValue(habit.PositiveActivityId, out var activity)
            ? ActivityNameView.Create(this, activity, fontSize: 17, imageSize: 48,
                rowHeight: 52, wrapName: true, compactImageOnly: true,
                displayName: activity.IsImageOnly ? null : DisplayName(activity))
            : (new Label { Text = "Unavailable activity", FontSize = 17,
                FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

    private string _frequency = "Daily";
    public string Frequency
    {
        get => _frequency;
        set
        {
            _frequency = value;
            UpdateForFrequency();
        }
    }

    private Label _lblHeader;
    private Label _lblSubheader;
    private Label _lblAllowance;
    private Label _lblAvailableSlots;
    private Label _lblActiveHeader;
    private Label _lblAllowanceCountdown;
    private VerticalStackLayout _activeHabitsContainer;
    private VerticalStackLayout _topPendingHabitsContainer;
    private VerticalStackLayout _pendingQueueContainer;
    private VerticalStackLayout _unlockingContainer;
    private VerticalStackLayout _finishedUnlockingContainer;
    private int _topPendingCount;
    private VerticalStackLayout _graduatedHabitsContainer;
    private VerticalStackLayout _allowanceChartContainer;
    private Button _btnAddHabit;
    private Button _btnAddPending;
    private Button _btnWeekConcluded;
    private Frame _allowanceFrame;

    public NewHabitsPage(AuthService auth, GameService games, NewHabitService newHabits, 
        ActivityService activities, ExpService exp, DatabaseService db)
    {
        _auth = auth;
        _games = games;
        _newHabits = newHabits;
        _activities = activities;
        _exp = exp;
        _db = db;

        Title = "Daily Habits";
         // Default indigo for Daily

        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        UpdateForFrequency();
        await _newHabits.EnsureCurrentSnapshotAsync(_auth.CurrentUsername, _frequency);
        await LoadHabitsAsync();
    }

    private void UpdateForFrequency()
    {
        // Update colors based on frequency
        string bgColor = _frequency switch
        {
            "Daily" => AppColors.Hex(ThemeKey.SecondaryButtonBackground),   // Indigo
            "Weekly" => AppColors.Hex(ThemeKey.HighlightTealText),  // Teal
            "Monthly" => AppColors.Hex(ThemeKey.HighlightVioletText), // Purple
            _ => AppColors.Hex(ThemeKey.SecondaryButtonBackground)
        };

        string graduationText = _frequency switch
        {
            "Daily" => "Complete every day for 7 days to graduate",
            "Weekly" => "Complete every week for 4 weeks to graduate",
            "Monthly" => "Complete every month for 3 months to graduate",
            _ => "Complete every day for 7 days to graduate"
        };

        string headerEmoji = _frequency switch
        {
            "Daily" => "🌅",
            "Weekly" => "📆",
            "Monthly" => "📅",
            _ => "🌅"
        };


        Title = $"{_frequency} Habits";

        if (_lblHeader != null)
            _lblHeader.Text = $"{headerEmoji} {_frequency} Habits";
        
        if (_lblSubheader != null)
            _lblSubheader.Text = graduationText;

        if (_lblActiveHeader != null)
            _lblActiveHeader.Text = $"🔥 {_frequency} Habits";
    }

    private void BuildUI()
    {
        var scrollView = new ScrollView();
        var mainStack = new VerticalStackLayout
        {
            Padding = 24,
            Spacing = 16
        };

        // Header
        _lblHeader = (new Label
        {
            Text = "🌅 Daily Habits",
            FontSize = 28,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
        mainStack.Children.Add(_lblHeader);

        _lblSubheader = (new Label
        {
            Text = "Complete every day for 7 days to graduate",
            Opacity = 0.9
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
        mainStack.Children.Add(_lblSubheader);

        _allowanceChartContainer = new VerticalStackLayout { Spacing = 8 };
        mainStack.Children.Add((new Frame
        {
            Padding = 14,
            CornerRadius = 12,
            HasShadow = true,
            Content = _allowanceChartContainer
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));

        // Allowance display
        _allowanceFrame = (new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            HasShadow = true,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground);

        var allowanceTap = new TapGestureRecognizer();
        allowanceTap.Tapped += OnAllowanceTapped;
        _allowanceFrame.GestureRecognizers.Add(allowanceTap);

        var allowanceStack = new VerticalStackLayout { Spacing = 8 };

        _lblAllowance = (new Label
        {
            Text = "Allowance: 1",
            FontSize = 24,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
        allowanceStack.Children.Add(_lblAllowance);

        _lblAvailableSlots = (new Label
        {
            Text = "0 slots available",
            FontSize = 14,
            Opacity = 0.9,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
        allowanceStack.Children.Add(_lblAvailableSlots);

        // Countdown to allowance increase
        _lblAllowanceCountdown = (new Label
        {
            Text = "",
            FontSize = 12,
            Opacity = 0.8,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText3);
        allowanceStack.Children.Add(_lblAllowanceCountdown);

        // Week Concluded button (Daily frequency only)
        _btnWeekConcluded = (new Button
        {
            Text = "Week Concluded",
            CornerRadius = 8,
            HeightRequest = 44,
            FontAttributes = FontAttributes.Bold,
            IsVisible = false,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnWeekConcluded.Clicked += OnWeekConcludedClicked;
        allowanceStack.Children.Add(_btnWeekConcluded);

        allowanceStack.Children.Add((new Label
        {
            Text = "tap to edit",
            FontSize = 11,
            Opacity = 0.6,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText3));

        _allowanceFrame.Content = allowanceStack;
        mainStack.Children.Add(_allowanceFrame);

        // Add habit button
        _btnAddHabit = (new Button
        {
            Text = "+ Add New Habit",
            CornerRadius = 8,
            HeightRequest = 50,
            FontAttributes = FontAttributes.Bold,
            IsEnabled = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralDarkButton).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnAddHabit.Clicked += OnAddHabitClicked;
        mainStack.Children.Add(_btnAddHabit);

        // Active habits section
        _lblActiveHeader = (new Label
        {
            Text = "🔥 Daily Habits",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 16, 0, 8)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1);
        mainStack.Children.Add(_lblActiveHeader);

        _activeHabitsContainer = new VerticalStackLayout { Spacing = 8 };
        mainStack.Children.Add(_activeHabitsContainer);

        // Top pending spotlight
        mainStack.Children.Add((new Label
        {
            Text = "⭐ Top Pending",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 16, 0, 8)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));

        _topPendingHabitsContainer = new VerticalStackLayout { Spacing = 8 };
        mainStack.Children.Add(_topPendingHabitsContainer);

        _unlockingContainer = new VerticalStackLayout { Spacing = 8, IsVisible = false };
        mainStack.Children.Add(_unlockingContainer);
        _finishedUnlockingContainer = new VerticalStackLayout { Spacing = 8, IsVisible = false };
        mainStack.Children.Add(_finishedUnlockingContainer);

        // Pending queue section
        var pendingHeader = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            Margin = new Thickness(0, 16, 0, 8)
        };

        pendingHeader.Add((new Label
        {
            Text = "⏳ Pending Queue",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1), 0, 0);

        _btnAddPending = (new Button
        {
            Text = "+ Add to Queue",
            CornerRadius = 8,
            FontSize = 12,
            Padding = new Thickness(12, 6),
            HeightRequest = 36
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _btnAddPending.Clicked += OnAddPendingClicked;
        pendingHeader.Add(_btnAddPending, 1, 0);

        mainStack.Children.Add(pendingHeader);

        _pendingQueueContainer = new VerticalStackLayout { Spacing = 8 };
        mainStack.Children.Add(_pendingQueueContainer);

        // Graduated habits section
        mainStack.Children.Add((new Label
        {
            Text = "🎓 Graduated Habits",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 16, 0, 8)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));

        _graduatedHabitsContainer = new VerticalStackLayout { Spacing = 8 };
        mainStack.Children.Add(_graduatedHabitsContainer);

        // Info section
        var infoFrame = (new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            HasShadow = false,
            Margin = new Thickness(0, 16, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessBackground);

        infoFrame.Content = (new Label
        {
            Text = "📖 How it works:\n\n" +
                   "• You start with 1 allowance slot\n" +
                   "• Add a new habit to track\n" +
                   "• Do it daily - you gain EXP\n" +
                   "• Miss a day - you lose EXP and the habit fails\n" +
                   "• Complete 7 days → habit graduates!\n" +
                   "• Graduate ALL habits → allowance increases\n" +
                   "• Fail = -1 allowance slot (min 1)\n\n" +
                   "💡 Use Pending to queue habits for later!",
            FontSize = 13,
            LineHeight = 1.4
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1);
        mainStack.Children.Add(infoFrame);

        scrollView.Content = mainStack;
        Content = scrollView;
    }

    private async Task LoadAllowanceChartAsync()
    {
        _allowanceChartContainer.Children.Clear();

        _allowanceChartContainer.Children.Add((new Label
        {
            Text = $"{_frequency} habit allowance over time",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));

        var history = await _newHabits.GetSnapshotHistoryAsync(_auth.CurrentUsername, _frequency);
        if (history.Count == 0)
        {
            _allowanceChartContainer.Children.Add((new Label
            {
                Text = "Allowance history will appear here as periods elapse.",
                FontSize = 13,
                FontAttributes = FontAttributes.Italic
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            return;
        }

        var chartData = history
            .OrderBy(s => s.SnapshotAt)
            .Select(s => new ChartDataPoint { Date = s.SnapshotAt, Value = s.Allowance })
            .ToList();

        _allowanceChartContainer.Children.Add(new GraphicsView
        {
            Drawable = new AllowanceChartDrawable(chartData),
            HeightRequest = 150,
            BackgroundColor = Colors.Transparent
        });
    }

    private async void OnAllowanceTapped(object? sender, EventArgs e)
    {
        var allowance = await _newHabits.GetOrCreateAllowanceAsync(_auth.CurrentUsername, _frequency);
        
        string result = await DisplayActionSheet(
            $"{_frequency} Allowance: {allowance.CurrentAllowance}",
            "Cancel",
            null,
            "✏️ Edit Allowance",
            "📊 View Stats");
        
        if (result == "✏️ Edit Allowance")
        {
            string input = await DisplayPromptAsync(
                "Edit Allowance",
                $"Current {_frequency} allowance: {allowance.CurrentAllowance}\n\nEnter new value:",
                initialValue: allowance.CurrentAllowance.ToString(),
                keyboard: Keyboard.Numeric);
            
            if (!string.IsNullOrEmpty(input) && int.TryParse(input, out int newValue) && newValue >= 1)
            {
                allowance.CurrentAllowance = newValue;
                if (newValue > allowance.HighestAllowance)
                    allowance.HighestAllowance = newValue;
                // Reset the graduation counter to match new allowance
                allowance.GraduationsUntilIncrease = newValue;
                await _newHabits.UpdateAllowanceAsync(allowance);
                await LoadHabitsAsync();
            }
        }
        else if (result == "📊 View Stats")
        {
            await DisplayAlert($"{_frequency} Habit Stats",
                $"Current Allowance: {allowance.CurrentAllowance}\n" +
                $"Highest Allowance: {allowance.HighestAllowance}\n" +
                $"Total Graduated: {allowance.TotalGraduated}\n" +
                $"Total Failed: {allowance.TotalFailed}",
                "OK");
        }
    }

    private async Task LoadHabitsAsync()
    {
        _habitActivities = (await _activities.GetActivitiesIncludingInactiveAsync(_auth.CurrentUsername))
            .ToDictionary(activity => activity.Id);
        // Check for missed habits across all games - but only for this frequency
        var allActiveHabits = await _newHabits.GetAllActiveHabitsAsync(_auth.CurrentUsername);
        var frequencyHabits = allActiveHabits.Where(h => h.Frequency == _frequency).ToList();
        var missedHabits = new List<NewHabit>();
        var checkedGames = new HashSet<string>();
        
        foreach (var habit in frequencyHabits)
        {
            if (!checkedGames.Contains(habit.Game))
            {
                checkedGames.Add(habit.Game);
                var missed = await _newHabits.CheckMissedHabitsAsync(_auth.CurrentUsername, habit.Game, _exp);
                // Only add missed habits of this frequency
                missedHabits.AddRange(missed.Where(h => h.Frequency == _frequency));
            }
        }
        
        if (missedHabits.Count > 0)
        {
            string habitNames = string.Join("\n", missedHabits.Select(h => $"• {HabitDisplayName(h)}"));
            string habitTitleNames = string.Join(", ", missedHabits.Select(HabitDisplayName));
            if (habitTitleNames.Length > 120)
                habitTitleNames = habitTitleNames.Substring(0, 117) + "...";

            string failureTitle = missedHabits.Count == 1
                ? $"{_frequency} Habit Failed: {habitTitleNames}"
                : $"{_frequency} Habits Failed: {habitTitleNames}";
            
            string choice = await DisplayActionSheet(
                failureTitle,
                null,  // no cancel - must choose
                null,  // no destructive
                "✅ Accept Failures",
                "📅 That Day Didn't Count (restore all)",
                "🔄 Forgot to Log (restore all)");

            if (choice == "📅 That Day Didn't Count (restore all)" || 
                choice == "🔄 Forgot to Log (restore all)")
            {
                // Reverse the failures - reactivate each habit
                foreach (var habit in missedHabits)
                {
                    habit.Status = "active";
                    habit.CompletedAt = null;
                    // Restore the consecutive days to what they were before the miss
                    // The miss would have reset to 0, so we restore the previous value
                    // by setting LastAppliedDate to yesterday (so streak continues)
                    habit.LastAppliedDate = DateTime.UtcNow.AddDays(-1);
                    await _newHabits.UpdateHabitAsync(habit);
                }

                // Restore allowance if it was decremented
                var allowanceCheck = await _newHabits.GetOrCreateAllowanceAsync(_auth.CurrentUsername, _frequency);
                // The failure would have incremented TotalFailed and possibly decremented allowance
                // Reverse those changes
                allowanceCheck.TotalFailed = Math.Max(0, allowanceCheck.TotalFailed - missedHabits.Count);
                allowanceCheck.CurrentAllowance += missedHabits.Count;
                if (allowanceCheck.CurrentAllowance > allowanceCheck.HighestAllowance)
                    allowanceCheck.CurrentAllowance = allowanceCheck.HighestAllowance;
                allowanceCheck.CapAtOneSince = allowanceCheck.CurrentAllowance > 1 ? null : allowanceCheck.CapAtOneSince;
                await _newHabits.UpdateAllowanceAsync(allowanceCheck);

                string reason = choice.Contains("Didn't Count") ? "Day excluded" : "Retroactive log";
                await DisplayAlert("Habits Restored",
                    $"{missedHabits.Count} habit(s) restored.\nReason: {reason}",
                    "OK");
            }
            else
            {
                // Accept - just show what failed
                await DisplayAlert("Failures Accepted",
                    $"{missedHabits.Count} habit(s) failed:\n\n{habitNames}",
                    "OK");
            }
        }

        // Check for habits ready to graduate (with confirmation)
        await CheckAndPromptGraduationsAsync();

        // Load frequency-specific allowance
        var allowance = await _newHabits.GetOrCreateAllowanceAsync(_auth.CurrentUsername, _frequency);
        var availableSlots = await _newHabits.GetAvailableSlotsAsync(_auth.CurrentUsername, _frequency);

        _lblAllowance.Text = $"Allowance: {allowance.CurrentAllowance}";
        _lblAvailableSlots.Text = availableSlots > 0
            ? $"{availableSlots} slot(s) available"
            : "No slots available - complete a habit first!";

        // Update countdown to allowance increase
        int habitsUntilIncrease = await _newHabits.GetHabitsUntilAllowanceIncreaseAsync(_auth.CurrentUsername, _frequency);
        if (habitsUntilIncrease > 0)
        {
            string habitWord = habitsUntilIncrease == 1 ? "habit" : "habits";
            _lblAllowanceCountdown.Text = $"📈 {habitsUntilIncrease} {habitWord} until allowance increase";
            _lblAllowanceCountdown.IsVisible = true;
        }
        else
        {
            _lblAllowanceCountdown.IsVisible = false;
        }

        // Show Week Concluded button only for Daily, and only if not already concluded this week
        if (_frequency == "Daily" && frequencyHabits.Count > 0)
        {
            var currentWeekStart = NewHabitService.GetWeekStart(DateTime.Today);
            var lastConcluded = await NewHabitService.GetLastWeekConcludedAsync(_auth.CurrentUsername);
            _btnWeekConcluded.IsVisible = !lastConcluded.HasValue || lastConcluded.Value < currentWeekStart;
        }
        else
        {
            _btnWeekConcluded.IsVisible = false;
        }

        _btnAddHabit.IsEnabled = availableSlots > 0;
        _btnAddHabit.ThemeColor(VisualElement.BackgroundColorProperty, availableSlots > 0 ? ThemeKey.WarningButtonBackground : ThemeKey.CardText2);

        // Reload active habits (they may have changed after graduation)
        allActiveHabits = await _newHabits.GetAllActiveHabitsAsync(_auth.CurrentUsername);

        // Load active habits for this frequency
        _activeHabitsContainer.Children.Clear();
        var activeHabits = allActiveHabits.Where(h => h.Frequency == _frequency).ToList();

        // Check if active habits exceed allowance (can happen after failure reduced allowance)
        if (activeHabits.Count > allowance.CurrentAllowance)
        {
            int excess = activeHabits.Count - allowance.CurrentAllowance;
            
            await DisplayAlert(
                "Over Allowance",
                $"You have {activeHabits.Count} active {_frequency.ToLower()} habits but your allowance is {allowance.CurrentAllowance}.\n\n" +
                $"You need to deactivate {excess} habit(s) or move them back to pending.",
                "Choose Which to Remove");

            // Let user pick which to deactivate
            int removed = 0;
            while (removed < excess)
            {
                var remaining = (await _newHabits.GetAllActiveHabitsAsync(_auth.CurrentUsername))
                    .Where(h => h.Frequency == _frequency)
                    .OrderBy(h => h.ConsecutiveDays)
                    .ToList();

                if (remaining.Count <= allowance.CurrentAllowance) break;

                var options = remaining.Select(h =>
                {
                    string streak = h.ConsecutiveDays > 0 ? $" (streak: {h.ConsecutiveDays})" : "";
                    return $"{HabitDisplayName(h)}{streak} · #{h.Id}";
                }).ToArray();

                string? selected = await DisplayActionSheet(
                    $"Remove {excess - removed} more from active",
                    null,  // no cancel — must choose
                    null,
                    options);

                if (string.IsNullOrEmpty(selected)) break;

                int selectedIndex = Array.IndexOf(options, selected);
                var habitToRemove = selectedIndex >= 0 && selectedIndex < remaining.Count
                    ? remaining[selectedIndex] : null;

                if (habitToRemove != null)
                {
                    habitToRemove.Status = "pending";
                    habitToRemove.ConsecutiveDays = 0;
                    habitToRemove.LastAppliedDate = null;
                    if (!habitToRemove.PendingAddedDate.HasValue)
                        habitToRemove.PendingAddedDate = DateTime.UtcNow;
                    await _newHabits.UpdateHabitAsync(habitToRemove);
                    removed++;
                }
            }

            if (removed > 0)
            {
                await DisplayAlert("Habits Moved",
                    $"{removed} habit(s) moved back to pending queue.",
                    "OK");

                // Reload everything
                await LoadHabitsAsync();
                return;
            }
        }

        var allPendingHabits = await _newHabits.GetAllPendingHabitsAsync(_auth.CurrentUsername);
        await LoadUnlockingActivitiesAsync(allPendingHabits, allActiveHabits, availableSlots);

        if (activeHabits.Count == 0)
        {
            _activeHabitsContainer.Children.Add((new Label
            {
                Text = $"No {_frequency.ToLower()} habits yet. Add one to get started!",
                Opacity = 0.7,
                FontSize = 14,
                HorizontalTextAlignment = TextAlignment.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));
        }
        else
        {
            foreach (var habit in activeHabits)
            {
                _activeHabitsContainer.Children.Add(CreateActiveHabitCard(habit, availableSlots));
            }
        }

        // Load pending habits for this frequency
        var pendingHabits = allPendingHabits.Where(h => h.Frequency == _frequency &&
            h.UnlockingPlacement != NewHabit.UnlockingSection).ToList();
        var topPendingHabits = pendingHabits
            .Where(h => h.IsTopPending)
            .OrderBy(h => h.PendingOrder)
            .Take(3)
            .ToList();
        var queueHabits = pendingHabits
            .Where(h => !h.IsTopPending)
            .OrderBy(h => h.PendingOrder)
            .ToList();
        _topPendingCount = topPendingHabits.Count;

        _topPendingHabitsContainer.Children.Clear();
        if (topPendingHabits.Count == 0)
        {
            _topPendingHabitsContainer.Children.Add((new Label
            {
                Text = "No spotlight habits yet. Promote one from the queue!",
                Opacity = 0.7,
                FontSize = 14,
                HorizontalTextAlignment = TextAlignment.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));
        }
        else
        {
            for (int i = 0; i < topPendingHabits.Count; i++)
            {
                _topPendingHabitsContainer.Children.Add(
                    CreatePendingHabitCard(
                        topPendingHabits[i], i,
                        topPendingHabits.Count,
                        availableSlots, true));
            }
        }

        _pendingQueueContainer.Children.Clear();

        if (queueHabits.Count == 0)
        {
            _pendingQueueContainer.Children.Add((new Label
            {
                Text = "No pending habits. Add habits to your queue!",
                Opacity = 0.7,
                FontSize = 14,
                HorizontalTextAlignment = TextAlignment.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));
        }
        else
        {
            for (int i = 0; i < queueHabits.Count; i++)
            {
                _pendingQueueContainer.Children.Add(
                    CreatePendingHabitCard(
                        queueHabits[i], i,
                        queueHabits.Count,
                        availableSlots, false));
            }
        }

        // Load graduated habits for this frequency
        _graduatedHabitsContainer.Children.Clear();
        var allGraduatedHabits = await _newHabits.GetAllGraduatedHabitsAsync(_auth.CurrentUsername);
        var graduatedHabits = allGraduatedHabits.Where(h => h.Frequency == _frequency).Take(10).ToList();

        if (graduatedHabits.Count == 0)
        {
            _graduatedHabitsContainer.Children.Add((new Label
            {
                Text = "No graduated habits yet.",
                Opacity = 0.7,
                FontSize = 14,
                HorizontalTextAlignment = TextAlignment.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));
        }
        else
        {
            foreach (var habit in graduatedHabits)
            {
                _graduatedHabitsContainer.Children.Add(CreateGraduatedHabitCard(habit));
            }
        }

        await LoadAllowanceChartAsync();
    }

    private async void OnWeekConcludedClicked(object? sender, EventArgs e)
    {
        var currentWeekStart = NewHabitService.GetWeekStart(DateTime.Today);
        var weekEnd = currentWeekStart.AddDays(7);

        // Double-check not already concluded
        var lastConcluded = await NewHabitService.GetLastWeekConcludedAsync(_auth.CurrentUsername);
        if (lastConcluded.HasValue && lastConcluded.Value >= currentWeekStart)
        {
            await DisplayAlert("Already Concluded", "You have already concluded this week.", "OK");
            return;
        }

        var activeHabits = (await _newHabits.GetAllActiveHabitsAsync(_auth.CurrentUsername))
            .Where(h => h.Frequency == "Daily").ToList();

        if (activeHabits.Count == 0)
        {
            await DisplayAlert("No Habits", "No active daily habits to conclude.", "OK");
            return;
        }

        bool diceMode = await NewHabitService.IsDiceModeEnabledAsync(_auth.CurrentUsername);
        bool anyLoss = false;
        var results = new List<string>();

        foreach (var habit in activeHabits)
        {
            int appCount = await _newHabits.GetWeeklyApplicationCountAsync(_auth.CurrentUsername, habit, currentWeekStart, weekEnd);
            int missedDays = Math.Max(0, 7 - appCount);

            if (appCount >= 7)
            {
                results.Add($"'{HabitDisplayName(habit)}': {appCount}/7 days applied. Allowance rewarded.");
                continue;
            }

            // Less than 7 — ask reason
            string reason = await DisplayActionSheet(
                $"{HabitDisplayName(habit)} ({appCount}/7 days applied)",
                null, // no cancel — must choose
                null,
                "Forgot to log (still counts)",
                "No opportunity (still counts)",
                "Forgot to apply",
                "Too weak to apply");

            if (reason == "Forgot to log (still counts)" || reason == "No opportunity (still counts)")
            {
                results.Add($"'{HabitDisplayName(habit)}': {appCount}/7 — {reason}. Allowance preserved.");
                continue;
            }

            if (reason == "Too weak to apply")
            {
                // Always lose allowance
                var allowance = await _newHabits.GetOrCreateAllowanceAsync(_auth.CurrentUsername, "Daily");
                allowance.CurrentAllowance = Math.Max(1, allowance.CurrentAllowance - 1);
                await _newHabits.UpdateAllowanceAsync(allowance);
                anyLoss = true;
                results.Add($"'{HabitDisplayName(habit)}': {appCount}/7 — Too weak. Allowance reduced to {allowance.CurrentAllowance}.");
                continue;
            }

            // "Forgot to apply"
            if (diceMode)
            {
                bool lost = NewHabitService.RollDiceForForgotToApply(missedDays);
                if (lost)
                {
                    var allowance = await _newHabits.GetOrCreateAllowanceAsync(_auth.CurrentUsername, "Daily");
                    allowance.CurrentAllowance = Math.Max(1, allowance.CurrentAllowance - 1);
                    await _newHabits.UpdateAllowanceAsync(allowance);
                    anyLoss = true;
                    double chance = (1.0 - Math.Pow(0.9, missedDays)) * 100;
                    results.Add($"'{HabitDisplayName(habit)}': {appCount}/7 — Forgot to apply. Dice roll LOST ({chance:F0}% chance). Allowance reduced to {allowance.CurrentAllowance}.");
                }
                else
                {
                    double chance = (1.0 - Math.Pow(0.9, missedDays)) * 100;
                    results.Add($"'{HabitDisplayName(habit)}': {appCount}/7 — Forgot to apply. Dice roll WON ({chance:F0}% chance). Allowance preserved.");
                }
            }
            else
            {
                // Strict mode — automatic loss
                var allowance = await _newHabits.GetOrCreateAllowanceAsync(_auth.CurrentUsername, "Daily");
                allowance.CurrentAllowance = Math.Max(1, allowance.CurrentAllowance - 1);
                await _newHabits.UpdateAllowanceAsync(allowance);
                anyLoss = true;
                results.Add($"'{HabitDisplayName(habit)}': {appCount}/7 — Forgot to apply. Allowance reduced to {allowance.CurrentAllowance}.");
            }
        }

        // Mark week as concluded
        await NewHabitService.SetLastWeekConcludedAsync(_auth.CurrentUsername, currentWeekStart);

        // Show summary
        string summary = string.Join("\n\n", results);
        string title = anyLoss ? "Week Concluded (with losses)" : "Week Concluded";
        await DisplayAlert(title, summary, "OK");

        // Refresh UI
        await LoadHabitsAsync();
    }

    /// <summary>
    /// Check for habits ready to graduate and prompt user for each one.
    /// After all graduations, check if allowance increase is available.
    /// </summary>
    private async Task CheckAndPromptGraduationsAsync()
    {
        var habitsReadyToGraduate = await _newHabits.GetHabitsReadyToGraduateAsync(_auth.CurrentUsername, _frequency);

        foreach (var habit in habitsReadyToGraduate)
        {
            // Confirmation dialog for each graduation
            bool confirm = await ConfirmGraduationAsync(habit,
                $"Completed {habit.DaysToGraduate} {GetUnitText()}. Graduate this habit?",
                "Not Yet");

            if (confirm)
            {
                await _newHabits.GraduateHabitAsync(habit);
                await PromptGraduationEscalationAsync(habit);
                
                await DisplayAlert("🎉 Congratulations!",
                    $"'{HabitDisplayName(habit)}' has graduated!\n\n" +
                    $"Great work completing {habit.DaysToGraduate} {GetUnitText()} in a row!",
                    "Awesome!");
            }
        }

        // After processing all graduations, check if allowance increase is available
        bool isEligible = await _newHabits.IsEligibleForAllowanceIncreaseAsync(_auth.CurrentUsername, _frequency);
        
        if (isEligible)
        {
            var allowance = await _newHabits.GetOrCreateAllowanceAsync(_auth.CurrentUsername, _frequency);
            
            bool increaseAllowance = await DisplayAlert(
                "📈 Allowance Increase Available!",
                $"You've graduated {allowance.CurrentAllowance} habits!\n\n" +
                $"Current allowance: {allowance.CurrentAllowance}\n" +
                $"New allowance: {allowance.CurrentAllowance + 1}\n\n" +
                $"Increase your {_frequency.ToLower()} allowance?",
                "Yes, Increase!",
                "Not Now");

            if (increaseAllowance)
            {
                await _newHabits.IncreaseAllowanceAsync(_auth.CurrentUsername, _frequency);
                
                await DisplayAlert("🎊 Allowance Increased!",
                    $"Your {_frequency.ToLower()} allowance is now {allowance.CurrentAllowance + 1}!\n\n" +
                    $"You can now track more habits at once.",
                    "Great!");
            }
            else
            {
                // User declined - reset the counter so it doesn't keep prompting
                await _newHabits.ResetGraduationCounterAsync(_auth.CurrentUsername, _frequency);
            }
        }
    }

    private async Task<bool> ConfirmGraduationAsync(NewHabit habit, string explanation,
        string declineText)
    {
        var body = new VerticalStackLayout { Spacing = 12 };
        body.Children.Add(HabitNameView(habit));
        body.Children.Add((new Label { Text = explanation, FontSize = 15,
            LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var footer = new HorizontalStackLayout { Spacing = 8,
            HorizontalOptions = LayoutOptions.End };
        var no = (new Button { Text = declineText })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var yes = (new Button { Text = "Graduate" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(no);
        footer.Children.Add(yes);
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var popup = ViewportPopup.Show(this, body, footer, maximumWidth: 620, maximumHeight: 620);
        no.Clicked += (_, _) => { popup.Close(); result.TrySetResult(false); };
        yes.Clicked += (_, _) => { popup.Close(); result.TrySetResult(true); };
        return await result.Task;
    }

    private async Task PromptGraduationEscalationAsync(NewHabit habit)
    {
        if (_db.IsReadOnly) return;
        var history = Application.Current?.Handler?.MauiContext?.Services.GetService<EscalationHistoryService>();
        if (history == null) return;
        var activity = await _activities.GetActivityAsync(habit.PositiveActivityId);
        if (activity == null) return;
        var game = await _games.GetGameAsync(_auth.CurrentUsername, habit.Game);
        string gameName = game?.DisplayName ?? "this game";
        var privacy = Application.Current?.Handler?.MauiContext?.Services.GetService<PrivacyModeService>();
        if (game != null && privacy != null &&
            !GameDisplayRules.AllowsVisibility(game.GameVisibility,
                privacy.GetDisplayMode(_auth.CurrentUsername)))
            gameName = "🔒 Private game";
        try
        {
            await EscalationPromptFlow.AskAfterGraduationAsync(this, history,
                _auth.CurrentUsername, activity, gameName, habit.DaysToGraduate, habit.Frequency);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[ESCALATION] graduation prompt: " + ex);
            await DisplayAlert("Escalation was not recorded", ex.Message, "OK");
        }
    }

    private string GetUnitText()
    {
        return _frequency switch
        {
            "Daily" => "days",
            "Weekly" => "weeks",
            "Monthly" => "months",
            _ => "days"
        };
    }

    private Frame CreateActiveHabitCard(NewHabit habit, int availableSlots)
    {
        var frame = (new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            HasShadow = true
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto }
            },
            RowSpacing = 4
        };

        // Habit name
        var activeName = HabitNameView(habit);
        grid.Add(activeName, 0, 0);
        Grid.SetColumnSpan(activeName, 2);

        // Game
        var activeGame = (new Label
        {
            Text = $"📁 {habit.Game}" +
                (habit.UnlockingPlacement == NewHabit.UnlockingSection &&
                 _blockingUnlockingIds.Contains(habit.PositiveActivityId)
                    ? " · 🔓 Unlocking activity" : ""),
            FontSize = 11, LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);
        grid.Add(activeGame, 0, 1);
        Grid.SetColumnSpan(activeGame, 2);

        // Progress circles
        var progressStack = new HorizontalStackLayout { Spacing = 4 };
        for (int i = 0; i < habit.DaysToGraduate; i++)
        {
            progressStack.Children.Add(new Label
            {
                Text = i < habit.ConsecutiveDays ? "🟢" : "⚪",
                FontSize = 16
            });
        }
        grid.Add(progressStack, 0, 2);
        Grid.SetColumnSpan(progressStack, 2);

        // Status
        bool isDoneToday = habit.LastAppliedDate?.Date == DateTime.UtcNow.Date;
        bool isReadyToGraduate = habit.ConsecutiveDays >= habit.DaysToGraduate;
        
        string statusText;
        if (isReadyToGraduate)
        {
            statusText = "🎓 Ready to graduate!";
        }
        else if (isDoneToday)
        {
            statusText = "✅ Done today!";
        }
        else
        {
            statusText = $"⏳ {habit.DaysRemaining} {(_frequency == "Daily" ? "days" : _frequency == "Weekly" ? "weeks" : "months")} to go";
        }

        grid.Add((new Label
        {
            Text = statusText,
            FontSize = 12,
            FontAttributes = isReadyToGraduate ? FontAttributes.Bold : FontAttributes.None
        }).ThemeColor(Label.TextColorProperty, isReadyToGraduate ? ThemeKey.SuccessButtonBackground : ThemeKey.CardText2, ThemeKey.PageText3), 0, 3);

        // Action buttons
        var buttonStack = new HorizontalStackLayout { Spacing = 8 };

        // Edit progress button
        var btnEditProgress = (new Button
        {
            Text = "✏️",
            FontSize = 14,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0,
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnEditProgress.Clicked += async (s, e) => await EditHabitProgressAsync(habit);
        buttonStack.Children.Add(btnEditProgress);

        // Move to pending button
        var btnMoveToPending = (new Button
        {
            Text = "⏸️",
            FontSize = 14,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0,
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnMoveToPending.Clicked += async (s, e) => await MoveToPendingAsync(habit);
        buttonStack.Children.Add(btnMoveToPending);

        // Delete button
        var btnDelete = (new Button
        {
            Text = "🗑️",
            BackgroundColor = Colors.Transparent,
            FontSize = 16,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0
        }).ThemeColor(Button.TextColorProperty, ThemeKey.ErrorButtonBackground);
        btnDelete.Clicked += async (s, e) => await DeleteHabitAsync(habit);
        buttonStack.Children.Add(btnDelete);

        grid.Add(buttonStack, 1, 3);

        frame.Content = grid;
        return frame;
    }

    private async Task LoadUnlockingActivitiesAsync(List<NewHabit> pendingHabits,
        List<NewHabit> activeHabits, int availableSlots)
    {
        _unlockingContainer.Children.Clear();
        _unlockingContainer.IsVisible = false;
        _finishedUnlockingContainer.Children.Clear();
        _finishedUnlockingContainer.IsVisible = false;
        _unlockingDisplayNames.Clear();
        _blockingUnlockingIds.Clear();

        var games = await _games.GetGamesAsync(_auth.CurrentUsername);
        var entries = new List<(Game game, Activity activity, int level, string progress,
            string displayName)>();
        var settings = Application.Current?.Handler?.MauiContext?.Services.GetService<AppSettingsService>();
        var escalation = settings == null ? null : new EscalationCapService(_db, _activities, settings);
        foreach (var game in games)
        {
            var totals = await _exp.GetExpTotalsAsync(_auth.CurrentUsername, game.GameId);
            int level = ExpEngine.GetLevelFromTotalExp(totals.EffectiveExp);
            foreach (var (activity, blocking) in await _exp.GetAllLevelCapsAsync(
                _auth.CurrentUsername, game.GameId, level))
                if (blocking)
                    entries.Add((game, activity, activity.LevelCapAt,
                        $"{activity.DisplayDayStreak}/{activity.LevelCapStreakRequired} days",
                        ReadableActivityName(activity)));
            if (escalation == null || !game.UseEscalationCaps) continue;
            try
            {
                foreach (var cap in await escalation.GetProgressAsync(
                    _auth.CurrentUsername, game.GameId, level, true))
                    if (cap.Evaluation.IsBlocking && cap.TargetActivity != null)
                        entries.Add((game, cap.TargetActivity, cap.Cap.Level, cap.ProgressText,
                            ReadableActivityName(cap.TargetActivity, cap.Cap.Condition)));
            }
            catch (InvalidOperationException) when (_db.IsReadOnly)
            {
                // A pre-migration secondary snapshot can still show the legacy caps.
            }
        }
        var blockingActivityIds = entries.Select(item => item.activity.Id).ToHashSet();
        var finished = pendingHabits.Where(h =>
            h.UnlockingPlacement == NewHabit.UnlockingSection && h.Frequency == _frequency &&
            !blockingActivityIds.Contains(h.PositiveActivityId)).ToList();
        if (finished.Count > 0)
        {
            _finishedUnlockingContainer.IsVisible = true;
            _finishedUnlockingContainer.Children.Add((new Label
            {
                Text = "Past cap unlocks", FontSize = 18,
                FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 16, 0, 8)
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));
            foreach (var habit in finished)
            {
                var stack = new VerticalStackLayout { Spacing = 4 };
                stack.Children.Add(HabitNameView(habit));
                stack.Children.Add((new Label { Text = "Cap no longer blocking · kept out of regular pending",
                    FontSize = 11 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                var regular = (new Button { Text = "Move to regular pending",
                    HorizontalOptions = LayoutOptions.End, IsEnabled = !_db.IsReadOnly })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
                    .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
                regular.Clicked += async (_, _) =>
                {
                    habit.UnlockingPlacement = NewHabit.RegularPending;
                    await _newHabits.UpdateHabitAsync(habit);
                    await LoadHabitsAsync();
                };
                stack.Children.Add(regular);
                _finishedUnlockingContainer.Children.Add((new Frame { Content = stack,
                    Padding = 12, CornerRadius = 10, HasShadow = false })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));
            }
        }
        var matching = entries.DistinctBy(item =>
            (item.game.GameId, item.activity.Id, item.level))
            .Select(item => (item, habit: pendingHabits.Concat(activeHabits)
                .FirstOrDefault(h => h.PositiveActivityId == item.activity.Id &&
                    string.Equals(h.Game, item.game.GameId, StringComparison.OrdinalIgnoreCase))))
            .Where(pair => pair.habit?.UnlockingPlacement != NewHabit.RegularPending &&
                (pair.habit == null ? _frequency == "Daily" :
                    string.Equals(pair.habit.Frequency, _frequency, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (matching.Count == 0) return;
        _unlockingContainer.IsVisible = true;
        _unlockingContainer.Children.Add((new Label
        {
            Text = "🔓 Unlocking activities", FontSize = 18,
            FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 16, 0, 8)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1));
        foreach (var pair in matching)
        {
            var (game, activity, level, progress, displayName) = pair.item;
            var existing = pair.habit;
            if (existing?.UnlockingPlacement == NewHabit.UnlockingSection)
                _blockingUnlockingIds.Add(activity.Id);
            if (!activity.IsImageOnly) _unlockingDisplayNames[activity.Id] = displayName;
            var card = (new Frame { Padding = 12, CornerRadius = 10, HasShadow = true })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightViolet);
            var content = new VerticalStackLayout { Spacing = 5 };
            content.Children.Add(ActivityNameView.Create(this, activity, fontSize: 17,
                imageSize: 48, rowHeight: 52, wrapName: true, compactImageOnly: true,
                displayName: activity.IsImageOnly ? null : displayName));
            content.Children.Add((new Label
            {
                Text = $"{game.DisplayName} · unlocks Lv {level} · {progress}",
                FontSize = 12, LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
            if (existing != null)
            {
                string status = existing.UnlockingPlacement == NewHabit.UnlockingSection
                    ? existing.IsActive ? "Active unlocking habit" : "Unlocking habit ready to activate"
                    : $"In regular {existing.Frequency.ToLower()} pending · restore its unlocking placement";
                content.Children.Add((new Label { Text = status,
                    FontSize = 11 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            }
            var buttons = new FlexLayout { Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row,
                AlignItems = FlexAlignItems.Center, JustifyContent = FlexJustify.End,
                HorizontalOptions = LayoutOptions.Fill };
            var open = (new Button { Text = "Open game", FontSize = 12 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            open.Clicked += async (_, _) => await Shell.Current.GoToAsync(
                $"activitygrid?gameId={Uri.EscapeDataString(game.GameId)}");
            buttons.Children.Add(open);
            Button Action(string title, ThemeKey color, Func<Task> run)
            {
                var button = (new Button { Text = title, FontSize = 12,
                    Margin = new Thickness(2),
                    IsEnabled = !_db.IsReadOnly })
                    .ThemeColor(VisualElement.BackgroundColorProperty, color)
                    .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
                button.Clicked += async (_, _) => await run();
                buttons.Children.Add(button);
                return button;
            }
            if (existing?.UnlockingPlacement == 0)
            {
                Action("Move back to Unlocking", ThemeKey.SuccessButtonBackground,
                    () => PutUnlockingInQueueAsync(activity, game.GameId, _frequency, existing));
                foreach (string target in new[] { "Daily", "Weekly", "Monthly" }
                             .Where(target => target != _frequency))
                    Action($"Move to {target.ToLower()} unlocking", ThemeKey.HighlightVioletText,
                        () => PutUnlockingInQueueAsync(activity, game.GameId, target, existing));
            }
            else
            {
                if (existing == null || existing.IsPending)
                    Action(existing == null ? "Add to active queue" : "Activate",
                        ThemeKey.SuccessButtonBackground,
                        () => ActivateUnlockingAsync(activity, game.GameId, existing));
                foreach (string target in new[] { "Daily", "Weekly", "Monthly" }
                             .Where(target => target != _frequency))
                    Action($"Move to {target.ToLower()} unlocking", ThemeKey.HighlightVioletText,
                        () => PutUnlockingInQueueAsync(activity, game.GameId, target, existing));
                if (existing?.UnlockingPlacement == NewHabit.UnlockingSection)
                    Action("Move to regular pending", ThemeKey.WarningButtonBackground,
                        async () =>
                        {
                            if (existing.IsActive)
                            {
                                bool pause = await DisplayAlert("Move to regular pending",
                                    "This active habit will be paused and moved to regular pending.",
                                    "Move", "Cancel");
                                if (!pause) return;
                                await _newHabits.MoveToPendingAsync(existing);
                            }
                            existing.UnlockingPlacement = NewHabit.RegularPending;
                            existing.IsTopPending = false;
                            await _newHabits.UpdateHabitAsync(existing);
                            await LoadHabitsAsync();
                        });
            }
            content.Children.Add(buttons);
            card.Content = content;
            _unlockingContainer.Children.Add(card);
        }
    }

    private async Task PutUnlockingInQueueAsync(Activity activity, string gameId,
        string frequency, NewHabit? habit)
    {
        if (_db.IsReadOnly) return;
        habit = await EnsureUnlockingHabitAsync(activity, gameId, habit);
        if (habit == null) return;
        if (habit.IsActive && habit.Frequency != frequency)
        {
            bool pause = await DisplayAlert("Move unlocking habit",
                $"Moving to {frequency.ToLower()} will pause this active habit. Its cap unlock stays tracked.",
                "Move", "Cancel");
            if (!pause) return;
            await _newHabits.MoveToPendingAsync(habit);
        }
        habit.Frequency = frequency;
        habit.DaysToGraduate = frequency switch { "Weekly" => 4, "Monthly" => 3, _ => 7 };
        habit.UnlockingPlacement = NewHabit.UnlockingSection;
        habit.IsTopPending = false;
        await _newHabits.UpdateHabitAsync(habit);
        await LoadHabitsAsync();
    }

    private async Task<NewHabit?> EnsureUnlockingHabitAsync(Activity activity, string gameId,
        NewHabit? habit)
    {
        if (habit != null) return habit;
        var penalty = await GetOrCreateNegativeActivityAsync(activity);
        if (penalty == null) return null;
        habit = await _newHabits.CreatePendingHabitAsync(_auth.CurrentUsername,
            gameId, activity.Name, activity.Id, penalty.Id);
        habit.Frequency = _frequency;
        habit.DaysToGraduate = _frequency switch { "Weekly" => 4, "Monthly" => 3, _ => 7 };
        habit.UnlockingPlacement = NewHabit.UnlockingSection;
        await _newHabits.UpdateHabitAsync(habit);
        return habit;
    }

    private async Task ActivateUnlockingAsync(Activity activity, string gameId, NewHabit? habit)
    {
        if (_db.IsReadOnly) return;
        if (await _newHabits.GetAvailableSlotsAsync(_auth.CurrentUsername, _frequency) <= 0)
        {
            await DisplayAlert("No Slots", "Complete or pause an active habit first.", "OK");
            return;
        }
        habit = await EnsureUnlockingHabitAsync(activity, gameId, habit);
        if (habit == null) return;
        habit.UnlockingPlacement = NewHabit.UnlockingSection;
        if (!habit.IsActive) await _newHabits.ActivatePendingHabitAsync(habit);
        else await _newHabits.UpdateHabitAsync(habit);
        await LoadHabitsAsync();
    }

    private Frame CreatePendingHabitCard(
        NewHabit habit, int index, int total,
        int availableSlots, bool isTopPending = false)
    {
        var frame = (new Frame
        {
            Padding = 12,
            CornerRadius = 10,
            HasShadow = true
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightViolet);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star }
            },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 12, RowSpacing = 8
        };

        // Order number
        grid.Add((new Label
        {
            Text = $"#{index + 1}",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText1), 0, 0);

        // Info stack
        var infoStack = new VerticalStackLayout { Spacing = 2 };
        infoStack.Children.Add(HabitNameView(habit));
        int pendingDays = habit.PendingAddedDate.HasValue
            ? Math.Max(0, (int)(DateTime.UtcNow.Date -
                habit.PendingAddedDate.Value.ToUniversalTime().Date).TotalDays)
            : 0;
        infoStack.Children.Add((new Label
        {
            Text = $"📁 {habit.Game} · {pendingDays} day{(pendingDays == 1 ? "" : "s")} pending",
            FontSize = 11, LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        grid.Add(infoStack, 1, 0);

        // Action buttons
        var buttonStack = new FlexLayout { Wrap = FlexWrap.Wrap,
            JustifyContent = FlexJustify.End, HorizontalOptions = LayoutOptions.Fill };

        // Move up
        if (index > 0)
        {
            var btnUp = (new Button
            {
                Text = "▲",
                FontSize = 12,
                WidthRequest = 32,
                HeightRequest = 32,
                Padding = 0,
                CornerRadius = 6
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            btnUp.Clicked += async (s, e) =>
            {
                await _newHabits.MovePendingHabitUpAsync(habit);
                await LoadHabitsAsync();
            };
            buttonStack.Children.Add(btnUp);
        }

        // Move down
        if (index < total - 1)
        {
            var btnDown = (new Button
            {
                Text = "▼",
                FontSize = 12,
                WidthRequest = 32,
                HeightRequest = 32,
                Padding = 0,
                CornerRadius = 6
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            btnDown.Clicked += async (s, e) =>
            {
                await _newHabits.MovePendingHabitDownAsync(habit);
                await LoadHabitsAsync();
            };
            buttonStack.Children.Add(btnDown);
        }

        var btnSpotlight = (new Button
        {
            Text = isTopPending ? "↓ To Queue" : "⭐ Promote",
            FontSize = 11,
            Padding = new Thickness(8, 0),
            HeightRequest = 32,
            CornerRadius = 6,
            IsEnabled = isTopPending || _topPendingCount < 3
        }).ThemeColor(VisualElement.BackgroundColorProperty, isTopPending ? ThemeKey.HighlightVioletText : ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnSpotlight.Clicked += async (_, _) =>
        {
            habit.IsTopPending = !isTopPending;
            await _newHabits.UpdateHabitAsync(habit);
            await LoadHabitsAsync();
        };
        buttonStack.Children.Add(btnSpotlight);

        // Activate button
        var btnActivate = (new Button
        {
            Text = "▶️",
            FontSize = 12,
            WidthRequest = 32,
            HeightRequest = 32,
            Padding = 0,
            CornerRadius = 6,
            IsEnabled = availableSlots > 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, availableSlots > 0 ? ThemeKey.SuccessButtonBackground : ThemeKey.CardText3).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnActivate.Clicked += async (s, e) => await ActivatePendingAsync(habit);
        buttonStack.Children.Add(btnActivate);

        // Graduate directly (skip active phase)
        var btnGraduate = (new Button
        {
            Text = "\U0001F393",
            FontSize = 12,
            WidthRequest = 32,
            HeightRequest = 32,
            Padding = 0,
            CornerRadius = 6
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnGraduate.Clicked += async (s, e) =>
            await GraduatePendingAsync(habit);
        buttonStack.Children.Add(btnGraduate);

        // Delete button
        var btnDelete = (new Button
        {
            Text = "✕",
            FontSize = 12,
            WidthRequest = 32,
            HeightRequest = 32,
            Padding = 0,
            CornerRadius = 6
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ErrorButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnDelete.Clicked += async (s, e) => await DeletePendingAsync(habit);
        buttonStack.Children.Add(btnDelete);

        foreach (var button in buttonStack.Children.OfType<Button>())
            button.Margin = new Thickness(2);
        grid.Add(buttonStack, 0, 1);
        Grid.SetColumnSpan(buttonStack, 2);

        frame.Content = grid;
        return frame;
    }

    private Frame CreateGraduatedHabitCard(NewHabit habit)
    {
        var frame = (new Frame
        {
            Padding = 12,
            CornerRadius = 8,
            HasShadow = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessBackground);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 8, RowSpacing = 4
        };

        grid.Add(new Label
        {
            Text = "🎓",
            FontSize = 20,
            VerticalOptions = LayoutOptions.Center
        }, 0, 0);

        var infoStack = new VerticalStackLayout();
        infoStack.Children.Add(HabitNameView(habit));
        infoStack.Children.Add((new Label
        {
            Text = habit.Game,
            FontSize = 11
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        grid.Add(infoStack, 1, 0);
        Grid.SetColumnSpan(infoStack, 2);

        grid.Add((new Label
        {
            Text = habit.CompletedAt?.ToString("MMM dd") ?? "",
            FontSize = 12,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3), 2, 1);

        frame.Content = grid;
        return frame;
    }

    private async Task MoveToPendingAsync(NewHabit habit)
    {
        bool confirm = await DisplayAlert(
            "Move to Pending",
            $"Move '{HabitDisplayName(habit)}' to pending?\n\nThis will pause the habit (no penalty) and free up your slot.",
            "Move to Pending",
            "Cancel");

        if (confirm)
        {
            await _newHabits.MoveToPendingAsync(habit);
            await LoadHabitsAsync();
        }
    }

    private async Task ActivatePendingAsync(NewHabit habit)
    {
        var availableSlots = await _newHabits.GetAvailableSlotsAsync(_auth.CurrentUsername, _frequency);
        if (availableSlots <= 0)
        {
            await DisplayAlert("No Slots", $"No {_frequency.ToLower()} allowance slots available. Complete or pause an active habit first!", "OK");
            return;
        }

        await _newHabits.ActivatePendingHabitAsync(habit);
        await DisplayAlert("Habit Activated!",
            $"'{HabitDisplayName(habit)}' is now active!\n\nRemember to complete it regularly to avoid penalties.",
            "Got it!");
        await LoadHabitsAsync();
    }

    private async Task GraduatePendingAsync(NewHabit habit)
    {
        bool confirm = await ConfirmGraduationAsync(habit,
            "Graduate directly from Pending? Use this when the habit is already established " +
            "outside Bannister. This counts toward graduation and allowance progress.",
            "Cancel");

        if (!confirm) return;

        await _newHabits.GraduateHabitAsync(habit);
        await PromptGraduationEscalationAsync(habit);

        await DisplayAlert(
            "\U0001F389 Graduated!",
            $"'{HabitDisplayName(habit)}' graduated directly from pending.\n\n" +
            "It now appears in your graduated list.",
            "OK");

        // Check if allowance increase is now available
        bool isEligible = await _newHabits.IsEligibleForAllowanceIncreaseAsync(
            _auth.CurrentUsername, _frequency);

        if (isEligible)
        {
            var allowance = await _newHabits.GetOrCreateAllowanceAsync(
                _auth.CurrentUsername, _frequency);

            bool increase = await DisplayAlert(
                "\U0001F4C8 Allowance Increase Available!",
                $"You've graduated enough habits!\n\n" +
                $"Current allowance: {allowance.CurrentAllowance}\n" +
                $"New allowance: {allowance.CurrentAllowance + 1}\n\n" +
                $"Increase your {_frequency.ToLower()} allowance?",
                "Yes, Increase!",
                "Not Now");

            if (increase)
            {
                await _newHabits.IncreaseAllowanceAsync(
                    _auth.CurrentUsername, _frequency);

                await DisplayAlert(
                    "\U0001F38A Allowance Increased!",
                    $"Your {_frequency.ToLower()} allowance is now {allowance.CurrentAllowance + 1}!",
                    "Great!");
            }
            else
            {
                await _newHabits.ResetGraduationCounterAsync(
                    _auth.CurrentUsername, _frequency);
            }
        }

        await LoadHabitsAsync();
    }

    private async Task DeletePendingAsync(NewHabit habit)
    {
        bool confirm = await DisplayAlert(
            "Remove from Queue",
            $"Remove '{HabitDisplayName(habit)}' from the pending queue?\n\n(The activities will NOT be deleted)",
            "Remove",
            "Cancel");

        if (confirm)
        {
            await _newHabits.DeletePendingHabitAsync(habit);
            await LoadHabitsAsync();
        }
    }

    private async Task DeleteHabitAsync(NewHabit habit)
    {
        bool confirm = await DisplayAlert(
            "Remove Habit",
            $"Remove '{HabitDisplayName(habit)}' from habit tracking?\n\nThis will count as a failure and reduce your allowance.\n\n(The activities themselves will NOT be deleted)",
            "Remove",
            "Cancel");

        if (confirm)
        {
            await _newHabits.FailHabitManualAsync(habit, _exp, habit.Game);
            await LoadHabitsAsync();
        }
    }

    private async Task EditHabitProgressAsync(NewHabit habit)
    {
        string result = await DisplayActionSheet(
            $"Edit: {HabitDisplayName(habit)}",
            "Cancel",
            null,
            $"✏️ Edit Days ({habit.ConsecutiveDays}/{habit.DaysToGraduate})",
            "📅 Set Last Applied Date",
            "🔄 Reset Progress to 0");

        if (result == $"✏️ Edit Days ({habit.ConsecutiveDays}/{habit.DaysToGraduate})")
        {
            string input = await DisplayPromptAsync(
                "Edit Consecutive Days",
                $"Current: {habit.ConsecutiveDays} / {habit.DaysToGraduate}\n\nEnter new value (0-{habit.DaysToGraduate}):",
                initialValue: habit.ConsecutiveDays.ToString(),
                keyboard: Keyboard.Numeric);

            if (!string.IsNullOrEmpty(input) && int.TryParse(input, out int newDays))
            {
                newDays = Math.Max(0, Math.Min(newDays, habit.DaysToGraduate));
                habit.ConsecutiveDays = newDays;
                await _newHabits.UpdateHabitAsync(habit);
                await LoadHabitsAsync();
            }
        }
        else if (result == "📅 Set Last Applied Date")
        {
            // Show options for last applied date
            string dateChoice = await DisplayActionSheet(
                "Set Last Applied Date",
                "Cancel",
                null,
                "Today",
                "Yesterday",
                "2 days ago",
                "Clear (never applied)");

            if (dateChoice == "Today")
            {
                habit.LastAppliedDate = DateTime.UtcNow.Date;
                await _newHabits.UpdateHabitAsync(habit);
                await LoadHabitsAsync();
            }
            else if (dateChoice == "Yesterday")
            {
                habit.LastAppliedDate = DateTime.UtcNow.Date.AddDays(-1);
                await _newHabits.UpdateHabitAsync(habit);
                await LoadHabitsAsync();
            }
            else if (dateChoice == "2 days ago")
            {
                habit.LastAppliedDate = DateTime.UtcNow.Date.AddDays(-2);
                await _newHabits.UpdateHabitAsync(habit);
                await LoadHabitsAsync();
            }
            else if (dateChoice == "Clear (never applied)")
            {
                habit.LastAppliedDate = null;
                await _newHabits.UpdateHabitAsync(habit);
                await LoadHabitsAsync();
            }
        }
        else if (result == "🔄 Reset Progress to 0")
        {
            bool confirm = await DisplayAlert(
                "Reset Progress",
                $"Reset '{HabitDisplayName(habit)}' progress to 0 days?\n\nThis will NOT count as a failure.",
                "Reset",
                "Cancel");

            if (confirm)
            {
                habit.ConsecutiveDays = 0;
                habit.LastAppliedDate = null;
                await _newHabits.UpdateHabitAsync(habit);
                await LoadHabitsAsync();
            }
        }
    }

    private async void OnAddPendingClicked(object? sender, EventArgs e)
    {
        var allGames = await _games.GetGamesAsync(_auth.CurrentUsername);
        if (allGames.Count == 0)
        {
            await DisplayAlert("No Games", "Please create a game first.", "OK");
            return;
        }

        string positiveChoice = await DisplayActionSheet(
            $"Add to {_frequency} Pending - Select Positive Activity",
            "Cancel",
            null,
            "Select existing activity",
            "Create new activity");

        if (positiveChoice == "Cancel" || string.IsNullOrEmpty(positiveChoice))
            return;

        Activity? positiveActivity = null;
        Activity? negativeActivity = null;

        if (positiveChoice == "Select existing activity")
        {
            var selectionPage = new ActivitySelectionPage(_activities, _games, _auth.CurrentUsername, "Select Activity for Habit", negativeOnly: false);
            await Navigation.PushModalAsync(selectionPage);
            positiveActivity = await selectionPage.GetSelectedActivityAsync();
            if (positiveActivity == null) return;

            negativeActivity = await GetOrCreateNegativeActivityAsync(positiveActivity);
            if (negativeActivity == null) return;
        }
        else if (positiveChoice == "Create new activity")
        {
            string? selectedGameId = null;
            if (allGames.Count == 1)
            {
                selectedGameId = allGames[0].GameId;
            }
            else
            {
                var gameNames = allGames.Select(g => g.DisplayName).ToArray();
                string? gameChoice = await DisplayActionSheet("Select Game", "Cancel", null, gameNames);
                if (gameChoice == "Cancel" || string.IsNullOrEmpty(gameChoice)) return;
                selectedGameId = allGames.FirstOrDefault(g => g.DisplayName == gameChoice)?.GameId;
                if (selectedGameId == null) return;
            }
            
            positiveActivity = await ActivityCreationPage.CreateActivityModalAsync(
                Navigation, _auth, _activities, _games, selectedGameId);
            if (positiveActivity == null) return;
            
            await DisplayAlert("Now Create Penalty Activity",
                $"Great! '{ActivityNameView.Text(positiveActivity)}' created.\n\n" +
                "Now let's create the penalty activity for when you miss.",
                "Continue");
            
            negativeActivity = await CreatePrefillledNegativeActivityAsync(positiveActivity);
            if (negativeActivity == null)
            {
                bool selectExisting = await DisplayAlert(
                    "No Penalty Activity",
                    "You didn't create a penalty activity. Would you like to select an existing one?",
                    "Select Existing",
                    "Cancel");
                
                if (selectExisting)
                {
                    negativeActivity = await GetOrCreateNegativeActivityAsync(positiveActivity);
                    if (negativeActivity == null) return;
                }
                else
                {
                    return;
                }
            }
        }

        if (positiveActivity != null && negativeActivity != null)
        {
            // Create pending habit with frequency
            var conn = await _db.GetConnectionAsync();
            await conn.CreateTableAsync<NewHabit>();

            int daysToGraduate = _frequency switch
            {
                "Daily" => 7,
                "Weekly" => 4,
                "Monthly" => 3,
                _ => 7
            };

            var pendingHabits = await _newHabits.GetAllPendingHabitsAsync(_auth.CurrentUsername);
            int maxOrder = pendingHabits.Count > 0 ? pendingHabits.Max(h => h.PendingOrder) : 0;

            var newHabit = new NewHabit
            {
                Username = _auth.CurrentUsername,
                Game = positiveActivity.Game,
                HabitName = positiveActivity.Name,
                PositiveActivityId = positiveActivity.Id,
                NegativeActivityId = negativeActivity.Id,
                ConsecutiveDays = 0,
                DaysToGraduate = daysToGraduate,
                Frequency = _frequency,
                Status = "pending",
                PendingOrder = maxOrder + 1,
                PendingAddedDate = DateTime.UtcNow
            };

            await conn.InsertAsync(newHabit);

            await DisplayAlert("Added to Queue!",
                $"'{ActivityNameView.Text(positiveActivity)}' added to {_frequency.ToLower()} pending.\n\nActivate it when you have an available slot!",
                "OK");

            await LoadHabitsAsync();
        }
    }

    private async void OnAddHabitClicked(object? sender, EventArgs e)
    {
        var allGames = await _games.GetGamesAsync(_auth.CurrentUsername);
        if (allGames.Count == 0)
        {
            await DisplayAlert("No Games", "Please create a game first.", "OK");
            return;
        }

        string positiveChoice = await DisplayActionSheet(
            $"Add {_frequency} Habit - Select Positive Activity",
            "Cancel",
            null,
            "Select existing activity",
            "Create new activity");

        if (positiveChoice == "Cancel" || string.IsNullOrEmpty(positiveChoice))
            return;

        Activity? positiveActivity = null;
        Activity? negativeActivity = null;

        if (positiveChoice == "Select existing activity")
        {
            var selectionPage = new ActivitySelectionPage(_activities, _games, _auth.CurrentUsername, "Select Activity for Habit", negativeOnly: false);
            await Navigation.PushModalAsync(selectionPage);
            positiveActivity = await selectionPage.GetSelectedActivityAsync();
            if (positiveActivity == null) return;

            negativeActivity = await GetOrCreateNegativeActivityAsync(positiveActivity);
            if (negativeActivity == null) return;
        }
        else if (positiveChoice == "Create new activity")
        {
            string? selectedGameId = null;
            if (allGames.Count == 1)
            {
                selectedGameId = allGames[0].GameId;
            }
            else
            {
                var gameNames = allGames.Select(g => g.DisplayName).ToArray();
                string? gameChoice = await DisplayActionSheet("Select Game", "Cancel", null, gameNames);
                if (gameChoice == "Cancel" || string.IsNullOrEmpty(gameChoice)) return;
                selectedGameId = allGames.FirstOrDefault(g => g.DisplayName == gameChoice)?.GameId;
                if (selectedGameId == null) return;
            }
            
            positiveActivity = await ActivityCreationPage.CreateActivityModalAsync(
                Navigation, _auth, _activities, _games, selectedGameId);
            if (positiveActivity == null) return;
            
            await DisplayAlert("Now Create Penalty Activity",
                $"Great! '{ActivityNameView.Text(positiveActivity)}' created.\n\n" +
                "Now let's create the penalty activity for when you miss.\n\n" +
                "The name and image will be pre-filled for you.",
                "Continue");
            
            negativeActivity = await CreatePrefillledNegativeActivityAsync(positiveActivity);
            if (negativeActivity == null)
            {
                bool selectExisting = await DisplayAlert(
                    "No Penalty Activity",
                    "You didn't create a penalty activity. Would you like to select an existing one?",
                    "Select Existing",
                    "Cancel Habit Creation");
                
                if (selectExisting)
                {
                    negativeActivity = await GetOrCreateNegativeActivityAsync(positiveActivity);
                    if (negativeActivity == null) return;
                }
                else
                {
                    return;
                }
            }
        }

        if (positiveActivity != null && negativeActivity != null)
        {
            await CreateHabitFromActivitiesAsync(positiveActivity, negativeActivity);
        }
    }

    private async Task<Activity?> CreatePrefillledNegativeActivityAsync(Activity positiveActivity)
    {
        int absLevel = Math.Abs(positiveActivity.MeaningfulUntilLevel);
        
        string negativeName = $"{positiveActivity.Name} (Negative)";
        string negativeLevel = (-absLevel).ToString();
        string negativeImage = positiveActivity.ImagePath ?? "";
        string negativeCategory = "Negative";

        var activity = await ActivityCreationPage.CreateActivityModalAsync(
            Navigation, 
            _auth, 
            _activities, 
            _games, 
            positiveActivity.Game,
            prefillName: negativeName,
            prefillLevel: negativeLevel,
            prefillImage: negativeImage,
            prefillCategory: negativeCategory,
            isNegative: true,
            prefillIsImageOnly: true);

        return activity;
    }

    private async Task<Activity?> GetOrCreateNegativeActivityAsync(Activity positiveActivity)
    {
        string negativeChoice = await DisplayActionSheet(
            "Select Penalty Activity",
            "Cancel",
            null,
            "Select existing negative activity",
            "Create new negative activity");

        if (negativeChoice == "Cancel" || string.IsNullOrEmpty(negativeChoice))
            return null;

        if (negativeChoice == "Select existing negative activity")
        {
            var selectionPage = new ActivitySelectionPage(_activities, _games, _auth.CurrentUsername, "Select Penalty Activity", negativeOnly: true);
            await Navigation.PushModalAsync(selectionPage);
            return await selectionPage.GetSelectedActivityAsync();
        }
        else if (negativeChoice == "Create new negative activity")
        {
            return await CreatePrefillledNegativeActivityAsync(positiveActivity);
        }

        return null;
    }

    private async Task CreateHabitFromActivitiesAsync(Activity positive, Activity negative)
    {
        var conn = await _db.GetConnectionAsync();
        await conn.CreateTableAsync<NewHabit>();

        var availableSlots = await _newHabits.GetAvailableSlotsAsync(_auth.CurrentUsername, _frequency);
        System.Diagnostics.Debug.WriteLine($"[NEW HABIT PAGE] Available {_frequency} slots before create: {availableSlots}");
        
        if (availableSlots <= 0)
        {
            await DisplayAlert("No Slots", $"No {_frequency.ToLower()} allowance slots available. Complete an existing habit first!", "OK");
            return;
        }

        // Set days to graduate based on frequency
        int daysToGraduate = _frequency switch
        {
            "Daily" => 7,
            "Weekly" => 4,
            "Monthly" => 3,
            _ => 7
        };

        var newHabit = new NewHabit
        {
            Username = _auth.CurrentUsername,
            Game = positive.Game,
            HabitName = positive.Name,
            PositiveActivityId = positive.Id,
            NegativeActivityId = negative.Id,
            ConsecutiveDays = 0,
            DaysToGraduate = daysToGraduate,
            Frequency = _frequency,
            StartedAt = DateTime.UtcNow,
            Status = "active"
        };
        
        System.Diagnostics.Debug.WriteLine($"[NEW HABIT PAGE] Creating {_frequency} habit: {newHabit.HabitName}");
        
        await conn.InsertAsync(newHabit);
        
        System.Diagnostics.Debug.WriteLine($"[NEW HABIT PAGE] Habit inserted with ID: {newHabit.Id}");

        string unitText = _frequency switch
        {
            "Daily" => "days",
            "Weekly" => "weeks",
            "Monthly" => "months",
            _ => "days"
        };

        await DisplayAlert("Habit Created!",
            $"'{ActivityNameView.Text(positive)}' is now being tracked!\n\n" +
            $"📁 Game: {positive.Game}\n" +
            $"✅ Complete it: {positive.ExpGain:+#;-#;0} EXP\n" +
            $"❌ Miss it: {negative.ExpGain:+#;-#;0} EXP\n\n" +
            $"Complete {daysToGraduate} {unitText} to graduate!",
            "Let's go!");

        await LoadHabitsAsync();
    }

    private sealed class AllowanceChartDrawable : IDrawable
    {
        private readonly List<ChartDataPoint> _data;

        public AllowanceChartDrawable(List<ChartDataPoint> data)
        {
            _data = data;
        }

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            if (_data.Count == 0)
            {
                canvas.FontColor = AppColors.Get(ThemeKey.CardText2);
                canvas.FontSize = 13;
                canvas.DrawString("No allowance history", dirtyRect.Center.X, dirtyRect.Center.Y, HorizontalAlignment.Center);
                return;
            }

            float leftMargin = 34;
            float rightMargin = 12;
            float topMargin = 12;
            float bottomMargin = 28;
            float chartWidth = dirtyRect.Width - leftMargin - rightMargin;
            float chartHeight = dirtyRect.Height - topMargin - bottomMargin;
            if (chartWidth <= 0 || chartHeight <= 0)
                return;

            var data = _data
                .GroupBy(d => d.Date.Date)
                .Select(g => new ChartDataPoint { Date = g.Key, Value = g.Last().Value })
                .OrderBy(d => d.Date)
                .ToList();

            int minValue = 0;
            int maxValue = Math.Max(1, data.Max(d => d.Value) + 1);

            canvas.FillColor = AppColors.Get(ThemeKey.SecondarySurface);
            canvas.FillRectangle(leftMargin, topMargin, chartWidth, chartHeight);

            canvas.StrokeColor = AppColors.Get(ThemeKey.Separator);
            canvas.StrokeSize = 1;
            int gridLines = Math.Max(1, maxValue);
            for (int i = 0; i <= gridLines; i++)
            {
                float y = topMargin + chartHeight * i / gridLines;
                canvas.DrawLine(leftMargin, y, leftMargin + chartWidth, y);
            }

            canvas.StrokeColor = AppColors.Get(ThemeKey.DisabledButtonBackground);
            canvas.DrawLine(leftMargin, topMargin, leftMargin, topMargin + chartHeight);
            canvas.DrawLine(leftMargin, topMargin + chartHeight, leftMargin + chartWidth, topMargin + chartHeight);

            canvas.StrokeColor = AppColors.Get(ThemeKey.SuccessText);
            canvas.StrokeSize = 3;
            var path = new PathF();
            for (int i = 0; i < data.Count; i++)
            {
                float x = leftMargin + chartWidth * i / Math.Max(1, data.Count - 1);
                float y = topMargin + chartHeight - chartHeight * (data[i].Value - minValue) / Math.Max(1, maxValue - minValue);

                if (i == 0)
                    path.MoveTo(x, y);
                else
                {
                    path.LineTo(x, path.LastPoint.Y);
                    path.LineTo(x, y);
                }
            }
            canvas.DrawPath(path);

            canvas.FillColor = AppColors.Get(ThemeKey.SuccessText);
            for (int i = 0; i < data.Count; i++)
            {
                float x = leftMargin + chartWidth * i / Math.Max(1, data.Count - 1);
                float y = topMargin + chartHeight - chartHeight * (data[i].Value - minValue) / Math.Max(1, maxValue - minValue);
                canvas.FillCircle(x, y, 4);
            }

            canvas.FontColor = AppColors.Get(ThemeKey.CardText2);
            canvas.FontSize = 10;
            canvas.DrawString($"{maxValue}", 4, topMargin + 4, HorizontalAlignment.Left);
            canvas.DrawString("0", 4, topMargin + chartHeight - 2, HorizontalAlignment.Left);

            canvas.DrawString(data[0].Date.ToString("MMM d"), leftMargin, topMargin + chartHeight + 14, HorizontalAlignment.Left);
            canvas.DrawString(data[^1].Date.ToString("MMM d"), leftMargin + chartWidth, topMargin + chartHeight + 14, HorizontalAlignment.Right);
        }
    }
}
