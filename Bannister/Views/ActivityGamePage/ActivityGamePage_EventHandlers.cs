using Bannister.Helpers;
using Bannister.Models;
using Bannister.Services;
using Bannister.ViewModels;
using CommunityToolkit.Maui.Views;

namespace Bannister.Views;

/// <summary>
/// Partial class containing event handlers.
/// Uses shared logic from ActivityGamePage_SharedLogic.cs for completion and context menu handling.
/// </summary>
public partial class ActivityGamePage
{
    /// <summary>
    /// Handle Calculate EXP button click.
    /// Uses ProcessActivityCompletionAsync for shared completion logic.
    /// </summary>
    private async void OnCalculateClicked(object? sender, EventArgs e)
    {
        try { await CalculateSelectedExpAsync(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Calculate EXP failed: {ex}");
            await DisplayAlert("Calculate EXP failed", ex.Message, "OK");
        }
    }

    private async Task CalculateSelectedExpAsync()
    {
        if (!_db.IsReadOnly && !await ResolveStaleCapsBeforeCalculationAsync())
            return;

        var selected = _allActivities?.Where(a => a.IsSelected).ToList();

        if (selected == null || selected.Count == 0)
        {
            await DisplayAlert("No Selection", "Select activities first (click to highlight with green border), then calculate.", "OK");
            return;
        }

        // Get current state BEFORE applying EXP
        var (levelBefore, _, _) = await _exp.GetProgressAsync(_auth.CurrentUsername, _game!.GameId);
        var setupBefore = await CaptureEscalationSetupStateAsync();

        // Calculate totals and process each activity
        int totalExp = 0;
        var details = new List<string>();
        var blockedAwards = new List<(Activity Activity, ExpCapBlock Block)>();

        await using (selected.Count > 1 ? ExpAwarder.Current.BeginBatch() : null)
        {
            foreach (var activityVM in selected)
            {
                var award = await ExpAwarder.Current.AwardAsync(
                    _auth.CurrentUsername, activityVM.Activity, gameId: GetActivityGameId(activityVM.Activity),
                    displayedLevel: activityVM.CurrentLevel, effectiveMultiplier: activityVM.EffectiveMultiplier,
                    onZeroCountCompleted: PromptMoveCompletedZeroCountAsync, checkDragon: false);
                if (!award.Succeeded)
                {
                    await DisplayAlert("EXP Failed", award.FailureReason, "OK");
                    break;
                }

                bool isFirstZeroCountCompletion = award.FirstZeroCountCompletion;
                var displayName = activityVM.Activity.IsImageOnly ? "" : activityVM.Name;
                string bonusDetails = award.BonusDetails;
                totalExp += award.ExpAwarded;

                // Update ViewModel with new values from activity
                activityVM.DisplayDayStreak = activityVM.Activity.DisplayDayStreak;
                activityVM.TimesCompleted = activityVM.Activity.TimesCompleted;

                // Build detail string
                string multiplierInfo = activityVM.TemporaryMultiplier > 1
                    ? $" (x{activityVM.TemporaryMultiplier} times)"
                    : activityVM.Multiplier > 1
                        ? $" (x{activityVM.Multiplier})"
                        : "";
                string zeroCountInfo = isFirstZeroCountCompletion ? " (Zero Count x10)" : "";
                int displayedExp = award.BaseExpAwarded;
                string displayedSign = displayedExp >= 0 ? "+" : "";
                details.Add($"{displayName}{multiplierInfo}{zeroCountInfo}: {displayedSign}{displayedExp}");

                if (!string.IsNullOrWhiteSpace(award.CapReason))
                {
                    if (award.CapBlock is { } block)
                        blockedAwards.Add((activityVM.Activity, block));
                    else
                        details.Add(award.CapReason);
                }

                if (!string.IsNullOrEmpty(bonusDetails))
                    details.Add(bonusDetails);
            }
        }

        await SaveLastCalculatedAsync(selected[^1].Activity);

        int totalExpValue = await _exp.GetTotalExpAsync(_auth.CurrentUsername, _game!.GameId);
        
        // Handle negative EXP case
        if (totalExpValue < 0)
        {
            await RefreshExpAsync();
            
            foreach (var activityVM in selected)
            {
                activityVM.IsSelected = false;
                activityVM.TemporaryMultiplier = 1;
            }

            string signPrefix = totalExp >= 0 ? "+" : "";
            await DisplayAlert("EXP Applied", $"Total: {signPrefix}{totalExp} EXP\n\n⚠️ You're in negative EXP territory!\nCurrent Total: {totalExpValue:N0}\n\n{string.Join("\n", details)}", "OK");
            await CheckEscalationSetupAfterAwardAsync(setupBefore);
            await PromptForAutoAwardSuggestionsAsync();
            return;
        }

        // Get state AFTER applying EXP
        var (levelAfter, _, _) = await _exp.GetProgressAsync(_auth.CurrentUsername, _game!.GameId);
        bool leveledUp = levelAfter > levelBefore;
        await RefreshExpAsync();

        // Clear selections and reset temporary multipliers
        foreach (var activityVM in selected)
        {
            activityVM.IsSelected = false;
            activityVM.TemporaryMultiplier = 1;
        }

        string sign2 = totalExp >= 0 ? "+" : "";
        string levelUpMsg = leveledUp ? $"\n\n🎉 LEVEL UP! Now Level {levelAfter}!" : "";
        if (blockedAwards.Count > 0)
            await ShowBlockedAwardsAsync(blockedAwards, $"Total added: {sign2}{totalExp} EXP{levelUpMsg}");
        else
            await DisplayAlert("EXP Applied", $"Total: {sign2}{totalExp} EXP{levelUpMsg}\n\n{string.Join("\n", details)}", "OK");
        if (leveledUp) await CheckTierCrossingAsync();
        await CheckEscalationSetupAfterAwardAsync(setupBefore);
        await PromptForAutoAwardSuggestionsAsync();
    }

    private async Task ShowBlockedAwardsAsync(
        IReadOnlyList<(Activity Activity, ExpCapBlock Block)> awards, string? prefix = null)
    {
        if (awards.Count == 0) return;
        _ = SoundHelper.PlayCapBlockedSound();
        var first = awards[0].Block;
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(prefix)) lines.Add(prefix);
        foreach (var group in awards.GroupBy(a => a.Activity.Id))
        {
            int requested = group.Sum(a => a.Block.Requested);
            int added = group.Sum(a => a.Block.Added);
            int blocked = requested - added;
            string activityName = ActivityNameView.Text(group.First().Activity);
            lines.Add(added == 0
                ? $"You earned {requested:N0} EXP for {activityName}, but it wasn't added: Lv {group.First().Block.Level} is locked."
                : $"You earned {requested:N0} EXP for {activityName}; {added:N0} was added and {blocked:N0} was blocked by the Lv {group.First().Block.Level} lock.");
        }
        lines.Add($"Unlock: {first.UnlockText}");
        int held = (await _exp.GetExpTotalsAsync(_auth.CurrentUsername, awards[0].Activity.Game)).HeldExp;
        if (held > 0) lines.Add($"{held:N0} EXP held, restored when unlocked.");

        var message = (new Label { Text = string.Join("\n\n", lines), LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var body = new VerticalStackLayout { Spacing = 8 };
        var monsterService = Application.Current?.Handler?.MauiContext?.Services
            .GetService<CapMonsterService>();
        string monsterGameId = awards[0].Activity.Game;
        var loss = await _exp.GetCapLossTotalsAsync(_auth.CurrentUsername, monsterGameId);
        var monsterProgress = CapMonsterService.Progress(loss,
            awards.Where(item => item.Activity.Game == monsterGameId).Sum(item => item.Block.Blocked),
            awards.Where(item => item.Activity.Game == monsterGameId).Sum(item => item.Block.Added));
        var monsterVisual = new Grid { HeightRequest = 170,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        async Task RefreshMonsterAsync()
        {
            monsterVisual.Children.Clear();
            var image = monsterService == null ? CapMonsterService.BlackFallback() :
                await monsterService.GetImageAsync(monsterGameId, monsterProgress.Level);
            monsterVisual.Children.Add(new Image { Source = image,
                HeightRequest = 160, WidthRequest = 160, Aspect = Aspect.AspectFit });
        }
        await RefreshMonsterAsync();
        body.Children.Add(monsterVisual);
        var monsterTitle = (new Label { Text = $"Cap monster · Lv {monsterProgress.Level} · " +
            $"{monsterProgress.IntoLevel:N0} / {monsterProgress.Needed:N0} EXP",
            FontSize = 17, FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        body.Children.Add(monsterTitle);
        body.Children.Add(new ProgressBar { Progress = Math.Clamp(
            (double)monsterProgress.IntoLevel / Math.Max(1, monsterProgress.Needed), 0, 1),
            ProgressColor = AppColors.Get(ThemeKey.WarningText), HeightRequest = 14 });
        body.Children.Add((new Label { Text = "Grows from EXP your caps blocked.",
            FontSize = 12, HorizontalTextAlignment = TextAlignment.Center })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        var levelUp = (new Label { Text = "+1 · Cap monster level up!", FontSize = 18,
            FontAttributes = FontAttributes.Bold, IsVisible = monsterProgress.LeveledUp,
            HorizontalTextAlignment = TextAlignment.Center })
            .ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText);
        body.Children.Add(levelUp);
        body.Children.Add(message);
        foreach (var awarded in awards.Select(item => item.Activity).DistinctBy(item => item.Id)
            .Where(item => item.IsImageOnly))
            body.Children.Add(ActivityNameView.Create(this, awarded));
        if (first.RequiredActivityId > 0)
        {
            var required = await _activities.GetActivityAsync(first.RequiredActivityId);
            if (required?.IsImageOnly == true && awards.All(item => item.Activity.Id != required.Id))
                body.Children.Add(ActivityNameView.Create(this, required, "Unlock activity: "));
        }
        var title = (new Label { Text = $"🔒 Level {first.Level} locked", FontSize = 20,
            FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var footer = new FlexLayout { Direction = Microsoft.Maui.Layouts.FlexDirection.Row,
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End };
        if (monsterService != null)
        {
            var change = (new Button { Text = "Change monster", IsEnabled = !_db.IsReadOnly })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            change.Clicked += async (_, _) =>
            {
                if (await CapMonsterPicker.ShowAsync(this, monsterService, monsterGameId, _db.IsReadOnly))
                    await RefreshMonsterAsync();
            };
            footer.Children.Add(change);
        }
        Button? designMonster = null;
        if (monsterService != null && !_db.IsReadOnly)
        {
            designMonster = (new Button { Text = "Design your own monster" })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            footer.Children.Add(designMonster);
        }
        var ok = (new Button { Text = "OK" }).ThemeColor(VisualElement.BackgroundColorProperty,
            ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(ok);
        Button? go = null;
        if (first.RequiredActivityId > 0)
        {
            go = (new Button { Text = "Go to activity" }).ThemeColor(VisualElement.BackgroundColorProperty,
                ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            footer.Children.Add(go);
        }
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopup.GuardInitialActions(footer);
        var popup = ViewportPopup.Show(this, body, footer, title);
        if (designMonster != null && monsterService != null)
            designMonster.Clicked += async (_, _) =>
            {
                popup.Close();
                done.TrySetResult(false);
                var presets = Application.Current?.Handler?.MauiContext?.Services
                    .GetService<GridCutPresetStore>();
                if (presets != null)
                    await Navigation.PushAsync(new CapMonsterWizardPage(
                        monsterService, presets, monsterGameId, _db.IsReadOnly));
            };
        if (monsterProgress.LeveledUp)
            _ = ShowMonsterLevelUpAsync();
        async Task ShowMonsterLevelUpAsync()
        {
            monsterVisual.Scale = 1.25;
            await monsterVisual.ScaleTo(1, 600, Easing.CubicOut);
            await Task.Delay(1200);
            levelUp.IsVisible = false;
        }
        ok.Clicked += (_, _) => { popup.Close(); done.TrySetResult(false); };
        if (go != null)
            go.Clicked += (_, _) => { popup.Close(); done.TrySetResult(true); };
        if (!await done.Task) return;
        var target = await _activities.GetActivityAsync(first.RequiredActivityId);
        if (target == null) return;
        if (_game != null && string.Equals(_game.GameId, target.Game, StringComparison.OrdinalIgnoreCase))
        {
            _targetCategory = target.Category ?? "Misc";
            _targetActivityId = target.Id;
            _targetMessageShown = false;
            await PrepareTargetLocationAsync();
            await RefreshActivitiesAsync();
        }
        else
        {
            var location = new LastCalculatedLocation { GameId = target.Game,
                Category = target.Category ?? "Misc", ActivityId = target.Id };
            await Shell.Current.GoToAsync(location.GetActivityGridRoute());
        }
    }

    private async Task<bool> ResolveStaleCapsBeforeCalculationAsync()
    {
        var gameIds = _isGroupingMode
            ? _allActivities.Where(item => item.IsSelected)
                .Select(item => item.Activity.Game)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : _game == null ? [] : new List<string> { _game.GameId };
        try
        {
            foreach (string gameId in gameIds)
            {
                while (true)
                {
                    var game = await _games.GetGameAsync(_auth.CurrentUsername, gameId);
                    if (game?.UseEscalationCaps != true) break;
                    int level = (await _exp.GetProgressAsync(_auth.CurrentUsername, gameId)).level;
                    var stale = (await _escalationCaps.GetProgressAsync(
                        _auth.CurrentUsername, gameId, level, enabled: true))
                        .FirstOrDefault(cap => cap.IsStale);
                    if (stale == null) break;
                    // The automatic prompt's local "don't ask today" preference does not apply here.
                    if (!await EscalationCapRenewalPopup.ShowAsync(
                        this, _escalationCaps, _activities, stale, forCalculateExp: true))
                        return false;
                    await RefreshLevelCapsPanelAsync();
                    await RefreshActivitiesAsync();
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            await ShowCalculateExpGateErrorAsync(ex.Message);
            return false;
        }
    }

    private async Task ShowCalculateExpGateErrorAsync(string message)
    {
        var body = (new Label { Text = message, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var close = (new Button { Text = "Close" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        var title = (new Label { Text = "Calculate EXP", FontSize = 18,
            FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        popup = ViewportPopup.Show(this, body, close, title, 500, 360);
        await done.Task;
    }

    private async void OnNextGameClicked(object? sender, EventArgs e)
    {
        System.Diagnostics.Debug.WriteLine("[NEXT_GAME] Button clicked");
        try
        {
            var username = _auth?.CurrentUsername ?? "";
            System.Diagnostics.Debug.WriteLine($"[NEXT_GAME] username={username}");
            if (string.IsNullOrWhiteSpace(username))
            {
                await DisplayAlert("No user", "Cannot determine current user.", "OK");
                return;
            }

            var games = await _games.GetGamesAsync(username);
            System.Diagnostics.Debug.WriteLine($"[NEXT_GAME] games count={games?.Count ?? 0}");
            if (games == null || games.Count == 0)
            {
                await DisplayAlert("No games", "No games available.", "OK");
                return;
            }

            var currentId = _game?.GameId ?? _gameId ?? "";
            System.Diagnostics.Debug.WriteLine($"[NEXT_GAME] currentId={currentId}");
            var currentIndex = games.FindIndex(g =>
                string.Equals(g.GameId, currentId, StringComparison.OrdinalIgnoreCase));

            if (currentIndex < 0)
            {
                System.Diagnostics.Debug.WriteLine("[NEXT_GAME] current game not found in list; defaulting index to 0");
                currentIndex = 0;
            }

            var displayMode = _privacyMode.GetDisplayMode(_auth.CurrentUsername);

            Game? nextGame = null;
            int nextIndex = (currentIndex + 1) % games.Count;
            int checkedCount = 0;

            while (checkedCount < games.Count)
            {
                var candidate = games[nextIndex];
                bool visible = displayMode switch
                {
                    ActivityDisplayMode.PublicOnly =>
                        candidate.GameVisibility == 1 || candidate.GameVisibility == 2,
                    ActivityDisplayMode.PrivateOnly =>
                        candidate.GameVisibility == 0 || candidate.GameVisibility == 2,
                    _ => true
                };

                if (visible && !string.Equals(candidate.GameId, currentId, StringComparison.OrdinalIgnoreCase))
                {
                    nextGame = candidate;
                    break;
                }

                nextIndex = (nextIndex + 1) % games.Count;
                checkedCount++;
            }

            if (nextGame == null)
            {
                await DisplayAlert("No visible games", "No other visible games to navigate to.", "OK");
                return;
            }

            System.Diagnostics.Debug.WriteLine($"[NEXT_GAME] nextGameId={nextGame.GameId} displayName={nextGame.DisplayName}");

            await _games.UpdateLastVisitedAtAsync(username, nextGame.GameId, DateTime.Now);
            System.Diagnostics.Debug.WriteLine("[NEXT_GAME] Updated last-visited");
            var encodedGameId = Uri.EscapeDataString(nextGame.GameId);
            System.Diagnostics.Debug.WriteLine($"[NEXT_GAME] About to navigate, encodedGameId={encodedGameId}");
            await Shell.Current.GoToAsync($"activitygrid?gameId={encodedGameId}");
            System.Diagnostics.Debug.WriteLine("[NEXT_GAME] Navigation call completed");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[NEXT_GAME] EXCEPTION: {ex.GetType().Name}: {ex.Message}");
            System.Diagnostics.Debug.WriteLine($"[NEXT_GAME] Stack: {ex.StackTrace}");
            await DisplayAlert("Next Game error", $"{ex.GetType().Name}: {ex.Message}", "OK");
        }
    }

    private async void OnHomeClicked(object? sender, EventArgs e)
    {
        System.Diagnostics.Debug.WriteLine("[HOME] Button clicked");
        try
        {
            try
            {
                await Shell.Current.GoToAsync("//home");
                System.Diagnostics.Debug.WriteLine("[HOME] Shell GoToAsync //home completed");
                return;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HOME] Shell GoToAsync failed: {ex.Message}, trying PopToRootAsync");
            }

            await Navigation.PopToRootAsync();
            System.Diagnostics.Debug.WriteLine("[HOME] PopToRootAsync completed");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HOME] EXCEPTION: {ex.GetType().Name}: {ex.Message}");
            await DisplayAlert("Home error", $"{ex.GetType().Name}: {ex.Message}", "OK");
        }
    }

    private async Task PromptForAutoAwardSuggestionsAsync()
    {
        if (_db.IsReadOnly || _allActivities == null || _allActivities.Count == 0)
            return;

        var activeStreakAttemptActivityIds = await GetActiveStreakAttemptActivityIdsAsync();

        var candidates = _allActivities
            .Select(vm => vm.Activity)
            .Where(activity =>
            {
                int threshold = activity.AutoSuggestThreshold <= 0 ? 30 : activity.AutoSuggestThreshold;
                return activity.IsActive
                    && !activity.IsAutoAward
                    && !activeStreakAttemptActivityIds.Contains(activity.Id)
                    && activity.DisplayDayStreak >= threshold;
            })
            .OrderBy(activity => activity.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (candidates.Count == 0)
            return;

        bool changed = false;

        foreach (var activity in candidates)
        {
            int threshold = activity.AutoSuggestThreshold <= 0 ? 30 : activity.AutoSuggestThreshold;
            string gameName = _isGroupingMode
                ? (await _games.GetGameAsync(_auth.CurrentUsername, activity.Game))?.DisplayName ?? activity.Game
                : _game?.DisplayName ?? activity.Game;
            var history = Application.Current?.Handler?.MauiContext?.Services.GetService<EscalationHistoryService>();
            bool alreadyCounted = false;
            if (history != null)
            {
                try
                {
                    alreadyCounted = await history.HasActivityThisMonthAsync(
                        _auth.CurrentUsername, activity.Game, activity.Id, DateTime.Today);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("[ESCALATION] monthly check: " + ex);
                }
            }
            var answer = await AutoAwardSuggestionPromptPage.ShowAsync(
                Navigation,
                activity,
                gameName,
                activity.DisplayDayStreak,
                threshold,
                alreadyCounted);
            string? action = answer?.Action;

            if (answer?.Escalate == true && history != null)
                await EscalationPromptFlow.RecordAsync(this, history, _auth.CurrentUsername,
                    activity, gameName, "auto-award", answer.Type, answer.From, answer.To,
                    $"Before {threshold} applied days", $"Reached {activity.DisplayDayStreak} applied days");

            if (action == "Set to Auto")
            {
                activity.IsAutoAward = true;
                if (string.IsNullOrWhiteSpace(activity.AutoAwardFrequency) || activity.AutoAwardFrequency == "None")
                {
                    activity.AutoAwardFrequency = "Daily";
                }
                if (activity.AutoAwardFrequency != "Weekly")
                {
                    activity.AutoAwardDays = "";
                }
                activity.Category = "Auto";

                await _activities.UpdateActivityAsync(activity);
                changed = true;
            }
            else if (action == "Postpone")
            {
                int? postponedThreshold = await ChooseAutoSuggestThresholdAsync(activity);
                if (postponedThreshold.HasValue)
                {
                    int currentStreak = Math.Max(0, activity.DisplayDayStreak);
                    activity.AutoSuggestThreshold = currentStreak + postponedThreshold.Value;
                    await _activities.UpdateActivityAsync(activity);
                    changed = true;
                }
            }
        }

        if (changed)
        {
            int previousCategoryIndex = _currentCategoryIndex;
            string? previousTempCategory = _tempNonNavigableCategory;

            await LoadCategoriesAsync();
            RestoreCategoryPageAfterPromptRefresh(previousCategoryIndex, previousTempCategory);
            await RefreshActivitiesAsync();
        }
    }

    private async Task<HashSet<int>> GetActiveStreakAttemptActivityIdsAsync()
    {
        var activityIds = new HashSet<int>();

        if (_allActivities == null || _allActivities.Count == 0)
            return activityIds;

        try
        {
            var activeStreaksByGame = new Dictionary<string, List<StreakAttempt>>(StringComparer.OrdinalIgnoreCase);

            foreach (var activityVM in _allActivities)
            {
                var activity = activityVM.Activity;
                if (!activity.IsStreakTracked)
                    continue;

                string streakGameId = GetActivityGameId(activity);
                if (!activeStreaksByGame.TryGetValue(streakGameId, out var activeStreaks))
                {
                    activeStreaks = await _streaks.GetActiveStreaksAsync(_auth.CurrentUsername, streakGameId);
                    activeStreaksByGame[streakGameId] = activeStreaks;
                }

                if (activeStreaks.Any(streak => streak.ActivityId == activity.Id))
                    activityIds.Add(activity.Id);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ERROR loading active streak attempts for auto-award suggestions: {ex.Message}");
        }

        return activityIds;
    }

    private async Task<int?> ChooseAutoSuggestThresholdAsync(Activity activity)
    {
        return await AutoAwardPostponePromptPage.ShowAsync(
            Navigation,
            activity,
            Math.Max(activity.AutoSuggestThreshold, 30));
    }

    private void RestoreCategoryPageAfterPromptRefresh(int previousCategoryIndex, string? previousTempCategory)
    {
        categoryPicker.SelectedIndexChanged -= OnCategoryChanged;
        try
        {
            if (!string.IsNullOrWhiteSpace(previousTempCategory) &&
                _categories.Any(c => string.Equals(c, previousTempCategory, StringComparison.OrdinalIgnoreCase)))
            {
                _tempNonNavigableCategory = previousTempCategory;
                _currentCategoryIndex = _navigableCategories.Count > 0
                    ? Math.Clamp(previousCategoryIndex, 0, _navigableCategories.Count - 1)
                    : 0;
                UpdateCategoryDisplay();
                return;
            }

            _tempNonNavigableCategory = null;
            _currentCategoryIndex = _navigableCategories.Count > 0
                ? Math.Clamp(previousCategoryIndex, 0, _navigableCategories.Count - 1)
                : 0;
            UpdateCategoryDisplay();
        }
        finally
        {
            categoryPicker.SelectedIndexChanged += OnCategoryChanged;
        }
    }

    /// <summary>
    /// Show context menu for a normal activity card.
    /// Delegates to ShowUnifiedContextMenu (shared logic).
    /// </summary>
    private async Task ShowContextMenu(ActivityGameViewModel activityVM)
    {
        var activity = activityVM.Activity;
        string notesOption = !string.IsNullOrEmpty(activity.Notes)
            ? "Edit Notes"
            : "Add Notes";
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
            ["edit_activity"]      = "Edit Activity",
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
            ["move_game"]          = "Move to Another Game",
            ["assign_grouping"]    = "Assign to Grouping",
            ["disable"]            = "Disable Activity",
            ["remove"]             = "Remove Activity",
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

        var popup = new ActivityContextMenuPopup(this, activity, options);
        string? result =
            await popup.GetResultAsync();

        if (result == null) return;

        if (result == "Edit Activity")
        {
            var editPage = new EditActivityPage(
                _auth, _activities, _game!.GameId, activity);
            await Navigation.PushModalAsync(editPage);
            await RefreshActivitiesAsync();
        }
        else if (result == "Edit Category")
        {
            await HandleEditCategory(activity, activityVM);
        }
        else if (result == " Dev Edit")
        {
            await HandleDevEditAsync(activity);
        }
        else if (result.StartsWith("Set Multiplier"))
        {
            var multiplierPage = new SetMultiplierPage(activity);
            await Navigation.PushModalAsync(multiplierPage);
            var multiplier = await multiplierPage.WaitForResultAsync();
            if (multiplier.HasValue)
            {
                activity.Multiplier = multiplier.Value;
                await _activities.UpdateActivityAsync(activity);
                activityVM.UpdateActivity(activity);
                await RefreshActivitiesAsync();
            }
        }
        else if (result.StartsWith("Applied X Times"))
        {
            try
            {
                await HandleAppliedXTimes(
                    activity, activityVM,
                    isStreakAttempt: false, attemptVM: null);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Activity completion failed: {ex}");
                await DisplayAlert("Activity completion failed", ex.Message, "OK");
            }
        }
        else if (result == "Update Streak Values")
        {
            await HandleUpdateStreakValues(
                activity, activityVM, attemptVM: null);
        }
        else if (result.StartsWith("Times Completed"))
        {
            await HandleEditTimesCompleted(activity, activityVM);
        }
        else if (result == "Edit Notes" || result == "Add Notes")
        {
            await HandleEditNotes(activity, activityVM);
        }
        else if (result.StartsWith(" Add Image Idea") ||
                 result.StartsWith(" Edit Image Idea:"))
        {
            await EditImageIdea(activityVM);
        }
        else if (result == "Duplicate as Negative")
        {
            await HandleDuplicateAsNegative(activity);
        }
        else if (result == "Set Manual Priority")
        {
            await HandleSetManualPriority(activity, activityVM);
        }
        else if (result == "Set Auto-Award")
        {
            var autoAwardPage = new SetAutoAwardPage(activity);
            await Navigation.PushModalAsync(autoAwardPage);
            if (await autoAwardPage.WaitForResultAsync())
            {
                await _activities.UpdateActivityAsync(activity);
                activityVM.UpdateActivity(activity);
                await RefreshActivitiesAsync();
                await DisplayAlert("Success",
                    $"Auto-award configured for '{ActivityNameView.Text(activity)}'", "OK");
            }
        }
        else if (result == "Move to Another Game")
        {
            await HandleMoveToAnotherGame(activity);
        }
        else if (result == "Assign to Grouping")
        {
            await HandleAssignToGrouping(activity);
        }
        else if (result == "Disable Activity")
        {
            await DisableActivity(activityVM);
        }
        else if (result == "Remove Activity")
        {
            await RemoveActivity(activityVM);
        }
        else if (result == " Visibility: Public" ||
                 result == " Visibility: Both" ||
                 result == " Visibility: Private")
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
            await DisplayAlert("Visibility Set",
                $"\"{ActivityNameView.Text(activity)}\" → {visLabel}.", "OK");
            await RefreshActivitiesAsync();
        }
        else if (result == " Image Only: ON (tap to disable)" ||
                 result == " Image Only: OFF (tap to enable)")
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

    private async Task DisableActivity(ActivityGameViewModel activityVM)
    {
        bool confirm = await ConfirmForActivityAsync(activityVM.Activity, "Disable Activity",
            "This will hide the activity. You can restore it later from Manage Activities.", "Disable");
        
        if (!confirm) return;
        
        await _activities.BlankActivityAsync(activityVM.Activity.Id);
        await RefreshActivitiesAsync();
    }
    
    private async Task RemoveActivity(ActivityGameViewModel activityVM)
    {
        bool confirm = await ConfirmForActivityAsync(activityVM.Activity, "Remove Activity",
            "This will reset ALL data for this activity. The row will remain blank. This cannot be undone!", "Remove");
        
        if (!confirm) return;
        
        bool doubleConfirm = await ConfirmForActivityAsync(activityVM.Activity, "Are you sure?",
            "All data for this activity will be lost.", "Yes, Remove It");
        
        if (!doubleConfirm) return;
        
        await _activities.ResetActivityToDefaultsAsync(activityVM.Activity.Id);
        await RefreshActivitiesAsync();
    }

    private async Task EditActivity(ActivityGameViewModel activityVM)
    {
        var editPage = new EditActivityPage(_auth, _activities, _game!.GameId, activityVM.Activity);
        await Navigation.PushModalAsync(editPage);
        await RefreshActivitiesAsync();
    }

    private async Task SetMultiplier(ActivityGameViewModel activityVM)
    {
        var multiplierPage = new SetMultiplierPage(activityVM.Activity);
        await Navigation.PushModalAsync(multiplierPage);

        var result = await multiplierPage.WaitForResultAsync();
        if (result.HasValue)
        {
            activityVM.Activity.Multiplier = result.Value;
            await _activities.UpdateActivityAsync(activityVM.Activity);
            activityVM.UpdateActivity(activityVM.Activity);
        }
    }

    private async Task SetTemporaryMultiplier(ActivityGameViewModel activityVM)
    {
        string result = await DisplayPromptAsync(
            "Applied How Many Times?",
            $"Enter number of times '{activityVM.Name}' was done today.\nThis is a one-time multiplier (won't save to activity).",
            "OK",
            "Cancel",
            "1",
            maxLength: 3,
            keyboard: Keyboard.Numeric);

        if (!string.IsNullOrEmpty(result) && int.TryParse(result, out int times))
        {
            if (times > 0 && times <= 999)
            {
                activityVM.TemporaryMultiplier = times;
                
                if (!activityVM.IsSelected)
                {
                    activityVM.IsSelected = true;
                }
                
                await DisplayAlert("Temporary Multiplier Set", 
                    $"'{activityVM.Name}' will be applied {times} times for the next calculation only.\n\nThe activity has been selected for you.", 
                    "OK");
            }
            else
            {
                await DisplayAlert("Invalid", "Please enter a number between 1 and 999", "OK");
            }
        }
    }

    private async Task DuplicateAsNegative(ActivityGameViewModel activityVM)
    {
        string negativeName = $"{activityVM.Name} (Negative)";
        string encodedName = Uri.EscapeDataString(negativeName);
        string encodedImage = Uri.EscapeDataString(activityVM.ImagePath ?? "");
        string encodedCategory = Uri.EscapeDataString("Negative");
        
        var queryParams = $"addactivity?gameId={_game!.GameId}&prefillName={encodedName}&prefillLevel=-500&prefillImage={encodedImage}&prefillCategory={encodedCategory}&isNegative=true&noHabitTarget=true";
        
        if (activityVM.Activity.StartDate.HasValue)
        {
            queryParams += $"&prefillStartDate={activityVM.Activity.StartDate.Value:o}";
        }
        
        if (activityVM.Activity.EndDate.HasValue)
        {
            queryParams += $"&prefillEndDate={activityVM.Activity.EndDate.Value:o}";
        }
        
        await Shell.Current.GoToAsync(queryParams);
    }

    private async Task SetAutoAward(ActivityGameViewModel activityVM)
    {
        var autoAwardPage = new SetAutoAwardPage(activityVM.Activity);
        await Navigation.PushModalAsync(autoAwardPage);

        var result = await autoAwardPage.WaitForResultAsync();
        if (result)
        {
            await _activities.UpdateActivityAsync(activityVM.Activity);
            activityVM.UpdateActivity(activityVM.Activity);
            await RefreshActivitiesAsync();
            
            await DisplayAlert("Success", 
                $"Auto-award configured for '{activityVM.Name}'", 
                "OK");
        }
    }

    private async void OnShowAllToggled(object? sender, EventArgs e)
    {
        _showAllActivities = !_showAllActivities;
        
        if (_showAllActivities)
        {
            btnShowAll.Text = "👁️ Showing ALL";
            btnShowAll.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground);
            btnShowAll.ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        }
        else
        {
            btnShowAll.Text = "👁️ Show All Days";
            btnShowAll.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator);
            btnShowAll.ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        }
        
        _tempNonNavigableCategory = null;
        await UpdateNavigableCategoriesAsync();
        
        if (_currentCategoryIndex >= _navigableCategories.Count)
        {
            _currentCategoryIndex = 0;
        }
        
        UpdateCategoryDisplay();
        await RefreshActivitiesAsync();
    }

    private async Task UpdateHabitStreak(ActivityGameViewModel activityVM)
    {
        var activity = activityVM.Activity;
        
        // Ask for Habit Streak first
        string? habitResult = await DisplayPromptAsync(
            "Habit Streak",
            $"For 7-day graduation.\nCurrent: {activity.HabitStreak}",
            "Next",
            "Cancel",
            initialValue: activity.HabitStreak.ToString(),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrEmpty(habitResult)) return;

        // Then ask for Display Day Streak
        string? displayResult = await DisplayPromptAsync(
            "Display Day Streak",
            $"Scheduled days bonus.\nCurrent: {activity.DisplayDayStreak}",
            "Save Both",
            "Cancel",
            initialValue: activity.DisplayDayStreak.ToString(),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrEmpty(displayResult)) return;

        // Apply both
        bool changed = false;

        if (int.TryParse(habitResult, out int newHabitStreak) && newHabitStreak >= 0)
        {
            activity.HabitStreak = newHabitStreak;
            changed = true;
        }

        if (int.TryParse(displayResult, out int newDisplayStreak) && newDisplayStreak >= 0)
        {
            activity.DisplayDayStreak = newDisplayStreak;
            if (newDisplayStreak > 0)
            {
                activity.LastDisplayDayUsed = DateTime.UtcNow.Date;
            }
            else
            {
                activity.AutoSuggestThreshold = 30;
            }
            activityVM.DisplayDayStreak = newDisplayStreak;
            changed = true;
        }

        if (changed)
        {
            await _activities.UpdateActivityAsync(activity);
            activityVM.UpdateActivity(activity);
            await DisplayAlert("Updated",
                $"Habit streak: {activity.HabitStreak}\nDisplay day streak: {activity.DisplayDayStreak}",
                "OK");
        }

        await RefreshActivitiesAsync();
    }

    private async Task EditTimesCompleted(ActivityGameViewModel activityVM)
    {
        var activity = activityVM.Activity;
        
        string result = await DisplayPromptAsync(
            "Times Completed",
            $"Current: {activity.TimesCompleted}\n\nThis increases when the activity is completed, even if EXP is capped.",
            initialValue: activity.TimesCompleted.ToString(),
            keyboard: Keyboard.Numeric);

        if (!string.IsNullOrEmpty(result) && int.TryParse(result, out int newCount) && newCount >= 0)
        {
            activity.TimesCompleted = newCount;
            await _activities.UpdateActivityAsync(activity);
            activityVM.TimesCompleted = newCount;
            await DisplayAlert("Updated", $"Times completed: {newCount}", "OK");
            await RefreshActivitiesAsync();
        }
    }

    private async Task EditNotes(ActivityGameViewModel activityVM)
    {
        var activity = activityVM.Activity;
        
        string? result = await DisplayPromptAsync(
            "📝 Notes",
            "Enter notes or clarifications for this activity:",
            initialValue: activity.Notes ?? "",
            maxLength: 500,
            placeholder: "e.g., Only applies after 4pm, Only on weekdays...");

        if (result == null) return;

        activity.Notes = result.Trim();
        await _activities.UpdateActivityAsync(activity);
        
        activityVM.UpdateActivity(activity);
        
        if (string.IsNullOrWhiteSpace(result))
        {
            await DisplayAlert("Notes Cleared", "Notes have been removed.", "OK");
        }
        else
        {
            await DisplayAlert("Notes Saved", "Notes have been updated.", "OK");
        }
        
        await RefreshActivitiesAsync();
    }

    private async Task EditImageIdea(
        ActivityGameViewModel activityVM)
    {
        var activity = activityVM.Activity;
        string? result = await DisplayPromptAsync(
            " Image Idea",
            "Describe what image should represent this activity:",
            initialValue: activity.ImageIdea ?? "",
            maxLength: 300,
            placeholder: "e.g., A person lifting weights at a gym...");
        if (result == null) return;
        activity.ImageIdea = result.Trim();
        await _activities.UpdateActivityAsync(activity);
        activityVM.UpdateActivity(activity);
        await RefreshActivitiesAsync();
    }

    private void OnSelectAllClicked(object? sender, EventArgs e)
    {
        if (_currentlyVisibleActivities == null) return;
        
        foreach (var activity in _currentlyVisibleActivities)
        {
            activity.IsSelected = true;
        }
    }

    private async void OnOptionsClicked(object? sender, EventArgs e)
    {
        bool wasInitialLoad = _isInitialLoad;
        var popup = new OptionsPopupPage();
        await Navigation.PushModalAsync(popup);
        
        string? result = await popup.WaitForResultAsync();
        
        if (string.IsNullOrEmpty(result)) return;

        if (result == "View Activity Log")
        {
            OnViewLogClicked(sender, e);
        }
        else if (result == "Refresh")
        {
            await RefreshActivitiesAsync();
        }
        else if (result == "Game settings")
        {
            await ShowEscalationCapsOptionAsync();
        }
        else if (result == "Manual EXP Adjustment")
        {
            await ManualExpAdjustmentAsync();
        }
        else if (result == "Change Category (All on Page)")
        {
            await BulkChangeCategoryAsync();
        }
        else if (result == "Set All as Possible (All on Page)")
        {
            await BulkSetAsPossibleAsync();
        }
        else if (result == "Export Data")
        {
            await DisplayAlert("Export", "Export functionality coming soon.", "OK");
        }
        else if (result == "Run SQL (Dev)")
        {
            await Task.Delay(300);
            await RunDevSqlAsync();
        }
        else if (result == "Reset Load Prompts")
        {
            bool confirm = await DisplayAlert(
                "Reset Load Prompts",
                "Reset all game load prompts for this game? Activity suggestions and other on-load popups will re-trigger on next entry.",
                "Reset",
                "Cancel");
            if (!confirm) return;

            var conn = await _db.GetConnectionAsync();
            await conn.ExecuteAsync(
                "DELETE FROM activity_suggestion_logs WHERE Username = ? AND GameId = ?",
                _auth.CurrentUsername,
                _game.GameId);

            var gameId = _game.GameId;
            var username = _auth.CurrentUsername;
            var checkTypes = new[] { "StaleActivitiesCheck", "ExpiredActivitiesCheck", "BrokenStreakCheck", "HabitTargetCheck", "AutoAwardCheck" };
            foreach (var checkType in checkTypes)
            {
                await conn.ExecuteAsync(
                    "DELETE FROM daily_checks WHERE Key = ?",
                    $"{checkType}_{username}_{gameId}");
            }

            _isInitialLoad = true;

            await DisplayAlert(
                "Reset Load Prompts",
                "Done. Load prompts will re-trigger immediately on next navigation.",
                "OK");
        }
        else if (result == "Test Load Prompts")
        {
            await Task.Delay(300);
            var testPage = new TestLoadPromptsPage();
            await Navigation.PushModalAsync(testPage);
            string? prompt = await testPage.WaitForResultAsync();

            if (string.IsNullOrEmpty(prompt)) return;

            var placeholder = new Activity
            {
                Id = -1,
                Name = "[Test Placeholder]",
                IsActive = true,
                Category = "Test"
            };

            if (prompt == "Broken Streak")
            {
                var list = new List<(Activity activity, int brokenStreak, int penalty)>
                {
                    (placeholder, 5, 10)
                };
                var page = new StreakBrokenPage(_auth, _activities, _exp, _streaks,
                    _game.GameId, _game.DisplayName, list);
                await Navigation.PushModalAsync(page);
                await page.GetResultAsync();
            }
            else if (prompt == "Stale Activities")
            {
                var list = new List<Activity>
                {
                    new Activity { Id = -1, Name = "[Test Placeholder]", IsActive = true, Category = "Test" },
                    new Activity { Id = -2, Name = "[Test Streak Private Image]", IsActive = true, Category = "[Test Streak Private Image]", IsStreakTracked = true, IsStreakContainer = true, ActivityVisibility = 0, IsImageOnly = true, ImagePath = "activity_639283878539641572.png", StartDate = DateTime.Now.AddMonths(-3) }
                };
                var page = new StaleActivitiesConfirmationPage(list, _activities);
                await Navigation.PushModalAsync(page);
                await page.GetMovedCountAsync();
            }
            else if (prompt == "Expired Activities")
            {
                await DisplayAlert(
                    "Expired Activities",
                    "1 activity(ies) passed their end date and were moved to the 'Expired' category.\n\nUse the 'Expired' filter to view them.",
                    "OK");
            }
            else if (prompt == "Habit Target (Expired Mode)")
            {
                var list = new List<Activity> { placeholder };
                var page = new HabitTargetDecisionPage(_activities, list, isExpiredMode: true);
                await Navigation.PushModalAsync(page);
            }
            else if (prompt == "Auto Award")
            {
                var list = new List<Activity> { placeholder };
                var (currentLevel, _, _) = await _exp.GetProgressAsync(_auth.CurrentUsername, _game.GameId);
                var dayCounts = new Dictionary<int, int> { { -1, 1 } };
                var page = new AutoAwardConfirmationPage(
                    list,
                    _exp,
                    _activities,
                    _auth.CurrentUsername,
                    _game.GameId,
                    currentLevel,
                    dayCounts);
                await Navigation.PushModalAsync(page);
                await page.WaitForCompletionAsync();
            }
            else if (prompt == "Activity Suggestions")
            {
                var fakeSuggestion = new ActivitySuggestion
                {
                    Id = "-1",
                    Name = "[Test Suggestion]",
                    Category = "Test"
                };
                var suggestionPage = new ActivitySuggestionPage(
                    new List<ActivitySuggestion> { fakeSuggestion },
                    _game.GameId);
                await Navigation.PushAsync(suggestionPage);
                await suggestionPage.GetSelectedAsync();
            }
            else if (prompt == "Catch-Up (Missed Days)")
            {
                // Temporarily set LastVisitedAt to 3 days ago so GameCatchUpPage
                // has a valid catch-up date range and doesn't immediately exit
                var fakePastDate = DateTime.Now.AddDays(-3);
                await _games.UpdateLastVisitedAtAsync(_auth.CurrentUsername, _game.GameId, fakePastDate);
                _game.LastVisitedAt = fakePastDate;

                await Task.Delay(300);
                string encodedGameId = Uri.EscapeDataString(_game.GameId);
                await Shell.Current.GoToAsync($"//home/gamecatchup?gameId={encodedGameId}");
            }
        }

        _isInitialLoad = wasInitialLoad;
    }

    private async Task RunDevSqlAsync()
    {
        var inputPage = new SqlInputPage();
        await Navigation.PushModalAsync(inputPage);
        
        string? sql = await inputPage.WaitForResultAsync();

        if (string.IsNullOrWhiteSpace(sql)) return;

        await Task.Delay(300);

        try
        {
            var conn = await _db.GetConnectionAsync();
            string trimmed = sql.Trim();

            if (trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new System.Text.StringBuilder();
                var rawConn = conn.GetConnection();
                var stmt = SQLite.SQLite3.Prepare2(rawConn.Handle, trimmed);
                try
                {
                    int colCount = SQLite.SQLite3.ColumnCount(stmt);
                    var headers = new List<string>();
                    for (int i = 0; i < colCount; i++)
                        headers.Add(SQLite.SQLite3.ColumnName16(stmt, i));

                    int rowCount = 0;
                    while (SQLite.SQLite3.Step(stmt) == SQLite.SQLite3.Result.Row)
                    {
                        rowCount++;
                        var parts = new List<string>();
                        for (int i = 0; i < colCount; i++)
                        {
                            var colType = SQLite.SQLite3.ColumnType(stmt, i);
                            string val = colType switch
                            {
                                SQLite.SQLite3.ColType.Integer =>
                                    SQLite.SQLite3.ColumnInt64(stmt, i).ToString(),
                                SQLite.SQLite3.ColType.Float =>
                                    SQLite.SQLite3.ColumnDouble(stmt, i).ToString(),
                                SQLite.SQLite3.ColType.Null => "NULL",
                                _ => SQLite.SQLite3.ColumnString(stmt, i)
                            };
                            parts.Add($"{headers[i]}={val}");
                        }
                        sb.AppendLine(string.Join(" | ", parts));
                    }

                    if (rowCount == 0)
                        sb.AppendLine("(no rows)");
                }
                finally
                {
                    SQLite.SQLite3.Finalize(stmt);
                }

                string resultText = sb.ToString().Trim();
                await SqlResultPage.ShowAsync(Navigation, resultText);
            }
            else
            {
                int rows = await conn.ExecuteAsync(trimmed);
                await DisplayAlert("Success", $"Affected {rows} row(s).", "OK");
                await RefreshActivitiesAsync();
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("SQL Error", ex.Message, "OK");
        }
    }

    private async Task BulkSetAsPossibleAsync()
    {
        if (_game == null) return;

        var displayedActivities = GetCurrentlyDisplayedActivities();
        
        if (displayedActivities.Count == 0)
        {
            await DisplayAlert("No Activities", "No activities are currently displayed on this page.", "OK");
            return;
        }

        int notPossibleCount = displayedActivities.Count(a => !a.Activity.IsPossible);
        
        if (notPossibleCount == 0)
        {
            await DisplayAlert("Already Possible", "All activities on this page are already marked as Possible.", "OK");
            return;
        }

        bool confirm = await DisplayAlert(
            "Set as Possible",
            $"Mark {notPossibleCount} activities as 'Possible'?\n\nPossible activities won't show in normal filters - only under 'Possible' filter.",
            "Yes",
            "No");

        if (!confirm) return;

        int updated = 0;
        foreach (var activityVM in displayedActivities)
        {
            if (!activityVM.Activity.IsPossible)
            {
                activityVM.Activity.IsPossible = true;
                await _activities.UpdateActivityAsync(activityVM.Activity);
                updated++;
            }
        }

        await DisplayAlert("Done", $"Marked {updated} activities as Possible.", "OK");
        await RefreshActivitiesAsync();
    }

    private async Task BulkChangeCategoryAsync()
    {
        if (_game == null) return;

        var displayedActivities = GetCurrentlyDisplayedActivities();
        
        if (displayedActivities.Count == 0)
        {
            await DisplayAlert("No Activities", "No activities are currently displayed on this page.", "OK");
            return;
        }

        var options = new List<string>();
        foreach (var cat in _categories.OrderBy(c => c))
        {
            options.Add(cat);
        }
        options.Add("➕ New Category");
        options.Add("Cancel");

        string? selectedCategory = await DisplayActionSheet(
            $"Move {displayedActivities.Count} activities to:",
            "Cancel",
            null,
            options.ToArray());

        if (selectedCategory == null || selectedCategory == "Cancel") return;

        string newCategory;
        if (selectedCategory == "➕ New Category")
        {
            string? newCatName = await DisplayPromptAsync(
                "New Category",
                "Enter new category name:");
            
            if (string.IsNullOrWhiteSpace(newCatName)) return;
            newCategory = newCatName.Trim();
        }
        else
        {
            newCategory = selectedCategory;
        }

        bool confirm = await DisplayAlert(
            "Confirm",
            $"Move {displayedActivities.Count} activities to '{newCategory}'?",
            "Yes",
            "No");

        if (!confirm) return;

        foreach (var activityVM in displayedActivities)
        {
            activityVM.Activity.Category = newCategory;
            await _activities.UpdateActivityAsync(activityVM.Activity);
        }

        await DisplayAlert("Done", $"Moved {displayedActivities.Count} activities to '{newCategory}'.", "OK");
        await LoadCategoriesAsync();
        await RefreshActivitiesAsync();
    }

    private List<ActivityGameViewModel> GetCurrentlyDisplayedActivities()
    {
        var displayed = new List<ActivityGameViewModel>();
        
        if (activitiesCollection?.Content is not VerticalStackLayout mainStack) 
            return displayed;

        foreach (var child in mainStack.Children)
        {
            if (child is Grid row)
            {
                foreach (var gridChild in row.Children)
                {
                    if (gridChild is Frame frame && frame.BindingContext is ActivityGameViewModel vm)
                    {
                        displayed.Add(vm);
                    }
                }
            }
            else if (child is Frame frame && frame.BindingContext is ActivityGameViewModel vm)
            {
                displayed.Add(vm);
            }
        }

        return displayed;
    }

    private async Task ManualExpAdjustmentAsync()
    {
        if (_game == null) return;

        string? amountStr = await DisplayPromptAsync(
            "Manual EXP Adjustment",
            "Enter EXP amount (negative to subtract):",
            placeholder: "e.g. 100 or -50",
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(amountStr)) return;

        if (!int.TryParse(amountStr, out int amount))
        {
            await DisplayAlert("Invalid", "Please enter a valid number.", "OK");
            return;
        }

        if (amount == 0)
        {
            await DisplayAlert("No Change", "Amount is 0, no change made.", "OK");
            return;
        }

        string? reason = await DisplayPromptAsync(
            "Reason (optional)",
            "Enter a reason for this adjustment:",
            placeholder: "e.g. Correction, Bonus, etc.");

        string description = string.IsNullOrWhiteSpace(reason) 
            ? "Manual EXP Adjustment" 
            : $"Manual: {reason.Trim()}";

        await ExpAwarder.Current.ApplyAdjustmentAsync(_auth.CurrentUsername, _game.GameId, description, amount, 0);
        await RefreshExpAsync();
        
        string sign = amount > 0 ? "+" : "";
        await DisplayAlert("EXP Adjusted", $"{sign}{amount} EXP applied.\n\nReason: {description}", "OK");
    }
}

internal class SqlResultPage : Bannister.Views.ModeThemedPage
{
    private readonly TaskCompletionSource<bool> _completion = new();
    private bool _isClosing;

    private SqlResultPage(string resultText)
    {


        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            HasShadow = true,
            WidthRequest = 600,
            MaximumHeightRequest = 700,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(20)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var stack = new VerticalStackLayout { Spacing = 12 };
        stack.Children.Add((new Label
        {
            Text = "SQL Result",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        var resultLabel = (new Label
        {
            Text = resultText,
            FontSize = 13,
            FontFamily = "Consolas",
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true);
        stack.Children.Add(new ScrollView
        {
            Content = resultLabel,
            HeightRequest = 450
        });

        var buttonGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 12
        };

        var copyButton = (new Button
        {
            Text = "Copy",
            CornerRadius = 8,
            HeightRequest = 44,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        copyButton.Clicked += async (_, _) =>
        {
            await Clipboard.SetTextAsync(resultText);
            copyButton.Text = "Copied";
        };
        buttonGrid.Add(copyButton, 0, 0);

        var okButton = (new Button
        {
            Text = "OK",
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        okButton.Clicked += async (_, _) => await CloseAsync();
        buttonGrid.Add(okButton, 1, 0);

        stack.Children.Add(buttonGrid);
        card.Content = stack;

        var root = new Grid();
        root.Children.Add(card);
        Content = root;
    }

    public static async Task ShowAsync(INavigation navigation, string resultText)
    {
        var page = new SqlResultPage(resultText);
        await navigation.PushModalAsync(page);
        await page._completion.Task;
    }

    private async Task CloseAsync()
    {
        if (_isClosing)
            return;

        _isClosing = true;
        await Navigation.PopModalAsync(animated: false);
        _completion.TrySetResult(true);
    }

    protected override void OnDisappearing()
    {
        _completion.TrySetResult(true);
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync();
        return true;
    }
}

internal sealed record AutoAwardSuggestionOutcome(string? Action, bool Escalate,
    string Type, string From, string To);

internal class AutoAwardSuggestionPromptPage : ContentPage
{
    private readonly TaskCompletionSource<AutoAwardSuggestionOutcome?> _completion = new();
    private readonly Activity _activity;
    private readonly string _gameName;
    private readonly int _streak;
    private readonly int _threshold;
    private bool _isClosing;
    private EscalationChoiceView _escalationChoice = null!;
    private readonly bool _alreadyCounted;

    private AutoAwardSuggestionPromptPage(Activity activity, string gameName, int streak, int threshold,
        bool alreadyCounted)
    {
        _activity = activity;
        _gameName = gameName;
        _streak = streak;
        _threshold = threshold;
        _alreadyCounted = alreadyCounted;
        this.ThemeColor(BackgroundColorProperty, ThemeKey.Overlay);
        BuildUI();
    }

    public static async Task<AutoAwardSuggestionOutcome?> ShowAsync(INavigation navigation, Activity activity,
        string gameName, int streak, int threshold, bool alreadyCounted)
    {
        var page = new AutoAwardSuggestionPromptPage(activity, gameName, streak, threshold, alreadyCounted);
        await navigation.PushModalAsync(page);
        return await page._completion.Task;
    }

    private void BuildUI()
    {
        Content = new Grid();
        var header = new VerticalStackLayout { Spacing = 10 };
        header.Children.Add((new Label { Text = _gameName, FontSize = 14,
            FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2,
                classifyPageText: true));
        header.Children.Add(BuildActivityVisual(_activity));

        var body = new VerticalStackLayout { Spacing = 12 };
        body.Children.Add((new Label { Text = "Auto EXP reward?", FontSize = 18,
            FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1,
                classifyPageText: true));
        body.Children.Add((new Label
        {
            Text = $"You have applied this activity on {_streak} display days, reaching the suggestion threshold of {_threshold}. " +
                "If you turn on auto-award, it will move to the Auto category and appear in auto-award confirmations on its scheduled days.",
            FontSize = 15,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2,
            classifyPageText: true));

        _escalationChoice = new EscalationChoiceView(_gameName, _alreadyCounted);
        body.Children.Add(_escalationChoice.Content);

        var buttons = new VerticalStackLayout { Spacing = 8 };
        buttons.Children.Add(BuildButton("Yes, Set to Auto", ThemeKey.SuccessButtonBackground,
            ThemeKey.ButtonPrimaryText, "Set to Auto"));
        buttons.Children.Add(BuildButton("Postpone", ThemeKey.WarningButtonBackground,
            ThemeKey.ButtonPrimaryText, "Postpone"));
        buttons.Children.Add(BuildButton("No, Skip", ThemeKey.NeutralButtonBackground,
            ThemeKey.NeutralButtonText, null));
        ViewportPopup.Show(this, body, buttons, header, maximumWidth: 620, maximumHeight: 650);
    }

    private View BuildActivityVisual(Activity activity)
    {
        if (activity.IsImageOnly)
            return ActivityNameView.Create(this, activity, fontSize: 26,
                imageSize: 96, rowHeight: 112, maximumWidth: 560);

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

    private Button BuildButton(string text, ThemeKey background, ThemeKey textColor, string? result)
    {
        var button = (new Button
        {
            Text = text,
            CornerRadius = 8,
            HeightRequest = 46,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(VisualElement.BackgroundColorProperty, background).ThemeColor(Button.TextColorProperty, textColor);
        button.Clicked += (s, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"auto-award button clicked: {result ?? "Skip"}");
            _ = CloseAsync(result);
        };
        return button;
    }

    private async Task CloseAsync(string? result)
    {
        if (_isClosing)
            return;

        _isClosing = true;
        System.Diagnostics.Debug.WriteLine($"auto-award close requested: {result ?? "null"}");

        try
        {
            System.Diagnostics.Debug.WriteLine("auto-award close before PopModalAsync");
            await Navigation.PopModalAsync(animated: false);
            System.Diagnostics.Debug.WriteLine("auto-award close after PopModalAsync");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Failed to close auto-award suggestion prompt: " + ex);
        }

        bool completed = _completion.TrySetResult(new AutoAwardSuggestionOutcome(result,
            _escalationChoice.IsYes, _escalationChoice.Type,
            _escalationChoice.From, _escalationChoice.To));
        System.Diagnostics.Debug.WriteLine($"auto-award close TrySetResult: {completed}");
    }

    protected override void OnDisappearing()
    {
        System.Diagnostics.Debug.WriteLine("auto-award suggestion prompt disappearing");
        if (!_isClosing)
            _completion.TrySetResult(null);
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        System.Diagnostics.Debug.WriteLine("auto-award suggestion back button pressed");
        _ = CloseAsync(null);
        return true;
    }
}

internal class AutoAwardPostponePromptPage : ContentPage
{
    private readonly TaskCompletionSource<int?> _completion = new();
    private readonly Activity _activity;
    private readonly int _initialThreshold;
    private Editor? _manualEntry;
    private bool _isClosing;

    private AutoAwardPostponePromptPage(Activity activity, int initialThreshold)
    {
        _activity = activity;
        _initialThreshold = initialThreshold;
        this.ThemeColor(BackgroundColorProperty, ThemeKey.Overlay);
        BuildUI();
    }

    public static async Task<int?> ShowAsync(INavigation navigation, Activity activity, int initialThreshold)
    {
        var page = new AutoAwardPostponePromptPage(activity, initialThreshold);
        await navigation.PushModalAsync(page);
        return await page._completion.Task;
    }

    private void BuildUI()
    {
        var card = (new Frame
        {
            CornerRadius = 16,
            Padding = 0,
            HasShadow = true,
            WidthRequest = 420,
            MaximumWidthRequest = 520,
            MaximumHeightRequest = 680,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(20)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var stack = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto)
            }
        };

        var titleLabel = (new Label
        {
            Text = "Postpone Auto Suggestion",
            FontSize = 22,
            FontAttributes = FontAttributes.Bold,
            Padding = new Thickness(22, 20, 22, 8)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true);
        Grid.SetRow(titleLabel, 0);
        stack.Children.Add(titleLabel);

        var topDivider = (new BoxView
        {
            HeightRequest = 1
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator);
        Grid.SetRow(topDivider, 1);
        stack.Children.Add(topDivider);

        var contentStack = new VerticalStackLayout
        {
            Spacing = 12,
            Padding = new Thickness(22, 18)
        };

        contentStack.Children.Add(ActivityNameView.Create(this, _activity, fontSize: 20,
            imageSize: 76, rowHeight: 90, maximumWidth: 480));

        contentStack.Children.Add((new Label
        {
            Text = "Postpone the suggestion. Choose how many more days from now before this activity is suggested again.",
            FontSize = 14,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));

        var fixedGrid = new Grid
        {
            ColumnSpacing = 8,
            RowSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            }
        };

        int[] thresholds = { 60, 90, 180, 365 };
        for (int i = 0; i < thresholds.Length; i++)
        {
            var button = BuildThresholdButton(thresholds[i]);
            Grid.SetColumn(button, i % 2);
            Grid.SetRow(button, i / 2);
            fixedGrid.Children.Add(button);
        }

        contentStack.Children.Add(fixedGrid);

        contentStack.Children.Add((new Label
        {
            Text = "Manual (days from now)",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true));

        var manualRow = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };

        _manualEntry = (new Editor
        {
            Text = _initialThreshold.ToString(),
            Keyboard = Keyboard.Numeric,
            Placeholder = "Threshold",
            HeightRequest = 55
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText);
        Grid.SetColumn(_manualEntry, 0);
        manualRow.Children.Add(_manualEntry);

        var saveManual = (new Button
        {
            Text = "Save",
            CornerRadius = 8,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        saveManual.Clicked += OnManualSaveClicked;
        Grid.SetColumn(saveManual, 1);
        manualRow.Children.Add(saveManual);

        contentStack.Children.Add(manualRow);

        var contentScroll = new ScrollView { Content = contentStack };
        Grid.SetRow(contentScroll, 2);
        stack.Children.Add(contentScroll);

        var bottomDivider = (new BoxView
        {
            HeightRequest = 1
        }).ThemeColor(BoxView.ColorProperty, ThemeKey.Separator);
        Grid.SetRow(bottomDivider, 3);
        stack.Children.Add(bottomDivider);

        var cancelButton = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8,
            HeightRequest = 46,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(22, 16, 22, 22)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        cancelButton.Clicked += (s, e) =>
        {
            System.Diagnostics.Debug.WriteLine("auto-award postpone cancel clicked");
            _ = CloseAsync(null);
        };
        Grid.SetRow(cancelButton, 4);
        stack.Children.Add(cancelButton);

        card.Content = stack;

        var root = new Grid();
        root.Children.Add(card);
        Content = root;
    }

    private Button BuildThresholdButton(int threshold)
    {
        var button = (new Button
        {
            Text = threshold.ToString(),
            CornerRadius = 8,
            HeightRequest = 44,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        button.Clicked += (s, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"auto-award postpone threshold clicked: {threshold}");
            _ = CloseAsync(threshold);
        };
        return button;
    }

    private async void OnManualSaveClicked(object? sender, EventArgs e)
    {
        if (_manualEntry == null ||
            !int.TryParse((_manualEntry.Text ?? "").Trim(), out int threshold) ||
            threshold < 1)
        {
            await DisplayAlert("Invalid", "Enter a whole number greater than 0.", "OK");
            return;
        }

        System.Diagnostics.Debug.WriteLine($"auto-award postpone manual save clicked: {threshold}");
        await CloseAsync(threshold);
    }

    private async Task CloseAsync(int? result)
    {
        if (_isClosing)
            return;

        _isClosing = true;
        System.Diagnostics.Debug.WriteLine($"auto-award postpone close requested: {result?.ToString() ?? "null"}");

        try
        {
            System.Diagnostics.Debug.WriteLine("auto-award postpone close before PopModalAsync");
            await Navigation.PopModalAsync(animated: false);
            System.Diagnostics.Debug.WriteLine("auto-award postpone close after PopModalAsync");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Failed to close auto-award postpone prompt: " + ex);
        }

        bool completed = _completion.TrySetResult(result);
        System.Diagnostics.Debug.WriteLine($"auto-award postpone close TrySetResult: {completed}");
    }

    protected override void OnDisappearing()
    {
        System.Diagnostics.Debug.WriteLine("auto-award postpone prompt disappearing");
        if (!_isClosing)
            _completion.TrySetResult(null);
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        System.Diagnostics.Debug.WriteLine("auto-award postpone back button pressed");
        _ = CloseAsync(null);
        return true;
    }
}
