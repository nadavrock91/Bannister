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
        if (!_files.SupportsImageFolder)
        {
            await _files.ShareFileAsync(image, "Story strip");
            return;
        }
        string filename = string.Concat((_project.Name + "_" + strip.Name).Select(ch =>
            Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + "_strip.png";
        string? saved = await _files.SaveToDefaultFolderAsync(image, filename);
        if (saved == null) return;
        var body = new VerticalStackLayout { Spacing = 8,
            Children = { MediaDialogs.Label($"Saved {Path.GetFileName(saved)}", ThemeKey.CardText1, 15) } };
        var open = MediaDialogs.Button("Open folder");
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var footer = new HorizontalStackLayout { Spacing = 8, Children = { open, close } };
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        open.Clicked += async (_, _) => { await _files.OpenLastSavedFolderAsync(); if (popup != null) await popup.CloseAsync(); done.TrySetResult(); };
        close.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(); };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Export strip", ThemeKey.CardText1, 18), 500, 300);
        await done.Task;
    }

}
