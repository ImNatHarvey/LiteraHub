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

public sealed class CatalogReportSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task CatalogReportsPreserveMembershipsDistinctTotalsAndOutputAuthorization()
    {
        string database = "LiteraHub_F82_Reports_" + Guid.NewGuid().ToString("N");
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
                var books=new BookRepository(factory,ownerSession);
                int good=await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good'");
                int[] categoryIds=(await db.QueryAsync<int>("SELECT TOP(2) CategoryId FROM dbo.Categories WHERE IsActive=1 ORDER BY CategoryId")).ToArray();
                Assert.Equal(2,categoryIds.Length);
                int first=await db.QuerySingleAsync<int>("INSERT dbo.Authors(FirstName,LastName,Gender) OUTPUT INSERTED.AuthorId VALUES(N'Report',N'Alpha',N'Other');");
                int second=await db.QuerySingleAsync<int>("INSERT dbo.Authors(FirstName,LastName,Gender) OUTPUT INSERTED.AuthorId VALUES(N'Report',N'Beta',N'Other');");
                int book=await books.CreateAsync(new BookInput("9780000000082","Report Fixture Title",null,categoryIds[0],good,3,3,null,new[]{first,second},CategoryIds:categoryIds));
                var role=await db.QuerySingleAsync<int>("INSERT dbo.Roles(Name,IsSystem,IsActive) OUTPUT INSERTED.RoleId VALUES(N'Fixture Reports',0,1);");
                var user=await db.QuerySingleAsync<int>("INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword) OUTPUT INSERTED.UserId VALUES(N'fixture.reports',@hash,@role,0);",new{hash=hasher.Hash("FixturePassword123"),role});
                var version=await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user",new{user});
                var actor=new UserSession(user,"fixture.reports","Fixture Reports",null){SessionVersion=version};
                var session=new SessionContext();session.SignIn(actor);
                var reports=new ReportRepository(factory,session);
                async Task Grant(RolePermission permission)=>await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,@key)",new{role,key=permission.ToString()});
                async Task Revoke(RolePermission permission)=>await db.ExecuteAsync("DELETE dbo.RolePermissions WHERE RoleId=@role AND PermissionKey=@key",new{role,key=permission.ToString()});
                var query=new CatalogReportQuery(CatalogReportKind.AllBooks,"9780000000082");
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(query));
                await Grant(RolePermission.ReportsExport);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(query,ReportOutput.Pdf));
                await Revoke(RolePermission.ReportsExport);
                await Grant(RolePermission.ReportsView);
                // Reports-only role intentionally lacks BooksView.
                Assert.False(new PermissionService(session,new RoleRepository(factory)).Can(RolePermission.BooksView));
                var all=await reports.GenerateAsync(query);
                Assert.Equal(book,Assert.Single(all.Rows).BookId);
                Assert.Equal(1L,all.UniqueTitles); Assert.Equal(3L,all.TotalCopies); Assert.Equal(3L,all.AvailableCopies);
                var byCategory=await reports.GenerateAsync(query with { Kind=CatalogReportKind.ByCategory });
                Assert.Equal(2,byCategory.Rows.Count);Assert.Equal(1L,byCategory.UniqueTitles);Assert.Equal(3L,byCategory.TotalCopies);
                Assert.Single((await reports.GenerateAsync(byCategory.Query with { Group=byCategory.Rows[0].Group })).Rows);
                var byAuthor=await reports.GenerateAsync(query with {Kind=CatalogReportKind.ByAuthor});
                Assert.Equal(2,byAuthor.Rows.Count);Assert.Equal(1L,byAuthor.UniqueTitles);Assert.Equal(3L,byAuthor.TotalCopies);
                Assert.Equal("Good",Assert.Single((await reports.GenerateAsync(query with {Kind=CatalogReportKind.ByCondition})).Rows).Group);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(query,ReportOutput.Pdf));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(query,ReportOutput.Print));
                await Grant(RolePermission.ReportsExport);
                Assert.Single((await reports.GenerateAsync(query,ReportOutput.Pdf)).Rows);
                Assert.Single((await reports.GenerateAsync(query,ReportOutput.Print)).Rows);
                Assert.Equal(2,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE ActorUserId=@user AND Module=N'Reports' AND Action IN(N'ExportPrepared',N'PrintPrepared')",new{user}));
                Assert.True(await books.SetActiveAsync(book,false));
                Assert.Empty((await reports.GenerateAsync(query)).Rows);
                var archived=Assert.Single((await reports.GenerateAsync(query with {IncludeArchived=true})).Rows);
                Assert.False(archived.Active);Assert.Equal(0,archived.Available);
                await Revoke(RolePermission.ReportsView);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(query,ReportOutput.Pdf));
                await Grant(RolePermission.ReportsView);
                await db.ExecuteAsync("UPDATE dbo.Users SET SessionVersion=SessionVersion+1 WHERE UserId=@user",new{user});
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(query));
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
