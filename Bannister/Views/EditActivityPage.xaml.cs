using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Bannister.Models;
using Bannister.Services;
using CommunityToolkit.Maui.Storage;
using Microsoft.Maui.Controls;

namespace Bannister.Views;

public partial class EditActivityPage : Bannister.Views.ModeThemedPage
{
    private const string NewCategoryOption = "+ New Category...";
    private const string DefaultImagePathKey =
        "default_image_source_path";
    private readonly AuthService _auth;
    private readonly ActivityService _activities;
    private readonly StreakService? _streaks;
    private readonly string _gameId;
    private readonly Activity _activity;
    private int _previewGameLevel = 1;
    private string? _selectedImageFilename = null;
    private DisplayDaysSelector? _displayDaysSelector = null;
    private CheckBox? _chkExcludeFromNotEveryDaySection = null;
    private CheckBox? _chkIsToBeTested = null;
    private Entry? _entryManualPriority = null;
    private List<string> _categoryOptions = new();
    private int _previousCategoryIndex = 0;

    // Track original state to detect changes
    private bool _wasStreakTracked;
    private bool _wasStreakContainer;
    private string _originalCategory;

    public EditActivityPage(AuthService auth, ActivityService activities, string gameId, Activity activity)
    {
        InitializeComponent();
        ModeThemedPage.HideNativeSwitchLabels(switchCustomExp);
        _auth = auth;
        _activities = activities;
        _gameId = gameId;
        _activity = activity;

        // Try to get StreakService from DI
        _streaks = Application.Current?.Handler?.MauiContext?.Services.GetService<StreakService>();

        // Store original state
        _wasStreakTracked = activity.IsStreakTracked || activity.PendingStreakAttempt;
        _wasStreakContainer = activity.IsStreakContainer;
        _originalCategory = activity.Category ?? "Misc";
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        string savedPath = DeviceLocalTextStore.Get(DefaultImagePathKey);
        if (lblDefaultPath != null)
            lblDefaultPath.Text =
                string.IsNullOrWhiteSpace(savedPath)
                ? "No default path set"
                : $"Default: {savedPath}";

        // Populate fields with existing data
        txtActivityName.Text = _activity.Name;
        txtActivityNotes.Text = _activity.Notes;
        activityNameRevealHost.IsVisible = _activity.IsImageOnly;
        activityNameRevealHost.Content = _activity.IsImageOnly
            ? ActivityNameView.Create(this, _activity) : null;
        btnEditHiddenName.IsVisible = _activity.IsImageOnly;
        btnEditHiddenName.Text = "Edit name";
        txtActivityName.IsVisible = !_activity.IsImageOnly;
        chkCalibrationLocked.IsChecked = _activity.IsCalibrationLocked;
        var calibrationDb = Application.Current?.Handler?.MauiContext?.Services
            .GetService<DatabaseService>();
        chkCalibrationLocked.IsEnabled = calibrationDb != null && !calibrationDb.IsReadOnly;
        txtMeaningfulLevel.Text = Math.Clamp(_activity.MeaningfulUntilLevel, 1, 100).ToString();
        txtFixedExp.Text = _activity.RewardType == "Fixed" ? _activity.ExpGain.ToString() : "";
        switchCustomExp.IsToggled = _activity.RewardType == "Fixed" &&
            (_activity.IsCustomExpOverride || !ExpAwarder.UsesMeaningfulLevelFormula(_activity));
        lblCustomExpState.Text = switchCustomExp.IsToggled ? "On" : "Off";
        customExpSection.IsVisible = switchCustomExp.IsToggled;
        txtStopContributing.Text = _activity.StopsContributingAtLevel?.ToString() ?? "";

        // Set reward type
        bool isPercentType = _activity.RewardType == "PercentOfLevel";
        pickerRewardType.SelectedIndex = isPercentType ? 1 : 0;
        fixedExpSection.IsVisible = !isPercentType;
        percentExpSection.IsVisible = isPercentType;
        btnSameAsMeaningful.IsVisible = !isPercentType;
        
        if (isPercentType)
        {
            txtPercentOfLevel.Text = _activity.PercentOfLevel.ToString();
            txtPercentCutoff.Text = _activity.PercentCutoffLevel.ToString();
        }
        var expService = Handler?.MauiContext?.Services.GetService<ExpService>();
        if (expService != null)
            _previewGameLevel = (await expService.GetProgressAsync(_auth.CurrentUsername, _gameId)).level;
        UpdateExpPreviews();

        // Set streak tracking
        bool plannedStreak = _activity.IsStreakTracked || _activity.PendingStreakAttempt;
        chkStreakTracked.IsChecked = plannedStreak;
        txtStreakTargetDays.Text = (_activity.PendingStreakAttempt
            ? _activity.PendingStreakTargetDays : _activity.StreakTargetDays).ToString();
        txtStreakTargetDays.IsEnabled = plannedStreak;
        txtStreakTotalDaysCap.Text = (_activity.PendingStreakAttempt
            ? _activity.PendingStreakTotalDaysCap : _activity.StreakTotalDaysCap).ToString();
        txtStreakCapReachedNote.Text = _activity.PendingStreakAttempt
            ? _activity.PendingStreakCapReachedNote : _activity.StreakCapReachedNote;
        txtStreakTotalDaysCap.IsEnabled = plannedStreak;
        txtStreakCapReachedNote.IsEnabled = plannedStreak;
        chkShowStreakAsDaysSinceStarted.IsChecked = _activity.PendingStreakAttempt
            ? _activity.PendingStreakShowAsDaysSinceStarted : _activity.ShowStreakAsDaysSinceStarted;

        // Set possible status
        chkIsPossible.IsChecked = _activity.IsPossible;
        chkIsZeroCount.IsChecked = _activity.IsZeroCount;

        // Set show times completed badge
        chkShowTimesCompleted.IsChecked = _activity.ShowTimesCompletedBadge;

        // Set habit target
        dateHabitTarget.MinimumDate = DateTime.Now.Date;
        chkNoHabitTarget.IsChecked = _activity.NoHabitTarget;
        if (_activity.HabitTargetDate.HasValue)
        {
            chkHasHabitTarget.IsChecked = true;
            dateHabitTarget.Date = _activity.HabitTargetDate.Value;
            dateHabitTarget.IsEnabled = true;
        }

        // Load categories and select current
        var existingActivities = await _activities.GetActivitiesAsync(_auth.CurrentUsername, _gameId);
        var categories = existingActivities
            .Where(a => !a.IsStreakContainer) // Don't show streak container "categories"
            .Select(a => a.Category ?? "Misc")
            .Distinct()
            .OrderBy(c => c)
            .ToList();

        if (!categories.Contains("Misc"))
            categories.Insert(0, "Misc");

        // Add original category if it was stored (for streak containers being reverted)
        if (!string.IsNullOrEmpty(_activity.OriginalCategory) && !categories.Contains(_activity.OriginalCategory))
        {
            categories.Add(_activity.OriginalCategory);
        }
        
        // Add "New Category" option at the end
        categories.Add(NewCategoryOption);
        _categoryOptions = categories;

        pickerCategory.ItemsSource = categories;

        // For streak containers, show the original category, not the container name
        string categoryToSelect = _activity.IsStreakContainer && !string.IsNullOrEmpty(_activity.OriginalCategory)
            ? _activity.OriginalCategory
            : (_activity.Category ?? "Misc");

        int catIndex = categories.IndexOf(categoryToSelect);
        pickerCategory.SelectedIndex = catIndex >= 0 ? catIndex : 0;
        _previousCategoryIndex = pickerCategory.SelectedIndex;
        
        // Subscribe to selection change to handle "New Category"
        pickerCategory.SelectedIndexChanged += OnCategoryPickerChanged;

        // Set schedule - StartDate/EndDate now include time
        if (_activity.StartDate.HasValue)
        {
            chkStartDate.IsChecked = true;
            dateStart.Date = _activity.StartDate.Value.Date;
            timeStart.Time = _activity.StartDate.Value.TimeOfDay;
        }

        if (_activity.EndDate.HasValue)
        {
            chkEndDate.IsChecked = true;
            dateEnd.Date = _activity.EndDate.Value.Date;
            timeEnd.Time = _activity.EndDate.Value.TimeOfDay;
        }

        // Add Display Days Selector dynamically (after Schedule section)
        AddDisplayDaysSelector();
        
        // Load display days values
        if (_displayDaysSelector != null)
        {
            _displayDaysSelector.LoadFromActivity(
                _activity.DisplayDaysOfWeek ?? "",
                _activity.DisplayDayOfMonth);
        }
        if (_chkExcludeFromNotEveryDaySection != null)
        {
            _chkExcludeFromNotEveryDaySection.IsChecked = _activity.ExcludeFromNotEveryDaySection;
        }
        if (_chkIsToBeTested != null)
        {
            _chkIsToBeTested.IsChecked = _activity.IsToBeTested;
        }
        if (_entryManualPriority != null)
        {
            _entryManualPriority.Text = _activity.ManualPriority?.ToString() ?? "";
        }

        // Set image from filename
        _selectedImageFilename = _activity.ImagePath;
        if (!string.IsNullOrEmpty(_selectedImageFilename))
        {
            string fullPath = GetFullImagePath(_selectedImageFilename);
            if (File.Exists(fullPath))
            {
                imgActivityPreview.Source = ImageSource.FromFile(fullPath);
            }
        }
    }

    private void OnEditHiddenNameClicked(object sender, EventArgs e)
    {
        txtActivityName.IsVisible = !txtActivityName.IsVisible;
        btnEditHiddenName.Text = txtActivityName.IsVisible ? "Hide name editor" : "Edit name";
    }

    /// <summary>
    /// Add DisplayDaysSelector to the UI dynamically
    /// </summary>
    private void AddDisplayDaysSelector()
    {
        // Find the main VerticalStackLayout (first child of ScrollView)
        if (Content is ScrollView scrollView && 
            scrollView.Content is VerticalStackLayout mainStack)
        {
            // Find the Schedule section index (look for "Schedule (optional)" label)
            int scheduleIndex = -1;
            for (int i = 0; i < mainStack.Children.Count; i++)
            {
                if (mainStack.Children[i] is VerticalStackLayout section)
                {
                    var firstChild = section.Children.FirstOrDefault();
                    if (firstChild is Label label && label.Text == "Schedule (optional)")
                    {
                        scheduleIndex = i;
                        break;
                    }
                }
            }
            
            if (scheduleIndex >= 0)
            {
                // Create and insert DisplayDaysSelector after Schedule section
                _displayDaysSelector = new DisplayDaysSelector();
                mainStack.Children.Insert(scheduleIndex + 1, _displayDaysSelector.Container);

                _chkExcludeFromNotEveryDaySection = new CheckBox();
                var inlineSection = new VerticalStackLayout
                {
                    Spacing = 4,
                    Padding = new Thickness(0, 4, 0, 0)
                };
                inlineSection.Children.Add(new HorizontalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        _chkExcludeFromNotEveryDaySection,
                        new Label
                        {
                            Text = "Show inline with regular activities",
                            VerticalOptions = LayoutOptions.Center,
                            FontAttributes = FontAttributes.Bold
                        }
                    }
                });
                inlineSection.Children.Add((new Label
                {
                    Text = "Don't isolate to the 'Not Daily' section at the top, even on days when this activity normally shows.",
                    FontSize = 12,
                    Margin = new Thickness(38, 0, 0, 0)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));

                _chkIsToBeTested = new CheckBox();
                inlineSection.Children.Add(new HorizontalStackLayout
                {
                    Spacing = 8,
                    Margin = new Thickness(0, 8, 0, 0),
                    Children =
                    {
                        _chkIsToBeTested,
                        new Label
                        {
                            Text = "To Be Tested",
                            VerticalOptions = LayoutOptions.Center,
                            FontAttributes = FontAttributes.Bold
                        }
                    }
                });
                inlineSection.Children.Add((new Label
                {
                    Text = "Mark this activity as something you haven't tried in real life yet and want to remember to try.",
                    FontSize = 12,
                    Margin = new Thickness(38, 0, 0, 0)
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));

                inlineSection.Children.Add(new Label
                {
                    Text = "Manual Priority",
                    FontAttributes = FontAttributes.Bold,
                    Margin = new Thickness(0, 10, 0, 0)
                });
                _entryManualPriority = new Entry
                {
                    Placeholder = "Blank = default order",
                    Keyboard = Keyboard.Numeric
                };
                inlineSection.Children.Add(_entryManualPriority);
                inlineSection.Children.Add((new Label
                {
                    Text = "Activities with a priority show first, lower numbers first (1 = top). Leave blank for default order.",
                    FontSize = 12
                }).ThemeColor(Label.TextColorProperty, ThemeKey.CardText2, ThemeKey.PageText3, classifyPageText: true));
                mainStack.Children.Insert(scheduleIndex + 2, inlineSection);
            }
        }
    }

    private void OnRewardTypeChanged(object sender, EventArgs e)
    {
        bool isPercentType = pickerRewardType.SelectedIndex == 1;
        fixedExpSection.IsVisible = !isPercentType;
        percentExpSection.IsVisible = isPercentType;
        if (btnSameAsMeaningful != null) btnSameAsMeaningful.IsVisible = !isPercentType;
        UpdateExpPreviews();
    }

    private void OnIsPossibleChanged(object sender, CheckedChangedEventArgs e)
    {
        // Could add visual feedback here if needed
    }

    private void OnNoHabitTargetChanged(object sender, CheckedChangedEventArgs e)
    {
        if (e.Value)
        {
            chkHasHabitTarget.IsChecked = false;
            dateHabitTarget.IsEnabled = false;
        }
    }

    private void OnHasHabitTargetChanged(object sender, CheckedChangedEventArgs e)
    {
        dateHabitTarget.IsEnabled = e.Value;
        if (e.Value)
        {
            chkNoHabitTarget.IsChecked = false;
            if (dateHabitTarget.Date < DateTime.Now.Date)
            {
                dateHabitTarget.Date = DateTime.Now.AddDays(30);
            }
        }
    }

    private void OnHabitTarget7Days(object sender, EventArgs e)
    {
        chkHasHabitTarget.IsChecked = true;
        dateHabitTarget.Date = DateTime.Now.AddDays(7);
    }

    private void OnHabitTarget30Days(object sender, EventArgs e)
    {
        chkHasHabitTarget.IsChecked = true;
        dateHabitTarget.Date = DateTime.Now.AddDays(30);
    }

    private void OnHabitTarget90Days(object sender, EventArgs e)
    {
        chkHasHabitTarget.IsChecked = true;
        dateHabitTarget.Date = DateTime.Now.AddDays(90);
    }

    private void OnHabitTarget180Days(object sender, EventArgs e)
    {
        chkHasHabitTarget.IsChecked = true;
        dateHabitTarget.Date = DateTime.Now.AddDays(180);
    }

    private void OnHabitTarget1Year(object sender, EventArgs e)
    {
        chkHasHabitTarget.IsChecked = true;
        dateHabitTarget.Date = DateTime.Now.AddYears(1);
    }

    private void OnLevelCapChanged(object sender, CheckedChangedEventArgs e)
    {
        // Could add visual feedback or enable/disable related controls here if needed
    }

    private void OnStreakTrackedChanged(object sender, CheckedChangedEventArgs e)
    {
        txtStreakTargetDays.IsEnabled = e.Value;
        txtStreakTotalDaysCap.IsEnabled = e.Value;
        txtStreakCapReachedNote.IsEnabled = e.Value;
    }

    private async void OnCategoryPickerChanged(object? sender, EventArgs e)
    {
        if (pickerCategory.SelectedIndex < 0) return;
        
        string selected = _categoryOptions[pickerCategory.SelectedIndex];
        
        if (selected == NewCategoryOption)
        {
            // Prompt for new category name
            string? newCategory = await DisplayPromptAsync(
                "New Category",
                "Enter new category name:");
            
            if (!string.IsNullOrWhiteSpace(newCategory))
            {
                newCategory = newCategory.Trim();
                
                // Insert before the "New Category" option
                int insertIndex = _categoryOptions.Count - 1;
                _categoryOptions.Insert(insertIndex, newCategory);
                
                // Refresh picker
                pickerCategory.ItemsSource = null;
                pickerCategory.ItemsSource = _categoryOptions;
                
                // Select the new category
                pickerCategory.SelectedIndex = insertIndex;
                _previousCategoryIndex = insertIndex;
            }
            else
            {
                // User cancelled - revert to previous selection
                pickerCategory.SelectedIndex = _previousCategoryIndex;
            }
        }
        else
        {
            _previousCategoryIndex = pickerCategory.SelectedIndex;
        }
    }

    private void OnCustomExpToggled(object sender, ToggledEventArgs e)
    {
        if (customExpSection == null) return;
        lblCustomExpState.Text = e.Value ? "On" : "Off";
        customExpSection.IsVisible = e.Value;
        UpdateExpPreviews();
    }

    private void OnSameAsMeaningful(object sender, EventArgs e) =>
        txtStopContributing.Text = (txtMeaningfulLevel.Text ?? "").ReplaceLineEndings("\n").Trim();

    private void OnExpFieldChanged(object sender, TextChangedEventArgs e) => UpdateExpPreviews();

    private void UpdateExpPreviews()
    {
        if (lblExpPreview == null || lblPercentPreview == null || txtStopContributing == null) return;
        int? stop = int.TryParse((txtStopContributing.Text ?? "").ReplaceLineEndings("\n"), out int parsedStop) ? parsedStop : null;
        if (int.TryParse((txtMeaningfulLevel.Text ?? "").ReplaceLineEndings("\n"), out int meaningful) && meaningful is >= 1 and <= 100 &&
            (!switchCustomExp.IsToggled || int.TryParse((txtFixedExp.Text ?? "").ReplaceLineEndings("\n"), out _)))
        {
            int fixedExp = switchCustomExp.IsToggled ? int.Parse(txtFixedExp.Text!.ReplaceLineEndings("\n")) : ExpAwarder.FixedExpForMeaningfulLevel(meaningful);
            long amount = ExpAwarder.GetCompletionPreviewExp(new Activity
            {
                RewardType = "Fixed", ExpGain = fixedExp, Multiplier = _activity.Multiplier
            }, _previewGameLevel);
            string stoppedNow = stop is int stopLevel && _previewGameLevel >= stopLevel
                ? $" (currently 0: stopped at Lv {stopLevel})" : "";
            lblExpPreview.Text = $"Meaningful until Lv {meaningful} · {fixedExp} EXP per completion " +
                $"({(switchCustomExp.IsToggled ? "Set explicitly" : "Derived from level")}) · " +
                $"stops at {(stop?.ToString() ?? "none")} (optional suggestion: Lv {meaningful}). " +
                $"Current award after multiplier: {amount:+#;-#;0} EXP{stoppedNow}";
        }
        else lblExpPreview.Text = "Enter a meaningful level 1–100 and, if Custom is on, a whole-number EXP amount.";
        if (double.TryParse((txtPercentOfLevel.Text ?? "").ReplaceLineEndings("\n"), out double percent) &&
            int.TryParse((txtPercentCutoff.Text ?? "").ReplaceLineEndings("\n"), out int cutoff) && cutoff is >= 1 and <= 100 &&
            double.IsFinite(percent) && Math.Abs(percent) <= ExpAwarder.MaxRecommendedPercentOfLevel)
        {
            var activity = new Activity { RewardType = "PercentOfLevel", PercentOfLevel = percent,
                PercentCutoffLevel = cutoff, Multiplier = _activity.Multiplier, StopsContributingAtLevel = stop };
            long now = ExpAwarder.GetCompletionPreviewExp(activity, _previewGameLevel);
            long atCutoff = ExpAwarder.GetCompletionPreviewExp(activity, cutoff);
            lblPercentPreview.Text = $"At current Lv {_previewGameLevel}: {now:+#;-#;0} EXP · at cutoff Lv {cutoff}: {atCutoff:+#;-#;0} EXP";
        }
        else lblPercentPreview.Text = "Enter a valid percent and scaling cutoff.";
    }

    private void OnStartDateChecked(object sender, CheckedChangedEventArgs e)
    {
        dateStart.IsEnabled = e.Value;
        timeStart.IsEnabled = e.Value;
    }

    private void OnEndDateChecked(object sender, CheckedChangedEventArgs e)
    {
        dateEnd.IsEnabled = e.Value;
        timeEnd.IsEnabled = e.Value;
    }

    private void OnAdd1Day(object sender, EventArgs e)
    {
        if (chkEndDate.IsChecked)
            dateEnd.Date = dateEnd.Date.AddDays(1);
    }

    private void OnAdd7Days(object sender, EventArgs e)
    {
        if (chkEndDate.IsChecked)
            dateEnd.Date = dateEnd.Date.AddDays(7);
    }

    private void OnAdd30Days(object sender, EventArgs e)
    {
        if (chkEndDate.IsChecked)
            dateEnd.Date = dateEnd.Date.AddDays(30);
    }

    private void OnAdd90Days(object sender, EventArgs e)
    {
        if (chkEndDate.IsChecked)
            dateEnd.Date = dateEnd.Date.AddDays(90);
    }

    private void OnAdd180Days(object sender, EventArgs e)
    {
        if (chkEndDate.IsChecked)
            dateEnd.Date = dateEnd.Date.AddDays(180);
    }

    private void OnAdd1Year(object sender, EventArgs e)
    {
        if (chkEndDate.IsChecked)
            dateEnd.Date = dateEnd.Date.AddYears(1);
    }

    private async void OnBrowseImage(object sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.PickAsync(new PickOptions
            {
                FileTypes = FilePickerFileType.Images,
                PickerTitle = "Choose an activity image"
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
                imgActivityPreview.Source = ImageSource.FromFile(fullPath);
            }
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Could not load image: {ex.Message}", "OK");
        }
    }

    private async void OnSetDefaultImagePath(
        object sender, EventArgs e)
    {
        try
        {
            var folderResult =
                await FolderPicker.Default
                    .PickAsync(
                        CancellationToken.None);

            if (!folderResult.IsSuccessful)
                return;

            string folder = folderResult.Folder.Path;
            if (string.IsNullOrWhiteSpace(folder))
                return;

            DeviceLocalTextStore.Set(DefaultImagePathKey, folder);

            if (lblDefaultPath != null)
                lblDefaultPath.Text =
                    $"Default: {folder}";

            await DisplayAlert(
                "Default Path Set",
                $"Default image folder:\n{folder}",
                "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", ex.Message, "OK");
        }
    }

    private async void OnBrowseAndCopyToDefault(
        object sender, EventArgs e)
    {
        try
        {
            string defaultPath = DeviceLocalTextStore.Get(DefaultImagePathKey);
            if (string.IsNullOrWhiteSpace(defaultPath) ||
                !Directory.Exists(defaultPath))
            {
                await DisplayAlert(
                    "No Default Path",
                    "Please set a default image path first " +
                    "using \"Set Default Image Path\".",
                    "OK");
                return;
            }

            var result = await FilePicker.PickAsync(
                new PickOptions
                {
                    FileTypes = FilePickerFileType.Images,
                    PickerTitle = "Pick image to copy to default folder"
                });
            if (result == null) return;

            string destFolder = GetImagesFolderPath();
            Directory.CreateDirectory(destFolder);
            string origName = Path.GetFileName(result.FullPath);

            // Resolve unique name for default folder
            string defaultDest =
                Path.Combine(defaultPath, origName);
            string finalName = origName;
            if (File.Exists(defaultDest))
            {
                // Same name different file — increment
                finalName = GetUniqueFileName(
                    defaultPath, origName);
                defaultDest = Path.Combine(
                    defaultPath, finalName);
            }

            // Copy to default folder
            File.Copy(result.FullPath, defaultDest);

            // Copy to ActivityImages with same
            // final name
            string destPath =
                Path.Combine(destFolder, finalName);
            if (!File.Exists(destPath))
            {
                using var src =
                    await result.OpenReadAsync();
                using var dst = File.Create(destPath);
                await src.CopyToAsync(dst);
            }

            _selectedImageFilename = finalName;
            imgActivityPreview.Source =
                ImageSource.FromFile(destPath);
            await DisplayAlert(
                "Image Set",
                $"\"{finalName}\" copied to ActivityImages and assigned.",
                "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", ex.Message, "OK");
        }
    }

    private async void OnSetToBlack(object sender, EventArgs e)
    {
        try
        {
            string destFolder = GetImagesFolderPath();
            Directory.CreateDirectory(destFolder);

            string filename = $"black_{DateTime.Now.Ticks}.png";
            string fullPath = Path.Combine(destFolder, filename);

            // Create a 1x1 black PNG image
            using (var stream = File.Create(fullPath))
            {
                byte[] blackPng = new byte[]
                {
                    0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, // PNG signature
                    0x00, 0x00, 0x00, 0x0D, // IHDR length
                    0x49, 0x48, 0x44, 0x52, // IHDR
                    0x00, 0x00, 0x00, 0x01, // width = 1
                    0x00, 0x00, 0x00, 0x01, // height = 1
                    0x08, 0x02, // bit depth = 8, color type = 2 (RGB)
                    0x00, 0x00, 0x00, // compression, filter, interlace
                    0x90, 0x77, 0x53, 0xDE, // IHDR CRC
                    0x00, 0x00, 0x00, 0x0C, // IDAT length
                    0x49, 0x44, 0x41, 0x54, // IDAT
                    0x08, 0xD7, 0x63, 0x60, 0x60, 0x60, 0x00, 0x00, 0x00, 0x04, 0x00, 0x01, // compressed black pixel
                    0x27, 0x34, 0x27, 0x0A, // IDAT CRC
                    0x00, 0x00, 0x00, 0x00, // IEND length
                    0x49, 0x45, 0x4E, 0x44, // IEND
                    0xAE, 0x42, 0x60, 0x82  // IEND CRC
                };
                await stream.WriteAsync(blackPng, 0, blackPng.Length);
            }

            _selectedImageFilename = filename;
            imgActivityPreview.Source = ImageSource.FromFile(fullPath);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Could not create black image: {ex.Message}", "OK");
        }
    }

    private async void OnAiGenerators(object sender, EventArgs e)
    {
        string action = await DisplayActionSheet("AI Generators", "Cancel", null,
            "ChatGPT (DALL-E)",
            "Bing Image Creator",
            "Leonardo.ai",
            "Midjourney");

        if (string.IsNullOrEmpty(action) || action == "Cancel") return;

        string url = action switch
        {
            "ChatGPT (DALL-E)" => "https://chat.openai.com",
            "Bing Image Creator" => "https://www.bing.com/images/create",
            "Leonardo.ai" => "https://leonardo.ai",
            "Midjourney" => "https://www.midjourney.com",
            _ => ""
        };

        if (!string.IsNullOrEmpty(url))
            await Launcher.OpenAsync(url);
    }

    private async void OnDownloadFromUrl(object sender, EventArgs e)
    {
        string url = txtImageUrl.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(url))
        {
            await DisplayAlert("Required", "Please enter an image URL.", "OK");
            return;
        }

        try
        {
            using var httpClient = new HttpClient();
            var imageBytes = await httpClient.GetByteArrayAsync(url);

            string destFolder = GetImagesFolderPath();
            Directory.CreateDirectory(destFolder);

            string extension = Path.GetExtension(url);
            if (string.IsNullOrEmpty(extension))
                extension = ".png";

            string filename = $"activity_{DateTime.Now.Ticks}{extension}";
            string fullPath = Path.Combine(destFolder, filename);

            await File.WriteAllBytesAsync(fullPath, imageBytes);

            _selectedImageFilename = filename;
            imgActivityPreview.Source = ImageSource.FromFile(fullPath);

            await DisplayAlert("Success", "Image downloaded successfully!", "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Could not download image: {ex.Message}", "OK");
        }
    }

    private Activity BuildExpRecommendationDraft()
    {
        return new Activity
        {
            Id = _activity.Id, Username = _auth.CurrentUsername, Game = _gameId,
            Name = (txtActivityName.Text ?? "").ReplaceLineEndings("\n"),
            Notes = _activity.Notes, Category = _activity.Category,
            DisplayDaysOfWeek = _activity.DisplayDaysOfWeek,
            DisplayDayOfMonth = _activity.DisplayDayOfMonth,
            RewardType = pickerRewardType.SelectedIndex == 1 ? "PercentOfLevel" : "Fixed",
            MeaningfulUntilLevel = int.TryParse((txtMeaningfulLevel.Text ?? "").ReplaceLineEndings("\n"), out int meaningful) ? meaningful : _activity.MeaningfulUntilLevel,
            ExpGain = pickerRewardType.SelectedIndex == 1 ? 0 : switchCustomExp.IsToggled
                ? (int.TryParse((txtFixedExp.Text ?? "").ReplaceLineEndings("\n"), out int fixedExp) ? fixedExp : _activity.ExpGain)
                : (int.TryParse((txtMeaningfulLevel.Text ?? "").ReplaceLineEndings("\n"), out int level) && level is >= 1 and <= 100 ? ExpAwarder.FixedExpForMeaningfulLevel(level) : 0),
            PercentOfLevel = double.TryParse((txtPercentOfLevel.Text ?? "").ReplaceLineEndings("\n"), out double percent) ? percent : _activity.PercentOfLevel,
            PercentCutoffLevel = int.TryParse((txtPercentCutoff.Text ?? "").ReplaceLineEndings("\n"), out int cutoff) ? cutoff : _activity.PercentCutoffLevel,
            Multiplier = _activity.Multiplier,
            StopsContributingAtLevel = int.TryParse((txtStopContributing.Text ?? "").ReplaceLineEndings("\n"), out int stop) ? stop : null
        };
    }

    private async void OnRecommendExp(object sender, EventArgs e) =>
        await ActivityExpRecommendationFlow.CopyAsync(this, _gameId, BuildExpRecommendationDraft());

    private async void OnPasteExpRecommendation(object sender, EventArgs e) =>
        await ActivityExpRecommendationFlow.PasteAsync(this, _gameId, _auth.CurrentUsername,
            BuildExpRecommendationDraft, row =>
        {
            pickerRewardType.SelectedIndex = row.RewardType == "PercentOfLevel" ? 1 : 0;
            if (row.RewardType == "Fixed")
            {
                txtMeaningfulLevel.Text = row.MeaningfulLevel.ToString();
                switchCustomExp.IsToggled = row.CustomExp.HasValue;
                if (row.CustomExp.HasValue) txtFixedExp.Text = row.CustomExp.Value.ToString();
            }
            else txtPercentOfLevel.Text = row.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            txtStopContributing.Text = row.StopLevel?.ToString() ?? "";
        });

    private async void OnAddActivity(object sender, EventArgs e)
    {
        string activityName = (txtActivityName.Text ?? "").ReplaceLineEndings("\n").Trim();
        string category = pickerCategory.SelectedItem?.ToString() ?? "Misc";
        
        // Don't allow saving with "New Category" as the category
        if (category == NewCategoryOption)
        {
            await DisplayAlert("Invalid Category", "Please select or create a valid category.", "OK");
            return;
        }

        if (string.IsNullOrEmpty(activityName))
        {
            await DisplayAlert("Required", "Please enter an activity name.", "OK");
            return;
        }

        bool isPercentType = pickerRewardType.SelectedIndex == 1;
        int? stopLevel = null;
        string stopText = (txtStopContributing.Text ?? "").ReplaceLineEndings("\n").Trim();
        if (stopText.Length > 0)
        {
            if (!int.TryParse(stopText, out int parsedStop) || parsedStop is < 1 or > 100)
            {
                await DisplayAlert("Invalid stop level", "Enter a level from 1 to 100 or leave it empty.", "OK");
                return;
            }
            stopLevel = parsedStop;
        }
        _activity.StopsContributingAtLevel = stopLevel;
        bool wasPenalty = _activity.ExpGain < 0 ||
            (_activity.RewardType == "PercentOfLevel" && _activity.PercentOfLevel < 0) ||
            string.Equals(_activity.Category, "Negative", StringComparison.OrdinalIgnoreCase);
        bool legacyUnmarkedFixed = _activity.RewardType == "Fixed" &&
            !_activity.IsCustomExpOverride && !ExpAwarder.UsesMeaningfulLevelFormula(_activity);
        int originalExpGain = _activity.ExpGain;

        if (isPercentType)
        {
            // Percent of level type
            if (!double.TryParse((txtPercentOfLevel.Text ?? "").ReplaceLineEndings("\n"), out double percent) || percent == 0)
            {
                await DisplayAlert("Required", "Please enter a valid percent (e.g., 1 for 1%, -0.03 for negative 0.03%)", "OK");
                return;
            }
            
            int cutoff = 100;
            if (!int.TryParse((txtPercentCutoff.Text ?? "").ReplaceLineEndings("\n"), out cutoff) || cutoff < 1 || cutoff > 100)
            {
                cutoff = 100;
            }

            _activity.RewardType = "PercentOfLevel";
            _activity.IsCustomExpOverride = false;
            _activity.PercentOfLevel = percent;
            _activity.PercentCutoffLevel = cutoff;
            _activity.ExpGain = 0; // Dynamic calculation
            if (wasPenalty && percent >= 0)
            {
                await DisplayAlert("Penalty reward", "A penalty must keep a negative percent.", "OK");
                return;
            }
        }
        else
        {
            // Fixed EXP type
            _activity.RewardType = "Fixed";
            if (!int.TryParse((txtMeaningfulLevel.Text ?? "").ReplaceLineEndings("\n"), out int meaningful) || meaningful is < 1 or > 100)
            {
                await DisplayAlert("Invalid level", "Meaningful level must be 1–100.", "OK");
                return;
            }
            _activity.MeaningfulUntilLevel = meaningful;
            if (switchCustomExp.IsToggled)
            {
                if (!int.TryParse((txtFixedExp.Text ?? "").ReplaceLineEndings("\n"), out int fixedExp))
                {
                    await DisplayAlert("Invalid EXP", "Enter a whole number for custom EXP.", "OK");
                    return;
                }
                _activity.ExpGain = fixedExp;
                _activity.IsCustomExpOverride = !(legacyUnmarkedFixed && fixedExp == originalExpGain);
            }
            else
            {
                _activity.ExpGain = ExpAwarder.FixedExpForMeaningfulLevel(meaningful);
                _activity.IsCustomExpOverride = false;
            }
            if (wasPenalty && _activity.ExpGain >= 0)
            {
                await DisplayAlert("Penalty reward", "A penalty must keep a negative explicit EXP amount.", "OK");
                return;
            }
        }

        string? expError = ExpAwarder.ValidateExpSettings(_activity.RewardType,
            _activity.ExpGain, _activity.PercentOfLevel, _activity.PercentCutoffLevel,
            _activity.Multiplier, _activity.StopsContributingAtLevel);
        if (expError != null)
        {
            await DisplayAlert("Invalid EXP settings", expError, "OK");
            return;
        }

        // Combine date and time into single DateTime values
        DateTime? startDateTime = chkStartDate.IsChecked
            ? dateStart.Date.Add(timeStart.Time)
            : null;

        DateTime? endDateTime = chkEndDate.IsChecked
            ? dateEnd.Date.Add(timeEnd.Time)
            : null;

        try
        {
            bool newStreakTracked = chkStreakTracked.IsChecked;
            int streakTargetDays = 365;

            if (newStreakTracked &&
                (!int.TryParse(txtStreakTargetDays.Text, out streakTargetDays) || streakTargetDays <= 0))
            {
                await DisplayAlert("Required", "Please enter a valid streak target greater than 0.", "OK");
                return;
            }

            if (newStreakTracked)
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

            // *** HANDLE STREAK CONTAINER CONVERSION ***
            bool convertingToStreak = newStreakTracked && !_wasStreakTracked;
            bool convertingFromStreak = !newStreakTracked && _wasStreakTracked && _wasStreakContainer;

            if (convertingToStreak)
            {
                // Converting TO a streak container
                bool confirm = await DisplayAlert(
                    "Convert to Streak Activity?",
                    $"This will:\n" +
                    $"• Make '{(_activity.IsImageOnly ? ActivityNameView.Text(_activity) : activityName)}' its own category when active\n" +
                    $"• Track each day as a streak attempt\n" +
                    (chkIsPossible.IsChecked
                        ? "• Save these settings until the activity is moved to Active\n\n"
                        : "• Start your first attempt automatically\n\n") +
                    $"Continue?",
                    "Convert",
                    "Cancel");

                if (!confirm)
                {
                    chkStreakTracked.IsChecked = false;
                    return;
                }

                _activity.OriginalCategory = category;
                _activity.Category = activityName; // Activity becomes its own category
                _activity.IsStreakContainer = true;
                _activity.IsStreakTracked = true;
                _activity.NoHabitTarget = true; // Streak containers don't need habit targets
            }
            else if (convertingFromStreak)
            {
                // Converting FROM a streak container back to normal
                _activity.Category = category;
                _activity.IsStreakContainer = false;
                _activity.IsStreakTracked = false;
                // Keep OriginalCategory for reference
            }
            else
            {
                // Normal update - but handle category correctly for existing streak containers
                if (_activity.IsStreakContainer && newStreakTracked)
                {
                    // Still a streak container - category should stay as the activity name
                    _activity.Category = activityName;
                    // But update OriginalCategory if user changed the picker
                    _activity.OriginalCategory = category;
                }
                else
                {
                    _activity.Category = category;
                }
                _activity.IsStreakTracked = newStreakTracked;
            }

            // Update other fields
            _activity.Name = activityName;
            _activity.Notes = (txtActivityNotes.Text ?? "").ReplaceLineEndings("\n");
            _activity.ImagePath = _selectedImageFilename ?? "";
            _activity.StartDate = startDateTime;
            _activity.EndDate = endDateTime;

            bool wasZeroCountBefore = _activity.IsZeroCount;
            bool isZeroCountNow = chkIsZeroCount.IsChecked && !_activity.IsStreakContainer;

            _activity.IsZeroCount = isZeroCountNow;
            _activity.IsPossible = isZeroCountNow ? false : chkIsPossible.IsChecked;
            if (isZeroCountNow && !wasZeroCountBefore)
            {
                _activity.TimesCompleted = 0;
                _activity.ZeroCountCompletedAt = null;
                _activity.Category = "Zero Counts";
                chkIsPossible.IsChecked = false;
            }
            _activity.ShowTimesCompletedBadge = chkShowTimesCompleted.IsChecked;
            _activity.ShowStreakAsDaysSinceStarted = chkShowStreakAsDaysSinceStarted.IsChecked;
            _activity.StreakTargetDays = newStreakTracked ? streakTargetDays : 365;
            _activity.StreakTotalDaysCap = int.TryParse(txtStreakTotalDaysCap.Text, out int cap) ? Math.Max(0, cap) : 0;
            _activity.StreakCapReachedNote = txtStreakCapReachedNote.Text?.Trim() ?? "";
            if (_activity.PendingStreakAttempt && !newStreakTracked)
                CappedPossibleService.ClearPendingStreak(_activity);

            // Only update habit target if not a streak container
            if (!_activity.IsStreakContainer)
            {
                _activity.NoHabitTarget = chkNoHabitTarget.IsChecked;

                // Handle habit target date with tracking
                var newTargetDate = chkHasHabitTarget.IsChecked ? dateHabitTarget.Date : (DateTime?)null;

                if (newTargetDate.HasValue)
                {
                    if (!_activity.HabitTargetFirstSet.HasValue)
                    {
                        _activity.HabitTargetFirstSet = DateTime.Now;
                    }
                    else if (_activity.HabitTargetDate.HasValue && newTargetDate.Value > _activity.HabitTargetDate.Value)
                    {
                        _activity.HabitTargetPostponeCount++;
                    }
                    _activity.HabitTargetDate = newTargetDate;
                }
                else
                {
                    _activity.HabitTargetDate = null;
                }
            }

            // Save display days settings
            if (_displayDaysSelector != null)
            {
                _activity.DisplayDaysOfWeek = _displayDaysSelector.GetDisplayDaysOfWeek();
                _activity.DisplayDayOfMonth = _displayDaysSelector.GetDisplayDayOfMonth();
            }
            if (_chkExcludeFromNotEveryDaySection != null)
            {
                _activity.ExcludeFromNotEveryDaySection = _chkExcludeFromNotEveryDaySection.IsChecked;
            }
            if (_chkIsToBeTested != null)
            {
                _activity.IsToBeTested = _chkIsToBeTested.IsChecked;
            }
            _activity.ManualPriority = ParseManualPriority(_entryManualPriority?.Text);
            _activity.IsCalibrationLocked = chkCalibrationLocked.IsChecked;

            await _activities.UpdateActivityAsync(_activity);

            // Start first streak attempt if converting to streak container
            if (convertingToStreak && !_activity.IsPossible && _streaks != null)
            {
                await _streaks.StartNewStreakAsync(
                    _auth.CurrentUsername,
                    _gameId,
                    _activity.Id,
                    _activity.Name);

                await DisplayAlert("Streak Activity Created! 🔥",
                    "This is now a streak activity.\n\n" +
                    $"Navigate to its category to see your attempts and record daily progress.",
                    "OK");
            }

            await Navigation.PopModalAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", $"Could not update activity: {ex.Message}", "OK");
        }
    }

    private async void OnCancel(object sender, EventArgs e)
    {
        await Navigation.PopModalAsync();
    }

    private static int? ParseManualPriority(string? value)
    {
        return int.TryParse(value?.Trim(), out int priority) && priority > 0
            ? priority
            : null;
    }

    private static string GetUniqueFileName(
        string folder, string filename)
    {
        string ext = Path.GetExtension(filename);
        string nameNoExt =
            Path.GetFileNameWithoutExtension(
                filename);

        // Check if name already ends with
        // a number e.g. "pizza1" or "pizza 1"
        // Strip trailing digits to get base name
        int suffixNum = 1;
        string baseName = nameNoExt;

        // Try to parse existing trailing number
        int i = nameNoExt.Length - 1;
        while (i >= 0 &&
            char.IsDigit(nameNoExt[i]))
            i--;

        if (i < nameNoExt.Length - 1)
        {
            // Has trailing digits
            string numPart =
                nameNoExt[(i + 1)..];
            string namePart =
                nameNoExt[..(i + 1)];
            if (int.TryParse(numPart,
                out int existingNum))
            {
                baseName = namePart;
                suffixNum = existingNum + 1;
            }
        }

        // Find a unique name
        string candidate =
            Path.Combine(folder,
                $"{baseName}{suffixNum}{ext}");
        while (File.Exists(candidate))
        {
            suffixNum++;
            candidate = Path.Combine(folder,
                $"{baseName}{suffixNum}{ext}");
        }

        return Path.GetFileName(candidate);
    }

    private static string GetImagesFolderPath()
    {
        return Path.Combine(FileSystem.AppDataDirectory, "ActivityImages");
    }

    private static string GetFullImagePath(string filename)
    {
        if (string.IsNullOrEmpty(filename))
            return "";

        // If it's already a full path (old data), return as-is
        if (Path.IsPathRooted(filename))
            return filename;

        // Otherwise construct full path from filename
        return Path.Combine(GetImagesFolderPath(), filename);
    }
}
