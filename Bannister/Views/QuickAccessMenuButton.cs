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

    private static Frame TappableActionFrame(string title, string? secondary,
        ThemeKey background, ThemeKey textColor)
    {
        var name = Label(title);
        name.LineBreakMode = LineBreakMode.CharacterWrap;
        name.HorizontalTextAlignment = TextAlignment.Center;
        name.VerticalTextAlignment = TextAlignment.Center;
        name.ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, textColor);
        View content = name;
        if (secondary != null)
        {
            var detail = Label(secondary);
            detail.FontSize = 12;
            detail.HorizontalTextAlignment = TextAlignment.Center;
            detail.ThemeColor(Microsoft.Maui.Controls.Label.TextColorProperty, textColor);
            content = new VerticalStackLayout { Spacing = 2, Children = { name, detail } };
        }
        return (new Frame { Padding = new Thickness(10, 8), MinimumHeightRequest = 40,
            CornerRadius = 8, HasShadow = false, HorizontalOptions = LayoutOptions.Fill,
            Content = content })
            .ThemeColor(VisualElement.BackgroundColorProperty, background)
            .ThemeColor(Frame.BorderColorProperty, background);
    }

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
                await run();
                await ReloadAsync();
                ShowTopLevel();
            };
            target.Children.Add(button);
        }
        async Task ReloadAsync()
        {
            actions = await service.GetAllAsync(username);
            categories = await service.GetCategoriesAsync(username);
            links = await service.GetCategoryLinksAsync(username);
            validRecentIds = RecentIds(username).Where(id => actions.Any(action => action.Id == id)).ToList();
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
            var closeEditor = Button("← Back", ThemeKey.NeutralButtonBackground);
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
                new ColumnDefinition(new GridLength(72)),
                new ColumnDefinition(new GridLength(44))
            }, ColumnSpacing = 6 };
            var run = TappableActionFrame(action.Title, null, background, textColor);
            var runTap = new TapGestureRecognizer();
            runTap.Tapped += async (_, _) =>
            {
                if (action.ActionType == "prompt_wrap" ||
                    action.ActionType == "open_video" && !File.Exists(action.FilePath))
                {
                    try { RecordUsage(action); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Quick Access recent history: {ex}"); }
                    await ExecuteAsync(page, service, action);
                    return;
                }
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
            var more = Button("\u22EE", ThemeKey.NeutralButtonBackground);
            more.WidthRequest = 44;
            more.FontSize = 20;
            more.Padding = new Thickness(0);
            more.Clicked += async (_, _) =>
            {
                string? choice = service.IsReadOnly
                    ? await MediaDialogs.ChooseAsync(page, action.Title,
                        "This device is view only.", "Categories")
                    : await MediaDialogs.ChooseAsync(page, action.Title,
                        "Choose an action.", "Edit", "Duplicate", "Categories",
                        action.IsFavorite ? "Remove favorite" : "Add favorite", "Delete");
                if (choice == null) return;
                switch (choice)
                {
                    case "Edit":
                        await QuickAccessActionManager.EditAsync(page, service, username, action);
                        break;
                    case "Duplicate":
                        await service.DuplicateAsync(username, action.Id);
                        break;
                    case "Categories":
                        await EditCategoriesAsync(action);
                        break;
                    case "Remove favorite":
                    case "Add favorite":
                        await service.SetFavoriteAsync(username, action.Id,
                            choice == "Add favorite");
                        break;
                    case "Delete":
                        if (await QuickAccessActionManager.ConfirmDeleteAsync(page, action.Title))
                            await service.DeleteAsync(action.Id);
                        break;
                }
                await ReloadAsync();
                refresh();
            };
            Grid.SetColumn(more, 3);
            row.Children.Add(more);
            return row;
        }
        void ShowActions(int? categoryId, string title, string initialSearch = "")
        {
            list.Children.Clear();
            var back = Button("← Back", ThemeKey.NeutralButtonBackground);
            back.Clicked += (_, _) => ShowCategories();
            list.Children.Add(back);
            var search = (new Entry { Placeholder = "Search prompts by name", Text = initialSearch })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
                .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);
            var add = Button("+ Add action here", ThemeKey.SuccessButtonBackground);
            add.Clicked += async (_, _) =>
            {
                string query = (search.Text ?? "").ReplaceLineEndings("\n");
                await AddAsync(page, service, username, categoryId);
                await ReloadAsync();
                ShowActions(categoryId, title, query);
            };
            add.IsVisible = !service.IsReadOnly;
            list.Children.Add(add);
            list.Children.Add(Label(title));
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
            var spots = Button("In-between spots");
            spots.Clicked += async (_, _) =>
            {
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult(() => page.Navigation.PushAsync(new InBetweenSpotsPage(username)));
            };
            list.Children.Add(spots);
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
        var cancel = Button("← Back", ThemeKey.NeutralButtonBackground);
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
        var cancel = Button("← Back", ThemeKey.NeutralButtonBackground);
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(page, body, cancel, Label(title), 560, 600);
        return await done.Task;
    }

    private static async Task<QuickAccessAction?> PickExistingAsync(ModeThemedPage page,
        QuickAccessActionService service, string username, int? initialCategoryId)
    {
        var choices = await service.GetAllAsync(username);
        var categories = await service.GetCategoriesAsync(username);
        var links = await service.GetCategoryLinksAsync(username);
        var categoryIds = new List<int?> { null };
        categoryIds.AddRange(categories.Select(category => (int?)category.Id));
        categoryIds.Add(0);
        int initialIndex = categoryIds.IndexOf(initialCategoryId);
        var done = new TaskCompletionSource<QuickAccessAction?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var header = new VerticalStackLayout { Spacing = 5,
            Children = { Label("Copy from existing"), Label("Category") } };
        var filter = (new Picker { Title = "Category",
            ItemsSource = new[] { "All" }.Concat(categories.Select(category => category.Name))
                .Append("Uncategorised").ToList(),
            SelectedIndex = initialIndex >= 0 ? initialIndex : 0 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        var search = (new Entry { Placeholder = "Search existing actions" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);
        header.Children.Add(filter);
        header.Children.Add(Label("Search by name"));
        header.Children.Add(search);
        var results = new VerticalStackLayout { Spacing = 5 };
        ViewportPopupHandle? popup = null;
        void Refresh()
        {
            results.Children.Clear();
            string query = (search.Text ?? "").ReplaceLineEndings(" ").Trim();
            int? categoryId = filter.SelectedIndex >= 0 && filter.SelectedIndex < categoryIds.Count
                ? categoryIds[filter.SelectedIndex] : null;
            foreach (var action in choices.Where(item =>
                item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                (categoryId == null || categoryId == 0 &&
                    (links.GetValueOrDefault(item.Id)?.Count ?? 0) == 0 ||
                    categoryId > 0 && links.GetValueOrDefault(item.Id)?.Contains(categoryId.Value) == true)))
            {
                var selected = action;
                var row = TappableActionFrame(action.Title, action.ActionType,
                    ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) =>
                {
                    if (popup != null) await popup.CloseAsync();
                    done.TrySetResult(selected);
                };
                row.GestureRecognizers.Add(tap);
                results.Children.Add(row);
            }
            if (results.Children.Count == 0) results.Children.Add(Label("No matching actions."));
        }
        search.TextChanged += (_, _) => Refresh();
        filter.SelectedIndexChanged += (_, _) => Refresh();
        Refresh();
        var back = Button("← Back", ThemeKey.NeutralButtonBackground);
        back.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(page, results, back, header, 600, 650);
        return await done.Task;
    }

    private static async Task AddAsync(ModeThemedPage page, QuickAccessActionService service,
        string username, int? initialCategoryId = null)
    {
        if (service.IsReadOnly) { ReadOnlyModeNotifier.ShowBlockedWriteMessage(); return; }
        string[] types = ["Open video", "Prompt wrap (prefix)", "Prompt wrap (suffix)", "Copy to clipboard"];
        var body = new VerticalStackLayout { Spacing = 7 };
        var title = (new Entry { Placeholder = "Action name" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
        var kind = (new Picker { Title = "Action type", ItemsSource = types, SelectedIndex = 3 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        var prompt = (new Editor { Placeholder = "Prompt or clipboard text", AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 160 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText);
        var videoPath = (new Entry { Placeholder = "Video file path" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
        var pickVideo = Button("Pick video…");
        pickVideo.Clicked += async (_, _) =>
        {
            var fileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                [DevicePlatform.WinUI] = [".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".m4v"],
                [DevicePlatform.Android] = ["video/*"],
                [DevicePlatform.iOS] = ["public.movie"]
            });
            var file = await FilePicker.Default.PickAsync(new PickOptions
                { PickerTitle = "Pick video file", FileTypes = fileTypes });
            if (file != null) videoPath.Text = file.FullPath;
        };
        void UpdateType()
        {
            bool video = kind.SelectedIndex == 0;
            prompt.IsVisible = !video;
            videoPath.IsVisible = video;
            pickVideo.IsVisible = video;
        }
        kind.SelectedIndexChanged += (_, _) => UpdateType();
        body.Children.Add(Label("Name"));
        body.Children.Add(title);
        var categoryChecks = new List<(int Id, CheckBox Box)>();
        var copy = Button("Copy from existing…");
        copy.Clicked += async (_, _) =>
        {
            var source = await PickExistingAsync(page, service, username, initialCategoryId);
            if (source == null) return;
            title.Text = source.Title + " copy";
            kind.SelectedIndex = source.ActionType switch
            {
                "open_video" => 0,
                "prompt_wrap" when source.PromptType == "suffix" => 2,
                "prompt_wrap" => 1,
                _ => 3
            };
            prompt.Text = source.PromptText;
            videoPath.Text = source.FilePath;
            var sourceLinks = await service.GetCategoryLinksAsync(username);
            foreach (var check in categoryChecks)
                check.Box.IsChecked = check.Id == initialCategoryId ||
                    sourceLinks.GetValueOrDefault(source.Id)?.Contains(check.Id) == true;
        };
        body.Children.Add(copy);
        body.Children.Add(Label("Type"));
        body.Children.Add(kind);
        body.Children.Add(prompt);
        body.Children.Add(videoPath);
        body.Children.Add(pickVideo);
        UpdateType();
        body.Children.Add(Label("Categories"));
        var checklist = new VerticalStackLayout { Spacing = 3 };
        void AddCategory(QuickAccessCategory category, bool selected)
        {
            var box = (new CheckBox { IsChecked = selected })
                .ThemeColor(CheckBox.ColorProperty, ThemeKey.ButtonPrimaryBackground);
            checklist.Children.Add(new HorizontalStackLayout { Spacing = 4,
                Children = { box, Label(category.Name) } });
            categoryChecks.Add((category.Id, box));
        }
        foreach (var category in await service.GetCategoriesAsync(username))
            AddCategory(category, initialCategoryId > 0 && category.Id == initialCategoryId);
        body.Children.Add(checklist);
        var newName = (new Entry { Placeholder = "New category name" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText);
        var newCategory = Button("+ New category");
        newCategory.Clicked += async (_, _) =>
        {
            string name = (newName.Text ?? "").ReplaceLineEndings(" ").Trim();
            if (name.Length == 0) return;
            var categories = await service.GetCategoriesAsync(username);
            int id = categories.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))?.Id
                ?? await service.CreateCategoryAsync(username, name);
            if (id > 0)
            {
                var existing = categoryChecks.FirstOrDefault(item => item.Id == id);
                if (existing.Box != null) existing.Box.IsChecked = true;
                else
                {
                    var category = (await service.GetCategoriesAsync(username)).First(item => item.Id == id);
                    AddCategory(category, true);
                }
                newName.Text = "";
            }
        };
        body.Children.Add(newName);
        body.Children.Add(newCategory);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var back = Button("← Back", ThemeKey.NeutralButtonBackground);
        var save = Button("Save", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(back);
        footer.Children.Add(save);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        back.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult();
        };
        save.Clicked += async (_, _) =>
        {
            string name = (title.Text ?? "").ReplaceLineEndings(" ").Trim();
            string content = (prompt.Text ?? "").ReplaceLineEndings("\n").Trim();
            string path = (videoPath.Text ?? "").ReplaceLineEndings(" ").Trim();
            if (name.Length == 0) { await NoticeAsync(page, "Name required", "Enter an action name."); return; }
            bool video = kind.SelectedIndex == 0;
            if (video && !File.Exists(path))
            { await NoticeAsync(page, "File not found", "Pick an existing video file."); return; }
            if (!video && content.Length == 0)
            { await NoticeAsync(page, "Text required", "Enter the action text."); return; }
            save.IsEnabled = false;
            try
            {
                string actionType = video ? "open_video" : kind.SelectedIndex is 1 or 2
                    ? "prompt_wrap" : "copy_to_clipboard";
                string? promptType = kind.SelectedIndex == 1 ? "prefix" : kind.SelectedIndex == 2 ? "suffix" : null;
                int created = await service.CreateAsync(username, name, actionType, video ? path : "",
                    promptType, video ? "" : content);
                if (created > 0)
                    await service.SetActionCategoriesAsync(username, created,
                        categoryChecks.Where(item => item.Box.IsChecked).Select(item => item.Id));
                if (popup != null) await popup.CloseAsync();
                done.TrySetResult();
            }
            finally { save.IsEnabled = true; }
        };
        popup = ViewportPopup.Show(page, body, footer, Label("Add quick access action"), 650, 740);
        await done.Task;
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

    internal static Task ExecuteLinkedAsync(ModeThemedPage page, QuickAccessActionService service, QuickAccessAction action) =>
        ExecuteAsync(page, service, action);

    private static async Task WrapAsync(ModeThemedPage page, QuickAccessAction action)
    {
        string key = $"prompt_wrap_last_input_{action.Username}_{action.Id}";
        string last = DeviceLocalTextStore.Get(key);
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
        var close = Button("← Back", ThemeKey.NeutralButtonBackground);
        var copy = Button("Wrap and Copy", ThemeKey.SuccessButtonBackground);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        copy.Clicked += async (_, _) =>
        {
            string text = (input.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (text.Length == 0) { await NoticeAsync(page, "Nothing to wrap", "Paste or type something first."); return; }
            DeviceLocalTextStore.Set(key, text);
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
