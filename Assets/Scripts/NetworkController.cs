using System.Collections.Generic;
using Fusion;
using UnityEngine;

public class NetworkController :
    NetworkBehaviour
{
    // ==================================================
    // Network共有データ
    // ==================================================

    [Networked]
    public int timerLimit { get; set; }

    // false：下側Player1の手番
    // true ：上側Player2の手番
    [Networked]
    public bool master { get; set; }

    // ==================================================
    // ローカル参照
    // ==================================================

    private NetworkPieceCursor networkPieceCursor;
    private Timer timer;
    private MessageController messageController;

    // ==================================================
    // 初期設定
    // ==================================================

    public void SetNetworkPieceCursor(
        NetworkPieceCursor cursor)
    {
        networkPieceCursor = cursor;
    }

    public void SetTimer(
        Timer newTimer)
    {
        timer = newTimer;
    }

    public void SetMessageController(
        MessageController controller)
    {
        messageController = controller;
    }

    // ==================================================
    // 駒操作
    // ==================================================

    public void PutButton()
    {
        if (networkPieceCursor == null)
        {
            Debug.LogWarning(
                "★ PutButton：" +
                "NetworkPieceCursorがありません"
            );
            return;
        }

        networkPieceCursor.PutButton();
    }

    public void RotateButton()
    {
        if (networkPieceCursor == null)
        {
            Debug.LogWarning(
                "★ RotateButton：" +
                "NetworkPieceCursorがありません"
            );
            return;
        }

        networkPieceCursor.RotateButton();
    }

    public void FlipButton()
    {
        if (networkPieceCursor == null)
        {
            Debug.LogWarning(
                "★ FlipButton：" +
                "NetworkPieceCursorがありません"
            );
            return;
        }

        networkPieceCursor.FlipButton();
    }

    public bool GetMaster()
    {
        return master;
    }

    // ==================================================
    // Player1名をRoomへ公開
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.StateAuthority
    )]
    public void RpcPublishPlayer1Name(
        string player1Name)
    {
        if (Runner == null)
        {
            Debug.LogError(
                "★ Player1名更新失敗：" +
                "Runnerがありません"
            );
            return;
        }

        if (string.IsNullOrWhiteSpace(
                player1Name))
        {
            player1Name = "NoName";
        }

        // GameLauncherでRoom作成時に用意した
        // p1プロパティを実際のPlayer1名へ更新する
        Dictionary<string, SessionProperty>
            properties =
                new Dictionary<
                    string,
                    SessionProperty
                >
                {
                    {
                        "p1",
                        player1Name
                    }
                };

        Runner.SessionInfo
            .UpdateCustomProperties(
                properties
            );

        Debug.Log(
            "★ Player1名をRoomへ登録しました : " +
            player1Name
        );
    }

    // ==================================================
    // Board：投了
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcBoardGiveUp(int player)
    {
        if (Board.instance == null)
        {
            Debug.LogWarning(
                "★ RpcBoardGiveUp：" +
                "Board.instanceがありません"
            );
            return;
        }

        Board.instance.Giveup(
            player
        );
    }

    // ==================================================
    // Board：手番変更
    //
    // false：下側Player1
    // true ：上側Player2
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcBoardChangeTo(
        bool newTurn)
    {
        if (Board.instance == null)
        {
            Debug.LogWarning(
                "★ RpcBoardChangeTo：" +
                "Board.instanceがありません"
            );
            return;
        }

        Board.instance.ChangeTo(
            newTurn
        );
    }

    // ==================================================
    // Timer：PASS・時間切れ
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcTimerSkip(
        bool player)
    {
        if (timer == null)
        {
            Debug.LogWarning(
                "★ RpcTimerSkip：" +
                "Timerがありません"
            );
            return;
        }

        timer.Skip(
            player
        );
    }

    // ==================================================
    // Timer：カウンター初期化
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcResetCounter()
    {
        Timer.ResetCounter();
        Timer.StartCounter();
    }

    // ==================================================
    // Timer：制限時間をNetwork変数へ保存
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.StateAuthority
    )]
    public void RpcSetTimerLimit(
        int newLimit)
    {
        timerLimit = newLimit;

        Debug.Log(
            "★ Timer制限時間を登録 : " +
            timerLimit
        );
    }

    // ==================================================
    // Timer：制限時間を各端末へ適用
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcApplyTimerLimit()
    {
        Timer.limit =
            timerLimit;

        Debug.Log(
            "★ Timer制限時間を適用 : " +
            Timer.limit
        );
    }

    // ==================================================
    // Message：通常表示
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcShowMessage(
        string message)
    {
        if (messageController == null)
        {
            return;
        }

        messageController.ShowMessage(
            message
        );
    }

    // ==================================================
    // Message：HOMEボタン付き表示
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void
        RpcShowMessageWithGoTitleButton(
            string message)
    {
        if (messageController == null)
        {
            return;
        }

        messageController
            .ShowMessageWithGoTitleButton(
                message
            );
    }

    // ==================================================
    // Message：非表示
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcHideMessage()
    {
        if (messageController == null)
        {
            return;
        }

        messageController.HideMessage();
    }

    // ==================================================
    // Message：遅延して非表示
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.All
    )]
    public void RpcHideMessageAfterDelay(
        float delay)
    {
        if (messageController == null)
        {
            return;
        }

        messageController
            .HideMessageAfterDelay(
                delay
            );
    }

    // ==================================================
    // 初手・手番情報
    //
    // false：下側Player1が先手
    // true ：上側Player2が先手
    // ==================================================

    [Rpc(
        RpcSources.All,
        RpcTargets.StateAuthority
    )]
    public void RpcSetMaster(
        bool newMaster)
    {
        master = newMaster;

        Debug.Log(
            "★ 初手情報を設定 : " +
            (
                master
                    ? "Player2 / Upper"
                    : "Player1 / Lower"
            )
        );
    }
}