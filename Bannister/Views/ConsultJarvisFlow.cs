using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

internal sealed class ConsultJarvisServiceException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner);

public static partial class ConsultJarvisFlow
{
    internal static async Task<string?> PasteAnswerAsync(ModeThemedPage page, string username, CompanionInterview interview)
    {
        var saved = await ConsultJarvisSessionStore.ReadAsync(username, "context-interview-" + interview.Id);
        var redact = await RedactorAsync(page, username);
        return await CompanionTextInputPage.ShowAsync(page.Navigation, "Paste Extraction Result",
            redact(saved?.FinishedAtUtc != null || saved?.DataSaved == true ? "" : saved?.Answer ?? ""), "Paste the structured extraction result...");
    }
    internal static ConsultJarvisEngine Engine(ModeThemedPage page, string username) => new(page, username,
        Resolve<CompanionService>(page), Resolve<PrivacyModeService>(page), () => GamesAsync(page, username), () => Task.CompletedTask);
    internal static IServiceProvider Services(ModeThemedPage page) =>
        MauiProgram.AppServices ?? page.Handler?.MauiContext?.Services
        ?? Application.Current?.Handler?.MauiContext?.Services
        ?? throw new ConsultJarvisServiceException("Consult Jarvis could not access the application's services. Please reopen the page after the app has started.");

    internal static T Resolve<T>(ModeThemedPage page) where T : notnull
    {
        try
        {
            return Services(page).GetService<T>()
                ?? throw new ConsultJarvisServiceException($"Consult Jarvis needs {typeof(T).Name}, but it is not registered. Please restart or update Bannister.");
        }
        catch (ConsultJarvisServiceException) { throw; }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Consult Jarvis] Could not resolve {typeof(T).Name}: {ex}");
            throw new ConsultJarvisServiceException($"Consult Jarvis could not start {typeof(T).Name}. Please restart Bannister and try again.", ex);
        }
    }
    internal static async Task<List<Game>> GamesAsync(ModeThemedPage page, string username) =>
        (await Resolve<GameService>(page).GetGamesAsync(username)).Concat(await Resolve<GameService>(page).GetInactiveGamesAsync(username))
        .DistinctBy(g => g.GameId, StringComparer.OrdinalIgnoreCase).ToList();
    internal static async Task<Func<string, string>> RedactorAsync(ModeThemedPage page, string username)
    {
        using var timing = new ConsultJarvisTiming("privacy snapshot");
        var db = Resolve<DatabaseService>(page);
        var hidden = await timing.MeasureAsync("query image-only IDs/names (no images)", () => Task.Run(async () =>
        {
            var conn = await db.GetConnectionAsync();
            var columns = await conn.GetTableInfoAsync("game_activities");
            if (columns.Count == 0)
                throw new ConsultJarvisServiceException("Consult Jarvis needs activity privacy data. Please sync from your primary device and retry.");
            // A legacy snapshot without the privacy flag is treated conservatively: redact all names.
            bool hasFlag = columns.Any(c => c.Name.Equals("IsImageOnly", StringComparison.OrdinalIgnoreCase));
            return await conn.QueryAsync<JarvisPrivateName>("SELECT Id, Name FROM game_activities WHERE Username = ?" +
                (hasFlag ? " AND IsImageOnly = 1" : ""), username);
        }));
        timing.Info($"private names={hidden.Count}; image/thumbnail loads=0");
        return await timing.MeasureAsync("prepare privacy matcher", () => Task.Run(() =>
            ConsultJarvisRedactor.Create(hidden.Select(a => (a.Id, a.Name)))));
    }

    public sealed class JarvisPrivateName
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }
}
