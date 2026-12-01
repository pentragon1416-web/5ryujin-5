using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 直前のCPU対戦棋譜を端末へ保存します。オンライン棋譜とは分離します。
/// </summary>
public static class LocalCpuGameRecordStore
{
    private const string PlayerPrefsKey = "goryujin.cpu-record.v1";

    public static bool HasRecord()
    {
        return PlayerPrefs.HasKey(PlayerPrefsKey) &&
               TryLoad(out List<MoveData> moves) &&
               moves.Count > 0;
    }

    public static void Save(IReadOnlyList<MoveData> moves)
    {
        if (moves == null)
        {
            throw new ArgumentNullException(nameof(moves));
        }

        var record = new StoredRecord();
        for (int i = 0; i < moves.Count; i++)
        {
            MoveData move = moves[i];
            if (move != null)
            {
                record.moves.Add(StoredMove.FromMoveData(move));
            }
        }

        PlayerPrefs.SetString(PlayerPrefsKey, JsonUtility.ToJson(record));
        PlayerPrefs.Save();
    }

    public static bool TryLoad(out List<MoveData> moves)
    {
        moves = new List<MoveData>();
        if (!PlayerPrefs.HasKey(PlayerPrefsKey))
        {
            return false;
        }

        try
        {
            StoredRecord record = JsonUtility.FromJson<StoredRecord>(
                PlayerPrefs.GetString(PlayerPrefsKey));
            if (record == null || record.moves == null)
            {
                return false;
            }

            foreach (StoredMove storedMove in record.moves)
            {
                moves.Add(storedMove.ToMoveData());
            }

            return true;
        }
        catch (Exception exception)
        {
            Debug.LogWarning("CPU棋譜を読み込めませんでした: " + exception.Message);
            moves.Clear();
            return false;
        }
    }

    public static void Clear()
    {
        PlayerPrefs.DeleteKey(PlayerPrefsKey);
        PlayerPrefs.Save();
    }

    [Serializable]
    private sealed class StoredRecord
    {
        public List<StoredMove> moves = new List<StoredMove>();
    }

    [Serializable]
    private sealed class StoredMove
    {
        public int turn;
        public bool player;
        public PieceType pieceType;
        public int rotation;
        public bool flipped;
        public int x;
        public int y;
        public bool touchdown;
        public bool pass;

        public static StoredMove FromMoveData(MoveData move)
        {
            return new StoredMove
            {
                turn = move.turn,
                player = move.player,
                pieceType = move.pieceType,
                rotation = move.rotation,
                flipped = move.flipped,
                x = move.x,
                y = move.y,
                touchdown = move.touchdown,
                pass = move.pass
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
}
