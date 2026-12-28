using Bannister.Models;
namespace Bannister.Views;

// Compatibility entry points; the complete round trip lives in DiscussWithLlmFlow.
public static class ContextGameQuickInterview
{
    public static bool HasPending(Game game) => DiscussWithLlmFlow.HasPending(game);
    public static bool HasPending(EscalationLevelCap cap) => DiscussWithLlmFlow.HasPending(cap);
    public static Task<bool> ShowAsync(ModeThemedPage page, Game game, Action<string>? onPromptCopied = null) =>
        DiscussWithLlmFlow.ShowAsync(page, game, onPromptCopied);
    public static Task<bool> ShowAsync(ModeThemedPage page, EscalationLevelCap cap, Action<string>? onPromptCopied = null) =>
        DiscussWithLlmFlow.ShowAsync(page, cap, onPromptCopied);
}