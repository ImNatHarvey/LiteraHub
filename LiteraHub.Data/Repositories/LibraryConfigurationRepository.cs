using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed class LibraryConfigurationRepository(IDbConnectionFactory factory, ISessionContext session, IPasswordHasher? hasher = null)
{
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
        public DateTime ServerNow { get; set; }
        public DateTime? LastBackup { get; set; }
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
                (SELECT MAX(Version) FROM dbo.SchemaVersion) AS SchemaVersion,
                GETDATE() AS ServerNow,
                (SELECT MAX(b.backup_finish_date) FROM msdb.dbo.backupset b
                 WHERE b.database_name=DB_NAME() AND b.type='D' AND b.is_copy_only=1
                 AND b.name LIKE N'LiteraHub Manual %') AS LastBackup,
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
                AND b.name LIKE N'LiteraHub Manual %' AND b.backup_finish_date IS NOT NULL
                AND m.device_type=2
            ORDER BY b.backup_finish_date DESC, b.backup_set_id DESC;
            """);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        return rows.ToArray();
    }

    public async Task<string> CreateVerifiedBackupAsync(string password)
    {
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
    public Task<string> TestRestoreAsync(string path, string password) => RestoreCopyAsync(path, password, false);

    public Task<string> CreateRecoveredDatabaseAsync(string path, string password) => RestoreCopyAsync(path, password, true);

    private async Task<string> RestoreCopyAsync(string path, string password, bool keepCopy)
    {
        var actor = Actor;
        await VerifyExistingBackupAsync(path, password);
        if (keepCopy) await CreateVerifiedBackupAsync(password);
        if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
        await using var live = factory.CreateConnection(); await live.OpenAsync();
        await using (var tx = await live.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(live, tx, actor, true);
            await tx.CommitAsync();
        }
        string source = live.Database;
        string temporary = (keepCopy ? "LiteraHub_Recovered_" : "LiteraHub_RestoreTest_") + Guid.NewGuid().ToString("N");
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
        bool restored = false, retain = false;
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
            if (keepCopy)
            {
                await using var tx = await live.BeginTransactionAsync(IsolationLevel.Serializable);
                await AuthorizeAsync(live, tx, actor, true);
                if (session.Current != actor) throw new UnauthorizedAccessException("Session changed.");
                await tx.CommitAsync();
                await master.ExecuteAsync($"ALTER DATABASE [{temporary}] SET MULTI_USER;");
                retain = true;
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Test restore did not pass. Temporary database name: " + temporary + ". Check SQL Server for any incomplete copy. Live database was not replaced.", ex);
        }
        finally
        {
            if (restored && !retain)
            {
                // Only the unique database successfully created by this call is removed.
                try { await master.ExecuteAsync($"DROP DATABASE [{temporary}];", commandTimeout: 120); }
                catch (Exception ex) { throw new InvalidOperationException("Temporary restore cleanup failed. Ask your SQL administrator to remove " + temporary + ". Live database was not replaced.", ex); }
            }
        }
        await using (var tx = await live.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(live, tx, actor, true);
            await AuditWriter.WriteAsync(live, tx, actor, new AuditEvent(AuditModule.LibraryConfiguration, keepCopy ? AuditAction.DatabaseRecoveryCopyCreated : AuditAction.DatabaseRestoreTested, null));
            await tx.CommitAsync();
        }
        if (keepCopy) return temporary;
        return "The backup was restored to a temporary database, passed schema, owner and consistency checks, and the temporary copy was removed. No live library records were replaced.";
    }
    // Prepare a separate clean database; never drop or modify the live records.
    public async Task<string> CreateFreshDatabaseAsync(string password)
    {
        var actor = Actor;
        await CreateVerifiedBackupAsync(password);
        await using var live = factory.CreateConnection(); await live.OpenAsync();
        string hash, username;
        await using (var tx = await live.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await AuthorizeAsync(live, tx, actor, true);
            var owner = await live.QuerySingleAsync<(string Username, string PasswordHash)>(
                "SELECT Username,PasswordHash FROM dbo.Users WHERE UserId=@id", new { id = actor.UserId }, tx);
            username = owner.Username; hash = owner.PasswordHash;
            if (hasher is null || !hasher.Verify(password, hash) || session.Current != actor)
                throw new UnauthorizedAccessException("Current System Owner password is required.");
            await tx.CommitAsync();
        }
        string name = "LiteraHub_Fresh_" + Guid.NewGuid().ToString("N");
        var cs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(live.ConnectionString);
        try
        {
            var boot = await LiteraHub.Data.Bootstrap.DatabaseBootstrapper.RunAsync(
                new LiteraHub.Core.Settings.DatabaseOptions { Server = cs.DataSource, Name = name },
                hasher!, (_, _) => true);
            await using var fresh = new Microsoft.Data.SqlClient.SqlConnection(boot.ConnectionString);
            await fresh.OpenAsync();
            await using var liveTx = await live.BeginTransactionAsync(IsolationLevel.Serializable);
            await AuthorizeAsync(live, liveTx, actor, true);
            string currentHash = await live.QuerySingleAsync<string>("SELECT PasswordHash FROM dbo.Users WHERE UserId=@id", new { id = actor.UserId }, liveTx);
            if (session.Current != actor || currentHash != hash) throw new UnauthorizedAccessException("Owner credentials changed.");
            await using var tx = await fresh.BeginTransactionAsync(IsolationLevel.Serializable);
            int changed = await fresh.ExecuteAsync("UPDATE dbo.Users SET Username=@username,PasswordHash=@hash,MustChangePassword=0 WHERE IsSystemOwner=1", new { username, hash }, tx);
            if (changed != 1) throw new InvalidOperationException("Fresh owner validation failed.");
            await tx.CommitAsync();
            await AuditWriter.WriteAsync(live, liveTx, actor, new AuditEvent(AuditModule.LibraryConfiguration, AuditAction.DatabaseFreshCopyCreated, null));
            await liveTx.CommitAsync();
            return name;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Fresh database preparation did not complete. Check the separate database " + name + " with your SQL administrator. Live library records were not replaced.", ex);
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
