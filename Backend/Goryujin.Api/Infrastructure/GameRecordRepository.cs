using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Goryujin.Api.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace Goryujin.Api.Infrastructure;

public enum GameRecordWriteResult
{
    Success,
    NotFound,
    Forbidden,
    Invalid,
    Conflict
}

public sealed record GameRecordWriteResponse(
    GameRecordWriteResult Result,
    GameRecordResponse? Record = null,
    string? Error = null);

public sealed class GameRecordRepository(GoryujinDatabase database)
{
    private const string FormatVersion = "goryujin-record-v1";
    private const int MaxVisibleRecordCount = 12;

    public async Task<GameRecordWriteResponse> SaveAsync(
        Guid matchId,
        string memberId,
        SaveGameRecordRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Moves is null || request.Moves.Count > 512)
        {
            return new GameRecordWriteResponse(
                GameRecordWriteResult.Invalid,
                Error: "Moves must contain between 0 and 512 entries.");
        }

        string suppliedHash = request.RecordHash?.Trim().ToLowerInvariant()
            ?? string.Empty;
        string calculatedHash = CalculateHash(request.Moves);
        if (suppliedHash != calculatedHash)
        {
            return new GameRecordWriteResponse(
                GameRecordWriteResult.Invalid,
                Error: "RecordHash does not match the submitted moves.");
        }

        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken);

        const string matchSql = """
            SELECT player1_id, player2_id
            FROM matches
            WHERE match_id = @matchId
            FOR UPDATE
            """;
        string? player1Id;
        string? player2Id;
        await using (var matchCommand = new NpgsqlCommand(
            matchSql, connection, transaction))
        {
            matchCommand.Parameters.AddWithValue("matchId", matchId);
            await using NpgsqlDataReader reader =
                await matchCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return new GameRecordWriteResponse(GameRecordWriteResult.NotFound);
            }

            player1Id = reader.IsDBNull(0) ? null : reader.GetString(0);
            player2Id = reader.GetString(1);
        }

        if (memberId != player1Id && memberId != player2Id)
        {
            return new GameRecordWriteResponse(GameRecordWriteResult.Forbidden);
        }

        string movesJson = JsonSerializer.Serialize(request.Moves);
        const string insertSql = """
            INSERT INTO game_records
                (match_id, record_hash, moves_json, move_count)
            VALUES
                (@matchId, @recordHash, @movesJson, @moveCount)
            ON CONFLICT (match_id) DO NOTHING
            """;
        await using (var insertCommand = new NpgsqlCommand(
            insertSql, connection, transaction))
        {
            insertCommand.Parameters.AddWithValue("matchId", matchId);
            insertCommand.Parameters.AddWithValue("recordHash", calculatedHash);
            insertCommand.Parameters.Add(
                "movesJson", NpgsqlDbType.Jsonb).Value = movesJson;
            insertCommand.Parameters.AddWithValue("moveCount", request.Moves.Count);
            await insertCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        const string existingSql = """
            SELECT record_hash
            FROM game_records
            WHERE match_id = @matchId
            """;
        string existingHash;
        await using (var existingCommand = new NpgsqlCommand(
            existingSql, connection, transaction))
        {
            existingCommand.Parameters.AddWithValue("matchId", matchId);
            existingHash = (string)(await existingCommand.ExecuteScalarAsync(
                cancellationToken))!;
        }

        if (existingHash != calculatedHash)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new GameRecordWriteResponse(
                GameRecordWriteResult.Conflict,
                Error: "A different record is already stored for this match.");
        }

        const string hideOldRecordsSql = """
            UPDATE game_records
            SET hidden_at = COALESCE(hidden_at, now())
            WHERE match_id IN
            (
                SELECT r.match_id
                FROM game_records r
                JOIN matches m ON m.match_id = r.match_id
                WHERE m.status = 'completed'
                  AND r.hidden_at IS NULL
                ORDER BY m.completed_at DESC, r.match_id
                OFFSET @maxVisibleRecordCount
            )
            """;
        await using (var hideOldRecordsCommand = new NpgsqlCommand(
            hideOldRecordsSql, connection, transaction))
        {
            hideOldRecordsCommand.Parameters.AddWithValue(
                "maxVisibleRecordCount", MaxVisibleRecordCount);
            await hideOldRecordsCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        GameRecordResponse? saved = await GetStoredAsync(
            connection, matchId, requireCompleted: false, cancellationToken);
        return new GameRecordWriteResponse(GameRecordWriteResult.Success, saved);
    }

    public async Task<IReadOnlyList<GameRecordSummaryResponse>> ListAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        const string sql = """
            SELECT r.match_id, m.completed_at, m.player1_id, m.player2_id,
                   CASE WHEN p1.anonymized_at IS NULL
                        THEN p1.nickname ELSE '削除済みプレイヤー' END,
                   CASE WHEN p2.anonymized_at IS NULL
                        THEN p2.nickname ELSE '削除済みプレイヤー' END,
                   m.winner, r.move_count
            FROM game_records r
            JOIN matches m ON m.match_id = r.match_id
            JOIN members p1 ON p1.member_id = m.player1_id
            JOIN members p2 ON p2.member_id = m.player2_id
            WHERE m.status = 'completed'
              AND r.hidden_at IS NULL
            ORDER BY m.completed_at DESC, r.match_id
            LIMIT @limit
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("limit", limit);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var records = new List<GameRecordSummaryResponse>();
        while (await reader.ReadAsync(cancellationToken))
        {
            records.Add(new GameRecordSummaryResponse(
                reader.GetGuid(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetInt32(7)));
        }

        return records;
    }

    public async Task<GameRecordResponse?> GetAsync(
        Guid matchId,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        return await GetStoredAsync(
            connection, matchId, requireCompleted: true, cancellationToken);
    }

    public async Task<GameRecordWriteResult> HideAsync(
        Guid matchId,
        string memberId,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);

        const string participantSql = """
            SELECT m.player1_id, m.player2_id
            FROM matches m
            JOIN game_records r ON r.match_id = m.match_id
            WHERE m.match_id = @matchId
            """;
        await using (var participantCommand = new NpgsqlCommand(
            participantSql, connection))
        {
            participantCommand.Parameters.AddWithValue("matchId", matchId);
            await using NpgsqlDataReader reader =
                await participantCommand.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return GameRecordWriteResult.NotFound;
            }

            string? player1Id = reader.IsDBNull(0) ? null : reader.GetString(0);
            string player2Id = reader.GetString(1);
            if (memberId != player1Id && memberId != player2Id)
            {
                return GameRecordWriteResult.Forbidden;
            }
        }

        const string hideSql = """
            UPDATE game_records
            SET hidden_at = COALESCE(hidden_at, now())
            WHERE match_id = @matchId
            """;
        await using var hideCommand = new NpgsqlCommand(hideSql, connection);
        hideCommand.Parameters.AddWithValue("matchId", matchId);
        await hideCommand.ExecuteNonQueryAsync(cancellationToken);
        return GameRecordWriteResult.Success;
    }

    private static async Task<GameRecordResponse?> GetStoredAsync(
        NpgsqlConnection connection,
        Guid matchId,
        bool requireCompleted,
        CancellationToken cancellationToken)
    {
        string sql = """
            SELECT r.match_id, COALESCE(m.completed_at, r.created_at),
                   m.player1_id, m.player2_id, COALESCE(m.winner, ''),
                   r.record_hash, r.moves_json::text
            FROM game_records r
            JOIN matches m ON m.match_id = r.match_id
            WHERE r.match_id = @matchId
              AND r.hidden_at IS NULL
            """;
        if (requireCompleted)
        {
            sql += " AND m.status = 'completed'";
        }

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("matchId", matchId);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        IReadOnlyList<RecordMove> moves =
            JsonSerializer.Deserialize<List<RecordMove>>(reader.GetString(6)) ?? [];
        return new GameRecordResponse(
            reader.GetGuid(0),
            reader.GetFieldValue<DateTimeOffset>(1),
            reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            moves);
    }

    private static string CalculateHash(IReadOnlyList<RecordMove> moves)
    {
        var source = new StringBuilder();
        source.Append(FormatVersion).Append('\n');
        source.Append(moves.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        for (int index = 0; index < moves.Count; index++)
        {
            RecordMove move = moves[index];
            source.Append(index.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(move.Turn.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(move.Player ? '1' : '0').Append('|')
                .Append(move.PieceType.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(move.Rotation.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(move.Flipped ? '1' : '0').Append('|')
                .Append(move.X.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(move.Y.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(move.Touchdown ? '1' : '0').Append('\n');
        }

        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(source.ToString())))
            .ToLowerInvariant();
    }
}
