using SQLite;

namespace Bannister.Models;

[Table("cap_blocked_awards")]
public sealed class CapBlockedAward
{
    [PrimaryKey, AutoIncrement] public int Id { get; set; }
    public string Username { get; set; } = "";
    public string Game { get; set; } = "";
    public int ExpLogId { get; set; }
    public int BlockedExp { get; set; }
}
