using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Security;

namespace LiteraHub.Data.Repositories;

public sealed record ActivityQuery(string Search = "", string? Module = null, string? Action = null,
    string? Outcome = null, DateTime? From = null, DateTime? To = null, bool OldestFirst = false, int Page = 1, int PageSize = 10);
public sealed class ActivityRow
{
    public long AuditId { get; set; }
    public string Source { get; set; } = "";
    public int? ActorUserId { get; set; }
    public string? ActorUsername { get; set; }
    public string? ActorRole { get; set; }
    public string Module { get; set; } = "";
    public string Action { get; set; } = "";
    public int? EntityId { get; set; }
    public string Outcome { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime LocalTime => DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc).ToLocalTime();
}
public sealed class ActivityTotals
{
    public long Total { get; set; }
    public long Success { get; set; }
    public long Failed { get; set; }
    public long Denied { get; set; }
}
public sealed record ActivityResult(IReadOnlyList<ActivityRow> Rows, ActivityTotals Totals, string[] Modules, string[] Actions, int Page);

public sealed class ActivityLogRepository(IDbConnectionFactory factory, ISessionContext session)
{
    // Source-specific IDs are not globally unique. Legacy sources have no actor snapshots.
    private const string Events = """
        ;WITH Events AS (
          SELECT AuditId, N'Activity' AS Source, ActorUserId, ActorUsername, ActorRole, Module, Action, EntityId, Outcome, Description, CreatedAt FROM dbo.ActivityAudit
          UNION ALL
          SELECT AuditId, N'Recovery', ActorUserId, NULL, NULL, N'Authentication', EventType, UserId,
            CASE WHEN EventType IN(N'UnlockSucceeded',N'RecoverySucceeded') THEN N'Success' WHEN EventType IN(N'UnlockDenied',N'RecoveryDenied') THEN N'Denied' ELSE N'Unknown' END, CONCAT(N'Recovery: ', EventType), CreatedAt FROM dbo.RecoveryAudit
          UNION ALL
          SELECT AuditId, N'Owner authorization', ActorUserId, NULL, NULL, N'Authorization', RequestedAction, TargetUserId,
            CASE WHEN Outcome=N'Approved' THEN N'Success' WHEN Outcome IN(N'Denied',N'Locked') THEN N'Denied' ELSE N'Unknown' END,
            CONCAT(N'Owner authorization: ', Outcome), CreatedAt FROM dbo.OwnerAuthorizationAudit
        )
        """;
    private const string Filter = """
        WHERE (@Module IS NULL OR Module=@Module) AND (@Action IS NULL OR Action=@Action)
          AND (@Outcome IS NULL OR Outcome=@Outcome)
          AND (@StartUtc IS NULL OR CreatedAt>=@StartUtc) AND (@EndUtc IS NULL OR CreatedAt<@EndUtc)
          AND (@Search=N'' OR CHARINDEX(@Search, CONCAT(Source,N' ',AuditId,N' ',ActorUserId,N' ',ActorUsername,N' ',ActorRole,N' ',Module,N' ',Action,N' ',EntityId,N' ',Outcome))>0)
        """;
    public async Task<ActivityResult> QueryAsync(ActivityQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.From?.Date > query.To?.Date || query.To?.Date == DateTime.MaxValue.Date || query.PageSize is < 1 or > 100 || query.Page < 1)
            throw new ArgumentException("Invalid activity filter.");
        var actor = session.Current ?? throw new RolePermissionDeniedException(RolePermission.ActivityLogView);
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        await DelegationGuard.LoadAsync(db, tx, actor, RolePermission.ActivityLogView, RolePermission.ActivityLogView);
        if(await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE UserId=@UserId AND SessionVersion=@SessionVersion",actor,tx)!=1)
            throw new RolePermissionDeniedException(RolePermission.ActivityLogView);
        var args = new DynamicParameters(new { query.Module, query.Action, query.Outcome, Search=query.Search.Trim(), StartUtc=query.From?.Date.ToUniversalTime(), EndUtc=query.To?.Date.AddDays(1).ToUniversalTime(), query.PageSize });
        var totals=await db.QuerySingleAsync<ActivityTotals>(Events+" SELECT COUNT_BIG(*) Total, COUNT_BIG(CASE WHEN Outcome=N'Success' THEN 1 END) Success, COUNT_BIG(CASE WHEN Outcome=N'Failed' THEN 1 END) Failed, COUNT_BIG(CASE WHEN Outcome=N'Denied' THEN 1 END) Denied FROM Events "+Filter,args,tx);
        int page=(int)Math.Min(query.Page,Math.Max(1,(totals.Total+query.PageSize-1)/query.PageSize));
        args.Add("Offset",(long)(page-1)*query.PageSize);
        string direction=query.OldestFirst?"ASC":"DESC";
        var rows=(await db.QueryAsync<ActivityRow>(Events+" SELECT * FROM Events "+Filter+$" ORDER BY CreatedAt {direction}, Source, AuditId {direction} OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY",args,tx)).ToArray();
        var modules=(await db.QueryAsync<string>(Events+" SELECT DISTINCT Module FROM Events ORDER BY Module",transaction:tx)).ToArray();
        var actions=(await db.QueryAsync<string>(Events+" SELECT DISTINCT Action FROM Events ORDER BY Action",transaction:tx)).ToArray();
        await tx.CommitAsync(); return new(rows,totals,modules,actions,page);
    }
}
