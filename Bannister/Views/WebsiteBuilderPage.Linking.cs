using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class WebsiteBuilderPage
{
    private static Label LinkText(string text) => (new Label { Text = text, LineBreakMode = LineBreakMode.WordWrap })
        .ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);

    private Task<int> LinkChoiceAsync(string title, View content, params string[] choices)
    {
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        ViewportPopupHandle? popup = null;
        for (int i = 0; i < choices.Length; i++)
        {
            int index = i;
            var button = CreateSecondaryButton(choices[i]);
            actions.Children.Add(button);
            button.Clicked += (_, _) => { popup?.Close(); result.TrySetResult(index); };
        }
        popup = ViewportPopup.Show(this, content, actions, LinkText(title), maximumWidth: 820, maximumHeight: 720);
        return result.Task;
    }

    private async Task<bool> OfferLinkAsync(WebsiteProject site, bool newlyPurchased = false)
    {
        if (_projectService.IsReadOnly) return false;
        try
        {
            var dev = _projectService.Dev;
            await dev.EnsureConstraintModelMigrationAsync(site.Username);
            var projects = await dev.GetProjectsAsync(site.Username);
            var names = new List<string> { $"Create a new Dev project — {site.Title}" };
            foreach (var project in projects)
            {
                string folder = await dev.GetProjectFolderAsync(project.Id);
                bool match = string.Equals(site.Title, project.Name, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(folder) && string.Equals(folder.TrimEnd('\\','/'),
                        site.EffectiveFolder?.TrimEnd('\\','/'), StringComparison.OrdinalIgnoreCase));
                names.Add($"{project.Name} (#{project.Id})" + (match ? " — suggested match" : ""));
            }
            var picker = (new Picker { ItemsSource = names, SelectedIndex = 0 })
                .ThemeColor(Picker.TextColorProperty, ThemeKey.CardText1);
            var body = new VerticalStackLayout { Spacing = 8, Children = { LinkText("Dev Workflow project"), picker } };
            if (!string.IsNullOrEmpty(site.DevLinkReport)) body.Children.Add(LinkText("Previous migration\n" + site.DevLinkReport));
            if (await LinkChoiceAsync(site.Title, body, "Review link", "Later") != 0) return false;
            var target = picker.SelectedIndex > 0 ? projects[picker.SelectedIndex - 1] : null;
            var source = newlyPurchased && target != null ? Array.Empty<string>() : site.EffectiveConstraints;
            var current = target == null ? Array.Empty<string>() :
                (await dev.GetAppliedConstraintsAsync(site.Username, target.Id)).Select(c => c.Text).ToArray();
            bool merge = true;
            if (target != null && !source.SequenceEqual(current))
            {
                var grid = new Grid { ColumnSpacing = 12, ColumnDefinitions = {
                    new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) } };
                static string Sequence(string[] lines) => lines.Length == 0 ? "(no constraints)" :
                    string.Join("\n", lines.Select((s, i) => $"{i + 1}. {s}"));
                grid.Add(LinkText("Website\n" + Sequence(source)), 0);
                grid.Add(LinkText(target.Name + "\n" + Sequence(current)), 1);
                int choice = await LinkChoiceAsync("Compare applied constraints", grid, "Keep Dev project's", "Merge — append website rules", "Cancel");
                if (choice == 2) return false;
                merge = choice == 1;
            }
            var archivedChoices = new Dictionary<string,bool>();
            if (merge)
            {
                var active = (await dev.GetGlobalConstraintsAsync(site.Username)).Select(g => g.Text)
                    .Concat(current).Select(DevWorkflowService.NormalizeConstraintText).ToHashSet();
                var archived = (await dev.GetArchivedGlobalConstraintsAsync(site.Username))
                    .Select(g => DevWorkflowService.NormalizeConstraintText(g.Text)).ToHashSet();
                foreach (string line in source)
                {
                    var key = DevWorkflowService.NormalizeConstraintText(line);
                    if (!active.Add(key) || !archived.Contains(key)) continue;
                    int choice = await LinkChoiceAsync("Matches an archived global — restore or add as project-only?",
                        LinkText(line + "\nRestoring also enables this global again for projects that had it before archiving."),
                        "Add as project-only", "Restore global", "Cancel");
                    if (choice == 2) return false;
                    archivedChoices.Add(key, choice == 1);
                }
            }
            var report = await _projectService.LinkAsync(site, target, source, current, merge, archivedChoices);
            await RefreshPickersAsync();
            await RefreshCurrentProjectAsync();
            await LinkChoiceAsync(site.Title + " — migration report", LinkText(report), "Close");
            return true;
        }
        catch (Exception ex)
        {
            await LinkChoiceAsync("Website project link", LinkText(ex.Message), "Close");
            return false;
        }
    }
}
