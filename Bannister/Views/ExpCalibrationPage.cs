using System.Globalization;
using Bannister.Models;
using Bannister.Services;
using Microsoft.Maui.Storage;

namespace Bannister.Views;

public sealed class ExpCalibrationPage : ModeThemedPage
{
    private readonly Game _game;
    private readonly LevelMeaningService _meanings;
    private readonly DatabaseService _db;
    private readonly ExpAwarder _awarder;
    private readonly ExpCalibrationService _calibration;
    private readonly ExpService _exp;
    private readonly Label _status;
    private readonly VerticalStackLayout _historyHost = new() { Spacing = 7 };
    private readonly Button _paste;
    private readonly Button _lockedActivities;
    private readonly Label _blindSummary;
    private readonly Picker _scope;
    private const string ScopePreference = "exp_calibration_scope";
    private bool MeaningfulOnly => _scope.IsVisible && _scope.SelectedIndex == 1;
    private bool RelevanceReward => _scope.IsVisible && _scope.SelectedIndex == 2;
    private List<ExpCalibrationIteration> _history = [];
    private Dictionary<int, Activity> _displayActivities = [];
    private DataGridView? _grid;
    private bool _loading;

    public ExpCalibrationPage(Game game, LevelMeaningService meanings, DatabaseService db,
        ExpAwarder awarder, ExpService exp, ExpCalibrationService calibration)
    {
        _game = game; _meanings = meanings; _db = db; _awarder = awarder; _exp = exp;
        _calibration = calibration;
        Title = $"Calibrate EXP · {game.DisplayName}";
        _status = Text("Loading…", ThemeKey.PageText2, 13);
        var heading = Text("EXP calibration", ThemeKey.PageText1, 24);
        heading.FontAttributes = FontAttributes.Bold;
        _blindSummary = Text("Blind assessment: loading…", ThemeKey.PageText1, 14);
        _scope = new Picker { Title = "Calibration scope", IsVisible = DeviceInfo.Platform == DevicePlatform.WinUI && !_db.IsReadOnly };
        _scope.Items.Add("Full calibration");
        _scope.Items.Add("Meaningful until level only");
        _scope.Items.Add("Relevance and reward");
        _scope.SelectedIndex = Math.Clamp(Preferences.Default.Get(ScopePreference, 0), 0, 2);
        _scope.SelectedIndexChanged += (_, _) => Preferences.Default.Set(ScopePreference, _scope.SelectedIndex);
        _scope.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        var export = Button("Copy calibration prompt", ThemeKey.InfoButtonBackground);
        var blind = Button("Assess my level (blind)", ThemeKey.InfoButtonBackground);
        blind.Clicked += async (_, _) => await Navigation.PushAsync(new BlindLevelAssessmentPage(
            _game, Resolve<BlindLevelAssessmentService>(), _exp, _db, Resolve<ActivityService>()));
        var audit = Button("EXP audit", ThemeKey.InfoButtonBackground);
        audit.Clicked += async (_, _) => await OpenAuditAsync();
        _paste = Button("Paste recommendations", ThemeKey.SuccessButtonBackground);
        _lockedActivities = Button("0 activities locked · View / change", ThemeKey.SecondaryButtonBackground);
        _lockedActivities.Clicked += (_, _) => ShowLockedActivities();
        export.Clicked += async (_, _) => await ExportAsync();
        _paste.Clicked += async (_, _) => await ImportAsync();
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { blind, audit, export, _paste } };
        var content = new VerticalStackLayout { Padding = 20, Spacing = 12,
            Children = { heading, _blindSummary, _status, _scope, _lockedActivities,
                actions, Text("Calibration history", ThemeKey.PageText1, 18), _historyHost } };
        Content = new ScrollView { Orientation = ScrollOrientation.Both, Content = content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var tiers = await _meanings.GetTiersAsync(_game.Username, _game.GameId);
            _displayActivities = (await Resolve<ActivityService>()
                .GetActivitiesIncludingInactiveAsync(_game.Username))
                .Where(activity => activity.Game == _game.GameId)
                .ToDictionary(activity => activity.Id);
            UpdateLockedCount();
            _history = await _calibration.GetHistoryAsync(_game.Username, _game.GameId);
            var assessments = await Resolve<BlindLevelAssessmentService>()
                .GetHistoryAsync(_game.Username, _game.GameId);
            int currentLevel = (await _exp.GetProgressAsync(_game.Username, _game.GameId)).level;
            _blindSummary.Text = assessments.Count == 0
                ? $"Blind assessment: No assessment yet · current Lv {currentLevel}"
                : $"Blind assessment: Lv {assessments[0].MinLevel}–{assessments[0].MaxLevel}, likely {assessments[0].LikelyLevel}, {assessments[0].Confidence} confidence · current Lv {currentLevel}";
            bool hasLadder = tiers.Count == 10;
            _paste.IsEnabled = hasLadder && !_db.IsReadOnly;
            _status.Text = hasLadder
                ? _db.IsReadOnly ? "View only on this secondary device. Copying the prompt and viewing history are available."
                    : "Review recommendations and a full EXP replay before applying anything."
                : "Define all ten level meaning tiers first. Tap Copy calibration prompt to open the ladder screen.";
            RenderHistory();
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _historyHost.Children.Clear();
        }
        finally { _loading = false; }
    }

    private void UpdateLockedCount()
    {
        int count = _displayActivities.Values.Count(activity => activity.IsCalibrationLocked);
        _lockedActivities.Text = $"{count} activit{(count == 1 ? "y" : "ies")} locked · View / change";
    }

    private void ShowLockedActivities()
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Text(_db.IsReadOnly
            ? "Lock state is view only on this device."
            : "Turn a lock on to leave an activity out of calibration.", ThemeKey.CardText2, 13));
        var status = Text("", ThemeKey.CardText2, 12);
        body.Children.Add(status);
        var activityService = Resolve<ActivityService>();
        foreach (var activity in _displayActivities.Values.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            var row = new Grid
            {
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
                ColumnSpacing = 8,
                MinimumHeightRequest = 56
            };
            row.Add(ActivityNameView.Create(this, activity), 0, 0);
            var toggle = new Switch { IsToggled = activity.IsCalibrationLocked,
                IsEnabled = !_db.IsReadOnly, VerticalOptions = LayoutOptions.Center };
            bool reverting = false;
            toggle.Toggled += async (_, args) =>
            {
                if (reverting || _db.IsReadOnly || activity.IsCalibrationLocked == args.Value) return;
                bool previous = activity.IsCalibrationLocked;
                activity.IsCalibrationLocked = args.Value;
                try
                {
                    await activityService.UpdateActivityAsync(activity);
                    status.Text = args.Value ? "Activity locked from calibration." : "Activity unlocked for calibration.";
                    UpdateLockedCount();
                }
                catch (Exception ex)
                {
                    activity.IsCalibrationLocked = previous;
                    reverting = true;
                    toggle.IsToggled = previous;
                    reverting = false;
                    status.Text = ex.Message;
                }
            };
            row.Add(toggle, 1, 0);
            body.Children.Add((new Border { Content = row, Padding = 6, StrokeThickness = 1 })
                .ThemeColor(Border.StrokeProperty, ThemeKey.Separator)
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground));
        }
        var close = Button("Close", ThemeKey.SecondaryButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => popup?.Close();
        popup = ViewportPopup.Show(this, body, close,
            Text("Activities locked from calibration", ThemeKey.CardText1, 19), 680, 760);
    }

    private async Task ExportAsync()
    {
        try
        {
            if ((await _meanings.GetTiersAsync(_game.Username, _game.GameId)).Count != 10)
            {
                await Navigation.PushAsync(new LevelMeaningPage(_game, _meanings, _exp, _db, true));
                return;
            }
            if (!await LlmExportVisibilityPrompt.ConfirmAsync(this, _game, _meanings,
                Resolve<ActivityService>(), Resolve<PrivacyModeService>(), _ => true)) return;
            var prompt = await _calibration.BuildPromptAsync(_game, MeaningfulOnly, RelevanceReward);
            if (await ClipboardFeedback.CopyAsync(this, prompt, "Calibration prompt copied to clipboard."))
                _status.Text = "Prompt copied. Paste it into your LLM, then click Paste recommendations.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task OpenAuditAsync(ExpCalibrationPreview? preview = null) =>
        await Navigation.PushAsync(new ExpAuditPage(_game, Resolve<ExpAuditService>(), _calibration,
            _db, changes => ImportAsync(changes), async () =>
            {
                _scope.SelectedIndex = 0;
                await ImportAsync();
            }, preview));

    private async Task ImportAsync(IReadOnlyList<ExpCalibrationChange>? initialRows = null)
    {
        if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        var activityRows = (await Resolve<ActivityService>().GetActivitiesIncludingInactiveAsync(_game.Username))
            .Where(item => item.Game == _game.GameId).ToDictionary(item => item.Id);
        var awardRows = await (await _db.GetConnectionAsync()).Table<ExpLog>()
            .Where(item => item.Username == _game.Username && item.Game == _game.GameId).ToListAsync();
        var awardCounts = awardRows.GroupBy(item => item.ActivityId)
            .ToDictionary(group => group.Key, group => group.Count());
        var penaltyIds = activityRows.Values.Where(item => ExpCalibrationService.IsPenalty(item, awardRows))
            .Select(item => item.Id).ToHashSet();
        var games = await Resolve<GameService>().GetGamesAsync(_game.Username);
        string assessment = initialRows == null ? "" : "EXP audit what-if";
        IReadOnlyList<string> levelWarnings = [];
        int ignoredLocked = 0;
        bool meaningfulOnly = initialRows == null && MeaningfulOnly;
        bool relevanceReward = initialRows == null && RelevanceReward;
        try
        {
            await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<ExpCalibrationChange>
            {
                BuildPrompt = _ => "", SkipPromptStep = true, CopiedMessage = "",
                InitialRows = initialRows,
                PasteTitle = "Paste EXP calibration",
                PasteInstructions = meaningfulOnly
                    ? $"Paste the GAME and LEVEL rows for {_game.DisplayName}."
                    : relevanceReward ? $"Paste the GAME and REWARD rows for {_game.DisplayName}."
                    : $"Paste the GAME, ASSESS and EXP rows for {_game.DisplayName}.",
                ValidateBeforeReviewAsync = answer => LlmImportHeader.ValidateAsync(answer, "GAME",
                    _game.GameId, _game.DisplayName, "Game mismatch", "Unverified game",
                    key => Task.FromResult(games.FirstOrDefault(item =>
                        string.Equals(item.GameId, key, StringComparison.OrdinalIgnoreCase))?.DisplayName),
                    (title, message) => DisplayAlert(title, message, "Continue", "Cancel")),
                Parse = answer => ParseForScope(answer),
                ShowReview = true, ReviewTitle = "Review EXP recommendations",
                ReviewIntroText = () => meaningfulOnly
                    ? "Only relevance changes; Derived rewards also change to level × 2. Explicit and legacy amounts keep their EXP unless you choose to switch mode. " +
                        $"{penaltyIds.Count} penalty activities excluded; their rewards stay unchanged. " +
                        $"{activityRows.Values.Count(activity => activity.RewardType == "Fixed" && activity.IsCustomExpOverride)} explicitly marked Custom in this game." +
                        (ignoredLocked > 0 ? $"\nIgnored {ignoredLocked} recommendation(s) for locked activities." : "") +
                        (levelWarnings.Count > 0 ? "\nSkipped rows:\n" + string.Join("\n", levelWarnings) : "")
                    : relevanceReward ? "Relevance and EXP per completion change separately. Stop level, multiplier and percent stay unchanged." +
                        (levelWarnings.Count > 0 ? "\nSkipped rows:\n" + string.Join("\n", levelWarnings) : "")
                    : assessment + (ignoredLocked > 0 ? $"\nIgnored {ignoredLocked} recommendation(s) for locked activities." : ""),
                ReviewBulkActions = meaningfulOnly
                    ? [new LlmTableReviewBulkAction<ExpCalibrationChange>("Switch all custom overrides to level-first", (rows, checkedRows) =>
                        {
                            for (int index = 0; index < rows.Count; index++)
                            {
                                if (!activityRows[rows[index].ActivityId].IsCustomExpOverride) continue;
                                rows[index].SwitchCustomToLevelFirst = true;
                                checkedRows[index] = true;
                            }
                        }),
                       new LlmTableReviewBulkAction<ExpCalibrationChange>("Keep all custom overrides", (rows, _) =>
                        {
                            foreach (var row in rows.Where(item => activityRows[item.ActivityId].IsCustomExpOverride))
                            {
                                row.SwitchCustomToLevelFirst = false;
                                row.ClearStalePercent = false;
                            }
                        }),
                       new LlmTableReviewBulkAction<ExpCalibrationChange>("Also clear all stale Fixed percents", (rows, _) =>
                        {
                            foreach (var row in rows.Where(item => activityRows[item.ActivityId].RewardType == "Fixed" &&
                                activityRows[item.ActivityId].PercentOfLevel != 0 &&
                                (!activityRows[item.ActivityId].IsCustomExpOverride || item.SwitchCustomToLevelFirst)))
                                row.ClearStalePercent = true;
                        }),
                       new LlmTableReviewBulkAction<ExpCalibrationChange>("Keep all stored percents", (rows, _) =>
                        {
                            foreach (var row in rows) row.ClearStalePercent = false;
                        })]
                    : relevanceReward ? []
                    : [new LlmTableReviewBulkAction<ExpCalibrationChange>("Set all Fixed percents to 0", (rows, checkedRows) =>
                        {
                            for (int index = 0; index < rows.Count; index++)
                            {
                                if (rows[index].RewardType != "Fixed" || rows[index].PercentOfLevel == 0) continue;
                                rows[index].PercentOfLevel = 0;
                                checkedRows[index] = Validate(rows[index], activityRows) == null;
                            }
                        })],
                ReviewPrimaryText = row => relevanceReward
                    ? $"{SafeName(row.ActivityId, row.ActivityName)}: relevance Lv {activityRows[row.ActivityId].MeaningfulUntilLevel} to {RewardLevel(row)}; EXP {activityRows[row.ActivityId].ExpGain} to {RewardAmount(row)} per completion ({(row.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase) ? "Set explicitly" : "Derived from level")})"
                    : meaningfulOnly
                    ? LevelReviewText(row, activityRows[row.ActivityId]).Replace(row.ActivityName, SafeName(row.ActivityId, row.ActivityName))
                    : $"{SafeName(row.ActivityId, row.ActivityName)}: {Format(activityRows[row.ActivityId])} → {Format(row)}",
                ReviewSecondaryText = row => relevanceReward
                    ? $"{row.Reason}; {awardCounts.GetValueOrDefault(row.ActivityId)} recorded award rows; {activityRows[row.ActivityId].TimesCompleted} current completion counter"
                    : meaningfulOnly
                    ? LevelReviewStatus(row, activityRows[row.ActivityId]) +
                        (activityRows[row.ActivityId].RewardType == "Fixed" && activityRows[row.ActivityId].PercentOfLevel != 0
                            ? $" · Stored percent {activityRows[row.ActivityId].PercentOfLevel.ToString(CultureInfo.InvariantCulture)} is ignored" +
                              (row.ClearStalePercent && (!activityRows[row.ActivityId].IsCustomExpOverride ||
                                  row.SwitchCustomToLevelFirst) ? " and will be cleared" : " and left unchanged") : "") +
                        $" · {awardCounts.GetValueOrDefault(row.ActivityId)} recorded award rows · {activityRows[row.ActivityId].TimesCompleted} current completion counter"
                    : $"Target Lv {row.TargetLevel} · {row.Reason} · {awardCounts.GetValueOrDefault(row.ActivityId)} recorded award rows · {activityRows[row.ActivityId].TimesCompleted} current completion counter",
                ReviewValidation = row => meaningfulOnly ? ValidateLevel(row, activityRows, penaltyIds) : relevanceReward ? ValidateReward(row, activityRows, penaltyIds) : Validate(row, activityRows),
                ReviewEditorWithValidationRefresh = meaningfulOnly
                    ? (row, refresh) => ReviewEditor(row, activityRows[row.ActivityId], EditLevel(row, activityRows[row.ActivityId], refresh))
                    : relevanceReward ? (row, refresh) => ReviewEditor(row, activityRows[row.ActivityId], EditReward(row, refresh))
                    : (row, refresh) => ReviewEditor(row, activityRows[row.ActivityId], Edit(row, refresh)),
                ApplyButtonText = "Preview selected",
                ApplyAsync = async selected =>
                {
                    try
                    {
                        var applicable = meaningfulOnly
                            ? selected.Where(row => !penaltyIds.Contains(row.ActivityId) && activityRows[row.ActivityId].RewardType == "Fixed" &&
                                (row.SwitchCustomToLevelFirst || row.ClearStalePercent ||
                                    row.FixedRewardDirective != activityRows[row.ActivityId].MeaningfulUntilLevel.ToString(CultureInfo.InvariantCulture))).ToList()
                            : selected.ToList();
                        if (applicable.Count == 0)
                        {
                            await NoticeAsync("Nothing to apply", "No level-first activities or opted-in custom overrides were selected.");
                            return;
                        }
                        foreach (var row in applicable)
                        {
                            string? error = meaningfulOnly ? ValidateLevel(row, activityRows, penaltyIds) : relevanceReward ? ValidateReward(row, activityRows, penaltyIds) : Validate(row, activityRows);
                            if (error != null)
                            {
                                await NoticeAsync("Invalid recommendation", $"{SafeName(row.ActivityId, row.ActivityName)}: {error}");
                                return;
                            }
                        }
                        var preview = await _calibration.PreviewAsync(_game, applicable,
                            meaningfulOnly ? "Meaningful until level only" : relevanceReward ? "Relevance and reward" : assessment);
                        if (!await ShowPreviewAsync(preview)) return;
                        var iteration = await _awarder.ApplyCalibrationAsync(preview);
                        MarkImmediateRefresh(iteration.AfterLevel);
                        await NoticeAsync("Calibration applied", iteration.Summary);
                        await LoadAsync();
                    }
                    catch (Exception ex)
                    {
                        await NoticeAsync("Calibration not applied", ex.Message);
                    }
                }
            });
            LlmTableParseResult<ExpCalibrationChange> ParseForScope(string answer)
            {
                string filtered = FilterLockedRecommendations(answer, activityRows,
                    meaningfulOnly ? "LEVEL" : relevanceReward ? "REWARD" : "EXP", out ignoredLocked);
                string note = $"Ignored {ignoredLocked} recommendation(s) for locked activities.";
                if (relevanceReward)
                {
                    var reward = ParseRewards(filtered, activityRows, penaltyIds);
                    levelWarnings = reward.Warnings ?? [];
                    return ignoredLocked > 0 ? reward with { Warnings = [note, .. levelWarnings] } : reward;
                }
                if (!meaningfulOnly)
                {
                    var full = Parse(filtered, activityRows, out assessment);
                    return ignoredLocked > 0
                        ? full with { Warnings = [note] } : full;
                }
                var parsed = ParseLevels(filtered, activityRows, penaltyIds);
                levelWarnings = parsed.Warnings ?? [];
                return ignoredLocked > 0
                    ? parsed with { Warnings = [note, .. levelWarnings] } : parsed;
            }
        }
        catch (Exception ex) { await NoticeAsync("Calibration not applied", ex.Message); }
    }

    private static string FilterLockedRecommendations(string text,
        IReadOnlyDictionary<int, Activity> activities, string kind, out int ignored)
    {
        ignored = 0;
        var kept = new List<string>();
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string[] fields = line.Trim().Split('|');
            if (fields.Length > 1 && string.Equals(fields[0].Trim(), kind, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(fields[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
                activities.TryGetValue(id, out var activity) && activity.IsCalibrationLocked)
            {
                ignored++;
                continue;
            }
            kept.Add(line);
        }
        return string.Join("\n", kept);
    }

    private static LlmTableParseResult<ExpCalibrationChange> Parse(string text,
        Dictionary<int, Activity> activities, out string assessment)
    {
        string normalized = text.ReplaceLineEndings("\n");
        var assess = normalized.Split('\n').Select(line => line.Trim())
            .Where(line => line.StartsWith("ASSESS|", StringComparison.OrdinalIgnoreCase)).ToList();
        string[] parts = assess.Count == 1 ? assess[0].Split('|') : [];
        int matchingTier = 0;
        bool validAssessment = parts.Length == 4 &&
            int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out matchingTier) &&
            (matchingTier == 1 || matchingTier is >= 10 and <= 90 && matchingTier % 10 == 0) &&
            new[] { "Too high", "Too low", "Accurate" }
                .Contains(parts[2].Trim(), StringComparer.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(parts[3]);
        assessment = validAssessment
            ? $"Matching tier: Lv {matchingTier} · {parts[2].Trim()} · {parts[3].Trim()}"
            : "";
        var parsed = LlmTableImportFlow.ParsePipeRows(normalized, (fields, line) =>
        {
            if (!string.Equals(fields[0].Trim(), "EXP", StringComparison.OrdinalIgnoreCase))
                return new LlmPipeRowResult<ExpCalibrationChange>(false);
            if (fields.Length != 10 ||
                !int.TryParse(fields[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ||
                !activities.TryGetValue(id, out var activity) ||
                !double.TryParse(fields[4].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double percent) ||
                !int.TryParse(fields[5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cutoff) ||
                !int.TryParse(fields[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int multiplier) ||
                !int.TryParse(fields[7].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int target))
                return new(true, Error: $"Line {line}: invalid EXP row or unknown activity ID.");
            if (activity.IsCalibrationLocked)
                return new(true);
            string type = fields[2].Trim();
            return new(true, new ExpCalibrationChange
            {
                ActivityId = id, ActivityName = ExpCalibrationService.ActivityDisplayName(activity), RewardType = type,
                FixedRewardDirective = fields[3].Trim(), PercentOfLevel = percent, PercentCutoffLevel = cutoff,
                Multiplier = multiplier, TargetLevel = target,
                StopLevelDirective = fields[8].Trim(), Reason = fields[9].Trim()
            });
        });
        var errors = parsed.Errors.ToList();
        if (assessment.Length == 0) errors.Add("Expected one ASSESS|valid tier|Too high/Too low/Accurate|why row.");
        if (parsed.Rows.GroupBy(item => item.ActivityId).Any(group => group.Count() > 1))
            errors.Add("Each activity may have only one EXP recommendation.");
        return new(parsed.Rows, errors);
    }

    private static LlmTableParseResult<ExpCalibrationChange> ParseLevels(string text,
        Dictionary<int, Activity> activities, IReadOnlySet<int> penaltyIds)
    {
        var rows = new List<ExpCalibrationChange>();
        var warnings = new List<string>();
        var seen = new HashSet<int>();
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (!line.StartsWith("LEVEL", StringComparison.OrdinalIgnoreCase)) continue;
            string[] fields = line.Split('|');
            if (fields.Length != 4 ||
                !string.Equals(fields[0].Trim(), "LEVEL", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(fields[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ||
                !activities.TryGetValue(id, out var activity) ||
                string.IsNullOrWhiteSpace(activity.Name) ||
                string.IsNullOrWhiteSpace(fields[2]) ||
                !(string.Equals(fields[2].Trim(), ExpCalibrationService.ActivityDisplayName(activity), StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(fields[2].Trim(), activity.Name, StringComparison.OrdinalIgnoreCase)) ||
                !int.TryParse(fields[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) ||
                level is < 1 or > 100)
            {
                string candidateId = fields.Length > 1 ? fields[1].Trim() : "unknown";
                warnings.Add($"Line {index + 1}, activity ID {candidateId}: no valid matched activity name and level 1-100; row ignored.");
                continue;
            }
            if (!seen.Add(id))
            {
                warnings.Add($"Line {index + 1}: duplicate recommendation for activity #{id}; row ignored.");
                continue;
            }
            if (activity.IsCalibrationLocked)
            {
                warnings.Add($"Line {index + 1}: activity #{id} is locked; row ignored.");
                continue;
            }
            if (penaltyIds.Contains(id))
            {
                warnings.Add($"Line {index + 1}: activity #{id} is a penalty, not changed.");
                continue;
            }
            rows.Add(new ExpCalibrationChange
            {
                ActivityId = id, ActivityName = ExpCalibrationService.ActivityDisplayName(activity), MeaningfulLevelOnly = true,
                RewardType = activity.RewardType,
                FixedRewardDirective = activity.RewardType == "Fixed" ? level.ToString(CultureInfo.InvariantCulture) : "NONE",
                PercentOfLevel = activity.PercentOfLevel, PercentCutoffLevel = activity.PercentCutoffLevel,
                Multiplier = activity.Multiplier, StopLevelDirective = "KEEP",
                TargetLevel = 1, Reason = "Meaningful level recommendation."
            });
        }
        return new(rows, [], warnings);
    }

    private static LlmTableParseResult<ExpCalibrationChange> ParseRewards(string text,
        Dictionary<int, Activity> activities, IReadOnlySet<int> penaltyIds)
    {
        var rows = new List<ExpCalibrationChange>();
        var warnings = new List<string>();
        var seen = new HashSet<int>();
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (!line.StartsWith("REWARD|", StringComparison.OrdinalIgnoreCase)) continue;
            string[] fields = line.Split('|');
            if (fields.Length != 7 || !int.TryParse(fields[1].Trim(), out int id) ||
                !activities.TryGetValue(id, out var activity) || activity.IsCalibrationLocked ||
                activity.RewardType != "Fixed" ||
                !(string.Equals(fields[2].Trim(), ExpCalibrationService.ActivityDisplayName(activity), StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(fields[2].Trim(), activity.Name, StringComparison.OrdinalIgnoreCase)) ||
                !int.TryParse(fields[3].Trim(), out int level) || level is < 1 or > 100 ||
                string.IsNullOrWhiteSpace(fields[6]))
            {
                warnings.Add($"Line {index + 1}: invalid REWARD row, locked activity, or unmatched Fixed activity; skipped.");
                continue;
            }
            string mode = fields[4].Trim();
            string amount = fields[5].Trim();
            if (!(mode.Equals("DERIVED", StringComparison.OrdinalIgnoreCase) && amount.Equals("AUTO", StringComparison.OrdinalIgnoreCase)) &&
                !(mode.Equals("EXPLICIT", StringComparison.OrdinalIgnoreCase) && int.TryParse(amount, out _)))
            {
                warnings.Add($"Line {index + 1}: mode must be DERIVED|AUTO or EXPLICIT|whole-number EXP; skipped.");
                continue;
            }
            if (penaltyIds.Contains(id) && (!mode.Equals("EXPLICIT", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(amount, out int negative) || negative >= 0))
            {
                warnings.Add($"Line {index + 1}: penalty #{id} needs a negative explicit reward; skipped.");
                continue;
            }
            if (!seen.Add(id))
            {
                warnings.Add($"Line {index + 1}: duplicate activity #{id}; skipped.");
                continue;
            }
            rows.Add(new ExpCalibrationChange
            {
                ActivityId = id, ActivityName = ExpCalibrationService.ActivityDisplayName(activity),
                RewardType = "Fixed", RelevanceAndRewardOnly = true,
                FixedRewardDirective = mode.Equals("DERIVED", StringComparison.OrdinalIgnoreCase)
                    ? level.ToString(CultureInfo.InvariantCulture) : $"CUSTOM:{level}:{amount}",
                PercentOfLevel = activity.PercentOfLevel, PercentCutoffLevel = activity.PercentCutoffLevel,
                Multiplier = activity.Multiplier, StopLevelDirective = "KEEP", TargetLevel = 1,
                Reason = fields[6].Trim()
            });
        }
        return new(rows, [], warnings);
    }

    private static int RewardLevel(ExpCalibrationChange row) =>
        ExpAwarder.ResolveFixedCalibrationReward(row, 1, out int level, out _) == null ? level : 0;

    private static int RewardAmount(ExpCalibrationChange row) =>
        ExpAwarder.ResolveFixedCalibrationReward(row, 1, out _, out int amount) == null ? amount : 0;

    private static string? ValidateReward(ExpCalibrationChange row,
        IReadOnlyDictionary<int, Activity> activities, IReadOnlySet<int> penaltyIds)
    {
        if (!activities.TryGetValue(row.ActivityId, out var activity) || activity.RewardType != "Fixed")
            return "Fixed activity is no longer available.";
        string? error = ExpAwarder.ResolveFixedCalibrationReward(row, activity.MeaningfulUntilLevel,
            out _, out int amount);
        if (error != null) return error;
        if (penaltyIds.Contains(row.ActivityId) &&
            (amount >= 0 || !row.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase)))
            return "Penalty reward must remain negative and explicit.";
        error = ExpAwarder.ValidateExpSettings("Fixed", amount, 0,
            activity.PercentCutoffLevel, activity.Multiplier, activity.StopsContributingAtLevel);
        if (error != null) return error;
        return string.IsNullOrWhiteSpace(row.Reason) ? "A reason is required." : null;
    }

    private static View EditReward(ExpCalibrationChange row, Action refreshValidation)
    {
        var stack = new VerticalStackLayout { Spacing = 5 };
        stack.Children.Add(Text("Meaningful level and reward: level 1-100 for derived, or CUSTOM:<level>:<EXP> for explicit", ThemeKey.CardText2, 12));
        var value = (new Editor { Text = row.FixedRewardDirective, AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 48 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        value.TextChanged += (_, _) => { row.FixedRewardDirective = (value.Text ?? "").Trim(); refreshValidation(); };
        stack.Children.Add(value);
        stack.Children.Add(Text("Reason", ThemeKey.CardText2, 12));
        var reason = (new Editor { Text = row.Reason, AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 48 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        reason.TextChanged += (_, _) => { row.Reason = (reason.Text ?? "").Trim(); refreshValidation(); };
        stack.Children.Add(reason);
        return stack;
    }

    private static string LevelReviewText(ExpCalibrationChange row, Activity activity)
    {
        if (activity.RewardType != "Fixed")
            return $"{row.ActivityName}: current Lv {activity.MeaningfulUntilLevel} · not changed";
        if (!int.TryParse(row.FixedRewardDirective, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) ||
            level is < 1 or > 100)
            return $"{row.ActivityName}: invalid level";
        bool derived = !activity.IsCustomExpOverride && ExpAwarder.UsesMeaningfulLevelFormula(activity);
        return $"{row.ActivityName}: relevance Lv {activity.MeaningfulUntilLevel} → Lv {level} · " +
            (derived || row.SwitchCustomToLevelFirst
                ? $"Derived EXP {activity.ExpGain} → {ExpAwarder.FixedExpForMeaningfulLevel(level)}"
                : $"EXP stays {activity.ExpGain} (explicit/legacy)");
    }

    private static string LevelReviewStatus(ExpCalibrationChange row, Activity activity) =>
        activity.RewardType != "Fixed" ? "Non-fixed reward, not changed" :
        activity.IsCustomExpOverride && !row.SwitchCustomToLevelFirst
            ? "Explicit EXP unchanged; relevance changes" :
        activity.IsCustomExpOverride ? "Custom override: switch to level-first enabled" :
        !ExpAwarder.UsesMeaningfulLevelFormula(activity) ? $"Legacy EXP value {activity.ExpGain} retained; relevance changes" : "Derived from level";

    private static string? ValidateLevel(ExpCalibrationChange row, IReadOnlyDictionary<int, Activity> activities,
        IReadOnlySet<int> penaltyIds)
    {
        if (!activities.TryGetValue(row.ActivityId, out var activity))
            return "Activity is no longer available in this game.";
        if (penaltyIds.Contains(row.ActivityId)) return "Penalty activity, not changed.";
        if (activity.RewardType != "Fixed") return null;
        if (!int.TryParse(row.FixedRewardDirective, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) ||
            level is < 1 or > 100)
            return "Meaningful until level must be 1-100.";
        return null;
    }

    private static View EditLevel(ExpCalibrationChange row, Activity activity, Action refreshValidation)
    {
        if (activity.RewardType != "Fixed")
            return Text("This activity does not use a Fixed level-first reward and will remain unchanged.", ThemeKey.CardText2, 11);
        var stack = new VerticalStackLayout { Spacing = 4 };
        var entry = (new Editor { Text = row.FixedRewardDirective, Keyboard = Keyboard.Numeric,
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 48 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        entry.TextChanged += (_, _) =>
        {
            row.FixedRewardDirective = (entry.Text ?? "").ReplaceLineEndings("\n").Trim();
            refreshValidation();
        };
        stack.Children.Add(Text("Meaningful until level", ThemeKey.CardText2, 11));
        stack.Children.Add(entry);
        CheckBox? clearStale = null;
        if (activity.PercentOfLevel != 0)
        {
            var clear = new CheckBox { IsChecked = row.ClearStalePercent };
            clear.IsEnabled = !activity.IsCustomExpOverride || row.SwitchCustomToLevelFirst;
            clearStale = clear;
            clear.CheckedChanged += (_, args) =>
            {
                row.ClearStalePercent = args.Value;
                refreshValidation();
            };
            stack.Children.Add(new HorizontalStackLayout { Spacing = 5,
                Children = { clear, Text(activity.IsCustomExpOverride
                    ? "Also clear stale percent (requires switching Custom override)"
                    : "Also clear stale percent (set to 0)", ThemeKey.CardText2, 11) } });
        }
        if (activity.IsCustomExpOverride)
        {
            var check = new CheckBox { IsChecked = row.SwitchCustomToLevelFirst };
            check.CheckedChanged += (_, args) =>
            {
                row.SwitchCustomToLevelFirst = args.Value;
                if (clearStale != null)
                {
                    clearStale.IsEnabled = args.Value;
                    if (!args.Value) clearStale.IsChecked = false;
                }
                refreshValidation();
            };
            var toggle = new HorizontalStackLayout { Spacing = 5,
                Children = { check, Text("Switch this Custom override back to level-first", ThemeKey.CardText2, 11) } };
            stack.Children.Add(toggle);
        }
        return stack;
    }

    private static string? Validate(ExpCalibrationChange row, IReadOnlyDictionary<int, Activity> activities)
    {
        if (!activities.TryGetValue(row.ActivityId, out var activity))
            return "Activity is no longer available in this game.";
        if (row.ExcludeFromHistory) return null;
        if (row.PreserveRewardFields)
        {
            string? stopError = row.ResolveStopLevel(activity.StopsContributingAtLevel, out _);
            return stopError ?? (string.IsNullOrWhiteSpace(row.Reason) ? "A reason is required." : null);
        }
        string? error = ExpAwarder.ValidateCalibrationSettings(row,
            activity.StopsContributingAtLevel);
        if (error != null) return error;
        if (row.TargetLevel is < 1 or > 100)
            return $"Assessment target Lv {row.TargetLevel} must be 1–100.";
        if (string.IsNullOrWhiteSpace(row.Reason)) return "A reason is required.";
        return null;
    }

    private static View Edit(ExpCalibrationChange row, Action refreshValidation)
    {
        var stack = new VerticalStackLayout { Spacing = 4 };
        if (row.ExcludeFromHistory)
        {
            stack.Children.Add(Text("Exclude recorded EXP for this activity; future reward settings stay unchanged.", ThemeKey.CardText2, 12));
            Add("Reason", row.Reason, value => row.Reason = value);
            return stack;
        }
        if (row.PreserveRewardFields)
        {
            stack.Children.Add(Text("Reward settings stay unchanged; only the stop level changes.", ThemeKey.CardText2, 12));
            Add("Stop giving EXP at level (1–100, NONE, or KEEP)", row.StopLevelDirective,
                value => row.StopLevelDirective = value);
            Add("Reason", row.Reason, value => row.Reason = value);
            return stack;
        }
        Add("Reward type (Fixed or PercentOfLevel)", row.RewardType, value => row.RewardType = value);
        Add("Fixed: meaningful level 1–100 or CUSTOM:<level>:<EXP>; percent: NONE",
            row.FixedRewardDirective, value => row.FixedRewardDirective = value);
        var percentEditor = Add("Percent of level", row.PercentOfLevel.ToString(CultureInfo.InvariantCulture), value =>
            row.PercentOfLevel = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : double.NaN);
        if (row.RewardType == "Fixed" && row.PercentOfLevel != 0)
        {
            var fix = (new Button { Text = "Set percent to 0", FontSize = 12 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            fix.Clicked += (_, _) => { percentEditor.Text = "0"; fix.IsVisible = false; };
            stack.Children.Add(fix);
        }
        Add("Cutoff level", row.PercentCutoffLevel.ToString(CultureInfo.InvariantCulture), value =>
            row.PercentCutoffLevel = int.TryParse(value, out int number) ? number : 0);
        Add("Multiplier (future awards)", row.Multiplier.ToString(CultureInfo.InvariantCulture), value =>
            row.Multiplier = int.TryParse(value, out int number) ? number : 0);
        Add("Stop giving EXP at level (1–100, NONE, or KEEP)", row.StopLevelDirective,
            value => row.StopLevelDirective = value);
        Add("Target level", row.TargetLevel.ToString(CultureInfo.InvariantCulture), value =>
            row.TargetLevel = int.TryParse(value, out int number) ? number : 0);
        Add("Reason", row.Reason, value => row.Reason = value);
        return stack;
        Editor Add(string label, string value, Action<string> update)
        {
            stack.Children.Add((new Label { Text = label, FontSize = 11 })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            var entry = (new Editor { Text = value,
                AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 46 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
            entry.TextChanged += (_, _) =>
            {
                update((entry.Text ?? "").ReplaceLineEndings("\n").Trim());
                refreshValidation();
            };
            stack.Children.Add(entry);
            return entry;
        }
    }

    private string SafeName(int id, string fallback) =>
        _displayActivities.TryGetValue(id, out var activity)
            ? ActivityNameView.Text(activity) : $"Activity #{id}";

    private string SafeName(string fallback)
    {
        var activity = _displayActivities.Values.FirstOrDefault(item =>
            string.Equals(item.Name, fallback, StringComparison.OrdinalIgnoreCase));
        if (activity != null) return ActivityNameView.Text(activity);
        return _displayActivities.Values.Any(item => item.IsImageOnly &&
            !string.IsNullOrWhiteSpace(item.Name) &&
            fallback.Contains(item.Name, StringComparison.OrdinalIgnoreCase))
            ? "🔒 Private activity" : "Activity";
    }

    private View ReviewEditor(ExpCalibrationChange row, Activity activity, View editor)
    {
        if (!activity.IsImageOnly) return editor;
        return new VerticalStackLayout { Spacing = 4,
            Children = { ActivityNameView.Create(this, activity), editor } };
    }

    private async Task<bool> ShowPreviewAsync(ExpCalibrationPreview preview)
    {
        var body = new VerticalStackLayout { Spacing = 7 };
        var audit = await Resolve<ExpAuditService>().BuildAsync(_game, preview);
        preview.AuditSummaryJson = System.Text.Json.JsonSerializer.Serialize(audit.Summary);
        var assessments = await Resolve<BlindLevelAssessmentService>()
            .GetHistoryAsync(_game.Username, _game.GameId);
        foreach (var change in preview.Changes.Where(item => item.MeaningfulLevelOnly))
        {
            var level = int.Parse(change.FixedRewardDirective, CultureInfo.InvariantCulture);
            var activity = _displayActivities[change.ActivityId];
            bool derived = !activity.IsCustomExpOverride && ExpAwarder.UsesMeaningfulLevelFormula(activity);
            body.Children.Add(Card($"{SafeName(change.ActivityId, change.ActivityName)}: Meaningful until Lv {level} · " +
                (derived || change.SwitchCustomToLevelFirst
                    ? $"derived {ExpAwarder.FixedExpForMeaningfulLevel(level)} EXP per completion"
                    : $"{activity.ExpGain} EXP per completion unchanged"), 13));
        }
        foreach (var change in preview.Changes.Where(item => item.RelevanceAndRewardOnly))
            body.Children.Add(Card($"{SafeName(change.ActivityId, change.ActivityName)}: meaningful until Lv {RewardLevel(change)} · {RewardAmount(change)} EXP per completion ({(change.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase) ? "Set explicitly" : "Derived from level")})", 13));
        body.Children.Add(Card($"Total EXP: {preview.BeforeTotalExp:N0} → {preview.AfterTotalExp:N0}", 16));
        body.Children.Add(Card($"Stored level: Lv {preview.BeforeLevel} → Lv {preview.AfterLevel} (tier: {preview.BeforeTier} → {preview.AfterTier})", 15));
        body.Children.Add(Card($"Effective level: Lv {preview.BeforeEffectiveLevel} → Lv {preview.AfterEffectiveLevel} · held EXP: {preview.BeforeHeldExp:N0} → {preview.AfterHeldExp:N0}", 14));
        body.Children.Add(Card(assessments.Count == 0
            ? "Blind assessment: No assessment yet. Projected level is shown without an independent comparison."
            : $"Blind assessment (advisory): Lv {assessments[0].MinLevel}–{assessments[0].MaxLevel}, likely {assessments[0].LikelyLevel}, {assessments[0].Confidence} confidence · projected effective Lv {preview.AfterEffectiveLevel}. Rewards are not adjusted to match it.", 14));
        body.Children.Add(Card(audit.Summary.Gap, 14));
        body.Children.Add(Card("Top EXP drivers (current totals and increases): " + string.Join(", ", audit.Summary.TopDrivers.Take(10)
            .Select(item => $"#{item.ActivityId} {item.Change:+#,0;-#,0;0} EXP")), 12));
        var openAudit = Button("EXP audit · current vs proposed", ThemeKey.InfoButtonBackground);
        body.Children.Add(openAudit);
        body.Children.Add(Card($"Recorded blocked awards: {preview.RecordedBlockedAwardsExp:N0} EXP (historical, unchanged). Replay cap clamp: {preview.ProjectedReplayBlockedExp:N0} EXP estimated; not an additional recorded award total.", 13));
        body.Children.Add(Card($"Replay coverage for selected activities: {preview.ReplayCoverage.RecalculatedRows:N0} rows recalculated ({preview.ReplayCoverage.RecalculatedRecordedExp:N0} recorded EXP); {preview.ReplayCoverage.RetainedRows:N0} rows retained or only partly estimated ({preview.ReplayCoverage.RetainedRecordedExp:N0} recorded EXP). {preview.ChangedLogs.Count:N0} rows change amount.", 13));
        foreach (var reason in preview.ReplayCoverage.RetainedReasons.OrderByDescending(item => item.Value))
            body.Children.Add(Card($"{reason.Value:N0} retained/estimated: {reason.Key}", 12));
        foreach (var total in preview.ActivityTotals)
            body.Children.Add(Card($"{SafeName(total.ActivityName)}: {total.BeforeExp:N0} → {total.AfterExp:N0} EXP", 12));
        foreach (var warning in preview.Warnings)
            body.Children.Add(Card("⚠ " + warning, 12));
        if (preview.UnchangedLogs.Count > 0)
        {
            body.Children.Add(Card("Rows not exactly recalculated (a streak bonus can be removed if its proposed base becomes zero):", 13));
            foreach (var row in preview.UnchangedLogs)
                body.Children.Add(Card($"#{row.LogId} · {(row.LoggedAt == DateTime.MinValue ? "unknown date" : row.LoggedAt.ToLocalTime().ToString("d"))} · {SafeName(row.ActivityName)}: {row.Reason}", 11));
        }
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = Button("Cancel", ThemeKey.SecondaryButtonBackground);
        var apply = Button("Apply calibration", ThemeKey.SuccessButtonBackground);
        apply.IsEnabled = preview.CanApply;
        footer.Children.Add(cancel); footer.Children.Add(apply);
        var result = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(false); };
        apply.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(true); };
        openAudit.Clicked += async (_, _) =>
        {
            popup?.Close();
            result.TrySetResult(false);
            await OpenAuditAsync(preview);
        };
        popup = ViewportPopup.Show(this, body, footer, Card("Preview EXP calibration", 18), 700, 760);
        return await result.Task;
    }

    private void RenderHistory()
    {
        var headers = new List<string> { "Date", "Iteration", "Summary", "Level before", "Level after", "Action" };
        var rows = _history.Select(item => new List<string>
        {
            item.CreatedAt.ToLocalTime().ToString("g"), item.Kind,
            HistorySummary(item, HistoryDetails(item)), item.BeforeLevel.ToString(), item.AfterLevel.ToString(), "Details / Undo"
        }).ToList();
        if (_grid != null) { _grid.SetData(headers, rows); return; }
        var grid = DataGridView.Create(headers, rows)
            .WithSorting()
            .WithSortableNumberColumn("Date", index => _history[index].CreatedAt.Ticks)
            .WithSortableTextColumn("Iteration", index => _history[index].Kind)
            .WithSortableTextColumn("Summary", index => _history[index].Summary)
            .WithSortableNumberColumn("Level before", index => _history[index].BeforeLevel)
            .WithSortableNumberColumn("Level after", index => _history[index].AfterLevel)
            .WithWrappedColumn("Summary", 350)
            .WithFillColumn("Summary")
            .WithCellView((index, column) => column == 5 ? HistoryActions(_history[index], HistoryDetails(_history[index])) : null)
            .Build();
        _grid = grid;
        grid.WidthRequest = Math.Max(800, Width - 40);
        _historyHost.Children.Clear();
        _historyHost.Children.Add(grid);
    }

    private ExpCalibrationHistoryDetails HistoryDetails(ExpCalibrationIteration item) =>
        ExpAwarder.GetHistoryDetails(item,
            item.RestoredIterationId is int targetId
                ? _history.FirstOrDefault(candidate => candidate.Id == targetId) : null);

    private static string HistorySummary(ExpCalibrationIteration iteration, ExpCalibrationHistoryDetails details) =>
        details.Limitations.Count > 0 && details.Activities.Count == 0 &&
            string.IsNullOrWhiteSpace(iteration.DetailsJson)
            ? "Details not recorded"
            : $"{details.Activities.Count} activities {(iteration.Kind == "Undo" ? "restored" : "changed")} · " +
                (details.Scope == "Meaningful until level only" ? "Meaningful until level" : details.Scope);

    private View HistoryActions(ExpCalibrationIteration iteration, ExpCalibrationHistoryDetails details)
    {
        var show = Button("Details", ThemeKey.InfoButtonBackground);
        show.Clicked += (_, _) => ShowHistoryDetails(iteration, details);
        return new HorizontalStackLayout { Spacing = 6, Children = { show, UndoButton(iteration) } };
    }

    private void ShowHistoryDetails(ExpCalibrationIteration iteration, ExpCalibrationHistoryDetails details)
    {
        var body = new VerticalStackLayout { Spacing = 9 };
        string auditJson = string.IsNullOrWhiteSpace(iteration.AuditSummaryJson)
            ? details.AuditSummaryJson : iteration.AuditSummaryJson;
        if (!string.IsNullOrWhiteSpace(auditJson))
        {
            try
            {
                var audit = System.Text.Json.JsonSerializer.Deserialize<ExpAuditSummary>(auditJson);
                if (audit != null)
                {
                    body.Children.Add(Card("EXP audit at this calibration: " + audit.Gap, 14));
                    body.Children.Add(Card($"Stored Lv {audit.CurrentStoredLevel} → {audit.ProjectedStoredLevel} · effective Lv {audit.CurrentEffectiveLevel} → {audit.ProjectedEffectiveLevel} · {audit.RecalculatedRows} recalculated / {audit.RetainedRows} retained rows", 13));
                    body.Children.Add(Card("Top drivers at this calibration", 14));
                    foreach (var driver in audit.TopDrivers)
                    {
                        if (_displayActivities.TryGetValue(driver.ActivityId, out var activity))
                            body.Children.Add(ActivityNameView.Create(this, activity));
                        else body.Children.Add(Card($"Activity #{driver.ActivityId}", 12));
                        body.Children.Add(Card($"{driver.CurrentExp:N0} EXP · change {driver.Change:+#,0;-#,0;0}", 12));
                    }
                }
            }
            catch (System.Text.Json.JsonException) { body.Children.Add(Card("Saved EXP audit summary is unreadable.", 12)); }
        }
        else body.Children.Add(Card("EXP audit summary was not recorded for this iteration.", 12));
        body.Children.Add(Card($"Stored level: Lv {iteration.BeforeLevel} → Lv {iteration.AfterLevel}", 14));
        body.Children.Add(Card(details.BeforeEffectiveLevel is int effectiveBefore && details.AfterEffectiveLevel is int effectiveAfter
            ? $"Effective level: Lv {effectiveBefore} → Lv {effectiveAfter}"
            : "Effective levels were not recorded for this older iteration.", 14));
        body.Children.Add(Card($"Total EXP: {iteration.BeforeTotalExp:N0} → {iteration.AfterTotalExp:N0}", 14));
        if (details.BeforeHeldExp is int heldBefore && details.AfterHeldExp is int heldAfter)
            body.Children.Add(Card($"Held EXP: {heldBefore:N0} → {heldAfter:N0}", 14));
        else body.Children.Add(Card("Held EXP was not recorded for this older iteration.", 12));
        body.Children.Add(Card(details.RecordedBlockedAwardsExp is long blocked
            ? $"Recorded blocked awards: {blocked:N0} EXP (historical, unchanged). Replay cap clamp: {details.ProjectedReplayBlockedExp.GetValueOrDefault():N0} EXP estimated; not additive."
            : "Blocked-award totals were not recorded for this older iteration.", 13));
        if (details.ReplayCoverage is { } coverage)
        {
            body.Children.Add(Card($"Replay coverage: {coverage.RecalculatedRows:N0} rows recalculated ({coverage.RecalculatedRecordedExp:N0} recorded EXP); {coverage.RetainedRows:N0} retained or partly estimated ({coverage.RetainedRecordedExp:N0} recorded EXP).", 13));
            foreach (var reason in coverage.RetainedReasons.OrderByDescending(item => item.Value))
                body.Children.Add(Card($"{reason.Value:N0} retained/estimated: {reason.Key}", 12));
        }
        else body.Children.Add(Card(iteration.Kind == "Undo"
            ? "Undo restored a snapshot; no calibration replay was run."
            : "Replay coverage was not recorded for this older iteration.", 12));
        if (details.LockStateRecorded)
        {
            body.Children.Add(Card($"{details.LockedActivities.Count} activities locked during this calibration", 14));
            foreach (var locked in details.LockedActivities)
            {
                if (_displayActivities.TryGetValue(locked.ActivityId, out var current))
                {
                    body.Children.Add(ActivityNameView.Create(this, new Activity
                    {
                        Id = locked.ActivityId,
                        Name = locked.ActivityName,
                        ImagePath = current.ImagePath,
                        IsImageOnly = locked.IsImageOnly || current.IsImageOnly
                    }));
                }
                else body.Children.Add(Card($"Activity #{locked.ActivityId}", 12));
            }
        }
        else body.Children.Add(Card("Activity lock details were not recorded for this calibration.", 12));
        foreach (string limitation in details.Limitations)
            body.Children.Add(Card(limitation, 12));
        body.Children.Add(Card($"{details.Activities.Count} activities changed", 15));
        foreach (var activity in details.Activities)
        {
            var card = new VerticalStackLayout { Spacing = 5 };
            if (_displayActivities.TryGetValue(activity.ActivityId, out var displayActivity))
                card.Children.Add(ActivityNameView.Create(this, displayActivity));
            else card.Children.Add(Card($"Activity #{activity.ActivityId}", 14));
            var table = new Grid { ColumnSpacing = 8, RowSpacing = 3,
                ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star), new(GridLength.Star) } };
            for (int row = 0; row <= activity.Fields.Count; row++)
                table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddCell("Field", 0, 0);
            AddCell("Old", 0, 1);
            AddCell("New", 0, 2);
            for (int index = 0; index < activity.Fields.Count; index++)
            {
                var field = activity.Fields[index];
                AddCell(field.Field, index + 1, 0);
                AddCell(field.Before, index + 1, 1);
                AddCell(field.After, index + 1, 2);
            }
            card.Children.Add(table);
            if (!string.IsNullOrWhiteSpace(activity.Reason))
                card.Children.Add(Card("LLM reason: " + activity.Reason, 12));
            body.Children.Add((new Microsoft.Maui.Controls.Frame { Padding = 10, Content = card })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
            void AddCell(string value, int row, int column)
            {
                var label = Card(value, row == 0 ? 12 : 11);
                Grid.SetRow(label, row);
                Grid.SetColumn(label, column);
                table.Children.Add(label);
            }
        }
        if (details.LogDetailsRecorded)
        {
            body.Children.Add(Card($"Historical EXP logs: {details.Logs.Count} changed · {details.LogExpDifference:+#;-#;0} EXP difference", 13));
            if (details.Logs.Count > 0)
            {
                var toggle = Button($"Show {details.Logs.Count} log changes", ThemeKey.SecondaryButtonBackground);
                var logHost = new VerticalStackLayout { Spacing = 4, IsVisible = false };
                int shown = 0;
                var more = Button("Show next 50", ThemeKey.SecondaryButtonBackground);
                more.Clicked += (_, _) => AddLogs();
                toggle.Clicked += (_, _) =>
                {
                    logHost.IsVisible = !logHost.IsVisible;
                    toggle.Text = logHost.IsVisible ? "Hide log changes" : $"Show {details.Logs.Count} log changes";
                    if (logHost.IsVisible && shown == 0) AddLogs();
                };
                body.Children.Add(toggle);
                body.Children.Add(logHost);
                void AddLogs()
                {
                    logHost.Children.Remove(more);
                    foreach (var log in details.Logs.Skip(shown).Take(50))
                        logHost.Children.Add(Card($"{(log.LoggedAt == DateTime.MinValue ? "unknown date" : log.LoggedAt.ToLocalTime().ToString("g"))} · {SafeName(log.ActivityName)}: " +
                            $"{log.BeforeExp?.ToString() ?? "—"} → {log.AfterExp?.ToString() ?? "—"} EXP", 11));
                    shown = Math.Min(shown + 50, details.Logs.Count);
                    more.IsVisible = shown < details.Logs.Count;
                    if (more.IsVisible) logHost.Children.Add(more);
                }
            }
        }
        else body.Children.Add(Card("Historical EXP log changes: details not recorded for this calibration.", 12));
        var close = Button("Close", ThemeKey.SecondaryButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => popup?.Close();
        string heading = $"{iteration.CreatedAt.ToLocalTime():g} · {details.Scope}";
        popup = ViewportPopup.Show(this, body, close, Card(heading, 18), 900, 760);
    }

    private View UndoButton(ExpCalibrationIteration iteration)
    {
        var button = Button("Undo to before this", ThemeKey.WarningButtonBackground);
        button.IsEnabled = !_db.IsReadOnly;
        button.Clicked += async (_, _) =>
        {
            if (_db.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
            if (!await ConfirmAsync("Undo calibration",
                $"Restore the full EXP state, log and activity EXP settings from before iteration #{iteration.Id}? Later EXP log rows will also be replaced. An undo iteration will preserve the current state for redo.")) return;
            try
            {
                var undone = await _awarder.UndoCalibrationAsync(_game.Username, _game.GameId, iteration.Id);
                try
                {
                    var audit = await Resolve<ExpAuditService>().BuildAsync(_game);
                    undone.AuditSummaryJson = System.Text.Json.JsonSerializer.Serialize(audit.Summary);
                    await (await _db.GetConnectionAsync()).UpdateAsync(undone);
                }
                catch (Exception auditError)
                {
                    System.Diagnostics.Debug.WriteLine($"Undo succeeded; EXP audit summary could not be saved: {auditError}");
                }
                MarkImmediateRefresh(undone.AfterLevel);
                await NoticeAsync("Calibration restored", undone.Summary);
                await LoadAsync();
            }
            catch (Exception ex) { await NoticeAsync("Undo failed", ex.Message); }
        };
        return button;
    }

    private void MarkImmediateRefresh(int level)
    {
        ExpBarView.RefreshNextAppearanceImmediately(_game.Username, _game.GameId);
        Preferences.Default.Set($"level_meaning_seen:{_game.Username}:{_game.GameId}",
            LevelMeaningService.TierStart(level));
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var no = Button("Cancel", ThemeKey.SecondaryButtonBackground);
        var yes = Button("Confirm", ThemeKey.WarningButtonBackground);
        footer.Children.Add(no); footer.Children.Add(yes);
        var answer = new TaskCompletionSource<bool>();
        ViewportPopupHandle? popup = null;
        no.Clicked += (_, _) => { popup?.Close(); answer.TrySetResult(false); };
        yes.Clicked += (_, _) => { popup?.Close(); answer.TrySetResult(true); };
        popup = ViewportPopup.Show(this, Card(message, 13), footer, Card(title, 18), 550, 420);
        return await answer.Task;
    }

    private async Task NoticeAsync(string title, string message)
    {
        var footer = Button("OK", ThemeKey.InfoButtonBackground);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        footer.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(this, Card(message, 13), footer, Card(title, 18), 600, 460);
        await done.Task;
    }

    private static string Format(Activity row) => row.RewardType == "PercentOfLevel"
        ? $"{row.PercentOfLevel.ToString(CultureInfo.InvariantCulture)}% to Lv {row.PercentCutoffLevel}, x{row.Multiplier}"
        : $"Lv {row.MeaningfulUntilLevel} {(row.IsCustomExpOverride ? "custom" : ExpAwarder.UsesMeaningfulLevelFormula(row) ? "formula" : "legacy value")} = {row.ExpGain} EXP, x{row.Multiplier}";
    private static string Format(ExpCalibrationChange row) => row.ExcludeFromHistory
        ? "Exclude recorded EXP; future reward settings unchanged"
        : row.PreserveRewardFields ? $"Reward unchanged; stop {row.StopLevelDirective}"
        : (row.RewardType == "PercentOfLevel"
        ? $"{row.PercentOfLevel.ToString(CultureInfo.InvariantCulture)}% to Lv {row.PercentCutoffLevel}, x{row.Multiplier}"
        : FormatFixed(row)) + $", stop {row.StopLevelDirective}";
    private static string FormatFixed(ExpCalibrationChange row)
    {
        string? error = ExpAwarder.ResolveFixedCalibrationReward(row, 100, out int level, out int exp);
        return error == null ? $"Lv {level} {(row.FixedRewardDirective.StartsWith("CUSTOM:", StringComparison.OrdinalIgnoreCase) ? "custom" : "formula")} = {exp} EXP, x{row.Multiplier}"
            : row.FixedRewardDirective;
    }
    private static Label Text(string text, ThemeKey key, double size) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, key);
    private static Label Card(string text, double size) => Text(text, ThemeKey.CardText1, size);
    private static Button Button(string text, ThemeKey key) =>
        (new Button { Text = text, HeightRequest = 40, Padding = new Thickness(12, 0) })
        .ThemeColor(VisualElement.BackgroundColorProperty, key)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
    private T Resolve<T>() where T : class =>
        (T?)Handler?.MauiContext?.Services.GetService(typeof(T))
        ?? throw new InvalidOperationException($"{typeof(T).Name} is unavailable.");
}
