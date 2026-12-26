using Bannister.Helpers;
using Bannister.Models;
using Bannister.Services;
using Bannister.ViewModels;

namespace Bannister.Views;

/// <summary>
/// Partial class containing data loading methods
/// </summary>
public partial class ActivityGamePage
{
    private PrivacyModeService _privacyMode = null!;
    private HashSet<string> _imageOnlyCategoryNames =
        new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, Activity> _imageOnlyCategoryActivities =
        new(StringComparer.OrdinalIgnoreCase);
    private ContentView? _categoryThumbnail;
    private Button? _categoryRevealButton;
    private Button? _categoryFullNameButton;
    private string? _revealedCategory;

    protected override void OnDisappearing()
    {
        _revealedCategory = null;
        UpdateCategoryDisplay();
        base.OnDisappearing();
    }

    private async Task LoadGameAsync()
    {
        _dataPointsButton.IsVisible = false;
        if (_interviewGameButton != null) _interviewGameButton.IsVisible = false;
        if (_levelMeaningButton != null) _levelMeaningButton.IsVisible = false;
        if (_calibrateExpButton != null) _calibrateExpButton.IsVisible = false;
        try
        {
            // GROUPING MODE: Load activities by grouping instead of game
            if (_isGroupingMode && _groupingId > 0 && _groupingService != null)
            {
                System.Diagnostics.Debug.WriteLine($"[LOAD GAME] Grouping mode, GroupingId={_groupingId}");

                _grouping = await _groupingService.GetGroupingAsync(_groupingId);
                if (_grouping == null)
                {
                    await DisplayAlert("Error", "Grouping not found", "OK");
                    await Shell.Current.GoToAsync("..");
                    return;
                }

                if (!ActivityDisplayRules.IsVisible(_grouping,
                    ActivityDisplayRules.GetGroupingFilter(_auth.CurrentUsername, _privacyMode)))
                {
                    await DisplayAlert("Grouping hidden", "This grouping is hidden in the current display mode.", "OK");
                    await Shell.Current.GoToAsync("..");
                    return;
                }

                Title = (ActivityDisplayRules.EffectiveVisibility(_grouping) == 0 ? "🔒 " : "") + _grouping.Name;
                lblGameTitle.Text = Title;

                // In grouping mode we don't have a single game, so skip game-specific checks
                // (auto-award, escalation, dragon, etc.)
                // We still need a dummy _game for some code paths
                _game = new Game { GameId = $"grouping_{_groupingId}", DisplayName = _grouping.Name, Username = _auth.CurrentUsername };
                _gameId = _game.GameId;
                await expBarView.SetGameAsync(_game.GameId);

                // In grouping mode, always show all activities (bypass display day filtering)
                _showAllActivities = true;

                await LoadCategoriesAsync();
                _currentMetaFilter = "All Activities";
                metaFilterPicker.SelectedIndex = 0;

                await RefreshActivitiesAsync();
                return;
            }

            // NORMAL GAME MODE
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] Starting LoadGameAsync, GameId='{GameId}'");
            
            if (string.IsNullOrEmpty(GameId))
            {
                await DisplayAlert("Error", "No game ID provided", "OK");
                await Shell.Current.GoToAsync("..");
                return;
            }

            string username = _auth.CurrentUsername;
            _game = await _games.GetGameAsync(username, GameId);

            if (_game == null)
            {
                await DisplayAlert("Error", $"Game '{GameId}' not found", "OK");
                await Shell.Current.GoToAsync("..");
                return;
            }

            Title = _game.DisplayName;
            lblGameTitle.Text = $"{_game.DisplayName} Game";
            _ = EscalationCapDecisionCache.WarmAllAsync(
                username, _games, _exp, _escalationCaps);
            bool capDecisionReady = EscalationCapDecisionCache.TryGet(username, _game.GameId, out _);
            if (capDecisionReady)
                await CheckInitialEscalationSetupAsync();
            _dataPointsButton.IsVisible = true;
            if (_interviewGameButton != null) _interviewGameButton.IsVisible = true;
            if (_levelMeaningButton != null) _levelMeaningButton.IsVisible = true;
            if (_calibrateExpButton != null) _calibrateExpButton.IsVisible = true;
            await expBarView.SetGameAsync(_game.GameId);

            // Record that this game was visited today
            await _games.RecordGameVisitAsync(username, _game.GameId);

            // Start the escalation countdown on first visit if not yet initialized
            await _games.InitializeMeaningfulEscalationAsync(username, _game.GameId);

            await _exp.EnsureUserStateAsync(username, _game.GameId);
            if (!capDecisionReady)
                await CheckInitialEscalationSetupAsync();
            await LoadDragonAsync();
            try { await CheckAutoAwardActivitiesAsync(); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Auto-award failed: {ex}");
                await DisplayAlert("Auto-award failed", ex.Message, "OK");
            }

            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] About to call CheckAndMoveExpiredActivitiesAsync");
            await CheckAndMoveExpiredActivitiesAsync(); // Check for expired activities
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] Finished CheckAndMoveExpiredActivitiesAsync");
            
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] About to call CheckAndMoveStaleActivitiesAsync");
            await CheckAndMoveStaleActivitiesAsync(); // Check for stale activities
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] Finished CheckAndMoveStaleActivitiesAsync");
            
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] About to call CheckHabitTargetsAsync");
            await CheckHabitTargetsAsync(); // Check for habit target decisions and expired targets
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] Finished CheckHabitTargetsAsync");
            
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] About to call CheckBrokenStreaksAsync");
            await CheckBrokenStreaksAsync(); // Check for broken display day streaks
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] Finished CheckBrokenStreaksAsync");
            
            await RefreshExpAsync();
            await UpdateEscalationTimerAsync(); // Update escalation timer display
            await LoadCategoriesAsync();
            await PrepareTargetLocationAsync();

            _currentMetaFilter = "All Activities"; // Set default
            metaFilterPicker.SelectedIndex = 0;

            await RefreshActivitiesAsync();
            await CheckAndShowMissingImagesPopup();
            await LoadChartDataAsync();
            
            System.Diagnostics.Debug.WriteLine($"[LOAD GAME] LoadGameAsync complete");
        }

        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ERROR in LoadGameAsync: {ex.Message}");
            throw;
        }
    }

    private async Task CheckInitialEscalationSetupAsync()
    {
        // A ready session decision opens before EXP widgets, dragon images and
        // activity grids. Later auto-awards invalidate and recheck it.
        await CheckTierCrossingAsync();
        await ShowNextEscalationSetupAsync(promptOnlyWhenMissing: true, automaticPrompt: true,
            refreshAfterDialog: false);
        _lastCheckedEscalationState = await CaptureEscalationSetupStateAsync();
        SetBulkBusy(false);
    }

    /// <summary>
    /// Check for expired activities and move them to Expired category.
    /// Shows a notification on first game load of the day if any were moved.
    /// </summary>
    private async Task CheckAndMoveExpiredActivitiesAsync()
    {
        System.Diagnostics.Debug.WriteLine($"[EXPIRED CHECK] Method entered, _game is null: {_game == null}");

        if (_game == null) return;

        string lastCheckedKey = $"ExpiredActivitiesCheck_{_auth.CurrentUsername}_{_game.GameId}";
        string lastCheckedDate = await _dailyChecks.GetAsync(lastCheckedKey);
        string today = DateTime.Now.ToString("yyyy-MM-dd");

        System.Diagnostics.Debug.WriteLine($"[EXPIRED CHECK] Key='{lastCheckedKey}'");
        System.Diagnostics.Debug.WriteLine($"[EXPIRED CHECK] Last checked: '{lastCheckedDate}', Today: '{today}'");

        // Only check once per day
        if (lastCheckedDate == today) return;

        System.Diagnostics.Debug.WriteLine($"[EXPIRED CHECK] Calling AutoMoveExpiredActivitiesAsync for user='{_auth.CurrentUsername}', game='{_game.GameId}'");
        
        int movedCount = await _activities.AutoMoveExpiredActivitiesAsync(_auth.CurrentUsername, _game.GameId);
        
        System.Diagnostics.Debug.WriteLine($"[EXPIRED CHECK] Moved {movedCount} activities");
        
        await _dailyChecks.SetAsync(lastCheckedKey, today);
        
        if (movedCount > 0 && lastCheckedDate != today)
        {
            await DisplayAlert(
                "Expired Activities", 
                $"{movedCount} activity(ies) passed their end date and were moved to the 'Expired' category.\n\n" +
                "Use the 'Expired' filter to view them.",
                "OK");
        }
    }

    /// <summary>
    /// Check for stale activities (not used in 30+ days) and offer to move them.
    /// </summary>
    private async Task CheckAndMoveStaleActivitiesAsync()
    {
        if (_game == null) return;

        string lastCheckedKey = $"StaleActivitiesCheck_{_auth.CurrentUsername}_{_game.GameId}";
        string lastCheckedDate = await _dailyChecks.GetAsync(lastCheckedKey);
        string today = DateTime.Now.ToString("yyyy-MM-dd");

        // Only check once per day
        if (lastCheckedDate == today) return;

        // Get exp logs first for stale detection
        var expLogs = await _db.GetExpLogsForGameAsync(_auth.CurrentUsername, _game.GameId);

        var staleActivities = await _activities.GetStaleActivitiesAsync(
            _auth.CurrentUsername, 
            _game.GameId, 
            expLogs);

        // Filter out activities already in Stale or Expired categories
        staleActivities = staleActivities
            .Where(a => a.Category != "Stale" && a.Category != "Expired")
            .ToList();

        await _dailyChecks.SetAsync(lastCheckedKey, today);

        if (staleActivities.Count > 0)
        {
            // Show confirmation page with toggles for each activity
            var confirmPage = new StaleActivitiesConfirmationPage(
                staleActivities,
                _activities);

            await Navigation.PushModalAsync(confirmPage);
            await confirmPage.GetMovedCountAsync();
        }
    }

    private async Task LoadDragonAsync()
    {
        if (_game == null) return;

        var dragon = await _dragons.GetDragonAsync(_auth.CurrentUsername, _game.GameId);

        if (dragon != null)
        {
            lblDragonTitle.Text = dragon.Title;
            lblDragonSubtitle.Text = dragon.Description ?? "";
            lblDragonDesc.Text = ""; // Hide description when defined
            btnDefineDragon.Text = "Edit Dragon";

            if (!string.IsNullOrEmpty(dragon.ImagePath))
            {
                imgDragon.Source = ImageSource.FromFile(dragon.ImagePath);
            }
            else
            {
                imgDragon.Source = "diet_dragon_default.png";
            }
        }
        else
        {
            lblDragonTitle.Text = $"Your {_game.DisplayName} Dragon";
            lblDragonSubtitle.Text = "This is a placeholder.";
            lblDragonDesc.Text = $"Your {_game.DisplayName} Dragon represents the long-term goal you've struggled to achieve.";
            btnDefineDragon.Text = "Define Dragon";
            imgDragon.Source = "diet_dragon_default.png";
        }
    }

    private async Task<List<Models.Activity>> GetCurrentActivitiesAsync()
    {
        List<Models.Activity> activities;
        if (_isGroupingMode && _groupingService != null)
        {
            activities = await _groupingService
                .GetActivitiesInGroupingAsync(_groupingId);
        }
        else
        {
            activities = await _activities.GetActivitiesAsync(
                _auth.CurrentUsername, _game!.GameId);
        }

        _privacyMode ??= (PrivacyModeService?)Application.Current?
            .Handler?.MauiContext?.Services.GetService(
                typeof(PrivacyModeService))
            ?? throw new InvalidOperationException(
                "PrivacyModeService is not registered.");

        // Apply Private Mode filter.
        // One-time migration: convert IsPublic=true to ActivityVisibility=1
        var toMigrate = activities
            .Where(a => !a.VisibilityMigrated)
            .ToList();
        if (toMigrate.Count > 0 && !_db.IsReadOnly)
        {
            foreach (var act in toMigrate)
            {
                act.ActivityVisibility = act.IsPublic ? 1 : 0;
                act.VisibilityMigrated = true;
                act.VisibilityChangedAt = act.VisibilityChangedAt
                    ?? DateTime.UtcNow;
                await _activities.UpdateActivityAsync(act);
            }
            // Refresh after migration
            activities = _isGroupingMode && _groupingService != null
                ? await _groupingService.GetActivitiesInGroupingAsync(_groupingId)
                : await _activities.GetActivitiesAsync(_auth.CurrentUsername, _game!.GameId);
        }

        var displayMode = _privacyMode.GetDisplayMode(
            _auth.CurrentUsername);
        activities = activities.Where(activity => ActivityDisplayRules.IsVisible(activity, displayMode))
            .ToList();


        return activities;
    }

    private async Task LoadCategoriesAsync()
    {
        if (_game == null) return;

        var allActivities = await GetCurrentActivitiesAsync();

        _imageOnlyCategoryNames = allActivities
            .Where(a => a.IsStreakContainer && a.IsImageOnly)
            .Select(a => a.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _imageOnlyCategoryActivities = allActivities
            .Where(activity => activity.IsStreakContainer && activity.IsImageOnly)
            .GroupBy(activity => activity.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        // Group categories case-insensitively, keeping the first occurrence's casing
        _categories = allActivities
            .Select(a => a.Category ?? "Misc")
            .Where(c => !c.Equals("Auto", StringComparison.OrdinalIgnoreCase)
                     && !c.Equals("Expired", StringComparison.OrdinalIgnoreCase) 
                     && !c.Equals("Stale", StringComparison.OrdinalIgnoreCase))
            .GroupBy(c => c.ToLowerInvariant())
            .Select(g => g.First()) // Keep first occurrence's casing
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Build navigable categories - only those with activities showing today
        // (unless showAllActivities is true, then all categories are navigable)
        await UpdateNavigableCategoriesAsync(allActivities);

        // Preserve current category position if possible
        string? previousCategory = null;
        if (_tempNonNavigableCategory != null)
        {
            previousCategory = _tempNonNavigableCategory;
        }
        else if (_currentCategoryIndex >= 0 && _currentCategoryIndex < _navigableCategories.Count)
        {
            previousCategory = _navigableCategories[_currentCategoryIndex];
        }

        _tempNonNavigableCategory = null;

        // Try to restore previous category index; fall back to 0
        if (previousCategory != null)
        {
            int restoredIndex = _navigableCategories.FindIndex(c =>
                string.Equals(c, previousCategory, StringComparison.OrdinalIgnoreCase));
            _currentCategoryIndex = restoredIndex >= 0 ? restoredIndex : 0;
        }
        else
        {
            _currentCategoryIndex = 0;
        }

        if (_categories.Count == 0)
        {
            _categories.Add("Misc");
            _navigableCategories.Add("Misc");
            lblPageInfo.Text = "No categories";
            btnPrevPage.IsEnabled = false;
            btnNextPage.IsEnabled = false;
        }
        else
        {
            UpdateCategoryDisplay();
        }

        // Temporarily unsubscribe to avoid triggering refresh during setup
        categoryPicker.SelectedIndexChanged -= OnCategoryChanged;
        
        // Category picker gets ALL actual categories (no "All" or "Expired")
        // Keep picker indices aligned with the real category list.
        categoryPicker.ItemsSource = _categories
            .Select(category =>
                _imageOnlyCategoryNames.Contains(category)
                    ? "🔒 Private activity"
                    : category)
            .ToList();
        
        // Small delay to ensure ItemsSource is fully set (Windows MAUI fix)
        await Task.Delay(50);
        
        // Set selected index with bounds checking - use the navigable category
        if (_navigableCategories.Count > 0 && _currentCategoryIndex >= 0 && _currentCategoryIndex < _navigableCategories.Count)
        {
            string currentCategory = _navigableCategories[_currentCategoryIndex];
            int pickerIndex = _categories.IndexOf(currentCategory);
            if (pickerIndex >= 0)
            {
                categoryPicker.SelectedIndex = pickerIndex;
            }
        }
        
        // Force UI update
        await Dispatcher.DispatchAsync(() => 
        {
            if (_navigableCategories.Count > 0 && _currentCategoryIndex >= 0 && _currentCategoryIndex < _navigableCategories.Count)
            {
                string currentCategory = _navigableCategories[_currentCategoryIndex];
                int pickerIndex = _categories.IndexOf(currentCategory);
                if (pickerIndex >= 0)
                {
                    categoryPicker.SelectedIndex = pickerIndex;
                }
            }
        });
        
        // Re-subscribe after setup
        categoryPicker.SelectedIndexChanged += OnCategoryChanged;
    }

    /// <summary>
    /// Update the list of navigable categories (those with activities showing today)
    /// </summary>
    private async Task UpdateNavigableCategoriesAsync(List<Activity>? allActivities = null)
    {
        if (_game == null) return;
        
        allActivities ??= await GetCurrentActivitiesAsync();

        var displayMode = _privacyMode.GetDisplayMode(
            _auth.CurrentUsername);
        bool IsCategoryVisible(string category)
        {
            var container = _allActivities
                .Select(vm => vm.Activity)
                .FirstOrDefault(a =>
                a.IsStreakContainer &&
                a.Name.Equals(category,
                    StringComparison.OrdinalIgnoreCase));
            if (container == null) return true;

            return displayMode switch
            {
                ActivityDisplayMode.PublicOnly =>
                    container.ActivityVisibility == 1 ||
                    container.ActivityVisibility == 2,
                ActivityDisplayMode.PrivateOnly =>
                    container.ActivityVisibility == 0 ||
                    container.ActivityVisibility == 2,
                _ => true
            };
        }
        
        if (_showAllActivities)
        {
            // When showing all, all categories are navigable
            _navigableCategories = _categories.ToList();
        }
        else
        {
            // Get activities that would be visible today
            var visibleActivities = await _activities.GetVisibleActivitiesAsync(
                _auth.CurrentUsername, 
                _game.GameId, 
                _currentLevel, 
                false); // Don't show all - only today's activities
            
            // Get unique categories from visible activities
            _navigableCategories = visibleActivities
                .Select(a => a.Category ?? "Misc")
                .Where(c => !c.Equals("Auto", StringComparison.OrdinalIgnoreCase)
                         && !c.Equals("Expired", StringComparison.OrdinalIgnoreCase) 
                         && !c.Equals("Stale", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();
            
            // Ensure at least one category is navigable
            if (_navigableCategories.Count == 0 && _categories.Count > 0)
            {
                var fallback = _categories
                    .FirstOrDefault(IsCategoryVisible);
                if (fallback != null)
                    _navigableCategories.Add(fallback);
            }
        }

        _navigableCategories = _navigableCategories
            .Where(IsCategoryVisible)
            .Where(category => allActivities.Any(a =>
                (a.Category ?? "Misc").Equals(
                    category,
                    StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private async Task LoadChartDataAsync()
    {
        if (_game == null) return;

        try
        {
            var logs = await _db.GetExpLogsForGameAsync(_auth.CurrentUsername, _game.GameId);

            logs = logs.Where(l => l.KnownLoggedAt.HasValue)
                .OrderBy(l => l.KnownLoggedAt).ToList();

            // Build EXP chart data
            _expChartData.Clear();
            foreach (var log in logs)
            {
                _expChartData.Add(new ChartDataPoint
                {
                    Date = log.LoggedAt,
                    Value = log.TotalExp
                });
            }

            // Build Level chart data
            _levelChartData.Clear();
            foreach (var log in logs)
            {
                _levelChartData.Add(new ChartDataPoint
                {
                    Date = log.LoggedAt,
                    Value = log.LevelAfter
                });
            }

            // Keep the log history intact and append the current effective state.
            int effectiveExp = await _exp.GetTotalExpAsync(_auth.CurrentUsername, _game.GameId);
            DateTime now = DateTime.UtcNow;
            _expChartData.Add(new ChartDataPoint { Date = now, Value = effectiveExp });
            _levelChartData.Add(new ChartDataPoint
            {
                Date = now,
                Value = ExpEngine.GetLevelFromTotalExp(effectiveExp)
            });

            _expChartView?.Invalidate();
            _levelChartView?.Invalidate();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ERROR loading chart data: {ex.Message}");
        }
    }

    private async Task RefreshActivitiesAsync()
    {
        System.Diagnostics.Debug.WriteLine(
            "[REFRESH] ENTER RefreshActivitiesAsync");
        if (_game == null) return;

        // Save current selections and temporary multipliers before refreshing
        var selectedIds = _allActivities.Where(a => a.IsSelected).Select(a => a.Id).ToHashSet();
        var tempMultipliers = _allActivities
            .Where(a => a.TemporaryMultiplier > 1)
            .ToDictionary(a => a.Id, a => a.TemporaryMultiplier);

        var allActivities = await GetCurrentActivitiesAsync();

        _allActivities = allActivities
            .Select(a => new ActivityGameViewModel(a))
            .ToList();

        // Restore selections and temporary multipliers
        foreach (var activityVM in _allActivities)
        {
            if (selectedIds.Contains(activityVM.Id))
            {
                activityVM.IsSelected = true;
            }
            if (tempMultipliers.TryGetValue(activityVM.Id, out int tempMult))
            {
                activityVM.TemporaryMultiplier = tempMult;
            }
        }

        // Load last used dates
        if (_isGroupingMode)
        {
            // In grouping mode, load exp logs for each activity's own game
            foreach (var activityVM in _allActivities)
            {
                var logs = await _db.GetExpLogsForGameAsync(_auth.CurrentUsername, activityVM.Activity.Game);
                var lastLog = logs
                    .Where(log => log.ActivityId == activityVM.Id && log.KnownLoggedAt.HasValue)
                    .OrderByDescending(log => log.LoggedAt)
                    .FirstOrDefault();
                activityVM.LastUsedDate = lastLog?.KnownLoggedAt;
            }
        }
        else
        {
            var expLogs = await _db.GetExpLogsForGameAsync(_auth.CurrentUsername, _game.GameId);

            foreach (var activityVM in _allActivities)
            {
                var lastLog = expLogs
                    .Where(log => log.ActivityId == activityVM.Id && log.KnownLoggedAt.HasValue)
                    .OrderByDescending(log => log.LoggedAt)
                    .FirstOrDefault();

                activityVM.LastUsedDate = lastLog?.KnownLoggedAt;
            }
        }

        // Load streak info for streak-tracked activities
        await LoadStreakInfoAsync();

        // For Expired and Stale filters, show all activities in those categories regardless of visibility rules
        List<ActivityGameViewModel> filtered;
        
        if (_currentMetaFilter == "Expired")
        {
            // Show all activities in Expired category
            filtered = _allActivities
                .Where(vm => vm.Activity.Category == "Expired")
                .ToList();
        }
        else if (_currentMetaFilter == "Stale")
        {
            // Show all activities in Stale category
            filtered = _allActivities
                .Where(vm => vm.Activity.Category == "Stale")
                .ToList();
        }
        else if (_currentMetaFilter == "Auto")
        {
            // Show all activities in Auto category
            filtered = _allActivities
                .Where(vm => vm.Activity.Category == "Auto")
                .ToList();
        }
        else if (_currentMetaFilter == "Missing Image")
        {
            // Show all activities without images across all categories
            filtered = _allActivities
                .Where(vm => string.IsNullOrEmpty(vm.Activity.ImagePath))
                .ToList();
        }
        else
        {
            if (_isGroupingMode)
            {
                // In grouping mode, show all activities from the grouping
                // (they come from different games, so GetVisibleActivitiesAsync won't work)
                filtered = _allActivities
                    .Where(vm => vm.Activity.IsActive)
                    .Where(vm => vm.Activity.Category != "Auto" && vm.Activity.Category != "Expired" && vm.Activity.Category != "Stale")
                    .ToList();
            }
            else
            {
                var visibleActivities = await _activities.GetVisibleActivitiesAsync(
                    _auth.CurrentUsername,
                    _game.GameId,
                    _currentLevel,
                    _showAllActivities);

                filtered = visibleActivities
                    .Select(a => _allActivities.FirstOrDefault(vm => vm.Id == a.Id))
                    .Where(a => a != null)
                    .Select(a => a!)
                    .ToList();
            }
        }

        // Set current level on all VMs for percent-based EXP calculation
        foreach (var vm in filtered)
        {
            vm.CurrentLevel = _currentLevel;
        }

        // For "Possible", "Auto", "Expired", "Stale", and "Missing Image" filters, skip category filtering
        if (_currentMetaFilter != "Possible" && _currentMetaFilter != "Auto" && _currentMetaFilter != "Expired" && _currentMetaFilter != "Stale" && _currentMetaFilter != "Missing Image")
        {
            // Determine which category to filter by
            string? categoryToFilter = null;
            
            if (_tempNonNavigableCategory != null)
            {
                // Viewing a non-navigable category via dropdown
                categoryToFilter = _tempNonNavigableCategory;
            }
            else if (_navigableCategories.Count > 0 && _currentCategoryIndex >= 0 && _currentCategoryIndex < _navigableCategories.Count)
            {
                // Normal navigable category
                categoryToFilter = _navigableCategories[_currentCategoryIndex];
            }
            
            if (categoryToFilter != null)
            {
                filtered = filtered.Where(vm => 
                    string.Equals(vm.Category, categoryToFilter, StringComparison.OrdinalIgnoreCase)).ToList();
            }
        }

        // Apply meta filter (All Activities, Has Multiplier, etc.)
        filtered = ActivityFilterHelper.ApplyMetaFilter(filtered, _currentMetaFilter);
        filtered = ActivityFilterHelper.ApplySorting(filtered, sortPicker?.SelectedItem?.ToString() ?? "Last Used (Recent First)");
        filtered = ApplyManualPrioritySort(filtered);
        var blockingUnlocks = _allActivities
            .Where(vm => vm.Activity.IsLevelUnlock && vm.Activity.IsActive)
            .OrderBy(vm => vm.Activity.ManualPriority ?? int.MaxValue)
            .ToList();
        if (blockingUnlocks.Count > 0)
        {
            var unlockIds = blockingUnlocks.Select(vm => vm.Id).ToHashSet();
            filtered = blockingUnlocks.Concat(filtered.Where(vm => !unlockIds.Contains(vm.Id))).ToList();
        }
        _currentlyVisibleActivities = filtered.ToList();

        System.Diagnostics.Debug.WriteLine(
            $"[REFRESH] Calling BuildGrid " +
            $"filtered={filtered.Count} " +
            $"category={_currentCategoryIndex}");
        BuildActivitiesGridWithHeaders(filtered);
        System.Diagnostics.Debug.WriteLine(
            "[REFRESH] BuildGrid called (fire+forget)");
        await RefreshPendingActivityIdeaCountAsync();
    }

    private static List<ActivityGameViewModel> ApplyManualPrioritySort(List<ActivityGameViewModel> activities)
    {
        var prioritized = activities
            .Where(vm => vm.Activity.ManualPriority.HasValue)
            .OrderBy(vm => vm.Activity.ManualPriority!.Value)
            .ThenBy(vm => vm.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (prioritized.Count == 0)
        {
            return activities;
        }

        foreach (var vm in prioritized)
        {
            vm.SectionHeader = "";
        }

        var prioritizedIds = prioritized.Select(vm => vm.Id).ToHashSet();
        var defaultOrdered = activities
            .Where(vm => !prioritizedIds.Contains(vm.Id))
            .ToList();

        return prioritized.Concat(defaultOrdered).ToList();
    }

    /// <summary>
    /// Load streak info for activities that have streak tracking enabled
    /// </summary>
    private async Task LoadStreakInfoAsync()
    {
        if (_game == null) return;

        try
        {
            var activeStreaksByGame = new Dictionary<string, List<StreakAttempt>>();

            foreach (var activityVM in _allActivities)
            {
                if (activityVM.Activity.IsStreakTracked)
                {
                    string streakGameId = GetActivityGameId(activityVM.Activity);
                    if (!activeStreaksByGame.TryGetValue(streakGameId, out var activeStreaks))
                    {
                        activeStreaks = await _streaks.GetActiveStreaksAsync(_auth.CurrentUsername, streakGameId);
                        activeStreaksByGame[streakGameId] = activeStreaks;
                    }

                    // Find the active streak for this activity
                    var streak = activeStreaks.FirstOrDefault(s => s.ActivityId == activityVM.Id);
                    
                    if (streak != null)
                    {
                        activityVM.StreakCount = streak.DaysAchieved;
                        activityVM.StreakAttemptNumber = streak.AttemptNumber;
                    }
                    else
                    {
                        // No active streak yet
                        activityVM.StreakCount = 0;
                        activityVM.StreakAttemptNumber = 0;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ERROR loading streak info: {ex.Message}");
        }
    }

    private void UpdateCategoryDisplay()
    {
        string? displayedCategory = _tempNonNavigableCategory ??
            (_currentCategoryIndex >= 0 && _currentCategoryIndex < _navigableCategories.Count
                ? _navigableCategories[_currentCategoryIndex] : null);
        if (_revealedCategory != null &&
            !string.Equals(_revealedCategory, displayedCategory, StringComparison.OrdinalIgnoreCase))
            _revealedCategory = null;
        // Handle viewing a non-navigable category (selected via dropdown)
        if (_tempNonNavigableCategory != null)
        {
            // Show that we're viewing a category that has no activities today
            if (_imageOnlyCategoryNames.Contains(
                _tempNonNavigableCategory) && _revealedCategory != _tempNonNavigableCategory)
                lblPageInfo.Text =
                    $"—/{_navigableCategories.Count}: ";
            else
                lblPageInfo.Text =
                    $"—/{_navigableCategories.Count}: " +
                    _tempNonNavigableCategory;
            btnPrevPage.IsEnabled = _navigableCategories.Count > 0;
            btnNextPage.IsEnabled = _navigableCategories.Count > 0;
            if (_categoryRevealButton != null) _categoryRevealButton.IsVisible = _imageOnlyCategoryNames.Contains(_tempNonNavigableCategory);
            if (_categoryRevealButton != null) _categoryRevealButton.Text = _revealedCategory == _tempNonNavigableCategory ? "Hide" : "👁";
            if (_categoryFullNameButton != null) _categoryFullNameButton.IsVisible = _revealedCategory == _tempNonNavigableCategory;
            UpdateCategoryThumbnail(_tempNonNavigableCategory);
            
            // Update picker to match
            int tempPickerIndex = _categories.FindIndex(c => 
                string.Equals(c, _tempNonNavigableCategory, StringComparison.OrdinalIgnoreCase));
            if (tempPickerIndex >= 0 && tempPickerIndex < _categories.Count)
            {
                categoryPicker.SelectedIndexChanged -=
                    OnCategoryChanged;
                categoryPicker.SelectedIndex =
                    tempPickerIndex;
                categoryPicker.SelectedIndexChanged +=
                    OnCategoryChanged;
            }
            return;
        }
        
        if (_navigableCategories.Count == 0) return;

        // Ensure index is within bounds of navigable categories
        if (_currentCategoryIndex >= _navigableCategories.Count)
            _currentCategoryIndex = _navigableCategories.Count - 1;
        if (_currentCategoryIndex < 0)
            _currentCategoryIndex = 0;

        string currentCategory = _navigableCategories[_currentCategoryIndex];
        // Show navigable count for arrows, but display current category
        if (_imageOnlyCategoryNames.Contains(
            currentCategory) && _revealedCategory != currentCategory)
            lblPageInfo.Text =
                $"{_currentCategoryIndex + 1}/" +
                $"{_navigableCategories.Count}: ";
        else
            lblPageInfo.Text =
                $"{_currentCategoryIndex + 1}/" +
                $"{_navigableCategories.Count}: " +
                currentCategory;
        btnPrevPage.IsEnabled = _currentCategoryIndex > 0;
        btnNextPage.IsEnabled = _currentCategoryIndex < _navigableCategories.Count - 1;
        if (_categoryRevealButton != null) _categoryRevealButton.IsVisible = _imageOnlyCategoryNames.Contains(currentCategory);
        if (_categoryRevealButton != null) _categoryRevealButton.Text = _revealedCategory == currentCategory ? "Hide" : "👁";
        if (_categoryFullNameButton != null) _categoryFullNameButton.IsVisible = _revealedCategory == currentCategory;
        UpdateCategoryThumbnail(currentCategory);

        // Update picker to match current category (find in full categories list)
        int pickerIndex = _categories.FindIndex(c => 
            string.Equals(c, currentCategory, StringComparison.OrdinalIgnoreCase));
        if (pickerIndex >= 0 && pickerIndex < _categories.Count)
        {
            categoryPicker.SelectedIndexChanged -=
                OnCategoryChanged;
            categoryPicker.SelectedIndex = pickerIndex;
            categoryPicker.SelectedIndexChanged +=
                OnCategoryChanged;
        }
    }

    private void UpdateCategoryThumbnail(string category)
    {
        if (_categoryThumbnail == null) return;
        _categoryThumbnail.Content = null;
        _categoryThumbnail.IsVisible = false;
        if (!_imageOnlyCategoryActivities.TryGetValue(category, out var activity)) return;
        _categoryThumbnail.IsVisible = _revealedCategory != category;
        var visual = DailyDeadlineViewHelper.BuildActivityVisual(activity);
        _categoryThumbnail.Content = visual is Image ? visual :
            (new Label { Text = "🔒", VerticalOptions = LayoutOptions.Center,
                HorizontalOptions = LayoutOptions.Center })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
    }

    private async Task CheckAndShowMissingImagesPopup()
    {
        if (_game == null)
            return;

        string lastShownKey = $"MissingImagesPopup_LastShown_{_auth.CurrentUsername}";
        string lastShownDate = await _dailyChecks.GetAsync(lastShownKey);
        string today = DateTime.Now.ToString("yyyy-MM-dd");

        if (lastShownDate == today)
            return;

        var allActivities = await GetCurrentActivitiesAsync();
        
        // Exclude Possible, Expired, and Stale activities from missing images check
        var missingImages = allActivities
            .Where(a => string.IsNullOrEmpty(a.ImagePath) 
                && !a.IsPossible 
                && a.Category != "Expired" 
                && a.Category != "Stale")
            .ToList();

        if (missingImages.Count > 0)
        {
            // Increment prompt count for each activity
            foreach (var activity in missingImages)
            {
                activity.MissingImagePromptCount++;
                await _activities.UpdateActivityAsync(activity);
            }
            
            // Check for activities on their 3rd prompt
            var thirdTimeActivities = missingImages.Where(a => a.MissingImagePromptCount >= 3).ToList();
            
            if (thirdTimeActivities.Count > 0)
            {
                // Show warning for 3rd time activities
                string activityNames = string.Join("\n• ", thirdTimeActivities.Select(a => a.Name));
                
                bool assignImages = await DisplayAlert(
                    "⚠️ Third Time Warning",
                    $"These activities have appeared in the missing images popup 3 times:\n\n• {activityNames}\n\n" +
                    "Would you like to assign images now, or auto-assign a black placeholder?",
                    "Assign Images Now",
                    "Use Black Placeholder");
                
                if (!assignImages)
                {
                    // Auto-assign black image
                    await AssignBlackImageToActivitiesAsync(thirdTimeActivities);
                    
                    // Remove these from the list so they don't appear in the popup
                    missingImages = missingImages.Where(a => a.MissingImagePromptCount < 3).ToList();
                    
                    await DisplayAlert(
                        "Images Assigned",
                        $"Black placeholder images have been assigned to {thirdTimeActivities.Count} activities.",
                        "OK");
                }
            }
            
            // Show popup for remaining activities without images
            var stillMissing = missingImages.Where(a => string.IsNullOrEmpty(a.ImagePath)).ToList();
            
            if (stillMissing.Count > 0)
            {
                await _dailyChecks.SetAsync(lastShownKey, today);
                var popup = new ActivitiesMissingImagesPage(_auth, _activities, _game.GameId);
                await Navigation.PushModalAsync(popup);
            }
            else
            {
                await _dailyChecks.SetAsync(lastShownKey, today);
            }
        }
    }

    /// <summary>
    /// Create and assign a solid black image to activities.
    /// </summary>
    private async Task AssignBlackImageToActivitiesAsync(List<Activity> activities)
    {
        try
        {
            // Create black image folder if needed
            string imageFolder = Path.Combine(FileSystem.AppDataDirectory, "ActivityImages");
            Directory.CreateDirectory(imageFolder);
            
            // Create a single black image file (reuse for all)
            string blackImagePath = Path.Combine(imageFolder, "black_placeholder.png");
            
            if (!File.Exists(blackImagePath))
            {
                // Create a simple 100x100 black PNG
                // PNG header + IHDR + IDAT with black pixels + IEND
                byte[] blackPng = CreateBlackPng(100, 100);
                await File.WriteAllBytesAsync(blackImagePath, blackPng);
            }
            
            // Assign to all activities
            foreach (var activity in activities)
            {
                activity.ImagePath = "black_placeholder.png";
                await _activities.UpdateActivityAsync(activity);
                System.Diagnostics.Debug.WriteLine($"[BLACK IMAGE] Assigned black placeholder to: {activity.Name}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BLACK IMAGE] Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Create a simple solid black PNG image.
    /// </summary>
    private byte[] CreateBlackPng(int width, int height)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        
        // PNG Signature
        bw.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        
        // IHDR chunk
        var ihdr = new byte[13];
        WriteInt32BE(ihdr, 0, width);
        WriteInt32BE(ihdr, 4, height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type (RGB)
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        WriteChunk(bw, "IHDR", ihdr);
        
        // IDAT chunk - create raw image data
        using var dataMs = new MemoryStream();
        using var deflate = new System.IO.Compression.DeflateStream(dataMs, System.IO.Compression.CompressionLevel.Fastest, true);
        
        // Write scanlines (filter byte + RGB for each pixel)
        for (int y = 0; y < height; y++)
        {
            deflate.WriteByte(0); // No filter
            for (int x = 0; x < width; x++)
            {
                deflate.WriteByte(0); // R
                deflate.WriteByte(0); // G
                deflate.WriteByte(0); // B
            }
        }
        deflate.Close();
        
        // Wrap in zlib format
        var rawData = dataMs.ToArray();
        var zlibData = new byte[rawData.Length + 6];
        zlibData[0] = 0x78; // CMF
        zlibData[1] = 0x9C; // FLG
        Array.Copy(rawData, 0, zlibData, 2, rawData.Length);
        
        // Adler-32 checksum (simplified - just use 1 for black image)
        uint adler = 1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width * 3 + 1; x++)
            {
                adler = ((adler & 0xFFFF) + 0) % 65521 | (((adler >> 16) + (adler & 0xFFFF)) % 65521 << 16);
            }
        }
        zlibData[zlibData.Length - 4] = (byte)(adler >> 24);
        zlibData[zlibData.Length - 3] = (byte)(adler >> 16);
        zlibData[zlibData.Length - 2] = (byte)(adler >> 8);
        zlibData[zlibData.Length - 1] = (byte)adler;
        
        WriteChunk(bw, "IDAT", zlibData);
        
        // IEND chunk
        WriteChunk(bw, "IEND", Array.Empty<byte>());
        
        return ms.ToArray();
    }

    private void WriteInt32BE(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private void WriteChunk(BinaryWriter bw, string type, byte[] data)
    {
        // Length (big-endian)
        bw.Write((byte)(data.Length >> 24));
        bw.Write((byte)(data.Length >> 16));
        bw.Write((byte)(data.Length >> 8));
        bw.Write((byte)data.Length);
        
        // Type
        bw.Write(System.Text.Encoding.ASCII.GetBytes(type));
        
        // Data
        bw.Write(data);
        
        // CRC32
        uint crc = Crc32(System.Text.Encoding.ASCII.GetBytes(type), data);
        bw.Write((byte)(crc >> 24));
        bw.Write((byte)(crc >> 16));
        bw.Write((byte)(crc >> 8));
        bw.Write((byte)crc);
    }

    private uint Crc32(byte[] type, byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        uint[] table = new uint[256];
        
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int j = 0; j < 8; j++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        
        foreach (byte b in type)
            crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (byte b in data)
            crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        
        return crc ^ 0xFFFFFFFF;
    }

    /// <summary>
    /// Check for activities that need habit target decisions and those with expired targets.
    /// </summary>
    private async Task CheckHabitTargetsAsync()
    {
        if (_game == null) return;

        string lastCheckedKey = $"HabitTargetCheck_{_auth.CurrentUsername}_{_game.GameId}";
        string lastCheckedDate = await _dailyChecks.GetAsync(lastCheckedKey);
        string today = DateTime.Now.ToString("yyyy-MM-dd");

        // Only check once per day per game
        if (lastCheckedDate == today) return;

        var allActivities = await GetCurrentActivitiesAsync();
        
        // Find activities with expired habit targets
        var expiredTargets = allActivities
            .Where(a => a.IsHabitTargetExpired && a.IsActive && !a.IsPossible)
            .ToList();

        // Handle expired targets first
        if (expiredTargets.Count > 0)
        {
            var expiredPage = new HabitTargetDecisionPage(_activities, expiredTargets, isExpiredMode: true);
            await Navigation.PushModalAsync(expiredPage);
        }

        // Find activities that need a habit decision (positive EXP, not negative, no decision made)
        var needsDecision = allActivities
            .Where(a => a.NeedsHabitDecision && a.IsActive && !a.IsPossible && a.Category != "Negative")
            .ToList();

        // Prompt for activities needing decision
        if (needsDecision.Count > 0)
        {
            bool showAll = await DisplayAlert(
                "Set Habit Targets",
                $"You have {needsDecision.Count} activities without habit targets.\n\n" +
                "Would you like to set targets for them now?",
                "Yes, show them",
                "Skip for today");

            if (showAll)
            {
                var decisionPage = new HabitTargetDecisionPage(_activities, needsDecision, isExpiredMode: false);
                await Navigation.PushModalAsync(decisionPage);
            }
        }

        await _dailyChecks.SetAsync(lastCheckedKey, today);
    }

    /// <summary>
    /// Check for broken display day streaks and apply penalties.
    /// Shows a dedicated page for each broken streak decision.
    /// Also handles level-down for activities with level caps.
    /// </summary>
    private async Task CheckBrokenStreaksAsync()
    {
        if (_game == null) return;

        string lastCheckedKey = $"BrokenStreakCheck_{_auth.CurrentUsername}_{_game.GameId}";
        string lastCheckedDate = await _dailyChecks.GetAsync(lastCheckedKey);
        string today = DateTime.Now.ToString("yyyy-MM-dd");

        // Only check once per day per game
        if (lastCheckedDate == today) return;

        // Set the preference IMMEDIATELY to prevent race conditions / double execution
        await _dailyChecks.SetAsync(lastCheckedKey, today);

        var brokenStreaks = await _activities.CheckAndBreakMissedStreaksAsync(_auth.CurrentUsername, _game.GameId);

        if (brokenStreaks.Count > 0)
        {
            // Show the dedicated streak broken page
            var streakPage = new StreakBrokenPage(_auth, _activities, _exp, _streaks,
                _game.GameId, _game.DisplayName, brokenStreaks);
            await Navigation.PushModalAsync(streakPage);
            await streakPage.GetResultAsync();

            // Get results from the page
            var levelDowns = streakPage.LevelDowns;
            var penaltyDetails = streakPage.PenaltyDetails;
            int totalPenalty = streakPage.TotalPenalty;

            // Show level down summary if any occurred
            if (levelDowns.Count > 0)
            {
                var message = new System.Text.StringBuilder();
                message.AppendLine("Your level was reduced due to broken streaks:\n");
                
                foreach (var (activity, fromLevel, toLevel, expLost) in levelDowns)
                {
                    message.AppendLine($"• {ActivityNameView.Text(activity)}");
                    message.AppendLine($"  Level {fromLevel} → Level {toLevel}");
                    message.AppendLine($"  Lost {expLost:N0} EXP\n");
                }

                message.AppendLine("Rebuild your streak to progress past this level.");

                await DisplayAlert("⚠️ LEVEL DOWN", message.ToString(), "OK");
            }

            // Show summary if multiple streaks broken and penalties applied
            if (penaltyDetails.Count > 1)
            {
                await DisplayAlert(
                    "Streak Penalties Applied",
                    $"{penaltyDetails.Count} streaks were broken.\n\n" +
                    $"Total penalty: {totalPenalty} EXP\n\n" +
                    string.Join("\n", penaltyDetails),
                    "OK");
            }
            else if (penaltyDetails.Count == 1 && levelDowns.Count == 0)
            {
                await DisplayAlert("Penalty Applied", $"Total penalty: {totalPenalty} EXP", "OK");
            }

            // Refresh EXP display
            await RefreshExpAsync();
        }
    }
}
