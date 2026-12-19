namespace Bannister.Helpers;

/// <summary>
/// Helper class for playing sound effects
/// </summary>
public static class SoundHelper
{
    private const string CapSoundPreference = "level_cap_sound_enabled";
    private static readonly SemaphoreSlim CapSoundLock = new(1, 1);

    public static bool CapBlockedSoundEnabled
    {
        get => Preferences.Default.Get(CapSoundPreference, true);
        set => Preferences.Default.Set(CapSoundPreference, value);
    }

    public static async Task PlayCapBlockedSound()
    {
        if (!CapBlockedSoundEnabled) return;
        bool acquired = false;
        try
        {
            await CapSoundLock.WaitAsync();
            acquired = true;
            string path = Path.Combine(FileSystem.CacheDirectory, "cap_locked.wav");
            await using var source = await FileSystem.OpenAppPackageFileAsync("cap_locked.wav");
            using var bundledStream = new MemoryStream();
            await source.CopyToAsync(bundledStream);
            byte[] bundled = bundledStream.ToArray();
            // Recheck the bundled asset every time so an app update cannot play an old cache copy.
            if (!File.Exists(path) ||
                !(await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(bundled))
            {
                await File.WriteAllBytesAsync(path, bundled);
            }
#if ANDROID
            var player = new Android.Media.MediaPlayer();
            player.SetDataSource(path);
            player.Prepare();
            player.Completion += (_, _) => player.Release();
            player.Start();
#elif WINDOWS
            var player = new global::Windows.Media.Playback.MediaPlayer();
            var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            player.Source = global::Windows.Media.Core.MediaSource.CreateFromStorageFile(file);
            player.MediaEnded += (_, _) => player.Dispose();
            player.Play();
#endif
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Cap sound error: {ex}");
        }
        finally
        {
            if (acquired) CapSoundLock.Release();
        }
    }

    public static async Task PlayExpGainSound()
    {
        try
        {
#if WINDOWS
            Console.Beep(800, 100); // 800 Hz for 100ms - short beep
#endif
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Sound error: {ex.Message}");
        }
    }

    public static async Task PlayLevelUpSound()
    {
        try
        {
#if WINDOWS
            Console.Beep(523, 100); // C note
            await Task.Delay(50);
            Console.Beep(659, 100); // E note
            await Task.Delay(50);
            Console.Beep(784, 200); // G note - longer
#endif
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Sound error: {ex.Message}");
        }
    }
}
