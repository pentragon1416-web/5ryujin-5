using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Goryujin.Api.Contracts;
using Npgsql;

const string DefaultConnection =
    "Host=localhost;Port=5432;Database=goryujin;Username=goryujin;Password=change-me";
const string AdminKey = "goryujin-integration-test-admin-key";

string baseConnection = Environment.GetEnvironmentVariable(
    "GORYUJIN_TEST_CONNECTION") ?? DefaultConnection;
string schema = "goryujin_test_" + Guid.NewGuid().ToString("N");
var testConnectionBuilder = new NpgsqlConnectionStringBuilder(baseConnection)
{
    SearchPath = schema
};

Process? apiProcess = null;
try
{
    await ExecuteDatabaseAsync(
        baseConnection,
        $"CREATE SCHEMA {schema}");

    int port = FindAvailablePort();
    apiProcess = StartApi(testConnectionBuilder.ConnectionString, port);
    using var client = new HttpClient
    {
        BaseAddress = new Uri($"http://127.0.0.1:{port}")
    };
    await WaitForApiAsync(client, apiProcess);

    LoginResponse player1 = await RegisterAndLoginAsync(client, "TestP1");
    LoginResponse player2 = await RegisterAndLoginAsync(client, "TestP2");
    LoginResponse outsider = await RegisterAndLoginAsync(client, "Outside");

    Expect(IsCurrentMemberId(player1.Member.MemberId),
        "New member IDs must use the M00001-M99999 format.");
    Expect(IsCurrentMemberId(player2.Member.MemberId),
        "Every newly issued member ID must use five digits.");

    LoginResponse nicknameLogin = await PostAndReadAsync<LoginResponse>(
        client,
        "/api/auth/login",
        new LoginRequest("testp1", "1234"));
    Expect(nicknameLogin.Member.MemberId == player1.Member.MemberId,
        "A registered member must be able to log in by nickname.");

    using HttpResponseMessage memberIdLogin = await client.PostAsJsonAsync(
        "/api/auth/login",
        new LoginRequest(player1.Member.MemberId, "1234"));
    Expect(memberIdLogin.StatusCode == HttpStatusCode.Unauthorized,
        "Member ID login must not be accepted.");

    await TestCompletedMatchAsync(
        client,
        testConnectionBuilder.ConnectionString,
        player1,
        player2,
        outsider);
    await TestDisputedMatchAsync(
        client,
        testConnectionBuilder.ConnectionString,
        player1,
        player2);
    await TestConcurrentReportsAsync(
        client,
        testConnectionBuilder.ConnectionString,
        player1,
        player2);

    Console.WriteLine("All backend integration tests passed.");
}
finally
{
    if (apiProcess is { HasExited: false })
    {
        apiProcess.Kill(entireProcessTree: true);
        await apiProcess.WaitForExitAsync();
    }

    if (schema.StartsWith("goryujin_test_", StringComparison.Ordinal))
    {
        await ExecuteDatabaseAsync(
            baseConnection,
            $"DROP SCHEMA IF EXISTS {schema} CASCADE");
    }
}

static bool IsCurrentMemberId(string memberId)
{
    return memberId.Length == 6 &&
        memberId[0] == 'M' &&
        memberId[1..].All(char.IsDigit);
}

static async Task TestCompletedMatchAsync(
    HttpClient client,
    string connectionString,
    LoginResponse player1,
    LoginResponse player2,
    LoginResponse outsider)
{
    MatchResponse match = await CreateAndJoinMatchAsync(
        client, player1, player2, "integration-normal");
    RecordMove[] moves =
    [
        new RecordMove(0, false, 4, 0, false, 10, 0, false),
        new RecordMove(1, true, 4, 2, true, 40, 29, false)
    ];
    string hash = CalculateRecordHash(moves);

    HttpResponseMessage recordForbidden = await SendAuthorizedAsync(
        client,
        HttpMethod.Put,
        $"/api/matches/{match.MatchId}/record",
        outsider.AccessToken,
        new SaveGameRecordRequest(hash, moves));
    Expect(recordForbidden.StatusCode == HttpStatusCode.Forbidden,
        "A non-participant must not save a game record.");

    await SendAndReadAsync<GameRecordResponse>(
        client,
        HttpMethod.Put,
        $"/api/matches/{match.MatchId}/record",
        player1.AccessToken,
        new SaveGameRecordRequest(hash, moves));
    await SendAndReadAsync<GameRecordResponse>(
        client,
        HttpMethod.Put,
        $"/api/matches/{match.MatchId}/record",
        player2.AccessToken,
        new SaveGameRecordRequest(hash, moves));
    Expect(await CountAsync(connectionString, "game_records") == 1,
        "Both players saving the same match must create one record.");

    HttpResponseMessage forbidden = await SendAuthorizedAsync(
        client,
        HttpMethod.Post,
        $"/api/matches/{match.MatchId}/results",
        outsider.AccessToken,
        new ReportResultRequest("player1", hash));
    Expect(forbidden.StatusCode == HttpStatusCode.Forbidden,
        "A non-participant must not report a result.");

    MatchResponse firstReport = await SendAndReadAsync<MatchResponse>(
        client,
        HttpMethod.Post,
        $"/api/matches/{match.MatchId}/results",
        player1.AccessToken,
        new ReportResultRequest("player1", hash));
    Expect(firstReport.Status == "playing",
        "One report must not complete a match.");

    MatchResponse completed = await SendAndReadAsync<MatchResponse>(
        client,
        HttpMethod.Post,
        $"/api/matches/{match.MatchId}/results",
        player2.AccessToken,
        new ReportResultRequest("player1", hash));
    Expect(completed.Status == "completed", "Matching reports must complete.");
    Expect(completed.Player1RatingBefore == 1000 &&
           completed.Player1RatingAfter == 1016,
        "The equal-rating winner must gain 16.");
    Expect(completed.Player2RatingBefore == 1000 &&
           completed.Player2RatingAfter == 1000,
        "The loser rating must be clamped at 1000.");

    // 同じ結果を再送しても、成績と履歴は二重更新されない。
    await SendAndReadAsync<MatchResponse>(
        client,
        HttpMethod.Post,
        $"/api/matches/{match.MatchId}/results",
        player1.AccessToken,
        new ReportResultRequest("player1", hash));

    MemberResponse winner = await GetMeAsync(client, player1.AccessToken);
    MemberResponse loser = await GetMeAsync(client, player2.AccessToken);
    Expect(winner.Rating == 1016 && winner.Wins == 1 && winner.Games == 1,
        "Winner statistics were not updated exactly once.");
    Expect(loser.Rating == 1000 && loser.Losses == 1 && loser.Games == 1,
        "Loser statistics were not updated exactly once.");
    Expect(await CountAsync(connectionString, "rating_history") == 2,
        "A completed match must create two rating-history rows.");

    GameRecordSummaryResponse[] records =
        await client.GetFromJsonAsync<GameRecordSummaryResponse[]>(
            "/api/records?limit=10") ?? [];
    Expect(records.Length == 1 && records[0].MatchId == match.MatchId,
        "The public record list must include the completed match.");
    GameRecordResponse? detail =
        await client.GetFromJsonAsync<GameRecordResponse>(
            $"/api/records/{match.MatchId}");
    Expect(detail is not null && detail.Moves.Count == moves.Length &&
           detail.RecordHash == hash,
        "The public record detail must return the saved moves.");

    RecordMove[] differentMoves =
    [
        new RecordMove(0, false, 4, 0, false, 11, 0, false)
    ];
    using HttpResponseMessage conflict = await SendAuthorizedAsync(
        client,
        HttpMethod.Put,
        $"/api/matches/{match.MatchId}/record",
        player1.AccessToken,
        new SaveGameRecordRequest(
            CalculateRecordHash(differentMoves), differentMoves));
    Expect(conflict.StatusCode == HttpStatusCode.Conflict,
        "A different record for the same match must be rejected.");

    MemberResponse[] ranking =
        await client.GetFromJsonAsync<MemberResponse[]>(
            "/api/members/ranking?limit=100") ?? [];
    Expect(ranking.Length == 3 &&
           ranking[0].MemberId == player1.Member.MemberId,
        "Ranking must put the highest-rated member first.");
}

static async Task TestDisputedMatchAsync(
    HttpClient client,
    string connectionString,
    LoginResponse player1,
    LoginResponse player2)
{
    MatchResponse match = await CreateAndJoinMatchAsync(
        client, player1, player2, "integration-dispute");
    const string hash1 =
        "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    const string hash2 =
        "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    await SendAndReadAsync<MatchResponse>(
        client, HttpMethod.Post, $"/api/matches/{match.MatchId}/results",
        player1.AccessToken, new ReportResultRequest("player1", hash1));
    MatchResponse disputed = await SendAndReadAsync<MatchResponse>(
        client, HttpMethod.Post, $"/api/matches/{match.MatchId}/results",
        player2.AccessToken, new ReportResultRequest("player2", hash2));
    Expect(disputed.Status == "disputed",
        "Different reports must create a dispute.");
    Expect(await CountAsync(connectionString, "rating_history") == 2,
        "A dispute must not update rating history.");

    MemberResponse beforeResolution =
        await GetMeAsync(client, player1.AccessToken);
    Expect(beforeResolution.Games == 1,
        "A dispute must not update member statistics.");

    MatchResponse resolved = await SendAndReadAsync<MatchResponse>(
        client,
        HttpMethod.Post,
        $"/api/admin/matches/{match.MatchId}/resolve",
        null,
        new ResolveMatchRequest("player2", hash2, "integration test"),
        AdminKey);
    Expect(resolved.Status == "completed" && resolved.Winner == "player2",
        "An admin resolution must complete the disputed match.");
    Expect(await CountAsync(connectionString, "rating_history") == 4,
        "An admin resolution must add exactly two history rows.");
    Expect(await CountAsync(connectionString, "admin_audit_log") == 1,
        "An admin resolution must create an audit row.");
}

static async Task TestConcurrentReportsAsync(
    HttpClient client,
    string connectionString,
    LoginResponse player1,
    LoginResponse player2)
{
    MatchResponse match = await CreateAndJoinMatchAsync(
        client, player1, player2, "integration-concurrent");
    const string hash =
        "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";

    Task<HttpResponseMessage> report1 = SendAuthorizedAsync(
        client, HttpMethod.Post, $"/api/matches/{match.MatchId}/results",
        player1.AccessToken, new ReportResultRequest("player1", hash));
    Task<HttpResponseMessage> report2 = SendAuthorizedAsync(
        client, HttpMethod.Post, $"/api/matches/{match.MatchId}/results",
        player2.AccessToken, new ReportResultRequest("player1", hash));
    HttpResponseMessage[] responses = await Task.WhenAll(report1, report2);
    foreach (HttpResponseMessage response in responses)
    {
        Expect(response.IsSuccessStatusCode,
            "Concurrent result reports must succeed.");
        response.Dispose();
    }

    MatchResponse completed = await SendAndReadAsync<MatchResponse>(
        client,
        HttpMethod.Get,
        $"/api/matches/{match.MatchId}",
        player1.AccessToken);
    Expect(completed.Status == "completed",
        "Concurrent matching reports must complete the match.");
    Expect(await CountAsync(connectionString, "rating_history") == 6,
        "Concurrent reports must not create duplicate history rows.");

    MemberResponse member1 = await GetMeAsync(client, player1.AccessToken);
    MemberResponse member2 = await GetMeAsync(client, player2.AccessToken);
    Expect(member1.Games == 3 && member2.Games == 3,
        "Each completed match must increment games exactly once.");
}

static async Task<MatchResponse> CreateAndJoinMatchAsync(
    HttpClient client,
    LoginResponse player1,
    LoginResponse player2,
    string roomNumber)
{
    MatchResponse created = await SendAndReadAsync<MatchResponse>(
        client,
        HttpMethod.Post,
        "/api/matches",
        player2.AccessToken,
        new CreateMatchRequest(roomNumber, "STD", 60));
    MatchResponse joined = await SendAndReadAsync<MatchResponse>(
        client,
        HttpMethod.Post,
        $"/api/matches/{created.MatchId}/join",
        player1.AccessToken);
    Expect(joined.Status == "playing", "Joining must start the match.");
    return joined;
}

static async Task<LoginResponse> RegisterAndLoginAsync(
    HttpClient client,
    string nickname)
{
    MemberResponse member = await PostAndReadAsync<MemberResponse>(
        client, "/api/auth/register", new RegisterRequest(nickname, "1234"));
    LoginResponse login = await PostAndReadAsync<LoginResponse>(
        client, "/api/auth/login", new LoginRequest(nickname, "1234"));
    return login;
}

static Task<MemberResponse> GetMeAsync(HttpClient client, string token) =>
    SendAndReadAsync<MemberResponse>(
        client, HttpMethod.Get, "/api/members/me", token);

static async Task<T> PostAndReadAsync<T>(
    HttpClient client,
    string path,
    object body)
{
    using HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
    return await ReadSuccessAsync<T>(response);
}

static async Task<T> SendAndReadAsync<T>(
    HttpClient client,
    HttpMethod method,
    string path,
    string? token,
    object? body = null,
    string? adminKey = null)
{
    using HttpResponseMessage response = await SendAuthorizedAsync(
        client, method, path, token, body, adminKey);
    return await ReadSuccessAsync<T>(response);
}

static async Task<HttpResponseMessage> SendAuthorizedAsync(
    HttpClient client,
    HttpMethod method,
    string path,
    string? token,
    object? body = null,
    string? adminKey = null)
{
    var request = new HttpRequestMessage(method, path);
    if (token is not null)
    {
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
    }
    if (adminKey is not null)
    {
        request.Headers.Add("X-Admin-Key", adminKey);
    }
    if (body is not null)
    {
        request.Content = JsonContent.Create(body);
    }
    return await client.SendAsync(request);
}

static async Task<T> ReadSuccessAsync<T>(HttpResponseMessage response)
{
    if (!response.IsSuccessStatusCode)
    {
        string error = await response.Content.ReadAsStringAsync();
        throw new InvalidOperationException(
            $"API returned {(int)response.StatusCode}: {error}");
    }

    return await response.Content.ReadFromJsonAsync<T>() ??
        throw new InvalidOperationException("API returned an empty response.");
}

static Process StartApi(string connectionString, int port)
{
    string apiDll = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory,
        "..", "..", "..", "..",
        "Goryujin.Api", "bin", "Debug", "net9.0", "Goryujin.Api.dll"));
    if (!File.Exists(apiDll))
    {
        throw new FileNotFoundException(
            "Build Goryujin.Api before running integration tests.", apiDll);
    }

    var startInfo = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true
    };
    startInfo.ArgumentList.Add(apiDll);
    startInfo.ArgumentList.Add("--urls");
    startInfo.ArgumentList.Add($"http://127.0.0.1:{port}");
    startInfo.Environment["ConnectionStrings__Goryujin"] = connectionString;
    startInfo.Environment["Admin__ApiKey"] = AdminKey;
    startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";

    Process process = Process.Start(startInfo) ??
        throw new InvalidOperationException("Could not start the API process.");
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    return process;
}

static async Task WaitForApiAsync(HttpClient client, Process process)
{
    for (int attempt = 0; attempt < 50; attempt++)
    {
        if (process.HasExited)
        {
            throw new InvalidOperationException(
                $"API process exited with code {process.ExitCode}.");
        }

        try
        {
            using HttpResponseMessage response = await client.GetAsync("/health");
            if (response.IsSuccessStatusCode)
            {
                return;
            }
        }
        catch (HttpRequestException)
        {
            // 起動完了まで待つ。
        }

        await Task.Delay(200);
    }

    throw new TimeoutException("API did not become ready within 10 seconds.");
}

static int FindAvailablePort()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

static async Task ExecuteDatabaseAsync(
    string connectionString,
    string sql)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(sql, connection);
    await command.ExecuteNonQueryAsync();
}

static async Task<long> CountAsync(
    string connectionString,
    string table)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        $"SELECT COUNT(*) FROM {table}", connection);
    return (long)(await command.ExecuteScalarAsync() ?? 0L);
}

static void Expect(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static string CalculateRecordHash(IReadOnlyList<RecordMove> moves)
{
    var source = new StringBuilder();
    source.Append("goryujin-record-v1\n");
    source.Append(moves.Count).Append('\n');
    for (int index = 0; index < moves.Count; index++)
    {
        RecordMove move = moves[index];
        source.Append(index).Append('|')
            .Append(move.Turn).Append('|')
            .Append(move.Player ? '1' : '0').Append('|')
            .Append(move.PieceType).Append('|')
            .Append(move.Rotation).Append('|')
            .Append(move.Flipped ? '1' : '0').Append('|')
            .Append(move.X).Append('|')
            .Append(move.Y).Append('|')
            .Append(move.Touchdown ? '1' : '0').Append('\n');
    }

    return Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(source.ToString())))
        .ToLowerInvariant();
}
