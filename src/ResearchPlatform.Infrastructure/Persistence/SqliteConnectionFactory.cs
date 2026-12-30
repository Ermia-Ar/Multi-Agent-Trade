using Microsoft.Data.Sqlite;

namespace ResearchPlatform.Infrastructure.Persistence;

/// <summary>
/// Opens SQLite connections with <c>PRAGMA foreign_keys = ON;</c> and
/// <c>PRAGMA recursive_triggers = ON;</c> consistently enforced so append-only
/// triggers fire even on <c>INSERT OR REPLACE</c> conflict resolution.
/// </summary>
public sealed class SqliteConnectionFactory
{
    private const string ConnectionPragmasSql = """
        PRAGMA foreign_keys = ON;
        PRAGMA recursive_triggers = ON;
        """;

    public string ConnectionString { get; }

    public SqliteConnectionFactory(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("SQLite connection string cannot be null, empty, or whitespace.", nameof(connectionString));
        }

        ConnectionString = connectionString;
    }

    public SqliteConnection CreateOpenConnection()
    {
        var connection = new SqliteConnection(ConnectionString);
        try
        {
            connection.Open();
            using var pragmaCommand = connection.CreateCommand();
            pragmaCommand.CommandText = ConnectionPragmasSql;
            pragmaCommand.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public async Task<SqliteConnection> CreateOpenConnectionAsync(CancellationToken ct = default)
    {
        var connection = new SqliteConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var pragmaCommand = connection.CreateCommand();
            pragmaCommand.CommandText = ConnectionPragmasSql;
            await pragmaCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
