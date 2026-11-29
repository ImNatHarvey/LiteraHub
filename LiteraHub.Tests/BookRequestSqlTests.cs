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

public sealed class BookRequestSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task ReservationsConsumeAndReleaseExactlyOneCopy()
    {
        string database = "LiteraHub_F72_Requests_" + Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions { Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database }, hasher, (_, _) => true);
        Assert.Contains(18, boot.AppliedVersions);
        Assert.Contains(23, boot.AppliedVersions);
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
        int first = await ra.SubmitRequestAsync(book), second = await rb.SubmitRequestAsync(book);
        Assert.Equal(1, await Available());
        Assert.Single(await ra.GetRequestsAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ra.CancelRequestAsync(second));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ra.SubmitRequestAsync(book));
        await rs.ApproveRequestAsync(first);
        int reservedCopy = await db.QuerySingleAsync<int>("SELECT CopyId FROM dbo.BookRequests WHERE RequestId=@first", new { first });
        Assert.Equal("Reserved", await db.QuerySingleAsync<string>("SELECT State FROM dbo.BookCopies WHERE CopyId=@reservedCopy", new { reservedCopy }));
        Assert.Equal(0, await Available());
        await Assert.ThrowsAsync<InvalidOperationException>(() => rs.ApproveRequestAsync(second));
        await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync("UPDATE dbo.Books SET AvailableCopies=1 WHERE BookId=@book", new { book }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rs.IssueAsync(new(b, book)));
        await ra.CancelRequestAsync(first);
        Assert.Equal("Available", await db.QuerySingleAsync<string>("SELECT State FROM dbo.BookCopies WHERE CopyId=@reservedCopy", new { reservedCopy }));
        Assert.Equal(1, await Available());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ra.CancelRequestAsync(first));
        await rs.ApproveRequestAsync(second);
        int loan = await rs.PickupAsync(second);
        Assert.Equal(reservedCopy, await db.QuerySingleAsync<int>("SELECT CopyId FROM dbo.BorrowReturns WHERE BorrowId=@loan", new { loan }));
        Assert.Equal("Borrowed", await db.QuerySingleAsync<string>("SELECT State FROM dbo.BookCopies WHERE CopyId=@reservedCopy", new { reservedCopy }));
        Assert.Equal(0, await Available());
        await Assert.ThrowsAsync<InvalidOperationException>(() => rs.PickupAsync(second));
        await rs.ReturnAsync(new(loan, good));
        Assert.Equal("Available", await db.QuerySingleAsync<string>("SELECT State FROM dbo.BookCopies WHERE CopyId=@reservedCopy", new { reservedCopy }));
        Assert.Equal(1, await Available());
        int third = await ra.SubmitRequestAsync(book);
        await rs.ApproveRequestAsync(third);
        // Adjust only isolated fixture timestamps to simulate elapsed pickup deadline.
        await db.ExecuteAsync("UPDATE dbo.BookRequests SET PickupUntil=DATEADD(second,-1,SYSUTCDATETIME()) WHERE RequestId=@third", new { third });
        await Assert.ThrowsAsync<InvalidOperationException>(() => rs.PickupAsync(third));
        await rs.ExpireRequestAsync(third);
        Assert.Equal(1, await Available());
        int fourth = await ra.SubmitRequestAsync(book);
        await rs.RejectRequestAsync(fourth);
        Assert.Equal(1, await Available());
        Assert.Equal(4, (await rs.GetRequestsAsync()).Count);
        Assert.Equal(3, (await ra.GetRequestsAsync()).Count);
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE Module=N'Circulation' AND Action=N'ReservationPickedUp'"));
    }
}
