using UnityEngine;
using TMPro;

public class RoomNumber : MonoBehaviour
{
    [Header("Room番号表示")]
    public TextMeshProUGUI tmp;

    void Start()
    {
        if (tmp == null)
        {
            Debug.LogError("RoomNumber：tmp が設定されていません。");
            return;
        }

        if (SessionManager.Instance == null)
        {
            Debug.LogError("RoomNumber：SessionManager.Instance がありません。");
            return;
        }

        if (GameRecord.GetMode() == RecordMode.Replay)
        {
            SetModeLabel("RPL");
            return;
        }

        RoomSettings settings = SessionManager.Instance.Settings;

        if (settings.matchMode == MatchMode.Cpu)
        {
            SetModeLabel(GetDifficultyLabel(settings.cpuDifficulty));
            return;
        }

        string roomNumber = settings.roomNumber;

        if (string.IsNullOrEmpty(roomNumber))
        {
            tmp.text = "----";
            return;
        }

        if (roomNumber.StartsWith("Room"))
        {
            roomNumber = roomNumber.Substring(4);
        }

        tmp.text = roomNumber;
    }

    private void SetModeLabel(string label)
    {
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.enableAutoSizing = false;
        tmp.fontSize = 40f;

        tmp.text = label;
    }

    private static string GetDifficultyLabel(CpuDifficulty difficulty)
    {
        switch (difficulty)
        {
            case CpuDifficulty.Easy:
                return "EZY";
            case CpuDifficulty.Hard:
                return "HRD";
            case CpuDifficulty.Normal:
            default:
                return "NRM";
        }
    }
}
