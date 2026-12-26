using SQLite;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Bannister.Models
{
    [Table("exp_state")]
    public class ExpState
    {
        [PrimaryKey, AutoIncrement]
        public int Id { get; set; }
        
        [Indexed]
        public string Username { get; set; } = "";
        
        [Indexed]
        public string Game { get; set; } = "";
        
        public int TotalExp { get; set; } = 0;
        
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
        
        // ← NEW: Track which activity was completed
        [Indexed]
        public int ActivityId { get; set; } = 0;
        
        public string ActivityName { get; set; } = "";
        
        public int DeltaExp { get; set; } = 0;
        
        public int TotalExp { get; set; } = 0;
        
        // ← NEW: Level before activity completion
        public int LevelBefore { get; set; } = 0;
        
        // ← NEW: Level after activity completion
        public int LevelAfter { get; set; } = 0;
        
        // SQLite-net cannot materialize a DateTime from legacy empty text. Keep the
        // exact stored value so reads and later copies never silently repair data.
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

        // Older calibration snapshots contain only "LoggedAt". Read that field
        // without replacing the exact text in snapshots written by this version.
        [Ignore, System.Text.Json.Serialization.JsonPropertyName("LoggedAt")]
        [System.Text.Json.Serialization.JsonIgnore(
            Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? LegacyLoggedAt
        {
            get => null;
            set { if (!_rawDateAssigned && value.HasValue) LoggedAt = value.Value; }
        }

        [Ignore, System.Text.Json.Serialization.JsonIgnore]
        public string LoggedAtDisplay => KnownLoggedAt?.ToLocalTime().ToString("g") ?? "unknown date";

        public static string ToStorageText(DateTime date) => date.ToString(
            "yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
    }
}
