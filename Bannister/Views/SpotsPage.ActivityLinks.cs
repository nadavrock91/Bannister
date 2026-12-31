using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed partial class SpotsPage
{
    private bool _hasActivityLinks;
    private List<SpotActivityLink> _activityLinks = [];
    private List<SpotActivityApplication> _activityApplications = [];
    private HashSet<(int Spot, int Occurrence, string Day)> _activityDone = [];

    private bool ActivityDone(int spot, int number, string day) => _activityDone.Contains((spot, number, day));
    private bool SlotDone(int spot, int assignment, int number) => _completed.Contains((spot, assignment, number)) ||
        ActivityDone(spot, number, DayKey(DateTime.Today));

    private View LinkedActivityName(int id)
    {
        var activity = _allActivities.FirstOrDefault(a => a.Id == id);
        if (activity == null || !activity.IsActive) return Text($"Missing or archived activity #{id}");
        if (!_choices.Any(c => c.Kind == "Activity" && c.Id == id)) return Text($"🔒 Activity #{id} is hidden in this display mode");
        return PageActivityName(activity);
    }

    private View LinkedActivitiesView(InBetweenSpot spot)
    {
        var body = new VerticalStackLayout { Spacing = 5 };
        var links = _activityLinks.Where(l => l.SpotId == spot.Id).ToList();
        if (_hasActivityLinks && links.Count > 0)
        {
            body.Children.Add(Text("Linked activities", 15));
            foreach (var link in links) body.Children.Add(LinkedActivityName(link.ActivityId));
        }
        return body;
    }

    private View LinkedActivitiesEditor(HashSet<int> pending)
    {
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Text("Linked activities", 18));
        if (!_hasActivityLinks)
        { body.Children.Add(Text("Linked activities need a fresh sync from your primary device.")); return body; }
        var rows = new VerticalStackLayout { Spacing = 6 };
        void Refresh()
        {
            rows.Children.Clear();
            foreach (int id in pending.Order())
            {
                var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
                row.Add(LinkedActivityName(id), 0, 0);
                row.Add(Link("Remove", () => { pending.Remove(id); Refresh(); return Task.CompletedTask; }), 1, 0);
                rows.Children.Add(row);
            }
            if (pending.Count == 0) rows.Children.Add(Text("No linked activities."));
        }
        Refresh(); body.Children.Add(rows);
        body.Children.Add(Action("+ Link an activity", async () =>
        {
            int? id = await PickLinkedActivityAsync();
            // The picker can change the display mode; rebuild the editor's cached labels too.
            await LoadChoicesAsync();
            if (id.HasValue) pending.Add(id.Value);
            Refresh();
        }));
        body.Children.Add(Text("Awards fill scheduled occurrences automatically. Default: yesterday; explicitly dated awards use that date. Removing a link keeps its application history.", 13));
        return body;
    }

    private async Task<int?> PickLinkedActivityAsync()
    {
        var games = await Resolve<GameService>().GetGamesAsync(_username);
        var byGame = games.ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);
        var activities = _allActivities.Where(a => a.IsActive && byGame.ContainsKey(a.Game)).ToList();
        var privateNames = _allActivities.Where(a => a.IsImageOnly)
            .SelectMany(a => new[] { a.Name, a.Name.Replace('_', ' ') }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        CompanionPointChoiceOption ActivityOption(Activity activity, bool breadcrumb)
        {
            var game = byGame[activity.Game];
            return new(activity.Id.ToString(), activity.IsImageOnly ? "\U0001f512 Private activity" : Safe(activity.Name),
                false, activity, game, Breadcrumb: breadcrumb ? $"{Safe(game.DisplayName)} \u203a {Safe(activity.Category ?? "No category")} \u203a" : null,
                SearchText: $"{game.DisplayName} {activity.Category} {activity.Name}");
        }
        var selected = await CompanionPointChoicePage.ShowAsync(Navigation, "activity across all games",
            activities.Select(a => ActivityOption(a, true)).ToList(), null, _privacy, _username, showNone: false,
            alternativeLabel: "Browse by game, category, activity", alternativeValue: "browse");
        if (selected?.Value != "browse") return int.TryParse(selected?.Value, out int directId) ? directId : null;
        var gameChoice = await CompanionPointChoicePage.ShowAsync(Navigation, "Game",
            games.Select(g => new CompanionPointChoiceOption(g.GameId, Safe(g.DisplayName), false, Game: g)).ToList(),
            null, _privacy, _username, showNone: false);
        if (gameChoice?.Value == null) return null;
        var gameActivities = activities.Where(a => a.Game == gameChoice.Value).ToList();
        var categories = gameActivities.GroupBy(a => a.Category ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(group => new CompanionPointChoiceOption(group.Key, group.Key.Length == 0 ? "No category" : Safe(group.Key),
                privateNames.Contains(group.Key) || Safe(group.Key) != group.Key, Game: byGame[gameChoice.Value],
                Visible: mode => group.Any(a => ActivityDisplayRules.IsVisible(a, mode)))).ToList();
        var category = await CompanionPointChoicePage.ShowAsync(Navigation, "Category", categories, null,
            _privacy, _username, privateNames: privateNames, showNone: false);
        if (category == null) return null;
        selected = await CompanionPointChoicePage.ShowAsync(Navigation, "Activity", gameActivities
            .Where(a => string.Equals(a.Category ?? "", category.Value, StringComparison.OrdinalIgnoreCase))
            .Select(a => ActivityOption(a, false)).ToList(), null, _privacy, _username, showNone: false);
        return int.TryParse(selected?.Value, out int id) ? id : null;
    }

    private async Task SpotApplicationHistoryAsync(InBetweenSpot spot)
    {
        var manual = (await _store.ReadAsync<InBetweenCompletion>(_username)).Where(c => c.SpotId == spot.Id).ToList();
        var automatic = await _store.ReadActivityApplicationsAsync(_username, "0001-01-01", "9999-12-31", spot.Id);
        var owned = automatic.Where(a => a.CompletionId.HasValue).Select(a => a.CompletionId!.Value).ToHashSet();
        var body = new VerticalStackLayout { Spacing = 10 };
        if (!_hasActivityLinks) body.Children.Add(Text("Activity application history needs a fresh sync from your primary device."));
        var days = manual.Select(c => c.Day).Concat(automatic.Select(a => a.Day)).Distinct().OrderDescending();
        foreach (string day in days)
        {
            var daily = new VerticalStackLayout { Spacing = 6 };
            var autoRows = automatic.Where(a => a.Day == day).ToList();
            var manualRows = manual.Where(c => c.Day == day && !owned.Contains(c.Id)).ToList();
            int count = autoRows.Select(a => a.OccurrenceNumber).Concat(manualRows.Select(c => c.OccurrenceNumber)).Distinct().Count();
            daily.Children.Add(Text($"{DateLabel(day)} · {count} occurrences used", 16));
            foreach (var app in autoRows)
            {
                daily.Children.Add(Text($"Occurrence {app.OccurrenceNumber} · from activity · award #{app.ExpLogId}"));
                daily.Children.Add(LinkedActivityName(app.ActivityId));
            }
            foreach (int number in manualRows.Select(c => c.OccurrenceNumber).Distinct()) daily.Children.Add(Text($"Occurrence {number} · manual Done"));
            body.Children.Add(Card(daily));
        }
        if (!manual.Any() && !automatic.Any()) body.Children.Add(Text("No applications recorded yet."));
        ViewportPopupHandle? popup = null;
        popup = ViewportPopup.Show(this, body, Action("Close", () => { popup?.Close(); return Task.CompletedTask; }), Text("Spot applications", 20), 720, 780);
    }
}
