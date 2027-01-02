namespace Bannister.Services;

/// <summary>Conservative, line-aware tracking: user-edited text is never removed automatically.</summary>
public static class ConsultJarvisSnippetText
{
    public static string Normalize(string text) => text.ReplaceLineEndings("\n");

    public static void Observe(string before, string after, List<ConsultJarvisSnippetInsertion> insertions)
    {
        before = Normalize(before); after = Normalize(after);
        if (before == after) return;
        int start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        int suffix = 0;
        while (suffix < before.Length - start && suffix < after.Length - start && before[^(suffix + 1)] == after[^(suffix + 1)]) suffix++;
        int oldEnd = before.Length - suffix, newEnd = after.Length - suffix;
        int delta = after.Length - before.Length;
        string added = after[start..newEnd];
        // If equal text occurs more than once, a whole-text deletion can have
        // multiple valid diffs. Preserve every ambiguous candidate rather than
        // later deleting a line that may have been edited by the user.
        string removed = before[start..oldEnd];
        for (int i = 0; i < insertions.Count; i++) {
            var entry = insertions[i];
            int first = before.IndexOf(entry.Text, StringComparison.Ordinal);
            if (entry.Text.Length > 0 && removed.Contains(entry.Text, StringComparison.Ordinal) && first >= 0 &&
                before.IndexOf(entry.Text, first + 1, StringComparison.Ordinal) >= 0)
                insertions[i] = entry with { Edited = true };
        }
        ObserveEdit(start, oldEnd, added, delta, insertions);
    }

    private static void ObserveEdit(int start, int oldEnd, string added, int delta, List<ConsultJarvisSnippetInsertion> insertions)
    {
        for (int i = 0; i < insertions.Count; i++) {
            var entry = insertions[i]; int end = entry.Start + entry.Text.Length;
            bool atStart = start == oldEnd && start == entry.Start;
            bool atEnd = start == oldEnd && start == end;
            if (oldEnd < entry.Start || oldEnd == entry.Start && (!atStart || added.EndsWith('\n')))
                insertions[i] = entry with { Start = entry.Start + delta };
            else if (start > end || start == end && (!atEnd || added.StartsWith('\n'))) { }
            else insertions[i] = entry with { Edited = true };
        }
    }

    public static string SetEnabled(string input, string id, string text, bool enabled, List<ConsultJarvisSnippetInsertion> insertions)
    {
        string current = Normalize(input); text = Normalize(text);
        var old = insertions.FirstOrDefault(e => e.Id == id);
        if (old != null && (!enabled || old.Text != text)) {
            insertions.Remove(old);
            int end = old.Start + old.Text.Length;
            if (!old.Edited && old.Start >= 0 && end <= current.Length &&
                current.Substring(old.Start, old.Text.Length) == old.Text &&
                (old.Start == 0 || current[old.Start - 1] == '\n') && (end == current.Length || current[end] == '\n')) {
                int start = old.Start, length = old.Text.Length;
                if (end < current.Length) length++; // Keep surrounding lines separate.
                else if (old.OwnsLeadingNewline && start > 0) { start--; length++; }
                string next = current.Remove(start, length);
                ObserveEdit(start, start + length, "", -length, insertions); current = next;
            }
            old = null;
        }
        if (enabled && old == null && text.Length > 0) {
            bool separator = current.Length > 0 && current[^1] != '\n';
            string next = current + (separator ? "\n" : "") + text;
            ObserveEdit(current.Length, current.Length, next[current.Length..], next.Length - current.Length, insertions);
            insertions.Add(new(id, text, current.Length + (separator ? 1 : 0), separator));
            current = next;
        }
        // Do not normalize existing pasted text when a checkbox leaves it unchanged.
        return current == Normalize(input) ? input : current;
    }
}
