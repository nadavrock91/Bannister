using System.Text.Json;
using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

// Reusable Quick Access entry point. Its caller supplies only the hosting page and user.
internal static class QuickAccessMenuButton
{
    private const int RecentLimit = 10;
    private static string RecentKey(string username) => $"quick_access_recent_{username}";

    private static List<int> RecentIds(string username)
    {
        try
        {
            return (JsonSerializer.Deserialize<List<int>>(Preferences.Default.Get(RecentKey(username), "[]")) ?? [])
                .Where(id => id > 0).Distinct().Take(RecentLimit).ToList();
        }
        catch (JsonException) { return []; }
    }

    private static void RecordUsage(QuickAccessAction action)
    {
        var recent = RecentIds(action.Username);
        recent.Remove(action.Id);
        recent.Insert(0, action.Id);
        Preferences.Default.Set(RecentKey(action.Username),
            JsonSerializer.Serialize(recent.Take(RecentLimit).ToList()));
    }

    private static Button Button(string text, ThemeKey color = ThemeKey.SecondaryButtonBackground,
        ThemeKey? textColor = null) =>
        (new Button { Text = text, MinimumHeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, color)
        .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty,
            textColor ?? (color == ThemeKey.NeutralButtonBackground ? ThemeKey.NeutralButtonText : ThemeKey.ButtonPrimaryText));

    private static Label Label(string text) =>
        (new Label { Text = text, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, ThemeKey.CardText1);

    public static Button Create(ModeThemedPage page, QuickAccessActionService service, Func<string> username)
    {
        var button = (new Button
        {
            Text = "⋮", FontSize = 24, FontAttributes = FontAttributes.Bold,
            CornerRadius = 22, WidthRequest = 44, HeightRequest = 44,
            Padding = new Thickness(0), VerticalOptions = LayoutOptions.Center
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningButtonBackground)
            .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) =>
        {
            try { await ShowAsync(page, service, username()); }
            catch (Exception ex) { await NoticeAsync(page, "Quick Access", ex.Message); }
        };
        return button;
    }

    private static async Task ShowAsync(ModeThemedPage page, QuickAccessActionService service, string username)
    {
        var actions = await service.GetAllAsync(username);
        var recentIds = RecentIds(username);
        var validRecentIds = recentIds.Where(id => actions.Any(action => action.Id == id)).ToList();
        if (validRecentIds.Count != recentIds.Count)
            Preferences.Default.Set(RecentKey(username), JsonSerializer.Serialize(validRecentIds));
        var categories = await service.GetCategoriesAsync(username);
        var links = await service.GetCategoryLinksAsync(username);
        var list = new VerticalStackLayout { Spacing = 6 };
        var done = new TaskCompletionSource<Func<Task>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        void AddAction(VerticalStackLayout target, string name, Func<Task> run)
        {
            var button = Button(name);
            button.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(run);
            };
            target.Children.Add(button);
        }
        async Task EditCategoriesAsync(QuickAccessAction action)
        {
            var selected = new HashSet<int>(links.GetValueOrDefault(action.Id) ?? []);
            var checklist = new VerticalStackLayout { Spacing = 4 };
            bool saving = false;
            Button? doneButton = null;
            void AddCategory(QuickAccessCategory category)
            {
                var box = (new CheckBox { IsChecked = selected.Contains(category.Id),
                    IsEnabled = !service.IsReadOnly })
                    .ThemeColor(CheckBox.ColorProperty, ThemeKey.ButtonPrimaryBackground);
                bool updating = false;
                box.CheckedChanged += async (_, args) =>
                {
                    if (service.IsReadOnly || updating) return;
                    updating = true;
                    if (saving)
                    {
                        box.IsChecked = selected.Contains(category.Id);
                        updating = false;
                        return;
                    }
                    saving = true;
                    if (doneButton != null) doneButton.IsEnabled = false;
                    box.IsEnabled = false;
                    var updated = new HashSet<int>(selected);
                    if (args.Value) updated.Add(category.Id);
                    else updated.Remove(category.Id);
                    try
                    {
                        if (await service.SetActionCategoriesAsync(username, action.Id, updated))
                        {
                            selected = updated;
                            if (selected.Count == 0) links.Remove(action.Id);
                            else links[action.Id] = new HashSet<int>(selected);
                        }
                        else box.IsChecked = selected.Contains(category.Id);
                    }
                    catch (Exception ex)
                    {
                        box.IsChecked = selected.Contains(category.Id);
                        await NoticeAsync(page, "Categories", ex.Message);
                    }
                    finally
                    {
                        box.IsEnabled = true;
                        updating = false;
                        saving = false;
                        if (doneButton != null) doneButton.IsEnabled = true;
                    }
                };
                checklist.Children.Add(new HorizontalStackLayout { Spacing = 4,
                    Children = { box, Label(category.Name) } });
            }
            foreach (var category in categories) AddCategory(category);
            if (categories.Count == 0) checklist.Children.Add(Label("No categories yet."));
            var body = new VerticalStackLayout { Spacing = 8,
                Children = { checklist } };
            if (service.IsReadOnly) body.Children.Insert(0, Label("View only on this device."));
            else
            {
                var add = Button("+ New category");
                var entry = (new Entry { Placeholder = "Category name", IsVisible = false })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                    .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
                    .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);
                var create = Button("Add", ThemeKey.SuccessButtonBackground);
                create.IsVisible = false;
                add.Clicked += (_, _) => { entry.IsVisible = true; create.IsVisible = true; entry.Focus(); };
                create.Clicked += async (_, _) =>
                {
                    string name = (entry.Text ?? "").ReplaceLineEndings(" ").Trim();
                    if (name.Length == 0 || saving) return;
                    saving = true;
                    if (doneButton != null) doneButton.IsEnabled = false;
                    create.IsEnabled = false;
                    try
                    {
                        int id = await service.CreateCategoryAsync(username, name);
                        if (id == 0) { await NoticeAsync(page, "Category", "That category already exists."); return; }
                        var category = (await service.GetCategoriesAsync(username)).First(item => item.Id == id);
                        categories.Add(category);
                        var updated = new HashSet<int>(selected) { id };
                        if (await service.SetActionCategoriesAsync(username, action.Id, updated))
                        {
                            selected = updated;
                            links[action.Id] = new HashSet<int>(selected);
                        }
                        AddCategory(category);
                        entry.Text = "";
                        entry.IsVisible = false;
                        create.IsVisible = false;
                    }
                    catch (Exception ex) { await NoticeAsync(page, "Category", ex.Message); }
                    finally
                    {
                        create.IsEnabled = true;
                        saving = false;
                        if (doneButton != null) doneButton.IsEnabled = true;
                    }
                };
                body.Children.Add(add);
                body.Children.Add(entry);
                body.Children.Add(create);
            }
            var doneEditing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ViewportPopupHandle? editor = null;
            var closeEditor = Button("Done", ThemeKey.NeutralButtonBackground);
            doneButton = closeEditor;
            closeEditor.Clicked += async (_, _) =>
            {
                if (editor != null) await editor.CloseAsync();
                doneEditing.TrySetResult();
            };
            editor = ViewportPopup.Show(page, body, closeEditor,
                Label($"Categories for {action.Title}"), 480, 560);
            await doneEditing.Task;
            categories = await service.GetCategoriesAsync(username);
            links = await service.GetCategoryLinksAsync(username);
        }
        Grid ActionRow(QuickAccessAction action, Action refresh,
            ThemeKey background = ThemeKey.SecondaryButtonBackground,
            ThemeKey textColor = ThemeKey.ButtonPrimaryText)
        {
            var row = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto) },
                ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(48)),
                new ColumnDefinition(new GridLength(72))
            }, ColumnSpacing = 6 };
            var title = Label(action.Title);
            title.LineBreakMode = LineBreakMode.CharacterWrap;
            title.HorizontalTextAlignment = TextAlignment.Center;
            title.VerticalTextAlignment = TextAlignment.Center;
            var run = (new Frame { Padding = new Thickness(10, 8),
                MinimumHeightRequest = 40, CornerRadius = 8, HasShadow = false,
                HorizontalOptions = LayoutOptions.Fill, Content = title })
                .ThemeColor(VisualElement.BackgroundColorProperty, background)
                .ThemeColor(Frame.BorderColorProperty, background);
            title.ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty,
                textColor);
            var runTap = new TapGestureRecognizer();
            runTap.Tapped += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(async () =>
                {
                    try { RecordUsage(action); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Quick Access recent history: {ex}"); }
                    await ExecuteAsync(page, service, action);
                });
            };
            run.GestureRecognizers.Add(runTap);
            row.Children.Add(run);
            var star = Button(action.IsFavorite ? "★" : "☆", ThemeKey.NeutralButtonBackground);
            star.IsEnabled = !service.IsReadOnly;
            star.WidthRequest = 48;
            star.Padding = new Thickness(8, 0);
            star.Clicked += async (_, _) =>
            {
                star.IsEnabled = false;
                try
                {
                    bool next = !action.IsFavorite;
                    if (await service.SetFavoriteAsync(username, action.Id, next))
                    { action.IsFavorite = next; refresh(); }
                }
                catch (Exception ex) { await NoticeAsync(page, "Favorites", ex.Message); }
                finally { star.IsEnabled = !service.IsReadOnly; }
            };
            Grid.SetColumn(star, 1);
            row.Children.Add(star);
            int count = links.GetValueOrDefault(action.Id)?.Count ?? 0;
            var tag = Button(count == 0 ? "\U0001F3F7 \u2013" : $"\U0001F3F7 {count}",
                ThemeKey.NeutralButtonBackground);
            tag.WidthRequest = 72;
            tag.FontSize = 13;
            tag.Padding = new Thickness(8, 0);
            tag.Clicked += async (_, _) =>
            {
                await EditCategoriesAsync(action);
                refresh();
            };
            Grid.SetColumn(tag, 2);
            row.Children.Add(tag);
            return row;
        }
        void ShowActions(int? categoryId, string title)
        {
            list.Children.Clear();
            var back = Button("← Categories", ThemeKey.NeutralButtonBackground);
            back.Clicked += (_, _) => ShowCategories();
            list.Children.Add(back);
            list.Children.Add(Label(title));
            var search = (new Entry { Placeholder = "Search prompts by name" })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
                .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);
            list.Children.Add(search);
            var matches = new VerticalStackLayout { Spacing = 6 };
            list.Children.Add(matches);
            void Refresh()
            {
                matches.Children.Clear();
                string query = (search.Text ?? "").ReplaceLineEndings("\n").Trim();
                var visible = actions.Where(action =>
                    categoryId == null ||
                    (categoryId == 0 && !links.ContainsKey(action.Id)) ||
                    (categoryId > 0 && links.GetValueOrDefault(action.Id)?.Contains(categoryId.Value) == true));
                if (query.Length > 0)
                    visible = visible.Where(action => action.Title.Contains(query, StringComparison.OrdinalIgnoreCase));
                foreach (var action in visible)
                    matches.Children.Add(ActionRow(action, Refresh));
                if (matches.Children.Count == 0) matches.Children.Add(Label("No matching actions."));
            }
            search.TextChanged += (_, _) => Refresh();
            Refresh();
        }
        void ShowCategories()
        {
            list.Children.Clear();
            var back = Button("← Back", ThemeKey.NeutralButtonBackground);
            back.Clicked += (_, _) => ShowTopLevel();
            list.Children.Add(back);
            foreach (var category in categories)
            {
                int id = category.Id;
                int count = actions.Count(action =>
                    (action.ActionType is "copy_to_clipboard" or "prompt_wrap") &&
                    links.GetValueOrDefault(action.Id)?.Contains(id) == true);
                var button = Button($"{category.Name} · {count} prompts",
                    ThemeKey.CategoryNavigationBackground, ThemeKey.CategoryNavigationText);
                button.Clicked += (_, _) => ShowActions(id, category.Name);
                list.Children.Add(button);
            }
            int uncategorized = actions.Count(action => !links.ContainsKey(action.Id));
            if (uncategorized > 0)
            {
                var button = Button($"Uncategorized · {uncategorized}",
                    ThemeKey.CategoryNavigationBackground, ThemeKey.CategoryNavigationText);
                button.Clicked += (_, _) => ShowActions(0, "Uncategorized");
                list.Children.Add(button);
            }
            var all = Button($"All · {actions.Count}",
                ThemeKey.CategoryNavigationBackground, ThemeKey.CategoryNavigationText);
            all.Clicked += (_, _) => ShowActions(null, "All actions");
            list.Children.Add(all);
        }
        void ShowFavorites()
        {
            list.Children.Clear();
            var back = Button("← Back", ThemeKey.NeutralButtonBackground);
            back.Clicked += (_, _) => ShowTopLevel();
            list.Children.Add(back);
            var favorites = actions.Where(action => action.IsFavorite).ToList();
            if (favorites.Count == 0) list.Children.Add(Label("No favorite actions yet."));
            foreach (var action in favorites)
                list.Children.Add(ActionRow(action, ShowFavorites,
                    ThemeKey.FavoriteActionBackground, ThemeKey.FavoriteActionText));
        }
        void ShowTopLevel()
        {
            list.Children.Clear();
            AddAction(list, "➕ Add new quick access action", () => AddAsync(page, service, username));
            AddAction(list, "⚙️ Manage actions and categories",
                () => QuickAccessActionManager.ShowAsync(page, service, username));
            if (validRecentIds.Count > 0)
            {
                list.Children.Add(Label("Recent"));
                foreach (int id in validRecentIds)
                {
                    var action = actions.First(item => item.Id == id);
                    list.Children.Add(ActionRow(action, ShowTopLevel,
                        ThemeKey.RecentActionBackground, ThemeKey.RecentActionText));
                }
            }
            var favoriteButton = Button($"Favorites · {actions.Count(action => action.IsFavorite)}",
                ThemeKey.CategoryNavigationBackground, ThemeKey.CategoryNavigationText);
            favoriteButton.Clicked += (_, _) => ShowFavorites();
            list.Children.Add(favoriteButton);
            var categoriesButton = Button($"Categories · {categories.Count}",
                ThemeKey.CategoryNavigationBackground, ThemeKey.CategoryNavigationText);
            categoriesButton.Clicked += (_, _) => ShowCategories();
            list.Children.Add(categoriesButton);
        }
        ShowTopLevel();
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(page, list, cancel, Label("Quick Access"), 560, 700);
        var selected = await done.Task;
        if (selected != null) await selected();
    }

    private static async Task<string?> ChooseAsync(ModeThemedPage page, string title, params string[] choices)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 6 };
        ViewportPopupHandle? popup = null;
        foreach (var choice in choices)
        {
            var button = Button(choice);
            button.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(choice);
            };
            body.Children.Add(button);
        }
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(page, body, cancel, Label(title), 560, 600);
        return await done.Task;
    }

    private static async Task<string?> InputAsync(ModeThemedPage page, string title, string hint, bool multiline)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Label(hint));
        InputView input;
        if (multiline)
            input = new Editor { AutoSize = EditorAutoSizeOption.Disabled, HeightRequest = 260,
                Placeholder = "Paste or type text here" };
        else
            input = new Entry { Placeholder = "Name" };
        input.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        body.Children.Add(input);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = Button("Cancel", ThemeKey.NeutralButtonBackground);
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        save.Clicked += async (_, _) =>
        {
            string value = (input.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(value);
        };
        footer.Children.Add(cancel); footer.Children.Add(save);
        popup = ViewportPopup.Show(page, body, footer, Label(title), 600, multiline ? 580 : 300);
        return await done.Task;
    }

    private static async Task AddAsync(ModeThemedPage page, QuickAccessActionService service, string username)
    {
        if (service.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        string? kind = await ChooseAsync(page, "Action type", "Open video", "Prompt wrap (prefix)",
            "Prompt wrap (suffix)", "Copy to clipboard");
        if (kind == null) return;
        string? title = await InputAsync(page, "Action title", "Give this action a display name:", false);
        if (string.IsNullOrWhiteSpace(title)) return;
        if (kind == "Open video")
        {
            var types = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                [DevicePlatform.WinUI] = [".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".m4v"],
                [DevicePlatform.Android] = ["video/*"],
                [DevicePlatform.iOS] = ["public.movie"]
            });
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Pick video file", FileTypes = types });
            if (file == null) return;
            if (!File.Exists(file.FullPath)) { await NoticeAsync(page, "File not found", "That file does not exist."); return; }
            await service.CreateAsync(username, title, "open_video", file.FullPath);
        }
        else
        {
            bool wrap = kind.StartsWith("Prompt wrap", StringComparison.Ordinal);
            string? prompt = await InputAsync(page, wrap ? "Fixed prompt text" : "Clipboard text",
                wrap ? "Enter the text to add before or after pasted content:" : "Enter the text to copy when tapped:", true);
            if (string.IsNullOrWhiteSpace(prompt)) return;
            await service.CreateAsync(username, title, wrap ? "prompt_wrap" : "copy_to_clipboard", "",
                kind == "Prompt wrap (prefix)" ? "prefix" : kind == "Prompt wrap (suffix)" ? "suffix" : null, prompt);
        }
        await NoticeAsync(page, "Added", $"Quick access action '{title}' saved.");
    }

    private static async Task ExecuteAsync(ModeThemedPage page, QuickAccessActionService service, QuickAccessAction action)
    {
        if (action.ActionType == "copy_to_clipboard")
        {
            if (string.IsNullOrWhiteSpace(action.PromptText))
                await NoticeAsync(page, "Action broken", "This copy action has no text. Delete and recreate it.");
            else await ClipboardFeedback.CopyAsync(page, action.PromptText);
        }
        else if (action.ActionType == "prompt_wrap")
        {
            if (string.IsNullOrWhiteSpace(action.PromptText))
                await NoticeAsync(page, "Action broken", "This wrap action has no fixed prompt text. Delete and recreate it.");
            else await WrapAsync(page, action);
        }
        else if (action.ActionType == "open_video")
        {
            if (!File.Exists(action.FilePath))
            {
                string? choice = await ChooseAsync(page, $"The file for '{action.Title}' is missing. Delete this action?", "Delete", "Keep");
                if (choice == "Delete") await service.DeleteAsync(action.Id);
                return;
            }
            try { await Launcher.OpenAsync(new OpenFileRequest(action.Title, new ReadOnlyFile(action.FilePath))); }
            catch (Exception ex) { await NoticeAsync(page, "Open failed", ex.Message); }
        }
        else await NoticeAsync(page, "Unsupported action", $"Action type '{action.ActionType}' is not supported.");
    }

    private static async Task WrapAsync(ModeThemedPage page, QuickAccessAction action)
    {
        string key = $"prompt_wrap_last_input_{action.Username}_{action.Id}";
        string last = Preferences.Default.Get(key, "");
        var input = (new Editor { AutoSize = EditorAutoSizeOption.Disabled, HeightRequest = 220,
            Placeholder = "Paste content to wrap here" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText);
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Label($"Fixed {action.PromptType}: {action.PromptText}"));
        body.Children.Add(input);
        var tools = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var paste = Button("Paste from Clipboard");
        paste.Clicked += async (_, _) =>
        {
            try { input.Text = await Clipboard.Default.GetTextAsync() ?? ""; }
            catch (Exception ex) { await NoticeAsync(page, "Paste failed", ex.Message); }
        };
        var clear = Button("Clear"); clear.Clicked += (_, _) => input.Text = "";
        var restore = Button("Restore Last"); restore.IsVisible = last.Length > 0;
        restore.Clicked += (_, _) => input.Text = last;
        tools.Children.Add(paste); tools.Children.Add(clear); tools.Children.Add(restore);
        body.Children.Add(tools);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var close = Button("Close", ThemeKey.NeutralButtonBackground);
        var copy = Button("Wrap and Copy", ThemeKey.SuccessButtonBackground);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        copy.Clicked += async (_, _) =>
        {
            string text = (input.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (text.Length == 0) { await NoticeAsync(page, "Nothing to wrap", "Paste or type something first."); return; }
            Preferences.Default.Set(key, text);
            string wrapped = action.PromptType == "prefix" ? $"{action.PromptText}\n\n{text}" : $"{text}\n\n{action.PromptText}";
            await ClipboardFeedback.CopyAsync(page, wrapped);
        };
        footer.Children.Add(close); footer.Children.Add(copy);
        popup = ViewportPopup.Show(page, body, footer, Label(action.Title), 600, 650);
        await done.Task;
    }

    private static async Task NoticeAsync(ModeThemedPage page, string title, string message)
    {
        var done = new TaskCompletionSource();
        var close = Button("OK", ThemeKey.NeutralButtonBackground);
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        popup = ViewportPopup.Show(page, Label(message), close, Label(title), 560, 400);
        await done.Task;
    }
}
