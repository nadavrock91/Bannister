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
        var select = FrameIconButton("\U0001F446", "Select");
        var placeEnd = FrameIconButton("\u2935\u2935", "Place at end", ThemeKey.SuccessButtonBackground);
        var placeChoice = FrameIconButton("\u2935", "Place into strip", ThemeKey.SuccessButtonBackground);
        var replace = FrameIconButton("\U0001F504", "Replace a slot", ThemeKey.InfoButtonBackground);
        var branch = FrameIconButton("\U0001F33F", "Branch: new strip with this frame",
            ThemeKey.SuccessButtonBackground);
        var candidate = FrameIconButton("\u2606", "Frame candidate");
        var global = FrameIconButton("\u2606\u2606", "Global candidate", ThemeKey.HighlightIndigo);
        global.ThemeColor(Button.TextColorProperty, ThemeKey.HighlightIndigoText);
        var actions = new Grid { ColumnSpacing = 4 };
        for (int i = 0; i < 7; i++) actions.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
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
        var footer = new VerticalStackLayout { Spacing = 4 };
        var navigationRow = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        navigationRow.Children.Add(close);
        navigationRow.Children.Add(navigation.PreviousButton);
        navigationRow.Children.Add(navigation.NextButton);
        footer.Children.Add(navigationRow);
        var actionButtons = new[] { select, placeChoice, placeEnd, candidate, global, replace, branch };
        for (int i = 0; i < actionButtons.Length; i++)
        {
            actions.Add(actionButtons[i], i, 0);
        }
        footer.Children.Add(actions);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void RefreshPlaceIcons()
        {
            bool canCreate = !PlacingBlocked();
            placeEnd.IsVisible = canCreate;
            placeChoice.IsVisible = canCreate;
            replace.IsVisible = ActiveStrip.Slots.Count > 0;
            actions.ColumnDefinitions[1].Width = canCreate ? GridLength.Star : new GridLength(0);
            actions.ColumnDefinitions[2].Width = canCreate ? GridLength.Star : new GridLength(0);
            actions.ColumnDefinitions[5].Width = replace.IsVisible ? GridLength.Star : new GridLength(0);
        }
        void Display()
        {
            var frame = page[index];
            navigation.Image.Source = ImageSource.FromFile(_store.ImagePath(_project, frame.ImageFile));
            var original = frame.IsCandidateCopy
                ? _project.Frames.FirstOrDefault(item => item.Id == frame.CandidateSourceFrameId) ?? frame
                : frame;
            var round = _project.Rounds.FirstOrDefault(item => item.Id == original.RoundId);
            var grid = _project.Grids.FirstOrDefault(item => item.Id == original.GridId);
            string sourceName = grid?.OriginalName ?? original.SourceName;
            if (sourceName.Length == 0) sourceName = round?.Name ?? "Frame";
            string target = frame.TargetPosition < 0 ? "Unsorted" : ImportTargetName(frame.TargetPosition);
            info.Text = $"{index + 1} of {page.Count} · {target} · row {frame.Row + 1}, column {frame.Column + 1}\nSource: {sourceName}";
            status.Text = "";
            select.ThemeColor(VisualElement.BackgroundColorProperty,
                _selected.Contains(frame.Id) ? ThemeKey.ButtonPrimaryBackground :
                ThemeKey.SecondaryButtonBackground);
            candidate.Text = IsCandidate(frame, CandidateActionPositionFor(frame)) ? "\u2605" : "\u2606";
            global.Text = IsGlobalCandidate(frame) ? "\u2605\u2605" : "\u2606\u2606";
            RefreshPlaceIcons();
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
            candidate.Text = IsCandidate(frame, CandidateActionPositionFor(frame)) ? "\u2605" : "\u2606";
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
            global.Text = IsGlobalCandidate(frame) ? "\u2605\u2605" : "\u2606\u2606";
        });
        select.Clicked += (_, _) =>
        {
            var frame = page[index];
            if (!_selected.Add(frame.Id)) _selected.Remove(frame.Id);
            select.ThemeColor(VisualElement.BackgroundColorProperty,
                _selected.Contains(frame.Id) ? ThemeKey.ButtonPrimaryBackground :
                ThemeKey.SecondaryButtonBackground);
            RefreshVisibleTile(frame);
        };
        placeEnd.Clicked += async (_, _) => await RunAsync(async () =>
        {
            int? slot = await PlaceAsync(page[index], ActiveStrip.Slots.Count);
            if (slot != null)
            {
                status.Text = $"Placed in slot {slot.Value + 1}";
                RefreshPlaceIcons();
            }
        });
        placeChoice.Clicked += async (_, _) => await RunAsync(async () =>
        {
            int? slot = await PlaceAsync(page[index]);
            if (slot != null)
            {
                status.Text = $"Placed in slot {slot.Value + 1}";
                RefreshPlaceIcons();
            }
        });
        replace.Clicked += async (_, _) => await RunAsync(async () =>
        {
            int? slot = await PlaceAsync(page[index], replaceOnly: true);
            if (slot != null) status.Text = $"Replaced slot {slot.Value + 1}";
        });
        branch.Clicked += async (_, _) => await RunAsync(async () =>
        {
            if (!await BranchAsync(page[index])) return;
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult();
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
