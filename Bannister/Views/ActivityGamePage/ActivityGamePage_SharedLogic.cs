using Bannister.Models;
using Bannister.Services;
using Bannister.ViewModels;
using CommunityToolkit.Maui.Views;

namespace Bannister.Views;

/// <summary>
/// Partial class containing shared activity completion logic.
/// Both normal activities (via Calculate EXP) and streak cards (via direct click) use these methods.
/// 
/// UPDATE THIS FILE when adding new functionality that should apply to all activity completions.
/// </summary>
public partial class ActivityGamePage
{
    private ContextMenuOrderService? _contextMenuOrder;

    private ContextMenuOrderService GetContextMenuOrderService()
    {
        return _contextMenuOrder ??=
            Application.Current?.Handler?.MauiContext?.Services
                .GetService<ContextMenuOrderService>()
            ?? throw new InvalidOperationException(
                "ContextMenuOrderService is not registered.");
    }

    private async Task<(int totalExp, string bonusDetails, string? capReason, ExpCapBlock? capBlock)> ProcessActivityCompletionAsync(
        Activity activity, int displayedLevel, string logDescription)
    {
        var award = await ExpAwarder.Current.AwardAsync(
            _auth.CurrentUsername, activity, ExpAwardMode.StreakCard, GetActivityGameId(activity),
            displayedLevel, logDescription: logDescription,
            onZeroCountCompleted: PromptMoveCompletedZeroCountAsync, checkDragon: false);
        if (!award.Succeeded)
            throw new InvalidOperationException(award.FailureReason);

        return (award.ExpAwarded, award.BonusDetails, award.CapReason, award.CapBlock);
    }

    private async Task PromptMoveCompletedZeroCountAsync(Activity activity)
    {
        if (activity.ZeroCountCompletedAt == null ||
            !string.Equals(activity.Category, "Misc", StringComparison.OrdinalIgnoreCase))
            return;

        var sameGameActivities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, activity.Game);
        var existingCategories = sameGameActivities
            .Select(a => a.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Where(c => !string.Equals(c, "Zero Counts", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(c, "Misc", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var buttons = new List<string>();
        buttons.AddRange(existingCategories);
        buttons.Add("Type new category");
        buttons.Add("Keep in Misc");

        var choice = await TextFlagPrompt.ChooseAsync(this,
            "Move to which category?", buttons, ActivityNameView.Create(this, activity));

        if (choice == null || choice == "Cancel" || choice == "Keep in Misc")
            return;

        if (choice == "Type new category")
        {
            var typed = (await TextFlagPrompt.ShowAsync(this,
                "New category", "Category name", "", "", false, showFlag: false))?.Text;

            if (string.IsNullOrWhiteSpace(typed))
                return;

            activity.Category = typed.Trim();
        }
        else
        {
            activity.Category = choice;
        }

        await _activities.UpdateActivityAsync(activity);
    }

    /// <summary>
    /// Shows the unified context menu for any activity (normal or streak container).
    /// This is the SINGLE SOURCE OF TRUTH for context menu options.
    /// </summary>
    /// <param name="activity">The activity to show menu for</param>
    /// <param name="isStreakAttempt">True if this is being called from a streak attempt card</param>
    /// <param name="attemptVM">Optional: the streak attempt VM if applicable</param>
    private async Task ShowUnifiedContextMenu(Activity activity, bool isStreakAttempt = false, StreakAttemptViewModel? attemptVM = null)
    {
        string notesOption = !string.IsNullOrEmpty(activity.Notes)
            ? "📝 Edit Notes"
            : "📝 Add Notes";
        string imageOnlyOpt = activity.IsImageOnly
            ? " Image Only: ON (tap to disable)"
            : " Image Only: OFF (tap to enable)";
        string publicOpt = activity.ActivityVisibility switch
        {
            1 => " Visibility: Public",
            2 => " Visibility: Both",
            _ => " Visibility: Private"
        };

        var optionMap = new Dictionary<string, string>
        {
            ["edit_activity"]      = "✏️ Edit Activity",
            ["edit_category"]      = "Edit Category",
            ["set_multiplier"]     = $"Set Multiplier (current: x{activity.Multiplier})",
            ["applied_x_times"]    = "Applied X Times (one-time)",
            ["update_streak"]      = "Update Streak Values",
            ["times_completed"]    = $"Times Completed: {activity.TimesCompleted}",
            ["add_edit_notes"]     = notesOption,
            ["edit_image_idea"]    = string.IsNullOrWhiteSpace(activity.ImageIdea)
                ? " Add Image Idea"
                : $" Edit Image Idea: {activity.ImageIdea[..Math.Min(30, activity.ImageIdea.Length)]}...",
            ["duplicate_negative"] = "Duplicate as Negative",
            ["manual_priority"]    = "Set Manual Priority",
            ["auto_award"]         = "Set Auto-Award",
            ["move_game"]          = " Move to Another Game",
            ["assign_grouping"]    = " Assign to Grouping",
            ["disable"]            = "⏸️ Disable Activity",
            ["remove"]             = "️ Remove Activity",
            ["public_toggle"]      = publicOpt,
            ["dev_edit"]           = " Dev Edit",
        };

        var orderedKeys = await GetContextMenuOrderService()
            .GetOrderedKeysAsync(_auth.CurrentUsername);

        var options = new List<string>();
        foreach (var key in orderedKeys)
        {
            if (optionMap.TryGetValue(key, out var label))
                options.Add(label);
        }
        int publicOptIndex = options.IndexOf(publicOpt);
        if (publicOptIndex >= 0)
            options.Insert(publicOptIndex, imageOnlyOpt);
        else
            options.Add(imageOnlyOpt);
        if (!options.Contains(" Dev Edit"))
            options.Add(" Dev Edit");

        // Add streak attempt-specific options
        if (isStreakAttempt && attemptVM != null)
        {
            if (attemptVM.IsActive)
            {
                options.Add("✏️ Edit Attempt Days");
                options.Add(" Edit Start Date");
                if (await HasPreviousEndedAttemptAsync(attemptVM))
                {
                    options.Add("Delete This Attempt and Restart Previous");
                }
            }
            else
            {
                options.Add("✏️ Edit Attempt Days");
                options.Add(" Edit Date Range");
                options.Add(" Reactivate Streak");
            }
            options.Add("️ Delete This Attempt");
        }

        var popup = new ActivityContextMenuPopup(this, activity, options,
            isStreakAttempt ? attemptVM?.Name : null);
        string? action =
            await popup.GetResultAsync();

        if (action == null) return;

        // Handle actions - find matching ActivityGameViewModel if needed for some operations
        var activityVM = _allActivities?.FirstOrDefault(vm => vm.Activity.Id == activity.Id);

        if (action == "✏️ Edit Activity")
        {
            var editPage = new EditActivityPage(_auth, _activities, _game!.GameId, activity);
            await Navigation.PushModalAsync(editPage);
            await RefreshActivitiesAsync();
        }
        else if (action == "Edit Category")
        {
            await HandleEditCategory(activity, activityVM);
        }
        else if (action.StartsWith("Set Multiplier"))
        {
            var multiplierPage = new SetMultiplierPage(activity);
            await Navigation.PushModalAsync(multiplierPage);

            var result = await multiplierPage.WaitForResultAsync();
            if (result.HasValue)
            {
                activity.Multiplier = result.Value;
                await _activities.UpdateActivityAsync(activity);
                activityVM?.UpdateActivity(activity);
                await RefreshActivitiesAsync();
            }
        }
        else if (action.StartsWith("Applied X Times"))
        {
            try { await HandleAppliedXTimes(activity, activityVM, isStreakAttempt, attemptVM); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Repeated activity completion failed: {ex}");
                await DisplayAlert("Activity completion failed", ex.Message, "OK");
            }
        }
        else if (action == "Update Streak Values")
        {
            await HandleUpdateStreakValues(activity, activityVM, attemptVM);
        }
        else if (action.StartsWith("Times Completed"))
        {
            await HandleEditTimesCompleted(activity, activityVM);
        }
        else if (action.Contains("Notes"))
        {
            await HandleEditNotes(activity, activityVM);
        }
        else if (action.StartsWith(" Add Image Idea") ||
                 action.StartsWith(" Edit Image Idea:"))
        {
            await HandleEditImageIdea(activity, activityVM);
        }
        else if (action == " Dev Edit")
        {
            await HandleDevEditAsync(activity);
        }
        else if (action == "Duplicate as Negative")
        {
            await HandleDuplicateAsNegative(activity);
        }
        else if (action == "Set Manual Priority")
        {
            await HandleSetManualPriority(activity, activityVM);
        }
        else if (action == "Set Auto-Award")
        {
            var autoAwardPage = new SetAutoAwardPage(activity);
            await Navigation.PushModalAsync(autoAwardPage);

            var result = await autoAwardPage.WaitForResultAsync();
            if (result)
            {
                await _activities.UpdateActivityAsync(activity);
                activityVM?.UpdateActivity(activity);
                await RefreshActivitiesAsync();
                await DisplayAlert("Success", "Auto-award configured for this activity.", "OK");
            }
        }
        else if (action == "✏️ Edit Attempt Days" && attemptVM != null)
        {
            await EditAttemptDays(attemptVM);
        }
        else if ((action == " Edit Start Date" || action == " Edit Date Range") && attemptVM != null)
        {
            await EditAttemptDates(attemptVM);
        }
        else if (action == "Delete This Attempt and Restart Previous" && attemptVM != null)
        {
            await DeleteAttemptAndRestartPrevious(attemptVM);
        }
        else if (action == "️ Delete This Attempt" && attemptVM != null)
        {
            await DeleteAttempt(attemptVM);
        }
        else if (action == " Reactivate Streak" && attemptVM != null)
        {
            await ReactivateAttempt(attemptVM);
        }
        else if (action == " Move to Another Game")
        {
            await HandleMoveToAnotherGame(activity);
        }
        else if (action == " Assign to Grouping")
        {
            await HandleAssignToGrouping(activity);
        }
        else if (action == "⏸️ Disable Activity")
        {
            bool confirm = await ConfirmForActivityAsync(activity, "Disable Activity",
                "This will hide the activity. You can restore it later from Manage Activities.", "Disable");

            if (confirm)
            {
                await _activities.BlankActivityAsync(activity.Id);
                await LoadCategoriesAsync();
                await RefreshActivitiesAsync();
            }
        }
        else if (action == "️ Remove Activity")
        {
            bool confirm = await ConfirmForActivityAsync(activity, "Remove Activity",
                "This will reset ALL data for this activity. This cannot be undone!", "Remove");

            if (confirm)
            {
                bool doubleConfirm = await ConfirmForActivityAsync(activity, "Are you sure?",
                    "All data for this activity will be lost.", "Yes, Remove It");

                if (doubleConfirm)
                {
                    await _activities.ResetActivityToDefaultsAsync(activity.Id);
                    await LoadCategoriesAsync();
                    await RefreshActivitiesAsync();
                }
            }
        }
        else if (action == " Visibility: Public" ||
                 action == " Visibility: Both" ||
                 action == " Visibility: Private")
        {
            string[] visOptions =
            {
                " Public",
                " Private",
                " Both"
            };
            string? vis = await TextFlagPrompt.ChooseAsync(this, "Set visibility",
                visOptions, ActivityNameView.Create(this, activity));
            if (vis == null || vis == "Cancel") return;
            activity.ActivityVisibility = vis switch
            {
                " Public" => 1,
                " Both"   => 2,
                _          => 0
            };
            activity.VisibilityMigrated = true;
            activity.VisibilityChangedAt = DateTime.UtcNow;
            await _activities.UpdateActivityAsync(activity);
            string visLabel = activity.ActivityVisibility switch
            {
                1 => "Public",
                2 => "Both (all modes)",
                _ => "Private"
            };
            await DisplayAlert("Visibility Set", $"Activity visibility: {visLabel}.", "OK");
            await RefreshActivitiesAsync();
        }
        else if (action == " Image Only: ON (tap to disable)" ||
                 action == " Image Only: OFF (tap to enable)")
        {
            activity.IsImageOnly = !activity.IsImageOnly;
            await _activities.UpdateActivityAsync(activity);
            if (activity.IsImageOnly &&
                string.IsNullOrWhiteSpace(activity.Notes))
            {
                bool addNote = await DisplayAlert(
                    "Add Private Label?",
                    "Image Only mode is on. Would you like to " +
                    "copy the activity name to Notes as a " +
                    "private reminder?",
                    "Yes, copy name to notes", "Skip");
                if (addNote)
                {
                    activity.Notes = activity.Name;
                    await _activities.UpdateActivityAsync(activity);
                }
            }
            await RefreshActivitiesAsync();
        }
    }

    private async Task HandleDevEditAsync(Activity activity)
    {
        try
        {
            var conn = await _db.GetConnectionAsync();
            var activities = await conn.QueryAsync<Activity>(
                "SELECT * FROM game_activities WHERE Id = ?",
                activity.Id);
            var json = System.Text.Json.JsonSerializer.Serialize(
                activities.FirstOrDefault());
            string prompt =
                $"Here is the full current data for Activity ID {activity.Id}:\n" +
                $"{json}\n\n" +
                "Describe what you want changed and return ONLY:\n" +
                "SET column = value, column2 = value2\n\n" +
                $"The app will run: UPDATE game_activities SET <your clause> WHERE Id = {activity.Id}\n" +
                "Return nothing else — no explanation, no WHERE clause.";

            await Clipboard.SetTextAsync(prompt);
            await DisplayAlert("Dev Edit Prompt Copied",
                "The activity data prompt was copied. Paste the SET clause returned by your LLM.", "OK");

            var inputPage = new SqlInputPage();
            await Navigation.PushModalAsync(inputPage);
            string? setClause = await inputPage.WaitForResultAsync();
            if (string.IsNullOrWhiteSpace(setClause)) return;

            setClause = setClause.Trim();
            if (!setClause.StartsWith("SET ", StringComparison.OrdinalIgnoreCase))
            {
                await DisplayAlert("Invalid Dev Edit",
                    "The response must start with SET.", "OK");
                return;
            }

            await conn.ExecuteAsync(
                $"UPDATE game_activities {setClause} WHERE Id = ?",
                activity.Id);
            await RefreshActivitiesAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Dev Edit Error", ex.Message, "OK");
        }
    }

    #region Unified Context Menu Helper Methods

    private async Task HandleAppliedXTimes(Activity activity, ActivityGameViewModel? activityVM, bool isStreakAttempt, StreakAttemptViewModel? attemptVM)
    {
        string? result = await PromptForActivityAsync(activity, "Applied How Many Times?",
            isStreakAttempt
                ? "Enter the number of times this activity was done. Each will be processed separately."
                : "Enter the number of times this activity was done today. This one-time multiplier won't be saved.",
            "1", numeric: true);

        if (!string.IsNullOrEmpty(result) && int.TryParse(result, out int times))
        {
            if (times > 0 && times <= 999)
            {
                if (isStreakAttempt && attemptVM != null)
                {
                    // For streak containers, apply multiple times immediately
                    int totalExp = 0;
                    var capReasons = new HashSet<string>(StringComparer.Ordinal);
                    var blockedAwards = new List<(Activity Activity, ExpCapBlock Block)>();
                    var setupBefore = await CaptureEscalationSetupStateAsync();
                    await using (times > 1 ? ExpAwarder.Current.BeginBatch() : null)
                    {
                        for (int i = 0; i < times; i++)
                        {
                            var (earnedExp, _, capReason, capBlock) = await ProcessActivityCompletionAsync(
                                activity,
                                attemptVM.CurrentLevel,
                                $"{activity.Name} (Batch {i + 1}/{times})");
                            totalExp += earnedExp;
                            if (capBlock != null) blockedAwards.Add((activity, capBlock));
                            else if (!string.IsNullOrWhiteSpace(capReason))
                                capReasons.Add(capReason);
                        }
                    }

                    await SaveLastCalculatedAsync(activity);
                    await RefreshExpAsync();
                    await RefreshActivitiesAsync();

                    if (blockedAwards.Count > 0)
                        await ShowBlockedAwardsAsync(blockedAwards, $"Recorded {times} times. {totalExp:N0} EXP added.");
                    else
                        await DisplayAlert("Applied!",
                            $"Recorded {times} times.\n+{totalExp} EXP total." +
                            (capReasons.Count > 0 ? $"\n\n{string.Join("\n", capReasons)}" : ""),
                            "OK");
                    await CheckTierCrossingAsync();
                    await CheckEscalationSetupAfterAwardAsync(setupBefore);
                }
                else if (activityVM != null)
                {
                    // For normal activities, set temporary multiplier
                    activityVM.TemporaryMultiplier = times;

                    if (!activityVM.IsSelected)
                    {
                        activityVM.IsSelected = true;
                    }

                    await DisplayAlert("Temporary Multiplier Set",
                        $"This activity will be applied {times} times for the next calculation only.\n\nIt has been selected for you.", "OK");
                }
            }
            else
            {
                await DisplayAlert("Invalid", "Please enter a number between 1 and 999", "OK");
            }
        }
    }

    private async Task HandleUpdateStreakValues(Activity activity, ActivityGameViewModel? activityVM, StreakAttemptViewModel? attemptVM)
    {
        var completion = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;

        var cardStack = new VerticalStackLayout
        {
            Spacing = 10
        };
        var header = new VerticalStackLayout { Spacing = 4 };
        header.Children.Add((new Label
        {
            Text = "Update Streak Values",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        header.Children.Add(ActivityNameView.Create(this, activity));

        Editor? attemptEntry = null;
        if (attemptVM != null)
        {
            cardStack.Children.Add((new Label
            {
                Text = "Attempt Days",
                FontSize = 13
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
            attemptEntry = new Editor
            {
                Text = attemptVM.DaysAchieved.ToString(),
                Keyboard = Keyboard.Numeric,
                MinimumHeightRequest = 48,
                Placeholder = "Attempt days"
            };
            cardStack.Children.Add(attemptEntry);
        }

        cardStack.Children.Add((new Label
        {
            Text = "Habit Streak",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        var habitEntry = new Editor
        {
            Text = activity.HabitStreak.ToString(),
            Keyboard = Keyboard.Numeric,
            MinimumHeightRequest = 48,
            Placeholder = "Habit streak"
        };
        cardStack.Children.Add(habitEntry);

        cardStack.Children.Add((new Label
        {
            Text = "Display Day Streak",
            FontSize = 13
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        var displayEntry = new Editor
        {
            Text = activity.DisplayDayStreak.ToString(),
            Keyboard = Keyboard.Numeric,
            MinimumHeightRequest = 48,
            Placeholder = "Display day streak"
        };
        cardStack.Children.Add(displayEntry);

        var cancelButton = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        var saveButton = (new Button
        {
            Text = "Save",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var buttons = new HorizontalStackLayout
        {
            Spacing = 10,
            Children = { cancelButton, saveButton }
        };
        cancelButton.Clicked += (_, _) =>
        {
            popup?.Close();
            completion.TrySetResult(false);
        };

        saveButton.Clicked += async (_, _) =>
        {
            int parsedAttemptDays = 0;
            if (attemptVM != null &&
                (attemptEntry == null ||
                 !int.TryParse(attemptEntry.Text?.ReplaceLineEndings("\n"), out parsedAttemptDays) ||
                 parsedAttemptDays < 0))
            {
                await DisplayAlert("Invalid", "Please enter a valid attempt day count (0 or greater).", "OK");
                return;
            }

            if (!int.TryParse(habitEntry.Text?.ReplaceLineEndings("\n"), out int newHabitStreak) ||
                newHabitStreak < 0 ||
                !int.TryParse(displayEntry.Text?.ReplaceLineEndings("\n"), out int newDisplayStreak) ||
                newDisplayStreak < 0)
            {
                await DisplayAlert("Invalid", "Please enter whole numbers of 0 or higher.", "OK");
                return;
            }

            if (attemptVM != null &&
                attemptEntry != null &&
                parsedAttemptDays != attemptVM.DaysAchieved)
            {
                var attempt = attemptVM.GetAttempt();
                attempt.DaysAchieved = parsedAttemptDays;
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(attempt);
            }

            activity.HabitStreak = newHabitStreak;
            activity.DisplayDayStreak = newDisplayStreak;
            if (activity.ShowStreakAsDaysSinceStarted)
            {
                activity.CurrentStreakStartedAt = newDisplayStreak > 0
                    ? DateTime.Today.AddDays(-(newDisplayStreak - 1))
                    : null;
            }
            if (newDisplayStreak > 0)
                activity.LastDisplayDayUsed = DateTime.UtcNow.Date;
            else
                activity.AutoSuggestThreshold = 30;

            await _activities.UpdateActivityAsync(activity);
            activityVM?.UpdateActivity(activity);
            if (activityVM != null)
                activityVM.DisplayDayStreak = newDisplayStreak;

            popup?.Close();
            completion.TrySetResult(true);

            await DisplayAlert(
                "Updated",
                $"Habit streak: {activity.HabitStreak}\nDisplay day streak: {activity.DisplayDayStreak}",
                "OK");
            await RefreshActivitiesAsync();
        };

        popup = ViewportPopup.Show(this, cardStack, buttons, header, 500, 620);
        await completion.Task;
    }

    private async Task HandleEditTimesCompleted(Activity activity, ActivityGameViewModel? activityVM)
    {
        string? result = await PromptForActivityAsync(activity, "Times Completed",
            $"Current: {activity.TimesCompleted}\n\nThis increases when the activity is completed, even if EXP is capped.",
            activity.TimesCompleted.ToString(), numeric: true);

        if (!string.IsNullOrEmpty(result) && int.TryParse(result, out int newCount) && newCount >= 0)
        {
            activity.TimesCompleted = newCount;
            await _activities.UpdateActivityAsync(activity);
            if (activityVM != null)
            {
                activityVM.TimesCompleted = newCount;
            }
            await DisplayAlert("Updated", $"Times completed: {newCount}", "OK");
            await RefreshActivitiesAsync();
        }
    }

    private async Task HandleEditNotes(Activity activity, ActivityGameViewModel? activityVM)
    {
        string? result = await PromptForActivityAsync(activity, "Notes",
            "Enter notes for this activity:", activity.Notes ?? "");

        if (result != null) // Allow empty to clear notes
        {
            activity.Notes = result;
            await _activities.UpdateActivityAsync(activity);
            activityVM?.UpdateActivity(activity);
            await DisplayAlert("Saved", "Notes updated.", "OK");
            await RefreshActivitiesAsync();
        }
    }

    private async Task HandleDuplicateAsNegative(Activity activity)
    {
        string negativeName = $"{activity.Name} (Negative)";
        string encodedName = Uri.EscapeDataString(negativeName);
        string encodedImage = Uri.EscapeDataString(activity.ImagePath ?? "");
        string encodedCategory = Uri.EscapeDataString("Negative");

        var queryParams = $"addactivity?gameId={_game!.GameId}&prefillName={encodedName}&prefillLevel=-500&prefillImage={encodedImage}&prefillCategory={encodedCategory}&isNegative=true&noHabitTarget=true";
        if (activity.IsImageOnly) queryParams += "&prefillImageOnly=true";

        if (activity.StartDate.HasValue)
        {
            queryParams += $"&prefillStartDate={activity.StartDate.Value:o}";
        }

        if (activity.EndDate.HasValue)
        {
            queryParams += $"&prefillEndDate={activity.EndDate.Value:o}";
        }

        await Shell.Current.GoToAsync(queryParams);
    }

    private async Task HandleEditImageIdea(
        Activity activity,
        ActivityGameViewModel? activityVM)
    {
        string? result = await PromptForActivityAsync(activity, "Image Idea",
            "Describe what image should represent this activity:", activity.ImageIdea ?? "");
        if (result == null) return;
        activity.ImageIdea = result.Trim();
        await _activities.UpdateActivityAsync(activity);
        activityVM?.UpdateActivity(activity);
        await RefreshActivitiesAsync();
    }

    private async Task HandleSetManualPriority(Activity activity, ActivityGameViewModel? activityVM)
    {
        string? result = await PromptForActivityAsync(activity, "Set Manual Priority",
            "Lower numbers show first. Leave blank to clear.",
            activity.ManualPriority?.ToString() ?? "", numeric: true);

        if (result == null)
        {
            return;
        }

        int? newPriority = null;
        if (!string.IsNullOrWhiteSpace(result))
        {
            if (!int.TryParse(result.Trim(), out int parsedPriority) || parsedPriority <= 0)
            {
                await DisplayAlert("Invalid Priority", "Priority must be a positive number or blank.", "OK");
                return;
            }

            newPriority = parsedPriority;
        }

        activity.ManualPriority = newPriority;
        await _activities.UpdateActivityAsync(activity);
        activityVM?.UpdateActivity(activity);
        await RefreshActivitiesAsync();
    }

private async Task HandleEditCategory(Activity activity, ActivityGameViewModel? activityVM)
{
    const string newCategoryOption = "+ New Category...";

    // Aggregate categories from real activities in THIS game only.
    // Do NOT use ActivityService.GetCategoriesAsync — it appends hardcoded defaults
    // (Misc, Food, Exercise, Learning, Health) even when the current game has none of them.
    var gameActivities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, GetActivityGameId(activity));
    var categories = gameActivities
        .Select(a => a.Category ?? "Misc")
        .Where(c => !string.IsNullOrWhiteSpace(c))
        .Where(c => !c.Equals("Auto", StringComparison.OrdinalIgnoreCase)
                 && !c.Equals("Expired", StringComparison.OrdinalIgnoreCase)
                 && !c.Equals("Stale", StringComparison.OrdinalIgnoreCase))
        .GroupBy(c => c.ToLowerInvariant())
        .Select(g => g.First())  // preserve first-occurrence casing
        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
        .ToList();

    categories.Add(newCategoryOption);

    var hiddenCategoryNames = gameActivities.Where(item => item.IsImageOnly)
        .Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var displayCategories = categories.Select((name, index) =>
        hiddenCategoryNames.Contains(name) ? $"🔒 Private activity category #{index + 1}" : name).ToList();
    string? selectedDisplay = await TextFlagPrompt.ChooseAsync(this,
        "Select category", displayCategories, ActivityNameView.Create(this, activity));
    int selectedIndex = selectedDisplay == null ? -1 : displayCategories.IndexOf(selectedDisplay);
    string? selected = selectedIndex < 0 ? null : categories[selectedIndex];

        if (string.IsNullOrEmpty(selected) || selected == "Cancel")
        {
            return;
        }

        string targetCategory;
        if (selected == newCategoryOption)
        {
            string? newCategory = (await TextFlagPrompt.ShowAsync(this,
                "New Category", "Category name", "", "", false, showFlag: false))?.Text;

            if (string.IsNullOrWhiteSpace(newCategory))
            {
                return;
            }

            targetCategory = newCategory.Trim();
        }
        else
        {
            targetCategory = selected.Trim();
        }

        if (string.IsNullOrWhiteSpace(targetCategory) ||
            string.Equals(activity.Category, targetCategory, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        activity.Category = targetCategory;
        await _activities.UpdateActivityAsync(activity);
        activityVM?.UpdateActivity(activity);
        await LoadCategoriesAsync();
        await RefreshActivitiesAsync();
    }

    private async Task HandleMoveToAnotherGame(Activity activity)
    {
        // Get all games for this user
        var allGames = await _games.GetGamesAsync(_auth.CurrentUsername);

        // Filter out the current game
        var otherGames = allGames.Where(g => g.GameId != _game!.GameId).ToList();

        if (otherGames.Count == 0)
        {
            await DisplayAlert("No Other Games", "You don't have any other games to move this activity to.", "OK");
            return;
        }

        // Show game selection
        var gameOptions = otherGames.Select(g => $"🎮 {g.DisplayName}").ToArray();
        string selectedGame = await DisplayActionSheet(
            "Move to which game?",
            "Cancel",
            null,
            gameOptions);

        if (string.IsNullOrEmpty(selectedGame) || selectedGame == "Cancel") return;

        // Find the selected game
        string selectedGameName = selectedGame.Replace("🎮 ", "");
        var targetGame = otherGames.FirstOrDefault(g => g.DisplayName == selectedGameName);
        if (targetGame == null) return;

        // Get categories from the target game
        var targetActivities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, targetGame.GameId);
        var targetCategories = targetActivities
            .Where(a => a.IsActive)
            .Select(a => a.Category)
            .Distinct()
            .OrderBy(c => c)
            .ToList();

        var hiddenCategories = targetActivities.Where(item => item.IsImageOnly)
            .Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (activity.IsImageOnly) hiddenCategories.Add(activity.Name);
        var categoryOptions = new List<string>();
        var categoryValues = new Dictionary<string, string>();
        void AddCategoryOption(string category, bool keepCurrent)
        {
            string display = hiddenCategories.Contains(category)
                ? $"🔒 Private activity category #{categoryOptions.Count + 1}"
                : $"📁 {category}";
            if (keepCurrent) display += " (keep current)";
            categoryOptions.Add(display);
            categoryValues[display] = category;
        }
        AddCategoryOption(activity.Category, true);
        foreach (var cat in targetCategories.Where(c => c != activity.Category))
            AddCategoryOption(cat, false);
        const string newCategoryOption = "✏️ Enter new category...";
        categoryOptions.Add(newCategoryOption);

        string? selectedCategory = await TextFlagPrompt.ChooseAsync(this,
            $"Category in '{targetGame.DisplayName}'?", categoryOptions,
            ActivityNameView.Create(this, activity));

        if (string.IsNullOrEmpty(selectedCategory) || selectedCategory == "Cancel") return;

        string targetCategory;

        if (selectedCategory == newCategoryOption)
        {
            string? newCategory = (await TextFlagPrompt.ShowAsync(this, "New Category",
                $"Category name for '{targetGame.DisplayName}'", "", "", false,
                showFlag: false))?.Text;

            if (string.IsNullOrWhiteSpace(newCategory)) return;
            targetCategory = newCategory.Trim();
        }
        else
        {
            targetCategory = categoryValues[selectedCategory];
        }

        string safeTargetCategory = hiddenCategories.Contains(targetCategory)
            ? "🔒 Private activity category" : targetCategory;

        // Confirm the move
        bool confirm = await ConfirmForActivityAsync(activity,
            "Move Activity?",
            "Move this activity to:\n\n" +
            $"Game: {targetGame.DisplayName}\n" +
            $"Category: {safeTargetCategory}\n\n" +
            "The activity will be removed from this game.",
            "Move");

        if (!confirm) return;

        // Save current category before moving
        string currentCategoryName = null;
        if (_navigableCategories.Count > 0 && _currentCategoryIndex >= 0 && _currentCategoryIndex < _navigableCategories.Count)
        {
            currentCategoryName = _navigableCategories[_currentCategoryIndex];
        }

        // Perform the move - update the activity's game and category
        activity.Game = targetGame.GameId;
        activity.Category = targetCategory;
        await _activities.UpdateActivityAsync(activity);

        await DisplayAlert("Moved!",
            $"Activity moved to '{targetGame.DisplayName}' in category '{safeTargetCategory}'.", "OK");

        // Refresh the current view
        await LoadCategoriesAsync();

        // Restore the category index if the category still exists
        if (!string.IsNullOrEmpty(currentCategoryName))
        {
            int restoredIndex = _navigableCategories.IndexOf(currentCategoryName);
            if (restoredIndex >= 0)
            {
                _currentCategoryIndex = restoredIndex;
                UpdateCategoryDisplay();
            }
            // If category no longer exists (was the only activity), stay at index 0
        }

        await RefreshActivitiesAsync();
    }

    private async Task HandleAssignToGrouping(Activity activity)
    {
        if (_groupingService == null) return;
        if (_db.IsReadOnly)
        {
            ReadOnlyModeNotifier.ShowBlockedWriteMessage();
            return;
        }

        var groupingMode = _privacyMode.GetDisplayMode(_auth.CurrentUsername);
        var groupings = (await _groupingService.GetGroupingsAsync(_auth.CurrentUsername))
            .Where(grouping => ActivityDisplayRules.IsVisible(grouping, groupingMode)).ToList();

        int? selectedGroupingId = await ShowGroupingSelectionModalAsync(activity, groupings);
        if (selectedGroupingId == null) return;

        if (selectedGroupingId == -1)
        {
            var choice = await TextFlagPrompt.ShowAsync(this, "New Grouping",
                "Grouping name", "", "Private", false);
            string? name = choice?.Text;

            if (!string.IsNullOrWhiteSpace(name))
            {
                var newGrouping = await _groupingService.CreateGroupingAsync(
                    _auth.CurrentUsername, name, choice!.Value.Flag);
                await _groupingService.AddActivityToGroupingAsync(newGrouping.Id, activity.Id);
                await DisplayAlert("Added", $"Activity added to '{name}'.", "OK");
            }
            return;
        }

        var selectedGrouping = groupings.FirstOrDefault(g => g.Id == selectedGroupingId.Value);
        if (selectedGrouping == null) return;

        bool currentlyIn = await _groupingService.IsActivityInGroupingAsync(selectedGrouping.Id, activity.Id);

        if (currentlyIn)
        {
            await _groupingService.RemoveActivityFromGroupingAsync(selectedGrouping.Id, activity.Id);
            await DisplayAlert("Removed", $"Activity removed from '{selectedGrouping.Name}'.", "OK");
        }
        else
        {
            await _groupingService.AddActivityToGroupingAsync(selectedGrouping.Id, activity.Id);
            await DisplayAlert("Added", $"Activity added to '{selectedGrouping.Name}'.", "OK");
        }
    }

    private async Task<int?> ShowGroupingSelectionModalAsync(Activity activity, List<ActivityGrouping> groupings)
    {
        var completion = new TaskCompletionSource<int?>();
        ViewportPopupHandle? popup = null;

        void Complete(int? result)
        {
            if (completion.Task.IsCompleted) return;
            popup?.Close();
            completion.SetResult(result);
        }

        var listStack = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(0, 4, 0, 0)
        };

        foreach (var grouping in groupings)
        {
            bool isIn = await _groupingService!.IsActivityInGroupingAsync(grouping.Id, activity.Id);
            listStack.Children.Add(BuildGroupingSelectionRow(
                isIn ? "✓" : "+",
                (ActivityDisplayRules.EffectiveVisibility(grouping) == 0 ? "🔒 " : "") + grouping.Name,
                isIn ? "Tap to remove from this grouping" : "Tap to add to this grouping",
                isIn ? ThemeKey.SuccessBackground : ThemeKey.SecondarySurface,
                isIn ? ThemeKey.SuccessText : ThemeKey.HighlightVioletText,
                () => { Complete(grouping.Id); return Task.CompletedTask; }));
        }

        listStack.Children.Add(BuildGroupingSelectionRow(
            "+",
            "Create New Grouping",
            "Add this activity to a new custom group",
            ThemeKey.HighlightYellow,
            ThemeKey.WarningButtonBackground,
            () => { Complete(-1); return Task.CompletedTask; }));

        var doneButton = (new Button
        {
            Text = "Done",
            CornerRadius = 8,
            HeightRequest = 40,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        doneButton.Clicked += (_, _) => Complete(null);

        var content = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                (new Label
                {
                    Text = "Groupings for",
                    FontSize = 13
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true),
                ActivityNameView.Create(this, activity),
                (new BoxView
                {
                    HeightRequest = 1,
                    Margin = new Thickness(0, 4)
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator),
                listStack
            }
        };

        popup = ViewportPopup.Show(this, content, doneButton, null, 620, 760);
        return await completion.Task;
    }

    private static Frame BuildGroupingSelectionRow(
        string icon,
        string title,
        string subtitle,
        ThemeKey backgroundColor,
        ThemeKey iconColor,
        Func<Task> onTap)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = 32 },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 10
        };

        var iconLabel = (new Label
        {
            Text = icon,
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, iconColor, ThemeKey.PageText1, classifyPageText: true);
        Grid.SetColumn(iconLabel, 0);
        row.Children.Add(iconLabel);

        var textStack = new VerticalStackLayout { Spacing = 2 };
        textStack.Children.Add((new Label
        {
            Text = title,
            FontSize = 14,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));
        textStack.Children.Add((new Label
        {
            Text = subtitle,
            FontSize = 11,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
        Grid.SetColumn(textStack, 1);
        row.Children.Add(textStack);

        var frame = (new Frame
        {
            Padding = new Thickness(10, 8),
            CornerRadius = 8,
            HasShadow = false,
            Content = row
        }).ThemeColor(VisualElement.BackgroundColorProperty, backgroundColor).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
        frame.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () => await onTap())
        });

        return frame;
    }

    #endregion

    private Task<bool> ConfirmForActivityAsync(Activity activity, string title,
        string message, string confirmText)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var header = new VerticalStackLayout { Spacing = 4 };
        header.Children.Add((new Label { Text = title, FontSize = 18 })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        header.Children.Add(ActivityNameView.Create(this, activity));
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var confirm = (new Button { Text = confirmText })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(cancel);
        footer.Children.Add(confirm);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(false); };
        confirm.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(true); };
        popup = ViewportPopup.Show(this,
            (new Label { Text = message, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
            footer, header, 540, 480);
        return result.Task;
    }

    private Task<string?> PromptForActivityAsync(Activity activity, string title,
        string message, string initialValue = "", bool numeric = false)
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var header = new VerticalStackLayout { Spacing = 4 };
        header.Children.Add((new Label { Text = title, FontSize = 18 })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        header.Children.Add(ActivityNameView.Create(this, activity));
        var editor = (new Editor { Text = initialValue, Keyboard = numeric ? Keyboard.Numeric : Keyboard.Default,
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 64,
            MaximumHeightRequest = 180 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add((new Label { Text = message, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        body.Children.Add(editor);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var save = (new Button { Text = "OK" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(null); };
        save.Clicked += (_, _) =>
        {
            popup?.Close();
            result.TrySetResult((editor.Text ?? "").ReplaceLineEndings("\n"));
        };
        popup = ViewportPopup.Show(this, body, footer, header, 540, 500);
        return result.Task;
    }
}
