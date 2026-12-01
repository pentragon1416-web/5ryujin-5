using Goryujin.Api.Contracts;
using Goryujin.Api.Domain;
using Goryujin.Api.Security;
using Npgsql;
using NpgsqlTypes;

namespace Goryujin.Api.Infrastructure;

public sealed class AuthRepository(
    GoryujinDatabase database,
    IConfiguration configuration)
{
    public async Task<MemberResponse?> RegisterAsync(
        string nickname,
        string pin,
        CancellationToken cancellationToken)
    {
        (byte[] salt, byte[] hash, int iterations) = PinHasher.Hash(pin);

        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken);

        const string nextIdSql = """
            SELECT CASE
                WHEN next_number <= 99999
                    THEN 'M' || lpad(next_number::text, 5, '0')
                ELSE NULL
            END
            FROM (
                SELECT nextval('member_number_seq') AS next_number
            ) AS generated
            """;
        await using var nextIdCommand = new NpgsqlCommand(
            nextIdSql,
            connection,
            transaction);
        string? memberId = (string?)await nextIdCommand.ExecuteScalarAsync(
            cancellationToken);

        if (memberId is null)
        {
            throw new InvalidOperationException(
                "Member ID range M00001-M99999 is exhausted.");
        }

        const string insertSql = """
            INSERT INTO members
                (member_id, nickname, pin_salt, pin_hash, pin_iterations)
            VALUES
                (@memberId, @nickname, @salt, @hash, @iterations)
            RETURNING member_id, nickname, rating, wins, losses, games,
                      registered_at, last_played_at
            """;
        await using var command = new NpgsqlCommand(
            insertSql,
            connection,
            transaction);
        command.Parameters.AddWithValue("memberId", memberId);
        command.Parameters.AddWithValue("nickname", nickname);
        command.Parameters.AddWithValue("salt", NpgsqlDbType.Bytea, salt);
        command.Parameters.AddWithValue("hash", NpgsqlDbType.Bytea, hash);
        command.Parameters.AddWithValue("iterations", iterations);

        MemberResponse member;
        await using (NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            member = ReadMember(reader);
        }

        await transaction.CommitAsync(cancellationToken);
        return member;
    }

    public async Task<LoginResponse?> LoginAsync(
        string nickname,
        string pin,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);

        const string selectSql = """
            SELECT member_id, nickname, rating, wins, losses, games,
                   registered_at, last_played_at,
                   pin_salt, pin_hash, pin_iterations
            FROM members
            WHERE is_active = true
              AND lower(nickname) = lower(@nickname)
            """;
        await using var selectCommand = new NpgsqlCommand(
            selectSql,
            connection);
        selectCommand.Parameters.AddWithValue("nickname", nickname);

        MemberResponse member;
        byte[] salt;
        byte[] expectedHash;
        int iterations;
        await using (NpgsqlDataReader reader =
            await selectCommand.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            member = ReadMember(reader);
            salt = reader.GetFieldValue<byte[]>(8);
            expectedHash = reader.GetFieldValue<byte[]>(9);
            iterations = reader.GetInt32(10);
        }

        if (!PinHasher.Verify(pin, salt, expectedHash, iterations))
        {
            return null;
        }

        int lifetimeDays = configuration.GetValue("Auth:TokenLifetimeDays", 30);
        DateTimeOffset expiresAt = DateTimeOffset.UtcNow.AddDays(lifetimeDays);
        string token = AccessTokens.Create();
        byte[] tokenHash = AccessTokens.Hash(token);

        const string insertSessionSql = """
            INSERT INTO auth_sessions (token_hash, member_id, expires_at)
            VALUES (@tokenHash, @memberId, @expiresAt)
            """;
        await using var sessionCommand = new NpgsqlCommand(
            insertSessionSql,
            connection);
        sessionCommand.Parameters.AddWithValue(
            "tokenHash",
            NpgsqlDbType.Bytea,
            tokenHash);
        sessionCommand.Parameters.AddWithValue("memberId", member.MemberId);
        sessionCommand.Parameters.AddWithValue("expiresAt", expiresAt);
        await sessionCommand.ExecuteNonQueryAsync(cancellationToken);

        return new LoginResponse(token, expiresAt, member);
    }

    public async Task<string?> AuthenticateAsync(
        string? authorizationHeader,
        CancellationToken cancellationToken)
    {
        const string bearerPrefix = "Bearer ";
        if (string.IsNullOrWhiteSpace(authorizationHeader) ||
            !authorizationHeader.StartsWith(
                bearerPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string token = authorizationHeader[bearerPrefix.Length..].Trim();
        if (token.Length != 64)
        {
            return null;
        }

        byte[] tokenHash = AccessTokens.Hash(token);
        await using NpgsqlConnection connection =
            await database.OpenConnectionAsync(cancellationToken);
        const string sql = """
            SELECT member_id
            FROM auth_sessions
            WHERE token_hash = @tokenHash AND expires_at > now()
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(
            "tokenHash",
            NpgsqlDbType.Bytea,
            tokenHash);
        return (string?)await command.ExecuteScalarAsync(cancellationToken);
    }

    private static MemberResponse ReadMember(NpgsqlDataReader reader)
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
                : reader.GetFieldValue<DateTimeOffset>(7));
    }
}
