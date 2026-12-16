using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class OpeningClipPromptPage
{
    private async Task CopyFilterPromptAsync()
    {
        if (_generatedCandidates.Count == 0)
        {
            await PasteLLMResponseAsync();
            if (_generatedCandidates.Count == 0) return;
        }
        var exclusions = _doNotItems.Select(item => item.Text.ReplaceLineEndings("\n").Trim())
            .Concat(_selectedTemplateExtraDoNots.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(item => item.Trim()))
            .Where(text => text.Length > 0).ToList();
        string prompt = "Filter the list below. Remove every item that violates any exclusion, " +
            "including partial violations. Keep each surviving item completely unchanged, " +
            "in its original order and marked format, preserving the original marker numbers. " +
            "Return only survivors; do not rewrite, " +
            "renumber inside an item, add commentary, or add new ideas. " +
            PromptListTextParser.StrictFormatInstruction() + "\n\n" +
            "EXCLUSIONS\n" + (exclusions.Count == 0 ? "(none)" :
                string.Join("\n", exclusions.Select(item => "- " + item))) +
            "\nEND EXCLUSIONS\n\nLIST\n" +
            PromptListTextParser.SerializeDelimited(_generatedCandidates) + "\nEND LIST";
        await ClipboardFeedback.CopyAsync(this, prompt, "Filter prompt copied.");
    }

    private async Task SaveFilteredBatchAsync()
    {
        var result = PromptListTextParser.ParseDetailed(
            (_filteredListEditor.Text ?? "").ReplaceLineEndings("\n"),
            new IndexedPromptFields("clipPrompts", "clipTitle", "clipHook"));
        _filterStatus.Text = $"Parsed {result.Items.Count} filtered items.";
        if (result.Items.Count == 0) return;
        if (!await PromptListPreview.ShowAsync(this, result.Items, action: "Save batch")) return;
        await _filteredBatches.AddAsync(_auth.CurrentUsername, result.Items);
        _filteredListEditor.Text = "";
        _generatedListEditor.Text = "";
        _generatedCandidates.Clear();
        await RefreshFilteredBatchesAsync();
    }

    private async Task RefreshFilteredBatchesAsync()
    {
        if (_filteredBatchList == null) return;
        _filteredBatchList.Children.Clear();
        var batches = await _filteredBatches.GetAsync(_auth.CurrentUsername);
        _filterStatus.Text = $"{batches.Count} saved filtered batches · {batches.Sum(batch => batch.Items.Count)} items";
        foreach (var batch in batches)
        {
            var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            var view = FilterButton($"View {batch.Items.Count} · {batch.CreatedUtc.ToLocalTime():g}");
            view.Clicked += async (_, _) =>
                await PromptListPreview.ShowAsync(this, batch.Items, action: "Close");
            buttons.Children.Add(view);
            var delete = FilterButton("Delete batch", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) =>
            {
                await _filteredBatches.DeleteAsync(_auth.CurrentUsername, batch.Id);
                await RefreshFilteredBatchesAsync();
            };
            buttons.Children.Add(delete);
            _filteredBatchList.Children.Add(buttons);
        }
        if (batches.Count > 0)
        {
            var clear = FilterButton("Clear all batches", ThemeKey.ErrorButtonBackground);
            clear.Clicked += async (_, _) =>
            {
                if (!await DisplayAlert("Clear batches", "Delete all saved filtered batches?",
                    "Clear", "Cancel")) return;
                await _filteredBatches.ClearAsync(_auth.CurrentUsername);
                await RefreshFilteredBatchesAsync();
            };
            _filteredBatchList.Children.Add(clear);
        }
    }

    private static Button FilterButton(string title,
        ThemeKey background = ThemeKey.SecondaryButtonBackground) =>
        (new Button { Text = title, MinimumHeightRequest = 40 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

    private async Task<List<PromptListItem>> GetCombinedFilteredItemsAsync()
    {
        var batches = await _filteredBatches.GetAsync(_auth.CurrentUsername);
        return batches.SelectMany(batch => batch.Items)
            .DistinctBy(item => item.Prompt, StringComparer.Ordinal).ToList();
    }

    private async Task CombineFilteredBatchesAsync()
    {
        var combined = await GetCombinedFilteredItemsAsync();
        if (combined.Count == 0)
        {
            _filterStatus.Text = "No filtered batches to combine.";
            return;
        }
        await PrepareImageSessionForPasteAsync();
        _parsedPrompts.Clear();
        _parsedPrompts.AddRange(combined.Select(item => item.Prompt));
        _parsedTitles.Clear();
        _parsedTitles.AddRange(combined.Select((item, index) =>
            item.Title.Length > 0 ? item.Title : $"Hook {index + 1}"));
        _parsedHooks.Clear();
        _parsedHooks.AddRange(combined.Select(item => item.Hook));
        RenderParsedPrompts();
        _filterStatus.Text = $"Combined {combined.Count} unique items into Stage 5.";
    }
}
