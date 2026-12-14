using Bannister.Services;

namespace Bannister.Views;

public sealed class GridCropperPage : GridCuttingPage
{
    public GridCropperPage(AuthService auth, GridCutPresetStore presets,
        IPanelSaver saver, HookPrefixService prefixes, DatabaseService database,
        IAgentBatchFilePlatform files)
        : base(CreateOptions(auth.CurrentUsername, saver, prefixes, database.IsReadOnly, files), presets) { }

    public GridCropperPage(AuthService auth, CropPresetService legacyPresets,
        IPanelSaver saver, HookPrefixService prefixes, IAgentBatchFilePlatform files)
        : base(CreateOptions(auth.CurrentUsername, saver, prefixes, legacyPresets.IsReadOnly, files),
            new GridCutPresetStore(legacyPresets)) { }

    private static GridCuttingOptions CreateOptions(string username, IPanelSaver saver,
        HookPrefixService prefixes, bool isReadOnly, IAgentBatchFilePlatform files)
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
                var files = await FilePicker.PickMultipleAsync(new PickOptions
                {
                    PickerTitle = "Select grid images", FileTypes = FilePickerFileType.Images
                });
                return files?.Select(file => new GridCuttingSource(file.FileName,
                    file.OpenReadAsync, OperatingSystem.IsAndroid() ? null : file.FullPath)).ToList() ?? [];
            },
            PickDeletableSourcesAsync = OperatingSystem.IsAndroid()
                ? files.PickDeletableImagesAsync : null,
            DeleteSourcesAsync = OperatingSystem.IsAndroid()
                ? files.DeletePickedImagesAsync : null,
            SourceFolderPlatform = files,
            InitializeAsync = prefix.InitializeAsync,
            BeforeCropAsync = prefix.ValidateAsync,
            OutputAsync = output => GridPanelOutput.SaveAsync(saver, output, "."),
            AfterCropAsync = (page, output) => prefix.RecordCropAsync(page, output.Panels.Count)
        };
    }
}
