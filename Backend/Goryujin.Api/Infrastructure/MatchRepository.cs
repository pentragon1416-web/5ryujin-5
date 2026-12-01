using Goryujin.Api.Contracts;
using Goryujin.Api.Domain;
using Npgsql;

namespace Goryujin.Api.Infrastructure;

public enum MatchWriteResult
{
    Success,
    NotFound,
    Forbidden,
    Conflict
}

public sealed record MatchWriteResponse(
    MatchWriteResult Result,
    MatchResponse? Match = null,
    string? Error = null);

public sealed class MatchRepository(GoryujinDatabase database)
{
    public async Task<IReadOnlyList<MatchResponse>> GetDisputedAsync(
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        const string sql = """
            SELECT match_id, room_number, game_level, turn_time,
                   player1_id, player2_id, status, winner,
                   player1_rating_before, player1_rating_after,
                   player2_rating_before, player2_rating_after
            FROM matches
            WHERE status = 'disputed'
            ORDER BY created_at
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        var matches = new List<MatchResponse>();
        while (await reader.ReadAsync(cancellationToken))
        {
            matches.Add(ReadMatch(reader));
        }

        return matches;
    }

    public async Task<MatchResponse> CreateAsync(
        string player2Id,
        CreateMatchRequest request,
        CancellationToken cancellationToken)
    {
        Guid matchId = Guid.NewGuid();
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        const string sql = """
            INSERT INTO matches
                (match_id, room_number, game_level, turn_time, player2_id)
            VALUES
                (@matchId, @roomNumber, @gameLevel, @turnTime, @player2Id)
            RETURNING match_id, room_number, game_level, turn_time,
                      player1_id, player2_id, status, winner,
                      player1_rating_before, player1_rating_after,
                      player2_rating_before, player2_rating_after
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("matchId", matchId);
        command.Parameters.AddWithValue("roomNumber", request.RoomNumber);
        command.Parameters.AddWithValue("gameLevel", request.GameLevel);
        command.Parameters.AddWithValue("turnTime", request.TurnTime);
        command.Parameters.AddWithValue("player2Id", player2Id);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return ReadMatch(reader);
    }

    public async Task<MatchWriteResponse> JoinAsync(
        Guid matchId,
        string player1Id,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken);

        MatchRow? current = await LoadForUpdateAsync(
            connection,
            transaction,
            matchId,
            cancellationToken);
        if (current is null)
        {
            return new MatchWriteResponse(MatchWriteResult.NotFound);
        }

        if (current.Player2Id == player1Id)
        {
            return new MatchWriteResponse(
                MatchWriteResult.Conflict,
                Error: "A member cannot play against themselves.");
        }

        if (current.Status != "waiting" || current.Player1Id is not null)
        {
            return new MatchWriteResponse(
                MatchWriteResult.Conflict,
                Error: "The match is no longer available.");
        }

        const string sql = """
            UPDATE matches
            SET player1_id = @player1Id,
                status = 'playing',
                started_at = now()
            WHERE match_id = @matchId
            RETURNING match_id, room_number, game_level, turn_time,
                      player1_id, player2_id, status, winner,
                      player1_rating_before, player1_rating_after,
                      player2_rating_before, player2_rating_after
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("player1Id", player1Id);
        command.Parameters.AddWithValue("matchId", matchId);
        MatchResponse match;
        await using (NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            match = ReadMatch(reader);
        }

        await transaction.CommitAsync(cancellationToken);
        return new MatchWriteResponse(MatchWriteResult.Success, match);
    }

    public async Task<MatchResponse?> GetAsync(
        Guid matchId,
        string memberId,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        const string sql = """
            SELECT match_id, room_number, game_level, turn_time,
                   player1_id, player2_id, status, winner,
                   player1_rating_before, player1_rating_after,
                   player2_rating_before, player2_rating_after
            FROM matches
            WHERE match_id = @matchId
              AND (player1_id = @memberId OR player2_id = @memberId)
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("matchId", matchId);
        command.Parameters.AddWithValue("memberId", memberId);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? ReadMatch(reader)
            : null;
    }

    public async Task<MatchWriteResponse> ReportResultAsync(
        Guid matchId,
        string memberId,
        ReportResultRequest request,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken);

        MatchRow? match = await LoadForUpdateAsync(
            connection,
            transaction,
            matchId,
            cancellationToken);
        if (match is null)
        {
            return new MatchWriteResponse(MatchWriteResult.NotFound);
        }

        bool isPlayer1 = match.Player1Id == memberId;
        bool isPlayer2 = match.Player2Id == memberId;
        if (!isPlayer1 && !isPlayer2)
        {
            return new MatchWriteResponse(MatchWriteResult.Forbidden);
        }

        if (match.Status == "completed" || match.Status == "disputed")
        {
            return new MatchWriteResponse(
                MatchWriteResult.Success,
                match.ToResponse());
        }

        if (match.Status != "playing" || match.Player1Id is null)
        {
            return new MatchWriteResponse(
                MatchWriteResult.Conflict,
                Error: "The match has not started.");
        }

        string? previousReport = isPlayer1
            ? match.Player1Report
            : match.Player2Report;
        string? previousHash = isPlayer1
            ? match.Player1RecordHash
            : match.Player2RecordHash;
        if (previousReport is not null &&
            (previousReport != request.Winner || previousHash != request.RecordHash))
        {
            return new MatchWriteResponse(
                MatchWriteResult.Conflict,
                Error: "A different result was already reported by this member.");
        }

        string reportColumn = isPlayer1 ? "player1_report" : "player2_report";
        string hashColumn = isPlayer1
            ? "player1_record_hash"
            : "player2_record_hash";
        string updateReportSql = $"""
            UPDATE matches
            SET {reportColumn} = @winner,
                {hashColumn} = @recordHash
            WHERE match_id = @matchId
            """;
        await using (var reportCommand = new NpgsqlCommand(
            updateReportSql,
            connection,
            transaction))
        {
            reportCommand.Parameters.AddWithValue("winner", request.Winner);
            reportCommand.Parameters.AddWithValue("recordHash", request.RecordHash);
            reportCommand.Parameters.AddWithValue("matchId", matchId);
            await reportCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        match = match with
        {
            Player1Report = isPlayer1 ? request.Winner : match.Player1Report,
            Player2Report = isPlayer2 ? request.Winner : match.Player2Report,
            Player1RecordHash = isPlayer1 ? request.RecordHash : match.Player1RecordHash,
            Player2RecordHash = isPlayer2 ? request.RecordHash : match.Player2RecordHash
        };

        if (match.Player1Report is null || match.Player2Report is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return new MatchWriteResponse(
                MatchWriteResult.Success,
                match.ToResponse());
        }

        bool reportsAgree =
            match.Player1Report == match.Player2Report &&
            match.Player1RecordHash == match.Player2RecordHash;
        if (!reportsAgree)
        {
            const string disputeSql = """
                UPDATE matches SET status = 'disputed' WHERE match_id = @matchId
                """;
            await using var disputeCommand = new NpgsqlCommand(
                disputeSql,
                connection,
                transaction);
            disputeCommand.Parameters.AddWithValue("matchId", matchId);
            await disputeCommand.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MatchWriteResponse(
                MatchWriteResult.Success,
                (match with { Status = "disputed" }).ToResponse());
        }

        MatchResponse completed = await CompleteAsync(
            connection,
            transaction,
            match,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new MatchWriteResponse(MatchWriteResult.Success, completed);
    }

    public async Task<MatchWriteResponse> ResolveDisputeAsync(
        Guid matchId,
        ResolveMatchRequest request,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken);
        MatchRow? match = await LoadForUpdateAsync(
            connection,
            transaction,
            matchId,
            cancellationToken);
        if (match is null)
        {
            return new MatchWriteResponse(MatchWriteResult.NotFound);
        }

        if (match.Status != "disputed" || match.Player1Id is null)
        {
            return new MatchWriteResponse(
                MatchWriteResult.Conflict,
                Error: "Only a disputed match can be resolved.");
        }

        MatchRow resolved = match with
        {
            Status = "playing",
            Player1Report = request.Winner,
            Player2Report = request.Winner,
            Player1RecordHash = request.RecordHash,
            Player2RecordHash = request.RecordHash
        };
        MatchResponse completed = await CompleteAsync(
            connection,
            transaction,
            resolved,
            cancellationToken);

        const string auditSql = """
            INSERT INTO admin_audit_log (action, match_id, reason)
            VALUES ('resolve-dispute', @matchId, @reason)
            """;
        await using var auditCommand = new NpgsqlCommand(
            auditSql,
            connection,
            transaction);
        auditCommand.Parameters.AddWithValue("matchId", matchId);
        auditCommand.Parameters.AddWithValue("reason", request.Reason);
        await auditCommand.ExecuteNonQueryAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return new MatchWriteResponse(MatchWriteResult.Success, completed);
    }

    private static async Task<MatchResponse> CompleteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MatchRow match,
        CancellationToken cancellationToken)
    {
        string player1Id = match.Player1Id!;
        var ratings = new Dictionary<string, int>();
        const string ratingSql = """
            SELECT member_id, rating
            FROM members
            WHERE member_id IN (@player1Id, @player2Id)
            ORDER BY member_id
            FOR UPDATE
            """;
        await using (var ratingCommand = new NpgsqlCommand(
            ratingSql,
            connection,
            transaction))
        {
            ratingCommand.Parameters.AddWithValue("player1Id", player1Id);
            ratingCommand.Parameters.AddWithValue("player2Id", match.Player2Id);
            await using NpgsqlDataReader reader =
                await ratingCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                ratings.Add(reader.GetString(0), reader.GetInt32(1));
            }
        }

        int player1Before = ratings[player1Id];
        int player2Before = ratings[match.Player2Id];
        bool player1Won = match.Player1Report == "player1";
        RatingChange player1Change = RatingCalculator.Calculate(
            player1Before,
            player2Before,
            player1Won ? MatchOutcome.Win : MatchOutcome.Loss);
        RatingChange player2Change = RatingCalculator.Calculate(
            player2Before,
            player1Before,
            player1Won ? MatchOutcome.Loss : MatchOutcome.Win);

        await UpdateMemberAsync(
            connection,
            transaction,
            player1Id,
            player1Change.RatingAfter,
            player1Won,
            cancellationToken);
        await UpdateMemberAsync(
            connection,
            transaction,
            match.Player2Id,
            player2Change.RatingAfter,
            !player1Won,
            cancellationToken);

        await InsertHistoryAsync(
            connection,
            transaction,
            match.MatchId,
            player1Id,
            player1Change,
            cancellationToken);
        await InsertHistoryAsync(
            connection,
            transaction,
            match.MatchId,
            match.Player2Id,
            player2Change,
            cancellationToken);

        const string completeSql = """
            UPDATE matches
            SET status = 'completed',
                winner = @winner,
                player1_report = @winner,
                player2_report = @winner,
                player1_record_hash = @recordHash,
                player2_record_hash = @recordHash,
                player1_rating_before = @player1Before,
                player1_rating_after = @player1After,
                player2_rating_before = @player2Before,
                player2_rating_after = @player2After,
                completed_at = now()
            WHERE match_id = @matchId
            """;
        await using var command = new NpgsqlCommand(
            completeSql,
            connection,
            transaction);
        command.Parameters.AddWithValue("winner", match.Player1Report!);
        command.Parameters.AddWithValue("recordHash", match.Player1RecordHash!);
        command.Parameters.AddWithValue("player1Before", player1Before);
        command.Parameters.AddWithValue("player1After", player1Change.RatingAfter);
        command.Parameters.AddWithValue("player2Before", player2Before);
        command.Parameters.AddWithValue("player2After", player2Change.RatingAfter);
        command.Parameters.AddWithValue("matchId", match.MatchId);
        await command.ExecuteNonQueryAsync(cancellationToken);

        return new MatchResponse(
            match.MatchId,
            match.RoomNumber,
            match.GameLevel,
            match.TurnTime,
            player1Id,
            match.Player2Id,
            "completed",
            match.Player1Report,
            player1Before,
            player1Change.RatingAfter,
            player2Before,
            player2Change.RatingAfter);
    }

    private static async Task UpdateMemberAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string memberId,
        int rating,
        bool won,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE members
            SET rating = @rating,
                wins = wins + @win,
                losses = losses + @loss,
                games = games + 1,
                last_played_at = now()
            WHERE member_id = @memberId
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("rating", rating);
        command.Parameters.AddWithValue("win", won ? 1 : 0);
        command.Parameters.AddWithValue("loss", won ? 0 : 1);
        command.Parameters.AddWithValue("memberId", memberId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task InsertHistoryAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid matchId,
        string memberId,
        RatingChange change,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO rating_history
                (match_id, member_id, rating_before, calculated_change,
                 actual_change, rating_after, was_clamped)
            VALUES
                (@matchId, @memberId, @before, @calculated,
                 @actual, @after, @clamped)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("matchId", matchId);
        command.Parameters.AddWithValue("memberId", memberId);
        command.Parameters.AddWithValue("before", change.RatingBefore);
        command.Parameters.AddWithValue("calculated", change.CalculatedChange);
        command.Parameters.AddWithValue("actual", change.ActualChange);
        command.Parameters.AddWithValue("after", change.RatingAfter);
        command.Parameters.AddWithValue("clamped", change.WasClamped);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<MatchRow?> LoadForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid matchId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT match_id, room_number, game_level, turn_time,
                   player1_id, player2_id, status, winner,
                   player1_report, player2_report,
                   player1_record_hash, player2_record_hash,
                   player1_rating_before, player1_rating_after,
                   player2_rating_before, player2_rating_after
            FROM matches
            WHERE match_id = @matchId
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("matchId", matchId);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new MatchRow(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetInt32(12),
            reader.IsDBNull(13) ? null : reader.GetInt32(13),
            reader.IsDBNull(14) ? null : reader.GetInt32(14),
            reader.IsDBNull(15) ? null : reader.GetInt32(15));
    }

    private static MatchResponse ReadMatch(NpgsqlDataReader reader)
    {
        return new MatchResponse(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetInt32(8),
            reader.IsDBNull(9) ? null : reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetInt32(10),
            reader.IsDBNull(11) ? null : reader.GetInt32(11));
    }

    private sealed record MatchRow(
        Guid MatchId,
        string RoomNumber,
        string GameLevel,
        int TurnTime,
        string? Player1Id,
        string Player2Id,
        string Status,
        string? Winner,
        string? Player1Report,
        string? Player2Report,
        string? Player1RecordHash,
        string? Player2RecordHash,
        int? Player1RatingBefore,
        int? Player1RatingAfter,
        int? Player2RatingBefore,
        int? Player2RatingAfter)
    {
        public MatchResponse ToResponse()
        {
            return new MatchResponse(
                MatchId,
                RoomNumber,
                GameLevel,
                TurnTime,
                Player1Id,
                Player2Id,
                Status,
                Winner,
                Player1RatingBefore,
                Player1RatingAfter,
                Player2RatingBefore,
                Player2RatingAfter);
        }
    }
}
