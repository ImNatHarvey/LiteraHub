
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed class BookRepository : IBookRepository
{
    private readonly IDbConnectionFactory _factory;
    private readonly ISessionContext _session;

    private const string SelectBooks = """
        SELECT
            b.BookId, b.Isbn, b.Title, b.Description,
            b.CategoryId, c.Name AS CategoryName,
            b.StatusId,
            CASE WHEN b.InventoryInitialized=0 OR b.TotalCopies=0 THEN s.Name
                 WHEN inventory.ConditionCount>1 THEN N'Mixed'
                 WHEN inventory.KnownCondition IS NULL THEN N'Unassessed'
                 ELSE COALESCE(cs.Name,s.Name) END AS StatusName,
            CAST(CASE WHEN b.InventoryInitialized=0 THEN CASE WHEN s.IsActive=1 AND s.IsBorrowable=1 THEN 1 ELSE 0 END
                 WHEN b.AvailableCopies>0 THEN 1 ELSE 0 END AS bit) AS ConditionAllowsBorrowing,
            b.TotalCopies, b.AvailableCopies,
            inventory.ConditionalCopies, inventory.UnassessedCopies, inventory.ProvisionalCopies,
            CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.Settings WHERE SettingKey=N'ConditionalLendingEnabled' AND SettingValue=N'1') THEN 1 ELSE 0 END AS bit) AS ConditionalLendingEnabled,
            b.CoverPath, b.IsActive, b.CreatedAt,
            COALESCE((
                SELECT STRING_AGG(
                    CONCAT(a.FirstName, ' ', a.LastName), ', ')
                FROM dbo.BookAuthors ba
                INNER JOIN dbo.Authors a
                    ON a.AuthorId = ba.AuthorId
                WHERE ba.BookId = b.BookId
            ), '') AS Authors
        FROM dbo.Books b
        INNER JOIN dbo.Categories c
            ON c.CategoryId = b.CategoryId
        INNER JOIN dbo.BookStatuses s
            ON s.StatusId = b.StatusId
        OUTER APPLY (
            SELECT COUNT(DISTINCT ISNULL(c.ConditionStatusId,0)) AS ConditionCount, MIN(c.ConditionStatusId) AS KnownCondition,
                COUNT(CASE WHEN c.State=N'Available' AND c.Eligibility=N'Conditional' AND c.IsProvisional=0 AND st.IsActive=1 AND st.Name=N'Poor' THEN 1 END) AS ConditionalCopies,
                COUNT(CASE WHEN c.ConditionStatusId IS NULL THEN 1 END) AS UnassessedCopies,
                COUNT(CASE WHEN c.IsProvisional=1 THEN 1 END) AS ProvisionalCopies
            FROM dbo.BookCopies c LEFT JOIN dbo.BookStatuses st ON st.StatusId=c.ConditionStatusId WHERE c.BookId=b.BookId AND c.State<>N'Retired'
        ) inventory
        LEFT JOIN dbo.BookStatuses cs ON cs.StatusId=inventory.KnownCondition
        """;

    public BookRepository(IDbConnectionFactory factory, ISessionContext session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _factory = factory ??
            throw new ArgumentNullException(nameof(factory));
    }

    public async Task<IReadOnlyList<Book>> GetAllAsync(
        bool includeInactive = false)
    {
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();

        string sql = SelectBooks +
            (includeInactive
                ? " ORDER BY b.Title, b.BookId;"
                : " WHERE b.IsActive = 1 " +
                  "ORDER BY b.Title, b.BookId;");

        var books = (await conn.QueryAsync<Book>(sql)).ToList();

        if (books.Count > 0)
        {
            var ids = books.Select(b => b.BookId).ToArray();

            var links = await conn.QueryAsync<AuthorLink>(
                """
                SELECT BookId, AuthorId
                FROM dbo.BookAuthors
                WHERE BookId IN @Ids;
                """,
                new { Ids = ids });

            var groups = links
                .GroupBy(x => x.BookId)
                .ToDictionary(
                    x => x.Key,
                    x => x.Select(y => y.AuthorId).ToList());

            foreach (var book in books)
            {
                if (groups.TryGetValue(book.BookId, out var authors))
                    book.AuthorIds = authors;
            }
        }

        await PopulateCategoriesAsync(conn, books);
        return books;
    }

    public async Task<Book?> GetByIdAsync(int bookId)
    {
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();

        var book = await conn.QuerySingleOrDefaultAsync<Book>(
            SelectBooks + " WHERE b.BookId = @BookId;",
            new { BookId = bookId });

        if (book is null)
            return null;

        var ids = await conn.QueryAsync<int>(
            """
            SELECT AuthorId
            FROM dbo.BookAuthors
            WHERE BookId = @BookId
            ORDER BY AuthorId;
            """,
            new { BookId = bookId });

        book.AuthorIds = ids.ToList();
        await PopulateCategoriesAsync(conn, new[] { book });
        return book;
    }

    public async Task<Book?> GetByIsbnAsync(string isbn)
    {
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();

        var book = await conn.QuerySingleOrDefaultAsync<Book>(
            SelectBooks + " WHERE b.Isbn = @Isbn;",
            new { Isbn = isbn });
        if (book is not null)
            await PopulateCategoriesAsync(conn, new[] { book });
        return book;
    }

    public async Task<IReadOnlyList<BookLookupOption>> GetAuthorsAsync()
    {
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();

        var rows = await conn.QueryAsync<BookLookupOption>(
            """
            SELECT AuthorId AS Id,
                   CONCAT(FirstName, ' ', LastName) AS Name,
                   IsActive
            FROM dbo.Authors
            ORDER BY LastName, FirstName, AuthorId;
            """);

        return rows.AsList();
    }

    public async Task<IReadOnlyList<BookLookupOption>> GetStatusesAsync()
    {
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();

        var rows = await conn.QueryAsync<BookLookupOption>(
            """
            SELECT StatusId AS Id, Name, IsActive, IsBorrowable
            FROM dbo.BookStatuses
            ORDER BY Name;
            """);

        return rows.AsList();
    }

    public async Task<int> CreateAsync(BookInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var actor = _session.Current ?? throw new RolePermissionDeniedException(RolePermission.BooksAdd);
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await DelegationGuard.LoadAsync(conn, tx, actor, RolePermission.BooksAdd, RolePermission.BooksView);
        if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksAdd);

        try
        {
            if ((input.PendingAuthorNames?.Count ?? 0) > 0)
                await DelegationGuard.LoadAsync(conn, tx, actor, RolePermission.AuthorsAdd, RolePermission.AuthorsView);
            if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksAdd);
            var resolvedAuthors = await ResolveAuthorsAsync(conn, tx, input, actor);

            const string sql = """
                INSERT INTO dbo.Books
                    (Isbn, Title, Description, CategoryId,
                     StatusId, TotalCopies, AvailableCopies,
                     CoverPath, IsActive)
                OUTPUT INSERTED.BookId
                VALUES
                    (@Isbn, @Title, @Description, @CategoryId,
                     @StatusId, @TotalCopies, @AvailableCopies,
                     @CoverPath, 1);
                """;

            int id = await conn.QuerySingleAsync<int>(
                sql, input, tx);

            await BookCopyInventory.InitializeAsync(conn, tx, id, legacy: false, actorUserId: actor.UserId);
            await InsertAuthorsAsync(
                conn, tx, id, resolvedAuthors);
            await ReplaceCategoriesAsync(conn, tx, id, input);

            await AuditWriter.WriteAsync(conn, tx, actor, new AuditEvent(AuditModule.Books, AuditAction.Created, id));
            if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksAdd);
            await tx.CommitAsync();
            return id;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<bool> UpdateAsync(
        int bookId, BookInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var actor = _session.Current ?? throw new RolePermissionDeniedException(RolePermission.BooksEdit);
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await DelegationGuard.LoadAsync(conn, tx, actor, RolePermission.BooksEdit, RolePermission.BooksView);
        if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksEdit);

        try
        {
            if ((input.PendingAuthorNames?.Count ?? 0) > 0)
                await DelegationGuard.LoadAsync(conn, tx, actor, RolePermission.AuthorsAdd, RolePermission.AuthorsView);
            if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksEdit);
            var resolvedAuthors = await ResolveAuthorsAsync(conn, tx, input, actor);

            // Lock the book row until the transaction completes.
            // Existing borrowed copies cannot be silently erased.
            var current = await conn.QuerySingleOrDefaultAsync<CopyState>(
                """
                SELECT TotalCopies, AvailableCopies, StatusId
                FROM dbo.Books WITH (UPDLOCK, HOLDLOCK)
                WHERE BookId = @BookId;
                """,
                new { BookId = bookId }, tx);

            if (current is null)
            {
                await tx.RollbackAsync();
                return false;
            }

            await BookCopyInventory.InitializeAsync(conn, tx, bookId);
            current = await conn.QuerySingleAsync<CopyState>("SELECT TotalCopies,AvailableCopies,StatusId FROM dbo.Books WHERE BookId=@BookId;", new { BookId = bookId }, tx);
            // Only actual unreturned loans and ready reservations are commitments.
            int activeLoans = await conn.ExecuteScalarAsync<int>(
                """
                SELECT COUNT(*)
                FROM dbo.BorrowReturns WITH (UPDLOCK, HOLDLOCK)
                WHERE BookId = @BookId
                  AND Status = N'Borrowed'
                  AND ReturnDate IS NULL;
                """,
                new { BookId = bookId }, tx);

            int reserved = await conn.ExecuteScalarAsync<int>("""
                SELECT COUNT(*) FROM dbo.BookRequests WITH (UPDLOCK,HOLDLOCK)
                WHERE BookId=@BookId AND Status=N'Ready';
                """, new { BookId = bookId }, tx);
            long committed = (long)activeLoans + reserved;
            if (input.TotalCopies < committed ||
                input.AvailableCopies > input.TotalCopies - committed)
                throw new InvalidOperationException("Copy counts conflict with active loans or reservations.");
            await BookCopyInventory.ApplyCatalogEditAsync(conn, tx, bookId, input, current.TotalCopies, current.AvailableCopies, current.StatusId,
                actor.UserId);

            int affected = await conn.ExecuteAsync(
                """
                UPDATE dbo.Books
                SET Isbn = @Isbn,
                    Title = @Title,
                    Description = @Description,
                    CategoryId = @CategoryId,
                    StatusId = CASE WHEN TotalCopies=0 THEN @StatusId ELSE StatusId END,
                    CoverPath = @CoverPath
                WHERE BookId = @BookId;
                """,
                new
                {
                    BookId = bookId,
                    input.Isbn,
                    input.Title,
                    input.Description,
                    input.CategoryId,
                    input.StatusId,
                    input.CoverPath
                },
                tx);

            if (affected == 0)
            {
                await tx.RollbackAsync();
                return false;
            }

            await conn.ExecuteAsync(
                """
                DELETE FROM dbo.BookAuthors
                WHERE BookId = @BookId;
                """,
                new { BookId = bookId },
                tx);

            await InsertAuthorsAsync(
                conn, tx, bookId, resolvedAuthors);
            await ReplaceCategoriesAsync(conn, tx, bookId, input);

            await AuditWriter.WriteAsync(conn, tx, actor, new AuditEvent(AuditModule.Books, AuditAction.Updated, bookId));
            if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksEdit);
            await tx.CommitAsync();
            return true;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<bool> SetActiveAsync(
        int bookId, bool isActive)
    {
        var actor = _session.Current ?? throw new RolePermissionDeniedException(RolePermission.BooksArchiveRestore);
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await DelegationGuard.LoadAsync(conn, tx, actor, RolePermission.BooksArchiveRestore, RolePermission.BooksView);
        if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksArchiveRestore);

        if (!isActive)
        {
            // Serialize against reservation approval before checking current reservations.
            await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Books WITH (UPDLOCK,HOLDLOCK) WHERE BookId=@BookId", new { BookId = bookId }, tx);
            if (await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookRequests WITH (UPDLOCK,HOLDLOCK) WHERE BookId=@BookId AND Status=N'Ready'", new { BookId = bookId }, tx) > 0)
                throw new InvalidOperationException("Release active reservations before archiving this book.");
        }
        int affected = await conn.ExecuteAsync(
            """
            UPDATE dbo.Books
            SET IsActive = @IsActive
            WHERE BookId = @BookId;
            """,
            new { BookId = bookId, IsActive = isActive }, tx);

        if (affected > 0)
            await AuditWriter.WriteAsync(conn, tx, actor, new AuditEvent(AuditModule.Books, (isActive ? AuditAction.Restored : AuditAction.Archived), bookId));
        if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksArchiveRestore);
        await tx.CommitAsync();
        return affected > 0;
    }

    public async Task<bool> DeleteIfUnusedAsync(int bookId)
    {
        var actor = _session.Current ?? throw new RolePermissionDeniedException(RolePermission.BooksDelete);
        await using var conn = _factory.CreateConnection();
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await DelegationGuard.LoadAsync(conn, tx, actor, RolePermission.BooksDelete, RolePermission.BooksView);
        if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksDelete);

        try
        {
            // Serialize deletion against other operations
            // that acquire locks on the same book.
            int exists = await conn.ExecuteScalarAsync<int>(
                """
                SELECT COUNT(*)
                FROM dbo.Books WITH (UPDLOCK, HOLDLOCK)
                WHERE BookId = @BookId;
                """,
                new { BookId = bookId }, tx);

            if (exists == 0)
            {
                await tx.RollbackAsync();
                return false;
            }

            int references = await conn.ExecuteScalarAsync<int>(
                """
                SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.BorrowReturns WHERE BookId=@BookId)
                    OR EXISTS (SELECT 1 FROM dbo.BookRequests WHERE BookId=@BookId) THEN 1 ELSE 0 END;
                """,
                new { BookId = bookId }, tx);

            if (references > 0)
            {
                await tx.RollbackAsync();
                return false;
            }

            // A title with physical circulation history was rejected above.
            // For an unused title, remove its inspection history and copy records together.
            await conn.ExecuteAsync("DELETE h FROM dbo.BookCopyHistory h JOIN dbo.BookCopies c ON c.CopyId=h.CopyId WHERE c.BookId=@BookId; DELETE FROM dbo.BookCopies WHERE BookId=@BookId;", new { BookId = bookId }, tx);
            await conn.ExecuteAsync(
                """
                DELETE FROM dbo.BookAuthors
                WHERE BookId = @BookId;
                """,
                new { BookId = bookId }, tx);
            await conn.ExecuteAsync(
                "DELETE FROM dbo.BookCategories WHERE BookId = @BookId;",
                new { BookId = bookId }, tx);

            int affected = await conn.ExecuteAsync(
                """
                DELETE FROM dbo.Books
                WHERE BookId = @BookId
                  AND NOT EXISTS (
                      SELECT 1
                      FROM dbo.BorrowReturns
                      WHERE BookId = @BookId
                  ) AND NOT EXISTS (SELECT 1 FROM dbo.BookRequests WHERE BookId=@BookId);
                """,
                new { BookId = bookId }, tx);

            if (affected == 0)
            {
                await tx.RollbackAsync();
                return false;
            }
            if (affected > 0)
                await AuditWriter.WriteAsync(conn, tx, actor, new AuditEvent(AuditModule.Books, AuditAction.Deleted, bookId));
            if (!ReferenceEquals(_session.Current, actor)) throw new RolePermissionDeniedException(RolePermission.BooksDelete);
            await tx.CommitAsync();
            return affected > 0;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private async Task<int[]> ResolveAuthorsAsync(
        System.Data.Common.DbConnection conn,
        System.Data.Common.DbTransaction tx,
        BookInput input, UserSession actor)
    {
        var ids = input.AuthorIds.Distinct().ToList();
        var pending = input.PendingAuthorNames ?? Array.Empty<string>();

        foreach (string raw in pending.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string name = raw.Trim();
            string[] parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                throw new InvalidOperationException(
                    $"Author '{name}' requires a first and last name.");

            string first = string.Join(" ", parts, 0, parts.Length - 1);
            string last = parts[^1];
            if (first.Length > 100 || last.Length > 100)
                throw new InvalidOperationException("Author name exceeds 100 characters.");

            // Serialize author resolution for concurrent book saves.
            // Transaction-owned application lock avoids duplicates even without
            // a unique constraint on the Authors table.
            int lockResult = await conn.ExecuteScalarAsync<int>(
                """
                DECLARE @result int;
                EXEC @result = sp_getapplock
                    @Resource = N'LiteraHub:AuthorName',
                    @LockMode = N'Exclusive',
                    @LockOwner = N'Transaction',
                    @LockTimeout = 10000;
                SELECT @result;
                """, transaction: tx);
            if (lockResult < 0)
                throw new InvalidOperationException("Could not lock author records. Try again.");

            // Compare complete display names, not only split first/last fields:
            // the existing author may have different whitespace or capitalization.
            var matches = (await conn.QueryAsync<int>(
                """
                SELECT AuthorId
                FROM dbo.Authors WITH (UPDLOCK, HOLDLOCK)
                WHERE UPPER(LTRIM(RTRIM(CONCAT(FirstName, N' ', LastName))))
                      = UPPER(@Name) AND IsActive = 1;
                """,
                new { Name = name }, tx)).ToArray();

            if (matches.Length > 1)
                throw new InvalidOperationException(
                    $"Multiple authors match '{name}'. Select the correct author manually.");

            int id;
            if (matches.Length == 1)
            {
                id = matches[0];
            }
            else
            {
                id = await conn.QuerySingleAsync<int>(
                    """
                    INSERT INTO dbo.Authors
                        (FirstName, MiddleName, LastName, Gender, BirthDate, IsActive)
                    OUTPUT INSERTED.AuthorId
                    VALUES (@First, NULL, @Last, N'Unknown', NULL, 1);
                    """,
                    new { First = first, Last = last }, tx);
                await AuditWriter.WriteAsync(conn, tx, actor, new AuditEvent(AuditModule.Authors, AuditAction.Created, id));
            }
            ids.Add(id);
        }

        var validated = input with { AuthorIds = ids.Distinct().ToArray() };
        await ValidateReferencesAsync(conn, tx, validated);
        return validated.AuthorIds.ToArray();
    }

    private static async Task ValidateReferencesAsync(
        System.Data.Common.DbConnection conn,
        System.Data.Common.DbTransaction tx,
        BookInput input)
    {
        int valid = await conn.ExecuteScalarAsync<int>(
            """
            SELECT CASE WHEN
                EXISTS (
                    SELECT 1 FROM dbo.Categories
                    WHERE CategoryId = @CategoryId
                      AND IsActive = 1
                )
                AND EXISTS (
                    SELECT 1 FROM dbo.BookStatuses
                    WHERE StatusId = @StatusId
                      AND IsActive = 1
                )
            THEN 1 ELSE 0 END;
            """,
            new
            {
                input.CategoryId,
                input.StatusId
            },
            tx);

        if (valid != 1)
            throw new InvalidOperationException(
                "Select an active category and book status.");

        int[] selectedCategories =
            (input.CategoryIds ?? new[] { input.CategoryId }).Distinct().ToArray();
        if (selectedCategories.Length == 0 ||
            !selectedCategories.Contains(input.CategoryId))
            throw new InvalidOperationException("Select a primary category from the selected categories.");

        int validCategories = await conn.ExecuteScalarAsync<int>(
            """
            SELECT COUNT(*) FROM dbo.Categories WITH (HOLDLOCK)
            WHERE CategoryId IN @Ids AND IsActive = 1;
            """,
            new { Ids = selectedCategories }, tx);

        if (validCategories != selectedCategories.Length)
            throw new InvalidOperationException("One or more selected categories are inactive or missing.");

        int[] ids = input.AuthorIds.Distinct().ToArray();

        int count = await conn.ExecuteScalarAsync<int>(
            """
            SELECT COUNT(*)
            FROM dbo.Authors WITH (HOLDLOCK)
            WHERE AuthorId IN @Ids
              AND IsActive = 1;
            """,
            new { Ids = ids },
            tx);

        if (count != ids.Length)
            throw new InvalidOperationException(
                "One or more selected authors are unavailable.");
    }

    private static async Task InsertAuthorsAsync(
        System.Data.Common.DbConnection conn,
        System.Data.Common.DbTransaction tx,
        int bookId,
        IReadOnlyList<int> authorIds)
    {
        foreach (int authorId in authorIds.Distinct())
        {
            await conn.ExecuteAsync(
                """
                INSERT INTO dbo.BookAuthors (BookId, AuthorId)
                VALUES (@BookId, @AuthorId);
                """,
                new
                {
                    BookId = bookId,
                    AuthorId = authorId
                },
                tx);
        }
    }


    private static async Task PopulateCategoriesAsync(
        System.Data.Common.DbConnection conn,
        IReadOnlyCollection<Book> books)
    {
        if (books.Count == 0) return;

        var ids = books.Select(b => b.BookId).ToArray();
        var links = (await conn.QueryAsync<BookCategoryLink>(
            """
            SELECT bc.BookId, bc.CategoryId, c.Name
            FROM dbo.BookCategories bc
            INNER JOIN dbo.Categories c ON c.CategoryId = bc.CategoryId
            WHERE bc.BookId IN @Ids
            ORDER BY c.Name, bc.CategoryId;
            """, new { Ids = ids })).ToArray();

        var groups = links.GroupBy(x => x.BookId)
            .ToDictionary(x => x.Key, x => x.ToArray());

        foreach (var book in books)
        {
            if (!groups.TryGetValue(book.BookId, out var rows) || rows.Length == 0)
            {
                // Defensive fallback for older/mid-migration data.
                book.CategoryIds = new List<int> { book.CategoryId };
                book.CategoryNames = new List<string> { book.CategoryName };
                continue;
            }

            // Preserve the primary category at the beginning of the list.
            var ordered = rows.OrderBy(x => x.CategoryId == book.CategoryId ? 0 : 1)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            book.CategoryIds = ordered.Select(x => x.CategoryId).ToList();
            book.CategoryNames = ordered.Select(x => x.Name).ToList();
            book.CategoryName = string.Join(", ", book.CategoryNames);
        }
    }

    private static async Task ReplaceCategoriesAsync(
        System.Data.Common.DbConnection conn,
        System.Data.Common.DbTransaction tx,
        int bookId,
        BookInput input)
    {
        var ids = (input.CategoryIds ?? new[] { input.CategoryId })
            .Distinct().ToArray();
        if (ids.Length == 0 || !ids.Contains(input.CategoryId))
            throw new InvalidOperationException("Choose at least one category.");

        await conn.ExecuteAsync(
            "DELETE FROM dbo.BookCategories WHERE BookId = @BookId;",
            new { BookId = bookId }, tx);

        foreach (int categoryId in ids)
            await conn.ExecuteAsync(
                "INSERT INTO dbo.BookCategories (BookId, CategoryId) VALUES (@BookId, @CategoryId);",
                new { BookId = bookId, CategoryId = categoryId }, tx);
    }

    private sealed class BookCategoryLink
    {
        public int BookId { get; set; }
        public int CategoryId { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class AuthorLink
    {
        public int BookId { get; set; }
        public int AuthorId { get; set; }
    }

    private sealed class CopyState
    {
        public int StatusId { get; set; }
        public int TotalCopies { get; set; }
        public int AvailableCopies { get; set; }
    }
}
