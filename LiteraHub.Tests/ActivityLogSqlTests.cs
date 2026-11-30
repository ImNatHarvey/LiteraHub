using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Security;
using LiteraHub.Core.Settings;
using LiteraHub.Data.Bootstrap;
using LiteraHub.Data.Repositories;
using LiteraHub.Services.Security;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace LiteraHub.Tests;

public sealed class ActivityLogSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task ActivitySourcesPaginationAndAuthorizationArePreserved()
    {
        string database = "LiteraHub_F83_Audit_" + Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions
        {
            Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database
        }, hasher, (_, _) => true);
        bool passed = false;
        try
        {
            Assert.Contains(27, boot.AppliedVersions);
            var factory = new Factory(boot.ConnectionString);
            await using (var db = factory.CreateConnection())
            {
                await db.OpenAsync();
                int owner=await db.QuerySingleAsync<int>("UPDATE dbo.Users SET MustChangePassword=0 OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;");
                long ownerVersion=await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@owner",new{owner});
                var ownerSession=new SessionContext();ownerSession.SignIn(new UserSession(owner,"admin","Admin",null){SessionVersion=ownerVersion});
                var log=new ActivityLogRepository(factory,ownerSession);
                await db.ExecuteAsync("INSERT dbo.ActivityAudit(ActorUserId,ActorUsername,ActorRole,Module,Action,EntityId,Outcome,Description) VALUES(@owner,N'fixture-snapshot',N'Admin',N'Books',N'Created',123,N'Success',N'Books: Created'); INSERT dbo.RecoveryAudit(UserId,EventType) VALUES(@owner,N'RecoveryDenied'); INSERT dbo.OwnerAuthorizationAudit(ActorUserId,TargetUserId,OwnerUserId,RequestedAction,Outcome) VALUES(@owner,@owner,@owner,N'FixtureAction',N'Approved');",new{owner});
                var row=Assert.Single((await log.QueryAsync(new(Search:"fixture-snapshot"))).Rows);
                Assert.Equal("fixture-snapshot",row.ActorUsername);
                var recovery=Assert.Single((await log.QueryAsync(new(Action:"RecoveryDenied"))).Rows);
                Assert.Null(recovery.ActorUsername);Assert.Equal("Denied",recovery.Outcome);
                var auth=Assert.Single((await log.QueryAsync(new(Action:"FixtureAction"))).Rows);
                Assert.Equal("Owner authorization",auth.Source);Assert.Equal("Success",auth.Outcome);
                var first=await log.QueryAsync(new(PageSize:1));var second=await log.QueryAsync(new(Page:2,PageSize:1));
                Assert.True(first.Totals.Total>=3);Assert.NotEqual((first.Rows[0].Source,first.Rows[0].AuditId),(second.Rows[0].Source,second.Rows[0].AuditId));
                int role=await db.QuerySingleAsync<int>("INSERT dbo.Roles(Name,IsSystem,IsActive) OUTPUT INSERTED.RoleId VALUES(N'Fixture Audit',0,1)");
                int user=await db.QuerySingleAsync<int>("INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword) OUTPUT INSERTED.UserId VALUES(N'fixture.audit',@hash,@role,0)",new{hash=hasher.Hash("FixturePassword123"),role});
                long version=await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user",new{user});
                var restricted=new SessionContext();restricted.SignIn(new UserSession(user,"fixture.audit","Fixture Audit",null){SessionVersion=version});
                var restrictedLog=new ActivityLogRepository(factory,restricted);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>restrictedLog.QueryAsync(new()));
                await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,N'ActivityLogView')",new{role});
                Assert.True((await restrictedLog.QueryAsync(new())).Totals.Total>=3);
                await db.ExecuteAsync("UPDATE dbo.Users SET SessionVersion=SessionVersion+1 WHERE UserId=@user",new{user});
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>restrictedLog.QueryAsync(new()));
            }
            passed=true;
        }
        finally
        {
            if(passed)
            {
                using var pooled=new SqlConnection(boot.ConnectionString);SqlConnection.ClearPool(pooled);
                await using var master=new SqlConnection(new SqlConnectionStringBuilder(boot.ConnectionString){InitialCatalog="master"}.ConnectionString);
                await master.OpenAsync();await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
            }
        }
    }
}
