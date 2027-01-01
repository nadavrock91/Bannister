using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private readonly Dictionary<string, ContentView> _videoJarvisHosts = [];
    private readonly HashSet<string> _videoJarvisRestores = [];

    private ContentView VideoJarvisHost(string track)
    {
        if (!_videoJarvisHosts.TryGetValue(track, out var host))
            _videoJarvisHosts[track] = host = new ContentView { IsVisible = false };
        if (_activeView._track == track) MountVideoJarvisHost(_activeView);
        return host;
    }

    private void MountVideoJarvisHost(TabView view)
    {
        if (!_videoJarvisHosts.TryGetValue(view._track, out var host) || host.Parent == view._content) return;
        if (host.Parent is Layout old) old.Children.Remove(host);
        view._content.Children.Insert(0, host);
    }

    private async Task ResumeVideoJarvisAsync(TabView view)
    {
        if (view.ParentId == 0 || !_videoJarvisRestores.Add(view._track)) return;
        try {
            // Restoration never builds or copies a prompt, and never delays tab publication.
            await Task.Yield();
            while (_refreshing && _pageVisible) await Task.Delay(25, _pageLifetime.Token);
            if (!_pageVisible || !ReferenceEquals(view, _activeView)) return;
            if (_videoJarvisHosts.TryGetValue(view._track, out var host) && ConsultJarvisPage.HasInstantPanel(host)) return;
            var mode = ConsultJarvisFlow.Resolve<PrivacyModeService>(this).GetDisplayMode(_auth.CurrentUsername);
            string prefix = $"video-experiments:{view._track}:{view.ParentId}:";
            var ideas = await ConsultJarvisPage.PendingInstantAsync(_auth.CurrentUsername, prefix + "line-up-ideas", mode);
            var reorganize = await ConsultJarvisPage.PendingInstantAsync(_auth.CurrentUsername, prefix + "reorganize", mode);
            if (!_pageVisible || !ReferenceEquals(view, _activeView) || _busy || _refreshing) return;
            if (ideas != null && (reorganize == null || ideas.UpdatedAtUtc >= reorganize.UpdatedAtUtc))
                await AddIdeasWithJarvisAsync(resumeOnly: true);
            else if (reorganize != null) await ReorganizeWithJarvisAsync(resumeOnly: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Consult Jarvis] Inline draft restore failed: {ex.GetType().Name}"); }
        finally { _videoJarvisRestores.Remove(view._track); }
    }
}
