using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

// Shared management UI for Quick Access actions.
internal static class QuickAccessActionManager
{
    private static Label TextLabel(string text, int size = 13) =>
        (new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

    private static Button ActionButton(string text, ThemeKey background = ThemeKey.SecondaryButtonBackground) =>
        (new Button { Text = text, MinimumHeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Button.TextColorProperty, background == ThemeKey.NeutralButtonBackground
            ? ThemeKey.NeutralButtonText : ThemeKey.ButtonPrimaryText);

    public static async Task ShowAsync(ModeThemedPage page, QuickAccessActionService service, string username)
    {
        string sortPreferenceKey = "quick_access_manage_sort_" + username;
        string filterPreferenceKey = "quick_access_manage_category_" + username;
        int sortMode = Math.Clamp(Preferences.Default.Get(sortPreferenceKey, 0), 0, 2);
        int selectedCategoryId = Preferences.Default.Get(filterPreferenceKey, -1);
        var filterIds = new List<int>();
        bool updatingFilter = false;
        var sortPicker = (new Picker { Title = "Sort actions", WidthRequest = 155,
            ItemsSource = new[] { "A → Z", "Z → A", "Custom order" },
            SelectedIndex = sortMode })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        var filterPicker = (new Picker { Title = "Category", WidthRequest = 180 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Picker.TitleColorProperty, ThemeKey.InputText);
        var viewControls = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children =
            {
                new HorizontalStackLayout { Spacing = 5, Margin = new Thickness(0, 0, 12, 0),
                    Children = { TextLabel("Sort"), sortPicker } },
                new HorizontalStackLayout { Spacing = 5,
                    Children = { TextLabel("Category"), filterPicker } }
            } };
        var list = new VerticalStackLayout { Spacing = 7 };
        var categoryList = new VerticalStackLayout { Spacing = 6 };
        var addCategory = ActionButton("+ Category", ThemeKey.SuccessButtonBackground);
        var body = new VerticalStackLayout { Spacing = 8,
            Children = { TextLabel("Quick Access categories" , 16), addCategory,
                categoryList, TextLabel("Actions", 16), viewControls, list } };
        if (service.IsReadOnly) body.Children.Insert(0,
            TextLabel("View only on this device. Copy actions from the Quick Access menu."));
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        var close = ActionButton("← Back", ThemeKey.NeutralButtonBackground);
        close.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };

        async Task RefreshAsync()
        {
            list.Children.Clear();
            categoryList.Children.Clear();
            var categories = await service.GetCategoriesAsync(username);
            var links = await service.GetCategoryLinksAsync(username);
            updatingFilter = true;
            filterIds.Clear();
            filterIds.Add(-1);
            filterIds.AddRange(categories.Select(category => category.Id));
            filterIds.Add(0);
            filterPicker.ItemsSource = new[] { "All" }
                .Concat(categories.Select(category => category.Name))
                .Append("Uncategorised").ToList();
            if (!filterIds.Contains(selectedCategoryId))
            {
                selectedCategoryId = -1;
                Preferences.Default.Set(filterPreferenceKey, selectedCategoryId);
            }
            filterPicker.SelectedIndex = filterIds.IndexOf(selectedCategoryId);
            updatingFilter = false;
            for (int categoryIndex = 0; categoryIndex < categories.Count; categoryIndex++)
            {
                var category = categories[categoryIndex];
                var row = new VerticalStackLayout { Spacing = 3 };
                var categoryName = TextLabel(category.Name, 14);
                categoryName.LineBreakMode = LineBreakMode.CharacterWrap;
                row.Children.Add(categoryName);
                if (!service.IsReadOnly)
                {
                    var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                    var rename = ActionButton("Rename");
                    rename.WidthRequest = 88;
                    rename.Margin = new Thickness(0, 0, 4, 4);
                    rename.Clicked += async (_, _) =>
                    {
                        string? name = await MediaDialogs.TextAsync(page, "Rename category", category.Name,
                            cancelText: "← Back");
                        if (name != null) { await service.RenameCategoryAsync(username, category.Id, name); await RefreshAsync(); }
                    };
                    buttons.Children.Add(rename);
                    var up = ActionButton("↑");
                    up.WidthRequest = 44;
                    up.Margin = new Thickness(0, 0, 4, 4);
                    up.IsEnabled = categoryIndex > 0;
                    up.Clicked += async (_, _) => { await service.MoveCategoryAsync(username, category.Id, -1); await RefreshAsync(); };
                    buttons.Children.Add(up);
                    var down = ActionButton("↓");
                    down.WidthRequest = 44;
                    down.Margin = new Thickness(0, 0, 4, 4);
                    down.IsEnabled = categoryIndex < categories.Count - 1;
                    down.Clicked += async (_, _) => { await service.MoveCategoryAsync(username, category.Id, 1); await RefreshAsync(); };
                    buttons.Children.Add(down);
                    var deleteCategory = ActionButton("Delete", ThemeKey.ErrorButtonBackground);
                    deleteCategory.WidthRequest = 76;
                    deleteCategory.Margin = new Thickness(0, 0, 4, 4);
                    deleteCategory.Clicked += async (_, _) =>
                    {
                        if (!await MediaDialogs.ConfirmAsync(page, "Delete category",
                            $"Delete '{category.Name}'? Its actions will stay in Quick Access.", "Delete",
                            "← Back")) return;
                        await service.DeleteCategoryAsync(username, category.Id);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(deleteCategory);
                    row.Children.Add(buttons);
                }
                categoryList.Children.Add(row);
            }
            if (categories.Count == 0) categoryList.Children.Add(TextLabel("No categories yet."));
            var actions = await service.GetAllAsync(username);
            IEnumerable<QuickAccessAction> visible = selectedCategoryId switch
            {
                0 => actions.Where(action => links.GetValueOrDefault(action.Id)?.Count is null or 0),
                > 0 => actions.Where(action =>
                    links.GetValueOrDefault(action.Id)?.Contains(selectedCategoryId) == true),
                _ => actions
            };
            visible = sortMode switch
            {
                0 => visible.OrderBy(action => action.Title, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(action => action.SortOrder),
                1 => visible.OrderByDescending(action => action.Title, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(action => action.SortOrder),
                _ => visible
            };
            var displayed = visible.ToList();
            if (displayed.Count == 0) list.Children.Add(TextLabel(
                actions.Count == 0 ? "No Quick Access actions yet." : "No actions in this category."));
            foreach (var action in displayed)
            {
                int customIndex = actions.FindIndex(item => item.Id == action.Id);
                var row = (new Frame { Padding = 8, CornerRadius = 8, HasShadow = false })
                    .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                    .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator);
                var contents = new VerticalStackLayout { Spacing = 5 };
                var actionName = TextLabel($"{action.Title} ({action.ActionType})", 14);
                actionName.LineBreakMode = LineBreakMode.CharacterWrap;
                contents.Children.Add(actionName);
                var names = categories.Where(category =>
                    links.GetValueOrDefault(action.Id)?.Contains(category.Id) == true)
                    .Select(category => category.Name).ToList();
                var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                foreach (string name in names.Count == 0 ? ["Uncategorized"] : names)
                    chips.Children.Add((new Frame { Padding = new Thickness(7, 3), CornerRadius = 9,
                        HasShadow = false, Content = TextLabel(name, 12) })
                        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                        .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator));
                contents.Children.Add(chips);
                var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                var star = ActionButton(action.IsFavorite ? "★" : "☆", ThemeKey.NeutralButtonBackground);
                star.IsEnabled = !service.IsReadOnly;
                star.Clicked += async (_, _) =>
                {
                    if (await service.SetFavoriteAsync(username, action.Id, !action.IsFavorite))
                        await RefreshAsync();
                };
                buttons.Children.Add(star);
                if (!service.IsReadOnly)
                {
                    if (action.ActionType is "prompt_wrap" or "copy_to_clipboard")
                    {
                        var edit = ActionButton("Edit prompt / categories");
                        edit.Clicked += async (_, _) =>
                        {
                            await EditAsync(page, service, username, action);
                            await RefreshAsync();
                        };
                        buttons.Children.Add(edit);
                    }
                    else
                    {
                        var editCategories = ActionButton("Categories");
                        editCategories.Clicked += async (_, _) =>
                        {
                            await EditCategoriesAsync(page, service, username, action);
                            await RefreshAsync();
                        };
                        buttons.Children.Add(editCategories);
                    }
                    var duplicate = ActionButton("Duplicate");
                    duplicate.Clicked += async (_, _) =>
                    {
                        await service.DuplicateAsync(username, action.Id);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(duplicate);
                    if (sortMode == 2 && customIndex > 0)
                    {
                        var up = ActionButton("Move up");
                        up.Clicked += async (_, _) => { await service.MoveUpAsync(action.Id); await RefreshAsync(); };
                        buttons.Children.Add(up);
                    }
                    if (sortMode == 2 && customIndex < actions.Count - 1)
                    {
                        var down = ActionButton("Move down");
                        down.Clicked += async (_, _) => { await service.MoveDownAsync(action.Id); await RefreshAsync(); };
                        buttons.Children.Add(down);
                    }
                    var delete = ActionButton("Delete", ThemeKey.ErrorButtonBackground);
                    delete.Clicked += async (_, _) =>
                    {
                        if (!await ConfirmDeleteAsync(page, action.Title)) return;
                        await service.DeleteAsync(action.Id);
                        await RefreshAsync();
                    };
                    buttons.Children.Add(delete);
                }
                contents.Children.Add(buttons);
                row.Content = contents;
                list.Children.Add(row);
            }
        }

        sortPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (sortPicker.SelectedIndex < 0) return;
            sortMode = sortPicker.SelectedIndex;
            Preferences.Default.Set(sortPreferenceKey, sortMode);
            await RefreshAsync();
        };
        filterPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (updatingFilter || filterPicker.SelectedIndex < 0 ||
                filterPicker.SelectedIndex >= filterIds.Count) return;
            selectedCategoryId = filterIds[filterPicker.SelectedIndex];
            Preferences.Default.Set(filterPreferenceKey, selectedCategoryId);
            await RefreshAsync();
        };
        addCategory.IsVisible = !service.IsReadOnly;
        addCategory.Clicked += async (_, _) =>
        {
            string? name = await MediaDialogs.TextAsync(page, "Add category", "",
                cancelText: "← Back");
            if (name != null) { await service.CreateCategoryAsync(username, name); await RefreshAsync(); }
        };

        await RefreshAsync();
        popup = ViewportPopup.Show(page, body, close, TextLabel("Manage Quick Access actions", 18), 750, 760);
        await done.Task;
    }

    private static async Task EditAsync(ModeThemedPage page, QuickAccessActionService service,
        string username, QuickAccessAction action)
    {
        var (categorySelector, categoryChecks) = await CreateCategorySelectorAsync(service, username, action.Id);
        var title = (new Entry { Text = action.Title, Placeholder = "Action name" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Entry.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.InputText);
        var prompt = (new Editor { Text = action.PromptText, Placeholder = "Prompt text",
            MinimumHeightRequest = 220, AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);
        var body = new VerticalStackLayout { Spacing = 7,
            Children = { TextLabel("Name"), title, TextLabel("Prompt text"), prompt,
                TextLabel("Categories"), categorySelector } };
        var favorite = (new CheckBox { IsChecked = action.IsFavorite })
            .ThemeColor(CheckBox.ColorProperty, ThemeKey.ButtonPrimaryBackground);
        favorite.CheckedChanged += async (_, args) =>
            await service.SetFavoriteAsync(username, action.Id, args.Value);
        body.Children.Add(new HorizontalStackLayout { Spacing = 4,
            Children = { favorite, TextLabel("Favorite") } });
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("← Back", ThemeKey.NeutralButtonBackground);
        var save = ActionButton("Save", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(save);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        save.Clicked += async (_, _) =>
        {
            string name = (title.Text ?? "").ReplaceLineEndings(" ").Trim();
            string text = (prompt.Text ?? "").ReplaceLineEndings("\n").Trim();
            if (name.Length == 0 || text.Length == 0) return;
            if (!await service.UpdatePromptAsync(action.Id, username, name, text)) return;
            await service.SetActionCategoriesAsync(username, action.Id,
                categoryChecks.Where(item => item.Box.IsChecked).Select(item => item.Id));
            popup?.Close(); done.TrySetResult();
        };
        popup = ViewportPopup.Show(page, body, footer, TextLabel("Edit Quick Access prompt", 18), 700, 700);
        await done.Task;
    }

    private static async Task<(VerticalStackLayout View, List<(int Id, CheckBox Box)> Checks)>
        CreateCategorySelectorAsync(QuickAccessActionService service, string username, int actionId)
    {
        var categories = await service.GetCategoriesAsync(username);
        var links = await service.GetCategoryLinksAsync(username);
        var selected = links.GetValueOrDefault(actionId) ?? [];
        var view = new VerticalStackLayout { Spacing = 4 };
        var checks = new List<(int Id, CheckBox Box)>();
        foreach (var category in categories)
        {
            var box = (new CheckBox { IsChecked = selected.Contains(category.Id) })
                .ThemeColor(CheckBox.ColorProperty, ThemeKey.ButtonPrimaryBackground);
            var row = new HorizontalStackLayout { Spacing = 4,
                Children = { box, TextLabel(category.Name) } };
            view.Children.Add(row);
            checks.Add((category.Id, box));
        }
        if (categories.Count == 0) view.Children.Add(TextLabel("Add a category above first."));
        return (view, checks);
    }

    private static async Task EditCategoriesAsync(ModeThemedPage page,
        QuickAccessActionService service, string username, QuickAccessAction action)
    {
        var (body, checks) = await CreateCategorySelectorAsync(service, username, action.Id);
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("← Back", ThemeKey.NeutralButtonBackground);
        var save = ActionButton("Save", ThemeKey.SuccessButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(save);
        var done = new TaskCompletionSource();
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(); };
        save.Clicked += async (_, _) =>
        {
            await service.SetActionCategoriesAsync(username, action.Id,
                checks.Where(item => item.Box.IsChecked).Select(item => item.Id));
            popup?.Close(); done.TrySetResult();
        };
        popup = ViewportPopup.Show(page, body, footer,
            TextLabel($"Categories for {action.Title}", 18), 600, 550);
        await done.Task;
    }

    private static async Task<bool> ConfirmDeleteAsync(ModeThemedPage page, string title)
    {
        var done = new TaskCompletionSource<bool>();
        var footer = new HorizontalStackLayout { Spacing = 8 };
        var cancel = ActionButton("← Back", ThemeKey.NeutralButtonBackground);
        var delete = ActionButton("Delete", ThemeKey.ErrorButtonBackground);
        footer.Children.Add(cancel); footer.Children.Add(delete);
        ViewportPopupHandle? popup = null;
        cancel.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(false); };
        delete.Clicked += (_, _) => { popup?.Close(); done.TrySetResult(true); };
        popup = ViewportPopup.Show(page, TextLabel($"Delete '{title}'?"), footer,
            TextLabel("Delete Quick Access action", 18), 540, 350);
        return await done.Task;
    }
}
