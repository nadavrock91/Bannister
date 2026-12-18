using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private static int NextEmptyPosition(StoryStrip strip)
    {
        for (int index = 1; index < strip.Slots.Count; index++)
            if (strip.Slots[index] == null) return index;
        return Math.Max(1, strip.Slots.Count);
    }

    private int CurrentTargetPosition =>
        ActiveStrip.Slots.Count == 0 || ActiveStrip.Slots[0] == null
            ? 0 : NextEmptyPosition(ActiveStrip);

    private static string CandidateKey(string stripId, int position) =>
        $"{stripId}:{position}";

    private int CandidateActionPositionFor(StoryFrame frame) =>
        _project.ReviewTargetStripId == ActiveStrip.Id && _project.ReviewTargetPosition >= 0
            ? _project.ReviewTargetPosition
            : frame.TargetStripId == ActiveStrip.Id && frame.TargetPosition >= 0
                ? frame.TargetPosition : CurrentTargetPosition;

    private bool IsCandidate(StoryFrame frame, int position) =>
        frame.CandidateTargets.Contains(CandidateKey(ActiveStrip.Id, position));

    private int TargetAttempts(int position) =>
        ActiveStrip.FrameGridAttempts.TryGetValue(position, out int count) ? count :
            position == CurrentTargetPosition ? ActiveStrip.CurrentFrameAttempts : 0;

    private void SetTargetAttempts(int position, int count)
    {
        ActiveStrip.FrameGridAttempts[position] = Math.Max(0, count);
        if (position == CurrentTargetPosition) ActiveStrip.CurrentFrameAttempts = Math.Max(0, count);
    }

    private bool PlacingBlocked()
    {
        if (!ActiveStrip.BlockPlacingUntilQuota) return false;
        var preset = _project.QuotaPresets.FirstOrDefault(item => item.Id == ActiveStrip.QuotaPresetId);
        if (preset == null) return false;
        int target = CurrentTargetPosition;
        return target == 0 ? ActiveStrip.StartGridCount < preset.GridsBeforeStart :
            TargetAttempts(target) < preset.AttemptsPerFrame;
    }

    private async Task<string> ToggleCandidateAsync(StoryFrame frame)
    {
        int position = CandidateActionPositionFor(frame);
        bool marked = IsCandidate(frame, position);
        if (marked) await _store.RemoveCandidateAsync(_project, frame, ActiveStrip.Id, position);
        else await _store.AddCandidateAsync(_project, frame, ActiveStrip.Id, position);
        RefreshFrames();
        string name = position == 0 ? "Start frame" : $"Frame {position + 1}";
        string message = marked ? $"Removed from {name} candidates" :
            $"Added to {name} candidates";
        _candidateStatus.Text = message;
        _ = ClearCandidateStatusAsync(message);
        return message;
    }

    private async Task ClearCandidateStatusAsync(string message)
    {
        await Task.Delay(2500);
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_candidateStatus.Text == message) _candidateStatus.Text = "";
        });
    }

    private async Task<StoryRound> GetImportRoundAsync(int position)
    {
        var round = _project.Rounds.FirstOrDefault(item =>
            item.TargetStripId == ActiveStrip.Id && item.TargetPosition == position);
        if (round == null)
        {
            round = new StoryRound { Name = $"Frame {position + 1} options",
                TargetStripId = ActiveStrip.Id, TargetPosition = position };
            _project.Rounds.Add(round);
        }
        _project.ActiveRoundId = round.Id;
        _project.ReviewPage = 1;
        await _store.SaveAsync(_project);
        return round;
    }

    private async Task ChooseStartFrameAsync()
    {
        if (CurrentTargetPosition == 0 && PlacingBlocked())
        {
            await MediaDialogs.NoticeAsync(this, "Start frame locked",
                "Reach the start-frame grid quota before choosing a frame.");
            return;
        }
        string? choice = await MediaDialogs.ChooseAsync(this, "Choose start frame",
            "Choose a full-resolution image or an existing frame in this project.",
            "Pick image file", "Pick existing frame");
        StoryFrame? frame = null;
        if (choice == "Pick image file")
        {
            var files = await _files.PickImagesAsync();
            if (files.Count == 0) return;
            frame = await _store.AddStartFrameAsync(_project, ActiveStrip, files[0]);
        }
        else if (choice == "Pick existing frame") frame = await PickExistingFrameAsync();
        if (frame == null) return;
        bool followedCurrentFolder = _project.ReviewTargetStripId == ActiveStrip.Id &&
            _project.ReviewTargetPosition == CurrentTargetPosition;
        if (ActiveStrip.Slots.Count == 0) ActiveStrip.InsertSlot(0, frame.Id);
        else ActiveStrip.Slots[0] = frame.Id;
        if (followedCurrentFolder) SelectCurrentFrameFolder();
        _project.SelectedSlot = 0;
        await SaveStripAsync();
        RefreshFrames();
    }

    private async Task<StoryFrame?> PickExistingFrameAsync()
    {
        var frames = _project.Frames.OrderByDescending(frame => frame.ImportedUtc).ToList();
        if (frames.Count == 0)
        {
            await MediaDialogs.NoticeAsync(this, "Choose start frame", "Import a grid first.");
            return null;
        }
        int page = 1;
        int pages = (frames.Count + 23) / 24;
        var body = new VerticalStackLayout { Spacing = 7 };
        var pageLabel = MediaDialogs.Label("", ThemeKey.CardText2, 12);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var previous = MediaDialogs.Button("← Prev");
        var next = MediaDialogs.Button("Next →");
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        footer.Children.Add(previous); footer.Children.Add(pageLabel);
        footer.Children.Add(next); footer.Children.Add(cancel);
        var done = new TaskCompletionSource<StoryFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void Display()
        {
            body.Children.Clear();
            pageLabel.Text = $"Page {page} of {pages}";
            previous.IsEnabled = page > 1;
            next.IsEnabled = page < pages;
            foreach (var frame in frames.Skip((page - 1) * 24).Take(24))
            {
                var row = new HorizontalStackLayout { Spacing = 8 };
                row.Children.Add(new Image { Source = ImageSource.FromFile(_store.ImagePath(_project,
                    frame.ThumbnailFile)), Aspect = Aspect.AspectFit, WidthRequest = 100, HeightRequest = 120 });
                row.Children.Add(MediaDialogs.Label(
                    _project.Rounds.FirstOrDefault(round => round.Id == frame.RoundId)?.Name ?? "Frame",
                    ThemeKey.CardText2, 12));
                var use = MediaDialogs.Button("Use", ThemeKey.SuccessButtonBackground);
                use.Clicked += async (_, _) =>
                {
                    if (popup != null) await popup.CloseAsync();
                    done.TrySetResult(frame);
                };
                row.Children.Add(use);
                body.Children.Add(row);
            }
        }
        previous.Clicked += (_, _) => { page = Math.Max(1, page - 1); Display(); };
        next.Clicked += (_, _) => { page = Math.Min(pages, page + 1); Display(); };
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        Display();
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Choose existing frame", ThemeKey.CardText1, 18), 700, 750);
        return await done.Task;
    }

    private async Task<int?> PlaceAsync(StoryFrame frame, int? forcedSlot = null)
    {
        if (PlacingBlocked())
        {
            await MediaDialogs.NoticeAsync(this, "Frame locked",
                "Reach this target's grid quota before placing a frame.");
            return null;
        }
        var strip = ActiveStrip;
        var round = _project.Rounds.FirstOrDefault(item => item.Id == frame.RoundId);
        int suggested = frame.IsCandidateCopy && frame.TargetStripId == strip.Id
            ? frame.TargetPosition : IsCandidate(frame, CurrentTargetPosition) ? CurrentTargetPosition :
            round?.TargetStripId == strip.Id && round.TargetPosition >= 0
            ? round.TargetPosition : _project.SelectedSlot >= 0
                ? _project.SelectedSlot : NextEmptyPosition(strip);
        int? slot = forcedSlot ?? await PickSlotAsync(strip, suggested);
        if (slot == null) return null;
        int previousTarget = CurrentTargetPosition;
        int previousAttempts = previousTarget > 0 ? TargetAttempts(previousTarget) : 0;
        bool followedCurrentFolder = _project.ReviewTargetStripId == strip.Id &&
            _project.ReviewTargetPosition == previousTarget;
        if (previousTarget > 0) strip.FrameGridAttempts.TryAdd(previousTarget, previousAttempts);
        int attemptsForSlot = slot.Value > 0 ? TargetAttempts(slot.Value) : 0;
        while (strip.Slots.Count < slot.Value) strip.InsertSlot(strip.Slots.Count, null);
        if (slot.Value < strip.Slots.Count && strip.Slots[slot.Value] != null)
        {
            string? choice = await MediaDialogs.ChooseAsync(this, $"Slot {slot.Value + 1} is occupied",
                "Replace its frame or insert before it?", "Replace", "Insert before");
            if (choice == null) return null;
            if (choice == "Insert before") strip.InsertSlot(slot.Value, frame.Id);
            else strip.Slots[slot.Value] = frame.Id;
        }
        else if (slot.Value == strip.Slots.Count) strip.InsertSlot(slot.Value, frame.Id);
        else strip.Slots[slot.Value] = frame.Id;
        if (slot.Value > 0)
        {
            strip.SetAttempts(slot.Value, attemptsForSlot);
            strip.FrameGridAttempts[slot.Value] = 0;
            strip.CurrentFrameAttempts = strip.FrameGridAttempts.GetValueOrDefault(CurrentTargetPosition);
        }
        else strip.CurrentFrameAttempts = strip.FrameGridAttempts.GetValueOrDefault(CurrentTargetPosition);
        if (followedCurrentFolder) SelectCurrentFrameFolder();
        _project.SelectedSlot = slot.Value;
        await SaveStripAsync();
        return slot.Value;
    }

    private async Task<int?> PickSlotAsync(StoryStrip strip, int suggested)
    {
        int count = Math.Max(strip.Slots.Count, suggested) + 1;
        var picker = MediaDialogs.StylePicker(new Picker { Title = "Strip slot",
            ItemsSource = Enumerable.Range(1, count).Select(number =>
                $"Slot {number}: {(number <= strip.Slots.Count && strip.Slots[number - 1] != null ? "occupied" : "empty")}").ToList(),
            SelectedIndex = Math.Clamp(suggested, 0, count - 1) });
        var done = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var place = MediaDialogs.Button("Place", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(place);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        place.Clicked += async (_, _) =>
        {
            int index = picker.SelectedIndex;
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(index < 0 ? null : index);
        };
        popup = ViewportPopup.Show(this, picker, footer,
            MediaDialogs.Label($"Place in {strip.Name}", ThemeKey.CardText1, 18), 580, 360);
        return await done.Task;
    }

    private async Task RemoveSelectedAsync()
    {
        var strip = ActiveStrip;
        int index = _project.SelectedSlot;
        if (index < 0 || index >= strip.Slots.Count) return;
        string message = index == 0
            ? "Remove the start frame? The next slot becomes the start. The frame stays in the project."
            : $"Remove slot {index + 1}? Its frame stays in the project.";
        if (!await MediaDialogs.ConfirmAsync(this, index == 0 ? "Remove start" : "Remove slot",
            message, "Remove")) return;
        strip.RemoveSlot(index);
        _project.SelectedSlot = strip.Slots.Count == 0 ? -1 : Math.Min(index, strip.Slots.Count - 1);
        await SaveStripAsync();
    }

    private async Task MoveSelectedAsync(int direction)
    {
        var strip = ActiveStrip;
        int index = _project.SelectedSlot, target = index + direction;
        if (index < 0 || target < 0 || target >= strip.Slots.Count) return;
        if ((index == 0 || target == 0) && !await MediaDialogs.ConfirmAsync(this,
            "Move start frame", "This changes which frame starts the strip. Continue?", "Move")) return;
        strip.SwapSlots(index, target);
        _project.SelectedSlot = target;
        await SaveStripAsync();
    }
}
