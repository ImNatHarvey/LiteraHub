using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed class CirculationRepository(IDbConnectionFactory factory, ISessionContext session) : ICirculationRepository, IBookRequestRepository, IRenewalRepository, IFineRepository, IStudentNotificationRepository, ICirculationMaintenanceRepository
{
    private IDbConnectionFactory FineFactory => factory;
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
    private static async Task<BookState> LockBookAsync(DbConnection db, DbTransaction tx, int bookId)
    {
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Books WITH (UPDLOCK,HOLDLOCK) WHERE BookId=@bookId;", new { bookId }, tx) != 1)
            throw new InvalidOperationException("Book was not found.");
        await BookCopyInventory.InitializeAsync(db, tx, bookId);
        return await db.QuerySingleOrDefaultAsync<BookState>("""
            SELECT b.Isbn,b.AvailableCopies,b.TotalCopies,b.IsActive,
                CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.BookCopies c JOIN dbo.BookStatuses s ON s.StatusId=c.ConditionStatusId
                    WHERE c.BookId=b.BookId AND c.State NOT IN(N'Retired',N'Maintenance') AND c.Eligibility=N'Standard' AND s.IsBorrowable=1 AND s.IsActive=1)
                    OR (b.TotalCopies=0 AND bs.IsBorrowable=1 AND bs.IsActive=1) THEN 1 ELSE 0 END AS bit) Borrowable
            FROM dbo.Books b WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.BookStatuses bs ON bs.StatusId=b.StatusId WHERE b.BookId=@bookId;
            """, new { bookId }, tx) ?? throw new InvalidOperationException("Book was not found.");
    }
    public async Task<IReadOnlyList<PhysicalBookCopy>> GetIssueCopiesAsync(int bookId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnBorrow);
        var book = await LockBookAsync(db, tx, bookId);
        if (!book.IsActive) throw new InvalidOperationException("Book is archived.");
        var rows = (await db.QueryAsync<PhysicalBookCopy>(BookCopyInventory.SelectCopies + """
             WHERE c.BookId=@bookId AND c.State=N'Available' AND s.IsActive=1
                AND ((c.Eligibility=N'Standard' AND s.IsBorrowable=1) OR
                    (c.Eligibility=N'Conditional' AND s.Name=N'Poor' AND c.IsProvisional=0
                     AND EXISTS(SELECT 1 FROM dbo.Settings WHERE SettingKey=N'ConditionalLendingEnabled' AND SettingValue=N'1')))
             ORDER BY CASE WHEN c.Eligibility=N'Standard' THEN 0 ELSE 1 END,c.CopyId;
            """, new { bookId }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }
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
        if (!book.IsActive) throw new InvalidOperationException("Book is archived.");
        var copy = await BookCopyInventory.SelectAvailableAsync(db, tx, input.BookId, input.CopyId, input.ExpectedCopyRevision, input.ConditionalAcknowledged);
        var (today, loanDays) = await CheckLoanEligibilityAsync(db, tx, input);
        if (await QueueHeadAsync(db, tx, input.BookId) is not null)
            throw new InvalidOperationException("An eligible student is waiting. Process the queue first.");
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookRequests WHERE StudentId=@StudentId AND BookId=@BookId AND Status IN(N'Pending',N'Ready')", input, tx) > 0)
            throw new InvalidOperationException("Resolve the existing book request before walk-in issue.");
        int activeCopies = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE BookId=@BookId AND Status=N'Borrowed'", input, tx);
        if ((long)book.AvailableCopies + activeCopies + await ReservedCountAsync(db, tx, input.BookId) > book.TotalCopies) throw new InvalidOperationException("Inventory conflicts with active loans.");
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.BorrowReturns(StudentId,BookId,Isbn,BorrowDate,DueDate,Remarks,Status,CreatedByUserId,
                CopyId,IssueConditionStatusId,IssueDefectNotes,IssueConditionProvisional,ConditionalAcknowledgedAt)
            OUTPUT INSERTED.BorrowId VALUES(@StudentId,@BookId,@Isbn,@today,@due,@remarks,N'Borrowed',@UserId,
                @CopyId,@ConditionStatusId,@DefectNotes,@IsProvisional,CASE WHEN @conditional=1 THEN SYSUTCDATETIME() ELSE NULL END);
            """, new
        {
            input.StudentId,
            input.BookId,
            book.Isbn,
            today,
            due = today.AddDays(loanDays),
            remarks,
            actor.UserId,
            copy.CopyId,
            copy.ConditionStatusId,
            copy.DefectNotes,
            copy.IsProvisional,
            conditional = copy.Eligibility == "Conditional"
        }, tx);
        await BookCopyInventory.MoveAsync(db, tx, copy, "Borrowed", "Issued", actor.UserId, id);
        await BookCopyInventory.SyncAsync(db, tx, input.BookId);
        await SnapshotFinePolicyAsync(db, tx, id);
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
        var copyId = await db.QuerySingleOrDefaultAsync<int?>("SELECT CopyId FROM dbo.BorrowReturns WHERE BorrowId=@BorrowId AND Status=N'Borrowed';", input, tx);
        var copy = await BookCopyInventory.ForObligationAsync(db, tx, identity.BookId, copyId, "Borrowed");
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
        await BookCopyInventory.ApplyReturnAsync(db, tx, copy, input.ConditionStatusId, borrowable.Value, CirculationPolicy.ValidateRemarks(input.DefectNotes), actor.UserId, input.BorrowId);
        var closedRenewals = await db.QueryAsync<int>("""
            UPDATE dbo.LoanRenewals SET Status=N'Cancelled',ReviewedAt=SYSUTCDATETIME(),ReviewerUserId=@UserId
            OUTPUT INSERTED.RenewalId WHERE BorrowId=@BorrowId AND Status=N'Pending';
            """, new { input.BorrowId, actor.UserId }, tx);
        foreach (int renewalId in closedRenewals)
        {
            await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.RenewalCancelled, renewalId));
            await NotifyAsync(db, tx, identity.StudentId, "RenewalCancelled", renewalId);
        }
        await AssessReturnedFineAsync(db, tx, actor, input.BorrowId, identity.StudentId, today);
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
            LEFT JOIN dbo.BookStatuses ic ON ic.StatusId=l.IssueConditionStatusId
            CROSS APPLY (VALUES(CASE WHEN l.Status=N'Returned' THEN N'Returned' WHEN l.DueDate<@today THEN N'Overdue'
                WHEN l.DueDate=@today THEN N'DueToday' ELSE N'Borrowed' END)) d(DisplayStatus)
            """;
        const string where = """
            WHERE (@status IS NULL OR d.DisplayStatus=@status)
              AND (@borrowDate IS NULL OR l.BorrowDate=@borrowDate) AND (@returnDate IS NULL OR l.ReturnDate=@returnDate)
              AND (@search=N'' OR CHARINDEX(@search,s.StudentNo)>0 OR CHARINDEX(@search,s.FirstName)>0
                OR CHARINDEX(@search,s.LastName)>0 OR CHARINDEX(@search,CONCAT(s.FirstName,N' ',s.LastName))>0
                OR CHARINDEX(@search,b.Title)>0 OR CHARINDEX(@search,l.Isbn)>0 OR CHARINDEX(@search,CONVERT(nvarchar(20),l.BorrowId))>0
                OR CHARINDEX(@search,CASE WHEN l.CopyId IS NULL THEN N'' ELSE N'CPY-'+RIGHT(REPLICATE(N'0',8)+CONVERT(nvarchar(20),l.CopyId),CASE WHEN LEN(CONVERT(nvarchar(20),l.CopyId))>8 THEN LEN(CONVERT(nvarchar(20),l.CopyId)) ELSE 8 END) END)>0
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
            c.Name ReturnCondition,l.CreatedByUserId,l.ReturnedByUserId,l.ReturnedAt,
            l.CopyId,ic.Name IssueCondition,l.IssueDefectNotes,l.ReturnDefectNotes,l.IssueConditionProvisional,l.ConditionalAcknowledgedAt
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
    public async Task<LoanPage> SearchOwnLoansAsync(LoanQuery query)
    {
        CirculationPolicy.ValidateQuery(query);
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int own = await OwnStudentAsync(db, tx, actor);
        DateTime today = await TodayAsync(db, tx);
        const string from = """
            FROM dbo.BorrowReturns l JOIN dbo.Students s ON s.StudentId=l.StudentId
            JOIN dbo.Books b ON b.BookId=l.BookId LEFT JOIN dbo.BookStatuses c ON c.StatusId=l.ReturnConditionStatusId
            LEFT JOIN dbo.BookStatuses ic ON ic.StatusId=l.IssueConditionStatusId
            CROSS APPLY (VALUES(CASE WHEN l.Status=N'Returned' THEN N'Returned' WHEN l.DueDate<@today THEN N'Overdue'
                WHEN l.DueDate=@today THEN N'DueToday' ELSE N'Borrowed' END)) d(DisplayStatus)
            """;
        const string where = """
            WHERE l.StudentId=@own AND (@status IS NULL OR d.DisplayStatus=@status)
              AND (@borrowDate IS NULL OR l.BorrowDate=@borrowDate) AND (@returnDate IS NULL OR l.ReturnDate=@returnDate)
              AND (@search=N'' OR CHARINDEX(@search,s.StudentNo)>0 OR CHARINDEX(@search,s.FirstName)>0
                OR CHARINDEX(@search,s.LastName)>0 OR CHARINDEX(@search,CONCAT(s.FirstName,N' ',s.LastName))>0
                OR CHARINDEX(@search,b.Title)>0 OR CHARINDEX(@search,l.Isbn)>0 OR CHARINDEX(@search,CONVERT(nvarchar(20),l.BorrowId))>0
                OR CHARINDEX(@search,CASE WHEN l.CopyId IS NULL THEN N'' ELSE N'CPY-'+RIGHT(REPLICATE(N'0',8)+CONVERT(nvarchar(20),l.CopyId),CASE WHEN LEN(CONVERT(nvarchar(20),l.CopyId))>8 THEN LEN(CONVERT(nvarchar(20),l.CopyId)) ELSE 8 END) END)>0
                OR CHARINDEX(@search,CONVERT(nvarchar(10),l.BorrowDate,23))>0 OR CHARINDEX(@search,CONVERT(nvarchar(10),l.ReturnDate,23))>0)
            """;
        var args = new DynamicParameters(new { own, today, status = query.Status?.ToString(), borrowDate = query.BorrowDate?.Date, returnDate = query.ReturnDate?.Date, search = query.Search?.Trim() ?? "" });
        int total = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) " + from + " " + where, args, tx);
        int page = Math.Min(query.Page, Math.Max(1, (int)(((long)total + query.PageSize - 1) / query.PageSize)));
        args.Add("offset", (page - 1) * query.PageSize); args.Add("size", query.PageSize);
        string order = query.Sort switch { LoanSort.Oldest => "l.BorrowDate ASC,l.BorrowId ASC", LoanSort.DueDate => "l.DueDate ASC,l.BorrowId ASC", LoanSort.StudentName => "s.LastName,s.FirstName,l.BorrowId", LoanSort.Title => "b.Title,l.BorrowId", _ => "l.BorrowDate DESC,l.BorrowId DESC" };
        var rows = (await db.QueryAsync<LoanRow>("""
            SELECT l.BorrowId,l.StudentId,l.BookId,s.StudentNo,CONCAT(s.FirstName,N' ',s.LastName) StudentName,
            l.Isbn,b.Title,l.BorrowDate,l.DueDate,l.ReturnDate,d.DisplayStatus Status,l.Remarks,l.ReturnRemarks,
            c.Name ReturnCondition,l.CreatedByUserId,l.ReturnedByUserId,l.ReturnedAt,
            l.CopyId,ic.Name IssueCondition,l.IssueDefectNotes,l.ReturnDefectNotes,l.IssueConditionProvisional,l.ConditionalAcknowledgedAt
            """ + " " + from + " " + where + " ORDER BY " + order + " OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;", args, tx)).ToList();
        var summary = await db.QuerySingleAsync<LoanSummary>("""
            SELECT COUNT(CASE WHEN Status=N'Borrowed' THEN 1 END) Active,
              COUNT(CASE WHEN Status=N'Borrowed' AND DueDate=@today THEN 1 END) DueToday,
              COUNT(CASE WHEN Status=N'Borrowed' AND DueDate<@today THEN 1 END) Overdue,
              COUNT(CASE WHEN Status=N'Returned' AND ReturnDate=@today THEN 1 END) ReturnedToday
            FROM dbo.BorrowReturns WHERE StudentId=@own;
            """, new { today, own }, tx);
        if (session.Current != actor) throw new UnauthorizedAccessException("Student session changed.");
        await tx.CommitAsync(); return new(rows, total, page, query.PageSize, summary);
    }
    private static async Task<(DateTime Today, int LoanDays)> CheckLoanEligibilityAsync(DbConnection db, DbTransaction tx, IssueLoanInput input)
    {
        DateTime today = await TodayAsync(db, tx);
        var settings = (await db.QueryAsync<(string Key, string Value)>("SELECT SettingKey,SettingValue FROM dbo.Settings WHERE SettingKey IN(N'LoanDays',N'MaxActiveLoans')", transaction: tx)).ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        int loanDays = CirculationPolicy.ReadPositiveSetting(settings.GetValueOrDefault("LoanDays"), "LoanDays", 3650);
        int maxLoans = CirculationPolicy.ReadPositiveSetting(settings.GetValueOrDefault("MaxActiveLoans"), "MaxActiveLoans", 1000);
        await DemandNoOutstandingFineAsync(db, tx, input.StudentId);
        int count = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE StudentId=@StudentId AND Status=N'Borrowed'", new { input.StudentId }, tx);
        if (count >= maxLoans) throw new InvalidOperationException("Active loan limit reached.");
        if (await ReadOverdueBlockAsync(db, tx) && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE StudentId=@StudentId AND Status=N'Borrowed' AND DueDate<@today", new { input.StudentId, today }, tx) > 0)
            throw new InvalidOperationException("Resolve overdue loans before borrowing again.");
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE StudentId=@StudentId AND BookId=@BookId AND Status=N'Borrowed'", input, tx) > 0)
            throw new InvalidOperationException("Student already has this title on loan.");
        return (today, loanDays);
    }
    private static async Task<bool> ReadOverdueBlockAsync(DbConnection db, DbTransaction tx) =>
        LibraryPolicy.ParseOverdueBlock(await db.QuerySingleOrDefaultAsync<string>(
            "SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'BlockOverdueBorrowing'", transaction: tx));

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
        public int? CopyId { get; set; }
    }
    private static async Task<RequestState> RequestIdentityAsync(DbConnection db, DbTransaction tx, int requestId, int? own = null) =>
        await db.QuerySingleOrDefaultAsync<RequestState>("SELECT StudentId,BookId FROM dbo.BookRequests WITH (READCOMMITTEDLOCK) WHERE RequestId=@requestId AND (@own IS NULL OR StudentId=@own)", new { requestId, own }, tx)
        ?? throw new InvalidOperationException("Request unavailable.");
    private static async Task<RequestState> LockRequestAsync(DbConnection db, DbTransaction tx, int requestId) =>
        await db.QuerySingleOrDefaultAsync<RequestState>("""
            SELECT StudentId,BookId,Status,CopyId,CAST(CASE WHEN (Status=N'Pending' AND PendingUntil<=SYSUTCDATETIME()) OR
                (Status=N'Ready' AND PickupUntil<=SYSUTCDATETIME()) THEN 1 ELSE 0 END AS bit) Expired
            FROM dbo.BookRequests WITH (UPDLOCK,HOLDLOCK) WHERE RequestId=@requestId;
            """, new { requestId }, tx) ?? throw new InvalidOperationException("Request unavailable.");
    public async Task ApproveRequestAsync(int requestId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnManageRequests);
        var identity = await RequestIdentityAsync(db, tx, requestId);
        await LockStudentAsync(db, tx, identity.StudentId, true);
        var book = await LockBookAsync(db, tx, identity.BookId);
        var request = await LockRequestAsync(db, tx, requestId);
        if (request.Status != "Pending" || request.Expired || !book.IsActive || !book.Borrowable || book.AvailableCopies < 1)
            throw new InvalidOperationException("Request is no longer eligible or stock is unavailable.");
        await CheckLoanEligibilityAsync(db, tx, new(request.StudentId, request.BookId));
        if (await QueueHeadAsync(db, tx, request.BookId) != requestId)
            throw new InvalidOperationException("Process the earliest eligible request first.");
        int active = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE BookId=@BookId AND Status=N'Borrowed'", request, tx);
        if ((long)book.AvailableCopies + active + await ReservedCountAsync(db, tx, request.BookId) > book.TotalCopies)
            throw new InvalidOperationException("Inventory conflicts with active loans or reservations.");
        int hours = await RequestSettingAsync(db, tx, "ReservationPickupHours", 720);
        var copy = await BookCopyInventory.SelectAvailableAsync(db, tx, request.BookId);
        if (await db.ExecuteAsync("""
            UPDATE dbo.BookRequests SET Status=N'Ready',ReviewedAt=SYSUTCDATETIME(),ReviewerUserId=@UserId,
                CopyId=@CopyId,PickupUntil=DATEADD(hour,@hours,SYSUTCDATETIME()) WHERE RequestId=@requestId AND Status=N'Pending' AND PendingUntil>SYSUTCDATETIME();
            """, new { requestId, actor.UserId, hours, copy.CopyId }, tx) != 1) throw new InvalidOperationException("Request expired or changed.");
        await BookCopyInventory.MoveAsync(db, tx, copy, "Reserved", "Reserved", actor.UserId, requestId: requestId);
        await BookCopyInventory.SyncAsync(db, tx, request.BookId);
        await NotifyAsync(db, tx, request.StudentId, "ReservationApproved", requestId);
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.ReservationApproved, requestId));
        await tx.CommitAsync();
    }
    public async Task<int> PickupAsync(int requestId, string? remarks = null)
    {
        remarks = CirculationPolicy.ValidateRemarks(remarks);
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnManageRequests);
        var identity = await RequestIdentityAsync(db, tx, requestId);
        await LockStudentAsync(db, tx, identity.StudentId, true);
        var book = await LockBookAsync(db, tx, identity.BookId);
        var request = await LockRequestAsync(db, tx, requestId);
        if (request.Status != "Ready" || request.Expired || !book.IsActive)
            throw new InvalidOperationException("Reservation is no longer eligible for pickup.");
        var copy = await BookCopyInventory.ForObligationAsync(db, tx, request.BookId, request.CopyId, "Reserved");
        if (copy.Eligibility != "Standard" || await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookStatuses WHERE StatusId=@ConditionStatusId AND IsActive=1 AND IsBorrowable=1;", copy, tx) != 1)
            throw new InvalidOperationException("The reserved copy is not eligible for pickup.");
        var (today, loanDays) = await CheckLoanEligibilityAsync(db, tx, new(request.StudentId, request.BookId));
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.BorrowReturns(StudentId,BookId,Isbn,BorrowDate,DueDate,Remarks,Status,CreatedByUserId,
                CopyId,IssueConditionStatusId,IssueDefectNotes,IssueConditionProvisional)
            OUTPUT INSERTED.BorrowId VALUES(@StudentId,@BookId,@Isbn,@today,@due,@remarks,N'Borrowed',@UserId,
                @CopyId,@ConditionStatusId,@DefectNotes,@IsProvisional);
            """, new
        {
            request.StudentId,
            request.BookId,
            book.Isbn,
            today,
            due = today.AddDays(loanDays),
            remarks,
            actor.UserId,
            copy.CopyId,
            copy.ConditionStatusId,
            copy.DefectNotes,
            copy.IsProvisional
        }, tx);
        if (await db.ExecuteAsync("""
            UPDATE dbo.BookRequests SET Status=N'PickedUp',ClosedAt=SYSUTCDATETIME(),BorrowId=@id
            WHERE RequestId=@requestId AND Status=N'Ready' AND PickupUntil>SYSUTCDATETIME();
            """, new { id, requestId }, tx) != 1) throw new InvalidOperationException("Reservation expired or changed.");
        await BookCopyInventory.MoveAsync(db, tx, copy, "Borrowed", "PickedUp", actor.UserId, id, requestId);
        await BookCopyInventory.SyncAsync(db, tx, request.BookId);
        await SnapshotFinePolicyAsync(db, tx, id);
        await NotifyAsync(db, tx, request.StudentId, "ReservationPickedUp", requestId);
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
        else await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnManageRequests);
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
        if (request.Status == "Ready")
        {
            var copy = await BookCopyInventory.ForObligationAsync(db, tx, request.BookId, request.CopyId, "Reserved");
            bool lendable = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookStatuses WHERE StatusId=@ConditionStatusId AND IsActive=1 AND IsBorrowable=1;", copy, tx) == 1;
            await BookCopyInventory.MoveAsync(db, tx, copy, lendable ? "Available" : "Unavailable", "Released", actor.UserId, requestId: requestId);
            await BookCopyInventory.SyncAsync(db, tx, request.BookId);
        }
        var action = target switch { "Rejected" => AuditAction.RequestRejected, "Expired" => AuditAction.RequestExpired, _ => AuditAction.RequestCancelled };
        await NotifyAsync(db, tx, request.StudentId, action.ToString(), requestId);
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
            SELECT r.RequestId,r.StudentId,r.BookId,r.Status,r.SubmittedAt,r.PendingUntil,r.PickupUntil,r.ReviewedAt,r.ClosedAt,r.BorrowId,r.CopyId,b.Title,s.StudentNo
            FROM dbo.BookRequests r JOIN dbo.Books b ON b.BookId=r.BookId JOIN dbo.Students s ON s.StudentId=r.StudentId
            WHERE (@own IS NULL OR r.StudentId=@own) ORDER BY r.RequestId DESC OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
            """, new { own, offset = (page - 1) * pageSize, pageSize }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }
    // Pending requests double as the waitlist. No extra stock is reserved until staff approval.
    private const string EligibleQueueSql = """
        SELECT r.RequestId FROM dbo.BookRequests r
        JOIN dbo.Students s ON s.StudentId=r.StudentId
        WHERE r.BookId=@bookId AND r.Status=N'Pending' AND r.PendingUntil>SYSUTCDATETIME() AND s.IsActive=1
          AND EXISTS(SELECT 1 FROM dbo.Users u JOIN dbo.Roles role ON role.RoleId=u.RoleId
              WHERE u.StudentId=s.StudentId AND u.IsActive=1 AND u.MustChangePassword=0
                AND role.Name=N'Borrower' AND role.IsSystem=1 AND role.IsActive=1 AND u.IsSystemOwner=0)
          AND NOT EXISTS(SELECT 1 FROM dbo.BorrowReturns l WHERE l.StudentId=s.StudentId AND l.Status=N'Borrowed'
              AND (l.BookId=@bookId OR (@blockOverdue=1 AND l.DueDate<@today)))
          AND (SELECT COUNT(*) FROM dbo.BorrowReturns l WHERE l.StudentId=s.StudentId AND l.Status=N'Borrowed')<@maxLoans
          AND (@blockFines=0 OR NOT EXISTS(SELECT 1 FROM dbo.FineAssessments f
              JOIN dbo.BorrowReturns fl ON fl.BorrowId=f.BorrowId WHERE fl.StudentId=s.StudentId
              AND f.Amount>COALESCE((SELECT SUM(e.Amount) FROM dbo.FineLedgerEntries e WHERE e.FineId=f.FineId),0)))
        ORDER BY r.SubmittedAt,r.RequestId;
        """;
    private static async Task<int[]> QueueAsync(DbConnection db, DbTransaction tx, int bookId)
    {
        int maxLoans = await RequestSettingAsync(db, tx, "MaxActiveLoans", 1000);
        var today = await TodayAsync(db, tx);
        bool blockFines = await ReadFineBlockAsync(db, tx);
        bool blockOverdue = await ReadOverdueBlockAsync(db, tx);
        return (await db.QueryAsync<int>(EligibleQueueSql, new { bookId, maxLoans, today, blockFines, blockOverdue }, tx)).ToArray();
    }
    private static async Task<int?> QueueHeadAsync(DbConnection db, DbTransaction tx, int bookId) =>
        (await QueueAsync(db, tx, bookId)).Select(x => (int?)x).FirstOrDefault();

    public async Task<int?> GetOwnQueuePositionAsync(int requestId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int own = await OwnStudentAsync(db, tx, actor);
        var identity = await RequestIdentityAsync(db, tx, requestId, own);
        await LockBookAsync(db, tx, identity.BookId);
        var queue = await QueueAsync(db, tx, identity.BookId);
        int position = Array.IndexOf(queue, requestId);
        await tx.CommitAsync(); return position < 0 ? null : position + 1;
    }

    private sealed class RenewalLoan
    {
        public int StudentId { get; set; }
        public int BookId { get; set; }
        public DateTime DueDate { get; set; }
        public string Status { get; set; } = "";
    }
    private static async Task<RenewalLoan> ReadRenewalLoanAsync(DbConnection db, DbTransaction tx, int borrowId, int? own = null) =>
        await db.QuerySingleOrDefaultAsync<RenewalLoan>("""
            SELECT StudentId,BookId,DueDate,Status FROM dbo.BorrowReturns WITH (READCOMMITTEDLOCK)
            WHERE BorrowId=@borrowId AND (@own IS NULL OR StudentId=@own);
            """, new { borrowId, own }, tx) ?? throw new InvalidOperationException("Loan unavailable.");
    private static async Task ValidateRenewalAsync(DbConnection db, DbTransaction tx, int borrowId, RenewalLoan loan)
    {
        var today = await TodayAsync(db, tx);
        await DemandNoOutstandingFineAsync(db, tx, loan.StudentId);
        if (loan.Status != "Borrowed" || loan.DueDate < today) throw new InvalidOperationException("Only current, non-overdue loans can be renewed.");
        int max = await RequestSettingAsync(db, tx, "MaxRenewals", 100);
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.LoanRenewals WHERE BorrowId=@borrowId AND Status=N'Approved'", new { borrowId }, tx) >= max)
            throw new InvalidOperationException("Renewal limit reached.");
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BorrowReturns WHERE StudentId=@StudentId AND Status=N'Borrowed' AND DueDate<@today", new { loan.StudentId, today }, tx) > 0)
            throw new InvalidOperationException("Resolve overdue loans first.");
        if (await QueueHeadAsync(db, tx, loan.BookId) is not null || await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookRequests WHERE BookId=@BookId AND StudentId<>@StudentId AND Status=N'Ready' AND PickupUntil>SYSUTCDATETIME()", loan, tx) > 0)
            throw new InvalidOperationException("Another student is waiting for this title.");
    }
    private static async Task<bool> CanRenewCopyAsync(DbConnection db, DbTransaction tx, int borrowId) =>
        await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM dbo.BorrowReturns l JOIN dbo.BookCopies c ON c.CopyId=l.CopyId AND c.BookId=l.BookId
            JOIN dbo.BookStatuses s ON s.StatusId=c.ConditionStatusId
            WHERE l.BorrowId=@borrowId AND l.Status=N'Borrowed' AND c.State=N'Borrowed' AND c.Eligibility=N'Standard' AND s.IsActive=1 AND s.IsBorrowable=1;
            """, new { borrowId }, tx) == 1;
    public async Task<int> SubmitRenewalAsync(int borrowId)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int own = await OwnStudentAsync(db, tx, actor);
        var loan = await ReadRenewalLoanAsync(db, tx, borrowId, own);
        var book = await LockBookAsync(db, tx, loan.BookId);
        if (!book.IsActive || !await CanRenewCopyAsync(db, tx, borrowId)) throw new InvalidOperationException("This copy is unavailable for renewal.");
        loan = await ReadRenewalLoanAsync(db, tx, borrowId, own);
        await ValidateRenewalAsync(db, tx, borrowId, loan);
        if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.LoanRenewals WHERE BorrowId=@borrowId AND Status=N'Pending'", new { borrowId }, tx) > 0)
            throw new InvalidOperationException("A renewal is already pending.");
        int days = await RequestSettingAsync(db, tx, "RenewalDays", 365);
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.LoanRenewals(BorrowId,OriginalDueDate,ExtensionDays) OUTPUT INSERTED.RenewalId VALUES(@borrowId,@DueDate,@days);
            """, new { borrowId, loan.DueDate, days }, tx);
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.RenewalSubmitted, id));
        await tx.CommitAsync(); return id;
    }
    public async Task ReviewRenewalAsync(int renewalId, bool approve)
    {
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnReviewRenewals);
        var row = await db.QuerySingleOrDefaultAsync<RenewalRow>("SELECT RenewalId,BorrowId,Status,OriginalDueDate,ExtensionDays FROM dbo.LoanRenewals WITH (READCOMMITTEDLOCK) WHERE RenewalId=@renewalId", new { renewalId }, tx)
            ?? throw new InvalidOperationException("Renewal unavailable.");
        var loan = await ReadRenewalLoanAsync(db, tx, row.BorrowId);
        await LockStudentAsync(db, tx, loan.StudentId, approve);
        var book = await LockBookAsync(db, tx, loan.BookId);
        loan = await ReadRenewalLoanAsync(db, tx, row.BorrowId);
        DateTime? due = null;
        if (approve)
        {
            if (!book.IsActive || !await CanRenewCopyAsync(db, tx, row.BorrowId) || loan.DueDate != row.OriginalDueDate) throw new InvalidOperationException("Loan or physical copy has changed.");
            await ValidateRenewalAsync(db, tx, row.BorrowId, loan);
            due = loan.DueDate.AddDays(row.ExtensionDays);
        }
        if (await db.ExecuteAsync("""
            UPDATE dbo.LoanRenewals SET Status=@status,NewDueDate=@due,ReviewedAt=SYSUTCDATETIME(),ReviewerUserId=@UserId
            WHERE RenewalId=@renewalId AND Status=N'Pending';
            """, new { status = approve ? "Approved" : "Rejected", due, actor.UserId, renewalId }, tx) != 1)
            throw new InvalidOperationException("Renewal is no longer pending.");
        if (approve && await db.ExecuteAsync("UPDATE dbo.BorrowReturns SET DueDate=@due WHERE BorrowId=@BorrowId AND Status=N'Borrowed' AND DueDate=@OriginalDueDate", new { due, row.BorrowId, row.OriginalDueDate }, tx) != 1)
            throw new InvalidOperationException("Loan has changed.");
        await NotifyAsync(db, tx, loan.StudentId, approve ? "RenewalApproved" : "RenewalRejected", renewalId);
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, approve ? AuditAction.RenewalApproved : AuditAction.RenewalRejected, renewalId));
        await tx.CommitAsync();
    }
    public async Task<IReadOnlyList<RenewalRow>> GetRenewalsAsync(int page = 1, int pageSize = 25)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(page));
        var actor = Actor;
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int? own = null;
        if (StudentAccountPolicy.IsStudentRole(actor.RoleName)) own = await OwnStudentAsync(db, tx, actor);
        else await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnView);
        var rows = (await db.QueryAsync<RenewalRow>("""
            SELECT r.RenewalId,r.BorrowId,r.Status,r.OriginalDueDate,r.ExtensionDays,r.NewDueDate,r.SubmittedAt,r.ReviewedAt,
                l.StudentId,b.Title FROM dbo.LoanRenewals r JOIN dbo.BorrowReturns l ON l.BorrowId=r.BorrowId
                JOIN dbo.Books b ON b.BookId=l.BookId WHERE (@own IS NULL OR l.StudentId=@own)
                ORDER BY r.RenewalId DESC OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
            """, new { own, offset = (page - 1) * pageSize, pageSize }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }

    // Fine ledger and student notification operations.
    private static async Task SnapshotFinePolicyAsync(DbConnection db, DbTransaction tx, int borrowId)
    {
        var settings = (await db.QueryAsync<(string Key, string Value)>("""
            SELECT SettingKey,SettingValue FROM dbo.Settings WHERE SettingKey IN(N'FineDailyRate',N'FineGraceDays',N'FineCap');
            """, transaction: tx)).ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        var policy = FinePolicy.Parse(settings.GetValueOrDefault("FineDailyRate"), settings.GetValueOrDefault("FineGraceDays"), settings.GetValueOrDefault("FineCap"));
        if (await db.ExecuteAsync("UPDATE dbo.BorrowReturns SET FineDailyRate=@DailyRate,FineGraceDays=@GraceDays,FineCap=@Cap WHERE BorrowId=@borrowId", new { borrowId, policy.DailyRate, policy.GraceDays, policy.Cap }, tx) != 1)
            throw new InvalidOperationException("Unable to capture fine policy.");
    }
    private static async Task<bool> ReadFineBlockAsync(DbConnection db, DbTransaction tx) =>
        FinePolicy.ParseBlock(await db.QuerySingleOrDefaultAsync<string>("SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'FineBlockOutstanding'", transaction: tx));
    private static async Task DemandNoOutstandingFineAsync(DbConnection db, DbTransaction tx, int studentId)
    {
        if (!await ReadFineBlockAsync(db, tx)) return;
        if (await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM dbo.FineAssessments f JOIN dbo.BorrowReturns l ON l.BorrowId=f.BorrowId
            WHERE l.StudentId=@studentId AND f.Amount>COALESCE((SELECT SUM(e.Amount) FROM dbo.FineLedgerEntries e WHERE e.FineId=f.FineId),0);
            """, new { studentId }, tx) > 0) throw new InvalidOperationException("Settle outstanding library fines first.");
    }
    private sealed class FineLoan
    {
        public DateTime DueDate { get; set; }
        public DateTime? ReturnDate { get; set; }
        public decimal FineDailyRate { get; set; }
        public int FineGraceDays { get; set; }
        public decimal FineCap { get; set; }
        public FineCalculation Calculate(DateTime today) => FinePolicy.Calculate(new(FineDailyRate, FineGraceDays, FineCap), DueDate, ReturnDate ?? today);
    }
    private static async Task<FineLoan> ReadFineLoanAsync(DbConnection db, DbTransaction tx, int borrowId, int? own) =>
        await db.QuerySingleOrDefaultAsync<FineLoan>("""
            SELECT DueDate,ReturnDate,FineDailyRate,FineGraceDays,FineCap FROM dbo.BorrowReturns
            WHERE BorrowId=@borrowId AND (@own IS NULL OR StudentId=@own);
            """, new { borrowId, own }, tx) ?? throw new InvalidOperationException("Loan unavailable.");
    private static async Task AssessReturnedFineAsync(DbConnection db, DbTransaction tx, UserSession actor, int borrowId, int studentId, DateTime today)
    {
        var loan = await ReadFineLoanAsync(db, tx, borrowId, studentId);
        if (loan.ReturnDate is null) throw new InvalidOperationException("Only a returned loan can be assessed.");
        var calculation = loan.Calculate(today);
        if (calculation.Amount == 0) return;
        int? fineId = await db.QuerySingleOrDefaultAsync<int?>("""
            INSERT dbo.FineAssessments(BorrowId,ChargeableDays,Amount) OUTPUT INSERTED.FineId
            SELECT @borrowId,@ChargeableDays,@Amount WHERE NOT EXISTS(SELECT 1 FROM dbo.FineAssessments WITH(UPDLOCK,HOLDLOCK) WHERE BorrowId=@borrowId);
            """, new { borrowId, calculation.ChargeableDays, calculation.Amount }, tx);
        if (fineId is int id)
        {
            await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, AuditAction.FineAssessed, id));
            await NotifyAsync(db, tx, studentId, "FineAssessed", id);
        }
    }
    private static Task<int> NotifyAsync(DbConnection db, DbTransaction tx, int studentId, string kind, int entityId) =>
        db.ExecuteAsync("""
            INSERT dbo.StudentNotifications(StudentId,Kind,EntityId)
            SELECT @studentId,@kind,@entityId WHERE NOT EXISTS(SELECT 1 FROM dbo.StudentNotifications WITH(UPDLOCK,HOLDLOCK)
                WHERE StudentId=@studentId AND Kind=@kind AND EntityId=@entityId);
            """, new { studentId, kind, entityId }, tx);
    private static void ValidateFinePage(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(page));
    }
    private static async Task<int?> FineReadScopeAsync(DbConnection db, DbTransaction tx, UserSession actor)
    {
        if (StudentAccountPolicy.IsStudentRole(actor.RoleName)) return await OwnStudentAsync(db, tx, actor);
        await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnView);
        return null;
    }
    public async Task<FineCalculation> QuoteFineAsync(int borrowId)
    {
        var actor = Actor;
        await using var db = FineFactory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var own = await FineReadScopeAsync(db, tx, actor);
        var loan = await ReadFineLoanAsync(db, tx, borrowId, own);
        var result = loan.Calculate(await TodayAsync(db, tx));
        await tx.CommitAsync(); return result;
    }
    public async Task<IReadOnlyList<FineRow>> GetFinesAsync(int? studentId = null, int page = 1, int pageSize = 25)
    {
        ValidateFinePage(page, pageSize);
        var actor = Actor;
        await using var db = FineFactory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var own = await FineReadScopeAsync(db, tx, actor);
        if (own.HasValue && studentId.HasValue && own != studentId) throw new UnauthorizedAccessException("Student scope required.");
        int? scope = own ?? studentId;
        var rows = (await db.QueryAsync<FineRow>("""
            SELECT f.FineId,f.BorrowId,l.StudentId,s.StudentNo,b.Title,l.FineDailyRate DailyRate,l.FineGraceDays GraceDays,l.FineCap Cap,
                f.ChargeableDays,f.Amount,f.AssessedAt,
                COALESCE((SELECT SUM(e.Amount) FROM dbo.FineLedgerEntries e WHERE e.FineId=f.FineId AND e.Kind=N'Payment'),0) Paid,
                COALESCE((SELECT SUM(e.Amount) FROM dbo.FineLedgerEntries e WHERE e.FineId=f.FineId AND e.Kind=N'Waiver'),0) Waived
            FROM dbo.FineAssessments f JOIN dbo.BorrowReturns l ON l.BorrowId=f.BorrowId
            JOIN dbo.Students s ON s.StudentId=l.StudentId JOIN dbo.Books b ON b.BookId=l.BookId
            WHERE (@scope IS NULL OR l.StudentId=@scope) ORDER BY f.FineId DESC OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
            """, new { scope, offset = (page - 1) * pageSize, pageSize }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }
    public async Task<IReadOnlyList<FineLedgerRow>> GetFineLedgerAsync(int fineId)
    {
        var actor = Actor;
        await using var db = FineFactory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var own = await FineReadScopeAsync(db, tx, actor);
        if (await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM dbo.FineAssessments f JOIN dbo.BorrowReturns l ON l.BorrowId=f.BorrowId
            WHERE f.FineId=@fineId AND (@own IS NULL OR l.StudentId=@own);
            """, new { fineId, own }, tx) != 1) throw new InvalidOperationException("Fine unavailable.");
        var rows = (await db.QueryAsync<FineLedgerRow>("""
            SELECT EntryId,FineId,OperationId,Kind,Amount,
              CASE WHEN @own IS NULL THEN Reason ELSE N'' END Reason,
              CASE WHEN @own IS NULL THEN ActorUserId ELSE 0 END ActorUserId,CreatedAt
            FROM dbo.FineLedgerEntries WHERE FineId=@fineId ORDER BY EntryId DESC;
            """, new { fineId, own }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }
    private sealed class FineIdentity { public int StudentId { get; set; } public decimal Amount { get; set; } }
    public async Task<int> RecordFineEntryAsync(FineEntryInput input)
    {
        string reason = FinePolicy.ValidateEntry(input);
        string kind = input.Kind.ToString();
        var actor = Actor;
        var permission = input.Kind == FineEntryKind.Payment ? RolePermission.BorrowReturnRecordPayment : RolePermission.BorrowReturnWaiveFine;
        await using var db = FineFactory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        await AuthorizeAsync(db, tx, actor, permission);
        int? student = await db.QuerySingleOrDefaultAsync<int?>("""
            SELECT l.StudentId FROM dbo.FineAssessments f WITH(READCOMMITTEDLOCK) JOIN dbo.BorrowReturns l WITH(READCOMMITTEDLOCK) ON l.BorrowId=f.BorrowId
            WHERE f.FineId=@FineId;
            """, input, tx);
        if (student is null) throw new InvalidOperationException("Fine unavailable.");
        await LockStudentAsync(db, tx, student.Value, false);
        var fine = await db.QuerySingleOrDefaultAsync<FineIdentity>("""
            SELECT l.StudentId,f.Amount FROM dbo.FineAssessments f WITH(UPDLOCK,HOLDLOCK) JOIN dbo.BorrowReturns l ON l.BorrowId=f.BorrowId WHERE f.FineId=@FineId;
            """, input, tx) ?? throw new InvalidOperationException("Fine unavailable.");
        var previous = await db.QuerySingleOrDefaultAsync<FineLedgerRow>("""
            SELECT EntryId,FineId,OperationId,Kind,Amount,Reason,ActorUserId,CreatedAt FROM dbo.FineLedgerEntries WITH(UPDLOCK,HOLDLOCK) WHERE OperationId=@OperationId;
            """, input, tx);
        if (previous is not null)
        {
            if (previous.FineId != input.FineId || previous.Kind != kind || previous.Amount != input.Amount || previous.Reason != reason || previous.ActorUserId != actor.UserId)
                throw new InvalidOperationException("Operation identifier has already been used.");
            await tx.CommitAsync(); return previous.EntryId;
        }
        decimal applied = await db.ExecuteScalarAsync<decimal>("SELECT COALESCE(SUM(Amount),0) FROM dbo.FineLedgerEntries WITH(UPDLOCK,HOLDLOCK) WHERE FineId=@FineId", input, tx);
        if (input.Amount > fine.Amount - applied) throw new InvalidOperationException("Amount exceeds the outstanding balance.");
        int id = await db.QuerySingleAsync<int>("""
            INSERT dbo.FineLedgerEntries(FineId,OperationId,Kind,Amount,Reason,ActorUserId) OUTPUT INSERTED.EntryId
            VALUES(@FineId,@OperationId,@kind,@Amount,@reason,@UserId);
            """, new { input.FineId, input.OperationId, kind, input.Amount, reason, actor.UserId }, tx);
        var action = input.Kind == FineEntryKind.Payment ? AuditAction.FinePayment : AuditAction.FineWaiver;
        await AuditWriter.WriteAsync(db, tx, actor, new(AuditModule.Circulation, action, id));
        await NotifyAsync(db, tx, fine.StudentId, action.ToString(), id);
        await tx.CommitAsync(); return id;
    }
    public async Task<IReadOnlyList<StudentNotificationRow>> GetNotificationsAsync(int page = 1, int pageSize = 25)
    {
        ValidateFinePage(page, pageSize);
        var actor = Actor;
        await using var db = FineFactory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int own = await OwnStudentAsync(db, tx, actor);
        var rows = (await db.QueryAsync<StudentNotificationRow>("""
            SELECT NotificationId,Kind,EntityId,CreatedAt,ReadAt,DeadlineDate FROM dbo.StudentNotifications WHERE StudentId=@own
            ORDER BY NotificationId DESC OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;
            """, new { own, offset = (page - 1) * pageSize, pageSize }, tx)).ToList();
        await tx.CommitAsync(); return rows;
    }
    public async Task<int> GetUnreadNotificationCountAsync()
    {
        var actor = Actor;
        await using var db = FineFactory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int own = await OwnStudentAsync(db, tx, actor);
        int count = await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.StudentNotifications WHERE StudentId=@own AND ReadAt IS NULL", new { own }, tx);
        await tx.CommitAsync(); return count;
    }
    public Task MarkNotificationReadAsync(int notificationId) => MarkReadAsync(notificationId);
    public Task MarkAllNotificationsReadAsync() => MarkReadAsync(null);
    private async Task MarkReadAsync(int? notificationId)
    {
        var actor = Actor;
        await using var db = FineFactory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        int own = await OwnStudentAsync(db, tx, actor);
        if (notificationId.HasValue && await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.StudentNotifications WHERE StudentId=@own AND NotificationId=@notificationId", new { own, notificationId }, tx) != 1)
            throw new InvalidOperationException("Notification unavailable.");
        await db.ExecuteAsync("UPDATE dbo.StudentNotifications SET ReadAt=SYSUTCDATETIME() WHERE StudentId=@own AND (@notificationId IS NULL OR NotificationId=@notificationId) AND ReadAt IS NULL", new { own, notificationId }, tx);
        await tx.CommitAsync();
    }

    // A bounded pass, callable only by staff with live Borrow and View grants.
    // Expiration and allocation are separate transactions: a failed allocation never undoes an expiry.
    public async Task<CirculationMaintenanceResult> RunMaintenanceAsync(bool? allocate = null, int batchSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(batchSize));
        var actor = Actor;
        void CheckSession()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (session.Current != actor) throw new UnauthorizedAccessException("Maintenance session changed.");
        }
        CheckSession();
        int[] expiredIds;
        bool autoAllocate;
        await using (var db = factory.CreateConnection())
        {
            await db.OpenAsync(cancellationToken);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnManageRequests);
            string? setting = await db.QuerySingleOrDefaultAsync<string>(
                "SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'AutoAllocateReservations'", transaction: tx);
            autoAllocate = allocate ?? (setting == "1");
            expiredIds = (await db.QueryAsync<int>("""
                SELECT TOP (@batchSize) RequestId FROM dbo.BookRequests
                WHERE (Status=N'Pending' AND PendingUntil<=SYSUTCDATETIME())
                   OR (Status=N'Ready' AND PickupUntil<=SYSUTCDATETIME())
                ORDER BY CASE WHEN Status=N'Ready' THEN 0 ELSE 1 END,RequestId;
                """, new { batchSize }, tx)).ToArray();
            await tx.CommitAsync(cancellationToken);
        }
        int expired = 0, allocated = 0, deferred = 0;
        foreach (int id in expiredIds)
        {
            CheckSession();
            try { await ExpireRequestAsync(id); expired++; }
            catch (InvalidOperationException) { deferred++; }
        }
        if (autoAllocate)
        {
            // Find eligible queue heads, not arbitrary pending rows. Approval rechecks all rules
            // and the FIFO head under its own locks, so concurrent passes cannot reserve twice.
            int[] heads;
            CheckSession();
            await using (var db = factory.CreateConnection())
            {
                await db.OpenAsync(cancellationToken);
                await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnManageRequests);
                int maxLoans = await RequestSettingAsync(db, tx, "MaxActiveLoans", 1000);
                DateTime today = await TodayAsync(db, tx);
                bool blockFines = await ReadFineBlockAsync(db, tx);
                bool blockOverdue = await ReadOverdueBlockAsync(db, tx);
                // One head per book per pass. Subsequent passes can allocate additional copies.
                heads = (await db.QueryAsync<int>("""
                    WITH Eligible AS (
                        SELECT r.RequestId,r.BookId,r.SubmittedAt,
                            ROW_NUMBER() OVER(PARTITION BY r.BookId ORDER BY r.SubmittedAt,r.RequestId) AS QueueRank
                        FROM dbo.BookRequests r JOIN dbo.Students s ON s.StudentId=r.StudentId
                        JOIN dbo.Books b ON b.BookId=r.BookId JOIN dbo.BookStatuses bs ON bs.StatusId=b.StatusId
                        WHERE r.Status=N'Pending' AND r.PendingUntil>SYSUTCDATETIME() AND s.IsActive=1
                          AND b.IsActive=1 AND b.AvailableCopies>0
                          AND ((b.InventoryInitialized=0 AND bs.IsActive=1 AND bs.IsBorrowable=1) OR EXISTS(
                              SELECT 1 FROM dbo.BookCopies c JOIN dbo.BookStatuses cs ON cs.StatusId=c.ConditionStatusId
                              WHERE c.BookId=b.BookId AND c.State=N'Available' AND c.Eligibility=N'Standard' AND cs.IsActive=1 AND cs.IsBorrowable=1))
                          AND EXISTS(SELECT 1 FROM dbo.Users u JOIN dbo.Roles role ON role.RoleId=u.RoleId
                              WHERE u.StudentId=s.StudentId AND u.IsActive=1 AND u.MustChangePassword=0
                                AND role.Name=N'Borrower' AND role.IsSystem=1 AND role.IsActive=1 AND u.IsSystemOwner=0)
                          AND NOT EXISTS(SELECT 1 FROM dbo.BorrowReturns l WHERE l.StudentId=s.StudentId AND l.Status=N'Borrowed'
                              AND (l.BookId=r.BookId OR (@blockOverdue=1 AND l.DueDate<@today)))
                          AND (SELECT COUNT(*) FROM dbo.BorrowReturns l WHERE l.StudentId=s.StudentId AND l.Status=N'Borrowed')<@maxLoans
                          AND (@blockFines=0 OR NOT EXISTS(SELECT 1 FROM dbo.FineAssessments f
                              JOIN dbo.BorrowReturns fl ON fl.BorrowId=f.BorrowId WHERE fl.StudentId=s.StudentId
                              AND f.Amount>COALESCE((SELECT SUM(e.Amount) FROM dbo.FineLedgerEntries e WHERE e.FineId=f.FineId),0)))
                    )
                    SELECT TOP (@batchSize) RequestId FROM Eligible WHERE QueueRank=1 ORDER BY SubmittedAt,RequestId;
                    """, new { batchSize, maxLoans, today, blockFines, blockOverdue }, tx)).ToArray();
                await tx.CommitAsync(cancellationToken);
            }
            foreach (int id in heads)
            {
                CheckSession();
                try { await ApproveRequestAsync(id); allocated++; }
                catch (InvalidOperationException) { deferred++; }
            }
        }
        CheckSession();
        int reminders;
        await using (var db = factory.CreateConnection())
        {
            await db.OpenAsync(cancellationToken);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await AuthorizeAsync(db, tx, actor, RolePermission.BorrowReturnManageRequests);
            DateTime today = await TodayAsync(db, tx);
            // One due-soon and one overdue notification per actual due date (including after renewal).
            // Fixed provisional reminder windows: two calendar days for loans, 24 hours for pickup.
            reminders = await db.ExecuteAsync("""
                WITH Candidates AS (
                    SELECT l.StudentId,CASE WHEN l.DueDate<@today THEN N'LoanOverdue' ELSE N'LoanDueSoon' END Kind,
                        l.BorrowId EntityId,l.DueDate DeadlineDate
                    FROM dbo.BorrowReturns l WHERE l.Status=N'Borrowed' AND l.DueDate<=DATEADD(day,2,@today)
                    UNION ALL
                    SELECT r.StudentId,N'PickupDueSoon',r.RequestId,CONVERT(date,DATEADD(hour,8,r.PickupUntil))
                    FROM dbo.BookRequests r WHERE r.Status=N'Ready' AND r.PickupUntil>SYSUTCDATETIME()
                        AND r.PickupUntil<=DATEADD(hour,24,SYSUTCDATETIME())
                )
                INSERT dbo.StudentNotifications(StudentId,Kind,EntityId,DeadlineDate)
                SELECT TOP (@batchSize) c.StudentId,c.Kind,c.EntityId,c.DeadlineDate FROM Candidates c
                WHERE EXISTS(SELECT 1 FROM dbo.Students s JOIN dbo.Users u ON u.StudentId=s.StudentId
                    JOIN dbo.Roles r ON r.RoleId=u.RoleId WHERE s.StudentId=c.StudentId AND s.IsActive=1
                    AND u.IsActive=1 AND u.MustChangePassword=0 AND u.IsSystemOwner=0
                    AND r.Name=N'Borrower' AND r.IsSystem=1 AND r.IsActive=1)
                AND NOT EXISTS(SELECT 1 FROM dbo.StudentNotifications n WITH(UPDLOCK,HOLDLOCK)
                    WHERE n.StudentId=c.StudentId AND n.Kind=c.Kind AND n.EntityId=c.EntityId AND n.DeadlineDate=c.DeadlineDate)
                ORDER BY c.DeadlineDate,c.StudentId,c.Kind,c.EntityId;
                """, new { today, batchSize }, tx);
            await tx.CommitAsync(cancellationToken);
        }
        return new(expired, allocated, reminders, deferred);
    }
}
