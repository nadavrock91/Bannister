using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private async Task ShowFrameAsync(StoryFrame selected)
    {
        // The viewer uses exactly the page of thumbnails that was visible when opened.
        var page = _pageFrames.ToList();
        if (page.Count == 0) return;
        int index = Math.Max(0, page.FindIndex(frame => frame.Id == selected.Id));
        var info = MediaDialogs.Label("", ThemeKey.CardText2, 13);
        var status = MediaDialogs.Label("", ThemeKey.SuccessText, 13);
        var select = MediaDialogs.Button("Select");
        var placeEnd = MediaDialogs.Button("Place at end", ThemeKey.SuccessButtonBackground);
        var placeChoice = MediaDialogs.Button("Place…", ThemeKey.SuccessButtonBackground);
        var candidate = MediaDialogs.Button("☆ Candidate");
        ImageViewerNavigation navigation = null!;
        navigation = new ImageViewerNavigation(
            () => { index = Math.Max(0, index - 1); Display(); return Task.CompletedTask; },
            () => { index = Math.Min(page.Count - 1, index + 1); Display(); return Task.CompletedTask; },
            () => { index = Math.Min(page.Count - 1, index + 1); Display(); return Task.CompletedTask; },
            () => { index = Math.Max(0, index - 1); Display(); return Task.CompletedTask; });
        var body = new VerticalStackLayout { Spacing = 8, Children = { navigation.Image, info, status } };
#if WINDOWS
        body.Children.Add(navigation.KeyboardInput);
#endif
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        footer.Children.Add(close);
        footer.Children.Add(navigation.PreviousButton);
        footer.Children.Add(navigation.NextButton);
        if (_compact)
        {
            foreach (var button in new[] { select, placeEnd, placeChoice, candidate })
            { button.FontSize = 12; button.Padding = new Thickness(7, 0); }
        }
        foreach (var button in new[] { select, placeEnd, placeChoice, candidate })
            footer.Children.Add(button);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void Display()
        {
            var frame = page[index];
            navigation.Image.Source = ImageSource.FromFile(_store.ImagePath(_project, frame.ImageFile));
            var round = _project.Rounds.FirstOrDefault(item => item.Id == frame.RoundId);
            info.Text = $"{index + 1} of {page.Count} · {round?.Name ?? "Frame"} · row {frame.Row + 1}, column {frame.Column + 1}";
            status.Text = "";
            select.Text = _selected.Contains(frame.Id) ? "Selected" : "Select";
            candidate.Text = IsCandidate(frame, CandidateActionPositionFor(frame)) ? "★ Candidate" : "☆ Candidate";
            placeEnd.IsVisible = !PlacingBlocked();
            placeChoice.IsVisible = !PlacingBlocked();
            navigation.SetBounds(index, page.Count);
        }
        candidate.Clicked += async (_, _) => await RunAsync(async () =>
        {
            var frame = page[index];
            status.Text = await ToggleCandidateAsync(frame);
            if (!_project.Frames.Contains(frame))
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult();
                return;
            }
            candidate.Text = IsCandidate(frame, CandidateActionPositionFor(frame)) ? "★ Candidate" : "☆ Candidate";
        });
        select.Clicked += (_, _) =>
        {
            var frame = page[index];
            if (!_selected.Add(frame.Id)) _selected.Remove(frame.Id);
            select.Text = _selected.Contains(frame.Id) ? "Selected" : "Select";
        };
        placeEnd.Clicked += async (_, _) => await RunAsync(async () =>
        {
            int? slot = await PlaceAsync(page[index], ActiveStrip.Slots.Count);
            if (slot != null)
            {
                status.Text = $"Placed in slot {slot.Value + 1}";
                placeEnd.IsVisible = !PlacingBlocked();
                placeChoice.IsVisible = !PlacingBlocked();
            }
        });
        placeChoice.Clicked += async (_, _) => await RunAsync(async () =>
        {
            int? slot = await PlaceAsync(page[index]);
            if (slot != null)
            {
                status.Text = $"Placed in slot {slot.Value + 1}";
                placeEnd.IsVisible = !PlacingBlocked();
                placeChoice.IsVisible = !PlacingBlocked();
            }
        });
        close.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            RefreshFrames();
            done.TrySetResult();
        };
        Display();
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Frame", ThemeKey.CardText1, 18), 10000, 10000);
#if WINDOWS
        navigation.KeyboardInput.Focus();
#endif
        await done.Task;
    }
}
