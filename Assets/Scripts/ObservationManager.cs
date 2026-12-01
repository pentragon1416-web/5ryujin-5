using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using Fusion.Sockets;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class ObservationManager :
    MonoBehaviour,
    INetworkRunnerCallbacks
{
    [Header("Observe一覧")]
    [SerializeField] private Transform content;
    [SerializeField] private GameObject observeButtonPrefab;
    [SerializeField] private Button entryButton;
    [SerializeField] private TMP_InputField nameField;
    [SerializeField] private TMP_InputField pinField;

    [Header("Photon Fusion")]
    [SerializeField] private NetworkRunner networkRunnerPrefab;

    private NetworkRunner lobbyRunner;

    private GameObject selectedButton;
    private string selectedRoomName = "";
    private string selectedBackendMatchId = "";
    private readonly Dictionary<string, string> activeObservationRooms =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private bool isShuttingDown;
    private bool isChangingScene;
    private Coroutine pendingEmptyListClear;

    private const float EmptyListGraceSeconds = 15f;
    private const int MaxObserveRoomCount = 12;

    // ==================================================
    // Start
    // ==================================================
    private async void Start()
    {
        content = ScrollableListUtility.Configure(content);
        BindLoginFields();
        BindCancelButton();
        BindHomeButton();
        await ConnectToLobby();
    }

    private void BindLoginFields()
    {
        if (nameField == null)
        {
            GameObject nameObject = GameObject.Find("NameField");
            if (nameObject != null)
            {
                nameField = nameObject.GetComponent<TMP_InputField>();
            }
        }

        if (pinField == null)
        {
            GameObject pinObject = GameObject.Find("PinField");
            if (pinObject != null)
            {
                pinField = pinObject.GetComponent<TMP_InputField>();
            }
        }

        if (nameField != null)
        {
            nameField.characterLimit = 8;
        }

        if (pinField != null)
        {
            pinField.characterLimit = 4;
            pinField.contentType = TMP_InputField.ContentType.Password;
            pinField.ForceLabelUpdate();
        }
    }

    private void BindHomeButton()
    {
        GameObject homeObject = GameObject.Find("Home");

        Button homeButton = homeObject != null
            ? homeObject.GetComponent<Button>()
            : null;

        if (homeButton == null)
        {
            Debug.LogError("★ Observation：Homeボタンが見つかりません");
            return;
        }

        homeButton.onClick.RemoveAllListeners();
        homeButton.onClick.AddListener(GoToHome);

        Debug.Log("★ Observation：Homeボタンを設定しました");
    }

    private void BindCancelButton()
    {
        if (entryButton == null)
        {
            GameObject cancelObject = GameObject.Find("Cancel");

            if (cancelObject != null)
            {
                entryButton = cancelObject.GetComponent<Button>();
            }
        }

        if (entryButton == null)
        {
            Debug.LogError("★ Observation：Cancelボタンが見つかりません");
            return;
        }

        entryButton.gameObject.SetActive(true);

        entryButton.onClick.RemoveAllListeners();
        entryButton.onClick.AddListener(BeginHideRecordMode);

        TMP_Text buttonText =
            entryButton.GetComponentInChildren<TMP_Text>();

        if (buttonText != null)
        {
            buttonText.text = "Cancel";
        }

        Debug.Log("★ Observation：Cancelボタンを設定しました");
    }
    private async void BeginHideRecordMode()
    {
        if (!await EnsureAuthenticatedAsync())
        {
            return;
        }

        KifuListUI kifuList = FindObjectOfType<KifuListUI>();
        if (kifuList == null)
        {
            Debug.LogWarning("★ 非表示にできるKifu Record一覧が見つかりません");
            return;
        }

        kifuList.BeginHideMode();
    }

    private async Task<bool> EnsureAuthenticatedAsync()
    {
        if (nameField == null || pinField == null)
        {
            Debug.LogError("Name欄またはPIN欄が見つかりません");
            return false;
        }

        string nickname = nameField.text.Trim();
        if (BackendSession.IsAuthenticated &&
            BackendSession.Member != null &&
            string.Equals(
                BackendSession.Member.nickname,
                nickname,
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string pin = pinField.text.Trim();
        if (string.IsNullOrEmpty(nickname) || pin.Length != 4)
        {
            Debug.LogWarning("Nameと4桁のPINを入力してください");
            return false;
        }

        try
        {
            BackendLoginResponse response =
                await BackendApiClient.LoginAsync(nickname, pin);
            BackendSession.SetLogin(response);
            nameField.text = response.member.nickname;
            pinField.text = string.Empty;
            Debug.Log("本人確認が完了しました: " + response.member.nickname);
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogError("本人確認に失敗しました: " + exception.Message);
            return false;
        }
    }

    // ==================================================
    // Shared Lobbyへ接続
    // ==================================================
    private async Task ConnectToLobby()
    {
        if (networkRunnerPrefab == null)
        {
            Debug.LogError(
                "★ ObservationManager：" +
                "Network Runner Prefabがありません"
            );
            return;
        }

        lobbyRunner =
            Instantiate(networkRunnerPrefab);

        lobbyRunner.name =
            "ObservationLobbyRunner";

        lobbyRunner.AddCallbacks(this);

        StartGameResult result =
            await lobbyRunner.JoinSessionLobby(
                SessionLobby.Shared
            );

        if (result.Ok)
        {
            Debug.Log(
                "★ Observation：" +
                "Shared Lobbyへ接続しました"
            );
        }
        else
        {
            Debug.LogError(
                "★ Observation：Lobby接続失敗 : " +
                result.ShutdownReason
            );
        }
    }

    // ==================================================
    // Room一覧更新
    // ==================================================
    public void OnSessionListUpdated(
        NetworkRunner runner,
        List<SessionInfo> sessionList)
    {
        Debug.Log(
            "★ Observation：受信Room総数 : " +
            sessionList.Count
        );

        if (content == null)
        {
            Debug.LogError(
                "★ ObservationManager：" +
                "Contentがありません"
            );
            return;
        }

        if (observeButtonPrefab == null)
        {
            Debug.LogError(
                "★ ObservationManager：" +
                "Observe Button Prefabがありません"
            );
            return;
        }

        // 古い一覧を削除
        activeObservationRooms.Clear();
        foreach (SessionInfo session in sessionList)
        {
            if (TryGetObservationMatchId(session, out string backendMatchId))
            {
                activeObservationRooms[session.Name] = backendMatchId;
            }
        }

        // Lobby更新が一時的に0件になっても、観戦Roomの表示をすぐには消さない。
        if (activeObservationRooms.Count == 0)
        {
            ScheduleEmptyListClear();
            Debug.Log("★ Observation：対戦中Roomは一時的に0件です。既存表示を15秒保持します");
            return;
        }

        CancelEmptyListClear();

        foreach (Transform child in content)
        {
            Destroy(child.gameObject);
        }

        selectedButton = null;
        selectedRoomName = "";
        selectedBackendMatchId = "";

        List<SessionInfo> newestSessions =
            new List<SessionInfo>(sessionList);

        newestSessions.Sort(
            (left, right) =>
            {
                int timeComparison =
                    GetRoomCreationTime(right).CompareTo(
                        GetRoomCreationTime(left));

                return timeComparison != 0
                    ? timeComparison
                    : string.CompareOrdinal(
                        right.Name,
                        left.Name);
            }
        );

        int activeRoomCount = 0;

        foreach (SessionInfo session in newestSessions)
        {
            if (!activeObservationRooms.TryGetValue(
                    session.Name,
                    out string backendMatchId))
            {
                continue;
            }

            string player2Name = "Player2";
            string player1Name = "Player1";
            string gameLevel = GetDisplayedGameLevel(session);

            SessionProperty player2Property;
            SessionProperty player1Property;

            // 先に待機したPlayer2の名前
            if (session.Properties.TryGetValue(
                    "pn",
                    out player2Property))
            {
                player2Name =
                    (string)player2Property;
            }

            // 後から参加したPlayer1の名前
            if (session.Properties.TryGetValue(
                    "p1",
                    out player1Property))
            {
                player1Name =
                    (string)player1Property;
            }

            CreateObserveButton(
                session.Name,
                backendMatchId,
                player1Name,
                player2Name,
                gameLevel
            );

            activeRoomCount++;
            if (activeRoomCount >= MaxObserveRoomCount)
            {
                break;
            }
        }

        Debug.Log(
            "★ Observation：対戦中Room一覧更新 : " +
            activeRoomCount +
            "件"
        );
    }

    // ==================================================
    // Observe一覧の行を作成
    // ==================================================
    private bool TryGetObservationMatchId(
        SessionInfo session,
        out string backendMatchId)
    {
        backendMatchId = "";

        if (!session.IsOpen ||
            session.PlayerCount < 2 ||
            session.PlayerCount >= 5 ||
            !session.Properties.ContainsKey("pn"))
        {
            return false;
        }

        if (!session.Properties.TryGetValue(
                "ms",
                out SessionProperty matchStartedProperty) ||
            (int)matchStartedProperty != 1)
        {
            return false;
        }

        if (!session.Properties.TryGetValue(
                "mi",
                out SessionProperty matchIdProperty))
        {
            return false;
        }

        backendMatchId = (string)matchIdProperty;
        return !string.IsNullOrWhiteSpace(backendMatchId);
    }

    private int GetRoomCreationTime(SessionInfo session)
    {
        SessionProperty creationTimeProperty;

        if (session.Properties.TryGetValue(
                "ct",
                out creationTimeProperty))
        {
            return (int)creationTimeProperty;
        }

        return 0;
    }

    private static string GetDisplayedGameLevel(SessionInfo session)
    {
        // 対局画面は実際の制限時間（tm）を表示するため、
        // Observationも同じ値から対戦レベルを決定する。
        if (session.Properties.TryGetValue(
                "tm",
                out SessionProperty turnTimeProperty))
        {
            switch ((int)turnTimeProperty)
            {
                case 30:
                    return "BLZ";

                case 60:
                    return "STD";

                case 180:
                    return "TAC";

                case 360000:
                    return "ANL";
            }
        }

        // 古いRoomなどtmがない場合は、従来のlvを使用する。
        if (session.Properties.TryGetValue(
                "lv",
                out SessionProperty levelProperty))
        {
            string gameLevel = (string)levelProperty;
            if (!string.IsNullOrWhiteSpace(gameLevel))
            {
                return gameLevel.Trim().ToUpperInvariant();
            }
        }

        return "STD";
    }

    private void ScheduleEmptyListClear()
    {
        if (pendingEmptyListClear == null)
        {
            pendingEmptyListClear = StartCoroutine(ClearEmptyListAfterGrace());
        }
    }

    private void CancelEmptyListClear()
    {
        if (pendingEmptyListClear == null)
        {
            return;
        }

        StopCoroutine(pendingEmptyListClear);
        pendingEmptyListClear = null;
    }

    private IEnumerator ClearEmptyListAfterGrace()
    {
        yield return new WaitForSecondsRealtime(EmptyListGraceSeconds);
        pendingEmptyListClear = null;

        foreach (Transform child in content)
        {
            Destroy(child.gameObject);
        }

        selectedButton = null;
        selectedRoomName = "";
        selectedBackendMatchId = "";
        activeObservationRooms.Clear();
        Debug.Log("★ Observation：対戦中Roomが15秒間見つからなかったため一覧を消去しました");
    }

    private void CreateObserveButton(
        string roomName,
        string backendMatchId,
        string player1Name,
        string player2Name,
        string gameLevel)
    {
        GameObject newButton =
            Instantiate(
                observeButtonPrefab,
                content
            );

        newButton.name =
            "ObserveButton_" + roomName;

        LayoutElement layoutElement =
            newButton.GetComponent<LayoutElement>();

        if (layoutElement != null)
        {
            layoutElement.preferredWidth = 760f;
            layoutElement.preferredHeight = 150f;
        }

        TextMeshProUGUI text =
            newButton.GetComponentInChildren<
                TextMeshProUGUI
            >();

        if (text != null)
        {
            // 表示形式
            //
            // Room 1234
            // STD / Taro － Jiro
            //
            // Player2が先に待機した側
            // Player1が後から参加した側
            text.text =
                "Room " + roomName + "\n" +
                gameLevel + " / " +
                player2Name + " - " +
                player1Name;
        }
        else
        {
            Debug.LogError(
                "★ Observe Button内に" +
                "Text (TMP)がありません"
            );
        }

        Button button =
            newButton.GetComponent<Button>();

        if (button == null)
        {
            Debug.LogError(
                "★ Observe ButtonにButtonがありません"
            );
            return;
        }

        button.onClick.RemoveAllListeners();

        button.onClick.AddListener(
            () => SelectObserveRoom(
                newButton,
                roomName,
                backendMatchId
            )
        );
    }

    // ==================================================
    // 観戦Room選択
    // ==================================================
    private void SelectObserveRoom(
        GameObject buttonObject,
        string roomName,
        string backendMatchId)
    {
        if (!activeObservationRooms.TryGetValue(
                roomName,
                out string currentMatchId) ||
            !string.Equals(
                currentMatchId,
                backendMatchId,
                StringComparison.Ordinal))
        {
            Debug.LogWarning(
                "★ 選択した対戦は終了または更新されています。" +
                "一覧から選び直してください"
            );
            return;
        }

        // 前に選択した行を白へ戻す
        if (selectedButton != null)
        {
            Image previousImage =
                selectedButton.GetComponent<Image>();

            if (previousImage != null)
            {
                previousImage.color =
                    Color.white;
            }
        }

        selectedButton = buttonObject;
        selectedRoomName = roomName;
        selectedBackendMatchId = backendMatchId;

        // 選択した行を黄色にする
        Image selectedImage =
            selectedButton.GetComponent<Image>();

        if (selectedImage != null)
        {
            selectedImage.color =
                new Color(
                    1f,
                    0.85f,
                    0.35f,
                    1f
                );
        }

        Debug.Log(
            "★ 観戦Roomを選択 : Room " +
            selectedRoomName +
            " / Match " +
            selectedBackendMatchId
        );

        // Kifu Recordと同様に、一覧の行を選択した時点でMainSceneへ移動する。
        EntryObservation();
    }

    // ==================================================
    // Entry：選択したRoomの観戦を開始
    // ==================================================
    public async void EntryObservation()
    {
        Debug.Log("★ Observation：Entryボタンが押されました");

        if (isChangingScene)
        {
            return;
        }

        if (string.IsNullOrEmpty(
                selectedRoomName) ||
            string.IsNullOrEmpty(
                selectedBackendMatchId))
        {
            Debug.LogWarning(
                "★ 観戦するRoomを選択してください"
            );
            return;
        }

        if (SessionManager.Instance == null)
        {
            Debug.LogError(
                "★ SessionManager.Instanceがありません"
            );
            return;
        }

        isChangingScene = true;

        if (!activeObservationRooms.TryGetValue(
                selectedRoomName,
                out string currentMatchId) ||
            !string.Equals(
                currentMatchId,
                selectedBackendMatchId,
                StringComparison.Ordinal))
        {
            isChangingScene = false;
            Debug.LogWarning(
                "★ 選択した対戦は終了または更新されています。" +
                "一覧から選び直してください"
            );
            return;
        }

        SessionManager.Instance.SetSessionIdentity(
            selectedRoomName,
            selectedBackendMatchId
        );

        SessionManager.Instance.SetMatchRole(
            MatchRole.Spectator
        );

        // 観戦では棋譜再現モードにしない
        GameRecord.ChangeModeTo(
            RecordMode.Normal
        );

        Debug.Log(
            "★ 観戦開始 : Room " +
            selectedRoomName +
            " / Match " +
            selectedBackendMatchId
        );

        await ShutdownLobbyRunner();

        SceneManager.LoadScene("MainScene");
    }

    // 既存のEntryボタンがこの名前を使用している場合にも対応
    public void GoObserve()
    {
        EntryObservation();
    }

    // ==================================================
    // Home画面へ移動
    // ==================================================
    public async void GoToHome()
    {
        if (isChangingScene)
        {
            return;
        }

        isChangingScene = true;

        await ShutdownLobbyRunner();

        SceneManager.LoadScene("HomeScene");
    }

    public async void GoToRegistration()
    {
        if (isChangingScene)
        {
            return;
        }

        isChangingScene = true;

        await ShutdownLobbyRunner();

        SceneManager.LoadScene("Registration");
    }

    // ==================================================
    // Runner終了
    // ==================================================
    private async Task ShutdownLobbyRunner()
    {
        if (isShuttingDown ||
            lobbyRunner == null)
        {
            return;
        }

        isShuttingDown = true;

        NetworkRunner runnerToShutdown =
            lobbyRunner;

        lobbyRunner = null;

        runnerToShutdown.RemoveCallbacks(this);

        await runnerToShutdown.Shutdown();

        if (runnerToShutdown != null)
        {
            Destroy(
                runnerToShutdown.gameObject
            );
        }

        isShuttingDown = false;
    }

    private async void OnDestroy()
    {
        await ShutdownLobbyRunner();
    }

    // ==================================================
    // Fusion Callbacks
    // ==================================================
    public void OnPlayerJoined(
        NetworkRunner runner,
        PlayerRef player)
    {
    }

    public void OnPlayerLeft(
        NetworkRunner runner,
        PlayerRef player)
    {
    }

    public void OnInput(
        NetworkRunner runner,
        NetworkInput input)
    {
    }

    public void OnInputMissing(
        NetworkRunner runner,
        PlayerRef player,
        NetworkInput input)
    {
    }

    public void OnShutdown(
        NetworkRunner runner,
        ShutdownReason shutdownReason)
    {
    }

    public void OnConnectedToServer(
        NetworkRunner runner)
    {
    }

    public void OnDisconnectedFromServer(
        NetworkRunner runner,
        NetDisconnectReason reason)
    {
    }

    public void OnConnectRequest(
        NetworkRunner runner,
        NetworkRunnerCallbackArgs.ConnectRequest request,
        byte[] token)
    {
    }

    public void OnConnectFailed(
        NetworkRunner runner,
        NetAddress remoteAddress,
        NetConnectFailedReason reason)
    {
    }

    public void OnUserSimulationMessage(
        NetworkRunner runner,
        SimulationMessagePtr message)
    {
    }

    public void OnCustomAuthenticationResponse(
        NetworkRunner runner,
        Dictionary<string, object> data)
    {
    }

    public void OnHostMigration(
        NetworkRunner runner,
        HostMigrationToken hostMigrationToken)
    {
    }

    public void OnReliableDataReceived(
        NetworkRunner runner,
        PlayerRef player,
        ReliableKey key,
        ArraySegment<byte> data)
    {
    }

    public void OnReliableDataProgress(
        NetworkRunner runner,
        PlayerRef player,
        ReliableKey key,
        float progress)
    {
    }

    public void OnSceneLoadDone(
        NetworkRunner runner)
    {
    }

    public void OnSceneLoadStart(
        NetworkRunner runner)
    {
    }

    public void OnObjectExitAOI(
        NetworkRunner runner,
        NetworkObject obj,
        PlayerRef player)
    {
    }

    public void OnObjectEnterAOI(
        NetworkRunner runner,
        NetworkObject obj,
        PlayerRef player)
    {
    }
}
