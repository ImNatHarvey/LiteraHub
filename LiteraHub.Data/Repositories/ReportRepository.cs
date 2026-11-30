using System.Data;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public enum CatalogReportKind { AllBooks, ByCategory, ByAuthor, ByCondition, LoanHistory, ActiveLoans, PhysicalInventory, FinesPayments }
public enum ReportOutput { Preview, Pdf, Print }
public sealed record CatalogReportQuery(CatalogReportKind Kind, string Search = "", bool IncludeArchived = false, string? Group = null, DateTime? From = null, DateTime? To = null, bool ByReturnDate = false);
public sealed record CatalogReportRow(int BookId, string Group, string Isbn, string Title, string Authors, string Categories, string Condition, int Total, int Available, bool Active, OperationalReportRow? Operational = null);
public sealed record OperationalReportRow(int Id, string Group, string Title, string Isbn, string[] Cells,
    DateTime? EventDate, DateTime? ReturnDate, decimal Assessed = 0, decimal Paid = 0, decimal Waived = 0);

public static class ReportLayout
{
    public static bool IsOperational(CatalogReportKind kind) => kind is CatalogReportKind.LoanHistory or CatalogReportKind.ActiveLoans or CatalogReportKind.PhysicalInventory or CatalogReportKind.FinesPayments;
    public static bool HasDates(CatalogReportKind kind) => kind is CatalogReportKind.LoanHistory or CatalogReportKind.ActiveLoans or CatalogReportKind.FinesPayments;
    public static RolePermission? RequiredModule(CatalogReportKind kind) => kind switch
    {
        CatalogReportKind.LoanHistory or CatalogReportKind.ActiveLoans or CatalogReportKind.FinesPayments => RolePermission.BorrowReturnView,
        CatalogReportKind.PhysicalInventory => RolePermission.BooksView,
        _ => null
    };
    public static string DateCaption(CatalogReportQuery q) => q.Kind switch
    {
        CatalogReportKind.LoanHistory => q.ByReturnDate ? "Return date" : "Borrow date",
        CatalogReportKind.ActiveLoans => "Due date",
        CatalogReportKind.FinesPayments => "Assessment date (PHT)",
        _ => ""
    };
    public static string[] Headers(CatalogReportKind kind) => kind switch
    {
        CatalogReportKind.LoanHistory or CatalogReportKind.ActiveLoans => new[] { "Loan ID", "Student ID", "Book Title", "Copy ID", "Borrow Date", "Due Date", "Return Date", "Status" },
        CatalogReportKind.PhysicalInventory => new[] { "Copy ID", "ISBN", "Book Title", "Condition", "Eligibility", "Verified", "Copy State", "Catalog Status" },
        CatalogReportKind.FinesPayments => new[] { "Fine ID", "Student ID", "Book Title", "Assessed Date", "Assessed (PHP)", "Paid (PHP)", "Waived (PHP)", "Balance (PHP)", "Status" },
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    public static bool Matches(CatalogReportRow r, CatalogReportQuery q)
    {
        if (!string.IsNullOrEmpty(q.Group) && !string.Equals(q.Group, r.Group, StringComparison.OrdinalIgnoreCase)) return false;
        if (r.Operational is { } op)
        {
            var date = q.Kind == CatalogReportKind.LoanHistory && q.ByReturnDate ? op.ReturnDate : op.EventDate;
            if ((q.From.HasValue || q.To.HasValue) && (!date.HasValue || (q.From.HasValue && date.Value.Date < q.From.Value.Date) || (q.To.HasValue && date.Value.Date > q.To.Value.Date))) return false;
            return string.IsNullOrWhiteSpace(q.Search) || op.Cells.Append(op.Isbn).Append(op.Group).Any(x => x.Contains(q.Search.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return (q.IncludeArchived || r.Active) && (string.IsNullOrWhiteSpace(q.Search) || new[] { r.Title, r.Isbn, r.Authors, r.Categories, r.Condition, r.Group }.Any(x => x.Contains(q.Search.Trim(), StringComparison.OrdinalIgnoreCase)));
    }
    public static string[] SummaryLabels(CatalogReportKind kind) => kind switch
    {
        CatalogReportKind.LoanHistory => new[] { "Loans", "Returned", "Open Loans", "Overdue" },
        CatalogReportKind.ActiveLoans => new[] { "Active Loans", "Borrowed", "Due Today", "Overdue" },
        CatalogReportKind.PhysicalInventory => new[] { "Physical Records", "Available State", "Borrowed / Reserved", "Retired" },
        CatalogReportKind.FinesPayments => new[] { "Assessed (PHP)", "Paid (PHP)", "Waived (PHP)", "Balance (PHP)" },
        _ => new[] { "Unique Titles", "Physical Copies", "Standard Available", "Report Rows" }
    };
    public static decimal[] Summary(CatalogReportSnapshot report)
    {
        var rows = report.Rows;
        int Count(string group) => rows.Count(r => r.Group == group);
        return report.Query.Kind switch
        {
            CatalogReportKind.LoanHistory => new decimal[] { rows.Count, Count("Returned"), rows.Count - Count("Returned"), Count("Overdue") },
            CatalogReportKind.ActiveLoans => new decimal[] { rows.Count, Count("Borrowed"), Count("Due Today"), Count("Overdue") },
            CatalogReportKind.PhysicalInventory => new decimal[] { rows.Count, Count("Available"), Count("Borrowed") + Count("Reserved"), Count("Retired") },
            CatalogReportKind.FinesPayments => new[] { rows.Sum(r => r.Operational!.Assessed), rows.Sum(r => r.Operational!.Paid), rows.Sum(r => r.Operational!.Waived), rows.Sum(r => r.Operational!.Assessed - r.Operational.Paid - r.Operational.Waived) },
            _ => new decimal[] { report.UniqueTitles, report.TotalCopies, report.AvailableCopies, rows.Count }
        };
    }
    public static string FormatMetric(CatalogReportKind kind, decimal value) => value.ToString(kind == CatalogReportKind.FinesPayments ? "N2" : "N0", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed record CatalogReportSnapshot(CatalogReportQuery Query, string GeneratedBy, DateTime GeneratedUtc, IReadOnlyList<string> Groups, IReadOnlyList<CatalogReportRow> Rows)
{
    public string Title => Query.Kind switch { CatalogReportKind.ByCategory => "Books per Category", CatalogReportKind.ByAuthor => "Books per Author", CatalogReportKind.ByCondition => "Books per Status / Condition", CatalogReportKind.LoanHistory => "Borrowing & Return History", CatalogReportKind.ActiveLoans => "Active & Overdue Loans", CatalogReportKind.PhysicalInventory => "Physical Copy Inventory", CatalogReportKind.FinesPayments => "Fines & Payments", _ => "All Books" };
    public long UniqueTitles => Rows.Select(x => x.BookId).Distinct().LongCount();
    public long TotalCopies => Rows.DistinctBy(x => x.BookId).Sum(x => (long)x.Total);
    public long AvailableCopies => Rows.DistinctBy(x => x.BookId).Sum(x => (long)x.Available);
}

/// <summary>Read-only catalog and operational reports, with current transactional authorization.</summary>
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
        if (query.From.HasValue && query.To.HasValue && query.From.Value.Date > query.To.Value.Date)
            throw new ArgumentException("Start date must not follow end date.", nameof(query));
        if (!ReportLayout.HasDates(query.Kind) && (query.From.HasValue || query.To.HasValue))
            throw new ArgumentException("Date filters are not supported by this report.", nameof(query));
        var actor = session.Current ?? throw new UnauthorizedAccessException("Sign in first.");
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var permission = output == ReportOutput.Preview ? RolePermission.ReportsView : RolePermission.ReportsExport;
        await DelegationGuard.LoadAsync(db, tx, actor, permission, RolePermission.ReportsView);
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE UserId=@UserId AND SessionVersion=@SessionVersion", actor, tx) != 1)
            throw new RolePermissionDeniedException(permission);
        if (ReportLayout.RequiredModule(query.Kind) is { } required)
            await DelegationGuard.LoadAsync(db, tx, actor, required, RolePermission.ReportsView);
        if (ReportLayout.IsOperational(query.Kind))
        {
            var report = await GenerateOperationalAsync(db, tx, query, actor.Username);
            if (output != ReportOutput.Preview)
                await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Reports, output == ReportOutput.Pdf ? AuditAction.ExportPrepared : AuditAction.PrintPrepared, null));
            await tx.CommitAsync();
            return report;
        }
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
        bool Match(CatalogReportRow r) => ReportLayout.Matches(r, query);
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

    private sealed class OperationalDbRow
    {
        public int Id { get; set; }
        public int BookId { get; set; }
        public string Title { get; set; } = "";
        public string Isbn { get; set; } = "";
        public string StudentNo { get; set; } = "";
        public int? CopyId { get; set; }
        public DateTime? BorrowDate { get; set; }
        public DateTime? DueDate { get; set; }
        public DateTime? ReturnDate { get; set; }
        public DateTime? AssessedAt { get; set; }
        public string Status { get; set; } = "";
        public string Condition { get; set; } = "";
        public string Eligibility { get; set; } = "";
        public bool IsProvisional { get; set; }
        public bool IsActive { get; set; }
        public decimal Assessed { get; set; }
        public decimal Paid { get; set; }
        public decimal Waived { get; set; }
    }
    private static string Day(DateTime? date) => date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "—";
    private static string Money(decimal value) => value.ToString("N2", System.Globalization.CultureInfo.InvariantCulture);
    private static string Copy(int? id) => id.HasValue ? $"CPY-{id.Value:D8}" : "—";
    private static async Task<CatalogReportSnapshot> GenerateOperationalAsync(System.Data.Common.DbConnection db, System.Data.Common.DbTransaction tx, CatalogReportQuery query, string username)
    {
        var stamp = await db.QuerySingleAsync<DateTime>("SELECT SYSUTCDATETIME()", transaction: tx);
        var today = stamp.AddHours(8).Date;
        IEnumerable<OperationalDbRow> records;
        if (query.Kind is CatalogReportKind.LoanHistory or CatalogReportKind.ActiveLoans)
        {
            records = await db.QueryAsync<OperationalDbRow>("""
                SELECT l.BorrowId Id,l.BookId,b.Title,l.Isbn,s.StudentNo,l.CopyId,l.BorrowDate,l.DueDate,l.ReturnDate,
                    CASE WHEN l.Status=N'Returned' THEN N'Returned' WHEN l.DueDate<@today THEN N'Overdue'
                         WHEN l.DueDate=@today THEN N'Due Today' ELSE N'Borrowed' END Status
                FROM dbo.BorrowReturns l JOIN dbo.Students s ON s.StudentId=l.StudentId
                JOIN dbo.Books b ON b.BookId=l.BookId
                WHERE @activeOnly=0 OR (l.Status=N'Borrowed' AND l.ReturnDate IS NULL);
                """, new { today, activeOnly = query.Kind == CatalogReportKind.ActiveLoans }, tx);
        }
        else if (query.Kind == CatalogReportKind.PhysicalInventory)
        {
            records = await db.QueryAsync<OperationalDbRow>("""
                SELECT c.CopyId Id,c.CopyId,c.BookId,b.Title,b.Isbn,c.State Status,
                    COALESCE(s.Name,N'Unassessed') Condition,c.Eligibility,c.IsProvisional,b.IsActive
                FROM dbo.BookCopies c JOIN dbo.Books b ON b.BookId=c.BookId
                LEFT JOIN dbo.BookStatuses s ON s.StatusId=c.ConditionStatusId;
                """, transaction: tx);
        }
        else
        {
            records = await db.QueryAsync<OperationalDbRow>("""
                SELECT f.FineId Id,l.BookId,b.Title,l.Isbn,s.StudentNo,f.AssessedAt,f.Amount Assessed,
                    COALESCE(SUM(CASE WHEN e.Kind=N'Payment' THEN e.Amount ELSE 0 END),0) Paid,
                    COALESCE(SUM(CASE WHEN e.Kind=N'Waiver' THEN e.Amount ELSE 0 END),0) Waived
                FROM dbo.FineAssessments f JOIN dbo.BorrowReturns l ON l.BorrowId=f.BorrowId
                JOIN dbo.Students s ON s.StudentId=l.StudentId JOIN dbo.Books b ON b.BookId=l.BookId
                LEFT JOIN dbo.FineLedgerEntries e ON e.FineId=f.FineId
                GROUP BY f.FineId,l.BookId,b.Title,l.Isbn,s.StudentNo,f.AssessedAt,f.Amount;
                """, transaction: tx);
        }
        var all = new List<CatalogReportRow>();
        foreach (var r in records)
        {
            string[] cells; DateTime? date; string group = r.Status;
            if (query.Kind is CatalogReportKind.LoanHistory or CatalogReportKind.ActiveLoans)
            {
                date = query.Kind == CatalogReportKind.ActiveLoans ? r.DueDate : r.BorrowDate;
                cells = new[] { r.Id.ToString(), r.StudentNo, r.Title, Copy(r.CopyId), Day(r.BorrowDate), Day(r.DueDate), Day(r.ReturnDate), group };
            }
            else if (query.Kind == CatalogReportKind.PhysicalInventory)
            {
                date = null;
                cells = new[] { Copy(r.CopyId), r.Isbn, r.Title, r.Condition, r.Eligibility, r.IsProvisional ? "No" : "Yes", group, r.IsActive ? "Active" : "Archived" };
            }
            else
            {
                date = r.AssessedAt?.AddHours(8).Date;
                decimal balance = r.Assessed - r.Paid - r.Waived;
                group = balance > 0 ? "Outstanding" : "Settled";
                cells = new[] { r.Id.ToString(), r.StudentNo, r.Title, Day(date), Money(r.Assessed), Money(r.Paid), Money(r.Waived), Money(balance), group };
            }
            var op = new OperationalReportRow(r.Id, group, r.Title, r.Isbn, cells, date, r.ReturnDate, r.Assessed, r.Paid, r.Waived);
            all.Add(new(r.BookId, group, r.Isbn, r.Title, "", "", r.Condition, 0, 0, true, op));
        }
        var groups = all.Select(r => r.Group).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        var rows = all.Where(r => ReportLayout.Matches(r, query)).OrderBy(r => r.Group).ThenBy(r => r.Title).ThenBy(r => r.Operational!.Id).ToArray();
        return new(query with { Search = (query.Search ?? "").Trim() }, username, stamp, groups, rows);
    }
}
