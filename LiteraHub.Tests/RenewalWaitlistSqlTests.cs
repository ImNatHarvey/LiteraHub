using System.Data.Common;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Models;
using LiteraHub.Core.Settings;
using LiteraHub.Data.Bootstrap;
using LiteraHub.Data.Repositories;
using LiteraHub.Services.Security;
using Microsoft.Data.SqlClient;
using Xunit;
using Xunit.Abstractions;

namespace LiteraHub.Tests;

public sealed class RenewalWaitlistSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task RenewalsRespectQueueAndPreserveHistory()
    {
        string database = "LiteraHub_F72_Renewals_" + Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions { Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database }, hasher, (_, _) => true);
        Assert.Contains(19, boot.AppliedVersions);
        var factory = new Factory(boot.ConnectionString);
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        int owner = await db.QuerySingleAsync<int>("UPDATE dbo.Users SET MustChangePassword=0 OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;");
        var staff = new SessionContext(); staff.SignIn(new UserSession(owner, "admin", "Admin", null));
        var students = new StudentRepository(factory, staff);
        StudentInput Input(string number, string name) => new(number, name, null, "Fixture", "1", "Test Street", "Test Municipality", "Test Province", "3000", new DateTime(2004, 1, 1), "Male", "09170000000", null, number + "@example.invalid");
        int a = await students.CreateAsync(Input("STU-300000001", "Alpha"));
        int b = await students.CreateAsync(Input("STU-300000002", "Beta"));
        async Task<SessionContext> StudentSession(int id, string username)
        {
            int userId = await db.QuerySingleAsync<int>("""
                INSERT dbo.Users(Username,PasswordHash,RoleId,StudentId,MustChangePassword)
                OUTPUT INSERTED.UserId SELECT @username,@hash,RoleId,@id,0 FROM dbo.Roles WHERE Name=N'Borrower';
                """, new { username, hash = hasher.Hash("TestPassword123"), id });
            var session = new SessionContext(); session.SignIn(new UserSession(userId, username, "Borrower", id)); return session;
        }
        var sa = await StudentSession(a, "student.alpha"); var sb = await StudentSession(b, "student.beta");
        var ra = new CirculationRepository(factory, sa); var rb = new CirculationRepository(factory, sb); var rs = new CirculationRepository(factory, staff);
        int good = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good'");
        int book = await db.QuerySingleAsync<int>("""
            INSERT dbo.Books(Isbn,Title,CategoryId,TotalCopies,AvailableCopies,StatusId)
            OUTPUT INSERTED.BookId SELECT '9780000000020',N'Reservation Fixture',MIN(CategoryId),1,1,@good FROM dbo.Categories;
            """, new { good });
        Task<int> Available() => db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@book", new { book });
        int loan = await rs.IssueAsync(new(a, book));
        var original = await db.QuerySingleAsync<DateTime>("SELECT DueDate FROM dbo.BorrowReturns WHERE BorrowId=@loan", new { loan });
        await Assert.ThrowsAsync<InvalidOperationException>(() => rb.SubmitRenewalAsync(loan));
        int renewal = await ra.SubmitRenewalAsync(loan);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ra.SubmitRenewalAsync(loan));
        Assert.Empty(await rb.GetRenewalsAsync());
        int wait = await rb.SubmitRequestAsync(book);
        Assert.Equal(1, await rb.GetOwnQueuePositionAsync(wait));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rs.ReviewRenewalAsync(renewal, true));
        await rb.CancelRequestAsync(wait);
        await rs.ReviewRenewalAsync(renewal, true);
        Assert.Equal(original.AddDays(7), await db.QuerySingleAsync<DateTime>("SELECT DueDate FROM dbo.BorrowReturns WHERE BorrowId=@loan", new { loan }));
        Assert.Equal(0, await Available());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ra.SubmitRenewalAsync(loan));
        await rs.ReturnAsync(new(loan, good));
        int first = await rb.SubmitRequestAsync(book);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rs.IssueAsync(new(a, book)));
        int second = await ra.SubmitRequestAsync(book);
        Assert.Equal(1, await rb.GetOwnQueuePositionAsync(first));
        Assert.Equal(2, await ra.GetOwnQueuePositionAsync(second));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ra.GetOwnQueuePositionAsync(first));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rs.ApproveRequestAsync(second));
        await rs.ApproveRequestAsync(first);
        Assert.Equal(0, await Available());
        await rb.CancelRequestAsync(first);
        await rs.ApproveRequestAsync(second);
        Assert.Equal(0, await Available());
        Assert.Equal("Approved", (await ra.GetRenewalsAsync()).Single().Status);
    }
}
