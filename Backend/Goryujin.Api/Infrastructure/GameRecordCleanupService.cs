using Npgsql;

namespace Goryujin.Api.Infrastructure;

public sealed class GameRecordCleanupService(
    GoryujinDatabase database,
    ILogger<GameRecordCleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await DeleteExpiredRecordsAsync(stoppingToken);

        using var timer = new PeriodicTimer(CleanupInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await DeleteExpiredRecordsAsync(stoppingToken);
        }
    }

    private async Task DeleteExpiredRecordsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using NpgsqlConnection connection =
                await database.OpenConnectionAsync(cancellationToken);
            const string sql = """
                DELETE FROM game_records
                WHERE hidden_at IS NOT NULL
                  AND hidden_at <= now() - @retentionPeriod
                """;
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("retentionPeriod", RetentionPeriod);
            int deletedCount = await command.ExecuteNonQueryAsync(cancellationToken);

            if (deletedCount > 0)
            {
                logger.LogInformation(
                    "Permanently deleted {DeletedCount} game records hidden for at least 30 days.",
                    deletedCount);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to delete expired game records.");
        }
    }
}
