using Npgsql;

namespace Goryujin.Api.Infrastructure;

public sealed class GoryujinDatabase
{
    private readonly string connectionString;

    public GoryujinDatabase(IConfiguration configuration)
    {
        connectionString = configuration.GetConnectionString("Goryujin")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Goryujin is required.");
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    public async Task InitializeAsync(
        CancellationToken cancellationToken = default)
    {
        string schemaPath = Path.Combine(
            AppContext.BaseDirectory,
            "Database",
            "schema.sql");
        string sql = await File.ReadAllTextAsync(
            schemaPath,
            cancellationToken);

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
