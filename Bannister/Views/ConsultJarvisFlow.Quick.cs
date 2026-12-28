using Bannister.Models;
using Bannister.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Storage;
using System.Text;

namespace Bannister.Views;

public static partial class ConsultJarvisFlow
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
        var redact = await RedactorAsync(page, username);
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
                await ConsultJarvisSessionStore.SaveAsync(username, "context-interview-" + interview.Id,
                    new ConsultJarvisSession { Topic = redact(Scope(target)), Context = redact(focusText),
                        DiscussionPrompt = redact(expandedPrompt), InterviewId = interview.Id });
                if (await ClipboardFeedback.CopyAsync(page, redact(expandedPrompt), "Interview prompt copied to clipboard."))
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
                await Engine(page, username).CaptureConversationAsync(persona, interview, Scope(target), transcript);
                goto case CopyExtraction;

            case CopyExtraction:
                var (visible, omitted) = await TargetPointsAsync(service, privacy, interview, target);
                if (await ClipboardFeedback.CopyAsync(page,
                    redact(CompanionService.BuildExtractionPrompt(persona, interview, visible, [target])),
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
        var response = await PasteAnswerAsync(page, interview.Username, interview);
        if (string.IsNullOrWhiteSpace(response)) return false;
        var options = new ConsultJarvisReviewOptions
        {
            ForceTarget = true, TargetGameId = target.GameId, UpdatesChecked = false, ReadOnly = service.IsReadOnly,
            PointScope = point => point.Status == "active" && point.GameId == target.GameId &&
                CompanionService.GetEffectiveVisibility(point, new Dictionary<string, Game> { [target.GameId] = target }) == target.GameVisibility,
            BeforeApply = () =>
            {
                EnsureWritable(page);
                if (Preferences.Default.Get(key, 0) != interview.Id) throw new InvalidOperationException("This quick interview is no longer pending.");
                return Task.CompletedTask;
            }
        };
        var result = await Engine(page, interview.Username).ReviewAndApplyExtractionAsync(persona, interview, Scope(target), [target], response, options);
        if (result == null) return false;
        Preferences.Default.Remove(key);
        DeviceLocalTextStore.Remove(key + ".focus");
        return true;
    }
    private static void EnsureWritable(ModeThemedPage page)
    {
        var database = page.Handler?.MauiContext?.Services.GetRequiredService<DatabaseService>();
        if (database?.IsReadOnly != false)
            throw new ReadOnlyDatabaseException("Quick interviews are available on the primary device only.");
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
