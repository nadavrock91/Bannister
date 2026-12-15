using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private const string VideoTemplateKind = "story-builder-video-prompt";
    private const string VideoTemplateId = "story-builder-video-prompt:default";
    private readonly TemplatePromptStore _videoTemplateStore = new();
    private TemplatePromptWorkbench? _videoWorkbench;
    private TemplatePromptWorkbench VideoWorkbench => _videoWorkbench ??= new(this,
        _videoTemplateStore, new TemplatePromptRegistration
        {
            Username = _project.Username, Kind = VideoTemplateKind,
            Defaults = _database.IsReadOnly ? [new PromptTemplateDefinition { Id = VideoTemplateId,
                Kind = VideoTemplateKind, Name = "Default video prompt",
                Body = StoryStripPromptTemplates.VideoPrompt, IsBuiltIn = true }] : [],
            CanEditTemplates = !_database.IsReadOnly
        });

    private async Task EnsureVideoTemplateAsync()
    {
        if (_database.IsReadOnly) return;
        var templates = await _videoTemplateStore.GetTemplatesAsync(_project.Username, VideoTemplateKind);
        if (templates.Any(item => item.Id == VideoTemplateId)) return;
        await _videoTemplateStore.SaveTemplateAsync(_project.Username, new PromptTemplateDefinition
        {
            Id = VideoTemplateId, Kind = VideoTemplateKind, Name = "Default video prompt",
            Body = StoryStripPromptTemplates.VideoPrompt
        });
    }

    private async Task EditVideoPromptTemplateAsync()
    {
        await EnsureVideoTemplateAsync();
        await VideoWorkbench.ShowManagerAsync();
    }

    private async Task CopyVideoPromptAsync()
    {
        var strip = ActiveStrip;
        if (strip.Slots.Count < 2)
        {
            await MediaDialogs.NoticeAsync(this, "Video prompt", "Add a start frame and at least one milestone.");
            return;
        }
        await EnsureVideoTemplateAsync();
        const string missing = "<describe what happens>";
        string Caption(int index) => string.IsNullOrWhiteSpace(strip.CaptionAt(index)) ? missing : strip.CaptionAt(index);
        var sequence = new List<string> { $"1. Start: {Caption(0)}" };
        for (int index = 1; index < strip.Slots.Count; index++)
            sequence.Add(index == strip.Slots.Count - 1
                ? $"{index + 1}. Ending: {Caption(index)}"
                : $"{index + 1}. Milestone {index}: {Caption(index)}");
        var templates = await VideoWorkbench.GetTemplatesAsync();
        string? lastUsed = await _videoTemplateStore.GetLastUsedAsync(_project.Username, VideoTemplateKind);
        var template = templates.FirstOrDefault(item => item.Id == lastUsed) ??
            templates.First(item => item.Id == VideoTemplateId);
        string body = template.Body;
        if (_project.IncludeStartFrameInStrip)
            body = body.Replace("each panel is a successive visual milestone in chronological order",
                "the first panel is the start frame and each subsequent panel is a successive visual milestone in chronological order",
                StringComparison.Ordinal);
        var current = new PromptTemplateDefinition { Body = body, ExtraDoNots = template.ExtraDoNots };
        await VideoWorkbench.BuildAndCopyAsync(current, new Dictionary<string, string>
        {
            ["milestoneCount"] = (strip.Slots.Count - 1).ToString(),
            ["startCaption"] = Caption(0),
            ["sequence"] = string.Join("\n", sequence)
        });
    }

    private async Task ExportStripAsync()
    {
        var strip = ActiveStrip;
        var frames = strip.Slots.Select(FrameAt).ToList();
        if (frames.Count < 2 || frames.Any(frame => frame == null))
        {
            await MediaDialogs.NoticeAsync(this, "Export strip", "Fill the start and every milestone slot before exporting.");
            return;
        }
        bool? includeStart = await ChooseStartInStripAsync();
        if (includeStart == null) return;
        _project.IncludeStartFrameInStrip = includeStart.Value;
        await _store.SaveAsync(_project);
        string image = await _store.BuildNumberedImageAsync(_project,
            includeStart.Value ? frames : frames.Skip(1).ToList(),
            _project.LastPanelWidth is >= 160 and <= 1200 ? _project.LastPanelWidth : 520, true);
        string startImage = await _store.FullResolutionPngAsync(_project, frames[0]!);
        string stem = string.Concat((_project.Name + "_" + strip.Name).Select(ch =>
            Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        string stripName = stem + "_strip.png", startName = stem + "_start.png";
        string savedStrip = await _files.SaveToDownloadsAsync(image, stripName, "image/png");
        string savedStart = await _files.SaveToDownloadsAsync(startImage, startName, "image/png");
        var body = new VerticalStackLayout { Spacing = 8,
            Children = { MediaDialogs.Label("Saved to Downloads", ThemeKey.CardText1, 15),
                MediaDialogs.Label("Strip: " + (_files.CanOpenSavedFileLocation ? Path.GetFileName(savedStrip) : stripName), ThemeKey.CardText1, 13),
                MediaDialogs.Label("Start: " + (_files.CanOpenSavedFileLocation ? Path.GetFileName(savedStart) : startName), ThemeKey.CardText1, 13) } };
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        if (_files.CanOpenSavedFileLocation)
        {
            var open = MediaDialogs.Button("Open folder");
            open.Clicked += async (_, _) => await _files.OpenSavedFileLocationAsync(savedStrip);
            footer.Children.Add(open);
        }
        else
        {
            var shareStrip = MediaDialogs.Button("Share strip");
            shareStrip.Clicked += async (_, _) => await _files.ShareFileAsync(image, "Story strip");
            var shareStart = MediaDialogs.Button("Share start frame");
            shareStart.Clicked += async (_, _) => await _files.ShareFileAsync(startImage, "Start frame");
            footer.Children.Add(shareStrip); footer.Children.Add(shareStart);
        }
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        close.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(); };
        footer.Children.Add(close);
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Export strip", ThemeKey.CardText1, 18), 560, 340);
        await done.Task;
    }

    private async Task<bool?> ChooseStartInStripAsync()
    {
        var check = (new CheckBox { IsChecked = _project.IncludeStartFrameInStrip })
            .ThemeColor(CheckBox.ColorProperty, ThemeKey.ButtonPrimaryBackground);
        var body = new HorizontalStackLayout { Spacing = 6,
            Children = { check, MediaDialogs.Label("Include start frame in strip", ThemeKey.CardText1) } };
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var export = MediaDialogs.Button("Export", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(export);
        var done = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(null); };
        export.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(check.IsChecked); };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Export strip", ThemeKey.CardText1, 18), 500, 250);
        return await done.Task;
    }
}
