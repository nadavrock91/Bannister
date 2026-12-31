using Bannister.Models;
using Bannister.Services;
using System.Text.Json;

namespace Bannister.Views;

public sealed partial class SpotsPage
{
    private bool _hasPossibleDesignations;
    private List<PossibleSpotDesignation> _possibleDesignations = [];
    private List<PossibleSpotDesignationException> _possibleExceptions = [];
    private bool _possibleExpanded;
    private string PossibleExpandedPreference => "spots_possible_designations_expanded_" + _username;

    private View PossibleDesignationsSection()
    {
        var body = new VerticalStackLayout { Spacing = 10 };
        var header = Action($"{(_possibleExpanded ? "▾" : "▸")} Possible designations ({_possibleDesignations.Count})", () =>
        {
            _possibleExpanded = !_possibleExpanded;
            Preferences.Default.Set(PossibleExpandedPreference, _possibleExpanded);
            Render();
            return Task.CompletedTask;
        });
        header.FontSize = 20;
        header.HorizontalOptions = LayoutOptions.Fill;
        header.ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        SemanticProperties.SetDescription(header, $"Possible designations ({_possibleDesignations.Count}), {(_possibleExpanded ? "expanded" : "collapsed")}");
        body.Children.Add(header);
        if (!_possibleExpanded) return Card(body);
        if (!_hasPossibleDesignations)
        {
            body.Children.Add(Text(_store.IsReadOnly
                ? "Possible designations need a fresh sync from your primary device."
                : "Restart Bannister on the primary device to create Possible designations, then sync."));
            return Card(body);
        }
        if (!IsReadOnly) body.Children.Add(Chip("+ Add possible designation", () => EditPossibleDesignationAsync(null)));
        foreach (string kind in new[] { "In-between", "Whilst", "All" })
        {
            if (kind != "All" && _kindFilter != "All" && kind != _kindFilter) continue;
            var items = _possibleDesignations.Where(p => p.Scope == kind).OrderByDescending(p => p.CreatedAt).ToList();
            if (kind == "All" && items.Count == 0) continue;
            body.Children.Add(Text(kind == "All" ? "All (In-between + Whilst)" : kind, 17));
            if (items.Count == 0) body.Children.Add(Text("No possible designations yet.", 14).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
            foreach (var possible in items)
            {
                var row = new VerticalStackLayout { Spacing = 6 };
                row.Children.Add(Text(Safe(possible.Text), 17));
                int exemptions = _possibleExceptions.Count(e => e.PossibleDesignationId == possible.Id);
                row.Children.Add(Text($"{possible.DurationDays} days · {exemptions} exemptions", 14)
                    .ThemeColor(Label.TextColorProperty, ThemeKey.CardText2));
                if (possible.LinkKind == "Activity" && _choices.FirstOrDefault(c => c.Kind == "Activity" && c.Id == possible.LinkId)?.Activity is { } activity)
                    row.Children.Add(PageActivityName(activity));
                if (!IsReadOnly)
                {
                    var buttons = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                    buttons.Children.Add(Chip("Activate", () => DesignationEditorAsync(null, possible, false)));
                    buttons.Children.Add(Chip("Edit", () => EditPossibleDesignationAsync(possible)));
                    buttons.Children.Add(Chip("Delete", async () =>
                    {
                        if (!await DisplayAlert("Delete possible designation", "Delete this saved possibility? Its original designation history will be kept.", "Delete", "Cancel")) return;
                        await _store.DeletePossibleDesignationAsync(_username, possible.Id); await LoadAsync();
                    }));
                    row.Children.Add(buttons);
                }
                body.Children.Add(Card(row));
            }
        }
        return Card(body);
    }

    private Task<bool> EditPossibleDesignationAsync(PossibleSpotDesignation? possible, JsonElement? recommendation = null) =>
        DesignationEditorAsync(recommendation, possible, true);

    private async Task MoveDesignationToPossibleAsync(InBetweenDesignation active)
    {
        if (IsReadOnly || !_hasPossibleDesignations) return;
        if (!await DisplayAlert("Move to Possible", "End this active designation and save its settings to Possible? Recorded kept days remain in history; this does not count as a deviation or failed streak.", "Move to Possible", "Cancel")) return;
        await _store.MoveDesignationToPossibleAsync(_username, active.Id);
        await LoadAsync();
    }
}
