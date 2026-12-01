using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class KifuListUI : MonoBehaviour
{
    private const int MaxRecordCount = 12;

    public GameObject buttonPrefab;
    public Transform parent;

    [Header("移動先のMainシーン名")]
    public string mainSceneName = "MainScene";

    private readonly List<GameObject> createdButtons = new List<GameObject>();
    private readonly HashSet<string> hiddenMatchIds = new HashSet<string>();
    private bool hideMode;

    private void Awake()
    {
        parent = ScrollableListUtility.Configure(parent);
    }

    public void CreateList(BackendGameRecordSummary[] recordSummaries)
    {
        ClearList();

        if (recordSummaries == null || buttonPrefab == null || parent == null)
        {
            return;
        }

        var latestRecords =
            new List<BackendGameRecordSummary>(recordSummaries);

        latestRecords.Sort(
            (left, right) =>
                GetCompletedTime(right).CompareTo(
                    GetCompletedTime(left))
        );

        int count = Mathf.Min(latestRecords.Count, MaxRecordCount);
        for (int index = 0; index < count; index++)
        {
            BackendGameRecordSummary summary = latestRecords[index];
            if (summary != null && !hiddenMatchIds.Contains(summary.matchId))
            {
                CreateRecordButton(summary);
            }
        }
    }

    private void ClearList()
    {
        foreach (GameObject button in createdButtons)
        {
            if (button != null)
            {
                Destroy(button);
            }
        }

        createdButtons.Clear();
    }

    private void CreateRecordButton(BackendGameRecordSummary summary)
    {
        GameObject buttonObject = Instantiate(buttonPrefab, parent);
        createdButtons.Add(buttonObject);

        RectTransform rectTransform =
            buttonObject.GetComponent<RectTransform>();
        if (rectTransform != null)
        {
            rectTransform.sizeDelta = new Vector2(760f, 150f);
        }

        LayoutElement layoutElement =
            buttonObject.GetComponent<LayoutElement>();
        if (layoutElement == null)
        {
            layoutElement = buttonObject.AddComponent<LayoutElement>();
        }
        layoutElement.preferredWidth = 760f;
        layoutElement.preferredHeight = 150f;

        TextMeshProUGUI text =
            buttonObject.GetComponentInChildren<TextMeshProUGUI>();
        if (text != null)
        {
            string date = FormatDate(summary.completedAt);
            string gameLevel = string.IsNullOrWhiteSpace(summary.gameLevel)
                ? "---"
                : summary.gameLevel;
            string player1Name = string.IsNullOrWhiteSpace(
                summary.player1Nickname)
                ? summary.player1Id
                : summary.player1Nickname;
            string player2Name = string.IsNullOrWhiteSpace(
                summary.player2Nickname)
                ? summary.player2Id
                : summary.player2Nickname;

            text.text =
                date + "  " + gameLevel + "\n" +
                player1Name + " - " + player2Name;
        }

        Button button = buttonObject.GetComponent<Button>();
        if (button == null)
        {
            Debug.LogError("棋譜ボタンPrefabにButtonが設定されていません。");
            return;
        }

        string matchId = summary.matchId;
        button.onClick.AddListener(
            () => HandleRecordClick(buttonObject, matchId));
    }

    public void BeginHideMode()
    {
        hideMode = true;
        Debug.Log("棋譜の一時非表示モードです。非表示にする棋譜を選択してください。");
    }

    private void HandleRecordClick(GameObject buttonObject, string matchId)
    {
        if (hideMode)
        {
            hideMode = false;
            HideRecordAsync(buttonObject, matchId).Forget();
            return;
        }

        LoadRecordAsync(matchId).Forget();
    }

    private async UniTaskVoid HideRecordAsync(
        GameObject buttonObject,
        string matchId)
    {
        try
        {
            await BackendApiClient.HideGameRecordAsync(matchId);
            hiddenMatchIds.Add(matchId);
            createdButtons.Remove(buttonObject);
            Destroy(buttonObject);
            Debug.Log("棋譜を全利用者の一覧から非表示にしました: " + matchId);
        }
        catch (Exception exception)
        {
            Debug.LogError(
                "棋譜を非表示にできませんでした。当事者としてログインしているか確認してください: " +
                exception.Message);
        }
    }

    private async UniTaskVoid LoadRecordAsync(string matchId)
    {
        try
        {
            BackendGameRecord record =
                await BackendApiClient.GetGameRecordAsync(matchId);

            GameRecord.ResetMoveDataList();
            GameRecord.SetMoveDataList(
                record != null && record.moves != null
                    ? new List<MoveData>(record.moves)
                    : new List<MoveData>()
            );
            GameRecord.SetMatchId(matchId);
            GameRecord.SetLocalRecord(false);
            GameRecord.ChangeModeTo(RecordMode.Replay);
            SceneManager.LoadScene(mainSceneName);
        }
        catch (Exception exception)
        {
            Debug.LogError("棋譜を読み込めませんでした: " + exception.Message);
        }
    }

    private static string FormatDate(string value)
    {
        return DateTimeOffset.TryParse(value, out DateTimeOffset date)
            ? date.ToLocalTime().ToString("yyyy-MM-dd")
            : value;
    }

    private static DateTimeOffset GetCompletedTime(
        BackendGameRecordSummary summary)
    {
        if (summary != null &&
            DateTimeOffset.TryParse(
                summary.completedAt,
                out DateTimeOffset completedTime))
        {
            return completedTime;
        }

        return DateTimeOffset.MinValue;
    }
}
