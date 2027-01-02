using System.Globalization;

namespace Bannister.Models;

/// <summary>Shared validation/formatting for platform metrics. Empty input is unknown.</summary>
public static class VideoPlatformMetrics
{
    public sealed record Input(string R3 = "", string R10 = "", string R20 = "", string R30 = "", string R60 = "",
        string WatchMinutes = "", string WatchSeconds = "", string Completion = "", string Views = "", string Shares = "", string Followers = "");

    public static bool TryParse(Input input, out ClipsPostPlatformData data, out string error)
    {
        data = new(); error = "";
        try {
            data.Retention3s = Percent(input.R3, "3s retention"); data.Retention10s = Percent(input.R10, "10s retention");
            data.Retention20s = Percent(input.R20, "20s retention"); data.Retention30s = Percent(input.R30, "30s retention");
            data.Retention60s = Percent(input.R60, "60s retention"); data.CompletionPercent = Percent(input.Completion, "Completion");
            var views = Count(input.Views, "Views");
            if (views > int.MaxValue) throw new ArgumentException("Views are too large.");
            data.TotalViews = (int?)views; data.Shares = Count(input.Shares, "Shares"); data.FollowersGained = Count(input.Followers, "Followers gained");
            if (input.WatchMinutes.Length > 0 || input.WatchSeconds.Length > 0) {
                long minutes = Count(input.WatchMinutes, "Watch minutes") ?? 0, seconds = Count(input.WatchSeconds, "Watch seconds") ?? 0;
                if (seconds > 59) throw new ArgumentException("Watch seconds must be between 0 and 59.");
                data.AverageWatchSeconds = checked(minutes * 60 + seconds);
            }
            return true;
        }
        catch (ArgumentException ex) { error = ex.Message; return false; }
        catch (OverflowException) { error = "Average watch time is too large."; return false; }
    }

    private static double? Percent(string text, string field)
    {
        if (text.Length == 0) return null;
        if (text.Contains('\n') || text.Contains('\r') ||
            !(double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out double value) ||
              double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) ||
            !double.IsFinite(value) || value < 0 || value > 100)
            throw new ArgumentException($"{field} must be 0–100, or blank for unknown. Correct the complete pasted value.");
        return value;
    }
    private static long? Count(string text, string field)
    {
        if (text.Length == 0) return null;
        if (!VideoPostLength.DigitsOnly(text) || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
            throw new ArgumentException($"{field} must contain non-negative whole digits only, or be blank. Pasted lines are kept for correction.");
        return value;
    }
    public static string? Validate(ClipsPostPlatformData data)
    {
        foreach (var p in new[] { data.Retention3s, data.Retention10s, data.Retention20s, data.Retention30s, data.Retention60s, data.CompletionPercent })
            if (p is double value && (!double.IsFinite(value) || value < 0 || value > 100)) return "Retention and completion percentages must be 0–100 or unknown.";
        return data.TotalViews < 0 || data.Shares < 0 || data.FollowersGained < 0 || data.AverageWatchSeconds < 0
            ? "Views, shares, followers and watch time must be non-negative or unknown." : null;
    }
    public static bool HasAny(ClipsPostPlatformData d) => d.Retention3s.HasValue || d.Retention10s.HasValue || d.Retention20s.HasValue ||
        d.Retention30s.HasValue || d.Retention60s.HasValue || d.CompletionPercent.HasValue || d.AverageWatchSeconds.HasValue ||
        d.TotalViews.HasValue || d.Shares.HasValue || d.FollowersGained.HasValue;
    public static double? PerThousand(long? count, int? views) => count is >= 0 && views is > 0 ? (double)count.Value / views.Value * 1000d : null;
    public static string Number(double? value) => value is double v ? v.ToString("0.########", CultureInfo.CurrentCulture) : "–";
    public static string WatchTime(double? seconds)
    {
        if (seconds is not double value || !double.IsFinite(value) || value < 0) return "–";
        decimal rounded = decimal.Round((decimal)value, 0, MidpointRounding.AwayFromZero);
        long total = (long)Math.Min(rounded, long.MaxValue);
        return FormattableString.Invariant($"{total / 60}:{total % 60:00}");
    }
}
