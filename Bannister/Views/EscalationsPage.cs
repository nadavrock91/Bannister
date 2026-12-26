using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class EscalationsPage : ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly GameService _gamesService;
    private readonly ActivityService _activitiesService;
    private readonly PrivacyModeService _privacy;
    private readonly EscalationHistoryService _history;
    private readonly DatabaseService _database;
    private readonly string? _initialGameId;
    private readonly VerticalStackLayout _content = new() { Padding = 18, Spacing = 16 };
    private bool _loading;
    private List<Activity> _allActivities = [];

    public EscalationsPage(AuthService auth, GameService games, ActivityService activities,
        PrivacyModeService privacy, EscalationHistoryService history,
        DatabaseService database, string? initialGameId = null)
    {
        _auth = auth;
        _gamesService = games;
        _activitiesService = activities;
        _privacy = privacy;
        _history = history;
        _database = database;
        _initialGameId = initialGameId;
        Title = "Escalations";
        Content = new ScrollView { Content = _content };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private Label PageText(string text, int size = 15, bool bold = false) =>
        (new Label { Text = text, FontSize = size, FontAttributes = bold ?
            FontAttributes.Bold : FontAttributes.None, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);

    private Label CardText(string text, int size = 14, bool bold = false) =>
        (new Label { Text = text, FontSize = size, FontAttributes = bold ?
            FontAttributes.Bold : FontAttributes.None, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

    private Button Button(string text, Func<Task> action, bool writable = false)
    {
        var button = (new Button { Text = text, IsEnabled = !writable || !_database.IsReadOnly })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Microsoft.Maui.Controls.Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) => await action();
        return button;
    }

    private Border Card(View child) => (new Border { Padding = 12,
        StrokeThickness = 1, Content = child })
        .ThemeColor(Border.StrokeProperty, ThemeKey.Separator)
        .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            _content.Children.Clear();

            var mode = _privacy.GetDisplayMode(_auth.CurrentUsername);
            var allGames = (await _gamesService.GetGamesAsync(_auth.CurrentUsername))
                .Concat(await _gamesService.GetInactiveGamesAsync(_auth.CurrentUsername))
                .DistinctBy(game => game.GameId).ToList();
            var visibleGames = GameDisplayRules.Apply(allGames, mode);
            var gameById = visibleGames.ToDictionary(game => game.GameId);
            var activeGames = visibleGames.Where(game => game.IsActive).ToList();
            _allActivities = await _activitiesService.GetActivitiesIncludingInactiveAsync(_auth.CurrentUsername);
            var activityById = _allActivities.ToDictionary(activity => activity.Id);
            var records = (await _history.GetAsync(_auth.CurrentUsername))
                .Where(record => gameById.ContainsKey(record.GameId) &&
                    (record.ActivityId == null || activityById.TryGetValue(record.ActivityId.Value,
                        out var activity) && ActivityDisplayRules.IsVisible(activity, mode)))
                .ToList();
            DateTime thisMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
            var months = Enumerable.Range(0, 12).Select(offset => thisMonth.AddMonths(offset - 11)).ToList();
            var monthly = records.Where(record => record.OccurredOn.Year == thisMonth.Year &&
                record.OccurredOn.Month == thisMonth.Month).ToList();

            BuildMonthlyChart(records, months, gameById, activityById);
            BuildHistory(records, visibleGames, months);
            _content.Children.Add(PageText("Escalations", 26, true));
            _content.Children.Add(PageText("Track meaningful increases in difficulty, volume, frequency and duration across your systems."));
            _content.Children.Add(Button("+ Log escalation", () => LogAsync(_initialGameId), writable: true));
            BuildThisMonth(monthly, gameById, activityById);
            await BuildEncouragementAsync(records, activeGames, thisMonth);
        }
        catch (Exception ex)
        {
            _content.Children.Add(PageText("Escalation history could not be loaded: " + ex.Message));
        }
        finally { _loading = false; }
    }

    private async Task LogAsync(string? gameId)
    {
        if (await EscalationLogForm.ShowAsync(this, _auth, _gamesService, _activitiesService,
            _privacy, _history, _database, gameId)) await LoadAsync();
    }

    private string SafeText(string value, string gameId)
    {
        foreach (var activity in _allActivities.Where(item => item.IsImageOnly &&
            item.Game == gameId && !string.IsNullOrWhiteSpace(item.Name))
            .OrderByDescending(item => item.Name.Length))
            value = value.Replace(activity.Name, "🔒 Private activity",
                StringComparison.OrdinalIgnoreCase);
        return value;
    }

    private string GameName(Game game) => SafeText(game.DisplayName, game.GameId);

    private void BuildThisMonth(List<MeaningfulEscalationRecord> monthly,
        Dictionary<string, Game> games, Dictionary<int, Activity> activities)
    {
        _content.Children.Add(PageText("This month", 21, true));
        _content.Children.Add(Card(CardText($"{monthly.Count} escalations · " +
            $"{monthly.Select(record => record.GameId).Distinct().Count()} systems escalated", 17, true)));
        if (monthly.Count == 0)
        {
            _content.Children.Add(PageText("No escalation history yet this month."));
            return;
        }
        foreach (var group in monthly.GroupBy(record => record.GameId)
            .OrderBy(group => games[group.Key].DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var stack = new VerticalStackLayout { Spacing = 8 };
            stack.Children.Add(CardText($"{GameName(games[group.Key])} · {group.Count()}", 17, true));
            foreach (var record in group.OrderByDescending(item => item.OccurredOn))
            {
                var row = new VerticalStackLayout { Spacing = 3 };
                if (record.ActivityId is { } id && activities.TryGetValue(id, out var activity))
                    row.Children.Add(ActivityNameView.Create(this, activity,
                        fontSize: 16, imageSize: 50, rowHeight: 60,
                        maximumWidth: 500, wrapName: true));
                else row.Children.Add(CardText("General", 15, true));
                row.Children.Add(CardText($"{record.Type}: {SafeText(record.FromValue, record.GameId)} → " +
                    SafeText(record.ToValue, record.GameId)));
                if (!string.IsNullOrWhiteSpace(record.Note))
                    row.Children.Add(CardText(SafeText(record.Note, record.GameId)));
                row.Children.Add(CardText(record.OccurredOn.ToString("MMM d, yyyy"), 13));
                stack.Children.Add(row);
            }
            _content.Children.Add(Card(stack));
        }
    }

    private async Task BuildEncouragementAsync(List<MeaningfulEscalationRecord> records,
        List<Game> activeGames, DateTime thisMonth)
    {
        _content.Children.Add(PageText("Keep escalating", 21, true));
        var monthCounts = records.GroupBy(record => new DateTime(record.OccurredOn.Year,
            record.OccurredOn.Month, 1)).ToDictionary(group => group.Key, group => group.Count());
        DateTime month = monthCounts.GetValueOrDefault(thisMonth) > 0 ? thisMonth : thisMonth.AddMonths(-1);
        int streak = 0;
        while (monthCounts.GetValueOrDefault(month) > 0)
        {
            streak++;
            month = month.AddMonths(-1);
        }
        int target = await _history.GetMonthlyTargetAsync(_auth.CurrentUsername);
        var targetStack = new VerticalStackLayout { Spacing = 7 };
        targetStack.Children.Add(CardText($"Monthly streak: {streak} month{(streak == 1 ? "" : "s")}", 17, true));
        targetStack.Children.Add(CardText(target == 0
            ? "Monthly target: Off"
            : $"Monthly target: {records.Count(record => record.OccurredOn.Year == thisMonth.Year && record.OccurredOn.Month == thisMonth.Month)} / {target}"));
        var targetStepper = new Stepper { Minimum = 0, Maximum = 100, Increment = 1,
            Value = target, IsEnabled = !_database.IsReadOnly };
        targetStepper.ValueChanged += async (_, args) =>
        {
            int chosen = (int)args.NewValue;
            targetStack.Children[1] = CardText(chosen == 0 ? "Monthly target: Off" :
                $"Monthly target: {records.Count(record => record.OccurredOn.Year == thisMonth.Year && record.OccurredOn.Month == thisMonth.Month)} / {chosen}");
            try { await _history.SetMonthlyTargetAsync(_auth.CurrentUsername, chosen); }
            catch (Exception ex) { await DisplayAlert("Monthly target", ex.Message, "OK"); }
        };
        targetStack.Children.Add(new HorizontalStackLayout { Spacing = 8, Children =
        {
            CardText("Set target (0 = off)", 13), targetStepper
        }});
        _content.Children.Add(Card(targetStack));

        _content.Children.Add(PageText("Systems waiting for escalation", 18, true));
        var waiting = activeGames.Where(game => !game.IsEscalationTimerDisabled)
            .OrderByDescending(game => game.LastMeaningfulEscalation.HasValue
                ? Math.Max(0, (DateTime.Now - game.LastMeaningfulEscalation.Value).Days)
                : int.MaxValue).ToList();
        if (waiting.Count == 0) _content.Children.Add(PageText("No active escalation timers."));
        foreach (var game in waiting)
        {
            string age = game.LastMeaningfulEscalation.HasValue
                ? $"{Math.Max(0, (DateTime.Now - game.LastMeaningfulEscalation.Value).Days)} days since timer reset"
                : "Timer not started";
            var row = new VerticalStackLayout { Spacing = 5 };
            row.Children.Add(CardText(GameName(game), 16, true));
            row.Children.Add(CardText($"{age} · {game.DaysRemaining} days remaining (goal: {game.EscalationDurationDays} days)"));
            row.Children.Add(Button("Escalate now", () => LogAsync(game.GameId), writable: true));
            _content.Children.Add(Card(row));
        }

        var yearRecords = records.Where(record => record.OccurredOn.Year == DateTime.Today.Year).ToList();
        if (activeGames.Count > 0)
        {
            var counts = activeGames.Select(game => (Game: game,
                Count: yearRecords.Count(record => record.GameId == game.GameId))).ToList();
            int highest = counts.Max(item => item.Count);
            int lowest = counts.Min(item => item.Count);
            _content.Children.Add(Card(new VerticalStackLayout { Spacing = 5, Children =
            {
                CardText($"Most escalated this year: {string.Join(", ", counts.Where(item => item.Count == highest).Select(item => GameName(item.Game)))} ({highest})"),
                CardText($"Least escalated this year: {string.Join(", ", counts.Where(item => item.Count == lowest).Select(item => GameName(item.Game)))} ({lowest})")
            }}));
        }
    }

    private void BuildMonthlyChart(List<MeaningfulEscalationRecord> records,
        List<DateTime> months, Dictionary<string, Game> games,
        Dictionary<int, Activity> activities)
    {
        _content.Children.Add(PageText("Escalations per month · tap a month", 19, true));
        int[] totals = months.Select(month => records.Count(record =>
            record.OccurredOn.Year == month.Year && record.OccurredOn.Month == month.Month)).ToArray();
        int maximum = Math.Max(1, totals.Max());
        var chart = new HorizontalStackLayout { Spacing = 8, Padding = 8 };
        for (int index = 0; index < months.Count; index++)
        {
            DateTime selectedMonth = months[index];
            int count = totals[index];
            var column = new VerticalStackLayout { WidthRequest = 55, Spacing = 3,
                VerticalOptions = LayoutOptions.End };
            column.Children.Add(CardText(count.ToString(), 12));
            column.Children.Add((new BoxView { HeightRequest = Math.Max(4,
                115d * count / maximum), WidthRequest = 35,
                VerticalOptions = LayoutOptions.End })
                .ThemeColor(BoxView.ColorProperty, count == 0 ?
                    ThemeKey.Separator : ThemeKey.InfoButtonBackground));
            column.Children.Add(CardText(selectedMonth.ToString("MMM yy"), 11));
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => ShowMonth(selectedMonth, records, games, activities);
            column.GestureRecognizers.Add(tap);
            chart.Children.Add(column);
        }
        _content.Children.Add(Card(new ScrollView { Orientation = ScrollOrientation.Horizontal,
            Content = chart }));
    }

    private void ShowMonth(DateTime month, List<MeaningfulEscalationRecord> records,
        Dictionary<string, Game> games, Dictionary<int, Activity> activities)
    {
        var body = new VerticalStackLayout { Spacing = 9 };
        var selected = records.Where(record => record.OccurredOn.Year == month.Year &&
            record.OccurredOn.Month == month.Month).ToList();
        body.Children.Add(CardText($"{selected.Count} escalations", 16, true));
        if (selected.Count == 0) body.Children.Add(CardText("No escalations this month."));
        foreach (var record in selected.OrderByDescending(item => item.OccurredOn))
        {
            var row = new VerticalStackLayout { Spacing = 3 };
            if (games.TryGetValue(record.GameId, out var game))
                row.Children.Add(CardText(GameName(game), 16, true));
            if (record.ActivityId is { } id && activities.TryGetValue(id, out var activity))
                row.Children.Add(ActivityNameView.Create(this, activity, fontSize: 15,
                    imageSize: 48, rowHeight: 58, wrapName: true));
            else row.Children.Add(CardText("General"));
            row.Children.Add(CardText($"{record.Type}: {SafeText(record.FromValue, record.GameId)} → " +
                SafeText(record.ToValue, record.GameId)));
            if (!string.IsNullOrWhiteSpace(record.Note))
                row.Children.Add(CardText(SafeText(record.Note, record.GameId)));
            row.Children.Add(CardText(record.OccurredOn.ToString("MMM d, yyyy"), 13));
            body.Children.Add(Card(row));
        }
        var close = Button("Close", () => Task.CompletedTask);
        var popup = ViewportPopup.Show(this, body, close,
            CardText(month.ToString("MMMM yyyy"), 20, true), 650, 700);
        close.Clicked += (_, _) => popup.Close();
    }

    private void BuildHistory(List<MeaningfulEscalationRecord> records,
        List<Game> games, List<DateTime> months)
    {
        _content.Children.Add(PageText("Monthly history", 21, true));
        if (records.Count == 0) _content.Children.Add(PageText("No escalation history yet."));
        var quiet = months.Where(month => !records.Any(record =>
            record.OccurredOn.Year == month.Year && record.OccurredOn.Month == month.Month)).ToList();
        _content.Children.Add(PageText(quiet.Count == 0 ? "Every month had an escalation." :
            "Months with no escalation: " + string.Join(", ", quiet.Select(month => month.ToString("MMM yyyy")))));

        _content.Children.Add(PageText("Systems × months", 18, true));
        var table = new Grid { ColumnSpacing = 8, RowSpacing = 6, Padding = 8 };
        table.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(155)));
        for (int i = 0; i < 12; i++) table.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(55)));
        for (int row = 0; row <= games.Count; row++)
            table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        table.Add(CardText("System", 13, true), 0, 0);
        for (int i = 0; i < 12; i++)
            table.Add(CardText(months[i].ToString("MMM yy"), 11, true), i + 1, 0);
        int gameRow = 1;
        foreach (var game in games)
        {
            table.Add(CardText(GameName(game), 13, true), 0, gameRow);
            for (int index = 0; index < 12; index++)
            {
                int count = records.Count(record => record.GameId == game.GameId &&
                    record.OccurredOn.Year == months[index].Year &&
                    record.OccurredOn.Month == months[index].Month);
                table.Add(CardText(count == 0 ? "·" : count.ToString(), 12), index + 1, gameRow);
            }
            gameRow++;
        }
        _content.Children.Add(Card(new ScrollView { Orientation = ScrollOrientation.Horizontal,
            Content = table }));
    }
}
