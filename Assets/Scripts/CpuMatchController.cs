using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Goryujin.AI;
using Goryujin.GameCore;
using UnityEngine;

/// <summary>
/// プレイヤーとCPUのローカル対局を進行します。
/// </summary>
public sealed class CpuMatchController : MonoBehaviour
{
    private const string NormalModelResourcePath = "AI/policy_value_model";
    private const string HardModelResourcePath = "AI/human_policy_model";

    public static CpuMatchController Active { get; private set; }

    private readonly GameRules rules = new GameRules();
    private GameState state;
    private IRyujinAgent agent;
    private DeterministicRandom random;
    private MoveDataLoader moveDataLoader;
    private PieceCursor pieceCursor;
    private MessageController messageController;
    private Coroutine cpuTurnCoroutine;
    private HumanPolicyTrainingRecorder humanTrainingRecorder;
    private bool humanPlayer;
    private bool cpuPlayer;
    private bool isThinking;
    private bool humanTrainingSaved;

    public bool IsThinking => isThinking;
    public bool IsFinished => state != null && state.IsFinished;
    public string AgentId => agent != null ? agent.Id : string.Empty;

    public void Initialize(
        CpuDifficulty difficulty,
        MoveDataLoader loader,
        PieceCursor cursor,
        MessageController messages)
    {
        if (loader == null)
        {
            throw new ArgumentNullException(nameof(loader));
        }

        if (cursor == null)
        {
            throw new ArgumentNullException(nameof(cursor));
        }

        Active = this;
        moveDataLoader = loader;
        pieceCursor = cursor;
        messageController = messages;
        state = new GameState();
        humanPlayer = difficulty == CpuDifficulty.Hard;
        cpuPlayer = !humanPlayer;
        agent = CreateAgent(difficulty);
        random = new DeterministicRandom(unchecked(Environment.TickCount));
        humanTrainingRecorder = difficulty == CpuDifficulty.Hard
            ? new HumanPolicyTrainingRecorder()
            : null;
        humanTrainingSaved = false;

        GameRecord.ResetMoveDataList();
        GameRecord.SetMatchId(string.Empty);
        GameRecord.SetLocalRecord(true);
        GameRecord.ChangeModeTo(RecordMode.Record);

        Board.instance.ChangeTo(state.CurrentPlayer);
        pieceCursor.enabled = true;

        if (state.CurrentPlayer == humanPlayer)
        {
            pieceCursor.SetCanOperate(true);
            Timer.StartCounter();
            messageController?.HideMessage();
        }
        else
        {
            pieceCursor.SetCanOperate(false);
            Timer.StopCounter();
            cpuTurnCoroutine = StartCoroutine(PlayCpuTurn());
        }

        Debug.Log(
            $"CPU対戦を開始しました。難易度={difficulty}, " +
            $"CPU={(cpuPlayer ? "Player2" : "Player1")}, CPU={agent.Id}");
    }

    public bool TrySubmitHumanMove(MoveData move)
    {
        if (move == null || state == null || state.IsFinished || isThinking)
        {
            return false;
        }

        if (state.CurrentPlayer != humanPlayer || move.player != humanPlayer)
        {
            return false;
        }

        GameMove gameMove;
        try
        {
            gameMove = CpuMoveDataAdapter.ToGameMove(move, rules.ShapeCatalog);
        }
        catch (Exception exception)
        {
            Debug.LogError("プレイヤーの手をCPUルールへ変換できません: " + exception.Message);
            return false;
        }

        GameState stateBeforeMove = humanTrainingRecorder != null
            ? state.Clone()
            : null;
        if (!rules.TryApplyMove(state, gameMove, out GameResult result))
        {
            Debug.LogWarning("CPUルールでは配置できない手です: " + result.RejectionReason);
            return false;
        }

        if (humanTrainingRecorder != null)
        {
            try
            {
                humanTrainingRecorder.RecordChoice(stateBeforeMove, gameMove, rules);
            }
            catch (Exception exception)
            {
                // 学習データの記録失敗で、通常の対局まで止めないようにします。
                Debug.LogWarning("人間の手を学習用に記録できませんでした: " + exception.Message);
                humanTrainingRecorder = null;
            }
        }

        move.turn = state.MoveCount - 1;
        RecordAndDisplay(move);
        FinishOrStartCpuTurn(result);
        return true;
    }

    public bool TryPass(bool player)
    {
        if (state == null || state.IsFinished || isThinking || state.CurrentPlayer != player)
        {
            return false;
        }

        if (player != humanPlayer)
        {
            return false;
        }

        GameMove pass = GameMove.Pass();
        if (!rules.TryApplyMove(state, pass, out GameResult result))
        {
            return false;
        }

        MoveData move = CpuMoveDataAdapter.ToMoveData(
            pass,
            player,
            state.MoveCount - 1,
            rules.ShapeCatalog);
        RecordAndDisplay(move);
        FinishOrStartCpuTurn(result);
        return true;
    }

    private void FinishOrStartCpuTurn(GameResult result)
    {
        if (result.Status != GameStatus.InProgress)
        {
            FinishMatch(result);
            return;
        }

        if (state.CurrentPlayer == cpuPlayer)
        {
            cpuTurnCoroutine = StartCoroutine(PlayCpuTurn());
        }
    }

    private IEnumerator PlayCpuTurn()
    {
        isThinking = true;
        pieceCursor.SetCanOperate(false);
        Timer.StopCounter();
        messageController?.ShowMessage("CPU THINKING...");

        // 表示を1フレーム描画してから探索を始めます。
        yield return null;

        IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
        GameMove selectedMove;
        try
        {
            selectedMove = agent.SelectMove(state, legalMoves, rules, random);
        }
        catch (Exception exception)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // WebGLでは例外を文字列化すると、Unityのスタックトレース生成中に
            // function signature mismatch が発生することがあります。
            Debug.LogFormat(
                LogType.Error,
                LogOption.NoStacktrace,
                null,
                "CPU search failed ({0}): {1}",
                exception.GetType().Name,
                exception.Message);
#else
            Debug.LogError("CPUの思考中にエラーが発生しました: " + exception);
#endif
            selectedMove = SelectFallbackMove(legalMoves);
        }

        Debug.Log($"CPU selected: {selectedMove}");

        bool movingPlayer = state.CurrentPlayer;
        if (!rules.TryApplyMove(state, selectedMove, out GameResult result))
        {
            Debug.LogError("CPUが選んだ手を適用できませんでした: " + result.RejectionReason);
            yield break;
        }

        MoveData move = CpuMoveDataAdapter.ToMoveData(
            selectedMove,
            movingPlayer,
            state.MoveCount - 1,
            rules.ShapeCatalog);
        RecordAndDisplay(move);

        isThinking = false;
        cpuTurnCoroutine = null;
        messageController?.HideMessage();

        if (result.Status != GameStatus.InProgress)
        {
            FinishMatch(result);
            yield break;
        }

        if (state.CurrentPlayer == humanPlayer)
        {
            pieceCursor.SetCanOperate(true);
            Timer.StartCounter();
        }
    }

    private static GameMove SelectFallbackMove(IReadOnlyList<GameMove> legalMoves)
    {
        // 探索だけが失敗した場合も、可能ならパスせず合法手で対局を続けます。
        foreach (GameMove move in legalMoves)
        {
            if (!move.IsPass)
            {
                return move;
            }
        }

        return GameMove.Pass();
    }

    private void RecordAndDisplay(MoveData move)
    {
        // 勝利手も欠けないよう、画面反映より先に棋譜へ追加します。
        GameRecord.AddMoveData(move);
        LocalCpuGameRecordStore.Save(GameRecord.GetMoveDataList());
        moveDataLoader.LoadMoveData(move);
    }

    private void FinishMatch(GameResult result)
    {
        isThinking = false;
        if (cpuTurnCoroutine != null)
        {
            StopCoroutine(cpuTurnCoroutine);
            cpuTurnCoroutine = null;
        }

        pieceCursor.SetCanOperate(false);
        Timer.StopCounter();
        messageController?.HideMessage();

        if (result.Winner.HasValue)
        {
            SaveHumanTrainingData(result.Winner.Value);
        }

        if (!result.Winner.HasValue || Board.instance == null)
        {
            return;
        }

        Board.instance.Win(result.Winner.Value ? 2 : 1);
    }

    private void SaveHumanTrainingData(bool winner)
    {
        if (humanTrainingSaved
            || humanTrainingRecorder == null
            || humanTrainingRecorder.SampleCount == 0)
        {
            return;
        }

        try
        {
#if UNITY_EDITOR
            string directory = Path.GetFullPath(Path.Combine(
                Application.dataPath,
                "..",
                "TrainingArtifacts",
                "Human"));
#else
            string directory = Path.Combine(
                Application.persistentDataPath,
                "TrainingArtifacts",
                "Human");
#endif
            string stamp = DateTime.UtcNow.ToString(
                "yyyyMMdd_HHmmss_fff",
                CultureInfo.InvariantCulture);
            string path = Path.Combine(
                directory,
                $"human_{stamp}_{Guid.NewGuid():N}.jsonl");
            int sampleCount = humanTrainingRecorder.Save(
                path,
                winner,
                humanPlayer,
                AgentId);
            humanTrainingSaved = true;
            Debug.Log($"人間対CPUの学習データを保存しました: {path} ({sampleCount}局面)");
        }
        catch (Exception exception)
        {
            // 保存先の問題で、勝敗表示を止めないようにします。
            Debug.LogWarning("人間対CPUの学習データを保存できませんでした: " + exception.Message);
        }
    }

    private static IRyujinAgent CreateAgent(CpuDifficulty difficulty)
    {
        switch (difficulty)
        {
            case CpuDifficulty.Easy:
                return new RandomAgent("cpu-easy-random-v1");

            case CpuDifficulty.Hard:
                IPolicyValueEvaluator hardEvaluator = LoadModel(
                    HardModelResourcePath,
                    "HARD");
                return new MctsAgent(
                    iterationCount: 256,
                    rolloutDepth: hardEvaluator == null ? 10 : 0,
                    candidateLimit: 24,
                    id: hardEvaluator == null
                        ? "cpu-hard-mcts-v1-arrival-v3"
                        : "cpu-hard-model-v1-arrival-v3",
                    evaluator: hardEvaluator,
                    useArrivalEvaluation: true,
                    useArrivalInterference: true);

            case CpuDifficulty.Normal:
            default:
                IPolicyValueEvaluator normalEvaluator = LoadModel(
                    NormalModelResourcePath,
                    "NORMAL");
                return new MctsAgent(
                    iterationCount: 64,
                    rolloutDepth: normalEvaluator == null ? 6 : 0,
                    candidateLimit: 12,
                    id: normalEvaluator == null
                        ? "cpu-normal-mcts-v1-arrival-v3"
                        : "cpu-normal-model-v1-arrival-v3",
                    evaluator: normalEvaluator,
                    useArrivalEvaluation: true,
                    useArrivalInterference: true);
        }
    }

    private static IPolicyValueEvaluator LoadModel(
        string resourcePath,
        string difficultyLabel)
    {
        TextAsset modelAsset = Resources.Load<TextAsset>(resourcePath);
        if (modelAsset == null)
        {
            Debug.LogWarning(
                $"{difficultyLabel} CPUのモデルが見つからないため、MCTSのみで対戦します: {resourcePath}");
            return null;
        }

        try
        {
            using (var reader = new StringReader(modelAsset.text))
            {
                return PolicyValueModel.Read(reader);
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning(
                $"{difficultyLabel} CPUのモデルを読み込めないため、MCTSのみで対戦します: "
                + exception.Message);
            return null;
        }
    }

    private void OnDestroy()
    {
        if (Active == this)
        {
            Active = null;
        }
    }
}
