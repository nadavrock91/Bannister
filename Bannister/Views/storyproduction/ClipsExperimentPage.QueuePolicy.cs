using Bannister.Services;

namespace Bannister.Views;

public partial class ClipsExperimentPage
{
    private async Task<(bool Applied, T Result)> WithUpNextConsentAsync<T>(Func<ClipsExperimentService.UpNextConsent?, Task<T>> action)
    {
        ClipsExperimentService.UpNextConsent? consent = null;
        while (true) {
            try { return (true, await action(consent)); }
            catch (ClipsExperimentService.UpNextConsentRequired required) {
                string move = $"Move the extra {required.Extra} to Do Eventually";
                string? choice = await MediaDialogs.ChooseAsync(this, "Up Next limit", required.Message,
                    [move, "Add to Up Next anyway"]);
                if (choice == null || choice == "Cancel") return (false, default!);
                consent = new(required.Limit, required.ProposedCount, choice == move);
            }
        }
    }
}
