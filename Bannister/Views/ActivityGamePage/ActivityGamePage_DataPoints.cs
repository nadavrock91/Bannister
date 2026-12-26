using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ActivityGamePage
{
    private readonly CompanionService _companionService;
    private Button _dataPointsButton = null!;
    private Button _interviewGameButton = null!;

    private Button BuildInterviewGameButton()
    {
        _interviewGameButton = (new Button { Text = "Interview about this game",
            CornerRadius = 8, FontSize = 13, IsVisible = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _interviewGameButton.Clicked += async (_, _) =>
        {
            if (!_isGroupingMode && _game is { } game)
                await ContextGameQuickInterview.ShowAsync(this, game);
        };
        return _interviewGameButton;
    }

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
            var privateActivityNames = (await _activities.GetActivitiesIncludingInactiveAsync(username))
                .Where(activity => activity.IsImageOnly)
                .Select(activity => activity.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            ShowDataPointsPopup(game.DisplayName, points
                .Where(point => CompanionService.IsVisibleInDisplayMode(point, gamesById, displayMode))
                .OrderByDescending(point => point.Priority)
                .ThenByDescending(point => point.CreatedAt), privateActivityNames);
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

    private void ShowDataPointsPopup(string gameName, IEnumerable<CompanionDataPoint> points,
        IReadOnlySet<string> privateActivityNames)
    {
        var displayed = points.ToList();
        var list = new VerticalStackLayout { Spacing = 8 };
        foreach (var point in displayed)
        {
            var text = (new Label { Text = point.Text, LineBreakMode = LineBreakMode.WordWrap })
                .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
            bool privateCategory = point.Category != null && privateActivityNames.Contains(point.Category);
            var details = (new Label
            {
                Text = string.IsNullOrWhiteSpace(point.Category)
                    ? $"Priority {point.Priority}"
                    : $"Priority {point.Priority} · {(privateCategory ? "Private activity category" : point.Category)}",
                FontSize = 12,
                LineBreakMode = LineBreakMode.WordWrap
            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2);
            if (point.FocusPointId.HasValue) details.Text += " · also in Focus";
            var itemContent = new VerticalStackLayout { Spacing = 4, Children = { text, details } };
            if (privateCategory)
            {
                var reveal = new Button { Text = "Reveal category", FontSize = 12 };
                reveal.Clicked += (_, _) => ActivityNameView.ShowFullName(this, point.Category!);
                itemContent.Children.Add(reveal);
            }
            list.Children.Add((new Frame
            {
                Padding = 10,
                CornerRadius = 8,
                HasShadow = false,
                Content = itemContent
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
        var addPoint = (new Button { Text = "+ Add Data Point", IsEnabled = !_db.IsReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var place = (new Button { Text = "Place in Focus Context",
            IsVisible = !_db.IsReadOnly && _game != null &&
                string.Equals(FocusPlacementFlow.LinkedGameId(_auth.CurrentUsername),
                    _game.GameId, StringComparison.OrdinalIgnoreCase) &&
                displayed.Any(point => !point.FocusPointId.HasValue &&
                    string.Equals(point.GameId, _game.GameId, StringComparison.OrdinalIgnoreCase)) })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        var interview = (new Button { Text = "Interview about this game" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var close = (new Button { Text = "Close" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        var footer = new VerticalStackLayout { Spacing = 6, Children = { interview, addPoint, place, edit, close } };
        var popup = ViewportPopup.Show(this, list, footer, header, maximumWidth: 640, maximumHeight: 680);

        close.Clicked += (_, _) => popup.Close();
        place.Clicked += async (_, _) =>
        {
            popup.Close();
            await FocusPlacementFlow.OfferAsync(this, _auth.CurrentUsername,
                displayed.Where(point => !point.FocusPointId.HasValue).Select(point => point.Id).ToList());
        };
        interview.Clicked += async (_, _) =>
        {
            popup.Close();
            if (_game is { } game)
            {
                if (await ContextGameQuickInterview.ShowAsync(this, game))
                    OnDataPointsClicked(null, EventArgs.Empty);
            }
        };
        async Task OpenContextGameAsync(bool openAdd)
        {
            if (_db.IsReadOnly)
                return;

            popup.Close();
            try
            {
                await OuterGameGatePage.OpenAsync(Navigation, _auth, _games, _activities,
                    CompanionService.Requirements,
                    () => new CompanionsPage(_auth, _companionService, _games, _privacyMode,
                        initialGameId: _game?.GameId, openAddOnAppearing: openAdd));
            }
            catch (Exception ex)
            {
                await DisplayAlert("The Context Game", ex.Message, "OK");
            }
        }
        edit.Clicked += async (_, _) => await OpenContextGameAsync(false);
        addPoint.Clicked += async (_, _) => await OpenContextGameAsync(true);
    }
}
