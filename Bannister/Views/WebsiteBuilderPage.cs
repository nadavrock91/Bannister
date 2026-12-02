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

    private enum WebsiteWorkflowState
    {
        Idle = 0,
        WaitingForLLM = 1,
        ReadyToExecute = 2,
        ReadyToCommit = 3,
        VerifyDeployment = 4
    }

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
    private readonly Frame _workflowStatusBanner;
    private readonly Label _workflowStatusIcon;
    private readonly Label _workflowStatusTitle;
    private readonly Label _workflowStatusSubtitle;
    // _workflowStartRow removed — buttons now live in _batchSectionFrame
    private readonly Button _pasteQaReportWorkflowButton;
    private readonly Button _copyQaTemplateBtn;
    private readonly Button _pickFromQaBtn;
    private readonly Button _investigateBtn;
    private readonly Button _workflowCopyNextTaskPromptButton;
    private Picker _batchSizePicker;
    // _batchSizeRow removed — picker now lives in _batchSectionFrame
    private readonly Button _copyBatchPromptButton;
    private readonly Button _pasteTaskPlanButton;
    private readonly Button _cleanTaskPlanButton;
    private Button _pasteCleanedPlanButton = null!;
    private readonly Button _cancelWorkflowButton;
    private readonly Button _skipStepButton;
    private readonly Button _manualTaskButton;
    private readonly Button _copyCodexPromptButton;
    private readonly Button _pasteCodexResultButton;
    private readonly Button _editTaskTitleButton;
    private readonly Button _editCodexPromptButton;
    private readonly Button _editCommitMessageButton;
    private readonly Button _commitAndPushButton;
    private readonly Button _verifyDeploymentButton;
    private readonly Button _deploymentFailedButton;
    private readonly Button _checkDeploymentButton;
    private readonly Button _editDeploymentUrlButton;
    private readonly Button _deploymentErrorButton;
    private readonly Button _verifyCodexOutputButton;
    private readonly Button _viewBatchHistoryButton;
    private readonly Button _manageBlockedItemsButton;
    private readonly Button _addMissingButton;
    private readonly Button _missingFocusQAButton;
    private Button _missingFocusQAPasteButton = null!;
    private readonly Button _missingFocusNextTaskButton;
    private readonly Button _markMissingDoneButton;
    private readonly Button _abandonMissingButton;
    private Label _missingFocusInfoLabel;
    // Two-section layout for Idle
    private Frame _batchSectionFrame;
    private VerticalStackLayout _batchSectionStack;
    private Frame _missingSectionFrame;
    private VerticalStackLayout _missingSectionStack;
    private readonly Button _workflowExportStuckBtn;
    private readonly Button _workflowPasteStuckBtn;
    private readonly HorizontalStackLayout _stuckAnalysisStepRow;
    private HorizontalStackLayout _utilityButtonRow;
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
    private readonly Editor _deployLogEditor;
    private readonly Frame _deployLogFrame;
    private readonly Button _cancelDeployButton;
    private bool _deployRetryMode;
    private CancellationTokenSource? _deployCts;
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
    private List<(string Category, string Body)> _parsedItems = new();
    private List<(string Category, string Body)> _pickedItems = new();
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

        _workflowStatusIcon = new Label
        {
            FontSize = 24,
            VerticalOptions = LayoutOptions.Start,
            WidthRequest = 34
        };

        _workflowStatusTitle = (new Label
        {
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2);

        _workflowStatusSubtitle = (new Label
        {
            FontSize = 12,
            FontAttributes = FontAttributes.Italic,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3);

        _workflowCopyNextTaskPromptButton = (new Button
        {
            Text = "Copy Next Task Prompt",
            CornerRadius = 8,
            HeightRequest = 50,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _workflowCopyNextTaskPromptButton.Clicked += async (_, _) => await CopyNextTaskPromptAsync();

        _pasteQaReportWorkflowButton = (new Button
        {
            Text = " Paste QA Report",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightIndigo).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _pasteQaReportWorkflowButton.Clicked += OnPasteQaReportClicked;

        _copyQaTemplateBtn = (new Button
        {
            Text = " Copy QA Prompt Template",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightTeal).ThemeColor(Button.TextColorProperty, ThemeKey.SuccessText);
        _copyQaTemplateBtn.Clicked += async (_, _) =>
        {
            string constraints = "";
            string siteContext = "";
            if (_currentProjectId > 0)
            {
                try
                {
                    var proj = await _projectService.GetByIdAsync(_currentProjectId);
                    if (proj != null)
                    {
                        constraints = BuildConstraintsBlock(proj);

                        // Build site URL context
                        string siteUrl = !string.IsNullOrWhiteSpace(proj.SiteUrl)
                            ? proj.SiteUrl
                            : !string.IsNullOrWhiteSpace(proj.Title)
                                ? $"https://{proj.Title}"
                                : "";

                        if (!string.IsNullOrWhiteSpace(siteUrl))
                        {
                            siteContext = $"SITE TO TEST: {siteUrl}\n\n";
                        }
                    }
                }
                catch { }
            }
            await Clipboard.SetTextAsync(siteContext + DefaultQAPromptTemplate + constraints);
            await DisplayAlert(
                "QA prompt template copied",
                "Paste into your QA agent (Grok, Claude, ChatGPT, whatever). The agent will produce a report in the strict C# format Bannister parses cleanly.",
                "OK");
        };

        _pickFromQaBtn = (new Button
        {
            Text = " Pick 5 from QA report",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightYellow).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightYellowText);
        _pickFromQaBtn.Clicked += OnPickFromQaClicked;

        _investigateBtn = (new Button
        {
            Text = " Investigate stuck symptom",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightYellow).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        _investigateBtn.Clicked += OnInvestigateStuckClicked;

        _copyBatchPromptButton = (new Button
        {
            Text = " Copy Batch Prompt (5 random from QA)",
            CornerRadius = 8,
            HeightRequest = 46,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightViolet).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
        _copyBatchPromptButton.Clicked += OnCopyBatchPromptClicked;

        _pasteTaskPlanButton = (new Button
        {
            Text = "Paste Task Plan",
            CornerRadius = 8,
            HeightRequest = 46,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteTaskPlanButton.Clicked += async (_, _) => await PasteTaskPlanAsync();

        _cleanTaskPlanButton = (new Button
        {
            Text = "Clean Task Plan",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13,
            IsVisible = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightViolet).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
        _cleanTaskPlanButton.Clicked += async (_, _) => await ShowCleanTaskPlanAsync();

        _pasteCleanedPlanButton = (new Button
        {
            Text = "Paste Cleaned Plan",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13,
            IsVisible = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightViolet).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightVioletText);
        _pasteCleanedPlanButton.Clicked += async (_, _) => await PasteCleanedPlanAsync();

        _skipStepButton = (new Button
        {
            Text = "Skip Step ▶",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13,
            IsVisible = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        _skipStepButton.Clicked += async (_, _) => await SkipCurrentStepAsync();

        _manualTaskButton = (new Button
        {
            Text = "Manual Task",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            IsVisible = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _manualTaskButton.Clicked += async (_, _) => await CreateManualTaskAsync();

        _cancelWorkflowButton = (new Button
        {
            Text = "Cancel (Back to Start)",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        _cancelWorkflowButton.Clicked += async (_, _) => await CancelWorkflowAsync();

        _copyCodexPromptButton = (new Button
        {
            Text = "Copy Codex Prompt",
            CornerRadius = 8,
            HeightRequest = 46,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Button.TextColorProperty, ThemeKey.InfoText);
        _copyCodexPromptButton.Clicked += async (_, _) => await CopyCodexPromptAsync();

        _pasteCodexResultButton = (new Button
        {
            Text = "Paste Codex Result",
            CornerRadius = 8,
            HeightRequest = 46,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteCodexResultButton.Clicked += async (_, _) => await PasteCodexResultAsync();

        _editTaskTitleButton = CreateWorkflowSmallButton("Edit Task Title");
        _editTaskTitleButton.Clicked += async (_, _) => await EditPendingTaskTitleAsync();

        _editCodexPromptButton = CreateWorkflowSmallButton("Edit Codex Prompt");
        _editCodexPromptButton.Clicked += async (_, _) => await EditPendingCodexPromptAsync();

        _editCommitMessageButton = CreateWorkflowSmallButton("Edit Commit Message");
        _editCommitMessageButton.Clicked += async (_, _) => await EditPendingCommitMessageAsync();

        _commitAndPushButton = (new Button
        {
            Text = "Commit and Push",
            CornerRadius = 8,
            HeightRequest = 50,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _commitAndPushButton.Clicked += async (_, _) => await CommitAndPushAsync();

        _verifyDeploymentButton = CreatePrimaryButton("Deployment Verified", ThemeKey.SuccessButtonBackground);
        _verifyDeploymentButton.Clicked += async (_, _) => await DeploymentVerifiedAsync();

        _deploymentFailedButton = CreateDangerButton("Deployment Failed (Revert)");
        _deploymentFailedButton.Clicked += async (_, _) => await DeploymentFailedAsync();

        _checkDeploymentButton = CreatePrimaryButton("Check Deployment", ThemeKey.ButtonPrimaryBackground);
        _checkDeploymentButton.Clicked += async (_, _) => await CheckDeploymentAsync();

        _editDeploymentUrlButton = CreateSecondaryButton("Edit Deployment URL");
        _editDeploymentUrlButton.Clicked += async (_, _) => await EditDeploymentUrlAsync();

        _deploymentErrorButton = CreateSecondaryButton("Deployment Error");
        _deploymentErrorButton.Clicked += async (_, _) => await HandleDeploymentErrorAsync();

        _verifyCodexOutputButton = CreatePrimaryButton("Verify Codex Output Against QA", ThemeKey.HighlightVioletText);
        _verifyCodexOutputButton.Clicked += async (_, _) => await VerifyCodexOutputAsync();

        _viewBatchHistoryButton = CreateSecondaryButton("View Batch History");
        _viewBatchHistoryButton.Clicked += async (_, _) => await ViewBatchHistoryAsync();

        _manageBlockedItemsButton = CreateSecondaryButton("Manage Blocked Items");
        _manageBlockedItemsButton.Clicked += async (_, _) => await ManageBlockedItemsAsync();

        _addMissingButton = CreatePrimaryButton("Add Missing Feature", ThemeKey.WarningButtonBackground);
        _addMissingButton.Clicked += async (_, _) => await StartAddMissingFlowAsync();

        _missingFocusQAButton = CreateSecondaryButton("Copy Missing Progress QA");
        _missingFocusQAButton.Clicked += async (_, _) => await CopyMissingProgressQAAsync();

        _missingFocusQAPasteButton = CreateSecondaryButton("Paste Progress QA Result");
        _missingFocusQAPasteButton.Clicked += async (_, _) => await PasteMissingProgressQAAsync();

        _missingFocusNextTaskButton = CreatePrimaryButton("Copy Next Missing Task", ThemeKey.WarningButtonBackground);
        _missingFocusNextTaskButton.Clicked += async (_, _) => await CopyNextMissingTaskAsync();

        _markMissingDoneButton = CreatePrimaryButton("Mark Missing Done", ThemeKey.SuccessButtonBackground);
        _markMissingDoneButton.Clicked += async (_, _) => await MarkMissingDoneAsync();

        _abandonMissingButton = CreateSecondaryButton("Abandon Missing Focus");
        _abandonMissingButton.Clicked += async (_, _) => await AbandonMissingFocusAsync();

        _missingFocusInfoLabel = (new Label
        {
            Text = "",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            IsVisible = false
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText1);

        // === BATCH WORKFLOW SECTION ===
        _batchSectionStack = new VerticalStackLayout { Spacing = 8 };

        var batchHeader = (new Label
        {
            Text = " Batch Workflow (fix broken/rough + progress missing)",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText1);

        var batchStep1Row = new HorizontalStackLayout { Spacing = 8 };
        batchStep1Row.Children.Add((new Label { Text = "Step 1:", FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        batchStep1Row.Children.Add(_copyQaTemplateBtn);
        batchStep1Row.Children.Add(_pasteQaReportWorkflowButton);

        var batchStep2Row = new HorizontalStackLayout { Spacing = 8 };
        batchStep2Row.Children.Add((new Label { Text = "Step 2:", FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        batchStep2Row.Children.Add(_pickFromQaBtn);

        _batchSizePicker = CreatePicker("Batch size");
        _batchSizePicker.ItemsSource = new List<string> { "3", "5", "7", "10" };
        _batchSizePicker.SelectedIndex = 1;
        _batchSizePicker.WidthRequest = 80;
        _batchSizePicker.SelectedIndexChanged += async (_, _) =>
        {
            UpdateCopyBatchPromptButtonText();
            await SaveBatchSizeSelectionAsync();
        };

        var batchStep3Row = new HorizontalStackLayout { Spacing = 8 };
        batchStep3Row.Children.Add((new Label { Text = "Step 3:", FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        batchStep3Row.Children.Add(_batchSizePicker);
        batchStep3Row.Children.Add(_copyBatchPromptButton);

        var batchStep4Label = (new Label { Text = "Step 4: Paste Task Plan → Codex → Commit → Verify (guided)", FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);

        var batchExtrasRow = new HorizontalStackLayout { Spacing = 8 };
        batchExtrasRow.Children.Add(_investigateBtn);
        batchExtrasRow.Children.Add(_workflowCopyNextTaskPromptButton);

        _batchSectionStack.Children.Add(batchHeader);
        _batchSectionStack.Children.Add(batchStep1Row);
        _batchSectionStack.Children.Add(batchStep2Row);
        _batchSectionStack.Children.Add(batchStep3Row);
        _batchSectionStack.Children.Add(batchStep4Label);
        _batchSectionStack.Children.Add(batchExtrasRow);

        _batchSectionFrame = (new Frame
        {
            Padding = 12,
            CornerRadius = 10,
            HasShadow = false,
            Content = _batchSectionStack
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.InfoBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.InfoText);

        // === MISSING FOCUS SECTION ===
        _missingSectionStack = new VerticalStackLayout { Spacing = 8 };

        var missingHeader = (new Label
        {
            Text = " Add Missing Feature (focused iteration)",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText1);

        _missingSectionStack.Children.Add(missingHeader);
        _missingSectionStack.Children.Add(_missingFocusInfoLabel);
        _missingSectionStack.Children.Add(_addMissingButton);

        var missingStep1Row = new HorizontalStackLayout { Spacing = 8 };
        missingStep1Row.Children.Add((new Label { Text = "Step 1:", FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        missingStep1Row.Children.Add(_missingFocusQAButton);
        missingStep1Row.Children.Add(_missingFocusQAPasteButton);

        var missingStep2Row = new HorizontalStackLayout { Spacing = 8 };
        missingStep2Row.Children.Add((new Label { Text = "Step 2:", FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        missingStep2Row.Children.Add(_missingFocusNextTaskButton);

        var missingStep3Label = (new Label { Text = "Step 3: Paste Task Plan → Codex → Commit → Verify (guided)", FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText3, ThemeKey.PageText3);

        var missingActionsRow = new HorizontalStackLayout { Spacing = 8 };
        missingActionsRow.Children.Add(_markMissingDoneButton);
        missingActionsRow.Children.Add(_abandonMissingButton);

        _missingSectionStack.Children.Add(missingStep1Row);
        _missingSectionStack.Children.Add(missingStep2Row);
        _missingSectionStack.Children.Add(missingStep3Label);
        _missingSectionStack.Children.Add(missingActionsRow);

        _missingSectionFrame = (new Frame
        {
            Padding = 12,
            CornerRadius = 10,
            HasShadow = false,
            Content = _missingSectionStack
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.WarningText);

        _workflowExportStuckBtn = (new Button
        {
            Text = "Export Stuck Analysis",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            Padding = new Thickness(12, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _workflowExportStuckBtn.Clicked += async (_, _) => await ExportStuckAnalysisAsync();

        _workflowPasteStuckBtn = (new Button
        {
            Text = "Paste Analysis Result",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            Padding = new Thickness(12, 0)
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _workflowPasteStuckBtn.Clicked += async (_, _) => await PasteStuckAnalysisAsync();

        _stuckAnalysisStepRow = new HorizontalStackLayout
        {
            Spacing = 8,
            IsVisible = false,
            Children =
            {
                (new Label
                {
                    Text = "Final Step:",
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold,
                    VerticalOptions = LayoutOptions.Center
                }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText3),
                _workflowExportStuckBtn,
                _workflowPasteStuckBtn
            }
        };

        // === UTILITY ROW (always visible when project loaded) ===
        _utilityButtonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                _viewBatchHistoryButton,
                _manageBlockedItemsButton
            }
        };

        // Owner Mode: Dev Commit Log section
        _pasteCommitStatementButton = (new Button
        {
            Text = "Paste Commit Statement",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteCommitStatementButton.Clicked += async (_, _) => await PasteCommitStatementAsync();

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
        _exportStuckAnalysisButton.Clicked += async (_, _) => await ExportStuckAnalysisAsync();

        _pasteStuckAnalysisButton = (new Button
        {
            Text = "Paste Analysis Result",
            CornerRadius = 8,
            HeightRequest = 40,
            FontSize = 13
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _pasteStuckAnalysisButton.Clicked += async (_, _) => await PasteStuckAnalysisAsync();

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

        var workflowHeader = new HorizontalStackLayout
        {
            Spacing = 10,
            Children =
            {
                _workflowStatusIcon,
                new VerticalStackLayout
                {
                    Spacing = 2,
                    HorizontalOptions = LayoutOptions.Fill,
                    Children =
                    {
                        _workflowStatusTitle,
                        _workflowStatusSubtitle
                    }
                }
            }
        };

        _workflowStatusBanner = new Frame
        {
            Padding = 16,
            CornerRadius = 12,
            HasShadow = false,
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    workflowHeader,
                    _manualTaskButton,
                    _batchSectionFrame,
                    _missingSectionFrame,
                    _stuckAnalysisStepRow,
                    _pasteTaskPlanButton,
                    _cleanTaskPlanButton,
                    _pasteCleanedPlanButton,
                    _copyCodexPromptButton,
                    _pasteCodexResultButton,
                    _editTaskTitleButton,
                    _editCodexPromptButton,
                    _editCommitMessageButton,
                    _commitAndPushButton,
                    _checkDeploymentButton,
                    _editDeploymentUrlButton,
                    _deploymentErrorButton,
                    _verifyCodexOutputButton,
                    _verifyDeploymentButton,
                    _deploymentFailedButton,
                    _skipStepButton,
                    _cancelWorkflowButton
                }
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

        // Deploy log panel — hidden by default, shown during deploy
        _deployLogEditor = (new Editor
        {
            IsReadOnly = true,
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 200,
            FontFamily = "Consolas",
            FontSize = 11,
            IsVisible = false
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.MediaBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.MediaText);

        _cancelDeployButton = (new Button
        {
            Text = "Cancel Deploy",
            CornerRadius = 8,
            HeightRequest = 36,
            FontSize = 12,
            IsVisible = false
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ErrorButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _cancelDeployButton.Clicked += (_, _) =>
        {
            _deployCts?.Cancel();
        };

        _deployLogFrame = (new Frame
        {
            Padding = 8,
            CornerRadius = 8,
            IsVisible = false,
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    (new Label
                    {
                        Text = "Deploy Output",
                        FontSize = 13,
                        FontAttributes = FontAttributes.Bold
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.MediaText, ThemeKey.PageText1),
                    _deployLogEditor,
                    _cancelDeployButton
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.NeutralDarkButton).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.MediaBackground);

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
                _deployLogFrame,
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
                _workflowStatusBanner,
                _utilityButtonRow,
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

    private static Button CreateWorkflowSmallButton(string text)
    {
        return (new Button
        {
            Text = text,
            CornerRadius = 8,
            HeightRequest = 32,
            FontSize = 11
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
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

    private string GetInvestigationPromptStorageKey()
    {
        return $"website_builder_investigation_prompt_{_auth.CurrentUsername}";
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
            UpdateCopyBatchPromptButtonText();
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

    private void UpdateCopyBatchPromptButtonText()
    {
        _copyBatchPromptButton.Text = " Copy Batch Prompt (5 random from QA)";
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
        await Task.CompletedTask;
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
        _deployRetryMode = false;
        _commitAndPushButton.Text = "Commit & Push";
        _deployLogFrame.IsVisible = false;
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
        UpdateWorkflowDisplay(project);
        UpdateVisionDisplay(project);
        UpdateProjectSummaryDisplay(project);
        UpdateCodebasePathDisplay(project);
        UpdateSiteUrlDisplay(project);
        UpdateDeployDashboardDisplay(project);
        UpdateDeployCommandDisplay(project);
        UpdatePromptConstraintsDisplay(project);
    }

    /*
    private void UpdateQADisplay(WebsiteProject project)
    {
        var hasReport = !string.IsNullOrWhiteSpace(project.LatestQAReport);
        _qaStatusLabel.Text = hasReport
            ? $"QA report attached — {project.LatestQAReport.Length} characters, captured {FormatQACapturedAt(project.LatestQAReportCapturedAt)}."
            : "No QA report attached. Skip this step or run QA before planning the next task.";
        _clearQAReportButton.IsVisible = hasReport;
    }

    private static string FormatQACapturedAt(DateTime? capturedAt)
    {
        return capturedAt.HasValue
            ? capturedAt.Value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm")
            : "unknown time";
    }

    */

    private void UpdateWorkflowDisplay(WebsiteProject project)
    {
        var state = ToWorkflowState(project.WorkflowState);
        var isWindows = IsWindows();

        _manualTaskButton.IsVisible = false;
        _batchSectionFrame.IsVisible = false;
        _missingSectionFrame.IsVisible = false;
        _stuckAnalysisStepRow.IsVisible = false;
        _utilityButtonRow.IsVisible = false;
        _pasteTaskPlanButton.IsVisible = false;
        _cleanTaskPlanButton.IsVisible = false;
        _pasteCleanedPlanButton.IsVisible = false;
        _cancelWorkflowButton.IsVisible = false;
        _skipStepButton.IsVisible = false;
        _copyCodexPromptButton.IsVisible = false;
        _pasteCodexResultButton.IsVisible = false;
        _editTaskTitleButton.IsVisible = false;
        _editCodexPromptButton.IsVisible = false;
        _editCommitMessageButton.IsVisible = false;
        _commitAndPushButton.IsVisible = false;
        _verifyDeploymentButton.IsVisible = false;
        _deploymentFailedButton.IsVisible = false;
        _checkDeploymentButton.IsVisible = false;
        _editDeploymentUrlButton.IsVisible = false;
        _verifyCodexOutputButton.IsVisible = false;
        _cancelWorkflowButton.Text = "Cancel (Back to Start)";

        switch (state)
        {
            case WebsiteWorkflowState.WaitingForLLM:
                ApplyWorkflowBanner(ThemeKey.ErrorBackground, ThemeKey.ErrorText, ThemeKey.ErrorText, "🔴", "Waiting for LLM response",
                    "Paste the prompt into Claude/ChatGPT, then tap Paste Task Plan with the response.");
                _pasteTaskPlanButton.IsVisible = true;
                _cancelWorkflowButton.IsVisible = true;
                _skipStepButton.IsVisible = true;
                break;

            case WebsiteWorkflowState.ReadyToExecute:
                ApplyWorkflowBanner(ThemeKey.HighlightYellow, ThemeKey.WarningText, ThemeKey.WarningText, "🟠", "Ready to execute in Codex",
                    $"Task: {project.PendingTaskTitle}. Copy the Codex prompt, run it in Codex, then paste the result.");
                _cleanTaskPlanButton.IsVisible = true;
                _pasteCleanedPlanButton.IsVisible = true;
                _copyCodexPromptButton.IsVisible = true;
                _pasteCodexResultButton.IsVisible = true;
                _editTaskTitleButton.IsVisible = true;
                _editCodexPromptButton.IsVisible = true;
                _cancelWorkflowButton.IsVisible = true;
                _skipStepButton.IsVisible = true;
                break;

            case WebsiteWorkflowState.ReadyToCommit:
                ApplyWorkflowBanner(ThemeKey.SuccessBackground, ThemeKey.SuccessText, ThemeKey.SuccessText, "🟢", "Ready to commit",
                    $"Commit: {project.PendingCommitMessage}. Tap Commit and Push to finish.");
                // Reset retry mode when entering ReadyToCommit fresh
                if (!_deployRetryMode)
                    _commitAndPushButton.Text = "Commit & Push";
                _commitAndPushButton.IsVisible = isWindows;
                _editCommitMessageButton.IsVisible = true;
                _editTaskTitleButton.IsVisible = true;
                _verifyCodexOutputButton.IsVisible = true;
                _cancelWorkflowButton.IsVisible = true;
                _skipStepButton.IsVisible = true;
                break;

            case WebsiteWorkflowState.VerifyDeployment:
                ApplyWorkflowBanner(ThemeKey.InfoBackground, ThemeKey.InfoText, ThemeKey.InfoText, "🔵", "Verify Vercel deployment",
                    $"Task '{project.PendingTaskTitle}' was committed and pushed. Check the Vercel dashboard to confirm successful deployment before continuing.");
                bool hasDeployUrl = !string.IsNullOrWhiteSpace(project.DeploymentUrl);
                _checkDeploymentButton.IsVisible = hasDeployUrl;
                _checkDeploymentButton.Text = hasDeployUrl ? $"Check Deployment ({project.DeploymentUrl})" : "Check Deployment";
                _editDeploymentUrlButton.IsVisible = true;
                _editDeploymentUrlButton.Text = hasDeployUrl ? "Edit Deployment URL" : "Set Deployment URL";
                _verifyDeploymentButton.IsVisible = true;
                _deploymentFailedButton.IsVisible = true;
                _verifyCodexOutputButton.IsVisible = true;
                _cancelWorkflowButton.IsVisible = true;
                _skipStepButton.IsVisible = true;
                break;

            default:
                ApplyWorkflowBanner(ThemeKey.SecondarySurface, ThemeKey.CardText3, ThemeKey.CardText2, "⚪", "Ready for next task",
                    "Choose a workflow below. Steps 1-3 are in the section, then the guided task cycle runs above.");
                _manualTaskButton.IsVisible = true;
                _batchSectionFrame.IsVisible = true;
                _missingSectionFrame.IsVisible = true;
                _stuckAnalysisStepRow.IsVisible = _ownerDevSection.IsVisible;
                _skipStepButton.IsVisible = true;
                break;
        }

        // Utility row always visible when project loaded
        _utilityButtonRow.IsVisible = _currentProjectId > 0;
        _deploymentErrorButton.IsVisible = _currentProjectId > 0;

        // Missing focus mode: update info label and toggle Add vs focus controls inside the section
        if (_currentProjectId > 0)
        {
            var proj = _projectsCache.FirstOrDefault(p => p.Id == _currentProjectId);
            bool hasMissingFocus = proj != null && !string.IsNullOrWhiteSpace(proj.ActiveMissingTitle);

            _addMissingButton.IsVisible = !hasMissingFocus;
            _missingFocusInfoLabel.IsVisible = hasMissingFocus;
            _missingFocusQAButton.IsVisible = hasMissingFocus;
            _missingFocusQAPasteButton.IsVisible = hasMissingFocus;
            _missingFocusNextTaskButton.IsVisible = hasMissingFocus;
            _markMissingDoneButton.IsVisible = hasMissingFocus;
            _abandonMissingButton.IsVisible = hasMissingFocus;

            if (hasMissingFocus)
            {
                _missingFocusInfoLabel.Text = $" FOCUS: {proj!.ActiveMissingTitle} ({proj.ActiveMissingTaskCount} tasks done)";
            }
        }
    }

    private void ApplyWorkflowBanner(ThemeKey background, ThemeKey border, ThemeKey titleColor, string icon, string title, string subtitle)
    {
        _workflowStatusBanner.ThemeColor(VisualElement.BackgroundColorProperty, background);
        _workflowStatusBanner.ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, border);
        _workflowStatusIcon.Text = icon;
        _workflowStatusTitle.Text = title;
        _workflowStatusTitle.ThemeColor(Label.TextColorProperty, titleColor, ThemeKey.PageText1);
        _workflowStatusSubtitle.Text = subtitle;
    }

    private static WebsiteWorkflowState ToWorkflowState(int state)
    {
        return Enum.IsDefined(typeof(WebsiteWorkflowState), state)
            ? (WebsiteWorkflowState)state
            : WebsiteWorkflowState.Idle;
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

    private async Task CopyQAExplorationPromptAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var prompt = BuildQAExplorationPrompt(project);
        prompt += BuildConstraintsBlock(project);
        await Clipboard.SetTextAsync(prompt);
        await DisplayAlert(
            "QA exploration prompt copied",
            "Paste this into ChatGPT Agent Mode (or any browsing agent). When it returns the report, tap Paste QA Report.",
            "OK");
    }

    private async Task PasteQAReportAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Paste QA Report",
            "Paste the agent's full report. It will be folded into the next planning prompt and cleared after the next commit.",
            project.LatestQAReport,
            "QA report text…");

        if (result == null)
            return;

        try
        {
            var report = result;

            // Auto-remove any blocked items from the incoming QA report
            try
            {
                var blocked = await _projectService.GetBlockedQAItemsAsync(project.Id);
                if (blocked.Count > 0)
                {
                    var incomingParsed = ParseQAReport(report);
                    var filtered = incomingParsed.Where(item =>
                    {
                        var firstLine = item.Body.Split('\n')[0].Trim();
                        return !blocked.Contains(firstLine);
                    }).ToList();

                    int strippedCount = incomingParsed.Count - filtered.Count;
                    if (strippedCount > 0)
                    {
                        var sb = new System.Text.StringBuilder();
                        int idx = 0;
                        var grouped = filtered.GroupBy(r => r.Category).OrderBy(g => g.Key switch { "BROKEN" => 0, "ROUGH" => 1, "MISSING" => 2, _ => 3 });
                        foreach (var group in grouped)
                        {
                            foreach (var item in group)
                            {
                                string title = item.Body.Split('\n')[0].Trim();
                                sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Title = \"{EscapeQAString(title)}\";");
                                var detail = string.Join("\n", item.Body.Split('\n').Skip(1)).Trim();
                                if (!string.IsNullOrWhiteSpace(detail))
                                {
                                    detail = detail.Replace("Steps to reproduce: ", "").Trim();
                                    sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Detail = \"{EscapeQAString(detail)}\";");
                                }
                                idx++;
                            }
                        }

                        report = sb.ToString();

                        await DisplayAlert("Blocked Items Stripped",
                            $"{strippedCount} blocked item(s) automatically removed from the incoming QA report.\n{filtered.Count} item(s) remain.",
                            "OK");
                    }
                }
            }
            catch { }

            if (await _projectService.SetLatestQAReportAsync(project.Id, report))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async void OnPasteQaReportClicked(object? sender, EventArgs e)
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var current = project.LatestQAReport ?? "";
        var pasted = await ShowQaReportEditorAsync(current);
        if (pasted == null)
            return;

        if (string.IsNullOrWhiteSpace(pasted))
        {
            var confirm = await DisplayAlert(
                "Clear stored QA report?",
                "Save an empty report? This will delete the stored QA report for this project.",
                "Clear",
                "Cancel");
            if (!confirm)
                return;
        }

        try
        {
            // Auto-remove any blocked items from the incoming QA report
            try
            {
                var blocked = await _projectService.GetBlockedQAItemsAsync(project.Id);
                if (blocked.Count > 0)
                {
                    var incomingParsed = ParseQAReport(pasted);
                    var filtered = incomingParsed.Where(item =>
                    {
                        var firstLine = item.Body.Split('\n')[0].Trim();
                        return !blocked.Contains(firstLine);
                    }).ToList();

                    int strippedCount = incomingParsed.Count - filtered.Count;
                    if (strippedCount > 0)
                    {
                        var sb = new System.Text.StringBuilder();
                        int idx = 0;
                        var grouped = filtered.GroupBy(r => r.Category).OrderBy(g => g.Key switch { "BROKEN" => 0, "ROUGH" => 1, "MISSING" => 2, _ => 3 });
                        foreach (var group in grouped)
                        {
                            foreach (var item in group)
                            {
                                string title = item.Body.Split('\n')[0].Trim();
                                sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Title = \"{EscapeQAString(title)}\";");
                                var detail = string.Join("\n", item.Body.Split('\n').Skip(1)).Trim();
                                if (!string.IsNullOrWhiteSpace(detail))
                                {
                                    detail = detail.Replace("Steps to reproduce: ", "").Trim();
                                    sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Detail = \"{EscapeQAString(detail)}\";");
                                }
                                idx++;
                            }
                        }

                        pasted = sb.ToString();

                        await DisplayAlert("Blocked Items Stripped",
                            $"{strippedCount} blocked item(s) automatically removed from the incoming QA report.\n{filtered.Count} item(s) remain.",
                            "OK");
                    }
                }
            }
            catch { }

            var success = await _projectService.SetLatestQAReportAsync(project.Id, pasted);
            if (success)
            {
                project.LatestQAReport = pasted;
                await RefreshCurrentProjectAsync();
                await DisplayAlert(
                    "QA report saved",
                    string.IsNullOrWhiteSpace(pasted)
                        ? "Stored QA report cleared."
                        : $"Saved QA report ({pasted.Length} characters). Copy Batch Prompt will now pick 5 random items from it.",
                    "OK");
            }
            else
            {
                await DisplayAlert("Save failed", "Could not save QA report. Read-only device?", "OK");
            }
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task<string?> ShowQaReportEditorAsync(string initialText)
    {
        var tcs = new TaskCompletionSource<string?>();
        if (Content is not Grid parent)
            return null;

        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);

        var editor = (new Editor
        {
            Text = initialText,
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 400,
            Placeholder = "Paste the strict C# qaReport code block here."
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.InputText).ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);

        var saveBtn = (new Button
        {
            Text = "Save",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        saveBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(editor.Text ?? "");
        };

        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        cancelBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(null);
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 700,
            MinimumHeightRequest = 540,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Children =
                {
                    (new Label { Text = " Paste QA Report", FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    (new Label
                    {
                        Text = "Saves per-project. Batch Prompt uses this stored report to pick 5 random items across BROKEN, ROUGH, MISSING with equal probability.",
                        FontSize = 12,
                        FontAttributes = FontAttributes.Italic
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                    editor,
                    new HorizontalStackLayout
                    {
                        Spacing = 8,
                        HorizontalOptions = LayoutOptions.End,
                        Children = { cancelBtn, saveBtn }
                    }
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        return await tcs.Task;
    }

    private async Task ClearQAReportAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var confirm = await DisplayAlert(
            "Clear QA Report?",
            "The current QA report will be discarded.",
            "Clear",
            "Cancel");

        if (!confirm)
            return;

        try
        {
            if (await _projectService.ClearLatestQAReportAsync(project.Id))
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

    private async void OnInvestigateStuckClicked(object? sender, EventArgs e)
    {
        await ShowInvestigateStuckModalAsync();
    }

    private async Task ShowInvestigateStuckModalAsync()
    {
        var tcs = new TaskCompletionSource<bool>();
        if (Content is not Grid parent)
        {
            await DisplayAlert("Layout error", "Investigation modal requires the page root grid.", "OK");
            return;
        }

        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);

        var symptomEditor = (new Editor
        {
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 200,
            Placeholder = "Example: 'Price history has been broken and re-attempted daily for 6 consecutive days. Chart appears empty, sometimes partial. Related: pages/collections/[slug]/history.tsx.'"
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.InputText).ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);

        var pathsEntry = (new Entry
        {
            Placeholder = "e.g. pages/collections/[slug]/history.tsx, lib/atomicmarket.ts"
        }).ThemeColor(Entry.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Entry.TextColorProperty, ThemeKey.InputText).ThemeColor(Entry.PlaceholderColorProperty, ThemeKey.CardText3);

        var copyBtn = (new Button
        {
            Text = " Copy investigation prompt",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        copyBtn.Clicked += async (_, _) =>
        {
            var symptom = (symptomEditor.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(symptom))
            {
                await DisplayAlert("Empty description", "Describe the stuck symptom before copying.", "OK");
                return;
            }

            var pathsRaw = (pathsEntry.Text ?? "").Trim();
            var pathsFormatted = string.IsNullOrWhiteSpace(pathsRaw) ? "(none provided)" : pathsRaw;

            string template;
            try
            {
                template = await SecureStorage.GetAsync(GetInvestigationPromptStorageKey()) ?? DefaultInvestigationPrompt;
            }
            catch
            {
                template = DefaultInvestigationPrompt;
            }

            var assembled = template
                .Replace("{SYMPTOM_DESCRIPTION}", symptom, StringComparison.Ordinal)
                .Replace("{RELATED_PATHS}", pathsFormatted, StringComparison.Ordinal);

            if (_currentProjectId > 0)
            {
                try
                {
                    var proj = await _projectService.GetByIdAsync(_currentProjectId);
                    if (proj != null)
                        assembled += BuildConstraintsBlock(proj);
                }
                catch { }
            }

            try
            {
                await Clipboard.SetTextAsync(assembled);
                parent.Children.Remove(overlay);
                tcs.TrySetResult(true);
                await DisplayAlert(
                    "Investigation prompt copied",
                    "Paste into Codex. It will investigate and return a written diagnosis without code changes. Use the findings to inform a follow-up fix task.",
                    "OK");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Copy failed", ex.Message, "OK");
            }
        };

        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        cancelBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(false);
        };

        var editTemplateBtn = (new Button
        {
            Text = "Edit template",
            CornerRadius = 8,
            FontSize = 12,
            HeightRequest = 32
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        editTemplateBtn.Clicked += async (_, _) => await ShowInvestigationTemplateEditorAsync();

        var buttonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.End,
            Children = { editTemplateBtn, cancelBtn, copyBtn }
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 640,
            MinimumHeightRequest = 500,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    (new Label { Text = " Investigate Stuck Symptom", FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    (new Label
                    {
                        Text = "Break out of the fix-loop. Ask Codex to diagnose a recurring issue without making changes.",
                        FontSize = 12,
                        FontAttributes = FontAttributes.Italic
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                    (new Label { Text = "Describe the stuck symptom and its history:", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    symptomEditor,
                    (new Label { Text = "Related files or code paths (optional):", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    pathsEntry,
                    buttonRow
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        await tcs.Task;
    }

    private async Task ShowInvestigationTemplateEditorAsync()
    {
        var tcs = new TaskCompletionSource<bool>();
        if (Content is not Grid parent)
        {
            await DisplayAlert("Layout error", "Template editor requires the page root grid.", "OK");
            return;
        }

        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);
        var templateKey = GetInvestigationPromptStorageKey();
        string currentTemplate;
        try
        {
            currentTemplate = await SecureStorage.GetAsync(templateKey) ?? DefaultInvestigationPrompt;
        }
        catch
        {
            currentTemplate = DefaultInvestigationPrompt;
        }

        var editor = (new Editor
        {
            Text = currentTemplate,
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 420,
            Placeholder = "Investigation prompt template..."
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.InputText).ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);

        var saveBtn = (new Button
        {
            Text = "Save",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        saveBtn.Clicked += async (_, _) =>
        {
            var value = editor.Text ?? "";
            if (!value.Contains("{SYMPTOM_DESCRIPTION}", StringComparison.Ordinal) ||
                !value.Contains("{RELATED_PATHS}", StringComparison.Ordinal))
            {
                await DisplayAlert(
                    "Placeholders required",
                    "The template must include {SYMPTOM_DESCRIPTION} and {RELATED_PATHS}.",
                    "OK");
                return;
            }

            try
            {
                await SecureStorage.SetAsync(templateKey, value);
                parent.Children.Remove(overlay);
                tcs.TrySetResult(true);
                await DisplayAlert("Saved", "Investigation template saved.", "OK");
            }
            catch (Exception ex)
            {
                await DisplayAlert("Save failed", ex.Message, "OK");
            }
        };

        var resetBtn = (new Button
        {
            Text = "Reset to Default",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightYellow).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        resetBtn.Clicked += async (_, _) =>
        {
            var confirm = await DisplayAlert(
                "Reset template?",
                "Replace your custom investigation template with the default?",
                "Reset",
                "Cancel");
            if (!confirm)
                return;

            try
            {
                SecureStorage.Remove(templateKey);
            }
            catch
            {
            }

            editor.Text = DefaultInvestigationPrompt;
        };

        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        cancelBtn.Clicked += (_, _) =>
        {
            parent.Children.Remove(overlay);
            tcs.TrySetResult(false);
        };

        var buttonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.End,
            Children = { resetBtn, cancelBtn, saveBtn }
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 720,
            MinimumHeightRequest = 560,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    (new Label { Text = "Edit Investigation Template", FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    (new Label
                    {
                        Text = "Keep both placeholders: {SYMPTOM_DESCRIPTION} and {RELATED_PATHS}.",
                        FontSize = 12,
                        FontAttributes = FontAttributes.Italic
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                    editor,
                    buttonRow
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        await tcs.Task;
    }

    private async void OnPickFromQaClicked(object? sender, EventArgs e)
    {
        await ShowPickFromQaModalAsync();
    }

    private async Task ShowPickFromQaModalAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (string.IsNullOrWhiteSpace(project.LatestQAReport))
        {
            await DisplayAlert(
                "No QA report",
                "Paste a QA report first via the Paste QA Report button.",
                "OK");
            return;
        }

        _parsedItems = ParseQAReport(project.LatestQAReport);
        if (_parsedItems.Count == 0)
        {
            await DisplayAlert(
                "Could not parse",
                "The stored QA report has no strict qaReport C# assignments. Re-paste using the Copy QA Prompt Template output.",
                "OK");
            return;
        }
        _pickedItems = PickFive(_parsedItems);

        var tcs = new TaskCompletionSource<bool>();
        if (Content is not Grid parent)
        {
            await DisplayAlert("Layout error", "QA picker modal requires the page root grid.", "OK");
            return;
        }

        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);

        var qaEditor = (new Editor
        {
            Text = project.LatestQAReport,
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 300,
            Placeholder = "Paste the strict C# qaReport code block here."
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.InputText).ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);

        var parseBtn = (new Button
        {
            Text = "Parse and pick",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.WarningButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        Button BuildCancelButton()
        {
            var button = (new Button
            {
                Text = "Cancel",
                CornerRadius = 8
            }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            button.Clicked += (_, _) =>
            {
                parent.Children.Remove(overlay);
                tcs.TrySetResult(false);
            };
            return button;
        }

        var pasteButtonRow = new HorizontalStackLayout
        {
            Spacing = 8,
            HorizontalOptions = LayoutOptions.End,
            Children = { BuildCancelButton(), parseBtn }
        };

        var pasteContent = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                (new Label { Text = " Pick 5 from QA report", FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                (new Label
                {
                    Text = "Paste the QA report below. Bannister will parse it, extract every BROKEN, ROUGH, and MISSING item, and pick 5 at random with equal probability across categories.",
                    FontSize = 12,
                    FontAttributes = FontAttributes.Italic
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                (new Label { Text = "QA report:", FontSize = 13 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                qaEditor,
                pasteButtonRow
            }
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            WidthRequest = 700,
            MinimumHeightRequest = 500,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = pasteContent
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);
        overlay.Children.Add(card);
        parent.Children.Add(overlay);

        void RenderPreview()
        {
            var brokenCount = _parsedItems.Count(i => i.Category == "BROKEN");
            var roughCount = _parsedItems.Count(i => i.Category == "ROUGH");
            var missingCount = _parsedItems.Count(i => i.Category == "MISSING");

            var picksStack = new VerticalStackLayout { Spacing = 8 };
            foreach (var item in _pickedItems)
                picksStack.Children.Add(BuildPickedItemView(item));

            var picksScroll = new ScrollView
            {
                HeightRequest = 300,
                Content = picksStack
            };

            var repickBtn = (new Button
            {
                Text = "Re-pick",
                CornerRadius = 8
            }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightYellow).ThemeColor(Button.TextColorProperty, ThemeKey.HighlightYellowText);
            repickBtn.Clicked += (_, _) =>
            {
                _pickedItems = PickFive(_parsedItems);
                RenderPreview();
            };

            var copyBtn = (new Button
            {
                Text = "Copy arc prompt",
                CornerRadius = 8
            }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            copyBtn.Clicked += async (_, _) =>
            {
                var prompt = AssembleArcPromptWithPicks(_pickedItems, BuildConstraintsBlock(project));
                try
                {
                    await Clipboard.SetTextAsync(prompt);
                    parent.Children.Remove(overlay);
                    tcs.TrySetResult(true);
                    await DisplayAlert(
                        "Arc prompt copied",
                        "Paste into your LLM to generate the arc.",
                        "OK");
                }
                catch (Exception ex)
                {
                    await DisplayAlert("Copy failed", ex.Message, "OK");
                }
            };

            var backBtn = (new Button
            {
                Text = "Back to paste",
                CornerRadius = 8
            }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
            backBtn.Clicked += (_, _) =>
            {
                card.Content = pasteContent;
            };

            var previewButtonRow = new HorizontalStackLayout
            {
                Spacing = 8,
                HorizontalOptions = LayoutOptions.End,
                Children = { repickBtn, copyBtn, backBtn, BuildCancelButton() }
            };

            var previewContent = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    (new Label { Text = " Picked 5 items", FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1),
                    (new Label
                    {
                        Text = $"Found {_parsedItems.Count} items total: {brokenCount} BROKEN, {roughCount} ROUGH, {missingCount} MISSING",
                        FontSize = 12,
                        FontAttributes = FontAttributes.Italic
                    }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                    picksScroll,
                    previewButtonRow
                }
            };
            card.Content = previewContent;
        }

        parseBtn.Clicked += async (_, _) =>
        {
            var report = qaEditor.Text ?? "";
            if (string.IsNullOrWhiteSpace(report))
            {
                await DisplayAlert("Empty report", "Paste a QA report first.", "OK");
                return;
            }

            _parsedItems = ParseQAReport(report);
            if (_parsedItems.Count == 0)
            {
                await DisplayAlert(
                    "No items parsed",
                    "Could not parse strict qaReport C# assignments. Re-paste using the Copy QA Prompt Template output.",
                    "OK");
                return;
            }

            _pickedItems = PickFive(_parsedItems);
            RenderPreview();
        };

        RenderPreview();
        await tcs.Task;
    }


    private View BuildPickedItemView((string Category, string Body) item)
    {
        var badgeColor = item.Category switch
        {
            "BROKEN" => ThemeKey.ErrorText,
            "ROUGH" => ThemeKey.WarningText,
            "MISSING" => ThemeKey.InfoText,
            _ => ThemeKey.DisabledButtonBackground
        };

        var badge = (new Frame
        {
            CornerRadius = 4,
            Padding = new Thickness(6, 2),
            HasShadow = false,
            HorizontalOptions = LayoutOptions.Start,
            Content = (new Label
            {
                Text = item.Category,
                FontSize = 10,
                FontAttributes = FontAttributes.Bold
            }).ThemeColor(Label.TextColorProperty, ThemeKey.ButtonPrimaryText, ThemeKey.PageText3)
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, badgeColor);

        var bodyLabel = (new Label
        {
            Text = item.Body,
            FontSize = 12,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText3);

        return (new Frame
        {
            CornerRadius = 8,
            Padding = 10,
            HasShadow = false,
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children = { badge, bodyLabel }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.SecondarySurface).ThemeColor(Microsoft.Maui.Controls.Frame.BorderColorProperty, ThemeKey.Separator);
    }

    private async Task CopyNextTaskPromptAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (ToWorkflowState(project.WorkflowState) != WebsiteWorkflowState.Idle)
        {
            await DisplayAlert("Task already in progress", "Finish or cancel the current workflow before starting a new task.", "OK");
            return;
        }

        var prompt = BuildNextTaskPrompt(project);
        prompt += BuildConstraintsBlock(project);
        await Clipboard.SetTextAsync(prompt);
        await DisplayAlert(
            "Prompt copied",
            "Prompt copied to clipboard. Paste it into Claude or ChatGPT in a browser. The LLM will respond with a NEXT TASK and a CODEX PROMPT. Copy the LLM's ENTIRE response (both sections together) and tap Paste Task Plan back in Bannister.",
            "OK");

        try
        {
            if (await _projectService.AdvanceToWaitingForLLMAsync(project.Id))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async void OnCopyBatchPromptClicked(object? sender, EventArgs e)
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (ToWorkflowState(project.WorkflowState) != WebsiteWorkflowState.Idle)
        {
            await DisplayAlert("Task already in progress", "Finish or cancel the current workflow before starting a new batch.", "OK");
            return;
        }

        if (string.IsNullOrWhiteSpace(project.LatestQAReport))
        {
            await DisplayAlert(
                "No QA report",
                "Paste a QA report for this project first via the Paste QA Report button. Then the batch prompt can pick 5 random items from it.",
                "OK");
            return;
        }

        var parsed = ParseQAReport(project.LatestQAReport);

        // Filter out blocked/external items
        HashSet<string> blockedItems;
        try { blockedItems = await _projectService.GetBlockedQAItemsAsync(project.Id); }
        catch { blockedItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }

        var pickable = parsed.Where(item =>
        {
            var firstLine = item.Body.Split('\n')[0].Trim();
            return !blockedItems.Contains(firstLine);
        }).ToList();

        if (parsed.Count == 0)
        {
            await DisplayAlert(
                "Could not parse",
                "The stored QA report has no strict qaReport C# assignments. Re-paste using the Copy QA Prompt Template output.",
                "OK");
            return;
        }

        var picks = PickFive(pickable);
        var prompt = AssembleArcPromptWithPicks(picks, BuildConstraintsBlock(project));

        await Clipboard.SetTextAsync(prompt);

        // Persist picked items for later verification
        var pickedItemsForStorage = picks.Select(p => new { Category = p.Category, Title = p.Body.Split('\n')[0].Trim() }).ToList();
        try
        {
            var pickedJson = System.Text.Json.JsonSerializer.Serialize(pickedItemsForStorage);
            await _projectService.SetPendingPickedItemsAsync(project.Id, pickedJson);
        }
        catch { }

        var brokenCount = parsed.Count(i => i.Category == "BROKEN");
        var roughCount = parsed.Count(i => i.Category == "ROUGH");
        var missingCount = parsed.Count(i => i.Category == "MISSING");
        var pickedBrokenCount = picks.Count(p => p.Category == "BROKEN");
        var pickedRoughCount = picks.Count(p => p.Category == "ROUGH");
        var pickedMissingCount = picks.Count(p => p.Category == "MISSING");
        int blockedCount = parsed.Count - pickable.Count;

        string blockedNote = blockedCount > 0
            ? $"\n\nBlocked/external items skipped: {blockedCount}"
            : "";

        await DisplayAlert(
            "Batch prompt copied",
            $"Copied arc prompt with {picks.Count} items from the stored QA report.\n\n" +
            $"Total parsed: {parsed.Count} ({brokenCount} BROKEN, {roughCount} ROUGH, {missingCount} MISSING).\n" +
            $"Pickable (after excluding blocked): {pickable.Count}.\n\n" +
            $"Picked breakdown: {pickedBrokenCount} BROKEN, {pickedRoughCount} ROUGH, {pickedMissingCount} MISSING.{blockedNote}",
            "OK");

        try
        {
            if (await _projectService.AdvanceToWaitingForLLMAsync(project.Id))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task ShowCleanTaskPlanAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var taskTitle = project.PendingTaskTitle ?? "";
        var codexPrompt = project.PendingCodexPrompt ?? "";

        HashSet<string> blockedItems;
        try { blockedItems = await _projectService.GetBlockedQAItemsAsync(project.Id); }
        catch { blockedItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }

        if (blockedItems.Count == 0 || string.IsNullOrWhiteSpace(codexPrompt))
        {
            await DisplayAlert("No Cleaning Needed", "There are no blocked QA items to remove from this task plan.", "OK");
            return;
        }

        var validationPrompt = new System.Text.StringBuilder();
        validationPrompt.AppendLine("You are a task plan editor. Remove any work related to the BLOCKED items below from the task plan. These are infrastructure/external issues that cannot be fixed by code changes.");
        validationPrompt.AppendLine();
        validationPrompt.AppendLine("BLOCKED ITEMS (remove all work related to these):");
        foreach (var item in blockedItems)
            validationPrompt.AppendLine($"- {item}");
        validationPrompt.AppendLine();
        validationPrompt.AppendLine("TASK PLAN TO CLEAN:");
        validationPrompt.AppendLine($"Title: {taskTitle}");
        validationPrompt.AppendLine(codexPrompt);
        validationPrompt.AppendLine();
        validationPrompt.AppendLine("INSTRUCTIONS:");
        validationPrompt.AppendLine("1. Remove any sections, steps, or file changes that attempt to fix blocked items.");
        validationPrompt.AppendLine("2. Keep everything else intact — do not rewrite working parts.");
        validationPrompt.AppendLine("3. If the task title references a blocked item, update it to reflect only the remaining work.");
        validationPrompt.AppendLine("4. Return the cleaned plan in the exact same format:");
        validationPrompt.AppendLine();
        validationPrompt.AppendLine("ARC TITLE:");
        validationPrompt.AppendLine("<cleaned title>");
        validationPrompt.AppendLine();
        validationPrompt.AppendLine("CODEX PROMPT:");
        validationPrompt.AppendLine("<cleaned prompt>");
        validationPrompt.AppendLine();
        validationPrompt.AppendLine("5. If removing blocked work leaves nothing meaningful, return exactly: EMPTY");

        // Check if constraints are present in the current plan
        if (project.EffectiveConstraints.Length > 0)
        {
            var constraintLines = project.EffectiveConstraints;

            var currentPlan = $"{taskTitle}\n{codexPrompt}";
            var missingConstraints = constraintLines
                .Where(c => !currentPlan.Contains(c, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (missingConstraints.Count > 0)
            {
                validationPrompt.AppendLine();
                validationPrompt.AppendLine("CONSTRAINT VERIFICATION:");
                validationPrompt.AppendLine("The following project constraints were NOT found in the task plan. Ensure the cleaned plan does not violate any of them. If the plan contains steps that would violate a constraint, remove or replace those steps:");
                foreach (var constraint in missingConstraints)
                    validationPrompt.AppendLine($"  - {constraint}");
            }
        }

        await Clipboard.SetTextAsync(validationPrompt.ToString() + BuildConstraintsBlock(project));

        await DisplayAlert("Cleaning Prompt Copied",
            "Paste into Claude or ChatGPT. When it returns the cleaned plan, tap 'Paste Cleaned Plan'.",
            "OK");
    }

    private async Task PasteCleanedPlanAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        var cleanedPlan = await ShowMultilineEditorAsync(
            "Paste Cleaned Plan",
            "Paste the cleaned plan from the LLM (or type SKIP to keep the original, EMPTY to reset workflow):",
            "",
            "Paste cleaned plan or type SKIP...");

        if (string.IsNullOrWhiteSpace(cleanedPlan) ||
            cleanedPlan.Trim().Equals("SKIP", StringComparison.OrdinalIgnoreCase))
            return;

        if (cleanedPlan.Trim().Equals("EMPTY", StringComparison.OrdinalIgnoreCase))
        {
            await DisplayAlert("Plan Empty After Cleaning",
                "The entire task plan was related to blocked items. Resetting workflow.",
                "OK");
            try
            {
                await _projectService.ResetWorkflowAsync(project.Id);
                await RefreshCurrentProjectAsync();
            }
            catch (ReadOnlyDatabaseException) { await ShowReadOnlyAlertAsync(); }
            return;
        }

        var cleanedParsed = ParseBatchTaskResponse(cleanedPlan);
        if (cleanedParsed == null)
        {
            await DisplayAlert("Could not parse",
                "Could not parse the cleaned plan. Expected ARC TITLE: and CODEX PROMPT: sections.",
                "OK");
            return;
        }

        try
        {
            await _projectService.SetPendingTaskTitleAsync(project.Id, cleanedParsed.Value.ArcTitle);
            await _projectService.SetPendingCodexPromptAsync(project.Id, cleanedParsed.Value.CodexPrompt);
            await RefreshCurrentProjectAsync();
            await DisplayAlert("Plan Updated",
                "Cleaned plan saved. Copy Codex Prompt now has the updated prompt.",
                "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task PasteTaskPlanAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Paste LLM Response",
            "Paste the full response from Claude or ChatGPT below.",
            "",
            "Paste the NEXT TASK and CODEX PROMPT response here...");

        if (result == null)
            return;

        var batchPlan = ParseBatchTaskResponse(result);
        if (batchPlan != null)
        {
            try
            {
                if (await _projectService.AdvanceToReadyToExecuteAsync(project.Id, batchPlan.Value.ArcTitle, batchPlan.Value.CodexPrompt, project.PendingBatchSize == 1 ? 1 : string.IsNullOrWhiteSpace(project.ActiveMissingTitle) ? GetSelectedBatchSize() : 1))
                {
                    await RefreshCurrentProjectAsync();
                    await DisplayAlert("Batch parsed", $"Parsed combined batch arc. Bannister stored the arc title and one Codex prompt worth {(string.IsNullOrWhiteSpace(project.ActiveMissingTitle) ? GetSelectedBatchSize() : 1)} task(s).", "OK");
                    return;
                }
            }
            catch (ReadOnlyDatabaseException)
            {
                await ShowReadOnlyAlertAsync();
                return;
            }
        }

        var parsed = ParseLlmTaskResponse(result);
        if (parsed == null)
        {
            await DisplayAlert(
                "Could not parse",
                "Could not parse the LLM response. Expected either batch ARC TITLE: and CODEX PROMPT: sections, or single-task NEXT TASK: and CODEX PROMPT: sections.",
                "OK");
            return;
        }

        try
        {
            if (await _projectService.AdvanceToReadyToExecuteAsync(project.Id, parsed.Value.TaskTitle, parsed.Value.CodexPrompt))
            {
                await RefreshCurrentProjectAsync();
                await DisplayAlert("Task plan parsed", "Task plan parsed. Bannister extracted the task title and the Codex prompt. Tap Copy Codex Prompt to put just the Codex prompt on your clipboard, then paste into Codex CLI.", "OK");
            }
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task SkipCurrentStepAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        int currentState = project.WorkflowState;
        int nextState = currentState switch
        {
            0 => 1,
            1 => 2,
            2 => 3,
            3 => 4,
            4 => 0,
            _ => -1
        };

        if (nextState < 0)
            return;

        string stepName = currentState switch
        {
            0 => "Preparation (QA/batch pick)",
            1 => "Waiting for LLM response",
            2 => "Ready to execute in Codex",
            3 => "Ready to commit",
            4 => "Verify deployment",
            _ => "current step"
        };

        bool confirm = await DisplayAlert(
            "Skip Step?",
            $"Skip \"{stepName}\" and advance to the next step?\n\nUse this when you have already completed this step outside of Bannister.",
            "Skip",
            "Cancel");

        if (!confirm)
            return;

        try
        {
            if (await _projectService.SetWorkflowStateAsync(project.Id, nextState))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task CreateManualTaskAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        var tcs = new TaskCompletionSource<string?>();
        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);

        var editor = (new Editor
        {
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 200,
            Placeholder = "Describe what you want to build or fix...",
            FontSize = 13
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.InputText).ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);

        var submitBtn = (new Button
        {
            Text = "Generate Task Prompt",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.ButtonPrimaryBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);

        submitBtn.Clicked += (_, _) =>
        {
            if (Content is Grid g) g.Children.Remove(overlay);
            tcs.TrySetResult(editor.Text);
        };

        cancelBtn.Clicked += (_, _) =>
        {
            if (Content is Grid g) g.Children.Remove(overlay);
            tcs.TrySetResult(null);
        };

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            MaximumWidthRequest = 600,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(16, 0),
            Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    (new Label { Text = "Manual Task", FontSize = 18, FontAttributes = FontAttributes.Bold }).ThemeColor(Label.TextColorProperty, ThemeKey.InfoText, ThemeKey.PageText1),
                    (new Label { Text = "Describe what you want done. This will be wrapped in a prompt for the LLM to generate a Codex-ready task.", FontSize = 12 }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3),
                    editor,
                    new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End, Children = { cancelBtn, submitBtn } }
                }
            }
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);

        overlay.Children.Add(card);
        if (Content is Grid mainGrid)
            mainGrid.Children.Add(overlay);

        var userDescription = await tcs.Task;
        if (string.IsNullOrWhiteSpace(userDescription)) return;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("You are generating a single Codex-ready task for a website project.");
        sb.AppendLine();
        sb.AppendLine("PROJECT: " + project.Title);
        if (!string.IsNullOrWhiteSpace(project.SiteUrl))
            sb.AppendLine("SITE: " + project.SiteUrl);

        string vision = project.VisionRefined ?? project.VisionRaw ?? "";
        if (!string.IsNullOrWhiteSpace(vision))
        {
            sb.AppendLine();
            sb.AppendLine("PROJECT VISION:");
            sb.AppendLine(vision);
        }

        sb.AppendLine();
        sb.AppendLine("USER REQUEST:");
        sb.AppendLine(userDescription.Trim());
        sb.AppendLine();
        sb.AppendLine("Generate a single task for Codex. Output ONLY these two sections, no preamble:");
        sb.AppendLine();
        sb.AppendLine("ARC TITLE: <short title for this task, 4-8 words>");
        sb.AppendLine();
        sb.AppendLine("CODEX PROMPT:");
        sb.AppendLine("<detailed implementation prompt with specific file paths, function names, and expected behavior>");
        sb.AppendLine();
        sb.Append("The CODEX PROMPT must end with these instructions verbatim:\n");
        sb.Append("IMPORTANT: Do NOT run git add, git commit, git push, or any other git command. ");
        sb.Append("Do NOT stage or commit changes. Only edit files. ");
        sb.AppendLine("Bannister will run the commit and push for you after you output the commit message below.");
        sb.Append("At the end of your work, output a single line in this format: ");
        sb.AppendLine("COMMIT MESSAGE: <one-line git commit message describing everything you did>");

        var constraints = BuildConstraintsBlock(project);
        if (!string.IsNullOrWhiteSpace(constraints))
            sb.Append(constraints);

        await Clipboard.SetTextAsync(sb.ToString());

        try
        {
            bool stateUpdated = await _projectService.SetWorkflowStateAsync(project.Id, 1);
            project.WorkflowState = 1;
            project.PendingBatchSize = 1;
            System.Diagnostics.Debug.WriteLine(
                $"[WebsiteBuilder.ManualTask] projectId={project.Id}, currentProjectId={_currentProjectId}, state=1, stateUpdated={stateUpdated}, pendingBatchSize={project.PendingBatchSize}");
            await _projectService.SaveAsync(project);
            await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
            return;
        }

        await DisplayAlert("Task Prompt Copied", "Manual task prompt copied to clipboard. Paste into Claude or ChatGPT. When you get the response, use Paste Task Plan to continue. This task increments the counter by 1 on completion.", "OK");
    }

    private async Task CancelWorkflowAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var confirm = await DisplayAlert(
            "Cancel current task?",
            "Cancel the current task and clear all pending data?",
            "Yes",
            "No");

        if (!confirm)
            return;

        _deployRetryMode = false;
        _commitAndPushButton.Text = "Commit & Push";
        _deployLogFrame.IsVisible = false;

        try
        {
            if (await _projectService.ResetWorkflowAsync(project.Id))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task CopyCodexPromptAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (string.IsNullOrWhiteSpace(project.PendingCodexPrompt))
        {
            await DisplayAlert("No Codex prompt", "No pending Codex prompt is available.", "OK");
            return;
        }

        await Clipboard.SetTextAsync(project.PendingCodexPrompt);
        await DisplayAlert(
            "Codex prompt copied",
            "Codex prompt copied. Open Terminal (the button in Project Files), run 'codex', paste this prompt, let Codex finish, then tap Paste Codex Result with Codex's response.",
            "OK");
    }

    private async Task PasteCodexResultAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Paste Codex Result",
            "Paste Codex's final output. Bannister will extract the commit message.",
            "",
            "Paste Codex's output here...");

        if (result == null)
            return;

        var commitMessage = ParseCodexCommitMessage(result);
        if (string.IsNullOrWhiteSpace(commitMessage))
        {
            await DisplayAlert(
                "Commit message missing",
                "Could not find a COMMIT MESSAGE: line in Codex's output. You can edit the commit message manually using Edit Commit Message.",
                "OK");
            commitMessage = "Codex task";
        }

        try
        {
            if (await _projectService.AdvanceToReadyToCommitAsync(project.Id, commitMessage))
            {
                await RefreshCurrentProjectAsync();
                await DisplayAlert("Result parsed", "Result parsed. Review the commit message and tap Commit and Push.", "OK");
            }
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditPendingTaskTitleAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Edit Task Title",
            "Edit the pending task title.",
            project.PendingTaskTitle,
            "Task title...");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetPendingTaskTitleAsync(project.Id, result.Trim()))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditPendingCodexPromptAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Edit Codex Prompt",
            "Edit the prompt that will be pasted into Codex CLI.",
            project.PendingCodexPrompt,
            "Codex prompt...");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetPendingCodexPromptAsync(project.Id, result))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task EditPendingCommitMessageAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var result = await ShowMultilineEditorAsync(
            "Edit Commit Message",
            "Edit the git commit message for this task.",
            project.PendingCommitMessage,
            "Commit message...");

        if (result == null)
            return;

        try
        {
            if (await _projectService.SetPendingCommitMessageAsync(project.Id, result.Trim()))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task CommitAndPushAsync()
    {
        if (!IsWindows())
        {
            await DisplayAlert("Windows only", "Commit and Push is only available on Windows. Run git manually on your PC.", "OK");
            return;
        }

        if (_projectService.IsReadOnly)
        {
            await ShowReadOnlyAlertAsync();
            return;
        }

        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        if (string.IsNullOrWhiteSpace(project.EffectiveFolder))
        {
            await DisplayAlert("Code folder not set", "Code folder not set. Use Setup Guide Step 9 to create the project folder first.", "OK");
            return;
        }

        if (project.EffectiveFolder.Contains('"'))
        {
            await DisplayAlert("Invalid path", "Invalid characters in code folder path.", "OK");
            return;
        }

        if (!Directory.Exists(project.EffectiveFolder))
        {
            await DisplayAlert("Folder not found", $"Folder not found at {project.EffectiveFolder}. Re-create the folder via Setup Guide Step 9.", "OK");
            return;
        }

        // In retry mode, git already succeeded; only re-run the deploy command.
        if (!_deployRetryMode)
        {
            if (string.IsNullOrWhiteSpace(project.PendingCommitMessage))
            {
                await DisplayAlert("Commit message missing", "Enter a commit message before committing.", "OK");
                return;
            }

            var sanitizedCommitMessage = project.PendingCommitMessage
                .Replace('"', '\'')
                .Replace('`', '\'')
                .Replace('%', ' ')
                .Replace('&', '+')
                .Replace('|', ' ')
                .Replace('<', '(')
                .Replace('>', ')')
                .Replace('^', ' ')
                .Trim();
            if (string.IsNullOrWhiteSpace(sanitizedCommitMessage))
            {
                await DisplayAlert("Commit message empty", "Commit message empty after sanitization. Edit it and try again.", "OK");
                return;
            }

            var arguments = $"/c cd /d \"{project.EffectiveFolder}\" && git add . && git commit -m \"{sanitizedCommitMessage}\" && git push";

            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = arguments,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        WorkingDirectory = project.EffectiveFolder
                    }
                };

                process.Start();
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                var stdout = await stdoutTask;
                var stderr = await stderrTask;

                if (process.ExitCode != 0)
                {
                    await DisplayAlert(
                        "Commit/push failed",
                        $"Commit/push failed. Error:\n{stderr}\n\nOutput:\n{stdout}\n\nFix the issue and try again. Common causes: not logged in to git remote, no changes to commit, push conflict - pull first.",
                        "OK");
                    return;
                }
            }
            catch (Exception ex)
            {
                await DisplayAlert("Could not run git", $"Could not run git: {ex.Message}", "OK");
                return;
            }
        }

        // Git push succeeded (or retry mode skipped git); deploy before state advancement.
        if (!string.IsNullOrWhiteSpace(project.DeployCommand) &&
            DeviceInfo.Current.Platform == DevicePlatform.WinUI)
        {
            bool deploySuccess = await RunDeployCommandAsync(project);
            if (!deploySuccess)
            {
                _deployRetryMode = true;
                _commitAndPushButton.Text = "Retry Deploy";
                return;
            }
        }

        _deployRetryMode = false;
        _commitAndPushButton.Text = "Commit & Push";

        try
        {
            await _projectService.SetWorkflowStateAsync(project.Id, 4);
            await RefreshCurrentProjectAsync();
            await DisplayAlert("Committed and pushed!",
                "Code pushed to GitHub. Check Vercel to confirm successful deployment before continuing.",
                "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task<bool> RunDeployCommandAsync(WebsiteProject project)
    {
        if (string.IsNullOrWhiteSpace(project.EffectiveFolder) ||
            !System.IO.Directory.Exists(project.EffectiveFolder))
        {
            await DisplayAlert("Deploy Error",
                $"Codebase path not found: {project.EffectiveFolder}",
                "OK");
            return false;
        }

        _deployLogEditor.Text = "";
        _deployLogFrame.IsVisible = true;
        _deployLogEditor.IsVisible = true;
        _cancelDeployButton.IsVisible = true;

        var logLines = new List<string>();

        void AppendLog(string line)
        {
            logLines.Add(line);
            // Keep last 200 lines to avoid memory issues
            if (logLines.Count > 200)
                logLines.RemoveAt(0);
            _deployLogEditor.Text = string.Join("\n", logLines);
        }

        AppendLog($"$ cd {project.EffectiveFolder}");
        AppendLog($"$ {project.DeployCommand}");
        AppendLog("");

        _deployCts = new CancellationTokenSource();

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {project.DeployCommand}",
                WorkingDirectory = project.EffectiveFolder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = new System.Diagnostics.Process { StartInfo = psi };

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                    MainThread.BeginInvokeOnMainThread(() => AppendLog(e.Data));
            };

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                    MainThread.BeginInvokeOnMainThread(() => AppendLog($"[stderr] {e.Data}"));
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Register cancellation
            _deployCts.Token.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); } catch { }
            });

            await process.WaitForExitAsync(_deployCts.Token);

            if (process.ExitCode == 0)
            {
                AppendLog("");
                AppendLog("Deploy succeeded (exit code 0).");

                // Try to parse production URL from output
                var productionUrl = logLines
                    .Select(l => l.Trim())
                    .Where(l => l.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    .Where(l => !l.Contains(".vercel.app", StringComparison.OrdinalIgnoreCase))
                    .LastOrDefault();

                if (!string.IsNullOrWhiteSpace(productionUrl) &&
                    string.IsNullOrWhiteSpace(project.SiteUrl))
                {
                    try
                    {
                        project.SiteUrl = productionUrl;
                        await _projectService.SaveAsync(project);
                    }
                    catch { }
                }

                _deployLogFrame.IsVisible = false;
                _cancelDeployButton.IsVisible = false;

                await DisplayAlert("Deploy Succeeded",
                    !string.IsNullOrWhiteSpace(productionUrl)
                        ? $"Production URL: {productionUrl}"
                        : "Deploy completed successfully.",
                    "OK");

                return true;
            }
            else
            {
                AppendLog("");
                AppendLog($"Deploy FAILED (exit code {process.ExitCode}).");

                // Show last 20 lines
                var lastLines = logLines.TakeLast(20).ToList();

                _cancelDeployButton.IsVisible = false;

                await DisplayAlert("Deploy Failed",
                    $"Exit code: {process.ExitCode}\n\nLast output:\n{string.Join("\n", lastLines.TakeLast(10))}",
                    "OK");

                return false;
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("");
            AppendLog("Deploy cancelled by user.");
            _cancelDeployButton.IsVisible = false;

            await DisplayAlert("Deploy Cancelled", "Deploy was cancelled. You can retry.", "OK");
            return false;
        }
        catch (Exception ex)
        {
            AppendLog("");
            AppendLog($"Deploy error: {ex.Message}");
            _cancelDeployButton.IsVisible = false;

            await DisplayAlert("Deploy Error",
                $"Could not run deploy command:\n{ex.Message}\n\nMake sure the CLI tool is installed and accessible from PATH.",
                "OK");
            return false;
        }
        finally
        {
            _deployCts?.Dispose();
            _deployCts = null;
        }
    }

    private async Task CheckDeploymentAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (string.IsNullOrWhiteSpace(project.DeploymentUrl))
        {
            await DisplayAlert("No URL", "No deployment URL set. Tap Set Deployment URL first.", "OK");
            return;
        }

        try
        {
            var uri = project.DeploymentUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? project.DeploymentUrl
                : $"https://{project.DeploymentUrl}";
            await Launcher.OpenAsync(new Uri(uri));
        }
        catch (Exception ex)
        {
            await DisplayAlert("Could not open URL", $"Could not open '{project.DeploymentUrl}': {ex.Message}", "OK");
        }
    }

    private async Task EditDeploymentUrlAsync()
    {
        if (_projectService.IsReadOnly)
        {
            await ShowReadOnlyAlertAsync();
            return;
        }

        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        string current = project.DeploymentUrl ?? "";
        string? result = await DisplayPromptAsync(
            "Deployment URL",
            "Enter the URL to check deployment (e.g. https://your-app.vercel.app or your Vercel dashboard link):",
            initialValue: current,
            placeholder: "https://your-app.vercel.app");

        if (result == null) return;

        result = result.Trim();
        await _projectService.SetDeploymentUrlAsync(project.Id, result);
        await RefreshCurrentProjectAsync();
    }

    private async Task HandleDeploymentErrorAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        string? errorText = await DisplayPromptAsync(
            "Paste Deployment Error",
            "Paste the error from Vercel build log, browser console, or terminal:",
            maxLength: 10000,
            initialValue: "",
            placeholder: "Paste error output here...");

        if (string.IsNullOrWhiteSpace(errorText)) return;

        string projectContext = GetProjectVisionContext(project);
        string recentTasks = string.Join("\n", GetRecentCompletedTaskTitles(project, 5).Select(t => $"- {t}"));

        var prompt = new StringBuilder();
        prompt.AppendLine("A deployment error occurred after committing and pushing the latest changes. Diagnose the error and provide a fix.");
        prompt.AppendLine();
        prompt.AppendLine("PROJECT CONTEXT:");
        prompt.AppendLine(projectContext);
        prompt.AppendLine();
        if (!string.IsNullOrWhiteSpace(recentTasks))
        {
            prompt.AppendLine("RECENT COMPLETED TASKS:");
            prompt.AppendLine(recentTasks);
            prompt.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(project.PendingTaskTitle))
        {
            prompt.AppendLine($"TASK THAT CAUSED THE ERROR: {project.PendingTaskTitle}");
            prompt.AppendLine();
        }
        prompt.AppendLine("DEPLOYMENT ERROR:");
        prompt.AppendLine(errorText.Trim());
        prompt.AppendLine();
        prompt.AppendLine("INSTRUCTIONS:");
        prompt.AppendLine("1. Diagnose the root cause of this deployment error.");
        prompt.AppendLine("2. Provide the fix as a Codex CLI prompt in the standard format.");
        prompt.AppendLine("3. Format your entire response as a QA report using this exact C# object-literal format:");
        prompt.AppendLine();
        prompt.AppendLine("qaReport.Broken[0].Title = \"Short description of the deployment error\";");
        prompt.AppendLine("qaReport.Broken[0].Detail = \"Detailed explanation of root cause and the fix. Include file paths and code changes needed.\";");
        prompt.AppendLine();
        prompt.AppendLine("Use qaReport.Broken for errors that prevent deployment. If the fix reveals additional issues, add them as qaReport.Rough entries.");
        prompt.AppendLine("After the QA report block, provide the Codex prompt under an ARC TITLE and CODEX PROMPT heading in the standard format:");
        prompt.AppendLine();
        prompt.AppendLine("ARC TITLE: ...");
        prompt.AppendLine("CODEX PROMPT:");
        prompt.AppendLine("```");
        prompt.AppendLine("...");
        prompt.AppendLine("```");

        prompt.Append(BuildConstraintsBlock(project));
        await Clipboard.SetTextAsync(prompt.ToString());
        await DisplayAlert("Copied!",
            "Deployment error prompt copied to clipboard. Paste it into Claude or ChatGPT, then use the response to fix the issue.",
            "OK");
    }

    private async Task DeploymentVerifiedAsync()
    {
        if (_projectService.IsReadOnly)
        {
            await ShowReadOnlyAlertAsync();
            return;
        }

        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        try
        {
            if (await _projectService.CompleteWorkflowAsync(project.Id, project.PendingTaskTitle))
            {
                _deployRetryMode = false;
                _deployLogFrame.IsVisible = false;

                // Increment missing focus task count if in missing focus mode
                if (!string.IsNullOrWhiteSpace(project.ActiveMissingTitle))
                {
                    try { await _projectService.IncrementMissingTaskCountAsync(project.Id); } catch { }
                }

                var updated = await _projectService.GetByIdAsync(project.Id);
                await RefreshCurrentProjectAsync();
                await DisplayAlert("Deployment verified!",
                    $"Task complete! Counter incremented to {updated?.TaskCount ?? project.TaskCount + Math.Max(1, project.PendingBatchSize)}.",
                    "OK");

            }
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task DeploymentFailedAsync()
    {
        if (_projectService.IsReadOnly)
        {
            await ShowReadOnlyAlertAsync();
            return;
        }

        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        string choice = await DisplayActionSheet(
            "Deployment Failed",
            "Cancel",
            null,
            "Paste error and get fix prompt",
            "Go back to commit step (no error to paste)");

        if (string.IsNullOrEmpty(choice) || choice == "Cancel") return;

        if (choice == "Paste error and get fix prompt")
        {
            await HandleDeploymentErrorAsync();
            return;
        }

        try
        {
            await _projectService.SetWorkflowStateAsync(project.Id, 3);
            await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task VerifyCodexOutputAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        // Get the Codex output from user
        var codexOutput = await ShowMultilineEditorAsync(
            "Paste Codex Output",
            "Paste the entire Codex output to verify against the QA items that were picked for this batch.",
            "",
            "Paste full Codex output here...");

        if (string.IsNullOrWhiteSpace(codexOutput)) return;

        // Build verification prompt
        var sb = new StringBuilder();
        sb.AppendLine("You are verifying whether a code change (Codex output) successfully addressed the QA items it was supposed to fix.");
        sb.AppendLine();

        // Include task prompt
        if (!string.IsNullOrWhiteSpace(project.PendingTaskTitle))
        {
            sb.AppendLine($"TASK TITLE: {project.PendingTaskTitle}");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(project.PendingCodexPrompt))
        {
            sb.AppendLine("TASK PROMPT GIVEN TO CODEX:");
            sb.AppendLine(project.PendingCodexPrompt);
            sb.AppendLine();
        }

        // Include picked QA items
        sb.AppendLine("QA ITEMS THIS BATCH WAS SUPPOSED TO ADDRESS:");
        if (!string.IsNullOrWhiteSpace(project.PendingPickedItemsJson))
        {
            sb.AppendLine(project.PendingPickedItemsJson);
        }
        else
        {
            sb.AppendLine("(No picked items stored — batch may have been started before this feature was added.)");
        }
        sb.AppendLine();

        sb.AppendLine("CODEX OUTPUT:");
        sb.AppendLine(codexOutput.Trim());
        sb.AppendLine();

        sb.AppendLine("INSTRUCTIONS:");
        sb.AppendLine("For each QA item listed above, determine whether the Codex output addressed it.");
        sb.AppendLine("Respond ONLY with a C# code block in this exact format:");
        sb.AppendLine();
        sb.AppendLine("```csharp");
        sb.AppendLine("verification.Item[0].Category = \"BROKEN\";");
        sb.AppendLine("verification.Item[0].Title = \"Short title of the QA item\";");
        sb.AppendLine("verification.Item[0].Done = true;  // true if addressed, false if not");
        sb.AppendLine("verification.Item[0].Notes = \"Brief explanation\";");
        sb.AppendLine();
        sb.AppendLine("verification.Item[1].Category = \"ROUGH\";");
        sb.AppendLine("verification.Item[1].Title = \"Another item title\";");
        sb.AppendLine("verification.Item[1].Done = false;");
        sb.AppendLine("verification.Item[1].Notes = \"Why it was not addressed\";");
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("Include ALL QA items from the list above. No commentary outside the code block.");

        sb.Append(BuildConstraintsBlock(project));
        await Clipboard.SetTextAsync(sb.ToString());
        await DisplayAlert("Verification Prompt Copied",
            "Paste this into Claude or ChatGPT. Then use Paste Verification Result to import the response.",
            "OK");

        // Now show paste option immediately
        var verificationResult = await ShowMultilineEditorAsync(
            "Paste Verification Result",
            "Paste the LLM verification response (the C# code block).",
            "",
            "Paste verification result here...");

        if (string.IsNullOrWhiteSpace(verificationResult)) return;

        await ParseAndStoreVerificationAsync(project, verificationResult);
    }

    private async Task ParseAndStoreVerificationAsync(WebsiteProject project, string result)
    {
        var trimmed = result.Trim().Replace("\r\n", "\n").Replace("\r", "\n");
        trimmed = Regex.Replace(trimmed, @"^```(?:csharp|c#|cs)?\s*\n", "", RegexOptions.IgnoreCase);
        trimmed = Regex.Replace(trimmed, @"\n```\s*$", "");

        var itemRegex = new Regex(
            @"verification\.Item\[(?<idx>\d+)\]\.(?<field>Category|Title|Done|Notes)\s*=\s*(?:""(?<strval>(?:[^""\\]|\\.)*)""|(?<boolval>true|false))\s*;",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);

        var bucket = new Dictionary<int, Dictionary<string, string>>();

        foreach (Match match in itemRegex.Matches(trimmed))
        {
            if (!int.TryParse(match.Groups["idx"].Value, out var idx)) continue;

            var field = match.Groups["field"].Value;
            var value = match.Groups["strval"].Success
                ? match.Groups["strval"].Value.Replace("\\\"", "\"").Replace("\\\\", "\\")
                : match.Groups["boolval"].Value;

            if (!bucket.TryGetValue(idx, out var fields))
            {
                fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bucket[idx] = fields;
            }
            fields[field] = value;
        }

        if (bucket.Count == 0)
        {
            await DisplayAlert("Parse Failed", "Could not find any verification.Item[N] entries in the response.", "OK");
            return;
        }

        var items = new List<object>();
        int doneCount = 0;
        int totalCount = 0;

        foreach (var kvp in bucket.OrderBy(k => k.Key))
        {
            var fields = kvp.Value;
            var category = fields.GetValueOrDefault("Category", "UNKNOWN");
            var title = fields.GetValueOrDefault("Title", "");
            var done = string.Equals(fields.GetValueOrDefault("Done", "false"), "true", StringComparison.OrdinalIgnoreCase);
            var notes = fields.GetValueOrDefault("Notes", "");

            items.Add(new { Category = category, Title = title, Done = done, Notes = notes });
            totalCount++;
            if (done) doneCount++;
        }

        var entry = new
        {
            Date = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
            TaskTitle = project.PendingTaskTitle ?? "",
            DoneCount = doneCount,
            TotalCount = totalCount,
            Items = items
        };

        var entryJson = System.Text.Json.JsonSerializer.Serialize(entry);

        try
        {
            await _projectService.AppendBatchVerificationAsync(project.Id, entryJson);
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
            return;
        }

        await DisplayAlert("Verification Saved",
            $"{doneCount}/{totalCount} items addressed.\n\nView details in Batch History.",
            "OK");

        // Auto-remove DONE items from stored QA report
        var refreshedProject = await _projectService.GetByIdAsync(project.Id);
        if (refreshedProject != null && !string.IsNullOrWhiteSpace(refreshedProject.LatestQAReport))
        {
            var doneTitles = items
                .Where(i => ((dynamic)i).Done == true)
                .Select(i => ((string)((dynamic)i).Title).Trim())
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (doneTitles.Count > 0)
            {
                var currentParsed = ParseQAReport(refreshedProject.LatestQAReport);
                var remaining = currentParsed.Where(item =>
                {
                    var firstLine = item.Body.Split('\n')[0].Trim();
                    return !doneTitles.Contains(firstLine);
                }).ToList();

                int removedCount = currentParsed.Count - remaining.Count;
                if (removedCount > 0)
                {
                    // Rebuild QA report without done items
                    var sb = new System.Text.StringBuilder();
                    var grouped = remaining.GroupBy(r => r.Category).OrderBy(g => g.Key switch { "BROKEN" => 0, "ROUGH" => 1, "MISSING" => 2, _ => 3 });
                    int idx = 0;
                    foreach (var group in grouped)
                    {
                        foreach (var item in group)
                        {
                            var lines = item.Body.Split('\n');
                            string title = lines[0].Trim();
                            sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Title = \"{EscapeQAString(title)}\";");

                            // Try to extract detail from the rest
                            if (lines.Length > 1)
                            {
                                var detail = string.Join("\n", lines.Skip(1)).Trim();
                                if (!string.IsNullOrWhiteSpace(detail))
                                {
                                    // Remove "Steps to reproduce: " prefix if present
                                    detail = detail.Replace("Steps to reproduce: ", "").Trim();
                                    sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Detail = \"{EscapeQAString(detail)}\";");
                                }
                            }
                            idx++;
                        }
                    }

                    try
                    {
                        await _projectService.SetLatestQAReportAsync(refreshedProject.Id, sb.ToString());
                    }
                    catch { }

                    await DisplayAlert("QA Report Updated",
                        $"Removed {removedCount} completed item(s) from the stored QA report.\n{remaining.Count} item(s) remain.",
                        "OK");
                }
            }
        }

        // Offer to block NOT DONE items that are external/infrastructure
        var notDoneItems = items
            .Where(i => ((dynamic)i).Done == false)
            .Select(i => new { Title = (string)((dynamic)i).Title, Notes = (string)((dynamic)i).Notes })
            .Where(i => !string.IsNullOrWhiteSpace(i.Title))
            .ToList();

        if (notDoneItems.Count > 0)
        {
            bool blockSome = await DisplayAlert(
                "Block External Items?",
                $"{notDoneItems.Count} item(s) were NOT addressed. Some may be infrastructure/external issues that Codex can never fix.\n\nWould you like to review and block any from future picks?",
                "Review",
                "Skip");

            if (blockSome)
            {
                HashSet<string> currentBlocked;
                try { currentBlocked = await _projectService.GetBlockedQAItemsAsync(project.Id); }
                catch { currentBlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase); }

                var reviewable = notDoneItems.Where(n => !currentBlocked.Contains(n.Title)).ToList();

                if (reviewable.Count == 0)
                {
                    await DisplayAlert("All Already Blocked",
                        "All NOT DONE items are already in the blocked list. Use Manage Blocked Items to review.",
                        "OK");
                }
                else
                {
                    int newlyBlocked = 0;

                    foreach (var notDone in reviewable)
                    {
                        string blockChoice = await DisplayActionSheet(
                            $"Block This Item?\n{notDone.Title}",
                            null,
                            null,
                            "Block",
                            "Keep",
                            "Consult LLM");

                        if (blockChoice == "Consult LLM")
                        {
                            var consultSb = new System.Text.StringBuilder();
                            consultSb.AppendLine("I need help deciding whether to block this QA item from future automated task picks.");
                            consultSb.AppendLine();
                            consultSb.AppendLine("CONTEXT: I am building a website using an automated workflow where a QA agent finds issues, they get randomly picked for Codex (an AI coding agent) to fix, and the results are verified. Items that Codex cannot fix (infrastructure, deployment config, external service issues) should be BLOCKED so they stop wasting cycles.");
                            consultSb.AppendLine();
                            consultSb.AppendLine("ITEM TO EVALUATE:");
                            consultSb.AppendLine($"Title: {notDone.Title}");
                            if (!string.IsNullOrWhiteSpace(notDone.Notes))
                                consultSb.AppendLine($"Last verification notes: {notDone.Notes}");
                            consultSb.AppendLine();
                            consultSb.AppendLine("QUESTION: Can this issue be fixed by editing source code files in the repo, or does it require manual action outside of code (Vercel dashboard, DNS config, third-party service setup, env vars, etc)?");
                            consultSb.AppendLine();
                            consultSb.AppendLine("Respond with exactly one of:");
                            consultSb.AppendLine("BLOCK — if this requires action outside of code changes");
                            consultSb.AppendLine("KEEP — if this can be fixed by editing source code");
                            consultSb.AppendLine("Then briefly explain why.");

                            // Add missing focus context if relevant
                            if (!string.IsNullOrWhiteSpace(project.ActiveMissingTitle) &&
                                string.Equals(notDone.Title, project.ActiveMissingTitle, StringComparison.OrdinalIgnoreCase))
                            {
                                consultSb.AppendLine();
                                consultSb.AppendLine();
                                consultSb.Append("ADDITIONAL CONTEXT: This item is currently the ACTIVE MISSING FOCUS — the user has been iterating on it for ");
                                consultSb.Append(project.ActiveMissingTaskCount);
                                consultSb.Append(" task(s). If you recommend BLOCK, the focus will be auto-abandoned. Consider whether the iteration so far suggests the issue is genuinely outside code scope, or if more tasks could resolve it.");
                            }

                            await Clipboard.SetTextAsync(consultSb.ToString());

                            string? llmAnswer = await DisplayPromptAsync(
                                "LLM Consultation",
                                "Prompt copied to clipboard. Paste into an LLM.\n\nType BLOCK or KEEP based on the response:",
                                "Submit",
                                "Skip",
                                placeholder: "BLOCK or KEEP");

                            if (!string.IsNullOrWhiteSpace(llmAnswer) &&
                                llmAnswer.Trim().StartsWith("BLOCK", StringComparison.OrdinalIgnoreCase))
                            {
                                currentBlocked.Add(notDone.Title);
                                newlyBlocked++;

                                // Auto-abandon missing focus if the blocked item matches
                                if (!string.IsNullOrWhiteSpace(project.ActiveMissingTitle) &&
                                    string.Equals(notDone.Title, project.ActiveMissingTitle, StringComparison.OrdinalIgnoreCase))
                                {
                                    try
                                    {
                                        await _projectService.ClearActiveMissingAsync(project.Id);
                                        await DisplayAlert(
                                            "Missing Focus Auto-Abandoned",
                                            $"'{notDone.Title}' was your active missing focus. It has been automatically abandoned because it was blocked.",
                                            "OK");
                                    }
                                    catch { }
                                }
                            }
                        }
                        else if (blockChoice == "Block")
                        {
                            currentBlocked.Add(notDone.Title);
                            newlyBlocked++;

                            // Auto-abandon missing focus if the blocked item matches
                            if (!string.IsNullOrWhiteSpace(project.ActiveMissingTitle) &&
                                string.Equals(notDone.Title, project.ActiveMissingTitle, StringComparison.OrdinalIgnoreCase))
                            {
                                try
                                {
                                    await _projectService.ClearActiveMissingAsync(project.Id);
                                    await DisplayAlert(
                                        "Missing Focus Auto-Abandoned",
                                        $"'{notDone.Title}' was your active missing focus. It has been automatically abandoned because it was blocked.",
                                        "OK");
                                }
                                catch { }
                            }
                        }
                        // "Keep" or null = do nothing
                    }

                    try { await _projectService.SetBlockedQAItemsAsync(project.Id, currentBlocked); }
                    catch { }

                    if (newlyBlocked > 0)
                    {
                        await DisplayAlert("Blocked",
                            $"{newlyBlocked} item(s) added to the blocked list.",
                            "OK");
                    }
                    else
                    {
                        await DisplayAlert("No Changes",
                            "No new items were blocked.",
                            "OK");
                    }

                    // Also remove newly blocked items from stored QA report
                    var refreshedForRemoval = await _projectService.GetByIdAsync(project.Id);
                    if (refreshedForRemoval != null && !string.IsNullOrWhiteSpace(refreshedForRemoval.LatestQAReport) && newlyBlocked > 0)
                    {
                        var currentParsed = ParseQAReport(refreshedForRemoval.LatestQAReport);
                        var afterBlockRemoval = currentParsed.Where(item =>
                        {
                            var firstLine = item.Body.Split('\n')[0].Trim();
                            return !currentBlocked.Contains(firstLine);
                        }).ToList();

                        int removedFromReport = currentParsed.Count - afterBlockRemoval.Count;
                        if (removedFromReport > 0)
                        {
                            var sb = new System.Text.StringBuilder();
                            int idx = 0;
                            var grouped = afterBlockRemoval.GroupBy(r => r.Category).OrderBy(g => g.Key switch { "BROKEN" => 0, "ROUGH" => 1, "MISSING" => 2, _ => 3 });
                            foreach (var group in grouped)
                            {
                                foreach (var item in group)
                                {
                                    string itemTitle = item.Body.Split('\n')[0].Trim();
                                    sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Title = \"{EscapeQAString(itemTitle)}\";");
                                    var detail = string.Join("\n", item.Body.Split('\n').Skip(1)).Trim();
                                    if (!string.IsNullOrWhiteSpace(detail))
                                    {
                                        detail = detail.Replace("Steps to reproduce: ", "").Trim();
                                        sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Detail = \"{EscapeQAString(detail)}\";");
                                    }
                                    idx++;
                                }
                            }

                            try { await _projectService.SetLatestQAReportAsync(refreshedForRemoval.Id, sb.ToString()); } catch { }
                        }
                    }
                }
            }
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

    private async Task StartAddMissingFlowAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (!string.IsNullOrWhiteSpace(project.ActiveMissingTitle))
        {
            await DisplayAlert("Already Focused",
                $"You are already working on: {project.ActiveMissingTitle}\n\nMark it done or abandon it before starting a new missing feature.",
                "OK");
            return;
        }

        // Get MISSING items from QA report
        if (string.IsNullOrWhiteSpace(project.LatestQAReport))
        {
            await DisplayAlert("No QA Report",
                "Paste a QA report first. The Add Missing flow picks from MISSING items in the stored QA report.",
                "OK");
            return;
        }

        var parsed = ParseQAReport(project.LatestQAReport);
        var missingItems = parsed.Where(i => i.Category == "MISSING").ToList();

        // Filter out blocked items
        try
        {
            var blocked = await _projectService.GetBlockedQAItemsAsync(project.Id);
            if (blocked.Count > 0)
            {
                missingItems = missingItems.Where(item =>
                {
                    var firstLine = item.Body.Split('\n')[0].Trim();
                    return !blocked.Contains(firstLine);
                }).ToList();
            }
        }
        catch { }

        if (missingItems.Count == 0)
        {
            await DisplayAlert("No Missing Items",
                "The stored QA report has no MISSING items.",
                "OK");
            return;
        }

        // Let user select one
        var options = missingItems
            .Select(m => m.Body.Split('\n')[0].Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToArray();

        if (options.Length == 0)
        {
            await DisplayAlert("No Missing Items", "Could not extract MISSING item titles.", "OK");
            return;
        }

        string? selected = await DisplayActionSheet(
            "Select a MISSING feature to focus on:",
            "Cancel",
            null,
            options);

        if (string.IsNullOrWhiteSpace(selected) || selected == "Cancel") return;

        var selectedItem = missingItems.FirstOrDefault(m => m.Body.Split('\n')[0].Trim() == selected);
        string title = selected;
        string detail = selectedItem.Body ?? selected;

        try
        {
            await _projectService.SetActiveMissingAsync(project.Id, title, detail);
            await RefreshCurrentProjectAsync();
            await DisplayAlert("Missing Focus Started",
                $"Now focused on: {title}\n\nUse 'Copy Missing Progress QA' to get a focused QA, then 'Copy Next Missing Task' to generate the next task toward implementing this feature.",
                "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task CopyMissingProgressQAAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (string.IsNullOrWhiteSpace(project.ActiveMissingTitle))
        {
            await DisplayAlert("No Missing Focus", "Start a missing focus first via Add Missing Feature.", "OK");
            return;
        }

        // Check if the active missing focus is blocked
        try
        {
            var blocked = await _projectService.GetBlockedQAItemsAsync(project.Id);
            if (blocked.Contains(project.ActiveMissingTitle))
            {
                bool abandon = await DisplayAlert(
                    "Focus Item Is Blocked",
                    $"'{project.ActiveMissingTitle}' is in your blocked items list. It cannot be fixed by code changes.\n\nAbandon this focus?",
                    "Abandon",
                    "Cancel");

                if (abandon)
                {
                    try
                    {
                        await _projectService.ClearActiveMissingAsync(project.Id);
                        await RefreshCurrentProjectAsync();
                    }
                    catch (ReadOnlyDatabaseException) { await ShowReadOnlyAlertAsync(); }
                }
                return;
            }
        }
        catch { }

        string prompt = MissingFocusQAPromptTemplate
            .Replace("{MISSING_TITLE}", project.ActiveMissingTitle)
            .Replace("{MISSING_DETAIL}", project.ActiveMissingDetail)
            .Replace("{TASK_COUNT}", project.ActiveMissingTaskCount.ToString());

        prompt += BuildConstraintsBlock(project);

        await Clipboard.SetTextAsync(prompt);

        await DisplayAlert("Progress QA Prompt Copied",
            $"Paste into your QA agent to check progress on '{project.ActiveMissingTitle}'.\n\nWhen the agent returns the report, tap 'Paste Progress QA Result'.",
            "OK");
    }

    private async Task PasteMissingProgressQAAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (string.IsNullOrWhiteSpace(project.ActiveMissingTitle))
        {
            await DisplayAlert("No Missing Focus", "Start a missing focus first.", "OK");
            return;
        }

        var result = await ShowMultilineEditorAsync(
            "Paste Progress QA Result",
            $"Paste the QA agent's progress report for '{project.ActiveMissingTitle}'.",
            "",
            "Paste progress QA here...");

        if (!string.IsNullOrWhiteSpace(result))
        {
            try
            {
                await _projectService.SetActiveMissingQAReportAsync(project.Id, result.Trim());
                await RefreshCurrentProjectAsync();
                await DisplayAlert("Progress QA Saved",
                    "Progress QA saved. Now use 'Copy Next Missing Task' to generate the next task.",
                    "OK");
            }
            catch (ReadOnlyDatabaseException)
            {
                await ShowReadOnlyAlertAsync();
            }
        }
    }

    private async Task CopyNextMissingTaskAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (string.IsNullOrWhiteSpace(project.ActiveMissingTitle))
        {
            await DisplayAlert("No Missing Focus", "Start a missing focus first.", "OK");
            return;
        }

        if (ToWorkflowState(project.WorkflowState) != WebsiteWorkflowState.Idle)
        {
            await DisplayAlert("Task In Progress",
                "Finish or cancel the current workflow task before generating the next missing task.",
                "OK");
            return;
        }

        // Check if the active missing focus is blocked
        try
        {
            var blocked = await _projectService.GetBlockedQAItemsAsync(project.Id);
            if (blocked.Contains(project.ActiveMissingTitle))
            {
                bool abandon = await DisplayAlert(
                    "Focus Item Is Blocked",
                    $"'{project.ActiveMissingTitle}' is in your blocked items list. It cannot be fixed by code changes.\n\nAbandon this focus?",
                    "Abandon",
                    "Cancel");

                if (abandon)
                {
                    try
                    {
                        await _projectService.ClearActiveMissingAsync(project.Id);
                        await RefreshCurrentProjectAsync();
                    }
                    catch (ReadOnlyDatabaseException) { await ShowReadOnlyAlertAsync(); }
                }
                return;
            }
        }
        catch { }

        string progressQA = !string.IsNullOrWhiteSpace(project.ActiveMissingQAReport)
            ? project.ActiveMissingQAReport
            : "(No progress QA yet — this is the first task.)";

        // Strip blocked items from progress QA so the LLM never generates plans for them
        if (progressQA != "(No progress QA yet — this is the first task.)")
        {
            try
            {
                var blocked = await _projectService.GetBlockedQAItemsAsync(project.Id);
                if (blocked.Count > 0)
                {
                    var parsed = ParseQAReport(progressQA);
                    var filtered = parsed.Where(item =>
                    {
                        var firstLine = item.Body.Split('\n')[0].Trim();
                        return !blocked.Contains(firstLine);
                    }).ToList();

                    if (filtered.Count < parsed.Count)
                    {
                        var sb = new System.Text.StringBuilder();
                        int idx = 0;
                        var grouped = filtered.GroupBy(r => r.Category)
                            .OrderBy(g => g.Key switch { "BROKEN" => 0, "ROUGH" => 1, "MISSING" => 2, _ => 3 });
                        foreach (var group in grouped)
                        {
                            foreach (var item in group)
                            {
                                string title = item.Body.Split('\n')[0].Trim();
                                sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Title = \"{EscapeQAString(title)}\";");
                                var detail = string.Join("\n", item.Body.Split('\n').Skip(1)).Trim();
                                if (!string.IsNullOrWhiteSpace(detail))
                                {
                                    detail = detail.Replace("Steps to reproduce: ", "").Trim();
                                    sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Detail = \"{EscapeQAString(detail)}\";");
                                }
                                idx++;
                            }
                        }
                        progressQA = sb.ToString();
                    }
                }
            }
            catch { }
        }

        string prompt = MissingFocusArcPromptTemplate
            .Replace("{MISSING_TITLE}", project.ActiveMissingTitle)
            .Replace("{MISSING_DETAIL}", project.ActiveMissingDetail)
            .Replace("{TASK_COUNT}", project.ActiveMissingTaskCount.ToString())
            .Replace("{PROGRESS_QA}", progressQA);

        prompt += BuildConstraintsBlock(project);

        await Clipboard.SetTextAsync(prompt);

        await DisplayAlert("Missing Task Prompt Copied",
            $"Paste into Claude/ChatGPT to get the next task toward '{project.ActiveMissingTitle}'.\n\nTask #{project.ActiveMissingTaskCount + 1}.\n\nPaste the response via Paste Task Plan as usual.",
            "OK");

        // Advance to WaitingForLLM to enter the normal workflow
        try
        {
            // Single task in missing focus mode — override batch size
            project.PendingBatchSize = 1;
            await _projectService.SaveAsync(project);

            // Store missing feature as the "picked item" so Verify Codex Output works
            var missingPickedItem = new[] { new { Category = "MISSING", Title = project.ActiveMissingTitle, Body = project.ActiveMissingDetail } };
            try
            {
                var pickedJson = System.Text.Json.JsonSerializer.Serialize(missingPickedItem);
                await _projectService.SetPendingPickedItemsAsync(project.Id, pickedJson);
            }
            catch { }

            if (await _projectService.AdvanceToWaitingForLLMAsync(project.Id))
                await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task MarkMissingDoneAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (string.IsNullOrWhiteSpace(project.ActiveMissingTitle))
        {
            await DisplayAlert("No Missing Focus", "No active missing feature to mark done.", "OK");
            return;
        }

        bool confirm = await DisplayAlert(
            "Mark Missing Done?",
            $"Mark '{project.ActiveMissingTitle}' as completed?\n\n{project.ActiveMissingTaskCount} task(s) were completed toward this feature.\n\nThis will also remove it from the stored QA report if present.",
            "Yes, Done",
            "Cancel");

        if (!confirm) return;

        // Remove from QA report
        if (!string.IsNullOrWhiteSpace(project.LatestQAReport))
        {
            var parsed = ParseQAReport(project.LatestQAReport);
            var remaining = parsed.Where(item =>
            {
                var firstLine = item.Body.Split('\n')[0].Trim();
                return !string.Equals(firstLine, project.ActiveMissingTitle, StringComparison.OrdinalIgnoreCase);
            }).ToList();

            if (remaining.Count < parsed.Count)
            {
                var sb = new System.Text.StringBuilder();
                int idx = 0;
                var grouped = remaining.GroupBy(r => r.Category).OrderBy(g => g.Key switch { "BROKEN" => 0, "ROUGH" => 1, "MISSING" => 2, _ => 3 });
                foreach (var group in grouped)
                {
                    foreach (var item in group)
                    {
                        string title = item.Body.Split('\n')[0].Trim();
                        sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Title = \"{EscapeQAString(title)}\";");
                        var detail = string.Join("\n", item.Body.Split('\n').Skip(1)).Trim();
                        if (!string.IsNullOrWhiteSpace(detail))
                        {
                            detail = detail.Replace("Steps to reproduce: ", "").Trim();
                            sb.AppendLine($"qaReport.{group.Key[0] + group.Key.Substring(1).ToLower()}[{idx}].Detail = \"{EscapeQAString(detail)}\";");
                        }
                        idx++;
                    }
                }

                try { await _projectService.SetLatestQAReportAsync(project.Id, sb.ToString()); } catch { }
            }
        }

        string completionMessage = $"'{project.ActiveMissingTitle}' marked as done after {project.ActiveMissingTaskCount} task(s).";

        try
        {
            await _projectService.ClearActiveMissingAsync(project.Id);
            await RefreshCurrentProjectAsync();
            await DisplayAlert("Missing Feature Done!", completionMessage, "OK");
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
    }

    private async Task AbandonMissingFocusAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        if (string.IsNullOrWhiteSpace(project.ActiveMissingTitle))
        {
            await DisplayAlert("No Missing Focus", "No active missing feature to abandon.", "OK");
            return;
        }

        bool confirm = await DisplayAlert(
            "Abandon Missing Focus?",
            $"Stop working on '{project.ActiveMissingTitle}'?\n\n{project.ActiveMissingTaskCount} task(s) completed so far.\n\nThe feature will remain in the QA report for future picks.",
            "Abandon",
            "Cancel");

        if (!confirm) return;

        try
        {
            await _projectService.ClearActiveMissingAsync(project.Id);
            await RefreshCurrentProjectAsync();
        }
        catch (ReadOnlyDatabaseException)
        {
            await ShowReadOnlyAlertAsync();
        }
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

    private async Task PasteCommitStatementAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        string? clipText = null;
        try { clipText = await Clipboard.GetTextAsync(); } catch { }

        if (string.IsNullOrWhiteSpace(clipText))
        {
            await DisplayAlert("Empty Clipboard", "No text found on clipboard.", "OK");
            return;
        }

        // Show the text for confirmation, allow editing
        var statement = await DisplayPromptAsync(
            "Paste Commit Statement",
            "Edit if needed. This will be stored with today's date.",
            "Save",
            "Cancel",
            initialValue: clipText.Trim().Replace("\r", "").Replace("\n", " "),
            maxLength: 2000);

        if (string.IsNullOrWhiteSpace(statement))
            return;

        try
        {
            if (await _projectService.PrependCommitStatementAsync(project.Id, statement))
                await DisplayAlert("Saved", "Commit statement logged.", "OK");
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

    private async Task ExportStuckAnalysisAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null)
            return;

        var taskLines = (project.CompletedTaskTitles ?? "")
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var commitLines = (project.CommitStatements ?? "")
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        if (taskLines.Count == 0 && commitLines.Count == 0)
        {
            await DisplayAlert("Nothing to Export", "No tasks or commits logged yet.", "OK");
            return;
        }

        // Merge and interleave by date descending
        var merged = new List<(DateTime Date, string Type, string Text)>();

        foreach (var line in taskLines)
        {
            var parsed = TryParseDatedLine(line);
            merged.Add((parsed.Date, "TASK", parsed.Text));
        }

        foreach (var line in commitLines)
        {
            var parsed = TryParseDatedLine(line);
            merged.Add((parsed.Date, "COMMIT", parsed.Text));
        }

        // Stable sort: newest first, within same date preserve original order
        merged = merged
            .Select((item, idx) => (item, idx))
            .OrderByDescending(x => x.item.Date)
            .ThenBy(x => x.idx)
            .Select(x => x.item)
            .ToList();

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("You are analyzing a software development workflow for signs of being stuck.");
        sb.AppendLine("Below is an interleaved timeline of TASK completions (website building QA tasks) and COMMIT statements (actual code changes to the Website Builder page itself — the orchestration tool).");
        sb.AppendLine();
        sb.AppendLine("CRITICAL: A COMMIT entry means the development tooling itself was changed. When you see a COMMIT, the workflow may have been unblocked or restructured. Do NOT treat tasks before and after a tooling COMMIT as part of the same stuck pattern. Evaluate each segment between COMMITs independently.");
        sb.AppendLine();
        sb.AppendLine($"PROJECT: {project.Title}");
        sb.AppendLine($"PROGRESS: {project.TaskCount} of {project.TaskTarget} tasks completed");
        sb.AppendLine();

        var vision = GetProjectVisionContext(project);
        sb.AppendLine("VISION:");
        sb.AppendLine(vision);
        sb.AppendLine();

        sb.AppendLine("TIMELINE (newest first):");
        sb.AppendLine("─────────────────────────────────────────");

        foreach (var entry in merged)
        {
            var dateStr = entry.Date == DateTime.MinValue ? "????" : entry.Date.ToString("yyyy-MM-dd");
            sb.AppendLine($"[{entry.Type}] {dateStr}: {entry.Text}");
        }

        sb.AppendLine("─────────────────────────────────────────");
        sb.AppendLine();
        sb.AppendLine("ANALYSIS REQUEST:");
        sb.AppendLine("1. Identify any repeated patterns suggesting the workflow is stuck (same items appearing across multiple tasks, recurring failures, circular fixes).");
        sb.AppendLine("2. For each stuck pattern found, note whether a COMMIT entry after it may have resolved it.");
        sb.AppendLine("3. Rate current stuck risk: LOW / MEDIUM / HIGH with explanation.");
        sb.AppendLine("4. If stuck, suggest what category of change (tooling commit vs QA task vs architecture) is most likely to unblock progress.");
        sb.AppendLine();
        sb.AppendLine("RESPONSE FORMAT:");
        sb.AppendLine("After your analysis, output a JSON block wrapped in ```json fences with EXACTLY this shape:");
        sb.AppendLine("```json");
        sb.AppendLine("{");
        sb.AppendLine("  \"Rating\": \"LOW|MEDIUM|HIGH\",");
        sb.AppendLine("  \"Summary\": \"One or two sentence summary of current workflow health.\",");
        sb.AppendLine("  \"Patterns\": [");
        sb.AppendLine("    { \"Name\": \"Short pattern name\", \"Status\": \"ACTIVE|RESOLVED|EMERGING\", \"Detail\": \"Brief explanation\" }");
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        sb.AppendLine("```");

        try
        {
            await Clipboard.SetTextAsync(sb.ToString());
            await DisplayAlert("Copied", $"Stuck analysis prompt copied.\n{taskLines.Count} tasks + {commitLines.Count} commits merged.", "OK");
        }
        catch
        {
            await DisplayAlert("Error", "Could not copy to clipboard.", "OK");
        }
    }

    private async Task PasteStuckAnalysisAsync()
    {
        var project = await GetCurrentProjectOrAlertAsync();
        if (project == null) return;

        var tcs = new TaskCompletionSource<string?>();
        var overlay = (new Grid { }).ThemeColor(Grid.BackgroundColorProperty, ThemeKey.Overlay);
        var editor = (new Editor
        {
            AutoSize = EditorAutoSizeOption.Disabled,
            HeightRequest = 250,
            Placeholder = "Paste the LLM stuck analysis response here...",
            FontSize = 13
        }).ThemeColor(Editor.BackgroundColorProperty, ThemeKey.InputBackground).ThemeColor(Editor.TextColorProperty, ThemeKey.InputText).ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.CardText3);
        var applyBtn = (new Button
        {
            Text = "Apply Analysis",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.HighlightVioletText).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        var cancelBtn = (new Button
        {
            Text = "Cancel",
            CornerRadius = 8
        }).ThemeColor(Button.BackgroundColorProperty, ThemeKey.DisabledButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        applyBtn.Clicked += (_, _) =>
        {
            if (Content is Grid grid) grid.Children.Remove(overlay);
            tcs.TrySetResult(editor.Text);
        };
        cancelBtn.Clicked += (_, _) =>
        {
            if (Content is Grid grid) grid.Children.Remove(overlay);
            tcs.TrySetResult(null);
        };

        var buttonRow = new HorizontalStackLayout { Spacing = 8, HorizontalOptions = LayoutOptions.End };
        buttonRow.Children.Add(cancelBtn);
        buttonRow.Children.Add(applyBtn);
        var cardContent = new VerticalStackLayout { Spacing = 10 };
        cardContent.Children.Add((new Label
        {
            Text = "Paste Stuck Analysis Result",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText1));
        cardContent.Children.Add((new Label
        {
            Text = "Paste the full LLM response. Bannister will parse the JSON block and update the stuck risk display.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        cardContent.Children.Add(editor);
        cardContent.Children.Add(buttonRow);

        var card = (new Frame
        {
            CornerRadius = 12,
            Padding = 20,
            MaximumWidthRequest = 600,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(16, 0),
            Content = cardContent
        }).ThemeColor(Microsoft.Maui.Controls.Frame.BackgroundColorProperty, ThemeKey.CardBackground);
        overlay.Children.Add(card);
        if (Content is Grid mainGrid)
            mainGrid.Children.Add(overlay);
        else
        {
            await DisplayAlert("Error", "Unable to open the analysis editor.", "OK");
            return;
        }

        var pastedText = await tcs.Task;
        if (string.IsNullOrWhiteSpace(pastedText)) return;

        // Extract JSON from markdown fences or raw JSON
        string json = pastedText.Trim();
        var fenceMatch = System.Text.RegularExpressions.Regex.Match(
            json,
            @"```json\s*\n([\s\S]*?)\n\s*```",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (fenceMatch.Success)
            json = fenceMatch.Groups[1].Value.Trim();

        // Validate it parses
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Must have Rating
            if (!root.TryGetProperty("Rating", out var ratingProp))
            {
                await DisplayAlert("Invalid Format", "JSON must contain a Rating field (LOW/MEDIUM/HIGH).", "OK");
                return;
            }

            var rating = ratingProp.GetString()?.ToUpperInvariant() ?? "";
            if (rating != "LOW" && rating != "MEDIUM" && rating != "HIGH")
            {
                await DisplayAlert("Invalid Rating", $"Rating must be LOW, MEDIUM, or HIGH. Got: {rating}", "OK");
                return;
            }
        }
        catch (System.Text.Json.JsonException ex)
        {
            await DisplayAlert("Parse Error", $"Could not parse JSON:\n{ex.Message}", "OK");
            return;
        }

        // Stamp UpdatedAt
        try
        {
            var obj = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(json);
            if (obj != null)
            {
                obj["UpdatedAt"] = DateTime.UtcNow.ToString("o");
                json = System.Text.Json.JsonSerializer.Serialize(obj);
            }
        }
        catch { }

        try
        {
            if (await _projectService.SetStuckAnalysisAsync(project.Id, json))
            {
                await RefreshCurrentProjectAsync();
                RefreshStuckDisplay(json);
                await DisplayAlert("Saved", "Stuck analysis updated.", "OK");
            }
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

    private static (DateTime Date, string Text) TryParseDatedLine(string line)
    {
        // Expected format: "yyyy-MM-dd: text"
        if (line.Length >= 11 && line[4] == '-' && line[7] == '-' && line[10] == ':')
        {
            var dateStr = line[..10];
            var text = line.Length > 12 ? line[12..].Trim() : "";
            if (DateTime.TryParseExact(dateStr, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var d))
                return (d, text);
        }
        return (DateTime.MinValue, line);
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
