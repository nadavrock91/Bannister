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
        public required Switch IncludeContextLine { get; init; }
        public PromptTemplateDefinition Selected => Templates[Math.Clamp(Picker.SelectedIndex, 0, Templates.Count - 1)];
        public bool IsExternal => Selected.ExternalSourceKey.Length > 0;
    }

    private async Task<IReadOnlyList<PromptTemplateDefinition>> QuickAccessTemplatesAsync(string kind)
    {
        var actions = await _quickAccessActions.GetAllAsync(_project.Username);
        return actions.Where(action => (action.ActionType is "prompt_wrap" or "copy_to_clipboard") &&
                !string.IsNullOrWhiteSpace(action.PromptText))
            .Select(action => new PromptTemplateDefinition
            {
                Id = $"quick-access:{action.Id}", Kind = kind, Name = action.Title,
                Body = action.PromptText!, ExternalSourceKey = "quick-access"
            }).ToList();
    }

    private async Task<PromptTemplateDefinition?> ResolveQuickAccessAsync(string id, string kind)
    {
        if (!id.StartsWith("quick-access:", StringComparison.Ordinal) ||
            !int.TryParse(id[13..], out int actionId)) return null;
        return (await QuickAccessTemplatesAsync(kind)).FirstOrDefault(item => item.Id == $"quick-access:{actionId}");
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
                : []),
            ExternalSources = kind is "grid generation" or "next events" or "alternatives"
                ? [new PromptTemplateExternalSource
                {
                    Key = "quick-access", DisplayName = "Quick Access",
                    ListAsync = () => QuickAccessTemplatesAsync(kind),
                    ResolveAsync = id => ResolveQuickAccessAsync(id, kind),
                    ManageAsync = () => QuickAccessActionManager.ShowAsync(this, _quickAccessActions,
                        _project.Username)
                }]
                : []
        });
    }

    private async Task<StoryPromptSelection> AddPromptTemplateControlsAsync(VerticalStackLayout container,
        string kind, string defaultBody, string legacyBody, Editor editor)
    {
        var workbench = PromptWorkbench(kind, defaultBody, legacyBody);
        var (picker, templates) = await workbench.CreatePickerAsync();
        var available = templates;
        if (await _promptTemplates.GetLastUsedAsync(_project.Username, kind) == null)
        {
            int imported = available.FindIndex(item => item.MigrationKey == $"story:{_project.Id}:{kind}");
            if (imported >= 0) picker.SelectedIndex = imported;
        }
        var includeContext = new Switch { IsToggled = true };
        var contextRow = new HorizontalStackLayout { Spacing = 6,
            Children = { includeContext, StoryStripDialogs.Label("Add concept and character when missing from template", ThemeKey.CardText1, 12) } };
        async Task ApplySelectionAsync()
        {
            int index = picker.SelectedIndex;
            if (index < 0 || index >= available.Count) return;
            var current = await workbench.ResolveTemplateAsync(available[index]);
            if (picker.SelectedIndex != index) return;
            if (current == null) { picker.SelectedIndex = 0; return; }
            editor.Text = current.Body;
            editor.IsReadOnly = available[index].ExternalSourceKey.Length > 0;
            contextRow.IsVisible = editor.IsReadOnly;
        }
        picker.SelectedIndexChanged += async (_, _) => await ApplySelectionAsync();
        await ApplySelectionAsync();
        container.Children.Add(StoryStripDialogs.Label("Prompt template", ThemeKey.CardText2, 12));
        container.Children.Add(picker);
        container.Children.Add(contextRow);
        var manage = StoryStripDialogs.Button("Manage templates");
        manage.Clicked += async (_, _) =>
        {
            await workbench.ShowManagerAsync();
            string? selectedId = picker.SelectedIndex >= 0 && picker.SelectedIndex < available.Count
                ? available[picker.SelectedIndex].Id : null;
            available.Clear(); available.AddRange(await workbench.GetTemplatesAsync());
            picker.ItemsSource = available.Select(workbench.PickerName).ToList();
            picker.SelectedIndex = Math.Max(0, available.FindIndex(t => t.Id == selectedId));
            await ApplySelectionAsync();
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
            Templates = available, UseDoNots = useDoNots, GlobalDoNots = doNots,
            IncludeContextLine = includeContext, Kind = kind };
    }

    private async Task SavePromptDraftAsync(StoryPromptSelection selection, string body)
    {
        if (selection.IsExternal) return;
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

    private async Task<string> BuildStoryPromptAsync(StoryPromptSelection selection, Editor editor,
        IReadOnlyDictionary<string, string> placeholders,
        IReadOnlyList<PromptContextBlock>? context = null)
    {
        var selected = await selection.Workbench.ResolveTemplateAsync(selection.Selected);
        if (selected == null)
        {
            selection.Picker.SelectedIndex = 0;
            throw new InvalidOperationException("This Quick Access action was removed. Choose another template.");
        }
        string body = selected.ExternalSourceKey.Length > 0
            ? selected.Body.ReplaceLineEndings("\n").Trim()
            : (editor.Text ?? "").ReplaceLineEndings("\n").Trim();
        if (selected.ExternalSourceKey.Length > 0)
        {
            editor.Text = body;
            if (selection.IncludeContextLine.IsToggled)
            {
                var line = new List<string>();
                if (placeholders.TryGetValue("concept", out string? concept) && concept.Length > 0 &&
                    !body.Contains("{concept}", StringComparison.OrdinalIgnoreCase))
                    line.Add("Concept: " + concept);
                if (placeholders.TryGetValue("character", out string? character) && character.Length > 0 &&
                    !body.Contains("{character}", StringComparison.OrdinalIgnoreCase))
                    line.Add("Character: " + character);
                if (line.Count > 0) body = string.Join(" ", line) + "\n" + body;
            }
        }
        return TemplatePromptBuilder.Build(new PromptTemplateDefinition
        {
            Id = selected.Id, Kind = selected.Kind, Name = selected.Name, Body = body,
            ExtraDoNots = selection.UseDoNots.IsToggled ? selected.ExtraDoNots : ""
        }, placeholders, context, SelectedDoNots(selection));
    }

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
