using Bannister.Services;

namespace Bannister.Views;

public sealed class StoryBuilderProjectsPage : ModeThemedPage
{
    private readonly StoryStripStore _store;
    private readonly GridCutPresetStore _presets;
    private readonly IAgentBatchFilePlatform _files;
    private readonly AuthService _auth;
    private readonly IPanelSaver _panelSaver;
    private readonly HookPrefixService _prefixes;
    private readonly DatabaseService _database;
    private readonly QuickAccessActionService _quickAccess;
    private readonly VerticalStackLayout _list = new() { Spacing = 10 };

    public StoryBuilderProjectsPage(StoryStripStore store, GridCutPresetStore presets,
        IAgentBatchFilePlatform files, AuthService auth, IPanelSaver panelSaver,
        HookPrefixService prefixes, DatabaseService database, QuickAccessActionService quickAccess)
    {
        _store = store; _presets = presets; _files = files; _auth = auth;
        _panelSaver = panelSaver; _prefixes = prefixes; _database = database;
        _quickAccess = quickAccess;
        Title = "Story Builder";
        var root = new Grid { Padding = 12, RowSpacing = 8,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        var header = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        header.Children.Add(MediaDialogs.Label("Story Builder", ThemeKey.PageText1, 22));
        var create = MediaDialogs.Button("+ New story", ThemeKey.SuccessButtonBackground);
        create.Clicked += async (_, _) => await RunAsync(NewAsync);
        header.Children.Add(create);
        root.Add(header, 0, 0);
        var scroll = new ScrollView { Content = _list };
        root.Add(scroll, 0, 1);
        Content = root;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RunAsync(RefreshAsync);
    }

    private async Task NewAsync()
    {
        string? name = await MediaDialogs.TextAsync(this, "New story", "Untitled story");
        if (name == null) return;
        var project = await _store.CreateAsync(_auth.CurrentUsername,
            name.Length == 0 ? "Untitled story" : name);
        await OpenAsync(project);
    }

    private async Task OpenAsync(StoryStripProject project)
    {
        var active = project.Strips.FirstOrDefault(strip => strip.Id == project.ActiveStripId);
        if (active != null && _store.ApplyLastQuotaChoice(project, active))
            await _store.SaveAsync(project);
        await Navigation.PushAsync(new StoryBuilderProjectPage(project, _store, _presets,
            _files, _panelSaver, _prefixes, _database, _quickAccess));
    }

    private async Task RefreshAsync()
    {
        var projects = await _store.ListAsync(_auth.CurrentUsername);
        _list.Children.Clear();
        if (projects.Count == 0)
            _list.Children.Add(MediaDialogs.Label("No stories yet. Create one to import frames.", ThemeKey.PageText2));
        foreach (var project in projects)
        {
            var card = (new Frame { Padding = 10, CornerRadius = 8, HasShadow = false })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
            var content = new VerticalStackLayout { Spacing = 6 };
            content.Children.Add(MediaDialogs.Label(project.Name, ThemeKey.CardText1, 17));
            content.Children.Add(MediaDialogs.Label(
                $"{project.Strips.Count} strips · {project.Frames.Count} frames · edited {project.UpdatedUtc.ToLocalTime():g}",
                ThemeKey.CardText2, 12));
            if (project.Notes.Length > 0)
                content.Children.Add(MediaDialogs.Label(project.Notes, ThemeKey.CardText2));
            var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            void Add(string text, Func<Task> action, ThemeKey color = ThemeKey.SecondaryButtonBackground)
            {
                var button = MediaDialogs.Button(text, color);
                button.Clicked += async (_, _) => await RunAsync(action);
                actions.Children.Add(button);
            }
            Add("Open", () => OpenAsync(project), ThemeKey.SuccessButtonBackground);
            Add("Rename", async () =>
            {
                string? value = await MediaDialogs.TextAsync(this, "Rename story", project.Name);
                if (string.IsNullOrWhiteSpace(value)) return;
                project.Name = value; await _store.SaveAsync(project); await RefreshAsync();
            });
            Add("Notes", async () =>
            {
                string? value = await MediaDialogs.TextAsync(this, "Story notes", project.Notes, true);
                if (value == null) return;
                project.Notes = value; await _store.SaveAsync(project); await RefreshAsync();
            });
            Add("Duplicate", async () => { await _store.DuplicateAsync(project); await RefreshAsync(); });
            Add("Delete", async () =>
            {
                if (!await MediaDialogs.ConfirmAsync(this, "Delete story",
                    $"Delete {project.Name} and its local images?", "Delete")) return;
                await _store.DeleteAsync(project); await RefreshAsync();
            }, ThemeKey.ErrorButtonBackground);
            content.Children.Add(actions);
            card.Content = content;
            _list.Children.Add(card);
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { await MediaDialogs.NoticeAsync(this, "Story Builder", ex.Message); }
    }
}
