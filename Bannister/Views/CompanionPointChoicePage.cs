using Bannister.Services;
using Bannister.Models;

namespace Bannister.Views;

internal sealed record CompanionPointChoice(string? Value);
internal sealed record CompanionPointChoiceOption(string Value, string Label, bool IsPrivate, Activity? Activity = null);

/// <summary>A searchable, multiline-input choice list used by both data point editors.</summary>
internal sealed class CompanionPointChoicePage : ModeThemedPage
{
    private readonly TaskCompletionSource<CompanionPointChoice?> _completion = new();

    private CompanionPointChoicePage(string title, IReadOnlyList<CompanionPointChoiceOption> choices,
        string? currentValue, IReadOnlySet<string>? scopedValues, bool allowCreate,
        IReadOnlySet<string> privateNames)
    {
        Title = title;
        bool showAll = scopedValues == null;
        var search = (new Editor { Placeholder = $"Search {title.ToLowerInvariant()} or type a new name",
            HeightRequest = 70, AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText);
        var results = new VerticalStackLayout { Spacing = 6 };
        var showAllButton = (new Button { Text = "Show all categories", IsVisible = scopedValues != null })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancel = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        cancel.Clicked += async (_, _) => await CloseAsync(null);

        Button ChoiceButton(string text, string? value)
        {
            var button = (new Button { Text = text, HorizontalOptions = LayoutOptions.Fill,
                FontSize = 13, Padding = new Thickness(12, 8) })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += async (_, _) => await CloseAsync(new CompanionPointChoice(value));
            return button;
        }

        void Refresh()
        {
            results.Children.Clear();
            string query = (search.Text ?? "").Trim();
            results.Children.Add(ChoiceButton("None", null));
            var filtered = choices.Where(option =>
                (showAll || scopedValues!.Contains(option.Value) ||
                 string.Equals(option.Value, currentValue, StringComparison.OrdinalIgnoreCase)) &&
                (query.Length == 0 || option.Value.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 option.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 option.Activity?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
                .OrderBy(option => option.IsPrivate ? 1 : 0)
                .ThenBy(option => option.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var option in filtered.Take(100))
            {
                if (option.Activity is { } activity)
                {
                    var activityRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
                    activityRow.Add(ActivityNameView.Create(this, activity, fontSize: 15, wrapName: true, displayName: option.Label), 0, 0);
                    activityRow.Add(ChoiceButton(option.Value == currentValue ? "Selected" : "Select", option.Value), 1, 0);
                    results.Children.Add(activityRow);
                    continue;
                }
                string label = option.Label +
                    (string.Equals(option.Value, currentValue, StringComparison.OrdinalIgnoreCase) ? " (selected)" : "");
                if (!option.IsPrivate) results.Children.Add(ChoiceButton(label, option.Value));
                else
                {
                    var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
                        ColumnSpacing = 6 };
                    row.Children.Add(ChoiceButton(label, option.Value));
                    var reveal = new Button { Text = "Reveal", FontSize = 12 };
                    reveal.Clicked += (_, _) => ActivityNameView.ShowFullName(this, option.Value);
                    Grid.SetColumn(reveal, 1);
                    row.Children.Add(reveal);
                    results.Children.Add(row);
                }
            }
            if (filtered.Count > 100)
                results.Children.Add(new Label { Text = $"Showing 100 of {filtered.Count}. Type to narrow the list." });
            if (allowCreate && query.Length > 0 &&
                !choices.Any(option => string.Equals(option.Value, query, StringComparison.OrdinalIgnoreCase)))
            {
                bool isPrivate = privateNames.Contains(query);
                results.Children.Add(ChoiceButton(isPrivate ? "Create private category" : $"Create '{query}'", query));
            }
        }

        search.TextChanged += (_, _) => Refresh();
        showAllButton.Clicked += (_, _) =>
        {
            showAll = !showAll;
            showAllButton.Text = showAll ? "Show this game's categories" : "Show all categories";
            Refresh();
        };
        var root = new Grid { Padding = 16, RowSpacing = 8,
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto),
                new(GridLength.Star), new(GridLength.Auto) } };
        root.Add(new Label { Text = $"Choose {title}", FontSize = 20, FontAttributes = FontAttributes.Bold }, 0, 0);
        root.Add(search, 0, 1);
        root.Add(showAllButton, 0, 2);
        root.Add(new ScrollView { Content = results }, 0, 3);
        root.Add(cancel, 0, 4);
        Content = root;
        Disappearing += (_, _) => _completion.TrySetResult(null);
        Refresh();
    }

    private async Task CloseAsync(CompanionPointChoice? choice)
    {
        _completion.TrySetResult(choice);
        await Navigation.PopModalAsync();
    }

    public static async Task<CompanionPointChoice?> ShowAsync(INavigation navigation, string title,
        IReadOnlyList<CompanionPointChoiceOption> choices, string? currentValue,
        IReadOnlySet<string>? scopedValues = null, bool allowCreate = false,
        IReadOnlySet<string>? privateNames = null)
    {
        var page = new CompanionPointChoicePage(title, choices, currentValue, scopedValues,
            allowCreate, privateNames ?? new HashSet<string>());
        await navigation.PushModalAsync(page);
        return await page._completion.Task;
    }
}
