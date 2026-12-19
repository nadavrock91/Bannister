using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bannister.Services;

// Device-local storage for text that may exceed the Windows Preferences value limit.
internal static class DeviceLocalTextStore
{
    private static readonly object Gate = new();
    private sealed class Document
    {
        public Document() { }
        public string Value { get; set; } = "";
    }

    private static string PathFor(string key)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(FileSystem.AppDataDirectory, "LocalTextValues", hash + ".json");
    }

    public static string Get(string key, string fallback = "")
    {
        string path = PathFor(key);
        if (File.Exists(path))
        {
            try
            {
                return JsonSerializer.Deserialize<Document>(File.ReadAllText(path))?.Value ?? fallback;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                System.Diagnostics.Debug.WriteLine($"Local text value could not be read: {ex}");
                return fallback;
            }
        }
        string legacy;
        try
        {
            if (!Preferences.Default.ContainsKey(key)) return fallback;
            legacy = Preferences.Default.Get(key, fallback);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Legacy preference could not be read: {ex}");
            return fallback;
        }
        Set(key, legacy);
        return legacy;
    }

    public static void Set(string key, string value)
    {
        lock (Gate)
        {
            string path = PathFor(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Document { Value = value }));
            File.Move(temporary, path, true);
        }
        try { Preferences.Default.Remove(key); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Legacy preference could not be removed: {ex}");
        }
    }

    public static void Remove(string key)
    {
        string path = PathFor(key);
        if (File.Exists(path)) File.Delete(path);
        Preferences.Default.Remove(key);
    }
}
