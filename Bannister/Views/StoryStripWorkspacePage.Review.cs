using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    // Full-size browsing for the project frame pool. Review decisions remain stored on frames.
    private async Task ShowReviewAsync()
    {
        var frames = OrderedFrames(_project.Frames.Where(f => f.Review != "Rejected")).ToList();
        if (frames.Count == 0) return;
        _reviewIndex = Math.Clamp(_reviewIndex, 0, frames.Count - 1);
        var info = StoryStripDialogs.Label("", ThemeKey.CardText1, 15);
        ImageViewerNavigation navigation = null!;
        navigation = new ImageViewerNavigation(
            () => { _reviewIndex = Math.Max(0, _reviewIndex - 1); Display(); return Task.CompletedTask; },
            () => { _reviewIndex = Math.Min(frames.Count - 1, _reviewIndex + 1); Display(); return Task.CompletedTask; },
            () => { _reviewIndex = Math.Min(frames.Count - 1, _reviewIndex + 1); Display(); return Task.CompletedTask; },
            () => { _reviewIndex = Math.Max(0, _reviewIndex - 1); Display(); return Task.CompletedTask; });
        var body = new VerticalStackLayout { Spacing = 6, Children = { navigation.Image, info } };
#if WINDOWS
        body.Children.Add(navigation.KeyboardInput);
#endif
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        footer.Children.Add(close);
        footer.Children.Add(navigation.PreviousButton);
        footer.Children.Add(navigation.NextButton);
        void Display()
        {
            var frame = frames[_reviewIndex];
            navigation.Image.Source = ImageSource.FromFile(_store.ImagePath(_project, frame.ImageFile));
            var round = _project.Rounds.FirstOrDefault(r => r.Id == frame.RoundId);
            info.Text = $"{_reviewIndex + 1} / {frames.Count} ? {round?.Name ?? "Frame"} ? grid row {frame.Row + 1}, column {frame.Column + 1}";
            navigation.SetBounds(_reviewIndex, frames.Count);
        }
        Display();
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label("Frame", ThemeKey.CardText1, 18), 10000, 10000);
#if WINDOWS
        navigation.KeyboardInput.Focus();
#endif
        await done.Task;
    }
}
