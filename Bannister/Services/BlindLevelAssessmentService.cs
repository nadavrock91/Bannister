using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bannister.Models;
using Microsoft.Maui.Storage;
using SQLite;

namespace Bannister.Services;

public sealed record BlindLadderTier(int Id, int StartLevel, string Title, string InRealLife,
    string HowItFeels, string Example, string NextDifference, DateTime UpdatedAt);
public sealed record BlindEvidencePoint(string Reference, string Source, int Id, string Text);
public sealed class BlindEvidenceSnapshot
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
    public string LadderVersion { get; set; } = "";
    public List<BlindLadderTier> Ladder { get; set; } = [];
    public List<BlindEvidencePoint> Points { get; set; } = [];
    // Used only to mask a raw LLM reply in history if an image-only activity is later deleted.
    public List<string> PrivateActivityNames { get; set; } = [];
}
public sealed record BlindAssessmentReason(int Number, string Citations, string Text);
public sealed record BlindAssessmentReply(int MinLevel, int MaxLevel, int LikelyLevel,
    string Confidence, IReadOnlyList<BlindAssessmentReason> Reasons, IReadOnlyList<string> Warnings);

public sealed class BlindLevelAssessmentService(DatabaseService db, LevelMeaningService meanings,
    FocusContextService focus, ActivityService activities, PrivacyModeService privacy)
{
    public async Task<BlindEvidenceSnapshot> GetEvidenceAsync(Game game, string linkedGameId)
    {
        var ladder = await meanings.GetTiersAsync(game.Username, game.GameId);
        if (ladder.Count != 10 || ladder.Select(item => item.StartLevel).Order().SequenceEqual(
                new[] { 1, 10, 20, 30, 40, 50, 60, 70, 80, 90 }) == false)
            throw new InvalidOperationException("Complete all ten level meaning tiers before a blind assessment.");

        var imageOnlyNames = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(item => item.IsImageOnly && !string.IsNullOrWhiteSpace(item.Name))
            .Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(item => item.Length).ToList();
        string Safe(string value)
        {
            foreach (string name in imageOnlyNames)
                value = value.Replace(name, "🔒 Private activity", StringComparison.OrdinalIgnoreCase);
            return value;
        }

        var tiers = ladder.Select(item => new BlindLadderTier(item.Id, item.StartLevel,
            Safe(item.Title), Safe(item.InRealLife), Safe(item.HowItFeels), Safe(item.Example),
            Safe(item.NextDifference), item.UpdatedAt)).ToList();
        string version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(ladder.Select(item => new { item.Id, item.StartLevel,
                item.Title, item.InRealLife, item.HowItFeels, item.Example,
                item.NextDifference, item.UpdatedAt })))));
        var points = (await meanings.GetGamePointsAsync(game))
            .Select((item, index) => new BlindEvidencePoint($"DP{index + 1}", "Context Game",
                item.Id, Safe(item.Text))).ToList();
        if (string.Equals(linkedGameId, game.GameId, StringComparison.OrdinalIgnoreCase))
            points.AddRange((await focus.GetPointsOrEmptyAsync(game.Username))
                .Select((item, index) => new BlindEvidencePoint($"FC{index + 1}", "Focus Context",
                    item.Id, Safe(item.Text))));
        return new BlindEvidenceSnapshot
        {
            GameId = game.GameId,
            GameName = GameDisplayRules.AllowsVisibility(game.GameVisibility,
                privacy.GetDisplayMode(game.Username)) ? Safe(game.DisplayName) : "Private game",
            CapturedAtUtc = DateTime.UtcNow,
            LadderVersion = version, Ladder = tiers, Points = points,
            PrivateActivityNames = imageOnlyNames
        };
    }

    public static string BuildPrompt(BlindEvidenceSnapshot evidence)
    {
        if (evidence.Ladder.Count != 10)
            throw new InvalidOperationException("The complete ladder is required for a blind assessment.");
        var text = new StringBuilder();
        text.AppendLine($"Game: {evidence.GameName} (key {evidence.GameId}).");
        text.AppendLine("Independently assess my deserved current level in this game from demonstrated abilities, real-world accomplishments, limitations, and contrary evidence. Do not assume progress without evidence. Treat the ladder as a meaning scale, not proof of my position on it. It may have been written with an earlier level in mind. Do not infer ability from the number or priority of data points alone.");
        text.AppendLine("Use only the evidence below. If it is thin or conflicting, widen the range and lower confidence. Explain the strongest supporting and contrary evidence, citing the exact evidence references. Do not ask for or infer EXP, rewards, completion counts, activity settings, or a previous calibration result.");
        text.AppendLine("Complete level meaning ladder:");
        foreach (var tier in evidence.Ladder.OrderBy(item => item.StartLevel))
            text.AppendLine($"LV{tier.StartLevel} | {tier.Title} | In real life: {tier.InRealLife} | How it feels: {tier.HowItFeels} | Example: {tier.Example} | Next difference: {tier.NextDifference}");
        text.AppendLine("Evidence points:");
        foreach (var point in evidence.Points)
            text.AppendLine($"{point.Reference} ({point.Source}, ID {point.Id}): {point.Text}");
        if (evidence.Points.Count == 0) text.AppendLine("No data points selected; assess cautiously from the ladder alone.");
        text.AppendLine("Return only these rows, with no Markdown. Use integers from 1 to 100, min <= likely <= max, and confidence low, medium, or high:");
        text.AppendLine("LEVEL|min|max|likely|confidence");
        text.AppendLine("REASON|reason number|comma-separated listed references|specific supporting or contrary reason");
        text.AppendLine("Return 3 to 10 REASON rows. Cite one or more listed DP, FC, or LV references on every row. Use a low confidence and a wider range when the evidence does not establish a precise level. No embedded pipes inside reason text.");
        return text.ToString();
    }

    public static bool TryParse(string raw, BlindEvidenceSnapshot evidence,
        out BlindAssessmentReply? reply, out string error)
    {
        reply = null;
        error = "";
        int? min = null, max = null, likely = null;
        string? confidence = null;
        var reasons = new List<BlindAssessmentReason>();
        var warnings = new List<string>();
        var valid = evidence.Points.Select(point => point.Reference)
            .Concat(evidence.Ladder.Select(tier => $"LV{tier.StartLevel}"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string rawLine in raw.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = rawLine.Trim().Trim('`', '*', ' ', '\t', '"', '\'');
            if (line.StartsWith("|", StringComparison.Ordinal)) line = line[1..].Trim();
            if (line.EndsWith("|", StringComparison.Ordinal)) line = line[..^1].Trim();
            line = Regex.Replace(line, @"^[-*]\s*", "");
            if (Regex.IsMatch(line, @"^LEVEL\b", RegexOptions.IgnoreCase))
            {
                var numbers = Regex.Matches(line, @"\b\d{1,3}\b");
                var foundConfidence = Regex.Match(line, @"\b(low|medium|high)\b", RegexOptions.IgnoreCase);
                if (numbers.Count >= 3 && foundConfidence.Success &&
                    int.TryParse(numbers[0].Value, out int a) && int.TryParse(numbers[1].Value, out int b) &&
                    int.TryParse(numbers[2].Value, out int c))
                {
                    min = a; max = b; likely = c;
                    confidence = foundConfidence.Value.ToLowerInvariant();
                }
                else warnings.Add("Skipped malformed LEVEL row.");
                continue;
            }
            if (!Regex.IsMatch(line, @"^REASON\b", RegexOptions.IgnoreCase)) continue;
            string[] fields = line.Split('|', 4, StringSplitOptions.TrimEntries);
            int number;
            string citationText, reasonText;
            if (fields.Length == 4 && int.TryParse(fields[1], out number))
            {
                citationText = fields[2]; reasonText = fields[3];
            }
            else
            {
                var match = Regex.Match(line, @"^REASON\s*#?\s*(\d+)\s*[:.)\-–—]\s*(.+)$",
                    RegexOptions.IgnoreCase);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out number))
                { warnings.Add("Skipped malformed REASON row."); continue; }
                citationText = match.Groups[2].Value;
                reasonText = match.Groups[2].Value;
            }
            var cited = Regex.Matches(citationText, @"\b(?:DP|FC|LV)\s*#?\s*\d+\b",
                RegexOptions.IgnoreCase).Select(match => Regex.Replace(match.Value, @"[\s#]", "")
                    .ToUpperInvariant()).Distinct().ToList();
            if (number is < 1 or > 10 || string.IsNullOrWhiteSpace(reasonText) ||
                cited.Count == 0 || cited.Any(item => !valid.Contains(item)) ||
                reasons.Any(item => item.Number == number))
            { warnings.Add($"Skipped invalid REASON {number} (missing text, duplicate, or unknown citation)."); continue; }
            reasons.Add(new BlindAssessmentReason(number, string.Join(",", cited), reasonText.Trim().TrimEnd(';')));
        }
        if (min is null || max is null || likely is null ||
            min.Value is < 1 or > 100 || max.Value is < 1 or > 100 ||
            likely.Value is < 1 or > 100 || min > likely || likely > max || confidence == null)
        { error = "Expected LEVEL|min|max|likely|low/medium/high, with min ≤ likely ≤ max (1–100)."; return false; }
        if (reasons.Count is < 3 or > 10)
        { error = $"Expected 3–10 reasons citing selected evidence; found {reasons.Count}. " + string.Join(" ", warnings); return false; }
        reply = new BlindAssessmentReply(min.Value, max.Value, likely.Value, confidence,
            reasons.OrderBy(item => item.Number).ToList(), warnings);
        return true;
    }

    public async Task<BlindLevelAssessment> SaveAsync(Game game, BlindEvidenceSnapshot evidence,
        BlindAssessmentReply parsed, string rawReply)
    {
        if (db.IsReadOnly) throw new InvalidOperationException("Assessments can be saved only on the primary device.");
        if (!string.Equals(evidence.GameId, game.GameId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Evidence belongs to a different game.");
        var row = new BlindLevelAssessment
        {
            Username = game.Username, GameId = game.GameId, CreatedAt = DateTime.UtcNow,
            MinLevel = parsed.MinLevel, MaxLevel = parsed.MaxLevel, LikelyLevel = parsed.LikelyLevel,
            Confidence = parsed.Confidence, ReasonsJson = JsonSerializer.Serialize(parsed.Reasons),
            EvidenceSnapshotJson = JsonSerializer.Serialize(evidence),
            LadderVersion = evidence.LadderVersion, RawReply = rawReply
        };
        await (await db.GetConnectionAsync()).InsertAsync(row);
        return row;
    }

    public async Task<List<BlindLevelAssessment>> GetHistoryAsync(string username, string gameId)
    {
        try
        {
            if (db.IsReadOnly && (await (await db.GetConnectionAsync())
                .GetTableInfoAsync("blind_level_assessments")).Count == 0)
                return [];
            var rows = db.IsReadOnly
                ? await db.ReadExistingColumnsAsync<BlindLevelAssessment>(
                    "WHERE [Username] = ? AND [GameId] = ?", username, gameId)
                : await (await db.GetConnectionAsync()).Table<BlindLevelAssessment>()
                    .Where(item => item.Username == username && item.GameId == gameId).ToListAsync();
            return rows.OrderByDescending(item => item.Id).ToList();
        }
        catch (InvalidOperationException ex) when (db.IsReadOnly &&
            ex.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase)) { return []; }
        catch (SQLiteException ex) when (db.IsReadOnly &&
            (ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase))) { return []; }
    }

    public async Task SaveDraftAsync(string username, string gameId, BlindEvidenceSnapshot evidence)
    {
        if (db.IsReadOnly) return;
        string path = DraftPath(username, gameId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(evidence));
    }

    public async Task<BlindEvidenceSnapshot?> GetDraftAsync(string username, string gameId)
    {
        string path = DraftPath(username, gameId);
        if (!File.Exists(path)) return null;
        try
        {
            var draft = JsonSerializer.Deserialize<BlindEvidenceSnapshot>(await File.ReadAllTextAsync(path));
            return draft?.GameId == gameId && draft.Ladder.Count == 10 ? draft : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    private static string DraftPath(string username, string gameId)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(username + "\n" + gameId)));
        return Path.Combine(FileSystem.AppDataDirectory, "BlindAssessmentDrafts", key + ".json");
    }
}
