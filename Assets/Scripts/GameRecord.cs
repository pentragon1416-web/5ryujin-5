using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

//シングルトンのMonoBehaviourにしてからシーンの間をたらいまわしすることで機能させる。


public static class GameRecord
{
    private static RecordMode mode = RecordMode.Normal;
    private static string id = "";
    private static string name = "";
    private static string date = "";
    private static string matchId = "";
    private static bool isLocalRecord;
    private static List<MoveData> moveDataList = new List<MoveData>();

    public static void UpdateDate()
    {
        string updateDate = DateTime.Now.ToString("yyyy-MM-dd");
        date = updateDate;
    }

    public static void SetId(string new_id){
        id = new_id;
    }

    public static void SetName(string new_name){
        name = new_name;
    }

    public static void ChangeModeTo(RecordMode new_mode){
        mode = new_mode;
    }

    public static string GetId()
    {
        return id;
    }

    public static string GetName(){
        return name;
    }

    public static string GetDate(){
        return date;
    }

    public static void SetMatchId(string newMatchId)
    {
        matchId = newMatchId ?? "";
    }

    public static string GetMatchId()
    {
        return matchId;
    }

    public static void SetLocalRecord(bool value)
    {
        isLocalRecord = value;
    }

    public static bool IsLocalRecord()
    {
        return isLocalRecord;
    }

    public static RecordMode GetMode(){
        return mode;
    }

    // moveDataList
    public static void AddMoveData(MoveData md)
    {
        Debug.Log("GameRecordにMoveDataを追加しました。");
        moveDataList.Add(md);
    }

    public static void SetMoveDataList(List<MoveData> mdList)
    {
        moveDataList = mdList;
    }

    public static void ResetMoveDataList(){
        moveDataList = new List<MoveData>();
    }

    public static List<MoveData> GetMoveDataList()
    {
        return moveDataList;
    }
}

public enum RecordMode{
    Record,
    Normal,
    Replay,
}

public static class GameRecordHash
{
    private const string FormatVersion = "goryujin-record-v1";

    public static string Calculate(IReadOnlyList<MoveData> moves)
    {
        if (moves == null)
        {
            throw new ArgumentNullException(nameof(moves));
        }

        StringBuilder source = new StringBuilder();
        source.Append(FormatVersion).Append('\n');
        source.Append(moves.Count.ToString(CultureInfo.InvariantCulture))
            .Append('\n');

        for (int index = 0; index < moves.Count; index++)
        {
            MoveData move = moves[index] ??
                throw new ArgumentException(
                    "The game record contains an empty move.",
                    nameof(moves));

            source.Append(index.ToString(CultureInfo.InvariantCulture))
                .Append('|')
                .Append(move.turn.ToString(CultureInfo.InvariantCulture))
                .Append('|')
                .Append(move.player ? '1' : '0')
                .Append('|')
                .Append(((int)move.pieceType).ToString(
                    CultureInfo.InvariantCulture))
                .Append('|')
                .Append(move.rotation.ToString(CultureInfo.InvariantCulture))
                .Append('|')
                .Append(move.flipped ? '1' : '0')
                .Append('|')
                .Append(move.x.ToString(CultureInfo.InvariantCulture))
                .Append('|')
                .Append(move.y.ToString(CultureInfo.InvariantCulture))
                .Append('|')
                .Append(move.touchdown ? '1' : '0')
                .Append('\n');
        }

        using (SHA256 sha256 = SHA256.Create())
        {
            byte[] hash = sha256.ComputeHash(
                Encoding.UTF8.GetBytes(source.ToString()));
            StringBuilder hex = new StringBuilder(hash.Length * 2);
            foreach (byte value in hash)
            {
                hex.Append(value.ToString("x2", CultureInfo.InvariantCulture));
            }

            return hex.ToString();
        }
    }
}
