using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryBuilderProjectPage
{
    private async Task ImportAsync()
    {
        IReadOnlyList<GridCuttingSource> Sources(IReadOnlyList<AgentBatchInputFile> inputs) =>
            inputs.Select(file => new GridCuttingSource(file.FileName, file.OpenReadAsync,
                file.OriginalPath)).ToList();
        var projectPresets = _project.Presets.Select(p => new GridCutPreset
        {
            Name = p.Name, Rows = p.Rows, Columns = p.Columns, Margin = p.Margin,
            Gutter = p.Gutter, RowsAreStrips = p.RowsAreStrips,
            AspectRatio = p.AspectRatio, MigrationKey = $"story:{_project.Id}:{p.Id}"
        }).ToList();
        var selectedProjectPreset = _project.Presets.FirstOrDefault(p => p.Id == _project.LastPresetId)
            ?? _project.Presets.FirstOrDefault() ?? new StoryGridPreset();
        var last = _project.LastGridConfiguration ?? selectedProjectPreset;
        var initial = new GridCutPreset
        {
            Name = last.Name, Rows = last.Rows, Columns = last.Columns,
            Margin = last.Margin, Gutter = last.Gutter,
            RowsAreStrips = last.RowsAreStrips, AspectRatio = last.AspectRatio
        };
        var rowMode = new Switch { IsToggled = last.RowsAreStrips };
        var alsoSave = new Switch { IsToggled = _project.AlsoSaveCroppedPanels };
        var prefix = new GridCropPrefixExtension(_project.Username, _prefixes, _database.IsReadOnly);
        var prefixSection = new VerticalStackLayout { Spacing = 4, IsVisible = alsoSave.IsToggled };
        prefixSection.Children.Add(MediaDialogs.Label("Prefix tracking", ThemeKey.CardText2, 12));
        prefixSection.Children.Add(prefix.View);
        alsoSave.Toggled += async (_, _) =>
        {
            _project.AlsoSaveCroppedPanels = alsoSave.IsToggled;
            prefixSection.IsVisible = alsoSave.IsToggled;
            await _store.SaveAsync(_project);
            if (alsoSave.IsToggled)
            {
                try { await prefix.InitializeAsync(); }
                catch (Exception ex) { await MediaDialogs.NoticeAsync(this, "Prefix tracking", ex.Message); }
            }
        };
        var generatedWith = MediaDialogs.StyleEntry(new Entry
        {
            Placeholder = "e.g. batch alternative strips"
        });
        var extra = new VerticalStackLayout { Spacing = 8 };
        string targetStripId = ActiveStrip.Id;
        int defaultTarget = CurrentTargetPosition;
        int maxTarget = Math.Max(30, Math.Max(ActiveStrip.Slots.Count + 1,
            _project.QuotaPresets.FirstOrDefault(item => item.Id == ActiveStrip.QuotaPresetId)?.TotalFrames ?? 0));
        var targetPicker = MediaDialogs.StylePicker(new Picker { Title = "Grid target",
            ItemsSource = Enumerable.Range(0, maxTarget).Select(index =>
                index == 0 ? "Start frame" : $"Frame {index + 1}").ToList(),
            SelectedIndex = Math.Clamp(defaultTarget, 0, maxTarget - 1) });
        extra.Children.Add(MediaDialogs.Label("This grid is for", ThemeKey.CardText1));
        extra.Children.Add(targetPicker);
        var rowModeControl = _compact
            ? (Layout)new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap }
            : new HorizontalStackLayout { Spacing = 8 };
        rowModeControl.Children.Add(rowMode);
        rowModeControl.Children.Add(MediaDialogs.Label("Each row is a ready-made story strip", ThemeKey.CardText1));
        extra.Children.Add(rowModeControl);
        extra.Children.Add(MediaDialogs.Label(
            "Generated with (model/tool and method)", ThemeKey.CardText2, 12));
        extra.Children.Add(generatedWith);
        var alsoSaveControl = _compact
            ? (Layout)new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap }
            : new HorizontalStackLayout { Spacing = 8 };
        alsoSaveControl.Children.Add(alsoSave);
        alsoSaveControl.Children.Add(MediaDialogs.Label("Also save to cropped panels folder", ThemeKey.CardText1));
        extra.Children.Add(alsoSaveControl);
        extra.Children.Add(prefixSection);

        GridCutPreset selected = initial;
        GridPanelSaveOutcome? panelSave = null;
        var options = new GridCuttingOptions
        {
            Title = "Import grids",
            Username = _project.Username,
            MinimumRows = 1,
            MinimumColumns = 1,
            MaximumRows = 30,
            MaximumColumns = 30,
            SelectAllInitially = false,
            ShowSuccessAlert = false,
            CloseAfterLastSource = true,
            ShowSpacingOptions = true,
            CropButtonText = "Split and import selected panels",
            ExtraFieldsTitle = "Story settings",
            ExtraFields = extra,
            PickSourcesAsync = async () => Sources(await _files.PickImagesAsync()),
            PickDeletableSourcesAsync = OperatingSystem.IsAndroid()
                ? _files.PickDeletableImagesAsync : null,
            DeleteSourcesAsync = OperatingSystem.IsAndroid()
                ? _files.DeletePickedImagesAsync : null,
            SourceFolderPlatform = _files,
            ImportedPresets = projectPresets,
            InitializeAsync = async () =>
            {
                if (alsoSave.IsToggled) await prefix.InitializeAsync();
            },
            BeforeCropAsync = async () =>
                alsoSave.IsToggled ? await prefix.ValidateAsync() : null,
            OnPresetSelected = preset =>
            {
                selected = preset;
                rowMode.IsToggled = preset.RowsAreStrips;
            },
            CustomizeSavedPreset = preset =>
            {
                preset.RowsAreStrips = rowMode.IsToggled;
                preset.AspectRatio = selected.AspectRatio;
                return preset;
            },
            OutputAsync = async output =>
            {
                panelSave = null;
                int targetPosition = Math.Max(0, targetPicker.SelectedIndex);
                var targetStrip = _project.Strips.First(item => item.Id == targetStripId);
                var configuration = new StoryGridPreset
                {
                    Name = selected.Name,
                    Rows = output.Geometry.Rows,
                    Columns = output.Geometry.Cols,
                    Margin = output.Geometry.Margin,
                    Gutter = output.Geometry.Gutter,
                    RowsAreStrips = rowMode.IsToggled,
                    AspectRatio = selected.AspectRatio
                };
                var pool = await GetImportRoundAsync(targetPosition);
                await _store.ImportCutAsync(_project, pool, output, configuration,
                    (generatedWith.Text ?? "").ReplaceLineEndings("\n"),
                    targetStripId, targetPosition);
                if (targetPosition == 0) targetStrip.StartGridCount++;
                else
                {
                    int attempts = targetStrip.FrameGridAttempts.GetValueOrDefault(targetPosition,
                        targetPosition == CurrentTargetPosition ? targetStrip.CurrentFrameAttempts : 0) + 1;
                    targetStrip.FrameGridAttempts[targetPosition] = attempts;
                    if (targetPosition == CurrentTargetPosition) targetStrip.CurrentFrameAttempts = attempts;
                }
                _project.ReviewTargetStripId = targetStripId;
                _project.ReviewTargetPosition = targetPosition;
                _project.ReviewCandidatesOnly = false;
                _project.ReviewPage = 1;
                _project.LastGridConfiguration = configuration;
                var matchingProjectPreset = _project.Presets.FirstOrDefault(p =>
                    selected.MigrationKey == $"story:{_project.Id}:{p.Id}");
                if (matchingProjectPreset != null) _project.LastPresetId = matchingProjectPreset.Id;
                await SaveRefreshAsync();
                if (alsoSave.IsToggled)
                    panelSave = await GridPanelOutput.SaveBestEffortAsync(_panelSaver, output,
                        FileSystem.AppDataDirectory);
                return $"{output.Panels.Count} frames imported from {output.Source.Name}" +
                    (panelSave == null ? "" : $"; {panelSave.Saved} also saved to cropped panels");
            },
            AllOutputsSaved = _ => panelSave?.Failures.Count is null or 0,
            AfterCropAsync = async (page, output) =>
            {
                if (alsoSave.IsToggled && panelSave is { } saved)
                {
                    if (saved.Failures.Count > 0)
                        await MediaDialogs.NoticeAsync(page, "Some cropped panels were not saved",
                            "The Story Builder import completed. These files were not saved to cropped panels:\n" +
                            string.Join("\n", saved.Failures.Select(f => $"{f.FileName}: {f.Error}")));
                    try { await prefix.RecordCropAsync(page, saved.Saved); }
                    catch (Exception ex)
                    {
                        await MediaDialogs.NoticeAsync(page, "Prefix tracking",
                            "The Story Builder import completed, but prefix tracking failed: " + ex.Message);
                    }
                }
            }
        };
        await Navigation.PushAsync(new GridCuttingPage(options, _presets));
    }
}
