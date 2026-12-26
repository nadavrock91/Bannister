using Bannister.Services;

namespace Bannister.Views;

public sealed record LlmTableParseResult<T>(
    IReadOnlyList<T> Rows, IReadOnlyList<string> Errors,
    IReadOnlyList<string>? Warnings = null);

public sealed record LlmPipeRowResult<T>(bool IsRow, T? Value = default, string? Error = null);

public sealed record LlmTableReviewLine(string Text, bool Emphasized = false);

public sealed record LlmTableReviewSort<T>(
    string Name,
    Func<T, T, IReadOnlyList<T>, int> Comparison);

public sealed record LlmTableReviewSelection<T>(string Label, Func<T, bool> Matches);
public sealed record LlmTableReviewBulkAction<T>(string Label, Action<IReadOnlyList<T>, bool[]> Run);

public sealed class LlmTableImportRequest<T>
{
    public required Func<string, string> BuildPrompt { get; init; }
    public bool SkipPromptStep { get; init; }
    public string? ContextTitle { get; init; }
    public string? ContextInstructions { get; init; }
    public string ContextPlaceholder { get; init; } = "Paste or type context here...";
    public required string CopiedMessage { get; init; }
    public required string PasteTitle { get; init; }
    public required string PasteInstructions { get; init; }
    public string PasteAcceptText { get; init; } = "Review";
    public string? InitialResponse { get; init; }
    public IReadOnlyList<T>? InitialRows { get; init; }
    public string NoRowsMessage { get; init; } = "No valid table rows were found.";
    public Func<string, Task<bool>>? ValidateBeforeReviewAsync { get; init; }
    public required Func<string, LlmTableParseResult<T>> Parse { get; init; }
    public bool ShowReview { get; init; }
    public bool SingleSelection { get; init; }
    public Func<T, bool>? ReviewInitiallyChecked { get; init; }
    public IReadOnlyList<LlmTableReviewSelection<T>> ReviewQuickSelections { get; init; } = [];
    public IReadOnlyList<LlmTableReviewBulkAction<T>> ReviewBulkActions { get; init; } = [];
    public string ReviewTitle { get; init; } = "Review estimates";
    public Func<string>? ReviewIntroText { get; init; }
    public required Func<T, string> ReviewPrimaryText { get; init; }
    public Func<T, string>? ReviewSecondaryText { get; init; }
    public Func<T, IReadOnlyList<LlmTableReviewLine>>? ReviewLines { get; init; }
    public Func<T, View>? ReviewEditor { get; init; }
    public Func<T, Action, View>? ReviewEditorWithValidationRefresh { get; init; }
    public Func<T, string?>? ReviewValidation { get; init; }
    public Func<T, IReadOnlyList<T>, IReadOnlyList<LlmTableReviewLine>>? ReviewLinesForSelection { get; init; }
    public IReadOnlyList<LlmTableReviewSort<T>> ReviewSorts { get; init; } = [];
    public string ApplyButtonText { get; init; } = "Apply selected";
    public required Func<IReadOnlyList<T>, Task> ApplyAsync { get; init; }
}

public static class LlmTableImportFlow
{
    public static Task<string?> ShowPasteOverlayAsync(
        ModeThemedPage page,
        string title,
        string instructions,
        string acceptText = "Preview") =>
        ShowEditorAsync(
            page,
            title,
            instructions,
            "Paste the full LLM response here...",
            acceptText);

    public static async Task<bool> RunAsync<T>(ModeThemedPage page, LlmTableImportRequest<T> request)
    {
        if (request.InitialRows is { } initialRows)
        {
            if (initialRows.Count == 0) return false;
            var chosen = request.ShowReview
                ? await ShowReviewAsync(page, request, initialRows) : initialRows;
            if (chosen == null || chosen.Count == 0) return false;
            await request.ApplyAsync(chosen);
            return true;
        }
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

        if (!request.SkipPromptStep)
        {
            string prompt = request.BuildPrompt(context);
            await Clipboard.SetTextAsync(prompt);
            bool paste = await page.DisplayAlert(
                "Prompt Copied",
                request.CopiedMessage,
                "Paste Result",
                "Done");
            if (!paste) return false;
        }

        string? response = request.InitialResponse;
        if (response == null)
            response = await ShowEditorAsync(
                page,
                request.PasteTitle,
                request.PasteInstructions,
                "Paste the full LLM response here...",
                request.PasteAcceptText);
        if (string.IsNullOrWhiteSpace(response)) return false;

        string normalized = response.ReplaceLineEndings("\n");
        if (request.ValidateBeforeReviewAsync != null &&
            !await request.ValidateBeforeReviewAsync(normalized))
            return false;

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
            string warnings = parsed.Warnings is { Count: > 0 }
                ? "\n\n" + string.Join("\n", parsed.Warnings.Take(12)) : "";
            await page.DisplayAlert("Parse Error", request.NoRowsMessage + warnings, "OK");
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
        ViewportPopupHandle? popup = null;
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
            popup?.Close();
            completion.TrySetResult(value);
        }

        accept.Clicked += (_, _) => Finish((editor.Text ?? "").ReplaceLineEndings("\n"));
        cancel.Clicked += (_, _) => Finish(null);

        var header = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label
                {
                    Text = title,
                    FontSize = 18,
                    FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1),
                (new Label
                {
                    Text = instructions,
                    FontSize = 12,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2)
            }
        };
        var actions = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel, accept }
        };
        popup = ViewportPopup.Show(
            page,
            editor,
            actions,
            header,
            maximumWidth: 700,
            maximumHeight: 700);
        return await completion.Task;
    }

    private static async Task<IReadOnlyList<T>?> ShowReviewAsync<T>(
        ModeThemedPage page,
        LlmTableImportRequest<T> request,
        IReadOnlyList<T> rows)
    {
        const int pageSize = 50;
        var completion = new TaskCompletionSource<IReadOnlyList<T>?>();
        ViewportPopupHandle? popup = null;
        var selected = Enumerable.Range(0, rows.Count)
            .Select(index => (request.ReviewInitiallyChecked?.Invoke(rows[index]) ??
                (!request.SingleSelection || index == 0)) &&
                request.ReviewValidation?.Invoke(rows[index]) == null).ToArray();
        var displayOrder = Enumerable.Range(0, rows.Count).ToList();
        int pageIndex = 0;
        int activeSortIndex = request.ReviewSorts.Count > 0 ? 0 : -1;
        int pageCount = Math.Max(1, (int)Math.Ceiling(rows.Count / (double)pageSize));
        var list = new VerticalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.Fill
        };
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
            var checkedRows = rows.Where((_, index) => selected[index]).ToList();
            int start = pageIndex * pageSize;
            int end = Math.Min(start + pageSize, rows.Count);
            for (int displayIndex = start; displayIndex < end; displayIndex++)
            {
                int originalIndex = displayOrder[displayIndex];
                int capturedIndex = originalIndex;
                T row = rows[originalIndex];
                string? initialError = request.ReviewValidation?.Invoke(row);
                if (initialError != null) selected[originalIndex] = false;
                bool updatingValidation = false;
                bool selectAfterRepair = initialError != null;
                var check = new CheckBox
                {
                    IsChecked = selected[originalIndex],
                    IsEnabled = initialError == null,
                    VerticalOptions = LayoutOptions.Start
                };
                check.CheckedChanged += (_, args) =>
                {
                    if (updatingValidation) return;
                    if (args.Value && request.ReviewValidation?.Invoke(row) != null) return;
                    if (request.SingleSelection && args.Value)
                        Array.Fill(selected, false);
                    selected[capturedIndex] = args.Value;
                    ApplySort(activeSortIndex, resetPage: false);
                };
                var text = new VerticalStackLayout
                {
                    Spacing = 2,
                    HorizontalOptions = LayoutOptions.Fill
                };
                var primaryLabel = (new Label
                {
                    Text = request.ReviewPrimaryText(row),
                    FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.WordWrap,
                    HorizontalOptions = LayoutOptions.Fill
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
                text.Children.Add(primaryLabel);

                Label? secondaryLabel = null;
                var reviewLines = request.ReviewLinesForSelection?.Invoke(row, checkedRows)
                    ?? request.ReviewLines?.Invoke(row);
                if (reviewLines != null)
                {
                    foreach (var line in reviewLines)
                    {
                        if (string.IsNullOrWhiteSpace(line.Text)) continue;
                        text.Children.Add((new Label
                        {
                            Text = line.Text,
                            FontSize = 11,
                            FontAttributes = line.Emphasized ? FontAttributes.Bold : FontAttributes.None,
                            LineBreakMode = LineBreakMode.WordWrap,
                            HorizontalOptions = LayoutOptions.Fill
                        }).ThemeColor(
                            Label.TextColorProperty,
                            line.Emphasized ? ThemeKey.CardText1 : ThemeKey.CardText2));
                    }
                }
                else
                {
                    string secondary = request.ReviewSecondaryText?.Invoke(row) ?? "";
                    if (!string.IsNullOrWhiteSpace(secondary))
                    {
                        secondaryLabel = (new Label
                        {
                            Text = secondary,
                            FontSize = 11,
                            LineBreakMode = LineBreakMode.WordWrap,
                            HorizontalOptions = LayoutOptions.Fill
                        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
                        text.Children.Add(secondaryLabel);
                    }
                }
                Label? validationLabel = null;
                if (request.ReviewValidation != null)
                {
                    validationLabel = (new Label
                    {
                        Text = initialError, IsVisible = initialError != null,
                        FontSize = 12, FontAttributes = FontAttributes.Bold,
                        LineBreakMode = LineBreakMode.WordWrap
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText);
                    text.Children.Add(validationLabel);
                }
                void RefreshValidation()
                {
                    primaryLabel.Text = request.ReviewPrimaryText(row);
                    if (secondaryLabel != null)
                        secondaryLabel.Text = request.ReviewSecondaryText?.Invoke(row) ?? "";
                    string? error = request.ReviewValidation?.Invoke(row);
                    if (validationLabel != null)
                    {
                        validationLabel.Text = error;
                        validationLabel.IsVisible = error != null;
                    }
                    if (error != null)
                    {
                        selected[capturedIndex] = false;
                        updatingValidation = true;
                        check.IsChecked = false;
                        updatingValidation = false;
                    }
                    else if (selectAfterRepair)
                    {
                        selected[capturedIndex] = true;
                        updatingValidation = true;
                        check.IsChecked = true;
                        updatingValidation = false;
                        selectAfterRepair = false;
                    }
                    check.IsEnabled = error == null;
                    UpdateCounts();
                }
                if (request.ReviewEditorWithValidationRefresh != null)
                    text.Children.Add(request.ReviewEditorWithValidationRefresh(row, RefreshValidation));
                else if (request.ReviewEditor != null)
                    text.Children.Add(request.ReviewEditor(row));

                var rowLayout = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Auto),
                        new ColumnDefinition(GridLength.Star)
                    },
                    ColumnSpacing = 8,
                    HorizontalOptions = LayoutOptions.Fill
                };
                Grid.SetColumn(check, 0);
                Grid.SetColumn(text, 1);
                rowLayout.Children.Add(check);
                rowLayout.Children.Add(text);

                list.Children.Add((new Frame
                {
                    Padding = 8,
                    CornerRadius = 6,
                    HorizontalOptions = LayoutOptions.Fill,
                    Content = rowLayout
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface)
                  .ThemeColor(Frame.BorderColorProperty, ThemeKey.Separator));
            }
            UpdateCounts();
        }

        void ApplySort(int sortIndex, bool resetPage = true)
        {
            activeSortIndex = sortIndex;
            displayOrder = Enumerable.Range(0, rows.Count).ToList();
            if (sortIndex >= 0 && sortIndex < request.ReviewSorts.Count)
            {
                var comparison = request.ReviewSorts[sortIndex].Comparison;
                var checkedRows = rows.Where((_, index) => selected[index]).ToList();
                displayOrder.Sort((left, right) => comparison(rows[left], rows[right], checkedRows));
            }
            if (resetPage) pageIndex = 0;
            pageIndex = Math.Min(pageIndex, pageCount - 1);
            BuildPage();
        }

        previous.Clicked += (_, _) => { if (pageIndex > 0) { pageIndex--; BuildPage(); } };
        next.Clicked += (_, _) => { if (pageIndex + 1 < pageCount) { pageIndex++; BuildPage(); } };
        checkAll.Clicked += (_, _) =>
        {
            for (int index = 0; index < rows.Count; index++)
                selected[index] = request.ReviewValidation?.Invoke(rows[index]) == null;
            ApplySort(activeSortIndex, resetPage: false);
        };
        uncheckAll.Clicked += (_, _) => { Array.Fill(selected, false); ApplySort(activeSortIndex, resetPage: false); };

        var apply = (new Button { Text = request.ApplyButtonText, CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancel = (new Button { Text = "Cancel", CornerRadius = 8 })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.DisabledButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        void Finish(IReadOnlyList<T>? result)
        {
            popup?.Close();
            completion.TrySetResult(result);
        }
        apply.Clicked += async (_, _) =>
        {
            var invalid = rows.Where((_, index) => selected[index])
                .Select(row => request.ReviewValidation?.Invoke(row))
                .FirstOrDefault(error => error != null);
            if (invalid != null)
            {
                await page.DisplayAlert("Invalid recommendation", invalid, "OK");
                return;
            }
            Finish(rows.Where((_, index) => selected[index]).ToList());
        };
        cancel.Clicked += (_, _) => Finish(null);

        var sortPicker = (new Picker())
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
        foreach (var sort in request.ReviewSorts) sortPicker.Items.Add(sort.Name);
        var sortRow = new Grid
        {
            IsVisible = request.ReviewSorts.Count > 0,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 8,
            HorizontalOptions = LayoutOptions.Fill
        };
        var sortLabel = (new Label
        {
            Text = "Sort:",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        Grid.SetColumn(sortLabel, 0);
        Grid.SetColumn(sortPicker, 1);
        sortRow.Children.Add(sortLabel);
        sortRow.Children.Add(sortPicker);
        if (request.ReviewSorts.Count > 0)
        {
            sortPicker.SelectedIndex = 0;
            sortPicker.SelectedIndexChanged += (_, _) => ApplySort(sortPicker.SelectedIndex);
        }

        var title = (new Label
        {
            Text = request.ReviewTitle,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap,
            HorizontalOptions = LayoutOptions.Fill
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var instructions = (new Label
        {
            Text = request.SingleSelection ? "Choose one row to use." : "Untick any rows you do not want to save.",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap,
            HorizontalOptions = LayoutOptions.Fill
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
        var selectionControls = new FlexLayout
        {
            IsVisible = !request.SingleSelection,
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children = { checkAll, uncheckAll, checkedLabel }
        };
        foreach (var quickSelection in request.ReviewQuickSelections)
        {
            var option = quickSelection;
            var button = (new Button { Text = option.Label, CornerRadius = 6, FontSize = 11 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) =>
            {
                for (int index = 0; index < rows.Count; index++)
                    if (option.Matches(rows[index]) && request.ReviewValidation?.Invoke(rows[index]) == null)
                        selected[index] = true;
                ApplySort(activeSortIndex, resetPage: false);
            };
            selectionControls.Children.Add(button);
        }
        foreach (var bulkAction in request.ReviewBulkActions)
        {
            var option = bulkAction;
            var button = (new Button { Text = option.Label, CornerRadius = 6, FontSize = 11 })
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
                .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) =>
            {
                option.Run(rows, selected);
                ApplySort(activeSortIndex, resetPage: false);
            };
            selectionControls.Children.Add(button);
        }
        var pagingControls = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center,
            Children = { previous, pageLabel, next }
        };
        var actionControls = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            JustifyContent = Microsoft.Maui.Layouts.FlexJustify.End,
            Children = { cancel, apply }
        };
        var header = new VerticalStackLayout
        {
            Spacing = 10,
            Children = { title, instructions, sortRow, selectionControls }
        };
        string intro = request.ReviewIntroText?.Invoke() ?? "";
        if (!string.IsNullOrWhiteSpace(intro))
            header.Children.Insert(1, (new Label { Text = intro, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
        var footer = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { pagingControls, actionControls }
        };
        if (request.ReviewSorts.Count > 0) ApplySort(0);
        else BuildPage();
        popup = ViewportPopup.Show(
            page,
            list,
            footer,
            header,
            maximumWidth: 900,
            maximumHeight: 760);
        return await completion.Task;
    }
}
