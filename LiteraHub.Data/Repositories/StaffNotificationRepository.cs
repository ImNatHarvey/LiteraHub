using System.Data;
using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;
using LiteraHub.Core.Models;

namespace LiteraHub.Data.Repositories;

public sealed class StaffNoticeRow
{
    public long NotificationId { get; set; }
    public string Kind { get; set; } = "";
    public int EntityId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
}
public sealed class StaffNoticeGroup
{
    public string Kind { get; set; } = "";
    public int ActiveCount { get; set; }
    public int UnreadCount { get; set; }
    public long ThroughId { get; set; }
}
public sealed record StaffNoticePage(IReadOnlyList<StaffNoticeRow> Rows, int Total, int Unread, int Read, int Active, long ThroughId, int Page);

// Each observed alert episode belongs to one staff recipient. Re-reading never resolves the source record.
public sealed class StaffNotificationRepository(IDbConnectionFactory factory, ISessionContext session)
{
    private UserSession Actor => session.Current ?? throw new UnauthorizedAccessException("Staff session required.");
    private const string Scope = "(@books=1 AND Kind=N'low-stock' OR @loans=1 AND Kind IN(N'overdue',N'due-today',N'pending-requests',N'pending-renewals'))";
    private async Task<(bool books,bool loans)> AuthorizeAsync(DbConnection db, DbTransaction tx, UserSession actor)
    {
        if(actor.StudentId.HasValue || StudentAccountPolicy.IsStudentRole(actor.RoleName) || !StudentAccountPolicy.IsValidIdentity(actor.RoleName,actor.StudentId)) throw new UnauthorizedAccessException("Staff session required.");
        var role=await db.QuerySingleOrDefaultAsync<int?>("""
            SELECT r.RoleId FROM dbo.Users u WITH(UPDLOCK,HOLDLOCK) JOIN dbo.Roles r WITH(HOLDLOCK) ON r.RoleId=u.RoleId
            WHERE u.UserId=@UserId AND u.SessionVersion=@SessionVersion AND u.StudentId IS NULL AND u.IsActive=1 AND u.MustChangePassword=0 AND r.IsActive=1 AND r.Name=@RoleName AND r.Name NOT IN(N'Borrower',N'Student');
            """,actor,tx);
        if(role is null || session.Current!=actor) throw new UnauthorizedAccessException("Staff session unavailable.");
        var keys=(await db.QueryAsync<string>("SELECT PermissionKey FROM dbo.RolePermissions WITH(HOLDLOCK) WHERE RoleId=@role",new{role},tx)).ToHashSet(StringComparer.Ordinal);
        return (keys.Contains(nameof(RolePermission.BooksView)),keys.Contains(nameof(RolePermission.BorrowReturnView)));
    }
    private const string SynchronizeSql="""
        CREATE TABLE #CurrentStaffAlerts(Kind nvarchar(32) NOT NULL, EntityId int NOT NULL, PRIMARY KEY(Kind,EntityId));
        DECLARE @today date=CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()));
        IF @loans=1 BEGIN
            INSERT #CurrentStaffAlerts SELECT N'overdue',BorrowId FROM dbo.BorrowReturns WHERE Status=N'Borrowed' AND DueDate<@today;
            INSERT #CurrentStaffAlerts SELECT N'due-today',BorrowId FROM dbo.BorrowReturns WHERE Status=N'Borrowed' AND DueDate=@today;
            INSERT #CurrentStaffAlerts SELECT N'pending-requests',RequestId FROM dbo.BookRequests WHERE Status=N'Pending';
            INSERT #CurrentStaffAlerts SELECT N'pending-renewals',RenewalId FROM dbo.LoanRenewals WHERE Status=N'Pending';
        END;
        IF @books=1 INSERT #CurrentStaffAlerts SELECT N'low-stock',b.BookId FROM dbo.Books b JOIN dbo.BookStatuses s ON s.StatusId=b.StatusId
            WHERE b.IsActive=1 AND CASE WHEN b.InventoryInitialized=0 AND (s.IsActive=0 OR s.IsBorrowable=0) THEN 0 ELSE b.AvailableCopies END<=2;
        UPDATE n SET ResolvedAt=SYSUTCDATETIME() FROM dbo.StaffNotifications n
            WHERE n.UserId=@userId AND n.ResolvedAt IS NULL AND
            ((@books=1 AND n.Kind=N'low-stock') OR (@loans=1 AND n.Kind IN(N'overdue',N'due-today',N'pending-requests',N'pending-renewals')))
            AND NOT EXISTS(SELECT 1 FROM #CurrentStaffAlerts c WHERE c.Kind=n.Kind AND c.EntityId=n.EntityId);
        INSERT dbo.StaffNotifications(UserId,Kind,EntityId)
            SELECT @userId,c.Kind,c.EntityId FROM #CurrentStaffAlerts c WHERE NOT EXISTS
            (SELECT 1 FROM dbo.StaffNotifications n WHERE n.UserId=@userId AND n.Kind=c.Kind AND n.EntityId=c.EntityId AND n.ResolvedAt IS NULL);
        DROP TABLE #CurrentStaffAlerts;
        """;
    private async Task<T> RunAsync<T>(bool sync, Func<DbConnection,DbTransaction,int,bool,bool,Task<T>> operation)
    {
        var actor=Actor;
        await using var db=factory.CreateConnection(); await db.OpenAsync();
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.Serializable);
        var (books,loans)=await AuthorizeAsync(db,tx,actor);
        if(sync) await db.ExecuteAsync(SynchronizeSql,new{userId=actor.UserId,books,loans},tx);
        var result=await operation(db,tx,actor.UserId,books,loans);
        if(session.Current!=actor) throw new UnauthorizedAccessException("Session changed.");
        await tx.CommitAsync(); return result;
    }
    public Task<IReadOnlyList<StaffNoticeGroup>> GetGroupsAsync()=>RunAsync<IReadOnlyList<StaffNoticeGroup>>(true,async(db,tx,userId,books,loans)=>
        (await db.QueryAsync<StaffNoticeGroup>($"""
        SELECT Kind,COUNT(CASE WHEN ResolvedAt IS NULL THEN 1 END) ActiveCount,COUNT(CASE WHEN ReadAt IS NULL THEN 1 END) UnreadCount,MAX(NotificationId) ThroughId
        FROM dbo.StaffNotifications WHERE UserId=@userId AND {Scope} GROUP BY Kind
        HAVING COUNT(CASE WHEN ResolvedAt IS NULL OR ReadAt IS NULL THEN 1 END)>0 ORDER BY Kind;
        """,new{userId,books,loans},tx)).ToArray());
    public Task MarkReadAsync(long throughId,string? kind=null,long? exactId=null)=>RunAsync(false,async(db,tx,userId,books,loans)=>
        await db.ExecuteAsync($"""
        UPDATE dbo.StaffNotifications SET ReadAt=SYSUTCDATETIME() WHERE UserId=@userId AND {Scope} AND ReadAt IS NULL
        AND NotificationId<=@throughId AND (@kind IS NULL OR Kind=@kind) AND (@exactId IS NULL OR NotificationId=@exactId);
        """,new{userId,books,loans,throughId,kind,exactId},tx));
    public Task<StaffNoticePage> GetPageAsync(string search="",string status="All",bool oldest=false,int page=1,int pageSize=10)
    {
        if(page<1 || pageSize is <1 or >100 || status is not ("All" or "Read" or "Unread")) throw new ArgumentException("Invalid notification filter.");
        return RunAsync(true,async(db,tx,userId,books,loans)=>{
            string where=$"UserId=@userId AND {Scope}";
            var args=new DynamicParameters(new{userId,books,loans,search=search.Trim(),status,pageSize});
            var totalScope=await db.QuerySingleAsync<NoticeTotals>($"SELECT COUNT(*) Total,COUNT(CASE WHEN ReadAt IS NULL THEN 1 END) Unread,COUNT(CASE WHEN ResolvedAt IS NULL THEN 1 END) Active,COALESCE(MAX(NotificationId),0) ThroughId FROM dbo.StaffNotifications WHERE {where}",args,tx);
            where+=" AND (@status=N'All' OR (@status=N'Read' AND ReadAt IS NOT NULL) OR (@status=N'Unread' AND ReadAt IS NULL)) AND (@search=N'' OR CHARINDEX(@search,CONCAT(REPLACE(Kind,N'-',N' '),N' ',EntityId,N' ',NotificationId))>0)";
            int total=await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM dbo.StaffNotifications WHERE {where}",args,tx);
            int actualPage=Math.Min(page,Math.Max(1,(total+pageSize-1)/pageSize)); args.Add("offset",(long)(actualPage-1)*pageSize);
            var rows=(await db.QueryAsync<StaffNoticeRow>($"SELECT NotificationId,Kind,EntityId,CreatedAt,ReadAt,ResolvedAt FROM dbo.StaffNotifications WHERE {where} ORDER BY NotificationId {(oldest?"ASC":"DESC")} OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY",args,tx)).ToArray();
            return new StaffNoticePage(rows,total,totalScope.Unread,totalScope.Total-totalScope.Unread,totalScope.Active,totalScope.ThroughId,actualPage);
        });
    }
    private sealed class NoticeTotals { public int Total {get;set;} public int Unread {get;set;} public int Active {get;set;} public long ThroughId {get;set;} }
    public static string Label(string kind)=>kind switch {"low-stock"=>"Low Stock Titles","overdue"=>"Overdue Loans","due-today"=>"Due Today","pending-requests"=>"Pending Requests","pending-renewals"=>"Pending Renewals",_=>"Library Alert"};
}
