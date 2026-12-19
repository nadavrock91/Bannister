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
        var replace = MediaDialogs.Button("Replace…", ThemeKey.InfoButtonBackground);
        var candidate = MediaDialogs.Button("☆ Candidate");
        var global = MediaDialogs.Button("◇ Global", ThemeKey.HighlightIndigo);
        global.ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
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
            foreach (var button in new[] { select, placeEnd, placeChoice, replace, candidate, global })
            { button.FontSize = 12; button.Padding = new Thickness(7, 0); }
        }
        foreach (var button in new[] { select, placeEnd, placeChoice, replace, candidate, global })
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
            global.Text = IsGlobalCandidate(frame) ? "◆ Global" : "◇ Global";
            placeEnd.IsVisible = !PlacingBlocked();
            placeChoice.IsVisible = !PlacingBlocked();
            replace.IsVisible = ActiveStrip.Slots.Count > 0;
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
        global.Clicked += async (_, _) => await RunAsync(async () =>
        {
            var frame = page[index];
            status.Text = await ToggleGlobalCandidateAsync(frame);
            if (!_project.Frames.Contains(frame) || IsGlobalView && !IsGlobalCandidate(frame))
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult();
                return;
            }
            global.Text = IsGlobalCandidate(frame) ? "◆ Global" : "◇ Global";
        });
        select.Clicked += (_, _) =>
        {
            var frame = page[index];
            if (!_selected.Add(frame.Id)) _selected.Remove(frame.Id);
            select.Text = _selected.Contains(frame.Id) ? "Selected" : "Select";
            RefreshVisibleTile(frame);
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
        replace.Clicked += async (_, _) => await RunAsync(async () =>
        {
            int? slot = await PlaceAsync(page[index], replaceOnly: true);
            if (slot != null) status.Text = $"Replaced slot {slot.Value + 1}";
        });
        close.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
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
