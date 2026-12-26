using Bannister.Models;
using Microsoft.Maui.Storage;

namespace Bannister.Views;

internal enum FocusReviewAction { Add, Move, Archive, Merge, Skip }

internal sealed class FocusReviewItem
{
    public FocusReviewAction Action { get; init; }
    public int PointId { get; init; }
    public int AfterId { get; init; }
    public string Text { get; init; } = "";
    public string Description { get; init; } = "";
    public int? ContextPointId { get; init; }
    public bool Selected { get; set; } = true;
    public bool AlsoLog { get; set; } = true;
}

internal sealed record FocusReviewDecision(
    List<FocusReviewItem> Selected, Game? LogGame, bool RememberLinkedGame);

internal sealed record FocusLogGameOption(string Label, Game? Game);

internal sealed class FocusReviewPage : ModeThemedPage
{
    private readonly TaskCompletionSource<FocusReviewDecision?> _completion = new();

    private FocusReviewPage(string username, IReadOnlyList<FocusBulletPoint> current,
        List<FocusReviewItem> items, IReadOnlyList<Game>? games, string linkedGameId,
        IReadOnlyList<string>? warnings)
    {
        Title = "Review Focus changes";
        var stack = new VerticalStackLayout { Padding = 16, Spacing = 10 };
        var loggable = items.Where(item => item.Action == FocusReviewAction.Add && item.ContextPointId == null).ToList();
        var gameOptions = new List<FocusLogGameOption> { new("Don't log", null) };
        if (games != null)
            gameOptions.AddRange(games.OrderBy(game => game.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(game => new FocusLogGameOption(game.DisplayName, game)));
        var gamePicker = new Picker
        {
            Title = "Choose a game or Don't log",
            ItemsSource = gameOptions,
            ItemDisplayBinding = new Binding(nameof(FocusLogGameOption.Label)),
            SelectedIndex = -1
        };
        if (!string.IsNullOrWhiteSpace(linkedGameId))
            gamePicker.SelectedItem = gameOptions.FirstOrDefault(option => option.Game?.GameId == linkedGameId);
        var remember = new CheckBox { IsChecked = false };
        var tickLogs = new Button { Text = "Tick all" };
        var untickLogs = new Button { Text = "Untick all" };
        var logRows = new List<(HorizontalStackLayout Row, CheckBox Check, Label Label)>();
        if (loggable.Count > 0)
        {
            stack.Children.Add(new Label { Text = "Also log new points as Context Game data points",
                FontSize = 17, FontAttributes = FontAttributes.Bold });
            stack.Children.Add(gamePicker);
            stack.Children.Add(new HorizontalStackLayout { Spacing = 6, Children =
                { remember, new Label { Text = "Remember as linked game", VerticalOptions = LayoutOptions.Center } } });
            stack.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { tickLogs, untickLogs } });
        }
        if (warnings is { Count: > 0 })
        {
            stack.Children.Add(new Label { Text = $"Skipped or corrected ({warnings.Count}):",
                FontAttributes = FontAttributes.Bold });
            foreach (var warning in warnings)
                stack.Children.Add(new Label { Text = warning, LineBreakMode = LineBreakMode.WordWrap });
        }
        var preview = new Label { LineBreakMode = LineBreakMode.WordWrap };
        var checkboxes = new List<CheckBox>();
        var logboxes = new List<CheckBox>();
        var rowIndices = new Dictionary<FocusReviewItem, int>();
        var apply = new Button { Text = "Apply selected" };
        string Key(int index, string suffix) => $"focus.review.{username}.{index}.{suffix}";

        void RefreshLogControls()
        {
            var game = (gamePicker.SelectedItem as FocusLogGameOption)?.Game;
            foreach (var (row, _, label) in logRows)
            {
                row.IsVisible = game != null;
                label.Text = game == null ? "" : $"Log to {game.DisplayName}";
            }
            tickLogs.IsVisible = game != null;
            untickLogs.IsVisible = game != null;
            apply.IsEnabled = loggable.Count == 0 || gamePicker.SelectedItem != null;
        }
        gamePicker.SelectedIndexChanged += (_, _) => RefreshLogControls();
        tickLogs.Clicked += (_, _) => { foreach (var box in logboxes) box.IsChecked = true; };
        untickLogs.Clicked += (_, _) => { foreach (var box in logboxes) box.IsChecked = false; };

        void RefreshPreview()
        {
            var order = current.OrderBy(p => p.SortOrder)
                .Select(p => (Id: p.Id, Text: p.Text)).ToList();
            int temporaryId = -1;
            foreach (var item in items.Where(item => item.Selected))
            {
                if (item.Action == FocusReviewAction.Archive)
                    order.RemoveAll(p => p.Id == item.PointId);
                else if (item.Action == FocusReviewAction.Move)
                {
                    var found = order.FirstOrDefault(p => p.Id == item.PointId);
                    if (found.Id == 0) continue;
                    order.RemoveAll(p => p.Id == item.PointId);
                    int index = item.AfterId == 0 ? 0 : order.FindIndex(p => p.Id == item.AfterId) + 1;
                    order.Insert(Math.Clamp(index, 0, order.Count), found);
                }
                else if (item.Action == FocusReviewAction.Add)
                {
                    int index = item.AfterId == 0 ? 0 : order.FindIndex(p => p.Id == item.AfterId) + 1;
                    order.Insert(Math.Clamp(index, 0, order.Count), (temporaryId--, item.Text));
                }
                else if (item.Action == FocusReviewAction.Merge)
                {
                    int index = order.FindIndex(p => p.Id == item.AfterId);
                    if (index >= 0) order[index] = (order[index].Id, item.Text);
                }
            }
            preview.Text = "Resulting order:\n" + (order.Count == 0 ? "(empty)" :
                string.Join("\n", order.Select((point, index) => $"{index + 1}. {point.Text}")));
        }

        var all = new Button { Text = "Check all" };
        all.Clicked += (_, _) => { foreach (var box in checkboxes) box.IsChecked = true; };
        var none = new Button { Text = "Uncheck all" };
        none.Clicked += (_, _) => { foreach (var box in checkboxes) box.IsChecked = false; };
        stack.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { all, none } });
        int rowIndex = 0;
        foreach (var group in items.GroupBy(item => item.Action))
        {
            stack.Children.Add(new Label { Text = group.Key.ToString(), FontSize = 17, FontAttributes = FontAttributes.Bold });
            foreach (var item in group)
            {
                int index = rowIndex++;
                rowIndices[item] = index;
                var check = new CheckBox { IsChecked = Preferences.Default.Get(Key(index, "selected"), true) };
                item.Selected = check.IsChecked;
                check.CheckedChanged += (_, _) => { item.Selected = check.IsChecked; RefreshPreview(); };
                checkboxes.Add(check);
                string description = item.Action switch
                {
                    FocusReviewAction.Add => $"Add after {(item.AfterId == 0 ? "start" : $"ID {item.AfterId}")}: {item.Text}",
                    FocusReviewAction.Move => $"Move ID {item.PointId} after {(item.AfterId == 0 ? "start" : $"ID {item.AfterId}")}",
                    FocusReviewAction.Archive => $"Archive ID {item.PointId}",
                    FocusReviewAction.Merge => $"Merge into ID {item.AfterId}: {item.Text}",
                    _ => $"Skip context point {item.ContextPointId}: {item.Text}"
                };
                if (!string.IsNullOrWhiteSpace(item.Description)) description += $"\n{item.Description}";
                stack.Children.Add(new HorizontalStackLayout { Spacing = 6, Children =
                    { check, new Label { Text = description, LineBreakMode = LineBreakMode.WordWrap,
                        VerticalOptions = LayoutOptions.Center } } });
                if (item.Action == FocusReviewAction.Add && item.ContextPointId == null)
                {
                    var log = new CheckBox { IsChecked = Preferences.Default.Get(Key(index, "log"), true) };
                    item.AlsoLog = log.IsChecked;
                    log.CheckedChanged += (_, _) => item.AlsoLog = log.IsChecked;
                    logboxes.Add(log);
                    var label = new Label { VerticalOptions = LayoutOptions.Center };
                    var row = new HorizontalStackLayout { Spacing = 6, Children = { log, label } };
                    logRows.Add((row, log, label));
                    stack.Children.Add(row);
                }
            }
        }
        stack.Children.Add(preview);
        RefreshPreview();
        RefreshLogControls();
        apply.Clicked += async (_, _) =>
        {
            foreach (var item in items)
            {
                int index = rowIndices[item];
                Preferences.Default.Set(Key(index, "selected"), item.Selected);
                Preferences.Default.Set(Key(index, "log"), item.AlsoLog);
            }
            await Navigation.PopModalAsync();
            _completion.TrySetResult(new FocusReviewDecision(
                items.Where(item => item.Selected).ToList(),
                (gamePicker.SelectedItem as FocusLogGameOption)?.Game,
                loggable.Count > 0 && remember.IsChecked));
        };
        var cancel = new Button { Text = "Cancel" };
        cancel.Clicked += async (_, _) => { await Navigation.PopModalAsync(); _completion.TrySetResult(null); };
        stack.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { apply, cancel } });
        Content = new ScrollView { Content = stack };
    }

    public static async Task<FocusReviewDecision?> ShowAsync(INavigation navigation,
        string username, IReadOnlyList<FocusBulletPoint> current,
        List<FocusReviewItem> items, IReadOnlyList<Game>? games = null, string linkedGameId = "",
        IReadOnlyList<string>? warnings = null)
    {
        var page = new FocusReviewPage(username, current, items, games, linkedGameId, warnings);
        await navigation.PushModalAsync(page);
        return await page._completion.Task;
    }
}
