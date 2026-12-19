using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private static int NextEmptyPosition(StoryStrip strip)
    {
        // Existing blank slots are replacements; quota tracks the next new slot.
        return Math.Max(1, strip.Slots.Count);
    }

    private int CurrentTargetPosition =>
        ActiveStrip.Slots.Count == 0 || ActiveStrip.Slots[0] == null
            ? 0 : NextEmptyPosition(ActiveStrip);

    private int DefaultImportTargetPosition
    {
        get
        {
            if (ActiveStrip.Slots.Count == 0 || ActiveStrip.Slots[0] == null) return 0;
            for (int position = 1; position < ActiveStrip.Slots.Count; position++)
                if (ActiveStrip.Slots[position] == null) return position;
            return CurrentTargetPosition;
        }
    }

    private int SelectedImportTargetPosition =>
        ActiveStrip.ImportTargetPosition is int position &&
        position >= 0 && position <= NextEmptyPosition(ActiveStrip)
            ? position : DefaultImportTargetPosition;

    private static string ImportTargetName(int position) =>
        position == 0 ? "Start frame" : $"Frame {position + 1}";

    private void RefreshImportTargetButton() =>
        _importTarget.Text = (_compact ? "To: " : "Importing to: ") +
            ImportTargetName(SelectedImportTargetPosition) + " ▾";

    private async Task ShowImportTargetAsync()
    {
        var strip = ActiveStrip;
        int next = NextEmptyPosition(strip);
        var body = new VerticalStackLayout { Spacing = 5 };
        var done = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void AddChoice(int position, string hint)
        {
            var button = MediaDialogs.Button($"{ImportTargetName(position)} · {hint}");
            button.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(position);
            };
            body.Children.Add(button);
        }
        AddChoice(0, strip.Slots.Count > 0 && strip.Slots[0] != null ? "placed" : "empty");
        for (int position = 1; position < strip.Slots.Count; position++)
            AddChoice(position, strip.Slots[position] == null ? "empty" : "placed");
        AddChoice(next, "next new frame");
        var back = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        back.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(this, body, back,
            MediaDialogs.Label("Import target", ThemeKey.CardText1, 18), 480, 620);
        int? selected = await done.Task;
        if (selected == null) return;
        strip.ImportTargetPosition = selected;
        SelectImportTargetFolder();
        await _store.SaveAsync(_project);
        RefreshImportTargetButton();
        RefreshQuotaBar();
        RefreshFrames();
    }

    private static string CandidateKey(string stripId, int position) =>
        $"{stripId}:{position}";

    private int CandidateActionPositionFor(StoryFrame frame) =>
        _project.ReviewTargetStripId == ActiveStrip.Id && _project.ReviewTargetPosition >= 0
            ? _project.ReviewTargetPosition
            : frame.TargetStripId == ActiveStrip.Id && frame.TargetPosition >= 0
                ? frame.TargetPosition : CurrentTargetPosition;

    private bool HasCandidateKey(StoryFrame frame, int position) =>
        frame.CandidateTargets.Contains(CandidateKey(ActiveStrip.Id, position));

    private bool IsCandidate(StoryFrame frame, int position)
    {
        if (HasCandidateKey(frame, position)) return true;
        string sourceId = frame.IsCandidateCopy ? frame.CandidateSourceFrameId : frame.Id;
        return _project.Frames.Any(copy => copy.IsCandidateCopy &&
            copy.CandidateSourceFrameId == sourceId && HasCandidateKey(copy, position));
    }

    private bool IsGlobalView => _project.ReviewCandidatesOnly &&
        _project.ReviewTargetStripId == ActiveStrip.Id &&
        _project.ReviewTargetPosition == StoryStripStore.GlobalCandidatePosition;

    private bool IsGlobalCandidate(StoryFrame frame) =>
        IsCandidate(frame, StoryStripStore.GlobalCandidatePosition);

    private int TargetAttempts(int position) => TargetAttempts(ActiveStrip, position);

    private int TargetAttempts(StoryStrip strip, int position) =>
        strip.FrameGridAttempts.TryGetValue(position, out int count) ? count :
            position < strip.Slots.Count ? strip.AttemptsAt(position) :
            position == NextEmptyPosition(strip) ? strip.CurrentFrameAttempts : 0;

    private void SetTargetAttempts(int position, int count) =>
        SetTargetAttempts(ActiveStrip, position, count);

    private void SetTargetAttempts(StoryStrip strip, int position, int count)
    {
        strip.FrameGridAttempts[position] = Math.Max(0, count);
        if (position > 0 && position < strip.Slots.Count)
            strip.SetAttempts(position, count);
        if (position == NextEmptyPosition(strip)) strip.CurrentFrameAttempts = Math.Max(0, count);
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

    private bool CanOfferPlace() => !PlacingBlocked() ||
        SelectedImportTargetPosition < ActiveStrip.Slots.Count ||
        ActiveStrip.Slots.Any(slot => slot == null);

    private async Task<string> ToggleCandidateAsync(StoryFrame frame)
    {
        int position = CandidateActionPositionFor(frame);
        bool marked = IsCandidate(frame, position);
        if (marked) await _store.RemoveCandidateAsync(_project, frame, ActiveStrip.Id, position);
        else await _store.AddCandidateAsync(_project, frame, ActiveStrip.Id, position);
        RefreshFrameFolders(preserveSelection: true);
        if (!_project.Frames.Contains(frame) || _project.ReviewCandidatesOnly &&
            !IsCandidate(frame, _project.ReviewTargetPosition)) RemoveVisibleTile(frame);
        else RefreshVisibleTile(frame);
        string name = position == 0 ? "Start frame" : $"Frame {position + 1}";
        string message = marked ? $"Removed from {name} candidates" :
            $"Added to {name} candidates";
        _candidateStatus.Text = message;
        _ = ClearCandidateStatusAsync(message);
        return message;
    }

    private async Task<string> ToggleGlobalCandidateAsync(StoryFrame frame)
    {
        bool marked = IsGlobalCandidate(frame);
        if (marked)
            await _store.RemoveCandidateAsync(_project, frame, ActiveStrip.Id,
                StoryStripStore.GlobalCandidatePosition);
        else
            await _store.AddCandidateAsync(_project, frame, ActiveStrip.Id,
                StoryStripStore.GlobalCandidatePosition);
        RefreshFrameFolders(preserveSelection: true);
        if (!_project.Frames.Contains(frame) || IsGlobalView && !IsGlobalCandidate(frame))
            RemoveVisibleTile(frame);
        else RefreshVisibleTile(frame);
        string message = marked ? "Removed from Global candidates" : "Added to Global candidates";
        _candidateStatus.Text = message;
        _ = ClearCandidateStatusAsync(message);
        return message;
    }

    private async Task<bool> BranchAsync(StoryFrame frame)
    {
        var original = ActiveStrip;
        int target = SelectedImportTargetPosition;
        const string branchMarker = " · branch ";
        string root = original.Name;
        int marker = root.LastIndexOf(branchMarker, StringComparison.OrdinalIgnoreCase);
        if (marker >= 0 && int.TryParse(root[(marker + branchMarker.Length)..], out _))
            root = root[..marker];
        string prefix = root + branchMarker;
        int lastNumber = _project.Strips.Select(strip => strip.Name)
            .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(name => int.TryParse(name[prefix.Length..], out int number) ? number : 0)
            .DefaultIfEmpty(0).Max();
        var branch = CopyStripContents(original, prefix + (lastNumber + 1));
        int attempts = target > 0 ? TargetAttempts(original, target) : 0;
        while (branch.Slots.Count < target) branch.InsertSlot(branch.Slots.Count, null);
        if (target == branch.Slots.Count) branch.InsertSlot(target, frame.Id);
        else branch.Slots[target] = frame.Id;
        if (target > 0)
        {
            branch.SetAttempts(target, attempts);
            branch.FrameGridAttempts[target] = attempts;
            if (target >= original.Slots.Count)
                branch.CurrentFrameAttempts = branch.FrameGridAttempts
                    .GetValueOrDefault(NextEmptyPosition(branch));
        }
        var start = branch.Slots.Count > 0 ? FrameAt(branch.Slots[0]) : null;
        branch.StartImageFile = start?.FullResolutionFile is { Length: > 0 } full
            ? full : start?.ImageFile ?? "";
        branch.ImportTargetPosition = null;
        _project.Strips.Add(branch);
        try { await _store.SaveAsync(_project); }
        catch { _project.Strips.Remove(branch); throw; }
        RefreshStripPicker();
        string message = $"Created {branch.Name}";
        _candidateStatus.Text = message;
        _ = ClearCandidateStatusAsync(message);
        string? choice = await MediaDialogs.ChooseAsync(this, "Branch created", message,
            "Open", "Stay here");
        if (choice != "Open") return false;
        _project.ActiveStripId = branch.Id;
        _project.SelectedSlot = target;
        SelectImportTargetFolder();
        await _store.SaveAsync(_project);
        RefreshAll();
        return true;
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
        if (CurrentTargetPosition == 0 && ActiveStrip.Slots.Count == 0 && PlacingBlocked())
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
        int selectedTarget = SelectedImportTargetPosition;
        bool followedCurrentFolder = _project.ReviewTargetStripId == ActiveStrip.Id &&
            _project.ReviewTargetPosition == selectedTarget;
        if (ActiveStrip.Slots.Count == 0) ActiveStrip.InsertSlot(0, frame.Id);
        else ActiveStrip.Slots[0] = frame.Id;
        if (selectedTarget == 0) ActiveStrip.ImportTargetPosition = null;
        if (followedCurrentFolder) SelectImportTargetFolder();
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

    private async Task<int?> PlaceAsync(StoryFrame frame, int? forcedSlot = null,
        bool replaceOnly = false)
    {
        var strip = ActiveStrip;
        int suggested = SelectedImportTargetPosition;
        if (replaceOnly && suggested >= strip.Slots.Count)
            suggested = frame.TargetPosition >= 0 && frame.TargetPosition < strip.Slots.Count
                ? frame.TargetPosition : _project.SelectedSlot >= 0 &&
                _project.SelectedSlot < strip.Slots.Count ? _project.SelectedSlot :
                Math.Max(0, strip.Slots.Count - 1);
        else if (!replaceOnly && suggested >= strip.Slots.Count && PlacingBlocked())
        {
            int blank = strip.Slots.FindIndex(slot => slot == null);
            if (blank >= 0) suggested = blank;
        }
        int? slot = forcedSlot ?? await PickSlotAsync(strip, suggested, replaceOnly);
        if (slot == null) return null;
        if (replaceOnly && slot.Value >= strip.Slots.Count) return null;
        bool insertBefore = false;
        if (!replaceOnly && slot.Value < strip.Slots.Count && strip.Slots[slot.Value] != null)
        {
            string? choice = await MediaDialogs.ChooseAsync(this, $"Slot {slot.Value + 1} is occupied",
                "Replace its frame or insert before it?", "Replace", "Insert before");
            if (choice == null) return null;
            insertBefore = choice == "Insert before";
        }
        bool createsSlot = insertBefore || slot.Value >= strip.Slots.Count;
        if (createsSlot && PlacingBlocked())
        {
            await MediaDialogs.NoticeAsync(this, "Frame locked",
                "Reach the next-frame grid quota before adding a new slot. Use Replace for an existing slot.");
            return null;
        }
        int previousTarget = CurrentTargetPosition;
        int selectedTarget = SelectedImportTargetPosition;
        int previousAttempts = previousTarget > 0 ? TargetAttempts(previousTarget) : 0;
        bool followedCurrentFolder = _project.ReviewTargetStripId == strip.Id &&
            _project.ReviewTargetPosition == selectedTarget;
        if (createsSlot)
        {
            if (previousTarget > 0) strip.FrameGridAttempts.Remove(previousTarget);
            if (insertBefore)
            {
                foreach (int position in strip.FrameGridAttempts.Keys
                    .Where(position => position >= slot.Value).OrderByDescending(position => position).ToList())
                {
                    strip.FrameGridAttempts[position + 1] = strip.FrameGridAttempts[position];
                    strip.FrameGridAttempts.Remove(position);
                }
            }
            while (strip.Slots.Count < slot.Value) strip.InsertSlot(strip.Slots.Count, null);
            strip.InsertSlot(slot.Value, frame.Id);
            if (slot.Value > 0) strip.SetAttempts(slot.Value, previousAttempts);
            strip.CurrentFrameAttempts = strip.FrameGridAttempts.GetValueOrDefault(CurrentTargetPosition);
        }
        else strip.Slots[slot.Value] = frame.Id; // Keep this slot's attempt history.
        if (selectedTarget == slot.Value) strip.ImportTargetPosition = null;
        if (followedCurrentFolder) SelectImportTargetFolder();
        _project.SelectedSlot = slot.Value;
        await SaveStripAsync();
        return slot.Value;
    }

    private async Task<int?> PickSlotAsync(StoryStrip strip, int suggested, bool existingOnly = false)
    {
        if (existingOnly && strip.Slots.Count == 0)
        {
            await MediaDialogs.NoticeAsync(this, "No slot to replace", "Add a frame first.");
            return null;
        }
        int count = existingOnly ? strip.Slots.Count : Math.Max(strip.Slots.Count, suggested) + 1;
        var picker = MediaDialogs.StylePicker(new Picker { Title = "Strip slot",
            ItemsSource = Enumerable.Range(1, count).Select(number =>
                $"Slot {number}: {(number <= strip.Slots.Count && strip.Slots[number - 1] != null ? "occupied" : "empty")}").ToList(),
            SelectedIndex = Math.Clamp(suggested, 0, count - 1) });
        var done = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var place = MediaDialogs.Button(existingOnly ? "Replace" : "Place",
            ThemeKey.SuccessButtonBackground);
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
            MediaDialogs.Label($"{(existingOnly ? "Replace in" : "Place in")} {strip.Name}",
                ThemeKey.CardText1, 18), 580, 360);
        return await done.Task;
    }

    private async Task RemoveSelectedAsync()
    {
        var strip = ActiveStrip;
        int index = _project.SelectedSlot;
        if (index < 0 || index >= strip.Slots.Count) return;
        string message = strip.Slots[index] == null
            ? $"Remove blank slot {index + 1}?"
            : $"Clear slot {index + 1}? Its frame and attempt history stay in the project.";
        if (!await MediaDialogs.ConfirmAsync(this, index == 0 ? "Remove start" : "Remove slot",
            message, "Remove")) return;
        if (strip.Slots[index] == null) strip.RemoveSlot(index);
        else strip.Slots[index] = null;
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
