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
int passed = 0;
// Windows Editor uses real CR-only separators. Exercise the page's actual snapshot,
// on-disk JSON save, reload, privacy transform, section extraction and parser.
string windowsPaste = paste.ReplaceLineEndings("\r");
string pointLine = "addPoint[1] = A point with a literal \\r and C:\\notes\\test";
var draft = new ConsultJarvisSession
{
    Topic = "topic\rsecond line", Context = "context\rsecond line",
    Conversation = "discussion\rsecond line\r" + @"literal \r \n \t",
    Answer = pointLine + "\r" + windowsPaste, DiscussionPrompt = "prompt\rsecond line"
};
var redact = ConsultJarvisRedactor.Create([(123, "A private name absent from this fixture")]);
try
{
    for (int reload = 1; reload <= 2; reload++)
    {
        var snapshot = draft.Snapshot();
        await ConsultJarvisSessionStore.SaveAsync("check", "windows-cr", snapshot);
        string disk = await File.ReadAllTextAsync(ConsultJarvisSessionStore.PathFor("check", "windows-cr"));
        var loaded = await ConsultJarvisSessionStore.ReadAsync("check", "windows-cr") ?? throw new Exception("Session missing");
        foreach (var property in typeof(ConsultJarvisSession).GetProperties().Where(p => p.PropertyType == typeof(string)))
            if (!Equals(property.GetValue(snapshot), property.GetValue(loaded))) throw new Exception("Changed session text: " + property.Name);
        loaded.Answer = redact(loaded.Answer); loaded.Conversation = redact(loaded.Conversation);
        if (loaded.Answer != snapshot.Answer || loaded.Conversation != snapshot.Conversation) throw new Exception("Privacy transform changed line breaks");
        string extracted = Regex.Match(loaded.Answer, @"BEGIN RECOMMENDATION\s*([\s\S]*?)\s*END RECOMMENDATION").Groups[1].Value;
        Console.WriteLine($"Windows CR round trip {reload}: disk has JSON-escaped CR={disk.Contains(@"\r")}; reloaded answer unchanged={loaded.Answer == snapshot.Answer}; parser first character U+{(int)extracted[0]:X4}");
        if (!ConsultJarvisSessionStore.TryRecommendation(loaded.Answer, out var recommendation, out var failure) || recommendation.GetRawText() != json)
            throw new Exception("CR-only saved recommendation failed: " + failure);
        string pointSection = ConsultJarvisSessionStore.DataPointSection(loaded.Answer).ReplaceLineEndings("\n");
        if (pointSection.TrimEnd() != pointLine) throw new Exception("Point import text changed");
        draft = loaded;
        passed++;
    }
    var stale = draft.Snapshot();
    await ConsultJarvisSessionStore.SaveAsync("check", "spots", draft.Snapshot());
    await ConsultJarvisSessionStore.SaveAsync("check", "context", new ConsultJarvisSession { Conversation = "Context-only draft" });
    var isolated = await ConsultJarvisSessionStore.ReadAsync("check", "context");
    if (isolated?.Conversation != "Context-only draft" || isolated.UpdatedAtUtc == null) throw new Exception("Draft isolation/timestamp failed");
    passed++;
    draft.FinishedAtUtc = DateTime.UtcNow;
    await ConsultJarvisSessionStore.SaveAsync("check", "spots", draft.Snapshot());
    await ConsultJarvisSessionStore.SaveAsync("check", "spots", stale);
    var finished = await ConsultJarvisSessionStore.ReadAsync("check", "spots");
    if (finished?.FinishedAtUtc == null) throw new Exception("Delayed save resurrected a finished draft");
    passed++;
    var fresh = new ConsultJarvisSession();
    await ConsultJarvisSessionStore.SaveAsync("check", "spots", fresh);
    var reopened = await ConsultJarvisSessionStore.ReadAsync("check", "spots");
    var history = await ConsultJarvisSessionStore.HistoryAsync("check", "spots");
    if (reopened?.SessionId == draft.SessionId || reopened?.Conversation != "" || reopened.Answer != "" || reopened.FinishedAtUtc != null)
        throw new Exception("Fresh session retained finished text");
    if (history.Count != 1 || history[0].Conversation != draft.Conversation || history[0].Answer != draft.Answer)
        throw new Exception("Finished history was lost");
    passed++;
    if ((await ConsultJarvisSessionStore.ReadAsync("check", "context"))?.Conversation != "Context-only draft" ||
        await ConsultJarvisSessionStore.ReadAsync("other user", "context") != null) throw new Exception("Caller/user isolation failed");
    passed++;
}
finally { if (Directory.Exists(FileSystem.AppDataDirectory)) Directory.Delete(FileSystem.AppDataDirectory, true); }
string Block(string value) => "BEGIN RECOMMENDATION\n" + value + "\nEND RECOMMENDATION";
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
Check("CR-only editor", paste.ReplaceLineEndings("\r"), json);
Check("literal CR transport", "BEGIN RECOMMENDATION\\r" + json + "\\rEND RECOMMENDATION", json);
Check("double-escaped CR transport", "BEGIN RECOMMENDATION\\\\r" + json + "\\\\rEND RECOMMENDATION", json);
string previousCandidate = ("\\\\r" + json).Replace("\\r", "\r");
Console.WriteLine("Previous fallback first characters: " + string.Join(" ", previousCandidate.Take(3).Select(c => $"U+{(int)c:X4}")));
Console.WriteLine("Previous preview prefix: " + previousCandidate[..20].Replace("\r", "\\r"));
Check("backslash followed by real CR from previous fallback", Block(previousCandidate), json);
Check("mixed transport whitespace", "BEGIN RECOMMENDATION\\r\\n\\t" + json + "\\t\\r\\nEND RECOMMENDATION", json);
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
Check("transport whitespace preserves JSON string escapes", "BEGIN RECOMMENDATION\\\\r" + special + "\\rEND RECOMMENDATION", special);
Check("escaped whitespace between JSON tokens", Block(json.Replace(",\"", ",\\r\\n\\t\"")), json);
Check("markdown inside values", Block(special.Replace("_", "\\_").Replace("[", "\\[").Replace("]", "\\]").Replace("*", "\\*")), special);
Check("stringified with legitimate escapes", Block(JsonSerializer.Serialize(special)), special);
Check("combined clipboard formatting", Block("```json\r\n" + json.Replace('"', '\u201D').Replace("[", "\\[").Replace("]", "\\]") + "\r\n```"), json);
foreach (string invalid in new[] { Block("{broken}"), Block("[1,2]"), paste + "\n" + paste, "no block" })
{
    if (ConsultJarvisSessionStore.TryRecommendation(invalid, out _, out _)) throw new Exception("Accepted invalid input");
    passed++;
}
if (ConsultJarvisSessionStore.TryRecommendation(Block("\\bad"), out _, out var diagnostic) ||
    !diagnostic.Contains("Parser input (first 200 characters, JSON-escaped): \"\\\\bad\"") ||
    !diagnostic.Contains("First character: U+005C")) throw new Exception("Missing parser input preview");
passed++;
// Reproduce the reported byte-zero failure with an actually escaped opening brace.
string escapedOpening = "\\" + json;
try { JsonDocument.Parse(escapedOpening); throw new Exception("Expected legacy parser failure"); }
catch (JsonException ex) { Console.WriteLine("Escaped clipboard legacy parser input prefix: " + escapedOpening[..80]); Console.WriteLine("Legacy failure: " + ex.Message); }
Console.WriteLine($"PASS: {passed} focused parsing checks.");

// Isolate production session I/O in a disposable OS-temp directory, never user app data.
static class FileSystem
{
    public static string AppDataDirectory { get; } = Path.Combine(Path.GetTempPath(), "BannisterConsultJarvisChecks-" + Guid.NewGuid().ToString("N"));
}
