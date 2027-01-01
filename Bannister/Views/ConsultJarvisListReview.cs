using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bannister.Services;

namespace Bannister.Views;

public enum ConsultJarvisFieldKind { Text, Integer, Choice }
public sealed record ConsultJarvisChoice(string Value, string Label);
public sealed record ConsultJarvisRecommendationField(string Property, string Label,
    ConsultJarvisFieldKind Kind = ConsultJarvisFieldKind.Text, IReadOnlyList<ConsultJarvisChoice>? Choices = null);
public sealed record ConsultJarvisRecommendationItem(string Title, IReadOnlyList<string> Lines,
    IReadOnlyList<ConsultJarvisRecommendationField>? Fields = null, string? Warning = null);

/// <summary>
/// Optional reusable checklist for a JSON array in a page recommendation. Each item
/// can expose text, integer and choice fields. Only checked, valid edited items are
/// returned through the request's ApplyRecommendation/TryApplyRecommendation callback.
/// The rest of the recommendation object is preserved. No edits are saved here.
/// </summary>
public sealed record ConsultJarvisRecommendationList(string ItemsProperty,
    Func<JsonElement, ConsultJarvisRecommendationItem> DescribeItem,
    Func<JsonElement, string?> ValidateItem, string ApplyLabel = "Apply selected recommendations");

internal static class ConsultJarvisListReview
{
    private sealed class Row(JsonObject? value)
    {
        public JsonObject? Value = value;
        public CheckBox Check = new() { IsChecked = true };
        public Label Error = new() { FontSize = 14, LineBreakMode = LineBreakMode.WordWrap };
        public Dictionary<string, string> FieldErrors = [];
        public string? Validation;
    }

    internal static View Build(JsonElement recommendation, ConsultJarvisRecommendationList schema,
        Func<string, string> redact, bool readOnly, Func<JsonElement, Task> apply)
    {
        var body = new VerticalStackLayout { Spacing = 10 };
        Label Text(string value, double size = 14) => new Label { Text = redact(value), FontSize = size,
            LineBreakMode = LineBreakMode.WordWrap }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        Button Button(string text) => new Button { Text = text, MinimumHeightRequest = 40, FontSize = 13 }
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        if (recommendation.ValueKind != JsonValueKind.Object || !recommendation.TryGetProperty(schema.ItemsProperty, out var items) ||
            items.ValueKind != JsonValueKind.Array) {
            body.Children.Add(Text($"The recommendation must contain a '{schema.ItemsProperty}' array.")); return body;
        }
        var rows = new List<Row>();
        var summary = Text("");
        var all = Button("Check all"); var none = Button("Uncheck all");
        var submit = Button(schema.ApplyLabel); bool applying = false;
        all.IsEnabled = none.IsEnabled = !readOnly;
        body.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { all, none } });
        body.Children.Add(summary);
        void Validate(Row row)
        {
            try { row.Validation = row.Value == null ? "This item must be a JSON object." :
                schema.ValidateItem(JsonSerializer.SerializeToElement(row.Value)); }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"[Consult Jarvis] List item validation failed: {ex}");
                row.Validation = "This item could not be validated.";
            }
            var errors = row.FieldErrors.Values.Concat(row.Validation == null ? [] : new[] { row.Validation });
            row.Error.Text = redact(string.Join("\n", errors)); row.Error.IsVisible = row.Error.Text.Length > 0;
        }
        void Refresh()
        {
            foreach (var row in rows) Validate(row);
            int valid = rows.Count(r => r.Check.IsChecked && r.Validation == null && r.FieldErrors.Count == 0);
            int invalid = rows.Count(r => r.Check.IsChecked && (r.Validation != null || r.FieldErrors.Count > 0));
            summary.Text = redact($"{valid} valid item(s) selected" + (invalid > 0 ? $"; {invalid} invalid selected item(s) will be skipped. Fix or uncheck the marked items." : "."));
            submit.IsEnabled = !readOnly && !applying && valid > 0;
        }
        int index = 0;
        foreach (var proposed in items.EnumerateArray()) {
            index++;
            var row = new Row(proposed.ValueKind == JsonValueKind.Object ? JsonNode.Parse(proposed.GetRawText())!.AsObject() : null);
            rows.Add(row); row.Check.IsEnabled = !readOnly;
            row.Check.ThemeColor(CheckBox.ColorProperty, ThemeKey.ButtonPrimaryBackground);
            row.Error.ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText);
            ConsultJarvisRecommendationItem description;
            try { description = schema.DescribeItem(proposed); }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"[Consult Jarvis] List item description failed: {ex}");
                description = new($"Recommendation {index}", ["This item could not be read. It will be skipped unless corrected in the reply."]);
            }
            var title = Text(description.Title, 17); title.FontAttributes = FontAttributes.Bold;
            var heading = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
            heading.Add(row.Check, 0); heading.Add(title, 1);
            var card = new VerticalStackLayout { Spacing = 7, Children = { heading } };
            var details = new VerticalStackLayout { Spacing = 5 };
            foreach (string line in description.Lines) details.Children.Add(Text(line));
            card.Children.Add(details);
            var warning = Text(description.Warning ?? ""); warning.IsVisible = !string.IsNullOrWhiteSpace(description.Warning);
            warning.ThemeColor(Label.TextColorProperty, ThemeKey.WarningText); card.Children.Add(warning);
            void UpdateDescription() {
                if (row.Value == null) return;
                try {
                    var updated = schema.DescribeItem(JsonSerializer.SerializeToElement(row.Value));
                    title.Text = redact(updated.Title); warning.Text = redact(updated.Warning ?? "");
                    warning.IsVisible = !string.IsNullOrWhiteSpace(updated.Warning);
                    for (int n = 0; n < updated.Lines.Count; n++) {
                        if (n < details.Children.Count && details.Children[n] is Label label) label.Text = redact(updated.Lines[n]);
                        else details.Children.Add(Text(updated.Lines[n]));
                    }
                    while (details.Children.Count > updated.Lines.Count) details.Children.RemoveAt(details.Children.Count - 1);
                }
                catch { /* Validation below reports malformed fields. */ }
            }
            foreach (var field in description.Fields ?? []) {
                card.Children.Add(Text(field.Label));
                if (field.Kind == ConsultJarvisFieldKind.Choice) {
                    var choices = field.Choices ?? [];
                    string value = row.Value?[field.Property]?.ToString() ?? "";
                    var picker = MediaDialogs.StylePicker(new Picker { Title = "Choose " + field.Label,
                        ItemsSource = choices.Select(c => redact(c.Label)).ToArray(), IsEnabled = !readOnly,
                        SelectedIndex = choices.ToList().FindIndex(c => string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase)) });
                    picker.SelectedIndexChanged += (_, _) => {
                        if (row.Value != null && picker.SelectedIndex >= 0) row.Value[field.Property] = choices[picker.SelectedIndex].Value;
                        UpdateDescription();
                        Refresh();
                    };
                    card.Children.Add(picker);
                }
                else {
                    var editor = MediaDialogs.StyleEditor(new Editor { Text = row.Value?[field.Property]?.ToString() ?? "",
                        IsReadOnly = readOnly, MinimumHeightRequest = 56, AutoSize = EditorAutoSizeOption.TextChanges,
                        Keyboard = field.Kind == ConsultJarvisFieldKind.Integer ? Keyboard.Numeric : Keyboard.Default });
                    editor.TextChanged += (_, _) => {
                        if (row.Value == null) return;
                        string value = editor.Text ?? "";
                        row.FieldErrors.Remove(field.Property);
                        if (field.Kind == ConsultJarvisFieldKind.Integer) {
                            if (string.IsNullOrWhiteSpace(value)) row.Value[field.Property] = null;
                            else if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)) row.Value[field.Property] = number;
                            else row.FieldErrors[field.Property] = field.Label + " must be a whole number. All pasted lines are kept; correct this value before applying.";
                        }
                        else row.Value[field.Property] = value;
                        UpdateDescription();
                        Refresh();
                    };
                    card.Children.Add(editor);
                }
            }
            row.Check.CheckedChanged += (_, _) => Refresh();
            card.Children.Add(row.Error);
            body.Children.Add(new Border { Content = card, Padding = 12 }
                .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
                .ThemeColor(Border.StrokeProperty, ThemeKey.Separator));
        }
        all.Clicked += (_, _) => { foreach (var row in rows) row.Check.IsChecked = true; Refresh(); };
        none.Clicked += (_, _) => { foreach (var row in rows) row.Check.IsChecked = false; Refresh(); };
        submit.Clicked += async (_, _) => {
            if (readOnly || applying) return;
            Refresh(); if (!submit.IsEnabled) return;
            applying = true; Refresh();
            try {
                var selected = new JsonArray();
                foreach (var row in rows.Where(r => r.Check.IsChecked && r.Validation == null && r.FieldErrors.Count == 0)) selected.Add(row.Value!.DeepClone());
                var result = JsonNode.Parse(recommendation.GetRawText())!.AsObject();
                result[schema.ItemsProperty] = selected;
                await apply(JsonSerializer.SerializeToElement(result));
            }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"[Consult Jarvis] Applying list recommendation failed: {ex}");
                summary.Text = redact("Could not apply selected recommendations: " + ex.Message);
            }
            finally { applying = false; submit.IsEnabled = !readOnly && rows.Any(r => r.Check.IsChecked && r.Validation == null && r.FieldErrors.Count == 0); }
        };
        if (rows.Count == 0) body.Children.Add(Text("No recommended items were returned."));
        if (readOnly) body.Children.Add(Text("View only. Apply recommendations on your primary device."));
        body.Children.Add(submit); Refresh();
        return body;
    }
}
