using Bannister.Services;

namespace Bannister.Views;

public sealed class StoryStripsPage : ModeThemedPage
{
    private readonly StoryStripStore _store;
    private readonly GridCutPresetStore _gridCutPresets;
    private readonly IAgentBatchFilePlatform _files;
    private readonly AuthService _auth;
    private readonly IPanelSaver _panelSaver;
    private readonly HookPrefixService _prefixes;
    private readonly DatabaseService _database;
    private readonly TemplatePromptStore _promptTemplates;
    private readonly DoNotService _doNots;
    private readonly QuickAccessActionService _quickAccessActions;
    private readonly VerticalStackLayout _projects = new() { Spacing = 10 };

    public StoryStripsPage(StoryStripStore store, GridCutPresetStore gridCutPresets,
        IAgentBatchFilePlatform files, AuthService auth, IPanelSaver panelSaver,
        HookPrefixService prefixes, DatabaseService database,
        TemplatePromptStore promptTemplates, DoNotService doNots,
        QuickAccessActionService quickAccessActions)
    {
        _store = store; _gridCutPresets = gridCutPresets; _files = files; _auth = auth;
        _panelSaver = panelSaver; _prefixes = prefixes; _database = database;
        _promptTemplates = promptTemplates; _doNots = doNots; _quickAccessActions = quickAccessActions;
        Title = "Story strips";
        var root = new VerticalStackLayout { Padding = 16, Spacing = 12 };
        root.Children.Add(StoryStripDialogs.Label("Story strips", ThemeKey.PageText1, 22));
        root.Children.Add(StoryStripDialogs.Label("Import grids, review frames and build alternative visual stories.", ThemeKey.PageText2));
        var create = StoryStripDialogs.Button("+ New story", ThemeKey.SuccessButtonBackground);
        create.Clicked += async (_, _) =>
        {
            string? name = await StoryStripDialogs.TextAsync(this, "New story", "Untitled story");
            if (name == null) return;
            var project = await _store.CreateAsync(_auth.CurrentUsername,
                name.Length == 0 ? "Untitled story" : name);
            await Navigation.PushAsync(new StoryStripWorkspacePage(project, _store, _gridCutPresets,
                _files, _panelSaver, _prefixes, _database, _promptTemplates, _doNots, _quickAccessActions));
            await RefreshAsync();
        };
        root.Children.Add(create);
        root.Children.Add(_projects);
        Content = new ScrollView { Content = root };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _projects.Children.Clear();
        var projects = await _store.ListAsync(_auth.CurrentUsername);
        if (projects.Count == 0)
            _projects.Children.Add(StoryStripDialogs.Label("No stories yet. Create one to start importing grids.", ThemeKey.PageText2));
        foreach (var project in projects)
        {
            var card = (new Frame { Padding = 12, CornerRadius = 10, HasShadow = false })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
            var content = new VerticalStackLayout { Spacing = 6 };
            content.Children.Add(StoryStripDialogs.Label(project.Name, ThemeKey.CardText1, 17));
            content.Children.Add(StoryStripDialogs.Label($"{project.Rounds.Count} rounds · {project.Strips.Count} strips · {project.Frames.Count} frames", ThemeKey.CardText2, 12));
            if (project.Notes.Length > 0) content.Children.Add(StoryStripDialogs.Label(project.Notes, ThemeKey.CardText2, 12));
            var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            var open = StoryStripDialogs.Button("Open");
            open.Clicked += async (_, _) => await Navigation.PushAsync(new StoryStripWorkspacePage(
                project, _store, _gridCutPresets, _files, _panelSaver, _prefixes, _database,
                _promptTemplates, _doNots, _quickAccessActions));
            actions.Children.Add(open);
            var rename = StoryStripDialogs.Button("Rename");
            rename.Clicked += async (_, _) =>
            {
                string? name = await StoryStripDialogs.TextAsync(this, "Rename story", project.Name);
                if (name == null || name.Length == 0) return;
                project.Name = name; await _store.SaveAsync(project); await RefreshAsync();
            };
            actions.Children.Add(rename);
            var notes = StoryStripDialogs.Button("Notes");
            notes.Clicked += async (_, _) =>
            {
                string? value = await StoryStripDialogs.TextAsync(this, "Story notes", project.Notes, true);
                if (value == null) return;
                project.Notes = value; await _store.SaveAsync(project); await RefreshAsync();
            };
            actions.Children.Add(notes);
            var duplicate = StoryStripDialogs.Button("Duplicate");
            duplicate.Clicked += async (_, _) => { await _store.DuplicateAsync(project); await RefreshAsync(); };
            actions.Children.Add(duplicate);
            var delete = StoryStripDialogs.Button("Delete", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) =>
            {
                if (!await StoryStripDialogs.ConfirmAsync(this, "Delete story",
                    $"Delete {project.Name} and its local images?", "Delete")) return;
                await _store.DeleteAsync(project); await RefreshAsync();
            };
            actions.Children.Add(delete);
            content.Children.Add(actions); card.Content = content; _projects.Children.Add(card);
        }
    }
}
