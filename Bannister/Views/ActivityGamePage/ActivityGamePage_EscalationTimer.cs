using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

/// <summary>
/// Partial class containing Meaningful Escalation Timer UI and logic
/// </summary>
public partial class ActivityGamePage
{
    // UI Controls for escalation timer
    private Frame? _escalationTimerFrame;
    private ProgressBar? _escalationProgressBar;
    private Label? _escalationDaysLabel;
    private Button? _escalationResetButton;
    private Button? _escalationToggleButton;
    
    // Level caps panel
    private Frame? _levelCapsFrame;
    private VerticalStackLayout? _levelCapsStack;
    private Button? _setupEscalationButton;
    private bool _showingEscalationSetup;
    private sealed record EscalationSetupState(DateOnly Day, int EffectiveLevel, string CapStates);
    private EscalationSetupState? _lastCheckedEscalationState;

    private async Task<EscalationSetupState?> CaptureEscalationSetupStateAsync()
    {
        if (_game == null || _isGroupingMode || _db.IsReadOnly) return null;
        var decision = await EscalationCapDecisionCache.GetAsync(_auth.CurrentUsername,
            _game, _exp, _escalationCaps);
        return new(decision.Day, decision.EffectiveLevel, decision.StateKey);
    }

    private async Task CheckEscalationSetupAfterAwardAsync(EscalationSetupState? before)
    {
        if (_game == null || _isGroupingMode || _db.IsReadOnly) return;
        EscalationCapDecisionCache.Invalidate(_auth.CurrentUsername, _game.GameId);
        bool alreadyBusy = _busyOverlay?.IsVisible == true;
        SetBulkBusy(true, "Checking level caps…");
        try
        {
            var after = await CaptureEscalationSetupStateAsync();
            if (before != null && after != null && before != after)
                await ShowNextEscalationSetupAsync(promptOnlyWhenMissing: true, automaticPrompt: true);
            _lastCheckedEscalationState = await CaptureEscalationSetupStateAsync();
        }
        finally
        {
            SetBulkBusy(alreadyBusy, alreadyBusy ? "Checking level caps…" : "");
        }
    }

    private async Task CheckEscalationSetupOnReturnAsync()
    {
        if (_game == null || _isGroupingMode || _db.IsReadOnly) return;
        if (EscalationCapDecisionCache.TryGet(_auth.CurrentUsername, _game.GameId,
                out var ready) && _lastCheckedEscalationState ==
                new EscalationSetupState(ready!.Day, ready.EffectiveLevel, ready.StateKey))
            return;
        var current = await CaptureEscalationSetupStateAsync();
        if (_lastCheckedEscalationState != null && current != null &&
            _lastCheckedEscalationState != current)
            await ShowNextEscalationSetupAsync(promptOnlyWhenMissing: true, automaticPrompt: true,
                refreshAfterDialog: false);
        _lastCheckedEscalationState = await CaptureEscalationSetupStateAsync();
    }

    private void AddLevelCapsButton(VerticalStackLayout stack)
    {
        btnLevelCaps = (new Button
        {
            Text = "Level Caps",
            CornerRadius = 8,
            FontSize = 13
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnLevelCaps.Clicked += OnLevelCapsClicked;
        stack.Children.Add(btnLevelCaps);
    }

    private async void OnLevelCapsClicked(object? sender, EventArgs e)
    {
        if (_game == null || _isGroupingMode)
            return;

        await Navigation.PushAsync(new LevelCapsPage(
            _auth, _games, _activities, _exp, _db, _privacyMode, _escalationCaps, _game.GameId));
    }

    /// <summary>
    /// Build the Level Caps panel showing activities that cap progression
    /// </summary>
    private Frame BuildLevelCapsPanel()
    {
        _levelCapsFrame = (new Frame
        {
            Padding = 12,
            CornerRadius = 12,
            HasShadow = true,
            Margin = new Thickness(0, 0, 0, 12),
            IsVisible = false // Hidden by default, shown when there are level caps
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.WarningText);

        var stack = new VerticalStackLayout { Spacing = 8 };

        // Title and management link
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        var titleLabel = (new Label
        {
            Text = "🔒 Level Caps",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText1, classifyPageText: true);
        header.Add(titleLabel, 0, 0);

        var manageButton = (new Button
        {
            Text = "Manage",
            FontSize = 11,
            HeightRequest = 32,
            CornerRadius = 6,
            Padding = new Thickness(10, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        manageButton.Clicked += async (_, _) =>
        {
            if (_game == null) return;
            await Navigation.PushAsync(new LevelCapsPage(_auth, _games, _activities, _exp, _db, _privacyMode, _escalationCaps, _game.GameId));
        };
        header.Add(manageButton, 1, 0);
        stack.Children.Add(header);

        // Container for level cap items
        _levelCapsStack = new VerticalStackLayout { Spacing = 6 };
        stack.Children.Add(_levelCapsStack);

        _setupEscalationButton = (new Button
        {
            IsVisible = false,
            CornerRadius = 8,
            FontSize = 12
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _setupEscalationButton.Clicked += async (_, _) => await ShowNextEscalationSetupAsync();
        stack.Children.Add(_setupEscalationButton);

        _levelCapsFrame.Content = stack;
        return _levelCapsFrame;
    }

    /// <summary>
    /// Refresh the level caps panel with current data
    /// </summary>
    private async Task RefreshLevelCapsPanelAsync()
    {
        if (_game == null || _levelCapsStack == null || _levelCapsFrame == null) return;

        if (btnLevelCaps != null)
        {
            btnLevelCaps.IsVisible = !_isGroupingMode;
            btnLevelCaps.Text = "Level Caps";
        }
        if (_isGroupingMode)
        {
            _levelCapsFrame.IsVisible = false;
            return;
        }

        try
        {
            _game = await _games.GetGameAsync(_auth.CurrentUsername, _game.GameId);
            if (_game == null) return;
            // Get current level first
            int totalExp = await _exp.GetTotalExpAsync(_auth.CurrentUsername, _game.GameId);
            int currentLevel = ExpEngine.GetLevelFromTotalExp(totalExp);
            
            var levelCaps = await _exp.GetAllLevelCapsAsync(_auth.CurrentUsername, _game.GameId, currentLevel);
            var escalationCaps = await _escalationCaps.GetProgressAsync(
                _auth.CurrentUsername, _game.GameId, currentLevel, _game.UseEscalationCaps);
            var tierNames = (await MeaningService.GetTiersAsync(_auth.CurrentUsername, _game.GameId))
                .ToDictionary(tier => tier.StartLevel, tier => tier.Title);
            var capTimings = (await _exp.GetLevelCapStatusesAsync(_auth.CurrentUsername, _game.GameId))
                .ToDictionary(status => status.CapKey);
            int blockingCount = levelCaps.Count(cap => cap.isBlocking);
            blockingCount += escalationCaps.Count(cap => cap.Evaluation.IsBlocking);
            var capLoss = await _exp.GetCapLossTotalsAsync(_auth.CurrentUsername, _game.GameId);
            if (btnLevelCaps != null)
            {
                string capTitle = blockingCount > 0
                    ? $"Level Caps ({blockingCount} blocking)"
                    : "Level Caps";
                btnLevelCaps.Text = capLoss.TotalLost > 0
                    ? $"{capTitle}\n{capLoss.Summary}" : capTitle;
            }
            
            _levelCapsStack.Children.Clear();
            if (capLoss.TotalLost > 0)
            {
                var monsterRow = new Grid { ColumnDefinitions = { new(GridLength.Auto),
                    new(GridLength.Star) }, ColumnSpacing = 8 };
                var monsterService = Application.Current?.Handler?.MauiContext?.Services
                    .GetService<CapMonsterService>();
                var source = monsterService == null ? CapMonsterService.BlackFallback() :
                    await monsterService.GetImageAsync(_game.GameId,
                        CapMonsterService.Progress(capLoss).Level);
                monsterRow.Add(new Image { Source = source, WidthRequest = 56,
                    HeightRequest = 56, Aspect = Aspect.AspectFit }, 0, 0);
                var monsterText = new VerticalStackLayout { Spacing = 2 };
                monsterText.Children.Add((new Label { Text = capLoss.Summary,
                    FontSize = 13, FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.WordWrap })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText1));
                monsterText.Children.Add((new Label { Text = capLoss.Breakdown,
                    FontSize = 11, LineBreakMode = LineBreakMode.WordWrap })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
                monsterRow.Add(monsterText, 1, 0);
                _levelCapsStack.Children.Add(monsterRow);
            }
            int waitingFromCap = await CappedPossibleFlow.ReleasedCountAsync(this,
                _auth.CurrentUsername, _game.GameId);
            if (waitingFromCap > 0)
            {
                var waitingButton = (new Button
                {
                    Text = $"{waitingFromCap} activities waiting from cap",
                    FontSize = 12
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
                  .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
                waitingButton.Clicked += async (_, _) =>
                {
                    await CappedPossibleFlow.OfferReleaseAsync(this, _auth.CurrentUsername, _game.GameId);
                    await RefreshActivitiesAsync();
                    await RefreshLevelCapsPanelAsync();
                };
                _levelCapsStack.Children.Add(waitingButton);
            }

            var notSetUp = escalationCaps.FirstOrDefault(cap =>
                cap.Cap.RequirementType == LevelCapRequirementType.NotSetUp && !cap.Cap.LiftedAt.HasValue);
            var staleCap = escalationCaps.FirstOrDefault(cap => cap.IsStale);
            if (_setupEscalationButton != null)
            {
                _setupEscalationButton.IsVisible = _game.UseEscalationCaps &&
                    (notSetUp != null || staleCap != null) && !_db.IsReadOnly;
                if (staleCap != null)
                    _setupEscalationButton.Text = $"Review stale Lv {staleCap.Cap.Level} unlock";
                else if (notSetUp != null)
                    _setupEscalationButton.Text = $"Set up Lv {notSetUp.Cap.Level} unlock";
            }

            if (levelCaps.Count == 0 && escalationCaps.Count == 0 && waitingFromCap == 0 &&
                capLoss.TotalLost == 0)
            {
                _levelCapsFrame.IsVisible = false;
                return;
            }

            _levelCapsFrame.IsVisible = true;

            foreach (var (activity, isBlocking) in levelCaps)
            {
                int daysNeeded = activity.LevelCapStreakRequired;
                int currentStreak = activity.DisplayDayStreak;
                bool isHolding = activity.IsActive && currentStreak < daysNeeded && !isBlocking;
                
                var itemFrame = (new Frame
                {
                    Padding = 8,
                    CornerRadius = 8,
                    HasShadow = false,
                    BorderColor = Colors.Transparent
                }).ThemeColor(VisualElement.BackgroundColorProperty, isBlocking ? ThemeKey.ErrorBackground :
                    isHolding ? ThemeKey.WarningBackground : ThemeKey.SuccessBackground);

                var itemGrid = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = GridLength.Auto }
                    },
                    ColumnSpacing = 8
                };

                // Activity info
                var infoStack = new VerticalStackLayout { Spacing = 2 };
                
                infoStack.Children.Add(ActivityNameView.Create(this, activity));

                var detailLabel = (new Label
                {
                    Text = $"Cap at Lv{activity.LevelCapAt} • Need {activity.LevelCapStreakRequired}d streak",
                    FontSize = 10
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
                infoStack.Children.Add(detailLabel);

                Grid.SetColumn(infoStack, 0);
                itemGrid.Children.Add(infoStack);

                if (isBlocking || isHolding)
                {
                    var blockingStack = new VerticalStackLayout
                    {
                        HorizontalOptions = LayoutOptions.End,
                        Spacing = 2
                    };
                    
                    var duration = capTimings.GetValueOrDefault(activity.CapKey)?.DurationText;
                    var cappedLabel = (new Label
                    {
                        Text = ExpService.CapStatusText(activity.LevelCapAt, totalExp),
                        FontSize = 12,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalOptions = LayoutOptions.End,
                        LineBreakMode = LineBreakMode.WordWrap
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1, classifyPageText: true);
                    blockingStack.Children.Add(cappedLabel);
                    if (isBlocking && duration != null)
                        blockingStack.Children.Add((new Label { Text = duration, FontSize = 10,
                            HorizontalOptions = LayoutOptions.End }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                    
                    // Progress toward unlock
                    var progressLabel = (new Label
                    {
                        Text = $"{currentStreak}d / {daysNeeded}d streak",
                        FontSize = 10,
                        HorizontalOptions = LayoutOptions.End
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
                    blockingStack.Children.Add(progressLabel);

                    // Status label
                    var statusLabel = (new Label
                    {
                        Text = isBlocking ? "BLOCKED" : "HOLDING",
                        FontSize = 9,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalOptions = LayoutOptions.End
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText3, classifyPageText: true);
                    blockingStack.Children.Add(statusLabel);
                    
                    Grid.SetColumn(blockingStack, 1);
                    itemGrid.Children.Add(blockingStack);
                }
                else
                {
                    // UNLOCKED: Normal display
                    var unlockedStack = new VerticalStackLayout 
                    { 
                        HorizontalOptions = LayoutOptions.End,
                        VerticalOptions = LayoutOptions.Center
                    };
                    
                    var streakLabel = (new Label
                    {
                        Text = $"🔥 {activity.DisplayDayStreak}d",
                        FontSize = 11,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalOptions = LayoutOptions.End
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessButtonBackground, ThemeKey.PageText3, classifyPageText: true);
                    unlockedStack.Children.Add(streakLabel);

                    var statusLabel = (new Label
                    {
                        Text = "✅ UNLOCKED",
                        FontSize = 9,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalOptions = LayoutOptions.End
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText3, classifyPageText: true);
                    unlockedStack.Children.Add(statusLabel);
                    
                    Grid.SetColumn(unlockedStack, 1);
                    itemGrid.Children.Add(unlockedStack);
                }

                itemFrame.Content = itemGrid;
                _levelCapsStack.Children.Add(itemFrame);
            }

            foreach (var cap in escalationCaps)
            {
                var capFrame = (new Frame
                {
                    Padding = 8,
                    CornerRadius = 8,
                    HasShadow = false,
                    BorderColor = Colors.Transparent
                }).ThemeColor(VisualElement.BackgroundColorProperty,
                    cap.Evaluation.IsBlocking ? ThemeKey.ErrorBackground :
                    cap.IsStale || cap.Evaluation.State == LevelCapState.WillBlock
                        ? ThemeKey.WarningBackground : ThemeKey.SuccessBackground);
                var capStack = new VerticalStackLayout { Spacing = 2 };
                if (cap.TargetActivity?.IsImageOnly == true)
                    capStack.Children.Add(ActivityNameView.Create(this, cap.TargetActivity));
                else
                    capStack.Children.Add((new Label
                    {
                        Text = EscalationCapService.PlainRequirementText(cap.Cap, cap.TargetActivity),
                        FontSize = 16,
                        FontAttributes = FontAttributes.Bold,
                        LineBreakMode = LineBreakMode.WordWrap
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
                capStack.Children.Add((new Label
                {
                    Text = cap.Cap.RequirementType == LevelCapRequirementType.Streak
                        ? $"{cap.CurrentAmount} / {cap.Cap.RequiredAmount} days"
                        : cap.ProgressText,
                    FontSize = 13,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
                capStack.Children.Add((new Label
                {
                    Text = $"Lv {cap.Cap.Level} unlock" +
                        (tierNames.TryGetValue(LevelMeaningService.TierStart(cap.Cap.Level), out string? tierTitle)
                            && !string.IsNullOrWhiteSpace(tierTitle) ? $" · becoming {tierTitle}" : "") +
                        $" · {EscalationStatusText(cap.Evaluation, cap.Cap.Level, totalExp)}" +
                        (cap.RenewalText.Length == 0 ? "" : $" · {cap.RenewalText}"),
                    FontSize = 11,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                if (cap.Evaluation.IsBlocking)
                    capStack.Children.Add((new Label
                    {
                        Text = capTimings.GetValueOrDefault(cap.Cap.CapKey)?.DurationText ?? "Blocked",
                        FontSize = 14,
                        FontAttributes = FontAttributes.Bold
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText));
                capFrame.Content = capStack;
                _levelCapsStack.Children.Add(capFrame);
            }
            if (waitingFromCap > 0 && !_db.IsReadOnly)
            {
                await CappedPossibleFlow.OfferReleaseAsync(this, _auth.CurrentUsername,
                    _game.GameId, automatic: true);
                if (await CappedPossibleFlow.ReleasedCountAsync(this, _auth.CurrentUsername,
                    _game.GameId) != waitingFromCap)
                {
                    await RefreshActivitiesAsync();
                    await RefreshLevelCapsPanelAsync();
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error refreshing level caps panel: {ex.Message}");
            if (_db.IsReadOnly && ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase))
                await DisplayAlert("Fresh sync required", ex.Message, "OK");
        }
    }

    private static string EscalationStatusText(LevelCapEvaluation evaluation, int level, int totalExp) => evaluation.State switch
    {
        LevelCapState.Blocking or LevelCapState.WillBlock => ExpService.CapStatusText(level, totalExp),
        LevelCapState.Satisfied => "Lifted",
        _ => "Not enforced"
    };

    private async Task ShowNextEscalationSetupAsync(bool promptOnlyWhenMissing = false,
        bool automaticPrompt = false, bool refreshAfterDialog = true)
    {
        if (_game == null || !_game.UseEscalationCaps || _db.IsReadOnly || _showingEscalationSetup)
            return;
        _showingEscalationSetup = true;
        try
        {
            var decision = await EscalationCapDecisionCache.GetAsync(_auth.CurrentUsername,
                _game, _exp, _escalationCaps);
            if (!decision.Enabled)
            {
                _game.UseEscalationCaps = false;
                return;
            }
            if (decision.EffectiveLevel >= 100) return;
            if (decision.Stale != null && (!automaticPrompt || !decision.SuppressedToday))
            {
                await EscalationCapRenewalPopup.ShowAsync(this, _escalationCaps, _activities,
                    decision.Stale);
                EscalationCapDecisionCache.Invalidate(_auth.CurrentUsername, _game.GameId);
                if (refreshAfterDialog)
                {
                    await RefreshLevelCapsPanelAsync();
                    await RefreshActivitiesAsync();
                }
                return;
            }
            if (automaticPrompt && (decision.SuppressedToday || decision.DeferredThisSession))
                return;
            var cap = decision.NextCap;
            if (cap == null)
                cap = await _escalationCaps.EnsurePlaceholderAsync(_auth.CurrentUsername,
                    _game.GameId, decision.NextMilestone);
            else if (promptOnlyWhenMissing && cap.RequirementType != LevelCapRequirementType.NotSetUp)
                return;

            if (cap.RequirementType == LevelCapRequirementType.NotSetUp)
            {
                await EscalationCapSetupPopup.ShowAsync(this, _escalationCaps, _activities, cap);
                EscalationCapDecisionCache.Invalidate(_auth.CurrentUsername, _game.GameId);
                _game.UseEscalationCaps = (await _games.GetGameAsync(_auth.CurrentUsername,
                    _game.GameId))?.UseEscalationCaps ?? _game.UseEscalationCaps;
            }
            if (refreshAfterDialog)
            {
                await RefreshLevelCapsPanelAsync();
                await RefreshActivitiesAsync();
            }
        }
        finally
        {
            _showingEscalationSetup = false;
        }
    }

    private async Task ShowEscalationCapsOptionAsync()
    {
        if (_game == null) return;
        string? cappedDefault = await new AppSettingsService(_db).GetAsync(
            _auth.CurrentUsername, AppSettingsService.MoveNewActivitiesToPossibleWhileCappedKey);
        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add((new Label
        {
            Text = "Use escalation caps for this game",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var toggle = new Switch
        {
            IsToggled = _game.UseEscalationCaps,
            IsEnabled = !_db.IsReadOnly
        };
        body.Children.Add(toggle);
        body.Children.Add((new Label
        {
            Text = "Move new activities to Possible while capped",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var cappedPossibleToggle = new Switch
        {
            IsToggled = _game.MoveNewActivitiesToPossibleWhileCapped ?? cappedDefault != "0",
            IsEnabled = !_db.IsReadOnly
        };
        body.Children.Add(cappedPossibleToggle);
        body.Children.Add((new Label
        {
            Text = "New private activities are image-only",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var imageOnlyToggle = new Switch
        {
            IsToggled = _game.NewPrivateActivitiesImageOnly ?? ActivityService.PrivateImageOnlyDefault,
            IsEnabled = !_db.IsReadOnly
        };
        body.Children.Add(imageOnlyToggle);
        var monsterService = Application.Current?.Handler?.MauiContext?.Services
            .GetService<CapMonsterService>();
        if (monsterService != null)
        {
            var monsterStatus = (new Label { Text = "Cap monster: " +
                (monsterService.GetOverride(_game.GameId) is { Length: > 0 } overrideId
                    ? monsterService.GetSet(overrideId)?.Name ?? "Default"
                    : "Use global monster"), FontSize = 12 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
            body.Children.Add(monsterStatus);
            var changeMonster = (new Button { Text = "Change monster", IsEnabled = !_db.IsReadOnly })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            changeMonster.Clicked += async (_, _) =>
            {
                if (await CapMonsterPicker.ShowAsync(this, monsterService, _game.GameId, _db.IsReadOnly))
                    monsterStatus.Text = "Cap monster: " +
                        (monsterService.GetOverride(_game.GameId) is { Length: > 0 } id
                            ? monsterService.GetSet(id)?.Name ?? "Default"
                            : "Use global monster");
            };
            body.Children.Add(changeMonster);
        }
        var save = (new Button { Text = "Save", CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancel = (new Button { Text = "Cancel", CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => popup?.Close();
        save.Clicked += async (_, _) =>
        {
            if (_db.IsReadOnly) return;
            _game.UseEscalationCaps = toggle.IsToggled;
            _game.MoveNewActivitiesToPossibleWhileCapped = cappedPossibleToggle.IsToggled;
            _game.NewPrivateActivitiesImageOnly = imageOnlyToggle.IsToggled;
            await _games.UpdateGameAsync(_game);
            popup?.Close();
            if (_game.UseEscalationCaps)
                await ShowNextEscalationSetupAsync(promptOnlyWhenMissing: true);
            await RefreshLevelCapsPanelAsync();
        };
        popup = ViewportPopup.Show(this, body, footer,
            (new Label { Text = "Game settings", FontSize = 19, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 520, 420);
    }

    /// <summary>
    /// Build the vertical escalation timer panel for the right side (compact version)
    /// </summary>
    private Frame BuildEscalationTimerPanel()
    {
        System.Diagnostics.Debug.WriteLine(">>> BuildEscalationTimerPanel() called");
        
        _escalationTimerFrame = (new Frame
        {
            Padding = 10,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent,
            Margin = new Thickness(0, 0, 0, 12)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var stack = new VerticalStackLayout { Spacing = 6 };

        // Title and buttons in a row
        var headerGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 4
        };

        var titleLabel = (new Label
        {
            Text = "Meaningful Escalation",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText3, classifyPageText: true);
        Grid.SetColumn(titleLabel, 0);
        headerGrid.Children.Add(titleLabel);

        // Reset button (small)
        _escalationResetButton = (new Button
        {
            Text = "✓",
            CornerRadius = 4,
            FontSize = 10,
            Padding = new Thickness(6, 2),
            WidthRequest = 28,
            HeightRequest = 24
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _escalationResetButton.Clicked += OnEscalationResetClicked;
        _escalationResetButton.IsEnabled = !_db.IsReadOnly;
        Grid.SetColumn(_escalationResetButton, 1);
        headerGrid.Children.Add(_escalationResetButton);

        // Toggle button (small)
        _escalationToggleButton = (new Button
        {
            Text = "⏸",
            CornerRadius = 4,
            FontSize = 10,
            Padding = new Thickness(6, 2),
            WidthRequest = 28,
            HeightRequest = 24
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _escalationToggleButton.Clicked += OnEscalationToggleClicked;
        Grid.SetColumn(_escalationToggleButton, 2);
        headerGrid.Children.Add(_escalationToggleButton);

        var setDurationBtn = (new Button
        {
            Text = "⏱",
            CornerRadius = 6,
            HeightRequest = 30,
            WidthRequest = 30,
            Padding = 0,
            FontSize = 14
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        ToolTipProperties.SetText(setDurationBtn, "Set custom duration");
        setDurationBtn.Clicked += OnSetEscalationDurationClicked;
        Grid.SetColumn(setDurationBtn, 3);
        headerGrid.Children.Add(setDurationBtn);

        stack.Children.Add(headerGrid);

        // Days remaining label
        _escalationDaysLabel = (new Label
        {
            Text = "30 days",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessButtonBackground, ThemeKey.PageText1, classifyPageText: true);
        stack.Children.Add(_escalationDaysLabel);

        // Vertical progress bar container (REDUCED HEIGHT)
        var progressContainer = (new Frame
        {
            Padding = 0,
            CornerRadius = 6,
            HasShadow = false,
            HeightRequest = 120, // Reduced from 300
            WidthRequest = 30,   // Reduced from 40
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 4, 0, 4)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator);

        // Vertical progress bar (rotated horizontal bar)
        _escalationProgressBar = new ProgressBar
        {
            Progress = 1.0,
            BackgroundColor = Colors.Transparent,
            Rotation = -90,
            WidthRequest = 120, // Match container height
            HeightRequest = 30, // Match container width
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };
        _escalationProgressBar.ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.SuccessButtonBackground);

        progressContainer.Content = _escalationProgressBar;
        stack.Children.Add(progressContainer);

        // Info label (smaller)
        var infoLabel = (new Label
        {
            Text = "Days to escalate",
            FontSize = 9,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        stack.Children.Add(infoLabel);

        var historyButton = (new Button { Text = "Escalations", FontSize = 12,
            Padding = new Thickness(4, 2) })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        historyButton.Clicked += OnEscalationsClicked;
        stack.Children.Add(historyButton);

        _escalationTimerFrame.Content = stack;
        return _escalationTimerFrame;
    }

    /// <summary>
    /// Build a compact horizontal version of the escalation timer for mobile
    /// </summary>
    private Frame BuildEscalationTimerPanelMobile()
    {
        _escalationTimerFrame = (new Frame
        {
            Padding = 12,
            CornerRadius = 12,
            HasShadow = true,
            BorderColor = Colors.Transparent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 12,
            RowSpacing = 8,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto }
            }
        };

        // Days remaining label (left)
        _escalationDaysLabel = (new Label
        {
            Text = "30 days",
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessButtonBackground, ThemeKey.PageText1, classifyPageText: true);
        Grid.SetColumn(_escalationDaysLabel, 0);
        Grid.SetRowSpan(_escalationDaysLabel, 2);
        grid.Children.Add(_escalationDaysLabel);

        // Progress info (middle)
        var middleStack = new VerticalStackLayout { Spacing = 4 };

        var titleLabel = (new Label
        {
            Text = "Meaningful Escalation",
            FontSize = 12,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText3, classifyPageText: true);
        middleStack.Children.Add(titleLabel);

        // Horizontal progress bar for mobile
        _escalationProgressBar = (new ProgressBar
        {
            Progress = 1.0,
            HeightRequest = 16
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.SuccessButtonBackground);
        middleStack.Children.Add(_escalationProgressBar);

        var infoLabel = (new Label
        {
            Text = "Days until you must meaningfully escalate",
            FontSize = 9
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true);
        middleStack.Children.Add(infoLabel);

        Grid.SetColumn(middleStack, 1);
        Grid.SetRowSpan(middleStack, 2);
        grid.Children.Add(middleStack);

        // Reset button (right top)
        _escalationResetButton = (new Button
        {
            Text = "✓",
            CornerRadius = 20,
            FontSize = 16,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _escalationResetButton.Clicked += OnEscalationResetClicked;
        _escalationResetButton.IsEnabled = !_db.IsReadOnly;
        Grid.SetColumn(_escalationResetButton, 2);
        Grid.SetRow(_escalationResetButton, 0);
        grid.Children.Add(_escalationResetButton);

        // Toggle button (right bottom)
        _escalationToggleButton = (new Button
        {
            Text = "⏸",
            CornerRadius = 20,
            FontSize = 16,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _escalationToggleButton.Clicked += OnEscalationToggleClicked;
        Grid.SetColumn(_escalationToggleButton, 2);
        Grid.SetRow(_escalationToggleButton, 1);
        grid.Children.Add(_escalationToggleButton);

        var setDurationBtn = (new Button
        {
            Text = "⏱",
            CornerRadius = 6,
            HeightRequest = 30,
            WidthRequest = 30,
            Padding = 0,
            FontSize = 14
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        ToolTipProperties.SetText(setDurationBtn, "Set custom duration");
        setDurationBtn.Clicked += OnSetEscalationDurationClicked;
        Grid.SetColumn(setDurationBtn, 2);
        Grid.SetRow(setDurationBtn, 2);
        grid.Children.Add(setDurationBtn);

        _escalationTimerFrame.Content = grid;
        return _escalationTimerFrame;
    }

    /// <summary>
    /// Update the escalation timer display based on game state
    /// </summary>
    private async Task UpdateEscalationTimerAsync()
    {
        if (_game == null || _escalationDaysLabel == null || _escalationProgressBar == null)
            return;

        // Reload game to get fresh state
        _game = await _games.GetGameAsync(_auth.CurrentUsername, _game.GameId);
        if (_game == null) return;

        System.Diagnostics.Debug.WriteLine($">>> UpdateEscalationTimerAsync() called");
        System.Diagnostics.Debug.WriteLine($">>> IsEscalationTimerDisabled: {_game.IsEscalationTimerDisabled}");

        int daysRemaining = _game.DaysRemaining;
        double progress = _game.EscalationProgress;
        bool isDisabled = _game.IsEscalationTimerDisabled;

        System.Diagnostics.Debug.WriteLine($">>> DaysRemaining: {daysRemaining}");
        System.Diagnostics.Debug.WriteLine($">>> Progress: {progress}");

        // Update toggle button text
        if (_escalationToggleButton != null)
        {
            _escalationToggleButton.Text = isDisabled ? "▶" : "⏸";
            _escalationToggleButton.ThemeColor(VisualElement.BackgroundColorProperty, isDisabled ? ThemeKey.SuccessButtonBackground : ThemeKey.WarningButtonBackground);
        }

        // Update labels
        if (isDisabled)
        {
            _escalationDaysLabel.Text = "PAUSED";
            _escalationProgressBar.Progress = 1.0;
            _escalationDaysLabel.ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText1, classifyPageText: true);
            _escalationProgressBar.ThemeColor(ProgressBar.ProgressColorProperty, ThemeKey.CardText3);
        }
        else
        {
            _escalationDaysLabel.Text = daysRemaining == 1 ? "1 day" : $"{daysRemaining} days";
            _escalationProgressBar.Progress = progress;

            // Change colors based on days remaining
            ThemeKey textColor;
            ThemeKey barColor;

            int halfDuration = _game?.EscalationDurationDays / 2 ?? 15;
            int quarterDuration = _game?.EscalationDurationDays / 4 ?? 7;
            if (daysRemaining > halfDuration)
            {
                textColor = ThemeKey.SuccessButtonBackground;
                barColor = ThemeKey.SuccessButtonBackground;
            }
            else if (daysRemaining > quarterDuration)
            {
                textColor = ThemeKey.WarningText;
                barColor = ThemeKey.WarningText;
            }
            else if (daysRemaining > 0) // Red: 1-7 days
            {
                textColor = ThemeKey.ErrorButtonBackground;
                barColor = ThemeKey.ErrorButtonBackground;
            }
            else // Black/Dark: 0 days (expired)
            {
                textColor = ThemeKey.CardText1;
                barColor = ThemeKey.CardText1;
            }

            _escalationDaysLabel.ThemeColor(Label.TextColorProperty, textColor, ThemeKey.PageText1, classifyPageText: true);
            _escalationProgressBar.ThemeColor(ProgressBar.ProgressColorProperty, barColor);
        }
        
        // Also refresh level caps panel
        await RefreshLevelCapsPanelAsync();
        
        System.Diagnostics.Debug.WriteLine($">>> UpdateEscalationTimerAsync() complete - showing {_escalationDaysLabel.Text}");
    }

    /// <summary>
    /// Check if escalation timer has expired and show accountability dialog
    /// </summary>
    private async Task CheckEscalationExpirationAsync()
    {
        if (_game == null) return;

        // Don't check if timer is disabled
        if (_game.IsEscalationTimerDisabled)
            return;

        // Don't check if timer hasn't been started yet
        if (!_game.LastMeaningfulEscalation.HasValue)
            return;

        bool hasExpired = await _games.HasEscalationExpiredAsync(_auth.CurrentUsername, _game.GameId);

        if (hasExpired)
        {
            // Check if we've already shown this dialog today
            string shownKey = $"EscalationExpired_Shown_{_auth.CurrentUsername}_{_game.GameId}";
            string lastShown = await _dailyChecks.GetAsync(shownKey);
            string today = DateTime.UtcNow.ToString("yyyy-MM-dd");

            if (lastShown == today)
                return; // Already handled today

            await _dailyChecks.SetAsync(shownKey, today);

            // Show accountability dialog
            bool acceptedLoss = await DisplayAlert(
                "⏰ Meaningful Escalation Required",
                $"You haven't meaningfully escalated in {_game.EscalationDurationDays} days.\n\n" +
                $"A meaningful escalation means you've taken a significant step forward in your {_game.DisplayName} journey.\n\n" +
                $"Did you meaningfully escalate?",
                "You're right, I haven't", // Accept loss
                "I have!" // Claim escalation
            );

            if (acceptedLoss)
            {
                // User accepted they haven't escalated - lose 2 levels
                await ApplyEscalationPenaltyAsync();
            }
            else
            {
                // Record the escalation before advancing the timer.
                await LogEscalationAsync();
            }
        }
    }

    /// <summary>
    /// Apply the 2-level penalty for failing to escalate
    /// </summary>
    private async Task ApplyEscalationPenaltyAsync()
    {
        if (_game == null) return;

        int expLoss = await ExpAwarder.Current.ApplyEscalationPenaltyAsync(_auth.CurrentUsername, _game.GameId);

        // Reset the timer
        await _games.ResetMeaningfulEscalationAsync(_auth.CurrentUsername, _game.GameId);

        // Refresh display
        await RefreshExpAsync();
        await UpdateEscalationTimerAsync();

        // Show result
        await DisplayAlert(
            "Penalty Applied",
            $"Lost 2 levels ({expLoss:N0} EXP)\n\n" +
            $"The timer has been reset to {_game.EscalationDurationDays} days.\n\n" +
            $"Use this as motivation to meaningfully escalate soon!",
            "I understand"
        );
    }

    /// <summary>
    /// Handle manual reset button click
    /// </summary>
    private async Task<bool> LogEscalationAsync()
    {
        if (_game == null || _db.IsReadOnly) return false;
        var history = Application.Current?.Handler?.MauiContext?.Services.GetService<EscalationHistoryService>();
        if (history == null) return false;
        bool saved = await EscalationLogForm.ShowAsync(this, _auth, _games, _activities,
            _privacyMode, history, _db, _game.GameId, "game-timer");
        if (saved)
        {
            _game = await _games.GetGameAsync(_auth.CurrentUsername, _game.GameId) ?? _game;
            await UpdateEscalationTimerAsync();
        }
        return saved;
    }

    private async void OnEscalationResetClicked(object? sender, EventArgs e) =>
        await LogEscalationAsync();

    private async void OnEscalationsClicked(object? sender, EventArgs e)
    {
        var history = Application.Current?.Handler?.MauiContext?.Services.GetService<EscalationHistoryService>();
        if (history != null)
            await Navigation.PushAsync(new EscalationsPage(_auth, _games, _activities,
                _privacyMode, history, _db, _game?.GameId));
    }
    /// <summary>
    /// Handle toggle button click (enable/disable timer)
    /// </summary>
    private async void OnEscalationToggleClicked(object? sender, EventArgs e)
    {
        System.Diagnostics.Debug.WriteLine(">>> Toggle button clicked");
        if (_game == null) return;

        bool currentlyDisabled = _game.IsEscalationTimerDisabled;

        string title = currentlyDisabled ? "Enable Escalation Timer?" : "Disable Escalation Timer?";
        string message = currentlyDisabled ?
            "This will resume the countdown. The timer will continue from where it was paused." :
            "This will pause the timer. It won't count down or show expiration dialogs while disabled.";

        bool confirmed = await DisplayAlert(
            title,
            message,
            currentlyDisabled ? "Enable" : "Disable",
            "Cancel"
        );

        if (confirmed)
        {
            await _games.ToggleEscalationTimerAsync(_auth.CurrentUsername, _game.GameId);
            await UpdateEscalationTimerAsync();
        }
    }

    private async void OnSetEscalationDurationClicked(
        object? sender, EventArgs e)
    {
        if (_game == null) return;

        string? input = await DisplayPromptAsync(
            "Set Escalation Duration",
            $"Current duration: {_game.EscalationDurationDays} days.\n\n" +
            "Enter number of days (1–365):",
            "Set",
            "Cancel",
            initialValue: _game.EscalationDurationDays.ToString(),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(input)) return;

        if (!int.TryParse(input.Trim(), out int days) || days < 1 || days > 365)
        {
            await DisplayAlert("Invalid", "Enter a number between 1 and 365.", "OK");
            return;
        }

        await _games.SetEscalationDurationAsync(
            _auth.CurrentUsername, _game.GameId, days);

        // Reload game to reflect new duration
        _game = await _games.GetGameAsync(
            _auth.CurrentUsername, _game.GameId);

        await UpdateEscalationTimerAsync();

        await DisplayAlert("Duration Updated",
            $"Escalation timer set to {days} days.", "OK");
    }
}
