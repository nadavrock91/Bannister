using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bannister.Services;

public sealed class ConsultJarvisSession
{
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime? UpdatedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string Topic { get; set; } = "";
    public string Context { get; set; } = "";
    public string Conversation { get; set; } = "";
    public string Answer { get; set; } = "";
    public string DiscussionPrompt { get; set; } = "";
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
        return copy;
    }
}

public static class ConsultJarvisSessionStore
{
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

    public static string DataPointSection(string answer) => Regex.Replace(answer,
        @"BEGIN RECOMMENDATION[\s\S]*?END RECOMMENDATION", "", RegexOptions.IgnoreCase);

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
