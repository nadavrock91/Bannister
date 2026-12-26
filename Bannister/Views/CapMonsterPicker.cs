using Bannister.Services;

namespace Bannister.Views;

internal static class CapMonsterPicker
{
    public static async Task<bool> ShowAsync(ContentPage page, CapMonsterService service,
        string? gameId, bool readOnly)
    {
        var sets = service.GetSets().ToList();
        bool gameOverride = !string.IsNullOrWhiteSpace(gameId);
        var options = new List<(string Label, string? Id)>();
        if (gameOverride) options.Add(("Use global monster", null));
        options.AddRange(sets.Select(set => (set.Name, (string?)set.Id)));
        var picker = new Picker { Title = "Monster set", ItemsSource = options.Select(o => o.Label).ToList() };
        string selected = gameOverride ? service.GetOverride(gameId!) : service.GetSelectedSetId();
        picker.SelectedIndex = options.FindIndex(option => option.Id ==
            (string.IsNullOrWhiteSpace(selected) ? null : selected));
        if (picker.SelectedIndex < 0) picker.SelectedIndex = 0;

        var body = new VerticalStackLayout { Spacing = 10 };
        body.Children.Add((new Label { Text = gameOverride
                ? "Choose a monster for this game, or use the global selection."
                : "Choose the global cap monster.", FontSize = 13 })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        body.Children.Add(picker);
        var name = (new Editor { Placeholder = "Monster set name", AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 54, IsVisible = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);
        body.Children.Add(name);
        var import = (new Button { Text = "Import image folder", IsEnabled = !readOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        body.Children.Add(import);
        body.Children.Add((new Label { Text = "Missing levels use the nearest lower image.",
            FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
        var preview = new Grid { ColumnSpacing = 3, RowSpacing = 3 };
        for (int i = 0; i < 10; i++)
        {
            preview.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            preview.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        body.Children.Add(preview);

        int version = 0;
        async Task RefreshPreviewAsync()
        {
            int current = ++version;
            var option = options.ElementAtOrDefault(picker.SelectedIndex);
            var set = service.GetSet(option.Id ?? service.GetSelectedSetId());
            preview.Children.Clear();
            if (set == null) return;
            name.IsVisible = set.Id != CapMonsterService.DefaultSetId && option.Id != null;
            name.Text = name.IsVisible ? set.Name : "";
            for (int level = 1; level <= 100; level++)
            {
                if (current != version) return;
                var source = await service.GetImageForSetAsync(set, level);
                bool missing = !set.Levels.ContainsKey(level) || source == null;
                var tile = (new Border { Padding = 2, StrokeThickness = 1 })
                    .ThemeColor(Border.StrokeProperty,
                        missing ? ThemeKey.ErrorText : ThemeKey.Separator)
                    .ThemeColor(VisualElement.BackgroundColorProperty,
                        missing ? ThemeKey.ErrorBackground : ThemeKey.CardBackground);
                var stack = new VerticalStackLayout { Spacing = 1 };
                stack.Children.Add(source == null
                    ? (View)(new Label { Text = "🔒", FontSize = 20,
                        HorizontalTextAlignment = TextAlignment.Center })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1)
                    : new Image { Source = source, WidthRequest = 36,
                        HeightRequest = 36, Aspect = Aspect.AspectFit });
                stack.Children.Add((new Label { Text = level.ToString(), FontSize = 9,
                    HorizontalTextAlignment = TextAlignment.Center })
                    .ThemeColor(Label.TextColorProperty, missing ? ThemeKey.ErrorText : ThemeKey.CardText2));
                tile.Content = stack;
                preview.Add(tile, (level - 1) % 10, (level - 1) / 10);
            }
        }
        picker.SelectedIndexChanged += async (_, _) => await RefreshPreviewAsync();
        import.Clicked += async (_, _) =>
        {
            try
            {
                var imported = await service.ImportFolderAsync();
                if (imported == null) return;
                options.Add((imported.Name, imported.Id));
                picker.ItemsSource = options.Select(option => option.Label).ToList();
                picker.SelectedIndex = options.Count - 1;
            }
            catch (Exception ex)
            {
                await page.DisplayAlert("Monster import", ex.Message, "OK");
            }
        };

        var footer = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        var cancel = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var save = (new Button { Text = "Use selected", IsEnabled = !readOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        footer.Children.Add(cancel);
        footer.Children.Add(save);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var popup = ViewportPopup.Show(page, body, footer,
            (new Label { Text = "Change cap monster", FontSize = 19,
                FontAttributes = FontAttributes.Bold })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1), 640, 740);
        cancel.Clicked += (_, _) => { popup.Close(); done.TrySetResult(false); };
        save.Clicked += (_, _) =>
        {
            var option = options.ElementAtOrDefault(picker.SelectedIndex);
            if (option.Id is { } id && service.GetSet(id) is { } set && name.IsVisible)
                service.RenameSet(set, name.Text ?? "");
            service.SetSelectedSetId(gameId, option.Id);
            popup.Close();
            done.TrySetResult(true);
        };
        await RefreshPreviewAsync();
        return await done.Task;
    }
}
