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

public sealed class InventoryAccountPermissionSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task InventoryAndAccountActionsRequireIndependentGrantsAndViewPrerequisites()
    {
        string database = "LiteraHub_F76_Auth_" + Guid.NewGuid().ToString("N");
        output.WriteLine("Isolated authorization database: " + database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions
        {
            Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!,
            Name = database
        }, hasher, (_, _) => true);
        bool passed = false;
        try
        {
            Assert.Contains(27, boot.AppliedVersions);
            var factory = new Factory(boot.ConnectionString);
            await using (var db = factory.CreateConnection())
            {
                await db.OpenAsync();
                int role = await db.QuerySingleAsync<int>("INSERT dbo.Roles(Name,IsSystem,IsActive) OUTPUT INSERTED.RoleId VALUES(N'Fixture Inventory Accounts',0,1);");
                int user = await db.QuerySingleAsync<int>("INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword) OUTPUT INSERTED.UserId VALUES(N'fixture.inventory.accounts',@hash,@role,0);", new { hash = hasher.Hash("FixturePassword123"), role });
                long version = await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user", new { user });
                var session = new SessionContext();
                var actor = new UserSession(user, "fixture.inventory.accounts", "Fixture Inventory Accounts", null) { SessionVersion = version };
                session.SignIn(actor);
                var permissions = new PermissionService(session, new RoleRepository(factory));
                var inventory = new CopyInventoryRepository(factory, session);
                var accounts = new StudentAccountRepository(factory, hasher, session);
                async Task Grant(RolePermission p) => await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,@key);", new { role, key = p.ToString() });
                async Task Revoke(RolePermission p) => await db.ExecuteAsync("DELETE dbo.RolePermissions WHERE RoleId=@role AND PermissionKey=@key;", new { role, key = p.ToString() });
                const int missing = int.MaxValue;
                int good = await db.QuerySingleAsync<int>("SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good';");
                var inspection = new CopyInspectionInput(good, "Available", "Standard");
                Task Add() => inventory.AddCopyAsync(missing, inspection);
                Task Inspect() => inventory.InspectCopyAsync(missing, missing, new byte[8], inspection);
                Task Provision() => accounts.ProvisionAsync(missing, true);
                Task Reject() => accounts.RejectAsync(missing, true);
                Task ChangeStatus() => accounts.SetActiveAsync(missing, false);
                Task Reset() => accounts.ResetCredentialsAsync(missing, true);
                Task Unlock() => accounts.UnlockAsync(missing, true);
                async Task Denied(RolePermission p, params Func<Task>[] actions)
                {
                    Assert.False(permissions.Can(p));
                    foreach (var action in actions) await Assert.ThrowsAsync<RolePermissionDeniedException>(action);
                }
                async Task Allowed(RolePermission p, params Func<Task>[] actions)
                {
                    Assert.True(permissions.Can(p));
                    // Valid inputs with nonexistent identifiers must pass authorization,
                    // then fail at record validation without modifying any real record.
                    foreach (var action in actions) await Assert.ThrowsAsync<InvalidOperationException>(action);
                }
                await Grant(RolePermission.BooksView);
                await Grant(RolePermission.BooksAdd);
                await Grant(RolePermission.BooksEdit);
                await Denied(RolePermission.BooksAddCopy, Add);
                await Denied(RolePermission.BooksInspectCopy, Inspect);
                await Grant(RolePermission.BooksAddCopy);
                await Allowed(RolePermission.BooksAddCopy, Add);
                await Denied(RolePermission.BooksInspectCopy, Inspect);
                await Revoke(RolePermission.BooksAddCopy);
                await Grant(RolePermission.BooksInspectCopy);
                await Allowed(RolePermission.BooksInspectCopy, Inspect);
                await Denied(RolePermission.BooksAddCopy, Add);
                await Grant(RolePermission.BooksAddCopy);
                await Revoke(RolePermission.BooksView);
                await Denied(RolePermission.BooksAddCopy, Add);
                await Denied(RolePermission.BooksInspectCopy, Inspect);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => inventory.GetCopiesAsync(missing));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => inventory.GetHistoryAsync(missing, missing));

                await Grant(RolePermission.StudentsView);
                await Grant(RolePermission.StudentsManageAccounts);
                Assert.True(permissions.Can(RolePermission.StudentsManageAccounts));
                await accounts.GetAccountsAsync();
                await accounts.GetRegistrationsAsync();
                await Denied(RolePermission.StudentsProvisionAccounts, Provision, Reject);
                await Denied(RolePermission.StudentsChangeAccountStatus, ChangeStatus);
                await Denied(RolePermission.StudentsRecoverAccounts, Reset, Unlock);
                await Grant(RolePermission.StudentsProvisionAccounts);
                await Allowed(RolePermission.StudentsProvisionAccounts, Provision, Reject);
                await Denied(RolePermission.StudentsChangeAccountStatus, ChangeStatus);
                await Denied(RolePermission.StudentsRecoverAccounts, Reset, Unlock);
                await Revoke(RolePermission.StudentsProvisionAccounts);
                await Grant(RolePermission.StudentsChangeAccountStatus);
                await Allowed(RolePermission.StudentsChangeAccountStatus, ChangeStatus);
                await Denied(RolePermission.StudentsProvisionAccounts, Provision, Reject);
                await Denied(RolePermission.StudentsRecoverAccounts, Reset, Unlock);
                await Revoke(RolePermission.StudentsChangeAccountStatus);
                await Grant(RolePermission.StudentsRecoverAccounts);
                await Allowed(RolePermission.StudentsRecoverAccounts, Reset, Unlock);
                await Denied(RolePermission.StudentsProvisionAccounts, Provision, Reject);
                await Denied(RolePermission.StudentsChangeAccountStatus, ChangeStatus);
                await Grant(RolePermission.StudentsProvisionAccounts);
                await Grant(RolePermission.StudentsChangeAccountStatus);
                await Revoke(RolePermission.StudentsManageAccounts);
                await Denied(RolePermission.StudentsProvisionAccounts, Provision, Reject);
                await Denied(RolePermission.StudentsChangeAccountStatus, ChangeStatus);
                await Denied(RolePermission.StudentsRecoverAccounts, Reset, Unlock);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => accounts.GetAccountsAsync());
                await Grant(RolePermission.StudentsManageAccounts);
                await Revoke(RolePermission.StudentsView);
                await Denied(RolePermission.StudentsProvisionAccounts, Provision, Reject);
                await Denied(RolePermission.StudentsChangeAccountStatus, ChangeStatus);
                await Denied(RolePermission.StudentsRecoverAccounts, Reset, Unlock);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => accounts.GetRegistrationsAsync());
                await Grant(RolePermission.StudentsView);
                await Grant(RolePermission.BooksView);
                // Staff student-record mutations must check live grants inside their own transaction.
                var students = new StudentRepository(factory, session);
                var studentInput = new StudentInput("STU-998876543", "Fixture", null, "Student", "1", "Test Street", "Test Municipality", "Test Province", "3000", new DateTime(2004, 1, 1), "Male", "09170000000", null, "fixture.record@example.invalid");
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.CreateAsync(studentInput));
                await Grant(RolePermission.StudentsAdd);
                int studentId = await students.CreateAsync(studentInput);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.UpdateAsync(studentId, studentInput with { FirstName = "Denied" }));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.DeleteAsync(studentId));
                await Grant(RolePermission.StudentsEdit);
                await Grant(RolePermission.StudentsDelete);
                Assert.True(await students.UpdateAsync(studentId, studentInput with { FirstName = "Allowed" }));
                await Revoke(RolePermission.StudentsView);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.GetAllAsync());
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.GetByIdAsync(studentId));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.GetByStudentNoAsync(studentInput.StudentNo));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.DeleteAsync(studentId));
                await Grant(RolePermission.StudentsView);
                // Catalog mutations also require live grants, independently of the UI.
                var catalog = new BookRepository(factory, session);
                var authors = new AuthorCreationRepository(factory, session);
                var categories = new CategoryRepository(factory, session);
                var categoryInput = new CategoryInput("Fixture Catalog Authorization", null);
                var authorInput = new AuthorInput("Fixture", null, "Catalog Author", "Unknown");
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => categories.CreateAsync(categoryInput));
                await Grant(RolePermission.CategoriesView);
                await Grant(RolePermission.CategoriesAdd);
                int categoryId = await categories.CreateAsync(categoryInput);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => categories.UpdateAsync(categoryId, categoryInput));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => categories.SetActiveAsync(categoryId, false));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => categories.DeleteIfUnusedAsync(categoryId));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => authors.CreateAsync(authorInput));
                var bookInput = new BookInput("9780000000080", "Fixture Catalog Authorization", null, categoryId, good, 1, 1, null, Array.Empty<int>(), new[] { "Fixture Pending Author" });
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.CreateAsync(bookInput));
                await Grant(RolePermission.AuthorsView);
                await Grant(RolePermission.AuthorsAdd);
                int authorId = await authors.CreateAsync(authorInput);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => authors.UpdateAsync(authorId, authorInput));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => authors.SetActiveAsync(authorId, false));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => authors.DeleteIfUnusedAsync(authorId));
                int bookId = await catalog.CreateAsync(bookInput);
                Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Authors WHERE FirstName=N'Fixture Pending' AND LastName=N'Author';"));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.SetActiveAsync(bookId, false));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.DeleteIfUnusedAsync(bookId));
                await Revoke(RolePermission.BooksEdit);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.UpdateAsync(bookId, bookInput));
                await Grant(RolePermission.BooksEdit);
                await Revoke(RolePermission.BooksView);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.GetAllAsync());
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.GetByIdAsync(bookId));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.GetByIsbnAsync(bookInput.Isbn));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.GetAuthorsAsync());
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.GetStatusesAsync());
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.CreateAsync(bookInput));
                await Grant(RolePermission.BooksView);
                // Revoke the real session while keeping the account and role active.
                await Grant(RolePermission.RolesView);
                await Grant(RolePermission.RolesAdd);
                Assert.True(permissions.Can(RolePermission.RolesAdd));
                Assert.True(permissions.Can(RolePermission.BooksView));
                var staffUsers = new UserRepository(factory);
                Assert.True(await staffUsers.IsCurrentStaffSessionAsync(session.Current!));
                await db.ExecuteAsync("UPDATE dbo.Users SET SessionVersion=SessionVersion+1 WHERE UserId=@user;", new { user });
                Assert.False(await staffUsers.IsCurrentStaffSessionAsync(session.Current!));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.GetByIdAsync(bookId));
                Assert.Empty(permissions.GrantedPermissions());
                Assert.Empty(permissions.GrantedRolePermissions());
                Assert.False(permissions.Can(RolePermission.BooksView));
                Assert.False(permissions.Can(RolePermission.RolesAdd));
                Assert.Throws<RolePermissionDeniedException>(() => permissions.Demand(RolePermission.RolesAdd));
                var roles = new RoleRepository(factory);
                var input = new RoleInput("Fixture Stale Session Role", null, new[] { RolePermission.BooksView });
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => roles.CreateAsync(input, actor));
                Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Roles WHERE Name=@Name;", new { input.Name }));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(Add);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(Inspect);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(Reject);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(ChangeStatus);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(Unlock);
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.CreateAsync(studentInput with { StudentNo = "STU-998876544" }));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.UpdateAsync(studentId, studentInput with { FirstName = "Stale" }));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => students.DeleteAsync(studentId));
                Assert.Equal("Allowed", await db.QuerySingleAsync<string>("SELECT FirstName FROM dbo.Students WHERE StudentId=@studentId;", new { studentId }));
                Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Students WHERE StudentNo=N'STU-998876544';"));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => catalog.UpdateAsync(bookId, bookInput));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => authors.CreateAsync(authorInput));
                await Assert.ThrowsAsync<RolePermissionDeniedException>(() => categories.CreateAsync(categoryInput));
                Assert.Equal("Fixture Catalog Authorization", await db.QuerySingleAsync<string>("SELECT Title FROM dbo.Books WHERE BookId=@bookId;", new { bookId }));
                // A newly authenticated session with the updated version can use live grants.
                session.SignIn(actor with { SessionVersion = version + 1 });
                Assert.True(permissions.Can(RolePermission.BooksView));
                Assert.True(permissions.Can(RolePermission.RolesAdd));
                Assert.True(await students.DeleteAsync(studentId));
            }
            passed = true;
        }
        finally
        {
            if (passed)
            {
                using var pooled = new SqlConnection(boot.ConnectionString); SqlConnection.ClearPool(pooled);
                await using var master = new SqlConnection(new SqlConnectionStringBuilder(boot.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
                await master.OpenAsync();
                await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
            }
        }
    }
}
