using Bannister.Models;
using Bannister.Services;
using System.Text.Json;

namespace Bannister.Views;

internal sealed class ConsultJarvisReviewOptions
{
    public bool ChooseTarget { get; init; }
    public bool ForceTarget { get; init; }
    public string? TargetGameId { get; set; }
    public Action<string?>? TargetChanged { get; init; }
    public View? Recommendation { get; set; }
    public Func<Task>? CloseAsync { get; set; }
    public bool UpdatesChecked { get; init; } = true;
    public bool ReadOnly { get; init; }
    public bool AllowEmpty { get; init; }
    public Func<CompanionDataPoint, bool>? PointScope { get; init; }
    public Func<Task>? BeforeApply { get; init; }
    public Func<string, string> Redact { get; set; } = text => text;
}

internal sealed class ConsultJarvisReviewPage : ModeThemedPage
{
    // Shared presentation for every request. Redact both formatter output and diagnostic JSON.
    internal static View RecommendationDetails(JsonElement recommendation,
        Func<JsonElement, IReadOnlyList<string>>? formatter, Func<string, string> redact)
    {
        var body = new VerticalStackLayout { Spacing = 6 };
        Label Line(string text) => new Label { Text = redact(text), FontSize = 14,
            LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var raw = Line(JsonSerializer.Serialize(recommendation, new JsonSerializerOptions { WriteIndented = true }));
        if (formatter == null) { body.Children.Add(raw); return body; }
        try
        {
            foreach (string line in formatter(recommendation)) body.Children.Add(Line(line));
        }
        catch (Exception)
        {
            body.Children.Add(Line("The recommendation could not be formatted. Use Show raw JSON to inspect it."));
        }
        raw.IsVisible = false;
        var toggle = new Button { Text = "Show raw JSON", FontSize = 12, Padding = new Thickness(6, 2),
            MinimumHeightRequest = 32, HorizontalOptions = LayoutOptions.Start }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        toggle.Clicked += (_, _) =>
        { raw.IsVisible = !raw.IsVisible; toggle.Text = raw.IsVisible ? "Hide raw JSON" : "Show raw JSON"; };
        body.Children.Add(toggle);
        body.Children.Add(raw);
        return body;
    }

    private readonly TaskCompletionSource<CompanionApplyResult?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ConsultJarvisReviewPage(CompanionExtraction result, IReadOnlyList<CompanionDataPoint> points,
        IReadOnlyList<Game> games, IReadOnlySet<int> flagged,
        Func<List<CompanionAddProposal>, List<CompanionPriorityProposal>, List<CompanionArchiveProposal>, List<CompanionUpdateProposal>, Task<CompanionApplyResult>> apply,
        ConsultJarvisReviewOptions? options)
    {
        Title = "Review changes";
        var stack = new VerticalStackLayout { Padding = 16, Spacing = 8 };
        stack.Children.Add((new Label { Text = "Review Proposed Changes", FontSize = 22, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        var byId = games.ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
        if (options != null) options.CloseAsync = () => CloseAsync(null);
        bool showTarget = options?.ChooseTarget == true && result.Adds.Count > 0;
        var target = new Picker { ItemsSource = new[] { "No game" }
            .Concat(games.Select(g => options?.Redact(g.DisplayName) ?? g.DisplayName)).ToArray(),
            SelectedIndex = Math.Max(0, games.ToList().FindIndex(g => g.GameId == options?.TargetGameId) + 1) }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        SemanticProperties.SetDescription(target, "Import data points to");
        if (showTarget)
        {
            stack.Children.Add(new Label { Text = "Import data points to:" }.ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
            stack.Children.Add(target);
        }
        if (options?.Recommendation != null) stack.Children.Add(options.Recommendation);
        var addLabels = new List<Label>();
        var adds = AddRows(stack, "Add points", result.Adds, x =>
            $"P{x.Priority}: {x.Text}\nGame: {(string.IsNullOrWhiteSpace(x.GameName) ? "No game" : x.GameName)}" +
            (x.GameId != null && byId.TryGetValue(x.GameId, out var game)
                ? $" ({game.GameVisibility switch { 0 => "Private", 1 => "Public", _ => "Both" }})" : "") +
            $" · Category: {(string.IsNullOrWhiteSpace(x.Category) ? "No category" : x.Category)}" +
            (flagged.Contains(x.Index) ? "\n⚠ Different visibility than this interview. Explicit confirmation required." : ""),
            x => flagged.Contains(x.Index), addLabels);
        void RefreshTargets()
        {
            if (options?.ChooseTarget != true) return;
            var game = games.FirstOrDefault(g => g.GameId == options.TargetGameId);
            for (int index = 0; index < addLabels.Count; index++)
                addLabels[index].Text = $"P{result.Adds[index].Priority}: {result.Adds[index].Text}\nGame: {options.Redact(game?.DisplayName ?? "No game")} · Category: {result.Adds[index].Category ?? "No category"} · Visibility: {(game == null ? "Auto (no game)" : game.GameVisibility switch { 0 => "Private", 1 => "Public", _ => "Both" })}";
        }
        target.SelectedIndexChanged += (_, _) =>
        {
            if (options == null) return;
            options.TargetGameId = target.SelectedIndex > 0 ? games[target.SelectedIndex - 1].GameId : null;
            options.TargetChanged?.Invoke(options.TargetGameId);
            RefreshTargets();
        };
        RefreshTargets();
        var priorities = AddRows(stack, "Priority changes", result.Priorities, x => $"Point {x.PointId} → priority {x.Priority}");
        var archives = AddRows(stack, "Archives", result.Archives, x => $"Point {x.PointId}: {x.Reason}");
        var updates = AddUpdateRows(stack, result.Updates, points.ToDictionary(x => x.Id), options?.UpdatesChecked ?? true);
        var checks = adds.Concat(priorities).Concat(archives).Concat(updates).ToList();
        var checkAll = new Button { Text = "Check all" }.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var uncheckAll = new Button { Text = "Uncheck all" }.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        checkAll.Clicked += (_, _) => { foreach (var check in checks) check.IsChecked = true; };
        uncheckAll.Clicked += (_, _) => { foreach (var check in checks) check.IsChecked = false; };
        int bulkIndex = 1 + (showTarget ? 2 : 0) + (options?.Recommendation != null ? 1 : 0);
        if (checks.Count > 0)
            stack.Children.Insert(bulkIndex, new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { checkAll, uncheckAll } });
        if (result.Warnings.Count > 0) { stack.Children.Add((new Label { Text = $"Warnings ({result.Warnings.Count})", FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1)); foreach (var warning in result.Warnings) stack.Children.Add((new Label { Text = warning, FontSize = 11 }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText3)); }
        if (result.SkippedLines.Count > 0) { stack.Children.Add((new Label { Text = $"Skipped invalid lines ({result.SkippedLines.Count})", FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1)); foreach (var line in result.SkippedLines) stack.Children.Add((new Label { Text = line, FontSize = 11 }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText3)); }
        var applyButton = (new Button { Text = "Apply Selected" }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        applyButton.IsVisible = checks.Count > 0;
        applyButton.IsEnabled = options?.ReadOnly != true;
        applyButton.Clicked += async (_, _) =>
        {
            try
            {
                applyButton.IsEnabled = false;
                var selectedAdds = Selected(result.Adds, adds);
                if (options?.ChooseTarget == true)
                    selectedAdds = selectedAdds.Select(a => a with { GameId = options.TargetGameId,
                        GameName = games.FirstOrDefault(g => g.GameId == options.TargetGameId)?.DisplayName }).ToList();
                var applied = await apply(selectedAdds, Selected(result.Priorities, priorities), Selected(result.Archives, archives), Selected(result.Updates, updates));
                await CloseAsync(applied);
            }
            catch (Exception ex)
            {
                await CloseWithErrorAsync(ex);
            }
        };
        var cancel = (new Button { Text = "Cancel" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        cancel.Clicked += async (_, _) => await CloseAsync(null);
        stack.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { applyButton, cancel } }); Content = new ScrollView { Content = stack };
    }
    private static List<CheckBox> AddRows<T>(VerticalStackLayout stack, string title, List<T> values,
        Func<T, string> text, Func<T, bool>? flagged = null, List<Label>? labels = null)
    {
        var checks = new List<CheckBox>();
        if (values.Count == 0) return checks;
        stack.Children.Add((new Label { Text = title, FontSize = 17, FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        foreach (var value in values)
        {
            bool warning = flagged?.Invoke(value) == true;
            var check = new CheckBox { IsChecked = !warning };
            checks.Add(check);
            var label = (new Label { Text = text(value), VerticalOptions = LayoutOptions.Center,
                LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, warning ? ThemeKey.WarningText : ThemeKey.PageText2,
                    ThemeKey.PageText2, classifyPageText: true);
            labels?.Add(label);
            var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6 };
            row.Add(check, 0, 0); row.Add(label, 1, 0); stack.Children.Add(row);
        }
        return checks;
    }
    private static List<CheckBox> AddUpdateRows(
        VerticalStackLayout stack,
        List<CompanionUpdateProposal> values,
        IReadOnlyDictionary<int, CompanionDataPoint> points, bool checkedByDefault)
    {
        var checks = new List<CheckBox>();
        if (values.Count == 0) return checks;

        stack.Children.Add((new Label
        {
            Text = "Replacements",
            FontSize = 17,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        foreach (var value in values)
        {
            var check = new CheckBox { IsChecked = checkedByDefault };
            checks.Add(check);
            string oldText = points.TryGetValue(value.PointId, out var point)
                ? point.Text
                : "(point not found)";
            var description = (new Label
            {
                Text = $"Replace point {value.PointId}\nOld: {oldText}\nNew: {value.Text}",
                VerticalOptions = LayoutOptions.Center,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2);
            var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6 };
            row.Add(check, 0, 0); row.Add(description, 1, 0); stack.Children.Add(row);
        }
        return checks;
    }
    private static List<T> Selected<T>(List<T> values, List<CheckBox> checks) => values.Where((_, i) => checks[i].IsChecked).ToList();
    private async Task CloseAsync(CompanionApplyResult? result) { await Navigation.PopModalAsync(animated: false); _completion.TrySetResult(result); }
    private async Task CloseWithErrorAsync(Exception exception) { await Navigation.PopModalAsync(animated: false); _completion.TrySetException(exception); }
    public static async Task<CompanionApplyResult?> ShowAsync(INavigation navigation, CompanionExtraction result,
        IReadOnlyList<CompanionDataPoint> points, IReadOnlyList<Game> games, IReadOnlySet<int> flagged,
        Func<List<CompanionAddProposal>, List<CompanionPriorityProposal>, List<CompanionArchiveProposal>, List<CompanionUpdateProposal>, Task<CompanionApplyResult>> apply,
        ConsultJarvisReviewOptions? options = null)
    {
        var page = new ConsultJarvisReviewPage(result, points, games, flagged, apply, options);
        await navigation.PushModalAsync(page, animated: false);
        return await page._completion.Task;
    }
}
