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

public sealed class CopyInventorySqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task CopyIdentityConditionReconciliationAndConditionalLendingAreTransactional()
    {
        // Same strictly generated test naming pattern as the existing cleanup script.
        string database = "LiteraHub_F72_Test_" + Guid.NewGuid().ToString("N");
        output.WriteLine("Isolated copy inventory database: " + database);
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions
        {
            Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!,
            Name = database
        }, new BcryptPasswordHasher(), (_, _) => true);
        bool passed = false;
        try
        {
            Assert.Contains(23, boot.AppliedVersions);
            var factory = new Factory(boot.ConnectionString);
            await using var db = factory.CreateConnection(); await db.OpenAsync();
            int owner = await db.QuerySingleAsync<int>("UPDATE dbo.Users SET MustChangePassword=0 OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;");
            var staff = new SessionContext(); staff.SignIn(new UserSession(owner, "admin", "Admin", null));
            var students = new StudentRepository(factory, staff);
            var books = new BookRepository(factory, staff);
            var inventory = new CopyInventoryRepository(factory, staff);
            var circulation = new CirculationRepository(factory, staff);
            StudentInput Student(string no, string name) => new(no, name, null, "Fixture", "1", "Test Street", "Test Municipality", "Test Province", "3000", new DateTime(2004, 1, 1), "Male", "09170000000", null, no + "@example.invalid");
            int a = await students.CreateAsync(Student("STU-730000001", "Alpha"));
            int b = await students.CreateAsync(Student("STU-730000002", "Beta"));
            int good = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good'");
            int fair = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Fair'");
            int poor = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Poor'");
            int unusable = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Unusable'");
            int category = await db.QuerySingleAsync<int>("SELECT MIN(CategoryId) FROM dbo.Categories");
            int author = await db.QuerySingleAsync<int>("INSERT dbo.Authors(FirstName,LastName,Gender) OUTPUT INSERTED.AuthorId VALUES(N'Inventory',N'Fixture',N'Other');");
            int book = await books.CreateAsync(new("9780000000073", "Copy fixture", null, category, good, 2, 2, null, new[] { author }));
            var initial = await inventory.GetCopiesAsync(book);
            Assert.Equal(2, initial.Count); Assert.All(initial, c => { Assert.False(c.IsProvisional); Assert.Equal("Available", c.State); });
            Assert.Equal(2, initial.Select(c => c.CopyId).Distinct().Count());
            var first = initial[0]; var second = initial[1];
            async Task<PhysicalBookCopy> ReadCopy(int id) => (await inventory.GetCopiesAsync(book)).Single(c => c.CopyId == id);
            async Task<Book> ReadTitle() => (await books.GetByIdAsync(book))!;
            int loan = await circulation.IssueAsync(new(a, book, CopyId: second.CopyId, ExpectedCopyRevision: second.Revision));
            Assert.Equal(second.CopyId, await db.QuerySingleAsync<int>("SELECT CopyId FROM dbo.BorrowReturns WHERE BorrowId=@loan", new { loan }));
            Assert.Equal(1, (await ReadTitle()).LendableCopies);
            var borrowed = await ReadCopy(second.CopyId);
            await Assert.ThrowsAsync<InvalidOperationException>(() => inventory.InspectCopyAsync(book, borrowed.CopyId, borrowed.Revision, new(fair, "Available", "Standard")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => circulation.IssueAsync(new(b, book, CopyId: second.CopyId, ExpectedCopyRevision: second.Revision)));
            await circulation.ReturnAsync(new(loan, poor, "Returned", "Missing page 25"));
            var damaged = await ReadCopy(second.CopyId);
            Assert.Equal("Poor", damaged.Condition); Assert.Equal("Unavailable", damaged.State); Assert.Equal("Blocked", damaged.Eligibility);
            Assert.Equal("Missing page 25", damaged.DefectNotes);
            Assert.Equal("Mixed", (await ReadTitle()).StatusName); Assert.Equal(1, (await ReadTitle()).LendableCopies);
            Assert.Equal("Available", (await ReadCopy(first.CopyId)).State);
            // A catalog edit may carry an old editor snapshot (or attempted aggregate
            // changes). It must not modify physical copies or their revisions/history.
            int historyCount = (await inventory.GetHistoryAsync(book, second.CopyId)).Count;
            var firstBeforeEdit = await ReadCopy(first.CopyId);
            Assert.True(await books.UpdateAsync(book, new("9780000000073", "Copy fixture", "Metadata updated", category, good, 2, 2, null, new[] { author })));
            var afterEdit = await ReadTitle();
            Assert.Equal("Metadata updated", afterEdit.Description);
            Assert.Equal("Mixed", afterEdit.StatusName);
            Assert.Equal(2, afterEdit.TotalCopies);
            Assert.Equal(1, afterEdit.AvailableCopies);
            var damagedAfterEdit = await ReadCopy(second.CopyId);
            Assert.Equal("Poor", damagedAfterEdit.Condition);
            Assert.Equal("Unavailable", damagedAfterEdit.State);
            Assert.Equal("Missing page 25", damagedAfterEdit.DefectNotes);
            Assert.Equal(damaged.Revision, damagedAfterEdit.Revision);
            Assert.Equal(firstBeforeEdit.Revision, (await ReadCopy(first.CopyId)).Revision);
            Assert.Equal(historyCount, (await inventory.GetHistoryAsync(book, second.CopyId)).Count);
            var historical = (await circulation.SearchAsync(new(Search: "Copy fixture"))).Rows.Single();
            Assert.Equal("Good", historical.IssueCondition); Assert.Equal("Poor", historical.ReturnCondition); Assert.Equal("Missing page 25", historical.ReturnDefectNotes);
            Assert.Equal(second.CopyId, historical.CopyId.GetValueOrDefault());

            await Assert.ThrowsAsync<InvalidOperationException>(() => inventory.InspectCopyAsync(book, damaged.CopyId, damaged.Revision, new(unusable, "Available", "Conditional", "Severe damage")));
            await inventory.InspectCopyAsync(book, damaged.CopyId, damaged.Revision, new(poor, "Available", "Conditional", "Missing page 25"));
            var conditional = await ReadCopy(damaged.CopyId);
            Assert.Equal("0", await db.QuerySingleAsync<string>("SELECT SettingValue FROM dbo.Settings WHERE SettingKey=N'ConditionalLendingEnabled'"));
            Assert.Single(await circulation.GetIssueCopiesAsync(book));
            await Assert.ThrowsAsync<InvalidOperationException>(() => circulation.IssueAsync(new(a, book, CopyId: conditional.CopyId, ExpectedCopyRevision: conditional.Revision, ConditionalAcknowledged: true)));
            // Only this isolated fixture enables conditional lending.
            await db.ExecuteAsync("UPDATE dbo.Settings SET SettingValue=N'1' WHERE SettingKey=N'ConditionalLendingEnabled'");
            Assert.Equal(2, (await circulation.GetIssueCopiesAsync(book)).Count);
            Assert.Equal(1, (await ReadTitle()).LendableCopies); Assert.Equal(1, (await ReadTitle()).ConditionalLendableCopies);
            await Assert.ThrowsAsync<InvalidOperationException>(() => circulation.IssueAsync(new(a, book, CopyId: conditional.CopyId, ExpectedCopyRevision: conditional.Revision)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => circulation.IssueAsync(new(a, book, CopyId: conditional.CopyId, ExpectedCopyRevision: damaged.Revision, ConditionalAcknowledged: true)));
            int conditionalLoan = await circulation.IssueAsync(new(a, book, CopyId: conditional.CopyId, ExpectedCopyRevision: conditional.Revision, ConditionalAcknowledged: true));
            var issued = (await circulation.SearchAsync(new(Search: "Copy fixture"))).Rows.Single(x => x.BorrowId == conditionalLoan);
            Assert.Equal("Poor", issued.IssueCondition); Assert.Equal("Missing page 25", issued.IssueDefectNotes); Assert.NotNull(issued.ConditionalAcknowledgedAt);
            Assert.Equal(1, (await ReadTitle()).LendableCopies); // conditional issue does not consume a different standard copy
            await circulation.ReturnAsync(new(conditionalLoan, poor));
            var repair = await ReadCopy(second.CopyId);
            Assert.Equal("Missing page 25", repair.DefectNotes); Assert.Equal("Unavailable", repair.State);
            await inventory.InspectCopyAsync(book, repair.CopyId, repair.Revision, new(poor, "Maintenance", "Blocked", "Rebinding and page replacement"));
            repair = await ReadCopy(second.CopyId);
            await inventory.InspectCopyAsync(book, repair.CopyId, repair.Revision, new(fair, "Available", "Standard", "Repaired cover; complete pages"));
            Assert.Equal(2, (await ReadTitle()).LendableCopies);
            Assert.Contains(await inventory.GetHistoryAsync(book, second.CopyId), h => h.Kind == "Returned" && h.Condition == "Poor");
            repair = await ReadCopy(second.CopyId);
            await inventory.InspectCopyAsync(book, repair.CopyId, repair.Revision, new(fair, "Retired", "Blocked", "Retired by fixture"));
            Assert.Equal(1, (await ReadTitle()).TotalCopies); Assert.Equal(1, (await ReadTitle()).LendableCopies);
            Assert.False(await books.DeleteIfUnusedAsync(book));
            Assert.Equal("Retired", (await ReadCopy(second.CopyId)).State);

            // Simulate an imported V22 title with one active loan, one ready
            // reservation, one known available copy and one unknown withheld copy.
            int legacy = await db.QuerySingleAsync<int>("""
                INSERT dbo.Books(Isbn,Title,CategoryId,StatusId,TotalCopies,AvailableCopies)
                OUTPUT INSERTED.BookId VALUES('9780000000074',N'Legacy fixture',@category,@good,4,1);
                """, new { category, good });
            int oldLoan = await db.QuerySingleAsync<int>("""
                INSERT dbo.BorrowReturns(StudentId,BookId,Isbn,BorrowDate,DueDate,Status,CreatedByUserId)
                OUTPUT INSERTED.BorrowId VALUES(@a,@legacy,'9780000000074',CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME())),DATEADD(day,7,CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))),N'Borrowed',@owner);
                """, new { a, legacy, owner });
            int oldHistory = await db.QuerySingleAsync<int>("""
                INSERT dbo.BorrowReturns(StudentId,BookId,Isbn,BorrowDate,DueDate,ReturnDate,Status,ReturnConditionStatusId)
                OUTPUT INSERTED.BorrowId VALUES(@a,@legacy,'9780000000074','20200101','20200108','20200102',N'Returned',@poor);
                """, new { a, legacy, poor });
            int reservation = await db.QuerySingleAsync<int>("""
                INSERT dbo.BookRequests(StudentId,BookId,Status,PendingUntil,PickupUntil,ReviewedAt,ReviewerUserId)
                OUTPUT INSERTED.RequestId VALUES(@b,@legacy,N'Ready',DATEADD(day,7,SYSUTCDATETIME()),DATEADD(day,2,SYSUTCDATETIME()),SYSUTCDATETIME(),@owner);
                """, new { b, legacy, owner });
            var imported = await inventory.GetCopiesAsync(legacy);
            Assert.Equal(4, imported.Count); Assert.All(imported, c => Assert.True(c.IsProvisional));
            var oldBorrowed = Assert.Single(imported, c => c.State == "Borrowed");
            var oldReserved = Assert.Single(imported, c => c.State == "Reserved");
            Assert.NotEqual(oldBorrowed.CopyId, oldReserved.CopyId);
            Assert.Equal(oldBorrowed.CopyId, await db.QuerySingleAsync<int>("SELECT CopyId FROM dbo.BorrowReturns WHERE BorrowId=@oldLoan", new { oldLoan }));
            Assert.Null(await db.QuerySingleAsync<int?>("SELECT CopyId FROM dbo.BorrowReturns WHERE BorrowId=@oldHistory", new { oldHistory }));
            Assert.Null(await db.QuerySingleAsync<int?>("SELECT IssueConditionStatusId FROM dbo.BorrowReturns WHERE BorrowId=@oldLoan", new { oldLoan }));
            Assert.Equal(oldReserved.CopyId, await db.QuerySingleAsync<int>("SELECT CopyId FROM dbo.BookRequests WHERE RequestId=@reservation", new { reservation }));
            Assert.Equal("Unassessed", Assert.Single(imported, c => c.State == "Unavailable").Condition);
            Assert.Equal(1, (await books.GetByIdAsync(legacy))!.LendableCopies);
            int pickup = await circulation.PickupAsync(reservation);
            Assert.Equal(oldReserved.CopyId, await db.QuerySingleAsync<int>("SELECT CopyId FROM dbo.BorrowReturns WHERE BorrowId=@pickup", new { pickup }));
            await circulation.ReturnAsync(new(pickup, good)); await circulation.ReturnAsync(new(oldLoan, good));
            Assert.Equal(3, (await books.GetByIdAsync(legacy))!.LendableCopies);
            Assert.Equal(4, (await inventory.GetCopiesAsync(legacy)).Count);
            await Assert.ThrowsAsync<SqlException>(() => db.ExecuteAsync("UPDATE dbo.Books SET AvailableCopies=4 WHERE BookId=@legacy", new { legacy }));
            staff.SignIn(new UserSession(owner, "admin", "Borrower", a));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => inventory.GetCopiesAsync(book));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => circulation.GetIssueCopiesAsync(book));
            passed = true;
        }
        finally
        {
            // Remove only this exact generated isolated database after success.
            // Failed fixtures remain available for diagnosis.
            if (passed)
            {
                using var pooled = new SqlConnection(boot.ConnectionString);
                SqlConnection.ClearPool(pooled);
                var masterConnection = new SqlConnectionStringBuilder(boot.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
                await using var master = new SqlConnection(masterConnection); await master.OpenAsync();
                await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
            }
        }
    }
}
