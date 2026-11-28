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

// Opt-in only: never points to the normal LiteraHub database.
public sealed class StudentLifecycleSqlFactAttribute : FactAttribute
{
    public StudentLifecycleSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")))
            Skip = "Set LITERAHUB_TEST_SQL_SERVER to run the isolated SQL lifecycle test.";
    }
}

public sealed class StudentAccountLifecycleSqlTests(ITestOutputHelper output)
{
    private sealed class Factory(string connectionString) : IDbConnectionFactory
    {
        public DbConnection CreateConnection() => new SqlConnection(connectionString);
    }

    [StudentLifecycleSqlFact]
    public async Task RecordRestoreEnablesOnlyAccountsDisabledByRecordArchive()
    {
        string server = Environment.GetEnvironmentVariable("LITERAHUB_TEST_SQL_SERVER")!;
        string database = "LiteraHub_F71_Test_" + Guid.NewGuid().ToString("N");
        output.WriteLine("Isolated test database: " + database);
        var hasher = new BcryptPasswordHasher();
        var boot = await DatabaseBootstrapper.RunAsync(new DatabaseOptions { Server = server, Name = database }, hasher, (_, _) => true);
        Assert.Contains(16, boot.AppliedVersions);
        var factory = new Factory(boot.ConnectionString);
        var session = new SessionContext();
        await using var db = factory.CreateConnection();
        await db.OpenAsync();
        // This changes only the newly created test fixture, never a real owner account.
        int ownerId = await db.QuerySingleAsync<int>("""
            UPDATE dbo.Users SET MustChangePassword=0
            OUTPUT INSERTED.UserId WHERE IsSystemOwner=1;
            """);
        session.SignIn(new UserSession(ownerId, "admin", "Admin", null));
        var students = new StudentRepository(factory, session);
        var accounts = new StudentAccountRepository(factory, hasher, session);
        var users = new UserRepository(factory);
        StudentInput Input(string number, string firstName) => new(number, firstName, null, "Fixture",
            "1", "Test Street", "Test Municipality", "Test Province", "3000", new DateTime(2004, 1, 1),
            "Male", "09170000000", null, number + "@example.invalid");
        int a = await students.CreateAsync(Input("STU-100000001", "Automatic"));
        int b = await students.CreateAsync(Input("STU-100000002", "Manual"));
        int c = await students.CreateAsync(Input("STU-100000003", "NoAccount"));
        var accountA = await accounts.ProvisionAsync(a, true);
        var accountB = await accounts.ProvisionAsync(b, true);
        var before = (await users.GetByIdAsync(accountA.UserId))!;
        Assert.True(before.IsActive);
        await accounts.SetActiveAsync(accountB.UserId, false);
        Assert.True((await students.GetByIdAsync(b))!.IsActive);
        Assert.True(await students.SetActiveAsync(a, false));
        Assert.True(await students.SetActiveAsync(b, false));
        Assert.True(await students.SetActiveAsync(c, false));
        var archived = await accounts.GetAccountsAsync();
        Assert.True(archived.Single(x => x.StudentId == a).DisabledByStudentArchive);
        Assert.False(archived.Single(x => x.StudentId == b).DisabledByStudentArchive);
        Assert.False((await users.GetByIdAsync(accountA.UserId))!.IsActive);
        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.SetActiveAsync(accountA.UserId, true));
        Assert.True(await students.SetActiveAsync(a, true));
        Assert.True(await students.SetActiveAsync(b, true));
        Assert.True(await students.SetActiveAsync(c, true));
        var restored = (await users.GetByIdAsync(accountA.UserId))!;
        Assert.True(restored.IsActive);
        Assert.Equal(before.SessionVersion + 2, restored.SessionVersion);
        Assert.Equal(before.PasswordHash, restored.PasswordHash);
        Assert.Equal(before.MustChangePassword, restored.MustChangePassword);
        Assert.False((await users.GetByIdAsync(accountB.UserId))!.IsActive);
        var rows = await accounts.GetAccountsAsync();
        Assert.False(rows.Single(x => x.StudentId == a).DisabledByStudentArchive);
        Assert.False(rows.Single(x => x.StudentId == b).DisabledByStudentArchive);
        Assert.Null(rows.Single(x => x.StudentId == c).UserId);
        var actions = (await db.QueryAsync<string>("""
            SELECT Action FROM dbo.ActivityAudit
            WHERE Module=N'StudentAccounts' AND EntityId=@UserId ORDER BY AuditId;
            """, new { accountA.UserId })).ToArray();
        Assert.Contains("Archived", actions);
        Assert.Contains("Restored", actions);
        await accounts.SetActiveAsync(accountB.UserId, true);
        Assert.True((await users.GetByIdAsync(accountB.UserId))!.IsActive);
        // Leave the uniquely named fixture available for SSMS inspection. No DROP DATABASE.
    }
}
