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

public sealed class CirculationSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task IssueReturnSearchAndInventoryAreTransactional()
    {
        var database = "LiteraHub_F72_Test_" + Guid.NewGuid().ToString("N");
        output.WriteLine("Isolated database: " + database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions
        {
            Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!,
            Name = database
        }, hasher, (_, _) => true);
        Assert.Contains(17, boot.AppliedVersions);
        Assert.Contains(22, boot.AppliedVersions);
        var factory = new Factory(boot.ConnectionString);
        await using var db = factory.CreateConnection(); await db.OpenAsync();
        int owner = await db.QuerySingleAsync<int>("UPDATE dbo.Users SET MustChangePassword=0 OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;");
        var session = new SessionContext(); session.SignIn(new UserSession(owner, "admin", "Admin", null));
        var students = new StudentRepository(factory, session);
        StudentInput Input(string number, string name) => new(number, name, null, "Fixture", "1", "Test Street", "Test Municipality", "Test Province", "3000", new DateTime(2004, 1, 1), "Male", "09170000000", null, number + "@example.invalid");
        int a = await students.CreateAsync(Input("STU-200000001", "Alpha"));
        int b = await students.CreateAsync(Input("STU-200000002", "Beta"));
        int good = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good'");
        int damaged = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Damaged'");
        async Task<int> MakeBook(string isbn, int copies) => await db.QuerySingleAsync<int>("""
            INSERT dbo.Books(Isbn,Title,CategoryId,TotalCopies,AvailableCopies,StatusId)
            OUTPUT INSERTED.BookId SELECT @isbn,N'Fixture Book',MIN(CategoryId),@copies,@copies,@good FROM dbo.Categories;
            """, new { isbn, copies, good });
        int last = await MakeBook("9780000000001", 1);
        int multiple = await MakeBook("9780000000002", 2);
        var repo = new CirculationRepository(factory, session);
        async Task<int> Attempt(int student)
        {
            try { return await repo.IssueAsync(new(student, last, "Issue remark")); }
            catch (InvalidOperationException) { return 0; }
        }
        var results = await Task.WhenAll(Attempt(a), Attempt(b));
        Assert.Single(results, x => x > 0);
        int loan = results.Single(x => x > 0);
        Assert.Equal(0, await db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@last", new { last }));
        var found = await repo.SearchAsync(new(Search: "9780000000001"));
        Assert.Equal(1, found.TotalMatches); Assert.Equal(1, found.Summary.Active);
        Assert.Equal(7, (found.Rows.Single().DueDate - found.Rows.Single().BorrowDate).Days);
        await repo.ReturnAsync(new(loan, good, "Return remark"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.ReturnAsync(new(loan, good)));
        Assert.Equal(1, await db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@last", new { last }));
        var returned = (await repo.SearchAsync(new(Status: LoanStatus.Returned))).Rows.Single();
        Assert.Equal("Issue remark", returned.Remarks); Assert.Equal("Return remark", returned.ReturnRemarks);
        Assert.Equal(owner, returned.ReturnedByUserId.GetValueOrDefault());
        int second = await repo.IssueAsync(new(a, multiple));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.IssueAsync(new(a, multiple)));
        Assert.True(await students.SetActiveAsync(a, false));
        await repo.ReturnAsync(new(second, damaged));
        Assert.Equal(1, await db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@multiple", new { multiple }));
        Assert.Equal(good, await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.Books WHERE BookId=@multiple", new { multiple }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.IssueAsync(new(a, multiple)));
        Assert.Equal(4, await db.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE Module=N'Circulation'"));
        // Fair cover wear remains readable and eligible. Poor and Unusable are
        // deliberately blocked until per-copy inspection/consent is integrated.
        int fair = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Fair' AND IsActive=1 AND IsBorrowable=1");
        Assert.Equal(2, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.BookStatuses WHERE Name IN(N'Poor',N'Unusable') AND IsActive=1 AND IsBorrowable=0"));
        int fairLoan = await repo.IssueAsync(new(b, last));
        await repo.ReturnAsync(new(fairLoan, fair, "Worn cover; complete readable pages."));
        Assert.Equal(fair, await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.Books WHERE BookId=@last", new { last }));
        Assert.Equal(1, await db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@last", new { last }));
        int damageLoan = await repo.IssueAsync(new(b, last));
        await repo.ReturnAsync(new(damageLoan, damaged, "Returned with damage."));
        Assert.Equal(damaged, await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.Books WHERE BookId=@last", new { last }));
        Assert.Equal(0, await db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@last", new { last }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.IssueAsync(new(b, last)));
        int withheld = await MakeBook("9780000000003", 1);
        foreach (string condition in new[] { "Poor", "Unusable" })
        {
            // Deliberately leave positive aggregate stock in this isolated fixture
            // to ensure condition eligibility, rather than quantity, blocks issue.
            await db.ExecuteAsync("UPDATE dbo.Books SET StatusId=(SELECT StatusId FROM dbo.BookStatuses WHERE Name=@condition) WHERE BookId=@withheld", new { condition, withheld });
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.IssueAsync(new(b, withheld)));
            Assert.Equal(1, await db.QuerySingleAsync<int>("SELECT AvailableCopies FROM dbo.Books WHERE BookId=@withheld", new { withheld }));
        }
        Assert.Equal(8, await db.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE Module=N'Circulation'"));
        // Isolated fixture only: simulate a past loan date and overdue deadline.
        int overdueBook = await MakeBook("9780000000014", 1);
        int otherBook = await MakeBook("9780000000015", 1);
        int overdueLoan = await repo.IssueAsync(new(b, overdueBook));
        await db.ExecuteAsync("""
            UPDATE dbo.BorrowReturns SET BorrowDate=DATEADD(day,-10,CONVERT(date,SYSUTCDATETIME())),
                DueDate=DATEADD(day,-3,CONVERT(date,SYSUTCDATETIME())) WHERE BorrowId=@overdueLoan;
            """, new { overdueLoan });
        Assert.Equal("1", await db.QuerySingleAsync<string>("SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'BlockOverdueBorrowing'"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.IssueAsync(new(b, otherBook)));
        // Change policy through the owner-only repository, not directly through SQL.
        var config = new LibraryConfigurationRepository(factory, session);
        var current = await config.GetAsync();
        var relaxed = new Dictionary<string, string>(current) { ["BlockOverdueBorrowing"] = "0" };
        Assert.True(await config.SaveAsync(current, relaxed));
        int anotherLoan = await repo.IssueAsync(new(b, otherBook));
        await repo.ReturnAsync(new(anotherLoan, good));
        var saved = await config.GetAsync();
        Assert.True(await config.SaveAsync(saved, new Dictionary<string, string>(saved) { ["BlockOverdueBorrowing"] = "1" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.IssueAsync(new(b, otherBook)));
        await repo.ReturnAsync(new(overdueLoan, good));
        session.SignIn(new UserSession(owner, "admin", "Borrower", a));
        await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.SearchAsync(new()));
        await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.IssueAsync(new(b, multiple)));
        await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.ReturnAsync(new(loan, good)));
        // The test database is retained for inspection; the normal database is never targeted.
    }
}
