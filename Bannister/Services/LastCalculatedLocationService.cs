using System.Text.Json;
using Bannister.Models;

namespace Bannister.Services;

public sealed class LastCalculatedLocation
{
    public const string AutoAwardKind = "AutoAward";

    public string GameId { get; set; } = "";
    public string Category { get; set; } = "";
    public int ActivityId { get; set; }
    public DateTime CalculatedAtUtc { get; set; }
    public string? Kind { get; set; }

    public bool OpensGameLanding => string.Equals(Kind, AutoAwardKind, StringComparison.Ordinal);

    public string GetButtonText(string gameDisplayName) =>
        $"↩ Last: {gameDisplayName} / {(OpensGameLanding ? "Auto" : Category)}";

    public string GetButtonText(Game? game, Activity? activity, ActivityDisplayMode mode)
    {
        bool publicMode = mode == ActivityDisplayMode.PublicOnly;
        bool privateTarget = publicMode && (game == null || game.GameVisibility == 0 ||
            !OpensGameLanding && (activity == null || activity.ActivityVisibility == 0 ||
                activity.IsImageOnly));
        string gameName = privateTarget ? "🔒 Private game" : game?.DisplayName ?? GameId;
        string target = OpensGameLanding ? "Auto" : privateTarget || activity?.IsImageOnly == true
            ? "🔒 Private activity" : Category;
        return $"↩ Last: {gameName} / {target}";
    }

    public string GetActivityGridRoute()
    {
        string route = $"activitygrid?gameId={Uri.EscapeDataString(GameId)}";
        return OpensGameLanding
            ? route
            : route + $"&targetCategory={Uri.EscapeDataString(Category)}&targetActivityId={ActivityId}";
    }
}

public sealed class LastCalculatedLocationService
{
    private const string SettingKey = "last_calculated_exp_location";
    private readonly AppSettingsService _settings;

    public LastCalculatedLocationService(AppSettingsService settings) => _settings = settings;

    public Task SaveAsync(string username, string gameId, string category, int activityId) =>
        _settings.SetAsync(username, SettingKey, JsonSerializer.Serialize(new LastCalculatedLocation
        {
            GameId = gameId,
            Category = category,
            ActivityId = activityId,
            CalculatedAtUtc = DateTime.UtcNow
        }));

    public Task SaveAutoAwardAsync(string username, string gameId) =>
        _settings.SetAsync(username, SettingKey, JsonSerializer.Serialize(new LastCalculatedLocation
        {
            GameId = gameId,
            Category = "Auto",
            ActivityId = 0,
            CalculatedAtUtc = DateTime.UtcNow,
            Kind = LastCalculatedLocation.AutoAwardKind
        }));

    public Task NavigateAsync(LastCalculatedLocation location, Func<Task> openGameLanding) =>
        location.OpensGameLanding
            ? openGameLanding()
            : Shell.Current.GoToAsync(location.GetActivityGridRoute());

    public async Task<LastCalculatedLocation?> GetAsync(string username)
    {
        string? json = await _settings.GetAsync(username, SettingKey);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<LastCalculatedLocation>(json); }
        catch { return null; }
    }
}
