using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bannister.Models;

namespace Bannister.Services;

public sealed record IndexedPromptFields(string Prompt, string? Title = null, string? Hook = null);

public static partial class PromptListTextParser
{
    public static IReadOnlyList<PromptListItem> Parse(
        string? text,
        IndexedPromptFields? indexedFields = null)
    {
        string normalized = (text ?? "").ReplaceLineEndings("\n").Trim();
        if (normalized.Length == 0) return [];

        if (indexedFields != null)
        {
            var indexed = ParseIndexed(normalized, indexedFields);
            if (indexed.Count > 0) return indexed;
        }

        var numbered = ParseNumbered(normalized);
        if (numbered.Count > 0) return numbered;

        if (BlankLineRegex().IsMatch(normalized))
            return BlankLineRegex().Split(normalized)
                .Select(block => block.Trim())
                .Where(block => block.Length > 0)
                .Select(block => new PromptListItem(block))
                .ToList();

        return normalized.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Select(line => new PromptListItem(line))
            .ToList();
    }

    public static IReadOnlyList<PromptListItem> ParseStored(string? text) =>
        Parse(text, new IndexedPromptFields("promptText", "promptTitle", "promptHook"));

    public static string Serialize(IEnumerable<PromptListItem> items)
    {
        var prompts = items.Where(item => !string.IsNullOrWhiteSpace(item.Prompt)).ToList();
        if (prompts.All(item => string.IsNullOrWhiteSpace(item.Title) &&
                                string.IsNullOrWhiteSpace(item.Hook) &&
                                !item.Prompt.Contains('\n')))
            return string.Join("\n", prompts.Select(item => item.Prompt.Trim()));

        var text = new StringBuilder();
        for (int index = 0; index < prompts.Count; index++)
        {
            int number = index + 1;
            if (!string.IsNullOrWhiteSpace(prompts[index].Title))
                AppendAssignment(text, "promptTitle", number, prompts[index].Title);
            if (!string.IsNullOrWhiteSpace(prompts[index].Hook))
                AppendAssignment(text, "promptHook", number, prompts[index].Hook);
            AppendAssignment(text, "promptText", number, prompts[index].Prompt);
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
