using Bannister.Models;
using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Bannister.Views;

public class FocusContextPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly TaskService _tasks;
    private readonly WeeklyChallengeService _challengeService;
    private readonly DatabaseService _db;
    private readonly FocusContextService _service;

    private VerticalStackLayout _bulletsList = null!;
    private VerticalStackLayout _archivedList = null!;
    private List<FocusBulletPoint> _points = new();
    private bool _showArchived;
    private bool _initialized;
    private Label _linkedGameLabel = null!;

    public FocusContextPage(AuthService auth, TaskService tasks, WeeklyChallengeService challengeService, DatabaseService db)
    {
        _auth = auth;
        _tasks = tasks;
        _challengeService = challengeService;
        _db = db;
        _service = new FocusContextService(db);
        Title = "Focus Context";

        BuildUI();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await EnsureInitializedAsync();
        await LoadBulletsAsync();
    }

    private async Task EnsureInitializedAsync()
    {
        if (_initialized) return;
        if (_db.IsReadOnly)
        {
            _initialized = true;
            return;
        }
        var conn = await _db.GetConnectionAsync();
        await conn.CreateTableAsync<FocusBulletPoint>();
        _initialized = true;
    }

    private void BuildUI()
    {
        var mainStack = new VerticalStackLayout { Padding = 20, Spacing = 12 };
        mainStack.Children.Add((new Label { Text = "\U0001F3AF Focus Context", FontSize = 22, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText1, classifyPageText: true));
        mainStack.Children.Add((new Label { Text = "Define what you are focusing on as ordered bullet points. Export with your focus tasks for LLM context.", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true));
        _linkedGameLabel = new Label { Text = "Linked game: none" };
        mainStack.Children.Add(_linkedGameLabel);
        var linkButton = new Button { Text = "Linked game", IsEnabled = !_db.IsReadOnly };
        linkButton.Clicked += async (_, _) => await ChooseLinkedGameAsync();
        mainStack.Children.Add(linkButton);

        var btnRow = new HorizontalStackLayout { Spacing = 8 };
        var addBtn = (new Button { Text = "+ Add Point", CornerRadius = 8, HeightRequest = 40, FontSize = 13, Padding = new Thickness(14, 0), IsEnabled = !_db.IsReadOnly }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        addBtn.Clicked += async (_, _) => await AddBulletAsync();
        btnRow.Children.Add(addBtn);
        var exportBtn = (new Button { Text = "\U0001F4CB Export for LLM", CornerRadius = 8, HeightRequest = 40, FontSize = 13, Padding = new Thickness(14, 0) }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        exportBtn.Clicked += async (_, _) => await ExportForLlmAsync();
        btnRow.Children.Add(exportBtn);
        var updateBtn = (new Button
        {
            Text = " Update from Conversation",
            CornerRadius = 8,
            FontSize = 13,
            HeightRequest = 40,
            Padding = new Thickness(12, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        updateBtn.Clicked += async (_, _) => await UpdateFromConversationAsync();
        btnRow.Children.Add(updateBtn);
        mainStack.Children.Add(btnRow);

        _bulletsList = new VerticalStackLayout { Spacing = 6 };
        mainStack.Children.Add(_bulletsList);

        var archiveToggle = (new Button { Text = "Show Archived", CornerRadius = 8, HeightRequest = 36, FontSize = 12 }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        archiveToggle.Clicked += async (_, _) =>
        {
            _showArchived = !_showArchived;
            archiveToggle.Text = _showArchived ? "Hide Archived" : "Show Archived";
            await LoadBulletsAsync();
        };
        mainStack.Children.Add(archiveToggle);
        _archivedList = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        mainStack.Children.Add(_archivedList);
        Content = new ScrollView { Content = mainStack };
    }

    private async Task LoadBulletsAsync()
    {
        try
        {
            var services = Handler?.MauiContext?.Services;
            var companions = services?.GetService<CompanionService>();
            var linkedIds = companions == null ? new HashSet<int>() :
                await FocusPlacementFlow.LinkedFocusIdsAsync(_auth.CurrentUsername, companions);
            var linked = await LinkedGameAsync();
            _linkedGameLabel.Text = $"Linked game: {linked?.DisplayName ?? "none"}";
            var conn = await _db.GetConnectionAsync();
            var active = await conn.Table<FocusBulletPoint>()
                .Where(b => b.Username == _auth.CurrentUsername && b.Status == "active")
                .OrderBy(b => b.SortOrder).ToListAsync();
            _points = active;

            _bulletsList.Children.Clear();
            if (active.Count == 0)
                _bulletsList.Children.Add((new Label { Text = "No focus points yet. Add what you are currently focusing on.", FontSize = 13, FontAttributes = FontAttributes.Italic }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2, classifyPageText: true));
            for (int i = 0; i < active.Count; i++)
                _bulletsList.Children.Add(BuildBulletCard(active[i], i, active.Count, false, linkedIds.Contains(active[i].Id)));

            _archivedList.Children.Clear();
            _archivedList.IsVisible = _showArchived;
            if (!_showArchived) return;

            var archived = await conn.Table<FocusBulletPoint>()
                .Where(b => b.Username == _auth.CurrentUsername && b.Status == "archived")
                .OrderByDescending(b => b.ArchivedAt).ToListAsync();
            if (archived.Count > 0)
            {
                _archivedList.Children.Add((new Label { Text = $"Archived ({archived.Count})", FontSize = 14, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText1, classifyPageText: true));
                foreach (var bullet in archived)
                    _archivedList.Children.Add(BuildBulletCard(bullet, -1, -1, true, linkedIds.Contains(bullet.Id)));
            }
        }
        catch (SQLite.SQLiteException ex) when (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            _bulletsList.Children.Clear();
            _bulletsList.Children.Add((new Label
            {
                Text = "Focus Context has not been synced to this device yet.",
                FontSize = 13,
                FontAttributes = FontAttributes.Italic
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2, classifyPageText: true));
            _archivedList.Children.Clear();
            _archivedList.IsVisible = false;
        }
    }

    private Frame BuildBulletCard(FocusBulletPoint bullet, int index, int total, bool isArchived, bool linked)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(30) },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };

        if (!isArchived)
        {
            var orderLabel = (new Label { Text = $"{index + 1}.", FontSize = 14, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText1, classifyPageText: true);
            Grid.SetColumn(orderLabel, 0);
            row.Children.Add(orderLabel);
        }

        var textLabel = (new Label { Text = bullet.Text, FontSize = 13, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }).ThemeColor(Label.TextColorProperty, isArchived ? ThemeKey.CardText3 : ThemeKey.CardText1, ThemeKey.PageText2, classifyPageText: true);
        if (linked) textLabel.Text += "  · also in Context Game";
        Grid.SetColumn(textLabel, 1);
        row.Children.Add(textLabel);
        var actions = new HorizontalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };

        if (!_db.IsReadOnly && !isArchived)
        {
            if (index > 0)
            {
                var up = ActionButton("\u25B2", ThemeKey.HighlightVioletText);
                up.Clicked += async (_, _) => await MoveBulletAsync(bullet, -1);
                actions.Children.Add(up);
            }
            if (index < total - 1)
            {
                var down = ActionButton("\u25BC", ThemeKey.HighlightVioletText);
                down.Clicked += async (_, _) => await MoveBulletAsync(bullet, 1);
                actions.Children.Add(down);
            }

            var edit = ActionButton("\u270F\uFE0F", ThemeKey.ButtonPrimaryBackground);
            edit.Clicked += async (_, _) =>
            {
                var text = await ShowMultilineEditorAsync("Edit point", "Update this point:", bullet.Text);
                if (string.IsNullOrWhiteSpace(text)) return;
                bullet.Text = text.Trim();
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(bullet);
                await LoadBulletsAsync();
            };
            actions.Children.Add(edit);

            var archive = ActionButton("\U0001F4E6", ThemeKey.CardText3);
            archive.Clicked += async (_, _) =>
            {
                bullet.Status = "archived";
                bullet.ArchivedAt = DateTime.UtcNow;
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(bullet);
                await LoadBulletsAsync();
            };
            actions.Children.Add(archive);
        }
        else if (!_db.IsReadOnly)
        {
            var restore = ActionButton("\u267B\uFE0F", ThemeKey.SuccessButtonBackground);
            restore.Clicked += async (_, _) =>
            {
                bullet.Status = "active";
                bullet.ArchivedAt = null;
                var conn = await _db.GetConnectionAsync();
                var last = await conn.Table<FocusBulletPoint>().Where(b => b.Username == _auth.CurrentUsername && b.Status == "active").OrderByDescending(b => b.SortOrder).FirstOrDefaultAsync();
                bullet.SortOrder = (last?.SortOrder ?? 0) + 1;
                await conn.UpdateAsync(bullet);
                await LoadBulletsAsync();
            };
            actions.Children.Add(restore);

            var delete = ActionButton("\U0001F5D1", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) =>
            {
                if (!await DisplayAlert("Delete?", "Permanently delete this point?", "Delete", "Cancel")) return;
                var conn = await _db.GetConnectionAsync();
                await conn.DeleteAsync(bullet);
                await LoadBulletsAsync();
            };
            actions.Children.Add(delete);
        }

        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return (new Frame { Padding = 12, CornerRadius = 8, HasShadow = false, Content = row }).ThemeColor(VisualElement.BackgroundColorProperty, isArchived ? ThemeKey.SecondarySurface : ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
    }

    private static Button ActionButton(string text, ThemeKey color) => (new Button(){
        Text = text,
        BackgroundColor = Colors.Transparent,
        WidthRequest = 28,
        HeightRequest = 28,
        Padding = 0,
        FontSize = 10
    }).ThemeColor(Button.TextColorProperty, color);

    private async Task AddBulletAsync()
    {
        var text = await ShowMultilineEditorAsync("New Focus Point", "What are you focusing on?");
        if (string.IsNullOrWhiteSpace(text)) return;
        var current = await _service.GetPointsOrEmptyAsync(_auth.CurrentUsername);
        var game = await LinkedGameAsync();
        var selected = await FocusReviewPage.ShowAsync(Navigation, _auth.CurrentUsername, current,
            [new FocusReviewItem { Action = FocusReviewAction.Add, Text = text.Trim(),
                AfterId = current.LastOrDefault()?.Id ?? 0 }], game?.DisplayName);
        if (selected == null) return;
        await FocusPlacementFlow.ApplyAsync(_auth.CurrentUsername, selected, _db,
            Handler!.MauiContext!.Services.GetRequiredService<CompanionService>(), game);
        await LoadBulletsAsync();
    }

    private async Task<Game?> LinkedGameAsync()
    {
        var games = Handler?.MauiContext?.Services.GetService<GameService>();
        if (games == null) return null;
        var id = FocusPlacementFlow.LinkedGameId(_auth.CurrentUsername);
        return (await games.GetGamesAsync(_auth.CurrentUsername))
            .FirstOrDefault(game => game.GameId == id);
    }

    private async Task ChooseLinkedGameAsync()
    {
        var games = Handler?.MauiContext?.Services.GetService<GameService>();
        if (games == null) return;
        var choices = await games.GetGamesAsync(_auth.CurrentUsername);
        var selected = await DisplayActionSheet("Linked game", "Cancel", null,
            new[] { "None" }.Concat(choices.Select(game => game.DisplayName)).ToArray());
        if (selected == null || selected == "Cancel") return;
        var game = choices.FirstOrDefault(game => game.DisplayName == selected);
        FocusPlacementFlow.SetLinkedGameId(_auth.CurrentUsername, game?.GameId ?? "");
        await LoadBulletsAsync();
    }

    private async Task MoveBulletAsync(FocusBulletPoint bullet, int direction)
    {
        var conn = await _db.GetConnectionAsync();
        var active = await conn.Table<FocusBulletPoint>().Where(b => b.Username == _auth.CurrentUsername && b.Status == "active").OrderBy(b => b.SortOrder).ToListAsync();
        int index = active.FindIndex(b => b.Id == bullet.Id);
        int newIndex = index + direction;
        if (index < 0 || newIndex < 0 || newIndex >= active.Count) return;
        (active[index].SortOrder, active[newIndex].SortOrder) = (active[newIndex].SortOrder, active[index].SortOrder);
        await conn.UpdateAsync(active[index]);
        await conn.UpdateAsync(active[newIndex]);
        await LoadBulletsAsync();
    }

    private async Task ExportForLlmAsync()
    {
        var bullets = await _service.GetPointsOrEmptyAsync(_auth.CurrentUsername);
        var challenge = await _challengeService.GetActiveChallengeAsync(_auth.CurrentUsername);
        var sb = new System.Text.StringBuilder();
        sb.Append(FocusContextService.BuildLlmContextSection(
            bullets,
            includeEmptyState: true));

        if (challenge != null)
        {
            sb.AppendLine($"WEEKLY FOCUS CATEGORY: {challenge.FocusCategory}");
            sb.AppendLine($"ALLOWANCE: {challenge.CurrentAllowance}/wk");
            sb.AppendLine($"STREAK: {challenge.SuccessStreak} weeks");
            sb.AppendLine();
            var commitments = await _challengeService.GetCurrentWeekCommitmentsAsync(challenge.Id);
            var allTasks = await _tasks.GetActiveTasksAsync(_auth.CurrentUsername);
            var focusTasks = allTasks.Where(t => string.Equals(t.Category, challenge.FocusCategory, StringComparison.OrdinalIgnoreCase)).OrderByDescending(t => t.Priority).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
            var committedIds = commitments.Select(c => c.TaskId).ToHashSet();
            sb.AppendLine($"FOCUS TASKS ({focusTasks.Count} in {challenge.FocusCategory}):");
            sb.AppendLine();
            foreach (var task in focusTasks)
            {
                string p = task.Priority.ToString();
                string committed = committedIds.Contains(task.Id) ? " [COMMITTED THIS WEEK]" : "";
                string top = task.IsTopCandidate ? " \u2B50" : "";
                string notes = string.IsNullOrWhiteSpace(task.Notes) ? "" : $" | Notes: {task.Notes.Trim()}";
                string brief = string.IsNullOrWhiteSpace(task.Brief) ? "" :
                    $" | Brief: {task.Brief.ReplaceLineEndings(" ").Trim()}";
                sb.AppendLine($"- [{p}]{top}{committed} {task.Title}{brief}{notes}");
            }

            var freeTasks = allTasks
                .Where(t =>
                    !string.Equals(
                        t.Category,
                        challenge.FocusCategory,
                        StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t => t.Priority)
                .ToList();

            bool includeFree = await DisplayAlert(
                "Include Free Tasks?",
                $"Quota: {challenge.FocusSlotsRequired} focus slots + {challenge.NonFocusSlotsAllowed} free slots this week.\n\nInclude free tasks in export?",
                "Yes",
                "No");

            if (includeFree && freeTasks.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(
                    $"FREE TASKS ({freeTasks.Count}, quota: {challenge.NonFocusSlotsAllowed} slots):");
                foreach (var task in freeTasks)
                {
                    string p = task.Priority.ToString();
                    string brief = string.IsNullOrWhiteSpace(task.Brief) ? "" :
                        $" | Brief: {task.Brief.ReplaceLineEndings(" ").Trim()}";
                    sb.AppendLine($"- [{p}] {task.Title} ({task.Category}){brief}");
                }
            }
        }
        else sb.AppendLine("No active weekly challenge.");

        sb.AppendLine();
        sb.AppendLine("Based on my focus context and available tasks, help me decide what to prioritize this week.");

        bool attachHistory = await DisplayAlert(
            "Attach History?",
            "Include focus task history in the export?",
            "Yes",
            "No");
        if (attachHistory)
        {
            string? rangeText = await ShowMultilineEditorAsync(
                "History Range", "How many days back?", "30");

            int daysBack = 30;
            if (!string.IsNullOrWhiteSpace(rangeText) &&
                int.TryParse(rangeText, out int parsedDays) &&
                parsedDays > 0)
            {
                daysBack = parsedDays;
            }

            var cutoff = DateTime.UtcNow.AddDays(-daysBack);
            var challenges = await _challengeService.GetChallengeHistoryAsync(
                _auth.CurrentUsername,
                52);
            var recentChallenges = challenges
                .Where(item => item.StartedAt >= cutoff)
                .OrderBy(item => item.StartedAt)
                .ToList();

            if (recentChallenges.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"FOCUS HISTORY (last {daysBack} days, {recentChallenges.Count} weeks):");
                sb.AppendLine();

                var historyTasks = (await _tasks.GetActiveTasksAsync(_auth.CurrentUsername))
                    .Concat(await _tasks.GetCompletedTasksAsync(_auth.CurrentUsername))
                    .GroupBy(item => item.Id)
                    .ToDictionary(group => group.Key, group => group.First());

                foreach (var historyChallenge in recentChallenges)
                {
                    string date = historyChallenge.StartedAt.ToLocalTime().ToString("MMM dd");
                    sb.AppendLine($"Week of {date}: {historyChallenge.FocusCategory} | Allowance: {historyChallenge.CurrentAllowance} | Streak: {historyChallenge.SuccessStreak}");

                    var historyCommitments = await _challengeService.GetCurrentWeekCommitmentsAsync(historyChallenge.Id);
                    foreach (var commitment in historyCommitments)
                    {
                        historyTasks.TryGetValue(commitment.TaskId, out var historyTask);
                        string title = historyTask?.Title ?? $"Task #{commitment.TaskId}";
                        string status = commitment.IsCompleted ? "DONE" : "OPEN";
                        string type = commitment.IsFocusTask ? "Focus" : "Free";
                        sb.AppendLine($"  [{status}] [{type}] {title}");
                    }

                    foreach (var edit in WeeklyChallengeService.ParseManualEdits(historyChallenge.ManualEditsJson))
                    {
                        string reason = string.IsNullOrWhiteSpace(edit.Reason) ? "" : $" {edit.Reason}";
                        sb.AppendLine($"  [MANUAL] {edit.Field}: {edit.OldValue}->{edit.NewValue}{reason}");
                    }

                    sb.AppendLine();
                }
            }
        }

        await Clipboard.SetTextAsync(sb.ToString());
        await DisplayAlert("Exported", $"Copied to clipboard:\n\n{bullets.Count} focus points\n{(challenge != null ? $"Focus tasks from {challenge.FocusCategory}" : "No active challenge")}", "OK");
    }

    private async Task UpdateFromConversationAsync()
    {
        // Step 1: paste conversation
        var conversation = await ShowMultilineEditorAsync(
            "Paste Conversation",
            "Paste your LLM conversation transcript here:");
        if (string.IsNullOrWhiteSpace(conversation)) return;

        // Step 2: build and copy the update prompt
        var prompt = BuildUpdatePrompt(conversation);
        await Clipboard.SetTextAsync(prompt);

        await DisplayAlert("Prompt Copied",
            "The update analysis prompt has been copied to clipboard.\n\n" +
            "Paste it into your LLM, then come back and tap " +
            "'Paste LLM Update Response'.",
            "OK");

        // Step 3: paste LLM response
        var response = await ShowMultilineEditorAsync(
            "Paste LLM Update Response",
            "Paste the LLM's structured update response here:");
        if (string.IsNullOrWhiteSpace(response)) return;

        // Step 4: parse response
        var parsed = ParseUpdateResponse(response.Trim());
        if (parsed.AddPoints.Count == 0 &&
            parsed.MovePoints.Count == 0 &&
            parsed.ArchivePoints.Count == 0)
        {
            await DisplayAlert("Parse Failed",
                "Could not find any focusUpdate entries in the response. " +
                "Make sure the LLM returned the exact format requested.",
                "OK");
            return;
        }

        // Step 5: show review UI
        await ShowUpdateReviewAsync(parsed);
    }

    private string BuildUpdatePrompt(string conversation)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("You are analyzing a conversation to suggest updates " +
            "to a prioritized focus context list. The list represents the " +
            "user's current strategic context, priorities, and constraints " +
            "in order of importance.");
        sb.AppendLine();
        sb.AppendLine("CURRENT FOCUS CONTEXT POINTS (in priority order):");
        foreach (var p in _points)
            sb.AppendLine($"[ID:{p.Id}] Position {p.SortOrder}: {p.Text}");
        sb.AppendLine();
        sb.AppendLine("CONVERSATION TO ANALYZE:");
        sb.AppendLine(conversation);
        sb.AppendLine();
        sb.AppendLine("Based on the conversation, suggest:");
        sb.AppendLine("1. New points to add (with suggested insertion position)");
        sb.AppendLine("2. Existing points to move to a different position " +
            "(reprioritize)");
        sb.AppendLine("3. Existing points to archive (no longer relevant)");
        sb.AppendLine();
        sb.AppendLine("Return ONLY C#-parseable output in exactly this format. " +
            "Number each suggestion starting from 1. " +
            "Omit any section that has no suggestions:");
        sb.AppendLine();
        sb.AppendLine("// New points to add:");
        sb.AppendLine("focusUpdate.AddPoint[1].Position = <position_number>;");
        sb.AppendLine("focusUpdate.AddPoint[1].Text = \"<point_text>\";");
        sb.AppendLine();
        sb.AppendLine("// Points to move (reprioritize):");
        sb.AppendLine("focusUpdate.MovePoint[1].Id = <existing_point_id>;");
        sb.AppendLine("focusUpdate.MovePoint[1].NewPosition = <new_position>;");
        sb.AppendLine("focusUpdate.MovePoint[1].Reason = \"<brief reason>\";");
        sb.AppendLine();
        sb.AppendLine("// Points to archive:");
        sb.AppendLine("focusUpdate.ArchivePoint[1].Id = <existing_point_id>;");
        sb.AppendLine("focusUpdate.ArchivePoint[1].Reason = \"<brief reason>\";");
        return sb.ToString();
    }

    private record AddPointSuggestion(int Position, string Text);
    private record MovePointSuggestion(int Id, int NewPosition, string Reason);
    private record ArchivePointSuggestion(int Id, string Reason);
    private record UpdateSuggestions(
        List<AddPointSuggestion> AddPoints,
        List<MovePointSuggestion> MovePoints,
        List<ArchivePointSuggestion> ArchivePoints);

    private static UpdateSuggestions ParseUpdateResponse(string response)
    {
        var addPoints = new List<AddPointSuggestion>();
        var movePoints = new List<MovePointSuggestion>();
        var archivePoints = new List<ArchivePointSuggestion>();

        // Parse AddPoints
        int idx = 1;
        while (true)
        {
            var posKey = $"focusUpdate.AddPoint[{idx}].Position";
            var textKey = $"focusUpdate.AddPoint[{idx}].Text";
            var posLine = FindValue(response, posKey);
            var textLine = FindQuotedValue(response, textKey);
            if (posLine == null && textLine == null) break;
            if (int.TryParse(posLine?.Trim(), out int pos) &&
                textLine != null)
                addPoints.Add(new AddPointSuggestion(pos, textLine));
            idx++;
        }

        // Parse MovePoints
        idx = 1;
        while (true)
        {
            var idKey = $"focusUpdate.MovePoint[{idx}].Id";
            var posKey = $"focusUpdate.MovePoint[{idx}].NewPosition";
            var reasonKey = $"focusUpdate.MovePoint[{idx}].Reason";
            var idVal = FindValue(response, idKey);
            var posVal = FindValue(response, posKey);
            var reasonVal = FindQuotedValue(response, reasonKey);
            if (idVal == null && posVal == null) break;
            if (int.TryParse(idVal?.Trim(), out int id) &&
                int.TryParse(posVal?.Trim(), out int newPos))
                movePoints.Add(new MovePointSuggestion(
                    id, newPos, reasonVal ?? ""));
            idx++;
        }

        // Parse ArchivePoints
        idx = 1;
        while (true)
        {
            var idKey = $"focusUpdate.ArchivePoint[{idx}].Id";
            var reasonKey = $"focusUpdate.ArchivePoint[{idx}].Reason";
            var idVal = FindValue(response, idKey);
            var reasonVal = FindQuotedValue(response, reasonKey);
            if (idVal == null) break;
            if (int.TryParse(idVal?.Trim(), out int id))
                archivePoints.Add(new ArchivePointSuggestion(
                    id, reasonVal ?? ""));
            idx++;
        }

        return new UpdateSuggestions(addPoints, movePoints, archivePoints);
    }

    private static string? FindValue(string response, string key)
    {
        var idx = response.IndexOf(key,
            StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var eqIdx = response.IndexOf('=', idx);
        if (eqIdx < 0) return null;
        var semi = response.IndexOf(';', eqIdx);
        return semi >= 0
            ? response[(eqIdx + 1)..semi].Trim()
            : response[(eqIdx + 1)..].Trim();
    }

    private static string? FindQuotedValue(string response, string key)
    {
        var idx = response.IndexOf(key,
            StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var eqIdx = response.IndexOf('=', idx);
        if (eqIdx < 0) return null;
        var rest = response[(eqIdx + 1)..].TrimStart();
        if (!rest.StartsWith('"')) return null;
        int end = 1;
        while (end < rest.Length)
        {
            if (rest[end] == '"' && rest[end - 1] != '\\') break;
            end++;
        }
        return end < rest.Length
            ? rest[1..end].Replace("\\\"", "\"").Trim()
            : null;
    }

    private async Task ShowUpdateReviewAsync(UpdateSuggestions suggestions)
    {
        var current = await _service.GetPointsOrEmptyAsync(_auth.CurrentUsername);
        int Anchor(int position) => position <= 1 ? 0 :
            current.ElementAtOrDefault(Math.Min(position - 2, current.Count - 1))?.Id ?? 0;
        int MoveAnchor(int pointId, int position)
        {
            var others = current.Where(point => point.Id != pointId).ToList();
            return position <= 1 ? 0 :
                others.ElementAtOrDefault(Math.Min(position - 2, others.Count - 1))?.Id ?? 0;
        }
        var items = suggestions.AddPoints.Select(add => new FocusReviewItem
            { Action = FocusReviewAction.Add, Text = add.Text, AfterId = Anchor(add.Position) })
            .Concat(suggestions.MovePoints.Where(move => current.Any(point => point.Id == move.Id))
                .Select(move => new FocusReviewItem { Action = FocusReviewAction.Move,
                    PointId = move.Id, AfterId = MoveAnchor(move.Id, move.NewPosition),
                    Description = $"{current.First(point => point.Id == move.Id).Text}\nReason: {move.Reason}" }))
            .Concat(suggestions.ArchivePoints.Where(archive => current.Any(point => point.Id == archive.Id))
                .Select(archive => new FocusReviewItem { Action = FocusReviewAction.Archive,
                    PointId = archive.Id,
                    Description = $"{current.First(point => point.Id == archive.Id).Text}\nReason: {archive.Reason}" }))
            .ToList();
        var game = await LinkedGameAsync();
        var selected = await FocusReviewPage.ShowAsync(Navigation, _auth.CurrentUsername, current,
            items, game?.DisplayName);
        if (selected == null) return;
        await FocusPlacementFlow.ApplyAsync(_auth.CurrentUsername, selected, _db,
            Handler!.MauiContext!.Services.GetRequiredService<CompanionService>(), game);
        await LoadBulletsAsync();
        await DisplayAlert("Update Complete", $"Applied {selected.Count} selected changes.", "OK");
    }

    private async Task<string> ShowMultilineEditorAsync(
        string title, string message, string initial = "")
    {
        var tcs = new TaskCompletionSource<string>();
        var editorPage = (new ContentPage
        {
            Title = title
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface);
        var editor = (new Editor
        {
            Placeholder = "Paste here...",
            Text = initial,
            HeightRequest = 300,
            AutoSize = EditorAutoSizeOption.TextChanges,
            FontSize = 13,
            Margin = new Thickness(16)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        var confirmBtn = (new Button
        {
            Text = "Done",
            CornerRadius = 8,
            Margin = new Thickness(16, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        confirmBtn.Clicked += async (_, _) =>
        {
            tcs.TrySetResult(editor.Text ?? "");
            await Navigation.PopAsync();
        };
        editorPage.Disappearing += (_, _) => tcs.TrySetResult("");
        editorPage.Content = new VerticalStackLayout
        {
            Spacing = 12,
            Padding = 8,
            Children =
            {
                (new Label
                {
                    Text = message,
                    FontSize = 13,
                    Margin = new Thickness(16, 16, 16, 0),
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true),
                editor,
                confirmBtn
            }
        };
        await Navigation.PushAsync(editorPage);
        return await tcs.Task;
    }
}
