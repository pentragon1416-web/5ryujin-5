using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Goryujin.Api.Contracts;
using Goryujin.Api.Infrastructure;
using Goryujin.Api.Security;
using Npgsql;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy =
        System.Text.Json.JsonNamingPolicy.CamelCase;
});

builder.Services.AddSingleton<GoryujinDatabase>();
builder.Services.AddScoped<AuthRepository>();
builder.Services.AddScoped<MemberRepository>();
builder.Services.AddScoped<MatchRepository>();
builder.Services.AddScoped<GameRecordRepository>();
builder.Services.AddHostedService<GameRecordCleanupService>();
builder.Services.AddHostedService<PlayerDataCleanupService>();

builder.Services.AddCors(options =>
{
    string[] origins = builder.Configuration
        .GetSection("AllowedOrigins")
        .Get<string[]>() ?? [];

    options.AddDefaultPolicy(policy =>
    {
        policy
            .SetIsOriginAllowed(origin =>
            {
                if (string.IsNullOrWhiteSpace(origin))
                {
                    return false;
                }

                if (origins.Contains(origin))
                {
                    return true;
                }

                if (Uri.TryCreate(
                        origin,
                        UriKind.Absolute,
                        out Uri? uri))
                {
                    return uri.Host.Equals(
                        "localhost",
                        StringComparison.OrdinalIgnoreCase);
                }

                return false;
            })
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

WebApplication app = builder.Build();

app.UseCors();

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (PostgresException exception)
        when (exception.SqlState ==
              PostgresErrorCodes.UniqueViolation)
    {
        context.Response.StatusCode =
            StatusCodes.Status409Conflict;

        await context.Response.WriteAsJsonAsync(
            new ErrorResponse(
                "The requested value is already in use."));
    }
    catch (PostgresException exception)
    {
        app.Logger.LogError(
            exception,
            "Database operation failed.");

        context.Response.StatusCode =
            StatusCodes.Status503ServiceUnavailable;

        await context.Response.WriteAsJsonAsync(
            new ErrorResponse(
                "The database is temporarily unavailable."));
    }
});


// ==================================================
// Health
// ==================================================
app.MapGet(
    "/health",
    () => Results.Ok(
        new
        {
            status = "ok"
        }));


// ==================================================
// 管理者ログイン
// ==================================================
app.MapPost(
    "/api/admin/login",
    (
        AdminLoginRequest request,
        IConfiguration configuration) =>
    {
        string enteredPin =
            request.Pin?.Trim()
            ?? string.Empty;

        string expectedPin =
            configuration["Admin:Pin"]
            ?? string.Empty;

        if (enteredPin.Length == 0 ||
            expectedPin.Length == 0 ||
            !AccessTokens.FixedTimeEquals(
                enteredPin,
                expectedPin))
        {
            return Results.Unauthorized();
        }

        string token =
            AdminSessionStore.CreateToken();

        return Results.Ok(
            new AdminLoginResponse(
                token,
                DateTimeOffset.UtcNow
                    .AddMinutes(30)));
    });


// ==================================================
// 会員登録
// ==================================================
app.MapPost(
    "/api/auth/register",
    async (
        RegisterRequest request,
        AuthRepository auth,
        CancellationToken cancellationToken) =>
    {
        string nickname =
            request.Nickname?.Trim()
            ?? string.Empty;

        string pin =
            request.Pin?.Trim()
            ?? string.Empty;

        if (nickname.Length is < 1 or > 8)
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "Nickname must contain 1 to 8 characters."));
        }

        if (!Regex.IsMatch(
                pin,
                "^[0-9]{4}$"))
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "PIN must contain exactly 4 digits."));
        }

        MemberResponse? member =
            await auth.RegisterAsync(
                nickname,
                pin,
                cancellationToken);

        return Results.Created(
            $"/api/members/{member!.MemberId}",
            member);
    });


// ==================================================
// 会員ログイン
// ==================================================
app.MapPost(
    "/api/auth/login",
    async (
        LoginRequest request,
        AuthRepository auth,
        CancellationToken cancellationToken) =>
    {
        string nickname =
            request.Nickname?.Trim()
            ?? string.Empty;

        string pin =
            request.Pin?.Trim()
            ?? string.Empty;

        if (nickname.Length is < 1 or > 8 ||
            !Regex.IsMatch(
                pin,
                "^[0-9]{4}$"))
        {
            return Results.Unauthorized();
        }

        LoginResponse? response =
            await auth.LoginAsync(
                nickname,
                pin,
                cancellationToken);

        return response is null
            ? Results.Unauthorized()
            : Results.Ok(response);
    });


// ==================================================
// 現在の会員
// ==================================================
app.MapGet(
    "/api/members/me",
    async (
        HttpContext context,
        AuthRepository auth,
        MemberRepository members,
        CancellationToken cancellationToken) =>
    {
        string? memberId =
            await AuthenticateAsync(
                context,
                auth,
                cancellationToken);

        if (memberId is null)
        {
            return Results.Unauthorized();
        }

        MemberResponse? member =
            await members.GetAsync(
                memberId,
                cancellationToken);

        return member is null
            ? Results.NotFound()
            : Results.Ok(member);
    });


// ==================================================
// 会員ランキング
// ==================================================
app.MapGet(
    "/api/members/ranking",
    async (
        int? limit,
        MemberRepository members,
        CancellationToken cancellationToken) =>
    {
        int safeLimit =
            Math.Clamp(
                limit ?? 100,
                1,
                500);

        IReadOnlyList<MemberResponse> ranking =
            await members.GetRankingAsync(
                safeLimit,
                cancellationToken);

        return Results.Ok(ranking);
    });


// ==================================================
// 管理者：会員編集
// ==================================================
app.MapPut(
    "/api/admin/members/{memberId}",
    async (
        string memberId,
        HttpContext context,
        AdminUpdateMemberRequest request,
        MemberRepository members,
        IConfiguration configuration,
        CancellationToken cancellationToken) =>
    {
        if (!IsAdmin(
                context,
                configuration))
        {
            return Results.Unauthorized();
        }

        memberId =
            memberId
                .Trim()
                .ToUpperInvariant();

        string nickname =
            request.Nickname?.Trim()
            ?? string.Empty;

        string pin =
            request.Pin?.Trim()
            ?? string.Empty;

        if (!Regex.IsMatch(
                memberId,
                "^M(?:[0-9]{5}|[0-9]{7})$"))
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "Member ID is invalid."));
        }

        if (nickname.Length is < 1 or > 8)
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "Nickname must contain 1 to 8 characters."));
        }

        if (!Regex.IsMatch(
                pin,
                "^[0-9]{4}$"))
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "PIN must contain exactly 4 digits."));
        }

        MemberResponse? member =
            await members.UpdateAsync(
                memberId,
                nickname,
                pin,
                cancellationToken);

        return member is null
            ? Results.NotFound()
            : Results.Ok(member);
    });


// ==================================================
// 管理者：会員削除・退会
//
// 対戦歴なし → 完全削除
// 対戦歴あり → is_active = false
// ==================================================
app.MapDelete(
    "/api/admin/members/{memberId}",
    async (
        string memberId,
        HttpContext context,
        MemberRepository members,
        IConfiguration configuration,
        CancellationToken cancellationToken) =>
    {
        if (!IsAdmin(
                context,
                configuration))
        {
            return Results.Unauthorized();
        }

        memberId =
            memberId
                .Trim()
                .ToUpperInvariant();

        if (!Regex.IsMatch(
                memberId,
                "^M(?:[0-9]{5}|[0-9]{7})$"))
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "Member ID is invalid."));
        }

        MemberDeleteResult result =
            await members.DeleteOrDeactivateAsync(
                memberId,
                cancellationToken);

        return result switch
        {
            MemberDeleteResult.NotFound =>
                Results.NotFound(),

            MemberDeleteResult.Deleted =>
                Results.Ok(
                    new AdminDeleteMemberResponse(
                        memberId,
                        "deleted")),

            MemberDeleteResult.Deactivated =>
                Results.Ok(
                    new AdminDeleteMemberResponse(
                        memberId,
                        "deactivated")),

            _ =>
                Results.StatusCode(
                    StatusCodes
                        .Status500InternalServerError)
        };
    });


// ==================================================
// 対戦作成
// ==================================================
app.MapPost(
    "/api/matches",
    async (
        HttpContext context,
        CreateMatchRequest request,
        AuthRepository auth,
        MatchRepository matches,
        CancellationToken cancellationToken) =>
    {
        string? memberId =
            await AuthenticateAsync(
                context,
                auth,
                cancellationToken);

        if (memberId is null)
        {
            return Results.Unauthorized();
        }

        string roomNumber =
            request.RoomNumber?.Trim()
            ?? string.Empty;

        string gameLevel =
            request.GameLevel?
                .Trim()
                .ToUpperInvariant()
            ?? string.Empty;

        if (roomNumber.Length is < 1 or > 64 ||
            gameLevel.Length is < 1 or > 16 ||
            request.TurnTime <= 0)
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "Match settings are invalid."));
        }

        MatchResponse match =
            await matches.CreateAsync(
                memberId,
                request with
                {
                    RoomNumber = roomNumber,
                    GameLevel = gameLevel
                },
                cancellationToken);

        return Results.Created(
            $"/api/matches/{match.MatchId}",
            match);
    });


// ==================================================
// 対戦参加
// ==================================================
app.MapPost(
    "/api/matches/{matchId:guid}/join",
    async (
        Guid matchId,
        HttpContext context,
        AuthRepository auth,
        MatchRepository matches,
        CancellationToken cancellationToken) =>
    {
        string? memberId =
            await AuthenticateAsync(
                context,
                auth,
                cancellationToken);

        if (memberId is null)
        {
            return Results.Unauthorized();
        }

        MatchWriteResponse response =
            await matches.JoinAsync(
                matchId,
                memberId,
                cancellationToken);

        return ToHttpResult(response);
    });


// ==================================================
// 対戦取得
// ==================================================
app.MapGet(
    "/api/matches/{matchId:guid}",
    async (
        Guid matchId,
        HttpContext context,
        AuthRepository auth,
        MatchRepository matches,
        CancellationToken cancellationToken) =>
    {
        string? memberId =
            await AuthenticateAsync(
                context,
                auth,
                cancellationToken);

        if (memberId is null)
        {
            return Results.Unauthorized();
        }

        MatchResponse? match =
            await matches.GetAsync(
                matchId,
                memberId,
                cancellationToken);

        return match is null
            ? Results.NotFound()
            : Results.Ok(match);
    });


// ==================================================
// 対戦結果報告
// ==================================================
app.MapPost(
    "/api/matches/{matchId:guid}/results",
    async (
        Guid matchId,
        HttpContext context,
        ReportResultRequest request,
        AuthRepository auth,
        MatchRepository matches,
        CancellationToken cancellationToken) =>
    {
        string? memberId =
            await AuthenticateAsync(
                context,
                auth,
                cancellationToken);

        if (memberId is null)
        {
            return Results.Unauthorized();
        }

        string winner =
            request.Winner?
                .Trim()
                .ToLowerInvariant()
            ?? string.Empty;

        string recordHash =
            request.RecordHash?
                .Trim()
                .ToLowerInvariant()
            ?? string.Empty;

        if (winner is not (
                "player1" or
                "player2"))
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "Winner must be player1 or player2."));
        }

        if (!Regex.IsMatch(
                recordHash,
                "^[a-f0-9]{64}$"))
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "RecordHash must be a SHA-256 hex value."));
        }

        MatchWriteResponse response =
            await matches.ReportResultAsync(
                matchId,
                memberId,
                request with
                {
                    Winner = winner,
                    RecordHash = recordHash
                },
                cancellationToken);

        return ToHttpResult(response);
    });


// ==================================================
// Completed game records
// ==================================================
app.MapPut(
    "/api/matches/{matchId:guid}/record",
    async (
        Guid matchId,
        HttpContext context,
        SaveGameRecordRequest request,
        AuthRepository auth,
        GameRecordRepository records,
        CancellationToken cancellationToken) =>
    {
        string? memberId = await AuthenticateAsync(
            context,
            auth,
            cancellationToken);

        if (memberId is null)
        {
            return Results.Unauthorized();
        }

        GameRecordWriteResponse response = await records.SaveAsync(
            matchId,
            memberId,
            request,
            cancellationToken);

        return response.Result switch
        {
            GameRecordWriteResult.Success => Results.Ok(response.Record),
            GameRecordWriteResult.NotFound => Results.NotFound(),
            GameRecordWriteResult.Forbidden => Results.StatusCode(
                StatusCodes.Status403Forbidden),
            GameRecordWriteResult.Invalid => Results.BadRequest(
                new ErrorResponse(response.Error ?? "The record is invalid.")),
            GameRecordWriteResult.Conflict => Results.Conflict(
                new ErrorResponse(response.Error ?? "A different record already exists.")),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
        };
    });

app.MapGet(
    "/api/records",
    async (
        int? limit,
        GameRecordRepository records,
        CancellationToken cancellationToken) =>
    {
        int safeLimit = Math.Clamp(limit ?? 50, 1, 200);
        return Results.Ok(await records.ListAsync(safeLimit, cancellationToken));
    });

app.MapGet(
    "/api/records/{matchId:guid}",
    async (
        Guid matchId,
        GameRecordRepository records,
        CancellationToken cancellationToken) =>
    {
        GameRecordResponse? record = await records.GetAsync(
            matchId,
            cancellationToken);

        return record is null
            ? Results.NotFound()
            : Results.Ok(record);
    });

app.MapPost(
    "/api/records/{matchId:guid}/hide",
    async (
        Guid matchId,
        HttpContext context,
        GameRecordRepository records,
        AuthRepository auth,
        CancellationToken cancellationToken) =>
    {
        string? memberId = await AuthenticateAsync(
            context,
            auth,
            cancellationToken);

        if (memberId is null)
        {
            return Results.Unauthorized();
        }

        GameRecordWriteResult result = await records.HideAsync(
            matchId,
            memberId,
            cancellationToken);

        return result switch
        {
            GameRecordWriteResult.Success => Results.NoContent(),
            GameRecordWriteResult.NotFound => Results.NotFound(),
            GameRecordWriteResult.Forbidden => Results.StatusCode(
                StatusCodes.Status403Forbidden),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
        };
    });


// ==================================================
// 管理者：係争中対戦一覧
// ==================================================
app.MapGet(
    "/api/admin/matches/disputed",
    async (
        HttpContext context,
        MatchRepository matches,
        IConfiguration configuration,
        CancellationToken cancellationToken) =>
    {
        if (!IsAdmin(
                context,
                configuration))
        {
            return Results.Unauthorized();
        }

        IReadOnlyList<MatchResponse> disputed =
            await matches.GetDisputedAsync(
                cancellationToken);

        return Results.Ok(disputed);
    });


// ==================================================
// 管理者：係争対戦解決
// ==================================================
app.MapPost(
    "/api/admin/matches/{matchId:guid}/resolve",
    async (
        Guid matchId,
        HttpContext context,
        ResolveMatchRequest request,
        MatchRepository matches,
        IConfiguration configuration,
        CancellationToken cancellationToken) =>
    {
        if (!IsAdmin(
                context,
                configuration))
        {
            return Results.Unauthorized();
        }

        string winner =
            request.Winner?
                .Trim()
                .ToLowerInvariant()
            ?? string.Empty;

        string recordHash =
            request.RecordHash?
                .Trim()
                .ToLowerInvariant()
            ?? string.Empty;

        string reason =
            request.Reason?.Trim()
            ?? string.Empty;

        if (winner is not (
                "player1" or
                "player2") ||
            !Regex.IsMatch(
                recordHash,
                "^[a-f0-9]{64}$") ||
            reason.Length is < 1 or > 500)
        {
            return Results.BadRequest(
                new ErrorResponse(
                    "Winner, record hash, or reason is invalid."));
        }

        MatchWriteResponse response =
            await matches.ResolveDisputeAsync(
                matchId,
                request with
                {
                    Winner = winner,
                    RecordHash = recordHash,
                    Reason = reason
                },
                cancellationToken);

        return ToHttpResult(response);
    });


// ==================================================
// DB初期化・起動
// ==================================================
await app.Services
    .GetRequiredService<GoryujinDatabase>()
    .InitializeAsync();

await app.RunAsync();


// ==================================================
// 会員認証
// ==================================================
static async Task<string?> AuthenticateAsync(
    HttpContext context,
    AuthRepository auth,
    CancellationToken cancellationToken)
{
    return await auth.AuthenticateAsync(
        context.Request.Headers
            .Authorization
            .ToString(),
        cancellationToken);
}


// ==================================================
// Match結果 → HTTP結果
// ==================================================
static IResult ToHttpResult(
    MatchWriteResponse response)
{
    return response.Result switch
    {
        MatchWriteResult.Success =>
            Results.Ok(response.Match),

        MatchWriteResult.NotFound =>
            Results.NotFound(),

        MatchWriteResult.Forbidden =>
            Results.StatusCode(
                StatusCodes.Status403Forbidden),

        MatchWriteResult.Conflict =>
            Results.Conflict(
                new ErrorResponse(
                    response.Error ??
                    "The operation conflicts with match state.")),

        _ =>
            Results.StatusCode(
                StatusCodes
                    .Status500InternalServerError)
    };
}


// ==================================================
// 管理者認証
//
// 1. VPS管理用 X-Admin-Key
// 2. Unity WebGL用 X-Admin-Token
// ==================================================
static bool IsAdmin(
    HttpContext context,
    IConfiguration configuration)
{
    string expectedKey =
        configuration["Admin:ApiKey"]
        ?? string.Empty;

    string suppliedKey =
        context.Request.Headers[
            "X-Admin-Key"
        ].ToString();

    if (expectedKey.Length >= 32 &&
        suppliedKey.Length >= 32 &&
        AccessTokens.FixedTimeEquals(
            suppliedKey,
            expectedKey))
    {
        return true;
    }

    string adminToken =
        context.Request.Headers[
            "X-Admin-Token"
        ].ToString();

    return AdminSessionStore.IsValid(
        adminToken);
}


// ==================================================
// 管理者：会員編集 Request
// ==================================================
public sealed record AdminUpdateMemberRequest(
    string? Nickname,
    string? Pin);


// ==================================================
// 管理者：会員削除 Response
// ==================================================
public sealed record AdminDeleteMemberResponse(
    string MemberId,
    string Result);


// ==================================================
// 管理者ログイン Request / Response
// ==================================================
public sealed record AdminLoginRequest(
    string? Pin);

public sealed record AdminLoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt);


// ==================================================
// 管理者セッション
//
// Unity WebGLへは管理者ApiKeyを渡さず、
// ログイン成功後の一時トークンだけを渡す。
// 有効時間は30分。
// ==================================================
public static class AdminSessionStore
{
    private static readonly
        ConcurrentDictionary<
            string,
            DateTimeOffset>
        Sessions = new();

    public static string CreateToken()
    {
        Cleanup();

        string token =
            AccessTokens.Create();

        Sessions[token] =
            DateTimeOffset.UtcNow
                .AddMinutes(30);

        return token;
    }

    public static bool IsValid(
        string token)
    {
        if (string.IsNullOrWhiteSpace(
                token))
        {
            return false;
        }

        if (!Sessions.TryGetValue(
                token,
                out DateTimeOffset expiresAt))
        {
            return false;
        }

        if (expiresAt <=
            DateTimeOffset.UtcNow)
        {
            Sessions.TryRemove(
                token,
                out _);

            return false;
        }

        return true;
    }

    private static void Cleanup()
    {
        DateTimeOffset now =
            DateTimeOffset.UtcNow;

        foreach (var item in Sessions)
        {
            if (item.Value <= now)
            {
                Sessions.TryRemove(
                    item.Key,
                    out _);
            }
        }
    }
}


public partial class Program;
