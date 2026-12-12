using System.Text;
using Bannister.Models;
using SQLite;

namespace Bannister.Services;

public sealed class LevelMeaningService(
    DatabaseService db, CompanionService companions, ActivityService activities,
    ExpService exp, EscalationCapService caps, PrivacyModeService privacy)
{
    public static int TierStart(int level) => level < 10 ? 1 : Math.Min(90, level / 10 * 10);
    public static int? NextTier(int level)
    {
        int start = TierStart(level);
        return start == 90 ? null : start == 1 ? 10 : start + 10;
    }

    public async Task<List<LevelMeaning>> GetTiersAsync(string username, string gameId)
    {
        try
        {
            var conn = await db.GetConnectionAsync();
            return (await conn.Table<LevelMeaning>()
                .Where(item => item.Username == username && item.GameId == gameId)
                .ToListAsync()).OrderBy(item => item.StartLevel).ToList();
        }
        catch (SQLiteException ex) when (db.IsReadOnly && MissingSchema(ex))
        {
            throw FreshSync(ex);
        }
    }

    public async Task<List<LevelMeaningReflection>> GetReflectionsAsync(string username, string gameId)
    {
        try
        {
            var conn = await db.GetConnectionAsync();
            return (await conn.Table<LevelMeaningReflection>()
                .Where(item => item.Username == username && item.GameId == gameId)
                .ToListAsync()).OrderByDescending(item => item.CreatedAt).ToList();
        }
        catch (SQLiteException ex) when (db.IsReadOnly && MissingSchema(ex))
        {
            throw FreshSync(ex);
        }
    }

    public async Task SaveTiersAsync(IEnumerable<LevelMeaning> tiers)
    {
        EnsureWritable();
        var rows = tiers.ToList();
        if (rows.Count == 0) return;
        if (rows.Any(row => !ValidTier(row.StartLevel)))
            throw new InvalidOperationException("A tier must start at Lv 1, 10, 20, …, or 90.");
        if (rows.Any(row => string.IsNullOrWhiteSpace(row.Title)))
            throw new InvalidOperationException("Every selected tier needs a title.");
        var conn = await db.GetConnectionAsync();
        await conn.RunInTransactionAsync(connection =>
        {
            foreach (var row in rows)
            {
                var existing = connection.Table<LevelMeaning>().FirstOrDefault(item =>
                    item.Username == row.Username && item.GameId == row.GameId &&
                    item.StartLevel == row.StartLevel);
                row.Id = existing?.Id ?? 0;
                row.UpdatedAt = DateTime.UtcNow;
                if (row.Id == 0) connection.Insert(row);
                else connection.Update(row);
            }
        });
    }

    public async Task SaveReflectionAsync(LevelMeaningReflection reflection)
    {
        EnsureWritable();
        if (!ValidTier(reflection.StartLevel))
            throw new InvalidOperationException("Choose a valid level tier.");
        reflection.Text = reflection.Text.ReplaceLineEndings("\n").Trim();
        reflection.CreatedAt = DateTime.UtcNow;
        await (await db.GetConnectionAsync()).InsertAsync(reflection);
    }

    public async Task<List<CompanionDataPoint>> GetGamePointsAsync(Game game, bool includeAllVisibilities = false)
    {
        var points = new List<CompanionDataPoint>();
        var byId = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase) { [game.GameId] = game };
        var mode = privacy.GetDisplayMode(game.Username);
        foreach (var persona in await companions.GetCompanionsAsync(game.Username))
            points.AddRange((await companions.GetPointsAsync(game.Username, persona.Id))
                .Where(point => string.Equals(point.GameId, game.GameId, StringComparison.OrdinalIgnoreCase) &&
                    (includeAllVisibilities || CompanionService.IsVisibleInDisplayMode(point, byId, mode))));
        return points.OrderByDescending(point => point.Priority)
            .ThenByDescending(point => point.CreatedAt).ToList();
    }

    public async Task<string> BuildPromptAsync(Game game)
    {
        int level = (await exp.GetProgressAsync(game.Username, game.GameId)).level;
        int total = await exp.GetTotalExpAsync(game.Username, game.GameId);
        var mode = privacy.GetDisplayMode(game.Username);
        var activityRows = (await activities.GetActivitiesIncludingInactiveAsync(game.Username))
            .Where(item => item.Game == game.GameId && item.IsActive &&
                ActivityDisplayRules.IsVisible(item, mode)).ToList();
        var points = await GetGamePointsAsync(game);
        var current = await GetTiersAsync(game.Username, game.GameId);
        var reflections = await GetReflectionsAsync(game.Username, game.GameId);
        var sb = new StringBuilder();
        sb.AppendLine("Create a level meaning ladder for this game. Lv 1 is a complete beginner; Lv 100 is world-class mastery. Anchor it to real-world progression: in soccer, Lv 10 kicks a ball with friends, Lv 50 is a solid amateur club player, and Lv 90 is a professional. Write in second person: vivid, concrete and honest, without motivational fluff.");
        sb.AppendLine($"Game: {game.DisplayName} (key {game.GameId}); current Lv {level}; total EXP {total}.");
        sb.AppendLine("Active activities:");
        foreach (var activity in activityRows)
            sb.AppendLine($"- {activity.Name} | {activity.Category} | completed {activity.TimesCompleted} times | streak {activity.DisplayDayStreak}");
        sb.AppendLine("Context Game data points sorted to this game:");
        foreach (var point in points)
            sb.AppendLine($"- Priority {point.Priority}: {point.Text}");
        sb.AppendLine("Escalation caps:");
        foreach (var cap in (await caps.GetProgressAsync(game.Username, game.GameId, level, game.UseEscalationCaps))
            .Where(cap => cap.TargetActivity == null || ActivityDisplayRules.IsVisible(cap.TargetActivity, mode)))
            sb.AppendLine($"- Lv {cap.Cap.Level}: {cap.RequirementText}; {cap.ProgressText}; {cap.Evaluation.State}");
        sb.AppendLine("Existing tier meanings:");
        foreach (var tier in current)
            sb.AppendLine($"- Lv {tier.StartLevel}: {tier.Title} | {tier.InRealLife} | {tier.HowItFeels}");
        sb.AppendLine("Reflections that did not feel true:");
        foreach (var reflection in reflections.Where(item => item.DoesNotFeelTrue))
            sb.AppendLine($"- Lv {reflection.StartLevel}: {reflection.Text}");
        sb.AppendLine("Return exactly 10 tier rows, starting at levels 1, 10, 20, 30, 40, 50, 60, 70, 80 and 90. Each row needs a short title, concrete observable abilities and behaviours, an inner experience, a recognizable person or situation, and what separates this tier from the next. The Lv 90 tier covers Lv 90–100.");
        sb.AppendLine($"First line: GAME|{game.GameId}|{game.DisplayName.Replace('|', ' ')}");
        sb.AppendLine("Then: TIER|start level|title|in real life|how it feels|someone at this level|what separates it from the next tier");
        sb.AppendLine($"Last line: TODAY|At Lv {level} you are …");
        sb.AppendLine("No Markdown, no embedded pipes or line breaks inside fields.");
        return sb.ToString();
    }

    private static bool ValidTier(int level) => level == 1 || level is >= 10 and <= 90 && level % 10 == 0;
    private void EnsureWritable()
    {
        if (!db.IsReadOnly) return;
        ReadOnlyModeNotifier.ShowBlockedWriteMessage();
        throw new InvalidOperationException("Level meanings are view only on this secondary device.");
    }
    private static bool MissingSchema(SQLiteException ex) =>
        ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase);
    private static InvalidOperationException FreshSync(SQLiteException ex) =>
        new("This secondary device needs a fresh sync before level meanings can be shown.", ex);
}
