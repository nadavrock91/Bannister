using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    // A display choice is separate from the service's qualifying outlier result.
    // The one-post fallback must never become an outlier in statistics or prompts.
    private sealed record SummaryPost(ClipsPost Post, IReadOnlyList<ClipsOutlierPlatformViews> Platforms,
        ClipsExperimentTopOutlier? Qualifier = null);

    private SummaryPost? ChooseSummaryPost(ClipsExperimentItem item, ClipsExperimentItemStatistics? stats)
    {
        if (stats?.TopOutlier is { } top) return new(top.Post, top.Platforms, top);
        var posts = _cachedPosts.Where(p => p.ExperimentId == item.ExperimentId && p.ExperimentItemId == item.Id).Take(2).ToList();
        if (posts.Count != 1) return null;
        var post = posts[0];
        var latest = (_cachedPlatformData.GetValueOrDefault(post.Id) ?? [])
            .Where(d => d.PostId == post.Id).GroupBy(d => d.PlatformId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.UpdatedDate).First());
        var platforms = _platforms.Where(p => p.ExperimentId == item.ExperimentId)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name).Select(p => new ClipsOutlierPlatformViews(
                p.Id, p.Name, latest.GetValueOrDefault(p.Id)?.TotalViews)).ToList();
        return new(post, platforms);
    }

    private string SummaryPostTitle(SummaryPost? post) => post == null ? "" :
        _redact(string.IsNullOrWhiteSpace(post.Post.Title) ? $"Post #{post.Post.Id}" : post.Post.Title.Trim());

    private string TopOutlierTitle(SummaryPost? post) =>
        (post?.Qualifier != null ? "★ " : "") + SummaryPostTitle(post);

    private string TopOutlierDetails(SummaryPost post)
    {
        var measured = post.Platforms.Where(p => p.Views is >= 0).ToList();
        string totalViews = measured.Count == 0 ? "not recorded" : measured.Sum(p => (long)p.Views!.Value).ToString("N0");
        string qualification = post.Qualifier is { } outlier
            ? $"★ Qualifying outlier.\nGreatest relative outlier on {outlier.WinningPlatform.Name}: {outlier.Views:N0} views / track median {outlier.TrackMedian:N1} = {outlier.Ratio:N2}×." +
                $"\nComparison: {outlier.ComparisonPosts} other measured posts on the same platform; this post is excluded from its median."
            : "Only post in this experiment — shown for reference, not a qualifying outlier.";
        string breakdown = post.Platforms.Count == 0 ? "No platform measurements recorded." :
            string.Join("\n", post.Platforms.Select(p =>
                $"{p.Platform}: {(p.Views is int views ? views < 0 ? $"invalid ({views:N0})" : $"{views:N0} views" : "not recorded")}"));
        return _redact(TopOutlierTitle(post) +
            $"\n\nRecorded views: {totalViews} (sum of platforms, not unique viewers)." +
            "\n" + qualification + "\n\nPlatform breakdown:\n" + breakdown +
            "\n\n" + ClipsExperimentService.OutlierRuleDescription);
    }

    private View TopOutlierCell(SummaryPost? post)
    {
        var cell = new Grid { WidthRequest = 280, MaximumWidthRequest = 280, Padding = 7 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);
        var title = new Label { Text = System.Text.RegularExpressions.Regex.Replace(TopOutlierTitle(post), @"\s+", " "),
            FontSize = 12, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center }
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        cell.Add(title);
        if (post == null) return cell;
        string details = TopOutlierDetails(post);
        ToolTipProperties.SetText(cell, details);
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => {
            try { await MediaDialogs.NoticeAsync(this, "Top outlier post", details); }
            catch (Exception ex) { await StepActionErrorAsync("Could not show outlier post", ex); }
        };
        cell.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(cell, (post.Qualifier == null ? "Single post, not an outlier." : "Qualifying outlier.") +
            " Tap for full title, views and platform breakdown.");
        return cell;
    }
}
