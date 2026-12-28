using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bannister.Services;

public sealed class ConsultJarvisSession
{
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
        return File.Exists(path) ? JsonSerializer.Deserialize<ConsultJarvisSession>(await File.ReadAllTextAsync(path)) : null;
    }
    public static async Task SaveAsync(string username, string key, ConsultJarvisSession value)
    {
        await Writes.WaitAsync();
        try
        {
        string path = PathFor(username, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(value));
        File.Move(temporary, path, true);
        }
        finally { Writes.Release(); }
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

    public static bool TryRecommendation(string answer, out JsonElement result, out string error)
    {
        result = default; error = "";
        var match = Regex.Match(answer, @"BEGIN RECOMMENDATION\s*([\s\S]*?)\s*END RECOMMENDATION", RegexOptions.IgnoreCase);
        if (!match.Success) { error = "No BEGIN RECOMMENDATION / END RECOMMENDATION block was found."; return false; }
        if (Regex.Matches(answer, "BEGIN RECOMMENDATION", RegexOptions.IgnoreCase).Count != 1)
        { error = "Return exactly one recommendation block."; return false; }
        try
        {
            string json = Regex.Replace(match.Groups[1].Value.Trim(), @"^```(?:json)?\s*|\s*```$", "", RegexOptions.IgnoreCase);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { error = "The recommendation must be a JSON object."; return false; }
            result = doc.RootElement.Clone(); return true;
        }
        catch (JsonException ex) { error = "Invalid recommendation JSON: " + ex.Message; return false; }
    }
}
