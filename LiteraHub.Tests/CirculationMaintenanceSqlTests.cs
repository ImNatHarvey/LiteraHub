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

public sealed class CirculationMaintenanceSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task MaintenanceExpiresAllocatesAndDeduplicatesReminders()
    {
        string database = "LiteraHub_F72_Maintenance_" + Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions
        {
            Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database
        }, hasher, (_, _) => true);
        Assert.Contains(21, boot.AppliedVersions);
        var factory = new Factory(boot.ConnectionString);
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        int owner = await db.QuerySingleAsync<int>("UPDATE dbo.Users SET MustChangePassword=0 OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;");
        var staff = new SessionContext(); staff.SignIn(new UserSession(owner, "admin", "Admin", null));
        var repo = new CirculationRepository(factory, staff);
        var students = new StudentRepository(factory, staff);
        var books = new BookRepository(factory, staff);
        StudentInput Input(string number, string name) => new(number, name, null, "Fixture", "1", "Test Street", "Test Municipality", "Test Province", "3000", new DateTime(2004, 1, 1), "Male", "09170000000", null, number + "@example.invalid");
        async Task<(int Id, CirculationRepository Repo)> Student(string number, string username)
        {
            int id = await students.CreateAsync(Input(number, username));
            int uid = await db.QuerySingleAsync<int>("""
                INSERT dbo.Users(Username,PasswordHash,RoleId,StudentId,MustChangePassword)
                OUTPUT INSERTED.UserId SELECT @username,@hash,RoleId,@id,0 FROM dbo.Roles WHERE Name=N'Borrower';
                """, new { username, hash = hasher.Hash("TestPassword123"), id });
            var context = new SessionContext(); context.SignIn(new UserSession(uid, username, "Borrower", id));
            return (id, new CirculationRepository(factory, context));
        }
        var a = await Student("STU-500000001", "maintenance.alpha");
        var b = await Student("STU-500000002", "maintenance.beta");
        var c = await Student("STU-500000003", "maintenance.gamma");
        int good = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good'");
        async Task<int> Book(string isbn) => await db.QuerySingleAsync<int>("""
            INSERT dbo.Books(Isbn,Title,CategoryId,TotalCopies,AvailableCopies,StatusId)
            OUTPUT INSERTED.BookId SELECT @isbn,N'Maintenance Fixture',MIN(CategoryId),1,1,@good FROM dbo.Categories;
            """, new { isbn, good });
        int book = await Book("9780000000040");
        int loanBook = await Book("9780000000041");
        int pendingBook = await Book("9780000000042");
        Task<int> Available(int id) => db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@id", new { id });
        Task<string> Status(int id) => db.QuerySingleAsync<string>("SELECT Status FROM dbo.BookRequests WHERE RequestId=@id", new { id });
        Assert.Equal("0", await db.QuerySingleAsync<string>("SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'AutoAllocateReservations'"));
        int first = await a.Repo.SubmitRequestAsync(book);
        int second = await b.Repo.SubmitRequestAsync(book);
        int third = await c.Repo.SubmitRequestAsync(book);
        await Assert.ThrowsAsync<RolePermissionDeniedException>(() => a.Repo.RunMaintenanceAsync());
        Assert.Equal(0, (await repo.RunMaintenanceAsync()).Allocated);
        Assert.Equal("Pending", await Status(first));
        await repo.ApproveRequestAsync(first);
        Assert.Equal(0, await Available(book));
        await Assert.ThrowsAsync<InvalidOperationException>(() => books.SetActiveAsync(book, false));
        Assert.False(await books.DeleteIfUnusedAsync(book));
        // Only isolated fixtures are backdated. Preserve lifecycle constraints.
        int oldPending = await a.Repo.SubmitRequestAsync(pendingBook);
        await db.ExecuteAsync("""
            UPDATE dbo.BookRequests SET PickupUntil=DATEADD(second,-1,SYSUTCDATETIME()) WHERE RequestId=@first;
            UPDATE dbo.BookRequests SET SubmittedAt=DATEADD(day,-8,SYSUTCDATETIME()),PendingUntil=DATEADD(day,-1,SYSUTCDATETIME()) WHERE RequestId=@oldPending;
            UPDATE dbo.Settings SET SettingValue=N'1' WHERE SettingKey=N'AutoAllocateReservations';
            """, new { first, oldPending });
        int loan = await repo.IssueAsync(new(a.Id, loanBook));
        await db.ExecuteAsync("""
            UPDATE dbo.BorrowReturns SET DueDate=CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME())) WHERE BorrowId=@loan;
            """, new { loan });
        var runs = await Task.WhenAll(repo.RunMaintenanceAsync(), repo.RunMaintenanceAsync());
        Assert.Equal(2, runs.Sum(x => x.Expired));
        Assert.Equal(1, runs.Sum(x => x.Allocated));
        Assert.Equal("Expired", await Status(first));
        Assert.Equal("Expired", await Status(oldPending));
        Assert.Equal("Ready", await Status(second));
        Assert.Equal("Pending", await Status(third));
        Assert.Equal(0, await Available(book));
        Assert.Equal(1, await Available(pendingBook));
        Assert.False(await books.DeleteIfUnusedAsync(pendingBook)); // request history alone protects deletion
        await db.ExecuteAsync("UPDATE dbo.BookRequests SET PickupUntil=DATEADD(hour,1,SYSUTCDATETIME()) WHERE RequestId=@second", new { second });
        Assert.Equal(1, (await repo.RunMaintenanceAsync()).RemindersCreated);
        Assert.Equal(0, (await repo.RunMaintenanceAsync()).RemindersCreated);
        var notice = Assert.Single(await a.Repo.GetNotificationsAsync(), x => x.Kind == "LoanDueSoon");
        Assert.NotNull(notice.DeadlineDate);
        Assert.Single(await b.Repo.GetNotificationsAsync(), x => x.Kind == "PickupDueSoon");
        Assert.DoesNotContain(await c.Repo.GetNotificationsAsync(), x => x.Kind == "PickupDueSoon");
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Repo.MarkNotificationReadAsync(notice.NotificationId));
        // Renewal can create another reminder for a different actual due date, not another for the old one.
        await db.ExecuteAsync("UPDATE dbo.BorrowReturns SET DueDate=DATEADD(day,1,DueDate) WHERE BorrowId=@loan", new { loan });
        Assert.Equal(1, (await repo.RunMaintenanceAsync()).RemindersCreated);
        Assert.Equal(2, (await a.Repo.GetNotificationsAsync()).Count(x => x.Kind == "LoanDueSoon"));
        await db.ExecuteAsync("UPDATE dbo.BorrowReturns SET BorrowDate=DATEADD(day,-8,CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))),DueDate=DATEADD(day,-1,CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))) WHERE BorrowId=@loan", new { loan });
        Assert.Equal(1, (await repo.RunMaintenanceAsync()).RemindersCreated);
        Assert.Single(await a.Repo.GetNotificationsAsync(), x => x.Kind == "LoanOverdue");
        await repo.ReturnAsync(new(loan, good));
        Assert.Equal(0, (await repo.RunMaintenanceAsync()).RemindersCreated);
        Assert.Equal(1, await Available(loanBook));
    }
}
