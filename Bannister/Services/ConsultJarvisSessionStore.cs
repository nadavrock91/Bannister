using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bannister.Services;

/// <summary>Draft-only provenance for text inserted by a snippet. Offsets use LF-normalized input.</summary>
public sealed record ConsultJarvisSnippetInsertion(string Id, string Text, int Start, bool OwnsLeadingNewline, bool Edited = false);

public sealed class ConsultJarvisSession
{
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime? UpdatedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string Topic { get; set; } = "";
    public string Context { get; set; } = "";
    public string InputChoice { get; set; } = "";
    public string Input { get; set; } = "";
    public List<ConsultJarvisSnippetInsertion> InputSnippetInsertions { get; set; } = [];
    public ConsultJarvisLinkedEvidence LinkedEvidence { get; set; } = new([]);
    public bool LinkedEvidenceLoaded { get; set; }
    public string LinkedEvidenceVersion { get; set; } = "";
    public List<ConsultJarvisEvidenceSection> ContextLinkSections { get; set; } = [];
    public string Conversation { get; set; } = "";
    public string Answer { get; set; } = "";
    public string DiscussionPrompt { get; set; } = "";
    public string DirectPrompt { get; set; } = "";
    public bool UsedDirectPrompt { get; set; }
    public bool InlinePending { get; set; }
    public bool WizardInitialized { get; set; }
    public string WizardPath { get; set; } = "";
    public int WizardStep { get; set; }
    public int DirectCopiedCharacters { get; set; }
    public int DiscussionCopiedCharacters { get; set; }
    public int ExtractionCopiedCharacters { get; set; }
    public string? TargetGameId { get; set; }
    public string SourceGame { get; set; } = "*";
    public bool IncludeFocus { get; set; }
    public bool EvidenceInitialized { get; set; }
    public bool SelectAllEvidence { get; set; }
    public bool ExpandEvidence { get; set; }
    public List<int> ExcludedPointIds { get; set; } = [];
    public List<int> PointIds { get; set; } = [];
    public int InterviewId { get; set; }
    public bool DataSaved { get; set; }

    public ConsultJarvisSession Snapshot()
    {
        var copy = (ConsultJarvisSession)MemberwiseClone();
        copy.PointIds = PointIds.ToList();
        copy.ExcludedPointIds = ExcludedPointIds.ToList();
        copy.InputSnippetInsertions = InputSnippetInsertions.ToList();
        copy.LinkedEvidence = LinkedEvidence with { Sections = LinkedEvidence.Sections.ToList() };
        copy.ContextLinkSections = ContextLinkSections.ToList();
        return copy;
    }
}

public static class ConsultJarvisSessionStore
{
    public sealed record InputSettings(string Input, string Choice, List<ConsultJarvisSnippetInsertion>? SnippetInsertions = null);
    public static async Task<InputSettings?> ReadInputAsync(string username, string key)
    {
        string path = PathFor(username, key) + ".input.json";
        return File.Exists(path) ? JsonSerializer.Deserialize<InputSettings>(await File.ReadAllTextAsync(path)) : null;
    }
    public static async Task SaveInputAsync(string username, string key, InputSettings input)
    {
        await Writes.WaitAsync();
        try {
            string path = PathFor(username, key) + ".input.json";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(input)); File.Move(temporary, path, true);
        }
        finally { Writes.Release(); }
    }
    private static readonly SemaphoreSlim Writes = new(1, 1);
    // Read drafts written before the component was renamed; new saves use ConsultJarvis.
    private const string LegacySessionFolder = "DiscussWithLlm";
    public static string PathFor(string username, string key) => Path.Combine(FileSystem.AppDataDirectory, "ConsultJarvis",
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(username + "\n" + key))) + ".json");
    public static async Task<ConsultJarvisSession?> ReadAsync(string username, string key)
    {
        string path = PathFor(username, key);
        if (!File.Exists(path))
            path = Path.Combine(FileSystem.AppDataDirectory, LegacySessionFolder, Path.GetFileName(path));
        if (!File.Exists(path)) return null;
        var session = JsonSerializer.Deserialize<ConsultJarvisSession>(await File.ReadAllTextAsync(path));
        if (session != null) session.UpdatedAtUtc ??= File.GetLastWriteTimeUtc(path);
        return session;
    }
    public static async Task SaveAsync(string username, string key, ConsultJarvisSession value)
    {
        await Writes.WaitAsync();
        try
        {
        string path = PathFor(username, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            var stored = JsonSerializer.Deserialize<ConsultJarvisSession>(await File.ReadAllTextAsync(path));
            if (stored?.SessionId == value.SessionId && stored.FinishedAtUtc != null && value.FinishedAtUtc == null) return;
        }
        value.UpdatedAtUtc = DateTime.UtcNow;
        if (value.FinishedAtUtc != null)
            await File.WriteAllTextAsync(path + ".finished-" + value.SessionId + ".json", JsonSerializer.Serialize(value));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value));
        File.Move(temporary, path, true);
        }
        finally { Writes.Release(); }
    }

    public static async Task<List<ConsultJarvisSession>> HistoryAsync(string username, string key)
    {
        string path = PathFor(username, key);
        string folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder)) return [];
        var history = new List<ConsultJarvisSession>();
        foreach (var file in Directory.EnumerateFiles(folder, Path.GetFileName(path) + ".finished-*.json")
            .OrderByDescending(File.GetLastWriteTimeUtc).Take(50))
            if (JsonSerializer.Deserialize<ConsultJarvisSession>(await File.ReadAllTextAsync(file)) is { } session)
                history.Add(session);
        return history;
    }

    public static string DataPointSection(string answer)
    {
        string points = Regex.Replace(answer, @"BEGIN (RECOMMENDATION|ASSUMPTIONS)[\s\S]*?END \1", "", RegexOptions.IgnoreCase);
        return Regex.Replace(points, @"(?im)^\s*(?:BEGIN|END) DATA POINTS\s*$", "");
    }

    public static IReadOnlyList<string> Assumptions(string answer)
    {
        if (TryRecommendation(answer, out var recommendation, out _) && recommendation.TryGetProperty("assumptions", out var value))
            return AssumptionLines(value);
        var block = Regex.Match(answer, @"BEGIN ASSUMPTIONS\s*([\s\S]*?)\s*END ASSUMPTIONS", RegexOptions.IgnoreCase);
        if (!block.Success) return [];
        try {
            using var doc = JsonDocument.Parse(block.Groups[1].Value.Trim());
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("assumptions", out value) ? AssumptionLines(value) : [];
        }
        catch (JsonException) { return []; }
    }
    private static IReadOnlyList<string> AssumptionLines(JsonElement value) => value.ValueKind switch {
        JsonValueKind.Array => value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => v.GetString() ?? "").Where(v => !string.IsNullOrWhiteSpace(v)).ToList(),
        JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()) ? [] : new[] { value.GetString()! },
        _ => []
    };

    public static JsonElement RedactRecommendation(JsonElement value, Func<string, string> redact)
    {
        System.Text.Json.Nodes.JsonNode? Clean(System.Text.Json.Nodes.JsonNode? node) => node switch
        {
            System.Text.Json.Nodes.JsonValue scalar when scalar.TryGetValue<string>(out var text) => System.Text.Json.Nodes.JsonValue.Create(redact(text)),
            System.Text.Json.Nodes.JsonArray array => new System.Text.Json.Nodes.JsonArray(array.Select(Clean).ToArray()),
            System.Text.Json.Nodes.JsonObject obj => new System.Text.Json.Nodes.JsonObject(obj.Select(pair =>
                new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(pair.Key, Clean(pair.Value))).ToArray()),
            _ => node?.DeepClone()
        };
        return JsonSerializer.SerializeToElement(Clean(System.Text.Json.Nodes.JsonNode.Parse(value.GetRawText())));
    }

    public static bool TryRecommendation(string answer, out JsonElement result, out string error) =>
        ConsultJarvisRecommendationParser.TryParse(answer, out result, out error);
}
