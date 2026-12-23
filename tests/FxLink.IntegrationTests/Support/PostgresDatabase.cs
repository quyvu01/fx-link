using Testcontainers.PostgreSql;

namespace FxLink.IntegrationTests.Support;

// The PostgreSQL the EF Core tests run against: one container for the whole run, and a database of its own per test
// (CreateDatabaseAsync), so tests never see each other's rows.
//
// To use a server that is already running set FXLINK_POSTGRES_CONNECTION (a connection string that may create
// databases); no container is started then.
public static class PostgresDatabase
{
    private static readonly Lazy<Task<string>> Started = new(StartAsync);

    // A new, empty database, and the connection string to it.
    public static async Task<string> CreateDatabaseAsync()
    {
        var server = await Started.Value;
        var name = $"fxlink_{Guid.NewGuid():N}";
        await using var connection = new Npgsql.NpgsqlConnection(server);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE \"{name}\"";
        await command.ExecuteNonQueryAsync();
        return new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false }.ConnectionString;
    }

    private static async Task<string> StartAsync()
    {
        if (Environment.GetEnvironmentVariable("FXLINK_POSTGRES_CONNECTION") is { Length: > 0 } external)
            return external;

        var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        ProcessLifetime.Dispose(container);
        await container.StartAsync();
        return container.GetConnectionString();
    }
}
