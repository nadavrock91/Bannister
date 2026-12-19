using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private View BuildQuotaBar()
    {
        var row = new HorizontalStackLayout { Spacing = 12 };
        View AddCounter(Label label, Func<int> value, Action<int> set, bool startCounter)
        {
            var group = new HorizontalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center };
            group.Children.Add(label);
            foreach (int step in new[] { -1, 1 })
            {
                var button = MediaDialogs.Button(step < 0 ? "−" : "+", ThemeKey.NeutralButtonBackground);
                button.FontSize = 12;
                button.WidthRequest = 30;
                button.HeightRequest = 32;
                button.Padding = new Thickness(0);
                button.Clicked += async (_, _) => await RunAsync(async () =>
                {
                    set(Math.Max(0, value() + step));
                    await SaveStripAsync();
                });
                group.Children.Add(button);
            }
            var max = MediaDialogs.Button("Max", ThemeKey.NeutralButtonBackground);
            max.FontSize = 12;
            max.WidthRequest = 42;
            max.HeightRequest = 32;
            max.Padding = new Thickness(0);
            max.Clicked += async (_, _) => await RunAsync(async () =>
            {
                var preset = _project.QuotaPresets.FirstOrDefault(item =>
                    item.Id == ActiveStrip.QuotaPresetId);
                if (preset == null) return;
                int quota = startCounter ? preset.GridsBeforeStart : preset.AttemptsPerFrame;
                if (value() >= quota) return;
                set(quota);
                await SaveStripAsync();
            });
            group.Children.Add(max);
            row.Children.Add(group);
            return group;
        }
        _quotaStartControls = AddCounter(_quotaStart, () => ActiveStrip.StartGridCount,
            count => ActiveStrip.StartGridCount = count, true);
        var framesGroup = new HorizontalStackLayout { Spacing = 3,
            VerticalOptions = LayoutOptions.Center };
        framesGroup.Children.Add(_quotaFrames);
        var addFrame = MediaDialogs.Button("+1 frame", ThemeKey.NeutralButtonBackground);
        addFrame.FontSize = 12;
        addFrame.HeightRequest = 32;
        addFrame.Padding = new Thickness(5, 0);
        addFrame.Clicked += async (_, _) => await RunAsync(async () =>
        {
            ActiveStrip.FrameQuotaExtra++;
            await SaveStripAsync();
        });
        framesGroup.Children.Add(addFrame);
        row.Children.Add(framesGroup);
        _quotaAttemptControls = AddCounter(_quotaAttempts, () => TargetAttempts(SelectedImportTargetPosition),
            count => SetTargetAttempts(SelectedImportTargetPosition, count), false);
        _quotaBar = new ScrollView { Orientation = ScrollOrientation.Horizontal,
            HeightRequest = _compact ? 38 : 42, Content = row };
        return _quotaBar;
    }

    private void RefreshQuotaBar()
    {
        var strip = ActiveStrip;
        var preset = _project.QuotaPresets.FirstOrDefault(item => item.Id == strip.QuotaPresetId);
        if (_quotaBar == null) return;
        _quotaBar.IsVisible = preset != null;
        if (preset == null) return;
        int target = SelectedImportTargetPosition;
        if (_quotaStartControls != null) _quotaStartControls.IsVisible = target == 0;
        if (_quotaAttemptControls != null) _quotaAttemptControls.IsVisible = target > 0;
        bool startChosen = strip.Slots.Count > 0 && strip.Slots[0] != null;
        int filled = strip.Slots.Skip(1).Count(id => id != null);
        int frameTarget = preset.TotalFrames + Math.Max(0, strip.FrameQuotaExtra);
        _quotaStart.Text = $"Start frame · Grids {strip.StartGridCount} / {preset.GridsBeforeStart}" +
            (startChosen ? " · done" : strip.StartGridCount >= preset.GridsBeforeStart ? " · choose now" : "");
        _quotaFrames.Text = $"Frames {filled} / {frameTarget}" +
            (filled > frameTarget ? " · over" : filled == frameTarget ? " · quota" : "");
        int currentAttempts = target > 0 ? TargetAttempts(target) : 0;
        _quotaAttempts.Text = $"{ImportTargetName(target)} · Attempts {currentAttempts} / {preset.AttemptsPerFrame}" +
            (currentAttempts >= preset.AttemptsPerFrame ? " · choose now" : "");
        _quotaStart.ThemeColor(Label.TextColorProperty,
            startChosen || strip.StartGridCount == preset.GridsBeforeStart ? ThemeKey.SuccessText :
            strip.StartGridCount > preset.GridsBeforeStart ? ThemeKey.WarningText : ThemeKey.CardText2);
        _quotaFrames.ThemeColor(Label.TextColorProperty,
            filled == frameTarget ? ThemeKey.SuccessText :
            filled > frameTarget ? ThemeKey.WarningText : ThemeKey.CardText2);
        _quotaAttempts.ThemeColor(Label.TextColorProperty,
            currentAttempts == preset.AttemptsPerFrame ? ThemeKey.SuccessText :
            currentAttempts > preset.AttemptsPerFrame ? ThemeKey.WarningText : ThemeKey.CardText2);
    }

    private async Task ShowQuotaPresetsAsync()
    {
        var picker = MediaDialogs.StylePicker(new Picker { Title = "Quota preset" });
        var name = MediaDialogs.StyleEntry(new Entry { Placeholder = "Preset name" });
        var grids = MediaDialogs.StyleEntry(new Entry { Placeholder = "Grids before start", Keyboard = Keyboard.Numeric });
        var frames = MediaDialogs.StyleEntry(new Entry { Placeholder = "Total frames in strip", Keyboard = Keyboard.Numeric });
        var attempts = MediaDialogs.StyleEntry(new Entry { Placeholder = "Grid attempts per frame", Keyboard = Keyboard.Numeric });
        var block = new Switch { IsToggled = ActiveStrip.BlockPlacingUntilQuota };
        var status = MediaDialogs.Label("", ThemeKey.CardText2, 12);
        string selectedId = ActiveStrip.QuotaPresetId;
        bool updating = false;
        void RefreshPicker()
        {
            updating = true;
            picker.ItemsSource = _project.QuotaPresets.Select(item => item.Name).ToList();
            picker.SelectedIndex = _project.QuotaPresets.FindIndex(item => item.Id == selectedId);
            updating = false;
        }
        void Fill(StoryQuotaPreset? preset)
        {
            name.Text = preset?.Name ?? "";
            grids.Text = (preset?.GridsBeforeStart ?? 20).ToString();
            frames.Text = (preset?.TotalFrames ?? 8).ToString();
            attempts.Text = (preset?.AttemptsPerFrame ?? 5).ToString();
        }
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (updating) return;
            var preset = picker.SelectedIndex >= 0 && picker.SelectedIndex < _project.QuotaPresets.Count
                ? _project.QuotaPresets[picker.SelectedIndex] : null;
            selectedId = preset?.Id ?? "";
            Fill(preset);
        };
        RefreshPicker();
        Fill(_project.QuotaPresets.FirstOrDefault(item => item.Id == selectedId));
        var body = new VerticalStackLayout { Spacing = 7,
            Children = { MediaDialogs.Label("Choose a preset or create one", ThemeKey.CardText1),
                picker, name, grids, frames, attempts,
                new HorizontalStackLayout { Spacing = 8, Children =
                { block, MediaDialogs.Label("Block placing until the grid quota is reached") } }, status } };
        block.Toggled += async (_, _) => await RunAsync(async () =>
        {
            ActiveStrip.BlockPlacingUntilQuota = block.IsToggled;
            _store.RememberQuotaChoice(_project, ActiveStrip);
            await SaveStripAsync();
            status.Text = block.IsToggled ? "Placing is locked until quota." : "Placing is unlocked.";
        });
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var create = MediaDialogs.Button("New", ThemeKey.NeutralButtonBackground);
        var save = MediaDialogs.Button("Save", ThemeKey.SuccessButtonBackground);
        var assign = MediaDialogs.Button("Assign to strip");
        var remove = MediaDialogs.Button("Delete", ThemeKey.ErrorButtonBackground);
        var clear = MediaDialogs.Button("No preset", ThemeKey.NeutralButtonBackground);
        var close = MediaDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        foreach (var button in new[] { create, save, assign, remove, clear, close }) footer.Children.Add(button);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        create.Clicked += (_, _) => { selectedId = ""; RefreshPicker(); Fill(null); status.Text = "Enter a new preset."; };
        save.Clicked += async (_, _) => await RunAsync(async () =>
        {
            string title = (name.Text ?? "").ReplaceLineEndings(" ").Trim();
            if (title.Length == 0 || !int.TryParse((grids.Text ?? "").ReplaceLineEndings(" "), out int gridCount) ||
                !int.TryParse((frames.Text ?? "").ReplaceLineEndings(" "), out int frameCount) ||
                !int.TryParse((attempts.Text ?? "").ReplaceLineEndings(" "), out int attemptCount) ||
                gridCount < 1 || frameCount < 1 || attemptCount < 1)
            { status.Text = "Enter a name and three positive numbers."; return; }
            var preset = _project.QuotaPresets.FirstOrDefault(item => item.Id == selectedId);
            if (preset == null) { preset = new StoryQuotaPreset(); _project.QuotaPresets.Add(preset); selectedId = preset.Id; }
            preset.Name = title;
            preset.GridsBeforeStart = gridCount;
            preset.TotalFrames = frameCount;
            preset.AttemptsPerFrame = attemptCount;
            _store.SaveQuotaPreset(_project, preset);
            await _store.SaveAsync(_project);
            RefreshPicker();
            RefreshQuotaBar();
            status.Text = "Preset saved.";
        });
        assign.Clicked += async (_, _) => await RunAsync(async () =>
        {
            if (_project.QuotaPresets.All(item => item.Id != selectedId))
            { status.Text = "Select or save a preset first."; return; }
            ActiveStrip.QuotaPresetId = selectedId;
            _store.RememberQuotaChoice(_project, ActiveStrip);
            await SaveStripAsync();
            status.Text = "Assigned to this strip.";
        });
        remove.Clicked += async (_, _) => await RunAsync(async () =>
        {
            var preset = _project.QuotaPresets.FirstOrDefault(item => item.Id == selectedId);
            if (preset == null) return;
            if (!await MediaDialogs.ConfirmAsync(this, "Delete quota preset",
                $"Delete {preset.Name}?", "Delete")) return;
            _project.QuotaPresets.Remove(preset);
            _store.DeleteQuotaPreset(_project, preset.Id);
            foreach (var strip in _project.Strips.Where(item => item.QuotaPresetId == preset.Id))
            {
                strip.QuotaPresetId = "";
                strip.HasQuotaChoice = true;
            }
            selectedId = "";
            await SaveStripAsync();
            RefreshPicker(); Fill(null);
            status.Text = "Preset deleted.";
        });
        clear.Clicked += async (_, _) => await RunAsync(async () =>
        {
            ActiveStrip.QuotaPresetId = "";
            _store.RememberQuotaChoice(_project, ActiveStrip);
            await SaveStripAsync();
            status.Text = "No preset assigned.";
        });
        close.Clicked += async (_, _) => { if (popup != null) await popup.CloseAsync(); done.TrySetResult(); };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Quota presets", ThemeKey.CardText1, 18), 550, 620);
        await done.Task;
    }
}
