using SQLite;

namespace Bannister.Models;

[Table("exp_state")]
public class ExpState
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public string Username { get; set; } = "";

    [Indexed]
    public string Game { get; set; } = "";

    public int TotalExp { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[Table("exp_log")]
public class ExpLog
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed]
    public string Username { get; set; } = "";

    [Indexed]
    public string Game { get; set; } = "";

    [Indexed]
    public int ActivityId { get; set; }

    public string ActivityName { get; set; } = "";
    public int DeltaExp { get; set; }
    public int TotalExp { get; set; }
    public int LevelBefore { get; set; }
    public int LevelAfter { get; set; }

    private string? _loggedAtRaw = ToStorageText(DateTime.UtcNow);
    private bool _rawDateAssigned;
    [Column("LoggedAt"), Indexed]
    public string? LoggedAtRaw
    {
        get => _loggedAtRaw;
        set { _loggedAtRaw = value; _rawDateAssigned = true; }
    }

    [Ignore, System.Text.Json.Serialization.JsonIgnore]
    public DateTime? KnownLoggedAt => DateTime.TryParse(LoggedAtRaw,
        System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.RoundtripKind, out var date)
        ? date : null;

    [Ignore, System.Text.Json.Serialization.JsonIgnore]
    public DateTime LoggedAt
    {
        get => KnownLoggedAt ?? DateTime.MinValue;
        set => LoggedAtRaw = ToStorageText(value);
    }

    [Ignore, System.Text.Json.Serialization.JsonPropertyName("LoggedAt")]
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? LegacyLoggedAt
    {
        get => null;
        set { if (!_rawDateAssigned && value.HasValue) LoggedAt = value.Value; }
    }

    public static string ToStorageText(DateTime date) => date.ToString(
        "yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
}
