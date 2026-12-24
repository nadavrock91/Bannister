using System.Globalization;

namespace Bannister.Services;

public static class EscalationCapPromptState
{
    private static readonly HashSet<string> Deferred = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    private static string MilestoneKey(string username, string gameId, int level) =>
        $"{username}:{gameId}:{level}";

    public static bool DeferredThisSession(string username, string gameId, int level)
    {
        lock (Gate) return Deferred.Contains(MilestoneKey(username, gameId, level));
    }

    public static void Defer(string username, string gameId, int level)
    {
        lock (Gate) Deferred.Add(MilestoneKey(username, gameId, level));
        EscalationCapDecisionCache.Invalidate(username, gameId);
    }

    public static void ClearDefer(string username, string gameId, int level)
    {
        lock (Gate) Deferred.Remove(MilestoneKey(username, gameId, level));
        EscalationCapDecisionCache.Invalidate(username, gameId);
    }

    public static bool SuppressedToday(string username, string gameId) =>
        Preferences.Default.Get(SuppressionKey(username, gameId), "") ==
        DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static void SuppressToday(string username, string gameId)
    {
        Preferences.Default.Set(SuppressionKey(username, gameId),
            DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        EscalationCapDecisionCache.Invalidate(username, gameId);
    }

    private static string SuppressionKey(string username, string gameId) =>
        $"escalation_prompt_suppressed_{username}_{gameId}";
}
