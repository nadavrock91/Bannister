using Bannister.Models;
using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Storage;
using System.Text;

namespace Bannister.Views;

public static class ContextGameQuickInterview
{
    private static string Scope(Game target) => $"Game: {target.DisplayName}";
    private const string PasteConversation = "Paste Conversation";
    private const string PasteResult = "Paste Extraction Result";
    private const string CopyInterview = "Copy Interview Prompt Again";
    private const string CopyExtraction = "Copy Extraction Prompt Again";

    // Only the interview ID lives in preferences. History owns the transcript and completion state.
    private static string Key(string username, string gameId) =>
        $"context.interview.game.{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(gameId)}";

    public static bool HasPending(Game game) => Preferences.Default.Get(Key(game.Username, game.GameId), 0) > 0;
    public static bool HasPending(EscalationLevelCap cap) =>
        Preferences.Default.Get(Key(cap.Username, cap.GameId), 0) > 0 ||
        Preferences.Default.Get(LegacyKey(cap), 0) > 0;

    private static string LegacyKey(EscalationLevelCap cap) =>
        $"context.interview.{Uri.EscapeDataString(cap.Username)}:{Uri.EscapeDataString(cap.GameId)}:{cap.Level}";

    public static Task<bool> ShowAsync(ModeThemedPage page, Game game,
        Action<string>? onPromptCopied = null) => ShowAsync(page, game.Username, game.GameId, onPromptCopied);

    /// <summary>Run one interaction. Returns true only after the user applies a reviewed extraction.</summary>
    public static Task<bool> ShowAsync(ModeThemedPage page, EscalationLevelCap cap,
        Action<string>? onPromptCopied = null)
    {
        string key = Key(cap.Username, cap.GameId);
        string oldKey = LegacyKey(cap);
        if (Preferences.Default.Get(key, 0) == 0 && Preferences.Default.Get(oldKey, 0) is int oldId && oldId > 0)
            Preferences.Default.Set(key, oldId);
        Preferences.Default.Remove(oldKey);
        return ShowAsync(page, cap.Username, cap.GameId, onPromptCopied);
    }

    private static async Task<bool> ShowAsync(ModeThemedPage page, string username, string gameId,
        Action<string>? onPromptCopied)
    {
        try
        {
            return await RunStepAsync(page, username, gameId, onPromptCopied);
        }
        catch (Exception ex)
        {
            await NoticeAsync(page, "Quick Interview", ex.Message);
            return false;
        }
    }

    private static async Task<bool> RunStepAsync(ModeThemedPage page, string username, string gameId,
        Action<string>? onPromptCopied)
    {
        var services = page.Handler?.MauiContext?.Services
            ?? throw new InvalidOperationException("Open the interview from an active page.");
        var service = services.GetRequiredService<CompanionService>();
        var games = services.GetRequiredService<GameService>();
        var privacy = services.GetRequiredService<PrivacyModeService>();
        bool readOnly = services.GetRequiredService<DatabaseService>().IsReadOnly;
        string key = Key(username, gameId);
        var allGames = (await games.GetGamesAsync(username))
            .Concat(await games.GetInactiveGamesAsync(username))
            .DistinctBy(game => game.GameId, StringComparer.OrdinalIgnoreCase)
            .OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var target = allGames.FirstOrDefault(game =>
            string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("The interview game could not be found.");
        var persona = (await service.EnsureSinglePersonaAsync(username)).Persona;
        int id = Preferences.Default.Get(key, 0);
        CompanionInterview? interview = null;
        if (id > 0)
        {
            interview = (await service.GetInterviewsAsync(username, persona.Id))
                .FirstOrDefault(item => item.Id == id && !item.ExpAwarded && string.IsNullOrWhiteSpace(item.Notes));
            if (interview == null) Preferences.Default.Remove(key);
        }

        string? action;
        string focusText = DeviceLocalTextStore.Get(key + ".focus");
        if (interview == null)
        {
            var questions = (new Editor
            {
                Keyboard = Keyboard.Numeric, Text = persona.DefaultQuestionCount.ToString(), HeightRequest = 55
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
              .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
            var focus = (new Editor { Placeholder = "e.g. my morning routine", Text = focusText,
                HeightRequest = 75 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText);
            var inputs = new VerticalStackLayout { Spacing = 6,
                Children = { questions, Text("Focus (optional)"), focus } };
            int count;
            do
            {
                if (await ChooseAsync(page, "Step 1 of 3 · Copy Interview Prompt",
                    $"Have your LLM interview you about {target.DisplayName}.\n2. Save the conversation and copy the extraction prompt.\n3. Paste the result and review changes.\n\nNumber of questions (1–50)",
                    inputs, "Copy Prompt") == null) return false;
                if (int.TryParse((questions.Text ?? "").ReplaceLineEndings("\n"), out count) && count is >= 1 and <= 50) break;
                await NoticeAsync(page, "Invalid Number of Questions", "Enter a whole number from 1 to 50.");
            } while (true);
            focusText = (focus.Text ?? "").ReplaceLineEndings("\n").Trim();
            interview = new CompanionInterview
            {
                Username = username, CompanionId = persona.Id, QuestionCount = count, StartedAt = DateTime.UtcNow
            };
            if (!readOnly)
            {
                await service.SaveInterviewAsync(interview);
                Preferences.Default.Set(key, interview.Id);
                DeviceLocalTextStore.Set(key + ".focus", focusText);
            }
            action = CopyInterview;
        }
        else
        {
            action = string.IsNullOrWhiteSpace(interview.Transcript)
                ? await ChooseAsync(page, "Continue Interview · Step 2 of 3 · Save Conversation",
                    $"Continue the {interview.QuestionCount}-question interview for {target.DisplayName}. Paste the complete conversation to save it and copy the extraction prompt.",
                    null, PasteConversation, CopyInterview)
                : await ChooseAsync(page, "Continue Interview · Step 3 of 3 · Review Extraction",
                    $"Conversation saved. Paste the extraction result to review changes. New points will be assigned to {target.DisplayName}.",
                    null, PasteResult, CopyExtraction, "Replace Conversation");
        }

        switch (action)
        {
            case CopyInterview:
                var mode = privacy.GetDisplayMode(username);
                var byId = allGames.ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
                var sameVisibilityIds = GameDisplayRules.Apply(allGames, mode)
                    .Where(game => game.GameVisibility == target.GameVisibility)
                    .Select(game => game.GameId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var prompt = await service.BuildInterviewPromptAsync(username, persona, interview.QuestionCount,
                    Scope(target), allGames, mode,
                    point => point.GameId != null && sameVisibilityIds.Contains(point.GameId) &&
                        CompanionService.GetEffectiveVisibility(point, byId) == target.GameVisibility);
                var expandedPrompt = await ExpandPromptAsync(services, service, persona, target, prompt.Prompt, focusText);
                if (await ClipboardFeedback.CopyAsync(page, expandedPrompt, "Interview prompt copied to clipboard."))
                    onPromptCopied?.Invoke("Interview prompt copied. Run it in your LLM, then click Continue interview to paste the conversation."
                        + (readOnly ? " Save and extraction are available on the primary device." : "")
                        + OmittedPointsNote(prompt.OmittedPointCount));
                else
                    onPromptCopied?.Invoke("Could not copy the interview prompt. Click Continue interview and try again.");
                return false;

            case PasteConversation:
            case "Replace Conversation":
                var transcript = await LlmTableImportFlow.ShowPasteOverlayAsync(page,
                    "Step 2 of 3 · " + action, "Paste the complete interview transcript.", "Save and Copy Extraction Prompt");
                if (string.IsNullOrWhiteSpace(transcript)) return false;
                EnsureWritable(page);
                if (string.IsNullOrWhiteSpace(interview.Transcript) && interview.VisibilityMode == null)
                    interview.VisibilityMode = privacy.GetDisplayMode(username).ToString();
                interview.Transcript = transcript.Trim();
                await service.SaveInterviewAsync(interview);
                await TryLogAsync(page, service, persona, interview, target);
                goto case CopyExtraction;

            case CopyExtraction:
                var (visible, omitted) = await TargetPointsAsync(service, privacy, interview, target);
                if (await ClipboardFeedback.CopyAsync(page,
                    CompanionService.BuildExtractionPrompt(persona, interview, visible, [target]),
                    "Extraction prompt copied to clipboard."))
                    onPromptCopied?.Invoke("Extraction prompt copied. Run it in your LLM, then click Continue interview to paste the extraction answer."
                        + OmittedPointsNote(omitted));
                else
                    onPromptCopied?.Invoke("Could not copy the extraction prompt. Click Continue interview and try again.");
                return false;

            case PasteResult:
                return await ReviewAsync(page, service, privacy, persona, interview, target, key);
            default:
                return false;
        }
    }

    private static async Task<(List<CompanionDataPoint> Visible, int Omitted)> TargetPointsAsync(
        CompanionService service, PrivacyModeService privacy, CompanionInterview interview, Game target)
    {
        var points = await service.GetPointsAsync(interview.Username, interview.CompanionId);
        var games = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase) { [target.GameId] = target };
        var mode = privacy.GetDisplayMode(interview.Username);
        var scoped = points.Where(point =>
            string.Equals(point.GameId, target.GameId, StringComparison.OrdinalIgnoreCase)).ToList();
        var visible = scoped.Where(point =>
            CompanionService.IsVisibleInDisplayMode(point, games, mode) &&
            CompanionService.GetEffectiveVisibility(point, games) == target.GameVisibility).ToList();
        return (visible, scoped.Count - visible.Count);
    }

    private static async Task<string> ExpandPromptAsync(IServiceProvider services,
        CompanionService companion, Companion persona, Game target, string basePrompt, string focus)
    {
        var privacy = services.GetRequiredService<PrivacyModeService>();
        var current = new CompanionInterview { Username = target.Username, CompanionId = persona.Id };
        var (points, _) = await TargetPointsAsync(companion, privacy, current, target);
        var context = new StringBuilder();
        context.AppendLine("GAME-SPECIFIC FOLLOW-UP:");
        context.AppendLine($"Interview only about {target.DisplayName}. Treat the data points above as existing knowledge, not as questions to repeat.");
        if (points.Count > 0)
        {
            context.AppendLine("Expand what is already known: avoid asking for facts already stated; probe gaps, contradictions, outdated points, and what has changed recently.");
            context.AppendLine("Ask for concrete examples and explore what now differs from the existing points.");
        }
        if (!string.IsNullOrWhiteSpace(focus))
            context.AppendLine($"Optional focus: {focus}. Give this topic priority while still following the interview rules.");

        var level = (await services.GetRequiredService<ExpService>()
            .GetProgressAsync(target.Username, target.GameId)).level;
        context.AppendLine($"Current game level: {level}.");
        var tiers = await services.GetRequiredService<LevelMeaningService>()
            .GetTiersAsync(target.Username, target.GameId);
        var currentTier = tiers.Where(tier => tier.StartLevel <= level)
            .OrderByDescending(tier => tier.StartLevel).FirstOrDefault();
        var nextTier = tiers.Where(tier => tier.StartLevel > level)
            .OrderBy(tier => tier.StartLevel).FirstOrDefault();
        if (currentTier != null)
            context.AppendLine($"Current ladder tier: Lv {currentTier.StartLevel} {currentTier.Title}. {currentTier.InRealLife}");
        if (nextTier != null)
            context.AppendLine($"Next ladder tier: Lv {nextTier.StartLevel} {nextTier.Title}. {nextTier.InRealLife}");
        var activities = (await services.GetRequiredService<ActivityService>()
            .GetActivitiesAsync(target.Username, target.GameId))
            .Where(activity => activity.IsActive).ToList();
        if (activities.Count > 0)
            context.AppendLine("Active activities: " + string.Join("; ", activities.Select(activity => activity.Name)) + ".");
        var caps = (await services.GetRequiredService<EscalationCapService>()
            .GetCapsAsync(target.Username, target.GameId))
            .Where(cap => cap.LiftedAt == null && cap.Level >= level)
            .OrderBy(cap => cap.Level).ToList();
        foreach (var cap in caps.Take(2))
        {
            string requirement = cap.RequirementType == LevelCapRequirementType.UnlockOnce
                ? cap.Condition
                : activities.FirstOrDefault(activity => activity.Id == cap.TargetActivityId)?.Name ?? cap.Condition;
            context.AppendLine($"Upcoming escalation cap: Lv {cap.Level}, {cap.RequirementType}, {requirement}, target {cap.RequiredAmount}.");
        }
        if (activities.Count > 0 || currentTier != null || nextTier != null || caps.Count > 0)
            context.AppendLine("Go deeper on the activities, current and next ladder tiers, and the escalation cap where relevant. Ask how these play out in real life.");
        context.AppendLine();
        return basePrompt.Replace("Begin the interview now with your first question.",
            context + "Begin the interview now with your first question.", StringComparison.Ordinal);
    }

    private static async Task<bool> ReviewAsync(ModeThemedPage page, CompanionService service, PrivacyModeService privacy,
        Companion persona, CompanionInterview interview, Game target, string key)
    {
        var response = await LlmTableImportFlow.ShowPasteOverlayAsync(page,
            "Step 3 of 3 · " + PasteResult, "Paste the structured extraction result.", "Review");
        if (string.IsNullOrWhiteSpace(response)) return false;
        var extraction = CompanionService.ParseExtraction(response.ReplaceLineEndings("\n"));
        var (points, _) = await TargetPointsAsync(service, privacy, interview, target);
        var byId = points.ToDictionary(point => point.Id);
        int skipped = extraction.Priorities.RemoveAll(x => !byId.ContainsKey(x.PointId))
            + extraction.Archives.RemoveAll(x => !byId.ContainsKey(x.PointId))
            + extraction.Updates.RemoveAll(x => !byId.ContainsKey(x.PointId));
        if (skipped > 0)
            extraction.Warnings.Add($"Skipped {skipped} changes outside the visible active points for {target.DisplayName}.");
        if (extraction.Adds.Count + extraction.Priorities.Count + extraction.Archives.Count + extraction.Updates.Count == 0)
        {
            string details = string.Join("\n", extraction.SkippedLines.Concat(extraction.Warnings));
            await NoticeAsync(page, "Nothing Recognized",
                $"Nothing recognized in the pasted result\n\n{details}".TrimEnd());
            return false;
        }

        // Show the actual destination before selection, even when the model suggests another game.
        for (int i = 0; i < extraction.Adds.Count; i++)
            extraction.Adds[i] = extraction.Adds[i] with { GameId = target.GameId, GameName = target.DisplayName };

        var review = new VerticalStackLayout { Spacing = 8 };
        var adds = ReviewRows(review, "Add points", extraction.Adds, x =>
            $"P{x.Priority} · {x.GameName} · {x.Category ?? "No category"}\n{x.Text}");
        var priorities = ReviewRows(review, "Priority changes", extraction.Priorities, x =>
            $"Point {x.PointId} → priority {x.Priority}");
        var archives = ReviewRows(review, "Archives", extraction.Archives, x =>
            $"Point {x.PointId} · {x.Reason}");
        var updates = ReviewRows(review, "Updates (unchecked by default)", extraction.Updates, x =>
            $"Update point {x.PointId}\nOld: {byId[x.PointId].Text}\nNew: {x.Text}", false);
        foreach (var warning in extraction.Warnings) review.Children.Add(Text(warning));
        foreach (var line in extraction.SkippedLines) review.Children.Add(Text($"Skipped · {line}"));
        if (await ChooseAsync(page, "Step 3 of 3 · Review Extraction",
            $"New points will be assigned to {target.DisplayName}. Uncheck any changes you want to skip.",
            review, "Apply Selected") == null) return false;

        var selectedAdds = adds();
        var selectedPriorities = priorities();
        var selectedArchives = archives();
        var selectedUpdates = updates();
        if (selectedAdds.Count + selectedPriorities.Count + selectedArchives.Count + selectedUpdates.Count == 0)
            return false;

        // A point can be moved, archived or deleted while the review is open.
        var (current, _) = await TargetPointsAsync(service, privacy, interview, target);
        var allowed = current.Select(point => point.Id).ToHashSet();
        var currentById = current.ToDictionary(point => point.Id);
        if (selectedPriorities.Any(x => !allowed.Contains(x.PointId)) ||
            selectedArchives.Any(x => !allowed.Contains(x.PointId)) ||
            selectedUpdates.Any(x => !allowed.Contains(x.PointId) ||
                !string.Equals(currentById[x.PointId].Text, byId[x.PointId].Text, StringComparison.Ordinal)))
        {
            await NoticeAsync(page, "Review Required",
                $"A selected point is no longer available for {target.DisplayName}. Nothing was applied. Reopen step 3 to review again.");
            return false;
        }
        EnsureWritable(page);
        if (Preferences.Default.Get(key, 0) != interview.Id)
            throw new InvalidOperationException("This quick interview is no longer pending.");
        var applied = await service.ApplyExtractionAsync(interview.Username, persona, interview, Scope(target),
            selectedAdds, selectedPriorities, selectedArchives, selectedUpdates);
        Preferences.Default.Remove(key);
        DeviceLocalTextStore.Remove(key + ".focus");
        await TryLogAsync(page, service, persona, interview, target);

        var summary = $"Added {applied.Added}, reprioritized {applied.Reprioritized}, archived {applied.Archived}, replaced {applied.Updated}";
        if (applied.IdeaLoggingFailures > 0) summary += $", idea logging failures {applied.IdeaLoggingFailures}";
        var messages = applied.Awards.SelectMany(award => new[] { award.FailureReason, award.CapReason })
            .OfType<string>().Distinct();
        await NoticeAsync(page, "Extraction Applied",
            $"{summary}\nEXP awarded: {applied.Awards.Sum(award => award.ExpAwarded)}\n{string.Join("\n", messages)}".TrimEnd());
        await FocusPlacementFlow.OfferAsync(page, interview.Username, applied.NewPointIds);
        return true;
    }

    private static async Task TryLogAsync(ModeThemedPage page, CompanionService service,
        Companion persona, CompanionInterview interview, Game target)
    {
        try
        {
            EnsureWritable(page);
            await service.SaveInterviewIdeaAsync(interview.Username, persona, interview, Scope(target));
        }
        catch
        {
            await NoticeAsync(page, "Idea Logging Warning",
                "The interview was saved, but it could not be logged on the Ideas page.");
        }
    }

    private static void EnsureWritable(ModeThemedPage page)
    {
        var database = page.Handler?.MauiContext?.Services.GetRequiredService<DatabaseService>();
        if (database?.IsReadOnly != false)
            throw new ReadOnlyDatabaseException("Quick interviews are available on the primary device only.");
    }

    private static Func<List<T>> ReviewRows<T>(VerticalStackLayout body, string heading,
        List<T> proposals, Func<T, string> describe, bool checkedByDefault = true)
    {
        var rows = new List<(CheckBox Check, T Proposal)>();
        if (proposals.Count > 0) body.Children.Add(Text(heading, true));
        foreach (var proposal in proposals)
        {
            var check = new CheckBox { IsChecked = checkedByDefault };
            var row = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
                ColumnSpacing = 8
            };
            row.Add(check);
            row.Add(Text(describe(proposal)), 1, 0);
            body.Children.Add(row);
            rows.Add((check, proposal));
        }
        return () => rows.Where(row => row.Check.IsChecked).Select(row => row.Proposal).ToList();
    }

    private static Label Text(string value, bool heading = false) => (new Label
    {
        Text = value, LineBreakMode = LineBreakMode.WordWrap,
        FontAttributes = heading ? FontAttributes.Bold : FontAttributes.None,
        FontSize = heading ? 18 : 14
    }).ThemeColor(Label.TextColorProperty, heading ? ThemeKey.CardText1 : ThemeKey.CardText2);

    private static Task NoticeAsync(ModeThemedPage page, string title, string message) =>
        ChooseAsync(page, title, message, null);

    private static Task<string?> ChooseAsync(ModeThemedPage page, string title, string message,
        View? content, params string[] choices)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 10, Children = { Text(title, true), Text(message) } };
        if (content != null) body.Children.Add(content);
        ViewportPopupHandle? popup = null;

        Button ActionButton(string label, string? result)
        {
            var button = (new Button { Text = label, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(VisualElement.BackgroundColorProperty,
                    result == null ? ThemeKey.SecondaryButtonBackground : ThemeKey.ButtonPrimaryBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) =>
            {
                popup?.Close();
                if (content != null) body.Children.Remove(content);
                completion.TrySetResult(result);
            };
            return button;
        }

        foreach (var choice in choices) body.Children.Add(ActionButton(choice, choice));
        var close = ActionButton(choices.Length == 0 ? "OK" : "Cancel", null);
        popup = ViewportPopup.Show(page, body, close, maximumWidth: 700, maximumHeight: 700);
        return completion.Task;
    }

    private static string OmittedPointsNote(int omitted) => omitted > 0
        ? $"\n\n{omitted} data point{(omitted == 1 ? " was" : "s were")} left out because of the current privacy mode."
        : "\n\nNo data points were left out by the current privacy mode.";
}
