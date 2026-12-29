using System.Text.Json;
using System.Text.RegularExpressions;
using Bannister.Services;

string paste = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "exact-paste.txt")).TrimEnd();
// Same editor privacy transform and shared extraction/parser used by ReviewAsync.
string answer = ConsultJarvisRedactor.Create([])(paste);
string received = Regex.Replace(Regex.Match(answer, @"BEGIN RECOMMENDATION\s*([\s\S]*?)\s*END RECOMMENDATION", RegexOptions.IgnoreCase).Groups[1].Value.Trim(),
    @"^```(?:json)?\s*|\s*```$", "", RegexOptions.IgnoreCase);
Console.WriteLine("Exact paste parser input: " + received);
Console.WriteLine($"First character: '{received[0]}' U+{(int)received[0]:X4}");
bool parsed = ConsultJarvisSessionStore.TryRecommendation(answer, out _, out string error);
Console.WriteLine($"Exact paste parsed: {parsed}; {error}");
if (!parsed) Environment.ExitCode = 1;

string json = received;
string Block(string value) => "BEGIN RECOMMENDATION\n" + value + "\nEND RECOMMENDATION";
int passed = 0;
void Check(string name, string input, string expected)
{
    input = ConsultJarvisRedactor.Create([])(input);
    if (!ConsultJarvisSessionStore.TryRecommendation(input, out var value, out string problem) ||
        JsonSerializer.Serialize(value) != JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(expected)))
        throw new InvalidOperationException(name + ": " + problem);
    passed++;
}
Check("exact user paste", paste, json);
Check("CRLF", paste.ReplaceLineEndings("\r\n"), json);
Check("extra prose", "Here is the result:\n" + paste + "\nThat is my recommendation.", json);
Check("inner code fence", Block("```json\r\n" + json + "\r\n```"), json);
Check("outer code fence", "```text\n" + paste + "\n```", json);
Check("smart structural quotes", Block(json.Replace('"', '\u201C')), json);
Check("escaped quotes", Block(json.Replace("\"", "\\\"")), json);
Check("stringified object", Block(JsonSerializer.Serialize(json)), json);
Check("twice stringified object", Block(JsonSerializer.Serialize(JsonSerializer.Serialize(json))), json);
Check("escaped punctuation and quotes", Block(json.Replace("[", "\\[").Replace("]", "\\]").Replace("\"", "\\\"")), json);
Check("escaped braces", Block("\\" + json.Replace("}", "\\}")), json);
Check("literal newline escapes", "BEGIN RECOMMENDATION\\n" + json + "\\nEND RECOMMENDATION", json);
Check("markdown hard line breaks", "BEGIN RECOMMENDATION\\\r\n" + json + "\\\r\nEND RECOMMENDATION", json);
const string special = """{"text":"think_about [one] *entry*","quote":"say \"hello\"","path":"C:\\notes\\test","line":"one\ntwo","unicode":"\u263A"}""";
Check("valid JSON escape preservation", Block(special), special);
Check("markdown inside values", Block(special.Replace("_", "\\_").Replace("[", "\\[").Replace("]", "\\]").Replace("*", "\\*")), special);
Check("stringified with legitimate escapes", Block(JsonSerializer.Serialize(special)), special);
Check("combined clipboard formatting", Block("```json\r\n" + json.Replace('"', '\u201D').Replace("[", "\\[").Replace("]", "\\]") + "\r\n```"), json);
foreach (string invalid in new[] { Block("{broken}"), Block("[1,2]"), paste + "\n" + paste, "no block" })
{
    if (ConsultJarvisSessionStore.TryRecommendation(invalid, out _, out _)) throw new Exception("Accepted invalid input");
    passed++;
}
if (ConsultJarvisSessionStore.TryRecommendation(Block("\\bad"), out _, out var diagnostic) ||
    !diagnostic.Contains("Parser input (first 200 characters): \\bad")) throw new Exception("Missing parser input preview");
passed++;
// Reproduce the reported byte-zero failure with an actually escaped opening brace.
string escapedOpening = "\\" + json;
try { JsonDocument.Parse(escapedOpening); throw new Exception("Expected legacy parser failure"); }
catch (JsonException ex) { Console.WriteLine("Escaped clipboard legacy parser input prefix: " + escapedOpening[..80]); Console.WriteLine("Legacy failure: " + ex.Message); }
Console.WriteLine($"PASS: {passed} focused parsing checks.");

// Compile the production parser without initializing MAUI or touching app data.
static class FileSystem
{
    public static string AppDataDirectory => throw new InvalidOperationException("Checks must not access app data.");
}
