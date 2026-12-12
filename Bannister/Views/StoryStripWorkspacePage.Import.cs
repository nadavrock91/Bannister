using Bannister.Services;
using SkiaSharp;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    private async Task ImportAsync()
    {
        var files = await _files.PickImagesAsync();
        if (files.Count == 0) return;
        await using var firstStream = await files[0].OpenReadAsync();
        using var memory = new MemoryStream();
        await firstStream.CopyToAsync(memory);
        using var original = SKBitmap.Decode(memory.ToArray()) ??
            throw new InvalidOperationException("The first selected file is not an image.");
        int displayWidth = Math.Min(850, original.Width);
        int displayHeight = Math.Max(1, (int)Math.Round((double)original.Height * displayWidth / original.Width));
        using var previewBase = original.Resize(new SKImageInfo(displayWidth, displayHeight), SKFilterQuality.Medium)
            ?? original.Copy();

        var preset = _project.Presets.FirstOrDefault(p => p.Id == _project.LastPresetId) ?? _project.Presets[0];
        var last = _project.LastGridConfiguration ?? preset;
        var body = new VerticalStackLayout { Spacing = 7 };
        body.Children.Add(StoryStripDialogs.Label($"{files.Count} grid image(s) · previewing {files[0].FileName}", ThemeKey.CardText2));
        var presets = new Picker { Title = "Grid preset", ItemsSource = _project.Presets.Select(p => p.Name).ToList(),
            SelectedIndex = _project.Presets.FindIndex(p => p.Id == preset.Id) };
        presets.ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(presets);
        Entry Number(string label, int value)
        {
            body.Children.Add(StoryStripDialogs.Label(label, ThemeKey.CardText2, 12));
            var entry = new Entry { Text = value.ToString(), Keyboard = Keyboard.Numeric };
            entry.ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
            body.Children.Add(entry); return entry;
        }
        var rows = Number("Rows / strips per image", last.Rows);
        var columns = Number("Columns / frames per strip", last.Columns);
        var margin = Number("Outer margin (pixels)", last.Margin);
        var gutter = Number("Gutter (pixels)", last.Gutter);
        var rowMode = new Switch { IsToggled = last.RowsAreStrips };
        var modeRow = new HorizontalStackLayout { Spacing = 8,
            Children = { rowMode, StoryStripDialogs.Label("Each row is a ready-made story strip", ThemeKey.CardText1) } };
        body.Children.Add(modeRow);
        body.Children.Add(StoryStripDialogs.Label("Generated with (model/tool and method)", ThemeKey.CardText2, 12));
        var generatedWith = new Entry { Placeholder = "e.g. batch alternative strips" };
        generatedWith.ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(generatedWith);
        var preview = new Image { Aspect = Aspect.AspectFit, HeightRequest = 300 };
        body.Children.Add(preview);
        var previewStatus = StoryStripDialogs.Label("", ThemeKey.CardText2, 12);
        body.Children.Add(previewStatus);

        StoryGridPreset? Current()
        {
            if (!int.TryParse((rows.Text ?? "").ReplaceLineEndings("\n"), out int r) ||
                !int.TryParse((columns.Text ?? "").ReplaceLineEndings("\n"), out int c) ||
                !int.TryParse((margin.Text ?? "").ReplaceLineEndings("\n"), out int m) ||
                !int.TryParse((gutter.Text ?? "").ReplaceLineEndings("\n"), out int g) ||
                r is < 1 or > 30 || c is < 1 or > 30 || m < 0 || g < 0)
                return null;
            return new StoryGridPreset { Rows = r, Columns = c, Margin = m, Gutter = g,
                RowsAreStrips = rowMode.IsToggled, Name = preset.Name };
        }

        void RefreshPreview()
        {
            try
            {
                var config = Current();
                if (config == null) { previewStatus.Text = "Enter valid rows, columns, margin and gutter."; return; }
                var cells = StoryStripStore.CellRects(original.Width, original.Height, config);
                using var bitmap = previewBase.Copy();
                using var canvas = new SKCanvas(bitmap);
                using var line = new SKPaint { Color = new SKColor(AppColors.Get(ThemeKey.WarningButtonBackground).ToUint()),
                    StrokeWidth = 2, IsAntialias = true, Style = SKPaintStyle.Stroke };
                double scaleX = (double)bitmap.Width / original.Width;
                double scaleY = (double)bitmap.Height / original.Height;
                foreach (var (_, _, rect) in cells)
                    canvas.DrawRect(new SKRect((float)(rect.Left * scaleX), (float)(rect.Top * scaleY),
                        (float)(rect.Right * scaleX), (float)(rect.Bottom * scaleY)), line);
                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Png, 90);
                var bytes = encoded.ToArray();
                preview.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
                previewStatus.Text = $"{cells.Count} crops · source {original.Width} × {original.Height} px";
            }
            catch (Exception ex) { previewStatus.Text = ex.Message; }
        }
        foreach (var entry in new[] { rows, columns, margin, gutter })
            entry.TextChanged += (_, _) => RefreshPreview();
        rowMode.Toggled += (_, _) => RefreshPreview();
        presets.SelectedIndexChanged += (_, _) =>
        {
            if (presets.SelectedIndex < 0) return;
            preset = _project.Presets[presets.SelectedIndex];
            rows.Text = preset.Rows.ToString(); columns.Text = preset.Columns.ToString();
            margin.Text = preset.Margin.ToString(); gutter.Text = preset.Gutter.ToString();
            rowMode.IsToggled = preset.RowsAreStrips;
            RefreshPreview();
        };
        RefreshPreview();

        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var cancel = StoryStripDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        var savePreset = StoryStripDialogs.Button("Save preset");
        var split = StoryStripDialogs.Button("Split and import", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(savePreset); footer.Children.Add(split);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        savePreset.Clicked += async (_, _) =>
        {
            var config = Current(); if (config == null) return;
            string? name = await StoryStripDialogs.TextAsync(this, "Preset name", $"{config.Rows} × {config.Columns}");
            if (name == null || name.Length == 0) return;
            config.Name = name; _project.Presets.Add(config); _project.LastPresetId = config.Id;
            await _store.SaveAsync(_project);
            presets.ItemsSource = _project.Presets.Select(p => p.Name).ToList();
            presets.SelectedIndex = _project.Presets.Count - 1;
        };
        split.Clicked += async (_, _) =>
        {
            var config = Current();
            if (config == null) { previewStatus.Text = "Set a valid grid before splitting."; return; }
            split.IsEnabled = false;
            try
            {
                _project.LastPresetId = preset.Id;
                _project.LastGridConfiguration = config;
                string method = (generatedWith.Text ?? "").ReplaceLineEndings("\n");
                var round = ActiveRound;
                await Task.Run(() => _store.ImportAsync(_project, round, files, config, method));
                popup?.Close(); done.TrySetResult();
                await SaveRefreshAsync();
            }
            catch (Exception ex) { previewStatus.Text = ex.Message; split.IsEnabled = true; }
        };
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label("Preview grid cuts", ThemeKey.CardText1, 18), 850, 800);
        await done.Task;
    }
}
