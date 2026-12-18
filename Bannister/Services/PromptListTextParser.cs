using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bannister.Models;

namespace Bannister.Services;

public sealed record IndexedPromptFields(string Prompt, string? Title = null, string? Hook = null);
public enum PromptListTextFormat
{
    None,
    Delimited,
    IndexedAssignments,
    NumberedList,
    BlankLineBlocks,
    Lines
}

public sealed record PromptListParseResult(
    IReadOnlyList<PromptListItem> Items,
    PromptListTextFormat Format,
    IReadOnlyList<PromptListDoNotTag>? DoNotTags = null)
{
    public PromptListDoNotTag TagAt(int index) => DoNotTags != null && index < DoNotTags.Count
        ? DoNotTags[index] : new(false, []);
}

public sealed record PromptListDoNotTag(bool HasLine, IReadOnlyList<string> Values);

public sealed record PromptListFormatExample(
    PromptListTextFormat Format,
    string Name,
    string Text);

public static partial class PromptListTextParser
{
    public static string StrictFormatInstruction(int? expectedCount = null) =>
        "Return only the final prompt list. Start every item with a marker line " +
        "[[PROMPT 1]], [[PROMPT 2]], and so on. Inside each item write " +
        "Title: <short title> on one line, Hook: <hook> on one line, then " +
        "Prompt: <full prompt, which may span lines>. End every item with " +
        "[[END PROMPT]] on its own line. Do not put commentary or code fences " +
        "around the list." + (expectedCount.HasValue
            ? $" Return exactly {expectedCount.Value} marked items."
            : "");
    public static IReadOnlyList<PromptListFormatExample> GetFormatExamples(
        IndexedPromptFields indexedFields)
    {
        var clipItems = new[]
        {
            new PromptListItem("A lantern swings toward the camera.", "Lantern reveal", "What is moving in the dark?"),
            new PromptListItem("Rain freezes in mid-air around the subject.", "Frozen rain", "The storm suddenly stops.")
        };
        return
        [
            new(
                PromptListTextFormat.IndexedAssignments,
                "Clip format",
                Serialize(clipItems, indexedFields)),
            new(
                PromptListTextFormat.NumberedList,
                "Numbered list",
                "1. A lantern swings toward the camera.\n2. Rain freezes in mid-air around the subject."),
            new(
                PromptListTextFormat.BlankLineBlocks,
                "Blank-line-separated blocks",
                "A lantern swings toward the camera.\nThe light reveals a doorway.\n\nRain freezes in mid-air.\nThe subject looks up."),
            new(
                PromptListTextFormat.Lines,
                "One prompt per line",
                "A lantern swings toward the camera.\nRain freezes in mid-air around the subject.")
        ];
    }

    public static IReadOnlyList<PromptListItem> Parse(
        string? text,
        IndexedPromptFields? indexedFields = null) =>
        ParseDetailed(text, indexedFields).Items;

    public static PromptListParseResult ParseDetailed(
        string? text,
        IndexedPromptFields? indexedFields = null)
    {
        string normalized = (text ?? "").ReplaceLineEndings("\n").Trim();
        if (normalized.Length == 0) return new([], PromptListTextFormat.None);
        normalized = NormalizeDelimiterLines(normalized, out bool escapedDelimiters);
        var fenced = Regex.Matches(normalized, @"(?s)```[^\n]*\n(.*?)\n```");
        foreach (Match match in fenced)
        {
            string body = match.Groups[1].Value;
            if (DelimitedPromptRegex().Matches(body).Count > 0 ||
                NumberedPromptRegex().Matches(body).Count > 1 ||
                (indexedFields != null && LooksLikeIndexedAssignments(body, indexedFields)))
            {
                normalized = body.Trim();
                break;
            }
        }
        normalized = string.Join("\n", normalized.Split('\n').Where(line =>
            !Regex.IsMatch(line.Trim(), @"^```(?:[a-zA-Z0-9]*)?$"))).Trim();

        var delimited = ParseDelimited(normalized, escapedDelimiters);
        if (delimited.Count > 0) return Finish(delimited, PromptListTextFormat.Delimited);

        if (indexedFields != null)
        {
            var indexed = ParseIndexed(normalized, indexedFields);
            if (indexed.Count > 0)
                return Finish(indexed, PromptListTextFormat.IndexedAssignments);
            if (LooksLikeIndexedAssignments(normalized, indexedFields))
                return new([], PromptListTextFormat.IndexedAssignments);
        }

        var inlineNumbers = InlineNumberedPromptRegex().Matches(normalized);
        if (inlineNumbers.Count > 1 && !normalized.Contains('\n'))
        {
            var items = new List<PromptListItem>();
            for (int i = 0; i < inlineNumbers.Count; i++)
            {
                int start = inlineNumbers[i].Index + inlineNumbers[i].Length;
                int end = i + 1 < inlineNumbers.Count ? inlineNumbers[i + 1].Index : normalized.Length;
                string item = normalized[start..end].Trim();
                if (item.Length > 0) items.Add(new PromptListItem(item));
            }
            if (items.Count > 1) return Finish(items, PromptListTextFormat.NumberedList);
        }

        var numbered = ParseNumbered(normalized);
        if (numbered.Count > 0)
            return Finish(numbered, PromptListTextFormat.NumberedList);

        var headings = ParseSections(normalized, HeadingPromptRegex());
        if (headings.Count > 0) return Finish(headings, PromptListTextFormat.NumberedList);
        var bullets = ParseSections(normalized, BulletPromptRegex());
        if (bullets.Count > 0) return Finish(bullets, PromptListTextFormat.NumberedList);

        if (BlankLineRegex().IsMatch(normalized))
            return Finish(BlankLineRegex().Split(normalized)
                .Select(block => block.Trim())
                .Where(block => block.Length > 0)
                .Select(block => new PromptListItem(block))
                .ToList(), PromptListTextFormat.BlankLineBlocks);

        var lineItems = new List<PromptListItem>();
        foreach (string line in normalized.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0))
        {
            if (TryReadDoNotLine(line, out _) && lineItems.Count > 0)
                lineItems[^1] = lineItems[^1] with { Prompt = lineItems[^1].Prompt + "\n" + line };
            else lineItems.Add(new PromptListItem(line));
        }
        return Finish(lineItems, PromptListTextFormat.Lines);
    }

    private static PromptListParseResult Finish(IReadOnlyList<PromptListItem> source, PromptListTextFormat format)
    {
        var items = new List<PromptListItem>(source.Count);
        var tags = new List<PromptListDoNotTag>(source.Count);
        foreach (var item in source)
        {
            bool hasLine = false;
            var values = new List<string>();
            var content = new List<string>();
            foreach (string line in item.Prompt.ReplaceLineEndings("\n").Split('\n'))
            {
                if (TryReadDoNotLine(line, out var matches))
                {
                    hasLine = true;
                    values.AddRange(matches);
                }
                else content.Add(line);
            }
            string prompt = string.Join("\n", content).Trim();
            if (prompt.Length == 0) continue;
            items.Add(item with { Prompt = prompt });
            tags.Add(new(hasLine, values.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
        }
        return new(items, format, tags);
    }

    public static PromptListItem WithoutDoNotMetadata(PromptListItem item) =>
        Finish([item], PromptListTextFormat.None).Items.FirstOrDefault() ?? item with { Prompt = "" };

    private static bool TryReadDoNotLine(string line, out IReadOnlyList<string> values)
    {
        values = [];
        string candidate = Regex.Replace(line.Trim(), @"\\([*_`\[\]])", "$1")
            .TrimStart(' ', '\t', '>', '#');
        candidate = Regex.Replace(candidate, @"^[-*•]\s+", "");
        var match = Regex.Match(candidate,
            "^[*_`\\\"']*Do\\s*[- ]?\\s*Nots?[*_`\\\"']*\\s*[:\\-–—]\\s*(.*)$",
            RegexOptions.IgnoreCase);
        if (!match.Success) return false;
        string payload = match.Groups[1].Value.Trim().Trim('*', '_', '`', ' ', '\t');
        payload = payload.Trim('[', ']', ' ', '\t');
        if (payload.Length == 0 || Regex.IsMatch(payload, @"^(?:none|no|n/a|null)$",
                RegexOptions.IgnoreCase)) return true;
        var parts = Regex.Split(payload, @"\s*[,;]\s*")
            .Select(part => part.Trim().Trim('"', '\'', '*', '_', '`', '[', ']', ' '))
            .Where(part => part.Length > 0).ToList();
        if (parts.Count == 1 && Regex.IsMatch(parts[0], @"^\d+(?:\s+\d+)+$"))
            parts = Regex.Split(parts[0], @"\s+").ToList();
        values = parts;
        return true;
    }

    private static string NormalizeDelimiterLines(string text, out bool escapedDelimiters)
    {
        escapedDelimiters = false;
        var lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string original = lines[index].Trim();
            string candidate = original;
            if (candidate.EndsWith('\\')) candidate = candidate[..^1].TrimEnd();
            candidate = candidate.Replace("\\[", "[", StringComparison.Ordinal)
                .Replace("\\]", "]", StringComparison.Ordinal);
            if (!Regex.IsMatch(candidate, @"^\[\[(?:PROMPT\s+\d+|END PROMPT)\]\]$",
                    RegexOptions.IgnoreCase)) continue;
            if (!string.Equals(candidate, original, StringComparison.Ordinal))
                escapedDelimiters = true;
            lines[index] = candidate;
        }
        return string.Join("\n", lines);
    }

    private static List<PromptListItem> ParseDelimited(string text, bool escapedDelimiters)
    {
        var starts = DelimitedPromptRegex().Matches(text);
        if (starts.Count == 0) return [];
        var contentLines = text.Split('\n').Select(line => line.TrimEnd())
            .Where(line => line.Length > 0 &&
                !DelimitedPromptRegex().IsMatch(line) &&
                !Regex.IsMatch(line, @"^\s*\[\[END PROMPT\]\]\s*$", RegexOptions.IgnoreCase))
            .ToList();
        int trailingCount = contentLines.Count(line => line.EndsWith('\\'));
        bool trailingEscapeMode = trailingCount >= 2 &&
            trailingCount * 2 >= contentLines.Count;
        bool markdownEscapeMode = escapedDelimiters || trailingEscapeMode ||
            contentLines.Count(line => Regex.IsMatch(line, @"\\[\[\]*_]")) >= 2;
        var items = new List<PromptListItem>();
        for (int index = 0; index < starts.Count; index++)
        {
            int begin = starts[index].Index + starts[index].Length;
            int end = index + 1 < starts.Count ? starts[index + 1].Index : text.Length;
            string block = Regex.Split(text[begin..end],
                @"(?im)^[ \t]*\[\[END PROMPT\]\][ \t]*$")[0].Trim();
            block = string.Join("\n", block.Split('\n').Select(line =>
                CleanDelimitedContentLine(line, trailingEscapeMode, markdownEscapeMode))).Trim();
            if (block.Length == 0) continue;
            string title = "", hook = "", prompt = "";
            var lines = block.Split('\n');
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex].TrimStart();
                if (line.StartsWith("Title:", StringComparison.OrdinalIgnoreCase))
                { title = line[6..].Trim(); continue; }
                if (line.StartsWith("Hook:", StringComparison.OrdinalIgnoreCase))
                { hook = line[5..].Trim(); continue; }
                string first = line.StartsWith("Prompt:", StringComparison.OrdinalIgnoreCase)
                    ? line[7..].TrimStart() : lines[lineIndex];
                prompt = string.Join("\n", new[] { first }.Concat(lines.Skip(lineIndex + 1))).Trim();
                break;
            }
            if (prompt.Length > 0) items.Add(new PromptListItem(prompt, title, hook));
        }
        return items;
    }

    private static string CleanDelimitedContentLine(string line, bool trailingEscapeMode,
        bool markdownEscapeMode)
    {
        if (trailingEscapeMode)
            line = Regex.Replace(line, @"\\([ \t]*)$", "$1");
        if (!markdownEscapeMode) return line;
        var clean = new StringBuilder(line.Length);
        for (int index = 0; index < line.Length; index++)
        {
            if (line[index] == '\\' && index + 1 < line.Length &&
                "[]*_`#>~(){}.!-+".Contains(line[index + 1]))
                continue;
            clean.Append(line[index]);
        }
        return clean.ToString();
    }

    private static List<PromptListItem> ParseSections(string text, Regex marker)
    {
        var matches = marker.Matches(text);
        if (matches.Count < 2) return [];
        var items = new List<PromptListItem>();
        for (int index = 0; index < matches.Count; index++)
        {
            int begin = matches[index].Index + matches[index].Length;
            int end = index + 1 < matches.Count ? matches[index + 1].Index : text.Length;
            string content = text[begin..end].Trim();
            if (content.Length > 0) items.Add(new PromptListItem(content));
        }
        return items;
    }

    public static IReadOnlyList<PromptListItem> ParseStored(string? text) =>
        Parse(text, new IndexedPromptFields("promptText", "promptTitle", "promptHook"));

    public static string SerializeDelimited(IEnumerable<PromptListItem> items)
    {
        var text = new StringBuilder();
        int number = 0;
        foreach (var source in items)
        {
            var item = WithoutDoNotMetadata(source);
            if (string.IsNullOrWhiteSpace(item.Prompt)) continue;
            number++;
            text.Append("[[PROMPT ").Append(number).AppendLine("]]");
            text.Append("Title: ").AppendLine(item.Title.ReplaceLineEndings(" "));
            text.Append("Hook: ").AppendLine(item.Hook.ReplaceLineEndings(" "));
            text.Append("Prompt: ").AppendLine(item.Prompt.ReplaceLineEndings("\n"));
            text.AppendLine("[[END PROMPT]]");
        }
        return text.ToString().TrimEnd();
    }

    public static string Serialize(
        IEnumerable<PromptListItem> items,
        IndexedPromptFields? fields = null)
    {
        var prompts = items.Select(WithoutDoNotMetadata)
            .Where(item => !string.IsNullOrWhiteSpace(item.Prompt)).ToList();
        if (prompts.All(item => string.IsNullOrWhiteSpace(item.Title) &&
                                string.IsNullOrWhiteSpace(item.Hook) &&
                                !item.Prompt.Contains('\n')))
            return string.Join("\n", prompts.Select(item => item.Prompt.Trim()));

        fields ??= new IndexedPromptFields("promptText", "promptTitle", "promptHook");
        var text = new StringBuilder();
        for (int index = 0; index < prompts.Count; index++)
        {
            int number = index + 1;
            if (!string.IsNullOrWhiteSpace(prompts[index].Title))
                AppendAssignment(text, fields.Title ?? "promptTitle", number, prompts[index].Title);
            if (!string.IsNullOrWhiteSpace(prompts[index].Hook))
                AppendAssignment(text, fields.Hook ?? "promptHook", number, prompts[index].Hook);
            AppendAssignment(text, fields.Prompt, number, prompts[index].Prompt);
            if (index + 1 < prompts.Count) text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    public static IReadOnlyList<PromptListItem> ParseIndexed(string text, IndexedPromptFields fields)
    {
        string normalized = (text ?? "").ReplaceLineEndings("\n");
        var prompts = ParseAssignments(normalized, fields.Prompt);
        if (prompts.Count == 0) return [];
        var titles = fields.Title == null
            ? new SortedDictionary<int, string>()
            : ParseAssignments(normalized, fields.Title);
        var hooks = fields.Hook == null
            ? new SortedDictionary<int, string>()
            : ParseAssignments(normalized, fields.Hook);
        return prompts.OrderBy(pair => pair.Key)
            .Select(pair => new PromptListItem(
                pair.Value,
                titles.GetValueOrDefault(pair.Key, ""),
                hooks.GetValueOrDefault(pair.Key, "")))
            .ToList();
    }

    private static SortedDictionary<int, string> ParseAssignments(string text, string field)
    {
        var values = new SortedDictionary<int, string>();
        var matches = Regex.Matches(text,
            $"(?i)\\b{Regex.Escape(field)}\\s*\\[\\s*(\\d+)\\s*\\]\\s*=\\s*\"");
        foreach (Match match in matches)
        {
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int number)) continue;
            int position = match.Index + match.Length;
            var value = new StringBuilder();
            bool escaped = false;
            while (position < text.Length)
            {
                char character = text[position++];
                if (escaped)
                {
                    value.Append(character is '"' or '\\' ? character : $"\\{character}");
                    escaped = false;
                }
                else if (character == '\\') escaped = true;
                else if (character == '"') break;
                else value.Append(character);
            }
            if (escaped) value.Append('\\');
            values[number] = value.ToString().ReplaceLineEndings("\n").Trim();
        }
        return values;
    }

    private static bool LooksLikeIndexedAssignments(string text, IndexedPromptFields fields)
    {
        var names = new[] { fields.Prompt, fields.Title, fields.Hook }
            .Where(name => !string.IsNullOrWhiteSpace(name));
        return names.Any(name => Regex.IsMatch(text,
            $"(?i)\\b{Regex.Escape(name!)}\\s*\\[\\s*\\d+\\s*\\]"));
    }

    private static List<PromptListItem> ParseNumbered(string text)
    {
        var matches = NumberedPromptRegex().Matches(text);
        if (matches.Count == 0) return [];
        var items = new List<PromptListItem>();
        for (int index = 0; index < matches.Count; index++)
        {
            int start = matches[index].Index + matches[index].Length;
            int end = index + 1 < matches.Count ? matches[index + 1].Index : text.Length;
            string prompt = text[start..end].Trim();
            if (index == matches.Count - 1)
            {
                var paragraphs = BlankLineRegex().Split(prompt);
                if (paragraphs.Length > 1 && Regex.IsMatch(paragraphs[^1].Trim(),
                    @"^(?:Let me know|I hope|Hope this|If you|Would you|I can|Note)\b",
                    RegexOptions.IgnoreCase))
                    prompt = string.Join("\n\n", paragraphs[..^1]).Trim();
            }
            if (prompt.Length > 0) items.Add(new PromptListItem(prompt));
        }
        return items;
    }

    private static void AppendAssignment(StringBuilder text, string field, int number, string value) =>
        text.Append(field).Append('[').Append(number).Append("] = \"")
            .Append((value ?? "").ReplaceLineEndings("\n")
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal))
            .AppendLine("\";");

    [GeneratedRegex(@"(?m)^[ \t]*(?:#\s*\d+[ \t]*(?:\.|\)|:)?|(?:Prompt[ \t]+)?\d+[ \t]*(?:\.|\)|:))[ \t]*", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedPromptRegex();

    [GeneratedRegex(@"(?im)^\s*\[\[PROMPT\s+\d+\]\]\s*$")]
    private static partial Regex DelimitedPromptRegex();

    [GeneratedRegex(@"(?im)^\s*#{1,6}\s+(?:Prompt\s+\d+\s*[:.\-]?\s*)?")]
    private static partial Regex HeadingPromptRegex();

    [GeneratedRegex(@"(?m)^[ \t]*[-*•][ \t]+")]
    private static partial Regex BulletPromptRegex();

    [GeneratedRegex(@"(?<!\w)(?:#\s*)?\d+[.)][ \t]+")]
    private static partial Regex InlineNumberedPromptRegex();

    [GeneratedRegex(@"\n[ \t]*\n+")]
    private static partial Regex BlankLineRegex();
}
