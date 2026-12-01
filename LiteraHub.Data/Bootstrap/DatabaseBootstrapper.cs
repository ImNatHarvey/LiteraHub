using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using LiteraHub.Core.Interfaces;
using LiteraHub.Core.Settings;
using Microsoft.Data.SqlClient;

namespace LiteraHub.Data.Bootstrap;

public static class DatabaseBootstrapper
{
    private const string AdminUsername = "admin";

    private const string CreateVersionTableSql = """
        IF OBJECT_ID(N'dbo.SchemaVersion', N'U') IS NULL
        CREATE TABLE dbo.SchemaVersion (
            Version     INT NOT NULL CONSTRAINT PK_SchemaVersion PRIMARY KEY,
            Description NVARCHAR(200) NOT NULL,
            AppliedAt   DATETIME2(0) NOT NULL CONSTRAINT DF_SchemaVersion_AppliedAt DEFAULT SYSUTCDATETIME()
        );
        """;

    public static async Task<BootstrapResult> RunAsync(DatabaseOptions options, IPasswordHasher hasher, Func<string, string, bool> confirmInitialCredential)
    {
        if (!Regex.IsMatch(options.Name, "^[A-Za-z0-9_]{1,128}$") ||
            new[] { "master", "model", "msdb", "tempdb" }.Contains(options.Name, StringComparer.OrdinalIgnoreCase))
            throw new DatabaseBootstrapException(
                "Choose a non-system database name of 1–128 letters, digits or underscores.");

        // Never silently select a second SQL Server instance: a database with the same
        // name on another instance is not the same library.
        string server = options.Server;
        if (string.IsNullOrWhiteSpace(server))
            throw new DatabaseBootstrapException("Configure the SQL Server in appsettings.json.");
        string connectionString = BuildConnectionString(server, options.Name);

        try
        {
            // Serialize initialization and maintenance even while the target database does not exist.
            await using var gate = await DatabaseMaintenanceLock.AcquireAsync(connectionString, 30000);
            // 2) Create the database if missing.
            await using (var master = new SqlConnection(BuildConnectionString(server, "master")))
            {
                await master.OpenAsync();
                await master.ExecuteAsync(
                    $"IF DB_ID(N'{options.Name}') IS NULL CREATE DATABASE [{options.Name}] COLLATE SQL_Latin1_General_CP1_CI_AS;");
            }

            // 3) Migrate, seed admin, summarize.
            var applied = await ApplyMigrationsAsync(connectionString);
            await SeedAdminAsync(connectionString, hasher, confirmInitialCredential);
            var summary = await GetSummaryAsync(connectionString);

            return new BootstrapResult(server, connectionString, applied, summary);
        }
        catch (DatabaseBootstrapException)
        {
            throw;
        }
        catch (SqlException ex)
        {
            throw new DatabaseBootstrapException($"Database setup failed on {server}. Check the configured SQL Server; no fallback server was used. {ex.Message}", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new DatabaseBootstrapException($"Database setup could not continue on {server}: {ex.Message}", ex);
        }
    }

    private static string BuildConnectionString(string server, string database)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = database,
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 5
        };
        return builder.ConnectionString;
    }

    private static async Task<IReadOnlyList<int>> ApplyMigrationsAsync(string connectionString)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await conn.ExecuteAsync(CreateVersionTableSql);

        var done = (await conn.QueryAsync<int>("SELECT Version FROM dbo.SchemaVersion")).ToHashSet();
        var appliedNow = new List<int>();

        foreach (var migration in Migrations.All.OrderBy(m => m.Version))
        {
            if (done.Contains(migration.Version)) continue;

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                foreach (var statement in migration.Statements)
                    await conn.ExecuteAsync(statement, transaction: tx);

                await conn.ExecuteAsync(
                    "INSERT INTO dbo.SchemaVersion (Version, Description) VALUES (@Version, @Description)",
                    new { migration.Version, migration.Description },
                    tx);

                await tx.CommitAsync();
                appliedNow.Add(migration.Version);
            }
            catch (SqlException ex)
            {
                throw new DatabaseBootstrapException(
                    $"Migration {migration.Version} ({migration.Description}) failed: {ex.Message}", ex);
            }
        }

        return appliedNow;
    }

    private static async Task SeedAdminAsync(string connectionString, IPasswordHasher hasher, Func<string, string, bool> confirmInitialCredential)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();

        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var userCount = await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.Users WITH (UPDLOCK, HOLDLOCK)", transaction: tx);
        if (userCount == 0)
        {
            // Provision only on an empty database; never replace an existing owner credential.
            string temporaryPassword = "Aa1!" + RandomNumberGenerator.GetHexString(32);
            if (!confirmInitialCredential(AdminUsername, temporaryPassword))
                throw new DatabaseBootstrapException("Initial account setup was cancelled. Restart LiteraHub to try again.");
            var adminRoleId = await conn.ExecuteScalarAsync<int>(
                "SELECT RoleId FROM dbo.Roles WHERE Name=N'Admin' AND IsActive=1 AND IsSystem=1", transaction: tx);
            var ownerId = await conn.ExecuteScalarAsync<int>("""
                INSERT dbo.Users (Username,PasswordHash,RoleId,MustChangePassword,IsSystemOwner)
                OUTPUT INSERTED.UserId VALUES (@Username,@Hash,@RoleId,1,1);
                """, new { Username = AdminUsername, Hash = hasher.Hash(temporaryPassword), RoleId = adminRoleId }, tx);
            await conn.ExecuteAsync("""
                INSERT dbo.SystemOwnerAnchor(SingletonId,UserId,IsSystemOwner,RoleId,IsActive)
                VALUES (1,@ownerId,1,@adminRoleId,1);
                """, new { ownerId, adminRoleId }, tx);
        }
        int validOwner = await conn.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM dbo.SystemOwnerAnchor a JOIN dbo.Users u ON u.UserId=a.UserId
            JOIN dbo.Roles r ON r.RoleId=u.RoleId
            WHERE a.SingletonId=1 AND u.IsSystemOwner=1 AND u.IsActive=1
                AND r.Name=N'Admin' AND r.IsActive=1 AND r.IsSystem=1;
            """, transaction: tx);
        if (validOwner != 1)
            throw new DatabaseBootstrapException("System Owner integrity check failed. Restore a verified database backup.");
        await tx.CommitAsync();
    }

    private static async Task<BootstrapSummary> GetSummaryAsync(string connectionString)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        return await conn.QuerySingleAsync<BootstrapSummary>(
            """
            SELECT
                (SELECT COUNT(*) FROM sys.tables)        AS TableCount,
                (SELECT COUNT(*) FROM dbo.Roles)         AS RoleCount,
                (SELECT COUNT(*) FROM dbo.BookStatuses)  AS StatusCount,
                (SELECT COUNT(*) FROM dbo.Categories)    AS CategoryCount,
                (SELECT COUNT(*) FROM dbo.Users)         AS UserCount;
            """);
    }
}