using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class TemplatePromptRegistration
{
    public required string Username { get; init; }
    public required string Kind { get; init; }
    public required IReadOnlyList<PromptTemplateDefinition> Defaults { get; init; }
    public bool CanEditTemplates { get; init; } = true;
    public Func<Task<IReadOnlyList<PromptTemplateDefinition>>>? LoadImportsAsync { get; init; }
    public bool RefreshImports { get; init; }
    public Func<PromptTemplateDefinition, Task<string?>>? MirrorTemplateSaveAsync { get; init; }
    public Func<PromptTemplateDefinition, Task>? MirrorTemplateDeleteAsync { get; init; }
    public Func<Task>? TemplatesChangedAsync { get; init; }
    public Func<Task<IReadOnlyList<PromptGenerationDefinition>>>? LoadGenerationsAsync { get; init; }
    public Func<IReadOnlyList<PromptListItem>, Task<string?>>? MirrorGenerationSaveAsync { get; init; }
    public IReadOnlyList<PromptTemplateExternalSource> ExternalSources { get; init; } = [];
}

public sealed class PromptTemplateExternalSource
{
    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    public required Func<Task<IReadOnlyList<PromptTemplateDefinition>>> ListAsync { get; init; }
    public required Func<string, Task<PromptTemplateDefinition?>> ResolveAsync { get; init; }
    public Func<Task>? ManageAsync { get; init; }
}

// Caller registrations supply defaults, context and any synced legacy adapters.
public sealed class TemplatePromptWorkbench(ModeThemedPage page, TemplatePromptStore store,
    TemplatePromptRegistration registration)
{
    private Func<Task>? _refreshManager;

    private static Label TextLabel(string value, int size = 13) =>
        (new Label { Text = value, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

    private static Button ActionButton(string value, ThemeKey background = ThemeKey.SecondaryButtonBackground) =>
        (new Button { Text = value, MinimumHeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Button.TextColorProperty, background == ThemeKey.NeutralButtonBackground
            ? ThemeKey.NeutralButtonText : ThemeKey.ButtonPrimaryText);

    private static Entry TextEntry(string hint) =>
        (new Entry { Placeholder = hint })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);

    private static Editor TextEditor(string hint, double height = 120) =>
        (new Editor { Placeholder = hint, MinimumHeightRequest = height,
            AutoSize = EditorAutoSizeOption.TextChanges })
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
        .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
        .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);

    public async Task<IReadOnlyList<PromptTemplateDefinition>> GetTemplatesAsync()
    {
        var imports = registration.LoadImportsAsync == null ? null : await registration.LoadImportsAsync();
        var saved = await store.GetTemplatesAsync(registration.Username, registration.Kind, imports,
            registration.RefreshImports);
        var result = registration.Defaults.Concat(saved).ToList();
        foreach (var source in registration.ExternalSources)
            foreach (var template in await source.ListAsync())
            {
                template.ExternalSourceKey = source.Key;
                result.Add(template);
            }
        return result;
    }

    public async Task<PromptTemplateDefinition?> ResolveTemplateAsync(PromptTemplateDefinition template)
    {
        if (template.ExternalSourceKey.Length == 0) return template;
        var source = registration.ExternalSources.FirstOrDefault(item => item.Key == template.ExternalSourceKey);
        if (source == null) return null;
        var current = await source.ResolveAsync(template.Id);
        if (current != null) current.ExternalSourceKey = source.Key;
        return current;
    }

    public string PickerName(PromptTemplateDefinition template) =>
        template.ExternalSourceKey.Length > 0
            ? $"{registration.ExternalSources.FirstOrDefault(source => source.Key == template.ExternalSourceKey)?.DisplayName ?? template.ExternalSourceKey} · " +
              (template.ExternalGroup.Length > 0 ? template.ExternalGroup + " · " : "") + template.Name
            :
        template.Name + (template.Kind == "any" ? " · any" : "");

    public View CreateManagerView()
    {
        var root = new VerticalStackLayout { Spacing = 7 };
        var list = new VerticalStackLayout { Spacing = 4 };
        root.Children.Add(list);
        var name = TextEntry("Template name");
        var body = TextEditor("Prompt body", 170);
        var extra = TextEditor("Additional do-nots (one per line)", 70);
        var kind = (new Picker { Title = "Purpose", ItemsSource = new[] { registration.Kind, "any" }, SelectedIndex = 0 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        PromptTemplateDefinition? editing = null;
        var save = ActionButton("Save template", ThemeKey.SuccessButtonBackground);
        var reset = ActionButton("New template", ThemeKey.NeutralButtonBackground);
        void Clear()
        {
            editing = null; name.Text = ""; body.Text = ""; extra.Text = "";
            kind.SelectedIndex = 0; save.Text = "Save template";
        }
        async Task Refresh()
        {
            list.Children.Clear();
            var templates = await GetTemplatesAsync();
            foreach (var template in templates)
            {
                if (template.ExternalSourceKey.Length > 0) continue;
                var row = new VerticalStackLayout { Spacing = 4 };
                row.Children.Add(TextLabel($"{template.Name}{(template.IsBuiltIn ? " · built-in" :
                    template.Kind == "any" ? " · any purpose" : "")}"));
                var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                var duplicate = ActionButton("Duplicate");
                duplicate.Clicked += (_, _) =>
                {
                    editing = null; name.Text = template.Name + " copy";
                    body.Text = template.Body; extra.Text = template.ExtraDoNots;
                    kind.SelectedItem = template.Kind == "any" ? "any" : registration.Kind;
                    save.Text = "Save template";
                };
                buttons.Children.Add(duplicate);
                if (!template.IsBuiltIn)
                {
                    var edit = ActionButton("Edit");
                    edit.Clicked += (_, _) =>
                    {
                        editing = template; name.Text = template.Name; body.Text = template.Body;
                        extra.Text = template.ExtraDoNots;
                        kind.SelectedItem = template.Kind == "any" ? "any" : registration.Kind;
                        save.Text = "Update template";
                    };
                    buttons.Children.Add(edit);
                    var delete = ActionButton("Delete", ThemeKey.ErrorButtonBackground);
                    delete.Clicked += async (_, _) =>
                    {
                        if (!registration.CanEditTemplates) { await NoticeAsync("Templates are view-only on this device."); return; }
                        if (!await ConfirmAsync($"Delete {template.Name}?")) return;
                        if (registration.MirrorTemplateDeleteAsync != null) await registration.MirrorTemplateDeleteAsync(template);
                        await store.DeleteTemplateAsync(registration.Username, template.Id);
                        if (registration.TemplatesChangedAsync != null) await registration.TemplatesChangedAsync();
                        if (editing?.Id == template.Id) Clear();
                        await Refresh();
                    };
                    buttons.Children.Add(delete);
                }
                row.Children.Add(buttons);
                list.Children.Add(row);
            }
            foreach (var source in registration.ExternalSources.Where(item => item.ManageAsync != null))
            {
                var manageSource = ActionButton($"Edit in {source.DisplayName}");
                manageSource.Clicked += async (_, _) =>
                {
                    await source.ManageAsync!();
                    await Refresh();
                };
                list.Children.Add(manageSource);
            }
        }
        _refreshManager = Refresh;
        save.Clicked += async (_, _) =>
        {
            if (!registration.CanEditTemplates) { await NoticeAsync("Templates are view-only on this device."); return; }
            string title = (name.Text ?? "").ReplaceLineEndings(" ").Trim();
            string text = (body.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (title.Length == 0 || text.Length == 0) { await NoticeAsync("Enter a template name and body."); return; }
            var template = editing == null ? new PromptTemplateDefinition() : new PromptTemplateDefinition
            {
                Id = editing.Id, MigrationKey = editing.MigrationKey
            };
            template.Name = title; template.Body = text;
            template.Kind = kind.SelectedItem as string ?? registration.Kind;
            template.ExtraDoNots = (extra.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (registration.MirrorTemplateSaveAsync != null)
                template.MigrationKey = await registration.MirrorTemplateSaveAsync(template) ?? template.MigrationKey;
            await store.SaveTemplateAsync(registration.Username, template);
            if (registration.TemplatesChangedAsync != null) await registration.TemplatesChangedAsync();
            Clear(); await Refresh();
        };
        reset.Clicked += (_, _) => Clear();
        root.Children.Add(TextLabel("Name", 12)); root.Children.Add(name);
        root.Children.Add(TextLabel("Purpose", 12)); root.Children.Add(kind);
        root.Children.Add(TextLabel("Prompt body", 12)); root.Children.Add(body);
        root.Children.Add(TextLabel("Extra do-nots", 12)); root.Children.Add(extra);
        root.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { save, reset } });
        return root;
    }

    public Task RefreshManagerAsync() => _refreshManager?.Invoke() ?? Task.CompletedTask;

    public async Task ShowManagerAsync()
    {
        var manager = CreateManagerView();
        await RefreshManagerAsync();
        var done = new TaskCompletionSource();
        var close = ActionButton("Close", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, manager, close, TextLabel("Prompt templates", 18), 800, 780);
        await done.Task;
    }

    public async Task<PromptTemplateDefinition?> PickTemplateAsync()
    {
        var templates = (await GetTemplatesAsync()).ToList();
        if (templates.Count == 0) return null;
        string? last = await store.GetLastUsedAsync(registration.Username, registration.Kind);
        var picker = (new Picker { Title = "Prompt template",
            ItemsSource = templates.Select(PickerName).ToList(),
            SelectedIndex = Math.Max(0, templates.FindIndex(t => t.Id == last)) })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        var done = new TaskCompletionSource<PromptTemplateDefinition?>();
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("Cancel", ThemeKey.NeutralButtonBackground);
        var use = ActionButton("Use template", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(use);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(null); };
        use.Clicked += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            var chosen = templates[picker.SelectedIndex];
            await store.SetLastUsedAsync(registration.Username, registration.Kind, chosen.Id);
            var current = await ResolveTemplateAsync(chosen);
            popup?.Close(); done.TrySetResult(current);
        };
        popup = ViewportPopup.Show(page, picker, footer, TextLabel("Choose prompt template", 18), 650, 400);
        return await done.Task;
    }

    public async Task<(Picker Picker, List<PromptTemplateDefinition> Templates)> CreatePickerAsync()
    {
        var templates = (await GetTemplatesAsync()).ToList();
        string? last = await store.GetLastUsedAsync(registration.Username, registration.Kind);
        var picker = (new Picker { Title = "Prompt template",
            ItemsSource = templates.Select(PickerName).ToList(),
            SelectedIndex = Math.Max(0, templates.FindIndex(t => t.Id == last)) })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && picker.SelectedIndex < templates.Count)
                await store.SetLastUsedAsync(registration.Username, registration.Kind,
                    templates[picker.SelectedIndex].Id);
        };
        return (picker, templates);
    }

    public async Task<string?> BuildAndCopyAsync(PromptTemplateDefinition template,
        IReadOnlyDictionary<string, string>? placeholders = null,
        IReadOnlyList<PromptContextBlock>? context = null,
        IReadOnlyList<string>? doNots = null,
        string feedback = "Prompt copied.")
    {
        string prompt = TemplatePromptBuilder.Build(template, placeholders, context, doNots);
        return await ClipboardFeedback.CopyAsync(page, prompt, feedback) ? prompt : null;
    }

    public Task<bool> CopyBuiltAsync(string prompt, string feedback = "Prompt copied.") =>
        ClipboardFeedback.CopyAsync(page, prompt, feedback);

    public async Task<PromptGenerationDefinition?> PasteResponseAsync(IndexedPromptFields? fields = null,
        string title = "Paste LLM response", int? expectedCount = null)
    {
        var done = new TaskCompletionSource<string?>();
        var editor = TextEditor("Paste the completed LLM response", 250);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("Cancel", ThemeKey.NeutralButtonBackground);
        var parse = ActionButton("Parse prompts", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(parse);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(null); };
        parse.Clicked += (_, _) => { popup?.Close(); done.TrySetResult((editor.Text ?? "").ReplaceLineEndings("\n")); };
        popup = ViewportPopup.Show(page, editor, footer, TextLabel(title, 18), 750, 680);
        string? text = await done.Task;
        if (string.IsNullOrWhiteSpace(text)) return null;
        var items = PromptListTextParser.ParseDetailed(text, fields).Items.ToList();
        if (items.Count == 0) { await NoticeAsync("No prompts matched the expected response format."); return null; }
        if (!await PromptListPreview.ShowAsync(page, items, expectedCount)) return null;
        string? migrationKey = registration.MirrorGenerationSaveAsync == null ? null :
            await registration.MirrorGenerationSaveAsync(items);
        var generation = new PromptGenerationDefinition { Kind = registration.Kind,
            Name = $"Generated {DateTime.Now:g}", Items = items,
            MigrationKey = migrationKey ?? "" };
        await store.SaveGenerationAsync(registration.Username, generation);
        return generation;
    }

    public void RenderPrompts(VerticalStackLayout target, IReadOnlyList<PromptListItem> items,
        Func<PromptListItem, Task>? afterCopy = null)
    {
        target.Children.Clear();
        foreach (var (item, number) in items.Select((item, index) => (item, index + 1)))
        {
            var card = (new Frame { Padding = 10, CornerRadius = 8, HasShadow = false })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator);
            var content = new VerticalStackLayout { Spacing = 5 };
            content.Children.Add(TextLabel($"{number}. {(item.Title.Length > 0 ? item.Title : "Prompt")}", 15));
            if (item.Hook.Length > 0) content.Children.Add(TextLabel(item.Hook, 12));
            content.Children.Add(TextLabel(item.Prompt, 12));
            var copy = ActionButton("Copy prompt");
            copy.Clicked += async (_, _) =>
            {
                if (await ClipboardFeedback.CopyAsync(page, item.Prompt, "Prompt copied.") && afterCopy != null)
                    await afterCopy(item);
            };
            content.Children.Add(copy); card.Content = content; target.Children.Add(card);
        }
    }

    public async Task ShowPromptListAsync(IReadOnlyList<PromptListItem> items)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        RenderPrompts(body, items);
        var done = new TaskCompletionSource();
        var close = ActionButton("Close", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, body, close, TextLabel("Generated prompts", 18), 900, 800);
        await done.Task;
    }

    public async Task ShowSavedGenerationsAsync()
    {
        var imports = registration.LoadGenerationsAsync == null ? null : await registration.LoadGenerationsAsync();
        var generations = await store.GetGenerationsAsync(registration.Username, registration.Kind, imports);
        var body = new VerticalStackLayout { Spacing = 8 };
        if (generations.Count == 0) body.Children.Add(TextLabel("No saved generations yet."));
        foreach (var generation in generations)
        {
            var heading = ActionButton($"{generation.Name} · {generation.Items.Count} prompts");
            var prompts = new VerticalStackLayout { Spacing = 5, IsVisible = false };
            RenderPrompts(prompts, generation.Items);
            heading.Clicked += (_, _) => prompts.IsVisible = !prompts.IsVisible;
            body.Children.Add(heading); body.Children.Add(prompts);
        }
        var done = new TaskCompletionSource();
        var close = ActionButton("Close", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, body, close, TextLabel("Saved generations", 18), 900, 800);
        await done.Task;
    }

    private async Task NoticeAsync(string message)
    {
        var done = new TaskCompletionSource();
        var close = ActionButton("OK");
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, TextLabel(message), close, TextLabel("Prompt templates", 18), 600, 350);
        await done.Task;
    }

    private async Task<bool> ConfirmAsync(string message)
    {
        var done = new TaskCompletionSource<bool>();
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("Cancel", ThemeKey.NeutralButtonBackground);
        var delete = ActionButton("Delete", ThemeKey.ErrorButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(delete);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(false); };
        delete.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(true); };
        popup = ViewportPopup.Show(page, TextLabel(message), footer, TextLabel("Delete template", 18), 600, 350);
        return await done.Task;
    }
}

