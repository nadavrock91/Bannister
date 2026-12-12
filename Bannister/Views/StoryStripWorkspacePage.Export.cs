using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    private StoryFrame? FrameAt(string? id) => id == null ? null : _project.Frames.FirstOrDefault(f => f.Id == id);

    private async Task ExportContextAsync(bool alternative)
    {
        var strip = ActiveStrip;
        int position = _project.SelectedSlot;
        if (alternative && (position < 0 || position >= strip.Slots.Count))
        {
            await StoryStripDialogs.NoticeAsync(this, "Choose a slot",
                "Select the strip position to replace, then export alternatives.");
            return;
        }
        int count = alternative ? strip.Slots.Count :
            position >= 0 ? Math.Min(position + 1, strip.Slots.Count) : strip.Slots.Count;
        if (count == 0) throw new InvalidOperationException("Place at least one frame in the active strip.");
        var frames = strip.Slots.Take(count).Select(FrameAt).ToList();
        var preset = _project.Presets.FirstOrDefault(p => p.Id == _project.LastPresetId) ?? _project.Presets[0];
        string template = alternative ? _project.AlternativePrompt : _project.NextPrompt;
        var body = new VerticalStackLayout { Spacing = 6 };
        body.Children.Add(StoryStripDialogs.Label(alternative
            ? $"Alternatives for {strip.Name}, position {position + 1}"
            : $"Next events after {strip.Name}, frames 1–{count}", ThemeKey.CardText1, 15));
        body.Children.Add(StoryStripDialogs.Label("Grid preset", ThemeKey.CardText2, 12));
        var presets = new Picker { ItemsSource = _project.Presets.Select(p => p.Name).ToList(),
            SelectedIndex = _project.Presets.FindIndex(p => p.Id == preset.Id) };
        presets.ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(presets);
        body.Children.Add(StoryStripDialogs.Label("Editable prompt template", ThemeKey.CardText2, 12));
        var editor = new Editor { Text = template, AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 170 };
        editor.ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        body.Children.Add(editor);
        var copy = StoryStripDialogs.Button("Copy prompt");
        body.Children.Add(copy);
        string Prompt()
        {
            var selected = presets.SelectedIndex >= 0 ? _project.Presets[presets.SelectedIndex] : preset;
            return $"Story: {_project.Name}\nStrip: {strip.Name}\n" +
                (alternative ? $"Missing position: {position + 1}. Use the preceding and following numbered frames as context.\n"
                    : $"Continue after frame {count}.\n") +
                $"Generate a {selected.Rows} row × {selected.Columns} column grid; outer margin {selected.Margin}px, gutter {selected.Gutter}px; " +
                (selected.RowsAreStrips ? "each row is a complete alternative strip.\n" : "each cell is an independent frame.\n") +
                (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
        }
        copy.Clicked += async (_, _) =>
        {
            if (alternative) _project.AlternativePrompt = (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
            else _project.NextPrompt = (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
            await _store.SaveAsync(_project);
            await ClipboardFeedback.CopyAsync(this, Prompt(), "Story prompt copied.");
        };
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var cancel = StoryStripDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var save = StoryStripDialogs.Button("Save package + new round", ThemeKey.SuccessButtonBackground);
        var share = StoryStripDialogs.Button("Share package + new round");
        footer.Children.Add(cancel); footer.Children.Add(save); footer.Children.Add(share);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        async Task Export(bool sharing)
        {
            try
            {
                var selected = presets.SelectedIndex >= 0 ? _project.Presets[presets.SelectedIndex] : preset;
                _project.LastPresetId = selected.Id;
                if (alternative) _project.AlternativePrompt = (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
                else _project.NextPrompt = (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
                string image = await _store.BuildNumberedImageAsync(_project, frames, 520, false,
                    alternative ? position : -1);
                string package = await _store.PackageAsync(alternative ? "alternatives" : "next_events",
                    [(image, "context.png")], Prompt());
                if (sharing) await _files.ShareFileAsync(package, "Story context");
                else if (await _files.SaveFileAsync(package, Path.GetFileName(package)) == null) return;
                await NewRoundAsync(strip.Id, alternative ? position : count);
                popup?.Close(); done.TrySetResult();
            }
            catch (Exception ex) { await StoryStripDialogs.NoticeAsync(this, "Export failed", ex.Message); }
        }
        save.Clicked += async (_, _) => await Export(false);
        share.Clicked += async (_, _) => await Export(true);
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label(alternative ? "Export alternatives context" : "Export next-events context", ThemeKey.CardText1, 18), 780, 750);
        await done.Task;
    }

    private async Task ExportFinalAsync(bool namedReferences)
    {
        var strip = ActiveStrip;
        var frames = strip.Slots.Select(FrameAt).ToList();
        if (frames.Count == 0 || frames.Any(frame => frame == null))
            throw new InvalidOperationException("Fill every slot in the active strip before final export.");
        var body = new VerticalStackLayout { Spacing = 6 };
        body.Children.Add(StoryStripDialogs.Label($"{strip.Name} · {frames.Count} frames", ThemeKey.CardText1, 15));
        var singleRow = new Switch { IsToggled = false };
        var row = new HorizontalStackLayout { Spacing = 8,
            Children = { singleRow, StoryStripDialogs.Label("Single row (off = wrapped rows)") } };
        if (!namedReferences) body.Children.Add(row);
        var width = new Entry { Text = "520", Keyboard = Keyboard.Numeric, Placeholder = "Panel width" };
        width.ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        if (!namedReferences)
        {
            body.Children.Add(StoryStripDialogs.Label("Panel width (160–1200 px)", ThemeKey.CardText2, 12));
            body.Children.Add(width);
        }
        var pattern = new Entry { Text = _project.ReferencePattern, Placeholder = "Beat{00}" };
        pattern.ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        if (namedReferences)
        {
            body.Children.Add(StoryStripDialogs.Label("Middle-frame naming pattern ({00} = two-digit number)", ThemeKey.CardText2, 12));
            body.Children.Add(pattern);
        }
        body.Children.Add(StoryStripDialogs.Label("Editable video-generation prompt", ThemeKey.CardText2, 12));
        var editor = new Editor { Text = _project.FinalPrompt, MinimumHeightRequest = 150,
            AutoSize = EditorAutoSizeOption.TextChanges };
        editor.ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        body.Children.Add(editor);
        var copyPrompt = StoryStripDialogs.Button("Copy prompt"); body.Children.Add(copyPrompt);
        string NameAt(int index)
        {
            if (index == 0) return "Start.png";
            if (index == frames.Count - 1) return "Ending.png";
            string template = (pattern.Text ?? "Beat{00}").ReplaceLineEndings("\n");
            return (template.Contains("{00}", StringComparison.Ordinal)
                ? template.Replace("{00}", index.ToString("D2"))
                : template + index.ToString("D2")) + ".png";
        }
        string Prompt()
        {
            string names = namedReferences ? string.Join(", ", Enumerable.Range(0, frames.Count).Select(NameAt)) :
                "storyboard.png (numbered panels), starting_frame" + Path.GetExtension(
                    frames[0]!.FullResolutionFile.Length > 0 ? frames[0]!.FullResolutionFile : frames[0]!.ImageFile);
            return $"Story: {_project.Name}\nStrip: {strip.Name}\nFrames in order: {names}\n" +
                (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
        }
        copyPrompt.Clicked += async (_, _) =>
        {
            _project.FinalPrompt = (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
            _project.ReferencePattern = (pattern.Text ?? "").ReplaceLineEndings("\n").Trim();
            await _store.SaveAsync(_project);
            await ClipboardFeedback.CopyAsync(this, Prompt(), "Final story prompt copied.");
        };
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var cancel = StoryStripDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var save = StoryStripDialogs.Button("Save package", ThemeKey.SuccessButtonBackground);
        var share = StoryStripDialogs.Button("Share package");
        footer.Children.Add(cancel); footer.Children.Add(save); footer.Children.Add(share);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        async Task Export(bool sharing)
        {
            try
            {
                _project.FinalPrompt = (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
                _project.ReferencePattern = (pattern.Text ?? "").ReplaceLineEndings("\n").Trim();
                await _store.SaveAsync(_project);
                var files = new List<(string Source, string Name)>();
                if (namedReferences)
                {
                    for (int i = 0; i < frames.Count; i++)
                    {
                        string relative = i == 0 && frames[i]!.FullResolutionFile.Length > 0
                            ? frames[i]!.FullResolutionFile : frames[i]!.ImageFile;
                        files.Add((_store.ImagePath(_project, relative), NameAt(i)));
                    }
                }
                else
                {
                    int panelWidth = int.TryParse((width.Text ?? "").ReplaceLineEndings("\n"), out int parsed) ? parsed : 520;
                    string image = await _store.BuildNumberedImageAsync(_project, frames, panelWidth, singleRow.IsToggled);
                    files.Add((image, "storyboard.png"));
                    string start = frames[0]!.FullResolutionFile.Length > 0 ? frames[0]!.FullResolutionFile : frames[0]!.ImageFile;
                    files.Add((_store.ImagePath(_project, start), "starting_frame" + Path.GetExtension(start)));
                }
                string package = await _store.PackageAsync(namedReferences ? "named_references" : "storyboard", files, Prompt());
                if (sharing) await _files.ShareFileAsync(package, "Final story");
                else if (await _files.SaveFileAsync(package, Path.GetFileName(package)) == null) return;
                popup?.Close(); done.TrySetResult();
            }
            catch (Exception ex) { await StoryStripDialogs.NoticeAsync(this, "Export failed", ex.Message); }
        }
        save.Clicked += async (_, _) => await Export(false);
        share.Clicked += async (_, _) => await Export(true);
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label(namedReferences ? "Final named references" : "Final storyboard composite", ThemeKey.CardText1, 18), 780, 750);
        await done.Task;
    }

    private async Task ExtractAsync()
    {
        var selected = SelectedFrame;
        if (selected == null && _project.SelectedSlot is >= 0 && _project.SelectedSlot < ActiveStrip.Slots.Count)
            selected = FrameAt(ActiveStrip.Slots[_project.SelectedSlot]);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(StoryStripDialogs.Label(selected == null
            ? "Select a thumbnail or strip slot for single-frame extraction."
            : "Extract the selected full crop, or all strip frames as separate files."));
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var frameSave = StoryStripDialogs.Button("Save frame");
        var frameShare = StoryStripDialogs.Button("Share frame");
        var stripSave = StoryStripDialogs.Button("Save strip files");
        var stripShare = StoryStripDialogs.Button("Share strip files");
        foreach (var button in new[] { close, frameSave, frameShare, stripSave, stripShare }) footer.Children.Add(button);
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        async Task Frame(bool sharing)
        {
            if (selected == null) return;
            string path = _store.ImagePath(_project, selected.ImageFile);
            if (sharing) await _files.ShareFileAsync(path, "Story frame");
            else await _files.SaveFileAsync(path, $"frame_{selected.Id}.png");
        }
        async Task Strip(bool sharing)
        {
            var frames = ActiveStrip.Slots.Select(FrameAt).Where(f => f != null).ToList();
            if (frames.Count == 0) return;
            var files = frames.Select((f, i) => (_store.ImagePath(_project, f!.ImageFile), $"frame_{i + 1:D2}.png")).ToList();
            string package = await _store.PackageAsync("strip_frames", files, $"{_project.Name}\n{ActiveStrip.Name}");
            if (sharing) await _files.ShareFileAsync(package, "Strip frames");
            else await _files.SaveFileAsync(package, Path.GetFileName(package));
        }
        frameSave.Clicked += async (_, _) => await RunAsync(() => Frame(false));
        frameShare.Clicked += async (_, _) => await RunAsync(() => Frame(true));
        stripSave.Clicked += async (_, _) => await RunAsync(() => Strip(false));
        stripShare.Clicked += async (_, _) => await RunAsync(() => Strip(true));
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label("Extract frames", ThemeKey.CardText1, 18), 750, 430);
        await done.Task;
    }
}
