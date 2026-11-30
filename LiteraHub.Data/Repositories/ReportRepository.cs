using System.Data;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public enum CatalogReportKind { AllBooks, ByCategory, ByAuthor, ByCondition }
public enum ReportOutput { Preview, Pdf, Print }
public sealed record CatalogReportQuery(CatalogReportKind Kind, string Search = "", bool IncludeArchived = false, string? Group = null);
public sealed record CatalogReportRow(int BookId, string Group, string Isbn, string Title, string Authors, string Categories, string Condition, int Total, int Available, bool Active);
public sealed record CatalogReportSnapshot(CatalogReportQuery Query, string GeneratedBy, DateTime GeneratedUtc, IReadOnlyList<string> Groups, IReadOnlyList<CatalogReportRow> Rows)
{
    public string Title => Query.Kind switch { CatalogReportKind.ByCategory => "Books per Category", CatalogReportKind.ByAuthor => "Books per Author", CatalogReportKind.ByCondition => "Books per Status / Condition", _ => "All Books" };
    public long UniqueTitles => Rows.Select(x => x.BookId).Distinct().LongCount();
    public long TotalCopies => Rows.DistinctBy(x => x.BookId).Sum(x => (long)x.Total);
    public long AvailableCopies => Rows.DistinctBy(x => x.BookId).Sum(x => (long)x.Available);
}

/// <summary>Catalog-only reports. Report access is independent of catalog CRUD access.</summary>
public sealed class ReportRepository(IDbConnectionFactory factory, ISessionContext session)
{
    private sealed class CatalogRow
    {
        public int BookId { get; set; }
        public string Isbn { get; set; } = "";
        public string Title { get; set; } = "";
        public string Condition { get; set; } = "";
        public int TotalCopies { get; set; }
        public int AvailableCopies { get; set; }
        public bool IsActive { get; set; }
        public int CategoryId { get; set; }
        public string CategoryName { get; set; } = "";
    }
    private sealed class Membership
    {
        public int BookId { get; set; }
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    public async Task<CatalogReportSnapshot> GenerateAsync(CatalogReportQuery query, ReportOutput output = ReportOutput.Preview)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!Enum.IsDefined(query.Kind) || !Enum.IsDefined(output)) throw new ArgumentOutOfRangeException(nameof(query));
        var actor = session.Current ?? throw new UnauthorizedAccessException("Sign in first.");
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var permission = output == ReportOutput.Preview ? RolePermission.ReportsView : RolePermission.ReportsExport;
        await DelegationGuard.LoadAsync(db, tx, actor, permission, RolePermission.ReportsView);
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE UserId=@UserId AND SessionVersion=@SessionVersion", actor, tx) != 1)
            throw new RolePermissionDeniedException(permission);
        var books = (await db.QueryAsync<CatalogRow>("""
            SELECT b.BookId,b.Isbn,b.Title,b.CategoryId,c.Name CategoryName,b.TotalCopies,b.IsActive,
                CASE WHEN b.InventoryInitialized=0 OR b.TotalCopies=0 THEN s.Name
                     WHEN i.ConditionCount>1 THEN N'Mixed'
                     WHEN i.KnownCondition IS NULL THEN N'Unassessed'
                     ELSE COALESCE(cs.Name,s.Name) END AS Condition,
                CASE WHEN b.IsActive=0 THEN 0 WHEN b.InventoryInitialized=0 AND (s.IsActive=0 OR s.IsBorrowable=0) THEN 0 ELSE b.AvailableCopies END AS AvailableCopies
            FROM dbo.Books b JOIN dbo.Categories c ON c.CategoryId=b.CategoryId
            JOIN dbo.BookStatuses s ON s.StatusId=b.StatusId
            OUTER APPLY (SELECT COUNT(DISTINCT ISNULL(bc.ConditionStatusId,0)) ConditionCount,MIN(bc.ConditionStatusId) KnownCondition
                         FROM dbo.BookCopies bc WHERE bc.BookId=b.BookId AND bc.State<>N'Retired') i
            LEFT JOIN dbo.BookStatuses cs ON cs.StatusId=i.KnownCondition
            WHERE @IncludeArchived=1 OR b.IsActive=1;
            """, new { query.IncludeArchived }, tx)).ToArray();
        var authors = (await db.QueryAsync<Membership>("""
            SELECT ba.BookId,a.AuthorId Id,CONCAT(a.FirstName,N' ',a.LastName) Name
            FROM dbo.BookAuthors ba JOIN dbo.Authors a ON a.AuthorId=ba.AuthorId JOIN dbo.Books b ON b.BookId=ba.BookId
            WHERE @IncludeArchived=1 OR b.IsActive=1;
            """, new { query.IncludeArchived }, tx)).ToLookup(x => x.BookId);
        var categories = (await db.QueryAsync<Membership>("""
            SELECT bc.BookId,c.CategoryId Id,c.Name FROM dbo.BookCategories bc JOIN dbo.Categories c ON c.CategoryId=bc.CategoryId
            JOIN dbo.Books b ON b.BookId=bc.BookId WHERE @IncludeArchived=1 OR b.IsActive=1;
            """, new { query.IncludeArchived }, tx)).ToLookup(x => x.BookId);
        var all = new List<CatalogReportRow>();
        foreach (var book in books)
        {
            var aa = authors[book.BookId].DistinctBy(x => x.Id).OrderBy(x => x.Name).ThenBy(x => x.Id).ToArray();
            var cc = categories[book.BookId].DistinctBy(x => x.Id).OrderBy(x => x.Name).ThenBy(x => x.Id).ToArray();
            string a = aa.Length == 0 ? "Unknown Author" : string.Join(", ", aa.Select(x => x.Name));
            string c = cc.Length == 0 ? book.CategoryName : string.Join(", ", cc.Select(x => x.Name));
            IEnumerable<string> groups = query.Kind switch
            {
                CatalogReportKind.ByCategory => cc.Length == 0 ? new[] { book.CategoryName } : cc.Select(x => x.Name),
                CatalogReportKind.ByAuthor => aa.Length == 0 ? new[] { "Unknown Author" } : aa.Select(x => $"{x.Name} (#{x.Id})"),
                CatalogReportKind.ByCondition => new[] { book.Condition },
                _ => new[] { "All Books" }
            };
            foreach (string group in groups)
                all.Add(new(book.BookId, group, book.Isbn, book.Title, a, c, book.Condition, book.TotalCopies, book.AvailableCopies, book.IsActive));
        }
        var choices = all.Select(x => x.Group).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        string term = (query.Search ?? "").Trim();
        bool Match(CatalogReportRow r) => (string.IsNullOrEmpty(query.Group) || string.Equals(query.Group, r.Group, StringComparison.OrdinalIgnoreCase)) &&
            (term.Length == 0 || new[] { r.Title, r.Isbn, r.Authors, r.Categories, r.Condition, r.Group }.Any(x => x.Contains(term, StringComparison.OrdinalIgnoreCase)));
        var rows = all.Where(Match).OrderBy(x => x.Group, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.BookId).ToArray();
        var stamp = await db.QuerySingleAsync<DateTime>("SELECT SYSUTCDATETIME()", transaction: tx);
        if (output != ReportOutput.Preview)
        {
            // Logs preparation of an authorized output, not a claim that a printer/file succeeded.
            await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Reports,
                output == ReportOutput.Pdf ? AuditAction.ExportPrepared : AuditAction.PrintPrepared, null));
        }
        await tx.CommitAsync();
        return new(query with { Search = term }, actor.Username, stamp, choices, rows);
    }
}
