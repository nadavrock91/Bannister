using SQLite;

namespace Bannister.Services;

public partial class DatabaseService
{
    static partial void BackfillLevelCapPeriods(SQLiteConnection db)
    {
        // The marker and inferred periods commit or roll back with schema creation.
        db.Execute("CREATE TABLE IF NOT EXISTS level_cap_migrations (Version INTEGER PRIMARY KEY)");
        if (db.Execute("INSERT OR IGNORE INTO level_cap_migrations (Version) VALUES (1)") == 1)
            ExpService.BackfillCapPeriods(db);
    }
}
