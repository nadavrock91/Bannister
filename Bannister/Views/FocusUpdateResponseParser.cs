using System.Text.RegularExpressions;

namespace Bannister.Views;

internal sealed record ParsedFocusAdd(int Position, string Text);
internal sealed record ParsedFocusMove(int Id, int NewPosition, string Reason);
internal sealed record ParsedFocusArchive(int Id, string Reason);
internal sealed record FocusUpdateParseResult(
    List<ParsedFocusAdd> AddPoints,
    List<ParsedFocusMove> MovePoints,
    List<ParsedFocusArchive> ArchivePoints,
    List<string> Warnings);

internal static class FocusUpdateResponseParser
{
    private static readonly Regex Assignment = new(
        @"^[ \t]*focusUpdate\.(?<kind>AddPoint|MovePoint|ArchivePoint)\s*\[\s*(?<index>\d+)\s*\]\s*\.\s*(?<property>[A-Za-z]+)\s*=",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Candidate = new(
        @"^[ \t]*focusUpdate\.", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static FocusUpdateParseResult Parse(string response)
    {
        var result = new FocusUpdateParseResult([], [], [], []);
        var normalized = response.ReplaceLineEndings("\n");
        var matches = Assignment.Matches(normalized).Cast<Match>().ToList();
        foreach (Match candidate in Candidate.Matches(normalized))
            if (!matches.Any(match => match.Index == candidate.Index))
                result.Warnings.Add($"Skipped unrecognized focusUpdate line {Line(normalized, candidate.Index)}.");

        var groups = new Dictionary<(string Kind, int Index), Dictionary<string, string>>();
        foreach (var (match, offset) in matches.Select((match, offset) => (match, offset)))
        {
            string kind = match.Groups["kind"].Value.ToLowerInvariant();
            string property = match.Groups["property"].Value.ToLowerInvariant();
            if (!int.TryParse(match.Groups["index"].Value, out int index) || index < 1)
            {
                result.Warnings.Add($"Skipped invalid index on line {Line(normalized, match.Index)}.");
                continue;
            }
            bool supported = kind switch
            {
                "addpoint" => property is "position" or "text",
                "movepoint" => property is "id" or "newposition" or "reason",
                "archivepoint" => property is "id" or "reason",
                _ => false
            };
            if (!supported)
            {
                result.Warnings.Add($"Skipped {kind}[{index}].{property}: unsupported property.");
                continue;
            }
            int end = offset + 1 < matches.Count ? matches[offset + 1].Index : normalized.Length;
            string raw = normalized[(match.Index + match.Length)..end];
            string? value = property is "text" or "reason" ? Quoted(raw) : Number(raw);
            if (value == null)
            {
                result.Warnings.Add($"Skipped malformed {kind}[{index}].{property} on line {Line(normalized, match.Index)}.");
                continue;
            }
            var key = (kind, index);
            if (!groups.TryGetValue(key, out var fields)) groups[key] = fields = new(StringComparer.OrdinalIgnoreCase);
            if (fields.ContainsKey(property))
                result.Warnings.Add($"Repeated {kind}[{index}].{property}; using the last valid value.");
            fields[property] = value;
        }

        foreach (var group in groups.OrderBy(group => group.Key.Kind).ThenBy(group => group.Key.Index))
        {
            var fields = group.Value;
            var (kind, index) = group.Key;
            if (kind == "addpoint")
            {
                if (fields.TryGetValue("position", out var positionText) &&
                    int.TryParse(positionText, out int position) && position > 0 &&
                    fields.TryGetValue("text", out var text) && !string.IsNullOrWhiteSpace(text))
                    result.AddPoints.Add(new(position, text));
                else result.Warnings.Add($"Skipped AddPoint[{index}]: Position must be positive and Text must be present.");
            }
            else if (kind == "movepoint")
            {
                if (fields.TryGetValue("id", out var idText) && int.TryParse(idText, out int id) && id > 0 &&
                    fields.TryGetValue("newposition", out var positionText) &&
                    int.TryParse(positionText, out int position) && position > 0)
                    result.MovePoints.Add(new(id, position, fields.GetValueOrDefault("reason", "")));
                else result.Warnings.Add($"Skipped MovePoint[{index}]: Id and NewPosition must be positive integers.");
            }
            else if (kind == "archivepoint")
            {
                if (fields.TryGetValue("id", out var idText) && int.TryParse(idText, out int id) && id > 0)
                    result.ArchivePoints.Add(new(id, fields.GetValueOrDefault("reason", "")));
                else result.Warnings.Add($"Skipped ArchivePoint[{index}]: Id must be a positive integer.");
            }
        }
        return result;
    }

    private static string? Number(string raw)
    {
        var match = Regex.Match(raw, @"^\s*(\d+)\s*(?:;|(?=\r?\n|$))", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? Quoted(string raw)
    {
        raw = raw.TrimStart();
        if (!raw.StartsWith('"')) return null;
        int closing = -1;
        for (int i = 1; i < raw.Length; i++)
        {
            if (raw[i] != '"' || Escaped(raw, i)) continue;
            int next = i + 1;
            while (next < raw.Length && (raw[next] == ' ' || raw[next] == '\t')) next++;
            if (next < raw.Length && raw[next] == ';') { closing = i; continue; }
            if (next == raw.Length || raw[next] == '\n') closing = i;
        }
        if (closing < 0) return null;
        return raw[1..closing].Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();
    }

    private static bool Escaped(string text, int quote)
    {
        int slashCount = 0;
        for (int i = quote - 1; i >= 0 && text[i] == '\\'; i--) slashCount++;
        return slashCount % 2 != 0;
    }

    private static int Line(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;
}
