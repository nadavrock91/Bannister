using Bannister.Models;

namespace Bannister.Services;

public static class GameDisplayRules
{
    public static List<Game> Apply(IEnumerable<Game> games, ActivityDisplayMode mode)
    {
        IEnumerable<Game> visible = mode switch
        {
            ActivityDisplayMode.PublicOnly => games.Where(game =>
                game.GameVisibility == 1 || game.GameVisibility == 2),
            ActivityDisplayMode.PrivateOnly => games.Where(game =>
                game.GameVisibility == 0 || game.GameVisibility == 2),
            _ => games
        };

        return visible
            .OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
