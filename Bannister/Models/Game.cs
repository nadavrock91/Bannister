using SQLite;

namespace Bannister.Models;

[Table("games")]
public class Game
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public string Username { get; set; } = "";

    public string GameId { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public int SortOrder { get; set; } = 0;

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Last time meaningful escalation was recorded
    /// </summary>
    public DateTime? LastMeaningfulEscalation { get; set; }

    /// <summary>
    /// Whether the escalation timer is disabled for this game
    /// </summary>
    public bool IsEscalationTimerDisabled { get; set; }

    /// <summary>
    /// Duration in days for the escalation timer. Default 30.
    /// </summary>
    public int EscalationDurationDays { get; set; } = 30;

    /// <summary>
    /// Last time this game was visited/entered
    /// </summary>
    public DateTime? LastVisitedAt { get; set; }

    /// <summary>
    /// 0 = Private (PrivateOnly + All)
    /// 1 = Public (PublicOnly + All)
    /// 2 = Both (all three modes)
    /// Default 1 = Public so existing games stay visible.
    /// </summary>
    public int GameVisibility { get; set; } = 1;

    /// <summary>Null inherits the device's default for new activities in private games.</summary>
    public bool? NewPrivateActivitiesImageOnly { get; set; }

    /// <summary>Whether milestone escalation caps are enforced for this game.</summary>
    public bool UseEscalationCaps { get; set; } = false;

    /// <summary>Null inherits the global setting for new activities while this game is blocked.</summary>
    public bool? MoveNewActivitiesToPossibleWhileCapped { get; set; }

    /// <summary>
    /// Last time GameVisibility was changed.
    /// Set to UtcNow on first load if null.
    /// </summary>
    public DateTime? VisibilityChangedAt { get; set; }

    /// <summary>
    /// Optional: when this game ended as a life chapter.
    /// Independent of IsActive.
    /// </summary>
    public DateTime? LifePathEndedAt { get; set; }

    /// <summary>
    /// Optional reason for ending this life chapter.
    /// </summary>
    public string LifePathEndReason { get; set; } = "";

    /// <summary>
    /// Computed property: Days remaining until 30-day deadline
    /// </summary>
    [Ignore]
    public int DaysRemaining
    {
        get
        {
            if (IsEscalationTimerDisabled)
                return EscalationDurationDays;

            if (!LastMeaningfulEscalation.HasValue)
                return EscalationDurationDays;

            var now = DateTime.Now;
            var escalation = LastMeaningfulEscalation.Value;
            var elapsed = now - escalation;

            System.Diagnostics.Debug.WriteLine($">>> NOW: {now}");
            System.Diagnostics.Debug.WriteLine($">>> ESCALATION: {escalation}");
            System.Diagnostics.Debug.WriteLine($">>> ELAPSED DAYS: {elapsed.TotalDays}");

            var remaining = EscalationDurationDays - (int)elapsed.TotalDays;
            return Math.Max(0, remaining);
        }
    }

    /// <summary>
    /// Computed property: Progress percentage (0.0 to 1.0)
    /// </summary>
    [Ignore]
    public double EscalationProgress
    {
        get
        {
            return EscalationDurationDays > 0
                ? DaysRemaining / (double)EscalationDurationDays
                : 1.0;
        }
    }
}
