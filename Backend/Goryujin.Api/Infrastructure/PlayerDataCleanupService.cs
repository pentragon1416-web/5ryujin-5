using Npgsql;

namespace Goryujin.Api.Infrastructure;

public sealed class PlayerDataCleanupService(
    GoryujinDatabase database,
    ILogger<PlayerDataCleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await AnonymizeExpiredPlayersAsync(stoppingToken);

        using var timer = new PeriodicTimer(CleanupInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await AnonymizeExpiredPlayersAsync(stoppingToken);
        }
    }

    private async Task AnonymizeExpiredPlayersAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await using NpgsqlConnection connection =
                await database.OpenConnectionAsync(cancellationToken);
            const string sql = """
                WITH expired_members AS
                (
                    SELECT m.member_id
                    FROM members m
                    WHERE m.anonymized_at IS NULL
                      AND COALESCE(m.last_played_at, m.registered_at)
                          <= now() - @retentionPeriod
                      AND NOT EXISTS
                      (
                          SELECT 1
                          FROM matches active_match
                          WHERE (active_match.player1_id = m.member_id
                                 OR active_match.player2_id = m.member_id)
                            AND active_match.status IN ('waiting', 'playing')
                      )
                ),
                deleted_sessions AS
                (
                    DELETE FROM auth_sessions sessions
                    USING expired_members expired
                    WHERE sessions.member_id = expired.member_id
                )
                UPDATE members member
                SET nickname = 'deleted-' || lower(member.member_id),
                    pin_salt = decode(md5(member.member_id || '-salt'), 'hex'),
                    pin_hash = decode(md5(member.member_id || '-hash'), 'hex'),
                    pin_iterations = 1,
                    is_active = false,
                    anonymized_at = now()
                FROM expired_members expired
                WHERE member.member_id = expired.member_id
                """;
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("retentionPeriod", RetentionPeriod);
            int anonymizedCount = await command.ExecuteNonQueryAsync(
                cancellationToken);

            if (anonymizedCount > 0)
            {
                logger.LogInformation(
                    "Anonymized personal data for {AnonymizedCount} inactive players.",
                    anonymizedCount);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to anonymize expired player data.");
        }
    }
}
