using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

// Adapter for callers that want live Quick Access prompts in the generic workbench.
internal static class QuickAccessPromptTemplateSource
{
    public static PromptTemplateExternalSource Create(ModeThemedPage page,
        QuickAccessActionService service, string username, string kind)
    {
        return new PromptTemplateExternalSource
        {
            Key = "quick-access",
            DisplayName = "Quick Access",
            ListAsync = async () =>
            {
                var actions = (await service.GetAllAsync(username))
                    .Where(IsPrompt).ToList();
                var categories = await service.GetCategoriesAsync(username);
                var links = await service.GetCategoryLinksAsync(username);
                var templates = new List<PromptTemplateDefinition>();
                foreach (var action in actions)
                {
                    var actionCategories = categories.Where(category =>
                        links.GetValueOrDefault(action.Id)?.Contains(category.Id) == true).ToList();
                    if (actionCategories.Count == 0)
                        templates.Add(AsTemplate(action, kind, "Uncategorized", 0));
                    else
                        foreach (var category in actionCategories)
                            templates.Add(AsTemplate(action, kind, category.Name, category.Id));
                }
                return templates;
            },
            ResolveAsync = async id =>
            {
                string first = id.Split(':', 2)[0];
                if (!int.TryParse(first, out int actionId)) return null;
                var action = (await service.GetAllAsync(username))
                    .FirstOrDefault(item => item.Id == actionId && IsPrompt(item));
                return action == null ? null : AsTemplate(action, kind, "", 0);
            },
            ManageAsync = () => QuickAccessActionManager.ShowAsync(page, service, username)
        };
    }

    private static bool IsPrompt(QuickAccessAction action) =>
        (action.ActionType is "copy_to_clipboard" or "prompt_wrap") &&
        !string.IsNullOrWhiteSpace(action.PromptText);

    private static PromptTemplateDefinition AsTemplate(QuickAccessAction action,
        string kind, string group, int categoryId) => new()
        {
            Id = $"{action.Id}:{categoryId}", Kind = kind, Name = action.Title,
            Body = action.PromptText ?? "", ExternalGroup = group
        };
}
