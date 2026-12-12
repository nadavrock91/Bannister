using Bannister.Services;

namespace Bannister.Views;

public sealed partial class StoryStripWorkspacePage
{
    private sealed class StoryPromptSelection
    {
        public required TemplatePromptWorkbench Workbench { get; init; }
        public required Picker Picker { get; init; }
        public required List<PromptTemplateDefinition> Templates { get; init; }
        public required Switch UseDoNots { get; init; }
        public required List<string> GlobalDoNots { get; init; }
        public required string Kind { get; init; }
        public PromptTemplateDefinition Selected => Templates[Math.Clamp(Picker.SelectedIndex, 0, Templates.Count - 1)];
    }

    private TemplatePromptWorkbench PromptWorkbench(string kind, string defaultBody, string legacyBody)
    {
        string current = legacyBody.ReplaceLineEndings("\n").Trim();
        bool hasLegacy = current.Length > 0 && current != defaultBody;
        return new TemplatePromptWorkbench(this, _promptTemplates, new TemplatePromptRegistration
        {
            Username = _project.Username,
            Kind = kind,
            Defaults = [new PromptTemplateDefinition { Id = "builtin:" + kind, Name = "Default (built-in)",
                Kind = kind, Body = defaultBody, IsBuiltIn = true }],
            LoadImportsAsync = () => Task.FromResult<IReadOnlyList<PromptTemplateDefinition>>(hasLegacy
                ? [new PromptTemplateDefinition { Kind = kind, Name = _project.Name + " · saved prompt",
                    Body = current, MigrationKey = $"story:{_project.Id}:{kind}" }]
                : [])
        });
    }

    private async Task<StoryPromptSelection> AddPromptTemplateControlsAsync(VerticalStackLayout container,
        string kind, string defaultBody, string legacyBody, Editor editor)
    {
        var workbench = PromptWorkbench(kind, defaultBody, legacyBody);
        var (picker, templates) = await workbench.CreatePickerAsync();
        var available = templates.ToList();
        if (await _promptTemplates.GetLastUsedAsync(_project.Username, kind) == null)
        {
            int imported = available.FindIndex(item => item.MigrationKey == $"story:{_project.Id}:{kind}");
            if (imported >= 0) picker.SelectedIndex = imported;
        }
        editor.Text = available[Math.Clamp(picker.SelectedIndex, 0, available.Count - 1)].Body;
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && picker.SelectedIndex < available.Count)
                editor.Text = available[picker.SelectedIndex].Body;
        };
        container.Children.Add(StoryStripDialogs.Label("Prompt template", ThemeKey.CardText2, 12));
        container.Children.Add(picker);
        var manage = StoryStripDialogs.Button("Manage templates");
        manage.Clicked += async (_, _) =>
        {
            await workbench.ShowManagerAsync();
            string? selectedId = picker.SelectedIndex >= 0 && picker.SelectedIndex < available.Count
                ? available[picker.SelectedIndex].Id : null;
            available.Clear(); available.AddRange(await workbench.GetTemplatesAsync());
            picker.ItemsSource = available.Select(t => t.Name + (t.Kind == "any" ? " · any" : "")).ToList();
            picker.SelectedIndex = Math.Max(0, available.FindIndex(t => t.Id == selectedId));
        };
        container.Children.Add(manage);
        var doNots = (await _doNots.GetItemsAsync(_project.Username, "OpeningClipPrompts"))
            .Select(item => item.Text).ToList();
        var useDoNots = new Switch { IsToggled = true };
        var doNotRow = new HorizontalStackLayout { Spacing = 6,
            Children = { useDoNots, StoryStripDialogs.Label("Include do-nots", ThemeKey.CardText1, 12) },
            IsVisible = doNots.Count > 0 || available.Any(t => t.ExtraDoNots.Length > 0) };
        container.Children.Add(doNotRow);
        picker.SelectedIndexChanged += (_, _) =>
            doNotRow.IsVisible = doNots.Count > 0 || available.Any(t => t.ExtraDoNots.Length > 0);
        return new StoryPromptSelection { Workbench = workbench, Picker = picker,
            Templates = available, UseDoNots = useDoNots, GlobalDoNots = doNots, Kind = kind };
    }

    private async Task SavePromptDraftAsync(StoryPromptSelection selection, string body)
    {
        var selected = selection.Selected;
        if (body == selected.Body) return;
        string migrationKey = $"story:{_project.Id}:{selection.Kind}";
        var existing = selection.Templates.FirstOrDefault(t => t.MigrationKey == migrationKey);
        string id = existing?.Id ?? Guid.NewGuid().ToString("N");
        await _promptTemplates.SaveTemplateAsync(_project.Username, new PromptTemplateDefinition
        {
            Id = id,
            Kind = selection.Kind, Name = _project.Name + " · saved prompt",
            Body = body, MigrationKey = migrationKey
        });
        await _promptTemplates.SetLastUsedAsync(_project.Username, selection.Kind, id);
    }

    private static PromptTemplateDefinition WithEditorBody(StoryPromptSelection selection, string body) =>
        new() { Id = selection.Selected.Id, Kind = selection.Selected.Kind,
            Name = selection.Selected.Name, Body = body,
            ExtraDoNots = selection.UseDoNots.IsToggled ? selection.Selected.ExtraDoNots : "" };

    private static IReadOnlyList<string> SelectedDoNots(StoryPromptSelection selection) =>
        selection.UseDoNots.IsToggled ? selection.GlobalDoNots : [];

    private async Task OpenStripSlotMenuAsync(int index)
    {
        if (index < 0 || index >= ActiveStrip.Slots.Count) return;
        var frame = FrameAt(ActiveStrip.Slots[index]);
        if (frame == null) return;
        string? action = await ChooseAsync($"Frame {index + 1}",
            "Use this frame as the visual reference for a new grid.", "Grid from this frame");
        if (action == "Grid from this frame") await MakeGridAsync(frame);
    }
}
