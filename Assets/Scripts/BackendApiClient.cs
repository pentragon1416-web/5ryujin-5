using System;
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;


// ==================================================
// 会員
// ==================================================
[Serializable]
public class BackendMember
{
    public string memberId;
    public string nickname;
    public int rating;
    public string league;
    public int wins;
    public int losses;
    public int games;
    public string registeredAt;
    public string lastPlayedAt;
}


// ==================================================
// 一般会員ログイン
// ==================================================
[Serializable]
public class BackendLoginResponse
{
    public string accessToken;
    public string expiresAt;
    public BackendMember member;
}


// ==================================================
// 管理者ログイン
// ==================================================
[Serializable]
public class BackendAdminLoginResponse
{
    public string accessToken;
    public string expiresAt;
}


// ==================================================
// 管理者セッション
// ==================================================
public static class BackendAdminSession
{
    public static string AccessToken
    {
        get;
        private set;
    } = "";

    public static string ExpiresAt
    {
        get;
        private set;
    } = "";

    public static bool IsLoggedIn
    {
        get
        {
            return !string.IsNullOrEmpty(
                AccessToken
            );
        }
    }

    public static void SetLogin(
        BackendAdminLoginResponse response)
    {
        if (response == null)
        {
            Clear();
            return;
        }

        AccessToken =
            response.accessToken ?? "";

        ExpiresAt =
            response.expiresAt ?? "";
    }

    public static void Clear()
    {
        AccessToken = "";
        ExpiresAt = "";
    }
}


// ==================================================
// 会員一覧
// ==================================================
[Serializable]
public class BackendMemberList
{
    public BackendMember[] items;
}


// ==================================================
// 対戦
// ==================================================
[Serializable]
public class BackendMatch
{
    public string matchId;
    public string roomNumber;
    public string gameLevel;
    public int turnTime;

    public string player1Id;
    public string player2Id;

    public string status;
    public string winner;

    public int player1RatingBefore;
    public int player1RatingAfter;

    public int player2RatingBefore;
    public int player2RatingAfter;
}

[Serializable]
public class BackendGameRecordSummary
{
    public string matchId;
    public string completedAt;
    public string gameLevel;
    public string player1Id;
    public string player2Id;
    public string player1Nickname;
    public string player2Nickname;
    public string winner;
    public int moveCount;
}

[Serializable]
public class BackendGameRecordSummaryList
{
    public BackendGameRecordSummary[] items;
}

[Serializable]
public class BackendGameRecord
{
    public string matchId;
    public string completedAt;
    public string player1Id;
    public string player2Id;
    public string winner;
    public string recordHash;
    public MoveData[] moves;
}


// ==================================================
// 会員登録 Request
// ==================================================
[Serializable]
internal class RegisterRequest
{
    public string nickname;
    public string pin;
}


// ==================================================
// 会員ログイン Request
// ==================================================
[Serializable]
internal class LoginRequest
{
    public string nickname;
    public string pin;
}


// ==================================================
// 管理者ログイン Request
// ==================================================
[Serializable]
internal class AdminLoginRequest
{
    public string pin;
}


// ==================================================
// 管理者：会員編集 Request
// ==================================================
[Serializable]
internal class AdminUpdateMemberRequest
{
    public string nickname;
    public string pin;
}


// ==================================================
// 管理者：会員削除 Response
// ==================================================
[Serializable]
public class BackendAdminDeleteMemberResponse
{
    public string memberId;
    public string result;
}


// ==================================================
// 対戦作成 Request
// ==================================================
[Serializable]
internal class CreateBackendMatchRequest
{
    public string roomNumber;
    public string gameLevel;
    public int turnTime;
}


// ==================================================
// 対戦結果 Request
// ==================================================
[Serializable]
internal class ReportBackendResultRequest
{
    public string winner;
    public string recordHash;
}

[Serializable]
internal class SaveBackendGameRecordRequest
{
    public string recordHash;
    public MoveData[] moves;
}


// ==================================================
// Backend API Exception
// ==================================================
public sealed class BackendApiException :
    Exception
{
    public long StatusCode
    {
        get;
    }

    public BackendApiException(
        long statusCode,
        string message)
        : base(message)
    {
        StatusCode = statusCode;
    }
}


// ==================================================
// Backend API Client
// ==================================================
public static class BackendApiClient
{
    public static string BaseUrl =
        "https://api.5ryujin.com";


    // ==================================================
    // 会員登録
    // ==================================================
    public static async UniTask<BackendMember>
        RegisterAsync(
            string nickname,
            string pin)
    {
        return await SendAsync<BackendMember>(
            "/api/auth/register",
            "POST",
            new RegisterRequest
            {
                nickname = nickname,
                pin = pin
            }
        );
    }


    // ==================================================
    // 会員ログイン
    // ==================================================
    public static async UniTask<BackendLoginResponse>
        LoginAsync(
            string nickname,
            string pin)
    {
        return await SendAsync<
            BackendLoginResponse>(
            "/api/auth/login",
            "POST",
            new LoginRequest
            {
                nickname = nickname,
                pin = pin
            }
        );
    }


    // ==================================================
    // 管理者ログイン
    // ==================================================
    public static async UniTask<
        BackendAdminLoginResponse>
        AdminLoginAsync(
            string pin)
    {
        BackendAdminLoginResponse response =
            await SendAsync<
                BackendAdminLoginResponse>(
                "/api/admin/login",
                "POST",
                new AdminLoginRequest
                {
                    pin = pin
                }
            );

        BackendAdminSession.SetLogin(
            response
        );

        return response;
    }


    // ==================================================
    // 管理者ログアウト
    // ==================================================
    public static void AdminLogout()
    {
        BackendAdminSession.Clear();
    }


    // ==================================================
    // 管理者：会員編集
    // ==================================================
    public static async UniTask<BackendMember>
        AdminUpdateMemberAsync(
            string memberId,
            string nickname,
            string pin)
    {
        return await SendAdminAsync<
            BackendMember>(
            "/api/admin/members/" +
            memberId,
            "PUT",
            new AdminUpdateMemberRequest
            {
                nickname = nickname,
                pin = pin
            }
        );
    }


    // ==================================================
    // 管理者：会員削除
    // ==================================================
    public static async UniTask<
        BackendAdminDeleteMemberResponse>
        AdminDeleteMemberAsync(
            string memberId)
    {
        return await SendAdminAsync<
            BackendAdminDeleteMemberResponse>(
            "/api/admin/members/" +
            memberId,
            "DELETE",
            null
        );
    }


    // ==================================================
    // 対戦作成
    // ==================================================
    public static async UniTask<BackendMatch>
        CreateMatchAsync(
            string roomNumber,
            string gameLevel,
            int turnTime)
    {
        return await SendAsync<
            BackendMatch>(
            "/api/matches",
            "POST",
            new CreateBackendMatchRequest
            {
                roomNumber = roomNumber,
                gameLevel = gameLevel,
                turnTime = turnTime
            },
            BackendSession.AccessToken
        );
    }


    // ==================================================
    // 自分の会員情報
    // ==================================================
    public static async UniTask<BackendMember>
        GetCurrentMemberAsync()
    {
        return await SendAsync<
            BackendMember>(
            "/api/members/me",
            "GET",
            null,
            BackendSession.AccessToken
        );
    }


    // ==================================================
    // 会員一覧・ランキング
    // ==================================================
    public static async UniTask<BackendMember[]>
        GetRankingAsync(
            int limit = 100)
    {
        string json =
            await SendTextAsync(
                "/api/members/ranking?limit=" +
                Mathf.Clamp(
                    limit,
                    1,
                    500
                ),
                "GET",
                null,
                null,
                null
            );

        BackendMemberList list =
            JsonUtility.FromJson<
                BackendMemberList>(
                "{\"items\":" +
                json +
                "}"
            );

        return
            list != null &&
            list.items != null
                ? list.items
                : Array.Empty<BackendMember>();
    }


    // ==================================================
    // 対戦参加
    // ==================================================
    public static async UniTask<BackendMatch>
        JoinMatchAsync(
            string matchId)
    {
        return await SendAsync<
            BackendMatch>(
            "/api/matches/" +
            matchId +
            "/join",
            "POST",
            null,
            BackendSession.AccessToken
        );
    }


    // ==================================================
    // 対戦情報取得
    // ==================================================
    public static async UniTask<BackendMatch>
        GetMatchAsync(
            string matchId)
    {
        return await SendAsync<
            BackendMatch>(
            "/api/matches/" +
            matchId,
            "GET",
            null,
            BackendSession.AccessToken
        );
    }


    // ==================================================
    // 対戦結果送信
    // ==================================================
    public static async UniTask<BackendMatch>
        ReportResultAsync(
            string matchId,
            string winner,
            string recordHash)
    {
        return await SendAsync<
            BackendMatch>(
            "/api/matches/" +
            matchId +
            "/results",
            "POST",
            new ReportBackendResultRequest
            {
                winner = winner,
                recordHash = recordHash
            },
            BackendSession.AccessToken
        );
    }


    public static async UniTask<BackendGameRecord>
        SaveGameRecordAsync(
            string matchId,
            System.Collections.Generic.List<MoveData> moves)
    {
        if (moves == null)
        {
            throw new System.ArgumentNullException(nameof(moves));
        }

        return await SendAsync<BackendGameRecord>(
            "/api/matches/" + matchId + "/record",
            "PUT",
            new SaveBackendGameRecordRequest
            {
                recordHash = GameRecordHash.Calculate(moves),
                moves = moves.ToArray()
            },
            BackendSession.AccessToken
        );
    }


    public static async UniTask<BackendGameRecordSummary[]>
        GetGameRecordListAsync(int limit = 50)
    {
        string json = await SendTextAsync(
            "/api/records?limit=" + Mathf.Clamp(limit, 1, 200),
            "GET",
            null,
            null,
            null
        );

        BackendGameRecordSummaryList list =
            JsonUtility.FromJson<BackendGameRecordSummaryList>(
                "{\"items\":" + json + "}"
            );

        return list != null && list.items != null
            ? list.items
            : System.Array.Empty<BackendGameRecordSummary>();
    }


    public static async UniTask<BackendGameRecord>
        GetGameRecordAsync(string matchId)
    {
        return await SendAsync<BackendGameRecord>(
            "/api/records/" + matchId,
            "GET",
            null
        );
    }

    public static async UniTask HideGameRecordAsync(string matchId)
    {
        await SendTextAsync(
            "/api/records/" + matchId + "/hide",
            "POST",
            null,
            BackendSession.AccessToken,
            null
        );
    }


    // ==================================================
    // 一般API送信
    // ==================================================
    private static async UniTask<T>
        SendAsync<T>(
            string path,
            string method,
            object body,
            string accessToken = null)
    {
        string response =
            await SendTextAsync(
                path,
                method,
                body,
                accessToken,
                null
            );

        return JsonUtility.FromJson<T>(
            response
        );
    }


    // ==================================================
    // 管理者API送信
    // ==================================================
    private static async UniTask<T>
        SendAdminAsync<T>(
            string path,
            string method,
            object body)
    {
        if (!BackendAdminSession.IsLoggedIn)
        {
            throw new BackendApiException(
                401,
                "管理者ログインが必要です。"
            );
        }

        string response =
            await SendTextAsync(
                path,
                method,
                body,
                null,
                BackendAdminSession.AccessToken
            );

        return JsonUtility.FromJson<T>(
            response
        );
    }


    // ==================================================
    // HTTP通信本体
    // ==================================================
    private static async UniTask<string>
        SendTextAsync(
            string path,
            string method,
            object body,
            string accessToken,
            string adminToken)
    {
        byte[] bodyBytes =
            body == null
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(
                    JsonUtility.ToJson(body)
                );

        using (
            UnityWebRequest request =
                new UnityWebRequest(
                    BaseUrl.TrimEnd('/') +
                    path,
                    method
                )
        )
        {
            request.downloadHandler =
                new DownloadHandlerBuffer();

            if (body != null)
            {
                request.uploadHandler =
                    new UploadHandlerRaw(
                        bodyBytes
                    );

                request.SetRequestHeader(
                    "Content-Type",
                    "application/json"
                );
            }

            // --------------------------------------------------
            // 一般会員トークン
            // --------------------------------------------------
            if (!string.IsNullOrEmpty(
                    accessToken))
            {
                request.SetRequestHeader(
                    "Authorization",
                    "Bearer " +
                    accessToken
                );
            }

            // --------------------------------------------------
            // 管理者用一時トークン
            // --------------------------------------------------
            if (!string.IsNullOrEmpty(
                    adminToken))
            {
                request.SetRequestHeader(
                    "X-Admin-Token",
                    adminToken
                );
            }

            try
{
    await request
        .SendWebRequest()
        .ToUniTask();
}
catch (UnityWebRequestException)
{
    // HTTP 401などの通信エラーは、
    // 下の共通処理でBackendApiExceptionへ変換する
}

if (request.result !=
    UnityWebRequest.Result.Success)
            {
                string detail =
                    string.IsNullOrWhiteSpace(
                        request
                            .downloadHandler
                            .text
                    )
                        ? request.error
                        : request
                            .downloadHandler
                            .text;

                // 管理者セッションが期限切れなら
                // Unity側のトークンも破棄
                if (request.responseCode == 401 &&
                    !string.IsNullOrEmpty(
                        adminToken))
                {
                    BackendAdminSession.Clear();
                }

                throw new BackendApiException(
                    request.responseCode,
                    detail
                );
            }

            return
                request
                    .downloadHandler
                    .text;
        }
    }
}                  
