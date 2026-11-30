using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed class LibraryConfigurationRepository(IDbConnectionFactory factory, ISessionContext session)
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
}
