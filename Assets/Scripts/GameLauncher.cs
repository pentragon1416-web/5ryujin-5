using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using Fusion;
using Fusion.Sockets;
using UnityEngine;
using UnityEngine.SceneManagement;

public class GameLauncher :
    MonoBehaviour,
    INetworkRunnerCallbacks
{
    [Header("Photon Fusion")]
    [SerializeField]
    private NetworkRunner networkRunnerPrefab;

    [SerializeField]
    private NetworkPrefabRef networkRecordManagerPrefab;

    [SerializeField]
    private NetworkPrefabRef networkControllerPrefab;

    [SerializeField]
    private NetworkPrefabRef networkCursorTrackerPrefab;

    [SerializeField]
    private NetworkPrefabRef networkLeaveHandlePrefab;

    [Header("ローカルセッティング用")]
    [SerializeField]
    private NetworkPieceCursor networkPieceCursor;

    [SerializeField]
    private PieceCursor localPieceCursor;

    [SerializeField]
    private GameUIForNetwork gameUIForNetwork;

    [SerializeField]
    private Timer timer;

    [SerializeField]
    private MessageController messageController;

    [SerializeField]
    private SceneLoader sceneLoader;

    [Header("下側から")]
    [SerializeField]
    private GameObject LowerTD;

    [SerializeField]
    private GameObject LowerGU;

    [SerializeField]
    private GameObject LowerPass;

    [Header("上側から")]
    [SerializeField]
    private GameObject UpperTD;

    [SerializeField]
    private GameObject UpperGU;

    [SerializeField]
    private GameObject UpperPass;

    private NetworkRunner runner;

    private NetworkRecordManager networkRecordManager;
    private NetworkController networkController;
    private NetworkMatchSession networkMatchSession;

    private NetworkCursorTracker upperNetworkCursorTracker;
    private NetworkCursorTracker lowerNetworkCursorTracker;

    private NetworkLeaveHandle networkLeaveHandle;

    private bool isInitialized;
    private bool initializationCoroutineStarted;
    private bool isLeaving;
    private bool isRecoveringWaitingRoom;

    private const int WaitingRoomReconnectAttempts = 3;
    private const float BlitzConnectionTimeoutSeconds = 30f;
    private const float StandardConnectionTimeoutSeconds = 60f;
    private const float TacticalConnectionTimeoutSeconds = 180f;
    private const float AnalysisConnectionTimeoutSeconds = 600f;

    // true：Player2・上側
    // false：Player1・下側
    private bool isUpperPlayer;

    private bool player1NamePublished;
    private bool roleRequested;

    private void ConfigureConnectionTimeout()
    {
        int turnTime = SessionManager.Instance != null
            ? SessionManager.Instance.Settings.turnTime
            : 60;

        float connectionTimeout;

        switch (turnTime)
        {
            case 30:
                connectionTimeout = BlitzConnectionTimeoutSeconds;
                break;

            case 180:
                connectionTimeout = TacticalConnectionTimeoutSeconds;
                break;

            case 360000:
                connectionTimeout = AnalysisConnectionTimeoutSeconds;
                break;

            case 60:
            default:
                connectionTimeout = StandardConnectionTimeoutSeconds;
                break;
        }

        // Prefab登録を保持するため、Runnerへ複製Configは渡さない。
        // WebGLの非表示タブが停止しても、対戦レベルに応じて切断を待つ。
        NetworkProjectConfig.Global.Network.ConnectionTimeout =
            connectionTimeout;

        Debug.Log(
            "★ Fusion切断猶予 : " +
            SessionManager.Instance.Settings.gameLevel +
            " / " +
            NetworkProjectConfig.Global.Network.ConnectionTimeout +
            "秒"
        );
    }

    private void InitializeCpuMatch()
    {
        if (localPieceCursor == null ||
            localPieceCursor.moveDataLoader == null)
        {
            Debug.LogError("CPU対戦に必要なPieceCursorまたはMoveDataLoaderがありません。");
            return;
        }

        if (networkPieceCursor != null)
        {
            networkPieceCursor.SetCanOperate(false);
            networkPieceCursor.enabled = false;
        }

        CpuDifficulty difficulty =
            SessionManager.Instance.Settings.cpuDifficulty;
        bool humanIsUpper = difficulty == CpuDifficulty.Hard;

        localPieceCursor.enabled = true;
        localPieceCursor.SetCanOperate(false);

        if (humanIsUpper)
        {
            InitializeAsUpper();
        }
        else
        {
            InitializeAsLower();
        }

        if (Board.instance != null)
        {
            Board.instance.SetPieceCursor(localPieceCursor.gameObject);
            Board.instance.SetHomeButtonLabel("HOME");
        }

        int turnTime = SessionManager.Instance.Settings.turnTime;
        Timer.limit = turnTime > 0 ? turnTime : 60;

        CpuMatchController controller =
            GetComponent<CpuMatchController>() ??
            gameObject.AddComponent<CpuMatchController>();
        controller.Initialize(
            difficulty,
            localPieceCursor.moveDataLoader,
            localPieceCursor,
            messageController);
    }

    // ==================================================
    // Start
    // ==================================================
    private async void Start()
    {
        Debug.Log(
            "GameLauncher Start Mode = " +
            GameRecord.GetMode()
        );

        // ----------------------------------------------
        // Replayではオンライン対戦を開始しない
        // ----------------------------------------------
        if (GameRecord.GetMode() ==
            RecordMode.Replay)
        {
            if (localPieceCursor != null)
            {
                localPieceCursor.SetCanOperate(false);
                localPieceCursor.enabled = false;
            }

            if (networkPieceCursor != null)
            {
                networkPieceCursor.SetCanOperate(false);
                networkPieceCursor.enabled = false;
            }

            if (messageController != null)
            {
                messageController.HideMessage();
            }

            enabled = false;
            return;
        }

        // ----------------------------------------------
        // ローカルのプレイヤー対CPU
        // ----------------------------------------------
        if (SessionManager.Instance != null &&
            SessionManager.Instance.IsCpuMatch())
        {
            InitializeCpuMatch();
            enabled = false;
            return;
        }

        // ----------------------------------------------
        // オンライン対戦ではローカルCursorを停止
        // ----------------------------------------------
        if (localPieceCursor != null)
        {
            localPieceCursor.SetCanOperate(false);
            localPieceCursor.enabled = false;
        }

        // 対局初期化が終わるまでは、盤上の駒カーソルを操作させない。
        // Player1側でMatching中に初期選択のF駒が出ることを防ぐ。
        if (networkPieceCursor != null)
        {
            networkPieceCursor.SetCanOperate(false);
            networkPieceCursor.enabled = false;
        }

        if (Board.instance != null)
        {
            // 初手はPlayer1＝false
            Board.instance.ChangeTo(false);
        }

        if (networkRunnerPrefab == null)
        {
            Debug.LogError(
                "★ Network Runner Prefabが設定されていません"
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

        SetHomeButtonLabel("HOME");

        ConfigureConnectionTimeout();

        // ----------------------------------------------
        // Photon Fusion開始
        // ----------------------------------------------
        runner = Instantiate(
            networkRunnerPrefab
        );

        runner.name = "MainGameRunner";

        runner.AddCallbacks(this);
        runner.ProvideInput = true;

        Dictionary<string, SessionProperty>
            sessionProperties = null;

        // ----------------------------------------------
        // Player2がRoomを作成
        // ----------------------------------------------
        if (SessionManager.Instance.GetMatchRole() == MatchRole.Player2)
        {
            string player2Name =
                SessionManager.Instance
                    .Settings.playerName;

            string gameLevel =
                SessionManager.Instance
                    .Settings.gameLevel;

            int turnTime =
                SessionManager.Instance
                    .Settings.turnTime;

            if (string.IsNullOrWhiteSpace(
                    player2Name))
            {
                player2Name = "NoName";
            }

            if (string.IsNullOrWhiteSpace(
                    gameLevel))
            {
                gameLevel = "STD";
            }

            // p1は最初から作成しておく。
            // Player1入室後に実際の名前へ更新する。
            sessionProperties =
                new Dictionary<
                    string,
                    SessionProperty
                >
                {
                    {
                        "pn",
                        player2Name
                    },
                    {
                        "p1",
                        "Player1"
                    },
                    {
                        "lv",
                        gameLevel
                    },
                    {
                        "tm",
                        turnTime
                    },
                    {
                        "rt",
                        SessionManager.Instance.Settings.playerRating
                    },
                    {
                        "mi",
                        SessionManager.Instance.Settings.backendMatchId
                    },
                    {
                        "ct",
                        (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    },
                    {
                        "ms",
                        0
                    }
                };
        }

        StartGameResult result =
            await runner.StartGame(
                new StartGameArgs
                {
                    GameMode =
                        GameMode.Shared,

                    SessionName =
                        SessionManager.Instance
                            .Settings.roomNumber,

                    SessionProperties =
                        sessionProperties,

                    // 同じブラウザーの複数タブでも、Photon上では
                    // 別クライアントとして接続する。
                    AuthValues =
                        new Fusion.Photon.Realtime
                            .AuthenticationValues(
                                Guid.NewGuid()
                                    .ToString("N")
                            ),

                    PlayerCount = 5,
                    IsOpen = true,
                    IsVisible = true,

                    // Player2だけが新しいRoomを作れる
                    EnableClientSessionCreation =
                        SessionManager.Instance
                            .GetMatchRole() == MatchRole.Player2
                }
            );

        if (isLeaving)
        {
            return;
        }

        if (!result.Ok)
        {
            Debug.LogError(
                "★ Room接続失敗 : " +
                result.ShutdownReason
            );

            if (messageController != null)
            {
                messageController
                    .ShowMessageWithGoTitleButton(
                        "Connection failed"
                    );
            }

            return;
        }

        if (!TrySynchronizeJoinedSession(
                runner,
                out string sessionIdentityError))
        {
            Debug.LogError(
                "★ 接続した対戦が選択内容と一致しません : " +
                sessionIdentityError
            );

            if (messageController != null)
            {
                messageController.ShowMessageWithGoTitleButton(
                    "Match mismatch"
                );
            }

            NetworkRunner mismatchedRunner = runner;
            runner = null;
            mismatchedRunner.RemoveCallbacks(this);
            await mismatchedRunner.Shutdown();
            if (mismatchedRunner != null)
            {
                Destroy(mismatchedRunner.gameObject);
            }
            return;
        }

        if (messageController != null)
        {
            messageController.ShowMessage(
                "Matching..."
            );
        }
    }

    private bool TrySynchronizeJoinedSession(
        NetworkRunner activeRunner,
        out string error)
    {
        error = "";

        if (activeRunner == null || SessionManager.Instance == null)
        {
            error = "RunnerまたはSessionManagerがありません";
            return false;
        }

        RoomSettings expected = SessionManager.Instance.Settings;
        string actualRoomName = activeRunner.SessionInfo.Name;

        if (!string.Equals(
                expected.roomNumber,
                actualRoomName,
                StringComparison.Ordinal))
        {
            error =
                "Room expected=" + expected.roomNumber +
                " actual=" + actualRoomName;
            return false;
        }

        if (!activeRunner.SessionInfo.Properties.TryGetValue(
                "mi",
                out SessionProperty matchIdProperty))
        {
            error = "Roomに対戦IDがありません: " + actualRoomName;
            return false;
        }

        string actualMatchId = (string)matchIdProperty;
        if (string.IsNullOrWhiteSpace(actualMatchId))
        {
            error = "Roomの対戦IDが空です: " + actualRoomName;
            return false;
        }

        if (string.IsNullOrWhiteSpace(expected.backendMatchId) ||
            !string.Equals(
                expected.backendMatchId,
                actualMatchId,
                StringComparison.Ordinal))
        {
            error =
                "Match expected=" + expected.backendMatchId +
                " actual=" + actualMatchId;
            return false;
        }

        SessionManager.Instance.SetSessionIdentity(
            actualRoomName,
            actualMatchId
        );

        if (activeRunner.SessionInfo.Properties.TryGetValue(
                "tm",
                out SessionProperty turnTimeProperty))
        {
            SessionManager.Instance.SetTurnTime(
                (int)turnTimeProperty
            );
        }

        if (activeRunner.SessionInfo.Properties.TryGetValue(
                "lv",
                out SessionProperty gameLevelProperty))
        {
            SessionManager.Instance.SetGameLevel(
                (string)gameLevelProperty
            );
        }

        Debug.Log(
            "★ 対戦Identity確認 : Room " + actualRoomName +
            " / Match " + actualMatchId
        );
        return true;
    }

    // ==================================================
    // 退出
    // ==================================================
    public void LeaveRoom()
    {
        if (isLeaving)
        {
            return;
        }

        CleanupNetworkSession().Forget();
    }

    public void HandleHomeButton()
    {
        if (isLeaving)
        {
            return;
        }

        // 対戦開始前もHOMEとして表示し、待機をキャンセルして戻る
        if (!isInitialized)
        {
            CancelMatching().Forget();
            return;
        }

        // 対戦開始後はHOMEとして動作
        CleanupNetworkSession().Forget();
    }

    private async UniTask CancelMatching()
    {
        if (isLeaving)
        {
            return;
        }

        isLeaving = true;

        if (runner != null)
        {
            NetworkRunner runnerToShutdown = runner;
            runner = null;

            runnerToShutdown.RemoveCallbacks(this);
            await runnerToShutdown.Shutdown();

            if (runnerToShutdown != null)
            {
                Destroy(runnerToShutdown.gameObject);
            }
        }

        GameRecord.ChangeModeTo(RecordMode.Normal);

        // 対戦待機中はHOME画面へ戻る
        if (sceneLoader != null)
        {
            sceneLoader.LoadHomeScene();
        }
        else
        {
            SceneManager.LoadScene("HomeScene");
        }
    }

    private void SetHomeButtonLabel(string label)
    {
        if (Board.instance != null)
        {
            Board.instance.SetHomeButtonLabel(label);
        }
    }

    private async UniTask CleanupNetworkSession()
    {
        if (isLeaving)
        {
            return;
        }

        isLeaving = true;

        if (networkLeaveHandle != null &&
            networkLeaveHandle.Object != null)
        {
            networkLeaveHandle
                .RpcSendStateAuthority();

            await UniTask.Delay(100);
        }

        if (runner != null)
        {
            NetworkRunner runnerToShutdown =
                runner;

            runner = null;

            runnerToShutdown
                .RemoveCallbacks(this);

            await runnerToShutdown.Shutdown();

            if (runnerToShutdown != null)
            {
                Destroy(
                    runnerToShutdown.gameObject
                );
            }
        }

        if (sceneLoader != null)
        {
            sceneLoader.LoadObservation();
        }
        else
        {
            SceneManager.LoadScene(
                "Observation"
            );
        }
    }

    // ==================================================
    // State Authority引継ぎ
    // ==================================================
    public void TakeOverStateAuthority()
    {
        if (networkRecordManager != null &&
            networkRecordManager.Object != null)
        {
            networkRecordManager.Object
                .RequestStateAuthority();
        }

        if (networkController != null &&
            networkController.Object != null)
        {
            networkController.Object
                .RequestStateAuthority();
        }

        if (upperNetworkCursorTracker != null &&
            upperNetworkCursorTracker.Object != null)
        {
            upperNetworkCursorTracker.Object
                .RequestStateAuthority();
        }

        if (lowerNetworkCursorTracker != null &&
            lowerNetworkCursorTracker.Object != null)
        {
            lowerNetworkCursorTracker.Object
                .RequestStateAuthority();
        }

        if (networkLeaveHandle != null &&
            networkLeaveHandle.Object != null)
        {
            networkLeaveHandle.Object
                .RequestStateAuthority();
        }
    }

    // ==================================================
    // Player1名をRoomへ公開
    // ==================================================
    private void PublishPlayer1NameIfReady()
    {
        if (player1NamePublished)
        {
            return;
        }

        if (SessionManager.Instance == null)
        {
            return;
        }

        // Player2側からは実行しない
        if (SessionManager.Instance
            .Settings.isPlayer2)
        {
            return;
        }

        if (networkController == null ||
            networkController.Object == null)
        {
            Debug.LogWarning(
                "★ Player1名公開待機：" +
                "NetworkControllerが未準備です"
            );
            return;
        }

        string player1Name =
            SessionManager.Instance
                .Settings.playerName;

        if (string.IsNullOrWhiteSpace(
                player1Name))
        {
            player1Name = "NoName";
        }

        networkController
            .RpcPublishPlayer1Name(
                player1Name
            );

        player1NamePublished = true;

        Debug.Log(
            "★ Player1名の公開を要求 : " +
            player1Name
        );
    }

    // ==================================================
    // Player Join
    // ==================================================
    public void OnPlayerJoined(
        NetworkRunner activeRunner,
        PlayerRef player)
    {
        int activePlayerCount =
            activeRunner.ActivePlayers.Count();

        // 一時切断した対戦相手が戻った場合、古い left 表示を消す。
        if (isInitialized && activePlayerCount >= 2 &&
            messageController != null)
        {
            messageController.HideMessage();
        }

        Debug.Log(
            "Player joined. Active players: " +
            activePlayerCount
        );

        // ----------------------------------------------
        // MasterClientだけがNetworkObjectを生成
        // ----------------------------------------------
        if (activeRunner
                .IsSharedModeMasterClient &&
            networkRecordManager == null)
        {
            NetworkObject recordObject =
                activeRunner.Spawn(
                    networkRecordManagerPrefab,
                    Vector3.zero,
                    Quaternion.identity,
                    inputAuthority: null,
                    onBeforeSpawned: null,
                    flags:
                        NetworkSpawnFlags
                            .SharedModeStateAuthMasterClient
                );

            NetworkObject controllerObject =
                activeRunner.Spawn(
                    networkControllerPrefab,
                    Vector3.zero,
                    Quaternion.identity,
                    inputAuthority: null,
                    onBeforeSpawned: null,
                    flags:
                        NetworkSpawnFlags
                            .SharedModeStateAuthMasterClient
                );

            NetworkObject upperTrackerObject =
                activeRunner.Spawn(
                    networkCursorTrackerPrefab,
                    Vector3.zero,
                    Quaternion.identity,
                    inputAuthority: null,
                    onBeforeSpawned: null,
                    flags:
                        NetworkSpawnFlags
                            .SharedModeStateAuthMasterClient
                );

            NetworkObject lowerTrackerObject =
                activeRunner.Spawn(
                    networkCursorTrackerPrefab,
                    Vector3.zero,
                    Quaternion.identity,
                    inputAuthority: null,
                    onBeforeSpawned: null,
                    flags:
                        NetworkSpawnFlags
                            .SharedModeStateAuthMasterClient
                );

            NetworkObject leaveHandleObject =
                activeRunner.Spawn(
                    networkLeaveHandlePrefab,
                    Vector3.zero,
                    Quaternion.identity,
                    inputAuthority: null,
                    onBeforeSpawned: null,
                    flags:
                        NetworkSpawnFlags
                            .SharedModeStateAuthMasterClient
                );

            networkController =
                controllerObject
                    .GetComponent<
                        NetworkController
                    >();

            networkRecordManager =
                recordObject
                    .GetComponent<
                        NetworkRecordManager
                    >();

            upperNetworkCursorTracker =
                upperTrackerObject
                    .GetComponent<
                        NetworkCursorTracker
                    >();

            lowerNetworkCursorTracker =
                lowerTrackerObject
                    .GetComponent<
                        NetworkCursorTracker
                    >();

            networkLeaveHandle =
                leaveHandleObject
                    .GetComponent<
                        NetworkLeaveHandle
                    >();

            // ------------------------------------------
            // Timerと初手の設定
            // ------------------------------------------
            if (networkController != null)
            {
                networkController
                    .RpcSetTimerLimit(
                        SessionManager.Instance
                            .Settings.turnTime
                    );

                // false＝下側Player1が先手
                networkController
                    .RpcSetMaster(false);
            }

            Timer.limit =
                SessionManager.Instance
                    .Settings.turnTime;

            // ------------------------------------------
            // 上側Tracker
            // ------------------------------------------
            if (upperNetworkCursorTracker != null)
            {
                upperNetworkCursorTracker
                    .RpcSetCursorTrackerType(
                        CursorTrackerType.Upper
                    );

                upperNetworkCursorTracker
                    .RpcSetForPlayer(true);

                upperNetworkCursorTracker
                    .gameObject.SetActive(false);
            }

            // ------------------------------------------
            // 下側Tracker
            // ------------------------------------------
            if (lowerNetworkCursorTracker != null)
            {
                lowerNetworkCursorTracker
                    .RpcSetCursorTrackerType(
                        CursorTrackerType.Lower
                    );

                lowerNetworkCursorTracker
                    .RpcSetForPlayer(false);

                lowerNetworkCursorTracker
                    .gameObject.SetActive(false);
            }

            if (networkPieceCursor != null)
            {
                networkPieceCursor.enabled =
                    false;
            }

            if (messageController != null)
            {
                messageController
                    .ShowGoTitleButton();
            }
        }

        // ----------------------------------------------
        // 2人揃ったらゲーム開始
        // ----------------------------------------------
        if (activePlayerCount >= 2)
        {
            // Match start is determined by NetworkMatchSession after roles are assigned.

            Debug.Log(
                "★ Player1・Player2が揃いました"
            );
        }

        // 初期化Coroutineは1回だけ開始
        if (!initializationCoroutineStarted)
        {
            initializationCoroutineStarted = true;

            StartCoroutine(
                WaitForNetworkObjects()
            );
        }
    }

    // ==================================================
    // NetworkObject取得
    // ==================================================
    private IEnumerator WaitForNetworkObjects()
    {
        // ----------------------------------------------
        // 2人揃うまで待つ
        // ----------------------------------------------
        // ----------------------------------------------
        // NetworkRecordManager取得
        // ----------------------------------------------
        while (networkRecordManager == null)
        {
            networkRecordManager =
                FindFirstObjectByType<
                    NetworkRecordManager
                >();

            yield return null;
        }

        // ----------------------------------------------
        // NetworkController取得
        // ----------------------------------------------
        while (networkController == null)
        {
            networkController =
                FindFirstObjectByType<
                    NetworkController
                >();

            yield return null;
        }

        networkMatchSession = networkController.GetComponent<NetworkMatchSession>();
        while (networkMatchSession == null ||
               !networkMatchSession.HasSpawned)
        {
            networkMatchSession = FindFirstObjectByType<NetworkMatchSession>();
            yield return null;
        }

        if (!roleRequested)
        {
            roleRequested = true;
            networkMatchSession.RpcRequestRole(
                SessionManager.Instance.GetMatchRole()
            );
        }

        while (true)
        {
            if (networkMatchSession == null ||
                !networkMatchSession.HasSpawned)
            {
                networkMatchSession =
                    FindFirstObjectByType<NetworkMatchSession>();
                yield return null;
                continue;
            }

            if (networkMatchSession.MatchStarted &&
                networkMatchSession.IsLocalRoleAssigned())
            {
                break;
            }

            yield return null;
        }

        // ----------------------------------------------
        // CursorTracker取得
        // ----------------------------------------------
        while (upperNetworkCursorTracker == null ||
               lowerNetworkCursorTracker == null)
        {
            NetworkCursorTracker[] trackers =
                FindObjectsByType<
                    NetworkCursorTracker
                >(
                    FindObjectsSortMode.None
                );

            foreach (
                NetworkCursorTracker tracker
                in trackers)
            {
                switch (tracker.TrackerType)
                {
                    case CursorTrackerType.Upper:

                        upperNetworkCursorTracker =
                            tracker;

                        break;

                    case CursorTrackerType.Lower:

                        lowerNetworkCursorTracker =
                            tracker;

                        break;
                }
            }

            yield return null;
        }

        // RpcSetForPlayerは途中参加した観戦者には再送されないため、
        // 同期済みのTrackerTypeを基に各端末で担当側を設定する。
        upperNetworkCursorTracker
            .SetForPlayerLocally(true);

        lowerNetworkCursorTracker
            .SetForPlayerLocally(false);

        // ----------------------------------------------
        // NetworkLeaveHandle取得
        // ----------------------------------------------
        while (networkLeaveHandle == null)
        {
            networkLeaveHandle =
                FindFirstObjectByType<
                    NetworkLeaveHandle
                >();

            yield return null;
        }

        if (isInitialized)
        {
            yield break;
        }

        isInitialized = true;

        BackendMatchReporter.Reset();

        SetHomeButtonLabel("HOME");

        // NetworkObject・Networked変数の同期を待つ
        yield return new WaitForSeconds(1f);

        // Player1側から名前を公開
        PublishPlayer1NameIfReady();

        Debug.Log(
            "Game initialized with 2 players. " +
            "Starting game..."
        );

        if (networkPieceCursor == null ||
            networkController == null ||
            networkRecordManager == null)
        {
            Debug.LogError(
                "★ ゲーム初期化に必要なObjectがありません"
            );

            yield break;
        }

        // ----------------------------------------------
        // NetworkPieceCursor設定
        // ----------------------------------------------
        networkPieceCursor
            .SetNetworkRecordManager(
                networkRecordManager
            );

        networkPieceCursor.enabled = true;

        if (Board.instance != null)
        {
            Board.instance.SetPieceCursor(
                networkPieceCursor
            );
        }

        networkController
            .SetNetworkPieceCursor(
                networkPieceCursor
            );

        networkController.SetTimer(
            timer
        );

        // RPCは対局開始後に参加した観戦者へ再送されないため、
        // Networked値から各端末のTimerへ必ず反映する。
        int synchronizedTurnTime =
            networkController.timerLimit;

        if (synchronizedTurnTime <= 0)
        {
            // Networked値の反映待ちでも、Roomから取得済みの値で
            // 正しい表示を開始できるようにする。
            synchronizedTurnTime =
                SessionManager.Instance
                    .Settings.turnTime;
        }

        if (synchronizedTurnTime > 0)
        {
            Timer.limit = synchronizedTurnTime;
            SessionManager.Instance.SetTurnTime(
                synchronizedTurnTime
            );

            Debug.Log(
                "★ Timer制限時間を参加時に同期 : " +
                synchronizedTurnTime
            );
        }

        networkController
            .SetMessageController(
                messageController
            );

        if (gameUIForNetwork != null)
        {
            gameUIForNetwork
                .SetNetworkController(
                    networkController
                );
        }

        // ----------------------------------------------
        // ローカルプレイヤーの上下を決定
        //
        // Player2：上側・後手
        // Player1：下側・先手
        // ----------------------------------------------
        MatchRole localRole = networkMatchSession.GetRole(runner.LocalPlayer);
        bool isSpectator = localRole == MatchRole.Spectator;
        isUpperPlayer = localRole == MatchRole.Player2;

        Debug.Log(
            "★ ローカル配置 : " +
            (
                isUpperPlayer
                    ? "Player2 / Upper / 後手"
                    : "Player1 / Lower / 先手"
            )
        );

        // 初手は下側Player1
        if (isSpectator)
        {
            InitializeAsSpectator();
        }
        else
        {
            InitializeGame();
        }

        if (networkController.Object.HasStateAuthority)
        {
            networkController.RpcSetMaster(false);
            networkController.RpcResetCounter();
            networkController.RpcApplyTimerLimit();
            networkController.RpcBoardChangeTo(false);
            networkController.RpcHideMessage();
        }

        networkLeaveHandle
            .SetGameLauncher(this);
    }

    // ==================================================
    // ゲーム初期化
    // ==================================================
    private void InitializeGame()
    {
        if (isUpperPlayer)
        {
            InitializeAsUpper();
        }
        else
        {
            InitializeAsLower();
        }

        if (messageController != null)
        {
            messageController
                .HideMessageAfterDelay(1f);
        }

        if (networkPieceCursor != null)
        {
            networkPieceCursor.StartGame();
        }

        // 初手は下側Player1
        if (Board.instance != null)
        {
            Board.instance.ChangeTo(false);
        }
    }

    // ==================================================
    // 上側：Player2（水竜）・後手
    // ==================================================
    private void InitializeAsSpectator()
    {
        if (networkPieceCursor != null)
        {
            networkPieceCursor.SetCanOperate(false);
        }

        // 観戦者は両プレイヤーのカーソルを表示する。
        if (upperNetworkCursorTracker != null)
        {
            upperNetworkCursorTracker
                .gameObject.SetActive(true);
        }

        if (lowerNetworkCursorTracker != null)
        {
            lowerNetworkCursorTracker
                .gameObject.SetActive(true);
        }

        if (LowerTD != null) LowerTD.SetActive(false);
        if (LowerGU != null) LowerGU.SetActive(false);
        if (LowerPass != null) LowerPass.SetActive(false);
        if (UpperTD != null) UpperTD.SetActive(false);
        if (UpperGU != null) UpperGU.SetActive(false);
        if (UpperPass != null) UpperPass.SetActive(false);

        if (messageController != null)
        {
            messageController.ShowMessage("");
        }
    }

    private void InitializeAsUpper()
    {
        if (LowerTD != null)
        {
            LowerTD.SetActive(false);
        }

        if (LowerGU != null)
        {
            LowerGU.SetActive(false);
        }

        if (LowerPass != null)
        {
            LowerPass.SetActive(false);
        }

        if (networkPieceCursor != null)
        {
            // true＝上側Player2
            networkPieceCursor.SetMyTurn(true);

            networkPieceCursor
                .SetCursorTracker(
                    upperNetworkCursorTracker
                );
        }

        if (upperNetworkCursorTracker != null)
        {
            upperNetworkCursorTracker
                .gameObject.SetActive(false);
        }

        if (lowerNetworkCursorTracker != null)
        {
            lowerNetworkCursorTracker
                .gameObject.SetActive(true);
        }

        if (messageController != null)
        {
            messageController.ShowMessage(
                "Upper / Player2"
            );
        }
    }

    // ==================================================
    // 下側：Player1（火竜）・先手
    // ==================================================
    private void InitializeAsLower()
    {
        if (UpperTD != null)
        {
            UpperTD.SetActive(false);
        }

        if (UpperGU != null)
        {
            UpperGU.SetActive(false);
        }

        if (UpperPass != null)
        {
            UpperPass.SetActive(false);
        }

        if (networkPieceCursor != null)
        {
            // false＝下側Player1
            networkPieceCursor.SetMyTurn(false);

            networkPieceCursor
                .SetCursorTracker(
                    lowerNetworkCursorTracker
                );
        }

        if (upperNetworkCursorTracker != null)
        {
            upperNetworkCursorTracker
                .gameObject.SetActive(true);
        }

        if (lowerNetworkCursorTracker != null)
        {
            lowerNetworkCursorTracker
                .gameObject.SetActive(false);
        }

        if (messageController != null)
        {
            messageController.ShowMessage(
                "Lower / Player1"
            );
        }
    }

    // ==================================================
    // Player Left
    // ==================================================
    public void OnPlayerLeft(
        NetworkRunner activeRunner,
        PlayerRef player)
    {
        bool wasParticipant = networkMatchSession != null &&
                               networkMatchSession.IsParticipant(player);

        Debug.LogWarning(
            "★ Player退出 : " + player +
            " / 対戦参加者=" + wasParticipant +
            " / 残人数=" + activeRunner.ActivePlayers.Count()
        );

        if (networkMatchSession != null &&
            networkMatchSession.Object.HasStateAuthority)
        {
            networkMatchSession.RemovePlayer(player);
        }

        if (!wasParticipant)
        {
            return;
        }

        if (messageController != null)
        {
            messageController
                .ShowMessageWithGoTitleButton(
                    "left..."
                );
        }

        Timer.StopCounter();
    }

    // ==================================================
    // Fusion Callbacks
    // ==================================================
    private bool ShouldRecoverWaitingRoom(NetworkRunner activeRunner)
    {
        return !isLeaving &&
               !isRecoveringWaitingRoom &&
               activeRunner == runner &&
               SessionManager.Instance != null &&
               SessionManager.Instance.GetMatchRole() != MatchRole.Spectator &&
               SessionManager.Instance.GetMatchRole() != MatchRole.None;
    }

    private async UniTask RecoverWaitingRoom()
    {
        isRecoveringWaitingRoom = true;

        if (messageController != null)
        {
            messageController.ShowMessage("Reconnecting...");
        }

        NetworkRunner disconnectedRunner = runner;
        runner = null;

        if (disconnectedRunner != null)
        {
            disconnectedRunner.RemoveCallbacks(this);
            Destroy(disconnectedRunner.gameObject);
        }

        if (initializationCoroutineStarted)
        {
            StopAllCoroutines();
        }

        initializationCoroutineStarted = false;
        isInitialized = false;
        roleRequested = false;
        networkRecordManager = null;
        networkController = null;
        networkMatchSession = null;
        upperNetworkCursorTracker = null;
        lowerNetworkCursorTracker = null;
        networkLeaveHandle = null;

        for (int attempt = 1;
             attempt <= WaitingRoomReconnectAttempts && !isLeaving;
             attempt++)
        {
            await UniTask.Delay(1000 * attempt);

            ConfigureConnectionTimeout();

            NetworkRunner reconnectRunner = Instantiate(networkRunnerPrefab);
            reconnectRunner.name = "MainGameRunner";
            reconnectRunner.AddCallbacks(this);
            reconnectRunner.ProvideInput = true;
            runner = reconnectRunner;

            RoomSettings settings = SessionManager.Instance.Settings;
            string playerName = string.IsNullOrWhiteSpace(settings.playerName)
                ? "NoName"
                : settings.playerName;
            string gameLevel = string.IsNullOrWhiteSpace(settings.gameLevel)
                ? "STD"
                : settings.gameLevel;

            bool isPlayer2 =
                SessionManager.Instance.GetMatchRole() == MatchRole.Player2;

            Dictionary<string, SessionProperty> sessionProperties = null;
            if (isPlayer2)
            {
                sessionProperties =
                    new Dictionary<string, SessionProperty>
                    {
                        { "pn", playerName },
                        { "p1", "Player1" },
                        { "lv", gameLevel },
                        { "tm", settings.turnTime },
                        { "rt", settings.playerRating },
                        { "mi", settings.backendMatchId },
                        { "ct", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
                        { "ms", 0 }
                    };
            }

            StartGameResult result = await reconnectRunner.StartGame(
                new StartGameArgs
                {
                    GameMode = GameMode.Shared,
                    SessionName = settings.roomNumber,
                    SessionProperties = sessionProperties,
                    AuthValues = new Fusion.Photon.Realtime.AuthenticationValues(
                        Guid.NewGuid().ToString("N")),
                    PlayerCount = 5,
                    IsOpen = true,
                    IsVisible = true,
                    EnableClientSessionCreation = isPlayer2
                });

            if (result.Ok)
            {
                if (!TrySynchronizeJoinedSession(
                        reconnectRunner,
                        out string sessionIdentityError))
                {
                    Debug.LogWarning(
                        "★ 再接続先の対戦が一致しません : " +
                        sessionIdentityError
                    );
                    reconnectRunner.RemoveCallbacks(this);
                    if (runner == reconnectRunner)
                    {
                        runner = null;
                    }
                    await reconnectRunner.Shutdown();
                    if (reconnectRunner != null)
                    {
                        Destroy(reconnectRunner.gameObject);
                    }
                    continue;
                }

                isRecoveringWaitingRoom = false;

                if (messageController != null)
                {
                    messageController.ShowMessage("Matching...");
                }

                Debug.Log("★ 対局Roomへ再接続しました");
                return;
            }

            Debug.LogWarning(
                "★ 対局Roomの再接続失敗 " +
                attempt + "/" + WaitingRoomReconnectAttempts +
                " : " + result.ShutdownReason);

            reconnectRunner.RemoveCallbacks(this);
            if (runner == reconnectRunner)
            {
                runner = null;
            }
            Destroy(reconnectRunner.gameObject);
        }

        isRecoveringWaitingRoom = false;

        if (!isLeaving && messageController != null)
        {
            messageController.ShowMessageWithGoTitleButton(
                "Connection lost");
        }
    }

    public void OnInput(
        NetworkRunner activeRunner,
        NetworkInput input)
    {
    }

    public void OnInputMissing(
        NetworkRunner activeRunner,
        PlayerRef player,
        NetworkInput input)
    {
    }

    public void OnShutdown(
        NetworkRunner activeRunner,
        ShutdownReason shutdownReason)
    {
        Debug.LogWarning(
            "★ Fusion Shutdown : " + shutdownReason
        );

        if (ShouldRecoverWaitingRoom(activeRunner))
        {
            RecoverWaitingRoom().Forget();
        }
    }

    public void OnConnectedToServer(
        NetworkRunner activeRunner)
    {
    }

    public void OnDisconnectedFromServer(
        NetworkRunner activeRunner,
        NetDisconnectReason reason)
    {
        Debug.LogWarning(
            "★ Fusion切断 : " + reason
        );
    }

    public void OnConnectRequest(
        NetworkRunner activeRunner,
        NetworkRunnerCallbackArgs
            .ConnectRequest request,
        byte[] token)
    {
    }

    public void OnConnectFailed(
        NetworkRunner activeRunner,
        NetAddress remoteAddress,
        NetConnectFailedReason reason)
    {
        Debug.LogError(
            "★ Fusion接続失敗 : " + reason +
            " / 接続先=" + remoteAddress
        );
    }

    public void OnUserSimulationMessage(
        NetworkRunner activeRunner,
        SimulationMessagePtr message)
    {
    }

    public void OnSessionListUpdated(
        NetworkRunner activeRunner,
        List<SessionInfo> sessionList)
    {
    }

    public void OnCustomAuthenticationResponse(
        NetworkRunner activeRunner,
        Dictionary<string, object> data)
    {
    }

    public void OnHostMigration(
        NetworkRunner activeRunner,
        HostMigrationToken hostMigrationToken)
    {
    }

    public void OnReliableDataReceived(
        NetworkRunner activeRunner,
        PlayerRef player,
        ReliableKey key,
        ArraySegment<byte> data)
    {
    }

    public void OnReliableDataProgress(
        NetworkRunner activeRunner,
        PlayerRef player,
        ReliableKey key,
        float progress)
    {
    }

    public void OnSceneLoadDone(
        NetworkRunner activeRunner)
    {
    }

    public void OnSceneLoadStart(
        NetworkRunner activeRunner)
    {
    }

    public void OnObjectExitAOI(
        NetworkRunner activeRunner,
        NetworkObject networkObject,
        PlayerRef player)
    {
    }

    public void OnObjectEnterAOI(
        NetworkRunner activeRunner,
        NetworkObject networkObject,
        PlayerRef player)
    {
    }
}
