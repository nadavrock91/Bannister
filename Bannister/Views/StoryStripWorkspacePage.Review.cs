using System.Collections.ObjectModel;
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
        var frames = _project.Frames.Where(f => f.RoundId == ActiveRound.Id).ToList();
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
        var image = new Image { Aspect = Aspect.AspectFit,
            HeightRequest = DeviceInfo.Idiom == DeviceIdiom.Phone ? 520 : 680 };
        var info = StoryStripDialogs.Label("", ThemeKey.CardText1, 15);
        body.Children.Add(image); body.Children.Add(info);
        var keyHint = StoryStripDialogs.Label("Swipe left: reject · right: candidate · tap: winner · Windows: ←/→ browse, C/W/X review, P place, Z undo", ThemeKey.CardText2, 11);
        body.Children.Add(keyHint);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var previous = StoryStripDialogs.Button("← Prev");
        var reject = StoryStripDialogs.Button("Reject", ThemeKey.ErrorButtonBackground);
        var candidate = StoryStripDialogs.Button("Candidate");
        var winner = StoryStripDialogs.Button("Winner", ThemeKey.SuccessButtonBackground);
        var place = StoryStripDialogs.Button("Place in strip", ThemeKey.SuccessButtonBackground);
        var attach = StoryStripDialogs.Button("Attach full-res");
        var extract = StoryStripDialogs.Button("Save crop");
        var next = StoryStripDialogs.Button("Next →");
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
        previous.Clicked += (_, _) => { _reviewIndex = Math.Max(0, _reviewIndex - 1); Display(); };
        next.Clicked += (_, _) => { _reviewIndex = Math.Min(frames.Count - 1, _reviewIndex + 1); Display(); };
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
        image.GestureRecognizers.Add(new SwipeGestureRecognizer { Direction = SwipeDirection.Left,
            Command = new Command(async () => await Mark("Rejected")) });
        image.GestureRecognizers.Add(new SwipeGestureRecognizer { Direction = SwipeDirection.Right,
            Command = new Command(async () => await Mark("Candidate")) });
        var tap = new TapGestureRecognizer(); tap.Tapped += async (_, _) => await Mark("Winner");
        image.GestureRecognizers.Add(tap);
#if WINDOWS
        var keyboard = new Entry { Placeholder = "Keyboard shortcuts here", WidthRequest = 190 };
        keyboard.ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(keyboard);
        keyboard.HandlerChanged += (_, _) =>
        {
            if (keyboard.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox native)
                native.PreviewKeyDown += async (_, args) =>
                {
                    switch (args.Key)
                    {
                        case Windows.System.VirtualKey.Left: _reviewIndex = Math.Max(0, _reviewIndex - 1); Display(); break;
                        case Windows.System.VirtualKey.Right: _reviewIndex = Math.Min(frames.Count - 1, _reviewIndex + 1); Display(); break;
                        case Windows.System.VirtualKey.C: await Mark("Candidate"); break;
                        case Windows.System.VirtualKey.W: await Mark("Winner"); break;
                        case Windows.System.VirtualKey.X: await Mark("Rejected"); break;
                        case Windows.System.VirtualKey.P: await PlaceAsync(frames[_reviewIndex]); break;
                        case Windows.System.VirtualKey.Z: await Undo(); break;
                        default: return;
                    }
                    args.Handled = true;
                };
        };
#endif
        Display();
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label("Frame review", ThemeKey.CardText1, 18), 10000, 10000);
        await done.Task;
    }

    private async Task ShowOtherRoundsAsync()
    {
        var other = _project.Frames.Where(f => f.RoundId != ActiveRound.Id &&
            f.Review is "Candidate" or "Winner").ToList();
        if (other.Count == 0)
        {
            await StoryStripDialogs.NoticeAsync(this, "Other rounds", "No candidates or winners in other rounds yet.");
            return;
        }
        var body = new VerticalStackLayout { Spacing = 5 };
        var picker = new Picker { Title = "Filter round" };
        var rounds = _project.Rounds.Where(r => r.Id != ActiveRound.Id && other.Any(f => f.RoundId == r.Id)).ToList();
        picker.ItemsSource = new[] { "All rounds" }.Concat(rounds.Select(r => r.Name)).ToList();
        picker.SelectedIndex = 0;
        picker.ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(picker);
        var items = new ObservableCollection<StoryTile>();
        var list = new CollectionView { ItemsSource = items, HeightRequest = 490,
            ItemsLayout = new GridItemsLayout(DeviceInfo.Idiom == DeviceIdiom.Phone ? 2 : 5,
                ItemsLayoutOrientation.Vertical),
            ItemTemplate = new DataTemplate(() =>
            {
                var stack = new VerticalStackLayout { Spacing = 2 };
                var image = new Image { Aspect = Aspect.AspectFill, HeightRequest = 110 };
                image.SetBinding(Image.SourceProperty, nameof(StoryTile.Path));
                stack.Children.Add(image);
                var place = StoryStripDialogs.Button("Place +");
                place.Clicked += async (sender, _) =>
                {
                    if ((sender as Button)?.BindingContext is StoryTile tile) await PlaceAsync(tile.Frame);
                };
                stack.Children.Add(place); return stack;
            }) };
        void Refresh()
        {
            items.Clear();
            string? id = picker.SelectedIndex > 0 ? rounds[picker.SelectedIndex - 1].Id : null;
            foreach (var frame in other.Where(f => id == null || f.RoundId == id))
                items.Add(new StoryTile(frame, _store.ImagePath(_project, frame.ThumbnailFile)));
        }
        picker.SelectedIndexChanged += (_, _) => Refresh(); Refresh();
        body.Children.Add(list);
        var done = new TaskCompletionSource();
        var close = StoryStripDialogs.Button("Done", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(this, body, close,
            StoryStripDialogs.Label("Candidates and winners from other rounds", ThemeKey.CardText1, 18), 900, 800);
        await done.Task;
    }
}
