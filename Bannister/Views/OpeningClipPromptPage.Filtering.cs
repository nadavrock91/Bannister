using Bannister.Models;
using Bannister.Services;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;

namespace Bannister.Views;

public partial class OpeningClipPromptPage
{
    private List<string> CurrentDoNotReferences() =>
        _doNotItems.Select(item => item.Text.ReplaceLineEndings(" ").Trim())
            .Concat(_selectedTemplateExtraDoNots.ReplaceLineEndings("\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(item => item.Trim()))
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private IReadOnlyList<string> ReviewDoNotReferences()
    {
        if (_lastDoNotReferences.Count > 0) return _lastDoNotReferences;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<List<string>>(
                DeviceLocalTextStore.Get(DoNotTagReferenceKeyPrefix + _auth.CurrentUsername, "[]"));
            if (saved is { Count: > 0 }) return _lastDoNotReferences = saved;
        }
        catch (System.Text.Json.JsonException) { }
        return CurrentDoNotReferences();
    }

    private async Task<List<PromptListItem>?> ReviewTaggedItemsAsync(PromptListParseResult parsed)
    {
        var references = ReviewDoNotReferences();
        var flagged = Enumerable.Range(0, parsed.Items.Count)
            .Where(index => parsed.TagAt(index).Values.Count > 0).ToList();
        var untagged = Enumerable.Range(0, parsed.Items.Count)
            .Where(index => !parsed.TagAt(index).HasLine).ToList();
        var keep = Enumerable.Range(0, parsed.Items.Count)
            .Select(index => !flagged.Contains(index)).ToArray();
        var body = new VerticalStackLayout { Spacing = 8 };
        var summary = MediaDialogs.Label("", ThemeKey.CardText1, 14);
        body.Children.Add(summary);
        var decisions = new Dictionary<int, Label>();
        static string NormalizeName(string value) => System.Text.RegularExpressions.Regex
            .Replace(value.ReplaceLineEndings(" "), @"[^\p{L}\p{N}]+", " ").Trim();
        string NameFor(string raw)
        {
            string value = raw.Trim().Trim('"', '\'', '*', '_', '[', ']', ' ');
            var number = System.Text.RegularExpressions.Regex.Match(value, @"^#?\s*(\d+)\b");
            if (number.Success && int.TryParse(number.Groups[1].Value, out int index))
                return index >= 1 && index <= references.Count
                    ? references[index - 1] : $"#{index} (unknown reference)";
            var match = references.FirstOrDefault(item =>
                string.Equals(NormalizeName(item), NormalizeName(value), StringComparison.OrdinalIgnoreCase));
            return match ?? $"{value} (unmatched reference)";
        }
        void Update()
        {
            summary.Text = $"Parsed {parsed.Items.Count} items · {flagged.Count} flagged · " +
                $"{untagged.Count} untagged · {keep.Count(value => value)} to save";
            foreach (var pair in decisions)
                pair.Value.Text = keep[pair.Key] ? "Keep" : "Remove";
        }
        void AddReviewRow(int index, string detail)
        {
            var item = parsed.Items[index];
            var card = new VerticalStackLayout { Spacing = 4 };
            card.Children.Add(MediaDialogs.Label($"{index + 1}. " +
                (item.Title.Length > 0 ? item.Title : item.Prompt.Split('\n')[0]), ThemeKey.CardText1));
            card.Children.Add(MediaDialogs.Label(detail, ThemeKey.CardText2, 12));
            var decision = MediaDialogs.Label("", ThemeKey.CardText1, 12);
            decisions[index] = decision;
            var controls = new HorizontalStackLayout { Spacing = 6 };
            var remove = MediaDialogs.Button("Remove", ThemeKey.ErrorButtonBackground);
            var retain = MediaDialogs.Button("Keep", ThemeKey.SuccessButtonBackground);
            remove.Clicked += (_, _) => { keep[index] = false; Update(); };
            retain.Clicked += (_, _) => { keep[index] = true; Update(); };
            controls.Children.Add(remove); controls.Children.Add(retain); controls.Children.Add(decision);
            card.Children.Add(controls);
            body.Children.Add(card);
        }
        if (flagged.Count > 0)
        {
            body.Children.Add(MediaDialogs.Label("Flagged items", ThemeKey.CardText1, 16));
            foreach (int index in flagged)
                AddReviewRow(index, "Matched Do Nots: " + string.Join("; ",
                    parsed.TagAt(index).Values.Select(NameFor).Distinct(StringComparer.OrdinalIgnoreCase)));
        }
        if (untagged.Count > 0)
        {
            body.Children.Add(MediaDialogs.Label("Untagged items · check these manually", ThemeKey.WarningText, 16));
            foreach (int index in untagged) AddReviewRow(index, "No DoNots line was found.");
        }
        if (flagged.Count == 0 && untagged.Count == 0)
            body.Children.Add(MediaDialogs.Label("All items have an empty DoNots tag.", ThemeKey.CardText2));
        Update();
        var footer = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        var removeFlagged = MediaDialogs.Button("Remove all flagged", ThemeKey.ErrorButtonBackground);
        var keepAll = MediaDialogs.Button("Keep all", ThemeKey.SuccessButtonBackground);
        var save = MediaDialogs.Button("Save filtered batch", ThemeKey.SuccessButtonBackground);
        var cancel = MediaDialogs.Button("Cancel", ThemeKey.NeutralButtonBackground);
        foreach (var button in new[] { removeFlagged, keepAll, save, cancel }) footer.Children.Add(button);
        removeFlagged.Clicked += (_, _) => { foreach (int index in flagged) keep[index] = false; Update(); };
        keepAll.Clicked += (_, _) => { Array.Fill(keep, true); Update(); };
        var done = new TaskCompletionSource<List<PromptListItem>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ViewportPopupHandle? popup = null;
        save.Clicked += async (_, _) =>
        {
            var accepted = parsed.Items.Where((_, index) => keep[index]).ToList();
            if (accepted.Count == 0) { summary.Text = "No items kept. Keep at least one item to save."; return; }
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(accepted);
        };
        cancel.Clicked += async (_, _) =>
        {
            if (popup != null) await popup.CloseAsync();
            done.TrySetResult(null);
        };
        popup = ViewportPopup.Show(this, body, footer,
            MediaDialogs.Label("Review Do Not tags", ThemeKey.CardText1, 18), 760, 720);
        return await done.Task;
    }

    private async Task RefreshFilteredBatchesAsync()
    {
        if (_filteredBatchList == null) return;
        _filteredBatchList.Children.Clear();
        var batches = await _filteredBatches.GetAsync(_auth.CurrentUsername);
        _filterStatus.Text = $"{batches.Count} saved filtered batches · {batches.Sum(batch => batch.Items.Count)} items";
        foreach (var batch in batches)
        {
            var content = new VerticalStackLayout { Spacing = 10 };
            content.Children.Add((new Label
            {
                Text = $"{batch.Items.Count} items · {batch.CreatedUtc.ToLocalTime():dd/MM/yyyy HH:mm}",
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1));
            var headerActions = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Star) },
                ColumnSpacing = 8
            };
            var view = FilterButton("View");
            view.Clicked += async (_, _) =>
                await PromptListPreview.ShowAsync(this, batch.Items, action: "Close",
                    copyText: items => PromptListTextParser.SerializeDelimited(items),
                    copyFeedback: "Batch copied.");
            headerActions.Add(view, 0, 0);
            var copy = FilterButton("Copy", ThemeKey.InfoButtonBackground);
            copy.Clicked += async (_, _) =>
                await CopyFilteredItemsAsync(batch.Items, "Batch copied.");
            headerActions.Add(copy, 1, 0);
            content.Children.Add(headerActions);
            string? imagePath = _filteredBatches.GetImagePath(_auth.CurrentUsername, batch);
            string? stripPath = _filteredBatches.GetStripImagePath(_auth.CurrentUsername, batch);
            var images = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Star) },
                ColumnSpacing = 8
            };
            View ImageColumn(string label, string? path, bool strip)
            {
                var column = new VerticalStackLayout { Spacing = 5 };
                column.Children.Add((new Label { Text = label, FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.WordWrap })
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                if (path == null)
                    column.Children.Add((new Frame
                    {
                        Padding = 4, HeightRequest = 84, HasShadow = false,
                        Content = (new Label { Text = "No image", HorizontalTextAlignment = TextAlignment.Center,
                            VerticalTextAlignment = TextAlignment.Center })
                            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText3)
                    }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
                        .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
                else
                    column.Children.Add(new Image
                    {
                        Source = ImageSource.FromFile(path), HeightRequest = 84,
                        Aspect = Aspect.AspectFit
                    });
                var set = FilterButton(path == null ? "Set" : "Replace", ThemeKey.InfoButtonBackground);
                set.Clicked += async (_, _) => await ChangeFilteredBatchImageAsync(batch, strip, true);
                column.Children.Add(set);
                if (path != null)
                {
                    var removeImage = FilterButton("Remove", ThemeKey.ErrorButtonBackground);
                    removeImage.Clicked += async (_, _) => await ChangeFilteredBatchImageAsync(batch, strip, false);
                    column.Children.Add(removeImage);
                }
                return column;
            }
            images.Add(ImageColumn("Start frame", imagePath, false), 0, 0);
            images.Add(ImageColumn("Strip", stripPath, true), 1, 0);
            content.Children.Add(images);
            var send = FilterButton("Send to agent batch", ThemeKey.ButtonPrimaryBackground);
            send.Clicked += async (_, _) =>
                await SendFilteredItemsToAgentBatchAsync(batch.Items, batch);
            content.Children.Add(send);
            var delete = FilterButton("Delete batch", ThemeKey.ErrorButtonBackground);
            delete.Clicked += async (_, _) =>
            {
                await _filteredBatches.DeleteAsync(_auth.CurrentUsername, batch.Id);
                await RefreshFilteredBatchesAsync();
            };
            content.Children.Add(delete);
            _filteredBatchList.Children.Add((new Frame
            {
                Padding = 12, CornerRadius = 10, HasShadow = false, Content = content
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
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
        (new Button { Text = title, HeightRequest = 44 })
        .ThemeColor(VisualElement.BackgroundColorProperty, background)
        .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

    private async Task CopyFilteredItemsAsync(IReadOnlyList<PromptListItem> items, string feedback)
    {
        if (items.Count == 0) return;
        await ClipboardFeedback.CopyAsync(this, PromptListTextParser.SerializeDelimited(items), feedback);
    }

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
            _combinedFilteredItems.Clear();
            _copyCombinedButton.IsVisible = false;
            _sendCombinedButton.IsVisible = false;
            _filterStatus.Text = "No filtered batches to combine.";
            return;
        }
        _combinedFilteredItems.Clear();
        _combinedFilteredItems.AddRange(combined);
        _copyCombinedButton.IsVisible = true;
        _sendCombinedButton.IsVisible = true;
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

    private async Task ChangeFilteredBatchImageAsync(OpeningClipFilteredBatch batch, bool strip,
        bool? replace = null)
    {
        _batchFiles ??= Handler?.MauiContext?.Services.GetService<IAgentBatchFilePlatform>();
        if (_batchFiles == null) return;
        bool hasImage = (strip ? _filteredBatches.GetStripImagePath(_auth.CurrentUsername, batch) :
            _filteredBatches.GetImagePath(_auth.CurrentUsername, batch)) != null;
        if (hasImage && replace == false)
        {
            if (strip) await _filteredBatches.RemoveStripImageAsync(_auth.CurrentUsername, batch.Id);
            else await _filteredBatches.RemoveImageAsync(_auth.CurrentUsername, batch.Id);
            await RefreshFilteredBatchesAsync();
            return;
        }
        if (hasImage && replace == null)
        {
            string? action = await MediaDialogs.ChooseAsync(this, strip ? "Strip image" : "Start frame image",
                "Choose what to do with this image.", "Replace image", "Remove image");
            if (action == null) return;
            if (action == "Remove image")
            {
                if (strip) await _filteredBatches.RemoveStripImageAsync(_auth.CurrentUsername, batch.Id);
                else await _filteredBatches.RemoveImageAsync(_auth.CurrentUsername, batch.Id);
                await RefreshFilteredBatchesAsync();
                return;
            }
        }
        var picked = await _batchFiles.PickSingleImageAsync();
        if (picked == null) return;
        try
        {
            if (strip) await _filteredBatches.SetStripImageAsync(_auth.CurrentUsername, batch.Id, picked);
            else await _filteredBatches.SetImageAsync(_auth.CurrentUsername, batch.Id, picked);
            await RefreshFilteredBatchesAsync();
        }
        catch (Exception ex)
        {
            await MediaDialogs.NoticeAsync(this, "Image unavailable", ex.Message);
        }
    }

    private async Task SendFilteredItemsToAgentBatchAsync(
        IReadOnlyList<PromptListItem> items, OpeningClipFilteredBatch? savedBatch)
    {
        if (items.Count == 0) return;
        _batchStores ??= Handler?.MauiContext?.Services.GetService<AgentBatchStoreSelector>();
        _batchFiles ??= Handler?.MauiContext?.Services.GetService<IAgentBatchFilePlatform>();
        if (_batchStores == null || _batchFiles == null)
        {
            await MediaDialogs.NoticeAsync(this, "Agent batch unavailable",
                "Agent batch services are unavailable on this device.");
            return;
        }
        if (savedBatch != null && _filteredBatches.GetImagePath(_auth.CurrentUsername, savedBatch) == null)
        {
            await MediaDialogs.NoticeAsync(this, "Choose an image",
                "Choose an image for this filtered batch before sending it.");
            await ChangeFilteredBatchImageAsync(savedBatch, false);
            savedBatch = (await _filteredBatches.GetAsync(_auth.CurrentUsername))
                .FirstOrDefault(batch => batch.Id == savedBatch.Id);
            if (savedBatch == null || _filteredBatches.GetImagePath(_auth.CurrentUsername, savedBatch) == null)
                return;
        }
        AgentBatchInputFile? input;
        if (savedBatch == null)
            input = await _batchFiles.PickSingleImageAsync();
        else
        {
            string path = _filteredBatches.GetImagePath(_auth.CurrentUsername, savedBatch)!;
            input = new AgentBatchInputFile(savedBatch.OriginalImageFileName ?? Path.GetFileName(path),
                () => Task.FromResult<Stream>(File.OpenRead(path)));
        }
        if (input == null) return;
        AgentBatchInputFile? stripInput = null;
        if (savedBatch != null)
        {
            string? path = _filteredBatches.GetStripImagePath(_auth.CurrentUsername, savedBatch);
            if (path != null)
                stripInput = new AgentBatchInputFile(savedBatch.OriginalStripImageFileName ?? Path.GetFileName(path),
                    () => Task.FromResult<Stream>(File.OpenRead(path)));
        }
        else
        {
            string? stripChoice = await MediaDialogs.ChooseAsync(this, "Strip image",
                "Add an optional strip image for this combined list?", "Choose strip image", "Start frame only");
            if (stripChoice == null) return;
            if (stripChoice == "Choose strip image")
                stripInput = await _batchFiles.PickSingleImageAsync();
        }
        try
        {
            var store = _batchStores.Current;
            var batches = await store.GetBatchesAsync(_auth.CurrentUsername, Area);
            string[] choices = batches.Select((batch, index) =>
                $"{index + 1}. {batch.Name}" +
                (store.CanEdit(batch) ? "" : " (copy to this device)")).ToArray();
            string? choice = await MediaDialogs.ChooseAsync(this, "Send to agent batch",
                "Choose a destination for this image and its prompts.",
                ["New agent batch", .. choices]);
            if (choice == null) return;
            AgentBatch target;
            if (choice == "New agent batch")
            {
                string? name = await MediaDialogs.TextAsync(this, "New agent batch",
                    $"Opening clip batch {DateTime.Now:yyyy-MM-dd HH-mm}");
                if (name == null) return;
                if (string.IsNullOrWhiteSpace(name))
                {
                    await MediaDialogs.NoticeAsync(this, "Name needed", "Enter a batch name.");
                    return;
                }
                target = await store.CreateBatchAsync(_auth.CurrentUsername, Area, name,
                    "10-second 9:16 480p clips", 10);
            }
            else
            {
                int index = Array.IndexOf(choices, choice);
                if (index < 0) return;
                target = batches[index];
                if (!store.CanEdit(target)) target = await store.CopyToDeviceAsync(target);
            }
            var existing = await store.GetImagesAsync(target);
            await using var source = await input.OpenReadAsync();
            byte[] sourceHash = await SHA256.HashDataAsync(source);
            AgentBatchImage? duplicate = null;
            foreach (var candidate in existing.Where(store.ImageFileExists))
            {
                await using var candidateStream = File.OpenRead(store.GetImagePath(candidate));
                if (sourceHash.SequenceEqual(await SHA256.HashDataAsync(candidateStream)))
                {
                    duplicate = candidate;
                    break;
                }
            }
            string promptsText = PromptListTextParser.Serialize(
                items.Select(PromptListTextParser.WithoutDoNotMetadata));
            if (duplicate != null)
            {
                string? duplicateAction = await MediaDialogs.ChooseAsync(this, "Image already in batch",
                    "This image is already in the agent batch. Replace its prompts or add it again?",
                    "Replace prompts", "Add again");
                if (duplicateAction == null) return;
                if (duplicateAction == "Replace prompts")
                {
                    duplicate.PromptsText = promptsText;
                    await store.SetStripImageAsync(target, duplicate, stripInput);
                    await store.UpdateImageAsync(target, duplicate);
                    await ConfirmAgentBatchSendAsync(target, items.Count);
                    return;
                }
            }
            await store.AddFilesAsync(target, [input]);
            var after = await store.GetImagesAsync(target);
            var added = after.FirstOrDefault(image => existing.All(old => old.Id != image.Id)) ??
                after.FirstOrDefault(image => existing.Any(old => old.Id == image.Id &&
                    !store.ImageFileExists(old) && store.ImageFileExists(image) &&
                    string.Equals(old.OriginalFileName, input.FileName, StringComparison.OrdinalIgnoreCase)));
            if (added == null) throw new InvalidOperationException("The added image could not be found.");
            added.PromptsText = promptsText;
            if (stripInput != null) await store.SetStripImageAsync(target, added, stripInput);
            await store.UpdateImageAsync(target, added);
            await ConfirmAgentBatchSendAsync(target, items.Count);
        }
        catch (Exception ex)
        {
            await MediaDialogs.NoticeAsync(this, "Could not send to agent batch", ex.Message);
        }
    }

    private async Task ConfirmAgentBatchSendAsync(AgentBatch target, int count)
    {
        string? choice = await MediaDialogs.ChooseAsync(this, "Sent to agent batch",
            $"Added {count} prompts to {target.Name}.", "Open agent batch", "Done");
        if (choice == "Open agent batch") await OpenAgentBatchesAsync(target);
    }
}
