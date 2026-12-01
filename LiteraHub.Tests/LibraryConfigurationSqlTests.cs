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

public sealed class LibraryConfigurationSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }
    [StudentLifecycleSqlFact]
    public async Task PolicySaveIsAuthorizedAuditedAndRejectsStaleChanges()
    {
        string database = "LiteraHub_F75_Policy_" + Guid.NewGuid().ToString("N");
        output.WriteLine(database);
        var hasher = new BcryptPasswordHasher();
        var options = new DatabaseOptions { Server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!, Name = database };
        int credentialPrompts = 0;
        bool Confirm(string username, string password) { Interlocked.Increment(ref credentialPrompts); return true; }
        // Two independent callers target the same fresh fixture. Only one may initialize it.
        var boots = await Task.WhenAll(DatabaseBootstrapper.RunAsync(options, hasher, Confirm),
            DatabaseBootstrapper.RunAsync(options, hasher, Confirm));
        var boot = boots.Single(x => x.AppliedVersions.Count > 0);
        Assert.Equal(1, credentialPrompts);
        Assert.Single(boots, x => x.AppliedVersions.Count == 0);
        bool passed = false;
        try
        {
            Assert.Contains(24, boot.AppliedVersions);
            Assert.Contains(25, boot.AppliedVersions);
            var factory = new Factory(boot.ConnectionString);
            await using var db = factory.CreateConnection(); await db.OpenAsync();
            int owner = await db.QuerySingleAsync<int>("UPDATE dbo.Users SET MustChangePassword=0 OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;");
            long version = await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@owner", new { owner });
            var session = new SessionContext(); var actor = new UserSession(owner, "admin", "Admin", null) { SessionVersion = version }; session.SignIn(actor);
            var repo = new LibraryConfigurationRepository(factory, session, hasher);
            // A lock held on master must block another client's manual maintenance.
            await using (var gate = new SqlConnection(new SqlConnectionStringBuilder(boot.ConnectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString))
            {
                await gate.OpenAsync();
                string resource = "LiteraHub.Maintenance:" + database.ToUpperInvariant();
                int acquired = await gate.ExecuteScalarAsync<int>("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@resource,@LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=0,@DbPrincipal=N'public'; SELECT @r;", new { resource });
                Assert.True(acquired >= 0);
                await Assert.ThrowsAsync<InvalidOperationException>(() => repo.CreateVerifiedBackupAsync("NotTheOwnerPassword123!"));
            }
            // Closing the dedicated SQL connection releases its lock; normal authorization follows.
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.CreateVerifiedBackupAsync("NotTheOwnerPassword123!"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.VerifyExistingBackupAsync("not-a-backup", "NotTheOwnerPassword123!"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.TestRestoreAsync("not-a-backup", "NotTheOwnerPassword123!"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.FactoryResetAsync("NotTheOwnerPassword123!", "RESET"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.FactoryResetAsync("NotTheOwnerPassword123!", "WRONG"));
            // A correctly authenticated owner must still never drop a noncanonical database.
            await db.ExecuteAsync("UPDATE dbo.Users SET PasswordHash=@hash WHERE UserId=@owner", new { hash = hasher.Hash("ResetFixturePassword123!"), owner });
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.FactoryResetAsync("ResetFixturePassword123!", "RESET"));
            Assert.Equal(database, await db.ExecuteScalarAsync<string>("SELECT DB_NAME();"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RestoreDatabaseAsync("not-a-backup", "ResetFixturePassword123!", "RESTORE"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RestoreDatabaseAsync("not-a-backup", "ResetFixturePassword123!", "WRONG"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.RestoreDatabaseAsync("not-a-backup", "IncorrectPassword123!", "RESTORE"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SetAutomaticBackupAsync(true, "ResetFixturePassword123!"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.RunAutomaticBackupIfDueAsync());
            var state = await repo.GetDatabaseStateAsync();
            Assert.Equal(database, state.DatabaseName);
            Assert.Equal(state.ExpectedSchemaVersion, state.SchemaVersion);
            Assert.True(state.AutomaticBackupEnabled);
            // An explicit opt-out overrides the enabled-by-default policy.
            await db.ExecuteAsync("INSERT dbo.Settings(SettingKey,SettingValue) VALUES(N'AutomaticBackupEnabled',N'0');");
            Assert.False((await repo.GetDatabaseStateAsync()).AutomaticBackupEnabled);
            await db.ExecuteAsync("UPDATE dbo.Settings SET SettingValue=N'1' WHERE SettingKey=N'AutomaticBackupEnabled';");
            Assert.True((await repo.GetDatabaseStateAsync()).AutomaticBackupEnabled);
            await db.ExecuteAsync("DELETE dbo.Settings WHERE SettingKey=N'AutomaticBackupEnabled';");
            Assert.True((await repo.GetDatabaseStateAsync()).AutomaticBackupEnabled);
            Assert.Null(state.LastAutomaticBackupUtc);
            Assert.Null(state.LastAutomaticAttemptUtc);
            Assert.Null(state.AutomaticAttemptResult);
            Assert.False(string.IsNullOrWhiteSpace(state.ServerName));
            Assert.Null(state.LastRestore);
            Assert.Null(state.LastBackup);
            var initial = await repo.GetAsync(); Assert.Equal(13, initial.Count); Assert.Equal("1", initial["BlockOverdueBorrowing"]);
            var next = LibraryPolicyTests.Valid(); next["LoanDays"] = "14"; next["BlockOverdueBorrowing"] = "0";
            Assert.True(await repo.SaveAsync(initial, next));
            var saved = await repo.GetAsync(); Assert.Equal("14", saved["LoanDays"]);
            Assert.Equal("2.50", saved["FineDailyRate"]);
            Assert.Equal("0", saved["BlockOverdueBorrowing"]);
            Assert.False(await repo.SaveAsync(saved, saved));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(initial, next));
            var invalid = new Dictionary<string, string>(saved); invalid["LoanDays"] = "0";
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveAsync(saved, invalid));
            Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ActivityAudit WHERE Module=N'LibraryConfiguration' AND Action=N'Updated' AND ActorUserId=@owner", new { owner }));
            int librarian = await db.QuerySingleAsync<int>("""
                INSERT dbo.Users(Username,PasswordHash,RoleId,MustChangePassword)
                OUTPUT INSERTED.UserId SELECT N'policy.fixture',@hash,RoleId,0 FROM dbo.Roles WHERE Name=N'Librarian';
                """, new { hash = hasher.Hash("TestPassword123") });
            long librarianVersion = await db.QuerySingleAsync<long>("SELECT SessionVersion FROM dbo.Users WHERE UserId=@librarian", new { librarian });
            session.SignIn(new UserSession(librarian, "policy.fixture", "Librarian", null) { SessionVersion = librarianVersion });
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.GetAsync());
            await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) SELECT RoleId,N'LibraryConfigurationView' FROM dbo.Roles WHERE Name=N'Librarian';");
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.GetAsync());
            await db.ExecuteAsync("INSERT dbo.RolePermissions(RoleId,PermissionKey) SELECT RoleId,N'LibraryConfigurationEdit' FROM dbo.Roles WHERE Name=N'Librarian';");
            var permissions = new PermissionService(session, new RoleRepository(factory));
            Assert.False(permissions.Can(RolePermission.LibraryConfigurationView));
            Assert.False(permissions.Can(RolePermission.LibraryConfigurationEdit));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.SaveAsync(saved, next));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.CreateVerifiedBackupAsync("TestPassword123"));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.GetBackupHistoryAsync());
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.GetDatabaseStateAsync());
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.VerifyExistingBackupAsync("not-a-backup", "TestPassword123"));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.TestRestoreAsync("not-a-backup", "TestPassword123"));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.FactoryResetAsync("TestPassword123", "RESET"));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.SetAutomaticBackupAsync(true, "TestPassword123"));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.RunAutomaticBackupIfDueAsync());
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.RestoreDatabaseAsync("not-a-backup", "TestPassword123", "RESTORE"));
            session.SignIn(actor with { SessionVersion = version + 1 });
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.CreateVerifiedBackupAsync("NotTheOwnerPassword123!"));
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.GetAsync());
            session.SignIn(new UserSession(owner, "admin", "Borrower", 1) { SessionVersion = version });
            await Assert.ThrowsAsync<RolePermissionDeniedException>(() => repo.GetAsync());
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
