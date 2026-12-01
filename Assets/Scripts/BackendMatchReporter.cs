using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;

public static class BackendMatchReporter
{
    private const int StatusCheckIntervalMilliseconds = 2000;
    private const int MaximumStatusChecks = 30;

    private static bool isReporting;
    private static bool hasReported;
    private static int lastWinningPlayer;

    public static void Reset()
    {
        isReporting = false;
        hasReported = false;
        lastWinningPlayer = 0;
    }

    public static async UniTaskVoid ReportAsync(int winningPlayer)
    {
        if (isReporting || hasReported ||
            !BackendSession.IsAuthenticated ||
            SessionManager.Instance == null)
        {
            return;
        }

        string matchId = SessionManager.Instance.Settings.backendMatchId;
        if (string.IsNullOrEmpty(matchId))
        {
            return;
        }

        lastWinningPlayer = winningPlayer;
        isReporting = true;
        Board.instance?.HideRetryReportButton();
        try
        {
            string winner = winningPlayer == 1 ? "player1" : "player2";
            List<MoveData> moves = GameRecord.GetMoveDataList();
            string hash = GameRecordHash.Calculate(moves);
            Debug.Log(
                $"対局結果を送信します。棋譜: {moves.Count}手、ハッシュ: {hash}");
            BackendMatch match = await BackendApiClient.ReportResultAsync(
                matchId,
                winner,
                hash);

            hasReported = true;
            Debug.Log("対局結果を送信しました。状態: " + match.status);

            for (int checkCount = 0;
                 match.status == "playing" &&
                 checkCount < MaximumStatusChecks;
                 checkCount++)
            {
                await UniTask.Delay(StatusCheckIntervalMilliseconds);
                match = await BackendApiClient.GetMatchAsync(matchId);
            }

            if (match.status == "completed")
            {
                await RefreshCurrentMemberAsync();
                Debug.Log("対局結果が確定し、レーティングを更新しました。");
            }
            else if (match.status == "disputed")
            {
                Debug.LogWarning(
                    "対局結果が一致しなかったため、確認待ちになりました。");
            }
            else
            {
                Debug.LogWarning(
                    "相手の結果報告を待っています。レーティングはまだ更新されていません。");
            }
        }
        catch (System.Exception exception)
        {
            Debug.LogError("対局結果を送信できませんでした: " + exception.Message);
            Board.instance?.ShowRetryReportButton();
        }
        finally
        {
            isReporting = false;
        }
    }

    public static void RetryLastReport()
    {
        if (isReporting || lastWinningPlayer == 0)
        {
            return;
        }

        // 同じ内容の再送はバックエンド側で重複更新されない。
        hasReported = false;
        ReportAsync(lastWinningPlayer).Forget();
    }

    private static async UniTask RefreshCurrentMemberAsync()
    {
        BackendMember member =
            await BackendApiClient.GetCurrentMemberAsync();
        BackendSession.UpdateMember(member);

        if (SessionManager.Instance != null)
        {
            SessionManager.Instance.SetPlayerRating(member.rating);
        }
    }

}
