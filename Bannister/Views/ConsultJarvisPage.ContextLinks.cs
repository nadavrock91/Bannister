using Bannister.Services;
using System.Text.RegularExpressions;

namespace Bannister.Views;

public sealed partial class ConsultJarvisPage
{
    private List<ContextGameLinkedEvidence> _contextLinks = [];
    private ContextDataLinkSettings _contextLinkSettings = new([]);
    private HashSet<int> _linkedContextPointIds = [];
    private string ContextLinkScope => _request.ContextLinkScope ?? _request.SessionKey;
    private ContextDataLinkService ContextLinksService => ConsultJarvisFlow.Resolve<ContextDataLinkService>(HostPage);

    private async Task LoadContextLinksAsync()
    {
        _contextLinkSettings = await ContextLinksService.GetAsync(_request.Username, ContextLinkScope);
        _draft.IncludeFocus = _contextLinkSettings.IncludeFocus ?? _draft.IncludeFocus;
        var automatic = _request.AutomaticContextLinks == null ? [] : await _request.AutomaticContextLinks();
        var links = automatic.Select(l => l with { Automatic = true }).Concat(_contextLinkSettings.Links).DistinctBy(l => (l.GameId, l.Category)).ToList();
        _contextLinks = await ContextLinksService.EvidenceAsync(_request.Username, _mode, links, _redact);
        _draft.ContextLinkSections = _contextLinks.Select(l => l.Section with { Label = _redact(l.Section.Label), Text = _redact(l.Section.Text) }).ToList();
        _linkedContextPointIds = _contextLinks.SelectMany(l => l.IncludedIds).ToHashSet();
    }

    private void RenderContextLinks()
    {
        foreach (var link in _contextLinks) {
            var text = PageText(_redact($"{link.Label}: {link.Section.ItemCount} included" + (link.Link.Automatic ? " · track link" : "") +
                (link.Section.OmittedCount > 0 ? $" · {link.Section.OmittedCount} omitted" : "") + (link.AlreadyIncluded > 0 ? $" · {link.AlreadyIncluded} already included elsewhere" : "")));
            var row = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 8 };
            row.Add(text, 0, 0);
            if (!ReadOnly && !link.Link.Automatic) row.Add(Action("×", async () => {
                _contextLinkSettings.Links.RemoveAll(l => l.GameId == link.Link.GameId && l.Category == link.Link.Category);
                await ContextLinksService.SaveAsync(_request.Username, ContextLinkScope, _contextLinkSettings);
                await LoadContextLinksAsync(); await SaveAsync(); Render();
            }), 1, 0);
            _body.Children.Add(row); _body.Children.Add(PageText(link.Notice(_mode)));
            if (link.Hidden > 0) _body.Children.Add(Action("Switch mode", SwitchPrivacyModeAsync));
        }
        if (!ReadOnly) _body.Children.Add(Action("+ Link Context Game data", async () => {
            var selected = await ContextGameLinkPicker.LinkAsync(HostPage, _request.Username);
            if (selected == null) return;
            if (!_contextLinks.Any(l => l.Link.GameId == selected.GameId && l.Link.Category == selected.Category)) _contextLinkSettings.Links.Add(selected);
            await ContextLinksService.SaveAsync(_request.Username, ContextLinkScope, _contextLinkSettings);
            if (ConsultJarvisFlow.Resolve<PrivacyModeService>(HostPage).GetDisplayMode(_request.Username) != _mode) {
                await SaveAsync(); _initialized = false; await InitializeAsync();
            } else { await LoadContextLinksAsync(); await SaveAsync(); Render(); }
        }));
        var focus = new CheckBox { IsChecked = _draft.IncludeFocus, IsEnabled = !ReadOnly };
        focus.CheckedChanged += async (_, args) => {
            if (ReadOnly) return;
            await RunActionAsync("Update Focus Context link", async () => {
                _draft.IncludeFocus = args.Value; _contextLinkSettings = _contextLinkSettings with { IncludeFocus = args.Value };
                await ContextLinksService.SaveAsync(_request.Username, ContextLinkScope, _contextLinkSettings); await SaveAsync(); Render();
            });
        };
        _body.Children.Add(new HorizontalStackLayout { Children = { focus, PageText("Include Focus Context · no privacy filter") } });
    }
}
