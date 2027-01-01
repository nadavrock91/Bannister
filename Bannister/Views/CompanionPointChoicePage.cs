using Bannister.Services;
using Bannister.Models;

namespace Bannister.Views;

internal sealed record CompanionPointChoice(string? Value);
internal sealed record CompanionPointChoiceOption(string Value, string Label, bool IsPrivate, Activity? Activity = null,
    Game? Game = null, Func<ActivityDisplayMode, bool>? Visible = null, string? Breadcrumb = null, string? SearchText = null)
{
    public bool IsVisible(ActivityDisplayMode mode) =>
        (Game == null || GameDisplayRules.AllowsVisibility(Game.GameVisibility, mode)) &&
        (Activity == null || ActivityDisplayRules.IsVisible(Activity, mode)) && (Visible?.Invoke(mode) ?? true);

    // Raw names are searchable, but only Label/Breadcrumb and ActivityNameView are rendered.
    public bool Matches(string query) => query.Length == 0 ||
        Value.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Activity?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
        SearchText?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>A searchable, display-mode-aware choice list shared by data point editors and Spots activity linking.</summary>
internal sealed class CompanionPointChoicePage : ModeThemedPage
{
    private readonly TaskCompletionSource<CompanionPointChoice?> _completion = new();
    private bool _closing;

    private CompanionPointChoicePage(string title, IReadOnlyList<CompanionPointChoiceOption> choices,
        string? currentValue, IReadOnlySet<string>? scopedValues, bool allowCreate,
        IReadOnlySet<string> privateNames, PrivacyModeService privacy, string username, bool showNone,
        string? alternativeLabel, string? alternativeValue)
    {
        Title = title;
        bool showAll = scopedValues == null;
        var search = (new Editor { Placeholder = allowCreate ? $"Search {title.ToLowerInvariant()} or type a new name" : $"Search {title.ToLowerInvariant()}",
            HeightRequest = 70, AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);
        var results = new VerticalStackLayout { Spacing = 6 };
        var notice = (new Label { FontSize = 14 }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
        var switchMode = (new Button { Text = "Switch mode" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        bool Visible(CompanionPointChoiceOption option) => option.IsVisible(privacy.GetDisplayMode(username));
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
            button.Clicked += async (_, _) =>
            {
                var option = choices.FirstOrDefault(o => o.Value == value);
                if (option != null && !Visible(option)) { Refresh(); return; }
                await CloseAsync(new CompanionPointChoice(value));
            };
            return button;
        }

        void Refresh()
        {
            results.Children.Clear();
            string query = (search.Text ?? "").Trim();
            if (showNone) results.Children.Add(ChoiceButton("None", null));
            int hidden = choices.Count(option => !Visible(option));
            string modeName = privacy.GetDisplayMode(username) switch
            { ActivityDisplayMode.PublicOnly => "Public", ActivityDisplayMode.PrivateOnly => "Private", _ => "All" };
            int hiddenGames = choices.Where(o => o.Game != null &&
                !GameDisplayRules.AllowsVisibility(o.Game.GameVisibility, privacy.GetDisplayMode(username)))
                .Select(o => o.Game!.GameId).Distinct().Count();
            notice.Text = hidden == 0 ? "All choices visible in this mode." :
                (hiddenGames > 0 ? $"{hiddenGames} {(modeName == "Public" ? "private " : "")}games hidden in {modeName} mode. " : "") +
                $"{hidden} choices hidden by {modeName} mode.";
            switchMode.IsVisible = hidden > 0;
            if (alternativeLabel != null) results.Children.Add(ChoiceButton(alternativeLabel, alternativeValue));
            var filtered = choices.Where(option => Visible(option) &&
                (showAll || scopedValues!.Contains(option.Value) ||
                 string.Equals(option.Value, currentValue, StringComparison.OrdinalIgnoreCase)) &&
                option.Matches(query))
                .OrderBy(option => option.IsPrivate ? 1 : 0)
                .ThenBy(option => option.Breadcrumb ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(option => option.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var option in filtered.Take(100))
            {
                if (option.Activity is { } activity)
                {
                    var activityRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
                    var identity = new VerticalStackLayout { Spacing = 2 };
                    if (option.Breadcrumb != null)
                        identity.Children.Add((new Label { Text = option.Breadcrumb, FontSize = 13 })
                            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
                    identity.Children.Add(ActivityNameView.Create(this, activity, fontSize: 15, wrapName: true, displayName: option.Label));
                    var select = new TapGestureRecognizer();
                    select.Tapped += async (_, _) =>
                    { if (Visible(option)) await CloseAsync(new CompanionPointChoice(option.Value)); else Refresh(); };
                    // Keep the explicit reveal control independent from selection.
                    if (option.Breadcrumb != null) ((View)identity.Children[0]).GestureRecognizers.Add(select);
                    else if (!activity.IsImageOnly) identity.GestureRecognizers.Add(select);
                    activityRow.Add(identity, 0, 0);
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
            if (filtered.Count == 0)
                results.Children.Add((new Label { Text = "No matching choices in this mode." })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
            if (filtered.Count > 100)
                results.Children.Add((new Label { Text = $"Showing 100 of {filtered.Count}. Type to narrow the list." }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
            if (allowCreate && query.Length > 0 &&
                !choices.Any(option => string.Equals(option.Value, query, StringComparison.OrdinalIgnoreCase)))
            {
                bool isPrivate = privateNames.Any(name => !string.IsNullOrWhiteSpace(name) &&
                    query.Contains(name, StringComparison.OrdinalIgnoreCase));
                results.Children.Add(ChoiceButton(isPrivate ? $"Create private {title.ToLowerInvariant()}" : $"Create '{query}'", query));
            }
        }

        switchMode.Clicked += async (_, _) =>
        {
            string selected = await DisplayActionSheet("Display mode", "Cancel", null, "Public", "Private", "All");
            if (selected is "Public" or "Private" or "All")
                privacy.SetDisplayMode(username, selected == "Public" ? ActivityDisplayMode.PublicOnly :
                    selected == "Private" ? ActivityDisplayMode.PrivateOnly : ActivityDisplayMode.All);
            Refresh();
        };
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
        root.Add((new Label { Text = $"Choose {title}", FontSize = 20, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1), 0, 0);
        root.Add(search, 0, 1);
        root.Add(new VerticalStackLayout { Spacing = 6, Children = { notice, switchMode, showAllButton } }, 0, 2);
        root.Add(new ScrollView { Content = results }, 0, 3);
        root.Add(cancel, 0, 4);
        Content = root;
        void ModeChanged(object? sender, DisplayModeChangedEventArgs e)
        { if (e.Username == username) MainThread.BeginInvokeOnMainThread(Refresh); }
        Appearing += (_, _) => { PrivacyModeService.ModeChanged += ModeChanged; Refresh(); };
        Disappearing += (_, _) => { PrivacyModeService.ModeChanged -= ModeChanged; if (!_closing) _completion.TrySetResult(null); };
        Refresh();
    }

    private async Task CloseAsync(CompanionPointChoice? choice)
    {
        if (_closing) return;
        _closing = true;
        await Navigation.PopModalAsync();
        _completion.TrySetResult(choice);
    }

    public static async Task<CompanionPointChoice?> ShowAsync(INavigation navigation, string title,
        IReadOnlyList<CompanionPointChoiceOption> choices, string? currentValue,
        PrivacyModeService privacy, string username, IReadOnlySet<string>? scopedValues = null, bool allowCreate = false,
        IReadOnlySet<string>? privateNames = null, bool showNone = true,
        string? alternativeLabel = null, string? alternativeValue = null)
    {
        var page = new CompanionPointChoicePage(title, choices, currentValue, scopedValues,
            allowCreate, privateNames ?? new HashSet<string>(), privacy, username, showNone, alternativeLabel, alternativeValue);
        await navigation.PushModalAsync(page);
        return await page._completion.Task;
    }
}
