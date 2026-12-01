using Goryujin.Api.Contracts;
using Goryujin.Api.Domain;
using Goryujin.Api.Security;
using Npgsql;
using NpgsqlTypes;

namespace Goryujin.Api.Infrastructure;


// ==================================================
// 会員削除結果
// ==================================================
public enum MemberDeleteResult
{
    NotFound,
    Deleted,
    Deactivated
}


// ==================================================
// MemberRepository
// ==================================================
public sealed class MemberRepository(
    GoryujinDatabase database)
{
    // ==================================================
    // 会員1名取得
    // ==================================================
    public async Task<MemberResponse?> GetAsync(
        string memberId,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(
                cancellationToken);

        const string sql = """
            SELECT
                member_id,
                nickname,
                rating,
                wins,
                losses,
                games,
                registered_at,
                last_played_at
            FROM members
            WHERE member_id = @memberId
            """;

        await using var command =
            new NpgsqlCommand(
                sql,
                connection);

        command.Parameters.AddWithValue(
            "memberId",
            memberId);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(
                cancellationToken);

        return await reader.ReadAsync(
            cancellationToken)
            ? ReadMember(reader)
            : null;
    }


    // ==================================================
    // 会員ランキング取得
    //
    // 退会済み会員
    // is_active = false
    // は通常の会員名簿には表示しない
    // ==================================================
    public async Task<IReadOnlyList<MemberResponse>>
        GetRankingAsync(
            int limit,
            CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(
                cancellationToken);

        const string sql = """
            SELECT
                member_id,
                nickname,
                rating,
                wins,
                losses,
                games,
                registered_at,
                last_played_at
            FROM members
            WHERE is_active = true
            ORDER BY
                rating DESC,
                wins DESC,
                games ASC,
                member_id ASC
            LIMIT @limit
            """;

        await using var command =
            new NpgsqlCommand(
                sql,
                connection);

        command.Parameters.AddWithValue(
            "limit",
            limit);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(
                cancellationToken);

        var members =
            new List<MemberResponse>();

        while (await reader.ReadAsync(
                   cancellationToken))
        {
            members.Add(
                ReadMember(reader));
        }

        return members;
    }


    // ==================================================
    // 会員情報編集
    //
    // Nickname
    // PIN
    //
    // PINは平文保存せず、
    // 新しいSalt / Hashを作成して保存
    // ==================================================
    public async Task<MemberResponse?> UpdateAsync(
        string memberId,
        string nickname,
        string pin,
        CancellationToken cancellationToken)
    {
        (
            byte[] salt,
            byte[] hash,
            int iterations
        ) = PinHasher.Hash(pin);

        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(
                cancellationToken);

        const string sql = """
            UPDATE members
            SET
                nickname = @nickname,
                pin_salt = @salt,
                pin_hash = @hash,
                pin_iterations = @iterations
            WHERE
                member_id = @memberId
                AND is_active = true
            RETURNING
                member_id,
                nickname,
                rating,
                wins,
                losses,
                games,
                registered_at,
                last_played_at
            """;

        await using var command =
            new NpgsqlCommand(
                sql,
                connection);

        command.Parameters.AddWithValue(
            "memberId",
            memberId);

        command.Parameters.AddWithValue(
            "nickname",
            nickname);

        command.Parameters.AddWithValue(
            "salt",
            NpgsqlDbType.Bytea,
            salt);

        command.Parameters.AddWithValue(
            "hash",
            NpgsqlDbType.Bytea,
            hash);

        command.Parameters.AddWithValue(
            "iterations",
            iterations);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(
                cancellationToken);

        return await reader.ReadAsync(
            cancellationToken)
            ? ReadMember(reader)
            : null;
    }


    // ==================================================
    // 会員削除・退会処理
    //
    // 対戦歴なし
    //      → membersから完全削除
    //
    // 対戦歴あり
    //      → is_active = false
    //      → 対戦履歴・Rating履歴は残す
    //      → ログインセッションは削除
    // ==================================================
    public async Task<MemberDeleteResult>
        DeleteOrDeactivateAsync(
            string memberId,
            CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(
                cancellationToken);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(
                cancellationToken);


        // ==================================================
        // 会員の存在確認
        // ==================================================
        const string memberExistsSql = """
            SELECT EXISTS (
                SELECT 1
                FROM members
                WHERE member_id = @memberId
            )
            """;

        await using var memberExistsCommand =
            new NpgsqlCommand(
                memberExistsSql,
                connection,
                transaction);

        memberExistsCommand.Parameters.AddWithValue(
            "memberId",
            memberId);

        bool memberExists =
            (bool)(
                await memberExistsCommand
                    .ExecuteScalarAsync(
                        cancellationToken)
                ?? false
            );

        if (!memberExists)
        {
            await transaction.RollbackAsync(
                cancellationToken);

            return MemberDeleteResult.NotFound;
        }


        // ==================================================
        // 対戦歴確認
        // ==================================================
        const string matchExistsSql = """
            SELECT EXISTS (
                SELECT 1
                FROM matches
                WHERE
                    player1_id = @memberId
                    OR player2_id = @memberId
            )
            """;

        await using var matchExistsCommand =
            new NpgsqlCommand(
                matchExistsSql,
                connection,
                transaction);

        matchExistsCommand.Parameters.AddWithValue(
            "memberId",
            memberId);

        bool hasMatchHistory =
            (bool)(
                await matchExistsCommand
                    .ExecuteScalarAsync(
                        cancellationToken)
                ?? false
            );


        // ==================================================
        // 対戦歴がない場合
        // 完全削除
        // ==================================================
        if (!hasMatchHistory)
        {
            const string deleteSql = """
                DELETE FROM members
                WHERE member_id = @memberId
                """;

            await using var deleteCommand =
                new NpgsqlCommand(
                    deleteSql,
                    connection,
                    transaction);

            deleteCommand.Parameters.AddWithValue(
                "memberId",
                memberId);

            await deleteCommand.ExecuteNonQueryAsync(
                cancellationToken);

            await transaction.CommitAsync(
                cancellationToken);

            return MemberDeleteResult.Deleted;
        }


        // ==================================================
        // 対戦歴がある場合
        // 退会扱い
        // ==================================================
        const string deactivateSql = """
            UPDATE members
            SET is_active = false
            WHERE member_id = @memberId
            """;

        await using var deactivateCommand =
            new NpgsqlCommand(
                deactivateSql,
                connection,
                transaction);

        deactivateCommand.Parameters.AddWithValue(
            "memberId",
            memberId);

        await deactivateCommand.ExecuteNonQueryAsync(
            cancellationToken);


        // ==================================================
        // 現在のログイン状態を無効化
        // ==================================================
        const string deleteSessionsSql = """
            DELETE FROM auth_sessions
            WHERE member_id = @memberId
            """;

        await using var deleteSessionsCommand =
            new NpgsqlCommand(
                deleteSessionsSql,
                connection,
                transaction);

        deleteSessionsCommand.Parameters.AddWithValue(
            "memberId",
            memberId);

        await deleteSessionsCommand.ExecuteNonQueryAsync(
            cancellationToken);


        await transaction.CommitAsync(
            cancellationToken);

        return MemberDeleteResult.Deactivated;
    }


    // ==================================================
    // PostgreSQL → MemberResponse
    // ==================================================
    private static MemberResponse ReadMember(
        NpgsqlDataReader reader)
    {
        int rating = reader.GetInt32(2);

        return new MemberResponse(
            reader.GetString(0),
            reader.GetString(1),
            rating,
            LeagueCalculator.Calculate(rating),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7)
                ? null
                : reader.GetFieldValue<DateTimeOffset>(7)
        );
    }
}
