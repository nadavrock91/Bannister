using SQLite;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using Bannister.Models;

namespace Bannister.Services
{
    /// <summary>
    /// Centralized database service handling all Bannister table creation, migrations, and data access.
    /// Uses SQLCipher for at-rest encryption. The encryption key is the user's login password.
    /// ConversationPractice module manages its own tables separately for modularity.
    /// </summary>
    public partial class DatabaseService
    {
        private SQLiteAsyncConnection? _db;
        private ISQLiteAsyncConnection? _guardedReadOnlyDb;
        private static readonly object _initLock = new();
        private bool _isInitialized = false;
        private string? _dbPassword;
        private readonly DeviceModeService _deviceMode;
        public bool NeedsFreshSync { get; private set; }

        public DatabaseService(DeviceModeService deviceMode)
        {
            _deviceMode = deviceMode;
        }

        /// <summary>
        /// True when this device is in secondary (read-only) mode.
        /// The SQLite connection itself is opened with SQLiteOpenFlags.ReadOnly,
        /// so writes will fail at the engine level even if callers ignore this flag.
        /// </summary>
        public bool IsReadOnly => _deviceMode.IsReadOnly;

        /// <summary>
        /// Get the database file path
        /// </summary>
        private static string? _databasePathOverride;

        public static void SetDatabasePathOverride(string path) =>
            _databasePathOverride = path;

        public static void ClearDatabasePathOverride() =>
            _databasePathOverride = null;

        public static string DefaultDatabasePath =>
            Path.Combine(FileSystem.AppDataDirectory, "bannister.db");

        public static string DatabasePath =>
            _databasePathOverride ??
            DefaultDatabasePath;

        /// <summary>
        /// Path for the old unencrypted database (used during migration)
        /// </summary>
        private static string LegacyDatabasePath => Path.Combine(FileSystem.AppDataDirectory, "bannister_unencrypted.db");

        /// <summary>
        /// Set the database password (call this after successful login, before any DB access).
        /// This is the user's login password.
        /// </summary>
        public void SetPassword(string password)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[Database.SetPassword] Called. value={(string.IsNullOrEmpty(password) ? "(empty/null)" : $"length {password.Length}")}, " +
                $"wasInitialized={_isInitialized}, connectionType={_db?.GetType().FullName ?? "(null)"}");
            _dbPassword = password;
        }

        public async Task CloseConnectionAndClearPasswordAsync()
        {
            System.Diagnostics.Debug.WriteLine(
                $"[Database.ClearPassword] Called. hadPassword={HasPassword}, wasInitialized={_isInitialized}, " +
                $"connectionType={_db?.GetType().FullName ?? "(null)"}");

            if (_db != null)
            {
                await _db.CloseAsync();
                _db = null;
                _guardedReadOnlyDb = null;
            }

            _isInitialized = false;
            _dbPassword = null;
            System.Diagnostics.Debug.WriteLine("[Database.ClearPassword] Complete.");
        }

        /// <summary>
        /// Get the current database password (for other services that need it).
        /// </summary>
        public string? GetDbPassword() => _dbPassword;

        /// <summary>
        /// Check if a password has been set (i.e., user has logged in).
        /// </summary>
        public bool HasPassword => !string.IsNullOrEmpty(_dbPassword);

        /// <summary>
        /// True if a migration from unencrypted just happened this session.
        /// Checked by HomePage to prompt user to delete the old file.
        /// </summary>
        public bool JustMigratedFromUnencrypted { get; private set; } = false;

        /// <summary>
        /// Check if the legacy unencrypted database file still exists on disk.
        /// </summary>
        public static bool LegacyUnencryptedFileExists => File.Exists(LegacyDatabasePath);

        /// <summary>
        /// Delete the legacy unencrypted database file.
        /// </summary>
        public static bool DeleteLegacyUnencryptedFile()
        {
            try
            {
                if (File.Exists(LegacyDatabasePath))
                {
                    File.Delete(LegacyDatabasePath);
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private async Task InitAsync()
        {
            if (_isInitialized && _db != null)
                return;

            if (string.IsNullOrEmpty(_dbPassword))
                throw new InvalidOperationException("Database password not set. User must log in first.");

            // SECONDARY MODE: do not migrate, do not create tables, do not write anything.
            // Just open the file read-only. If it doesn't exist, the secondary device hasn't
            // synced yet — surface a clear error so the caller can prompt for a sync.
            if (_deviceMode.IsReadOnly)
            {
                // Snapshot metadata is inspected read-only. Missing model columns
                // retain defaults in tolerant reads; optional features show sync UI.
                if (!File.Exists(DatabasePath))
                {
                    throw new InvalidOperationException(
                        "This device is in secondary (read-only) mode but no database has been downloaded yet. " +
                        "Sync from the master device first.");
                }

                lock (_initLock)
                {
                    if (_isInitialized && _db != null)
                        return;

                    var roOptions = new SQLiteConnectionString(
                        DatabasePath,
                        SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex,
                        storeDateTimeAsTicks: false,
                        key: _dbPassword);

                    _db = new SQLiteAsyncConnection(roOptions);
                }

                NeedsFreshSync = await SnapshotSchemaIsOutdatedAsync();
                _isInitialized = true;
                System.Diagnostics.Debug.WriteLine("✓ Database opened in READ-ONLY mode (secondary device)");
                return;
            }

            // MASTER MODE: full read/write, with migration + schema creation.
            NeedsFreshSync = false;

            // Check if we need to migrate from an unencrypted database
            await MigrateFromUnencryptedAsync();

            lock (_initLock)
            {
                if (_isInitialized && _db != null)
                    return;

                // Create encrypted connection with SQLCipher
                var options = new SQLiteConnectionString(
                    DatabasePath,
                    storeDateTimeAsTicks: false,
                    key: _dbPassword);

                _db = new SQLiteAsyncConnection(options);
            }

            await CreateTablesAsync();
            await CreateIndexesAsync();
            if (!IsReadOnly)
                await _db.RunInTransactionAsync(InitializeCapPeriods);

            _isInitialized = true;
        }

        public static bool IsMissingSnapshotSchema(Exception ex) =>
            ex is SQLiteException sqlite &&
                (sqlite.Message.Contains("no such column", StringComparison.OrdinalIgnoreCase) ||
                 sqlite.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)) ||
            ex is InvalidOperationException invalid &&
                invalid.Message.Contains("fresh sync", StringComparison.OrdinalIgnoreCase);

        public void MarkNeedsFreshSync() => NeedsFreshSync = true;

        private async Task<bool> SnapshotSchemaIsOutdatedAsync()
        {
            // PRAGMA table_info is read-only, including when the table is absent.
            Type[] models = [typeof(Activity), typeof(Game), typeof(Companion),
                typeof(CompanionDataPoint), typeof(CompanionInterview),
                typeof(CompanionVisibilityAudit), typeof(CompanionVisibilityAuditChange),
                typeof(EscalationLevelCap), typeof(EscalationCapRetirement),
                typeof(LevelCapPeriod), typeof(LevelMeaning), typeof(LevelMeaningReflection)];
            foreach (var model in models)
            {
                var mapping = await _db!.GetMappingAsync(model);
                var existing = await _db.GetTableInfoAsync(mapping.TableName);
                if (existing.Count == 0) return true;
                var names = existing.Select(column => column.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (mapping.Columns.Any(column => !names.Contains(column.Name))) return true;
            }
            return false;
        }

        /// <summary>
        /// On a secondary, project only columns present in its downloaded snapshot.
        /// sqlite-net leaves missing properties at their model initializer defaults.
        /// Callers supply a fixed SQL suffix with parameterized values. No schema writes.
        /// Primary reads retain their normal SELECT * path.
        /// </summary>
        public async Task<List<T>> ReadExistingColumnsAsync<T>(string sqlSuffix = "",
            params object[] args) where T : new()
        {
            var connection = await GetConnectionAsync();
            var mapping = await connection.GetMappingAsync<T>();
            string table = "[" + mapping.TableName.Replace("]", "]]", StringComparison.Ordinal) + "]";
            if (!IsReadOnly)
                return await connection.QueryAsync<T>($"SELECT * FROM {table} {sqlSuffix}", args);

            var existing = await connection.GetTableInfoAsync(mapping.TableName);
            if (existing.Count == 0)
            {
                NeedsFreshSync = true;
                throw new InvalidOperationException("This feature needs a fresh sync from your main device.");
            }
            var names = existing.Select(column => column.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var columns = mapping.Columns.Where(column => names.Contains(column.Name))
                .Select(column => "[" + column.Name.Replace("]", "]]", StringComparison.Ordinal) + "]")
                .ToArray();
            if (columns.Length == 0)
            {
                NeedsFreshSync = true;
                throw new InvalidOperationException("This feature needs a fresh sync from your main device.");
            }
            if (columns.Length < mapping.Columns.Length) NeedsFreshSync = true;
            return await connection.QueryAsync<T>(
                $"SELECT {string.Join(", ", columns)} FROM {table} {sqlSuffix}", args);
        }

        /// <summary>
        /// Try to open the database with the given password.
        /// Returns true if the password works, false if it doesn't.
        /// Used by AuthService to verify the DB password before full login.
        /// </summary>
        public async Task<bool> TryOpenWithPasswordAsync(string password)
        {
            System.Diagnostics.Debug.WriteLine($"[Database.TryOpen] START path='{DatabasePath}', exists={File.Exists(DatabasePath)}, currentInitialized={_isInitialized}, currentConnectionType={_db?.GetType().FullName ?? "(null)"}");
            if (!File.Exists(DatabasePath))
            {
                if (IsReadOnly) return false;
                System.Diagnostics.Debug.WriteLine("[Database.TryOpen] No database file exists; returning true.");
                return true; // No DB yet, any password is fine (will create new encrypted DB)
            }

            // Check if the file is unencrypted (pre-migration)
            if (!IsReadOnly && await IsUnencryptedAsync())
            {
                System.Diagnostics.Debug.WriteLine("[Database.TryOpen] Database is unencrypted; returning true for migration path.");
                return true; // Will be migrated on first InitAsync
            }

            try
            {
                var options = IsReadOnly
                    ? new SQLiteConnectionString(DatabasePath,
                        SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex,
                        storeDateTimeAsTicks: false, key: password)
                    : new SQLiteConnectionString(DatabasePath,
                        storeDateTimeAsTicks: false, key: password);

                var testConn = new SQLiteAsyncConnection(options);
                // This will throw if password is wrong
                var count = await testConn.ExecuteScalarAsync<int>("SELECT count(*) FROM sqlite_master");
                await testConn.CloseAsync();
                System.Diagnostics.Debug.WriteLine($"[Database.TryOpen] Success. sqlite_master count={count}.");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Database.TryOpen] Failed: {ex.GetType().FullName}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Check if the existing database file is unencrypted (pre-SQLCipher migration).
        /// </summary>
        private async Task<bool> IsUnencryptedAsync()
        {
            if (!File.Exists(DatabasePath))
                return false;

            try
            {
                var header = new byte[16];
                using (var fs = File.OpenRead(DatabasePath))
                {
                    if (fs.Length >= 16)
                    {
                        await fs.ReadAsync(header, 0, 16);
                        // Unencrypted SQLite files start with "SQLite format 3\0"
                        return header[0] == 0x53 && header[1] == 0x51 && header[2] == 0x4C &&
                               header[3] == 0x69 && header[4] == 0x74 && header[5] == 0x65;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Migrate an existing unencrypted database to SQLCipher encrypted format.
        /// This runs once - on the first launch after the SQLCipher upgrade.
        /// 
        /// Strategy: Open old DB unencrypted, create new encrypted DB, 
        /// read schema + data from old, write to new. Pure sqlite-net-pcl API.
        /// </summary>
        private async Task MigrateFromUnencryptedAsync()
        {
            if (!File.Exists(DatabasePath))
                return;

            if (!await IsUnencryptedAsync())
            {
                System.Diagnostics.Debug.WriteLine("✓ Database is already encrypted, skipping migration");
                return;
            }

            System.Diagnostics.Debug.WriteLine("⚠ Found unencrypted database - migrating to SQLCipher...");

            try
            {
                // Step 1: Rename the old unencrypted file
                string backupPath = LegacyDatabasePath;
                if (File.Exists(backupPath))
                    File.Delete(backupPath);

                File.Move(DatabasePath, backupPath);

                // Step 2: Open the old unencrypted DB (with SQLCipher bundle, an unencrypted
                // DB can be opened by providing an empty key via raw PRAGMA)
                var oldConn = new SQLiteAsyncConnection(
                    new SQLiteConnectionString(backupPath, storeDateTimeAsTicks: false));
                // Tell SQLCipher this is a plaintext database
                await oldConn.ExecuteAsync("PRAGMA key = ''");

                // Step 3: Create new encrypted DB
                string encryptedPath = DatabasePath;
                var newConn = new SQLiteAsyncConnection(
                    new SQLiteConnectionString(encryptedPath, storeDateTimeAsTicks: false, key: _dbPassword));

                // Step 4: Get all table names from old DB
                var tables = await oldConn.QueryScalarsAsync<string>(
                    "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'");

                System.Diagnostics.Debug.WriteLine($"  Found {tables.Count} tables to migrate");

                foreach (var tableName in tables)
                {
                    // Get the CREATE TABLE statement
                    var createSql = await oldConn.ExecuteScalarAsync<string>(
                        $"SELECT sql FROM sqlite_master WHERE type='table' AND name=?", tableName);

                    if (string.IsNullOrEmpty(createSql))
                        continue;

                    // Create table in new DB
                    await newConn.ExecuteAsync(createSql);

                    // Copy all rows using INSERT INTO ... SELECT via dump approach
                    // Get column count for parameterized insert
                    var colInfoRows = await oldConn.QueryAsync<MigrationColumnInfo>(
                        $"PRAGMA table_info([{tableName}])");
                    var colNames = colInfoRows.Select(c => c.Name).ToList();

                    if (colNames.Count == 0)
                        continue;

                    // Read all rows from old table as raw values
                    string colList = string.Join(", ", colNames.Select(c => $"[{c}]"));
                    string placeholders = string.Join(", ", colNames.Select((_, i) => $"?"));
                    string insertSql = $"INSERT INTO [{tableName}] ({colList}) VALUES ({placeholders})";

                    // Use a query that returns all columns as text for each row
                    var allRows = await oldConn.QueryAsync<MigrationRowData>(
                        $"SELECT * FROM [{tableName}]");

                    // Unfortunately QueryAsync<T> needs a typed class. 
                    // Instead, use ExecuteAsync with raw SQL to copy via ATTACH.
                    // The old DB is unencrypted, so we can attach the new encrypted one TO it.
                    // But we already moved the file... Let's use a different approach:
                    // Just use the connection to read typed data and insert it.
                    
                    // Actually the simplest reliable approach: use SQL dump via the old connection
                    // attaching the new DB. Since the old connection has SQLCipher loaded but 
                    // the old DB is plaintext (we set PRAGMA key=''), we can attach encrypted.
                    break; // Exit the per-table loop, use ATTACH approach below
                }

                // Close the per-table attempt
                await newConn.CloseAsync();
                if (File.Exists(encryptedPath))
                    File.Delete(encryptedPath);

                // Better approach: Use ATTACH from the plaintext connection
                // Since we told SQLCipher "PRAGMA key = ''" the old DB is open as plaintext.
                // We can ATTACH a new encrypted database and copy everything via SQL.
                await oldConn.ExecuteAsync(
                    $"ATTACH DATABASE '{EscapeSql(encryptedPath)}' AS encrypted KEY '{EscapeSql(_dbPassword!)}'");

                // Copy all tables, indexes, triggers from old to new
                foreach (var tableName in tables)
                {
                    var createSql = await oldConn.ExecuteScalarAsync<string>(
                        "SELECT sql FROM sqlite_master WHERE type='table' AND name=?", tableName);
                    
                    if (string.IsNullOrEmpty(createSql))
                        continue;

                    // Modify CREATE TABLE to target the encrypted database
                    string encCreateSql = createSql.Replace(
                        $"CREATE TABLE \"{tableName}\"", 
                        $"CREATE TABLE IF NOT EXISTS \"encrypted\".\"{tableName}\"");
                    
                    // Also handle without quotes
                    if (!encCreateSql.Contains("encrypted"))
                    {
                        encCreateSql = createSql.Replace(
                            $"CREATE TABLE {tableName}",
                            $"CREATE TABLE IF NOT EXISTS encrypted.[{tableName}]");
                    }

                    // Also handle bracket-quoted names
                    if (!encCreateSql.Contains("encrypted"))
                    {
                        encCreateSql = createSql.Replace(
                            $"CREATE TABLE [{tableName}]",
                            $"CREATE TABLE IF NOT EXISTS encrypted.[{tableName}]");
                    }

                    await oldConn.ExecuteAsync(encCreateSql);

                    // Copy data
                    await oldConn.ExecuteAsync(
                        $"INSERT INTO encrypted.[{tableName}] SELECT * FROM [{tableName}]");

                    var rowCount = await oldConn.ExecuteScalarAsync<int>(
                        $"SELECT COUNT(*) FROM encrypted.[{tableName}]");
                    System.Diagnostics.Debug.WriteLine($"  ✓ {tableName}: {rowCount} rows copied");
                }

                // Copy indexes
                var indexes = await oldConn.QueryScalarsAsync<string>(
                    "SELECT sql FROM sqlite_master WHERE type='index' AND sql IS NOT NULL");
                foreach (var indexSql in indexes)
                {
                    try
                    {
                        // Prefix index creation with encrypted schema
                        var encIndexSql = indexSql.Replace("CREATE INDEX ", "CREATE INDEX IF NOT EXISTS encrypted.");
                        await oldConn.ExecuteAsync(encIndexSql);
                    }
                    catch (Exception ixEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"  ⚠ Index skipped: {ixEx.Message}");
                    }
                }

                await oldConn.ExecuteAsync("DETACH DATABASE encrypted");
                await oldConn.CloseAsync();

                // Step 5: Verify the encrypted database works
                var verifyConn = new SQLiteAsyncConnection(
                    new SQLiteConnectionString(encryptedPath, storeDateTimeAsTicks: false, key: _dbPassword));
                var verifyCount = await verifyConn.ExecuteScalarAsync<int>(
                    "SELECT count(*) FROM sqlite_master WHERE type='table'");
                await verifyConn.CloseAsync();

                System.Diagnostics.Debug.WriteLine(
                    $"✓ Migration complete! Encrypted DB has {verifyCount} tables. " +
                    $"Old DB kept as backup at: {backupPath}");

                JustMigratedFromUnencrypted = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Migration failed: {ex.Message}");

                // Restore the old file so the app still works
                if (File.Exists(LegacyDatabasePath) && !File.Exists(DatabasePath))
                {
                    File.Move(LegacyDatabasePath, DatabasePath);
                }

                throw new Exception(
                    $"Failed to encrypt database: {ex.Message}\n\n" +
                    "The unencrypted database has been restored. " +
                    "Please report this issue.", ex);
            }
        }

        // Helper classes for migration queries
        private class MigrationColumnInfo { public string Name { get; set; } = ""; }
        private class MigrationRowData { }

        /// <summary>
        /// Escape single quotes in SQL strings to prevent injection
        /// </summary>
        private static string EscapeSql(string value) => value.Replace("'", "''");

        #region Schema Creation

        /// <summary>
        /// Create all Bannister core tables. 
        /// SQLite CreateTable is idempotent - safe to call multiple times.
        /// Note: ConversationPractice module manages its own tables for modularity.
        /// </summary>
        private async Task CreateTablesAsync()
        {
            await _db!.CreateTableAsync<User>();
            await _db!.CreateTableAsync<Game>();
            try { await _db!.ExecuteAsync("ALTER TABLE games ADD COLUMN NewPrivateActivitiesImageOnly INTEGER NULL"); } catch { }
            await _db!.CreateTableAsync<Activity>();
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN IsCalibrationLocked INTEGER NOT NULL DEFAULT 0"); } catch { }
            await _db!.ExecuteAsync("UPDATE game_activities SET IsCalibrationLocked = 0 WHERE IsCalibrationLocked IS NULL");
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN IsCustomExpOverride INTEGER NOT NULL DEFAULT 0"); } catch { }
            await _db!.ExecuteAsync("UPDATE game_activities SET IsCustomExpOverride = 0 WHERE IsCustomExpOverride IS NULL");
            await _db!.CreateTableAsync<EscalationLevelCap>();
            await _db!.CreateTableAsync<EscalationCapRetirement>();
            await _db!.ExecuteAsync(
                "UPDATE escalation_level_caps SET RenewalPeriodDays = 0 WHERE RenewalPeriodDays IS NULL");
            // One-time installation baseline: old set-up caps never inherit their old creation date.
            await _db!.ExecuteAsync(
                "UPDATE escalation_level_caps SET RenewalStartedAtUtc = ? " +
                "WHERE RenewalStartedAtUtc IS NULL AND RequirementType <> 0 AND LiftedAt IS NULL",
                DateTime.UtcNow);
            await _db!.CreateTableAsync<LevelMeaning>();
            await _db!.CreateTableAsync<LevelMeaningReflection>();
            await _db!.ExecuteAsync(
                "CREATE UNIQUE INDEX IF NOT EXISTS ix_escalation_cap_game_level " +
                "ON escalation_level_caps(Username, GameId, Level)");
            await _db!.CreateTableAsync<Dragon>();
            await _db!.CreateTableAsync<ExpState>();
            await _db!.CreateTableAsync<ExpLog>();
            await _db!.CreateTableAsync<CapBlockedAward>();
            await _db!.CreateTableAsync<ExpCalibrationIteration>();
            await _db!.CreateTableAsync<BlindLevelAssessment>();
            await _db!.CreateTableAsync<InBetweenSpot>();
            await _db!.CreateTableAsync<InBetweenAssignment>();
            await _db!.CreateTableAsync<InBetweenCompletion>();
            await _db!.CreateTableAsync<SpotActivityLink>();
            await _db!.CreateTableAsync<SpotActivityApplication>();
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS ix_spot_activity_link ON spot_activity_links(Username, SpotId, ActivityId)");
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS ix_spot_activity_application ON spot_activity_applications(Username, SpotId, Day, OccurrenceNumber)");
            await _db!.ExecuteAsync("CREATE TRIGGER IF NOT EXISTS spot_activity_log_deleted AFTER DELETE ON exp_log BEGIN DELETE FROM spot_activity_applications WHERE ExpLogId = OLD.Id AND Username = OLD.Username; END");
            await _db!.ExecuteAsync("CREATE TRIGGER IF NOT EXISTS spot_activity_application_deleted AFTER DELETE ON spot_activity_applications BEGIN DELETE FROM in_between_completions WHERE Id = OLD.CompletionId AND Username = OLD.Username; END");
            await _db!.CreateTableAsync<InBetweenDesignation>();
            await _db!.CreateTableAsync<InBetweenDesignationException>();
            await _db!.CreateTableAsync<InBetweenDesignationDay>();
            await _db!.CreateTableAsync<PossibleSpotDesignation>();
            await _db!.CreateTableAsync<PossibleSpotDesignationException>();
            await _db!.ExecuteAsync("UPDATE in_between_spots SET Kind = 'In-between' WHERE Kind IS NULL OR Kind NOT IN ('In-between', 'Whilst')");
            await _db!.ExecuteAsync("UPDATE in_between_designations SET Scope = 'All' WHERE Scope IS NULL OR Scope NOT IN ('All', 'In-between', 'Whilst')");
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS ix_in_between_designation_day " +
                "ON in_between_designation_days(Username, DesignationId, Day)");
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS ix_in_between_completion " +
                "ON in_between_completions(Username, SpotId, AssignmentId, OccurrenceNumber, Day)");
            try { await _db!.ExecuteAsync("ALTER TABLE exp_calibration_iterations ADD COLUMN DetailsJson TEXT NOT NULL DEFAULT ''"); } catch { }
            await _db!.ExecuteAsync("UPDATE exp_calibration_iterations SET DetailsJson = '' WHERE DetailsJson IS NULL");
            try { await _db!.ExecuteAsync("ALTER TABLE exp_calibration_iterations ADD COLUMN AuditSummaryJson TEXT NOT NULL DEFAULT ''"); } catch { }
            await _db!.CreateTableAsync<Attempt>();
            await _db!.CreateTableAsync<StreakAttempt>();
            await _db!.CreateTableAsync<StreakTargetCompletion>();
            await _db!.CreateTableAsync<StreakTargetStatLog>();
            await _db!.CreateTableAsync<MonthlyExpense>();
            await _db!.CreateTableAsync<RecurringExpenditure>();
            await _db!.CreateTableAsync<RecurringExpenditureTest>();
            await _db!.CreateTableAsync<LearningSpeaker>();
            await _db!.CreateTableAsync<UserList>();
            await _db!.CreateTableAsync<UserListItem>();
            await _db!.CreateTableAsync<AppliedOperation>();
            await _db!.CreateTableAsync<PendingActivityIdea>();
            await _db!.CreateTableAsync<CustomGame>();
            await _db!.CreateTableAsync<CustomGameButton>();
            await _db!.CreateTableAsync<CustomGameInstance>();
            await _db!.CreateTableAsync<StreakGoal>();
            await _db!.CreateTableAsync<SubActivity>();
            await _db!.CreateTableAsync<HabitAllowanceSnapshot>();
            await _db!.CreateTableAsync<PostponedTask>();
            await _db!.CreateTableAsync<WebsiteProject>();
            await _db!.CreateTableAsync<WebsiteIdea>();
            await _db!.CreateTableAsync<CropPresetItem>();
            await _db!.CreateTableAsync<HomeQuickAccessSetting>();
            await _db!.CreateTableAsync<QuickAccessCategory>();
            await _db!.CreateTableAsync<QuickAccessActionCategory>();
            await _db!.CreateTableAsync<HomeButtonVisibilitySetting>();
            await _db!.ExecuteAsync("UPDATE home_button_visibility SET ButtonId = 'Spots' WHERE ButtonId = 'In-between spots' AND NOT EXISTS (SELECT 1 FROM home_button_visibility newer WHERE newer.Username = home_button_visibility.Username AND newer.ButtonId = 'Spots')");
            await _db!.CreateTableAsync<DoNotItem>();
            await _db!.CreateTableAsync<OpeningClipImageSessionItem>();
            await _db!.CreateTableAsync<OpeningClipPromptGeneration>();
            await _db!.CreateTableAsync<AgentBatch>();
            await _db!.CreateTableAsync<AgentBatchImage>();
            await _db!.CreateTableAsync<AgentBatchPromptRow>();
            await _db!.CreateTableAsync<AgentBatchPreference>();
            await _db!.CreateTableAsync<PromptComparisonGroup>();
            await _db!.CreateTableAsync<PromptComparisonTarget>();
            await _db!.CreateTableAsync<PromptComparisonTemplate>();
            await _db!.CreateTableAsync<PromptComparisonBatch>();
            await _db!.CreateTableAsync<PromptComparisonTrial>();
            await _db!.CreateTableAsync<SequenceTaskGroup>();
            await _db!.CreateTableAsync<SequenceTaskItem>();
            await _db!.CreateTableAsync<SequenceTaskException>();
            await _db!.CreateTableAsync<SequenceTaskCandidate>();
            await _db!.CreateTableAsync<SequenceDataPoint>();
            await _db!.CreateTableAsync<Companion>();
            await _db!.CreateTableAsync<CompanionLevelImage>();
            await _db!.CreateTableAsync<CompanionDataPoint>();
            await _db!.CreateTableAsync<FocusBulletPoint>();
            await _db!.CreateTableAsync<CompanionInterview>();
            await _db!.CreateTableAsync<CompanionVisibilityAudit>();
            await _db!.CreateTableAsync<CompanionVisibilityAuditChange>();
            await _db!.CreateTableAsync<TaskPriorityMetric>();
            await _db!.CreateTableAsync<TaskMetricEstimate>();
            await _db!.CreateTableAsync<TaskMetricDataPoint>();
            await _db!.CreateTableAsync<AppSetting>();
            await _db!.CreateTableAsync<ThemePaletteHistory>();
            await _db!.CreateTableAsync<ThemeTemplate>();
            await _db!.CreateTableAsync<ResetEnforcer>();
            await _db!.CreateTableAsync<ResetCondition>();
            await _db!.CreateTableAsync<EnforcerLevel>();
            await _db!.CreateTableAsync<SharedActivityLink>();
            await _db!.CreateTableAsync<ContextMenuOrderSetting>();
            await _db!.CreateTableAsync<SyncCounter>();
            await _db!.CreateTableAsync<ChallengeWeekSnapshot>();
            await _db!.CreateTableAsync<BackupLocation>();
            await _db!.CreateTableAsync<BackupFile>();
            await _db!.CreateTableAsync<BackupFileItem>();
            await _db!.CreateTableAsync<RclonePreset>();
            await _db!.CreateTableAsync<RcloneQueueItem>();
            await _db!.CreateTableAsync<UserSetting>();
            await _db!.CreateTableAsync<SortFolder>();
            await _db!.CreateTableAsync<SortSet>();
            await _db!.CreateTableAsync<FavoriteSourceFolder>();
            await _db!.CreateTableAsync<TimedPopup>();
            await _db!.CreateTableAsync<DevWorkflow>();
            await _db!.CreateTableAsync<DevWorkflowStep>();
            await _db!.CreateTableAsync<DevWorkflowRun>();
            await _db!.CreateTableAsync<DevProgrammingConstraint>();
            await _db!.CreateTableAsync<DevGlobalProgrammingConstraint>();
            await _db!.CreateTableAsync<DevProjectProgrammingConstraint>();
            await _db!.CreateTableAsync<DevConstraintMigration>();
            await _db!.CreateTableAsync<DevProjectGlobalConstraint>();
            await _db!.CreateTableAsync<DevProjectOnlyConstraint>();
            await _db!.CreateTableAsync<DevProjectConstraintOrder>();
            await _db!.CreateTableAsync<DevConstraintModelMigration>();
            await _db!.CreateTableAsync<DevWorkflowOverride>();
            await _db!.CreateTableAsync<DevWorkflowDeviceSetting>();
            await _db!.CreateTableAsync<DevWorkflowProject>();
            await _db!.CreateTableAsync<DevWorkflowProjectFolder>();
            await _db!.CreateTableAsync<DevProjectPromptMigration>();
            await _db!.CreateTableAsync<DevWorkflowVariableDefinition>();
            await _db!.CreateTableAsync<DevWorkflowProjectVariableValue>();
            await _db!.CreateTableAsync<DevWorkflowSeedMarker>();
            await _db!.CreateTableAsync<DevWorkflowSeedWorkflow>();
            await _db!.CreateTableAsync<DevWorkflowSeedStep>();
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_variable_name ON dev_workflow_variable_definitions(Username, Name COLLATE NOCASE)");
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_project_variable ON dev_workflow_project_variable_values(Username, ProjectId, VariableDefinitionId)");
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed ON dev_workflow_seeds(Username, SeedKey)");
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed_workflow ON dev_workflow_seed_workflows(Username, SeedKey)");
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS dev_workflow_seed_step ON dev_workflow_seed_steps(Username, SeedKey, WorkflowId, StepKey)");
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN AppendConstraints INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN Title TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN PickCount INTEGER NOT NULL DEFAULT 5"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN IncludedGroups TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN SectionsJson TEXT NOT NULL DEFAULT '[]'"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmUrlTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmSuccessLabel TEXT NOT NULL DEFAULT 'Confirmed'"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmFailureLabel TEXT NOT NULL DEFAULT 'Failed'"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN ConfirmFailurePromptTemplate TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_steps ADD COLUMN RequireGitUpToDate INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_projects ADD COLUMN ProjectContext TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_projects ADD COLUMN PromptClosing TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_device_settings ADD COLUMN LegacyRepoMigrated INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_workflow_variable_definitions ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0"); } catch { }
            await _db!.ExecuteAsync("UPDATE dev_workflow_variable_definitions SET IsArchived = 0 WHERE IsArchived IS NULL");
            try { await _db!.ExecuteAsync("ALTER TABLE dev_global_programming_constraints ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE dev_project_only_constraints ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0"); } catch { }
            await _db!.ExecuteAsync("UPDATE dev_global_programming_constraints SET IsArchived = 0 WHERE IsArchived IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_project_only_constraints SET IsArchived = 0 WHERE IsArchived IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET AppendConstraints = 0 WHERE AppendConstraints IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET PickCount = 5 WHERE PickCount IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET IncludedGroups = '' WHERE IncludedGroups IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET SectionsJson = '[]' WHERE SectionsJson IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmUrlTemplate = '' WHERE ConfirmUrlTemplate IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmSuccessLabel = 'Confirmed' WHERE ConfirmSuccessLabel IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmFailureLabel = 'Failed' WHERE ConfirmFailureLabel IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET ConfirmFailurePromptTemplate = '' WHERE ConfirmFailurePromptTemplate IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_steps SET RequireGitUpToDate = 0 WHERE RequireGitUpToDate IS NULL");
            await _db!.ExecuteAsync("UPDATE dev_workflow_device_settings SET LegacyRepoMigrated = 0 WHERE LegacyRepoMigrated IS NULL");
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN StreakTargetDays INTEGER DEFAULT 365"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE games ADD COLUMN UseEscalationCaps INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN IsLevelUnlock INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN LevelUnlockCapId INTEGER NOT NULL DEFAULT 0"); } catch { }
            await _db!.ExecuteAsync("UPDATE games SET UseEscalationCaps = 0 WHERE UseEscalationCaps IS NULL");
            await _db!.ExecuteAsync("UPDATE game_activities SET IsLevelUnlock = 0 WHERE IsLevelUnlock IS NULL");
            await _db!.ExecuteAsync("UPDATE game_activities SET LevelUnlockCapId = 0 WHERE LevelUnlockCapId IS NULL");
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN StreakTotalDaysCap INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN StreakCapReachedNote TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE backup_locations ADD COLUMN RcloneRemote TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE rclone_presets ADD COLUMN RclonePath TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE rclone_presets ADD COLUMN Visibility INTEGER NOT NULL DEFAULT 2"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE rclone_presets ADD COLUMN BwLimitUp TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE rclone_presets ADD COLUMN BwLimitDown TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE rclone_queue ADD COLUMN Visibility INTEGER NOT NULL DEFAULT 2"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sequence_task_groups ADD COLUMN TaskCap INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sequence_task_items ADD COLUMN IsPendingTemplate INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sequence_task_items ADD COLUMN PendingTemplateAt TEXT"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sequence_task_items ADD COLUMN PendingTemplatePrompt TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE prompt_comparison_groups ADD COLUMN CriteriaJson TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE prompt_comparison_groups ADD COLUMN BatchFieldsJson TEXT NOT NULL DEFAULT ''"); } catch { }
            await _db!.ExecuteAsync("CREATE UNIQUE INDEX IF NOT EXISTS ix_seq_candidate_group_task ON sequence_task_candidates (GroupId, TaskItemId)");
            await _db!.ExecuteAsync("UPDATE sequence_task_groups SET TaskCap = 0 WHERE TaskCap IS NULL");
            await _db!.ExecuteAsync("UPDATE sequence_task_items SET IsPendingTest = 0 WHERE IsPendingTest IS NULL");
            await _db!.ExecuteAsync("UPDATE sequence_task_items SET IsPendingTemplate = 0 WHERE IsPendingTemplate IS NULL");
            await _db!.ExecuteAsync("UPDATE sequence_task_items SET PendingTemplatePrompt = '' WHERE PendingTemplatePrompt IS NULL");
            await _db!.ExecuteAsync("UPDATE sequence_data_points SET SortOrder = 0 WHERE SortOrder IS NULL");
            await _db!.ExecuteAsync("UPDATE sequence_data_points SET IsArchived = 0 WHERE IsArchived IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batches SET TargetPerImage = 10 WHERE TargetPerImage IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batches SET IsArchived = 0 WHERE IsArchived IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batches SET StorageKey = '' WHERE StorageKey IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batches SET Name = '' WHERE Name IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batches SET Settings = '' WHERE Settings IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batches SET InstructionTemplate = '' WHERE InstructionTemplate IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_images SET SortOrder = 0 WHERE SortOrder IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_images SET SafeName = '' WHERE SafeName IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_images SET OriginalFileName = '' WHERE OriginalFileName IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_images SET RelativePath = '' WHERE RelativePath IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_images SET StripRelativePath = '' WHERE StripRelativePath IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_images SET StripOriginalFileName = '' WHERE StripOriginalFileName IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_images SET PromptsText = '' WHERE PromptsText IS NULL");
            await _db!.ExecuteAsync("UPDATE agent_batch_prompt_rows SET RowNumber = 0 WHERE RowNumber IS NULL");
            await _db!.ExecuteAsync("UPDATE opening_clip_prompt_generations SET Name = '' WHERE Name IS NULL");
            await _db!.ExecuteAsync("UPDATE opening_clip_prompt_generations SET TitlesJson = '[]' WHERE TitlesJson IS NULL");
            await _db!.ExecuteAsync("UPDATE opening_clip_prompt_generations SET HooksJson = '[]' WHERE HooksJson IS NULL");
            await _db!.ExecuteAsync("UPDATE opening_clip_prompt_generations SET PromptsJson = '[]' WHERE PromptsJson IS NULL");
            await _db!.ExecuteAsync("UPDATE prompt_comparison_groups SET MinimumTrials = 2 WHERE MinimumTrials IS NULL");
            await _db!.ExecuteAsync("UPDATE prompt_comparison_groups SET Archived = 0 WHERE Archived IS NULL");
            await _db!.ExecuteAsync("UPDATE prompt_comparison_groups SET CriteriaJson = '' WHERE CriteriaJson IS NULL");
            await _db!.ExecuteAsync("UPDATE prompt_comparison_groups SET BatchFieldsJson = '' WHERE BatchFieldsJson IS NULL");
            await _db!.ExecuteAsync("UPDATE prompt_comparison_targets SET Archived = 0 WHERE Archived IS NULL");
            await _db!.ExecuteAsync("UPDATE prompt_comparison_templates SET Archived = 0 WHERE Archived IS NULL");
            try { await _db!.ExecuteAsync("ALTER TABLE backup_files ADD COLUMN Path TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE backup_files ADD COLUMN Visibility INTEGER NOT NULL DEFAULT 2"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE backup_file_items ADD COLUMN ParentItemId INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN ShowStreakAsDaysSinceStarted INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN CurrentStreakStartedAt TEXT"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN AutoSuggestThreshold INTEGER DEFAULT 30"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN ExcludeFromNotEveryDaySection INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN IsToBeTested INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN ManualPriority INTEGER"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN IsZeroCount INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN ZeroCountCompletedAt TEXT"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE games ADD COLUMN LastVisitedAt TEXT"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN LastAutoAwarded TEXT"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN TaskCount INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN TaskTarget INTEGER DEFAULT 1000"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN CodebasePath TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN SiteUrl TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN DeployCommand TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN ProjectSummary TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN TasksSinceSummaryUpdate INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN VisionRaw TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN VisionRefined TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN CompletedTaskTitles TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN CommitStatements TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN StuckAnalysisJson TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN PromptConstraints TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN WorkflowState INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN PendingTaskTitle TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN PendingCodexPrompt TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN PendingCommitMessage TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN PendingBatchSize INTEGER NOT NULL DEFAULT 1"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN QueuedTasksJson TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN QueuedTasksIndex INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN LatestQAReport TEXT DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE website_projects ADD COLUMN LatestQAReportCapturedAt TEXT"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sub_activities ADD COLUMN Allowance INTEGER DEFAULT 1"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sub_activities ADD COLUMN ConsecutiveAllDoneDays INTEGER DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sub_activities ADD COLUMN LastSubmissionDate TEXT"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sort_folders ADD COLUMN SetId INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sort_sets ADD COLUMN Device TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE sort_folders ADD COLUMN Device TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE favorite_source_folders ADD COLUMN Device TEXT NOT NULL DEFAULT ''"); } catch { }
            try
            {
                await _db!.ExecuteAsync("ALTER TABLE companions ADD COLUMN DefaultQuestionCount INTEGER NOT NULL DEFAULT 10");
                await _db!.ExecuteAsync("UPDATE companions SET DefaultQuestionCount = DefaultInterviewMinutes");
            }
            catch { }
            try
            {
                await _db!.ExecuteAsync("ALTER TABLE companion_interviews ADD COLUMN QuestionCount INTEGER NOT NULL DEFAULT 10");
                await _db!.ExecuteAsync("UPDATE companion_interviews SET QuestionCount = Minutes");
            }
            catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_interviews ADD COLUMN IdeaId INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_interviews ADD COLUMN VisibilityMode TEXT NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_interviews ADD COLUMN ExpAwarded INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_data_points ADD COLUMN IdeaId INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_data_points ADD COLUMN GameId TEXT NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_data_points ADD COLUMN Category TEXT NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_data_points ADD COLUMN VisibilityOverride INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_data_points ADD COLUMN ReplacedByPointId INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_data_points ADD COLUMN ReplacesPointId INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_data_points ADD COLUMN FocusPointId INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN StopsContributingAtLevel INTEGER NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN CappedPossibleLevel INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN CappedPossibleGameId TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN CappedPossibleCapId INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN CappedPossibleIsEscalation INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN CappedPossiblePromptPending INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN CappedPossibleReleaseNotified INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakAttempt INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakTargetDays INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakTotalDaysCap INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakCapReachedNote TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakCategory TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakOriginalCategory TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakAutoIncrement INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE game_activities ADD COLUMN PendingStreakShowAsDaysSinceStarted INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE games ADD COLUMN MoveNewActivitiesToPossibleWhileCapped INTEGER NULL"); } catch { }
            // NULL is the intentional default: no contribution limit for existing activities.
            await _db!.ExecuteAsync("UPDATE game_activities SET StopsContributingAtLevel = NULL WHERE StopsContributingAtLevel IS NULL");
            try { await _db!.ExecuteAsync("ALTER TABLE companions ADD COLUMN AvatarImage BLOB NULL"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companions ADD COLUMN AnchorTheme TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companions ADD COLUMN AnchorPrinciples TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companions ADD COLUMN AnchorExamples TEXT NOT NULL DEFAULT ''"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companions ADD COLUMN AnchorStrength TEXT NOT NULL DEFAULT 'Often'"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companions ADD COLUMN AvatarImageFit INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE companion_level_images ADD COLUMN ImageFit INTEGER NOT NULL DEFAULT 0"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE task_priority_metrics ADD COLUMN PriorityRangeMin INTEGER NOT NULL DEFAULT 1"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE task_priority_metrics ADD COLUMN PriorityRangeMax INTEGER NOT NULL DEFAULT 100"); } catch { }
            try { await _db!.ExecuteAsync("ALTER TABLE task_priority_metrics ADD COLUMN PriorityDirection TEXT NOT NULL DEFAULT 'higher_number_more_urgent'"); } catch { }
            await _db!.ExecuteAsync(
                "CREATE UNIQUE INDEX IF NOT EXISTS IX_task_metric_estimate_task_metric " +
                "ON task_metric_estimates(TaskId, MetricId)");

            System.Diagnostics.Debug.WriteLine("✓ All Bannister tables created/verified");
        }

        /// <summary>
        /// Create indexes for performance optimization.
        /// Uses IF NOT EXISTS for idempotency.
        /// </summary>
        private async Task CreateIndexesAsync()
        {
            await _db!.ExecuteAsync(@"
                CREATE INDEX IF NOT EXISTS idx_activity_autoaward 
                ON game_activities(IsAutoAward, AutoAwardFrequency)");

            await _db!.ExecuteAsync(@"
                CREATE INDEX IF NOT EXISTS idx_explog_user_game_date 
                ON exp_log(Username, Game, LoggedAt)");

            await _db!.ExecuteAsync(@"
                CREATE INDEX IF NOT EXISTS idx_streak_user_game_active 
                ON streak_attempts(Username, Game, IsActive)");

            await _db!.ExecuteAsync(@"
                CREATE INDEX IF NOT EXISTS idx_streak_activity 
                ON streak_attempts(Username, Game, ActivityId)");

            await _db!.ExecuteAsync(@"
                CREATE INDEX IF NOT EXISTS idx_companion_points_page
                ON companion_data_points(Username, CompanionId, Status, Priority DESC, CreatedAt DESC, Id DESC)");

            await _db!.ExecuteAsync(@"
                CREATE INDEX IF NOT EXISTS idx_companion_points_filters
                ON companion_data_points(Username, CompanionId, GameId, Category, VisibilityOverride)");

            System.Diagnostics.Debug.WriteLine("✓ All indexes created/verified");
        }

        #endregion

        #region Public API

        private static void InitializeCapPeriods(SQLiteConnection db)
        {
            db.CreateTable<LevelCapPeriod>();
            db.Execute(@"CREATE UNIQUE INDEX IF NOT EXISTS ix_level_cap_open
                ON level_cap_periods(Username, GameId, IsEscalation, CapId) WHERE EndedAtUtc IS NULL");

            // Activity and game edits also happen outside the cap services. Close the
            // period in the editing transaction, even if no status page is opened.
            db.Execute(@"CREATE TRIGGER IF NOT EXISTS cap_activity_change AFTER UPDATE ON game_activities
                WHEN OLD.HasLevelCap = 1 AND (NEW.HasLevelCap IS NOT 1 OR NEW.IsActive IS NOT 1
                    OR NEW.LevelCapAt IS NOT OLD.LevelCapAt OR NEW.DisplayDayStreak >= NEW.LevelCapStreakRequired
                    OR NEW.Game IS NOT OLD.Game OR NEW.Username IS NOT OLD.Username)
                BEGIN
                    UPDATE level_cap_periods SET EndedAtUtc = strftime('%Y-%m-%d %H:%M:%f','now')
                    WHERE IsEscalation = 0 AND CapId = OLD.Id AND EndedAtUtc IS NULL;
                END");
            db.Execute(@"CREATE TRIGGER IF NOT EXISTS cap_activity_delete AFTER DELETE ON game_activities
                WHEN OLD.HasLevelCap = 1 BEGIN
                    UPDATE level_cap_periods SET EndedAtUtc = strftime('%Y-%m-%d %H:%M:%f','now')
                    WHERE IsEscalation = 0 AND CapId = OLD.Id AND EndedAtUtc IS NULL;
                END");
            db.Execute(@"CREATE TRIGGER IF NOT EXISTS cap_game_disable AFTER UPDATE OF UseEscalationCaps ON games
                WHEN OLD.UseEscalationCaps = 1 AND NEW.UseEscalationCaps IS NOT 1 BEGIN
                    UPDATE level_cap_periods SET EndedAtUtc = strftime('%Y-%m-%d %H:%M:%f','now')
                    WHERE Username = OLD.Username AND GameId = OLD.GameId
                        AND IsEscalation = 1 AND EndedAtUtc IS NULL;
                END");

            BackfillLevelCapPeriods(db);
        }

        // The app supplies its cap-specific backfill; tools that link this service
        // can create the schema without marking an unperformed backfill complete.
        static partial void BackfillLevelCapPeriods(SQLiteConnection db);

        public async Task<ISQLiteAsyncConnection> GetConnectionAsync()
        {
            await InitAsync();

            if (_deviceMode.IsReadOnly)
            {
                _guardedReadOnlyDb ??= new ReadOnlySQLiteAsyncConnection(_db!);
                return _guardedReadOnlyDb;
            }

            return _db!;
        }

        /// <summary>
        /// Ensures a table exists for type T. In master mode, calls CreateTableAsync.
        /// In secondary (read-only) mode, this is a no-op — the schema is whatever the
        /// downloaded master DB has, and we cannot (and need not) create tables.
        ///
        /// Services that currently do:
        ///     var conn = await _db.GetConnectionAsync();
        ///     await conn.CreateTableAsync&lt;Foo&gt;();
        /// should switch to:
        ///     await _db.EnsureTableAsync&lt;Foo&gt;();
        /// </summary>
        public async Task EnsureTableAsync<T>() where T : new()
        {
            await InitAsync();
            if (_deviceMode.IsReadOnly) return;
            await _db!.CreateTableAsync<T>();
        }

        /// <summary>
        /// Create a consistent snapshot of the database into a temp file using SQLite's
        /// VACUUM INTO. This is safe to upload even while writes are happening — VACUUM INTO
        /// uses a read transaction so the resulting file is point-in-time consistent.
        /// The snapshot is encrypted with the same SQLCipher key as the live database.
        /// Caller is responsible for deleting the returned file when done.
        /// </summary>
        public async Task<string> CreateSnapshotAsync()
        {
            await InitAsync();

            string snapshotPath = Path.Combine(
                FileSystem.CacheDirectory,
                $"bannister_snapshot_{DateTime.UtcNow.Ticks}.db");

            if (File.Exists(snapshotPath))
                File.Delete(snapshotPath);

            // VACUUM INTO produces an encrypted target when the source connection
            // has SQLCipher key set, but the target file itself uses the same key
            // only if we re-key it. Simpler: VACUUM INTO into an unencrypted file is
            // not what we want. We want encrypted-with-the-same-key.
            //
            // SQLCipher's recommended snapshot pattern: VACUUM INTO produces a file
            // encrypted with the source DB's current key, because the new file is
            // written using the same page-level encryption.
            await _db!.ExecuteAsync($"VACUUM INTO '{EscapeSql(snapshotPath)}'");

            return snapshotPath;
        }

        /// <summary>
        /// Replace the current database file with the contents of <paramref name="sourcePath"/>.
        /// Closes the current connection, copies the file, and leaves the connection closed —
        /// callers must invoke ReinitializeAsync (or any subsequent GetConnectionAsync) to reopen.
        ///
        /// Used by SyncService after downloading a fresh DB from the server.
        /// </summary>
        public async Task ReplaceDatabaseFromAsync(
            string sourcePath,
            Func<Task>? beforeReplace = null,
            Func<Task>? afterReplace = null)
        {
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("Source database not found", sourcePath);

            // Close current connection so the file is unlocked
            if (_db != null)
            {
                await _db.CloseAsync();
                _db = null;
                _guardedReadOnlyDb = null;
                _isInitialized = false;
            }

            if (beforeReplace != null)
                await beforeReplace();

            // Atomic-ish replace: write to a temp path then move into place
            string tempPath = DatabasePath + ".incoming";
            if (File.Exists(tempPath)) File.Delete(tempPath);
            File.Copy(sourcePath, tempPath, overwrite: true);

            if (File.Exists(DatabasePath))
                File.Delete(DatabasePath);
            File.Move(tempPath, DatabasePath);

            // Reopen the replaced snapshot before any service or after-replace callback
            // can query it. Secondary mode reopens it read-only and does not alter its schema.
            await ReinitializeAsync();

            if (afterReplace != null)
                await afterReplace();

            System.Diagnostics.Debug.WriteLine("✓ Database file replaced from sync");
        }

        #endregion

        #region EXP Logging

        public async Task LogExpAsync(string username, string gameId, int activityId,
            string activityName, int expEarned, int levelBefore, int levelAfter)
        {
            await InitAsync();

            if (_deviceMode.IsReadOnly)
            {
                ReadOnlyModeNotifier.ShowBlockedWriteMessage();
                return;
            }

            var expState = await _db!.Table<ExpState>()
                .Where(x => x.Username == username && x.Game == gameId)
                .FirstOrDefaultAsync();

            var log = new ExpLog
            {
                Username = username,
                Game = gameId,
                ActivityId = activityId,
                ActivityName = activityName,
                DeltaExp = expEarned,
                TotalExp = expState?.TotalExp ?? 0,
                LevelBefore = levelBefore,
                LevelAfter = levelAfter,
                LoggedAt = DateTime.UtcNow
            };

            await _db!.InsertAsync(log);
        }

        public async Task<List<ExpLog>> GetExpLogsForGameAsync(string username, string gameId)
        {
            await InitAsync();
            return await _db!.Table<ExpLog>()
                .Where(x => x.Username == username && x.Game == gameId)
                .OrderByDescending(x => x.LoggedAtRaw)
                .ToListAsync();
        }

        public async Task<List<ExpLog>> GetExpLogsForDateRangeAsync(string username, string gameId,
            DateTime startDate, DateTime endDate)
        {
            await InitAsync();
            return (await _db!.Table<ExpLog>()
                .Where(x => x.Username == username && x.Game == gameId)
                .ToListAsync())
                .Where(x => x.KnownLoggedAt is DateTime date && date >= startDate && date <= endDate)
                .OrderByDescending(x => x.KnownLoggedAt).ToList();
        }

        public async Task<int> GetTotalExpForGameAsync(string username, string gameId)
        {
            await InitAsync();
            var logs = await _db!.Table<ExpLog>()
                .Where(x => x.Username == username && x.Game == gameId)
                .ToListAsync();

            return logs.Where(x => x.DeltaExp > 0).Sum(x => x.DeltaExp);
        }

        public async Task<int> GetActivityCompletionCountAsync(string username, string gameId, int activityId)
        {
            await InitAsync();
            return await _db!.Table<ExpLog>()
                .Where(x => x.Username == username && x.Game == gameId && x.ActivityId == activityId)
                .CountAsync();
        }

        public async Task<int> GetExpEarnedTodayAsync(string username, string gameId)
        {
            await InitAsync();
            var today = DateTime.Today;
            var tomorrow = today.AddDays(1);

            var logs = await GetExpLogsForDateRangeAsync(username, gameId, today, tomorrow.AddTicks(-1));

            return logs.Where(x => x.DeltaExp > 0).Sum(x => x.DeltaExp);
        }

        public async Task<int> GetExpEarnedThisWeekAsync(string username, string gameId)
        {
            await InitAsync();
            var today = DateTime.Today;
            var startOfWeek = today.AddDays(-(int)today.DayOfWeek);

            var logs = await GetExpLogsForDateRangeAsync(username, gameId, startOfWeek, DateTime.MaxValue);

            return logs.Where(x => x.DeltaExp > 0).Sum(x => x.DeltaExp);
        }

        #endregion

        #region Database Management

        public async Task DeleteDatabaseAsync()
        {
            if (_deviceMode.IsReadOnly)
            {
                ReadOnlyModeNotifier.ShowBlockedWriteMessage();
                return;
            }

            if (_db != null)
            {
                await _db.CloseAsync();
                _db = null;
                _guardedReadOnlyDb = null;
                _isInitialized = false;
            }

            if (File.Exists(DatabasePath))
            {
                File.Delete(DatabasePath);
            }

            _dbPassword = null;
        }

        public async Task DeleteDatabaseFileForImportRollbackAsync()
        {
            if (_db != null)
            {
                await _db.CloseAsync();
                _db = null;
                _guardedReadOnlyDb = null;
                _isInitialized = false;
            }

            if (File.Exists(DatabasePath))
                File.Delete(DatabasePath);

            _dbPassword = null;
        }

        public async Task<string> ExportDataAsync()
        {
            await InitAsync();

            var data = new
            {
                ExportedAt = DateTime.UtcNow,
                Users = await _db!.Table<User>().ToListAsync(),
                Games = await _db!.Table<Game>().ToListAsync(),
                Activities = await _db!.Table<Activity>().ToListAsync(),
                Dragons = await _db!.Table<Dragon>().ToListAsync(),
                DragonAttempts = await _db!.Table<Attempt>().ToListAsync(),
                StreakAttempts = await _db!.Table<StreakAttempt>().ToListAsync(),
                ExpStates = await _db!.Table<ExpState>().ToListAsync(),
                ExpLogs = await _db!.Table<ExpLog>().ToListAsync()
            };

            return System.Text.Json.JsonSerializer.Serialize(data, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true
            });
        }

        /// <summary>
        /// Force reinitialization of the database connection.
        /// Useful after restoring from backup.
        /// </summary>
        public async Task ReinitializeAsync()
        {
            if (_db != null)
            {
                await _db.CloseAsync();
                _db = null;
                _guardedReadOnlyDb = null;
            }
            _isInitialized = false;
            await InitAsync();
        }

        /// <summary>
        /// Change the database encryption password.
        /// Uses PRAGMA rekey to re-encrypt in place.
        /// Call this when the user changes their login password.
        /// </summary>
        public async Task<bool> ChangeDbPasswordAsync(string newPassword)
        {
            if (string.IsNullOrEmpty(newPassword))
                return false;

            await InitAsync();

            if (_deviceMode.IsReadOnly)
            {
                ReadOnlyModeNotifier.ShowBlockedWriteMessage();
                return false;
            }

            try
            {
                // PRAGMA rekey re-encrypts the entire database with the new key
                await _db!.ExecuteAsync($"PRAGMA rekey = '{EscapeSql(newPassword)}'");
                _dbPassword = newPassword;

                System.Diagnostics.Debug.WriteLine("✓ Database password changed successfully");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Failed to change DB password: {ex.Message}");
                return false;
            }
        }

        #endregion
    }
}
