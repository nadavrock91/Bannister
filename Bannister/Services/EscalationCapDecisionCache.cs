using Bannister.Models;

namespace Bannister.Services;

// Session-only decisions. No database schema or Preferences value is involved.
public static class EscalationCapDecisionCache
{
    public sealed record Decision(DateOnly Day, bool Enabled, int EffectiveLevel, int HeldExp,
        int NextMilestone, EscalationCapProgress? Stale, EscalationLevelCap? NextCap,
        bool NeedsSetup, bool SuppressedToday, bool DeferredThisSession, string StateKey,
        IReadOnlySet<int> TargetActivityIds, DateTime? NextRenewalAtUtc);

    private sealed record Entry(DateOnly Day, Game Game, ExpService Exp,
        EscalationCapService Caps, Task<Decision> Task);
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Entry> Contexts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> Versions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (DateOnly Day, Task Task)> Warmups =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    static EscalationCapDecisionCache()
    {
        GameService.GameUpdated += (before, after) =>
        {
            if (before.UseEscalationCaps != after.UseEscalationCaps)
                Invalidate(after.Username, after.GameId, after);
        };
    }

    private static string Key(string username, string gameId) => $"{username}\n{gameId}";
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private static bool IsFresh(Entry entry) => entry.Day == Today &&
        (!entry.Task.IsCompletedSuccessfully ||
         entry.Task.Result.NextRenewalAtUtc is not DateTime due || DateTime.UtcNow < due);

    public static bool TryGet(string username, string gameId, out Decision? decision)
    {
        lock (Gate)
        {
            if (Entries.TryGetValue(Key(username, gameId), out var entry) &&
                entry.Task.IsCompletedSuccessfully && IsFresh(entry))
            {
                decision = entry.Task.Result;
                return true;
            }
        }
        decision = null;
        return false;
    }

    public static void Invalidate(string username, string gameId, Game? updatedGame = null)
    {
        string key = Key(username, gameId);
        Entry? old;
        int version;
        lock (Gate)
        {
            Entries.TryGetValue(key, out old);
            if (old == null) Contexts.TryGetValue(key, out old);
            Entries.Remove(key);
            Versions[key] = version = Versions.GetValueOrDefault(key) + 1;
        }
        if (old != null) _ = WarmOneAsync(username,
            updatedGame == null ? old : old with { Game = updatedGame }, version);
    }

    public static void InvalidateUser(string username)
    {
        List<(Entry Entry, int Version)> removed;
        lock (Gate)
        {
            var keys = Entries.Keys.Where(key =>
                key.StartsWith(username + "\n", StringComparison.OrdinalIgnoreCase)).ToList();
            removed = keys.Select(key =>
            {
                Versions[key] = Versions.GetValueOrDefault(key) + 1;
                return (Entries[key], Versions[key]);
            }).ToList();
            foreach (var key in keys)
                Entries.Remove(key);
        }
        foreach (var old in removed) _ = WarmOneAsync(username, old.Entry, old.Version);
    }

    private static async Task WarmOneAsync(string username, Entry old, int version)
    {
        try
        {
            await Task.Delay(250); // coalesce consecutive awards in one run
            lock (Gate)
                if (Versions.GetValueOrDefault(Key(username, old.Game.GameId)) != version)
                    return;
            await GetAsync(username, old.Game, old.Exp, old.Caps);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Cap decision refresh failed for {old.Game.GameId}: {ex}");
        }
    }

    public static bool UsesActivity(string username, string gameId, int activityId) =>
        TryGet(username, gameId, out var decision) &&
        decision!.TargetActivityIds.Contains(activityId);

    public static async Task<Decision> GetAsync(string username, Game game,
        ExpService exp, EscalationCapService caps)
    {
        string key = Key(username, game.GameId);
        Entry entry;
        lock (Gate)
        {
            if (!Entries.TryGetValue(key, out entry!) || !IsFresh(entry))
            {
                entry = new(Today, game, exp, caps,
                    Task.Run(() => ComputeAsync(username, game, exp, caps)));
                Entries[key] = entry;
                Contexts[key] = entry;
            }
        }
        try
        {
            var decision = await entry.Task;
            lock (Gate)
                if (Entries.TryGetValue(key, out var current) &&
                    ReferenceEquals(current, entry) && IsFresh(entry))
                    return decision;
            return await GetAsync(username, game, exp, caps);
        }
        catch
        {
            lock (Gate)
                if (Entries.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                    Entries.Remove(key);
            throw;
        }
    }

    public static Task WarmAllAsync(string username, GameService games,
        ExpService exp, EscalationCapService caps)
    {
        lock (Gate)
        {
            if (Warmups.TryGetValue(username, out var warmup) && warmup.Day == Today)
                return warmup.Task;
            var task = Task.Run(() => WarmAllCoreAsync(username, games, exp, caps));
            Warmups[username] = (Today, task);
            return task;
        }
    }

    private static async Task WarmAllCoreAsync(string username, GameService games,
        ExpService exp, EscalationCapService caps)
    {
        try
        {
            foreach (var game in await games.GetGamesAsync(username))
            {
                try { await GetAsync(username, game, exp, caps); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Cap decision warm-up failed for {game.GameId}: {ex}");
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Cap decision warm-up failed: {ex}");
        }
    }

    private static async Task<Decision> ComputeAsync(string username, Game game,
        ExpService exp, EscalationCapService service)
    {
        var totals = await exp.GetExpTotalsAsync(username, game.GameId);
        int level = ExpEngine.GetLevelFromTotalExp(totals.EffectiveExp);
        var caps = await service.GetCapsAsync(username, game.GameId);
        var progress = await service.GetProgressAsync(username, game.GameId, level,
            game.UseEscalationCaps);
        var legacy = await exp.GetAllLevelCapsAsync(username, game.GameId, level);
        var stale = progress.FirstOrDefault(item => item.IsStale);
        int next = level >= 100 ? 100 : EscalationCapService.NextMilestone(level);
        int afterLifted = caps.Where(cap => cap.LiftedAt.HasValue)
            .Select(cap => cap.Level + 10).DefaultIfEmpty(10).Max();
        next = Math.Max(next, afterLifted);
        var pending = caps.FirstOrDefault(cap => !cap.LiftedAt.HasValue &&
            cap.Level <= level && cap.RequirementType == LevelCapRequirementType.NotSetUp);
        if (pending != null) next = pending.Level;
        var nextCap = caps.FirstOrDefault(cap => cap.Level == next);
        bool suppressed = EscalationCapPromptState.SuppressedToday(username, game.GameId);
        bool deferred = EscalationCapPromptState.DeferredThisSession(username, game.GameId, next);
        bool needsSetup = game.UseEscalationCaps && level < 100 &&
            (nextCap == null || nextCap.RequirementType == LevelCapRequirementType.NotSetUp);
        string states = string.Join(";", progress.OrderBy(item => item.Cap.Id)
            .Select(item => $"E{item.Cap.Id}:{item.Evaluation.State}:{item.IsStale}:{item.Cap.RequirementType}")) + "|" +
            string.Join(";", legacy.OrderBy(item => item.activity.Id)
                .Select(item => $"L{item.activity.Id}:" +
                    ExpService.EvaluateLevelCap(item.activity, level, totals.EffectiveExp).State));
        string stateKey = $"{level}:{totals.HeldExp}:{game.UseEscalationCaps}:{next}:{states}";
        DateTime? nextRenewal = progress.Where(item => !item.IsStale &&
                item.Evaluation.State != LevelCapState.Satisfied &&
                item.Cap.RequirementType != LevelCapRequirementType.NotSetUp &&
                item.Cap.RenewalStoppedAtUtc == null && item.Cap.RenewalStartedAtUtc.HasValue &&
                item.RenewalPeriodDays > 0)
            .Select(item => (DateTime?)item.Cap.RenewalStartedAtUtc!.Value
                .AddDays(item.RenewalPeriodDays))
            .OrderBy(value => value).FirstOrDefault();
        return new(Today, game.UseEscalationCaps, level, totals.HeldExp, next, stale, nextCap, needsSetup,
            suppressed, deferred, stateKey,
            caps.SelectMany(cap => new[] { cap.TargetActivityId, cap.UnlockActivityId })
                .Where(id => id > 0).ToHashSet(), nextRenewal);
    }
}
