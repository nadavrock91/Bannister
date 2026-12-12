using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    private async Task ImportAsync()
    {
        var files = await _files.PickImagesAsync();
        if (files.Count == 0) return;

        var projectPresets = _project.Presets.Select(p => new GridCutPreset
        {
            Name = p.Name, Rows = p.Rows, Columns = p.Columns, Margin = p.Margin,
            Gutter = p.Gutter, RowsAreStrips = p.RowsAreStrips,
            AspectRatio = p.AspectRatio, MigrationKey = $"story:{_project.Id}:{p.Id}"
        }).ToList();
        var selectedProjectPreset = _project.Presets.FirstOrDefault(p => p.Id == _project.LastPresetId)
            ?? _project.Presets[0];
        var last = _project.LastGridConfiguration ?? selectedProjectPreset;
        var initial = new GridCutPreset
        {
            Name = last.Name, Rows = last.Rows, Columns = last.Columns,
            Margin = last.Margin, Gutter = last.Gutter,
            RowsAreStrips = last.RowsAreStrips, AspectRatio = last.AspectRatio
        };
        var rowMode = new Switch { IsToggled = last.RowsAreStrips };
        var generatedWith = StoryStripDialogs.StyleEntry(new Entry
        {
            Placeholder = "e.g. batch alternative strips"
        });
        var extra = new VerticalStackLayout { Spacing = 8 };
        extra.Children.Add(new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                rowMode,
                StoryStripDialogs.Label("Each row is a ready-made story strip", ThemeKey.CardText1)
            }
        });
        extra.Children.Add(StoryStripDialogs.Label(
            "Generated with (model/tool and method)", ThemeKey.CardText2, 12));
        extra.Children.Add(generatedWith);

        GridCutPreset selected = initial;
        IReadOnlyList<GridCuttingSource> Sources(IReadOnlyList<AgentBatchInputFile> inputs) =>
            inputs.Select(file => new GridCuttingSource(file.FileName, file.OpenReadAsync)).ToList();

        var options = new GridCuttingOptions
        {
            Title = "Import grids",
            Username = _project.Username,
            InitialRows = Math.Clamp(last.Rows, 1, 30),
            InitialColumns = Math.Clamp(last.Columns, 1, 30),
            MinimumRows = 1,
            MinimumColumns = 1,
            MaximumRows = 30,
            MaximumColumns = 30,
            SelectAllInitially = true,
            ShowSuccessAlert = false,
            CloseAfterLastSource = true,
            ShowSpacingOptions = true,
            CropButtonText = "Split and import selected panels",
            ExtraFieldsTitle = "Story settings",
            ExtraFields = extra,
            InitialSources = Sources(files),
            PickSourcesAsync = async () => Sources(await _files.PickImagesAsync()),
            ImportedPresets = projectPresets,
            InitialPreset = initial,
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
                await _store.ImportCutAsync(_project, ActiveRound, output, configuration,
                    (generatedWith.Text ?? "").ReplaceLineEndings("\n"));
                _project.LastGridConfiguration = configuration;
                var matchingProjectPreset = _project.Presets.FirstOrDefault(p =>
                    selected.MigrationKey == $"story:{_project.Id}:{p.Id}");
                if (matchingProjectPreset != null) _project.LastPresetId = matchingProjectPreset.Id;
                await SaveRefreshAsync();
                return $"{output.Panels.Count} frames imported from {output.Source.Name}";
            }
        };
        await Navigation.PushAsync(new GridCuttingPage(options, _gridCutPresets));
    }
}
