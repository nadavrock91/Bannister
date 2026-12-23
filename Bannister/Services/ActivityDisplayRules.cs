using Bannister.Models;

namespace Bannister.Services;

public static class ActivityDisplayRules
{
    private static string GroupingFilterKey(string username) => "grouping_visibility_filter:" + username;

    public static ActivityDisplayMode GetGroupingFilter(string username, PrivacyModeService privacy)
    {
        string key = GroupingFilterKey(username);
        if (!Preferences.Default.ContainsKey(key)) return privacy.GetDisplayMode(username);
        int saved = Preferences.Default.Get(key, 0);
        return saved switch
        {
            1 => ActivityDisplayMode.PublicOnly,
            2 => ActivityDisplayMode.PrivateOnly,
            _ => ActivityDisplayMode.All
        };
    }

    public static void SetGroupingFilter(string username, ActivityDisplayMode mode) =>
        Preferences.Default.Set(GroupingFilterKey(username), (int)mode);

    public static int EffectiveVisibility(Activity activity) =>
        activity.VisibilityMigrated ? activity.ActivityVisibility : activity.IsPublic ? 1 : 0;

    public static bool IsVisible(Activity activity, ActivityDisplayMode mode) =>
        GameDisplayRules.AllowsVisibility(EffectiveVisibility(activity), mode);

    public static int EffectiveVisibility(ActivityGrouping grouping) =>
        grouping.GroupingVisibility ?? (grouping.IsPrivate ? 0 : 1);

    public static bool IsVisible(ActivityGrouping grouping, ActivityDisplayMode mode) =>
        GameDisplayRules.AllowsVisibility(EffectiveVisibility(grouping), mode);
}
