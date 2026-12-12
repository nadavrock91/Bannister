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
        var prefix = new GridCropPrefixExtension(username, prefixes, isReadOnly);
        return new GridCuttingOptions
        {
            Title = "Grid Cropper",
            Username = username,
            ExtraFieldsTitle = "Prefix Tracking",
            ExtraFields = prefix.View,
            PickSourcesAsync = async () =>
            {
                var file = await FilePicker.PickAsync(new PickOptions
                {
                    PickerTitle = "Select grid image", FileTypes = FilePickerFileType.Images
                });
                return file == null ? [] :
                    [new GridCuttingSource(file.FileName, file.OpenReadAsync, file.FullPath)];
            },
            InitializeAsync = prefix.InitializeAsync,
            BeforeCropAsync = prefix.ValidateAsync,
            OutputAsync = output => GridPanelOutput.SaveAsync(saver, output, "."),
            AfterCropAsync = (page, output) => prefix.RecordCropAsync(page, output.Panels.Count)
        };
    }
}
