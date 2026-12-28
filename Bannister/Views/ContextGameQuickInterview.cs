using Bannister.Models;
namespace Bannister.Views;

// Compatibility entry points; the complete round trip lives in ConsultJarvisFlow.
public static class ContextGameQuickInterview
{
    public static bool HasPending(Game game) => ConsultJarvisFlow.HasPending(game);
    public static bool HasPending(EscalationLevelCap cap) => ConsultJarvisFlow.HasPending(cap);
    public static Task<bool> ShowAsync(ModeThemedPage page, Game game, Action<string>? onPromptCopied = null) =>
        ConsultJarvisFlow.ShowAsync(page, game, onPromptCopied);
    public static Task<bool> ShowAsync(ModeThemedPage page, EscalationLevelCap cap, Action<string>? onPromptCopied = null) =>
        ConsultJarvisFlow.ShowAsync(page, cap, onPromptCopied);
}