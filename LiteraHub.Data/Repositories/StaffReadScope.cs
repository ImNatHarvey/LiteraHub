using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

internal static class StaffReadScope
{
    internal static async Task<T> ReadAsync<T>(IDbConnectionFactory factory, ISessionContext session,
        RolePermission permission, Func<DbConnection, DbTransaction, Task<T>> read)
    {
        var actor = session.Current ?? throw new RolePermissionDeniedException(permission);
        if (actor.StudentId.HasValue || StudentAccountPolicy.IsStudentRole(actor.RoleName))
            throw new RolePermissionDeniedException(permission);
        await using var conn = factory.CreateConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        int valid = await conn.ExecuteScalarAsync<int>($$"""
            SELECT COUNT(*) FROM dbo.Users u WITH (HOLDLOCK)
            JOIN dbo.Roles r WITH (HOLDLOCK) ON r.RoleId=u.RoleId
            WHERE {{AccountEligibility.Sql}} AND {{AccountEligibility.OwnSession}} AND u.StudentId IS NULL
            AND EXISTS (SELECT 1 FROM dbo.RolePermissions p WITH (HOLDLOCK)
                WHERE p.RoleId=r.RoleId AND p.PermissionKey=@permission);
            """, new { userId = actor.UserId, sessionRole = actor.RoleName, sessionStudentId = actor.StudentId,
                sessionVersion = actor.SessionVersion, permission = permission.ToString() }, tx);
        if (valid != 1 || !ReferenceEquals(session.Current, actor)) throw new RolePermissionDeniedException(permission);
        T result = await read(conn, tx);
        if (!ReferenceEquals(session.Current, actor)) throw new RolePermissionDeniedException(permission);
        await tx.CommitAsync();
        if (!ReferenceEquals(session.Current, actor)) throw new RolePermissionDeniedException(permission);
        return result;
    }
}
