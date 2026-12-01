using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Goryujin.GameCore;
using UnityEditor;
using UnityEngine;

namespace Goryujin.AI.OpeningSuite
{
    public static class NormalModelOpeningSuiteEvaluation
    {
        public const int IterationCount = 64;
        public const int RolloutDepth = 0;
        public const int CandidateLimit = 12;
        public const int DefaultWorkerCount = 4;
        public const int MaximumWorkerCount = 20;

        public const string NewModelId = "policy-value-20261123_095119_171";
        public const string OldModelId = "policy-value-20261108_141751_482";
        public const string NewModelSha256 =
            "934584573B863B367D14BFA6231362CA77003630255A036139C668240005502E";
        public const string OldModelSha256 =
            "34EA949BB803C58CB12C0A75242F39AC131BBF57378604D3CD2FC9FF6776D2B7";

        private const string NewAgentId = "normal-new-policy-value-20261123_095119_171";
        private const string OldAgentId = "normal-old-policy-value-20261108_141751_482";
        private const string NewModelRelativePath = "Assets/Resources/AI/policy_value_model.json";
        private const string OldModelRelativePath =
            "TrainingArtifacts/DeploymentBackups/Normal_Before_PC-A_50_20261124_164406/policy_value_model.json";

        private static readonly string[] ProtectedRelativePaths =
        {
            NewModelRelativePath,
            OldModelRelativePath,
            "TrainingArtifacts/champion.json",
            "Assets/Resources/AI/human_policy_model.json",
            "Assets/Resources/AI/human_policy_model.json.meta",
            "Assets/Editor/AI/NormalModelStrengthEvaluation.cs",
            "Docs/NormalModelComparisonStage3B1_Design_20261125.md",
            "TrainingArtifacts/symmetric_training_checkpoint.json",
            "TrainingArtifacts/symmetric_training_checkpoint.json.scheme",
            "TrainingArtifacts/iteration_state.json",
            "TrainingArtifacts/NormalModelEvaluation/run_20261125_064430_160/REPORT.md",
            "TrainingArtifacts/NormalModelEvaluation/run_20261125_064430_160/summary.json",
            "TrainingArtifacts/NormalModelEvaluation/run_20261125_064430_160/evaluation_games.jsonl",
        };

        [MenuItem("五竜陣/AI/オープニングスイート/固定24局面を生成")]
        public static void GenerateSuiteFromMenu()
        {
            GenerateSuiteFromCommandLine();
        }

        public static void GenerateSuiteFromCommandLine()
        {
            string root = ProjectRoot();
            string relative = GetCommandLineValue("-openingSuitePath")
                ?? OpeningSuiteDefinition.DefaultSuiteRelativePath;
            string path = Path.GetFullPath(Path.Combine(root, relative));
            OpeningSuiteGenerationResult result = OpeningSuiteGenerator.Generate();
            string hash = OpeningSuiteGenerator.SaveArtifacts(path, result);
            UnityEngine.Debug.Log("固定24局面を生成しました。SHA-256=" + hash + "\n" + path);
        }

        public static void ValidateSuiteFromCommandLine()
        {
            string root = ProjectRoot();
            string relative = GetCommandLineValue("-openingSuitePath")
                ?? OpeningSuiteDefinition.DefaultSuiteRelativePath;
            string path = Path.GetFullPath(Path.Combine(root, relative));
            OpeningSuiteManifest stored = OpeningSuiteStorage.Load(path, true);
            OpeningSuiteStateReplayer.ValidateManifest(stored);
            OpeningSuiteGenerationResult regenerated = OpeningSuiteGenerator.Generate();
            string regeneratedText = OpeningSuiteStorage.Serialize(regenerated.Manifest);
            string regeneratedHash = OpeningSuiteStorage.ComputeTextSha256(regeneratedText);
            string storedHash = OpeningSuiteStorage.ComputeFileSha256(path);
            if (!string.Equals(storedHash, regeneratedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "同じ生成条件から同じスイートを再生成できません: "
                    + storedHash + " != " + regeneratedHash);
            }
            UnityEngine.Debug.Log("オープニングスイート再現性検証PASS: " + storedHash);
        }

        public static void RunSmokeFromCommandLine()
        {
            int count = ParseIntArgument("-openingSmokeCount", 2);
            if (count < 1 || count > 2)
            {
                throw new ArgumentOutOfRangeException(
                    "-openingSmokeCount",
                    "動作確認は1～2局面（2～4局）に制限されています。");
            }
            RunEvaluation(count, true);
        }

        public static void RunFullFromCommandLine()
        {
            RunEvaluation(OpeningSuiteDefinition.OpeningCount, false);
        }

        public static MctsAgent CreateNormalAgent(IPolicyValueEvaluator evaluator, string id)
        {
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            return new MctsAgent(
                iterationCount: IterationCount,
                rolloutDepth: RolloutDepth,
                candidateLimit: CandidateLimit,
                id: id,
                evaluator: evaluator,
                allowVoluntaryPass: true,
                rootVisitSamplingMoveCount: 0,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
        }

        private static void RunEvaluation(int openingCount, bool smoke)
        {
            string root = ProjectRoot();
            string suiteRelative = GetCommandLineValue("-openingSuitePath")
                ?? OpeningSuiteDefinition.DefaultSuiteRelativePath;
            string suitePath = Path.GetFullPath(Path.Combine(root, suiteRelative));
            string outputRelative = GetCommandLineValue("-openingEvaluationOutput")
                ?? "TrainingArtifacts/NormalModelOpeningSuite/"
                   + (smoke ? "smoke_" : "run_") + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string outputDirectory = Path.GetFullPath(Path.Combine(root, outputRelative));
            int requestedWorkerCount = ParseIntArgument("-openingWorkerCount", DefaultWorkerCount);
            if (requestedWorkerCount < 1 || requestedWorkerCount > MaximumWorkerCount)
            {
                throw new ArgumentOutOfRangeException(
                    "-openingWorkerCount",
                    "並列数は1～20で指定してください。");
            }
            PrepareEmptyOutputDirectory(outputDirectory);
            OpeningSuiteStorage.WriteUtf8(
                Path.Combine(outputDirectory, "RUNNING.txt"),
                "startedUtc=" + DateTime.UtcNow.ToString("O") + "\n"
                + "mode=" + (smoke ? "smoke" : "full") + "\n");

            try
            {
                Dictionary<string, string> hashesBefore = CaptureProtectedHashes(root);
                WriteHashes(Path.Combine(outputDirectory, "protected_hashes_before.txt"), hashesBefore);
                OpeningSuiteManifest suite = OpeningSuiteStorage.Load(suitePath, true);
                OpeningSuiteStateReplayer.ValidateManifest(suite);
                string suiteHash = OpeningSuiteStorage.ComputeFileSha256(suitePath);
                OpeningSuiteEntry[] openings = suite.openings.Take(openingCount).ToArray();

                string newPath = Path.Combine(root, NewModelRelativePath);
                string oldPath = Path.Combine(root, OldModelRelativePath);
                RequireHash(newPath, NewModelSha256, "新Normal");
                RequireHash(oldPath, OldModelSha256, "旧Normal");
                PolicyValueModel newModel = PolicyValueModel.Load(newPath);
                PolicyValueModel oldModel = PolicyValueModel.Load(oldPath);
                if (newModel.Id != NewModelId || oldModel.Id != OldModelId)
                {
                    throw new InvalidOperationException(
                        "モデルIDが指定と一致しません: " + newModel.Id + " / " + oldModel.Id);
                }

                int gameCount = openings.Length * 2;
                var games = new OpeningEvaluationGame[gameCount];
                int completed = 0;
                ProcessMemorySnapshot memoryStart = CaptureProcessMemory();
                var totalWatch = Stopwatch.StartNew();
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(requestedWorkerCount, gameCount),
                };
                Parallel.For(0, gameCount, options, gameIndex =>
                {
                    int openingIndex = gameIndex / 2;
                    bool newIsPlayer1 = (gameIndex & 1) == 0;
                    OpeningSuiteEntry opening = openings[openingIndex];
                    MctsAgent newAgent = CreateNormalAgent(newModel, NewAgentId);
                    MctsAgent oldAgent = CreateNormalAgent(oldModel, OldAgentId);
                    var runner = new OpeningSuiteMatchRunner();
                    var watch = Stopwatch.StartNew();
                    SelfPlayMatchRecord match = runner.RunMatch(
                        opening,
                        newIsPlayer1 ? newAgent : oldAgent,
                        newIsPlayer1 ? oldAgent : newAgent,
                        opening.matchSeed);
                    watch.Stop();
                    games[gameIndex] = new OpeningEvaluationGame(
                        opening,
                        newIsPlayer1,
                        match,
                        watch.Elapsed.TotalSeconds);
                    int progress = Interlocked.Increment(ref completed);
                    Console.WriteLine(
                        "OPENING_EVAL_PROGRESS " + progress + "/" + gameCount
                        + " opening=" + opening.openingId
                        + " newSeat=" + (newIsPlayer1 ? "player1" : "player2")
                        + " seconds=" + watch.Elapsed.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)
                        + " valid=" + match.IsValid);
                });
                totalWatch.Stop();

                var series = new SelfPlaySeriesResult(games.Select(game => game.Match));
                SaveJsonlAtomically(
                    Path.Combine(outputDirectory, "evaluation_games.jsonl"),
                    series);
                OpeningEvaluationSummary summary = OpeningSuiteStatistics.Build(games, NewAgentId);
                WriteGameTimings(Path.Combine(outputDirectory, "game_timings.csv"), games);
                WritePairResults(Path.Combine(outputDirectory, "opening_pair_results.csv"), summary.pairs);
                OpeningSuiteStorage.WriteUtf8(
                    Path.Combine(outputDirectory, "summary.json"),
                    JsonUtility.ToJson(summary, true) + "\n");
                WriteEvaluationReport(
                    Path.Combine(outputDirectory, "REPORT.md"),
                    smoke,
                    suiteHash,
                    summary,
                    totalWatch.Elapsed.TotalSeconds);
                WriteRerunCommand(
                    Path.Combine(outputDirectory, "rerun_command.txt"),
                    root,
                    suiteRelative,
                    outputRelative,
                    smoke,
                    openingCount,
                    requestedWorkerCount);
                WriteEvaluationManifest(
                    Path.Combine(outputDirectory, "evaluation_manifest.txt"),
                    smoke,
                    suiteHash,
                    openingCount,
                    gameCount,
                    requestedWorkerCount);
                ProcessMemorySnapshot memoryEnd = CaptureProcessMemory();
                OpeningSuiteStorage.WriteUtf8(
                    Path.Combine(outputDirectory, "memory_usage.txt"),
                    "workingSetStartBytes=" + memoryStart.WorkingSetBytes + "\n"
                    + "workingSetEndBytes=" + memoryEnd.WorkingSetBytes + "\n"
                    + "peakWorkingSetBytes=" + memoryEnd.PeakWorkingSetBytes + "\n");

                Dictionary<string, string> hashesAfter = CaptureProtectedHashes(root);
                WriteHashes(Path.Combine(outputDirectory, "protected_hashes_after.txt"), hashesAfter);
                List<string> changed = ProtectedRelativePaths
                    .Where(path => hashesBefore[path] != hashesAfter[path])
                    .ToList();
                if (changed.Count > 0)
                {
                    throw new InvalidOperationException(
                        "評価中に保護対象が変化しました: " + string.Join(", ", changed));
                }

                File.Delete(Path.Combine(outputDirectory, "RUNNING.txt"));
                OpeningSuiteStorage.WriteUtf8(
                    Path.Combine(outputDirectory, "EVALUATION_COMPLETE.txt"),
                    "completedUtc=" + DateTime.UtcNow.ToString("O") + "\n"
                    + "mode=" + (smoke ? "smoke" : "full") + "\n"
                    + "openingCount=" + openingCount + "\n"
                    + "gameCount=" + gameCount + "\n"
                    + "protectedFilesUnchanged=true\n");
                UnityEngine.Debug.Log(
                    "オープニングスイート評価完了: " + openingCount + "局面/" + gameCount
                    + "局\n" + outputDirectory);
            }
            catch (Exception exception)
            {
                OpeningSuiteStorage.WriteUtf8(
                    Path.Combine(outputDirectory, "FAILURE.txt"),
                    "failedUtc=" + DateTime.UtcNow.ToString("O") + "\n"
                    + exception + "\n");
                throw;
            }
        }

        private static void PrepareEmptyOutputDirectory(string path)
        {
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
            {
                throw new IOException("出力先が空ではありません。上書きしません: " + path);
            }
            Directory.CreateDirectory(path);
        }

        private static void SaveJsonlAtomically(string path, SelfPlaySeriesResult series)
        {
            string temporary = path + ".tmp";
            SelfPlayJsonlWriter.Save(temporary, series);
            if (File.Exists(path)) throw new IOException("既存ログを上書きしません: " + path);
            File.Move(temporary, path);
        }

        private static void WriteGameTimings(string path, IReadOnlyList<OpeningEvaluationGame> games)
        {
            var builder = new StringBuilder();
            builder.AppendLine("game,openingId,plyCount,seed,newModelSeat,elapsedSeconds,valid,winner,termination,moveCount,failure");
            for (int index = 0; index < games.Count; index++)
            {
                OpeningEvaluationGame game = games[index];
                SelfPlayMatchRecord match = game.Match;
                string winner = !match.Winner.HasValue
                    ? string.Empty
                    : (match.Winner.Value ? match.Player2AgentId : match.Player1AgentId);
                builder.Append(index + 1).Append(',')
                    .Append(game.Opening.openingId).Append(',')
                    .Append(game.Opening.plyCount).Append(',')
                    .Append(match.Seed).Append(',')
                    .Append(game.NewModelIsPlayer1 ? "player1" : "player2").Append(',')
                    .Append(OpeningSuiteStorage.Invariant(game.ElapsedSeconds)).Append(',')
                    .Append(match.IsValid ? "true" : "false").Append(',')
                    .Append(OpeningSuiteStorage.EscapeCsv(winner)).Append(',')
                    .Append(match.TerminationReason).Append(',')
                    .Append(match.Moves.Count).Append(',')
                    .Append(OpeningSuiteStorage.EscapeCsv(match.FailureMessage))
                    .AppendLine();
            }
            OpeningSuiteStorage.WriteUtf8(path, builder.ToString());
        }

        private static void WritePairResults(string path, IReadOnlyList<OpeningPairResult> pairs)
        {
            var builder = new StringBuilder();
            builder.AppendLine("openingId,plyCount,currentPlayer,newPoints,pairScore,newAsPlayer1Winner,newAsPlayer2Winner,valid");
            foreach (OpeningPairResult pair in pairs)
            {
                builder.Append(pair.openingId).Append(',')
                    .Append(pair.plyCount).Append(',')
                    .Append(pair.currentPlayer ? "player2" : "player1").Append(',')
                    .Append(OpeningSuiteStorage.Invariant(pair.newPoints)).Append(',')
                    .Append(OpeningSuiteStorage.Invariant(pair.pairScore)).Append(',')
                    .Append(pair.firstGameWinner).Append(',')
                    .Append(pair.secondGameWinner).Append(',')
                    .Append(pair.valid ? "true" : "false").AppendLine();
            }
            OpeningSuiteStorage.WriteUtf8(path, builder.ToString());
        }

        private static void WriteEvaluationReport(
            string path,
            bool smoke,
            string suiteHash,
            OpeningEvaluationSummary summary,
            double totalSeconds)
        {
            var builder = new StringBuilder();
            builder.AppendLine("# オープニングスイート評価結果")
                .AppendLine()
                .AppendLine("- 種別: " + (smoke ? "少数局動作確認" : "48局本評価"))
                .AppendLine("- スイートSHA-256: `" + suiteHash + "`")
                .AppendLine("- 局面数: " + summary.openingCount)
                .AppendLine("- 対局数: " + summary.gameCount)
                .AppendLine("- 新モデル: " + summary.newWins + "勝" + summary.newLosses + "敗" + summary.draws + "分")
                .AppendLine("- 新モデル得点率: " + summary.newScoreRate.ToString("P1", CultureInfo.InvariantCulture))
                .AppendLine("- 新2勝組/1勝1敗組/旧2勝組: "
                    + summary.newSweepPairs + "/" + summary.splitPairs + "/" + summary.oldSweepPairs)
                .AppendLine("- 異常対局: " + summary.abnormalGames)
                .AppendLine("- ペア無作為化検定（片側）p: "
                    + summary.randomizationOneSidedP.ToString("F6", CultureInfo.InvariantCulture))
                .AppendLine("- ペアBootstrap 95%区間: "
                    + summary.bootstrap95Low.ToString("P1", CultureInfo.InvariantCulture)
                    + "～" + summary.bootstrap95High.ToString("P1", CultureInfo.InvariantCulture))
                .AppendLine("- 総経過時間（秒）: " + totalSeconds.ToString("F3", CultureInfo.InvariantCulture));
            OpeningSuiteStorage.WriteUtf8(path, builder.ToString());
        }

        private static void WriteRerunCommand(
            string path,
            string root,
            string suiteRelative,
            string outputRelative,
            bool smoke,
            int openingCount,
            int workerCount)
        {
            string unity = EditorApplication.applicationPath;
            string method = smoke
                ? "Goryujin.AI.OpeningSuite.NormalModelOpeningSuiteEvaluation.RunSmokeFromCommandLine"
                : "Goryujin.AI.OpeningSuite.NormalModelOpeningSuiteEvaluation.RunFullFromCommandLine";
            string rerunOutput = outputRelative + "_rerun";
            string command = "\"" + unity + "\" -batchmode -quit -projectPath \"" + root
                + "\" -executeMethod " + method
                + " -openingSuitePath \"" + suiteRelative + "\""
                + " -openingEvaluationOutput \"" + rerunOutput + "\""
                + " -openingWorkerCount " + workerCount
                + (smoke ? " -openingSmokeCount " + openingCount : string.Empty);
            OpeningSuiteStorage.WriteUtf8(path, command + "\n");
        }

        private static void WriteEvaluationManifest(
            string path,
            bool smoke,
            string suiteHash,
            int openingCount,
            int gameCount,
            int requestedWorkerCount)
        {
            OpeningSuiteStorage.WriteUtf8(
                path,
                "mode=" + (smoke ? "smoke" : "full") + "\n"
                + "suiteId=" + OpeningSuiteDefinition.SuiteId + "\n"
                + "suiteSha256=" + suiteHash + "\n"
                + "newModelId=" + NewModelId + "\n"
                + "newModelSha256=" + NewModelSha256 + "\n"
                + "oldModelId=" + OldModelId + "\n"
                + "oldModelSha256=" + OldModelSha256 + "\n"
                + "openingCount=" + openingCount + "\n"
                + "gameCount=" + gameCount + "\n"
                + "iterationCount=" + IterationCount + "\n"
                + "rolloutDepth=" + RolloutDepth + "\n"
                + "candidateLimit=" + CandidateLimit + "\n"
                + "arrivalEvaluation=true\n"
                + "arrivalInterference=true\n"
                + "allowVoluntaryPass=true\n"
                + "rootVisitSamplingMoveCount=0\n"
                + "workerCount=" + Math.Min(requestedWorkerCount, gameCount) + "\n"
                + "maximumWorkerCount=" + MaximumWorkerCount + "\n");
        }

        private static ProcessMemorySnapshot CaptureProcessMemory()
        {
            using (Process process = Process.GetCurrentProcess())
            {
                process.Refresh();
                return new ProcessMemorySnapshot(process.WorkingSet64, process.PeakWorkingSet64);
            }
        }

        private static Dictionary<string, string> CaptureProtectedHashes(string root)
        {
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string relative in ProtectedRelativePaths)
            {
                string fullPath = Path.Combine(root, relative);
                if (!File.Exists(fullPath)) throw new FileNotFoundException("保護対象がありません。", fullPath);
                hashes[relative] = ComputeSha256(fullPath);
            }
            return hashes;
        }

        private static void WriteHashes(string path, IReadOnlyDictionary<string, string> hashes)
        {
            var builder = new StringBuilder();
            foreach (string relative in ProtectedRelativePaths)
            {
                builder.Append(hashes[relative]).Append("  ").AppendLine(relative);
            }
            OpeningSuiteStorage.WriteUtf8(path, builder.ToString());
        }

        private static void RequireHash(string path, string expected, string label)
        {
            string actual = ComputeSha256(path);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(label + " SHA-256不一致: " + actual);
            }
        }

        private static string ComputeSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
            }
        }

        private static string ProjectRoot()
        {
            return Directory.GetParent(Application.dataPath).FullName;
        }

        private static string GetCommandLineValue(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }
            return null;
        }

        private static int ParseIntArgument(string key, int defaultValue)
        {
            string value = GetCommandLineValue(key);
            if (string.IsNullOrEmpty(value)) return defaultValue;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                throw new ArgumentException(key + " が整数ではありません: " + value);
            return parsed;
        }

        private readonly struct ProcessMemorySnapshot
        {
            public long WorkingSetBytes { get; }
            public long PeakWorkingSetBytes { get; }

            public ProcessMemorySnapshot(long workingSetBytes, long peakWorkingSetBytes)
            {
                WorkingSetBytes = workingSetBytes;
                PeakWorkingSetBytes = peakWorkingSetBytes;
            }
        }
    }
}
