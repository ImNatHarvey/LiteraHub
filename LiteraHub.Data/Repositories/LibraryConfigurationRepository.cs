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
}
