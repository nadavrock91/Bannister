using SQLite;

namespace Bannister.Models;

[Table("game_activities")]
public class Activity
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public string Username { get; set; } = "";

    public string Game { get; set; } = "";

    public string Name { get; set; } = "";

    public int ExpGain { get; set; } = 10;

    /// <summary>Whether the user explicitly selected Custom EXP amount for a Fixed reward.</summary>
    public bool IsCustomExpOverride { get; set; }

    /// <summary>Exclude this activity from EXP calibration recommendations and changes.</summary>
    public bool IsCalibrationLocked { get; set; }

    /// <summary>At this game level and above, completion still counts but awards no EXP.</summary>
    public int? StopsContributingAtLevel { get; set; }

    public int MeaningfulUntilLevel { get; set; } = 100;

    public string ImagePath { get; set; } = "";

    /// <summary>
    /// Text description of what image should
    /// represent this activity. Set via Batch
    /// Image Assign from LLM suggestions.
    /// </summary>
    public string ImageIdea { get; set; } = "";

    public string Category { get; set; } = "Misc";

    public bool IsZeroCount { get; set; } = false;

    public DateTime? ZeroCountCompletedAt { get; set; }

    // Start/End dates now include time in the DateTime value
    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }

    public int Multiplier { get; set; } = 1;

    public bool IsActive { get; set; } = true;

    // Possible activity - idea for future, not yet active
    public bool IsPossible { get; set; } = false;

    /// <summary>Why a newly created activity was placed in Possible; zero means a normal Possible activity.</summary>
    public int CappedPossibleLevel { get; set; }
    public string CappedPossibleGameId { get; set; } = "";
    public int CappedPossibleCapId { get; set; }
    public bool CappedPossibleIsEscalation { get; set; }
    public bool CappedPossiblePromptPending { get; set; }
    public bool CappedPossibleReleaseNotified { get; set; }

    /// <summary>Streak settings to apply only when this Possible activity becomes Active.</summary>
    public bool PendingStreakAttempt { get; set; }
    public int PendingStreakTargetDays { get; set; }
    public int PendingStreakTotalDaysCap { get; set; }
    public string PendingStreakCapReachedNote { get; set; } = "";
    public string PendingStreakCategory { get; set; } = "";
    public string PendingStreakOriginalCategory { get; set; } = "";
    public bool PendingStreakAutoIncrement { get; set; }
    public bool PendingStreakShowAsDaysSinceStarted { get; set; }

    /// <summary>True for a generated one-click escalation unlock activity.</summary>
    public bool IsLevelUnlock { get; set; } = false;

    /// <summary>The escalation cap unlocked by this generated activity.</summary>
    public int LevelUnlockCapId { get; set; } = 0;

    // Activity has not been tried in real life yet
    public bool IsToBeTested { get; set; } = false;

    // Optional manual display priority. Lower numbers appear first; null uses default sorting.
    public int? ManualPriority { get; set; }

    // Reward type: "Fixed" (based on MeaningfulUntilLevel) or "PercentOfLevel" (dynamic)
    public string RewardType { get; set; } = "Fixed";
    
    // For PercentOfLevel type: percentage of EXP needed for current level (default 1%)
    public double PercentOfLevel { get; set; } = 1.0;
    
    // For PercentOfLevel type: level at which percent scaling stops (uses this level's value from then on)
    public int PercentCutoffLevel { get; set; } = 100;

    // Streak tracking
    public bool IsStreakTracked { get; set; } = false;
    
    // If true, streak auto-increments daily without needing to click the activity
    public bool IsStreakAutoIncrement { get; set; } = false;

    /// <summary>
    /// Target day count shown on streak attempt cards. When an active attempt reaches this exact count,
    /// the user is prompted to choose the next target.
    /// </summary>
    public int StreakTargetDays { get; set; } = 365;

    /// <summary>
    /// "Enough is enough" cap — total days across ALL attempts combined.
    /// When the sum reaches this, the active attempt card turns red.
    /// 0 = not set (no cap).
    /// </summary>
    public int StreakTotalDaysCap { get; set; } = 0;

    /// <summary>
    /// What to do when StreakTotalDaysCap is reached. Shown as a banner on the streak container header.
    /// </summary>
    public string StreakCapReachedNote { get; set; } = "";
    
    /// <summary>
    /// If true, this activity is a "streak container" - it becomes a category and 
    /// displays each streak attempt as a separate card rather than the activity itself.
    /// </summary>
    public bool IsStreakContainer { get; set; } = false;
    
    /// <summary>
    /// For streak container activities, stores the original category before conversion.
    /// </summary>
    public string OriginalCategory { get; set; } = "";
    
    // ============ LEVEL CAP SETTINGS ============
    
    /// <summary>
    /// If true, this activity enforces a level cap until streak requirement is met.
    /// </summary>
    public bool HasLevelCap { get; set; } = false;

    [Ignore]
    public LevelCapKey CapKey => new(false, Id);
    
    /// <summary>
    /// The level at which progress is capped until streak requirement is met.
    /// EXP cannot accumulate past this level's threshold.
    /// </summary>
    public int LevelCapAt { get; set; } = 0;
    
    /// <summary>
    /// The streak (consecutive days) required to unlock past the level cap.
    /// </summary>
    public int LevelCapStreakRequired { get; set; } = 7;
    
    /// <summary>
    /// If true, breaking the streak will reset level back to LevelCapAt.
    /// </summary>
    public bool LevelDownOnStreakBreak { get; set; } = false;
    
    /// <summary>
    /// Returns true if the level cap is currently active (has cap but streak not met)
    /// </summary>
    [Ignore]
    public bool IsLevelCapActive => HasLevelCap && DisplayDayStreak < LevelCapStreakRequired;

    // Auto-award settings
    [Indexed]
    public bool IsAutoAward { get; set; } = false;
    
    public string AutoAwardFrequency { get; set; } = "None";  // "Daily", "Weekly", "Monthly", "None"
    
    public string AutoAwardDays { get; set; } = "";  // Comma-separated: "Monday,Wednesday,Friday"
    
    public DateTime? LastAutoAwarded { get; set; }  // Last time it was auto-awarded

    public int AutoSuggestThreshold { get; set; } = 30;

    // Habit Tracking (for building habits through repetition)
    public string HabitType { get; set; } = "None";  // "None", "Daily", "Weekly", "Monthly"
    
    public int HabitStreak { get; set; } = 0;  // Current streak count
    
    public DateTime? LastHabitDate { get; set; }  // Last date habit was recorded
    
    /// <summary>
    /// Which attempt number this streak is on (increments when streak resets)
    /// </summary>
    public int StreakAttemptNumber { get; set; } = 1;
    
    /// <summary>
    /// When the current streak started
    /// </summary>
    public DateTime? StreakStartDate { get; set; }

    // Aliases for ViewModel compatibility
    [Ignore]
    public int StreakCount
    {
        get => HabitStreak;
        set => HabitStreak = value;
    }

    /// <summary>
    /// How many times this activity has been completed (increments each time EXP is gained)
    /// </summary>
    public int TimesCompleted { get; set; } = 0;

    /// <summary>
    /// Whether to show the TimesCompleted badge on the activity card
    /// </summary>
    public bool ShowTimesCompletedBadge { get; set; } = false;
    
    /// <summary>
    /// Optional notes/description for this activity
    /// </summary>
    private string _notes = "";
    public string Notes 
    { 
        get => _notes ?? ""; 
        set => _notes = value ?? ""; 
    }
    
    /// <summary>
    /// Returns true if activity has notes content
    /// </summary>
    [Ignore]
    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);
    
    /// <summary>
    /// Returns a preview of the notes (first 50 chars)
    /// </summary>
    [Ignore]
    public string NotesPreview => HasNotes 
        ? (Notes.Length > 50 ? Notes.Substring(0, 50) + "..." : Notes) 
        : "";
    
    /// <summary>
    /// Returns true if this activity has achieved habit status based on its type
    /// </summary>
    [Ignore]
    public bool IsHabit
    {
        get
        {
            // All thresholds are now in days
            return HabitType switch
            {
                "Daily" => HabitStreak >= 7,       // 7 consecutive days
                "Weekly" => HabitStreak >= 28,     // 4 weeks = 28 days
                "Monthly" => HabitStreak >= 90,    // 3 months ≈ 90 days
                _ => false
            };
        }
    }
    
    /// <summary>
    /// Returns progress percentage towards habit status (0-100)
    /// </summary>
    [Ignore]
    public int HabitProgress
    {
        get
        {
            // All targets are now in days
            int target = HabitType switch
            {
                "Daily" => 7,       // 7 days
                "Weekly" => 28,     // 28 days (4 weeks)
                "Monthly" => 90,    // 90 days (3 months)
                _ => 1
            };
            return Math.Min(100, (int)(HabitStreak * 100.0 / target));
        }
    }

    // Habit Target Date - by when user wants to turn this activity into a habit
    public DateTime? HabitTargetDate { get; set; }
    
    // If true, user explicitly doesn't want this activity as a habit
    public bool NoHabitTarget { get; set; } = false;
    
    // When the habit target was first set (to track total days)
    public DateTime? HabitTargetFirstSet { get; set; }
    
    // How many times the target has been postponed/reset
    public int HabitTargetPostponeCount { get; set; } = 0;
    
    /// <summary>
    /// Returns true if this activity needs a habit decision (neither target date nor opted out).
    /// Auto-award activities and activities that are already habits are excluded.
    /// </summary>
    [Ignore]
    public bool NeedsHabitDecision => !NoHabitTarget && !HabitTargetDate.HasValue && ExpGain > 0 && Category != "Negative" && !IsAutoAward && !IsHabit;
    
    /// <summary>
    /// Returns true if the habit target date has passed AND the activity hasn't become a habit yet.
    /// If the activity is already a habit, we don't need to prompt about expired target.
    /// </summary>
    [Ignore]
    public bool IsHabitTargetExpired => HabitTargetDate.HasValue && HabitTargetDate.Value.Date < DateTime.Now.Date && !IsHabit && !IsAutoAward;
    
    /// <summary>
    /// Days since habit target was first set
    /// </summary>
    [Ignore]
    public int DaysSinceHabitTargetSet => HabitTargetFirstSet.HasValue 
        ? (int)(DateTime.Now.Date - HabitTargetFirstSet.Value.Date).TotalDays 
        : 0;

    // ============ DISPLAY DAY SETTINGS ============
    
    /// <summary>
    /// Comma-separated days of week when activity should display.
    /// Values: "Sun,Mon,Tue,Wed,Thu,Fri,Sat" or empty for all days.
    /// </summary>
    public string DisplayDaysOfWeek { get; set; } = "";  // Empty = all days
    
    /// <summary>
    /// Specific day of month (1-31) when activity should display.
    /// 0 or null means not restricted to a specific day of month.
    /// </summary>
    public int DisplayDayOfMonth { get; set; } = 0;  // 0 = not restricted

    /// <summary>
    /// If true, non-daily activities stay in their regular grouping instead of the top notice section.
    /// </summary>
    public bool ExcludeFromNotEveryDaySection { get; set; } = false;
    
    // ============ DISPLAY DAY STREAK TRACKING ============
    
    /// <summary>
    /// Current streak of consecutive scheduled days where activity was used.
    /// Resets if a scheduled day is missed.
    /// </summary>
    public int DisplayDayStreak { get; set; } = 0;

    /// <summary>
    /// If true, display the current display-day streak as calendar days since it started.
    /// The underlying DisplayDayStreak value still counts completions/scheduled days.
    /// </summary>
    public bool ShowStreakAsDaysSinceStarted { get; set; } = false;

    /// <summary>
    /// Date when the current display-day streak started. Used only for alternate display.
    /// </summary>
    public DateTime? CurrentStreakStartedAt { get; set; }
    
    /// <summary>
    /// Last date (scheduled display day) when activity was used.
    /// Used to determine if streak continues or breaks.
    /// </summary>
    public DateTime? LastDisplayDayUsed { get; set; }
    
    /// <summary>
    /// If true, don't track consecutive day streaks for this activity.
    /// </summary>
    public bool OptOutDisplayDayStreak { get; set; } = false;
    
    /// <summary>
    /// Number of times this activity has appeared in the missing images popup.
    /// After 3 times, a black image is auto-assigned.
    /// </summary>
    public int MissingImagePromptCount { get; set; } = 0;

    /// <summary>
    /// When Private Mode is enabled, only activities with
    /// IsPublic=true are shown. Default false = hidden in
    /// private mode.
    /// </summary>
    public bool IsPublic { get; set; } = false;

    /// <summary>
    /// 0 = Private (PrivateOnly + All)
    /// 1 = Public (PublicOnly + All)
    /// 2 = Both (all three modes)
    /// Default 0. Migrated from IsPublic on first load.
    /// </summary>
    public int ActivityVisibility { get; set; } = 0;

    /// <summary>
    /// True when this activity migrated from IsPublic.
    /// Set to true after migration so migration runs only once.
    /// </summary>
    public bool VisibilityMigrated { get; set; } = false;

    /// <summary>
    /// Last time ActivityVisibility was changed.
    /// Set to UtcNow on first load if null.
    /// </summary>
    public DateTime? VisibilityChangedAt { get; set; }

    /// <summary>
    /// When true, activity name is hidden in UI and only
    /// the image is shown. Notes field serves as private label.
    /// </summary>
    public bool IsImageOnly { get; set; } = false;
    
    /// <summary>
    /// Returns true if this activity should be displayed today based on day restrictions
    /// </summary>
    [Ignore]
    public bool ShouldDisplayToday
    {
        get
        {
            var today = DateTime.Now;
            
            if (DisplayDayOfMonth > 0 && today.Day != DisplayDayOfMonth)
                return false;
            
            // Check day of week restriction
            if (!string.IsNullOrEmpty(DisplayDaysOfWeek))
            {
                var allowedDays = DisplayDaysOfWeek.Split(',', StringSplitOptions.RemoveEmptyEntries);
                var todayAbbrev = today.DayOfWeek switch
                {
                    DayOfWeek.Sunday => "Sun",
                    DayOfWeek.Monday => "Mon",
                    DayOfWeek.Tuesday => "Tue",
                    DayOfWeek.Wednesday => "Wed",
                    DayOfWeek.Thursday => "Thu",
                    DayOfWeek.Friday => "Fri",
                    DayOfWeek.Saturday => "Sat",
                    _ => ""
                };
                if (!allowedDays.Contains(todayAbbrev))
                    return false;
            }
            
            return true;
        }
    }
    
    /// <summary>
    /// Returns the display day streak as a formatted string (e.g., "🔥5")
    /// </summary>
    [Ignore]
    public string DisplayDayStreakDisplay
    {
        get
        {
            if (OptOutDisplayDayStreak || DisplayDayStreak == 0)
                return "";
            return $"🔥{DisplayDayStreak}";
        }
    }
    
    /// <summary>
    /// Check if a given date is a scheduled display day for this activity
    /// </summary>
    public bool IsScheduledDisplayDay(DateTime date)
    {
        if (DisplayDayOfMonth > 0 && date.Day != DisplayDayOfMonth)
            return false;
        
        // Check day of week restriction
        if (!string.IsNullOrEmpty(DisplayDaysOfWeek))
        {
            var allowedDays = DisplayDaysOfWeek.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var dayAbbrev = date.DayOfWeek switch
            {
                DayOfWeek.Sunday => "Sun",
                DayOfWeek.Monday => "Mon",
                DayOfWeek.Tuesday => "Tue",
                DayOfWeek.Wednesday => "Wed",
                DayOfWeek.Thursday => "Thu",
                DayOfWeek.Friday => "Fri",
                DayOfWeek.Saturday => "Sat",
                _ => ""
            };
            if (!allowedDays.Contains(dayAbbrev))
                return false;
        }
        
        return true;
    }
    
    /// <summary>
    /// Get the previous scheduled display day before the given date
    /// </summary>
    public DateTime? GetPreviousScheduledDay(DateTime fromDate)
    {
        // Go back up to 31 days to find previous scheduled day
        for (int i = 1; i <= 31; i++)
        {
            var checkDate = fromDate.AddDays(-i);
            if (IsScheduledDisplayDay(checkDate))
                return checkDate.Date;
        }
        return null;
    }
}
