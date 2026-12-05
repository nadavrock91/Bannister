using Bannister.Models;
using Bannister.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;
using System.Diagnostics;

namespace Bannister.Views;

public class WebsiteBuilderPage : Bannister.Views.ModeThemedPage
{
    private const string DefaultPromptConstraints =
        "Never writes a fix prompt before an inspection. If the root cause isn't confirmed from actual code or a live API response, the only valid output is a READ-ONLY diagnostic prompt. A fix prompt without a preceding diagnostic is a guess, and guesses ship wrong commits.";

    private const string IdeasPrompt = @"I'm looking for 100 website ideas to build for the purpose of making money online.

Generate the ideas based on what you know about me from public information and context: I'm Nadav, an independent content creator and software developer. I make AI-generated short films and philosophical video essays — typically 3-minute shorts and 8-minute vlog essays — with a painterly storybook aesthetic and themes around philosophy, AI, consciousness, fear, discipline, and human potential. On the software side I build Bannister, a gamified productivity app using .NET MAUI 8 and C# with SQLite, plus a few side projects involving image processing pipelines, Etsy publishing workflows, and AI image management tools. I have a daily creative discipline of producing one story or video per day. I'm comfortable with C#, .NET, basic web stack, and AI tooling.

Generate 100 distinct website ideas tailored to my background and skills that could realistically generate revenue. For each idea include:
- A short name/title (one line)
- A one-paragraph description of what the site is and how it makes money
- The primary monetization model (e.g. ads, subscription, digital product, affiliate, services, marketplace)
- Rough difficulty to build (low/medium/high) and time to first revenue (weeks/months)

Format the output as a numbered list 1 to 100. Be specific and concrete. Avoid generic ideas like 'a blog' or 'sell a course' — every idea should have a unique angle, niche, or mechanic. Some ideas should leverage my existing creator audience and content, some should leverage my dev skills, some should be standalone web products that don't depend on either.

No preamble. Start directly with idea 1.";

    private const string DomainNamesPromptTemplate = @"I have an idea for a website I want to build. Suggest 20 domain name candidates for it.

My idea:
Title: {0}

Description:
{1}

Constraints for the domain suggestions:
- Short (ideally 4 to 14 characters before the TLD)
- Brandable and easy to spell
- Easy to remember and pronounce
- No hyphens, no numbers
- .com preferred; also include some .ai .io .co .app variants
- Mix of literal-descriptive names (clear what the site is about) and made-up brandable names (memorable, distinctive)
- Suggest both single-word and compound-word options
- Avoid trademark conflicts with major brands

Output as a plain numbered list 1 to 20, one domain per line, with the TLD included on each line. No commentary, no explanation, no preamble. Just the numbered list of domain names.";

    private const string UpdateSummaryPrompt = "You are reviewing a website-in-progress to produce a summary that will give context to a fresh LLM chat session later.\n\nRead through the project files in this folder and produce a concise summary covering:\n\n1. WHAT THE SITE IS: one-paragraph description of the project's purpose and target audience based on the code.\n2. CURRENT STATE: what pages, components, and features exist right now.\n3. TECH STACK: framework, key dependencies, styling approach.\n4. STRUCTURE: notable folder organization decisions.\n5. RECENT WORK: from git log if available, what's been changed recently.\n6. WHAT'S MISSING: obvious gaps or unfinished pieces.\n\nKeep the summary to 200-400 words total. Use plain text with clear section headers. Output ONLY the summary text - no preamble, no follow-up offers, just the summary I can copy into a separate tool.";

    private const string VisionRefinementPromptTemplate = "I'm building a website called {0}. Below is my raw description of what I want this site to be, written informally in my own words. Please rewrite this as a clear concise vision statement suitable for handing to other LLMs as context for development tasks. Keep the spirit of what I said but make it well-structured, complete, and actionable. Cover: target audience, core purpose, key features the site should have, the tone/feel, and what makes it different from alternatives. Output ONLY the rewritten vision text - no preamble, no follow-up offers.\n\nMY RAW DESCRIPTION:\n{1}";

    private readonly AuthService _auth;
    private readonly WebsiteProjectService _projectService;
    private readonly DevWorkflowService _devWorkflowService;
    private readonly WebsiteIdeaService _ideaService;
    private readonly Picker _ideaPicker;
    private readonly Picker _projectPicker;
    private readonly Entry _ideaTitleEntry;
    private readonly Editor _ideaEditor;
    private readonly Button _deleteIdeaButton;
    private readonly VerticalStackLayout _ideaSection;
    private readonly VerticalStackLayout _domainSection;
    private readonly Entry _purchasedDomainEntry;
    private readonly VerticalStackLayout _projectSection;
    private readonly ContentView _embeddedDevWorkflowHost;
    private readonly VerticalStackLayout _embeddedDevWorkflowBody;
    private readonly Button _embeddedDevWorkflowToggle;
    private DevWorkflowView? _embeddedDevWorkflowView;
    private int _embeddedDevWorkflowActivation;
    private readonly Label _projectTitleHeaderLabel;
    private readonly Label _projectIdeaReferenceLabel;
    private readonly Label _visionStatusLabel;
    private readonly Label _visionPreviewLabel;
    private readonly Button _editVisionRawButton;
    private readonly Button _copyVisionRefinementPromptButton;
    private readonly Button _pasteVisionRefinedButton;
    private readonly Label _summaryPreviewLabel;
    private readonly Button _copySummaryPromptButton;
    private readonly Button _pasteSummaryResultButton;
    private readonly Label _codebasePathLabel;
    private readonly Button _editCodebasePathButton;
    private readonly Label _siteUrlLabel;
    private readonly Button _editSiteUrlButton;
    private readonly Label _deployDashboardLabel;
    private readonly Button _editDeployDashboardButton;
    private readonly Label _deployCommandLabel;
    private readonly Button _editDeployCommandButton;
    private readonly Label _promptConstraintsLabel;
    private readonly Button _editPromptConstraintsButton;
    private readonly Button _copyCodexCommandButton;
    private readonly Button _openTerminalButton;
    private readonly Button _deleteProjectButton;

    private List<WebsiteIdea> _ideasCache = new();
    private List<WebsiteProject> _projectsCache = new();
    private int _currentIdeaId;
    private int _currentProjectId;
    private bool _isRefreshingPickers;

    public WebsiteBuilderPage(AuthService auth, WebsiteProjectService projectService,
        WebsiteIdeaService ideaService, DevWorkflowService devWorkflowService)
    {
        _auth = auth;
        _projectService = projectService;
        _devWorkflowService = devWorkflowService;
        _ideaService = ideaService;
        Title = "Website Builder";


        _ideaPicker = CreatePicker("Load a saved idea...");
        _ideaPicker.SelectedIndexChanged += async (_, _) => await OnIdeaSelectedAsync();

        _projectPicker = CreatePicker("Load a saved project...");
        _projectPicker.SelectedIndexChanged += async (_, _) => await OnProjectSelectedAsync();

        var newIdeaButton = CreateSecondaryButton("New Idea");
        newIdeaButton.Clicked += async (_, _) => await ClearAllAsync();

        var newProjectButton = CreateSecondaryButton("New Project");
        newProjectButton.Clicked += async (_, _) => await ClearProjectStateAsync();

        var copyIdeasButton = CreatePrimaryButton("Copy Ideas Prompt to Clipboard", ThemeKey.InfoText);
        copyIdeasButton.Clicked += async (_, _) => await CopyIdeasPromptAsync();

        _ideaTitleEntry = (new Entry
        {
            Placeholder = "Short idea title"
        }).ThemeColor(Entry.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Entry.TextColorProperty, ThemeKey.InputText).ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3);

        _ideaEditor = (new Editor
        {
            Placeholder = "Paste the selected website idea or notes here...",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 200
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.InputText).ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);

        var saveIdeaButton = CreatePrimaryButton("Save Idea", ThemeKey.SuccessButtonBackground);
        saveIdeaButton.Clicked += async (_, _) => await SaveIdeaAsync();

        _deleteIdeaButton = CreateDangerButton("Delete Idea");
        _deleteIdeaButton.IsVisible = false;
        _deleteIdeaButton.Clicked += async (_, _) => await DeleteIdeaAsync();

        var copyDomainPromptButton = CreatePrimaryButton("Copy Domain Names Prompt to Clipboard", ThemeKey.InfoText);
        copyDomainPromptButton.Clicked += async (_, _) => await CopyDomainNamesPromptAsync();

        var goToGoDaddyButton = CreatePrimaryButton("Go to GoDaddy", ThemeKey.InfoText);
        goToGoDaddyButton.ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        goToGoDaddyButton.FontAttributes = FontAttributes.Bold;
        goToGoDaddyButton.Clicked += async (_, _) => await Launcher.OpenAsync("https://www.godaddy.com/en");

        _purchasedDomainEntry = (new Entry
        {
            Placeholder = "e.g. hookbrain.com"
        }).ThemeColor(Entry.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Entry.TextColorProperty, ThemeKey.InputText).ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3);

        var saveProjectFromDomainButton = CreatePrimaryButton("Save as Project", ThemeKey.SuccessButtonBackground);
        saveProjectFromDomainButton.Clicked += async (_, _) => await SaveProjectFromPurchasedDomainAsync();

        _domainSection = new VerticalStackLayout
        {
            Spacing = 12,
            IsVisible = false,
            Children =
            {
                CreateSectionHeader("Step 2: Pick and Purchase Domain"),
                copyDomainPromptButton,
                goToGoDaddyButton,
                (new Label { Text = "Purchased Domain", FontSize = 14, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                _purchasedDomainEntry,
                saveProjectFromDomainButton
            }
        };

        _ideaSection = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                CreateSectionHeader("Step 1: Ideas for Website"),
                copyIdeasButton,
                (new Label { Text = "Idea Title", FontSize = 14, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                _ideaTitleEntry,
                (new Label { Text = "Selected Idea / Notes", FontSize = 14, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                _ideaEditor,
                saveIdeaButton,
                _deleteIdeaButton
            }
        };

        _projectTitleHeaderLabel = (new Label
        {
            FontSize = 28,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        _projectIdeaReferenceLabel = (new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Italic,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);

        _visionStatusLabel = (new Label
        {
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);

        _visionPreviewLabel = (new Label
        {
            FontSize = 13,
            MaxLines = 3,
            LineBreakMode = LineBreakMode.TailTruncation,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);

        _editVisionRawButton = (new Button
        {
            Text = "Edit Vision (Your Words)",
            CornerRadius = 8,
            HeightRequest = 42
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _editVisionRawButton.Clicked += async (_, _) => await EditVisionRawAsync();

        _copyVisionRefinementPromptButton = (new Button
        {
            Text = "Copy Vision Refinement Prompt",
            CornerRadius = 8,
            HeightRequest = 42
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _copyVisionRefinementPromptButton.Clicked += async (_, _) => await CopyVisionRefinementPromptAsync();

        _pasteVisionRefinedButton = (new Button
        {
            Text = "Paste Refined Vision",
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 8,
            HeightRequest = 42
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteVisionRefinedButton.Clicked += async (_, _) => await PasteVisionRefinedAsync();

        var visionSection = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label
                {
                    Text = "Vision",
                    FontSize = 14,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                _visionStatusLabel,
                _visionPreviewLabel,
                _editVisionRawButton,
                _copyVisionRefinementPromptButton,
                _pasteVisionRefinedButton
            }
        };

        _codebasePathLabel = (new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Italic,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);

        _editCodebasePathButton = (new Button
        {
            Text = "Edit Code Folder Path",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _editCodebasePathButton.Clicked += async (_, _) => await EditCodebasePathAsync();

        _siteUrlLabel = (new Label
        {
            Text = "Site URL: (none)",
            FontSize = 12,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);

        _editSiteUrlButton = (new Button
        {
            Text = "Set Site URL",
            CornerRadius = 8,
            HeightRequest = 32,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _editSiteUrlButton.Clicked += async (_, _) => await EditSiteUrlAsync();

        _deployDashboardLabel = (new Label
        {
            Text = "Deploy dashboard: (none)",
            FontSize = 12,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);

        _editDeployDashboardButton = (new Button
        {
            Text = "Set Deploy Dashboard URL",
            CornerRadius = 8,
            HeightRequest = 32,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _editDeployDashboardButton.Clicked += async (_, _) => await EditDeployDashboardAsync();

        _deployCommandLabel = (new Label
        {
            Text = "Deploy command: (none)",
            FontSize = 12,
            LineBreakMode = LineBreakMode.TailTruncation
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);

        _editDeployCommandButton = (new Button
        {
            Text = "Set Deploy Command",
            CornerRadius = 8,
            HeightRequest = 32,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _editDeployCommandButton.Clicked += async (_, _) => await EditDeployCommandAsync();

        _promptConstraintsLabel = (new Label
        {
            Text = "Prompt constraints: (none)",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);

        _editPromptConstraintsButton = (new Button
        {
            Text = "Edit Prompt Constraints",
            CornerRadius = 8,
            HeightRequest = 32,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        _editPromptConstraintsButton.Clicked += async (_, _) => await EditPromptConstraintsAsync();

        var restoreDefaultConstraintsButton = (new Button
        {
            Text = "Restore Default Constraints",
            CornerRadius = 8,
            HeightRequest = 32,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        restoreDefaultConstraintsButton.Clicked += async (_, _) =>
        {
            var project = await GetCurrentProjectOrAlertAsync();
            if (project == null) return;

            bool confirmed = await DisplayAlert(
                "Restore Default Constraints",
                "This will append the default constraints to your existing ones. Continue?",
                "Continue",
                "Cancel");
            if (!confirmed) return;

            project.PromptConstraints = string.IsNullOrWhiteSpace(project.PromptConstraints)
                ? DefaultPromptConstraints
                : $"{project.PromptConstraints.TrimEnd()}\n{DefaultPromptConstraints}";
            await _projectService.SaveAsync(project);
            UpdatePromptConstraintsDisplay(project);
        };

        _copyCodexCommandButton = (new Button
        {
            Text = "Copy CD + Codex Command",
            CornerRadius = 8,
            HeightRequest = 42,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _copyCodexCommandButton.Clicked += async (_, _) => await CopyCodexCommandAsync();

        _openTerminalButton = (new Button
        {
            Text = "Open Terminal",
            CornerRadius = 8,
            HeightRequest = 42
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _openTerminalButton.Clicked += async (_, _) => await OpenTerminalAsync();

        _summaryPreviewLabel = (new Label
        {
            FontSize = 13,
            MaxLines = 3,
            LineBreakMode = LineBreakMode.TailTruncation,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);

        _copySummaryPromptButton = (new Button
        {
            Text = "Copy Update Summary Prompt",
            CornerRadius = 8,
            HeightRequest = 42
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _copySummaryPromptButton.Clicked += async (_, _) => await CopyUpdateSummaryPromptAsync();

        _pasteSummaryResultButton = (new Button
        {
            Text = "Paste Summary Result",
            CornerRadius = 8,
            HeightRequest = 42,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteSummaryResultButton.Clicked += async (_, _) => await PasteSummaryResultAsync();

        var projectSummarySection = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label
                {
                    Text = "Project Summary",
                    FontSize = 14,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                _summaryPreviewLabel,
                _copySummaryPromptButton,
                _pasteSummaryResultButton
            }
        };

        var projectFilesSection = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label
                {
                    Text = "Project Files",
                    FontSize = 14,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                _codebasePathLabel,
                _editCodebasePathButton,
                _copyCodexCommandButton,
                _openTerminalButton,
                _siteUrlLabel,
                _editSiteUrlButton,
                _deployDashboardLabel,
                _editDeployDashboardButton,
                _deployCommandLabel,
                _editDeployCommandButton,
                _promptConstraintsLabel,
                _editPromptConstraintsButton,
                restoreDefaultConstraintsButton
            }
        };

        _deleteProjectButton = CreateDangerButton("Delete Project");
        _deleteProjectButton.Clicked += async (_, _) => await DeleteProjectAsync();

        bool devWorkflowExpanded = Preferences.Default.Get("website_builder_dev_workflow_expanded", true);
        _embeddedDevWorkflowHost = new ContentView { HorizontalOptions = LayoutOptions.Fill };
        _embeddedDevWorkflowBody = new VerticalStackLayout
        {
            IsVisible = devWorkflowExpanded,
            HorizontalOptions = LayoutOptions.Fill,
            Children = { _embeddedDevWorkflowHost }
        };
        _embeddedDevWorkflowToggle = CreateSecondaryButton(devWorkflowExpanded ? "Collapse" : "Expand");
        _embeddedDevWorkflowToggle.HorizontalOptions = LayoutOptions.End;
        _embeddedDevWorkflowToggle.Clicked += (_, _) =>
        {
            bool expanded = !_embeddedDevWorkflowBody.IsVisible;
            _embeddedDevWorkflowBody.IsVisible = expanded;
            _embeddedDevWorkflowToggle.Text = expanded ? "Collapse" : "Expand";
            Preferences.Default.Set("website_builder_dev_workflow_expanded", expanded);
        };
        var embeddedDevWorkflowHeader = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        embeddedDevWorkflowHeader.Add((new Label
        {
            Text = "Dev Workflow",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
        embeddedDevWorkflowHeader.Add(_embeddedDevWorkflowToggle, 1, 0);
        var embeddedDevWorkflowSection = (new Frame
        {
            Padding = 12,
            CornerRadius = 9,
            HasShadow = false,
            HorizontalOptions = LayoutOptions.Fill,
            Content = new VerticalStackLayout
            {
                Spacing = 8,
                Children = { embeddedDevWorkflowHeader, _embeddedDevWorkflowBody }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator)
          .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.CardBackground);

        _projectSection = new VerticalStackLayout
        {
            Spacing = 14,
            IsVisible = false,
            Children =
            {
                _projectTitleHeaderLabel,
                _projectIdeaReferenceLabel,
                embeddedDevWorkflowSection,
                visionSection,
                projectSummarySection,
                projectFilesSection,
                _deleteProjectButton
            }
        };

        var setupGuideButton = (new Button
        {
            Text = "Setup Guide",
            CornerRadius = 6,
            HeightRequest = 32,
            FontSize = 13,
            Padding = new Thickness(12, 0),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        setupGuideButton.Clicked += async (_, _) => await Navigation.PushAsync(new WebsiteBuilderSetupGuidePage(_auth, _projectService));

        var mainScroll = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 20,
                Spacing = 14,
                Children =
                {
                    CreateTitleRow(setupGuideButton),
                    (new Label
                    {
                        Text = "Generate website ideas via LLM, save selected ones as projects.",
                        FontSize = 15,
                        Margin = new Thickness(0, -6, 0, 8)
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2),
                    CreatePickerGrid(newIdeaButton, newProjectButton),
                    _projectSection,
                    _ideaSection,
                    _domainSection
                }
            }
        };

        Content = new Grid
        {
            Children =
            {
                mainScroll
            }
        };
    }

    private static View CreateTitleRow(Button setupGuideButton)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 12
        };

        grid.Add((new Label
        {
            Text = "Website Builder",
            FontSize = 28,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);
        grid.Add(setupGuideButton, 1, 0);
        return grid;
    }

    private async Task ActivateEmbeddedDevWorkflowAsync(WebsiteProject websiteProject)
    {
        int activation = ++_embeddedDevWorkflowActivation;
        var previous = _embeddedDevWorkflowView?.CurrentSelection;
        int? initialWorkflowId = previous?.WorkflowId ??
            await _devWorkflowService.GetLastUsedWorkflowIdAsync();
        int? initialProjectId = previous?.ProjectId ??
            await _devWorkflowService.GetLastUsedProjectIdAsync();

        if (!string.IsNullOrWhiteSpace(websiteProject.CodebasePath))
        {
            string websiteFolder = NormalizeFolderForMatch(websiteProject.CodebasePath);
            foreach (var project in await _devWorkflowService.GetProjectsAsync(_auth.CurrentUsername))
            {
                string devFolder = await _devWorkflowService.GetProjectFolderAsync(project.Id);
                if (string.Equals(websiteFolder, NormalizeFolderForMatch(devFolder),
                        StringComparison.OrdinalIgnoreCase))
                {
                    initialProjectId = project.Id;
                    break;
                }
            }
        }

        if (activation != _embeddedDevWorkflowActivation || websiteProject.Id != _currentProjectId) return;
        var view = new DevWorkflowView(
            () => _auth.CurrentUsername,
            _devWorkflowService,
            compact: true,
            selectionScope: $"website-builder:{_auth.CurrentUsername}:{websiteProject.Id}",
            useInternalScroll: false,
            showTitle: false);
        await view.ActivateAsync(new DevWorkflowSelection(initialWorkflowId, initialProjectId));
        if (activation != _embeddedDevWorkflowActivation || websiteProject.Id != _currentProjectId) return;
        _embeddedDevWorkflowView = view;
        _embeddedDevWorkflowHost.Content = view;
    }

    private static string NormalizeFolderForMatch(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "";
        try
        {
            return Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return folder.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshPickersAsync();
        await TryLoadLastSelectedProjectAsync();
        RefreshStateVisibility();
    }

    private View CreatePickerGrid(Button newIdeaButton, Button newProjectButton)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto }
            },
            ColumnSpacing = 10,
            RowSpacing = 10
        };

        grid.Add(_ideaPicker, 0, 0);
        grid.Add(_projectPicker, 1, 0);
        grid.Add(newIdeaButton, 0, 1);
        grid.Add(newProjectButton, 1, 1);
        return grid;
    }

    private static Picker CreatePicker(string title)
    {
        return (new Picker
        {
            Title = title
        }).ThemeColor(Picker.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Picker.TextColorProperty, ThemeKey.InputText);
    }

    private static Label CreateSectionHeader(string text)
    {
        return (new Label
        {
            Text = text,
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 12, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
    }

    private static Button CreatePrimaryButton(string text, ThemeKey backgroundColor)
    {
        return (new Button
        {
            Text = text,
            CornerRadius = 8,
            HeightRequest = 46,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText)
            .ThemeColor(Button.BackgroundColorProperty, backgroundColor);
    }

    private static Button CreateSecondaryButton(string text)
    {
        return (new Button
        {
            Text = text,
            CornerRadius = 8,
            HeightRequest = 42
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
    }

    private static Button CreateDangerButton(string text)
    {
        return (new Button
        {
            Text = text,
            CornerRadius = 8,
            HeightRequest = 44
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ErrorBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ErrorText);
    }

    private async Task CopyIdeasPromptAsync()
    {
        await Clipboard.SetTextAsync(IdeasPrompt);
        await DisplayAlert("Copied", "Prompt copied. Paste into Gemini or ChatGPT, then copy a selected idea back into the editor below.", "OK");
    }

    private async Task CopyDomainNamesPromptAsync()
    {
        if (_currentIdeaId <= 0)
        {
            await DisplayAlert("Save idea first", "Save or load an idea before copying the domain prompt.", "OK");
            return;
        }

        var title = _ideaTitleEntry.Text?.Trim() ?? "";
        var ideaText = _ideaEditor.Text?.Trim() ?? "";
        var prompt = string.Format(DomainNamesPromptTemplate, title, ideaText);
        await Clipboard.SetTextAsync(prompt);
        await DisplayAlert("Copied", "Domain names prompt copied with your idea details baked in.", "OK");
    }

    private string GetLastProjectStorageKey()
    {
        return $"website_builder_last_project_id_{_auth.CurrentUsername}";
    }

    private async Task TryLoadLastSelectedProjectAsync()
    {
        string? storedValue;
        try
        {
            storedValue = await SecureStorage.GetAsync(GetLastProjectStorageKey());
        }
        catch
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(storedValue))
            return;

        if (!int.TryParse(storedValue, out var projectId))
        {
            await ClearLastSelectedProjectIdAsync();
            return;
        }

        var project = await _projectService.GetByIdAsync(projectId);
        if (project == null || !string.Equals(project.Username, _auth.CurrentUsername, StringComparison.OrdinalIgnoreCase))
        {
            await ClearLastSelectedProjectIdAsync();
            return;
        }

        await LoadProjectAsync(project);
        var index = _projectsCache.FindIndex(p => p.Id == project.Id);
        if (index >= 0)
        {
            _isRefreshingPickers = true;
            _projectPicker.SelectedIndex = index;
            _isRefreshingPickers = false;
        }
    }

    private async Task SaveLastSelectedProjectIdAsync(int projectId)
    {
        try
        {
            await SecureStorage.SetAsync(GetLastProjectStorageKey(), projectId.ToString());
        }
        catch
        {
        }
    }

    private Task ClearLastSelectedProjectIdAsync()
    {
        try
        {
            SecureStorage.Remove(GetLastProjectStorageKey());
        }
        catch
        {
        }

        return Task.CompletedTask;
    }

    private async Task RefreshPickersAsync(int? selectIdeaId = null, int? selectProjectId = null)
    {
        _isRefreshingPickers = true;
        _ideasCache = await _ideaService.GetAllForUserAsync(_auth.CurrentUsername);
        _projectsCache = await _projectService.GetAllForUserAsync(_auth.CurrentUsername);

        _ideaPicker.ItemsSource = _ideasCache.Select(idea => idea.Title).ToList();
        var projectTitles = _projectsCache.Select(project => project.Title).ToList();
        projectTitles.Add("+ New Project");
        _projectPicker.ItemsSource = projectTitles;

        SetPickerSelection(_ideaPicker, _ideasCache.Select(i => i.Id).ToList(), selectIdeaId ?? (_currentIdeaId > 0 ? _currentIdeaId : null));
        SetPickerSelection(_projectPicker, _projectsCache.Select(p => p.Id).ToList(), selectProjectId ?? (_currentProjectId > 0 ? _currentProjectId : null));
        _isRefreshingPickers = false;
    }

    private static void SetPickerSelection(Picker picker, List<int> ids, int? selectedId)
    {
        if (!selectedId.HasValue)
        {
            picker.SelectedIndex = -1;
            return;
        }

        picker.SelectedIndex = ids.IndexOf(selectedId.Value);
    }

    private async Task OnIdeaSelectedAsync()
    {
        if (_isRefreshingPickers || _ideaPicker.SelectedIndex < 0 || _ideaPicker.SelectedIndex >= _ideasCache.Count)
            return;

        var idea = _ideasCache[_ideaPicker.SelectedIndex];
        LoadIdea(idea);
        await Task.CompletedTask;
    }

    private async Task OnProjectSelectedAsync()
    {
        if (_isRefreshingPickers || _projectPicker.SelectedIndex < 0)
            return;

        if (_projectPicker.SelectedIndex == _projectsCache.Count)
        {
            await ClearProjectStateAsync();
            return;
        }

        if (_projectPicker.SelectedIndex > _projectsCache.Count)
            return;

        var project = _projectsCache[_projectPicker.SelectedIndex];
        await LoadProjectAsync(project);
    }

    private void LoadIdea(WebsiteIdea idea)
    {
        _currentIdeaId = idea.Id;
        _currentProjectId = 0;
        _ideaTitleEntry.Text = idea.Title;
        _ideaEditor.Text = idea.IdeaText;
        _purchasedDomainEntry.Text = "";
        _projectPicker.SelectedIndex = -1;
        _ = ClearLastSelectedProjectIdAsync();
        RefreshStateVisibility();
    }

    private async Task LoadProjectAsync(WebsiteProject project)
    {
        _currentProjectId = project.Id;
        _currentIdeaId = 0;
        UpdateProjectDisplay(project);
        _ideaTitleEntry.Text = "";
        _ideaEditor.Text = "";
        _purchasedDomainEntry.Text = "";
        _ideaPicker.SelectedIndex = -1;
        _ = SaveLastSelectedProjectIdAsync(project.Id);
        RefreshStateVisibility();
        await ActivateEmbeddedDevWorkflowAsync(project);
    }

    private async Task SaveIdeaAsync()
    {
        var title = _ideaTitleEntry.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(title))
        {
            await DisplayAlert("Title required", "Enter a short idea title before saving.", "OK");
            return;
        }

        WebsiteIdea idea;
        if (_currentIdeaId > 0)
        {
            idea = await _ideaService.GetByIdAsync(_currentIdeaId) ?? new WebsiteIdea
            {
                Id = _currentIdeaId,
                Username = _auth.CurrentUsername
            };
        }
        else
        {
            idea = new WebsiteIdea { Username = _auth.CurrentUsername };
        }

        try
        {
            idea.Username = _auth.CurrentUsername;
            idea.Title = title;
            idea.IdeaText = _ideaEditor.Text?.Trim() ?? "";
            _currentIdeaId = await _ideaService.SaveAsync(idea);
            _currentProjectId = 0;
            await RefreshPickersAsync(selectIdeaId: _currentIdeaId);
            RefreshStateVisibility();
            await DisplayAlert("Saved", "Idea saved.", "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task DeleteIdeaAsync()
    {
        if (_currentIdeaId <= 0)
            return;

        var confirm = await DisplayAlert("Delete this idea?", "This website idea will be permanently deleted.", "Delete", "Cancel");
        if (!confirm)
            return;

        try
        {
            await _ideaService.DeleteAsync(_currentIdeaId);
            await ClearAllAsync();
            await DisplayAlert("Deleted", "Idea deleted.", "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task DeleteProjectAsync()
    {
        if (_currentProjectId <= 0)
            return;

        var confirm = await DisplayAlert("Delete this project?", "This website project will be permanently deleted.", "Delete", "Cancel");
        if (!confirm)
            return;

        try
        {
            await _projectService.DeleteAsync(_currentProjectId);
            await ClearLastSelectedProjectIdAsync();
            await ClearAllAsync();
            await DisplayAlert("Deleted", "Project deleted.", "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task SaveProjectFromPurchasedDomainAsync()
    {
        var domain = (_purchasedDomainEntry.Text ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(domain))
        {
            await DisplayAlert("Domain required", "Enter a purchased domain first.", "OK");
            return;
        }

        if (domain.Any(char.IsWhiteSpace))
        {
            await DisplayAlert("Invalid domain", "Domain cannot contain spaces.", "OK");
            return;
        }

        if (!domain.Contains('.'))
        {
            await DisplayAlert("Invalid domain", "Enter a domain like hookbrain.com.", "OK");
            return;
        }

        try
        {
            await PromoteIdeaToProjectAsync(domain);
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }


    private async Task PromoteIdeaToProjectAsync(string domain)
    {
        if (_currentIdeaId <= 0)
            return;

        var confirm = await DisplayAlert(
            "Save domain as project?",
            $"Save '{domain}' as the project name? This will create a project using this domain and delete the source idea.",
            "Save Project",
            "Cancel");

        if (!confirm)
            return;

        var ideaTitle = _ideaTitleEntry.Text?.Trim() ?? "";
        var ideaText = _ideaEditor.Text?.Trim() ?? "";
        var project = new WebsiteProject
        {
            Username = _auth.CurrentUsername,
            Title = domain,
            IdeaText = $"{ideaTitle}\n\n{ideaText}".Trim(),
            PromptConstraints = DefaultPromptConstraints
        };

        await _projectService.SaveAsync(project);
        await _ideaService.DeleteAsync(_currentIdeaId);
        await ClearAllAsync();
        await RefreshPickersAsync(selectProjectId: project.Id);
        var savedProject = await _projectService.GetByIdAsync(project.Id);
        if (savedProject != null)
            await LoadProjectAsync(savedProject);
        await DisplayAlert("Project created", $"Project '{domain}' created.", "OK");
    }

    private async Task ClearAllAsync()
    {
        await ClearLastSelectedProjectIdAsync();
        _currentIdeaId = 0;
        _currentProjectId = 0;
        _ideaTitleEntry.Text = "";
        _ideaEditor.Text = "";
        _projectTitleHeaderLabel.Text = "";
        _projectIdeaReferenceLabel.Text = "";
        _purchasedDomainEntry.Text = "";
        await RefreshPickersAsync();
        RefreshStateVisibility();
    }

    private async Task ClearProjectStateAsync()
    {
        await ClearLastSelectedProjectIdAsync();
        _currentProjectId = 0;
        _projectTitleHeaderLabel.Text = "";
        _projectIdeaReferenceLabel.Text = "";
        _projectPicker.SelectedIndex = -1;
        RefreshStateVisibility();
        await Task.CompletedTask;
    }

    private void UpdateProjectDisplay(WebsiteProject project)
    {
        _projectTitleHeaderLabel.Text = project.Title;
        _projectIdeaReferenceLabel.Text = project.IdeaText;
        UpdateVisionDisplay(project);
        UpdateProjectSummaryDisplay(project);
        UpdateCodebasePathDisplay(project);
        UpdateSiteUrlDisplay(project);
        UpdateDeployDashboardDisplay(project);
        UpdateDeployCommandDisplay(project);
        UpdatePromptConstraintsDisplay(project);
    }

    private void UpdateVisionDisplay(WebsiteProject project)
    {
        var hasRaw = !string.IsNullOrWhiteSpace(project.VisionRaw);
        var hasRefined = !string.IsNullOrWhiteSpace(project.VisionRefined);

        _visionStatusLabel.Text = hasRefined
            ? "Refined vision set"
            : hasRaw
                ? "Raw vision set - not yet refined"
                : "No vision set yet";

        var preview = hasRefined ? project.VisionRefined : hasRaw ? project.VisionRaw : "";
        _visionPreviewLabel.Text = preview;
        _visionPreviewLabel.IsVisible = !string.IsNullOrWhiteSpace(preview);
    }

    private void UpdateProjectSummaryDisplay(WebsiteProject project)
    {
        _summaryPreviewLabel.Text = project.ProjectSummary;
        _summaryPreviewLabel.IsVisible = !string.IsNullOrWhiteSpace(project.ProjectSummary);
    }

    private void UpdateCodebasePathDisplay(WebsiteProject project)
    {
        var hasPath = !string.IsNullOrWhiteSpace(project.CodebasePath);
        _codebasePathLabel.Text = hasPath
            ? $"Code folder: {project.CodebasePath}"
            : "No code folder set yet (use Setup Guide Step 9).";

        var isWindows = IsWindows();
        _copyCodexCommandButton.IsVisible = isWindows;
        _openTerminalButton.IsVisible = isWindows;
    }

    private void UpdateDeployCommandDisplay(WebsiteProject project)
    {
        _deployCommandLabel.Text = string.IsNullOrWhiteSpace(project.DeployCommand)
            ? "Deploy command: (none)"
            : $"Deploy command: {project.DeployCommand}";
        _editDeployCommandButton.Text = string.IsNullOrWhiteSpace(project.DeployCommand)
            ? "Set Deploy Command"
            : "Edit Deploy Command";
    }

    private void UpdateSiteUrlDisplay(WebsiteProject project)
    {
        _siteUrlLabel.Text = string.IsNullOrWhiteSpace(project.SiteUrl)
            ? "Site URL: (none)"
            : $"Site URL: {project.SiteUrl}";
    }

    private void UpdateDeployDashboardDisplay(WebsiteProject project)
    {
        _deployDashboardLabel.Text = string.IsNullOrWhiteSpace(project.DeploymentUrl)
            ? "Deploy dashboard: (none)"
            : $"Deploy dashboard: {project.DeploymentUrl}";
    }

    private void UpdatePromptConstraintsDisplay(WebsiteProject project)
    {
        var lines = (project.PromptConstraints ?? "")
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _promptConstraintsLabel.Text = lines.Length == 0
            ? "Prompt constraints: (none)"
            : $"Prompt constraints: {lines.Length} rule(s)";
    }

    private static bool IsWindows()
    {
        return DeviceInfo.Current.Platform == DevicePlatform.WinUI;
    }

    private async Task RefreshCurrentProjectAsync()
    {
        if (_currentProjectId <= 0)
            return;

        var project = await _projectService.GetByIdAsync(_currentProjectId);
        if (project == null)
        {
            await ClearAllAsync();
            return;
        }

        UpdateProjectDisplay(project);
        await RefreshPickersAsync(selectProjectId: project.Id);
        RefreshStateVisibility();
    }

    private async Task<WebsiteProject?> GetCurrentProjectOrAlertAsync()
    {
        if (_currentProjectId <= 0)
            return null;

        var project = await _projectService.GetByIdAsync(_currentProjectId);
        if (project != null)
            return project;

        await DisplayAlert("Project missing", "This project could not be found.", "OK");
        await ClearAllAsync();
        return null;
    }

    private async Task CopyUpdateSummaryPromptAsync()
    {
        await Clipboard.SetTextAsync(UpdateSummaryPrompt);
        await DisplayAlert(
            "Prompt copied",
            "Prompt copied. Paste into Codex CLI in your project folder. Codex will read the project files and output a summary. Then tap Paste Summary Result here and paste the response.",
            "OK");
    }

    private async Task PasteSummaryResultAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Edit Project Summary",
            "Paste the summary Codex returned below. Multi-line content is preserved.",
            project.ProjectSummary,
            "Paste the full summary text here...");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetProjectSummaryAsync(project.Id, result))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditVisionRawAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Edit Vision (Your Words)",
            "Describe what you want this website to be, in your own words. Don't worry about polish - this is your raw vision.",
            project.VisionRaw,
            "Type your raw vision here...");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetVisionRawAsync(project.Id, result))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task CopyVisionRefinementPromptAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (string.IsNullOrWhiteSpace(project.VisionRaw))
        {
            await DisplayAlert(
                "Raw vision missing",
                "Write your raw vision first via Edit Vision (Your Words).",
                "OK");
            return;
        }

        var prompt = string.Format(VisionRefinementPromptTemplate, project.Title, project.VisionRaw);
        await Clipboard.SetTextAsync(prompt);
        await DisplayAlert(
            "Prompt copied",
            "Prompt copied. Paste into Claude/ChatGPT to get a refined vision. Then tap Paste Refined Vision.",
            "OK");
    }

    private async Task PasteVisionRefinedAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Paste Refined Vision",
            "Paste the refined vision the LLM returned.",
            project.VisionRefined,
            "Paste refined vision text here...");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetVisionRefinedAsync(project.Id, result))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task<string?> ShowMultilineEditorAsync(
        string title,
        string subtitle,
        string initialText,
        string placeholder)
    {
        var editorPage = new WebsiteMultilineEditorPage(title, subtitle, initialText, placeholder);
        await Navigation.PushModalAsync(editorPage);
        return await editorPage.ShowAsync();
    }

    private async Task CopyCodexCommandAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (string.IsNullOrWhiteSpace(project.CodebasePath))
        {
            await DisplayAlert(
                "Code folder not set",
                "Code folder not set. Use Setup Guide Step 9 to create the project folder first.",
                "OK");
            return;
        }

        if (project.CodebasePath.Contains('"'))
        {
            await DisplayAlert("Invalid path", "Invalid characters in code folder path.", "OK");
            return;
        }

        var command = $"cd /d \"{project.CodebasePath}\" && codex";
        await Clipboard.SetTextAsync(command);
        await DisplayAlert(
            "Command copied",
            $"Command copied: {command}. Paste into a Command Prompt to navigate to your project folder and start Codex.",
            "OK");
    }

    private async Task EditPromptConstraintsAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        var result = await ShowMultilineEditorAsync(
            "Prompt Constraints",
            "One constraint per line. These are appended to EVERY outgoing LLM prompt for this project.\n\nExample:\nNEVER use Vercel cron schedules — Hobby plan silently rejects deploys with sub-daily cron intervals.\nNEVER add new npm dependencies without explicit instruction.",
            project.PromptConstraints,
            "Add constraints here, one per line...");

        if (result == null) return;

        try
        {
            project.PromptConstraints = result.Trim();
            await _projectService.SaveAsync(project);
            UpdatePromptConstraintsDisplay(project);
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditSiteUrlAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        var current = string.IsNullOrWhiteSpace(project.SiteUrl) ? "" : project.SiteUrl;

        var result = await DisplayPromptAsync(
            "Site URL",
            "The live production URL for this site.\nUsed in QA prompts to tell the QA agent what to test.\n\nExample: https://www.nftprowl.com",
            "Save",
            "Cancel",
            initialValue: current,
            maxLength: 500);

        if (result == null) return;

        try
        {
            project.SiteUrl = result.Trim();
            await _projectService.SaveAsync(project);
            UpdateSiteUrlDisplay(project);
            UpdateDeployDashboardDisplay(project);
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditDeployDashboardAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        var current = string.IsNullOrWhiteSpace(project.DeploymentUrl) ? "" : project.DeploymentUrl;

        var result = await DisplayPromptAsync(
            "Deployment Dashboard URL",
            "The hosting dashboard where you verify deployments happened.\n\nExample: https://vercel.com/nadavrock/~/deployments",
            "Save",
            "Cancel",
            initialValue: current,
            maxLength: 500);

        if (result == null) return;

        try
        {
            await _projectService.SetDeploymentUrlAsync(project.Id, result.Trim());
            await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditDeployCommandAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        var current = string.IsNullOrWhiteSpace(project.DeployCommand) ? "" : project.DeployCommand;

        var result = await DisplayPromptAsync(
            "Deploy Command",
            "Command to run after git push (from the project's codebase path).\n\nLeave empty to skip deploy.\n\nExample: vercel --prod",
            "Save",
            "Cancel",
            initialValue: current,
            maxLength: 500);

        if (result == null) return;

        try
        {
            project.DeployCommand = result.Trim();
            await _projectService.SaveAsync(project);
            UpdateSiteUrlDisplay(project);
            UpdateDeployDashboardDisplay(project);
            UpdateDeployCommandDisplay(project);
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditCodebasePathAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var input = await DisplayPromptAsync(
            "Edit Code Folder Path",
            "Enter the full path to your project's code folder:",
            "Save",
            "Cancel",
            initialValue: project.CodebasePath,
            maxLength: 500);

        if (input == null)
            return;

        var trimmedPath = input.Trim();
        if (string.IsNullOrWhiteSpace(trimmedPath))
        {
            var clear = await DisplayAlert(
                "Clear the code folder path?",
                "Clear the stored code folder path for this project?",
                "Yes",
                "No");

            if (!clear)
                return;
        }

        try
        {
            if (await _projectService.SetCodebasePathAsync(project.Id, trimmedPath))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task OpenTerminalAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (string.IsNullOrWhiteSpace(project.CodebasePath))
        {
            await DisplayAlert(
                "Code folder not set",
                "Code folder not set. Use Setup Guide Step 9 to create the project folder first.",
                "OK");
            return;
        }

        if (project.CodebasePath.Contains('"'))
        {
            await DisplayAlert("Invalid path", "Invalid characters in code folder path.", "OK");
            return;
        }

        if (!Directory.Exists(project.CodebasePath))
        {
            await DisplayAlert(
                "Folder not found",
                $"Folder not found at {project.CodebasePath}. Re-create the folder via Setup Guide Step 9.",
                "OK");
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/k cd /d \"{project.CodebasePath}\"",
                UseShellExecute = true,
                WorkingDirectory = project.CodebasePath
            };
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Could not open terminal", $"Could not open terminal: {ex.Message}", "OK");
        }
    }

    private async Task ShowReadOnlyAlertAsync()
    {
        await DisplayAlert("Read-only", "Read-only on this device. Sync from master to modify Website Builder data.", "OK");
    }

    private void RefreshStateVisibility()
    {
        var hasIdea = _currentIdeaId > 0;
        var hasProject = _currentProjectId > 0;
        _deleteIdeaButton.IsVisible = hasIdea;
        _ideaSection.IsVisible = !hasProject;
        _domainSection.IsVisible = hasIdea && !hasProject;
        _projectSection.IsVisible = hasProject;
    }
}
