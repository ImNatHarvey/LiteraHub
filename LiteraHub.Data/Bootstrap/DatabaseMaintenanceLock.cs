using Dapper;
using Microsoft.Data.SqlClient;

namespace LiteraHub.Data.Bootstrap;

internal sealed class DatabaseMaintenanceLock : IAsyncDisposable
{
    private readonly SqlConnection _connection;
    private DatabaseMaintenanceLock(SqlConnection connection) => _connection = connection;

    internal static async Task<DatabaseMaintenanceLock?> TryAcquireAsync(string connectionString, int waitMilliseconds = 0)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        string resource = "LiteraHub.Maintenance:" + builder.InitialCatalog.ToUpperInvariant();
        builder.InitialCatalog = "master";
        builder.Pooling = false;
        var connection = new SqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync();
            int result = await connection.ExecuteScalarAsync<int>("""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource=@resource, @LockMode=N'Exclusive',
                    @LockOwner=N'Session', @LockTimeout=@waitMilliseconds, @DbPrincipal=N'public';
                SELECT @result;
                """, new { resource, waitMilliseconds }, commandTimeout: Math.Max(15, waitMilliseconds / 1000 + 10));
            if (result >= 0) return new DatabaseMaintenanceLock(connection);
            await connection.DisposeAsync();
            if (result == -1) return null;
            throw new InvalidOperationException("SQL Server could not acquire the database maintenance lock.");
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    internal static async Task<DatabaseMaintenanceLock> AcquireAsync(string connectionString, int waitMilliseconds = 0) =>
        await TryAcquireAsync(connectionString, waitMilliseconds)
        ?? throw new InvalidOperationException("Another LiteraHub database maintenance or startup operation is running. Try again after it finishes.");

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
