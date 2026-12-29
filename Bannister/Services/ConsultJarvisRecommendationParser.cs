using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;

namespace Bannister.Services;

/// <summary>Accepts clipboard formatting without modifying already valid JSON string values.</summary>
public static class ConsultJarvisRecommendationParser
{
    public static bool TryParse(string answer, out JsonElement result, out string error)
    {
        result = default;
        error = "";
        var match = Regex.Match(answer, @"BEGIN RECOMMENDATION\s*([\s\S]*?)\s*END RECOMMENDATION", RegexOptions.IgnoreCase);
        if (!match.Success) { error = "No BEGIN RECOMMENDATION / END RECOMMENDATION block was found."; return false; }
        if (Regex.Matches(answer, "BEGIN RECOMMENDATION", RegexOptions.IgnoreCase).Count != 1)
        { error = "Return exactly one recommendation block."; return false; }

        var pending = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string text)
        {
            text = NormalizeTransportWhitespace(text);
            text = text.Trim().Trim('\uFEFF').Trim();
            text = Regex.Replace(text, @"^```(?:json)?\s*|\s*```$", "", RegexOptions.IgnoreCase).Trim();
            if (seen.Count < 48 && seen.Add(text)) pending.Enqueue(text);
        }
        Add(match.Groups[1].Value);
        string received = "", failure = "The recommendation must be a JSON object.";
        while (pending.TryDequeue(out var json))
        {
            received = json;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                { result = doc.RootElement.Clone(); return true; }
                if (doc.RootElement.ValueKind == JsonValueKind.String)
                    Add(doc.RootElement.GetString() ?? "");
                else failure = "The recommendation must be a JSON object.";
            }
            catch (JsonException ex) { failure = "Invalid recommendation JSON: " + ex.Message; }

            // First repair markdown punctuation only. Leave JSON escapes (including \" inside
            // values, paths, newline escapes and Unicode escapes) intact whenever possible.
            string markdown = Regex.Replace(json, @"\\([_\[\]*{} `])", "$1");
            Add(markdown);
            Add(Regex.Replace(json, @"\\(?=\r?$)", "", RegexOptions.Multiline));
            Add(json.Replace('\u201C', '"').Replace('\u201D', '"'));
            // A clipboard may contain a JSON-encoded string without its outer quotes.
            try { if (json.Contains("\\\"", StringComparison.Ordinal)) Add(JsonSerializer.Deserialize<string>("\"" + json + "\"") ?? ""); }
            catch (JsonException) { }
            // Markdown can also escape structural double quotes; try this only after strict JSON.
            Add(json.Replace("\\\"", "\""));
        }
        string preview = JsonSerializer.Serialize(received[..Math.Min(200, received.Length)]);
        error = failure + "\nParser input (first 200 characters, JSON-escaped): " + preview +
            (received.Length == 0 ? "\nInput is empty." : $"\nFirst character: U+{(int)received[0]:X4}.");
        return false;
    }

    // Repair transport whitespace only outside JSON strings. Never globally unescape text:
    // a designation, discussion quotation, or Windows path may legitimately contain \r/\n/\t.
    private static string NormalizeTransportWhitespace(string text)
    {
        text = text.ReplaceLineEndings("\n");
        var output = new StringBuilder(text.Length);
        bool inString = false, escaped = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                output.Append(c);
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '"') inString = true;
            if (c == '\\')
            {
                int end = i;
                while (end < text.Length && text[end] == '\\') end++;
                if (end < text.Length && text[end] is 'r' or 'n' or 't')
                {
                    output.Append(' ');
                    i = end;
                    continue;
                }
            }
            output.Append(c);
        }
        return output.ToString();
    }
}
