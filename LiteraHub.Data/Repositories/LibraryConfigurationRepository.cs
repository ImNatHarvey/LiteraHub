using LiteraHub.Data.Bootstrap;
using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed class LibraryConfigurationRepository(IDbConnectionFactory factory, ISessionContext session, IPasswordHasher? hasher = null)
{
    private async Task<DatabaseMaintenanceLock> AcquireMaintenanceAsync()
    {
        await using var template = factory.CreateConnection();
        return await DatabaseMaintenanceLock.AcquireAsync(template.ConnectionString);
    }

    private static readonly string[] Keys = LibraryPolicy.Fields.Select(f => f.Key).ToArray();
    private UserSession Actor => session.Current ?? throw new UnauthorizedAccessException("Sign in first.");

    private async Task AuthorizeAsync(DbConnection db, DbTransaction tx, UserSession actor, bool edit)
    {
        var permission = edit ? RolePermission.LibraryConfigurationEdit : RolePermission.LibraryConfigurationView;
        if (session.Current != actor || actor.StudentId.HasValue || StudentAccountPolicy.IsStudentRole(actor.RoleName))
            throw new RolePermissionDeniedException(permission);
        int valid = await db.ExecuteScalarAsync<int>($$"""
            SELECT COUNT(*) FROM dbo.Users u WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.Roles r WITH (UPDLOCK,HOLDLOCK) ON r.RoleId=u.RoleId
            WHERE {{AccountEligibility.Sql}} AND {{AccountEligibility.OwnSession}}
            AND u.StudentId IS NULL AND u.IsSystemOwner=1
            AND EXISTS(SELECT 1 FROM dbo.RolePermissions p WITH (UPDLOCK,HOLDLOCK)
                       WHERE p.RoleId=r.RoleId AND p.PermissionKey=N'LibraryConfigurationView')
            AND (@edit=0 OR EXISTS(SELECT 1 FROM dbo.RolePermissions p WITH (UPDLOCK,HOLDLOCK)
                       WHERE p.RoleId=r.RoleId AND p.PermissionKey=N'LibraryConfigurationEdit'));
            """, new { userId = actor.UserId, sessionRole = actor.RoleName, sessionStudentId = actor.StudentId, sessionVersion = actor.SessionVersion, edit }, tx);
        if (valid != 1) throw new RolePermissionDeniedException(permission);
    }

    private static async Task<Dictionary<string, string>> ReadAsync(DbConnection db, DbTransaction tx)
    {
        var rows = await db.QueryAsync<(string Key, string Value)>("SELECT SettingKey,SettingValue FROM dbo.Settings WITH (UPDLOCK,HOLDLOCK) WHERE SettingKey IN @Keys", new { Keys }, tx);
        return rows.ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
    }

    public async Task<Dictionary<string, string>> GetAsync()
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, false);
        var values = await ReadAsync(db, tx);
        // Allow authorized staff to repair malformed existing values; never fabricate missing rows.
        if (values.Count != Keys.Length) throw new InvalidOperationException("Required policy settings are missing. Contact the database administrator.");
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await tx.CommitAsync(); return values;
    }

    public async Task<bool> SaveAsync(IReadOnlyDictionary<string, string> expected, IReadOnlyDictionary<string, string> proposed)
    {
        var actor = Actor;
        var next = LibraryPolicy.Validate(proposed);
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, true);
        var current = await ReadAsync(db, tx);
        if (current.Count != Keys.Length || expected.Count != Keys.Length || Keys.Any(k => !expected.TryGetValue(k, out var old) || !current.TryGetValue(k, out var actual) || old != actual))
            throw new InvalidOperationException("Library policies changed. Reload before saving.");
        bool changed = false;
        foreach (string key in Keys)
        {
            if (current[key] == next[key]) continue;
            int affected = await db.ExecuteAsync("UPDATE dbo.Settings SET SettingValue=@value WHERE SettingKey=@key", new { key, value = next[key] }, tx);
            if (affected != 1) throw new InvalidOperationException("Policy setting disappeared during save.");
            changed = true;
        }
        if (changed) await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.Updated, null));
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await tx.CommitAsync(); return changed;
    }
    public sealed class DatabaseState
    {
        public string DatabaseName { get; set; } = "";
        public int SchemaVersion { get; set; }
        public string ServerName { get; set; } = "";
        public DateTime DatabaseCreated { get; set; }
        public DateTime? LastAutomaticAttemptUtc { get; set; }
        public string? AutomaticAttemptResult { get; set; }
        public DateTime ServerNow { get; set; }
        public DateTime? LastBackup { get; set; }
        public bool AutomaticBackupEnabled { get; set; }
        public DateTime? LastAutomaticBackupUtc { get; set; }
        public DateTime? LastRestore { get; set; }
        public DateTime? RestoredBackupDate { get; set; }
        public int ExpectedSchemaVersion => LiteraHub.Data.Bootstrap.Migrations.All.Max(m => m.Version);
    }

    public async Task<DatabaseState> GetDatabaseStateAsync()
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, false);
        var state = await db.QuerySingleAsync<DatabaseState>("""
            SELECT DB_NAME() AS DatabaseName,
                CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName,
                (SELECT create_date FROM sys.databases WHERE database_id=DB_ID()) AS DatabaseCreated,
                (SELECT TRY_CONVERT(datetime2,SettingValue,126) FROM dbo.Settings WHERE SettingKey=N'AutomaticBackupAttemptUtc') AS LastAutomaticAttemptUtc,
                (SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'AutomaticBackupAttemptResult') AS AutomaticAttemptResult,
                (SELECT MAX(Version) FROM dbo.SchemaVersion) AS SchemaVersion,
                GETDATE() AS ServerNow,
                CAST(CASE WHEN COALESCE((SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'AutomaticBackupEnabled'), N'1') = N'1' THEN 1 ELSE 0 END AS bit) AS AutomaticBackupEnabled,
                (SELECT TRY_CONVERT(datetime2,SettingValue,126) FROM dbo.Settings WHERE SettingKey=N'AutomaticBackupLastUtc') AS LastAutomaticBackupUtc,
                (SELECT MAX(b.backup_finish_date) FROM msdb.dbo.backupset b
                 WHERE b.database_name=DB_NAME() AND b.type='D' AND b.is_copy_only=1
                 AND b.database_guid=(SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())
                 AND (b.name LIKE N'LiteraHub Manual %' OR b.name LIKE N'LiteraHub Automatic %')) AS LastBackup,
                r.restore_date AS LastRestore, r.backup_finish_date AS RestoredBackupDate
            FROM (SELECT 1 AS n) q
            OUTER APPLY (SELECT TOP (1) h.restore_date, b.backup_finish_date
                FROM msdb.dbo.restorehistory h LEFT JOIN msdb.dbo.backupset b ON b.backup_set_id=h.backup_set_id
                WHERE h.destination_database_name=DB_NAME() AND h.restore_type='D' AND h.recovery=1
                ORDER BY h.restore_date DESC, h.restore_history_id DESC) r;
            """, transaction: tx);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await tx.CommitAsync(); return state;
    }

    public sealed class BackupEntry
    {
        public string BackupName { get; set; } = "";
        public string ServerPath { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public decimal SizeBytes { get; set; }
    }

    public async Task<IReadOnlyList<BackupEntry>> GetBackupHistoryAsync()
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(db, tx, actor, false);
            await tx.CommitAsync();
        }
        var rows = await db.QueryAsync<BackupEntry>("""
            SELECT TOP (100) b.name AS BackupName, m.physical_device_name AS ServerPath,
                b.backup_finish_date AS CreatedAt, b.backup_size AS SizeBytes
            FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily m ON m.media_set_id=b.media_set_id
            WHERE b.database_name=DB_NAME() AND b.type='D' AND b.is_copy_only=1
                AND (b.name LIKE N'LiteraHub Manual %' OR b.name LIKE N'LiteraHub Automatic %') AND b.backup_finish_date IS NOT NULL
                AND m.device_type=2
            ORDER BY b.backup_finish_date DESC, b.backup_set_id DESC;
            """);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        return rows.ToArray();
    }

    public async Task<string> CreateVerifiedBackupAsync(string password)
    {
        await using var maintenance = await AcquireMaintenanceAsync();
        if (hasher is null) throw new InvalidOperationException("Backup password verification is not configured.");
        if (string.IsNullOrEmpty(password) || System.Text.Encoding.UTF8.GetByteCount(password) > 72)
            throw new UnauthorizedAccessException("Current System Owner password is required.");
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        // BACKUP cannot run inside an explicit user transaction. Authenticate immediately before it.
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(db, tx, actor, true);
            string hash = await db.QuerySingleAsync<string>("SELECT PasswordHash FROM dbo.Users WHERE UserId=@id", new { id = actor.UserId }, tx);
            if (!hasher.Verify(password, hash)) throw new UnauthorizedAccessException("Incorrect System Owner password.");
            if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
            await tx.CommitAsync();
        }
        string database = db.Database;
        if (!System.Text.RegularExpressions.Regex.IsMatch(database, "^[A-Za-z0-9_]{1,128}$") ||
            new[] { "master", "model", "msdb", "tempdb" }.Contains(database, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("The configured database is not a supported LiteraHub database.");
        // A unique file in SQL Server's default backup directory, not the client filesystem.
        string? folder = await db.ExecuteScalarAsync<string>("SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultBackupPath'))");
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("SQL Server has no reported default backup directory. Ask your database administrator to configure one.");
        string separator = folder.Contains('\\') ? "\\" : "/";
        string suffix = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N");
        string path = folder.TrimEnd('\\', '/') + separator + database + "_" + suffix + ".bak";
        string name = "LiteraHub Manual " + suffix;
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await db.ExecuteAsync($"BACKUP DATABASE [{database}] TO DISK=@path WITH COPY_ONLY, CHECKSUM, STOP_ON_ERROR, NAME=@name;", new { path, name }, commandTimeout: 600);
        await db.ExecuteAsync("RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM, STOP_ON_ERROR;", new { path }, commandTimeout: 600);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed. A backup may have been created on the server.");
        // The backup itself is not transactional with this audit insert.
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(db, tx, actor, true);
            await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.DatabaseBackupVerified, null));
            if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
            await tx.CommitAsync();
        }
        return path;
    }
    // Only verify a backup belonging to the current database's known backup history.
    public async Task<string> VerifyExistingBackupAsync(string path, string password)
    {
        await using var maintenance = await AcquireMaintenanceAsync();
        return await VerifyExistingBackupAsyncCore(path, password);
    }

    private async Task<string> VerifyExistingBackupAsyncCore(string path, string password)
    {
        if (hasher is null) throw new InvalidOperationException("Backup password verification is not configured.");
        if (string.IsNullOrEmpty(password) || System.Text.Encoding.UTF8.GetByteCount(password) > 72)
            throw new UnauthorizedAccessException("Current System Owner password is required.");
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(db, tx, actor, true);
            string hash = await db.QuerySingleAsync<string>("SELECT PasswordHash FROM dbo.Users WHERE UserId=@id", new { id = actor.UserId }, tx);
            if (!hasher.Verify(password, hash)) throw new UnauthorizedAccessException("Incorrect System Owner password.");
            if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
            await tx.CommitAsync();
        }
        var history = await GetBackupHistoryAsync();
        if (!history.Any(b => string.Equals(b.ServerPath, path, StringComparison.Ordinal)))
            throw new InvalidOperationException("Select a backup from the current database history.");
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await db.ExecuteAsync("RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM, STOP_ON_ERROR;", new { path }, commandTimeout: 600);
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(db, tx, actor, true);
            await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.DatabaseBackupVerified, null));
            if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
            await tx.CommitAsync();
        }
        return path;
    }
    // Rehearse a restore without replacing or modifying the operational database.
    public async Task<string> TestRestoreAsync(string path, string password)
    {
        await using var maintenance = await AcquireMaintenanceAsync();
        return await TestRestoreAsyncCore(path, password);
    }

    private async Task<string> TestRestoreAsyncCore(string path, string password)
    {
        var actor = Actor;
        await VerifyExistingBackupAsyncCore(path, password);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await using var live = factory.CreateConnection(); await live.OpenAsync();
        await using (var tx = await live.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(live, tx, actor, true);
            await tx.CommitAsync();
        }
        string source = live.Database;
        string temporary = "LiteraHub_RestoreTest_" + Guid.NewGuid().ToString("N");
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(live.ConnectionString) { InitialCatalog = "master", Pooling = false };
        await using var master = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
        await master.OpenAsync();
        var header = (await master.QueryAsync<RestoreHeader>("RESTORE HEADERONLY FROM DISK=@path;", new { path }, commandTimeout: 600)).ToArray();
        if (header.Length != 1 || header[0].BackupType != 1 || header[0].Position != 1 ||
            !string.Equals(header[0].DatabaseName, source, StringComparison.OrdinalIgnoreCase) || !header[0].HasBackupChecksums)
            throw new InvalidOperationException("The backup is not a supported single full backup of the current database.");
        var files = (await master.QueryAsync<RestoreFile>("RESTORE FILELISTONLY FROM DISK=@path WITH FILE=1;", new { path }, commandTimeout: 600)).ToArray();
        if (files.Length == 0 || !files.Any(f => f.Type == "D") || !files.Any(f => f.Type == "L") || files.Any(f => f.Type is not ("D" or "L")))
            throw new InvalidOperationException("Unsupported backup file layout. Ask your SQL Server administrator to restore it manually.");
        string? dataFolder = await master.ExecuteScalarAsync<string>("SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultDataPath'));");
        string? logFolder = await master.ExecuteScalarAsync<string>("SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultLogPath'));");
        if (string.IsNullOrWhiteSpace(dataFolder) || string.IsNullOrWhiteSpace(logFolder))
            throw new InvalidOperationException("SQL Server default data or log directory is unavailable.");
        static string Literal(string text) => "N'" + text.Replace("'", "''") + "'";
        static string JoinServerPath(string folder, string file) => folder.TrimEnd('\\', '/') + (folder.Contains('\\') ? "\\" : "/") + file;
        var moves = files.Select((f, i) => "MOVE " + Literal(f.LogicalName) + " TO " + Literal(JoinServerPath(f.Type == "L" ? logFolder : dataFolder, temporary + "_" + i + (f.Type == "L" ? ".ldf" : ".mdf")))).ToArray();
        string move = string.Join(", ", moves);
        if (await master.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.databases WHERE name=@temporary", new { temporary }) != 0)
            throw new InvalidOperationException("Temporary restore name already exists. Retry.");
        await master.ExecuteAsync("RESTORE VERIFYONLY FROM DISK=@path WITH FILE=1, CHECKSUM, STOP_ON_ERROR, " + move + ";", new { path }, commandTimeout: 600);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        // Reauthorize after the potentially slow preflight and before the restore.
        await using (var tx = await live.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(live, tx, actor, true);
            await tx.CommitAsync();
        }
        bool restored = false;
        try
        {
            await master.ExecuteAsync($"RESTORE DATABASE [{temporary}] FROM DISK=@path WITH FILE=1, RECOVERY, RESTRICTED_USER, CHECKSUM, STOP_ON_ERROR, {move};", new { path }, commandTimeout: 600);
            restored = true;
            int version = await master.ExecuteScalarAsync<int>($"SELECT MAX(Version) FROM [{temporary}].dbo.SchemaVersion;");
            int current = await live.ExecuteScalarAsync<int>("SELECT MAX(Version) FROM dbo.SchemaVersion;");
            int owner = await master.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM [{temporary}].dbo.SystemOwnerAnchor a JOIN [{temporary}].dbo.Users u ON a.UserId=u.UserId JOIN [{temporary}].dbo.Roles r ON r.RoleId=u.RoleId WHERE a.SingletonId=1 AND u.IsSystemOwner=1 AND u.IsActive=1 AND r.Name=N'Admin' AND r.IsSystem=1 AND r.IsActive=1;");
            if (version != current || owner != 1) throw new InvalidOperationException("Restored copy failed schema or owner validation.");
            var issues = (await master.QueryAsync($"DBCC CHECKDB ([{temporary}]) WITH NO_INFOMSGS, ALL_ERRORMSGS, TABLERESULTS;", commandTimeout: 600)).ToArray();
            if (issues.Length != 0) throw new InvalidOperationException("Restored copy failed database consistency checks.");

        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Test restore did not pass. Temporary database name: " + temporary + ". Check SQL Server for any incomplete copy. Live database was not replaced.", ex);
        }
        finally
        {
            if (restored)
            {
                // Only the unique database successfully created by this call is removed.
                try { await master.ExecuteAsync($"DROP DATABASE [{temporary}];", commandTimeout: 120); }
                catch (Exception ex) { throw new InvalidOperationException("Temporary restore cleanup failed. Ask your SQL administrator to remove " + temporary + ". Live database was not replaced.", ex); }
            }
        }
        await using (var tx = await live.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(live, tx, actor, true);
            await AuditWriter.WriteAsync(live, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.DatabaseRestoreTested, null));
            await tx.CommitAsync();
        }
        return "The backup was restored to a temporary database, passed schema, owner and consistency checks, and the temporary copy was removed. No live library records were replaced.";
    }
    // Factory reset is intentionally limited to the canonical operational database.
    // Never drop a test, recovered, renamed, or system database.
    public async Task<string> FactoryResetAsync(string password, string confirmation)
    {
        await using var maintenance = await AcquireMaintenanceAsync();
        if (!string.Equals(confirmation, "RESET", StringComparison.Ordinal))
            throw new InvalidOperationException("Type RESET to confirm factory reset.");
        if (hasher is null || string.IsNullOrEmpty(password) || System.Text.Encoding.UTF8.GetByteCount(password) > 72)
            throw new UnauthorizedAccessException("Current System Owner password is required.");
        var actor = Actor;
        await using var template = factory.CreateConnection();
        var original = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(template.ConnectionString);
        // Clear only this application's pools; never forcibly disconnect other users.
        using (var pooled = new Microsoft.Data.SqlClient.SqlConnection(original.ConnectionString))
            Microsoft.Data.SqlClient.SqlConnection.ClearPool(pooled);
        original.Pooling = false;
        await using var db = new Microsoft.Data.SqlClient.SqlConnection(original.ConnectionString);
        await db.OpenAsync();
        async Task ConfirmOwnerAsync(bool audit)
        {
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
            await AuthorizeAsync(db, tx, actor, true);
            var hash = await db.QuerySingleAsync<string>("SELECT u.PasswordHash FROM dbo.Users u JOIN dbo.SystemOwnerAnchor a ON a.UserId=u.UserId WHERE a.SingletonId=1 AND u.UserId=@id AND u.IsSystemOwner=1", new { id = actor.UserId }, tx);
            if (!hasher.Verify(password, hash) || session.Current != actor)
                throw new UnauthorizedAccessException("Incorrect System Owner password or session changed.");
            if (audit) await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.DatabaseFactoryResetAuthorized, null));
            await tx.CommitAsync();
        }
        await ConfirmOwnerAsync(false);
        if (!string.Equals(db.Database, "LiteraHub", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Factory reset is available only for the operational database named LiteraHub.");
        var identity = await db.QuerySingleAsync<(int Id, DateTime Created, string Access, bool AsyncStats)>(
            "SELECT database_id,create_date,user_access_desc,is_auto_update_stats_async_on FROM sys.databases WHERE database_id=DB_ID();");
        if (identity.Access != "MULTI_USER" || identity.AsyncStats)
            throw new InvalidOperationException("Database must be in MULTI_USER mode with asynchronous statistics updates off. Contact your SQL Server administrator.");
        string? folder = await db.ExecuteScalarAsync<string>("SELECT CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultBackupPath'));");
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("SQL Server backup directory is unavailable. Reset cancelled.");
        string suffix = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N");
        string path = folder.TrimEnd('\\', '/') + (folder.Contains('\\') ? "\\" : "/") + "LiteraHub_PreReset_" + suffix + ".bak";
        string name = "LiteraHub Manual PreReset " + suffix;
        bool exclusive = false, dropped = false;
        try
        {
            // NO_WAIT fails rather than rolling back other clients' transactions.
            await db.ExecuteAsync("ALTER DATABASE [LiteraHub] SET SINGLE_USER WITH NO_WAIT;", commandTimeout: 30);
            exclusive = true;
            await ConfirmOwnerAsync(true);
            await db.ExecuteAsync("BACKUP DATABASE [LiteraHub] TO DISK=@path WITH COPY_ONLY, CHECKSUM, STOP_ON_ERROR, NAME=@name;", new { path, name }, commandTimeout: 600);
            await db.ExecuteAsync("RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM, STOP_ON_ERROR;", new { path }, commandTimeout: 600);
            await ConfirmOwnerAsync(false);
            if (session.Current != actor) throw new UnauthorizedAccessException("Session changed. Reset cancelled.");
            // Switching to master releases our database slot. If another connection wins the slot,
            // DROP DATABASE fails rather than forcibly disconnecting it. Do not retry automatically.
            await db.ExecuteAsync("""
                USE master;
                IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE name=N'LiteraHub' AND database_id=@id AND create_date=@created AND user_access_desc=N'SINGLE_USER')
                    THROW 51000, 'Database identity or access mode changed. Reset cancelled.', 1;
                DROP DATABASE [LiteraHub];
                """, new { id = identity.Id, created = identity.Created }, commandTimeout: 30);
            dropped = true;
            return path;
        }
        catch (Exception ex) when (exclusive)
        {
            throw new RecoveryRequiredException("Factory reset was not confirmed. Do not retry blindly. Check SQL Server before continuing. Recovery backup location (if created): " + path, ex);
        }
        finally
        {
            if (exclusive && !dropped)
            {
                try
                {
                    var masterOptions = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(original.ConnectionString) { InitialCatalog = "master", Pooling = false };
                    await db.CloseAsync();
                    await using var master = new Microsoft.Data.SqlClient.SqlConnection(masterOptions.ConnectionString);
                    await master.OpenAsync();
                    await master.ExecuteAsync("""
                        IF EXISTS (SELECT 1 FROM sys.databases WHERE name=N'LiteraHub' AND database_id=@id AND create_date=@created AND user_access_desc=N'SINGLE_USER')
                            ALTER DATABASE [LiteraHub] SET MULTI_USER WITH NO_WAIT;
                        """, new { id = identity.Id, created = identity.Created }, commandTimeout: 30);
                }
                catch (Exception ex)
                {
                    throw new RecoveryRequiredException("Reset failed and normal database access could not be confirmed. Contact your SQL Server administrator. Recovery backup location (if created): " + path, ex);
                }
            }
        }
    }

    private async Task ConfirmMaintenanceOwnerAsync(DbConnection db, UserSession actor, string password, AuditAction? action = null)
    {
        if (hasher is null || string.IsNullOrEmpty(password) || System.Text.Encoding.UTF8.GetByteCount(password) > 72)
            throw new UnauthorizedAccessException("Current System Owner password is required.");
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, true);
        string hash = await db.QuerySingleAsync<string>("SELECT u.PasswordHash FROM dbo.Users u JOIN dbo.SystemOwnerAnchor a ON a.UserId=u.UserId WHERE a.SingletonId=1 AND u.UserId=@id AND u.IsSystemOwner=1", new { id = actor.UserId }, tx);
        if (!hasher.Verify(password, hash) || session.Current != actor)
            throw new UnauthorizedAccessException("Incorrect System Owner password or session changed.");
        if (action.HasValue) await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, action.Value, null));
        await tx.CommitAsync();
    }

    private static void RequireCanonical(DbConnection db)
    {
        if (!string.Equals(db.Database, "LiteraHub", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This maintenance operation is available only for the operational database named LiteraHub.");
    }

    // No migration is needed: a missing enable setting defaults to on; explicit opt-outs persist.
    public async Task<string> SetAutomaticBackupAsync(bool enabled, string password)
    {
        await using var maintenance = await AcquireMaintenanceAsync();
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await ConfirmMaintenanceOwnerAsync(db, actor, password);
        RequireCanonical(db);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, true);
        // Recheck the password in the same transaction as the change.
        var hash = await db.QuerySingleAsync<string>("SELECT PasswordHash FROM dbo.Users WHERE UserId=@id", new { id = actor.UserId }, tx);
        if (hasher is null || !hasher.Verify(password, hash) || session.Current != actor) throw new UnauthorizedAccessException("Current System Owner password is required.");
        await WriteMaintenanceSettingAsync(db, tx, "AutomaticBackupEnabled", enabled ? "1" : "0");
        await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.AutomaticBackupConfigured, null));
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await tx.CommitAsync();
        return enabled ? "Automatic backup enabled. Runs when the System Owner is signed in." : "Automatic backup disabled.";
    }

    private static Task<int> WriteMaintenanceSettingAsync(DbConnection db, DbTransaction tx, string key, string value) =>
        db.ExecuteAsync("""
            UPDATE dbo.Settings SET SettingValue=@value WHERE SettingKey=@key;
            IF @@ROWCOUNT=0 INSERT dbo.Settings(SettingKey,SettingValue) VALUES(@key,@value);
            """, new { key, value }, tx);

    private static async Task<string> BackupOnConnectionAsync(DbConnection db, string kind)
    {
        RequireCanonical(db);
        string? folder = await db.ExecuteScalarAsync<string>("SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'));");
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("SQL Server backup directory unavailable.");
        string suffix = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N");
        string path = folder.TrimEnd('\\', '/') + (folder.Contains('\\') ? "\\" : "/") + "LiteraHub_" + kind.Replace(' ', '_') + "_" + suffix + ".bak";
        string name = "LiteraHub " + kind + " " + suffix;
        await db.ExecuteAsync("BACKUP DATABASE [LiteraHub] TO DISK=@path WITH COPY_ONLY,CHECKSUM,STOP_ON_ERROR,NAME=@name;", new { path, name }, commandTimeout: 600);
        await db.ExecuteAsync("RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM,STOP_ON_ERROR;", new { path }, commandTimeout: 600);
        return path;
    }

    // Runs at most once per 24 hours after a successful verified automatic backup.
    // A nonpooled SQL session owns the cross-client lock; closing it releases the lock.
    public async Task<string?> RunAutomaticBackupIfDueAsync()
    {
        var actor = Actor;
        await using var template = factory.CreateConnection();
        var options = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(template.ConnectionString) { Pooling = false };
        await using var maintenance = await DatabaseMaintenanceLock.TryAcquireAsync(options.ConnectionString);
        if (maintenance is null) return null;
        await using var db = new Microsoft.Data.SqlClient.SqlConnection(options.ConnectionString); await db.OpenAsync();
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(db, tx, actor, true); await tx.CommitAsync();
        }
        RequireCanonical(db);
        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(db, tx, actor, true);
            bool due = await db.ExecuteScalarAsync<bool>("""
                SELECT CAST(CASE WHEN COALESCE((SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'AutomaticBackupEnabled'), N'1') = N'1'
                AND NOT EXISTS(SELECT 1 FROM dbo.Settings WHERE SettingKey=N'AutomaticBackupLastUtc'
                AND TRY_CONVERT(datetime2,SettingValue,126) > DATEADD(hour,-24,SYSUTCDATETIME())) THEN 1 ELSE 0 END AS bit);
                """, transaction: tx);
            await tx.CommitAsync(); if (!due) return null;
        }
        if (session.Current != actor) return null;
        await RecordAutomaticAttemptAsync(db, actor, "Pending", null);
        try
        {
            string path = await BackupOnConnectionAsync(db, "Automatic");
            await RecordAutomaticAttemptAsync(db, actor, "Verified", AuditAction.AutomaticBackupVerified);
            return path;
        }
        catch
        {
            // The database can itself be unavailable. Preserve the original error for the caller.
            try { await RecordAutomaticAttemptAsync(db, actor, "Failed", AuditAction.AutomaticBackupFailed); }
            catch (Exception logError) { System.Diagnostics.Debug.WriteLine(logError.GetType().Name); }
            throw;
        }
    }

    private async Task RecordAutomaticAttemptAsync(DbConnection db, UserSession actor, string result, AuditAction? action)
    {
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, true);
        string now = await db.ExecuteScalarAsync<string>("SELECT CONVERT(nvarchar(33),SYSUTCDATETIME(),126);", transaction: tx)
            ?? throw new InvalidOperationException("Server clock unavailable.");
        await WriteMaintenanceSettingAsync(db, tx, "AutomaticBackupAttemptUtc", now);
        await WriteMaintenanceSettingAsync(db, tx, "AutomaticBackupAttemptResult", result);
        if (result == "Verified") await WriteMaintenanceSettingAsync(db, tx, "AutomaticBackupLastUtc", now);
        if (action.HasValue)
            await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, action.Value, null,
                result == "Failed" ? AuditOutcome.Failed : AuditOutcome.Success));
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await tx.CommitAsync();
    }

    public sealed class RecoveryRequiredException(string message, Exception inner) : InvalidOperationException(message, inner) { }
    private sealed class CurrentFile
    {
        public string LogicalName { get; set; } = "";
        public string PhysicalName { get; set; } = "";
        public string Type { get; set; } = "";
    }

    public async Task<string> RestoreDatabaseAsync(string path, string password, string confirmation)
    {
        await using var maintenance = await AcquireMaintenanceAsync();
        if (!string.Equals(confirmation, "RESTORE", StringComparison.Ordinal)) throw new InvalidOperationException("Type RESTORE to confirm.");
        var actor = Actor;
        // Authenticate before preflight; reject noncanonical targets even for valid owners.
        await using (var check = factory.CreateConnection())
        {
            await check.OpenAsync(); await ConfirmMaintenanceOwnerAsync(check, actor, password); RequireCanonical(check);
        }
        await TestRestoreAsyncCore(path, password);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await using var template = factory.CreateConnection();
        var options = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(template.ConnectionString);
        using (var pooled = new Microsoft.Data.SqlClient.SqlConnection(options.ConnectionString)) Microsoft.Data.SqlClient.SqlConnection.ClearPool(pooled);
        options.Pooling = false;
        await using var db = new Microsoft.Data.SqlClient.SqlConnection(options.ConnectionString); await db.OpenAsync();
        await ConfirmMaintenanceOwnerAsync(db, actor, password); RequireCanonical(db);
        var identity = await db.QuerySingleAsync<(int Id, DateTime Created, string Access, bool AsyncStats)>("SELECT database_id,create_date,user_access_desc,is_auto_update_stats_async_on FROM sys.databases WHERE database_id=DB_ID();");
        if (identity.Access != "MULTI_USER" || identity.AsyncStats) throw new InvalidOperationException("Close other connections; SQL Server must be in MULTI_USER mode with asynchronous statistics off.");
        var header = (await db.QueryAsync<RestoreHeader>("RESTORE HEADERONLY FROM DISK=@path;", new { path }, commandTimeout: 600)).ToArray();
        if (header.Length != 1 || header[0].BackupType != 1 || header[0].Position != 1 || !header[0].HasBackupChecksums || !string.Equals(header[0].DatabaseName, "LiteraHub", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unsupported backup. Restore cancelled.");
        var files = (await db.QueryAsync<RestoreFile>("RESTORE FILELISTONLY FROM DISK=@path WITH FILE=1;", new { path }, commandTimeout: 600)).ToArray();
        var current = (await db.QueryAsync<CurrentFile>("SELECT name AS LogicalName,physical_name AS PhysicalName,CASE type WHEN 0 THEN 'D' WHEN 1 THEN 'L' ELSE '?' END AS Type FROM sys.database_files;")).ToArray();
        if (files.Length != current.Length || files.Length == 0 || files.Any(f => f.Type is not ("D" or "L") || current.Count(c => c.LogicalName == f.LogicalName && c.Type == f.Type) != 1))
            throw new InvalidOperationException("Backup file layout does not match the current database. Contact your SQL Server administrator.");
        static string Literal(string text) => "N'" + text.Replace("'", "''") + "'";
        string moves = string.Join(", ", files.Select(f => "MOVE " + Literal(f.LogicalName) + " TO " + Literal(current.Single(c => c.LogicalName == f.LogicalName && c.Type == f.Type).PhysicalName)));
        bool exclusive = false, attempted = false, completed = false;
        string? recovery = null;
        try
        {
            await db.ExecuteAsync("ALTER DATABASE [LiteraHub] SET SINGLE_USER WITH NO_WAIT;", commandTimeout: 30);
            exclusive = true;
            await ConfirmMaintenanceOwnerAsync(db, actor, password, AuditAction.DatabaseRestoreAuthorized);
            recovery = await BackupOnConnectionAsync(db, "Manual PreRestore");
            await ConfirmMaintenanceOwnerAsync(db, actor, password);
            long previousMax = await db.ExecuteScalarAsync<long>("SELECT ISNULL(MAX(SessionVersion),0) FROM dbo.Users;");
            if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
            // Do not force-disconnect competing clients. SQL Server enforces exclusive access on RESTORE.
            await db.ChangeDatabaseAsync("master");
            int same = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.databases WHERE name=N'LiteraHub' AND database_id=@id AND create_date=@created AND user_access_desc=N'SINGLE_USER';", new { id = identity.Id, created = identity.Created });
            if (same != 1) throw new InvalidOperationException("Database identity changed. Restore cancelled.");
            attempted = true;
            await db.ExecuteAsync("RESTORE DATABASE [LiteraHub] FROM DISK=@path WITH FILE=1,REPLACE,RECOVERY,RESTRICTED_USER,CHECKSUM,STOP_ON_ERROR," + moves + ";", new { path }, commandTimeout: 600);
            int schema = await db.ExecuteScalarAsync<int>("SELECT MAX(Version) FROM [LiteraHub].dbo.SchemaVersion;");
            int owner = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM [LiteraHub].dbo.SystemOwnerAnchor a JOIN [LiteraHub].dbo.Users u ON a.UserId=u.UserId JOIN [LiteraHub].dbo.Roles r ON r.RoleId=u.RoleId WHERE a.SingletonId=1 AND u.IsSystemOwner=1 AND u.IsActive=1 AND r.Name=N'Admin' AND r.IsSystem=1 AND r.IsActive=1;");
            if (schema != LiteraHub.Data.Bootstrap.Migrations.All.Max(m => m.Version) || owner != 1) throw new InvalidOperationException("Restored schema or owner invalid.");
            var issues = (await db.QueryAsync("DBCC CHECKDB ([LiteraHub]) WITH NO_INFOMSGS,ALL_ERRORMSGS,TABLERESULTS;", commandTimeout: 600)).ToArray();
            if (issues.Length != 0) throw new InvalidOperationException("Restored database failed consistency checks.");
            // Change all restored session versions before normal access resumes. Use a high random epoch
            // above both known maxima to avoid reviving sessions from an earlier backup or factory reset.
            long restoredMax = await db.ExecuteScalarAsync<long>("SELECT ISNULL(MAX(SessionVersion),0) FROM [LiteraHub].dbo.Users;");
            long floor = Math.Max(previousMax, restoredMax);
            long random = BitConverter.ToInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) & 0x0FFFFFFFFFFFFFFFL;
            long epoch = checked(floor + 1 + (random >> 8));
            await db.ChangeDatabaseAsync("LiteraHub");
            await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                await db.ExecuteAsync("UPDATE dbo.Users SET SessionVersion=@epoch;", new { epoch }, tx);
                // Restored configuration may be old. Require the owner to explicitly enable automatic backup again.
                await WriteMaintenanceSettingAsync(db, tx, "AutomaticBackupEnabled", "0");
                await db.ExecuteAsync("DELETE dbo.Settings WHERE SettingKey IN (N'AutomaticBackupAttemptUtc',N'AutomaticBackupAttemptResult',N'AutomaticBackupLastUtc');", transaction: tx);
                await AuditWriter.WriteAsync(db, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.DatabaseRestoreCompleted, null));
                await tx.CommitAsync();
            }
            await db.ExecuteAsync("ALTER DATABASE [LiteraHub] SET MULTI_USER WITH NO_WAIT;", commandTimeout: 30);
            completed = true;
            return recovery!;
        }
        catch (Exception ex) when (attempted)
        {
            // A restore failure may leave the database in RESTORING or restricted mode. Never blindly retry.
            throw new RecoveryRequiredException("Restore completion could not be confirmed. Close LiteraHub and contact the SQL Server administrator. Pre-restore recovery backup: " + recovery, ex);
        }
        finally
        {
            if (exclusive && !attempted && !completed)
            {
                try
                {
                    await db.ChangeDatabaseAsync("master");
                    await db.ExecuteAsync("IF EXISTS(SELECT 1 FROM sys.databases WHERE name=N'LiteraHub' AND database_id=@id AND create_date=@created AND user_access_desc=N'SINGLE_USER') ALTER DATABASE [LiteraHub] SET MULTI_USER WITH NO_WAIT;", new { id = identity.Id, created = identity.Created }, commandTimeout: 30);
                }
                catch (Exception ex) { throw new RecoveryRequiredException("Normal database access could not be confirmed. Close LiteraHub and contact the SQL Server administrator. Recovery backup (if created): " + recovery, ex); }
            }
        }
    }

    private sealed class RestoreHeader
    {
        public string DatabaseName { get; set; } = "";
        public short BackupType { get; set; }
        public short Position { get; set; }
        public bool HasBackupChecksums { get; set; }
    }
    private sealed class RestoreFile
    {
        public string LogicalName { get; set; } = "";
        public string Type { get; set; } = "";
    }
}
