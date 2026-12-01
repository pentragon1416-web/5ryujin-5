using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Fusion;
public class NetworkRecordManager : NetworkBehaviour
{
    public MoveDataLoader moveDataLoader;
    private const int MaxMoves = 512;

    [Networked, Capacity(MaxMoves)]
    public NetworkArray<NetworkMoveData> Moves => default;

    [Networked]
    public int MoveCount { get; set; }
    [Networked]
    public bool Turn { get; set; }

    private bool historyInitialized;

    public override void Spawned()
    {
        historyInitialized = false;

        if (Object.HasStateAuthority)
        {
            MoveCount = 0;
        }

        string backendMatchId = "";
        if (Runner != null &&
            Runner.SessionInfo.Properties.TryGetValue(
                "mi",
                out SessionProperty matchIdProperty))
        {
            backendMatchId = (string)matchIdProperty;

            if (SessionManager.Instance != null)
            {
                SessionManager.Instance.SetSessionIdentity(
                    Runner.SessionInfo.Name,
                    backendMatchId
                );
            }
        }
        else if (SessionManager.Instance != null)
        {
            backendMatchId =
                SessionManager.Instance.Settings.backendMatchId;
        }

        GameRecord.SetMatchId(backendMatchId);
        GameRecord.SetLocalRecord(false);
        GameRecord.ResetMoveDataList();
        GameRecord.ChangeModeTo(RecordMode.Record);
        StartCoroutine(Initialize());
    }
    IEnumerator Initialize()
    {
        // 0.5秒待機
        yield return new WaitForSeconds(0.5f);

        List<MoveData> moves = GetMoveDataList();

        // 観戦途中で届いたRPCと履歴再生が重ならないよう、
        // 最初の同期では盤面を履歴の状態へ一度そろえる。
        if (moves.Count > 0)
        {
            moveDataLoader.Reset();
        }

        moveDataLoader.LoadMoveDataList(moves);
        GameRecord.SetMoveDataList(moves);
        historyInitialized = true;
        // ここに遅延後の処理を書く
    }

    [Rpc(RpcSources.All, RpcTargets.All)]
    public void RpcAddMove(NetworkMoveData moveData)
    {
        if (MoveCount >= MaxMoves)
        {
            Debug.LogWarning("Move history is full.");
            return;
        }

        MoveData localMove = moveData.ToMoveData();
        Moves.Set(MoveCount, moveData);

        // 初回履歴の同期中は、盤面反映をInitializeへまとめる。
        // これにより観戦参加直後の1手が二重に表示されるのを防ぐ。
        if (historyInitialized)
        {
            // 勝敗判定はLoadMoveData内で発生するため、最終手を先に記録する。
            GameRecord.AddMoveData(localMove);
            moveDataLoader.LoadMoveData(localMove);
        }

        MoveCount++;
    }

    [Rpc(RpcSources.All, RpcTargets.All)]
    public void RpcChangeTurn()
    {
        Turn = !Turn;
    }
    public MoveData GetMove(int index)
    {
        if (index < 0 || index >= MoveCount)
            return null;

        return Moves.Get(index).ToMoveData();
    }

    public int GetMoveCount()
    {
        return MoveCount;
    }


    public bool GetTurn()
    {
        return Turn;
    }

    public List<MoveData> GetMoveDataList()
    {
        List<MoveData> moveList = new List<MoveData>(MoveCount);

        for (int i = 0; i < MoveCount; i++)
        {
            moveList.Add(Moves.Get(i).ToMoveData());
        }

        return moveList;
    }

    public bool CanAdd(MoveData md)
    {
        return moveDataLoader.mm.CanAdd(md);
    }
}

public struct NetworkMoveData : INetworkStruct
{
    public NetworkBool valid;
    public int turn;
    public NetworkBool player;
    public PieceType pieceType;
    public int rotation;
    public NetworkBool flipped;
    public int x;
    public int y;
    public NetworkBool touchdown;
    public NetworkBool pass;

    public static NetworkMoveData FromMoveData(MoveData data)
    {
        return new NetworkMoveData
        {
            valid = true,
            turn = data.turn,
            player = data.player,
            pieceType = data.pieceType,
            rotation = data.rotation,
            flipped = data.flipped,
            x = data.x,
            y = data.y,
            touchdown = data.touchdown,
            pass = data.pass
        };
    }

    public MoveData ToMoveData()
    {
        return new MoveData
        {
            turn = turn,
            player = player,
            pieceType = pieceType,
            rotation = rotation,
            flipped = flipped,
            x = x,
            y = y,
            touchdown = touchdown,
            pass = pass
        };
    }
}
