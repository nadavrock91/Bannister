using Bannister.Services;

namespace Bannister.Views;

public class DevWorkflowPage : Bannister.Views.ModeThemedPage
{
    private readonly DevWorkflowView _view;

    public DevWorkflowPage(AuthService auth, DevWorkflowService service)
    {
        Title = "Dev Workflow";

        _view = new DevWorkflowView(
            () => auth.CurrentUsername,
            service);
        Content = _view;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _view.ActivateAsync();
    }
}
