using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

/// <summary>Staff-only inventory operations. The same book lock serializes these with circulation.</summary>
public sealed class CopyInventoryRepository(IDbConnectionFactory factory, ISessionContext session)
{
    private UserSession Actor => session.Current ?? throw new UnauthorizedAccessException("Sign in first.");

    private static async Task AuthorizeAsync(DbConnection db, DbTransaction tx, UserSession actor, RolePermission permission)
    {
        await DelegationGuard.LoadAsync(db, tx, actor, permission, RolePermission.BooksView);
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE UserId=@UserId AND SessionVersion=@SessionVersion;", actor, tx) != 1)
            throw new RolePermissionDeniedException(permission);
    }

    private static async Task LockBookAsync(DbConnection db, DbTransaction tx, int bookId, bool activeRequired)
    {
        bool? active = await db.QuerySingleOrDefaultAsync<bool?>("SELECT IsActive FROM dbo.Books WITH(UPDLOCK,HOLDLOCK) WHERE BookId=@bookId;", new { bookId }, tx);
        if (active is null || (activeRequired && !active.Value)) throw new InvalidOperationException("Book not found or archived.");
        await BookCopyInventory.InitializeAsync(db, tx, bookId);
    }

    public async Task<IReadOnlyList<PhysicalBookCopy>> GetCopiesAsync(int bookId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BooksView);
        await LockBookAsync(db, tx, bookId, false);
        var rows = (await db.QueryAsync<PhysicalBookCopy>(BookCopyInventory.SelectCopies + " WHERE c.BookId=@bookId ORDER BY c.CopyId;", new { bookId }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }

    public async Task<IReadOnlyList<BookCopyHistoryRow>> GetHistoryAsync(int bookId, int copyId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BooksView);
        var rows = (await db.QueryAsync<BookCopyHistoryRow>("""
            SELECT h.EventId,h.CopyId,h.Kind,COALESCE(s.Name,N'Unassessed') Condition,h.State,h.Eligibility,h.DefectNotes,h.IsProvisional,h.ActorUserId,h.BorrowId,h.RequestId,h.CreatedAt
            FROM dbo.BookCopyHistory h JOIN dbo.BookCopies c ON c.CopyId=h.CopyId
            LEFT JOIN dbo.BookStatuses s ON s.StatusId=h.ConditionStatusId
            WHERE c.BookId=@bookId AND c.CopyId=@copyId ORDER BY h.EventId DESC;
            """, new { bookId, copyId }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }

    public async Task<int> AddCopyAsync(int bookId, CopyInspectionInput input)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BooksAddCopy);
        await LockBookAsync(db, tx, bookId, true);
        int id = await BookCopyInventory.AddAsync(db, tx, bookId, input, actor.UserId);
        await BookCopyInventory.SyncAsync(db, tx, bookId);
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Books, AuditAction.Updated, bookId));
        await tx.CommitAsync(); return id;
    }

    public async Task InspectCopyAsync(int bookId, int copyId, byte[] expectedRevision, CopyInspectionInput input)
    {
        ArgumentNullException.ThrowIfNull(expectedRevision);
        if (expectedRevision.Length != 8) throw new InvalidOperationException("Reload the copy before editing it.");
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BooksInspectCopy);
        await LockBookAsync(db, tx, bookId, true);
        var copy = await BookCopyInventory.FindAsync(db, tx, bookId, copyId);
        if (copy is null || !copy.Revision.SequenceEqual(expectedRevision)) throw new InvalidOperationException("Copy not found or changed. Reload before editing.");
        await BookCopyInventory.InspectAsync(db, tx, copy, input, actor.UserId);
        await BookCopyInventory.SyncAsync(db, tx, bookId);
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Books, AuditAction.Updated, bookId));
        await tx.CommitAsync();
    }
}
