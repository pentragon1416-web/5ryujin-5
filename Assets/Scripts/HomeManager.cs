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

public class HomeManager :
    MonoBehaviour,
    INetworkRunnerCallbacks
{
    [Header("一覧表示")]
    [SerializeField] private Transform content;
    [SerializeField] private GameObject playerButtonPrefab;
    [SerializeField] private TMP_InputField nameField;
    [SerializeField] private TMP_InputField loginNameField;
    [SerializeField] private TMP_InputField pinField;
    [SerializeField] private RectTransform scrollView;

    [Header("Photon Fusion")]
    [SerializeField] private NetworkRunner networkRunnerPrefab;

    private NetworkRunner lobbyRunner;
    private Button player2EntryButton;

    private string selectedLevel = "STD";
    private int selectedTurnTime = 60;

    // Player1が選択した待機Room
    private GameObject selectedPlayerButton;
    private string selectedRoomName = "";
    private string selectedOpponentName = "";
    private string selectedOpponentLevel = "";
    private int selectedOpponentTurnTime = 60;
    private string selectedBackendMatchId = "";

    private bool isChangingScene;
    private Coroutine pendingEmptyListClear;
    private int currentWaitingPlayer2Count;
    private readonly HashSet<string> knownRoomNames =
        new HashSet<string>(StringComparer.Ordinal);

    private const float EmptyListGraceSeconds = 15f;
    private const int MaxWaitingPlayer2Count = 4;
    private const string RequestedScreenParameter = "screen";
    private const string RegistrationScreenValue = "registration";
    private const string RegistrationSceneName = "Registration";
    private const string MemberScreenValue = "member";
    private const string MemberSceneName = "MemberList";
    private static bool hasHandledInitialScreenRequest;

    // ==================================================
    // Start
    // ==================================================
    private async void Start()
    {
        if (TryLoadRequestedScreen())
        {
            return;
        }

        GameObject player2EntryObject =
            GameObject.Find("Entry2");

        bool hasDedicatedCpuMenu =
            GameObject.Find("EASY") != null;

        if (player2EntryObject != null && !hasDedicatedCpuMenu)
        {
            player2EntryButton =
                player2EntryObject.GetComponent<Button>();

            CreateCpuMatchButtons(player2EntryObject);
        }

        BindExistingCpuMatchButtons();

        // オンライン対戦用UIを削除したCPU専用のHomeSceneでは、
        // 入力欄の初期化やPhoton Lobby接続は不要。
        if (hasDedicatedCpuMenu || player2EntryObject == null)
        {
            UpdateLevelButtonHighlight();
            return;
        }

        if (pinField == null)
        {
            GameObject pinObject = GameObject.Find("PinField");
            if (pinObject != null)
            {
                pinField = pinObject.GetComponent<TMP_InputField>();
            }
        }

        if (loginNameField == null)
        {
            // 未ログイン時はName欄へニックネームを入力する。
            loginNameField = nameField;
        }

        if (pinField != null)
        {
            pinField.contentType = TMP_InputField.ContentType.Password;
            pinField.characterLimit = 4;
            pinField.ForceLabelUpdate();
        }

        if (BackendSession.IsAuthenticated && nameField != null)
        {
            nameField.text = BackendSession.Member.nickname;
        }
        if (nameField != null)
        {
            nameField.characterLimit = 8;
            nameField.Select();
            nameField.ActivateInputField();
        }
        else
        {
            Debug.LogWarning(
                "★ NameField が設定されていません"
            );
        }

        if (scrollView != null)
        {
            scrollView.SetSizeWithCurrentAnchors(
                RectTransform.Axis.Vertical,
                620f
            );
        }
        else
        {
            Debug.LogWarning(
                "★ Scroll View が設定されていません"
            );
        }

        UpdateLevelButtonHighlight();
        await ConnectToLobby();
    }

    // ==================================================
    // URLから初期表示画面を切り替える
    // 例: index.html?screen=registration
    //     index.html?screen=member
    // ==================================================
    private bool TryLoadRequestedScreen()
    {
        // URLによる画面指定は、Webページを開いた直後の1回だけ処理する。
        // 遷移先からHOMEへ戻った際に、同じ画面へ再転送されるのを防ぐ。
        if (hasHandledInitialScreenRequest)
        {
            return false;
        }

        hasHandledInitialScreenRequest = true;

        string absoluteUrl = Application.absoluteURL;

        if (string.IsNullOrWhiteSpace(absoluteUrl) ||
            !Uri.TryCreate(absoluteUrl, UriKind.Absolute, out Uri uri) ||
            string.IsNullOrEmpty(uri.Query))
        {
            return false;
        }

        string[] parameters = uri.Query.TrimStart('?').Split('&');

        foreach (string parameter in parameters)
        {
            string[] parts = parameter.Split(new[] { '=' }, 2);
            string key = Uri.UnescapeDataString(parts[0]);
            string value = parts.Length > 1
                ? Uri.UnescapeDataString(parts[1])
                : string.Empty;

            if (!string.Equals(
                    key,
                    RequestedScreenParameter,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string requestedSceneName = null;

            if (string.Equals(
                    value,
                    RegistrationScreenValue,
                    StringComparison.OrdinalIgnoreCase))
            {
                requestedSceneName = RegistrationSceneName;
            }
            else if (string.Equals(
                         value,
                         MemberScreenValue,
                         StringComparison.OrdinalIgnoreCase))
            {
                requestedSceneName = MemberSceneName;
            }

            if (string.IsNullOrEmpty(requestedSceneName))
            {
                continue;
            }

            if (!Application.CanStreamedLevelBeLoaded(requestedSceneName))
            {
                return false;
            }

            isChangingScene = true;
            SceneManager.LoadScene(requestedSceneName);
            return true;
        }

        return false;
    }

    // ==================================================
    // Photon Shared Lobbyへ接続
    // ==================================================
    private async Task ConnectToLobby()
    {
        if (networkRunnerPrefab == null)
        {
            Debug.LogError(
                "★ Network Runner Prefab が設定されていません"
            );
            return;
        }

        lobbyRunner =
            Instantiate(networkRunnerPrefab);

        lobbyRunner.name =
            "HomeLobbyRunner";

        lobbyRunner.AddCallbacks(this);

        StartGameResult result =
            await lobbyRunner.JoinSessionLobby(
                SessionLobby.Shared
            );

        if (result.Ok)
        {
            Debug.Log(
                "★ Shared Lobbyへ接続しました"
            );
        }
        else
        {
            Debug.LogError(
                "★ Shared Lobby接続失敗 : " +
                result.ShutdownReason
            );
        }
    }

    // ==================================================
    // 対戦レベル設定
    // ==================================================
    public void SetSTD()
    {
        selectedLevel = "STD";
        selectedTurnTime = 60;
        UpdateLevelButtonHighlight();

        if (SessionManager.Instance != null)
        {
            SessionManager.Instance.SetTurnTime(60);
        }

        Debug.Log(
            "★ STDを選択しました / 60秒"
        );
    }

    public void SetTAC()
    {
        selectedLevel = "TAC";
        selectedTurnTime = 180;
        UpdateLevelButtonHighlight();

        if (SessionManager.Instance != null)
        {
            SessionManager.Instance.SetTurnTime(180);
        }

        Debug.Log(
            "★ TACを選択しました / 180秒"
        );
    }

    public void SetBLZ()
    {
        selectedLevel = "BLZ";
        selectedTurnTime = 30;
        UpdateLevelButtonHighlight();

        if (SessionManager.Instance != null)
        {
            SessionManager.Instance.SetTurnTime(30);
        }

        Debug.Log(
            "★ BLZを選択しました / 30秒"
        );
    }

    public void SetANL()
    {
        selectedLevel = "ANL";
        selectedTurnTime = 360000;
        UpdateLevelButtonHighlight();

        if (SessionManager.Instance != null)
        {
            SessionManager.Instance.SetTurnTime(
                360000
            );
        }

        Debug.Log(
            "★ ANLを選択しました / No Limit"
        );
    }

    // ==================================================
    // Player2：待機Room作成
    // ==================================================
    private void UpdateLevelButtonHighlight()
    {
        string[] levelNames = { "STD", "TAC", "BLZ", "ANL" };
        Color selectedColor = new Color32(255, 215, 64, 255);

        foreach (string levelName in levelNames)
        {
            GameObject levelObject = GameObject.Find(levelName);
            Button levelButton = levelObject != null
                ? levelObject.GetComponent<Button>()
                : null;

            if (levelButton != null && levelButton.targetGraphic != null)
            {
                levelButton.targetGraphic.color =
                    levelName == selectedLevel
                        ? selectedColor
                        : Color.white;
            }
        }
    }

    public async void EntryPlayer2()
    {
        if (isChangingScene)
        {
            return;
        }

        if (!await EnsureAuthenticatedAsync())
        {
            return;
        }

        if (currentWaitingPlayer2Count >=
            MaxWaitingPlayer2Count)
        {
            Debug.LogWarning(
                "★ Player2の待機数が上限の" +
                MaxWaitingPlayer2Count +
                "人に達しています"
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

        if (nameField == null)
        {
            Debug.LogError(
                "★ NameFieldが設定されていません"
            );
            return;
        }

        string playerName = BackendSession.Member.nickname;

        if (string.IsNullOrWhiteSpace(playerName))
        {
            playerName = "NoName";
        }

        int roomNumber = GenerateUnusedRoomNumber();
        knownRoomNames.Add(roomNumber.ToString());

        SessionManager.Instance.SetRoomNumber(
            roomNumber.ToString()
        );

        SessionManager.Instance.SetTurnTime(
            selectedTurnTime
        );

        SessionManager.Instance.SetPlayerName(
            playerName
        );

        SessionManager.Instance.SetGameLevel(
            selectedLevel
        );

        SessionManager.Instance.SetOnlineMatch();
        GameRecord.SetLocalRecord(false);

        // 先にRoomを作成して待つ側
        SessionManager.Instance.SetPlayerRole(
            true
        );

        try
        {
            BackendMatch match = await BackendApiClient.CreateMatchAsync(
                roomNumber.ToString(), selectedLevel, selectedTurnTime);
            SessionManager.Instance.SetBackendMatch(match.matchId);
            SessionManager.Instance.SetPlayerRating(BackendSession.Member.rating);
        }
        catch (Exception exception)
        {
            Debug.LogError("公式対局を作成できませんでした: " + exception.Message);
            return;
        }

        GameRecord.ChangeModeTo(
            RecordMode.Normal
        );

        Debug.Log(
            "★ Player2待機開始 : " +
            playerName +
            " / " +
            selectedLevel +
            " / Room " +
            roomNumber
        );

        isChangingScene = true;

        await ShutdownLobbyRunner();

        SceneManager.LoadScene("MainScene");
    }

    // ==================================================
    // Player1：選択したRoomへ参加
    // ==================================================
    public async void EntryPlayer1()
    {
        if (isChangingScene)
        {
            return;
        }

        if (!await EnsureAuthenticatedAsync())
        {
            return;
        }

        if (string.IsNullOrEmpty(
                selectedRoomName))
        {
            Debug.LogWarning(
                "★ 対戦相手を選択してください"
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

        if (string.IsNullOrEmpty(selectedBackendMatchId))
        {
            Debug.LogWarning("公式対局IDがない待機ルームには参加できません。");
            return;
        }

        string playerName = BackendSession.Member.nickname;

        if (string.IsNullOrWhiteSpace(playerName))
        {
            playerName = "NoName";
        }

        SessionManager.Instance.SetRoomNumber(
            selectedRoomName
        );

        SessionManager.Instance.SetTurnTime(
            selectedOpponentTurnTime
        );

        SessionManager.Instance.SetPlayerName(
            playerName
        );

        SessionManager.Instance.SetGameLevel(
            selectedOpponentLevel
        );

        SessionManager.Instance.SetOnlineMatch();
        GameRecord.SetLocalRecord(false);

        // 後からRoomへ参加する側
        SessionManager.Instance.SetPlayerRole(
            false
        );

        try
        {
            await BackendApiClient.JoinMatchAsync(selectedBackendMatchId);
            SessionManager.Instance.SetBackendMatch(selectedBackendMatchId);
            SessionManager.Instance.SetPlayerRating(BackendSession.Member.rating);
        }
        catch (Exception exception)
        {
            Debug.LogError("公式対局へ参加できませんでした: " + exception.Message);
            return;
        }

        GameRecord.ChangeModeTo(
            RecordMode.Normal
        );

        Debug.Log(
            "★ Player1参加開始 : " +
            playerName +
            " → " +
            selectedOpponentName +
            " / " +
            selectedOpponentLevel +
            " / Room " +
            selectedRoomName
        );

        isChangingScene = true;

        await ShutdownLobbyRunner();

        SceneManager.LoadScene("MainScene");
    }

    // ==================================================
    // プレイヤー対CPU
    // ==================================================
    private void BindExistingCpuMatchButtons()
    {
        BindCpuMatchButton("EASY", CpuDifficulty.Easy);
        BindCpuMatchButton("NORMAL", CpuDifficulty.Normal);
        BindCpuMatchButton("HARD", CpuDifficulty.Hard);

        GameObject replayObject = GameObject.Find("REPLAY");
        if (replayObject == null)
        {
            return;
        }

        Button replayButton = replayObject.GetComponent<Button>();
        if (replayButton == null)
        {
            return;
        }

        replayButton.onClick = new Button.ButtonClickedEvent();
        replayButton.onClick.AddListener(ReplayLastCpuMatch);
    }

    private void BindCpuMatchButton(
        string objectName,
        CpuDifficulty difficulty)
    {
        GameObject buttonObject = GameObject.Find(objectName);
        if (buttonObject == null)
        {
            return;
        }

        Button button = buttonObject.GetComponent<Button>();
        if (button == null)
        {
            return;
        }

        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(() => EntryCpu(difficulty));
    }

    private void CreateCpuMatchButtons(GameObject sourceButton)
    {
        if (sourceButton == null || GameObject.Find("CpuEasyButton") != null)
        {
            return;
        }

        CreateCpuMatchButton(
            sourceButton,
            "CpuEasyButton",
            "CPU EASY",
            new Vector2(-550f, 175f),
            CpuDifficulty.Easy);
        CreateCpuMatchButton(
            sourceButton,
            "CpuNormalButton",
            "CPU NORMAL",
            new Vector2(0f, 175f),
            CpuDifficulty.Normal);
        CreateCpuMatchButton(
            sourceButton,
            "CpuHardButton",
            "CPU HARD",
            new Vector2(550f, 175f),
            CpuDifficulty.Hard);

        if (LocalCpuGameRecordStore.HasRecord())
        {
            GameObject replay = Instantiate(
                sourceButton,
                sourceButton.transform.parent);
            replay.name = "CpuReplayButton";
            ConfigureCpuButtonRect(replay, new Vector2(0f, 55f));

            TextMeshProUGUI label =
                replay.GetComponentInChildren<TextMeshProUGUI>(true);
            if (label != null)
            {
                label.text = "REPLAY LAST CPU MATCH";
                label.fontSize = 34f;
            }

            Button button = replay.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(ReplayLastCpuMatch);
        }
    }

    private void CreateCpuMatchButton(
        GameObject sourceButton,
        string objectName,
        string labelText,
        Vector2 position,
        CpuDifficulty difficulty)
    {
        GameObject clone = Instantiate(
            sourceButton,
            sourceButton.transform.parent);
        clone.name = objectName;
        ConfigureCpuButtonRect(clone, position);

        TextMeshProUGUI label =
            clone.GetComponentInChildren<TextMeshProUGUI>(true);
        if (label != null)
        {
            label.text = labelText;
            label.fontSize = 38f;
        }

        Button button = clone.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(() => EntryCpu(difficulty));
    }

    private static void ConfigureCpuButtonRect(
        GameObject buttonObject,
        Vector2 position)
    {
        RectTransform rect = buttonObject.GetComponent<RectTransform>();
        if (rect == null)
        {
            return;
        }

        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(500f, 90f);
    }

    public async void EntryCpu(CpuDifficulty difficulty)
    {
        if (isChangingScene || SessionManager.Instance == null)
        {
            return;
        }

        SessionManager.Instance.SetCpuMatch(difficulty);
        SessionManager.Instance.SetTurnTime(selectedTurnTime);
        SessionManager.Instance.SetGameLevel("CPU-" + difficulty.ToString().ToUpperInvariant());
        GameRecord.ChangeModeTo(RecordMode.Normal);

        isChangingScene = true;
        await ShutdownLobbyRunner();
        SceneManager.LoadScene("MainScene");
    }

    public async void ReplayLastCpuMatch()
    {
        if (isChangingScene)
        {
            return;
        }

        List<MoveData> moves;
        if (!LocalCpuGameRecordStore.TryLoad(out moves) || moves.Count == 0)
        {
            List<MoveData> currentMoves = GameRecord.GetMoveDataList();
            moves = GameRecord.IsLocalRecord() && currentMoves != null
                ? new List<MoveData>(currentMoves)
                : new List<MoveData>();
        }

        if (moves.Count == 0)
        {
            Debug.Log("再生できるCPU棋譜がないため、空のREPLAY画面を開きます。");
        }

        isChangingScene = true;
        GameRecord.SetMoveDataList(moves);
        GameRecord.SetMatchId(string.Empty);
        GameRecord.SetLocalRecord(true);
        GameRecord.ChangeModeTo(RecordMode.Replay);
        await ShutdownLobbyRunner();
        SceneManager.LoadScene("MainScene");
    }

    // ==================================================
    // HOME画面へ移動
    // ==================================================
    public async void GoHome()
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

    // Loginボタンから呼び出す。
    public async void LoginMember()
    {
        await EnsureAuthenticatedAsync();
    }

    private async Task<bool> EnsureAuthenticatedAsync()
    {
        if (loginNameField == null || pinField == null)
        {
            Debug.LogError("Name欄またはPIN欄が設定されていません。");
            return false;
        }

        string nickname = loginNameField.text.Trim();

        // 入力中の会員と現在の会員が同じ場合だけ、ログインを再利用します。
        // 名前が変わった場合は、入力されたPINで会員を切り替えます。
        if (BackendSession.IsAuthenticated &&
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
            Debug.LogWarning(
                "Nameにニックネーム、PINに4桁の番号を入力してください。");
            return false;
        }

        try
        {
            BackendLoginResponse response = await BackendApiClient.LoginAsync(
                nickname,
                pin);
            BackendSession.SetLogin(response);
            if (nameField != null)
            {
                nameField.text = response.member.nickname;
            }
            pinField.text = string.Empty;
            Debug.Log("ログインしました: " + response.member.nickname);
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogError("ログインできませんでした: " + exception.Message);
            return false;
        }
    }

    // ==================================================
    // Lobbyから受け取った待機Room一覧
    // ==================================================
    public void OnSessionListUpdated(
        NetworkRunner runner,
        List<SessionInfo> sessionList)
    {
        foreach (SessionInfo session in sessionList)
        {
            knownRoomNames.Add(session.Name);
        }

        Debug.Log(
            "★ Lobbyから受信したRoom総数 : " +
            sessionList.Count
        );

        if (content == null)
        {
            Debug.LogError(
                "★ Content が設定されていません"
            );
            return;
        }

        if (playerButtonPrefab == null)
        {
            Debug.LogError(
                "★ PlayerButton Prefab が設定されていません"
            );
            return;
        }

        // 古い一覧を削除
        bool hasWaitingRoom = false;
        int receivedWaitingRoomCount = 0;
        foreach (SessionInfo session in sessionList)
        {
            SessionProperty diagnosticMatchId;
            bool hasMatchId = session.Properties.TryGetValue("mi", out diagnosticMatchId) &&
                              !string.IsNullOrEmpty((string)diagnosticMatchId);
            Debug.Log(
                "★ 待機Room判定 : Room " + session.Name +
                " / IsOpen=" + session.IsOpen +
                " / PlayerCount=" + session.PlayerCount +
                " / pn=" + session.Properties.ContainsKey("pn") +
                " / mi=" + hasMatchId
            );

            if (IsDisplayableWaitingRoom(session))
            {
                receivedWaitingRoomCount++;
                hasWaitingRoom = true;
            }
        }

        // PhotonのLobby更新では、存在するRoomが一時的に0件として届くことがある。
        // その瞬間に表示を消すとPlayer1がRoomを選べないため、少しだけ既存表示を保持する。
        if (!hasWaitingRoom)
        {
            ScheduleEmptyListClear();
            Debug.Log("★ 待機Room一覧は一時的に0件です。既存表示を15秒保持します");
            return;
        }

        CancelEmptyListClear();

        currentWaitingPlayer2Count =
            receivedWaitingRoomCount;

        UpdatePlayer2EntryButtonState();

        foreach (Transform child in content)
        {
            Destroy(child.gameObject);
        }

        ClearSelectedOpponentData();

        int waitingRoomCount = 0;

        foreach (SessionInfo session
                 in sessionList)
        {
            // 入室できないRoomは表示しない
            if (!session.IsOpen)
            {
                continue;
            }

            // すでに2人いるRoomは表示しない
            if (session.PlayerCount >= 2)
            {
                continue;
            }

            // Player2待機Roomだけを表示
            if (!session.Properties.ContainsKey("pn"))
            {
                continue;
            }

            string opponentName = "NoName";
            string opponentLevel = "STD";
            int opponentTurnTime = 60;
            int opponentRating = 1500;

            SessionProperty nameProperty;
            SessionProperty levelProperty;
            SessionProperty timeProperty;
            SessionProperty ratingProperty;
            SessionProperty matchIdProperty;
            string backendMatchId = "";

            if (session.Properties.TryGetValue(
                    "pn",
                    out nameProperty))
            {
                opponentName =
                    (string)nameProperty;
            }

            if (session.Properties.TryGetValue(
                    "lv",
                    out levelProperty))
            {
                opponentLevel =
                    (string)levelProperty;
            }

            if (session.Properties.TryGetValue(
                    "tm",
                    out timeProperty))
            {
                opponentTurnTime =
                    (int)timeProperty;
            }

            if (session.Properties.TryGetValue(
                    "rt",
                    out ratingProperty))
            {
                opponentRating =
                    (int)ratingProperty;
            }

            if (session.Properties.TryGetValue("mi", out matchIdProperty))
            {
                backendMatchId = (string)matchIdProperty;
            }

            if (string.IsNullOrEmpty(backendMatchId))
            {
                continue;
            }

            string roomName =
                session.Name;

            CreatePlayerButton(
                roomName,
                opponentName,
                opponentLevel,
                opponentTurnTime,
                opponentRating,
                backendMatchId
            );

            waitingRoomCount++;

            if (waitingRoomCount >=
                MaxWaitingPlayer2Count)
            {
                break;
            }
        }

        Debug.Log(
            "★ 待機Room一覧更新 : " +
            waitingRoomCount +
            "件"
        );
    }

    private int GenerateUnusedRoomNumber()
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            int roomNumber = UnityEngine.Random.Range(1000, 10000);
            if (!knownRoomNames.Contains(roomNumber.ToString()))
            {
                return roomNumber;
            }
        }

        throw new InvalidOperationException(
            "使用されていないRoom番号を作成できませんでした。"
        );
    }

    // ==================================================
    // 待機Player2の行を作成
    // ==================================================
    private bool IsDisplayableWaitingRoom(SessionInfo session)
    {
        if (!session.IsOpen || session.PlayerCount >= 2 ||
            !session.Properties.ContainsKey("pn"))
        {
            return false;
        }

        SessionProperty matchIdProperty;
        return session.Properties.TryGetValue("mi", out matchIdProperty) &&
               !string.IsNullOrEmpty((string)matchIdProperty);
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

        currentWaitingPlayer2Count = 0;
        UpdatePlayer2EntryButtonState();

        foreach (Transform child in content)
        {
            Destroy(child.gameObject);
        }

        ClearSelectedOpponentData();
        Debug.Log("★ 待機Roomが15秒間見つからなかったため一覧を消去しました");
    }

    private void UpdatePlayer2EntryButtonState()
    {
        if (player2EntryButton != null)
        {
            player2EntryButton.interactable =
                currentWaitingPlayer2Count <
                MaxWaitingPlayer2Count;
        }
    }

    private void CreatePlayerButton(
        string roomName,
        string opponentName,
        string opponentLevel,
        int opponentTurnTime,
        int opponentRating,
        string backendMatchId)
    {
        GameObject newButton =
            Instantiate(
                playerButtonPrefab,
                content
            );

        newButton.name =
            "PlayerButton_" + opponentName;

        LayoutElement layoutElement =
            newButton.GetComponent<LayoutElement>();

        if (layoutElement != null)
        {
            layoutElement.preferredHeight =
                150f;
        }

        // PlayerButton直下の表示文字を取得する。
        Transform rowTextTransform =
            newButton.transform.Find(
                "Text (TMP)"
            );

        TextMeshProUGUI rowText = null;

        if (rowTextTransform != null)
        {
            rowText =
                rowTextTransform
                    .GetComponent<
                        TextMeshProUGUI
                    >();
        }

        if (rowText != null)
        {
            rowText.text =
                opponentName + "\n" +
                opponentLevel +
                "  Rating " +
                opponentRating;
        }
        else
        {
            Debug.LogError(
                "★ PlayerButton直下の Text (TMP) がありません"
            );
        }

        // 行本体のクリック
        Button rowButton =
            newButton.GetComponent<Button>();

        if (rowButton != null)
        {
            rowButton.onClick
                .RemoveAllListeners();

            rowButton.onClick.AddListener(
                () => SelectOpponent(
                    newButton,
                    roomName,
                    opponentName,
                    opponentLevel,
                    opponentTurnTime,
                    backendMatchId
                )
            );
        }
        else
        {
            Debug.LogError(
                "★ PlayerButtonにButtonがありません"
            );
        }
    }

    // ==================================================
    // Player1による対戦相手選択
    // ==================================================
    private void SelectOpponent(
        GameObject playerButton,
        string roomName,
        string opponentName,
        string opponentLevel,
        int opponentTurnTime,
        string backendMatchId)
    {
        // 前の選択を白へ戻す
        if (selectedPlayerButton != null)
        {
            Image previousImage =
                selectedPlayerButton
                    .GetComponent<Image>();

            if (previousImage != null)
            {
                previousImage.color =
                    Color.white;
            }
        }

        selectedPlayerButton =
            playerButton;

        selectedRoomName =
            roomName;

        selectedOpponentName =
            opponentName;

        selectedOpponentLevel =
            opponentLevel;

        selectedOpponentTurnTime =
            opponentTurnTime;

        selectedBackendMatchId = backendMatchId;

        Image selectedImage =
            selectedPlayerButton
                .GetComponent<Image>();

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
            "★ 対戦相手を選択 : " +
            selectedOpponentName +
            " / " +
            selectedOpponentLevel +
            " / Room " +
            selectedRoomName
        );
    }

    // ==================================================
    // 選択情報初期化
    // ==================================================
    private void ClearSelectedOpponentData()
    {
        selectedPlayerButton = null;
        selectedRoomName = "";
        selectedOpponentName = "";
        selectedOpponentLevel = "";
        selectedOpponentTurnTime = 60;
        selectedBackendMatchId = "";
    }

    // ==================================================
    // Lobby Runner終了
    // ==================================================
    private async Task ShutdownLobbyRunner()
    {
        if (lobbyRunner == null)
        {
            return;
        }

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
