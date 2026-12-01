using System.Collections;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;

public class RecordAgent : MonoBehaviour
{
    public KifuListUI kifuListUI;

    [SerializeField]
    private float refreshIntervalSeconds = 15f;

    private bool isRefreshing;

    private void Start()
    {
        InitializeAsync().Forget();
        StartCoroutine(RefreshPeriodically());
    }

    private async UniTaskVoid InitializeAsync()
    {
        if (GameRecord.GetMode() == RecordMode.Record &&
            GameRecord.IsLocalRecord())
        {
            // CPU対戦の棋譜は端末内に保持し、HOMEの再生ボタンから開く。
            GameRecord.ChangeModeTo(RecordMode.Normal);
        }
        else if (GameRecord.GetMode() == RecordMode.Record)
        {
            await SaveCompletedRecordAsync();
        }

        await RefreshRecordListAsync();
    }

    private async UniTask SaveCompletedRecordAsync()
    {
        string matchId = GameRecord.GetMatchId();
        if (string.IsNullOrWhiteSpace(matchId) ||
            !BackendSession.IsAuthenticated)
        {
            Debug.LogWarning(
                "棋譜を共通バックエンドへ保存できません。対戦IDまたはログイン情報がありません。"
            );
            return;
        }

        if (SessionManager.Instance != null &&
            SessionManager.Instance.GetMatchRole() == MatchRole.Spectator)
        {
            return;
        }

        try
        {
            List<MoveData> moves = GameRecord.GetMoveDataList();
            await BackendApiClient.SaveGameRecordAsync(matchId, moves);
            GameRecord.ChangeModeTo(RecordMode.Normal);
            Debug.Log("棋譜を共通バックエンドへ保存しました: " + matchId);
        }
        catch (System.Exception exception)
        {
            Debug.LogError(
                "棋譜を共通バックエンドへ保存できませんでした: " +
                exception.Message
            );
        }
    }

    public void RefreshRecordList()
    {
        RefreshRecordListAsync().Forget();
    }

    private async UniTask RefreshRecordListAsync()
    {
        if (isRefreshing || kifuListUI == null)
        {
            return;
        }

        isRefreshing = true;
        try
        {
            BackendGameRecordSummary[] records =
                await BackendApiClient.GetGameRecordListAsync(12);
            kifuListUI.CreateList(records);
        }
        catch (System.Exception exception)
        {
            Debug.LogError(
                "共通棋譜一覧を取得できませんでした: " + exception.Message
            );
        }
        finally
        {
            isRefreshing = false;
        }
    }

    private IEnumerator RefreshPeriodically()
    {
        float interval = Mathf.Max(5f, refreshIntervalSeconds);
        while (true)
        {
            yield return new WaitForSecondsRealtime(interval);
            RefreshRecordList();
        }
    }
}
