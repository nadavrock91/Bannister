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

internal sealed class FocusReviewPage : ModeThemedPage
{
    private readonly TaskCompletionSource<List<FocusReviewItem>?> _completion = new();

    private FocusReviewPage(string username, IReadOnlyList<FocusBulletPoint> current,
        List<FocusReviewItem> items, string? linkedGameName,
        IReadOnlyList<string>? warnings)
    {
        Title = "Review Focus changes";
        var stack = new VerticalStackLayout { Padding = 16, Spacing = 10 };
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
        string Key(int index, string suffix) => $"focus.review.{username}.{index}.{suffix}";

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
        if (linkedGameName != null)
        {
            var logAll = new Button { Text = "Tick all also log" };
            logAll.Clicked += (_, _) => { foreach (var box in logboxes) box.IsChecked = true; };
            stack.Children.Add(logAll);
        }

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
                if (linkedGameName != null && item.Action == FocusReviewAction.Add && item.ContextPointId == null)
                {
                    var log = new CheckBox { IsChecked = Preferences.Default.Get(Key(index, "log"), true) };
                    item.AlsoLog = log.IsChecked;
                    log.CheckedChanged += (_, _) => item.AlsoLog = log.IsChecked;
                    logboxes.Add(log);
                    stack.Children.Add(new HorizontalStackLayout { Spacing = 6, Children =
                        { log, new Label { Text = $"Also log as data point in {linkedGameName}" } } });
                }
            }
        }
        stack.Children.Add(preview);
        RefreshPreview();
        var apply = new Button { Text = "Apply selected" };
        apply.Clicked += async (_, _) =>
        {
            foreach (var item in items)
            {
                int index = rowIndices[item];
                Preferences.Default.Set(Key(index, "selected"), item.Selected);
                Preferences.Default.Set(Key(index, "log"), item.AlsoLog);
            }
            await Navigation.PopModalAsync();
            _completion.TrySetResult(items.Where(item => item.Selected).ToList());
        };
        var cancel = new Button { Text = "Cancel" };
        cancel.Clicked += async (_, _) => { await Navigation.PopModalAsync(); _completion.TrySetResult(null); };
        stack.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { apply, cancel } });
        Content = new ScrollView { Content = stack };
    }

    public static async Task<List<FocusReviewItem>?> ShowAsync(INavigation navigation,
        string username, IReadOnlyList<FocusBulletPoint> current,
        List<FocusReviewItem> items, string? linkedGameName = null,
        IReadOnlyList<string>? warnings = null)
    {
        var page = new FocusReviewPage(username, current, items, linkedGameName, warnings);
        await navigation.PushModalAsync(page);
        return await page._completion.Task;
    }
}
