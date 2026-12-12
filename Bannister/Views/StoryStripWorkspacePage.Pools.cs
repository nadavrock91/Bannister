using System.Collections.ObjectModel;
using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    private static int NextEmptyPosition(StoryStrip strip)
    {
        for (int index = 1; index < strip.Slots.Count; index++)
            if (strip.Slots[index] == null) return index;
        return Math.Max(1, strip.Slots.Count);
    }

    private async Task<string?> ChooseAsync(string title, string message, params string[] choices)
    {
        var done = new TaskCompletionSource<string?>();
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        ViewportPopupHandle? popup = null;
        foreach (string choice in choices.Append("Cancel"))
        {
            var button = StoryStripDialogs.Button(choice,
                choice == "Cancel" ? ThemeKey.NeutralButtonBackground : ThemeKey.SecondaryButtonBackground);
            button.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(choice == "Cancel" ? null : choice); };
            footer.Children.Add(button);
        }
        popup = ViewportPopup.Show(this, StoryStripDialogs.Label(message), footer,
            StoryStripDialogs.Label(title, ThemeKey.CardText1, 18), 650, 450);
        return await done.Task;
    }

    private async Task ChooseStartFrameAsync()
    {
        string? choice = await ChooseAsync("Choose start frame",
            "Choose a full-resolution image, or reuse a frame already in this project.",
            "Pick image file", "Pick existing frame");
        StoryFrame? frame = null;
        if (choice == "Pick image file")
        {
            var files = await _files.PickImagesAsync();
            if (files.Count == 0) return;
            frame = await _store.AddStartFrameAsync(_project, ActiveStrip, files[0]);
        }
        else if (choice == "Pick existing frame")
            frame = await PickFrameAsync("Choose start frame", _project.Frames, false);
        if (frame == null) return;
        if (ActiveStrip.Slots.Count == 0) ActiveStrip.Slots.Add(frame.Id);
        else ActiveStrip.Slots[0] = frame.Id;
        _project.SelectedSlot = 0;
        await SaveStripAsync(); RefreshReview();
    }

    private async Task OpenStartSlotMenuAsync()
    {
        var frame = ActiveStrip.Slots.Count > 0 ? FrameAt(ActiveStrip.Slots[0]) : null;
        string? action = frame == null
            ? await ChooseAsync("Start frame", "Choose an image for slot 1.", "Change start frame")
            : await ChooseAsync("Start frame", "Slot 1 is the full-resolution start frame.",
                "Change start frame", "View full size");
        if (action == "Change start frame") await ChooseStartFrameAsync();
        else if (action == "View full size" && frame != null)
            await ViewStartFrameAsync(frame);
    }

    private async Task ViewStartFrameAsync(StoryFrame frame)
    {
        string source = !string.IsNullOrWhiteSpace(ActiveStrip.StartImageFile)
            ? ActiveStrip.StartImageFile : !string.IsNullOrWhiteSpace(frame.FullResolutionFile)
                ? frame.FullResolutionFile : frame.ImageFile;
        string path = _store.ImagePath(_project, source);
        if (!File.Exists(path))
        {
            await StoryStripDialogs.NoticeAsync(this, "Start frame", "The start image file is missing.");
            return;
        }
        var image = new Image { Source = ImageSource.FromFile(path), Aspect = Aspect.AspectFit,
            HeightRequest = DeviceInfo.Idiom == DeviceIdiom.Phone ? 560 : 720 };
        var done = new TaskCompletionSource();
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(this, image, close,
            StoryStripDialogs.Label("Start frame · full-resolution image", ThemeKey.CardText1, 18),
            1000, 850);
        await done.Task;
    }

    private async Task<StoryRound?> ChooseImportPoolAsync()
    {
        int next = NextEmptyPosition(ActiveStrip) + 1;
        string? value = await StoryStripDialogs.TextAsync(this,
            "Import into position pool", next.ToString());
        if (value == null) return null;
        if (!int.TryParse(value, out int number) || number < 2 || number > 999)
        {
            await StoryStripDialogs.NoticeAsync(this, "Frame position", "Enter a frame number from 2 to 999.");
            return null;
        }
        return await EnsurePoolAsync(ActiveStrip.Id, number - 1, true);
    }

    private async Task AssignActiveRoundAsync()
    {
        string? value = await StoryStripDialogs.TextAsync(this, "Assign round to frame position",
            (ActiveRound.TargetPosition >= 1 ? ActiveRound.TargetPosition + 1 : NextEmptyPosition(ActiveStrip) + 1).ToString());
        if (value == null) return;
        if (!int.TryParse(value, out int number) || number < 2 || number > 999)
        {
            await StoryStripDialogs.NoticeAsync(this, "Frame position", "Enter a frame number from 2 to 999.");
            return;
        }
        if (_project.Rounds.Any(r => r.Id != ActiveRound.Id && r.TargetStripId == ActiveStrip.Id && r.TargetPosition == number - 1))
        {
            await StoryStripDialogs.NoticeAsync(this, "Position already has a pool",
                "Select that pool from the Round menu, or choose another position.");
            return;
        }
        ActiveRound.TargetStripId = ActiveStrip.Id;
        ActiveRound.TargetPosition = number - 1;
        await SaveRefreshAsync();
    }

    private async Task<StoryRound> EnsurePoolAsync(string stripId, int position, bool activate)
    {
        var round = _project.Rounds.FirstOrDefault(r => r.TargetStripId == stripId && r.TargetPosition == position);
        if (round == null && ActiveRound.TargetPosition < 0)
        {
            round = ActiveRound;
            round.TargetStripId = stripId;
            round.TargetPosition = position;
            if (round.Name.StartsWith("Round ", StringComparison.Ordinal))
                round.Name = $"Frame {position + 1} options";
        }
        if (round == null)
        {
            round = new StoryRound { Name = $"Frame {position + 1} options",
                TargetStripId = stripId, TargetPosition = position };
            _project.Rounds.Add(round);
        }
        if (activate)
        {
            _project.ActiveRoundId = round.Id;
            _project.ReviewPage = 1;
            _project.ReviewFilter = "Unreviewed";
        }
        await SaveRefreshAsync();
        return round;
    }

    private async Task<int?> ChoosePositionAsync(StoryStrip strip, int proposed)
    {
        int upper = Math.Max(strip.Slots.Count, proposed) + 1;
        var positions = Enumerable.Range(1, upper)
            .Select(n => $"Frame {n}: {(n <= strip.Slots.Count && strip.Slots[n - 1] != null ? "occupied" : "empty")}")
            .ToList();
        var picker = StoryStripDialogs.StylePicker(new Picker { Title = "Strip position",
            ItemsSource = positions, SelectedIndex = Math.Clamp(proposed, 0, upper - 1) });
        var body = new VerticalStackLayout { Spacing = 8,
            Children = { StoryStripDialogs.Label($"Place into {strip.Name}", ThemeKey.CardText1), picker } };
        var done = new TaskCompletionSource<int?>();
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = StoryStripDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var place = StoryStripDialogs.Button("Place", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(place);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(null); };
        place.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(picker.SelectedIndex); };
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label("Place frame", ThemeKey.CardText1, 18), 650, 430);
        return await done.Task;
    }

    private Task<string?> ChooseOccupiedSlotActionAsync(int number) =>
        ChooseAsync($"Frame {number} is occupied", "Replace its frame or insert before it?", "Replace", "Insert");

    private async Task<StoryFrame?> PickFrameAsync(string title, IEnumerable<StoryFrame> source, bool onlySelected)
    {
        var all = source.ToList();
        if (onlySelected) all = all.Where(f => f.Review is "Candidate" or "Winner").ToList();
        if (all.Count == 0)
        {
            await StoryStripDialogs.NoticeAsync(this, title, "No frames are available yet.");
            return null;
        }
        var rounds = _project.Rounds.Where(r => all.Any(f => f.RoundId == r.Id)).ToList();
        var picker = StoryStripDialogs.StylePicker(new Picker { Title = "Filter round",
            ItemsSource = new[] { "All rounds" }.Concat(rounds.Select(r => r.Name)).ToList(), SelectedIndex = 0 });
        var items = new ObservableCollection<StoryTile>();
        int page = 1;
        int size = _project.ReviewPageSize is 12 or 24 or 48 or 96 ? _project.ReviewPageSize : 24;
        var sizePicker = StoryStripDialogs.StylePicker(new Picker { Title = "Page size", WidthRequest = 95,
            ItemsSource = new[] { "12", "24", "48", "96" }, SelectedItem = size.ToString() });
        var label = StoryStripDialogs.Label("", ThemeKey.CardText2, 12);
        var goEntry = StoryStripDialogs.StyleEntry(new Entry { Placeholder = "Page", Keyboard = Keyboard.Numeric, WidthRequest = 65 });
        var selected = new TaskCompletionSource<StoryFrame?>();
        var list = new CollectionView { ItemsSource = items, HeightRequest = 450,
            ItemsLayout = new GridItemsLayout(DeviceInfo.Idiom == DeviceIdiom.Phone ? 2 : 4,
                ItemsLayoutOrientation.Vertical),
            ItemTemplate = new DataTemplate(() =>
            {
                var stack = new VerticalStackLayout { Spacing = 2 };
                var image = new Image { Aspect = Aspect.AspectFit,
                    HeightRequest = DeviceInfo.Idiom == DeviceIdiom.Phone ? 200 : 235 };
                image.SetBinding(Image.SourceProperty, nameof(StoryTile.Path));
                stack.Children.Add(image);
                var select = StoryStripDialogs.Button(onlySelected ? "Place" : "Use frame");
                select.Clicked += (_, _) =>
                {
                    if ((select.BindingContext as StoryTile) is { } tile) selected.TrySetResult(tile.Frame);
                };
                stack.Children.Add(select);
                return stack;
            }) };
        void Refresh()
        {
            string? id = picker.SelectedIndex > 0 ? rounds[picker.SelectedIndex - 1].Id : null;
            var frames = OrderedFrames(all.Where(f => id == null || f.RoundId == id)).ToList();
            int pages = Math.Max(1, (frames.Count + size - 1) / size);
            page = Math.Clamp(page, 1, pages);
            label.Text = $"Page {page} of {pages} · {frames.Count} frames";
            items.Clear();
            foreach (var frame in frames.Skip((page - 1) * size).Take(size))
                items.Add(new StoryTile(frame, _store.ImagePath(_project, frame.ThumbnailFile)));
        }
        var pager = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var prev = StoryStripDialogs.Button("← Prev");
        prev.Clicked += (_, _) => { page = Math.Max(1, page - 1); Refresh(); };
        var next = StoryStripDialogs.Button("Next →");
        next.Clicked += (_, _) => { page++; Refresh(); };
        var go = StoryStripDialogs.Button("Go");
        go.Clicked += (_, _) => { if (int.TryParse((goEntry.Text ?? "").ReplaceLineEndings("\n"), out int value)) { page = Math.Max(1, value); Refresh(); } };
        picker.SelectedIndexChanged += (_, _) => { page = 1; Refresh(); };
        sizePicker.SelectedIndexChanged += async (_, _) =>
        {
            if (!int.TryParse(sizePicker.SelectedItem as string, out size)) return;
            _project.ReviewPageSize = size; page = 1; Refresh(); await _store.SaveAsync(_project);
        };
        foreach (var view in new View[] { prev, label, next, sizePicker, goEntry, go }) pager.Children.Add(view);
        var body = new VerticalStackLayout { Spacing = 5, Children = { picker, pager, list } };
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => selected.TrySetResult(null);
        Refresh();
        popup = ViewportPopup.Show(this, body, close,
            StoryStripDialogs.Label(title, ThemeKey.CardText1, 18), 900, 800);
        var result = await selected.Task;
        popup.Close();
        return result;
    }

    private async Task CompareStripsAsync()
    {
        if (_project.Strips.Count < 2)
        {
            await StoryStripDialogs.NoticeAsync(this, "Compare strips", "Create another strip to compare it with this one.");
            return;
        }
        var others = _project.Strips.Where(s => s.Id != ActiveStrip.Id).ToList();
        var second = StoryStripDialogs.StylePicker(new Picker { Title = "Second strip",
            ItemsSource = others.Select(s => s.Name).ToList(), SelectedIndex = 0 });
        var third = StoryStripDialogs.StylePicker(new Picker { Title = "Third strip (optional)",
            ItemsSource = new[] { "None" }.Concat(others.Select(s => s.Name)).ToList(), SelectedIndex = 0 });
        var rows = new VerticalStackLayout { Spacing = 8 };
        void Refresh()
        {
            rows.Children.Clear();
            var chosen = new List<StoryStrip> { ActiveStrip };
            if (second.SelectedIndex >= 0) chosen.Add(others[second.SelectedIndex]);
            if (third.SelectedIndex > 0 && others[third.SelectedIndex - 1].Id != chosen.Last().Id)
                chosen.Add(others[third.SelectedIndex - 1]);
            int max = chosen.Max(s => s.Slots.Count);
            foreach (var strip in chosen)
            {
                var line = new HorizontalStackLayout { Spacing = 6 };
                for (int i = 0; i < max; i++)
                {
                    var frame = i < strip.Slots.Count ? FrameAt(strip.Slots[i]) : null;
                    var cell = new VerticalStackLayout { WidthRequest = 115,
                        Children = { StoryStripDialogs.Label($"{i + 1}", ThemeKey.CardText2, 11) } };
                    if (frame != null) cell.Children.Add(new Image { Aspect = Aspect.AspectFit,
                        HeightRequest = 145, Source = ImageSource.FromFile(_store.ImagePath(_project, frame.ThumbnailFile)) });
                    line.Children.Add(cell);
                }
                rows.Children.Add(StoryStripDialogs.Label(strip.Name, ThemeKey.CardText1, 15));
                rows.Children.Add(line);
            }
        }
        second.SelectedIndexChanged += (_, _) => Refresh();
        third.SelectedIndexChanged += (_, _) => Refresh();
        Refresh();
        var body = new VerticalStackLayout { Spacing = 8, Children = { second, third,
            new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = rows } } };
        var done = new TaskCompletionSource();
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(this, body, close,
            StoryStripDialogs.Label("Compare strips", ThemeKey.CardText1, 18), 1100, 800);
        await done.Task;
    }

    private async Task GenerateNextFromAsync(StoryFrame frame)
    {
        var sourceRound = _project.Rounds.FirstOrDefault(r => r.Id == frame.RoundId);
        int position = sourceRound?.TargetStripId == ActiveStrip.Id && sourceRound.TargetPosition >= 0
            ? sourceRound.TargetPosition : NextEmptyPosition(ActiveStrip);
        string? choice = await ChooseAsync("Generate next from this frame",
            "Continue in the active strip, or duplicate it to keep this version?", "Active strip", "Duplicate strip");
        if (choice == null) return;
        StoryStrip? duplicate = null;
        if (choice == "Duplicate strip")
        {
            var original = ActiveStrip;
            duplicate = new StoryStrip { Name = original.Name + " alternative", Notes = original.Notes,
                DerivedFromStripId = original.Id, Slots = [.. original.Slots], StartImageFile = original.StartImageFile };
            _project.Strips.Add(duplicate); _project.ActiveStripId = duplicate.Id;
            RefreshPickers(); RefreshStrip();
        }
        if (!await PlaceAsync(frame, position))
        {
            if (duplicate != null) { _project.Strips.Remove(duplicate); _project.ActiveStripId = duplicate.DerivedFromStripId; RefreshPickers(); RefreshStrip(); }
            return;
        }
        await EnsurePoolAsync(ActiveStrip.Id, _project.SelectedSlot + 1, true);
        await ExportContextAsync(false);
    }
}
