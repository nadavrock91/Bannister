using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    private async Task UndoReviewAsync()
    {
        if (_undo.Count == 0) return;
        var (id, previous) = _undo.Pop();
        var frame = _project.Frames.FirstOrDefault(f => f.Id == id);
        if (frame == null) return;
        frame.Review = previous;
        await _store.SaveAsync(_project);
        UpdateReviewTile(frame);
    }

    private async Task ShowReviewAsync()
    {
        var frames = OrderedFrames(_project.Frames.Where(f => f.RoundId == ActiveRound.Id)).ToList();
        if (frames.Count == 0)
        {
            await StoryStripDialogs.NoticeAsync(this, "Review", "Import a grid into this round first.");
            return;
        }
        _reviewIndex = Math.Clamp(_reviewIndex, 0, frames.Count - 1);
        _reviewOpen = true;
        _project.ActiveView = "Review";
        await _store.SaveAsync(_project);
        var body = new VerticalStackLayout { Spacing = 6 };
        var info = StoryStripDialogs.Label("", ThemeKey.CardText1, 15);
        ImageViewerNavigation navigation = null!;
        Image image = null!;
        navigation = new ImageViewerNavigation(
            () => { _reviewIndex = Math.Max(0, _reviewIndex - 1); Display(); return Task.CompletedTask; },
            () => { _reviewIndex = Math.Min(frames.Count - 1, _reviewIndex + 1); Display(); return Task.CompletedTask; },
            () => Mark("Rejected"), () => Mark("Candidate")
#if WINDOWS
            , async key =>
            {
                switch (key)
                {
                    case Windows.System.VirtualKey.C: await Mark("Candidate"); return true;
                    case Windows.System.VirtualKey.W: await Mark("Winner"); return true;
                    case Windows.System.VirtualKey.X: await Mark("Rejected"); return true;
                    case Windows.System.VirtualKey.P: await PlaceAsync(frames[_reviewIndex]); return true;
                    case Windows.System.VirtualKey.Z: await Undo(); return true;
                    default: return false;
                }
            }
#endif
            );
        image = navigation.Image;
        body.Children.Add(image); body.Children.Add(info);
        var keyHint = StoryStripDialogs.Label("Swipe left: reject · right: candidate · tap: winner · Windows: ←/→ browse, C/W/X review, P place, Z undo", ThemeKey.CardText2, 11);
        body.Children.Add(keyHint);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var previous = navigation.PreviousButton;
        var reject = StoryStripDialogs.Button("Reject", ThemeKey.ErrorButtonBackground);
        var candidate = StoryStripDialogs.Button("Candidate");
        var winner = StoryStripDialogs.Button("Winner", ThemeKey.SuccessButtonBackground);
        var place = StoryStripDialogs.Button("Place in strip", ThemeKey.SuccessButtonBackground);
        var attach = StoryStripDialogs.Button("Attach full-res");
        var extract = StoryStripDialogs.Button("Save crop");
        var next = navigation.NextButton;
        var undo = StoryStripDialogs.Button("Undo");
        foreach (var button in new[] { close, previous, reject, candidate, winner, place, attach, extract, next, undo })
            footer.Children.Add(button);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        void Display()
        {
            var frame = frames[_reviewIndex];
            image.Source = ImageSource.FromFile(_store.ImagePath(_project, frame.ImageFile));
            info.Text = $"{_reviewIndex + 1} / {frames.Count} · {frame.Review} · grid row {frame.Row + 1}, column {frame.Column + 1}";
            navigation.SetBounds(_reviewIndex, frames.Count);
        }
        async Task Mark(string status)
        {
            var frame = frames[_reviewIndex];
            _undo.Push((frame.Id, frame.Review));
            frame.Review = status;
            await _store.SaveAsync(_project);
            UpdateReviewTile(frame);
            if (_reviewIndex < frames.Count - 1) _reviewIndex++;
            Display();
        }
        close.Clicked += async (_, _) =>
        {
            popup?.Close(); _reviewOpen = false; _project.ActiveView = "Grid";
            await _store.SaveAsync(_project); done.TrySetResult();
        };
        reject.Clicked += async (_, _) => await Mark("Rejected");
        candidate.Clicked += async (_, _) => await Mark("Candidate");
        winner.Clicked += async (_, _) => await Mark("Winner");
        place.Clicked += async (_, _) => await PlaceAsync(frames[_reviewIndex]);
        attach.Clicked += async (_, _) =>
        {
            var picked = await _files.PickImagesAsync();
            if (picked.Count == 0) return;
            await _store.AttachFullResolutionAsync(_project, frames[_reviewIndex], picked[0]);
            info.Text += " · full-resolution image attached";
        };
        extract.Clicked += async (_, _) =>
        {
            var frame = frames[_reviewIndex];
            await _files.SaveFileAsync(_store.ImagePath(_project, frame.ImageFile), $"frame_{frame.Id}.png");
        };
        async Task Undo()
        {
            if (_undo.Count == 0) return;
            var (id, previousStatus) = _undo.Pop();
            var frame = frames.FirstOrDefault(f => f.Id == id);
            if (frame == null) return;
            frame.Review = previousStatus;
            _reviewIndex = frames.IndexOf(frame);
            await _store.SaveAsync(_project); UpdateReviewTile(frame); Display();
        }
        undo.Clicked += async (_, _) => await Undo();
        var tap = new TapGestureRecognizer(); tap.Tapped += async (_, _) => await Mark("Winner");
        image.GestureRecognizers.Add(tap);
#if WINDOWS
        body.Children.Add(navigation.KeyboardInput);
#endif
        Display();
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label("Frame review", ThemeKey.CardText1, 18), 10000, 10000);
#if WINDOWS
        navigation.KeyboardInput.Focus();
#endif
        await done.Task;
    }

    private async Task ShowOtherRoundsAsync()
    {
        var selected = await PickFrameAsync("Candidates and winners from other rounds",
            _project.Frames.Where(f => f.RoundId != ActiveRound.Id), true);
        if (selected != null) await PlaceAsync(selected);
    }
}
