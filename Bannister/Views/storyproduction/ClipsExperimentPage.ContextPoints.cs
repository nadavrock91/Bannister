using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private ContextDataLinkService ContextLinks => ConsultJarvisFlow.Resolve<ContextDataLinkService>(this);
    private async Task ContextActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) {
            System.Diagnostics.Debug.WriteLine($"[Video Experiments] Context Game action failed: {ex.GetType().Name}: {_redact(ex.Message)}");
            await DisplayAlert("Context Game", _redact(ex.Message), "OK");
        }
    }

    private async Task ChangeTrackContextGameAsync()
    {
        if (_service.IsReadOnly) { await DisplayAlert("Primary device", "Change track links and migrate points on your primary device.", "OK"); return; }
        string track = _track;
        var settings = await ContextLinks.TrackAsync(_auth.CurrentUsername, track);
        Game? game;
        _returningFromConsult = true;
        try { game = await ContextGameLinkPicker.GameAsync(this, _auth.CurrentUsername, true, settings.TrackGameId, suggestVideo: true); }
        finally { if (Navigation.NavigationStack.LastOrDefault() == this) _returningFromConsult = false; }
        if (game == null) return;
        var counts = await _service.MigrationCountsAsync(_auth.CurrentUsername, track);
        if (counts.Pending > 0 && !await DisplayAlert("Copy existing data points?",
            $"{counts.Pending} data points will be copied into {_redact(game.DisplayName)}. Text and creation dates are preserved; priority is 3, category is unset, and visibility follows the game. Originals are retained with migration links. Historical copies do not award EXP.\n\n{counts.Migrated} previously migrated rows will be skipped. Previously copied points stay in their original game if you change this link.", "Copy", "Cancel")) return;
        VideoPointMigrationResult? copied = null;
        if (counts.Pending > 0) copied = await _service.CopyLegacyPointsAsync(_auth.CurrentUsername, track, game.GameId);
        await ContextLinks.SaveAsync(_auth.CurrentUsername, "video-track:" + track, settings with { TrackGameId = game.GameId });
        var parent = await _service.GetActiveExperimentAsync(track);
        if (parent != null) _service.NotifyContextPointsChanged(parent.Id);
        if (copied != null) await DisplayAlert("Migration result", $"Copied: {copied.Copied} · skipped: {copied.Skipped} · failed: {copied.Failed}. Original rows were kept. Use this menu again to retry any remaining rows.", "OK");
        else await DisplayAlert("Track linked", $"Now reading Context Game points from {_redact(game.DisplayName)}. {counts.Migrated} legacy rows were already copied and will not be copied again; they remain in their original destination game.", "OK");
        await RefreshAsync();
    }

    private async Task BuildContextPointsTabAsync(ClipsExperiment collection)
    {
        var region = new VerticalStackLayout { Spacing = 10 }; _content.Children.Add(region);
        async Task Reload()
        {
            region.Children.Clear();
            string? gameId = await _service.GetContextGameIdAsync(_auth.CurrentUsername, collection.Id);
            if (gameId == null) {
                region.Children.Add(MediaDialogs.Label(_service.IsReadOnly ? "No linked game. Choose Context Game for this track on your primary device, then sync again." : "Choose Context Game for this track from the menu. Legacy points stay in place until you approve copying them.", ThemeKey.PageText1, 15));
                if (!_service.IsReadOnly) { var link = MakeButton("Context Game for this track", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText); link.Clicked += async (_, _) => await ContextActionAsync(ChangeTrackContextGameAsync); region.Children.Add(link); }
                return;
            }
            var privacy = ConsultJarvisFlow.Resolve<PrivacyModeService>(this);
            var evidence = (await ContextLinks.EvidenceAsync(_auth.CurrentUsername, privacy.GetDisplayMode(_auth.CurrentUsername), [new(gameId)])).Single();
            region.Children.Add(MediaDialogs.Label(_redact(evidence.Label), ThemeKey.PageText1, 18));
            region.Children.Add(MediaDialogs.Label(evidence.Notice(privacy.GetDisplayMode(_auth.CurrentUsername)), ThemeKey.PageText1, 14));
            if (evidence.Hidden > 0) {
                var mode = MakeButton("Switch mode", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
                mode.Clicked += async (_, _) => await ContextActionAsync(async () => { var selected = await DisplayActionSheet("Display mode", "Cancel", null, "Public", "Private", "All"); if (selected == "Cancel" || selected == null) return;
                    privacy.SetDisplayMode(_auth.CurrentUsername, selected == "Public" ? ActivityDisplayMode.PublicOnly : selected == "Private" ? ActivityDisplayMode.PrivateOnly : ActivityDisplayMode.All); await Reload(); });
                region.Children.Add(mode);
            }
            if (!_service.IsReadOnly) {
                var add = MakeButton("Add Context Game data point", ThemeKey.ButtonPrimaryBackground, ThemeKey.ButtonPrimaryText);
                add.Clicked += async (_, _) => await ContextActionAsync(async () => { await EditContextPointAsync(collection, gameId, null); await Reload(); }); region.Children.Add(add);
            }
            var points = await _service.GetDataPointsAsync(_auth.CurrentUsername, collection.Id);
            region.Children.Add(MediaDialogs.Label($"Data Points ({points.Count} visible)", ThemeKey.PageText1, 16));
            foreach (var point in points) {
                var body = new VerticalStackLayout { Spacing = 6, Children = {
                    MediaDialogs.Label(_redact(point.Text), ThemeKey.CardText1, 14),
                    MediaDialogs.Label(_redact($"P{point.Priority} · {point.Category ?? "No category"} · {point.CreatedAt.ToLocalTime():g}"), ThemeKey.CardText2, 12) } };
                if (!_service.IsReadOnly) {
                    var edit = MakeButton("Edit", ThemeKey.SecondaryButtonBackground, ThemeKey.ButtonPrimaryText);
                    edit.Clicked += async (_, _) => await ContextActionAsync(async () => { await EditContextPointAsync(collection, gameId, point); await Reload(); });
                    var delete = MakeButton("Delete", ThemeKey.NeutralButtonBackground, ThemeKey.NeutralButtonText);
                    delete.Clicked += async (_, _) => await ContextActionAsync(async () => { if (!await DisplayAlert("Delete Context Game point?", "This removes the point from the Context Game and all views that use it. The retained legacy migration row is not restored.", "Delete", "Cancel")) return;
                        await ConsultJarvisFlow.Resolve<CompanionService>(this).DeletePointAsync(point); _service.NotifyContextPointsChanged(collection.Id); await Reload(); });
                    body.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { edit, delete } });
                }
                region.Children.Add(MakeCard(body));
            }
        }
        await Reload();
    }

    private async Task EditContextPointAsync(ClipsExperiment collection, string gameId, CompanionDataPoint? point)
    {
        if (_service.IsReadOnly) return;
        var companions = ConsultJarvisFlow.Resolve<CompanionService>(this);
        var persona = (await companions.EnsureSinglePersonaAsync(_auth.CurrentUsername)).Persona;
        var known = await companions.GetPointsAsync(_auth.CurrentUsername, persona.Id, true);
        var displayPoint = point == null ? null : new CompanionDataPoint { Id = point.Id, Text = _redact(point.Text), Priority = point.Priority,
            GameId = point.GameId, Category = point.Category, VisibilityOverride = point.VisibilityOverride };
        CompanionDataPointEditResult? edited;
        _returningFromConsult = true;
        try { edited = await CompanionDataPointEditPage.ShowAsync(Navigation, displayPoint, await ConsultJarvisFlow.GamesAsync(this, _auth.CurrentUsername),
                await companions.GetPointCategoriesAsync(_auth.CurrentUsername), known,
                await ContextGameLinkPicker.PrivateNamesAsync(this, _auth.CurrentUsername), ConsultJarvisFlow.Resolve<PrivacyModeService>(this), _auth.CurrentUsername,
                initialGameId: gameId, lockGame: true); }
        finally { if (Navigation.NavigationStack.LastOrDefault() == this) _returningFromConsult = false; }
        if (edited == null) return;
        if (point == null) {
            var added = await companions.SaveManualPointAsync(_auth.CurrentUsername, persona, "Video Experiments", edited.Text, edited.Priority, gameId, edited.Category, edited.VisibilityOverride, source: "video-experiments");
            await DisplayAlert("Data point added", "Saved in the Context Game." + (added.IdeaLoggingFailures > 0 ? " Ideas logging failed." : ""), "OK");
            await FocusPlacementFlow.OfferAsync(this, _auth.CurrentUsername, [added.PointId]);
        } else { string original = point.Text; bool unchangedText = edited.Text.ReplaceLineEndings("\n").Trim() == _redact(original).ReplaceLineEndings("\n").Trim(); edited.ApplyTo(point);
            if (unchangedText) point.Text = original; point.GameId = gameId; await companions.SavePointAsync(point); }
        _service.NotifyContextPointsChanged(collection.Id);
    }
}
