using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private async Task ExportStripAsync()
    {
        var strip = ActiveStrip;
        var frames = strip.Slots.Select(FrameAt).ToList();
        if (frames.Count == 0 || frames.Any(frame => frame == null))
        {
            await MediaDialogs.NoticeAsync(this, "Export strip",
                "Fill every slot in the active strip before exporting it.");
            return;
        }
        string image = await _store.BuildNumberedImageAsync(_project, frames,
            _project.LastPanelWidth is >= 160 and <= 1200 ? _project.LastPanelWidth : 520, true);
        string filename = string.Concat((_project.Name + "_" + strip.Name).Select(ch =>
            Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + "_strip.png";
        string saved = await _files.SaveToDownloadsAsync(image, filename, "image/png");
        var body = new VerticalStackLayout { Spacing = 8,
            Children = { MediaDialogs.Label("Saved to Downloads", ThemeKey.CardText1, 15),
                MediaDialogs.Label(filename, ThemeKey.CardText1, 13) } };
        var action = MediaDialogs.Button(_files.CanOpenSavedFileLocation ? "Open folder" : "Share");
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, Children = { action, close } };
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        action.Clicked += async (_, _) =>
        {
            if (_files.CanOpenSavedFileLocation)
                await _files.OpenSavedFileLocationAsync(saved);
            else
                await _files.ShareFileAsync(image, "Story strip");
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult();
        };
        close.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(); };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Export strip", ThemeKey.CardText1, 18), 500, 300);
        await done.Task;
    }

}
