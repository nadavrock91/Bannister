using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

public sealed class GridCropperPage : GridCuttingPage
{
    public GridCropperPage(AuthService auth, GridCutPresetStore presets,
        IPanelSaver saver, HookPrefixService prefixes, DatabaseService database)
        : base(CreateOptions(auth.CurrentUsername, saver, prefixes, database.IsReadOnly), presets) { }

    public GridCropperPage(AuthService auth, CropPresetService legacyPresets,
        IPanelSaver saver, HookPrefixService prefixes)
        : base(CreateOptions(auth.CurrentUsername, saver, prefixes, legacyPresets.IsReadOnly),
            new GridCutPresetStore(legacyPresets)) { }

    private static GridCuttingOptions CreateOptions(string username, IPanelSaver saver,
        HookPrefixService prefixes, bool isReadOnly)
    {
        HookCropperSettings? settings = null;
        HookPrefixSession? activeSession = null;
        bool loading = false;
        var requirePrefix = new Switch();
        var label = (new Label
        {
            Text = "Require prefix before crop", FontSize = 14,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1);
        var extra = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 12
        };
        extra.Add(label, 0, 0);
        extra.Add(requirePrefix, 1, 0);
        requirePrefix.Toggled += async (_, _) =>
        {
            if (loading || settings == null || isReadOnly) return;
            settings.RequirePrefixBeforeCrop = requirePrefix.IsToggled;
            await prefixes.SaveSettingsAsync(settings);
        };

        return new GridCuttingOptions
        {
            Title = "Grid Cropper",
            Username = username,
            ExtraFieldsTitle = "Prefix Tracking",
            ExtraFields = extra,
            PickSourcesAsync = async () =>
            {
                var file = await FilePicker.PickAsync(new PickOptions
                {
                    PickerTitle = "Select grid image", FileTypes = FilePickerFileType.Images
                });
                return file == null ? [] :
                    [new GridCuttingSource(file.FileName, file.OpenReadAsync, file.FullPath)];
            },
            InitializeAsync = async () =>
            {
                loading = true;
                try
                {
                    try { settings = await prefixes.GetSettingsAsync(username); }
                    catch (Exception ex) when (isReadOnly)
                    {
                        throw new InvalidOperationException(
                            "This secondary device needs a fresh sync before prefix tracking can be shown.", ex);
                    }
                    requirePrefix.IsToggled = settings.RequirePrefixBeforeCrop;
                }
                finally { loading = false; }
            },
            BeforeCropAsync = async () =>
            {
                try { activeSession = await prefixes.GetActiveSessionAsync(username); }
                catch (Exception ex) when (isReadOnly)
                {
                    throw new InvalidOperationException(
                        "This secondary device needs a fresh sync before prefix tracking can be shown.", ex);
                }
                string currentPrefix = settings?.LastPrefixText ?? "";
                if (activeSession != null && currentPrefix.Length > 0)
                {
                    activeSession.PrefixText = currentPrefix;
                    if (!isReadOnly) await prefixes.SaveSessionAsync(activeSession);
                }
                if (settings?.RequirePrefixBeforeCrop == true &&
                    (activeSession == null || string.IsNullOrWhiteSpace(activeSession.PrefixText)))
                    return "Start a prefix session before cropping, or turn off Require prefix before crop.";
                return null;
            },
            OutputAsync = async output =>
            {
                string sourceDir = Path.GetDirectoryName(output.Source.OriginalPath) ?? ".";
                string outputDir = Path.Combine(sourceDir, "cropped_panels");
                return await saver.SavePanelsAsync(output.Panels
                    .Select(panel => (panel.FileName, panel.Bytes)).ToList(), outputDir);
            },
            AfterCropAsync = async (page, output) =>
            {
                if (activeSession == null || isReadOnly) return;
                await prefixes.UpdateSessionCropResultAsync(activeSession.Id,
                    output.Panels.Count, activeSession.TotalExtraordinary ?? 0);
                var answer = await page.DisplayPromptAsync(
                    "How many of the " + output.Panels.Count + " cropped were extraordinary?",
                    "Enter a number:", "Save", "Skip", keyboard: Keyboard.Numeric);
                if (string.IsNullOrWhiteSpace(answer)) return;
                if (!int.TryParse(answer.ReplaceLineEndings("\n"), out int extraordinary) || extraordinary < 0)
                {
                    await page.DisplayAlert("Invalid Count", "Enter a valid number.", "OK");
                    return;
                }
                await prefixes.UpdateSessionCropResultAsync(activeSession.Id,
                    output.Panels.Count, extraordinary);
            }
        };
    }
}
