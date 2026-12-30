using Bannister.Models;

namespace Bannister.Views;

public sealed partial class SpotsPage
{
    private const string KindHints = "In-between: time between things, when waiting or in transit.\nWhilst: time spent doing something else at the same time.";
    private string _kindFilter = "All";
    private List<InBetweenDesignation> ActiveDesignations => _designations.Where(d => d.ActualEndDay.Length == 0 &&
        d.StartDay.CompareTo(DayKey(DateTime.Today)) <= 0 && d.EndDay.CompareTo(DayKey(DateTime.Today)) >= 0).ToList();
    private static bool Covers(InBetweenDesignation d, InBetweenSpot s) => d.Scope == "All" || d.Scope == s.Kind;
    private static bool Overlaps(string a, string b) => a == "All" || b == "All" || a == b;
    private List<InBetweenSpot> AllVisibleSpots() => _spots.Where(s =>
        Bannister.Services.GameDisplayRules.AllowsVisibility(s.Visibility, _privacy.GetDisplayMode(_username))).ToList();
    private View KindFilter()
    {
        var body = new VerticalStackLayout { Spacing = 6 };
        var choices = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (string kind in new[] { "All", "In-between", "Whilst" })
            choices.Children.Add(Chip(kind, () => { _kindFilter = kind; Preferences.Default.Set("spots_kind_" + _username, kind); Render(); return Task.CompletedTask; }, _kindFilter == kind));
        body.Children.Add(choices);
        long Minutes(string kind) => VisibleSpots().Where(s => s.Kind == kind).Sum(s =>
            (long)s.Times * s.Minutes * Enumerable.Range(0, 7).Count(d => (s.Days & (1 << d)) != 0));
        body.Children.Add(PageText($"In-between {Minutes("In-between")} min · Whilst {Minutes("Whilst")} min", 13));
        return body;
    }
    private View DesignationHeader()
    {
        var body = new VerticalStackLayout { Spacing = 12 };
        var active = ActiveDesignations;
        if (active.Count == 0) body.Children.Add(SingleDesignationHeader(null));
        else foreach (var designation in active) body.Children.Add(SingleDesignationHeader(designation));
        body.Children.Add(PossibleDesignationsSection());
        return body;
    }
    private async Task ReclassifyAsync()
    {
        string key = "spots_kinds_reviewed_" + _username;
        if (IsReadOnly || Preferences.Default.Get(key, false)) return;
        if (_spots.Count == 0) { Preferences.Default.Set(key, true); return; }
        var body = new VerticalStackLayout { Spacing = 8 };
        body.Children.Add(Text(KindHints));
        var choices = new List<(InBetweenSpot Spot, Picker Kind)>();
        foreach (var spot in AllVisibleSpots()) choices.Add((spot, Picker(body, Safe(spot.Name), ["In-between", "Whilst"], spot.Kind == "Whilst" ? 1 : 0)));
        await EditorPopupAsync(body, "Review spot kinds", async () =>
        {
            foreach (var (spot, kind) in choices) { spot.Kind = kind.SelectedIndex == 1 ? "Whilst" : "In-between"; await _store.SaveAsync(spot); }
            Preferences.Default.Set(key, true);
        });
    }
}
