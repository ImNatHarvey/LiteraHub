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

public sealed class StaffNotificationSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task AlertEpisodesAreDeduplicatedReadPerRecipientAndRestrictedByLivePermissions()
    {
        string database = "LiteraHub_F84_Notice_" + Guid.NewGuid().ToString("N");
        output.WriteLine("Isolated notification database: " + database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions
        {
            Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!,
            Name = database
        }, hasher, (_, _) => true);
        bool passed = false;
        try
        {
            Assert.Contains(28, boot.AppliedVersions);
            var factory = new Factory(boot.ConnectionString);
            await using (var db = factory.CreateConnection())
            {
                await db.OpenAsync();
                int role = await db.QuerySingleAsync<int>("INSERT dbo.Roles(Name,IsSystem,IsActive) OUTPUT INSERTED.RoleId VALUES(N'Fixture Notices',0,1)");
                await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) VALUES(@role,N'BooksView')", new { role });
                async Task<(int user, SessionContext session)> Account(string username)
                {
                    int user = await db.QuerySingleAsync<int>("INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword) OUTPUT INSERTED.UserId VALUES(@username,@hash,@role,0)", new { username, hash = hasher.Hash("FixturePassword123"), role });
                    long version = await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@user", new { user });
                    var session = new SessionContext(); session.SignIn(new UserSession(user, username, "Fixture Notices", null) { SessionVersion = version });
                    return (user, session);
                }
                var a = await Account("fixture.notice.a"); var b = await Account("fixture.notice.b");
                var first = new StaffNotificationRepository(factory, a.session); var second = new StaffNotificationRepository(factory, b.session);
                int book;
                // Inventory initialization and title creation must share a transaction.
                await using (var tx = await db.BeginTransactionAsync())
                {
                    book = await db.QuerySingleAsync<int>("""
                        INSERT dbo.Books(Isbn,Title,CategoryId,TotalCopies,AvailableCopies,StatusId)
                        OUTPUT INSERTED.BookId SELECT '9780000000987',N'Notification fixture',MIN(CategoryId),1,1,(SELECT StatusId FROM dbo.BookStatuses WHERE Name=N'Good') FROM dbo.Categories;
                        """, transaction: tx);
                    await db.ExecuteAsync("EXEC dbo.InitializeBookInventory @BookId=@book", new { book }, tx);
                    await tx.CommitAsync();
                }
                async Task<StaffNoticeRow> Find(StaffNotificationRepository repo) => Assert.Single((await repo.GetPageAsync(pageSize: 100)).Rows, x => x.Kind == "low-stock" && x.EntityId == book && x.ResolvedAt is null);
                var before = await Find(first);
                await Task.WhenAll(first.GetGroupsAsync(), first.GetGroupsAsync());
                Assert.Equal(before.NotificationId, (await Find(first)).NotificationId);
                var other = await Find(second);
                Assert.NotEqual(before.NotificationId, other.NotificationId);
                await first.MarkReadAsync(before.NotificationId, "low-stock", before.NotificationId);
                Assert.NotNull((await Find(first)).ReadAt);
                Assert.Null((await Find(second)).ReadAt);
                // A foreign ID must not change the other recipient's row.
                await first.MarkReadAsync(other.NotificationId, "low-stock", other.NotificationId);
                Assert.Null((await Find(second)).ReadAt);
                await db.ExecuteAsync("UPDATE dbo.Books SET IsActive=0 WHERE BookId=@book", new { book });
                var history = await first.GetPageAsync(pageSize: 100);
                Assert.NotNull(Assert.Single(history.Rows, x => x.NotificationId == before.NotificationId).ResolvedAt);
                await db.ExecuteAsync("UPDATE dbo.Books SET IsActive=1 WHERE BookId=@book", new { book });
                var recurring = await Find(first); Assert.NotEqual(before.NotificationId, recurring.NotificationId); Assert.Null(recurring.ReadAt);
                await first.MarkReadAsync(before.NotificationId); Assert.Null((await Find(first)).ReadAt);
                var current = await first.GetPageAsync(); await first.MarkReadAsync(current.ThroughId);
                Assert.Equal(0, (await first.GetPageAsync()).Unread);
                await db.ExecuteAsync("DELETE dbo.RolePermissions WHERE RoleId=@role AND PermissionKey=N'BooksView'", new { role });
                Assert.Empty(await first.GetGroupsAsync()); Assert.Empty((await first.GetPageAsync()).Rows);
                await db.ExecuteAsync("UPDATE dbo.Users SET SessionVersion=SessionVersion+1 WHERE UserId=@user", new { user = a.user });
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => first.GetGroupsAsync());
            }
            passed = true;
        }
        finally
        {
            if (passed)
            {
                using var pooled = new SqlConnection(boot.ConnectionString); SqlConnection.ClearPool(pooled);
                await using var master = new SqlConnection(new SqlConnectionStringBuilder(boot.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
                await master.OpenAsync(); await master.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
            }
        }
    }
}
