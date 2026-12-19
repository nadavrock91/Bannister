using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private async Task ShowStripViewerAsync(int initialSlot)
    {
        var strip = ActiveStrip;
        if (strip.Slots.Count == 0) return;
        int index = Math.Clamp(initialSlot, 0, strip.Slots.Count - 1);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var title = MediaDialogs.Label("", ThemeKey.CardText1, 18);
        var source = MediaDialogs.Label("", ThemeKey.CardText2, 13);
        var attemptInfo = MediaDialogs.Label("", ThemeKey.CardText2, 12);
        var blank = MediaDialogs.Label("Blank slot", ThemeKey.CardText2, 20);
        blank.HeightRequest = DeviceInfo.Idiom == DeviceIdiom.Phone ? 520 : 680;
        blank.HorizontalTextAlignment = TextAlignment.Center;
        blank.VerticalTextAlignment = TextAlignment.Center;

        var moveEarlier = MediaDialogs.Button("Move earlier");
        var moveLater = MediaDialogs.Button("Move later");
        var remove = MediaDialogs.Button("Remove from strip", ThemeKey.ErrorButtonBackground);
        var changeStart = MediaDialogs.Button("Change start frame");
        var viewFullSize = MediaDialogs.Button("View full size");
        var caption = MediaDialogs.StyleEntry(new Entry { Placeholder = "What happens in this frame?" });
        var saveCaption = MediaDialogs.Button("Save caption");
        ImageViewerNavigation navigation = null!;
        navigation = new ImageViewerNavigation(
            () => NavigateAsync(-1), () => NavigateAsync(1),
            () => NavigateAsync(1), () => NavigateAsync(-1));
        navigation.AttachSwipes(blank);
        var body = new VerticalStackLayout { Spacing = 8,
            Children = { navigation.Image, blank, source, attemptInfo, caption } };
#if WINDOWS
        body.Children.Add(navigation.KeyboardInput);
#endif
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        footer.Children.Add(close);
        footer.Children.Add(navigation.PreviousButton);
        footer.Children.Add(navigation.NextButton);
        var more = MediaDialogs.Button("More", ThemeKey.NeutralButtonBackground);
        if (_compact) footer.Children.Add(more);
        else foreach (var button in new[] { moveEarlier, moveLater, remove, changeStart, viewFullSize, saveCaption })
            footer.Children.Add(button);

        void Display()
        {
            if (strip.Slots.Count == 0) return;
            index = Math.Clamp(index, 0, strip.Slots.Count - 1);
            _project.SelectedSlot = index;
            caption.Text = strip.CaptionAt(index);
            var frame = FrameAt(strip.Slots[index]);
            attemptInfo.Text = index > 0 && frame != null
                ? $"Grid attempts for this slot: {strip.AttemptsAt(index)}" : "";
            title.Text = $"Slot {index + 1} of {strip.Slots.Count} · {strip.Name}";
            string? relative = frame == null ? null : index == 0 && frame.FullResolutionFile.Length > 0
                ? frame.FullResolutionFile : frame.ImageFile;
            string? path = relative == null ? null : _store.ImagePath(_project, relative);
            bool hasImage = path != null && File.Exists(path);
            navigation.Image.Source = hasImage ? ImageSource.FromFile(path!) : null;
            navigation.Image.IsVisible = hasImage;
            blank.Text = frame == null ? "Blank slot" : "Image file missing";
            blank.IsVisible = !hasImage;
            if (frame == null) source.Text = "No frame placed here.";
            else
            {
                var round = _project.Rounds.FirstOrDefault(r => r.Id == frame.RoundId);
                var grid = _project.Grids.FirstOrDefault(g => g.Id == frame.GridId);
                source.Text = $"Source: {round?.Name ?? "Unknown round"}" +
                    (grid == null ? " · standalone image" :
                        $" · {grid.OriginalName} · row {frame.Row + 1}, column {frame.Column + 1}");
            }
            navigation.SetBounds(index, strip.Slots.Count);
            moveEarlier.IsEnabled = index > 0;
            moveLater.IsEnabled = index < strip.Slots.Count - 1;
            changeStart.IsVisible = index == 0;
            viewFullSize.IsVisible = index == 0 && hasImage;
            RefreshStrip();
#if WINDOWS
            navigation.KeyboardInput.Focus();
#endif
        }

        async Task NavigateAsync(int direction)
        {
            if (strip.Slots.Count == 0) return;
            strip.SetCaption(index, (caption.Text ?? "").ReplaceLineEndings(" ").Trim());
            await _store.SaveAsync(_project);
            index = Math.Clamp(index + direction, 0, strip.Slots.Count - 1);
            Display();
        }

        async Task CloseAsync()
        {
            if (strip.Slots.Count > 0)
                strip.SetCaption(index, (caption.Text ?? "").ReplaceLineEndings(" ").Trim());
            if (popup != null) await popup.CloseAsync();
            _project.SelectedSlot = strip.Slots.Count == 0 ? -1 : Math.Clamp(index, 0, strip.Slots.Count - 1);
            try
            {
                await SaveStripAsync();
                await ScrollToViewedSlotAsync();
            }
            finally { done.TrySetResult(); }
        }

        async Task SwapAsync(int direction)
        {
            strip.SetCaption(index, (caption.Text ?? "").ReplaceLineEndings(" ").Trim());
            int target = index + direction;
            if (target < 0 || target >= strip.Slots.Count) return;
            if ((index == 0 || target == 0) && !await MediaDialogs.ConfirmAsync(this,
                "Move start frame", "This changes which frame starts the strip. Continue?", "Move")) return;
            strip.SwapSlots(index, target);
            index = target;
            _project.SelectedSlot = index;
            await SaveStripAsync();
            Display();
        }

        async Task RemoveAsync()
        {
            strip.SetCaption(index, (caption.Text ?? "").ReplaceLineEndings(" ").Trim());
            string message = strip.Slots[index] == null
                ? $"Remove blank slot {index + 1}?"
                : $"Clear slot {index + 1}? Its frame remains in the project and its attempts stay with the slot.";
            if (!await MediaDialogs.ConfirmAsync(this,
                index == 0 ? "Remove start frame" : "Remove slot", message, "Remove")) return;
            if (strip.Slots[index] == null) strip.RemoveSlot(index);
            else strip.Slots[index] = null;
            if (strip.Slots.Count > 0) index = Math.Min(index, strip.Slots.Count - 1);
            _project.SelectedSlot = strip.Slots.Count == 0 ? -1 : index;
            await SaveStripAsync();
            if (strip.Slots.Count == 0) await CloseAsync();
            else Display();
        }

        async Task ViewFullSizeAsync()
        {
            var start = FrameAt(strip.Slots[0]);
            if (start == null) return;
            string relative = start.FullResolutionFile.Length > 0 ? start.FullResolutionFile : start.ImageFile;
            string path = _store.ImagePath(_project, relative);
            if (File.Exists(path))
                await Launcher.OpenAsync(new OpenFileRequest("Start frame", new ReadOnlyFile(path)));
        }
        async Task SaveCaptionAsync()
        {
            strip.SetCaption(index, (caption.Text ?? "").ReplaceLineEndings(" ").Trim());
            await SaveStripAsync();
        }
        async Task ChangeStartAsync()
        {
            strip.SetCaption(index, (caption.Text ?? "").ReplaceLineEndings(" ").Trim());
            await _store.SaveAsync(_project);
            await ChooseStartFrameAsync();
            if (strip.Slots.Count > 0) { index = 0; Display(); }
#if WINDOWS
            navigation.KeyboardInput.Focus();
#endif
        }
        async Task ShowMoreAsync()
        {
            var commands = new List<(string Title, Func<Task> Run)>
            {
                ("Move earlier", () => SwapAsync(-1)),
                ("Move later", () => SwapAsync(1)),
                ("Remove from strip", RemoveAsync),
                ("Save caption", SaveCaptionAsync)
            };
            if (index == 0)
            {
                commands.Add(("Change start frame", ChangeStartAsync));
                if (FrameAt(strip.Slots[0]) != null) commands.Add(("View full size", ViewFullSizeAsync));
            }
            var menu = new VerticalStackLayout { Spacing = 5 };
            var chosen = new TaskCompletionSource<Func<Task>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            ViewportPopupHandle? menuPopup = null;
            foreach (var (name, run) in commands)
            {
                var button = MediaDialogs.Button(name);
                button.Clicked += async (_, _) =>
                {
                    if (menuPopup != null) await menuPopup.CloseAsync();
                    chosen.TrySetResult(run);
                };
                menu.Children.Add(button);
            }
            var dismiss = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
            dismiss.Clicked += async (_, _) =>
            {
                if (menuPopup != null) await menuPopup.CloseAsync();
                chosen.TrySetResult(null);
            };
            menuPopup = ViewportPopup.Show(this, menu, dismiss,
                MediaDialogs.Label("Slot actions", ThemeKey.CardText1, 18), 430, 520);
            var selected = await chosen.Task;
            if (selected != null) await selected();
        }
        viewFullSize.Clicked += async (_, _) => await RunAsync(ViewFullSizeAsync);
        saveCaption.Clicked += async (_, _) => await RunAsync(SaveCaptionAsync);
        close.Clicked += async (_, _) => await RunAsync(CloseAsync);
        moveEarlier.Clicked += async (_, _) => await RunAsync(() => SwapAsync(-1));
        moveLater.Clicked += async (_, _) => await RunAsync(() => SwapAsync(1));
        remove.Clicked += async (_, _) => await RunAsync(RemoveAsync);
        changeStart.Clicked += async (_, _) => await RunAsync(ChangeStartAsync);
        more.Clicked += async (_, _) => await RunAsync(ShowMoreAsync);
        Display();
        popup = ViewportPopup.Show(this, body, footer, title, 10000, 10000);
#if WINDOWS
        navigation.KeyboardInput.Focus();
#endif
        await done.Task;
    }

    private async Task ScrollToViewedSlotAsync()
    {
        if (_slotScroll == null || _project.SelectedSlot < 0) return;
        await Task.Yield();
        double slotStep = _compact ? 74 : 114;
        double center = _project.SelectedSlot * slotStep + (_compact ? 34 : 54);
        await _slotScroll.ScrollToAsync(Math.Max(0, center - _slotScroll.Width / 2), 0, true);
    }
}
