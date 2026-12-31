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
            if (id.HasValue) { pending.Add(id.Value); Refresh(); }
        }));
        body.Children.Add(Text("Awards fill scheduled occurrences automatically. Default: yesterday; explicitly dated awards use that date. Removing a link keeps its application history.", 13));
        return body;
    }

    private async Task<int?> PickLinkedActivityAsync()
    {
        var mode = _privacy.GetDisplayMode(_username);
        var games = GameDisplayRules.Apply(await Resolve<GameService>().GetGamesAsync(_username), mode);
        var game = await CompanionPointChoicePage.ShowAsync(Navigation, "Game",
            games.Select(g => new CompanionPointChoiceOption(g.GameId, Safe(g.DisplayName), false)).ToList(), null);
        if (string.IsNullOrEmpty(game?.Value)) return null;
        var activities = _allActivities.Where(a => a.Game == game.Value && a.IsActive && ActivityDisplayRules.IsVisible(a, mode)).ToList();
        var privateNames = _allActivities.Where(a => a.IsImageOnly).SelectMany(a => new[] { a.Name, a.Name.Replace('_', ' ') }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var categories = activities.Select(a => a.Category ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Select(c =>
            new CompanionPointChoiceOption(c, c.Length == 0 ? "No category" : Safe(c), privateNames.Contains(c) || Safe(c) != c)).ToList();
        var category = await CompanionPointChoicePage.ShowAsync(Navigation, "Category", categories, null, privateNames: privateNames);
        if (category == null) return null;
        var selected = await CompanionPointChoicePage.ShowAsync(Navigation, "Activity", activities
            .Where(a => string.Equals(a.Category ?? "", category.Value ?? "", StringComparison.OrdinalIgnoreCase))
            .Select(a => new CompanionPointChoiceOption(a.Id.ToString(), a.IsImageOnly ? $"🔒 Private activity #{a.Id}" : Safe(a.Name), false, a)).ToList(), null);
        if (_privacy.GetDisplayMode(_username) != mode)
        { await DisplayAlert("Display mode changed", "Choose the linked activity again in the current mode.", "OK"); return null; }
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
