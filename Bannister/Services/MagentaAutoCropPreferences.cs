namespace Bannister.Services;

public static class MagentaAutoCropPreferences
{
    private const string AskKey = "grid_cut_magenta_ask";
    private const string ModeKey = "grid_cut_magenta_mode";
    public const string Ask = "Ask";
    public const string AlwaysAuto = "Always auto";
    public const string AlwaysManual = "Always manual";

    public const string Explanation =
        "Auto-crop finds panels by their separator lines. Ask the image generator for solid pure magenta (#FF00FF) lines about 16 px thick between all panels, running straight and edge to edge, with a magenta border around the sheet, and no magenta anywhere inside the panels.";
    public const string GeneratorInstruction =
        "Draw solid pure magenta (#FF00FF) separator lines about 16 px thick between every panel, straight and edge to edge, with a magenta border around the entire sheet; use no magenta anywhere inside the panels.";

    public static bool AskWhenLoading
    {
        get => Preferences.Default.Get(AskKey, true);
        set => Preferences.Default.Set(AskKey, value);
    }

    public static string DefaultAnswer
    {
        get
        {
            string value = Preferences.Default.Get(ModeKey, Ask);
            return value is Ask or AlwaysAuto or AlwaysManual ? value : Ask;
        }
        set => Preferences.Default.Set(ModeKey,
            value is Ask or AlwaysAuto or AlwaysManual ? value : Ask);
    }
}
