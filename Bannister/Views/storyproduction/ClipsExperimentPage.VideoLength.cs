using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private delegate bool ReadVideoLength(out long? seconds);
    private sealed record VideoLengthFields(View Body, ReadVideoLength TryRead, Action<long?> SetSavedValue, Action Reset);
    private event Action<ClipsPost>? PostChanged;

    private void ObservePost(View owner, Action<ClipsPost> update)
    {
        // Subscribe only while attached; expanded cards/popups must not leak after navigation.
        bool observing = false;
        owner.Loaded += (_, _) => { if (!observing) { PostChanged += update; observing = true; } };
        owner.Unloaded += (_, _) => { if (observing) { PostChanged -= update; observing = false; } };
    }

    private void PublishPostChange(ClipsPost post)
    {
        foreach (var view in _tabViews.Values.Where(v => v.ParentId == post.ExperimentId))
            if (view._cachedPosts.FirstOrDefault(p => p.Id == post.Id) is { } cached && !ReferenceEquals(cached, post)) {
                cached.VideoLengthSeconds = post.VideoLengthSeconds; cached.PostedDate = post.PostedDate;
                cached.ExperimentItemId = post.ExperimentItemId;
            }
        PostChanged?.Invoke(post);
    }

    private static bool ReadLengthPart(ClipsExperimentService.TimePart part, string text, out long? value)
    {
        bool valid = VideoPostLength.TryParse(part == ClipsExperimentService.TimePart.Hours ? text : "",
            part == ClipsExperimentService.TimePart.Minutes ? text : "", part == ClipsExperimentService.TimePart.Seconds ? text : "",
            out long? total, out _);
        value = part == ClipsExperimentService.TimePart.Hours ? total / 3600 : part == ClipsExperimentService.TimePart.Minutes ? total / 60 : total;
        return valid;
    }
    private static VideoLengthFields CreateVideoLengthFields(long? totalSeconds,
        Func<ClipsExperimentService.TimePart, long?, bool, Task>? save = null, Func<Exception, Task>? failed = null)
    {
        var fields = new Dictionary<ClipsExperimentService.TimePart, NumericField>();
        void Part(ClipsExperimentService.TimePart part, string name, long? value)
        {
            async Task SaveAsync(string text)
            {
                if (!ReadLengthPart(part, text, out long? number)) throw new ArgumentException("Invalid video length.");
                bool clearAll = fields.Values.All(f => string.IsNullOrEmpty(f.Input.Text));
                if (save != null) await save(part, number, clearAll);
            }
            fields[part] = new NumericField(name, value?.ToString(CultureInfo.InvariantCulture) ?? "", 76, onCard: true, readOnly: false,
                text => ReadLengthPart(part, text, out _) ? null : part == ClipsExperimentService.TimePart.Hours ? "Whole hours; time too large or invalid" : name + " 0\u201359",
                save == null ? null : SaveAsync, failed);
        }
        Part(ClipsExperimentService.TimePart.Hours, "Hours", totalSeconds / 3600);
        Part(ClipsExperimentService.TimePart.Minutes, "Minutes", totalSeconds / 60 % 60);
        Part(ClipsExperimentService.TimePart.Seconds, "Seconds", totalSeconds % 60);
        bool Read(out long? value)
        {
            bool valid = true; foreach (var field in fields.Values) valid &= field.Validate();
            bool parsed = VideoPostLength.TryParse(fields[ClipsExperimentService.TimePart.Hours].Input.Text ?? "",
                fields[ClipsExperimentService.TimePart.Minutes].Input.Text ?? "", fields[ClipsExperimentService.TimePart.Seconds].Input.Text ?? "", out value, out _);
            if (valid && !parsed) fields[ClipsExperimentService.TimePart.Hours].Error("Video length too large");
            return valid && parsed;
        }
        void SetSaved(long? value)
        {
            fields[ClipsExperimentService.TimePart.Hours].Sync((value / 3600)?.ToString(CultureInfo.InvariantCulture) ?? "");
            fields[ClipsExperimentService.TimePart.Minutes].Sync((value / 60 % 60)?.ToString(CultureInfo.InvariantCulture) ?? "");
            fields[ClipsExperimentService.TimePart.Seconds].Sync((value % 60)?.ToString(CultureInfo.InvariantCulture) ?? "");
        }
        void Reset() { foreach (var field in fields.Values) field.Set(""); }
        var row = new HorizontalStackLayout { Spacing = 6 };
        foreach (var field in fields.Values) row.Children.Add(field.Body);
        return new(new VerticalStackLayout { Spacing = 5, Children = {
            new Label { Text = "Video length (optional)", FontSize = 14 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), row } }, Read, SetSaved, Reset);
    }

    private View BuildPostLengthEditor(ClipsPost post)
    {
        string Caption(long? value) => "Length: " + (VideoPostLength.Format(value) is { Length: > 0 } text ? text : "Not set");
        var label = new Label { Text = Caption(post.VideoLengthSeconds), FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var body = new VerticalStackLayout { Spacing = 5, Children = { label } };
        if (_service.IsReadOnly) return body;
        var fields = CreateVideoLengthFields(post.VideoLengthSeconds, async (part, number, clearAll) => {
            var gate = FieldWriteGate(post.Id);
            await gate.WaitAsync();
            try {
                var saved = await _service.SavePostLengthPartAsync(post.Id, part, number, clearAll);
                post.VideoLengthSeconds = saved.VideoLengthSeconds; label.Text = Caption(saved.VideoLengthSeconds);
            }
            finally { gate.Release(); }
        }, ex => StepActionErrorAsync("Could not save video length", ex));
        ObservePost(body, changed => {
            if (changed.Id != post.Id) return;
            post.VideoLengthSeconds = changed.VideoLengthSeconds;
            label.Text = Caption(changed.VideoLengthSeconds);
            fields.SetSavedValue(changed.VideoLengthSeconds);
        });
        body.Children.Add(fields.Body);
        return body;
    }

    private async Task RenderPostRegionAsync(ContentView host, Func<Task> render)
    {
        var outer = _content;
        var staged = new VerticalStackLayout { Spacing = 12 };
        _content = staged;
        try { await render(); }
        finally { _content = outer; }
        host.Content = staged;
    }

    private async Task RefreshPostListAsync()
    {
        if (_postListRegion == null) { await RefreshAsync(); return; }
        var experiment = await _service.GetActiveExperimentAsync(_track);
        if (experiment == null) { await RefreshAsync(); return; }
        double y = _contentScroll.ScrollY;
        await RenderPostRegionAsync(_postListRegion, () => {
            BuildPostsSection(experiment, _visiblePosts, _visiblePostExperiments, _experimentItems, _cachedPlatformData);
            return Task.CompletedTask;
        });
        RestoreScroll(y);
    }

    private Task RefreshPostSectionsAsync() => RefreshExperimentTabsAsync();
}
