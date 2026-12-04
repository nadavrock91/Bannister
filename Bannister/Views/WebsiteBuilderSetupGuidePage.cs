using Bannister.Models;
using Bannister.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using System.Diagnostics;

namespace Bannister.Views;

public class WebsiteBuilderSetupGuidePage : Bannister.Views.ModeThemedPage
{
    private static int TotalSteps => WebsiteSetupGuideDefinition.Steps.Count;

    private readonly AuthService _auth;
    private readonly WebsiteProjectService _projectService;
    private readonly IReadOnlyList<WebsiteSetupStep> _steps;
    private readonly HashSet<int> _completedSteps = new();
    private readonly HorizontalStackLayout _stepIndicator;
    private readonly ContentView _stepCardContainer;
    private readonly VerticalStackLayout _completionSection;
    private readonly Grid _navigationRow;
    private readonly Button _backButton;
    private readonly Button _skipButton;
    private readonly Button _markDoneButton;

    private int _currentStep = 1;

    public WebsiteBuilderSetupGuidePage(AuthService auth, WebsiteProjectService projectService)
    {
        _auth = auth;
        _projectService = projectService;
        _steps = WebsiteSetupGuideDefinition.Steps;

        Title = "Setup Guide";


        _stepIndicator = new HorizontalStackLayout
        {
            Spacing = 4,
            HorizontalOptions = LayoutOptions.Center
        };

        var restartButton = (new Button
        {
            Text = "Restart Guide",
            CornerRadius = 6,
            FontSize = 11,
            HeightRequest = 32,
            Padding = new Thickness(12, 0),
            HorizontalOptions = LayoutOptions.End
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        restartButton.Clicked += async (_, _) => await RestartGuideAsync();

        _stepCardContainer = new ContentView();

        _backButton = (new Button
        {
            Text = "Back",
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _backButton.Clicked += async (_, _) => await BackAsync();

        _skipButton = (new Button
        {
            Text = "Skip for Now",
            CornerRadius = 8,
            FontSize = 12,
            HeightRequest = 40,
            Padding = new Thickness(10, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText2);
        _skipButton.Clicked += async (_, _) => await SkipAsync();

        _markDoneButton = (new Button
        {
            Text = "Mark Done & Next",
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _markDoneButton.Clicked += async (_, _) => await MarkDoneAsync();

        _navigationRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 8,
            Children =
            {
                _backButton,
                _skipButton,
                _markDoneButton
            }
        };
        Grid.SetColumn(_backButton, 0);
        Grid.SetColumn(_skipButton, 1);
        Grid.SetColumn(_markDoneButton, 2);

        _completionSection = CreateCompletionSection();

        var content = new VerticalStackLayout
        {
            Padding = 20,
            Spacing = 16,
            Children =
            {
                (new Label
                {
                    Text = "Setup Guide",
                    FontSize = 28,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true),
                (new Label
                {
                    Text = $"{TotalSteps} steps to your first deployed website. Follow in order - Bannister handles some steps for you.",
                    FontSize = 14,
                    FontAttributes = FontAttributes.Italic
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2, classifyPageText: true),
                _stepIndicator,
                restartButton,
                _stepCardContainer,
                _navigationRow,
                _completionSection
            }
        };

        Content = new ScrollView { Content = content };
        DisplayStep(1);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await MigrateLegacySetupGuideKeysAsync(_auth.CurrentUsername);
        await LoadStateAsync();

        if (_currentStep == TotalSteps + 1 || _completedSteps.Count >= TotalSteps)
            DisplayCompletion();
        else
            DisplayStep(_currentStep);
    }

    private void DisplayStep(int stepNumber)
    {
        if (stepNumber < 1 || stepNumber > TotalSteps)
            stepNumber = 1;

        _currentStep = stepNumber;
        UpdateStepIndicator();

        var step = _steps[stepNumber - 1];
        _stepCardContainer.Content = CreateStepCard(stepNumber, step);
        _stepCardContainer.IsVisible = true;
        _navigationRow.IsVisible = true;
        _completionSection.IsVisible = false;

        _backButton.IsEnabled = stepNumber > 1;
        _skipButton.IsVisible = stepNumber < TotalSteps;
        _markDoneButton.Text = stepNumber == TotalSteps
            ? "Mark Done & Finish"
            : "Mark Done & Next";
    }

    private void DisplayCompletion()
    {
        _currentStep = TotalSteps + 1;
        for (var i = 1; i <= TotalSteps; i++)
            _completedSteps.Add(i);

        UpdateStepIndicator();
        _stepCardContainer.IsVisible = false;
        _navigationRow.IsVisible = false;
        _completionSection.IsVisible = true;
    }

    private void UpdateStepIndicator()
    {
        _stepIndicator.Children.Clear();

        for (var i = 1; i <= TotalSteps; i++)
        {
            var isCurrent = _currentStep == i;
            var isDone = _completedSteps.Contains(i) || _currentStep == TotalSteps + 1;
            var dot = (new Frame
            {
                WidthRequest = 18,
                HeightRequest = 18,
                CornerRadius = 9,
                Padding = 0,
                HasShadow = false
            }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, isCurrent ? ThemeKey.HighlightTealText : ThemeKey.CardText3).ThemeColor(VisualElement.BackgroundColorProperty, isDone && !isCurrent ? ThemeKey.HighlightTealText : (ThemeKey?)null);

            _stepIndicator.Children.Add(dot);
        }
    }

    private async Task BackAsync()
    {
        if (_currentStep <= 1)
            return;

        DisplayStep(_currentStep - 1);
        try
        {
            await SaveStateAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task SkipAsync()
    {
        if (_currentStep >= TotalSteps)
            return;

        DisplayStep(_currentStep + 1);
        try
        {
            await SaveStateAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task MarkDoneAsync()
    {
        if (_currentStep < 1 || _currentStep > TotalSteps)
            return;

        _completedSteps.Add(_currentStep);

        if (_completedSteps.Count >= TotalSteps || _currentStep == TotalSteps)
        {
            DisplayCompletion();
            try
            {
                await SaveStateAsync();
            }
            catch (ReadOnlyDatabaseException)
            {
                await ShowReadOnlyAlertAsync();
            }
            return;
        }

        DisplayStep(_currentStep + 1);
        try
        {
            await SaveStateAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task RestartGuideAsync()
    {
        var confirm = await DisplayAlert(
            "Restart Guide",
            "Restart the guide from step 1? Completed steps will be cleared.",
            "Restart",
            "Cancel");

        if (!confirm)
            return;

        _completedSteps.Clear();
        DisplayStep(1);
        try
        {
            await SaveStateAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task LoadStateAsync()
    {
        try
        {
            _completedSteps.Clear();

            var currentStepValue = await SecureStorage.GetAsync(CurrentStepKey);
            if (!int.TryParse(currentStepValue, out _currentStep) || _currentStep < 1 || _currentStep > TotalSteps + 1)
                _currentStep = 1;

            var completedValue = await SecureStorage.GetAsync(CompletedStepsKey);
            if (!string.IsNullOrWhiteSpace(completedValue))
            {
                foreach (var part in completedValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (int.TryParse(part, out var step) && step >= 1 && step <= TotalSteps)
                        _completedSteps.Add(step);
                }
            }
        }
        catch
        {
            _currentStep = 1;
            _completedSteps.Clear();
        }
    }

    private async Task SaveStateAsync()
    {
        try
        {
            await SecureStorage.SetAsync(CurrentStepKey, _currentStep.ToString());
            await SecureStorage.SetAsync(CompletedStepsKey, string.Join(",", _completedSteps.OrderBy(step => step)));
        }
        catch
        {
            // SecureStorage can fail on some platforms/configurations; the guide still works in-memory.
        }
    }

    private string CurrentStepKey => $"website_builder_setup_guide_current_step_{_auth.CurrentUsername}";

    private string CompletedStepsKey => $"website_builder_setup_guide_completed_steps_{_auth.CurrentUsername}";

    private static async Task MigrateLegacySetupGuideKeysAsync(string username)
    {
        await MigrateKeyAsync(
            $"setup_guide_current_step_{username}",
            $"website_builder_setup_guide_current_step_{username}");

        await MigrateKeyAsync(
            $"setup_guide_completed_steps_{username}",
            $"website_builder_setup_guide_completed_steps_{username}");

        static async Task MigrateKeyAsync(string oldKey, string newKey)
        {
            string? newValue = null;
            try { newValue = await SecureStorage.GetAsync(newKey); } catch { }
            if (!string.IsNullOrWhiteSpace(newValue))
                return;

            string? oldValue = null;
            try { oldValue = await SecureStorage.GetAsync(oldKey); } catch { }
            if (string.IsNullOrWhiteSpace(oldValue))
                return;

            try { await SecureStorage.SetAsync(newKey, oldValue); } catch { return; }
            try { SecureStorage.Remove(oldKey); } catch { }
        }
    }

    private VerticalStackLayout CreateCompletionSection()
    {
        var backButton = CreateInternalActionButton("Back to Website Builder", async () => await Navigation.PopAsync());
        var restartButton = (new Button
        {
            Text = "Restart Guide",
            CornerRadius = 8,
            HeightRequest = 42,
            FontSize = 13,
            HorizontalOptions = LayoutOptions.Start
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        restartButton.Clicked += async (_, _) => await RestartGuideAsync();

        return new VerticalStackLayout
        {
            IsVisible = false,
            Spacing = 14,
            Children =
            {
                (new Frame
                {
                    CornerRadius = 10,
                    Padding = 16,
                    HasShadow = false,
                    Content = new VerticalStackLayout
                    {
                        Spacing = 12,
                        Children =
                        {
                            (new Label
                            {
                                Text = "You're Set Up!",
                                FontSize = 22,
                                FontAttributes = FontAttributes.Bold
                            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true),
                            (new Label
                            {
                                Text = $"All {TotalSteps} steps complete. From here, the recurring loop is: Codex edits files -> npm run dev to test -> git push to deploy. Bannister's task counter tracks your progress.",
                                FontSize = 14,
                                LineBreakMode = LineBreakMode.WordWrap
                            }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true),
                            backButton,
                            restartButton
                        }
                    }
                }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator)
            }
        };
    }

    private View CreateStepCard(int number, WebsiteSetupStep step)
    {
        var actions = step.Actions.Select(CreateActionButton).ToArray();
        var badge = (new Frame
        {
            WidthRequest = 36,
            HeightRequest = 36,
            CornerRadius = 18,
            Padding = 0,
            HasShadow = false,
            Content = (new Label
            {
                Text = number.ToString(),
                FontSize = 16,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText1, classifyPageText: true)
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.HighlightTealText).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightTealText);
        Grid.SetColumn(badge, 0);

        var titleLabel = (new Label
        {
            Text = step.Title,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true);
        Grid.SetColumn(titleLabel, 1);

        var titleRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 12,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                badge,
                titleLabel
            }
        };

        var cardContent = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                titleRow,
                (new Label
                {
                    Text = step.Text,
                    FontSize = 14,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1, classifyPageText: true)
            }
        };

        if (actions.Length > 0)
        {
            var actionStack = new VerticalStackLayout
            {
                Spacing = 8
            };

            foreach (var action in actions)
                actionStack.Children.Add(action);

            cardContent.Children.Add(actionStack);
        }

        return (new Frame
        {
            CornerRadius = 10,
            Padding = 16,
            HasShadow = false,
            Content = cardContent
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
    }

    private Button CreateActionButton(WebsiteSetupAction action)
    {
        return action.Kind switch
        {
            WebsiteSetupActionKind.CreateProjectFolder => CreateInternalActionButton(action.Label, async () => await CreateProjectFolderFromWizardAsync()),
            WebsiteSetupActionKind.OpenProjectFolder => CreateInternalActionButton(action.Label, async () => await OpenProjectFolderFromWizardAsync()),
            _ => CreateExternalLinkButton(action.Label, action.Payload)
        };
    }

    private async Task CreateProjectFolderFromWizardAsync()
    {
        if (DeviceInfo.Current.Platform != DevicePlatform.WinUI)
        {
            await DisplayAlert("Windows only", "Folder creation is supported on Windows only.", "OK");
            return;
        }

        var project = await GetLastSelectedProjectOrAlertAsync();
        if (project == null)
            return;

        var parentPath = await WebsiteFolderHelper.PickParentFolderPathAsync(this);
        if (string.IsNullOrWhiteSpace(parentPath))
            return;

        var folderName = WebsiteFolderHelper.DeriveFolderName(project.Title, project.Id);
        var targetPath = Path.Combine(parentPath, folderName);

        try
        {
            Directory.CreateDirectory(targetPath);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Folder not created", $"Could not create the folder: {ex.Message}", "OK");
            return;
        }

        try
        {
            if (await _projectService.SetCodebasePathAsync(project.Id, targetPath))
                await DisplayAlert("Folder created", $"Folder created at {targetPath}", "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task OpenProjectFolderFromWizardAsync()
    {
        if (DeviceInfo.Current.Platform != DevicePlatform.WinUI)
        {
            await DisplayAlert("Windows only", "Folder operations are supported on Windows only.", "OK");
            return;
        }

        var project = await GetLastSelectedProjectOrAlertAsync();
        if (project == null)
            return;

        if (string.IsNullOrWhiteSpace(project.CodebasePath))
        {
            await DisplayAlert("Folder not set", "Create the folder first, then use Open Folder.", "OK");
            return;
        }

        if (!Directory.Exists(project.CodebasePath))
        {
            await DisplayAlert("Folder not found", $"Folder not found at {project.CodebasePath}. Re-create the folder.", "OK");
            return;
        }

        Process.Start("explorer.exe", project.CodebasePath);
    }

    private async Task<WebsiteProject?> GetLastSelectedProjectOrAlertAsync()
    {
        var projectId = await GetLastSelectedProjectIdAsync();
        if (projectId <= 0)
        {
            await DisplayAlert(
                "Save a project first",
                "Go to Website Builder, save an idea, purchase a domain, and save it as a project. Then return to this step.",
                "OK");
            return null;
        }

        var project = await _projectService.GetByIdAsync(projectId);
        if (project == null || !string.Equals(project.Username, _auth.CurrentUsername, StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert(
                "Save a project first",
                "The last selected project could not be found. Go to Website Builder, load or create a project, then return to this step.",
                "OK");
            return null;
        }

        return project;
    }

    private async Task<int> GetLastSelectedProjectIdAsync()
    {
        try
        {
            var value = await SecureStorage.GetAsync($"website_builder_last_project_id_{_auth.CurrentUsername}");
            return int.TryParse(value, out var projectId) ? projectId : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static Button CreateExternalLinkButton(string label, string url)
    {
        var button = (new Button
        {
            Text = label,
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13,
            HorizontalOptions = LayoutOptions.Start
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        button.Clicked += async (_, _) => await Launcher.OpenAsync(url);
        return button;
    }

    private static Button CreateInternalActionButton(string label, Func<Task> onClick)
    {
        var button = (new Button
        {
            Text = label,
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 42,
            FontSize = 13,
            HorizontalOptions = LayoutOptions.Start
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.HighlightTealText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        button.Clicked += async (_, _) => await onClick();
        return button;
    }

    private async Task ShowReadOnlyAlertAsync()
    {
        await DisplayAlert("Read-only", "Read-only on this device. Sync from master to modify Website Builder data.", "OK");
    }

}
