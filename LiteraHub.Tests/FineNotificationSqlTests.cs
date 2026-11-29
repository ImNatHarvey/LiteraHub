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

public sealed class FineNotificationSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString):IDbConnectionFactory
    {
        public DbConnection CreateConnection()=>new SqlConnection(connectionString);
    }
    [StudentLifecycleSqlFact]
    public async Task FinesSnapshotPolicyAndLedgerAndNotificationsAreScoped()
    {
        string database="LiteraHub_F72_Fines_"+Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher=new BcryptPasswordHasher();
        var boot=await DatabaseBootstrapper.RunAsync(new DatabaseOptions {Server=Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!,Name=database},hasher,(_,_)=>true);
        Assert.Contains(20,boot.AppliedVersions);
        var factory=new Factory(boot.ConnectionString);
        await using var db=factory.CreateConnection(); await db.OpenAsync();
        int owner=await db.QuerySingleAsync<int>("UPDATE dbo.Users SET MustChangePassword=0 OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;");
        var staff=new SessionContext(); staff.SignIn(new UserSession(owner,"admin","Admin",null));
        var repo=new CirculationRepository(factory,staff);
        var students=new StudentRepository(factory,staff);
        StudentInput Input(string number,string name)=>new(number,name,null,"Fixture","1","Test Street","Test Municipality","Test Province","3000",new DateTime(2004,1,1),"Male","09170000000",null,number+"@example.invalid");
        int a=await students.CreateAsync(Input("STU-400000001","Alpha"));
        int b=await students.CreateAsync(Input("STU-400000002","Beta"));
        int good=await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good'");
        int book=await db.QuerySingleAsync<int>("""
            INSERT dbo.Books(Isbn,Title,CategoryId,TotalCopies,AvailableCopies,StatusId)
            OUTPUT INSERTED.BookId SELECT '9780000000030',N'Fine Fixture',MIN(CategoryId),1,1,@good FROM dbo.Categories;
            """,new {good});
        // Existing students do not need software accounts for issue, return, or a fine.
        Assert.Equal(0,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Users WHERE StudentId=@a",new {a}));
        await db.ExecuteAsync("""
            UPDATE dbo.Settings SET SettingValue=N'2.50' WHERE SettingKey=N'FineDailyRate';
            UPDATE dbo.Settings SET SettingValue=N'1' WHERE SettingKey=N'FineGraceDays';
            UPDATE dbo.Settings SET SettingValue=N'8.00' WHERE SettingKey=N'FineCap';
            UPDATE dbo.Settings SET SettingValue=N'1' WHERE SettingKey=N'FineBlockOutstanding';
            """);
        int loan=await repo.IssueAsync(new(a,book));
        // Only isolated test fixtures are backdated; this is not a production due-date override.
        await db.ExecuteAsync("""
            UPDATE dbo.BorrowReturns SET BorrowDate=DATEADD(day,-12,CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))),
              DueDate=DATEADD(day,-5,CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))) WHERE BorrowId=@loan;
            UPDATE dbo.Settings SET SettingValue=N'100' WHERE SettingKey=N'FineDailyRate';
            """,new {loan});
        Assert.Equal(8m,(await repo.QuoteFineAsync(loan)).Amount);
        await repo.ReturnAsync(new(loan,good));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>repo.ReturnAsync(new(loan,good)));
        var fine=Assert.Single(await repo.GetFinesAsync(a));
        Assert.Equal(2.50m,fine.DailyRate); Assert.Equal(4,fine.ChargeableDays); Assert.Equal(8m,fine.Balance);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>repo.IssueAsync(new(a,book)));
        Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@book",new {book}));
        var payment=new FineEntryInput(fine.FineId,Guid.NewGuid(),FineEntryKind.Payment,3.25m,"Counter receipt test-1");
        var ids=await Task.WhenAll(repo.RecordFineEntryAsync(payment),repo.RecordFineEntryAsync(payment));
        Assert.Equal(ids[0],ids[1]); Assert.Single(await repo.GetFineLedgerAsync(fine.FineId));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>repo.RecordFineEntryAsync(payment with {Amount=1m}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>repo.RecordFineEntryAsync(payment with {OperationId=Guid.NewGuid(),Amount=5m}));
        async Task<int> TryPay()
        {
            try {return await repo.RecordFineEntryAsync(payment with {OperationId=Guid.NewGuid(),Amount=3m});}
            catch(InvalidOperationException){return 0;}
        }
        Assert.Single(await Task.WhenAll(TryPay(), TryPay()), x => x > 0);
        var waiver=new FineEntryInput(fine.FineId,Guid.NewGuid(),FineEntryKind.Waiver,1.75m,"Approved fixture waiver");
        int librarian=await db.QuerySingleAsync<int>("""
            INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword)
            OUTPUT INSERTED.UserId SELECT N'fixture.librarian',@hash,RoleId,0 FROM dbo.Roles WHERE Name=N'Librarian';
            """,new {hash=hasher.Hash("TestPassword123")});
        var libSession=new SessionContext(); libSession.SignIn(new UserSession(librarian,"fixture.librarian","Librarian",null));
        var libRepo=new CirculationRepository(factory,libSession);
        await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>libRepo.RecordFineEntryAsync(waiver));
        await repo.RecordFineEntryAsync(waiver);
        fine=Assert.Single(await repo.GetFinesAsync(a));
        Assert.Equal(6.25m,fine.Paid); Assert.Equal(1.75m,fine.Waived); Assert.Equal(0m,fine.Balance);
        Assert.Equal(3,(await repo.GetFineLedgerAsync(fine.FineId)).Count);
        int newLoan=await repo.IssueAsync(new(a,book));
        await repo.ReturnAsync(new(newLoan,good));
        // Notification/fine visibility uses database-linked account identity, never a caller-supplied identity.
        async Task<CirculationRepository> StudentRepo(int id,string username)
        {
            int userId=await db.QuerySingleAsync<int>("""
                INSERT dbo.Users(Username,PasswordHash,RoleId,StudentId,MustChangePassword)
                OUTPUT INSERTED.UserId SELECT @username,@hash,RoleId,@id,0 FROM dbo.Roles WHERE Name=N'Borrower';
                """,new {username,hash=hasher.Hash("TestPassword123"),id});
            var s=new SessionContext(); s.SignIn(new UserSession(userId,username,"Borrower",id)); return new CirculationRepository(factory,s);
        }
        var ra=await StudentRepo(a,"fine.alpha"); var rb=await StudentRepo(b,"fine.beta");
        Assert.Single(await ra.GetFinesAsync()); Assert.Empty(await rb.GetFinesAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>rb.GetFinesAsync(a));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>rb.GetFineLedgerAsync(fine.FineId));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>rb.QuoteFineAsync(loan));
        await Assert.ThrowsAsync<RolePermissionDeniedException>(()=>ra.RecordFineEntryAsync(payment));
        var notices=await ra.GetNotificationsAsync(); Assert.Equal(4,notices.Count);
        Assert.Equal(4,await ra.GetUnreadNotificationCountAsync()); Assert.Empty(await rb.GetNotificationsAsync());
        int notificationId=notices.First().NotificationId;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>rb.MarkNotificationReadAsync(notificationId));
        await ra.MarkNotificationReadAsync(notificationId); await ra.MarkNotificationReadAsync(notificationId);
        Assert.Equal(3,await ra.GetUnreadNotificationCountAsync());
        await ra.MarkAllNotificationsReadAsync(); Assert.Equal(0,await ra.GetUnreadNotificationCountAsync());
        int request=await rb.SubmitRequestAsync(book); await repo.ApproveRequestAsync(request);
        Assert.Equal("ReservationApproved",Assert.Single(await rb.GetNotificationsAsync()).Kind);
        await rb.CancelRequestAsync(request);
        Assert.Equal(2,await rb.GetUnreadNotificationCountAsync());
        Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE Module=N'Circulation' AND Action=N'FineAssessed'"));
        Assert.Equal(2,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE Module=N'Circulation' AND Action=N'FinePayment'"));
        Assert.Equal(1,await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE Module=N'Circulation' AND Action=N'FineWaiver'"));
    }
}
