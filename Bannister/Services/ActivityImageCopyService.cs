namespace Bannister.Services;

internal static class ActivityImageCopyService
{
    private static string ImageFolder => Path.Combine(FileSystem.AppDataDirectory, "ActivityImages");

    public static async Task<(string FileName, bool Temporary)> CopyAsync(FileResult picked,
        string? activityName, bool imageOnly, string? optionalLocalCopyFolder = null)
    {
        string stem = Stem(activityName, imageOnly);
        bool temporary = !imageOnly && string.IsNullOrWhiteSpace(activityName);
        string extension = Path.GetExtension(picked.FileName).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp"))
            throw new InvalidOperationException("Choose a common image file.");
        Directory.CreateDirectory(ImageFolder);
        string name = UniqueName(stem, extension, optionalLocalCopyFolder);
        string destination = Path.Combine(ImageFolder, name);
        await using (var input = await picked.OpenReadAsync())
        await using (var output = File.Create(destination))
            await input.CopyToAsync(output);
        if (!string.IsNullOrWhiteSpace(optionalLocalCopyFolder) &&
            Directory.Exists(optionalLocalCopyFolder))
            File.Copy(destination, Path.Combine(optionalLocalCopyFolder, name));
        return (name, temporary);
    }

    public static string RenameTemporary(string fileName, string? activityName, bool imageOnly)
    {
        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(activityName))
            return fileName;
        string source = Path.Combine(ImageFolder, fileName);
        if (!File.Exists(source)) return fileName;
        string stem = Stem(activityName, imageOnly);
        if (fileName.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase))
            return fileName;
        string targetName = UniqueName(stem, Path.GetExtension(fileName));
        File.Move(source, Path.Combine(ImageFolder, targetName));
        return targetName;
    }

    private static string UniqueName(string stem, string extension, string? otherFolder = null)
    {
        for (int number = 1; number < 100_000; number++)
        {
            string candidate = $"{stem}_{number:000}{extension}";
            if (!File.Exists(Path.Combine(ImageFolder, candidate)) &&
                (string.IsNullOrWhiteSpace(otherFolder) ||
                 !File.Exists(Path.Combine(otherFolder, candidate)))) return candidate;
        }
        throw new IOException("Too many images with this activity name.");
    }

    private static string Stem(string? name, bool imageOnly)
    {
        if (imageOnly) return "private_activity";
        string cleaned = new((name ?? "").Trim().Take(70)
            .Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        cleaned = cleaned.Trim('_');
        return string.IsNullOrWhiteSpace(cleaned) ? "activity" : cleaned;
    }
}
