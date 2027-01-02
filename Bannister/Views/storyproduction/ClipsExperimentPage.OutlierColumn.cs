using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private string TopOutlierTitle(ClipsExperimentTopOutlier? outlier) => outlier == null ? "" :
        _redact(string.IsNullOrWhiteSpace(outlier.Post.Title) ? $"Post #{outlier.Post.Id}" : outlier.Post.Title.Trim());

    private string TopOutlierDetails(ClipsExperimentTopOutlier outlier) => _redact(
        TopOutlierTitle(outlier) +
        $"\n\nRecorded views: {outlier.TotalRecordedViews:N0} (sum of platforms, not unique viewers)." +
        $"\nGreatest relative outlier on {outlier.WinningPlatform.Name}: {outlier.Views:N0} views / track median {outlier.TrackMedian:N1} = {outlier.Ratio:N2}×." +
        $"\nComparison: {outlier.ComparisonPosts} other measured posts on the same platform; this post is excluded from its median." +
        "\n\nPlatform breakdown:\n" + string.Join("\n", outlier.Platforms.Select(p =>
            $"{p.Platform}: {(p.Views is int views ? views < 0 ? $"invalid ({views:N0})" : $"{views:N0} views" : "not recorded")}")) +
        "\n\n" + ClipsExperimentService.OutlierRuleDescription);

    private View TopOutlierCell(ClipsExperimentTopOutlier? outlier)
    {
        var cell = new Grid { WidthRequest = 280, MaximumWidthRequest = 280, Padding = 7 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
        var title = new Label { Text = System.Text.RegularExpressions.Regex.Replace(TopOutlierTitle(outlier), @"\s+", " "),
            FontSize = 12, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center }
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        cell.Add(title);
        if (outlier == null) return cell;
        string details = TopOutlierDetails(outlier);
        ToolTipProperties.SetText(cell, details);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => {
            try { await MediaDialogs.NoticeAsync(this, "Top outlier post", details); }
            catch (Exception ex) { await StepActionErrorAsync("Could not show outlier post", ex); }
        };
        cell.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(cell, "Top outlier post. Tap for full title, views and platform breakdown.");
        return cell;
    }
}
