using Bannister.Models;
using Bannister.Services;

namespace Bannister.Views;

[QueryProperty(nameof(GameId), "gameId")]
public partial class ExpLogPage : Bannister.Views.ModeThemedPage
{
    private readonly AuthService _auth;
    private readonly DatabaseService _db;
    private string _gameId = string.Empty;
    private List<ExpLogViewModel> _viewModels = new();

    public string GameId
    {
        get => _gameId;
        set
        {
            _gameId = value;
            OnPropertyChanged();
            System.Diagnostics.Debug.WriteLine($"ExpLogPage: GameId set to '{_gameId}'");
        }
    }

    public ExpLogPage(AuthService auth, DatabaseService db)
    {
        InitializeComponent();
        _auth = auth;
        _db = db;
        
        System.Diagnostics.Debug.WriteLine("ExpLogPage: Constructor called");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        System.Diagnostics.Debug.WriteLine($"ExpLogPage: OnAppearing - GameId = '{_gameId}'");
        await LoadLogAsync();
    }

    private async Task LoadLogAsync()
    {
        if (string.IsNullOrEmpty(_gameId))
        {
            System.Diagnostics.Debug.WriteLine("ExpLogPage: GameId is empty, cannot load logs");
            return;
        }

        System.Diagnostics.Debug.WriteLine($"ExpLogPage: Loading logs for user '{_auth.CurrentUsername}', game '{_gameId}'");

        await RefreshStatsAsync();

        // Get logs
        var logs = await _db.GetExpLogsForGameAsync(_auth.CurrentUsername, _gameId);
        System.Diagnostics.Debug.WriteLine($"ExpLogPage: Retrieved {logs.Count} log entries");

        if (logs.Count > 0)
        {
            System.Diagnostics.Debug.WriteLine($"ExpLogPage: First log entry: {logs[0].ActivityName}, {logs[0].DeltaExp} EXP");
        }
        
        var activities = _db.IsReadOnly
            ? await _db.ReadExistingColumnsAsync<Activity>(
                "WHERE [Username] = ? AND [Game] = ?", _auth.CurrentUsername, _gameId)
            : await (await _db.GetConnectionAsync()).Table<Activity>()
                .Where(a => a.Username == _auth.CurrentUsername && a.Game == _gameId)
                .ToListAsync();
        var activityMap = activities.ToDictionary(
            a => a.Id, a => a);

        _viewModels = logs.Select(log =>
        {
            activityMap.TryGetValue(log.ActivityId,
                out var act);
            return new ExpLogViewModel
            {
                Id = log.Id,
                ActivityId = log.ActivityId,
                ActivityName = act == null ? $"Activity #{log.ActivityId}" : log.ActivityName,
                ExpEarned = log.DeltaExp,
                ExecutedAtText = log.LoggedAtDisplay,
                LevelBefore = log.LevelBefore,
                LevelAfter = log.LevelAfter,
                IsImageOnly = act?.IsImageOnly ?? false,
                ImagePath = act?.ImagePath ?? ""
            };
        }).ToList();

        System.Diagnostics.Debug.WriteLine($"ExpLogPage: Created {_viewModels.Count} view models");

        logList.ItemsSource = _viewModels;
        
        System.Diagnostics.Debug.WriteLine("ExpLogPage: Logs loaded successfully");
    }

    private async Task RefreshStatsAsync()
    {
        var totals = await new ExpService(_db).GetExpTotalsAsync(_auth.CurrentUsername, _gameId);
        var todayExp = await _db.GetExpEarnedTodayAsync(_auth.CurrentUsername, _gameId);
        var weekExp = await _db.GetExpEarnedThisWeekAsync(_auth.CurrentUsername, _gameId);

        System.Diagnostics.Debug.WriteLine($"ExpLogPage: Stats - Effective: {totals.EffectiveExp}, Held: {totals.HeldExp}, Today: {todayExp}, Week: {weekExp}");

        lblTotalExp.Text = totals.HeldExp > 0
            ? $"{totals.EffectiveExp:N0} ({totals.HeldExp:N0} held)"
            : totals.EffectiveExp.ToString("N0");
        lblTotalExp.FontSize = totals.HeldExp > 0 ? 13 : 18;
        lblTotalExp.LineBreakMode = LineBreakMode.WordWrap;
        lblTodayExp.Text = todayExp.ToString("N0");
        lblWeekExp.Text = weekExp.ToString("N0");
    }

    private async void OnDeleteClicked(object sender, EventArgs e)
    {
        if (sender is Button btn && btn.BindingContext is ExpLogViewModel vm)
        {
            await DeleteLogEntryAsync(vm);
        }
    }

    protected override void OnDisappearing()
    {
        foreach (var item in _viewModels) item.Revealed = false;
        base.OnDisappearing();
    }

    private void OnRevealClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ExpLogViewModel item })
            item.Revealed = !item.Revealed;
    }

    private void OnRevealedNameTapped(object sender, TappedEventArgs e)
    {
        if (sender is Label { BindingContext: ExpLogViewModel item } && item.IsImageOnly)
            item.Revealed = false;
    }

    private void OnFullNameClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ExpLogViewModel item } &&
            item.IsImageOnly && item.Revealed)
            ActivityNameView.ShowFullName(this, item.ActivityName);
    }

    private async Task DeleteLogEntryAsync(ExpLogViewModel vm)
    {
        bool confirm = await DisplayAlert(
            "Delete Entry?",
            $"Delete '{(vm.IsImageOnly ? "Private activity" : vm.ActivityName)}' ({vm.ExpEarned:+#;-#;0} EXP)?\n\nThis will remove the EXP from your total.",
            "Delete",
            "Cancel");

        if (!confirm) return;

        try
        {
            if (!await ExpAwarder.Current.DeleteLogEntryAsync(_auth.CurrentUsername, _gameId, vm.Id))
            {
                await DisplayAlert("Error", "Log entry not found.", "OK");
                return;
            }

            // Remove from UI
            _viewModels.Remove(vm);
            logList.ItemsSource = null;
            logList.ItemsSource = _viewModels;

            // Refresh stats
            await RefreshStatsAsync();

            await DisplayAlert("Deleted", $"Removed {vm.ExpEarned:+#;-#;0} EXP from your total.", "OK");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DELETE LOG] Error: {ex.Message}");
            await DisplayAlert("Error", $"Failed to delete: {ex.Message}", "OK");
        }
    }

    private async void OnBackClicked(object sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("..");
    }
}

public class ExpLogViewModel : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private bool _revealed;
    public bool Revealed
    {
        get => _revealed;
        set
        {
            if (_revealed == value) return;
            _revealed = value;
            PropertyChanged?.Invoke(this, new(nameof(Revealed)));
            PropertyChanged?.Invoke(this, new(nameof(ShowName)));
            PropertyChanged?.Invoke(this, new(nameof(ShowPlaceholder)));
            PropertyChanged?.Invoke(this, new(nameof(ShowImage)));
            PropertyChanged?.Invoke(this, new(nameof(RevealButtonText)));
        }
    }
    public int Id { get; set; }
    public int ActivityId { get; set; }
    public string ActivityName { get; set; } = string.Empty;
    public bool IsImageOnly { get; set; }
    public string ImagePath { get; set; } = "";
    public bool ShowImage => IsImageOnly && !Revealed && File.Exists(ResolvedImagePath);
    public bool ShowName => !IsImageOnly || Revealed;
    public bool ShowPlaceholder => IsImageOnly && !ShowImage && !Revealed;
    public string RevealButtonText => Revealed ? "Hide" : "👁";
    public string ResolvedImagePath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ImagePath))
                return "";
            if (Path.IsPathRooted(ImagePath))
            {
                if (File.Exists(ImagePath))
                    return ImagePath;
                return Path.Combine(
                    FileSystem.AppDataDirectory,
                    "ActivityImages",
                    Path.GetFileName(ImagePath));
            }
            return Path.Combine(
                FileSystem.AppDataDirectory,
                "ActivityImages",
                ImagePath);
        }
    }
    public int ExpEarned { get; set; }
    public string ExecutedAtText { get; set; } = "unknown date";
    public int LevelBefore { get; set; }
    public int LevelAfter { get; set; }

    public bool LeveledUp => LevelAfter > LevelBefore;
    
    public string LevelChangeText => LeveledUp 
        ? $"Level {LevelBefore} → {LevelAfter} 🎉" 
        : $"Level {LevelAfter}";
        
    public string ExpText => ExpEarned >= 0 ? $"+{ExpEarned} EXP" : $"{ExpEarned} EXP";
    public string ExpColor => ExpEarned >= 0 ? AppColors.Hex(ThemeKey.SuccessButtonBackground) : AppColors.Hex(ThemeKey.ErrorButtonBackground);
}
