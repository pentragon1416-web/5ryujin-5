using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Goryujin.AI;
using UnityEditor;
using UnityEngine;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using Stopwatch = System.Diagnostics.Stopwatch;

/// <summary>
/// 自己対戦、追加学習、新旧モデル評価、採用を1回ずつ安全に実行します。
/// </summary>
public sealed class IterativeLearningWindow : EditorWindow
{
    private const string ProgressStatePath = "TrainingArtifacts/iteration_state.json";
    private const double MaximumPassMoveRate = 0.25d;
    private const double MinimumCheckpointWinRate = 0.40d;
    private const int SelfPlaySamplingMoveCount = 20;
    private const string RuntimeModelAssetPath = "Assets/Resources/AI/policy_value_model.json";
    private const string TrainingSchemeVersion = "symmetric-center-v2";
    private const string LegacyTrainingCheckpointPath = "TrainingArtifacts/training_checkpoint.json";
    private const string DefaultTrainingCheckpointPath =
        "TrainingArtifacts/symmetric_training_checkpoint.json";
    private const int EstimateHistoryLimit = 12;
    private const double EstimateRefreshSeconds = 5d;
    private const int EditorFontSize = 15;
    private const int HeadingFontSize = 18;
    private const int ButtonFontSize = 16;
    private const float ControlHeight = 24f;

    private string pythonExecutable = FindDefaultPythonExecutable();
    private string championPath = "TrainingArtifacts/champion.json";
    private string trainingCheckpointPath = DefaultTrainingCheckpointPath;
    private bool includeHumanTrainingData = false;
    private string humanTrainingDirectory = "TrainingArtifacts/Human";
    private int selfPlayGames = 100;
    private int evaluationGames = 40;
    private int firstSeed = 20000;
    private int iterationCount = 64;
    private int rolloutDepth = 3;
    private int candidateLimit = 16;
    private int workerCount = Math.Max(1, Environment.ProcessorCount - 1);
    private int epochs = 30;
    private int hiddenSize = 32;
    private float learningRate = 0.002f;
    private float l2 = 0.000001f;
    private float minimumWinRate = 0.55f;
    private double nextEstimateRefreshTime;
    private int estimateSettingsHash;
    private LearningTimeEstimate cachedTimeEstimate;
    private Vector2 scrollPosition;
    private GUIStyle headingStyle;
    private GUIStyle actionButtonStyle;
    private GUIStyle largeHelpBoxStyle;

    [MenuItem("Tools/五竜陣/反復学習を実行...")]
    private static void Open()
    {
        GetWindow<IterativeLearningWindow>("反復学習");
    }

    private void OnEnable()
    {
        if (string.IsNullOrWhiteSpace(trainingCheckpointPath)
            || string.Equals(
                trainingCheckpointPath,
                LegacyTrainingCheckpointPath,
                StringComparison.OrdinalIgnoreCase))
        {
            trainingCheckpointPath = DefaultTrainingCheckpointPath;
            includeHumanTrainingData = false;
        }
    }

    private void OnGUI()
    {
        EnsureLargeStyles();
        using (new EditorFontSizeScope(EditorFontSize))
        {
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 245f;
            scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition);
            try
            {
                EditorGUILayout.LabelField("モデル評価と反復学習", headingStyle);
                DrawLargeHelpBox(
                    "自己対戦→追加学習→新旧モデルの評価を行い、基準を満たした候補だけを採用します。"
                    + "不採用でも勝率40%以上の候補は、学習途中モデルとして次回へ引き継ぎます。"
                    + "評価対局は序盤8手を探索結果から抽選し、シードごとに展開を変えます。"
                    + "連続パスに偏った自己対戦は異常として中止します。"
                    + "採用済みモデルがない間は、従来MCTSを比較相手にします。\n"
                    + "初手の中央評価と左右反転学習に対応した専用の途中モデルを使います。"
                    + "旧方式の途中モデルは自動的に除外します。"
                    + "このプロジェクトではCPU同士の自己対戦データだけを使用します。");

                pythonExecutable = EditorGUILayout.TextField(
                    "Pythonコマンド",
                    pythonExecutable,
                    GUILayout.Height(ControlHeight));
                championPath = EditorGUILayout.TextField(
                    "採用モデルの保存先",
                    championPath,
                    GUILayout.Height(ControlHeight));
                trainingCheckpointPath = EditorGUILayout.TextField(
                    "学習途中モデルの保存先",
                    trainingCheckpointPath,
                    GUILayout.Height(ControlHeight));
                includeHumanTrainingData = EditorGUILayout.Toggle(
                    "人間対戦データを併用",
                    includeHumanTrainingData,
                    GUILayout.Height(ControlHeight));
                using (new EditorGUI.DisabledScope(!includeHumanTrainingData))
                {
                    humanTrainingDirectory = EditorGUILayout.TextField(
                        "人間対戦データの場所",
                        humanTrainingDirectory,
                        GUILayout.Height(ControlHeight));
                }
                selfPlayGames = Mathf.Max(1, EditorGUILayout.IntField(
                    "自己対戦数",
                    selfPlayGames,
                    GUILayout.Height(ControlHeight)));
                evaluationGames = Mathf.Max(2, EditorGUILayout.IntField(
                    "評価対局数（偶数）",
                    evaluationGames,
                    GUILayout.Height(ControlHeight)));
                if ((evaluationGames & 1) != 0) evaluationGames++;
                firstSeed = EditorGUILayout.IntField(
                    "最初の乱数シード",
                    firstSeed,
                    GUILayout.Height(ControlHeight));
                iterationCount = Mathf.Max(1, EditorGUILayout.IntField(
                    "1手の探索回数",
                    iterationCount,
                    GUILayout.Height(ControlHeight)));
                rolloutDepth = Mathf.Max(0, EditorGUILayout.IntField(
                    "先読みの深さ",
                    rolloutDepth,
                    GUILayout.Height(ControlHeight)));
                candidateLimit = Mathf.Max(1, EditorGUILayout.IntField(
                    "調べる候補手数",
                    candidateLimit,
                    GUILayout.Height(ControlHeight)));
                workerCount = Mathf.Max(1, EditorGUILayout.IntField(
                    "同時実行数",
                    workerCount,
                    GUILayout.Height(ControlHeight)));
                epochs = Mathf.Max(1, EditorGUILayout.IntField(
                    "学習epoch数",
                    epochs,
                    GUILayout.Height(ControlHeight)));
                hiddenSize = Mathf.Max(1, EditorGUILayout.IntField(
                    "中間層の大きさ（初回）",
                    hiddenSize,
                    GUILayout.Height(ControlHeight)));
                learningRate = Mathf.Max(0.000001f, EditorGUILayout.FloatField(
                    "学習率",
                    learningRate,
                    GUILayout.Height(ControlHeight)));
                l2 = Mathf.Max(0f, EditorGUILayout.FloatField(
                    "L2正則化",
                    l2,
                    GUILayout.Height(ControlHeight)));
                minimumWinRate = Mathf.Clamp(
                    EditorGUILayout.Slider(
                        "採用に必要な勝率",
                        minimumWinRate,
                        0.5f,
                        1f,
                        GUILayout.Height(ControlHeight)),
                    0.5f,
                    1f);

                EditorGUILayout.Space(10f);
                LearningTimeEstimate timeEstimate = GetCachedTimeEstimate();
                DrawLargeHelpBox(BuildEstimateMessage(timeEstimate));

                EditorGUILayout.Space(6f);
                if (GUILayout.Button("1回分を実行", actionButtonStyle, GUILayout.Height(38f)))
                {
                    RunIteration();
                }

                EditorGUILayout.Space(6f);
                DrawLargeHelpBox(
                    "旧途中モデルから引き継ぐ場合は、下のボタンを使います。"
                    + "training_checkpoint.jsonを保管して追加学習し、中間層は元のサイズを維持します。"
                    + "評価を通過した候補だけを現在方式の途中モデルとして保存します。");
                if (GUILayout.Button("旧途中モデルから1回分を実行", actionButtonStyle, GUILayout.Height(38f)))
                {
                    RunIteration(LegacyTrainingCheckpointPath);
                }
            }
            finally
            {
                EditorGUILayout.EndScrollView();
                EditorGUIUtility.labelWidth = previousLabelWidth;
            }
        }
    }

    private void EnsureLargeStyles()
    {
        if (headingStyle == null)
        {
            headingStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = HeadingFontSize,
                fixedHeight = 28f,
            };
        }

        if (actionButtonStyle == null)
        {
            actionButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = ButtonFontSize,
                fontStyle = FontStyle.Bold,
            };
        }

        if (largeHelpBoxStyle == null)
        {
            largeHelpBoxStyle = new GUIStyle(EditorStyles.helpBox)
            {
                fontSize = EditorFontSize,
                wordWrap = true,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(10, 10, 8, 8),
            };
        }
    }

    private void DrawLargeHelpBox(string message)
    {
        var content = new GUIContent(message);
        float availableWidth = Mathf.Max(100f, position.width - 34f);
        float height = largeHelpBoxStyle.CalcHeight(content, availableWidth);
        Rect rect = EditorGUILayout.GetControlRect(
            false,
            Mathf.Max(ControlHeight, height));
        GUI.Label(rect, content, largeHelpBoxStyle);
    }

    private void RunIteration(string legacySourcePath = null)
    {
        DateTime iterationStartedUtc = DateTime.UtcNow;
        var iterationStopwatch = Stopwatch.StartNew();
        LearningTimeEstimate timeEstimate = GetCachedTimeEstimate();
        double selfPlaySeconds = 0d;
        double trainingSeconds = 0d;
        double evaluationSeconds = 0d;
        string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string absoluteChampionPath = ResolveProjectPath(projectRoot, championPath, "採用モデル");
        string absoluteTrainingCheckpointPath = ResolveProjectPath(
            projectRoot,
            trainingCheckpointPath,
            "学習途中モデル");
        string absoluteHumanTrainingDirectory = includeHumanTrainingData
            ? ResolveProjectPath(projectRoot, humanTrainingDirectory, "人間対戦データ")
            : null;
        if (string.Equals(
            absoluteChampionPath,
            absoluteTrainingCheckpointPath,
            StringComparison.OrdinalIgnoreCase))
        {
            EditorUtility.DisplayDialog(
                "反復学習エラー",
                "採用モデルと学習途中モデルには、別の保存先を指定してください。",
                "閉じる");
            return;
        }

        string progressStatePath = ResolveProjectPath(projectRoot, ProgressStatePath, "進行状態");
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string iterationDirectory = Path.Combine(projectRoot, "TrainingArtifacts", $"iteration_{stamp}");
        string selfPlayPath = Path.Combine(iterationDirectory, "selfplay.jsonl");
        string trainingPath = Path.Combine(iterationDirectory, "training.jsonl");
        string candidatePath = Path.Combine(iterationDirectory, "candidate.json");
        string evaluationPath = Path.Combine(iterationDirectory, "evaluation_games.jsonl");
        string reportPath = Path.Combine(iterationDirectory, "report.json");
        string incumbentBackupPath = Path.Combine(iterationDirectory, "incumbent_before.json");
        string trainingCheckpointBackupPath = Path.Combine(iterationDirectory, "training_checkpoint_before.json");
        bool championUpdated = false;
        bool trainingCheckpointUpdated = false;

        try
        {
            string absoluteLegacySourcePath = string.IsNullOrEmpty(legacySourcePath)
                ? null
                : ResolveProjectPath(projectRoot, legacySourcePath, "旧途中モデル");
            // 移行元の検証は、ファイル作成や進行記録の更新より前に行います。
            PolicyValueModel legacyModel = absoluteLegacySourcePath == null
                ? null
                : LoadVerifiedModel(absoluteLegacySourcePath);
            if (legacyModel != null
                && (IsCompatibleTrainingCheckpoint(absoluteTrainingCheckpointPath)
                    || string.Equals(absoluteLegacySourcePath, absoluteTrainingCheckpointPath,
                        StringComparison.OrdinalIgnoreCase)
                    || string.Equals(absoluteLegacySourcePath, absoluteChampionPath,
                        StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    "現在方式の途中モデルがある場合は通常の実行ボタンを使ってください。"
                    + "移行元・採用モデル・途中モデルには別の保存先が必要です。");
            }
            Directory.CreateDirectory(iterationDirectory);
            int runSeed = ReserveRunSeed(
                progressStatePath,
                Path.Combine(projectRoot, "TrainingArtifacts"),
                firstSeed,
                selfPlayGames,
                evaluationGames);
            bool hasIncumbent = File.Exists(absoluteChampionPath);
            bool hasTrainingCheckpoint = IsCompatibleTrainingCheckpoint(
                absoluteTrainingCheckpointPath);
            if (File.Exists(absoluteTrainingCheckpointPath) && !hasTrainingCheckpoint)
            {
                Debug.LogWarning(
                    $"旧方式または確認できない学習途中モデルは使用しません: "
                    + absoluteTrainingCheckpointPath);
            }
            if (!hasTrainingCheckpoint && legacyModel == null)
            {
                hasTrainingCheckpoint = TryRestoreLatestCandidateAsCheckpoint(
                    Path.Combine(projectRoot, "TrainingArtifacts"),
                    absoluteTrainingCheckpointPath);
            }
            PolicyValueModel incumbent = hasIncumbent
                ? LoadVerifiedModel(absoluteChampionPath)
                : null;
            PolicyValueModel trainingModel = hasTrainingCheckpoint
                ? LoadVerifiedModel(absoluteTrainingCheckpointPath)
                : legacyModel;
            if (hasIncumbent)
            {
                File.Copy(absoluteChampionPath, incumbentBackupPath, true);
            }
            if (hasTrainingCheckpoint)
            {
                File.Copy(absoluteTrainingCheckpointPath, trainingCheckpointBackupPath, true);
            }
            else if (legacyModel != null)
            {
                File.Copy(absoluteLegacySourcePath, trainingCheckpointBackupPath, false);
                Debug.Log($"旧途中モデルから移行します: {absoluteLegacySourcePath}"
                    + $" (モデル: {legacyModel.Id}, 中間層: {legacyModel.HiddenSize})");
            }

            string resumePath = hasTrainingCheckpoint || legacyModel != null
                ? trainingCheckpointBackupPath
                : null;

            EditorUtility.DisplayProgressBar(
                "反復学習",
                BuildProgressMessage(
                    "自己対戦データを生成しています...",
                    iterationStopwatch.Elapsed,
                    timeEstimate.Duration),
                0.15f);
            var phaseStopwatch = Stopwatch.StartNew();
            var selfPlayRunner = new SelfPlayRunner();
            SelfPlaySeriesResult selfPlay = selfPlayRunner.RunSeriesParallel(
                () => CreateTrainingAgent(trainingModel),
                () => CreateTrainingAgent(trainingModel),
                selfPlayGames,
                runSeed,
                alternateSeats: true,
                maxDegreeOfParallelism: workerCount);
            SelfPlayJsonlWriter.Save(selfPlayPath, selfPlay);
            ValidateSelfPlaySeries(selfPlay);
            selfPlaySeconds = phaseStopwatch.Elapsed.TotalSeconds;

            EditorUtility.DisplayProgressBar(
                "反復学習",
                BuildProgressMessage(
                    "学習用特徴量を書き出しています...",
                    iterationStopwatch.Elapsed,
                    timeEstimate.Duration),
                0.30f);
            int sampleCount = PolicyValueTrainingExporter.ExportFile(selfPlayPath, trainingPath);

            EditorUtility.DisplayProgressBar(
                "反復学習",
                BuildProgressMessage(
                    "候補モデルを学習しています...",
                    iterationStopwatch.Elapsed,
                    timeEstimate.Duration),
                0.45f);
            string modelId = $"policy-value-{stamp}";
            phaseStopwatch.Restart();
            RunPythonTraining(
                projectRoot,
                trainingPath,
                candidatePath,
                modelId,
                resumePath,
                runSeed,
                absoluteHumanTrainingDirectory,
                iterationStopwatch,
                timeEstimate.Duration);
            trainingSeconds = phaseStopwatch.Elapsed.TotalSeconds;
            PolicyValueModel candidate = LoadVerifiedModel(candidatePath);

            EditorUtility.DisplayProgressBar(
                "反復学習",
                BuildProgressMessage(
                    "新旧モデルを評価しています...",
                    iterationStopwatch.Elapsed,
                    timeEstimate.Duration),
                0.70f);
            phaseStopwatch.Restart();
            // UIのfloat値をそのままdoubleへ広げると55%が0.5500000119になるため、
            // 表示している十進数の設定値を使って比較します。
            double evaluationMinimumWinRate = (double)(decimal)minimumWinRate;
            var evaluationSettings = new ModelEvaluationSettings(
                evaluationGames,
                unchecked(runSeed + selfPlayGames),
                iterationCount,
                rolloutDepth,
                candidateLimit,
                workerCount,
                evaluationMinimumWinRate);
            ModelEvaluationResult evaluation = new ModelEvaluationRunner().Evaluate(
                candidate,
                incumbent,
                evaluationSettings);
            SelfPlayJsonlWriter.Save(evaluationPath, evaluation.Series);
            evaluationSeconds = phaseStopwatch.Elapsed.TotalSeconds;

            bool checkpointEligible = evaluation.FailureCount == 0
                && evaluation.CompletedGames == evaluation.Series.GameCount
                && evaluation.CandidateWinRate >= MinimumCheckpointWinRate;
            if (checkpointEligible)
            {
                ReplaceWithCopy(candidatePath, absoluteTrainingCheckpointPath);
                WriteCheckpointScheme(absoluteTrainingCheckpointPath);
                trainingCheckpointUpdated = true;
            }

            if (evaluation.IsAccepted)
            {
                ReplaceWithCopy(candidatePath, absoluteChampionPath);
                string runtimeModelPath = Path.Combine(projectRoot, RuntimeModelAssetPath);
                ReplaceWithCopy(candidatePath, runtimeModelPath);
                AssetDatabase.ImportAsset(
                    RuntimeModelAssetPath,
                    ImportAssetOptions.ForceUpdate);
                championUpdated = true;
            }

            var report = new IterativeLearningReport
            {
                trainingSchemeVersion = TrainingSchemeVersion,
                arrivalEvaluationVersion = "arrival-v3",
                startedUtc = iterationStartedUtc.ToString("O", CultureInfo.InvariantCulture),
                createdUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                durationSeconds = iterationStopwatch.Elapsed.TotalSeconds,
                selfPlaySeconds = selfPlaySeconds,
                trainingSeconds = trainingSeconds,
                evaluationSeconds = evaluationSeconds,
                candidateModelId = candidate.Id,
                incumbentModelId = incumbent == null ? "baseline-mcts" : incumbent.Id,
                selfPlayModelId = trainingModel == null ? "baseline-mcts" : trainingModel.Id,
                resumedFrom = resumePath ?? string.Empty,
                migratedFrom = absoluteLegacySourcePath ?? string.Empty,
                candidatePath = candidatePath,
                championPath = absoluteChampionPath,
                trainingCheckpointPath = absoluteTrainingCheckpointPath,
                trainingCheckpointUpdated = trainingCheckpointUpdated,
                checkpointMinimumWinRate = MinimumCheckpointWinRate,
                selfPlayGameCount = selfPlayGames,
                selfPlayFourPassCount = selfPlay.GetTerminationCount(
                    SelfPlayTerminationReason.FourConsecutivePasses),
                selfPlayMoveCount = selfPlay.TotalMoveCount,
                selfPlayPassMoveCount = selfPlay.TotalPassCount,
                selfPlayPassMoveRate = selfPlay.PassMoveRate,
                trainingSampleCount = sampleCount,
                epochs = epochs,
                hiddenSize = candidate.HiddenSize,
                learningRate = learningRate,
                l2 = l2,
                evaluationGameCount = evaluation.Series.GameCount,
                evaluationOpeningSamplingMoveCount = ModelEvaluationRunner.OpeningSamplingMoveCount,
                candidateWins = evaluation.CandidateWins,
                incumbentWins = evaluation.IncumbentWins,
                failureCount = evaluation.FailureCount,
                candidateWinRate = evaluation.CandidateWinRate,
                minimumWinRate = evaluationMinimumWinRate,
                accepted = evaluation.IsAccepted,
                seedBase = firstSeed,
                firstSeed = runSeed,
                mctsIterations = iterationCount,
                rolloutDepth = rolloutDepth,
                candidateLimit = candidateLimit,
                workerCount = workerCount,
            };
            File.WriteAllText(reportPath, JsonUtility.ToJson(report, true) + Environment.NewLine, Encoding.UTF8);

            string result = evaluation.IsAccepted
                ? "候補モデルを採用し、HARD CPU用モデルと学習途中モデルを更新しました。"
                : trainingCheckpointUpdated
                    ? "候補モデルは不採用でしたが、学習途中モデルとして次回へ引き継ぎます。"
                    : "候補モデルは不採用でした。勝率が低いため、学習途中モデルも変更していません。";
            Debug.Log($"反復学習完了: {iterationDirectory}\n{evaluation}\n{result}");
            EditorUtility.DisplayDialog(
                "反復学習完了",
                $"{result}\n{evaluation}\n\n記録: {reportPath}",
                "閉じる");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            string modelState;
            if (championUpdated)
            {
                modelState = "候補モデルの採用後にエラーが発生しました。";
            }
            else if (trainingCheckpointUpdated)
            {
                modelState = "採用モデルは変更していません。学習途中モデルは更新済みです。";
            }
            else
            {
                modelState = "採用モデルと学習途中モデルは変更していません。";
            }
            EditorUtility.DisplayDialog(
                "反復学習エラー",
                $"処理を中止しました。{modelState}\n\n{exception.Message}",
                "閉じる");
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            nextEstimateRefreshTime = 0d;
        }
    }

    private MctsAgent CreateTrainingAgent(IPolicyValueEvaluator evaluator)
    {
        return new MctsAgent(
            iterationCount,
            rolloutDepth,
            candidateLimit,
            id: evaluator == null ? "selfplay-baseline" : $"selfplay-{evaluator.Id}",
            evaluator: evaluator,
            allowVoluntaryPass: false,
                rootVisitSamplingMoveCount: SelfPlaySamplingMoveCount,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
    }

    private static void ValidateSelfPlaySeries(SelfPlaySeriesResult selfPlay)
    {
        if (selfPlay.FailureCount != 0)
        {
            throw new InvalidOperationException($"自己対戦で{selfPlay.FailureCount}局失敗しました。");
        }

        if (selfPlay.PassMoveRate >= MaximumPassMoveRate)
        {
            throw new InvalidOperationException(
                $"自己対戦の全{selfPlay.TotalMoveCount}手中{selfPlay.TotalPassCount}手"
                + $"（{selfPlay.PassMoveRate:P1}）がパスでした。"
                + "パスが全手数の25%以上を占める異常な学習データのため、モデル更新を中止しました。");
        }
    }

    private void RunPythonTraining(
        string projectRoot,
        string inputPath,
        string outputPath,
        string modelId,
        string resumePath,
        int runSeed,
        string additionalInputDirectory,
        Stopwatch iterationStopwatch,
        TimeSpan estimatedTotalDuration)
    {
        string scriptPath = Path.Combine(projectRoot, "Training", "train.py");
        if (!File.Exists(scriptPath)) throw new FileNotFoundException("学習スクリプトがありません。", scriptPath);

        var arguments = new StringBuilder();
        arguments.Append(" -u");
        AppendArgument(arguments, scriptPath);
        AppendArgument(arguments, inputPath);
        AppendArgument(arguments, outputPath);
        AppendOption(arguments, "--epochs", epochs.ToString(CultureInfo.InvariantCulture));
        AppendOption(arguments, "--hidden-size", hiddenSize.ToString(CultureInfo.InvariantCulture));
        AppendOption(arguments, "--learning-rate", learningRate.ToString("R", CultureInfo.InvariantCulture));
        AppendOption(arguments, "--l2", l2.ToString("R", CultureInfo.InvariantCulture));
        AppendOption(arguments, "--seed", runSeed.ToString(CultureInfo.InvariantCulture));
        AppendOption(arguments, "--model-id", modelId);
        if (!string.IsNullOrEmpty(resumePath)) AppendOption(arguments, "--resume-from", resumePath);
        if (!string.IsNullOrEmpty(additionalInputDirectory)
            && Directory.Exists(additionalInputDirectory)
            && Directory.EnumerateFiles(additionalInputDirectory, "*.jsonl").Any())
        {
            AppendOption(
                arguments,
                "--additional-input-directory",
                additionalInputDirectory);
        }

        var output = new StringBuilder();
        var error = new StringBuilder();
        var outputLines = new ConcurrentQueue<string>();
        var errorLines = new ConcurrentQueue<string>();
        var startInfo = new ProcessStartInfo
        {
            FileName = ResolvePythonExecutable(pythonExecutable),
            Arguments = arguments.ToString(),
            WorkingDirectory = projectRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using (var process = new Process { StartInfo = startInfo })
        {
            process.OutputDataReceived += (_, eventArgs) =>
            {
                if (eventArgs.Data != null) outputLines.Enqueue(eventArgs.Data);
            };
            process.ErrorDataReceived += (_, eventArgs) =>
            {
                if (eventArgs.Data != null) errorLines.Enqueue(eventArgs.Data);
            };
            if (!process.Start()) throw new InvalidOperationException("Pythonを開始できませんでした。");
            var stopwatch = Stopwatch.StartNew();
            int completedEpochs = 0;
            int totalEpochs = epochs;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            while (!process.WaitForExit(250))
            {
                DrainTrainingOutput(outputLines, output, ref completedEpochs, ref totalEpochs);
                DrainOutput(errorLines, error);
                DisplayTrainingProgress(
                    completedEpochs,
                    totalEpochs,
                    stopwatch.Elapsed,
                    iterationStopwatch.Elapsed,
                    estimatedTotalDuration);
            }
            process.WaitForExit();
            DrainTrainingOutput(outputLines, output, ref completedEpochs, ref totalEpochs);
            DrainOutput(errorLines, error);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Python学習が終了コード{process.ExitCode}で失敗しました。\n{error}\n{output}");
            }
        }
        Debug.Log($"Python学習ログ:\n{output}");
    }

    private static void DrainTrainingOutput(
        ConcurrentQueue<string> lines,
        StringBuilder destination,
        ref int completedEpochs,
        ref int totalEpochs)
    {
        while (lines.TryDequeue(out string line))
        {
            destination.AppendLine(line);
            if (TryParseEpochProgress(line, out int completed, out int total))
            {
                completedEpochs = completed;
                totalEpochs = total;
            }
        }
    }

    private static void DrainOutput(ConcurrentQueue<string> lines, StringBuilder destination)
    {
        while (lines.TryDequeue(out string line)) destination.AppendLine(line);
    }

    private static bool TryParseEpochProgress(string line, out int completed, out int total)
    {
        completed = 0;
        total = 0;
        string[] parts = line.Split(' ');
        return parts.Length == 4
            && string.Equals(parts[0], "PROGRESS", StringComparison.Ordinal)
            && string.Equals(parts[1], "epoch", StringComparison.Ordinal)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out completed)
            && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out total)
            && completed >= 0
            && total > 0
            && completed <= total;
    }

    private static void DisplayTrainingProgress(
        int completed,
        int total,
        TimeSpan elapsed,
        TimeSpan totalElapsed,
        TimeSpan estimatedTotalDuration)
    {
        float fraction = total > 0 ? Mathf.Clamp01((float)completed / total) : 0f;
        float progress = Mathf.Lerp(0.45f, 0.68f, fraction);
        string elapsedText = FormatDuration(elapsed);
        string message;
        if (completed <= 0)
        {
            message = $"候補モデルを準備しています...（経過 {elapsedText}）";
        }
        else if (completed >= total)
        {
            message = $"候補モデルを最終確認しています...（{completed}/{total} epoch、経過 {elapsedText}）";
        }
        else
        {
            double remainingSeconds = elapsed.TotalSeconds * (total - completed) / completed;
            string remainingText = FormatDuration(TimeSpan.FromSeconds(remainingSeconds));
            message = $"候補モデルを学習しています... {completed}/{total} epoch"
                + $"（経過 {elapsedText}、残り目安 {remainingText}）";
        }

        TimeSpan overallRemaining = estimatedTotalDuration - totalElapsed;
        if (overallRemaining > TimeSpan.Zero)
        {
            message += $" 全体残り目安 {FormatApproximateDuration(overallRemaining)}";
        }

        EditorUtility.DisplayProgressBar("反復学習", message, progress);
    }

    private LearningTimeEstimate GetCachedTimeEstimate()
    {
        int settingsHash = CalculateEstimateSettingsHash();
        double now = EditorApplication.timeSinceStartup;
        if (cachedTimeEstimate.Duration > TimeSpan.Zero
            && settingsHash == estimateSettingsHash
            && now < nextEstimateRefreshTime)
        {
            return cachedTimeEstimate;
        }

        string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string artifactsDirectory = Path.Combine(projectRoot, "TrainingArtifacts");
        cachedTimeEstimate = EstimateLearningTime(artifactsDirectory);
        estimateSettingsHash = settingsHash;
        nextEstimateRefreshTime = now + EstimateRefreshSeconds;
        return cachedTimeEstimate;
    }

    private int CalculateEstimateSettingsHash()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + selfPlayGames;
            hash = (hash * 31) + evaluationGames;
            hash = (hash * 31) + iterationCount;
            hash = (hash * 31) + rolloutDepth;
            hash = (hash * 31) + candidateLimit;
            hash = (hash * 31) + workerCount;
            hash = (hash * 31) + epochs;
            return hash;
        }
    }

    private LearningTimeEstimate EstimateLearningTime(string artifactsDirectory)
    {
        var history = new List<HistoricalLearningRun>();
        if (Directory.Exists(artifactsDirectory))
        {
            foreach (string reportPath in Directory
                .EnumerateFiles(artifactsDirectory, "report.json", SearchOption.AllDirectories)
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
            {
                if (history.Count >= EstimateHistoryLimit) break;
                if (TryReadHistoricalLearningRun(reportPath, out HistoricalLearningRun run))
                {
                    history.Add(run);
                }
            }
        }

        if (history.Count == 0)
        {
            return new LearningTimeEstimate(EstimateWithoutHistory(), 0);
        }

        var candidates = history
            .Select(run => new
            {
                Run = run,
                Distance = CalculateSettingsDistance(run),
            })
            .OrderBy(item => item.Distance)
            .Take(Math.Min(5, history.Count))
            .ToList();

        double weightedSeconds = 0d;
        double totalWeight = 0d;
        foreach (var candidate in candidates)
        {
            double weight = 1d / (0.25d + candidate.Distance);
            double scale = CalculateDurationScale(candidate.Run);
            weightedSeconds += candidate.Run.Duration.TotalSeconds * scale * weight;
            totalWeight += weight;
        }

        double estimatedSeconds = totalWeight > 0d
            ? weightedSeconds / totalWeight
            : EstimateWithoutHistory().TotalSeconds;
        estimatedSeconds = Math.Max(5d * 60d, Math.Min(7d * 24d * 60d * 60d, estimatedSeconds));
        return new LearningTimeEstimate(TimeSpan.FromSeconds(estimatedSeconds), candidates.Count);
    }

    private bool TryReadHistoricalLearningRun(string reportPath, out HistoricalLearningRun run)
    {
        run = default;
        PreviousIterationReport report;
        try
        {
            report = JsonUtility.FromJson<PreviousIterationReport>(
                File.ReadAllText(reportPath, Encoding.UTF8));
        }
        catch (Exception)
        {
            return false;
        }

        if (report == null
            || !string.Equals(
                report.trainingSchemeVersion,
                TrainingSchemeVersion,
                StringComparison.Ordinal)
            || report.selfPlayGameCount <= 0
            || report.evaluationGameCount <= 0
            || report.epochs <= 0)
        {
            return false;
        }

        TimeSpan duration;
        if (report.durationSeconds > 0d)
        {
            duration = TimeSpan.FromSeconds(report.durationSeconds);
        }
        else if (!TryGetDurationFromIterationName(reportPath, report.createdUtc, out duration))
        {
            return false;
        }

        if (duration < TimeSpan.FromMinutes(2d) || duration > TimeSpan.FromDays(7d))
        {
            return false;
        }

        run = new HistoricalLearningRun(
            duration,
            report.selfPlayGameCount,
            report.evaluationGameCount,
            Math.Max(1, report.mctsIterations),
            Math.Max(0, report.rolloutDepth),
            Math.Max(1, report.candidateLimit),
            Math.Max(1, report.workerCount),
            report.epochs);
        return true;
    }

    private static bool TryGetDurationFromIterationName(
        string reportPath,
        string createdUtcText,
        out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        string directoryName = Path.GetFileName(Path.GetDirectoryName(reportPath));
        const string prefix = "iteration_";
        if (string.IsNullOrEmpty(directoryName)
            || !directoryName.StartsWith(prefix, StringComparison.Ordinal)
            || !DateTime.TryParseExact(
                directoryName.Substring(prefix.Length),
                "yyyyMMdd_HHmmss_fff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime startedUtc)
            || !DateTime.TryParse(
                createdUtcText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTime completedUtc))
        {
            return false;
        }

        duration = completedUtc.ToUniversalTime() - startedUtc;
        return duration > TimeSpan.Zero;
    }

    private double CalculateSettingsDistance(HistoricalLearningRun run)
    {
        return RatioDistance(selfPlayGames, run.SelfPlayGames)
            + RatioDistance(evaluationGames, run.EvaluationGames)
            + (0.75d * RatioDistance(epochs, run.Epochs))
            + (0.5d * RatioDistance(workerCount, run.WorkerCount))
            + (0.5d * RatioDistance(iterationCount, run.IterationCount))
            + (0.25d * RatioDistance(rolloutDepth + 1, run.RolloutDepth + 1))
            + (0.25d * RatioDistance(candidateLimit, run.CandidateLimit));
    }

    private double CalculateDurationScale(HistoricalLearningRun run)
    {
        double gameRatio = (selfPlayGames + evaluationGames)
            / (double)(run.SelfPlayGames + run.EvaluationGames);
        gameRatio *= Math.Sqrt(run.WorkerCount / (double)Math.Max(1, workerCount));
        gameRatio *= iterationCount / (double)run.IterationCount;
        gameRatio *= Math.Sqrt((rolloutDepth + 1d) / (run.RolloutDepth + 1d));
        gameRatio *= Math.Sqrt(candidateLimit / (double)run.CandidateLimit);

        double trainingRatio = epochs / (double)run.Epochs;
        trainingRatio *= Math.Sqrt(selfPlayGames / (double)run.SelfPlayGames);
        return Math.Max(0.1d, (gameRatio * 0.45d) + (trainingRatio * 0.55d));
    }

    private TimeSpan EstimateWithoutHistory()
    {
        double gameRatio = (selfPlayGames + evaluationGames) / 140d;
        gameRatio *= Math.Sqrt(31d / Math.Max(1, workerCount));
        gameRatio *= iterationCount / 64d;
        gameRatio *= Math.Sqrt((rolloutDepth + 1d) / 4d);
        gameRatio *= Math.Sqrt(candidateLimit / 16d);
        // 左右反転で学習サンプルが従来の2倍になる分を、実績がない場合の目安へ反映します。
        double trainingRatio = 2d * (epochs / 30d) * Math.Sqrt(selfPlayGames / 100d);
        return TimeSpan.FromMinutes(Math.Max(5d, (30d * gameRatio) + (30d * trainingRatio)));
    }

    private static double RatioDistance(double left, double right)
    {
        return Math.Abs(Math.Log(Math.Max(0.0001d, left) / Math.Max(0.0001d, right)));
    }

    private static string BuildEstimateMessage(LearningTimeEstimate estimate)
    {
        TimeSpan minimum = TimeSpan.FromSeconds(estimate.Duration.TotalSeconds * 0.7d);
        TimeSpan maximum = TimeSpan.FromSeconds(estimate.Duration.TotalSeconds * 1.5d);
        string source = estimate.HistoryCount > 0
            ? $"過去の近い設定{estimate.HistoryCount}件から算出"
            : "過去の記録がないため標準設定から算出";
        return $"完了までの目安: 約{FormatApproximateDuration(estimate.Duration)}"
            + $"（{FormatApproximateDuration(minimum)}～{FormatApproximateDuration(maximum)}）\n"
            + $"{source}。PCの負荷や対局の長さによって前後します。";
    }

    private static string BuildProgressMessage(
        string stageMessage,
        TimeSpan elapsed,
        TimeSpan estimatedTotalDuration)
    {
        TimeSpan remaining = estimatedTotalDuration - elapsed;
        return remaining > TimeSpan.Zero
            ? $"{stageMessage} 全体の残り目安 {FormatApproximateDuration(remaining)}"
            : $"{stageMessage} 目安時間を超えて処理中です";
    }

    private static string FormatApproximateDuration(TimeSpan duration)
    {
        double totalMinutes = Math.Max(1d, duration.TotalMinutes);
        if (totalMinutes < 60d)
        {
            int roundedMinutes = Math.Max(1, (int)(Math.Round(totalMinutes / 5d) * 5d));
            return $"{roundedMinutes}分";
        }

        if (totalMinutes < 24d * 60d)
        {
            int roundedMinutes = Math.Max(60, (int)(Math.Round(totalMinutes / 15d) * 15d));
            int hours = roundedMinutes / 60;
            int minutes = roundedMinutes % 60;
            return minutes == 0 ? $"{hours}時間" : $"{hours}時間{minutes}分";
        }

        double days = Math.Round(duration.TotalDays * 2d) / 2d;
        return $"{days:0.#}日";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1d)
        {
            return $"{(int)duration.TotalHours}時間{duration.Minutes}分";
        }
        if (duration.TotalMinutes >= 1d)
        {
            return $"{(int)duration.TotalMinutes}分{duration.Seconds}秒";
        }
        return $"{Math.Max(1, duration.Seconds)}秒";
    }

    private static string ResolvePythonExecutable(string configuredExecutable)
    {
        bool isDefaultWindowsCommand = Application.platform == RuntimePlatform.WindowsEditor
            && (string.Equals(configuredExecutable, "python", StringComparison.OrdinalIgnoreCase)
                || string.Equals(configuredExecutable, "python.exe", StringComparison.OrdinalIgnoreCase));
        return isDefaultWindowsCommand ? FindDefaultPythonExecutable() : configuredExecutable;
    }

    private static string FindDefaultPythonExecutable()
    {
        if (Application.platform != RuntimePlatform.WindowsEditor) return "python3";

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pythonInstallRoot = Path.Combine(localAppData, "Programs", "Python");
        if (!Directory.Exists(pythonInstallRoot)) return "python";

        try
        {
            string installedPython = Directory
                .EnumerateDirectories(pythonInstallRoot, "Python*")
                .OrderByDescending(GetPythonDirectoryVersion)
                .Select(directory => Path.Combine(directory, "python.exe"))
                .FirstOrDefault(File.Exists);
            return string.IsNullOrEmpty(installedPython) ? "python" : installedPython;
        }
        catch (IOException)
        {
            return "python";
        }
        catch (UnauthorizedAccessException)
        {
            return "python";
        }
    }

    private static int GetPythonDirectoryVersion(string directory)
    {
        string directoryName = Path.GetFileName(directory);
        const string prefix = "Python";
        if (directoryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(directoryName.Substring(prefix.Length), out int version))
        {
            return version;
        }

        return 0;
    }

    private static PolicyValueModel LoadVerifiedModel(string path)
    {
        PolicyValueModel model = PolicyValueModel.Load(path);
        if (!model.VerifyEmbeddedPrediction(1e-9, out string message))
        {
            throw new InvalidDataException($"モデル照合に失敗しました: {message}");
        }
        return model;
    }

    private static int ReserveRunSeed(
        string progressStatePath,
        string artifactsDirectory,
        int configuredFirstSeed,
        int selfPlayGameCount,
        int evaluationGameCount)
    {
        IterativeLearningState state = null;
        if (File.Exists(progressStatePath))
        {
            state = JsonUtility.FromJson<IterativeLearningState>(
                File.ReadAllText(progressStatePath, Encoding.UTF8));
            if (state == null || state.formatVersion != 1)
            {
                throw new InvalidDataException("反復学習の進行状態ファイルが不正です。");
            }
        }

        int runSeed;
        int completedIterations;
        if (state != null && state.seedBase == configuredFirstSeed)
        {
            runSeed = state.nextSeed;
            completedIterations = state.completedIterations;
        }
        else if (state == null && TryFindNextSeedFromLatestReport(
            artifactsDirectory,
            configuredFirstSeed,
            out int migratedSeed))
        {
            runSeed = migratedSeed;
            completedIterations = 0;
        }
        else
        {
            runSeed = configuredFirstSeed;
            completedIterations = 0;
        }

        int seedStep = Math.Max(1, selfPlayGameCount + evaluationGameCount);
        var nextState = new IterativeLearningState
        {
            formatVersion = 1,
            seedBase = configuredFirstSeed,
            nextSeed = unchecked(runSeed + seedStep),
            completedIterations = completedIterations + 1,
        };
        WriteJsonAtomically(progressStatePath, JsonUtility.ToJson(nextState, true) + Environment.NewLine);
        return runSeed;
    }

    private static bool TryFindNextSeedFromLatestReport(
        string artifactsDirectory,
        int configuredFirstSeed,
        out int nextSeed)
    {
        nextSeed = configuredFirstSeed;
        if (!Directory.Exists(artifactsDirectory)) return false;

        foreach (string reportPath in Directory
            .EnumerateFiles(artifactsDirectory, "report.json", SearchOption.AllDirectories)
            .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
        {
            PreviousIterationReport report;
            try
            {
                report = JsonUtility.FromJson<PreviousIterationReport>(
                    File.ReadAllText(reportPath, Encoding.UTF8));
            }
            catch (Exception)
            {
                continue;
            }

            if (report == null) continue;
            bool sameSeedSequence = report.seedBase == configuredFirstSeed
                || (report.seedBase == 0 && report.firstSeed == configuredFirstSeed);
            if (!sameSeedSequence) continue;

            int seedStep = Math.Max(1, report.selfPlayGameCount + report.evaluationGameCount);
            nextSeed = unchecked(report.firstSeed + seedStep);
            return true;
        }

        return false;
    }

    private static bool TryRestoreLatestCandidateAsCheckpoint(
        string artifactsDirectory,
        string trainingCheckpointPath)
    {
        if (!Directory.Exists(artifactsDirectory)) return false;

        foreach (string reportPath in Directory
            .EnumerateFiles(artifactsDirectory, "report.json", SearchOption.AllDirectories)
            .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string candidatePath = Path.Combine(Path.GetDirectoryName(reportPath), "candidate.json");
            if (!File.Exists(candidatePath)) continue;

            try
            {
                PreviousIterationReport report = JsonUtility.FromJson<PreviousIterationReport>(
                    File.ReadAllText(reportPath, Encoding.UTF8));
                if (report == null
                    || !string.Equals(
                        report.trainingSchemeVersion,
                        TrainingSchemeVersion,
                        StringComparison.Ordinal)
                    || report.evaluationGameCount <= 0
                    || report.failureCount != 0
                    || report.candidateWinRate < MinimumCheckpointWinRate)
                {
                    continue;
                }

                LoadVerifiedModel(candidatePath);
                ReplaceWithCopy(candidatePath, trainingCheckpointPath);
                WriteCheckpointScheme(trainingCheckpointPath);
                Debug.Log($"基準を満たす最新の候補モデルを学習途中モデルとして引き継ぎました: {candidatePath}");
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"候補モデルを引き継げませんでした: {candidatePath}\n{exception.Message}");
            }
        }

        return false;
    }

    private static bool IsCompatibleTrainingCheckpoint(string checkpointPath)
    {
        if (!File.Exists(checkpointPath))
        {
            return false;
        }

        string schemePath = GetCheckpointSchemePath(checkpointPath);
        if (!File.Exists(schemePath))
        {
            return false;
        }

        try
        {
            return string.Equals(
                File.ReadAllText(schemePath, Encoding.UTF8).Trim(),
                TrainingSchemeVersion,
                StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void WriteCheckpointScheme(string checkpointPath)
    {
        WriteJsonAtomically(
            GetCheckpointSchemePath(checkpointPath),
            TrainingSchemeVersion + Environment.NewLine);
    }

    private static string GetCheckpointSchemePath(string checkpointPath)
    {
        return checkpointPath + ".scheme";
    }

    private static void ReplaceWithCopy(string sourcePath, string destinationPath)
    {
        string destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destinationDirectory)) Directory.CreateDirectory(destinationDirectory);

        string temporaryPath = destinationPath + ".new";
        File.Copy(sourcePath, temporaryPath, true);
        ReplaceTemporaryFile(temporaryPath, destinationPath);
    }

    private static void WriteJsonAtomically(string path, string contents)
    {
        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string temporaryPath = path + ".new";
        File.WriteAllText(temporaryPath, contents, Encoding.UTF8);
        ReplaceTemporaryFile(temporaryPath, path);
    }

    private static void ReplaceTemporaryFile(string temporaryPath, string destinationPath)
    {
        if (!File.Exists(destinationPath))
        {
            File.Move(temporaryPath, destinationPath);
            return;
        }

        IOException replaceException = null;
        const int replaceAttemptCount = 5;
        for (int attempt = 1; attempt <= replaceAttemptCount; attempt++)
        {
            try
            {
                File.Replace(temporaryPath, destinationPath, null);
                return;
            }
            catch (IOException exception)
            {
                replaceException = exception;
                if (attempt < replaceAttemptCount) System.Threading.Thread.Sleep(200);
            }
        }

        try
        {
            // 一部のWindows環境ではFile.Replaceだけが一時的に失敗するため、
            // 元ファイルを残したまま上書きコピーへ切り替えます。
            File.Copy(temporaryPath, destinationPath, true);
            File.Delete(temporaryPath);
        }
        catch (Exception fallbackException)
        {
            throw new IOException(
                $"モデルファイルを更新できませんでした: {destinationPath}",
                new AggregateException(replaceException, fallbackException));
        }
    }

    private static string ResolveProjectPath(string projectRoot, string path, string targetName)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException($"{targetName}の保存先を指定してください。");
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(projectRoot, path));
    }

    private static void AppendOption(StringBuilder builder, string name, string value)
    {
        builder.Append(' ').Append(name);
        AppendArgument(builder, value);
    }

    private static void AppendArgument(StringBuilder builder, string value)
    {
        builder.Append(' ').Append('"').Append(value.Replace("\"", "\\\"")).Append('"');
    }

    [Serializable]
    private sealed class IterativeLearningState
    {
        public int formatVersion;
        public int seedBase;
        public int nextSeed;
        public int completedIterations;
    }

    [Serializable]
    private sealed class PreviousIterationReport
    {
        public string trainingSchemeVersion = string.Empty;
        public string createdUtc = string.Empty;
        public double durationSeconds = 0d;
        public int seedBase = 0;
        public int firstSeed = 0;
        public int selfPlayGameCount = 0;
        public int evaluationGameCount = 0;
        public int failureCount = 0;
        public double candidateWinRate = 0d;
        public int epochs = 0;
        public int mctsIterations = 0;
        public int rolloutDepth = 0;
        public int candidateLimit = 0;
        public int workerCount = 0;
    }

    [Serializable]
    private sealed class IterativeLearningReport
    {
        public string trainingSchemeVersion;
        public string arrivalEvaluationVersion;
        public string startedUtc;
        public string createdUtc;
        public double durationSeconds;
        public double selfPlaySeconds;
        public double trainingSeconds;
        public double evaluationSeconds;
        public string candidateModelId;
        public string incumbentModelId;
        public string selfPlayModelId;
        public string resumedFrom;
        public string migratedFrom;
        public string candidatePath;
        public string championPath;
        public string trainingCheckpointPath;
        public bool trainingCheckpointUpdated;
        public double checkpointMinimumWinRate;
        public int selfPlayGameCount;
        public int selfPlayFourPassCount;
        public int selfPlayMoveCount;
        public int selfPlayPassMoveCount;
        public double selfPlayPassMoveRate;
        public int trainingSampleCount;
        public int epochs;
        public int hiddenSize;
        public float learningRate;
        public float l2;
        public int evaluationGameCount;
        public int evaluationOpeningSamplingMoveCount;
        public int candidateWins;
        public int incumbentWins;
        public int failureCount;
        public double candidateWinRate;
        public double minimumWinRate;
        public bool accepted;
        public int seedBase;
        public int firstSeed;
        public int mctsIterations;
        public int rolloutDepth;
        public int candidateLimit;
        public int workerCount;
    }

    private readonly struct LearningTimeEstimate
    {
        public TimeSpan Duration { get; }
        public int HistoryCount { get; }

        public LearningTimeEstimate(TimeSpan duration, int historyCount)
        {
            Duration = duration;
            HistoryCount = historyCount;
        }
    }

    private readonly struct HistoricalLearningRun
    {
        public TimeSpan Duration { get; }
        public int SelfPlayGames { get; }
        public int EvaluationGames { get; }
        public int IterationCount { get; }
        public int RolloutDepth { get; }
        public int CandidateLimit { get; }
        public int WorkerCount { get; }
        public int Epochs { get; }

        public HistoricalLearningRun(
            TimeSpan duration,
            int selfPlayGames,
            int evaluationGames,
            int iterationCount,
            int rolloutDepth,
            int candidateLimit,
            int workerCount,
            int epochs)
        {
            Duration = duration;
            SelfPlayGames = selfPlayGames;
            EvaluationGames = evaluationGames;
            IterationCount = iterationCount;
            RolloutDepth = rolloutDepth;
            CandidateLimit = candidateLimit;
            WorkerCount = workerCount;
            Epochs = epochs;
        }
    }

    private sealed class EditorFontSizeScope : IDisposable
    {
        private readonly List<GUIStyle> styles = new List<GUIStyle>();
        private readonly List<int> originalFontSizes = new List<int>();

        public EditorFontSizeScope(int fontSize)
        {
            AddStyle(EditorStyles.label, fontSize);
            AddStyle(EditorStyles.boldLabel, fontSize);
            AddStyle(EditorStyles.textField, fontSize);
            AddStyle(EditorStyles.numberField, fontSize);
            AddStyle(EditorStyles.toggle, fontSize);
            AddStyle(EditorStyles.helpBox, fontSize);
            AddStyle(EditorStyles.popup, fontSize);
            AddStyle(EditorStyles.foldout, fontSize);
            AddStyle(GUI.skin.label, fontSize);
            AddStyle(GUI.skin.textField, fontSize);
            AddStyle(GUI.skin.button, fontSize);
            AddStyle(GUI.skin.toggle, fontSize);
            AddStyle(GUI.skin.box, fontSize);
        }

        public void Dispose()
        {
            for (int i = 0; i < styles.Count; i++)
            {
                styles[i].fontSize = originalFontSizes[i];
            }
        }

        private void AddStyle(GUIStyle style, int fontSize)
        {
            if (style == null || styles.Any(existing => ReferenceEquals(existing, style)))
            {
                return;
            }

            styles.Add(style);
            originalFontSizes.Add(style.fontSize);
            style.fontSize = fontSize;
        }
    }
}
