using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Bannister.Services;
using Bannister.Models;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Layouts;

namespace Bannister.Views;

[QueryProperty(nameof(GameId), "gameId")]
[QueryProperty(nameof(PrefillName), "prefillName")]
[QueryProperty(nameof(PrefillImageOnlyStr), "prefillImageOnly")]
[QueryProperty(nameof(PrefillLevel), "prefillLevel")]
[QueryProperty(nameof(PrefillImage), "prefillImage")]
[QueryProperty(nameof(PrefillCategory), "prefillCategory")]
[QueryProperty(nameof(IsNegativeStr), "isNegative")]
[QueryProperty(nameof(NoHabitTargetStr), "noHabitTarget")]
[QueryProperty(nameof(PrefillStartDate), "prefillStartDate")]
[QueryProperty(nameof(PrefillEndDate), "prefillEndDate")]
[QueryProperty(nameof(PrefillStreakTrackedStr), "prefillStreakTracked")]
[QueryProperty(nameof(PrefillStreakTargetDays), "prefillStreakTargetDays")]
public class ActivityCreationPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly ActivityService _activities;
    private readonly GameService _games;
    private readonly PrivacyModeService _privacyMode;
    private readonly StreakService? _streaks;

    private string _gameId = "";
    private string? _selectedImageFilename = null;
    private bool _copiedImageNeedsRename;
    private List<string> _categories = new();
    private int _selectedVisibility = 0; // default Private
    
    // For modal usage - returns created activity
    private TaskCompletionSource<Activity?>? _modalTcs;
    private bool _isModalMode = false;
    private bool _isImageOnly = false;
    private bool _prefillIsImageOnly = false;

    // UI Controls
    private Editor txtName;
    private ContentView? _nameRevealHost;
    private Button? _nameEditButton;
    private Editor _descriptionEditor;
    private bool _saving;
    private bool _closingModal;
    private Editor entryCategory;
    private CollectionView categorySuggestions;
    private Editor txtMeaningful;
    private Switch switchCustomExp;
    private VerticalStackLayout customExpSection;
    private Label lblExpPreview;
    private Label lblPercentPreview;
    private int _previewGameLevel = 1;
    private Picker pickerRewardType;
    private VerticalStackLayout fixedExpSection;
    private VerticalStackLayout percentExpSection;
    private Entry txtPercentOfLevel;
    private Entry txtPercentCutoff;
    private Editor txtFixedExp;
    private Editor txtStopContributing;
    private Button sameAsMeaningfulButton;
    private CheckBox chkStartDate;
    private DatePicker dateStart;
    private TimePicker timeStart;
    private CheckBox chkEndDate;
    private DatePicker dateEnd;
    private TimePicker timeEnd;
    private Button btnPickImage;
    private Image imgPreview;
    private CheckBox imageOnlyCheck;
    private CheckBox chkStreakTracked;
    private Entry txtStreakTargetDays;
    private Entry txtStreakTotalDaysCap = null!;
    private Entry txtStreakCapReachedNote = null!;
    private CheckBox chkIsPossible;
    private CheckBox chkIsToBeTested;
    private Entry txtManualPriority;
    private CheckBox chkShowTimesCompleted;
    private CheckBox chkIsZeroCount;
    private CheckBox chkShowStreakAsDaysSinceStarted;
    private CheckBox chkNoHabitTarget;
    private CheckBox chkHasHabitTarget;
    private DatePicker dateHabitTarget;
    
    // Display days selector
    private DisplayDaysSelector _displayDaysSelector;

    public string GameId
    {
        get => _gameId;
        set
        {
            _gameId = value;
            OnPropertyChanged();
        }
    }

    // Query property setters for Shell navigation
    public string? PrefillName
    {
        get => _prefillName;
        set => _prefillName = Uri.UnescapeDataString(value ?? "");
    }

    public string PrefillImageOnlyStr
    {
        get => _prefillIsImageOnly ? "true" : "false";
        set => _prefillIsImageOnly = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    public string? PrefillLevel
    {
        get => _prefillLevel;
        set => _prefillLevel = value;
    }

    public string? PrefillImage
    {
        get => _prefillImage;
        set => _prefillImage = Uri.UnescapeDataString(value ?? "");
    }

    public string? PrefillCategory
    {
        get => _prefillCategory;
        set => _prefillCategory = Uri.UnescapeDataString(value ?? "");
    }

    public string? IsNegativeStr
    {
        get => _isNegative ? "true" : "false";
        set => _isNegative = value?.ToLower() == "true";
    }

    public string? NoHabitTargetStr
    {
        get => _noHabitTarget ? "true" : "false";
        set => _noHabitTarget = value?.ToLower() == "true";
    }

    public string? PrefillStartDate
    {
        get => _prefillStartDate?.ToString("o");
        set
        {
            if (!string.IsNullOrEmpty(value) && DateTime.TryParse(value, out var dt))
                _prefillStartDate = dt;
        }
    }

    public string? PrefillEndDate
    {
        get => _prefillEndDate?.ToString("o");
        set
        {
            if (!string.IsNullOrEmpty(value) && DateTime.TryParse(value, out var dt))
                _prefillEndDate = dt;
        }
    }

    public string? PrefillStreakTrackedStr
    {
        get => _prefillStreakTracked ? "true" : "false";
        set => _prefillStreakTracked = value?.ToLowerInvariant() == "true";
    }

    public string? PrefillStreakTargetDays
    {
        get => _prefillStreakTargetDays?.ToString();
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && int.TryParse(value, out var days) && days > 0)
                _prefillStreakTargetDays = days;
        }
    }

    public ActivityCreationPage(
        AuthService auth,
        ActivityService activities,
        GameService games,
        PrivacyModeService privacyMode)
    {
        _auth = auth;
        _activities = activities;
        _games = games;
        _privacyMode = privacyMode;

        var currentMode = _privacyMode.GetDisplayMode(
            _auth.CurrentUsername);
        _selectedVisibility = currentMode switch
        {
            ActivityDisplayMode.PrivateOnly => 0,
            ActivityDisplayMode.PublicOnly => 1,
            _ => 1 // All mode defaults to Public
        };
        
        // Try to get StreakService from DI
        _streaks = Application.Current?.Handler?.MauiContext?.Services.GetService<StreakService>();
        
        Title = "Add Activity";
        BuildUI();
    }

    /// <summary>
    /// Opens the page as a modal and returns the created activity (or null if cancelled)
    /// </summary>
    public static async Task<Activity?> CreateActivityModalAsync(
        INavigation navigation, 
        AuthService auth, 
        ActivityService activities, 
        GameService games,
        string gameId,
        string? prefillName = null,
        string? prefillLevel = null,
        string? prefillImage = null,
        string? prefillCategory = null,
        bool isNegative = false,
        bool noHabitTarget = false,
        DateTime? prefillStartDate = null,
        DateTime? prefillEndDate = null,
        bool prefillStreakTracked = false,
        int? prefillStreakTargetDays = null,
        string? prefillRewardType = null,
        string? prefillPercent = null,
        bool prefillIsImageOnly = false,
        string? prefillDescription = null)
    {
        var privacyMode = Application.Current?.Handler?.MauiContext?
            .Services.GetService<PrivacyModeService>()
            ?? throw new InvalidOperationException(
                "PrivacyModeService is not available.");
        var page = new ActivityCreationPage(
            auth, activities, games, privacyMode);
        page._isModalMode = true;
        page._modalTcs = new TaskCompletionSource<Activity?>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.GameId = gameId;
        page._prefillName = prefillName;
        page._prefillLevel = prefillLevel;
        page._prefillImage = prefillImage;
        page._prefillCategory = prefillCategory;
        page._isNegative = isNegative;
        page._noHabitTarget = noHabitTarget;
        page._prefillStartDate = prefillStartDate;
        page._prefillEndDate = prefillEndDate;
        page._prefillStreakTracked = prefillStreakTracked;
        page._prefillStreakTargetDays = prefillStreakTargetDays;
        page._prefillRewardType = prefillRewardType;
        page._prefillPercent = prefillPercent;
        page._prefillIsImageOnly = prefillIsImageOnly;
        
        if (!string.IsNullOrWhiteSpace(prefillDescription))
        {
            page._descriptionEditor.Text = prefillDescription;
            page._descriptionEditor.IsVisible = true;
        }
        var cancel = new ToolbarItem { Text = "Cancel" };
        cancel.Clicked += async (_, _) => await page.CancelModalAsync();
        page.ToolbarItems.Add(cancel);
        await navigation.PushModalAsync(new NavigationPage(page));
        return await page._modalTcs.Task;
    }
    
    // Prefill storage
    private string? _prefillName;
    private string? _prefillLevel;
    private string? _prefillImage;
    private string? _prefillCategory;
    private string? _prefillRewardType;
    private string? _prefillPercent;
    private bool _isNegative;
    private bool _noHabitTarget;
    private DateTime? _prefillStartDate;
    private DateTime? _prefillEndDate;
    private bool _prefillStreakTracked;
    private int? _prefillStreakTargetDays;
    private bool _prefillApplied = false;
    private Action? _updateVisBtns;

    private void UpdateVisBtns() => _updateVisBtns?.Invoke();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _selectedVisibility = 0;
        UpdateVisBtns();

        try
        {
            // Apply prefill if set
            if (!_prefillApplied)
            {
                if (!string.IsNullOrEmpty(_prefillName))
                    txtName.Text = _prefillName;
                if (_prefillIsImageOnly && !string.IsNullOrWhiteSpace(_prefillName))
                {
                    txtName.IsVisible = false;
                    if (_nameRevealHost != null)
                    {
                        _nameRevealHost.IsVisible = true;
                        _nameRevealHost.Content = ActivityNameView.Create(this, new Activity
                        {
                            Name = _prefillName,
                            IsImageOnly = true,
                            ImagePath = _prefillImage ?? ""
                        });
                    }
                    if (_nameEditButton != null) _nameEditButton.IsVisible = true;
                }
                
                if (!string.IsNullOrEmpty(_prefillLevel) && int.TryParse(_prefillLevel, out int level))
                {
                    txtMeaningful.Text = Math.Clamp(Math.Abs(level), 1, 100).ToString();
                    if (_isNegative)
                    {
                        switchCustomExp.IsToggled = true;
                        txtFixedExp.Text = (-Math.Abs(level * 2)).ToString();
                    }
                }
                
                if (!string.IsNullOrEmpty(_prefillCategory))
                    entryCategory.Text = _prefillCategory;
                else if (_isNegative)
                {
                    entryCategory.Text = "Negative";
                    if (string.IsNullOrWhiteSpace(_prefillLevel))
                    {
                        switchCustomExp.IsToggled = true;
                        txtFixedExp.Text = "-40";
                    }
                }
                
                if (!string.IsNullOrEmpty(_prefillImage))
                {
                    _selectedImageFilename = _prefillImage;
                    string fullPath = Path.Combine(GetImagesFolderPath(), _prefillImage);
                    if (File.Exists(fullPath))
                    {
                        imgPreview.Source = ImageSource.FromFile(fullPath);
                        imgPreview.IsVisible = true;
                    }
                }
                
                // Set "no habit target" checkbox
                if (_noHabitTarget || _isNegative)
                {
                    chkNoHabitTarget.IsChecked = true;
                }

                if (_prefillStreakTracked)
                {
                    chkStreakTracked.IsChecked = true;
                    txtStreakTargetDays.IsEnabled = true;
                    txtStreakTotalDaysCap.IsEnabled = true;
                    txtStreakCapReachedNote.IsEnabled = true;
                    if (_prefillStreakTargetDays.HasValue)
                        txtStreakTargetDays.Text = _prefillStreakTargetDays.Value.ToString();
                }
                
                // Set start date if prefilled
                if (_prefillStartDate.HasValue)
                {
                    chkStartDate.IsChecked = true;
                    dateStart.Date = _prefillStartDate.Value.Date;
                    timeStart.Time = _prefillStartDate.Value.TimeOfDay;
                }
                
                // Set end date if prefilled
                if (_prefillEndDate.HasValue)
                {
                    chkEndDate.IsChecked = true;
                    dateEnd.Date = _prefillEndDate.Value.Date;
                    timeEnd.Time = _prefillEndDate.Value.TimeOfDay;
                }

                if (string.Equals(_prefillRewardType,
                    "PercentOfLevel",
                    StringComparison.OrdinalIgnoreCase))
                {
                    pickerRewardType.SelectedIndex = 1;
                }
                if (!string.IsNullOrWhiteSpace(_prefillPercent))
                    txtPercentOfLevel.Text = _prefillPercent;

                var creationGame = await _games.GetGameAsync(_auth.CurrentUsername, GameId);
                if (_prefillIsImageOnly || ActivityService.UseImageOnlyDefault(creationGame))
                {
                    _isImageOnly = true;
                    imageOnlyCheck.IsChecked = true;
                }
                
                _prefillApplied = true;
            }

            // Load existing categories
            var existingActivities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, GameId);
            var expService = Handler?.MauiContext?.Services.GetService<ExpService>();
            if (expService != null)
                _previewGameLevel = (await expService.GetProgressAsync(_auth.CurrentUsername, GameId)).level;
            UpdateExpPreview();
            _categories = existingActivities
                .Where(a => !a.IsStreakContainer)
                .Select(a => a.Category ?? "Misc")
                .Distinct()
                .OrderBy(c => c)
                .ToList();

            // Ensure Misc and Negative are always in the list
            if (!_categories.Contains("Misc"))
                _categories.Insert(0, "Misc");
            if (!_categories.Contains("Negative"))
                _categories.Add("Negative");

            // Set up category suggestions
            categorySuggestions.ItemsSource = _categories;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error loading categories: {ex.Message}");
        }
    }

    private void BuildUI()
    {
        var scrollView = new ScrollView();
        var mainStack = new VerticalStackLayout
        {
            Padding = 20,
            Spacing = 16
        };

        // Activity Name
        mainStack.Children.Add((new Label
        {
            Text = "Activity Name",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        _nameRevealHost = new ContentView { IsVisible = false };
        mainStack.Children.Add(_nameRevealHost);
        _nameEditButton = (new Button { Text = "Edit name", IsVisible = false })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        _nameEditButton.Clicked += (_, _) =>
        {
            txtName.IsVisible = !txtName.IsVisible;
            _nameEditButton.Text = txtName.IsVisible ? "Hide name editor" : "Edit name";
        };
        mainStack.Children.Add(_nameEditButton);
        txtName = new Editor
        {
            Placeholder = "Enter activity name",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 54
        };
        txtName.ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        mainStack.Children.Add(txtName);
        _descriptionEditor = (new Editor { Placeholder = "Description", IsVisible = false, AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        mainStack.Children.Add(_descriptionEditor);

        // Category with suggestions
        mainStack.Children.Add((new Label
        {
            Text = "Category (type new or select existing)",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        entryCategory = new Editor
        {
            Placeholder = "Type category name",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 54
        };
        entryCategory.ThemeColor(Editor.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        entryCategory.TextChanged += OnCategoryTextChanged;
        mainStack.Children.Add(entryCategory);

        // Category suggestions
        categorySuggestions = new CollectionView
        {
            HeightRequest = 80,
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new DataTemplate(() =>
            {
                var label = (new Label
                {
                    Padding = new Thickness(8, 4)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightIndigoText, ThemeKey.PageText1);
                label.SetBinding(Label.TextProperty, ".");
                return label;
            })
        };
        categorySuggestions.SelectionChanged += OnCategorySuggestionSelected;
        mainStack.Children.Add(categorySuggestions);

        // ── Visibility ────────────────────────────────────────
        var visSection = new VerticalStackLayout { Spacing = 6 };
        visSection.Children.Add((new Label
        {
            Text = "Visibility",
            FontSize = 14,
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        visSection.Children.Add((new Label
        {
            Text = "Controls which display mode shows this activity.",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        var visRow = new HorizontalStackLayout { Spacing = 8 };

        Button MakeVisBtn(string text, int vis, ThemeKey activeHex)
        {
            bool isActive = _selectedVisibility == vis;
            var btn = (new Button
            {
                Text = text,
                FontSize = 12,
                HeightRequest = 34,
                CornerRadius = 6,
                Padding = new Thickness(12, 0)
            }).ThemeColor(VisualElement.BackgroundColorProperty, isActive ? activeHex : ThemeKey.NeutralButtonBackground).ThemeColor(Button.TextColorProperty, isActive ? ThemeKey.ButtonPrimaryText : ThemeKey.NeutralButtonText);
            return btn;
        }

        var pubBtn = MakeVisBtn(" Public", 1, ThemeKey.InfoText);
        var privBtn = MakeVisBtn(" Private", 0, ThemeKey.HighlightVioletText);
        var bothBtn = MakeVisBtn(" Both", 2, ThemeKey.SuccessText);

        void UpdateVisBtns()
        {
            pubBtn.ThemeColor(VisualElement.BackgroundColorProperty, _selectedVisibility == 1 ? ThemeKey.ButtonPrimaryBackground : ThemeKey.NeutralButtonBackground);
            pubBtn.ThemeColor(Button.TextColorProperty, _selectedVisibility == 1 ? ThemeKey.ButtonPrimaryText : ThemeKey.NeutralButtonText);

            privBtn.ThemeColor(VisualElement.BackgroundColorProperty, _selectedVisibility == 0 ? ThemeKey.HighlightVioletText : ThemeKey.NeutralButtonBackground);
            privBtn.ThemeColor(Button.TextColorProperty, _selectedVisibility == 0 ? ThemeKey.ButtonPrimaryText : ThemeKey.NeutralButtonText);

            bothBtn.ThemeColor(VisualElement.BackgroundColorProperty, _selectedVisibility == 2 ? ThemeKey.SuccessButtonBackground : ThemeKey.NeutralButtonBackground);
            bothBtn.ThemeColor(Button.TextColorProperty, _selectedVisibility == 2 ? ThemeKey.ButtonPrimaryText : ThemeKey.NeutralButtonText);
        }

        _updateVisBtns = UpdateVisBtns;

        pubBtn.Clicked += (_, _) =>
        {
            _selectedVisibility = 1;
            UpdateVisBtns();
        };
        privBtn.Clicked += (_, _) =>
        {
            _selectedVisibility = 0;
            UpdateVisBtns();
        };
        bothBtn.Clicked += (_, _) =>
        {
            _selectedVisibility = 2;
            UpdateVisBtns();
        };

        UpdateVisBtns();
        visRow.Children.Add(pubBtn);
        visRow.Children.Add(privBtn);
        visRow.Children.Add(bothBtn);
        visSection.Children.Add(visRow);
        mainStack.Children.Add(visSection);

        // ── Image Only ───────────────────────────────────────
        var imageOnlyRow = new HorizontalStackLayout
        {
            Spacing = 10,
            Margin = new Thickness(0, 4, 0, 0)
        };
        imageOnlyCheck = (new CheckBox
        {
            IsChecked = false
        }).ThemeColor(CheckBox.ColorProperty, ThemeKey.InfoText);
        imageOnlyCheck.CheckedChanged += (_, e) =>
        {
            _isImageOnly = e.Value;
        };
        imageOnlyRow.Children.Add(imageOnlyCheck);
        imageOnlyRow.Children.Add((new Label
        {
            Text = " Image Only mode\n" +
                   "(hides activity name in UI, " +
                   "copies name to Notes " +
                   "as private label)",
            FontSize = 13,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText1, ThemeKey.PageText1));
        mainStack.Children.Add(imageOnlyRow);

        // Reward Type Picker
        mainStack.Children.Add((new Label
        {
            Text = "Reward Type",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        pickerRewardType = new Picker
        {
            Title = "Select reward type",
            ItemsSource = new List<string>
            {
                "Fixed EXP per completion",
                "Percent of current level"
            },
            SelectedIndex = 0
        };
        pickerRewardType.SelectedIndexChanged += OnRewardTypeChanged;
        mainStack.Children.Add(pickerRewardType);

        // Fixed EXP Section (default visible)
        fixedExpSection = new VerticalStackLayout { Spacing = 8 };

        fixedExpSection.Children.Add((new Label { Text = "Meaningful until level (1–100)", FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        fixedExpSection.Children.Add((new Label { Text = "How long this activity develops you. This does not automatically stop EXP." })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
        txtMeaningful = (new Editor { Text = "20", Keyboard = Keyboard.Numeric, WidthRequest = 100,
            AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        txtMeaningful.TextChanged += (_, _) => UpdateExpPreview();
        fixedExpSection.Children.Add(txtMeaningful);
        lblExpPreview = (new Label { Text = "→ Each completion gives +40 EXP" })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
        fixedExpSection.Children.Add(lblExpPreview);
        var customRow = new HorizontalStackLayout { Spacing = 8 };
        switchCustomExp = new Switch();
        switchCustomExp.Toggled += (_, _) => { customExpSection.IsVisible = switchCustomExp.IsToggled; UpdateExpPreview(); };
        customRow.Children.Add(switchCustomExp);
        customRow.Children.Add((new Label { Text = "EXP per completion: Set explicitly (off = Derived from level, level × 2)", VerticalOptions = LayoutOptions.Center })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        fixedExpSection.Children.Add(customRow);
        customExpSection = new VerticalStackLayout { IsVisible = false };
        txtFixedExp = (new Editor { Text = "40", Keyboard = Keyboard.Numeric,
            AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground);
        txtFixedExp.TextChanged += (_, _) => UpdateExpPreview();
        customExpSection.Children.Add(txtFixedExp);
        fixedExpSection.Children.Add(customExpSection);
        mainStack.Children.Add(fixedExpSection);

        // Percent of Level Section (hidden by default)
        percentExpSection = new VerticalStackLayout { Spacing = 8, IsVisible = false };

        percentExpSection.Children.Add((new Label
        {
            Text = "Percent of current level's EXP",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        var percentStack = new HorizontalStackLayout { Spacing = 8 };

        txtPercentOfLevel = new Entry
        {
            Placeholder = "1",
            Text = "1",
            Keyboard = Keyboard.Numeric,
            WidthRequest = 100
        };
        txtPercentOfLevel.TextChanged += (_, _) => UpdateExpPreview();
        percentStack.Children.Add(txtPercentOfLevel);

        percentStack.Children.Add((new Label
        {
            Text = "% (e.g., 1 = 1% of level span)",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));

        percentExpSection.Children.Add(percentStack);

        // Cutoff level
        percentExpSection.Children.Add((new Label
        {
            Text = "Stop scaling at level (1-100)",
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        var cutoffStack = new HorizontalStackLayout { Spacing = 8 };

        txtPercentCutoff = new Entry
        {
            Placeholder = "100",
            Text = "100",
            Keyboard = Keyboard.Numeric,
            WidthRequest = 100
        };
        txtPercentCutoff.TextChanged += (_, _) => UpdateExpPreview();
        cutoffStack.Children.Add(txtPercentCutoff);

        cutoffStack.Children.Add((new Label
        {
            Text = "(after this level, EXP stays fixed)",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText2));

        percentExpSection.Children.Add(cutoffStack);
        lblPercentPreview = (new Label { Text = "" }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1);
        percentExpSection.Children.Add(lblPercentPreview);

        percentExpSection.Children.Add((new Label
        {
            Text = "💡 EXP scales with your level until cutoff, then stays fixed",
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.SuccessButtonBackground, ThemeKey.PageText3));

        mainStack.Children.Add(percentExpSection);

        mainStack.Children.Add((new Label { Text = "Stops giving EXP at level (optional, 1–100)", FontAttributes = FontAttributes.Bold })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        txtStopContributing = (new Editor { Placeholder = "Empty = no limit", Keyboard = Keyboard.Numeric,
            AutoSize = EditorAutoSizeOption.TextChanges })
            .ThemeColor(InputView.TextColorProperty, ThemeKey.InputText)
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.InputBackground)
            .ThemeColor(Editor.PlaceholderColorProperty, ThemeKey.InputText);
        txtStopContributing.TextChanged += (_, _) => UpdateExpPreview();
        mainStack.Children.Add(txtStopContributing);
        sameAsMeaningfulButton = (new Button { Text = "Same as meaningful level" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        sameAsMeaningfulButton.Clicked += (_, _) => txtStopContributing.Text = (txtMeaningful.Text ?? "").ReplaceLineEndings("\n").Trim();
        mainStack.Children.Add(sameAsMeaningfulButton);
        mainStack.Children.Add((new Label { Text = "From this game level on, completions still count but give 0 EXP." })
            .ThemeColor(Label.TextColorProperty, ThemeKey.PageText2));
        var recommendExp = (new Button { Text = "Recommend EXP" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        recommendExp.Clicked += async (_, _) => await ActivityExpRecommendationFlow.CopyAsync(this, GameId,
            BuildExpRecommendationDraft());
        var pasteExp = (new Button { Text = "Paste recommendation" })
            .ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralButtonBackground)
            .ThemeColor(Button.TextColorProperty, ThemeKey.NeutralButtonText);
        pasteExp.Clicked += async (_, _) => await ActivityExpRecommendationFlow.PasteAsync(this,
            GameId, _auth.CurrentUsername, BuildExpRecommendationDraft, FillExpRecommendation);
        mainStack.Children.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Children = { recommendExp, pasteExp } });

        // Schedule Section
        mainStack.Children.Add((new Label
        {
            Text = "Schedule (optional)",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        // Start Date
        var startDateStack = new HorizontalStackLayout { Spacing = 8 };

        chkStartDate = new CheckBox();
        chkStartDate.CheckedChanged += (s, e) =>
        {
            dateStart.IsEnabled = e.Value;
            timeStart.IsEnabled = e.Value;
        };
        startDateStack.Children.Add(chkStartDate);

        startDateStack.Children.Add((new Label
        {
            Text = "Start Date:",
            VerticalOptions = LayoutOptions.Center,
            WidthRequest = 100
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        dateStart = new DatePicker
        {
            Date = DateTime.Today,
            IsEnabled = false
        };
        startDateStack.Children.Add(dateStart);

        timeStart = new TimePicker
        {
            Time = DateTime.Now.TimeOfDay,
            IsEnabled = false
        };
        startDateStack.Children.Add(timeStart);

        mainStack.Children.Add(startDateStack);

        // End Date
        var endDateStack = new HorizontalStackLayout { Spacing = 8 };

        chkEndDate = new CheckBox();
        chkEndDate.CheckedChanged += (s, e) =>
        {
            dateEnd.IsEnabled = e.Value;
            timeEnd.IsEnabled = e.Value;
        };
        endDateStack.Children.Add(chkEndDate);

        endDateStack.Children.Add((new Label
        {
            Text = "End Date:",
            VerticalOptions = LayoutOptions.Center,
            WidthRequest = 100
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        dateEnd = new DatePicker
        {
            Date = DateTime.Today,
            IsEnabled = false
        };
        endDateStack.Children.Add(dateEnd);

        timeEnd = new TimePicker
        {
            Time = DateTime.Now.TimeOfDay,
            IsEnabled = false
        };
        endDateStack.Children.Add(timeEnd);

        mainStack.Children.Add(endDateStack);

        // Quick add buttons
        mainStack.Children.Add((new Label
        {
            Text = "Quick add to end date:",
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        var quickAddGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto }
            },
            ColumnSpacing = 8,
            RowSpacing = 8
        };

        AddQuickButton(quickAddGrid, "+1 day", 1, 0, 0);
        AddQuickButton(quickAddGrid, "+7 days", 7, 1, 0);
        AddQuickButton(quickAddGrid, "+30 days", 30, 2, 0);
        AddQuickButton(quickAddGrid, "+90 days", 90, 3, 0);
        AddQuickButton(quickAddGrid, "+180 days", 180, 4, 0);
        AddQuickButton(quickAddGrid, "+1 year", 365, 0, 1);

        mainStack.Children.Add(quickAddGrid);

        // Streak Tracking
        var streakSection = new VerticalStackLayout { Spacing = 8 };
        streakSection.Children.Add((new Label
        {
            Text = "Streak Tracking",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        
        var streakRow = new HorizontalStackLayout { Spacing = 12 };
        chkStreakTracked = new CheckBox();
        chkStreakTracked.CheckedChanged += (s, e) =>
        {
            txtStreakTargetDays.IsEnabled = e.Value;
            txtStreakTotalDaysCap.IsEnabled = e.Value;
            txtStreakCapReachedNote.IsEnabled = e.Value;
        };
        streakRow.Children.Add(chkStreakTracked);
        streakRow.Children.Add((new Label
        {
            Text = "Track consecutive days as streak attempts",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        streakSection.Children.Add(streakRow);

        var streakTargetRow = new HorizontalStackLayout { Spacing = 12 };
        streakTargetRow.Children.Add((new Label
        {
            Text = "Target days:",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        txtStreakTargetDays = new Entry
        {
            Text = "365",
            Keyboard = Keyboard.Numeric,
            WidthRequest = 100,
            IsEnabled = false
        };
        streakTargetRow.Children.Add(txtStreakTargetDays);
        streakTargetRow.Children.Add((new Label
        {
            Text = "shown as days / target",
            VerticalOptions = LayoutOptions.Center,
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        streakSection.Children.Add(streakTargetRow);

        // "Enough is enough" cap row
        var capRow = new HorizontalStackLayout { Spacing = 12 };
        capRow.Children.Add((new Label
        {
            Text = "Enough is enough after:",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        txtStreakTotalDaysCap = new Entry
        {
            Text = "365",
            Keyboard = Keyboard.Numeric,
            WidthRequest = 100,
            IsEnabled = false
        };
        capRow.Children.Add(txtStreakTotalDaysCap);
        capRow.Children.Add((new Label
        {
            Text = "total days (0 = off)",
            VerticalOptions = LayoutOptions.Center,
            FontSize = 12
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        streakSection.Children.Add(capRow);

        // "What to do" note row
        streakSection.Children.Add((new Label
        {
            Text = "What to do when reached:",
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        txtStreakCapReachedNote = new Entry
        {
            Placeholder = "e.g. Take a break, reassess goals…",
            IsEnabled = false
        };
        streakSection.Children.Add(txtStreakCapReachedNote);
        
        streakSection.Children.Add((new Label
        {
            Text = "🔥 When enabled, consecutive days of using this activity will be tracked as streaks",
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText3));

        var showStreakAsDaysRow = new HorizontalStackLayout { Spacing = 12 };
        chkShowStreakAsDaysSinceStarted = new CheckBox();
        showStreakAsDaysRow.Children.Add(chkShowStreakAsDaysSinceStarted);
        showStreakAsDaysRow.Children.Add((new Label
        {
            Text = "Show streak as days since started",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        streakSection.Children.Add(showStreakAsDaysRow);

        mainStack.Children.Add(streakSection);

        var zeroCountRow = new HorizontalStackLayout { Spacing = 12 };
        chkIsZeroCount = new CheckBox();
        zeroCountRow.Children.Add(chkIsZeroCount);
        zeroCountRow.Children.Add((new Label
        {
            Text = "Mark as Zero Count (never done - 10x EXP first time)",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        mainStack.Children.Add(zeroCountRow);

        // Activity Status (Possible)
        var statusSection = new VerticalStackLayout { Spacing = 8 };
        statusSection.Children.Add((new Label
        {
            Text = "Activity Status",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        
        var possibleRow = new HorizontalStackLayout { Spacing = 12 };
        chkIsPossible = new CheckBox();
        possibleRow.Children.Add(chkIsPossible);
        possibleRow.Children.Add((new Label
        {
            Text = "Mark as Possible (idea for future)",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        statusSection.Children.Add(possibleRow);
        
        statusSection.Children.Add((new Label
        {
            Text = "💡 Possible activities won't show in normal filters - only under 'Possible' filter",
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText3));

        var toBeTestedRow = new HorizontalStackLayout { Spacing = 12 };
        chkIsToBeTested = new CheckBox();
        toBeTestedRow.Children.Add(chkIsToBeTested);
        toBeTestedRow.Children.Add((new Label
        {
            Text = "To Be Tested",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        statusSection.Children.Add(toBeTestedRow);

        statusSection.Children.Add((new Label
        {
            Text = "Mark this activity as something you haven't tried in real life yet and want to remember to try.",
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        statusSection.Children.Add((new Label
        {
            Text = "Manual Priority",
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        txtManualPriority = new Entry
        {
            Placeholder = "Blank = default order",
            Keyboard = Keyboard.Numeric
        };
        statusSection.Children.Add(txtManualPriority);
        statusSection.Children.Add((new Label
        {
            Text = "Activities with a priority show first, lower numbers first (1 = top). Leave blank for default order.",
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));

        // Show Times Completed Badge
        var timesCompletedRow = new HorizontalStackLayout { Spacing = 12 };
        chkShowTimesCompleted = new CheckBox();
        timesCompletedRow.Children.Add(chkShowTimesCompleted);
        timesCompletedRow.Children.Add((new Label
        {
            Text = "Show times completed badge (✓X)",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        statusSection.Children.Add(timesCompletedRow);
        
        statusSection.Children.Add((new Label
        {
            Text = "💡 Badge shows how many times you've gained EXP from this activity",
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.HighlightVioletText, ThemeKey.PageText3));

        mainStack.Children.Add(statusSection);

        // Habit Target Date Section
        var habitTargetSection = new VerticalStackLayout { Spacing = 8 };
        habitTargetSection.Children.Add((new Label
        {
            Text = "Habit Target (required)",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.ErrorText, ThemeKey.PageText1));
        
        // Option 1: Don't want as habit
        var noHabitRow = new HorizontalStackLayout { Spacing = 12 };
        chkNoHabitTarget = new CheckBox();
        chkNoHabitTarget.CheckedChanged += (s, e) => {
            if (e.Value)
            {
                chkHasHabitTarget.IsChecked = false;
                dateHabitTarget.IsEnabled = false;
            }
        };
        noHabitRow.Children.Add(chkNoHabitTarget);
        noHabitRow.Children.Add((new Label
        {
            Text = "I don't want this as a habit",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        habitTargetSection.Children.Add(noHabitRow);
        
        // Option 2: Set target date
        var hasTargetRow = new HorizontalStackLayout { Spacing = 12 };
        chkHasHabitTarget = new CheckBox();
        chkHasHabitTarget.CheckedChanged += (s, e) => {
            dateHabitTarget.IsEnabled = e.Value;
            if (e.Value)
            {
                chkNoHabitTarget.IsChecked = false;
            }
        };
        hasTargetRow.Children.Add(chkHasHabitTarget);
        hasTargetRow.Children.Add((new Label
        {
            Text = "Set habit target date:",
            VerticalOptions = LayoutOptions.Center
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));
        dateHabitTarget = new DatePicker
        {
            Date = DateTime.Now.AddDays(1),
            MinimumDate = DateTime.Now.AddDays(1),
            IsEnabled = false
        };
        hasTargetRow.Children.Add(dateHabitTarget);
        habitTargetSection.Children.Add(hasTargetRow);
        
        // Quick add buttons for habit target
        habitTargetSection.Children.Add((new Label
        {
            Text = "Quick add to target date:",
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0)
        }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3));
        
        var habitQuickButtonsGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Star }
            },
            ColumnSpacing = 4
        };
        
        var btnHabit7 = (new Button { Text = "+7d", CornerRadius = 6, Padding = new Thickness(4, 6) }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        btnHabit7.Clicked += (s, e) => { chkHasHabitTarget.IsChecked = true; dateHabitTarget.Date = dateHabitTarget.Date.AddDays(7); };
        Grid.SetColumn(btnHabit7, 0);
        habitQuickButtonsGrid.Children.Add(btnHabit7);
        
        var btnHabit30 = (new Button { Text = "+30d", CornerRadius = 6, Padding = new Thickness(4, 6) }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        btnHabit30.Clicked += (s, e) => { chkHasHabitTarget.IsChecked = true; dateHabitTarget.Date = dateHabitTarget.Date.AddDays(30); };
        Grid.SetColumn(btnHabit30, 1);
        habitQuickButtonsGrid.Children.Add(btnHabit30);
        
        var btnHabit90 = (new Button { Text = "+90d", CornerRadius = 6, Padding = new Thickness(4, 6) }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        btnHabit90.Clicked += (s, e) => { chkHasHabitTarget.IsChecked = true; dateHabitTarget.Date = dateHabitTarget.Date.AddDays(90); };
        Grid.SetColumn(btnHabit90, 2);
        habitQuickButtonsGrid.Children.Add(btnHabit90);
        
        var btnHabit180 = (new Button { Text = "+180d", CornerRadius = 6, Padding = new Thickness(4, 6) }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        btnHabit180.Clicked += (s, e) => { chkHasHabitTarget.IsChecked = true; dateHabitTarget.Date = dateHabitTarget.Date.AddDays(180); };
        Grid.SetColumn(btnHabit180, 3);
        habitQuickButtonsGrid.Children.Add(btnHabit180);
        
        var btnHabit365 = (new Button { Text = "+1yr", CornerRadius = 6, Padding = new Thickness(4, 6) }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.WarningBackground).ThemeColor(Button.TextColorProperty, ThemeKey.WarningText);
        btnHabit365.Clicked += (s, e) => { chkHasHabitTarget.IsChecked = true; dateHabitTarget.Date = dateHabitTarget.Date.AddDays(365); };
        Grid.SetColumn(btnHabit365, 4);
        habitQuickButtonsGrid.Children.Add(btnHabit365);
        
        habitTargetSection.Children.Add(habitQuickButtonsGrid);
        
        habitTargetSection.Children.Add((new Label
        {
            Text = "📅 You must either set a target date or mark that you don't want this as a habit",
            FontSize = 12,
            FontAttributes = FontAttributes.Italic
        }).ThemeColor(Label.TextColorProperty, ThemeKey.WarningText, ThemeKey.PageText3));
        mainStack.Children.Add(habitTargetSection);

        // Display Days Section
        _displayDaysSelector = new DisplayDaysSelector();
        mainStack.Children.Add(_displayDaysSelector.Container);

        // Activity Image
        mainStack.Children.Add((new Label
        {
            Text = "Activity Image",
            FontAttributes = FontAttributes.Bold
        }).ThemeColor(Label.TextColorProperty, ThemeKey.PageText1));

        var imageButtonsStack = new FlexLayout
        {
            Direction = FlexDirection.Row,
            Wrap = FlexWrap.Wrap,
            AlignItems = FlexAlignItems.Start
        };
        
        btnPickImage = (new Button
        {
            Text = "Pick Image",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnPickImage.Clicked += OnPickImageClicked;
        imageButtonsStack.Children.Add(btnPickImage);

        var btnBrowseAndCopy = (new Button
        {
            Text = "Browse & Copy",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SecondaryButtonBackground)
          .ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnBrowseAndCopy.Clicked += OnBrowseAndCopyImageClicked;
        imageButtonsStack.Children.Add(btnBrowseAndCopy);
        
        var btnSetBlackImage = (new Button
        {
            Text = "Set Black Image",
            CornerRadius = 8
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.NeutralDarkButton).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnSetBlackImage.Clicked += OnSetBlackImageClicked;
        imageButtonsStack.Children.Add(btnSetBlackImage);
        
        mainStack.Children.Add(imageButtonsStack);

        imgPreview = new Image
        {
            HeightRequest = 200,
            Aspect = Aspect.AspectFit,
            IsVisible = false
        };
        mainStack.Children.Add(imgPreview);

        // Save Button
        var btnSave = (new Button
        {
            Text = "Save Activity",
            CornerRadius = 8,
            HeightRequest = 50,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 20, 0, 0)
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.SuccessButtonBackground).ThemeColor(Button.TextColorProperty, ThemeKey.ButtonPrimaryText);
        btnSave.Clicked += OnSaveClicked;
        mainStack.Children.Add(btnSave);

        scrollView.Content = mainStack;
        Content = scrollView;
    }

    private void AddQuickButton(Grid grid, string text, int days, int col, int row)
    {
        var btn = (new Button
        {
            Text = text,
            FontSize = 11,
            Padding = new Thickness(8, 4),
            CornerRadius = 4
        }).ThemeColor(VisualElement.BackgroundColorProperty, ThemeKey.Separator).ThemeColor(Button.TextColorProperty, ThemeKey.CardText1);
        btn.Clicked += (s, e) =>
        {
            chkEndDate.IsChecked = true;
            var newDate = DateTime.Now.AddDays(days);
            dateEnd.Date = newDate.Date;
            timeEnd.Time = newDate.TimeOfDay;
        };
        Grid.SetColumn(btn, col);
        Grid.SetRow(btn, row);
        grid.Children.Add(btn);
    }

    private void OnCategoryTextChanged(object sender, TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.NewTextValue))
        {
            categorySuggestions.IsVisible = true;
            categorySuggestions.ItemsSource = _categories;
        }
        else
        {
            var filtered = _categories
                .Where(c => c.StartsWith(e.NewTextValue, StringComparison.OrdinalIgnoreCase))
                .ToList();
            
            if (filtered.Count > 0)
            {
                categorySuggestions.ItemsSource = filtered;
                categorySuggestions.IsVisible = true;
            }
            else
            {
                categorySuggestions.IsVisible = false;
            }
        }
        
        if (e.NewTextValue?.Equals("Negative", StringComparison.OrdinalIgnoreCase) == true &&
            switchCustomExp != null && !switchCustomExp.IsToggled &&
            int.TryParse((txtMeaningful.Text ?? "").ReplaceLineEndings("\n"), out int meaningful) && meaningful is >= 1 and <= 100)
        {
            txtFixedExp.Text = (-ExpAwarder.FixedExpForMeaningfulLevel(meaningful)).ToString();
            switchCustomExp.IsToggled = true;
        }
        UpdateExpPreview();
    }

    private void OnCategorySuggestionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.Count > 0 && e.CurrentSelection[0] is string selected)
        {
            entryCategory.Text = selected;
            categorySuggestions.IsVisible = false;
            UpdateExpPreview();
        }
    }

    private void OnRewardTypeChanged(object sender, EventArgs e)
    {
        bool isPercentType = pickerRewardType.SelectedIndex == 1;
        fixedExpSection.IsVisible = !isPercentType;
        percentExpSection.IsVisible = isPercentType;
        if (sameAsMeaningfulButton != null) sameAsMeaningfulButton.IsVisible = !isPercentType;
        UpdateExpPreview();
    }

    private void UpdateExpPreview()
    {
        if (lblExpPreview == null || lblPercentPreview == null || txtStopContributing == null) return;
        int? stop = int.TryParse((txtStopContributing.Text ?? "").ReplaceLineEndings("\n"), out int parsedStop) ? parsedStop : null;
        if (int.TryParse((txtMeaningful.Text ?? "").ReplaceLineEndings("\n"), out int meaningful) && meaningful is >= 1 and <= 100 &&
            (!switchCustomExp.IsToggled || int.TryParse((txtFixedExp.Text ?? "").ReplaceLineEndings("\n"), out _)))
        {
            int fixedExp = switchCustomExp.IsToggled ? int.Parse(txtFixedExp.Text!.ReplaceLineEndings("\n")) : ExpAwarder.FixedExpForMeaningfulLevel(meaningful);
            long amount = ExpAwarder.GetCompletionPreviewExp(new Activity
            {
                RewardType = "Fixed", ExpGain = fixedExp, Multiplier = 1
            }, _previewGameLevel);
            string stoppedNow = stop is int stopLevel && _previewGameLevel >= stopLevel
                ? $" (currently 0: stopped at Lv {stopLevel})" : "";
            lblExpPreview.Text = $"Meaningful until Lv {meaningful} · {fixedExp} EXP per completion " +
                $"({(switchCustomExp.IsToggled ? "Set explicitly" : "Derived from level")}) · " +
                $"stops at {(stop?.ToString() ?? "none")} (optional suggestion: Lv {meaningful}). " +
                $"Current award: {amount:+#;-#;0} EXP{stoppedNow}";
        }
        else lblExpPreview.Text = "Enter a meaningful level 1–100 and, if Custom is on, a whole-number EXP amount.";
        if (double.TryParse((txtPercentOfLevel.Text ?? "").ReplaceLineEndings("\n"), out double percent) &&
            int.TryParse((txtPercentCutoff.Text ?? "").ReplaceLineEndings("\n"), out int cutoff) &&
            cutoff is >= 1 and <= 100 && double.IsFinite(percent) && Math.Abs(percent) <= ExpAwarder.MaxRecommendedPercentOfLevel)
        {
            var activity = new Activity { RewardType = "PercentOfLevel", PercentOfLevel = percent,
                PercentCutoffLevel = cutoff, Multiplier = 1, StopsContributingAtLevel = stop };
            long now = ExpAwarder.GetCompletionPreviewExp(activity, _previewGameLevel);
            long atCutoff = ExpAwarder.GetCompletionPreviewExp(activity, cutoff);
            lblPercentPreview.Text = $"At current Lv {_previewGameLevel}: {now:+#;-#;0} EXP · at cutoff Lv {cutoff}: {atCutoff:+#;-#;0} EXP";
        }
        else lblPercentPreview.Text = "Enter a valid percent and scaling cutoff.";
    }

    private async void OnPickImageClicked(object sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.PickAsync(new PickOptions
            {
                PickerTitle = "Select an image",
                FileTypes = FilePickerFileType.Images,
            });

            if (result != null)
            {
                string destFolder = GetImagesFolderPath();
                Directory.CreateDirectory(destFolder);

                string filename = $"activity_{DateTime.Now.Ticks}{Path.GetExtension(result.FileName)}";
                string fullPath = Path.Combine(destFolder, filename);

                using var sourceStream = await result.OpenReadAsync();
                using var destStream = File.Create(fullPath);
                await sourceStream.CopyToAsync(destStream);

                _selectedImageFilename = filename;
                _copiedImageNeedsRename = false;
                
                imgPreview.Source = ImageSource.FromFile(fullPath);
                imgPreview.IsVisible = true;
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Failed to pick image: {ex.Message}", "OK");
        }
    }

    private async void OnBrowseAndCopyImageClicked(object sender, EventArgs e)
    {
        try
        {
            var picked = await FilePicker.PickAsync(new PickOptions
            {
                PickerTitle = "Select an image to copy",
                FileTypes = FilePickerFileType.Images
            });
            if (picked == null) return;
            var copied = await ActivityImageCopyService.CopyAsync(
                picked, txtName.Text, _isImageOnly);
            _selectedImageFilename = copied.FileName;
            _copiedImageNeedsRename = copied.Temporary || !_isImageOnly;
            imgPreview.Source = ImageSource.FromFile(
                Path.Combine(GetImagesFolderPath(), copied.FileName));
            imgPreview.IsVisible = true;
        }
        catch (Exception ex)
        {
            await DisplayAlert("Image copy failed", ex.Message, "OK");
        }
    }

    private async void OnSetBlackImageClicked(object sender, EventArgs e)
    {
        try
        {
            string destFolder = GetImagesFolderPath();
            Directory.CreateDirectory(destFolder);
            
            string blackImagePath = Path.Combine(destFolder, "black_placeholder.png");
            
            // Create black image if it doesn't exist
            if (!File.Exists(blackImagePath))
            {
                byte[] blackPng = CreateBlackPng(100, 100);
                await File.WriteAllBytesAsync(blackImagePath, blackPng);
            }
            
            _selectedImageFilename = "black_placeholder.png";
            _copiedImageNeedsRename = false;
            imgPreview.Source = ImageSource.FromFile(blackImagePath);
            imgPreview.IsVisible = true;
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Failed to set black image: {ex.Message}", "OK");
        }
    }

    private byte[] CreateBlackPng(int width, int height)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        
        // PNG Signature
        bw.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        
        // IHDR chunk
        var ihdr = new byte[13];
        WriteInt32BE(ihdr, 0, width);
        WriteInt32BE(ihdr, 4, height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type (RGB)
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        WriteChunk(bw, "IHDR", ihdr);
        
        // IDAT chunk - create raw image data
        using var dataMs = new MemoryStream();
        using var deflate = new System.IO.Compression.DeflateStream(dataMs, System.IO.Compression.CompressionLevel.Fastest, true);
        
        for (int y = 0; y < height; y++)
        {
            deflate.WriteByte(0); // No filter
            for (int x = 0; x < width; x++)
            {
                deflate.WriteByte(0); // R
                deflate.WriteByte(0); // G
                deflate.WriteByte(0); // B
            }
        }
        deflate.Close();
        
        var rawData = dataMs.ToArray();
        var zlibData = new byte[rawData.Length + 6];
        zlibData[0] = 0x78;
        zlibData[1] = 0x9C;
        Array.Copy(rawData, 0, zlibData, 2, rawData.Length);
        
        uint adler = 1;
        zlibData[zlibData.Length - 4] = (byte)(adler >> 24);
        zlibData[zlibData.Length - 3] = (byte)(adler >> 16);
        zlibData[zlibData.Length - 2] = (byte)(adler >> 8);
        zlibData[zlibData.Length - 1] = (byte)adler;
        
        WriteChunk(bw, "IDAT", zlibData);
        WriteChunk(bw, "IEND", Array.Empty<byte>());
        
        return ms.ToArray();
    }

    private void WriteInt32BE(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private void WriteChunk(BinaryWriter bw, string type, byte[] data)
    {
        bw.Write((byte)(data.Length >> 24));
        bw.Write((byte)(data.Length >> 16));
        bw.Write((byte)(data.Length >> 8));
        bw.Write((byte)data.Length);
        bw.Write(System.Text.Encoding.ASCII.GetBytes(type));
        bw.Write(data);
        uint crc = Crc32(System.Text.Encoding.ASCII.GetBytes(type), data);
        bw.Write((byte)(crc >> 24));
        bw.Write((byte)(crc >> 16));
        bw.Write((byte)(crc >> 8));
        bw.Write((byte)crc);
    }

    private uint Crc32(byte[] type, byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int j = 0; j < 8; j++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        foreach (byte b in type)
            crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (byte b in data)
            crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFF;
    }

    private Activity BuildExpRecommendationDraft() => new()
    {
        Username = _auth.CurrentUsername, Game = GameId,
        Name = (txtName.Text ?? "").ReplaceLineEndings("\n").Trim(),
        Notes = (_descriptionEditor.Text ?? "").ReplaceLineEndings("\n").Trim(),
        Category = (entryCategory.Text ?? "").ReplaceLineEndings("\n").Trim(),
        RewardType = pickerRewardType.SelectedIndex == 1 ? "PercentOfLevel" : "Fixed",
        MeaningfulUntilLevel = int.TryParse((txtMeaningful.Text ?? "").ReplaceLineEndings("\n"), out int meaningful) ? meaningful : 100,
        ExpGain = pickerRewardType.SelectedIndex == 1 ? 0 :
            switchCustomExp.IsToggled ? (int.TryParse((txtFixedExp.Text ?? "").ReplaceLineEndings("\n"), out int fixedExp) ? fixedExp : 0) :
            int.TryParse((txtMeaningful.Text ?? "").ReplaceLineEndings("\n"), out int level) && level is >= 1 and <= 100 ? ExpAwarder.FixedExpForMeaningfulLevel(level) : 0,
        IsCustomExpOverride = pickerRewardType.SelectedIndex != 1 && switchCustomExp.IsToggled,
        PercentOfLevel = double.TryParse((txtPercentOfLevel.Text ?? "").ReplaceLineEndings("\n"), out double percent) ? percent : 0,
        PercentCutoffLevel = int.TryParse((txtPercentCutoff.Text ?? "").ReplaceLineEndings("\n"), out int cutoff) ? cutoff : 100,
        StopsContributingAtLevel = int.TryParse((txtStopContributing.Text ?? "").ReplaceLineEndings("\n"), out int stop) ? stop : null
    };

    private void FillExpRecommendation(ActivityExpRecommendation recommendation)
    {
        pickerRewardType.SelectedIndex = recommendation.RewardType == "PercentOfLevel" ? 1 : 0;
        if (recommendation.RewardType == "Fixed")
        {
            txtMeaningful.Text = recommendation.MeaningfulLevel.ToString();
            switchCustomExp.IsToggled = recommendation.CustomExp.HasValue;
            if (recommendation.CustomExp.HasValue) txtFixedExp.Text = recommendation.CustomExp.Value.ToString();
        }
        else txtPercentOfLevel.Text = recommendation.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        txtStopContributing.Text = recommendation.StopLevel?.ToString() ?? "";
    }

    private async void OnSaveClicked(object sender, EventArgs e)
    {
        if (_saving || _closingModal) return;
        _saving = true;
        try
        {
            if (string.IsNullOrWhiteSpace(txtName.Text))
            {
                await DisplayAlert("Validation Error", "Please enter an activity name", "OK");
                return;
            }

            string category = string.IsNullOrWhiteSpace(entryCategory.Text)
                ? "Misc" : entryCategory.Text.ReplaceLineEndings("\n").Trim();
            bool selectedAutoCategory = category.Equals("Auto", StringComparison.OrdinalIgnoreCase);
            bool isPercentType = pickerRewardType.SelectedIndex == 1;

            int expGain = 0;
            int meaningfulLevel = 100;
            double percentOfLevel = 1.0;
            int percentCutoff = 100;
            int? stopLevel = null;
            if (!string.IsNullOrWhiteSpace(txtStopContributing.Text) &&
                (!int.TryParse(txtStopContributing.Text.ReplaceLineEndings("\n"), out int parsedStop) || parsedStop is < 1 or > 100))
            {
                await DisplayAlert("Validation Error", "Stop level must be 1–100 or empty.", "OK");
                return;
            }
            if (int.TryParse((txtStopContributing.Text ?? "").ReplaceLineEndings("\n"), out int validStop)) stopLevel = validStop;

            if (isPercentType)
            {
                if (!double.TryParse((txtPercentOfLevel.Text ?? "").ReplaceLineEndings("\n"), out percentOfLevel) || percentOfLevel == 0)
                {
                    await DisplayAlert("Validation Error", "Please enter a valid percent (e.g., 1 for 1%, 0.03 for 0.03%)", "OK");
                    return;
                }
                if (!int.TryParse((txtPercentCutoff.Text ?? "").ReplaceLineEndings("\n"), out percentCutoff) || percentCutoff < 1 || percentCutoff > 100)
                {
                    percentCutoff = 100;
                }
                expGain = 0;
            }
            else
            {
                if (!int.TryParse((txtMeaningful.Text ?? "").ReplaceLineEndings("\n"), out meaningfulLevel) || meaningfulLevel is < 1 or > 100)
                {
                    await DisplayAlert("Validation Error", "Meaningful level must be 1–100.", "OK");
                    return;
                }
                if (switchCustomExp.IsToggled)
                {
                    if (!int.TryParse((txtFixedExp.Text ?? "").ReplaceLineEndings("\n"), out expGain))
                    {
                        await DisplayAlert("Validation Error", "Enter a whole number for custom EXP.", "OK");
                        return;
                    }
                }
                else expGain = ExpAwarder.FixedExpForMeaningfulLevel(meaningfulLevel);
            }
            if ((category.Equals("Negative", StringComparison.OrdinalIgnoreCase) || _isNegative) &&
                (isPercentType ? percentOfLevel >= 0 : expGain >= 0))
            {
                await DisplayAlert("Penalty reward", "A penalty needs a negative explicit EXP amount or negative percent.", "OK");
                return;
            }

            string? expError = ExpAwarder.ValidateExpSettings(
                isPercentType ? "PercentOfLevel" : "Fixed", expGain,
                percentOfLevel, percentCutoff, 1, stopLevel);
            if (expError != null)
            {
                await DisplayAlert("Invalid EXP settings", expError, "OK");
                return;
            }

            if (expGain > 0 && !selectedAutoCategory && !chkNoHabitTarget.IsChecked && !chkHasHabitTarget.IsChecked && !chkStreakTracked.IsChecked)
            {
                await DisplayAlert("Habit Target Required", 
                    "Please either:\n• Set a habit target date, or\n• Check 'I don't want this as a habit'", 
                    "OK");
                return;
            }

            // Check if converting to streak container
            bool isStreakContainer = chkStreakTracked.IsChecked;
            string activityName = txtName.Text.ReplaceLineEndings("\n").Trim();
            if ((await _activities.GetActivitiesAsync(_auth.CurrentUsername, GameId))
                .Any(existing => OuterGameService.NamesMatch(existing.Name, activityName)))
            {
                await DisplayAlert("Duplicate activity", _isImageOnly
                    ? "This private activity already exists in this game."
                    : $"An activity named '{activityName}' already exists in this game.", "OK");
                return;
            }
            bool isZeroCount = chkIsZeroCount.IsChecked;
            if (isZeroCount && !isStreakContainer)
                category = "Zero Counts";

            string originalCategory = category;
            int streakTargetDays = 365;

            if (isStreakContainer &&
                (!int.TryParse(txtStreakTargetDays.Text, out streakTargetDays) || streakTargetDays <= 0))
            {
                await DisplayAlert("Validation Error", "Please enter a valid streak target greater than 0.", "OK");
                return;
            }

            if (isStreakContainer)
            {
                if (!int.TryParse(txtStreakTotalDaysCap.Text, out int capVal) || capVal <= 0)
                {
                    await DisplayAlert("Validation Error", "Please enter an 'Enough is enough after' day count greater than 0.", "OK");
                    return;
                }
                if (string.IsNullOrWhiteSpace(txtStreakCapReachedNote.Text))
                {
                    await DisplayAlert("Validation Error", "Please enter a 'What to do when reached' message.", "OK");
                    return;
                }
            }

            if (isStreakContainer)
            {
                bool confirm = await DisplayAlert(
                    "Create Streak Activity?",
                    $"This will:\n" +
                    "• Make this activity its own category\n" +
                    $"• Track each day as a streak attempt\n" +
                    $"• Start your first attempt automatically\n\n" +
                    $"Continue?",
                    "Create Streak",
                    "Cancel");

                if (!confirm)
                {
                    return;
                }
            }

            var activity = new Activity
            {
                Username = _auth.CurrentUsername,
                Game = GameId,
                Name = activityName,
                Category = isStreakContainer ? activityName : category, // Streak containers get their own category
                OriginalCategory = isStreakContainer ? originalCategory : null, // Store original for reference
                IsZeroCount = isZeroCount && !isStreakContainer,
                ExpGain = expGain,
                MeaningfulUntilLevel = meaningfulLevel,
                IsCustomExpOverride = !isPercentType && switchCustomExp.IsToggled,
                StopsContributingAtLevel = stopLevel,
                RewardType = isPercentType ? "PercentOfLevel" : "Fixed",
                PercentOfLevel = percentOfLevel,
                PercentCutoffLevel = percentCutoff,
                ImagePath = _selectedImageFilename ?? "",
                IsImageOnly = _isImageOnly,
                Notes = _descriptionEditor.Text?.ReplaceLineEndings("\n").Trim() ?? "",
                ActivityVisibility = _selectedVisibility,
                VisibilityMigrated = true,
                IsStreakTracked = chkStreakTracked.IsChecked,
                StreakTargetDays = isStreakContainer ? streakTargetDays : 365,
                StreakTotalDaysCap = int.TryParse(txtStreakTotalDaysCap.Text, out int cap) ? Math.Max(0, cap) : 0,
                StreakCapReachedNote = txtStreakCapReachedNote.Text?.Trim() ?? "",
                IsStreakContainer = isStreakContainer,
                IsPossible = chkIsPossible.IsChecked,
                IsToBeTested = chkIsToBeTested.IsChecked,
                ManualPriority = ParseManualPriority(txtManualPriority.Text),
                ShowTimesCompletedBadge = chkShowTimesCompleted.IsChecked,
                ShowStreakAsDaysSinceStarted = chkShowStreakAsDaysSinceStarted.IsChecked,
                NoHabitTarget = isStreakContainer ? true : chkNoHabitTarget.IsChecked, // Streak containers don't need habit targets
                HabitTargetDate = (!isStreakContainer && chkHasHabitTarget.IsChecked) ? dateHabitTarget.Date : null,
                HabitTargetFirstSet = (!isStreakContainer && chkHasHabitTarget.IsChecked) ? DateTime.Now : null,
                HabitTargetPostponeCount = 0,
                DisplayDaysOfWeek = _displayDaysSelector.GetDisplayDaysOfWeek(),
                DisplayDayOfMonth = _displayDaysSelector.GetDisplayDayOfMonth()
            };

            if (selectedAutoCategory && !isStreakContainer)
            {
                var autoAwardPage = new SetAutoAwardPage(activity, requireAutoAward: true);
                await Navigation.PushModalAsync(autoAwardPage);

                bool autoAwardConfigured = await autoAwardPage.WaitForResultAsync();
                if (!autoAwardConfigured)
                {
                    return;
                }
            }

            if (chkStartDate.IsChecked == true)
            {
                activity.StartDate = dateStart.Date.Add(timeStart.Time);
            }

            if (chkEndDate.IsChecked == true)
            {
                activity.EndDate = dateEnd.Date.Add(timeEnd.Time);
            }

            if (_copiedImageNeedsRename && !string.IsNullOrWhiteSpace(_selectedImageFilename))
            {
                string updated = ActivityImageCopyService.RenameTemporary(
                    _selectedImageFilename, activityName, _isImageOnly);
                _selectedImageFilename = updated;
                activity.ImagePath = updated;
                _copiedImageNeedsRename = false;
            }

            await _activities.CreateActivityAsync(activity, requireUniqueName: true,
                preserveImageOnlyChoice: true);
            
            _activities.LastCreatedActivityId = activity.Id;
            await CappedPossibleFlow.OfferNewAsync(this, activity);

            // Start first streak attempt if this is a streak container
            if (isStreakContainer && !activity.IsPossible && _streaks != null &&
                (await _streaks.GetStreakAttemptsAsync(_auth.CurrentUsername, GameId, activity.Id)).Count == 0)
            {
                await _streaks.StartNewStreakAsync(
                    _auth.CurrentUsername,
                    GameId,
                    activity.Id,
                    activity.Name);
            }

            if (_isModalMode)
            {
                await Navigation.PopModalAsync();
                _modalTcs?.TrySetResult(activity);
            }
            else
            {
                if (activity.PendingStreakAttempt)
                {
                    await DisplayAlert("Possible activity saved",
                        $"Streak tracking will start when this activity moves to Active ({activity.PendingStreakTargetDays} day target).",
                        "OK");
                }
                else if (isStreakContainer)
                {
                    await DisplayAlert("Streak Activity Created! 🔥",
                        "This is now a streak activity.\n\n" +
                        $"Navigate to its category to see your attempts and record daily progress.",
                        "OK");
                }
                else
                {
                    await DisplayAlert("Success", "Activity created!", "OK");
                }
                await Navigation.PopAsync();
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Failed to save activity: {ex.Message}", "OK");
        }
        finally
        {
            _saving = false;
        }
    }

    private async Task CancelModalAsync()
    {
        if (_saving || _closingModal || _modalTcs?.Task.IsCompleted != false) return;
        _closingModal = true;
        try
        {
            await Navigation.PopModalAsync();
            _modalTcs.TrySetResult(null);
        }
        finally
        {
            _closingModal = false;
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_isModalMode)
            return base.OnBackButtonPressed();

        _ = CancelModalAsync();
        return true;
    }

    private static int? ParseManualPriority(string? value)
    {
        return int.TryParse(value?.ReplaceLineEndings("\n").Trim(), out int priority) && priority > 0
            ? priority
            : null;
    }

    private static string GetImagesFolderPath()
    {
        return Path.Combine(FileSystem.AppDataDirectory, "ActivityImages");
    }
}
