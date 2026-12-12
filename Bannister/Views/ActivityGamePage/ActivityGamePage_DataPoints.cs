using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ActivityGamePage
{
    private readonly CompanionService _companionService;
    private Button _dataPointsButton = null!;

    private Button BuildDataPointsButton()
    {
        _dataPointsButton = (new Button
        {
            Text = "Data points",
            CornerRadius = 8,
            FontSize = 13,
            IsVisible = false
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _dataPointsButton.Clicked += OnDataPointsClicked;
        return _dataPointsButton;
    }

    private async void OnDataPointsClicked(object? sender, EventArgs e)
    {
        if (_isGroupingMode || _game is not { } game || !_dataPointsButton.IsEnabled)
            return;

        _dataPointsButton.IsEnabled = false;
        try
        {
            var username = _auth.CurrentUsername;
            var gamesById = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase)
            {
                [game.GameId] = game
            };
            var points = new List<CompanionDataPoint>();
            // Legacy personas can still own points until the Context Game is opened.
            foreach (var companion in await _companionService.GetCompanionsAsync(username))
            {
                var companionPoints = await _companionService.GetPointsAsync(username, companion.Id);
                points.AddRange(companionPoints.Where(point =>
                    string.Equals(point.GameId, game.GameId, StringComparison.OrdinalIgnoreCase)));
            }

            var displayMode = _privacyMode.GetDisplayMode(username);
            ShowDataPointsPopup(game.DisplayName, points
                .Where(point => CompanionService.IsVisibleInDisplayMode(point, gamesById, displayMode))
                .OrderByDescending(point => point.Priority)
                .ThenByDescending(point => point.CreatedAt));
        }
        catch (Exception ex)
        {
            await DisplayAlert("Data points", ex.Message, "OK");
        }
        finally
        {
            _dataPointsButton.IsEnabled = true;
        }
    }

    private void ShowDataPointsPopup(string gameName, IEnumerable<CompanionDataPoint> points)
    {
        var list = new VerticalStackLayout { Spacing = 8 };
        foreach (var point in points)
        {
            var text = (new Label { Text = point.Text, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            var details = (new Label
            {
                Text = string.IsNullOrWhiteSpace(point.Category)
                    ? $"Priority {point.Priority}"
                    : $"Priority {point.Priority} · {point.Category}",
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
            list.Children.Add((new Frame
            {
                Padding = 10,
                CornerRadius = 8,
                HasShadow = false,
                Content = new VerticalStackLayout { Spacing = 4, Children = { text, details } }
            }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondarySurface)
              .ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator));
        }

        if (list.Children.Count == 0)
            list.Children.Add((new Label { Text = "No active data points to show for this game." })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));

        var header = (new Label
        {
            Text = $"Data points · {gameName}",
            FontSize = 19,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var edit = (new Button { Text = "Edit in The Context Game", IsEnabled = !_db.IsReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        var close = (new Button { Text = "Close" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        var footer = new VerticalStackLayout { Spacing = 6, Children = { edit, close } };
        var popup = ViewportPopup.Show(this, list, footer, header, maximumWidth: 640, maximumHeight: 680);

        close.Clicked += (_, _) => popup.Close();
        edit.Clicked += async (_, _) =>
        {
            if (_db.IsReadOnly)
                return;

            popup.Close();
            try
            {
                await OuterGameGatePage.OpenAsync(Navigation, _auth, _games, _activities,
                    CompanionService.Requirements,
                    () => new CompanionsPage(_auth, _companionService, _games, _privacyMode));
            }
            catch (Exception ex)
            {
                await DisplayAlert("The Context Game", ex.Message, "OK");
            }
        };
    }
}
