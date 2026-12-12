using Bannister.Models;

namespace Bannister.Services;

public static class ActivityDisplayRules
{
    public static int EffectiveVisibility(Activity activity) =>
        activity.VisibilityMigrated ? activity.ActivityVisibility : activity.IsPublic ? 1 : 0;

    public static bool IsVisible(Activity activity, ActivityDisplayMode mode) =>
        GameDisplayRules.AllowsVisibility(EffectiveVisibility(activity), mode);
}
