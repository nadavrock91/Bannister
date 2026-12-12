using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    private async Task MakeGridAsync()
    {
        var selected = _project.Presets.FirstOrDefault(p => p.Id == _project.LastPresetId) ?? _project.Presets[0];
        var body = new VerticalStackLayout { Spacing = 7 };
        body.Children.Add(StoryStripDialogs.Label("Concept", ThemeKey.CardText2, 12));
        var concept = StoryStripDialogs.StyleEditor(new Editor { Text = _project.GridConcept,
            Placeholder = "What is this story or visual idea about?", MinimumHeightRequest = 65 });
        body.Children.Add(concept);
        body.Children.Add(StoryStripDialogs.Label("Main character description", ThemeKey.CardText2, 12));
        var character = StoryStripDialogs.StyleEditor(new Editor { Text = _project.MainCharacterDescription,
            Placeholder = "Appearance and defining visual details", MinimumHeightRequest = 65 });
        body.Children.Add(character);
        body.Children.Add(StoryStripDialogs.Label("Grid preset", ThemeKey.CardText2, 12));
        var presetPicker = StoryStripDialogs.StylePicker(new Picker { Title = "Grid preset",
            ItemsSource = _project.Presets.Select(p =>
                $"{p.Name} · {p.Rows}×{p.Columns} · {(p.RowsAreStrips ? "story strips" : "independent frames")}").ToList(),
            SelectedIndex = _project.Presets.FindIndex(p => p.Id == selected.Id) });
        body.Children.Add(presetPicker);
        body.Children.Add(StoryStripDialogs.Label("Overall image aspect ratio", ThemeKey.CardText2, 12));
        var aspect = StoryStripDialogs.StyleEntry(new Entry { Text = selected.AspectRatio,
            Placeholder = "9:16", Keyboard = Keyboard.Text });
        body.Children.Add(aspect);
        presetPicker.SelectedIndexChanged += (_, _) =>
        {
            if (presetPicker.SelectedIndex < 0) return;
            selected = _project.Presets[presetPicker.SelectedIndex];
            aspect.Text = selected.AspectRatio;
        };
        body.Children.Add(StoryStripDialogs.Label(
            "Editable prompt template · {concept}, {character}, {aspect}, {panelCount}, {columns}, {rows}, {panelDirection}",
            ThemeKey.CardText2, 12));
        var template = StoryStripDialogs.StyleEditor(new Editor
        {
            Text = string.IsNullOrWhiteSpace(_project.MakeGridPrompt)
                ? StoryStripPromptTemplates.MakeGrid : _project.MakeGridPrompt,
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 165
        });
        body.Children.Add(template);
        var status = StoryStripDialogs.Label("", ThemeKey.CardText2, 12);
        body.Children.Add(status);

        var copy = StoryStripDialogs.Button("Copy prompt", ThemeKey.InfoButtonBackground);
        var save = StoryStripDialogs.Button("Save prompt", ThemeKey.SuccessButtonBackground);
        var share = StoryStripDialogs.Button("Share prompt");
        var close = StoryStripDialogs.Button("Close", ThemeKey.NeutralButtonBackground);
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { close, copy, save, share } };
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        bool roundCreated = false;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };

        bool TryPrompt(out string prompt)
        {
            prompt = "";
            string idea = (concept.Text ?? "").ReplaceLineEndings("\n").Trim();
            string person = (character.Text ?? "").ReplaceLineEndings("\n").Trim();
            string ratio = (aspect.Text ?? "").ReplaceLineEndings("\n").Trim();
            string[] parts = ratio.Split(':');
            if (idea.Length == 0 || person.Length == 0 || parts.Length != 2 ||
                !int.TryParse(parts[0], out int width) || !int.TryParse(parts[1], out int height) ||
                width <= 0 || height <= 0)
            {
                status.Text = "Enter a concept, character description, and aspect ratio such as 9:16.";
                return false;
            }
            var chosen = new StoryGridPreset { Rows = selected.Rows, Columns = selected.Columns,
                RowsAreStrips = selected.RowsAreStrips, AspectRatio = ratio };
            prompt = StoryStripPromptTemplates.Fill(
                (template.Text ?? "").ReplaceLineEndings("\n").Trim(), chosen, idea, person);
            if (prompt.Length > 0) return true;
            status.Text = "Enter a prompt template.";
            return false;
        }

        async Task SaveProjectStateAsync()
        {
            string idea = (concept.Text ?? "").ReplaceLineEndings("\n").Trim();
            string ratio = (aspect.Text ?? "").ReplaceLineEndings("\n").Trim();
            _project.GridConcept = idea;
            _project.MainCharacterDescription = (character.Text ?? "").ReplaceLineEndings("\n").Trim();
            _project.MakeGridPrompt = (template.Text ?? "").ReplaceLineEndings("\n").Trim();
            _project.GridAspectRatio = ratio;
            selected.AspectRatio = ratio;
            _project.LastPresetId = selected.Id;
            _project.LastGridConfiguration = new StoryGridPreset
            {
                Name = selected.Name, Rows = selected.Rows, Columns = selected.Columns,
                Margin = selected.Margin, Gutter = selected.Gutter,
                RowsAreStrips = selected.RowsAreStrips, AspectRatio = ratio
            };
            if (!roundCreated)
            {
                string shortIdea = idea.Length > 36 ? idea[..36].TrimEnd() + "…" : idea;
                var round = new StoryRound { Name = $"{selected.Columns}×{selected.Rows} grid · {shortIdea}",
                    TargetStripId = ActiveStrip.Id, TargetPosition = NextEmptyPosition(ActiveStrip) };
                _project.Rounds.Add(round);
                _project.ActiveRoundId = round.Id;
                _project.ReviewFilter = "Unreviewed";
                roundCreated = true;
            }
            await SaveRefreshAsync();
            status.Text = $"Prompt ready · new round: {ActiveRound.Name}. Import grids will use {selected.Name}.";
        }

        bool busy = false;
        async Task ActAsync(string action)
        {
            if (!TryPrompt(out string prompt)) return;
            if (busy) return;
            busy = true;
            try
            {
                if (action == "Copy")
                {
                    if (!await ClipboardFeedback.CopyAsync(this, prompt, "Grid prompt copied.")) return;
                }
                else
                {
                    string path = await _store.PromptTextFileAsync(_project, "make_grid_prompt", prompt);
                    if (action == "Save" && await _files.SaveFileAsync(path, Path.GetFileName(path)) == null)
                        return;
                    if (action == "Share") await _files.ShareFileAsync(path, "Make grid prompt");
                }
                await SaveProjectStateAsync();
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { busy = false; }
        }
        copy.Clicked += async (_, _) => await ActAsync("Copy");
        save.Clicked += async (_, _) => await ActAsync("Save");
        share.Clicked += async (_, _) => await ActAsync("Share");
        popup = ViewportPopup.Show(this, body, footer,
            StoryStripDialogs.Label("Make grid", ThemeKey.CardText1, 18), 680, 720);
        await done.Task;
    }
}
