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

public sealed class OperationalReportSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task OperationalReportsRespectModuleAccessDatesAndLedgerTotals()
    {
        string database = "LiteraHub_F82_Operations_" + Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions { Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database }, hasher, (_, _) => true);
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
                var students=new StudentRepository(factory,ownerSession);
                var circulation=new CirculationRepository(factory,ownerSession);
                int student=await students.CreateAsync(new StudentInput("STU-400000001","Report",null,"Fixture","1","Test Street","Test Municipality","Test Province","3000",new DateTime(2004,1,1),"Male","09170000000",null,"report@example.invalid"));
                int good=await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good'");
                int category=await db.QuerySingleAsync<int>("SELECT TOP(1) CategoryId FROM dbo.Categories WHERE IsActive=1 ORDER BY CategoryId");
                int author=await db.QuerySingleAsync<int>("INSERT dbo.Authors(FirstName,LastName,Gender) OUTPUT INSERTED.AuthorId VALUES(N'Report',N'Fixture',N'Other');");
                int book=await books.CreateAsync(new BookInput("9780000000082","Operational Fixture",null,category,good,3,3,null,new[]{author},CategoryIds:new[]{category}));
                await db.ExecuteAsync("UPDATE dbo.Settings SET SettingValue=N'2.50' WHERE SettingKey=N'FineDailyRate'; UPDATE dbo.Settings SET SettingValue=N'0' WHERE SettingKey=N'FineGraceDays'; UPDATE dbo.Settings SET SettingValue=N'100' WHERE SettingKey=N'FineCap'; UPDATE dbo.Settings SET SettingValue=N'0' WHERE SettingKey=N'FineBlockOutstanding';");
                DateTime today=await db.QuerySingleAsync<DateTime>("SELECT CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()));");
                int loan=await circulation.IssueAsync(new(student,book));
                await db.ExecuteAsync("UPDATE dbo.BorrowReturns SET BorrowDate=@borrow,DueDate=@due WHERE BorrowId=@loan",new{borrow=today.AddDays(-12),due=today.AddDays(-5),loan});
                var ownerReports=new ReportRepository(factory,ownerSession);
                var active=await ownerReports.GenerateAsync(new(CatalogReportKind.ActiveLoans,"Operational Fixture"));
                Assert.Equal("Overdue",Assert.Single(active.Rows).Group);
                Assert.Equal(1m,ReportLayout.Summary(active)[3]);
                await circulation.ReturnAsync(new(loan,good));
                var fine=Assert.Single(await circulation.GetFinesAsync(student));
                await circulation.RecordFineEntryAsync(new FineEntryInput(fine.FineId,Guid.NewGuid(),FineEntryKind.Payment,2m,"Fixture payment"));
                await circulation.RecordFineEntryAsync(new FineEntryInput(fine.FineId,Guid.NewGuid(),FineEntryKind.Waiver,1m,"Fixture waiver"));
                var role=await db.QuerySingleAsync<int>("INSERT dbo.Roles(Name,IsSystem,IsActive) OUTPUT INSERTED.RoleId VALUES(N'Fixture Operational Reports',0,1);");
                var user=await db.QuerySingleAsync<int>("INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword) OUTPUT INSERTED.UserId VALUES(N'fixture.operations',@hash,@role,0);",new{hash=hasher.Hash("FixturePassword123"),role});
                var version=await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user",new{user});
                var session=new SessionContext();session.SignIn(new UserSession(user,"fixture.operations","Fixture Operational Reports",null){SessionVersion=version});
                var reports=new ReportRepository(factory,session);
                async Task Grant(RolePermission permission)=>await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,@key)",new{role,key=permission.ToString()});
                await Grant(RolePermission.ReportsView);
                foreach(var kind in new[]{CatalogReportKind.LoanHistory,CatalogReportKind.ActiveLoans,CatalogReportKind.PhysicalInventory,CatalogReportKind.FinesPayments})
                    await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(new(kind)));
                await Grant(RolePermission.BorrowReturnView);
                var history=new CatalogReportQuery(CatalogReportKind.LoanHistory,"Operational Fixture");
                Assert.Equal("Returned",Assert.Single((await reports.GenerateAsync(history)).Rows).Group);
                Assert.Empty((await reports.GenerateAsync(history with {From=today,To=today})).Rows);
                Assert.Single((await reports.GenerateAsync(history with {From=today,To=today,ByReturnDate=true})).Rows);
                Assert.Empty((await reports.GenerateAsync(history with {Kind=CatalogReportKind.ActiveLoans})).Rows);
                await Assert.ThrowsAsync<ArgumentException>(()=>reports.GenerateAsync(history with {From=today,To=today.AddDays(-1)}));
                var fineQuery=new CatalogReportQuery(CatalogReportKind.FinesPayments,"Operational Fixture",From:today,To:today);
                var amounts=ReportLayout.Summary(await reports.GenerateAsync(fineQuery));
                Assert.Equal(fine.Amount,amounts[0]);Assert.Equal(2m,amounts[1]);Assert.Equal(1m,amounts[2]);Assert.Equal(fine.Amount-3m,amounts[3]);
                Assert.Empty((await reports.GenerateAsync(fineQuery with {From=today.AddDays(-1),To=today.AddDays(-1)})).Rows);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(fineQuery,ReportOutput.Pdf));
                await Grant(RolePermission.ReportsExport);
                Assert.Single((await reports.GenerateAsync(fineQuery,ReportOutput.Pdf)).Rows);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(new(CatalogReportKind.PhysicalInventory)));
                await Grant(RolePermission.BooksView);
                var inventory=await reports.GenerateAsync(new(CatalogReportKind.PhysicalInventory,"Operational Fixture"));
                Assert.Equal(3,inventory.Rows.Count);Assert.Equal(3m,ReportLayout.Summary(inventory)[1]);
                Assert.Equal(3,inventory.Rows.Select(r=>r.Operational!.Id).Distinct().Count());
                await db.ExecuteAsync("DELETE dbo.RolePermissions WHERE RoleId=@role AND PermissionKey=N'BorrowReturnView'",new{role});
                await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>reports.GenerateAsync(fineQuery,ReportOutput.Pdf));
                Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE ActorUserId=@user AND Module=N'Reports' AND Action=N'ExportPrepared'",new{user}));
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
