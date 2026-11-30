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

public sealed class CirculationPermissionSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task RequestAndRenewalPermissionsAreIndependentAndRequireView()
    {
        string database = "LiteraHub_F76_" + Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions { Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database }, hasher, (_, _) => true);
        bool passed = false;
        try
        {
            Assert.Contains(26, boot.AppliedVersions);
            var factory = new Factory(boot.ConnectionString);
            await using (var db = factory.CreateConnection())
            {
                await db.OpenAsync();
                Assert.Equal(0, await db.ExecuteScalarAsync<int>("""
                    SELECT COUNT(*) FROM dbo.RolePermissions b JOIN dbo.RolePermissions v ON v.RoleId=b.RoleId AND v.PermissionKey=N'BorrowReturnView'
                    WHERE b.PermissionKey=N'BorrowReturnBorrow' AND EXISTS(SELECT 1 FROM dbo.Roles r WHERE r.RoleId=b.RoleId AND r.Name NOT IN(N'Borrower',N'Student'))
                    AND (NOT EXISTS(SELECT 1 FROM dbo.RolePermissions p WHERE p.RoleId=b.RoleId AND p.PermissionKey=N'BorrowReturnManageRequests')
                      OR NOT EXISTS(SELECT 1 FROM dbo.RolePermissions p WHERE p.RoleId=b.RoleId AND p.PermissionKey=N'BorrowReturnReviewRenewals'));
                    """));
                int role = await db.QuerySingleAsync<int>("INSERT dbo.Roles(Name,IsSystem,IsActive) OUTPUT INSERTED.RoleId VALUES(N'Fixture Circulation',0,1);");
                int user = await db.QuerySingleAsync<int>("INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword) OUTPUT INSERTED.UserId VALUES(N'fixture.circ',@hash,@role,0);", new { hash=hasher.Hash("FixturePassword123"), role });
                long version = await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user", new { user });
                var session = new SessionContext();
                session.SignIn(new UserSession(user,"fixture.circ","Fixture Circulation",null) { SessionVersion=version });
                var repo = new CirculationRepository(factory,session);
                var permissions = new PermissionService(session,new RoleRepository(factory));
                async Task Grant(RolePermission permission) => await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,@key)",new {role,key=permission.ToString()});
                await Grant(RolePermission.BorrowReturnView);
                await Grant(RolePermission.BorrowReturnBorrow);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.ApproveRequestAsync(int.MaxValue));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.PickupAsync(int.MaxValue));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.CancelRequestAsync(int.MaxValue));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.RejectRequestAsync(int.MaxValue));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.ExpireRequestAsync(int.MaxValue));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.ReviewRenewalAsync(int.MaxValue,true));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.RunMaintenanceAsync());
                await Grant(RolePermission.BorrowReturnManageRequests);
                Assert.True(permissions.Can(RolePermission.BorrowReturnManageRequests));
                Assert.False(permissions.Can(RolePermission.BorrowReturnReviewRenewals));
                // Nonexistent IDs prove authorization was passed without changing records.
                await Assert.ThrowsAsync<InvalidOperationException>(()=>repo.ApproveRequestAsync(int.MaxValue));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.ReviewRenewalAsync(int.MaxValue,false));
                await Grant(RolePermission.BorrowReturnReviewRenewals);
                Assert.True(permissions.Can(RolePermission.BorrowReturnReviewRenewals));
                await Assert.ThrowsAsync<InvalidOperationException>(()=>repo.ReviewRenewalAsync(int.MaxValue,false));
                await db.ExecuteAsync("DELETE dbo.RolePermissions WHERE RoleId=@role AND PermissionKey=N'BorrowReturnView'",new {role});
                Assert.False(permissions.Can(RolePermission.BorrowReturnManageRequests));
                Assert.False(permissions.Can(RolePermission.BorrowReturnReviewRenewals));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.ApproveRequestAsync(int.MaxValue));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>repo.ReviewRenewalAsync(int.MaxValue,true));
            }
            passed = true;
        }
        finally
        {
            if (passed)
            {
                using var pooled = new SqlConnection(boot.ConnectionString); SqlConnection.ClearPool(pooled);
                await using var master = new SqlConnection(new SqlConnectionStringBuilder(boot.ConnectionString) { InitialCatalog="master" }.ConnectionString);
                await master.OpenAsync();
                await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
            }
        }
    }
}
