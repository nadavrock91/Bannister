using System.Text;
using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal sealed record VisibilityAuditRecommendation(
    CompanionDataPoint Point,
    CompanionVisibilityAuditAction Action,
    Game? TargetGame,
    string Reason);

public partial class CompanionsPage
{
    private bool AuditModeAllowed() =>
        _privacyMode.GetDisplayMode(_auth.CurrentUsername) != ActivityDisplayMode.PublicOnly;

    private async Task CopyVisibilityAuditAsync(Companion companion)
    {
        if (!AuditModeAllowed()) return;
        bool approved = await DisplayAlert("Visibility audit",
            "This prompt includes all your data points, including private ones. Only paste it into an LLM you trust.",
            "Copy prompt", "Cancel");
        if (!approved) return;
        try
        {
            var games = await GetAllGamesAsync();
            var byId = games.ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
            var points = await _service.GetAllPointsForVisibilityAuditAsync(_auth.CurrentUsername);
            var prompt = new StringBuilder();
            prompt.AppendLine($"VISIBILITY_AUDIT|{Uri.EscapeDataString(_auth.CurrentUsername)}|{companion.Nickname.Replace('|', ' ')}");
            prompt.AppendLine("Audit my Context Game data points for mistaken game assignments and privacy exposure. Recommend only changes you are confident about.");
            prompt.AppendLine("Find personal, sensitive or private points currently visible in Public or Both and recommend SET PRIVATE. Find points clearly belonging to another game and recommend MOVE. For unassigned points, recommend a game when clear.");
            prompt.AppendLine("Games (active and inactive; use the exact name or key when moving):");
            foreach (var game in games)
                prompt.AppendLine($"- key={JsonSerializer.Serialize(game.GameId)}; name={JsonSerializer.Serialize(game.DisplayName)}; visibility={VisibilityName(game.GameVisibility)}; status={(game.IsActive ? "active" : "inactive")}");
            prompt.AppendLine("All data points, including archived points and all visibility overrides. IDs stay stable:");
            foreach (var point in points.OrderBy(point => point.Id))
            {
                string gameName = point.GameId == null ? "Unassigned" :
                    byId.TryGetValue(point.GameId, out var game) ? game.DisplayName : $"Unknown game ({point.GameId})";
                prompt.AppendLine($"- id=P{point.Id}; game={JsonSerializer.Serialize(gameName)}; category={JsonSerializer.Serialize(point.Category ?? "")}; " +
                    $"effective visibility={VisibilityName(CompanionService.GetEffectiveVisibility(point, byId))}; " +
                    $"override={(point.VisibilityOverride.HasValue ? VisibilityName(point.VisibilityOverride.Value) : "none")}; " +
                    $"status={point.Status}; text={JsonSerializer.Serialize(point.Text)}");
            }
            prompt.AppendLine("Return only the header above followed by one line per confident recommendation:");
            prompt.AppendLine("AUDIT|P<point ID>|MOVE|<exact target game name or key>|<one-line reason>");
            prompt.AppendLine("AUDIT|P<point ID>|SET PRIVATE or SET PUBLIC or CLEAR OVERRIDE|-|<one-line reason>");
            prompt.AppendLine("A point may have one MOVE and one visibility action when both are needed. Do not use pipe characters inside fields. Do not include Markdown or explanations outside these lines.");
            if (!AuditModeAllowed()) return;
            await ClipboardFeedback.CopyAsync(this, prompt.ToString(),
                "Visibility audit prompt copied. Paste it into your trusted LLM, then choose Paste audit recommendations.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert("Fresh sync required", ex.Message, "OK");
        }
    }

    private async Task PasteVisibilityAuditAsync(Companion companion)
    {
        if (!AuditModeAllowed()) return;
        if (_service.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        var games = await GetAllGamesAsync();
        var byId = games.ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
        var points = (await _service.GetAllPointsForVisibilityAuditAsync(_auth.CurrentUsername))
            .ToDictionary(point => point.Id);
        var warnings = new List<string>();
        await LlmTableImportFlow.RunAsync(this, new LlmTableImportRequest<VisibilityAuditRecommendation>
        {
            BuildPrompt = _ => "",
            SkipPromptStep = true,
            CopiedMessage = "",
            PasteTitle = "Paste visibility audit",
            PasteInstructions = "Paste the VISIBILITY_AUDIT header and AUDIT rows from your LLM.",
            NoRowsMessage = "No valid recommendations. Unknown point IDs and game names are skipped.",
            ValidateBeforeReviewAsync = answer => LlmImportHeader.ValidateAsync(answer,
                "VISIBILITY_AUDIT", Uri.EscapeDataString(_auth.CurrentUsername),
                $"the Context Game for {_auth.CurrentUsername}",
                "Wrong audit", "Unverified audit", _ => Task.FromResult<string?>(null),
                async (title, message) => { await DisplayAlert(title, message, "OK"); return false; }),
            Parse = answer =>
            {
                warnings.Clear();
                var seenMoves = new HashSet<int>();
                var seenVisibility = new HashSet<int>();
                var parsed = LlmTableImportFlow.ParsePipeRows(answer, (parts, line) =>
                {
                    if (!string.Equals(parts[0].Trim(), "AUDIT", StringComparison.OrdinalIgnoreCase))
                        return new LlmPipeRowResult<VisibilityAuditRecommendation>(false);
                    if (parts.Length != 5 || !int.TryParse(parts[1].Trim().TrimStart('P', 'p'), out int id))
                    {
                        warnings.Add($"Line {line}: invalid AUDIT row or point ID; skipped.");
                        return new LlmPipeRowResult<VisibilityAuditRecommendation>(false);
                    }
                    if (!points.TryGetValue(id, out var point))
                    {
                        warnings.Add($"Line {line}: point P{id} was not found; skipped.");
                        return new LlmPipeRowResult<VisibilityAuditRecommendation>(false);
                    }
                    string actionText = parts[2].Trim().ToUpperInvariant();
                    CompanionVisibilityAuditAction action;
                    Game? target = null;
                    switch (actionText)
                    {
                        case "MOVE":
                            var matches = games.Where(game =>
                                string.Equals(game.DisplayName.Trim(), parts[3].Trim(), StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(game.GameId, parts[3].Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                            if (matches.Count != 1)
                            {
                                warnings.Add($"Line {line}: target game '{parts[3].Trim()}' is unknown or ambiguous; skipped.");
                                return new LlmPipeRowResult<VisibilityAuditRecommendation>(false);
                            }
                            target = matches[0];
                            action = CompanionVisibilityAuditAction.Move;
                            break;
                        case "SET PRIVATE": action = CompanionVisibilityAuditAction.SetPrivate; break;
                        case "SET PUBLIC": action = CompanionVisibilityAuditAction.SetPublic; break;
                        case "CLEAR OVERRIDE": action = CompanionVisibilityAuditAction.ClearOverride; break;
                        default:
                            warnings.Add($"Line {line}: unknown action '{parts[2].Trim()}'; skipped.");
                            return new LlmPipeRowResult<VisibilityAuditRecommendation>(false);
                    }
                    var seen = action == CompanionVisibilityAuditAction.Move ? seenMoves : seenVisibility;
                    if (!seen.Add(id))
                    {
                        warnings.Add($"Line {line}: another {action} recommendation for P{id} was already read; skipped.");
                        return new LlmPipeRowResult<VisibilityAuditRecommendation>(false);
                    }
                    if (string.IsNullOrWhiteSpace(parts[4]))
                    {
                        warnings.Add($"Line {line}: missing reason for P{id}; skipped.");
                        seen.Remove(id);
                        return new LlmPipeRowResult<VisibilityAuditRecommendation>(false);
                    }
                    return new LlmPipeRowResult<VisibilityAuditRecommendation>(true,
                        new VisibilityAuditRecommendation(point, action, target, parts[4].Trim()));
                });
                return parsed with { Warnings = warnings.ToList() };
            },
            ShowReview = true,
            ReviewTitle = "Review visibility recommendations",
            ReviewInitiallyChecked = _ => false,
            ReviewQuickSelections =
            [
                new LlmTableReviewSelection<VisibilityAuditRecommendation>(
                    "Select all SET PRIVATE", row => row.Action == CompanionVisibilityAuditAction.SetPrivate)
            ],
            ReviewIntroText = () => warnings.Count == 0 ? "All recommendations start unchecked." :
                "All recommendations start unchecked. Skipped rows:\n" + string.Join("\n", warnings.Take(20)),
            ReviewPrimaryText = row => $"P{row.Point.Id}: {row.Point.Text}",
            ReviewSecondaryText = row => DescribeVisibilityAuditRow(row, byId),
            ApplyButtonText = "Apply selected",
            ApplyAsync = async selected =>
            {
                if (!AuditModeAllowed()) return;
                if (_service.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
                int moves = selected.Count(row => row.Action == CompanionVisibilityAuditAction.Move);
                int privateCount = selected.Count(row => row.Action == CompanionVisibilityAuditAction.SetPrivate);
                int publicCount = selected.Count(row => row.Action == CompanionVisibilityAuditAction.SetPublic);
                int clearCount = selected.Count(row => row.Action == CompanionVisibilityAuditAction.ClearOverride);
                bool approved = await DisplayAlert("Apply visibility audit?",
                    $"{moves} moved, {privateCount} set private, {publicCount} set public, {clearCount} overrides cleared. Only game assignments and visibility overrides will change.",
                    "Apply", "Cancel");
                if (!approved) return;
                if (!AuditModeAllowed()) return;
                try
                {
                    var result = await _service.ApplyVisibilityAuditAsync(_auth.CurrentUsername,
                        selected.Select(row => new CompanionVisibilityAuditRequest(
                            row.Point.Id, row.Action, row.TargetGame?.GameId,
                            row.Point.GameId, row.Point.VisibilityOverride)).ToList());
                    int appliedCount = result.Moved + result.SetPrivate + result.SetPublic + result.ClearedOverride;
                    await DisplayAlert("Visibility audit applied",
                        appliedCount == 0 ? "No assignments or overrides changed." :
                            $"{result.Moved} moved, {result.SetPrivate} set private, {result.SetPublic} set public, {result.ClearedOverride} overrides cleared. Undo last audit is available.", "OK");
                    await RefreshAsync();
                }
                catch (Exception ex)
                {
                    await DisplayAlert("Audit not applied", ex.Message, "OK");
                }
            }
        });
    }

    private static string DescribeVisibilityAuditRow(
        VisibilityAuditRecommendation row, IReadOnlyDictionary<string, Game> games)
    {
        string currentGame = row.Point.GameId == null ? "Unassigned" :
            games.TryGetValue(row.Point.GameId, out var game) ? game.DisplayName : row.Point.GameId;
        int currentVisibility = CompanionService.GetEffectiveVisibility(row.Point, games);
        string? newGameId = row.Action == CompanionVisibilityAuditAction.Move
            ? row.TargetGame?.GameId : row.Point.GameId;
        int? newOverride = row.Action switch
        {
            CompanionVisibilityAuditAction.SetPrivate => 0,
            CompanionVisibilityAuditAction.SetPublic => 1,
            CompanionVisibilityAuditAction.ClearOverride => null,
            _ => row.Point.VisibilityOverride
        };
        var resulting = new CompanionDataPoint { GameId = newGameId, VisibilityOverride = newOverride };
        int resultingVisibility = CompanionService.GetEffectiveVisibility(resulting, games);
        string action = row.Action switch
        {
            CompanionVisibilityAuditAction.Move => $"Move to {row.TargetGame?.DisplayName}",
            CompanionVisibilityAuditAction.SetPrivate => "Set private",
            CompanionVisibilityAuditAction.SetPublic => "Set public",
            _ => "Clear override"
        };
        return $"Current: {currentGame} · {VisibilityName(currentVisibility)}" +
            $"\nProposed: {action} · resulting {VisibilityName(resultingVisibility)}" +
            $"\nWhy: {row.Reason}";
    }

    private async Task UndoLastVisibilityAuditAsync()
    {
        if (!AuditModeAllowed()) return;
        if (_service.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        try
        {
            var audit = await _service.GetLastVisibilityAuditAsync(_auth.CurrentUsername);
            if (audit == null)
            {
                await DisplayAlert("Undo last audit", "There is no applied audit to undo.", "OK");
                return;
            }
            if (!await DisplayAlert("Undo last audit?",
                $"Restore the game assignments and visibility overrides from before the audit on {audit.AppliedAtUtc.ToLocalTime():g}?",
                "Undo", "Cancel")) return;
            if (!AuditModeAllowed()) return;
            int restored = await _service.UndoLastVisibilityAuditAsync(_auth.CurrentUsername);
            await DisplayAlert("Audit undone", $"Restored {restored} data point(s).", "OK");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Could not undo audit", ex.Message, "OK");
        }
    }
}
