using System.Text.Json;

namespace Bannister.Services;

public sealed record VercelProjectLink(
    string ProjectId,
    string ProjectName,
    string OrgId,
    string ProjectDirectory,
    string? ProductionUrl);

public static class VercelProjectLinkReader
{
    public static async Task<VercelProjectLink?> ReadAsync(
        string projectFolder, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectFolder) || !Directory.Exists(projectFolder))
            return null;

        string workingFolder;
        try { workingFolder = NormalizePath(projectFolder); }
        catch { return null; }

        string projectJson = Path.Combine(workingFolder, ".vercel", "project.json");
        var singleProject = await ReadProjectJsonAsync(
            projectJson, workingFolder, cancellationToken);
        if (singleProject != null) return singleProject;

        for (string? candidate = workingFolder; candidate != null;
             candidate = Directory.GetParent(candidate)?.FullName)
        {
            string repoJson = Path.Combine(candidate, ".vercel", "repo.json");
            var repositoryProject = await ReadRepoJsonAsync(
                repoJson, candidate, workingFolder, cancellationToken);
            if (repositoryProject != null) return repositoryProject;
        }
        return null;
    }

    private static async Task<VercelProjectLink?> ReadProjectJsonAsync(
        string path, string projectFolder, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(path, cancellationToken));
            var root = document.RootElement;
            string id = ReadString(root, "projectId");
            string name = ReadString(root, "projectName");
            if (id.Length == 0 && name.Length == 0) return null;
            return new(
                id,
                name.Length > 0 ? name : id,
                ReadString(root, "orgId"),
                projectFolder,
                ReadProductionUrl(root));
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static async Task<VercelProjectLink?> ReadRepoJsonAsync(
        string path, string repositoryRoot, string workingFolder,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(path, cancellationToken));
            var root = document.RootElement;
            if (!root.TryGetProperty("projects", out var projects) ||
                projects.ValueKind != JsonValueKind.Array)
                return null;

            var matches = new List<(JsonElement Project, string Folder, int Depth)>();
            foreach (var project in projects.EnumerateArray())
            {
                if (project.ValueKind != JsonValueKind.Object) continue;
                string directory = ReadString(project, "directory");
                string mappedFolder;
                try
                {
                    mappedFolder = NormalizePath(directory.Length == 0 || directory == "."
                        ? repositoryRoot
                        : Path.Combine(repositoryRoot,
                            directory.Replace('/', Path.DirectorySeparatorChar)));
                }
                catch { continue; }
                if (!IsSameOrChild(workingFolder, mappedFolder)) continue;
                int depth = mappedFolder.Count(character =>
                    character == Path.DirectorySeparatorChar ||
                    character == Path.AltDirectorySeparatorChar);
                matches.Add((project, mappedFolder, depth));
            }

            var deepest = matches.OrderByDescending(match => match.Depth).ToList();
            if (deepest.Count == 0 ||
                deepest.Count > 1 && deepest[0].Depth == deepest[1].Depth)
                return null;
            var selected = deepest[0];
            string id = ReadString(selected.Project, "id");
            string name = ReadString(selected.Project, "name");
            if (id.Length == 0 && name.Length == 0) return null;
            string orgId = ReadString(selected.Project, "orgId");
            if (orgId.Length == 0) orgId = ReadString(root, "orgId");
            return new(
                id,
                name.Length > 0 ? name : id,
                orgId,
                selected.Folder,
                ReadProductionUrl(selected.Project));
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim() ?? ""
            : "";

    private static string? ReadProductionUrl(JsonElement element)
    {
        foreach (string propertyName in new[]
                 { "productionUrl", "productionDomain", "domain" })
        {
            string value = ReadString(element, propertyName);
            if (value.Length > 0)
                return value.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? value
                    : "https://" + value;
        }
        return null;
    }

    private static string NormalizePath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsSameOrChild(string path, string parent)
    {
        if (string.Equals(path, parent, StringComparison.OrdinalIgnoreCase)) return true;
        string prefix = Path.EndsInDirectorySeparator(parent)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
