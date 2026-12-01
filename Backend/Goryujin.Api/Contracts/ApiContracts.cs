namespace Goryujin.Api.Contracts;

public sealed record RegisterRequest(string Nickname, string Pin);
public sealed record LoginRequest(string Nickname, string Pin);

public sealed record MemberResponse(
    string MemberId,
    string Nickname,
    int Rating,
    string League,
    int Wins,
    int Losses,
    int Games,
    DateTimeOffset RegisteredAt,
    DateTimeOffset? LastPlayedAt);

public sealed record LoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    MemberResponse Member);

public sealed record CreateMatchRequest(
    string RoomNumber,
    string GameLevel,
    int TurnTime);

public sealed record ReportResultRequest(
    string Winner,
    string RecordHash);

public sealed record ResolveMatchRequest(
    string Winner,
    string RecordHash,
    string Reason);

public sealed record MatchResponse(
    Guid MatchId,
    string RoomNumber,
    string GameLevel,
    int TurnTime,
    string? Player1Id,
    string Player2Id,
    string Status,
    string? Winner,
    int? Player1RatingBefore,
    int? Player1RatingAfter,
    int? Player2RatingBefore,
    int? Player2RatingAfter);

public sealed record RecordMove(
    int Turn,
    bool Player,
    int PieceType,
    int Rotation,
    bool Flipped,
    int X,
    int Y,
    bool Touchdown);

public sealed record SaveGameRecordRequest(
    string RecordHash,
    IReadOnlyList<RecordMove> Moves);

public sealed record GameRecordSummaryResponse(
    Guid MatchId,
    DateTimeOffset CompletedAt,
    string Player1Id,
    string Player2Id,
    string Player1Nickname,
    string Player2Nickname,
    string Winner,
    int MoveCount);

public sealed record GameRecordResponse(
    Guid MatchId,
    DateTimeOffset CompletedAt,
    string Player1Id,
    string Player2Id,
    string Winner,
    string RecordHash,
    IReadOnlyList<RecordMove> Moves);

public sealed record ErrorResponse(string Error);
