using Bannister.Services;

namespace Bannister.Views;

public sealed record LlmTableParseResult<T>(IReadOnlyList<T> Rows, IReadOnlyList<string> Errors);

public sealed record LlmPipeRowResult<T>(bool IsRow, T? Value = default, string? Error = null);

public sealed class LlmTableImportRequest<T>
{
    public required Func<string, string> BuildPrompt { get; init; }
    public string? ContextTitle { get; init; }
    public string? ContextInstructions { get; init; }
    public string ContextPlaceholder { get; init; } = "Paste or type context here...";
    public required string CopiedMessage { get; init; }
    public required string PasteTitle { get; init; }
    public required string PasteInstructions { get; init; }
    public string PasteAcceptText { get; init; } = "Review";
    public string NoRowsMessage { get; init; } = "No valid table rows were found.";
    public required Func<string, LlmTableParseResult<T>> Parse { get; init; }
    public bool ShowReview { get; init; }
    public string ReviewTitle { get; init; } = "Review estimates";
    public required Func<T, string> ReviewPrimaryText { get; init; }
    public Func<T, string>? ReviewSecondaryText { get; init; }
    public string ApplyButtonText { get; init; } = "Apply selected";
    public required Func<IReadOnlyList<T>, Task> ApplyAsync { get; init; }
}

public static class LlmTableImportFlow
{
    public static async Task<bool> RunAsync<T>(ModeThemedPage page, LlmTableImportRequest<T> request)
    {
        string context = "";
        if (!string.IsNullOrWhiteSpace(request.ContextTitle))
        {
            string? entered = await ShowEditorAsync(
                page,
                request.ContextTitle!,
                request.ContextInstructions ?? "",
                request.ContextPlaceholder,
                "Continue");
            if (entered == null) return false;
            context = entered.ReplaceLineEndings("\n");
        }

        string prompt = request.BuildPrompt(context);
        await Clipboard.SetTextAsync(prompt);
        bool paste = await page.DisplayAlert(
            "Prompt Copied",
            request.CopiedMessage,
            "Paste Result",
            "Done");
        if (!paste) return false;

        string? response = await ShowEditorAsync(
            page,
            request.PasteTitle,
            request.PasteInstructions,
            "Paste the full LLM response here...",
            request.PasteAcceptText);
        if (string.IsNullOrWhiteSpace(response)) return false;

        string normalized = response.ReplaceLineEndings("\n");
        var parsed = request.Parse(normalized);
        if (parsed.Errors.Count > 0)
        {
            await page.DisplayAlert(
                "Import Rejected",
                string.Join("\n", parsed.Errors.Take(12)) +
                (parsed.Errors.Count > 12 ? $"\n...and {parsed.Errors.Count - 12} more." : ""),
                "OK");
            return false;
        }

        if (parsed.Rows.Count == 0)
        {
            await page.DisplayAlert("Parse Error", request.NoRowsMessage, "OK");
            return false;
        }

        IReadOnlyList<T> selected = parsed.Rows;
        if (request.ShowReview)
        {
            var reviewed = await ShowReviewAsync(page, request, parsed.Rows);
            if (reviewed == null || reviewed.Count == 0) return false;
            selected = reviewed;
        }

        await request.ApplyAsync(selected);
        return true;
    }

    public static LlmTableParseResult<T> ParsePipeRows<T>(
        string text,
        Func<string[], int, LlmPipeRowResult<T>> parseRow)
    {
        var rows = new List<T>();
        var errors = new List<string>();
        string normalized = text.ReplaceLineEndings("\n");
        int lineNumber = 0;
        foreach (string rawLine in normalized.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.Trim();
            if (line.Length == 0 || !line.Contains('|')) continue;

            var result = parseRow(line.Split('|'), lineNumber);
            if (!result.IsRow) continue;
            if (!string.IsNullOrWhiteSpace(result.Error)) errors.Add(result.Error);
            else if (result.Value is not null) rows.Add(result.Value);
        }
        return new(rows, errors);
    }

    private static async Task<string?> ShowEditorAsync(
        ModeThemedPage page,
        string title,
        string instructions,
        string placeholder,
        string acceptText)
    {
        var completion = new TaskCompletionSource<string?>();
        var host = EnsureOverlayHost(page);
        var overlay = (new Grid()).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        var editor = (new Editor
        {
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 300,
            Placeholder = placeholder
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
          .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
          .ThemeColor(InputView.PlaceholderColorProperty, ThemeKey.CardText3);

        var accept = (new Button { Text = acceptText, CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancel = (new Button { Text = "Cancel", CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        void Finish(string? value)
        {
            host.Children.Remove(overlay);
            completion.TrySetResult(value);
        }

        accept.Clicked += (_, _) => Finish((editor.Text ?? "").ReplaceLineEndings("\n"));
        cancel.Clicked += (_, _) => Finish(null);

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            MaximumWidthRequest = 700,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(20),
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    (new Label { Text = title, FontSize = 18, FontAttributes = FontAttributes.Bold })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                    (new Label { Text = instructions, FontSize = 12, LineBreakMode = LineBreakMode.WordWrap })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                    editor,
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        HorizontalOptions = LayoutOptions.End,
                        Children = { cancel, accept }
                    }
                }
            }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
          .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator);
        overlay.Children.Add(card);
        host.Children.Add(overlay);
        return await completion.Task;
    }

    private static async Task<IReadOnlyList<T>?> ShowReviewAsync<T>(
        ModeThemedPage page,
        LlmTableImportRequest<T> request,
        IReadOnlyList<T> rows)
    {
        const int pageSize = 50;
        var completion = new TaskCompletionSource<IReadOnlyList<T>?>();
        var host = EnsureOverlayHost(page);
        var overlay = (new Grid()).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Overlay);
        var selected = Enumerable.Repeat(true, rows.Count).ToArray();
        int pageIndex = 0;
        int pageCount = Math.Max(1, (int)Math.Ceiling(rows.Count / (double)pageSize));
        var list = new VerticalStackLayout { Spacing = 6 };
        var pageLabel = (new Label { VerticalOptions = LayoutOptions.Center })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var checkedLabel = (new Label { VerticalOptions = LayoutOptions.Center })
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);

        var previous = (new Button { Text = "Previous", CornerRadius = 6, FontSize = 11 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var next = (new Button { Text = "Next", CornerRadius = 6, FontSize = 11 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var checkAll = (new Button { Text = "Check all", CornerRadius = 6, FontSize = 11 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var uncheckAll = (new Button { Text = "Uncheck all", CornerRadius = 6, FontSize = 11 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        void UpdateCounts()
        {
            pageLabel.Text = $"Page {pageIndex + 1} of {pageCount}";
            checkedLabel.Text = $"{selected.Count(value => value)} of {rows.Count} checked";
            previous.IsEnabled = pageIndex > 0;
            next.IsEnabled = pageIndex + 1 < pageCount;
        }

        void BuildPage()
        {
            list.Children.Clear();
            int start = pageIndex * pageSize;
            int end = Math.Min(start + pageSize, rows.Count);
            for (int index = start; index < end; index++)
            {
                int capturedIndex = index;
                T row = rows[index];
                var check = new CheckBox { IsChecked = selected[index], VerticalOptions = LayoutOptions.Start };
                check.CheckedChanged += (_, args) =>
                {
                    selected[capturedIndex] = args.Value;
                    UpdateCounts();
                };
                var text = new VerticalStackLayout { Spacing = 2 };
                text.Children.Add((new Label
                {
                    Text = request.ReviewPrimaryText(row),
                    FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
                string secondary = request.ReviewSecondaryText?.Invoke(row) ?? "";
                if (!string.IsNullOrWhiteSpace(secondary))
                    text.Children.Add((new Label { Text = secondary, FontSize = 11, LineBreakMode = LineBreakMode.WordWrap })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));

                list.Children.Add((new Frame
                {
                    Padding = 8,
                    CornerRadius = 6,
                    Content = new HorizontalStackLayout { Spacing = 8, Children = { check, text } }
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface)
                  .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator));
            }
            UpdateCounts();
        }

        previous.Clicked += (_, _) => { if (pageIndex > 0) { pageIndex--; BuildPage(); } };
        next.Clicked += (_, _) => { if (pageIndex + 1 < pageCount) { pageIndex++; BuildPage(); } };
        checkAll.Clicked += (_, _) => { Array.Fill(selected, true); BuildPage(); };
        uncheckAll.Clicked += (_, _) => { Array.Fill(selected, false); BuildPage(); };

        var apply = (new Button { Text = request.ApplyButtonText, CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancel = (new Button { Text = "Cancel", CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        void Finish(IReadOnlyList<T>? result)
        {
            host.Children.Remove(overlay);
            completion.TrySetResult(result);
        }
        apply.Clicked += (_, _) => Finish(rows.Where((_, index) => selected[index]).ToList());
        cancel.Clicked += (_, _) => Finish(null);

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            MaximumWidthRequest = 800,
            MaximumHeightRequest = 700,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(20),
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    (new Label { Text = request.ReviewTitle, FontSize = 18, FontAttributes = FontAttributes.Bold })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                    (new Label { Text = "Untick any rows you do not want to save.", FontSize = 12 })
                        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2),
                    new FlexLayout
                    {
                        Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                        AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
                        Children = { checkAll, uncheckAll, checkedLabel }
                    },
                    new ScrollView { MaximumHeightRequest = 500, Content = list },
                    new FlexLayout
                    {
                        Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
                        AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
                        Children = { previous, pageLabel, next }
                    },
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        HorizontalOptions = LayoutOptions.End,
                        Children = { cancel, apply }
                    }
                }
            }
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
          .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator);
        BuildPage();
        overlay.Children.Add(card);
        host.Children.Add(overlay);
        return await completion.Task;
    }

    private static Grid EnsureOverlayHost(ModeThemedPage page)
    {
        if (page.Content is Grid grid) return grid;

        var existing = page.Content;
        var host = new Grid();
        page.Content = null;
        if (existing != null) host.Children.Add(existing);
        page.Content = host;
        return host;
    }
}
