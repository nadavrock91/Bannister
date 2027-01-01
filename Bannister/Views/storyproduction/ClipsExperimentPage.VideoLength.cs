using Bannister.Models;
using Bannister.Services;
using System.Globalization;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private delegate bool ReadVideoLength(out long? seconds);
    private sealed record VideoLengthFields(View Body, ReadVideoLength TryRead);

    private static VideoLengthFields CreateVideoLengthFields(long? totalSeconds)
    {
        Editor Part(string placeholder, long? value) => MediaDialogs.StyleEditor(new Editor {
            Placeholder = placeholder, Text = value?.ToString(CultureInfo.InvariantCulture) ?? "",
            Keyboard = Keyboard.Numeric, WidthRequest = 76, MinimumHeightRequest = 48,
            AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14 });
        var hours = Part("Hours", totalSeconds / 3600);
        var minutes = Part("Minutes", totalSeconds / 60 % 60);
        var seconds = Part("Seconds", totalSeconds % 60);
        var error = new Label { FontSize = 13, LineBreakMode = LineBreakMode.WordWrap }
            .ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText);
        bool Read(out long? value)
        {
            bool valid = VideoPostLength.TryParse(hours.Text ?? "", minutes.Text ?? "", seconds.Text ?? "",
                out value, out string message);
            error.Text = message; error.IsVisible = !valid;
            return valid;
        }
        // Preserve the complete paste, including all lines. Never filter it down to a
        // misleading partial number: invalid content stays visible and cannot be saved.
        foreach (var editor in new[] { hours, minutes, seconds }) editor.TextChanged += (_, _) => Read(out _);
        var fields = new HorizontalStackLayout { Spacing = 6 };
        foreach (var (label, editor) in new[] { ("Hours", hours), ("Minutes", minutes), ("Seconds", seconds) })
            fields.Children.Add(new VerticalStackLayout { Spacing = 2, Children = {
                new Label { Text = label, FontSize = 12 }.ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2), editor } });
        Read(out _);
        return new VideoLengthFields(new VerticalStackLayout { Spacing = 5, Children = {
            new Label { Text = "Video length (optional)", FontSize = 14 }
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), fields, error } }, Read);
    }

    private View BuildPostLengthEditor(ClipsPost post)
    {
        var label = new Label { Text = "Length: " + (VideoPostLength.Format(post.VideoLengthSeconds) is { Length: > 0 } text ? text : "Not set"), FontSize = 14 }
            .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var body = new VerticalStackLayout { Spacing = 5, Children = { label } };
        if (_service.IsReadOnly) return body;
        var fields = CreateVideoLengthFields(post.VideoLengthSeconds);
        var save = MakeButton("Save length", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
        save.HorizontalOptions = LayoutOptions.Start;
        save.Clicked += async (_, _) => {
            if (_busy || !fields.TryRead(out var length)) return;
            _busy = true; _trackPicker.IsEnabled = false; long? previous = post.VideoLengthSeconds;
            try {
                post.VideoLengthSeconds = length;
                await _service.SavePostAsync(post);
                label.Text = "Length: " + (VideoPostLength.Format(length) is { Length: > 0 } value ? value : "Not set");
            }
            catch (Exception ex) {
                post.VideoLengthSeconds = previous;
                System.Diagnostics.Debug.WriteLine($"[Video Experiments] Save length failed: {ex}");
                await DisplayAlert("Could not save length", _redact(ex.Message), "OK"); return;
            }
            finally { _busy = false; _trackPicker.IsEnabled = true; }
            await RefreshAsync();
        };
        body.Children.Add(fields.Body); body.Children.Add(save);
        return body;
    }

    private View BuildPostsOverview(List<ClipsPost> posts, List<ClipsExperimentItem> items,
        Dictionary<int, List<ClipsPostPlatformData>> platformData)
    {
        var ordered = posts.OrderByDescending(p => p.PostedDate).ThenByDescending(p => p.Id).ToList();
        var rows = ordered.Select(post => new List<string> { _redact(post.Title), _redact(post.Concept),
            VideoPostLength.Format(post.VideoLengthSeconds), post.PostedDate.ToString("dd MMM yyyy"),
            FindExperimentForPost(post, items) is { } item ? $"Exp {item.Number}" : "Unassigned" }).ToList();
        var grid = DataGridView.Create(new List<string> { "Post", "Concept", "Length", "Date", "Experiment" }, rows)
            .WithHeaderStyle(ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText)
            .WithAlternateRowColor(AppColors.Get(ThemeKey.RowAltBackground))
            .WithColumnWidths(90, 230).WithWrappedColumn("Post", 230).WithWrappedColumn("Concept", 230)
            .WithFontSize(13, 13).WithPageSize(0)
            .WithSortableNumberColumn("Length", index => ordered[index].VideoLengthSeconds)
            .WithSortableDateColumn("Date", index => ordered[index].PostedDate)
            .WithCellView((row, column) => {
                if (column != 0) return null;
                var button = MakeButton(_redact(ordered[row].Title), ThemeKey.CardBackground, ThemeKey.CardText1);
                button.Clicked += (_, _) => {
                    ViewportPopupHandle? popup = null;
                    var close = MakeButton("Close", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                    close.Clicked += (_, _) => popup?.Close();
                    popup = ViewportPopup.Show(this, BuildPostCard(ordered[row], items, platformData), close,
                        MediaDialogs.Label("Post details", ThemeKey.CardText1, 18), 850, 740);
                };
                return button;
            }).Build();
        return WideGrid(grid.GridView);
    }
}
