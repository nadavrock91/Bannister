using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using Bannister.Models;

namespace Bannister.Services;

public sealed class PromptTemplateDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "any";
    public string Name { get; set; } = "Template";
    public string Body { get; set; } = "";
    public string ExtraDoNots { get; set; } = "";
    public string MigrationKey { get; set; } = "";
    public bool IsBuiltIn { get; set; }
    [JsonIgnore]
    public string ExternalSourceKey { get; set; } = "";
    [JsonIgnore]
    public string ExternalGroup { get; set; } = "";
}

public sealed class PromptGenerationDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "any";
    public string Name { get; set; } = "Generation";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public List<PromptListItem> Items { get; set; } = [];
    public string MigrationKey { get; set; } = "";
}

public sealed class TemplatePromptCatalog
{
    public List<PromptTemplateDefinition> Templates { get; set; } = [];
    public List<PromptGenerationDefinition> Generations { get; set; } = [];
    public List<string> DeletedMigrationKeys { get; set; } = [];
    public Dictionary<string, string> LastUsed { get; set; } = [];
}

// Device-local catalog. Callers may supply a synced legacy source and mirror writes through callbacks.
public sealed class TemplatePromptStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string PathFor(string username)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(username.ToLowerInvariant())));
        return Path.Combine(FileSystem.AppDataDirectory, "PromptTemplates", key + ".json");
    }

    private static async Task<TemplatePromptCatalog> ReadAsync(string path)
    {
        if (!File.Exists(path) && File.Exists(path + ".tmp")) File.Move(path + ".tmp", path);
        if (!File.Exists(path)) return new TemplatePromptCatalog();
        return JsonSerializer.Deserialize<TemplatePromptCatalog>(await File.ReadAllTextAsync(path), Json)
            ?? new TemplatePromptCatalog();
    }

    private static async Task WriteAsync(string path, TemplatePromptCatalog catalog)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(catalog, Json), Encoding.UTF8);
        File.Move(temp, path, true);
    }

    public async Task<IReadOnlyList<PromptTemplateDefinition>> GetTemplatesAsync(string username, string kind,
        IReadOnlyList<PromptTemplateDefinition>? imports = null, bool refreshImports = false)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            bool changed = false;
            foreach (var incoming in imports ?? [])
            {
                if (incoming.MigrationKey.Length == 0 || catalog.DeletedMigrationKeys.Contains(incoming.MigrationKey)) continue;
                var existing = catalog.Templates.FirstOrDefault(t => t.MigrationKey == incoming.MigrationKey);
                if (existing == null) { catalog.Templates.Add(incoming); changed = true; }
                else if (refreshImports && (existing.Name != incoming.Name || existing.Body != incoming.Body ||
                                               existing.ExtraDoNots != incoming.ExtraDoNots))
                {
                    existing.Name = incoming.Name; existing.Body = incoming.Body;
                    existing.ExtraDoNots = incoming.ExtraDoNots; changed = true;
                }
            }
            if (changed) await WriteAsync(path, catalog);
            return catalog.Templates.Where(t => t.Kind == kind || t.Kind == "any")
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        finally { Gate.Release(); }
    }

    public async Task SaveTemplateAsync(string username, PromptTemplateDefinition template)
    {
        if (template.IsBuiltIn) throw new InvalidOperationException("Duplicate a built-in template before editing it.");
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            var existing = catalog.Templates.FirstOrDefault(t => t.Id == template.Id);
            if (existing == null) catalog.Templates.Add(template);
            else
            {
                existing.Kind = template.Kind; existing.Name = template.Name;
                existing.Body = template.Body; existing.ExtraDoNots = template.ExtraDoNots;
                existing.MigrationKey = template.MigrationKey;
            }
            await WriteAsync(path, catalog);
        }
        finally { Gate.Release(); }
    }

    public async Task DeleteTemplateAsync(string username, string id)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            var item = catalog.Templates.FirstOrDefault(t => t.Id == id);
            if (item == null) return;
            catalog.Templates.Remove(item);
            if (item.MigrationKey.Length > 0 && !catalog.DeletedMigrationKeys.Contains(item.MigrationKey))
                catalog.DeletedMigrationKeys.Add(item.MigrationKey);
            await WriteAsync(path, catalog);
        }
        finally { Gate.Release(); }
    }

    public async Task<string?> GetLastUsedAsync(string username, string kind)
    {
        await Gate.WaitAsync();
        try { return (await ReadAsync(PathFor(username))).LastUsed.GetValueOrDefault(kind); }
        finally { Gate.Release(); }
    }

    public async Task SetLastUsedAsync(string username, string kind, string id)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            catalog.LastUsed[kind] = id;
            await WriteAsync(path, catalog);
        }
        finally { Gate.Release(); }
    }

    public async Task SaveGenerationAsync(string username, PromptGenerationDefinition generation)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            if (!catalog.Generations.Any(g => g.Id == generation.Id ||
                generation.MigrationKey.Length > 0 && g.MigrationKey == generation.MigrationKey))
                catalog.Generations.Add(generation);
            await WriteAsync(path, catalog);
        }
        finally { Gate.Release(); }
    }

    public async Task<IReadOnlyList<PromptGenerationDefinition>> GetGenerationsAsync(string username, string kind,
        IReadOnlyList<PromptGenerationDefinition>? imports = null)
    {
        await Gate.WaitAsync();
        try
        {
            string path = PathFor(username);
            var catalog = await ReadAsync(path);
            bool changed = false;
            foreach (var incoming in imports ?? [])
                if (incoming.MigrationKey.Length > 0 && !catalog.Generations.Any(g => g.MigrationKey == incoming.MigrationKey))
                { catalog.Generations.Add(incoming); changed = true; }
            if (changed) await WriteAsync(path, catalog);
            return catalog.Generations.Where(g => g.Kind == kind)
                .OrderByDescending(g => g.CreatedUtc).ToList();
        }
        finally { Gate.Release(); }
    }
}

public sealed record PromptContextBlock(string Key, string Text, string Heading = "", bool AppendIfUnused = false);

public static class TemplatePromptBuilder
{
    public static string Build(PromptTemplateDefinition template,
        IReadOnlyDictionary<string, string>? placeholders = null,
        IReadOnlyList<PromptContextBlock>? context = null,
        IReadOnlyList<string>? doNots = null)
    {
        string body = template.Body.ReplaceLineEndings("\n").Trim();
        foreach (var pair in placeholders ?? new Dictionary<string, string>())
            body = Replace(body, pair.Key, pair.Value.ReplaceLineEndings("\n").Trim());
        var trailing = new List<string>();
        foreach (var block in context ?? [])
        {
            bool used = body.Contains("{" + block.Key + "}", StringComparison.OrdinalIgnoreCase);
            body = Replace(body, block.Key, block.Text.ReplaceLineEndings("\n").Trim());
            if (!used && block.AppendIfUnused && block.Text.Length > 0)
                trailing.Add((block.Heading.Length > 0 ? block.Heading + "\n" : "") + block.Text.Trim());
        }
        var exclusions = (doNots ?? []).Concat(template.ExtraDoNots.ReplaceLineEndings("\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries))
            .Select(value => value.Trim()).Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string exclusionBlock = exclusions.Count == 0 ? "" :
            "ABSOLUTE EXCLUSIONS — do not generate any variation that includes any of the following, even partially:\n" +
            string.Join("\n", exclusions.Select(value => "- " + value));
        bool hasExclusionsPlaceholder = body.Contains("{exclusions}", StringComparison.OrdinalIgnoreCase);
        body = Replace(body, "exclusions", exclusionBlock.Length == 0 ? "" : "\n\n" + exclusionBlock);
        body = Replace(body, "do_nots", exclusionBlock);
        if (!hasExclusionsPlaceholder && exclusionBlock.Length > 0 &&
            !template.Body.Contains("{do_nots}", StringComparison.OrdinalIgnoreCase))
            trailing.Add(exclusionBlock);
        if (trailing.Count > 0) body = body.TrimEnd() + "\n\n" + string.Join("\n\n", trailing);
        return body.Trim();
    }

    private static string Replace(string text, string key, string value) =>
        Regex.Replace(text, "\\{" + Regex.Escape(key) + "\\}", _ => value, RegexOptions.IgnoreCase);

    public static IReadOnlyList<PromptListItem> Parse(string text, IndexedPromptFields? fields = null) =>
        PromptListTextParser.ParseDetailed(text.ReplaceLineEndings("\n"), fields).Items;
}
