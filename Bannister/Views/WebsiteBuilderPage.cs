using Bannister.Models;
using Bannister.Services;
using static Bannister.Services.WebsiteWorkflowProvider;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Bannister.Views;

public partial class WebsiteBuilderPage : Bannister.Views.ModeThemedPage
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


    private readonly AuthService _auth;
    private readonly WebsiteProjectService _projectService;
    private readonly WebsiteIdeaService _ideaService;
    private readonly GameService _gameService;
    private readonly OwnerModeService _ownerMode;
    private readonly Picker _ideaPicker;
    private readonly Picker _projectPicker;
    private readonly Entry _ideaTitleEntry;
    private readonly Editor _ideaEditor;
    private readonly Button _deleteIdeaButton;
    private readonly VerticalStackLayout _ideaSection;
    private readonly VerticalStackLayout _domainSection;
    private readonly Entry _purchasedDomainEntry;
    private readonly VerticalStackLayout _taskCounterSection;
    private readonly Label _runStatus = (new Label()).ThemeColor(Label.TextColorProperty, ThemeKey.PageText2);
    private readonly Picker _batchSizePicker = new();
    private readonly Label _projectTitleHeaderLabel;
    private readonly Label _projectIdeaReferenceLabel;
    private readonly Label _visionStatusLabel;
    private readonly Label _visionPreviewLabel;
    private readonly Button _editVisionRawButton;
    private readonly Button _copyVisionRefinementPromptButton;
    private readonly Button _pasteVisionRefinedButton;
    private readonly Label _taskCountLabel;
    private readonly Button _incrementButton;
    private readonly Button _decrementButton;
    private readonly Button _editCountButton;
    private readonly Button _setTargetButton;
    private readonly Button _viewTaskLogButton;
    private readonly Frame _celebrationFrame;
    private readonly Button _setNewTargetButton;
    private readonly Label _summaryStalenessLabel;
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
    private readonly Button _linkButton, _restoreConstraints;

    private readonly Button _copyCodexCommandButton;
    private readonly Button _openTerminalButton;
    private readonly Button _deleteProjectButton;
    private readonly Button _pasteCommitStatementButton;
    private readonly Button _viewCommitLogButton;
    private readonly Button _exportStuckAnalysisButton;
    private readonly VerticalStackLayout _ownerDevSection;
    private readonly Button _pasteStuckAnalysisButton;
    private readonly Frame _stuckStatusFrame;
    private readonly Label _stuckRatingLabel;
    private readonly Label _stuckSummaryLabel;
    private readonly VerticalStackLayout _stuckPatternsStack;

    private List<WebsiteIdea> _ideasCache = new();
    private List<WebsiteProject> _projectsCache = new();
    private int _currentIdeaId;
    private int _currentProjectId;
    private bool _isRefreshingPickers;
    private bool _isLoadingBatchSize;

    public WebsiteBuilderPage(AuthService auth, WebsiteProjectService projectService, WebsiteIdeaService ideaService, GameService gameService, OwnerModeService ownerMode)
    {
        _auth = auth;
        _projectService = projectService;
        _ideaService = ideaService;
        _gameService = gameService;
        _ownerMode = ownerMode;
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

        var openWorkflow = CreateSecondaryButton("Open in Dev Workflow");
        openWorkflow.Clicked += async (_, _) => await OpenWebsiteRunAsync();
        var workflowLinks = new VerticalStackLayout { Spacing = 6, Children = { _runStatus, openWorkflow } };
        var shortcuts = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        void Shortcut(string label, string action)
        {
            var button = CreateSecondaryButton(label);
            button.Clicked += async (_, _) => await OpenWebsiteRunAsync(action);
            shortcuts.Children.Add(button);
        }
        Shortcut("QA template", "QA template");
        Shortcut("Explore site with QA", "QA exploration");
        Shortcut("Investigate stuck", "Investigate stuck");
        Shortcut("Paste QA report", "Save QA report");
        Shortcut("Pick QA items", "Pick QA items");
        Shortcut("Sample QA items", "Sample QA items");
        Shortcut("Manual task", "Manual task");
        Shortcut("Start focus", "Start focus");
        Shortcut("Focus QA", "Focus QA");
        Shortcut("Save focus progress", "Save focus progress");
        Shortcut("Focused arc", "Focused arc");
        Shortcut("Finish focus", "Finish focus");
        Shortcut("Abandon focus", "Abandon focus");
        var history = CreateSecondaryButton("Batch history");
        history.Clicked += async (_, _) => await ViewBatchHistoryAsync();
        var blocked = CreateSecondaryButton("Blocked items");
        blocked.Clicked += async (_, _) => await ManageBlockedItemsAsync();
        _batchSizePicker.ItemsSource = new[] { "3","5","7","10" };
        _batchSizePicker.ThemeColor(Picker.TextColorProperty, ThemeKey.PageText1);
        _batchSizePicker.SelectedIndexChanged += async (_, _) => await SaveBatchSizeSelectionAsync();
        workflowLinks.Children.Add(shortcuts);
        workflowLinks.Children.Add((new Label { Text = "QA batch credit" }).ThemeColor(Label.TextColorProperty,ThemeKey.PageText2));
        workflowLinks.Children.Add(_batchSizePicker);
        workflowLinks.Children.Add(history);
        workflowLinks.Children.Add(blocked);
        var qa = CreateSecondaryButton("View QA report");
        qa.Clicked += async (_, _) =>
        {
            if (await GetCurrentProjectOrAlertAsync() is {} site)
                await LinkChoiceAsync("QA report", LinkText(string.IsNullOrWhiteSpace(site.LatestQAReport)
                    ? "No QA report saved." : site.LatestQAReport), "Close");
        };
        workflowLinks.Children.Add(qa);
        // Owner Mode: Dev Commit Log section
        _pasteCommitStatementButton = (new Button
        {
            Text = "Paste Commit Statement",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteCommitStatementButton.Clicked += async (_, _) => await OpenWebsiteRunAsync("Record commit statement");

        _viewCommitLogButton = (new Button
        {
            Text = "View Commit Log",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _viewCommitLogButton.Clicked += async (_, _) => await ViewCommitLogAsync();

        _exportStuckAnalysisButton = (new Button
        {
            Text = "Export Stuck Analysis",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _exportStuckAnalysisButton.Clicked += async (_, _) => await OpenWebsiteRunAsync("Stuck timeline");

        _pasteStuckAnalysisButton = (new Button
        {
            Text = "Paste Analysis Result",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteStuckAnalysisButton.Clicked += async (_, _) => await OpenWebsiteRunAsync("Import stuck analysis");

        _stuckRatingLabel = new Label
        {
            Text = "",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            IsVisible = false
        };

        _stuckSummaryLabel = (new Label
        {
            Text = "",
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);

        _stuckPatternsStack = new VerticalStackLayout { Spacing = 4, IsVisible = false };

        _stuckStatusFrame = (new Frame
        {
            Padding = new Thickness(12),
            CornerRadius = 10,
            IsVisible = false,
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children = { _stuckRatingLabel, _stuckSummaryLabel, _stuckPatternsStack }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.SecondarySurface);

        var ownerDevHeader = (new Label
        {
            Text = "Dev Commit Log (Owner Mode)",
            FontSize = 15,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText1);

        var commitButtonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Children = { _pasteCommitStatementButton, _viewCommitLogButton }
        };

        _ownerDevSection = new VerticalStackLayout
        {
            Spacing = 8,
            IsVisible = false,
            Children =
            {
                (new BoxView { HeightRequest = 1, Margin = new Thickness(0, 8, 0, 0) }).ThemeColor(BoxView.ColorProperty, ThemeKey.HighlightVioletText),
                ownerDevHeader,
                commitButtonRow,
                _exportStuckAnalysisButton,
                _pasteStuckAnalysisButton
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
        _copyVisionRefinementPromptButton.Clicked += async (_, _) => await OpenWebsiteRunAsync("Vision refinement");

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

        _taskCountLabel = (new Label
        {
            FontSize = 48,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1);
        _incrementButton = CreatePrimaryButton("+1 Task", ThemeKey.SuccessButtonBackground);
        _incrementButton.FontSize = 20;
        _incrementButton.HeightRequest = 58;
        _incrementButton.Clicked += async (_, _) => await OnIncrementClickedAsync();

        _decrementButton = CreateSecondaryButton("-1 Task");
        _decrementButton.Clicked += async (_, _) => await OnDecrementClickedAsync();

        _editCountButton = CreateSecondaryButton("Edit Count");
        _editCountButton.Clicked += async (_, _) => await OnEditCountClickedAsync();

        _setTargetButton = CreateSecondaryButton("Set Target");
        _setTargetButton.Clicked += async (_, _) => await OnSetTargetClickedAsync();

        _viewTaskLogButton = (new Button
        {
            Text = "View Task Log",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _viewTaskLogButton.Clicked += async (_, _) => await ViewTaskLogAsync();

        var nextTaskSection = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label
                {
                    Text = "Task Log",
                    FontSize = 14,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                (new Label
                {
                    Text = "View or edit the list of completed tasks.",
                    FontSize = 12,
                    FontAttributes = FontAttributes.Italic
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3),
                _viewTaskLogButton
            }
        };

        _setNewTargetButton = CreatePrimaryButton("Set New Target", ThemeKey.SuccessButtonBackground);
        _setNewTargetButton.Clicked += async (_, _) => await OnSetNewTargetClickedAsync();

        _celebrationFrame = (new Frame
        {
            Padding = 14,
            CornerRadius = 8,
            HasShadow = false,
            IsVisible = false,
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    (new Label
                    {
                        Text = "🎉 Target reached!",
                        FontSize = 18,
                        FontAttributes = FontAttributes.Bold
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessText, ThemeKey.PageText1),
                    _setNewTargetButton
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.SuccessBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.SuccessText);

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

        _linkButton = CreateSecondaryButton("Link Dev Workflow project");
        _linkButton.Clicked += async (_, _) => { if (await GetCurrentProjectOrAlertAsync() is { } site) await OfferLinkAsync(site); };
        _restoreConstraints = (new Button
        {
            Text = "Restore Default Constraints",
            CornerRadius = 8,
            HeightRequest = 32,
            FontSize = 12,
            Padding = new Thickness(10, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        _restoreConstraints.Clicked += async (_, _) =>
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

        _summaryStalenessLabel = (new Label
        {
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);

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
        _copySummaryPromptButton.Clicked += async (_, _) => await OpenWebsiteRunAsync("Update summary");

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
                _summaryStalenessLabel,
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
                _restoreConstraints, _linkButton
            }
        };

        _deleteProjectButton = CreateDangerButton("Delete Project");
        _deleteProjectButton.Clicked += async (_, _) => await DeleteProjectAsync();

        var counterEditGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 10
        };
        counterEditGrid.Add(_decrementButton, 0, 0);
        counterEditGrid.Add(_editCountButton, 1, 0);

        _taskCounterSection = new VerticalStackLayout
        {
            Spacing = 14,
            IsVisible = false,
            Children =
            {
                _stuckStatusFrame,
                workflowLinks,
                _ownerDevSection,
                _projectTitleHeaderLabel,
                _projectIdeaReferenceLabel,
                visionSection,
                _taskCountLabel,
                _incrementButton,
                counterEditGrid,
                _setTargetButton,
                nextTaskSection,
                _celebrationFrame,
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
                    _taskCounterSection,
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

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadBatchSizeSelectionAsync();
        await RefreshPickersAsync();
        await TryLoadLastSelectedProjectAsync();
        RefreshStateVisibility();
        await ShowGamificationPromptIfNeededAsync();
        if (!_projectService.IsReadOnly)
            foreach (var site in _projectsCache.Where(p => p.LinkedProject == null).ToArray())
                if (!await OfferLinkAsync(site)) break;
        if (!_projectService.IsReadOnly)
            foreach (var site in _projectsCache.Where(p => p.LinkedProject != null &&
                (p.WorkflowState != 0 && p.MigratedWorkflowRunId == null || p.PendingWorkflowMigrationReport != null)).ToArray())
            {
                try
                {
                    var workflow = await _projectService.GetOrCreateWebsiteTaskAsync(site);
                    await _projectService.PrepareWebsiteRunAsync(site, workflow, false);
                    var saved = await _projectService.GetByIdAsync(site.Id);
                    if (saved?.PendingWorkflowMigrationReport is {} report)
                    {
                        await LinkChoiceAsync("Website workflow migrated", LinkText(report), "Close");
                        await _projectService.AcknowledgeWorkflowReportAsync(saved);
                    }
                    if (_currentProjectId == site.Id) await RefreshRunStatusAsync(site);
                }
                catch (Exception ex) { await LinkChoiceAsync(site.Title, LinkText(ex.Message), "Close"); }
            }
        try
        {
            _ownerDevSection.IsVisible = await _ownerMode.IsUnlockedAsync();
        }
        catch
        {
            _ownerDevSection.IsVisible = false;
        }
        if (_currentProjectId > 0)
        {
            bool ownerUnlocked = _ownerDevSection.IsVisible;
            try
            {
                var proj = await _projectService.GetByIdAsync(_currentProjectId);
                if (proj != null && ownerUnlocked)
                    RefreshStuckDisplay(proj.StuckAnalysisJson);
                else
                    _stuckStatusFrame.IsVisible = false;
            }
            catch
            {
                _stuckStatusFrame.IsVisible = false;
            }
        }
        else
        {
            _stuckStatusFrame.IsVisible = false;
        }
    }

    private async Task OpenWebsiteRunAsync(string? action = null)
    {
        try
        {
            if (_projectService.IsReadOnly) { await ShowReadOnlyAlertAsync(); return; }
            var site = await GetCurrentProjectOrAlertAsync();
            if (site == null) return;
            if (site.LinkedProject == null)
            {
                if (!await OfferLinkAsync(site)) return;
                site = await _projectService.GetByIdAsync(site.Id);
                if (site?.LinkedProject == null) return;
            }
            var workflow = await _projectService.GetOrCreateWebsiteTaskAsync(site);
            bool autoRunPrompt = action != null;
            bool parkActive = false;
            var active = await _projectService.Dev.ActiveRunAsync(site.Username, workflow.Id, site.LinkedProject.Id);
            if (active != null && action != null)
            {
                var activeSteps = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowStep>>(active.StepsJson) ?? new();
                var current = activeSteps.FirstOrDefault(step => step.Id == active.CurrentStepId);
                string actionKey = "Website Builder/" + action;
                bool alreadyAtShortcut = current?.StepType == actionKey || current?.Parser == actionKey;
                if (!alreadyAtShortcut)
                {
                    string currentName = current?.Text ?? "the current step";
                    int choice = await LinkChoiceAsync("A workflow is already in progress",
                        LinkText($"The current run is waiting at {currentName}."),
                        $"Continue current run at {currentName}", $"Start {action} now");
                    if (choice == 0)
                    {
                        action = null;
                        autoRunPrompt = false;
                    }
                    else parkActive = true;
                }
            }
            await _projectService.PrepareWebsiteRunAsync(site, workflow, true, action, parkActive);
            var view = new DevWorkflowView(() => _auth.CurrentUsername, _projectService.Dev,
                hostKey: "Website Builder", hostRecordId: site.Id.ToString());
            await view.ActivateAsync(workflow.Id, site.LinkedProject.Id);
            await Navigation.PushAsync(new ModeThemedPage { Title = site.Title + " - Dev Workflow", Content = view });
            if (autoRunPrompt && action != null)
                await view.RunPromptShortcutAsync(action);
        }
        catch (Exception ex) { await LinkChoiceAsync("Website task", LinkText(ex.Message), "Close"); }
    }

    private async Task RefreshRunStatusAsync(WebsiteProject site)
    {
        try
        {
            var status = "Ready to start";
            if (site.LinkedProject != null)
            {
                var key = $"website/{site.Id}/project/{site.LinkedProject.Id}";
                var workflow = (await _projectService.Dev.GetWorkflowsAsync(site.Username))
                    .FirstOrDefault(w => w.HostTemplateKey == key || w.HostTemplateKey == key + "/runner");
                if (workflow != null && await _projectService.Dev.ActiveRunAsync(site.Username,workflow.Id,site.LinkedProject.Id) is {} run)
                    status = System.Text.Json.JsonSerializer.Deserialize<List<DevWorkflowStep>>(run.StepsJson)?
                        .FirstOrDefault(s => s.Id == run.CurrentStepId)?.Text ?? "Workflow complete";
            }
            else status = "Link a Dev Workflow project to start";
            if (_currentProjectId == site.Id) _runStatus.Text = status;
        }
        catch (Exception ex) { if (_currentProjectId == site.Id) _runStatus.Text = ex.Message; }
    }

    private async Task ShowGamificationPromptIfNeededAsync()
    {
        var key = GetGamificationPromptShownKey();
        string? shown = null;
        try { shown = await SecureStorage.GetAsync(key); } catch { }

        if (!string.IsNullOrWhiteSpace(shown))
            return;

        var confirm = await DisplayAlert(
            "Make this a habit?",
            "Want to add a daily Game Activity for one website task per day with streak tracking?",
            "Yes",
            "No");

        try { await SecureStorage.SetAsync(key, DateTime.UtcNow.ToString("O")); } catch { }

        if (!confirm)
            return;

        var game = await EnsureWebsiteBuildingGameAsync();
        if (game == null)
            return;

        var gameId = Uri.EscapeDataString(game.GameId);
        var name = Uri.EscapeDataString("Daily Website Task till 1000");
        await Shell.Current.GoToAsync($"addactivity?gameId={gameId}&prefillName={name}&prefillStreakTracked=true&prefillStreakTargetDays=1000");
    }

    private async Task<Game?> EnsureWebsiteBuildingGameAsync()
    {
        var games = await _gameService.GetGamesAsync(_auth.CurrentUsername);
        var existing = games.FirstOrDefault(g => g.DisplayName.Equals("Website Building", StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return existing;

        return await _gameService.CreateGameAsync(_auth.CurrentUsername, "Website Building");
    }

    private string GetGamificationPromptShownKey() => $"website_builder_gamify_prompt_shown_{_auth.CurrentUsername}";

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

    private string GetBatchSizeStorageKey()
    {
        return $"website_builder_batch_size_{_auth.CurrentUsername}";
    }

    private int GetSelectedBatchSize()
    {
        var selected = _batchSizePicker.SelectedItem?.ToString();
        return int.TryParse(selected, out var size) && (size == 3 || size == 5 || size == 7 || size == 10)
            ? size
            : 5;
    }

    private async Task LoadBatchSizeSelectionAsync()
    {
        _isLoadingBatchSize = true;
        try
        {
            var saved = await SecureStorage.GetAsync(GetBatchSizeStorageKey());
            var items = new List<string> { "3", "5", "7", "10" };
            var index = items.IndexOf(saved ?? "5");
            _batchSizePicker.SelectedIndex = index >= 0 ? index : 1;
        }
        catch
        {
            _batchSizePicker.SelectedIndex = 1;
        }
        finally
        {
            _isLoadingBatchSize = false;

        }
    }

    private async Task SaveBatchSizeSelectionAsync()
    {
        if (_isLoadingBatchSize)
            return;

        try
        {
            await SecureStorage.SetAsync(GetBatchSizeStorageKey(), GetSelectedBatchSize().ToString());
        }
        catch
        {
        }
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

        LoadProject(project);
        var index = _projectsCache.FindIndex(p => p.Id == project.Id);
        if (project.LinkedProject != null && !_projectService.IsReadOnly)
            await TryEnsureWebsiteWorkflowAsync(project);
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
        LoadProject(project);
        if (project.LinkedProject != null && !_projectService.IsReadOnly)
            await TryEnsureWebsiteWorkflowAsync(project);
    }

    private async Task<bool> TryEnsureWebsiteWorkflowAsync(WebsiteProject project)
    {
        try
        {
            await _projectService.GetOrCreateWebsiteTaskAsync(project);
            return true;
        }
        catch (Exception ex)
        {
            await LinkChoiceAsync("Dev Workflow unavailable", LinkText(
                "The website project is still available. Its Dev Workflow could not be prepared:\n\n" + ex.Message), "Close");
            return false;
        }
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

    private void LoadProject(WebsiteProject project)
    {

        _currentProjectId = project.Id;
        _currentIdeaId = 0;
        UpdateTaskCounterDisplay(project);
        _ideaTitleEntry.Text = "";
        _ideaEditor.Text = "";
        _purchasedDomainEntry.Text = "";
        _ideaPicker.SelectedIndex = -1;
        _ = SaveLastSelectedProjectIdAsync(project.Id);
        RefreshStateVisibility();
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
        {
            LoadProject(savedProject);
            await OfferLinkAsync(savedProject, newlyPurchased: true);
        }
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
        _taskCountLabel.Text = "";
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
        _taskCountLabel.Text = "";
        _projectPicker.SelectedIndex = -1;
        RefreshStateVisibility();
        await Task.CompletedTask;
    }

    private void UpdateTaskCounterDisplay(WebsiteProject project)
    {
        _projectTitleHeaderLabel.Text = project.Title;
        _projectIdeaReferenceLabel.Text = project.IdeaText;
        _taskCountLabel.Text = $"{project.TaskCount} / {project.TaskTarget}";
        _decrementButton.IsEnabled = project.TaskCount > 0;
        _celebrationFrame.IsVisible = project.TaskCount >= project.TaskTarget;
        _ = RefreshRunStatusAsync(project);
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
        var hasSummary = !string.IsNullOrWhiteSpace(project.ProjectSummary);
        if (!hasSummary)
        {
            _summaryStalenessLabel.Text = "Summary not yet generated";
            _summaryPreviewLabel.IsVisible = false;
            _summaryPreviewLabel.Text = "";
            return;
        }

        _summaryStalenessLabel.Text = project.TasksSinceSummaryUpdate > 0
            ? $"{project.TasksSinceSummaryUpdate} tasks since last summary update"
            : "Summary up to date";
        _summaryPreviewLabel.Text = project.ProjectSummary;
        _summaryPreviewLabel.IsVisible = true;
    }

    private void UpdateCodebasePathDisplay(WebsiteProject project)
    {
        var hasPath = !string.IsNullOrWhiteSpace(project.EffectiveFolder);
        _codebasePathLabel.Text = hasPath
            ? $"Code folder: {project.EffectiveFolder}"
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
        _linkButton.Text = $"Dev Workflow project: {project.LinkedProject?.Name ?? "unlinked"} — Change";
        _editPromptConstraintsButton.Text = project.LinkedProject == null ? "Edit Prompt Constraints" : "Edit constraints in Dev Workflow";
        _restoreConstraints.IsVisible = project.LinkedProject == null;
        var lines = project.EffectiveConstraints;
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

        UpdateTaskCounterDisplay(project);
        await RefreshPickersAsync(selectProjectId: project.Id);
        RefreshStateVisibility();
        if (_ownerDevSection.IsVisible)
            RefreshStuckDisplay(project.StuckAnalysisJson);
        else
            _stuckStatusFrame.IsVisible = false;
    }

    private async Task OnIncrementClickedAsync()
    {
        if (_currentProjectId <= 0)
            return;

        var input = await DisplayPromptAsync(
            "What did you complete?",
            "Brief title for this task (or leave empty to increment without logging):",
            "Done",
            "Skip Title",
            maxLength: 200);

        try
        {
            if (await _projectService.LogAndIncrementTaskAsync(_currentProjectId, input?.Trim() ?? ""))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task OnDecrementClickedAsync()
    {
        if (_currentProjectId <= 0)
            return;

        try
        {
            if (await _projectService.DecrementTaskCountAsync(_currentProjectId))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task OnEditCountClickedAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var input = await DisplayPromptAsync(
            "Edit Count",
            "Enter the current completed task count:",
            "Save",
            "Cancel",
            initialValue: project.TaskCount.ToString(),
            keyboard: Keyboard.Numeric);

        if (input == null)
            return;

        if (!int.TryParse(input.Trim(), out var newCount) || newCount < 0)
        {
            await DisplayAlert("Invalid count", "Task count must be 0 or a positive number.", "OK");
            return;
        }

        try
        {
            if (await _projectService.SetTaskCountAsync(project.Id, newCount))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task OnSetTargetClickedAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        await PromptAndSetTargetAsync(project, project.TaskTarget.ToString());
    }

    private async Task OnSetNewTargetClickedAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        await PromptAndSetTargetAsync(project, Math.Max(1, project.TaskTarget * 2).ToString());
    }

    private async Task PromptAndSetTargetAsync(WebsiteProject project, string initialValue)
    {
        var input = await DisplayPromptAsync(
            "Set Target",
            "Enter the task target:",
            "Save",
            "Cancel",
            initialValue: initialValue,
            keyboard: Keyboard.Numeric);

        if (input == null)
            return;

        if (!int.TryParse(input.Trim(), out var newTarget) || newTarget <= 0)
        {
            await DisplayAlert("Invalid target", "Task target must be a positive number.", "OK");
            return;
        }

        try
        {
            if (await _projectService.SetTaskTargetAsync(project.Id, newTarget))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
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


    private async Task ViewBatchHistoryAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (string.IsNullOrWhiteSpace(project.BatchVerificationHistoryJson))
        {
            await DisplayAlert("No History", "No batch verification history for this project yet.", "OK");
            return;
        }

        List<string> history;
        try
        {
            history = System.Text.Json.JsonSerializer.Deserialize<List<string>>(project.BatchVerificationHistoryJson) ?? new();
        }
        catch
        {
            await DisplayAlert("Error", "Could not parse batch history.", "OK");
            return;
        }

        if (history.Count == 0)
        {
            await DisplayAlert("No History", "No batch verification history for this project yet.", "OK");
            return;
        }

        var tcs = new TaskCompletionSource<bool>();
        var parent = Content as Grid;
        if (parent == null) return;

        var fromDate = (new DatePicker
        {
            Date = DateTime.Today.AddDays(-30),
            MinimumDate = DateTime.Today.AddYears(-2),
            MaximumDate = DateTime.Today,
            FontSize = 13
        }).ThemeColor(DatePicker.BackgroundColorProperty, ThemeKey.InputBackground);

        var toDate = (new DatePicker
        {
            Date = DateTime.Today,
            MinimumDate = DateTime.Today.AddYears(-2),
            MaximumDate = DateTime.Today,
            FontSize = 13
        }).ThemeColor(DatePicker.BackgroundColorProperty, ThemeKey.InputBackground);

        var dateFilterRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                (new Label { Text = "From:", FontSize = 12, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                fromDate,
                (new Label { Text = "To:", FontSize = 12, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                toDate
            }
        };

        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);

        var listStack = new VerticalStackLayout { Spacing = 12 };

        void RebuildFilteredList()
        {
            listStack.Children.Clear();
            var fromFilter = fromDate.Date;
            var toFilter = toDate.Date.AddDays(1); // inclusive end

            int visibleCount = 0;
            for (int batchIdx = 0; batchIdx < history.Count; batchIdx++)
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(history[batchIdx]);
                    var root = doc.RootElement;

                    var dateStr = root.TryGetProperty("Date", out var dateProp) ? dateProp.GetString() ?? "" : "";
                    if (DateTime.TryParse(dateStr, out var batchDate))
                    {
                        if (batchDate < fromFilter || batchDate >= toFilter)
                            continue;
                    }

                    visibleCount++;
                var taskTitle = root.TryGetProperty("TaskTitle", out var titleProp) ? titleProp.GetString() ?? "" : "";
                var doneCount = root.TryGetProperty("DoneCount", out var doneProp) ? doneProp.GetInt32() : 0;
                var totalCount = root.TryGetProperty("TotalCount", out var totalProp) ? totalProp.GetInt32() : 0;

                var batchFrame = (new Frame
                {
                    Padding = 12,
                    CornerRadius = 8,
                    HasShadow = false
                }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.SecondarySurface);

                var batchStack = new VerticalStackLayout { Spacing = 6 };
                batchStack.Children.Add((new Label
                {
                    Text = $"Batch: {dateStr}",
                    FontSize = 15,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));

                if (!string.IsNullOrWhiteSpace(taskTitle))
                {
                    batchStack.Children.Add((new Label
                    {
                        Text = taskTitle,
                        FontSize = 13,
                        LineBreakMode = LineBreakMode.WordWrap
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));
                }

                batchStack.Children.Add((new Label
                {
                    Text = $"{doneCount}/{totalCount} items addressed",
                    FontSize = 13,
                    FontAttributes = FontAttributes.Bold
                }).ThemeColor(Label.TextColorProperty, doneCount == totalCount ? ThemeKey.SuccessText : ThemeKey.ErrorText, ThemeKey.PageText1));

                if (root.TryGetProperty("Items", out var itemsArray))
                {
                    foreach (var item in itemsArray.EnumerateArray())
                    {
                        var cat = item.TryGetProperty("Category", out var catP) ? catP.GetString() ?? "" : "";
                        var title = item.TryGetProperty("Title", out var titP) ? titP.GetString() ?? "" : "";
                        var done = item.TryGetProperty("Done", out var doneP) && doneP.GetBoolean();
                        var notes = item.TryGetProperty("Notes", out var notP) ? notP.GetString() ?? "" : "";

                        string icon = done ? "✅" : "❌";
                        string notesSuffix = !string.IsNullOrWhiteSpace(notes) ? $" — {notes}" : "";

                        batchStack.Children.Add((new Label
                        {
                            Text = $"  {icon} [{cat}] {title}{notesSuffix}",
                            FontSize = 12,
                            LineBreakMode = LineBreakMode.WordWrap
                        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText3));
                    }
                }

                batchFrame.Content = batchStack;
                listStack.Children.Add(batchFrame);
                }
                catch
                {
                    listStack.Children.Add(new Label { Text = $"Batch (parse error)", FontSize = 12 });
                }
            }

            if (visibleCount == 0)
            {
                listStack.Children.Add((new Label
                {
                    Text = "No batches in selected date range.",
                    FontSize = 13,
                    FontAttributes = FontAttributes.Italic,
                    HorizontalOptions = LayoutOptions.Center,
                    Margin = new Thickness(0, 20)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
            }
        }

        RebuildFilteredList();

        fromDate.DateSelected += (_, _) => RebuildFilteredList();
        toDate.DateSelected += (_, _) => RebuildFilteredList();

        var closeBtn = (new Button
        {
            Text = "Close",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        closeBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(true);
        };

        var exportBtn = (new Button
        {
            Text = " Export",
            CornerRadius = 8,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        exportBtn.Clicked += async (_, _) =>
        {
            var sb = new System.Text.StringBuilder();
            var fromFilter = fromDate.Date;
            var toFilter = toDate.Date.AddDays(1);

            sb.AppendLine($"Batch Verification History Export");
            sb.AppendLine($"Project: {project.Title}");
            sb.AppendLine($"Date Range: {fromFilter:yyyy-MM-dd} to {toDate.Date:yyyy-MM-dd}");
            sb.AppendLine(new string('=', 60));
            sb.AppendLine();

            int batchNum = 0;
            for (int i = 0; i < history.Count; i++)
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(history[i]);
                    var root = doc.RootElement;

                    var dateStr = root.TryGetProperty("Date", out var dateProp) ? dateProp.GetString() ?? "" : "";
                    if (DateTime.TryParse(dateStr, out var batchDate))
                    {
                        if (batchDate < fromFilter || batchDate >= toFilter)
                            continue;
                    }

                    batchNum++;
                    var taskTitle = root.TryGetProperty("TaskTitle", out var titleProp) ? titleProp.GetString() ?? "" : "";
                    var doneCount = root.TryGetProperty("DoneCount", out var doneProp) ? doneProp.GetInt32() : 0;
                    var totalCount = root.TryGetProperty("TotalCount", out var totalProp) ? totalProp.GetInt32() : 0;

                    sb.AppendLine($"BATCH {batchNum} — {dateStr}");
                    if (!string.IsNullOrWhiteSpace(taskTitle))
                        sb.AppendLine($"Task: {taskTitle}");
                    sb.AppendLine($"Result: {doneCount}/{totalCount} items addressed");
                    sb.AppendLine();

                    if (root.TryGetProperty("Items", out var itemsArray))
                    {
                        foreach (var item in itemsArray.EnumerateArray())
                        {
                            var cat = item.TryGetProperty("Category", out var catP) ? catP.GetString() ?? "" : "";
                            var title = item.TryGetProperty("Title", out var titP) ? titP.GetString() ?? "" : "";
                            var done = item.TryGetProperty("Done", out var doneP) && doneP.GetBoolean();
                            var notes = item.TryGetProperty("Notes", out var notP) ? notP.GetString() ?? "" : "";

                            string status = done ? "DONE" : "NOT DONE";
                            sb.AppendLine($"  [{status}] [{cat}] {title}");
                            if (!string.IsNullOrWhiteSpace(notes))
                                sb.AppendLine($"           Notes: {notes}");
                        }
                    }

                    sb.AppendLine();
                    sb.AppendLine(new string('-', 40));
                    sb.AppendLine();
                }
                catch { }
            }

            if (batchNum == 0)
            {
                sb.AppendLine("No batches in selected date range.");
            }
            else
            {
                sb.AppendLine($"SUMMARY: {batchNum} batch(es) exported.");
            }

            try
            {
                await Clipboard.SetTextAsync(sb.ToString());
                await DisplayAlert("Exported", $"Batch history ({batchNum} batches) copied to clipboard.", "OK");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Export Failed", ex.Message, "OK");
            }
        };

        var buttonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.End,
            Children = { exportBtn, closeBtn }
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 600,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    new Label { Text = " Batch Verification History", FontSize = 20, FontAttributes = FontAttributes.Bold },
                    dateFilterRow,
                    new ScrollView { HeightRequest = 450, Content = listStack },
                    buttonRow
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        await tcs.Task;
    }

    private async Task ManageBlockedItemsAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        HashSet<string> blocked;
        try { blocked = await _projectService.GetBlockedQAItemsAsync(project.Id); }
        catch { blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }

        if (blocked.Count == 0)
        {
            await DisplayAlert("No Blocked Items", "No QA items are currently blocked from batch picks.", "OK");
            return;
        }

        var tcs = new TaskCompletionSource<bool>();
        var parent = Content as Grid;
        if (parent == null) return;

        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);
        var listStack = new VerticalStackLayout { Spacing = 8 };

        void RebuildList()
        {
            listStack.Children.Clear();
            foreach (var item in blocked.OrderBy(b => b))
            {
                var row = (new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = GridLength.Auto }
                    },
                    Padding = new Thickness(8, 6)
                }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.SecondarySurface);

                row.Add((new Label
                {
                    Text = item,
                    FontSize = 13,
                    VerticalOptions = LayoutOptions.Center,
                    LineBreakMode = LineBreakMode.WordWrap
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1), 0, 0);

                var unblockBtn = (new Button
                {
                    Text = "Unblock",
                    CornerRadius = 8,
                    HeightRequest = 32,
                    FontSize = 12,
                    Padding = new Thickness(10, 0)
                }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessBackground).ThemeColor(Button.TextColorProperty, ThemeKey.SuccessText);
                var capturedItem = item;
                unblockBtn.Clicked += async (_, _) =>
                {
                    blocked.Remove(capturedItem);
                    try { await _projectService.SetBlockedQAItemsAsync(project.Id, blocked); } catch { }
                    RebuildList();
                };
                row.Add(unblockBtn, 1, 0);

                listStack.Children.Add(row);
            }

            if (blocked.Count == 0)
            {
                listStack.Children.Add((new Label
                {
                    Text = "All items unblocked.",
                    FontSize = 13,
                    FontAttributes = FontAttributes.Italic,
                    HorizontalOptions = LayoutOptions.Center,
                    Margin = new Thickness(0, 20)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText2));
            }
        }

        RebuildList();

        var closeBtn = (new Button
        {
            Text = "Close",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        closeBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(true);
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 560,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    new Label { Text = " Blocked QA Items", FontSize = 20, FontAttributes = FontAttributes.Bold },
                    (new Label { Text = "These items are excluded from batch picks. Unblock to include them again.", FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                    new ScrollView { HeightRequest = 400, Content = listStack },
                    closeBtn
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        await tcs.Task;
    }


    private async Task ViewTaskLogAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Task Log",
            "Edit your completed task log. Most recent at top.",
            project.CompletedTaskTitles,
            "No tasks logged yet.");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetCompletedTaskTitlesAsync(project.Id, result))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }


    private async Task ViewCommitLogAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Commit Log",
            "Dev commit statements for this project. Most recent at top.",
            project.CommitStatements,
            "No commit statements logged yet.");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetCommitStatementsAsync(project.Id, result))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }


    private void RefreshStuckDisplay(string? stuckJson)
    {
        if (string.IsNullOrWhiteSpace(stuckJson))
        {
            _stuckStatusFrame.IsVisible = false;
            return;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(stuckJson);
            var root = doc.RootElement;

            var rating = root.TryGetProperty("Rating", out var rp)
                ? rp.GetString()?.ToUpperInvariant() ?? "?"
                : "?";

            var summary = root.TryGetProperty("Summary", out var sp)
                ? sp.GetString() ?? ""
                : "";

            var updatedAt = root.TryGetProperty("UpdatedAt", out var up)
                ? up.GetString() ?? ""
                : "";

            string dateDisplay = "";
            if (DateTime.TryParse(updatedAt, out var dt))
                dateDisplay = $" (updated {dt.ToLocalTime():MMM dd})";

            // Color coding
            ThemeKey ratingBg, ratingFg;
            string icon;
            switch (rating)
            {
                case "LOW":
                    ratingBg = ThemeKey.SuccessBackground;
                    ratingFg = ThemeKey.SuccessText;
                    icon = "\U0001F7E2";
                    break;
                case "MEDIUM":
                    ratingBg = ThemeKey.HighlightYellow;
                    ratingFg = ThemeKey.HighlightYellowText;
                    icon = "\U0001F7E1";
                    break;
                case "HIGH":
                    ratingBg = ThemeKey.ErrorBackground;
                    ratingFg = ThemeKey.ErrorText;
                    icon = "\U0001F534";
                    break;
                default:
                    ratingBg = ThemeKey.SecondarySurface;
                    ratingFg = ThemeKey.CardText1;
                    icon = "⚪";
                    break;
            }

            _stuckStatusFrame.ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ratingBg);
            _stuckStatusFrame.ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ratingFg);

            _stuckRatingLabel.Text = $"{icon} Stuck Risk: {rating}{dateDisplay}";
            _stuckRatingLabel.ThemeColor(Label.TextColorProperty, ratingFg);
            _stuckRatingLabel.IsVisible = true;

            _stuckSummaryLabel.Text = summary;
            _stuckSummaryLabel.IsVisible = !string.IsNullOrWhiteSpace(summary);

            _stuckPatternsStack.Children.Clear();

            if (root.TryGetProperty("Patterns", out var patterns) &&
                patterns.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var pattern in patterns.EnumerateArray())
                {
                    var name = pattern.TryGetProperty("Name", out var np) ? np.GetString() ?? "" : "";
                    var status = pattern.TryGetProperty("Status", out var stp) ? stp.GetString()?.ToUpperInvariant() ?? "" : "";
                    var detail = pattern.TryGetProperty("Detail", out var dp) ? dp.GetString() ?? "" : "";

                    string statusIcon = status switch
                    {
                        "RESOLVED" => "✅",
                        "ACTIVE" => "\U0001F534",
                        "EMERGING" => "\U0001F7E1",
                        _ => "⚪"
                    };

                    ThemeKey statusColor = status switch
                    {
                        "RESOLVED" => ThemeKey.SuccessText,
                        "ACTIVE" => ThemeKey.ErrorText,
                        "EMERGING" => ThemeKey.HighlightYellowText,
                        _ => ThemeKey.CardText2
                    };

                    var patternLabel = (new Label
                    {
                        Text = $"  {statusIcon} {name}: {detail}",
                        FontSize = 11,
                        LineBreakMode = LineBreakMode.WordWrap
                    }).ThemeColor(Label.TextColorProperty, statusColor);

                    _stuckPatternsStack.Children.Add(patternLabel);
                }

                _stuckPatternsStack.IsVisible = _stuckPatternsStack.Children.Count > 0;
            }

            _stuckStatusFrame.IsVisible = true;
        }
        catch
        {
            _stuckStatusFrame.IsVisible = false;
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

        if (string.IsNullOrWhiteSpace(project.EffectiveFolder))
        {
            await DisplayAlert(
                "Code folder not set",
                "Code folder not set. Use Setup Guide Step 9 to create the project folder first.",
                "OK");
            return;
        }

        if (project.EffectiveFolder.Contains('"'))
        {
            await DisplayAlert("Invalid path", "Invalid characters in code folder path.", "OK");
            return;
        }

        var command = $"cd /d \"{project.EffectiveFolder}\" && codex";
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

        if (project.LinkedProject is { } linked)
        {
            await DevWorkflowView.EditProjectConstraintsAsync(this, _projectService.Dev, linked);
            await RefreshCurrentProjectAsync();
            return;
        }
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
            initialValue: project.EffectiveFolder,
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

        if (string.IsNullOrWhiteSpace(project.EffectiveFolder))
        {
            await DisplayAlert(
                "Code folder not set",
                "Code folder not set. Use Setup Guide Step 9 to create the project folder first.",
                "OK");
            return;
        }

        if (project.EffectiveFolder.Contains('"'))
        {
            await DisplayAlert("Invalid path", "Invalid characters in code folder path.", "OK");
            return;
        }

        if (!Directory.Exists(project.EffectiveFolder))
        {
            await DisplayAlert(
                "Folder not found",
                $"Folder not found at {project.EffectiveFolder}. Re-create the folder via Setup Guide Step 9.",
                "OK");
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/k cd /d \"{project.EffectiveFolder}\"",
                UseShellExecute = true,
                WorkingDirectory = project.EffectiveFolder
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
        _taskCounterSection.IsVisible = hasProject;
    }
}
