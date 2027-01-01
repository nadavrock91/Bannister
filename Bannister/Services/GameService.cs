using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Bannister.Models;


namespace Bannister.Services
{
    public class GameService
    {
        private readonly DatabaseService _db;
        private readonly AppSettingsService _settings;

        public GameService(DatabaseService db, AppSettingsService settings)
        {
            _db = db;
            _settings = settings;
        }

        public async Task<List<Game>> GetGamesAsync(string username)
        {
            var conn = await _db.GetConnectionAsync();
            var games = _db.IsReadOnly
                ? await _db.ReadExistingColumnsAsync<Game>(
                    "WHERE [Username] = ? AND [IsActive] = 1", username)
                : await conn.Table<Game>()
                    .Where(x => x.Username == username && x.IsActive)
                    .ToListAsync();
            
            // Sort alphabetically (case-insensitive) in memory
            return games.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public async Task<List<Game>> GetInactiveGamesAsync(string username)
        {
            var conn = await _db.GetConnectionAsync();
            var games = _db.IsReadOnly
                ? await _db.ReadExistingColumnsAsync<Game>(
                    "WHERE [Username] = ? AND [IsActive] = 0", username)
                : await conn.Table<Game>()
                    .Where(x => x.Username == username && !x.IsActive)
                    .ToListAsync();
            
            return games.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public async Task<Game?> GetGameAsync(string username, string gameId)
        {
            if (_db.IsReadOnly)
                return (await _db.ReadExistingColumnsAsync<Game>(
                    "WHERE [Username] = ? AND [GameId] = ? LIMIT 1", username, gameId))
                    .FirstOrDefault();
            var conn = await _db.GetConnectionAsync();
            return await conn.Table<Game>()
                .Where(x => x.Username == username && x.GameId == gameId)
                .FirstOrDefaultAsync();
        }

        public async Task UpdateGameAsync(Game game)
        {
            var conn = await _db.GetConnectionAsync();
            var changed = GameUpdated;
            Game? before = changed == null ? null : await conn.Table<Game>()
                .Where(item => item.Id == game.Id).FirstOrDefaultAsync();
            await conn.UpdateAsync(game);
            if (before != null) changed?.Invoke(before, game);
        }

        public static event Action<Game, Game>? GameUpdated;

        public async Task<Game> CreateGameAsync(string username, string displayName, int? visibility = null)
        {
            var conn = await _db.GetConnectionAsync();
            string gameId = displayName.ToLowerInvariant().Replace(" ", "_").Replace("-", "_");

            var games = await GetGamesAsync(username);
            int sortOrder = games.Count > 0 ? games.Max(g => g.SortOrder) + 1 : 0;
            string? escalationSetting = await _settings.GetAsync(
                username, AppSettingsService.EscalationCapsNewGamesKey);

            var game = new Game
            {
                Username = username,
                GameId = gameId,
                DisplayName = displayName,
                GameVisibility = visibility ?? 1,
                SortOrder = sortOrder,
                IsActive = true,
                UseEscalationCaps = escalationSetting != "0",
                CreatedAt = DateTime.UtcNow
            };

            await conn.InsertAsync(game);
            return game;
        }

        public async Task RemoveGameAsync(int id)
        {
            var conn = await _db.GetConnectionAsync();
            var game = await conn.GetAsync<Game>(id);
            if (game != null)
            {
                game.IsActive = false;
                await conn.UpdateAsync(game);
            }
        }

        public async Task RestoreGameAsync(int id)
        {
            var conn = await _db.GetConnectionAsync();
            var game = await conn.GetAsync<Game>(id);
            if (game != null)
            {
                game.IsActive = true;
                await conn.UpdateAsync(game);
            }
        }

        // Keep old name for backwards compatibility
        public async Task DeleteGameAsync(int id) => await RemoveGameAsync(id);

        /// <summary>
        /// Reset meaningful escalation timer to 30 days
        /// </summary>
        public async Task ResetMeaningfulEscalationAsync(string username, string gameId)
        {
            var game = await GetGameAsync(username, gameId);
            if (game != null)
            {
                game.LastMeaningfulEscalation = DateTime.UtcNow;
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(game);
            }
        }

        /// <summary>
        /// Check if meaningful escalation timer has expired (0 days remaining)
        /// </summary>
        public async Task<bool> HasEscalationExpiredAsync(string username, string gameId)
        {
            var game = await GetGameAsync(username, gameId);
            return game != null && game.DaysRemaining <= 0;
        }

        /// <summary>
        /// Initialize meaningful escalation timer for a new game (set to now = 30 days remaining)
        /// </summary>
        public async Task InitializeMeaningfulEscalationAsync(string username, string gameId)
        {
            var game = await GetGameAsync(username, gameId);
            if (game != null && !game.LastMeaningfulEscalation.HasValue)
            {
                game.LastMeaningfulEscalation = DateTime.UtcNow;
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(game);
            }
        }

        /// <summary>
        /// Toggle the escalation timer enabled/disabled state for a game
        /// </summary>
        public async Task ToggleEscalationTimerAsync(string username, string gameId)
        {
            var game = await GetGameAsync(username, gameId);
            if (game != null)
            {
                game.IsEscalationTimerDisabled = !game.IsEscalationTimerDisabled;
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(game);
            }
        }

        /// <summary>
        /// Set a custom escalation duration in days for this game.
        /// Clamps to 1–365.
        /// </summary>
        public async Task SetEscalationDurationAsync(
            string username, string gameId, int days)
        {
            var game = await GetGameAsync(username, gameId);
            if (game != null)
            {
                game.EscalationDurationDays = Math.Clamp(days, 1, 365);
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(game);
            }
        }

        /// <summary>
        /// Record a visit to a game (updates LastVisitedAt timestamp)
        /// </summary>
        public async Task RecordGameVisitAsync(string username, string gameId)
        {
            await UpdateLastVisitedAtAsync(username, gameId, DateTime.Now);
        }

        public async Task UpdateLastVisitedAtAsync(string username, string gameId, DateTime now)
        {
            if (_db.IsReadOnly) return; // silently skip on secondary devices

            var game = await GetGameAsync(username, gameId);
            if (game != null)
            {
                game.LastVisitedAt = now;
                var conn = await _db.GetConnectionAsync();
                await conn.UpdateAsync(game);
                System.Diagnostics.Debug.WriteLine($">>> RECORDED VISIT: {gameId} at {game.LastVisitedAt}");
            }
        }

        public static bool ShouldShowCatchUp(Game game, DateTime today, out int daysSinceLastVisit)
        {
            daysSinceLastVisit = 0;
            if (!game.LastVisitedAt.HasValue)
                return false;

            daysSinceLastVisit = (today.Date - game.LastVisitedAt.Value.Date).Days;
            return daysSinceLastVisit >= 2;
        }

        /// <summary>
        /// Get set of game IDs that were visited today
        /// </summary>
        public async Task<HashSet<string>> GetGamesVisitedTodayAsync(string username)
        {
            var visited = new HashSet<string>();
            var today = DateTime.Now.Date;

            var conn = await _db.GetConnectionAsync();
            var games = await conn.Table<Game>()
                .Where(x => x.Username == username && x.IsActive)
                .ToListAsync();

            System.Diagnostics.Debug.WriteLine($">>> CHECKING VISITS FOR TODAY: {today}");
            foreach (var game in games)
            {
                System.Diagnostics.Debug.WriteLine($">>> GAME {game.GameId}: LastVisitedAt = {game.LastVisitedAt}");
                if (game.LastVisitedAt.HasValue && game.LastVisitedAt.Value.Date == today)
                {
                    visited.Add(game.GameId);
                    System.Diagnostics.Debug.WriteLine($">>> GAME {game.GameId}: VISITED TODAY ✓");
                }
            }

            System.Diagnostics.Debug.WriteLine($">>> TOTAL VISITED TODAY: {visited.Count}");
            return visited;
        }
    }
}
