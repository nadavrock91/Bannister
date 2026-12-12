namespace Bannister.Views;

internal static class LlmImportHeader
{
    internal static async Task<bool> ValidateAsync(
        string text,
        string headerKind,
        string currentKey,
        string currentName,
        string mismatchTitle,
        string unverifiedTitle,
        Func<string, Task<string?>> findOtherNameAsync,
        Func<string, string, Task<bool>> confirmOverrideAsync)
    {
        TryReadKey(text, headerKind, out string? key);
        if (string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(key))
        {
            string? otherName = await findOtherNameAsync(key);
            if (otherName != null)
            {
                return await confirmOverrideAsync(
                    mismatchTitle,
                    $"This answer is for {otherName}, but you're importing into {currentName}.");
            }
        }

        return await confirmOverrideAsync(
            unverifiedTitle,
            $"This answer can't be verified as belonging to {currentName}.");
    }

    internal static bool IsFenceLine(string line) =>
        IsCleanedFenceLine(CleanCopiedHeaderLine(line));

    internal static bool IsHeaderLine(string line, string headerKind)
    {
        string cleaned = CleanCopiedHeaderLine(line);
        string[] parts = cleaned.Split('|');
        return parts.Length > 0 && string.Equals(
            StripMarkdownWrapper(parts[0]).Trim(),
            headerKind,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadKey(string text, string headerKind, out string? key)
    {
        key = null;
        foreach (string rawLine in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = CleanCopiedHeaderLine(rawLine);
            if (line.Length == 0 || IsCleanedFenceLine(line)) continue;
            if (!IsHeaderLine(line, headerKind)) return false;

            string[] parts = line.Split('|');
            if (parts.Length != 3) return false;
            string candidate = RemoveCopyArtifacts(
                StripMarkdownWrapper(parts[1])).Trim();
            candidate = string.Concat(candidate.Where(character =>
                !char.IsWhiteSpace(character)));
            if (candidate.Length == 0) return false;
            key = candidate;
            return true;
        }
        return false;
    }

    private static string CleanCopiedHeaderLine(string value)
    {
        string cleaned = RemoveCopyArtifacts(value)
            .Replace('\u00A0', ' ')
            .Trim();
        if (cleaned.StartsWith('>'))
            cleaned = cleaned[1..].TrimStart();
        if (cleaned.Length > 6 &&
            ((cleaned.StartsWith("```", StringComparison.Ordinal) &&
              cleaned.EndsWith("```", StringComparison.Ordinal)) ||
             (cleaned.StartsWith("~~~", StringComparison.Ordinal) &&
              cleaned.EndsWith("~~~", StringComparison.Ordinal))))
            cleaned = cleaned[3..^3].Trim();
        return StripMarkdownWrapper(cleaned).Trim();
    }

    private static string RemoveCopyArtifacts(string value) =>
        string.Concat(value.Where(character => character is not
            ('\uFEFF' or '\u200B' or '\u200C' or '\u200D' or '\u2060')));

    private static bool IsCleanedFenceLine(string line) =>
        line.StartsWith("```", StringComparison.Ordinal) ||
        line.StartsWith("~~~", StringComparison.Ordinal) ||
        line.All(character => character == '`' || character == '~');

    private static string StripMarkdownWrapper(string value)
    {
        string result = value.Trim();
        bool changed;
        do
        {
            changed = false;
            foreach ((string start, string end) in new[]
            {
                ("**", "**"), ("__", "__"), ("~~", "~~"),
                ("`", "`"), ("*", "*"), ("_", "_")
            })
            {
                if (result.Length <= start.Length + end.Length ||
                    !result.StartsWith(start, StringComparison.Ordinal) ||
                    !result.EndsWith(end, StringComparison.Ordinal) ||
                    result.IndexOf(end, start.Length, StringComparison.Ordinal) !=
                        result.Length - end.Length)
                    continue;
                result = result[start.Length..^end.Length].Trim();
                changed = true;
                break;
            }
        } while (changed);
        return result;
    }
}
