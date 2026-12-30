using Bannister.Models;
using Bannister.Services;
namespace Bannister.Views;

// Owns the Context Game round trip and the common review/save engine for all callers.
internal sealed class ConsultJarvisEngine(
    ModeThemedPage page, string _username, CompanionService _service, PrivacyModeService _privacyMode,
    Func<Task<List<Game>>> getGames, Func<Task> refresh, Action<CompanionInterview>? select = null,
    Func<Task>? _afterApply = null)
{
    private INavigation Navigation => page.Navigation;
    private CompanionInterview? _selectedInterview { set { if (value != null) select?.Invoke(value); } }
    private Task RefreshAsync() => refresh();
    private Task<List<Game>> GetAllGamesAsync() => getGames();
    private Func<string, string> _redact = text => text;
    private Task DisplayAlert(string title, string message, string accept) => page.DisplayAlert(_redact(title), _redact(message), accept);
    private Task<bool> DisplayAlert(string title, string message, string accept, string cancel) => page.DisplayAlert(_redact(title), _redact(message), accept, cancel);
    private static string OmittedPointsNote(int omitted) => omitted > 0 ? $"\n\n{omitted} points omitted by visibility." : "";
    public async Task StartInterviewAsync(Companion companion, List<Game> games)
    {
        _redact = await ConsultJarvisFlow.RedactorAsync(page, _username);
        var value = await CompanionTextInputPage.ShowAsync(Navigation,
            "Start Interview", companion.DefaultQuestionCount.ToString(), "Number of questions");
        if (value == null) return;
        if (!int.TryParse(value, out int questionCount) || questionCount is < 1 or > 50)
        {
            await DisplayAlert("Invalid Number of Questions", "Enter a whole number from 1 to 50.", "OK");
            return;
        }
        var interview = new CompanionInterview { Username = _username, CompanionId = companion.Id, QuestionCount = questionCount, StartedAt = DateTime.UtcNow };
        if (!_service.IsReadOnly) await _service.SaveInterviewAsync(interview);
        var prompt = await _service.BuildInterviewPromptAsync(
            _username, companion, questionCount, "All of Bannister", games,
            _privacyMode.GetDisplayMode(_username));
        await ClipboardFeedback.CopyAsync(page, _redact(prompt.Prompt), "Interview prompt copied.");
        await MirrorAsync(interview, "All of Bannister", "", _redact(prompt.Prompt));
        _selectedInterview = interview;
        await DisplayAlert("Interview Prompt Copied",
            "Paste it into your LLM and conduct the interview. Return here to paste the conversation." + OmittedPointsNote(prompt.OmittedPointCount), "OK");
        await RefreshAsync();
    }

    public async Task ContinueInterviewAsync(Companion companion, CompanionInterview interview, string scopeLabel, List<Game> games)
    {
        if (string.IsNullOrWhiteSpace(interview.Transcript))
        {
            await SaveConversationAsync(companion, interview, scopeLabel, games);
            return;
        }
        try
        {
            var response = await ConsultJarvisFlow.PasteAnswerAsync(page, _username, interview);
            if (string.IsNullOrWhiteSpace(response)) return;
            await ReviewAndApplyExtractionAsync(companion, interview, scopeLabel, games, response);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[COMPANIONS] Extraction import failed: {ex}");
            await DisplayAlert("Extraction Import Failed", ex.Message, "OK");
        }
    }

    public async Task<CompanionApplyResult?> ReviewAndApplyExtractionAsync(
        Companion companion,
        CompanionInterview? interview,
        string scopeLabel,
        List<Game> games,
        string response, ConsultJarvisReviewOptions? options = null)
    {
        options ??= new ConsultJarvisReviewOptions { ReadOnly = _service.IsReadOnly };
        _redact = await ConsultJarvisFlow.RedactorAsync(page, _username);
        options.Redact = _redact;
        response = _redact(response);
        if (interview != null) await MirrorAsync(interview, scopeLabel, response);
        var extraction = CompanionService.ParseExtraction(ConsultJarvisSessionStore.DataPointSection(response).ReplaceLineEndings("\n"));
        CompanionService.ResolveExtractionGames(extraction, games);
        for (int index = 0; index < extraction.Adds.Count; index++) extraction.Adds[index] = extraction.Adds[index] with
        { Text = _redact(extraction.Adds[index].Text), Category = extraction.Adds[index].Category is { } category ? _redact(category) : null,
            GameName = extraction.Adds[index].GameName is { } name ? _redact(name) : null };
        for (int index = 0; index < extraction.Updates.Count; index++) extraction.Updates[index] = extraction.Updates[index] with { Text = _redact(extraction.Updates[index].Text) };
        for (int index = 0; index < extraction.Archives.Count; index++) extraction.Archives[index] = extraction.Archives[index] with { Reason = _redact(extraction.Archives[index].Reason) };
        if (options.ChooseTarget || options.ForceTarget)
            for (int index = 0; index < extraction.Adds.Count; index++) extraction.Adds[index] = extraction.Adds[index] with
            { GameId = options.TargetGameId, GameName = games.FirstOrDefault(g => g.GameId == options.TargetGameId)?.DisplayName };
        var recordedMode = CompanionService.RecordedMode(interview);
        var flagged = options.ForceTarget ? new HashSet<int>() : FlaggedExtractionAdds(extraction.Adds, games, recordedMode);
        int recognizedCount = extraction.Adds.Count + extraction.Priorities.Count + extraction.Archives.Count + extraction.Updates.Count;
        if (recognizedCount == 0 && !options.AllowEmpty)
        {
            string details = string.Join("\n", extraction.SkippedLines.Concat(extraction.Warnings));
            string message = "Nothing recognized in the pasted result";
            if (!string.IsNullOrWhiteSpace(details)) message += $"\n\n{details}";
            await DisplayAlert("Nothing Recognized", message, "OK");
            return null;
        }

        var reviewMode = recordedMode ?? _privacyMode.GetDisplayMode(_username);
        var byId = games.ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
        var reviewPoints = (await _service.GetPointsAsync(_username, companion.Id, includeArchived: true))
            .Where(point => CompanionService.IsVisibleInDisplayMode(point, byId, reviewMode) && (options.PointScope?.Invoke(point) ?? true)).ToList();
        var allowedPointIds = reviewPoints.Select(point => point.Id).ToHashSet();
        int hiddenChanges = extraction.Priorities.RemoveAll(item => !allowedPointIds.Contains(item.PointId)) +
            extraction.Archives.RemoveAll(item => !allowedPointIds.Contains(item.PointId)) +
            extraction.Updates.RemoveAll(item => !allowedPointIds.Contains(item.PointId));
        if (hiddenChanges > 0)
            extraction.Warnings.Add($"Skipped {hiddenChanges} changes to data points outside this interview's visibility.");
        var displayPoints = reviewPoints.Select(point => new CompanionDataPoint { Id = point.Id, Text = _redact(point.Text) }).ToList();
        var displayGames = games.Select(game => new Game { GameId = game.GameId, DisplayName = _redact(game.DisplayName), GameVisibility = game.GameVisibility }).ToList();
        var applied = await ConsultJarvisReviewPage.ShowAsync(Navigation, extraction, displayPoints, displayGames, flagged, async (adds, priorities, archives, updates) =>
        {
            if (_service.IsReadOnly) throw new InvalidOperationException("Save data points on the primary device.");
            if (adds.Count + priorities.Count + archives.Count + updates.Count == 0)
                throw new InvalidOperationException("Choose at least one data-point change, or apply the recommendation separately.");
            if (options.BeforeApply != null) await options.BeforeApply();
            var currentPoints = await _service.GetPointsAsync(_username, companion.Id, includeArchived: true);
            var stillAllowed = currentPoints.Where(point =>
                CompanionService.IsVisibleInDisplayMode(point, byId, reviewMode) && (options.PointScope?.Invoke(point) ?? true))
                .Select(point => point.Id).ToHashSet();
            if (priorities.Any(item => !stillAllowed.Contains(item.PointId)) ||
                archives.Any(item => !stillAllowed.Contains(item.PointId)) ||
                updates.Any(item => !stillAllowed.Contains(item.PointId)))
                throw new InvalidOperationException("A point's visibility changed. Reopen the extraction review before applying.");
            if (updates.Any(update => currentPoints.First(p => p.Id == update.PointId).Text != reviewPoints.First(p => p.Id == update.PointId).Text))
                throw new InvalidOperationException("A selected point changed. Reopen the review.");
            var currentGames = await GetAllGamesAsync();
            if ((options.ChooseTarget || options.ForceTarget) && options.TargetGameId != null &&
                !currentGames.Any(game => game.GameId == options.TargetGameId))
                throw new InvalidOperationException("The import target was removed. Reopen the review and choose a game.");
            var currentFlags = options.ForceTarget ? new HashSet<int>() : FlaggedExtractionAdds(extraction.Adds, currentGames, recordedMode);
            foreach (var add in adds.Where(add => currentFlags.Contains(add.Index)).ToList())
            {
                var destination = currentGames.FirstOrDefault(game => game.GameId == add.GameId);
                bool confirmed = await DisplayAlert("Confirm point visibility",
                    $"Different visibility than this interview. Apply this point to {destination?.DisplayName ?? add.GameName} ({(destination == null ? "Unknown" : VisibilityName(destination.GameVisibility))})?\n\n{add.Text}",
                    "Apply point", "Skip point");
                if (!confirmed) adds.Remove(add);
            }
            var result = await _service.ApplyExtractionAsync(
                _username, companion, interview, scopeLabel, adds, priorities, archives, updates);
            if (interview != null)
                await TrySaveInterviewIdeaAsync(companion, interview, scopeLabel);
            return result;
        }, options);
        if (applied == null) return null;
        if (interview != null)
        {
            string draftKey = "context-interview-" + interview.Id;
            var saved = await ConsultJarvisSessionStore.ReadAsync(_username, draftKey);
            if (saved != null)
            {
                saved.DataSaved = true;
                saved.FinishedAtUtc = DateTime.UtcNow;
                await ConsultJarvisSessionStore.SaveAsync(_username, draftKey, saved);
            }
        }
        if (_afterApply != null) await _afterApply();

        string loggingNote = applied.IdeaLoggingFailures > 0
            ? $", idea logging failures {applied.IdeaLoggingFailures}"
            : "";
        await DisplayAlert(
            "Extraction Applied",
            $"Added {applied.Added}, reprioritized {applied.Reprioritized}, archived {applied.Archived}, replaced {applied.Updated}{loggingNote}{AwardMessage(applied.Awards)}",
            "OK");
        await FocusPlacementFlow.OfferAsync(page, _username, applied.NewPointIds);
        await RefreshAsync();
        return applied;
    }

    internal static HashSet<int> FlaggedExtractionAdds(
        IReadOnlyList<CompanionAddProposal> adds, IReadOnlyList<Game> games,
        ActivityDisplayMode? recordedMode)
    {
        var byId = games.ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
        var visible = recordedMode.HasValue
            ? GameDisplayRules.Apply(games, recordedMode.Value).Select(game => game.GameId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int? majorityVisibility = null;
        if (recordedMode == ActivityDisplayMode.All)
        {
            var counts = adds.Where(add => add.GameId != null && byId.ContainsKey(add.GameId))
                .Select(add => byId[add.GameId!].GameVisibility)
                .Where(value => value is 0 or 1).GroupBy(value => value)
                .ToDictionary(group => group.Key, group => group.Count());
            int privateCount = counts.GetValueOrDefault(0);
            int publicCount = counts.GetValueOrDefault(1);
            if (privateCount != publicCount)
                majorityVisibility = privateCount > publicCount ? 0 : 1;
        }
        return adds.Where(add => add.GameId != null &&
            (!visible.Contains(add.GameId) ||
             majorityVisibility.HasValue && byId.TryGetValue(add.GameId, out var game) &&
                 game.GameVisibility is 0 or 1 && game.GameVisibility != majorityVisibility.Value))
            .Select(add => add.Index).ToHashSet();
    }

    private static string AwardMessage(IReadOnlyList<ExpAwardResult> awards)
    {
        if (awards.Count == 0) return "";
        var messages = new List<string>();
        if (awards.Any(award => award.Succeeded && !award.AlreadyAwarded || award.ExpAwarded != 0))
            messages.Add($"EXP awarded: {awards.Sum(award => award.ExpAwarded):+#;-#;0}");
        messages.AddRange(awards.Select(award => award.FailureReason)
            .OfType<string>().Distinct().Select(reason => $"EXP award failed: {reason}"));
        messages.AddRange(awards.Select(award => award.CapReason)
            .OfType<string>().Distinct());
        return messages.Count == 0 ? "" : "\n\n" + string.Join("\n", messages);
    }

    public async Task SaveConversationAsync(Companion companion, CompanionInterview interview, string scopeLabel, List<Game> games)
    {
        var transcript = await CompanionTextInputPage.ShowAsync(Navigation, "Paste Conversation", interview.Transcript, "Paste the complete interview transcript...");
        if (string.IsNullOrWhiteSpace(transcript)) return;
        await CaptureConversationAsync(companion, interview, scopeLabel, transcript);
        var allPoints = await _service.GetPointsAsync(_username, companion.Id);
        var gamesById = games.ToDictionary(x => x.GameId, StringComparer.OrdinalIgnoreCase);
        var displayMode = CompanionService.RecordedMode(interview)
            ?? _privacyMode.GetDisplayMode(_username);
        var points = allPoints.Where(x => CompanionService.IsVisibleInDisplayMode(x, gamesById, displayMode)).ToList();
        var visibleGames = GameDisplayRules.Apply(games, displayMode);
        await ClipboardFeedback.CopyAsync(page, _redact(CompanionService.BuildExtractionPrompt(companion, interview, points, visibleGames)), "Extraction prompt copied.");
        await DisplayAlert("Extraction Prompt Copied",
            "Run the copied prompt in your LLM, then return and paste the extraction result." + OmittedPointsNote(allPoints.Count - points.Count), "OK");
        await RefreshAsync();
    }

    public async Task CaptureConversationAsync(Companion companion, CompanionInterview interview, string scope, string transcript)
    {
        _redact = await ConsultJarvisFlow.RedactorAsync(page, _username);
        if (string.IsNullOrWhiteSpace(interview.Transcript) && interview.VisibilityMode == null)
            interview.VisibilityMode = _privacyMode.GetDisplayMode(_username).ToString();
        interview.Transcript = _redact(transcript.Trim());
        if (!_service.IsReadOnly)
        {
            await _service.SaveInterviewAsync(interview);
            await TrySaveInterviewIdeaAsync(companion, interview, scope);
        }
        await MirrorAsync(interview, scope, "");
    }

    private Task MirrorAsync(CompanionInterview interview, string topic, string answer, string prompt = "") =>
        ConsultJarvisSessionStore.SaveAsync(_username, "context-interview-" + interview.Id, new ConsultJarvisSession
        { Topic = _redact(topic), Conversation = _redact(interview.Transcript), Answer = _redact(answer), DiscussionPrompt = prompt, InterviewId = interview.Id });

    private async Task TrySaveInterviewIdeaAsync(Companion companion, CompanionInterview interview, string scopeLabel)
    {
        try
        {
            await _service.SaveInterviewIdeaAsync(_username, companion, interview, scopeLabel);
        }
        catch
        {
            await DisplayAlert("Idea Logging Warning", "The interview was saved, but it could not be logged on the Ideas page.", "OK");
        }
    }

    private static string VisibilityName(int visibility) => visibility switch
    {
        0 => "Private",
        1 => "Public",
        _ => "Both"
    };


}
