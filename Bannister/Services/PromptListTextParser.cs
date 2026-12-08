using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bannister.Models;

namespace Bannister.Services;

public sealed record IndexedPromptFields(string Prompt, string? Title = null, string? Hook = null);
public enum PromptListTextFormat
{
    None,
    IndexedAssignments,
    NumberedList,
    BlankLineBlocks,
    Lines
}

public sealed record PromptListParseResult(
    IReadOnlyList<PromptListItem> Items,
    PromptListTextFormat Format);

public sealed record PromptListFormatExample(
    PromptListTextFormat Format,
    string Name,
    string Text);

public static partial class PromptListTextParser
{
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

        if (indexedFields != null)
        {
            var indexed = ParseIndexed(normalized, indexedFields);
            if (indexed.Count > 0)
                return new(indexed, PromptListTextFormat.IndexedAssignments);
            if (LooksLikeIndexedAssignments(normalized, indexedFields))
                return new([], PromptListTextFormat.IndexedAssignments);
        }

        var numbered = ParseNumbered(normalized);
        if (numbered.Count > 0)
            return new(numbered, PromptListTextFormat.NumberedList);

        if (BlankLineRegex().IsMatch(normalized))
            return new(BlankLineRegex().Split(normalized)
                .Select(block => block.Trim())
                .Where(block => block.Length > 0)
                .Select(block => new PromptListItem(block))
                .ToList(), PromptListTextFormat.BlankLineBlocks);

        return new(normalized.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Select(line => new PromptListItem(line))
            .ToList(), PromptListTextFormat.Lines);
    }

    public static IReadOnlyList<PromptListItem> ParseStored(string? text) =>
        Parse(text, new IndexedPromptFields("promptText", "promptTitle", "promptHook"));

    public static string Serialize(
        IEnumerable<PromptListItem> items,
        IndexedPromptFields? fields = null)
    {
        var prompts = items.Where(item => !string.IsNullOrWhiteSpace(item.Prompt)).ToList();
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
            $"(?im)^\\s*{Regex.Escape(field)}\\s*\\[\\s*(\\d+)\\s*\\]\\s*=\\s*\"");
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
            $"(?im)^\\s*{Regex.Escape(name!)}\\s*\\[\\s*\\d+\\s*\\]"));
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

    [GeneratedRegex(@"(?m)^[ \t]*(?:Prompt[ \t]+)?\d+[ \t]*(?:\.|\)|:)[ \t]*", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedPromptRegex();

    [GeneratedRegex(@"\n[ \t]*\n+")]
    private static partial Regex BlankLineRegex();
}
