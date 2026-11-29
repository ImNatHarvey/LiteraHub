using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed class CirculationRepository(IDbConnectionFactory factory, ISessionContext session) : ICirculationRepository, IBookRequestRepository
{
    private UserSession Actor => session.Current ?? throw new UnauthorizedAccessException("Sign in first.");
    private static async Task AuthorizeAsync(DbConnection db, DbTransaction tx, UserSession actor, RolePermission permission)
    {
        await DelegationGuard.LoadAsync(db, tx, actor, permission, RolePermission.BorrowReturnView);
        int valid = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE UserId=@UserId AND SessionVersion=@SessionVersion", new { actor.UserId, actor.SessionVersion }, tx);
        if (valid != 1) throw new RolePermissionDeniedException(permission);
    }
    private static Task<DateTime> TodayAsync(DbConnection db, DbTransaction tx) =>
        db.QuerySingleAsync<DateTime>("SELECT CONVERT(date, DATEADD(hour,8,SYSUTCDATETIME()));", transaction: tx);
    private static async Task LockStudentAsync(DbConnection db, DbTransaction tx, int studentId, bool requireActive)
    {
        bool? active = await db.QuerySingleOrDefaultAsync<bool?>("SELECT IsActive FROM dbo.Students WITH (UPDLOCK,HOLDLOCK) WHERE StudentId=@studentId", new { studentId }, tx);
        if (!active.HasValue || (requireActive && !active.Value)) throw new InvalidOperationException("Student is unavailable or archived.");
    }
    private sealed class BookState
    {
        public string Isbn { get; set; } = "";
        public int AvailableCopies { get; set; }
        public int TotalCopies { get; set; }
        public bool IsActive { get; set; }
        public bool Borrowable { get; set; }
    }
    private static async Task<BookState> LockBookAsync(DbConnection db, DbTransaction tx, int bookId) =>
        await db.QuerySingleOrDefaultAsync<BookState>("""
            SELECT b.Isbn,b.AvailableCopies,b.TotalCopies,b.IsActive,
                CAST(CASE WHEN s.IsBorrowable=1 AND s.IsActive=1 THEN 1 ELSE 0 END AS bit) Borrowable
            FROM dbo.Books b WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.BookStatuses s ON s.StatusId=b.StatusId WHERE b.BookId=@bookId;
            """, new { bookId }, tx) ?? throw new InvalidOperationException("Book was not found.");
    public async Task<int> IssueAsync(IssueLoanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        string? remarks = CirculationPolicy.ValidateRemarks(input.Remarks);
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnBorrow);
        await LockStudentAsync(db, tx, input.StudentId, true);
        var book = await LockBookAsync(db, tx, input.BookId);
        if (!book.IsActive || !book.Borrowable || book.AvailableCopies < 1) throw new InvalidOperationException("No borrowable copy is available.");
        var (today, loanDays) = await CheckLoanEligibilityAsync(db, tx, input);
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookRequests WHERE StudentId=@StudentId AND BookId=@BookId AND Status IN(N'Pending',N'Ready')", input, tx) > 0)
            throw new InvalidOperationException("Resolve the existing book request before walk-in issue.");
        int activeCopies = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE BookId=@BookId AND Status=N'Borrowed'", input, tx);
        if ((long)book.AvailableCopies + activeCopies + await ReservedCountAsync(db, tx, input.BookId) > book.TotalCopies) throw new InvalidOperationException("Inventory conflicts with active loans.");
        int changed = await db.ExecuteAsync("UPDATE dbo.Books SET AvailableCopies=AvailableCopies-1 WHERE BookId=@BookId AND AvailableCopies>0", input, tx);
        if (changed != 1) throw new InvalidOperationException("No copy is available.");
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.BorrowReturns(StudentId,BookId,Isbn,BorrowDate,DueDate,Remarks,Status,CreatedByUserId)
            OUTPUT INSERTED.BorrowId VALUES(@StudentId,@BookId,@Isbn,@today,@due,@remarks,N'Borrowed',@UserId);
            """, new { input.StudentId, input.BookId, book.Isbn, today, due = today.AddDays(loanDays), remarks, actor.UserId }, tx);
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.Borrowed, id));
        await tx.CommitAsync(); return id;
    }
    private sealed class LoanIdentity { public int StudentId { get; set; } public int BookId { get; set; } }
    public async Task ReturnAsync(ReturnLoanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        string? remarks = CirculationPolicy.ValidateRemarks(input.Remarks);
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnReturn);
        // Read identity after authorization without holding a loan lock while acquiring student/book locks.
        // The guarded UPDATE rechecks both identifiers and loan state before changing inventory.
        var identity = await db.QuerySingleOrDefaultAsync<LoanIdentity>("SELECT StudentId,BookId FROM dbo.BorrowReturns WITH (READCOMMITTEDLOCK) WHERE BorrowId=@BorrowId", input, tx);
        if (identity is null) throw new InvalidOperationException("Loan not found.");
        await LockStudentAsync(db, tx, identity.StudentId, false);
        var book = await LockBookAsync(db, tx, identity.BookId);
        bool? borrowable = await db.QuerySingleOrDefaultAsync<bool?>("SELECT IsBorrowable FROM dbo.BookStatuses WHERE StatusId=@ConditionStatusId AND IsActive=1", input, tx);
        if (!borrowable.HasValue) throw new InvalidOperationException("Return condition is unavailable.");
        DateTime today = await TodayAsync(db, tx);
        int active = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE BookId=@BookId AND Status=N'Borrowed'", identity, tx);
        if ((long)book.AvailableCopies + active + await ReservedCountAsync(db, tx, identity.BookId) > book.TotalCopies) throw new InvalidOperationException("Inventory conflicts with active loans.");
        int changed = await db.ExecuteAsync("""
            UPDATE dbo.BorrowReturns SET Status=N'Returned',ReturnDate=@today,ReturnConditionStatusId=@ConditionStatusId,
                ReturnRemarks=@remarks,ReturnedByUserId=@UserId,ReturnedAt=SYSUTCDATETIME()
            WHERE BorrowId=@BorrowId AND StudentId=@StudentId AND BookId=@BookId AND Status=N'Borrowed'
                AND ReturnDate IS NULL AND BorrowDate<=@today;
            """, new { input.BorrowId, input.ConditionStatusId, identity.StudentId, identity.BookId, today, remarks, actor.UserId }, tx);
        if (changed != 1) throw new InvalidOperationException("Loan is already returned or cannot be returned today.");
        if (borrowable.Value && await db.ExecuteAsync("UPDATE dbo.Books SET AvailableCopies=AvailableCopies+1 WHERE BookId=@BookId AND AvailableCopies<TotalCopies", identity, tx) != 1)
            throw new InvalidOperationException("Return conflicts with inventory.");
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.Returned, input.BorrowId));
        await tx.CommitAsync();
    }
    public async Task<LoanPage> SearchAsync(LoanQuery query)
    {
        CirculationPolicy.ValidateQuery(query);
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnView);
        DateTime today = await TodayAsync(db, tx);
        const string from = """
            FROM dbo.BorrowReturns l JOIN dbo.Students s ON s.StudentId=l.StudentId
            JOIN dbo.Books b ON b.BookId=l.BookId LEFT JOIN dbo.BookStatuses c ON c.StatusId=l.ReturnConditionStatusId
            CROSS APPLY (VALUES(CASE WHEN l.Status=N'Returned' THEN N'Returned' WHEN l.DueDate<@today THEN N'Overdue'
                WHEN l.DueDate=@today THEN N'DueToday' ELSE N'Borrowed' END)) d(DisplayStatus)
            """;
        const string where = """
            WHERE (@status IS NULL OR d.DisplayStatus=@status)
              AND (@borrowDate IS NULL OR l.BorrowDate=@borrowDate) AND (@returnDate IS NULL OR l.ReturnDate=@returnDate)
              AND (@search=N'' OR CHARINDEX(@search,s.StudentNo)>0 OR CHARINDEX(@search,s.FirstName)>0
                OR CHARINDEX(@search,s.LastName)>0 OR CHARINDEX(@search,CONCAT(s.FirstName,N' ',s.LastName))>0
                OR CHARINDEX(@search,b.Title)>0 OR CHARINDEX(@search,l.Isbn)>0 OR CHARINDEX(@search,CONVERT(nvarchar(20),l.BorrowId))>0
                OR CHARINDEX(@search,CONVERT(nvarchar(10),l.BorrowDate,23))>0 OR CHARINDEX(@search,CONVERT(nvarchar(10),l.ReturnDate,23))>0)
            """;
        var args = new DynamicParameters(new { today, status = query.Status?.ToString(), borrowDate = query.BorrowDate?.Date, returnDate = query.ReturnDate?.Date, search = query.Search?.Trim() ?? "" });
        int total = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) " + from + " " + where, args, tx);
        int page = Math.Min(query.Page, Math.Max(1, (int)(((long)total + query.PageSize - 1) / query.PageSize)));
        args.Add("offset", (page - 1) * query.PageSize); args.Add("size", query.PageSize);
        string order = query.Sort switch { LoanSort.Oldest => "l.BorrowDate ASC,l.BorrowId ASC", LoanSort.DueDate => "l.DueDate ASC,l.BorrowId ASC", LoanSort.StudentName => "s.LastName,s.FirstName,l.BorrowId", LoanSort.Title => "b.Title,l.BorrowId", _ => "l.BorrowDate DESC,l.BorrowId DESC" };
        var rows = (await db.QueryAsync<LoanRow>("""
            SELECT l.BorrowId,l.StudentId,l.BookId,s.StudentNo,CONCAT(s.FirstName,N' ',s.LastName) StudentName,
            l.Isbn,b.Title,l.BorrowDate,l.DueDate,l.ReturnDate,d.DisplayStatus Status,l.Remarks,l.ReturnRemarks,
            c.Name ReturnCondition,l.CreatedByUserId,l.ReturnedByUserId,l.ReturnedAt
            """ + " " + from + " " + where + " ORDER BY " + order + " OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;", args, tx)).ToList();
        var summary = await db.QuerySingleAsync<LoanSummary>("""
            SELECT COUNT(CASE WHEN Status=N'Borrowed' THEN 1 END) Active,
              COUNT(CASE WHEN Status=N'Borrowed' AND DueDate=@today THEN 1 END) DueToday,
              COUNT(CASE WHEN Status=N'Borrowed' AND DueDate<@today THEN 1 END) Overdue,
              COUNT(CASE WHEN Status=N'Returned' AND ReturnDate=@today THEN 1 END) ReturnedToday
            FROM dbo.BorrowReturns;
            """, new { today }, tx);
        await tx.CommitAsync(); return new(rows, total, page, query.PageSize, summary);
    }
    private static async Task<(DateTime Today, int LoanDays)> CheckLoanEligibilityAsync(DbConnection db, DbTransaction tx, IssueLoanInput input)
    {
        DateTime today = await TodayAsync(db, tx);
        var settings = (await db.QueryAsync<(string Key, string Value)>("SELECT SettingKey,SettingValue FROM dbo.Settings WHERE SettingKey IN(N'LoanDays',N'MaxActiveLoans')", transaction: tx)).ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        int loanDays = CirculationPolicy.ReadPositiveSetting(settings.GetValueOrDefault("LoanDays"), "LoanDays", 3650);
        int maxLoans = CirculationPolicy.ReadPositiveSetting(settings.GetValueOrDefault("MaxActiveLoans"), "MaxActiveLoans", 1000);
        int count = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE StudentId=@StudentId AND Status=N'Borrowed'", new { input.StudentId }, tx);
        if (count >= maxLoans) throw new InvalidOperationException("Active loan limit reached.");
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE StudentId=@StudentId AND Status=N'Borrowed' AND DueDate<@today", new { input.StudentId, today }, tx) > 0)
            throw new InvalidOperationException("Resolve overdue loans before borrowing again.");
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE StudentId=@StudentId AND BookId=@BookId AND Status=N'Borrowed'", input, tx) > 0)
            throw new InvalidOperationException("Student already has this title on loan.");
        return (today, loanDays);
    }
    private static Task<int> ReservedCountAsync(DbConnection db, DbTransaction tx, int bookId) =>
        db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookRequests WHERE BookId=@bookId AND Status=N'Ready'", new { bookId }, tx);

    private static async Task<int> OwnStudentAsync(DbConnection db, DbTransaction tx, UserSession actor)
    {
        if (!StudentAccountPolicy.IsStudentRole(actor.RoleName) || actor.StudentId is not > 0)
            throw new UnauthorizedAccessException("Student account required.");
        int? id = await db.QuerySingleOrDefaultAsync<int?>("""
            SELECT u.StudentId FROM dbo.Users u WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.Roles r WITH (UPDLOCK,HOLDLOCK) ON r.RoleId=u.RoleId
            WHERE u.UserId=@UserId AND u.StudentId=@StudentId AND u.SessionVersion=@SessionVersion
            AND u.IsActive=1 AND u.MustChangePassword=0 AND u.IsSystemOwner=0
            AND r.Name=N'Borrower' AND r.IsSystem=1 AND r.IsActive=1;
            """, actor, tx);
        if (!id.HasValue) throw new UnauthorizedAccessException("Student session is no longer valid.");
        await LockStudentAsync(db, tx, id.Value, true);
        return id.Value;
    }
    private static async Task<int> RequestSettingAsync(DbConnection db, DbTransaction tx, string key, int max) =>
        CirculationPolicy.ReadPositiveSetting(await db.QuerySingleOrDefaultAsync<string>("SELECT SettingValue FROM dbo.Settings WHERE SettingKey=@key", new { key }, tx), key, max);
    public async Task<int> SubmitRequestAsync(int bookId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int studentId = await OwnStudentAsync(db, tx, actor);
        var book = await LockBookAsync(db, tx, bookId);
        if (!book.IsActive || !book.Borrowable) throw new InvalidOperationException("Book unavailable.");
        await CheckLoanEligibilityAsync(db, tx, new(studentId, bookId));
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookRequests WHERE StudentId=@studentId AND BookId=@bookId AND Status IN(N'Pending',N'Ready')", new { studentId, bookId }, tx) > 0)
            throw new InvalidOperationException("An open request already exists.");
        int days = await RequestSettingAsync(db, tx, "RequestPendingDays", 365);
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.BookRequests(StudentId,BookId,PendingUntil) OUTPUT INSERTED.RequestId
            VALUES(@studentId,@bookId,DATEADD(day,@days,SYSUTCDATETIME()));
            """, new { studentId, bookId, days }, tx);
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.RequestSubmitted, id));
        await tx.CommitAsync(); return id;
    }
    private sealed class RequestState
    {
        public int StudentId { get; set; }
        public int BookId { get; set; }
        public string Status { get; set; } = "";
        public bool Expired { get; set; }
    }
    private static async Task<RequestState> RequestIdentityAsync(DbConnection db, DbTransaction tx, int requestId, int? own = null) =>
        await db.QuerySingleOrDefaultAsync<RequestState>("SELECT StudentId,BookId FROM dbo.BookRequests WITH (READCOMMITTEDLOCK) WHERE RequestId=@requestId AND (@own IS NULL OR StudentId=@own)", new { requestId, own }, tx)
        ?? throw new InvalidOperationException("Request unavailable.");
    private static async Task<RequestState> LockRequestAsync(DbConnection db, DbTransaction tx, int requestId) =>
        await db.QuerySingleOrDefaultAsync<RequestState>("""
            SELECT StudentId,BookId,Status,CAST(CASE WHEN (Status=N'Pending' AND PendingUntil<=SYSUTCDATETIME()) OR
                (Status=N'Ready' AND PickupUntil<=SYSUTCDATETIME()) THEN 1 ELSE 0 END AS bit) Expired
            FROM dbo.BookRequests WITH (UPDLOCK,HOLDLOCK) WHERE RequestId=@requestId;
            """, new { requestId }, tx) ?? throw new InvalidOperationException("Request unavailable.");
    public async Task ApproveRequestAsync(int requestId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnBorrow);
        var identity = await RequestIdentityAsync(db, tx, requestId);
        await LockStudentAsync(db, tx, identity.StudentId, true);
        var book = await LockBookAsync(db, tx, identity.BookId);
        var request = await LockRequestAsync(db, tx, requestId);
        if (request.Status != "Pending" || request.Expired || !book.IsActive || !book.Borrowable || book.AvailableCopies < 1)
            throw new InvalidOperationException("Request is no longer eligible or stock is unavailable.");
        await CheckLoanEligibilityAsync(db, tx, new(request.StudentId, request.BookId));
        int active = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE BookId=@BookId AND Status=N'Borrowed'", request, tx);
        if ((long)book.AvailableCopies + active + await ReservedCountAsync(db, tx, request.BookId) > book.TotalCopies)
            throw new InvalidOperationException("Inventory conflicts with active loans or reservations.");
        int hours = await RequestSettingAsync(db, tx, "ReservationPickupHours", 720);
        if (await db.ExecuteAsync("UPDATE dbo.Books SET AvailableCopies=AvailableCopies-1 WHERE BookId=@BookId AND AvailableCopies>0", request, tx) != 1)
            throw new InvalidOperationException("Stock unavailable.");
        if (await db.ExecuteAsync("""
            UPDATE dbo.BookRequests SET Status=N'Ready',ReviewedAt=SYSUTCDATETIME(),ReviewerUserId=@UserId,
                PickupUntil=DATEADD(hour,@hours,SYSUTCDATETIME()) WHERE RequestId=@requestId AND Status=N'Pending' AND PendingUntil>SYSUTCDATETIME();
            """, new { requestId, actor.UserId, hours }, tx) != 1) throw new InvalidOperationException("Request expired or changed.");
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.ReservationApproved, requestId));
        await tx.CommitAsync();
    }
    public async Task<int> PickupAsync(int requestId, string? remarks = null)
    {
        remarks = CirculationPolicy.ValidateRemarks(remarks);
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnBorrow);
        var identity = await RequestIdentityAsync(db, tx, requestId);
        await LockStudentAsync(db, tx, identity.StudentId, true);
        var book = await LockBookAsync(db, tx, identity.BookId);
        var request = await LockRequestAsync(db, tx, requestId);
        if (request.Status != "Ready" || request.Expired || !book.IsActive || !book.Borrowable)
            throw new InvalidOperationException("Reservation is no longer eligible for pickup.");
        var (today, loanDays) = await CheckLoanEligibilityAsync(db, tx, new(request.StudentId, request.BookId));
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.BorrowReturns(StudentId,BookId,Isbn,BorrowDate,DueDate,Remarks,Status,CreatedByUserId)
            OUTPUT INSERTED.BorrowId VALUES(@StudentId,@BookId,@Isbn,@today,@due,@remarks,N'Borrowed',@UserId);
            """, new { request.StudentId, request.BookId, book.Isbn, today, due = today.AddDays(loanDays), remarks, actor.UserId }, tx);
        if (await db.ExecuteAsync("""
            UPDATE dbo.BookRequests SET Status=N'PickedUp',ClosedAt=SYSUTCDATETIME(),BorrowId=@id
            WHERE RequestId=@requestId AND Status=N'Ready' AND PickupUntil>SYSUTCDATETIME();
            """, new { id, requestId }, tx) != 1) throw new InvalidOperationException("Reservation expired or changed.");
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.ReservationPickedUp, requestId));
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.Borrowed, id));
        await tx.CommitAsync(); return id;
    }
    public Task CancelRequestAsync(int requestId) => CloseRequestAsync(requestId, "Cancelled");
    public Task RejectRequestAsync(int requestId) => CloseRequestAsync(requestId, "Rejected");
    public Task ExpireRequestAsync(int requestId) => CloseRequestAsync(requestId, "Expired");
    private async Task CloseRequestAsync(int requestId, string target)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int? own = null;
        if (target == "Cancelled" && StudentAccountPolicy.IsStudentRole(actor.RoleName)) own = await OwnStudentAsync(db, tx, actor);
        else await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnBorrow);
        var identity = await RequestIdentityAsync(db, tx, requestId, own);
        if (own.HasValue && own.Value != identity.StudentId) throw new InvalidOperationException("Request unavailable.");
        await LockStudentAsync(db, tx, identity.StudentId, false);
        await LockBookAsync(db, tx, identity.BookId);
        var request = await LockRequestAsync(db, tx, requestId);
        if ((request.Status != "Pending" && request.Status != "Ready") || (target == "Rejected" && request.Status != "Pending") || (target == "Expired" && !request.Expired))
            throw new InvalidOperationException("Request cannot be closed in this state.");
        if (await db.ExecuteAsync("""
            UPDATE dbo.BookRequests SET Status=@target,ClosedAt=SYSUTCDATETIME(),
                ReviewedAt=CASE WHEN @target=N'Rejected' THEN SYSUTCDATETIME() ELSE ReviewedAt END,
                ReviewerUserId=CASE WHEN @target=N'Rejected' THEN @UserId ELSE ReviewerUserId END
            WHERE RequestId=@requestId AND Status=@Status;
            """, new { target, actor.UserId, requestId, request.Status }, tx) != 1) throw new InvalidOperationException("Request changed.");
        if (request.Status == "Ready" && await db.ExecuteAsync("UPDATE dbo.Books SET AvailableCopies=AvailableCopies+1 WHERE BookId=@BookId AND AvailableCopies<TotalCopies", request, tx) != 1)
            throw new InvalidOperationException("Release conflicts with inventory.");
        var action = target switch { "Rejected" => AuditAction.RequestRejected, "Expired" => AuditAction.RequestExpired, _ => AuditAction.RequestCancelled };
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, action, requestId));
        await tx.CommitAsync();
    }
    public async Task<IReadOnlyList<BookRequestRow>> GetRequestsAsync(int page = 1, int pageSize = 25)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(page));
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int? own = null;
        if (StudentAccountPolicy.IsStudentRole(actor.RoleName)) own = await OwnStudentAsync(db, tx, actor);
        else await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnView);
        var rows = (await db.QueryAsync<BookRequestRow>("""
            SELECT r.RequestId,r.StudentId,r.BookId,r.Status,r.SubmittedAt,r.PendingUntil,r.PickupUntil,r.ReviewedAt,r.ClosedAt,r.BorrowId,b.Title,s.StudentNo
            FROM dbo.BookRequests r JOIN dbo.Books b ON b.BookId=r.BookId JOIN dbo.Students s ON s.StudentId=r.StudentId
            WHERE (@own IS NULL OR r.StudentId=@own) ORDER BY r.RequestId DESC OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
            """, new { own, offset = (page - 1) * pageSize, pageSize }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }
}
