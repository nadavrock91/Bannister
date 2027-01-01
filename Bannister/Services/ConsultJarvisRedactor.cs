using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bannister.Services;

internal static class ConsultJarvisRedactor
{
    private static readonly Regex Protected = new(
        "(\\[PRIVATE_REF:\\d+\\]|\\b(?:addPoint|addPriority|addGame|addCategory|setPriority|archivePoint|updatePoint)\\s*\\[\\s*\\d+\\s*\\]\\s*=|\"(?:[^\"\\\\]|\\\\.)*\"\\s*:|(?:BEGIN|END) (?:RECOMMENDATION|DATA POINTS|ASSUMPTIONS)|(?:DISCUSSION|DIRECT|EXTRACTION) INSTRUCTIONS:|Page context:|Page recommendation requirements and example:|\\b\\d+\\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    // One literal matcher per snapshot, rather than splitting/rebuilding variants for every name and row.
    internal static Func<string, string> Create(IEnumerable<(int Id, string Name)> names)
    {
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var activity in names.Where(a => !string.IsNullOrWhiteSpace(a.Name)).OrderByDescending(a => a.Name.Length))
        {
            string normalized = activity.Name.Replace('_', ' ');
            foreach (string variant in new[] { activity.Name, normalized,
                JsonSerializer.Serialize(activity.Name)[1..^1], JsonSerializer.Serialize(normalized)[1..^1],
                activity.Name.Replace("\\", "\\\\").Replace("\"", "\\\""), normalized.Replace("\\", "\\\\").Replace("\"", "\\\"") })
                if (!string.IsNullOrWhiteSpace(variant)) replacements.TryAdd(variant, $"[PRIVATE_REF:{activity.Id}]");
        }
        if (replacements.Count == 0) return text => text;
        var matcher = new Regex(string.Join("|", replacements.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return text =>
        {
            var parts = Protected.Split(text);
            for (int index = 0; index < parts.Length; index += 2)
                parts[index] = matcher.Replace(parts[index], match => replacements[match.Value]);
            return string.Concat(parts);
        };
    }
}
