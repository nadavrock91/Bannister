using Bannister.Models;

namespace Bannister.Services;

public static class GameDisplayRules
{
    public static bool AllowsVisibility(int visibility, ActivityDisplayMode mode) => mode switch
    {
        ActivityDisplayMode.PublicOnly => visibility is 1 or 2,
        ActivityDisplayMode.PrivateOnly => visibility is 0 or 2,
        _ => true
    };

    public static List<Game> Apply(IEnumerable<Game> games, ActivityDisplayMode mode)
    {
        IEnumerable<Game> visible = games.Where(game => AllowsVisibility(game.GameVisibility, mode));

        return visible
            .OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
