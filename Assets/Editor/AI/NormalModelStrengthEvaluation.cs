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
using Goryujin.AI;
using UnityEngine;

/// <summary>
/// 第50回採用Normalモデルを、反映前のNormalモデルと実運用設定で比較します。
/// Editor専用であり、ゲーム本体とモデルファイルは変更しません。
/// </summary>
public static class NormalModelStrengthEvaluation
{
    private const int PairCount = 20;
    private const int GameCount = PairCount * 2;
    private const int FirstSeed = 20261125;
    private const int IterationCount = 64;
    private const int RolloutDepth = 0;
    private const int CandidateLimit = 12;
    private const int WorkerCount = 20;
    private const double ImprovementThreshold = 0.55d;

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
        "Assets/Scripts/CpuMatchController.cs",
        "Assets/Scripts/GameCore/GameRules.cs",
        "Assets/Scripts/GameCore/GameState.cs",
        "Assets/Scripts/MdMap.cs",
        "Assets/Scripts/Board.cs",
        "TrainingArtifacts/symmetric_training_checkpoint.json",
        "TrainingArtifacts/iteration_state.json",
    };

    public static void RunFromCommandLine()
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string outputRelativePath = GetCommandLineValue("-normalEvaluationOutput")
            ?? $"TrainingArtifacts/NormalModelEvaluation/run_{DateTime.Now:yyyyMMdd_HHmmss_fff}";
        string outputDirectory = Path.GetFullPath(Path.Combine(projectRoot, outputRelativePath));
        Directory.CreateDirectory(outputDirectory);

        string newModelPath = Path.Combine(projectRoot, NewModelRelativePath);
        string oldModelPath = Path.Combine(projectRoot, OldModelRelativePath);
        Dictionary<string, string> hashesBefore = CaptureHashes(projectRoot);
        WriteHashes(Path.Combine(outputDirectory, "model_hashes_before.txt"), hashesBefore);

        PolicyValueModel newModel = PolicyValueModel.Load(newModelPath);
        PolicyValueModel oldModel = PolicyValueModel.Load(oldModelPath);
        if (!string.Equals(newModel.Id, "policy-value-20261123_095119_171", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("新NormalモデルIDが指定と一致しません: " + newModel.Id);
        }

        if (!string.Equals(oldModel.Id, "policy-value-20261108_141751_482", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("旧NormalモデルIDが指定と一致しません: " + oldModel.Id);
        }

        var matches = new SelfPlayMatchRecord[GameCount];
        var elapsedSeconds = new double[GameCount];
        int completedProgress = 0;
        var totalStopwatch = Stopwatch.StartNew();
        var options = new ParallelOptions { MaxDegreeOfParallelism = WorkerCount };

        Parallel.For(0, GameCount, options, gameIndex =>
        {
            int pairIndex = gameIndex / 2;
            int seed = unchecked(FirstSeed + pairIndex);
            bool newModelIsPlayer1 = (gameIndex & 1) == 0;
            MctsAgent newAgent = CreateAgent(newModel, NewAgentId);
            MctsAgent oldAgent = CreateAgent(oldModel, OldAgentId);
            var runner = new SelfPlayRunner();
            var gameStopwatch = Stopwatch.StartNew();
            matches[gameIndex] = runner.RunMatch(
                newModelIsPlayer1 ? newAgent : oldAgent,
                newModelIsPlayer1 ? oldAgent : newAgent,
                seed);
            gameStopwatch.Stop();
            elapsedSeconds[gameIndex] = gameStopwatch.Elapsed.TotalSeconds;

            int progress = Interlocked.Increment(ref completedProgress);
            Console.WriteLine(
                $"NORMAL_EVAL_PROGRESS {progress}/{GameCount} game={gameIndex + 1} "
                + $"seed={seed} seconds={elapsedSeconds[gameIndex]:F3} "
                + $"termination={matches[gameIndex].TerminationReason}");
        });

        totalStopwatch.Stop();
        var series = new SelfPlaySeriesResult(matches);
        EvaluationSummary summary = BuildSummary(
            series,
            elapsedSeconds,
            totalStopwatch.Elapsed.TotalSeconds,
            newModel.Id,
            oldModel.Id,
            hashesBefore[NewModelRelativePath],
            hashesBefore[OldModelRelativePath]);

        SelfPlayJsonlWriter.Save(Path.Combine(outputDirectory, "evaluation_games.jsonl"), series);
        WriteTimingCsv(Path.Combine(outputDirectory, "game_timings.csv"), matches, elapsedSeconds);
        WriteSeeds(Path.Combine(outputDirectory, "used_seeds.txt"));
        WriteSummaryJson(Path.Combine(outputDirectory, "summary.json"), summary);
        WriteReport(Path.Combine(outputDirectory, "REPORT.md"), summary);
        WriteRerunCommand(Path.Combine(outputDirectory, "rerun_command.txt"), projectRoot, outputRelativePath);

        Dictionary<string, string> hashesAfter = CaptureHashes(projectRoot);
        WriteHashes(Path.Combine(outputDirectory, "model_hashes_after.txt"), hashesAfter);
        List<string> changedProtectedFiles = ProtectedRelativePaths
            .Where(path => !string.Equals(hashesBefore[path], hashesAfter[path], StringComparison.Ordinal))
            .ToList();
        if (changedProtectedFiles.Count > 0)
        {
            throw new InvalidOperationException(
                "評価中に保護対象ファイルのSHA-256が変化しました: "
                + string.Join(", ", changedProtectedFiles));
        }

        File.WriteAllText(
            Path.Combine(outputDirectory, "EVALUATION_COMPLETE.txt"),
            $"completedUtc={DateTime.UtcNow:O}\nprotectedFilesUnchanged=true\n",
            new UTF8Encoding(false));
        UnityEngine.Debug.Log(
            $"Normalモデル実力評価が完了しました。新モデル {summary.NewWins}勝{summary.NewLosses}敗、"
            + $"勝率 {summary.NewWinRate:P1}\n保存先: {outputDirectory}");
    }

    private static MctsAgent CreateAgent(IPolicyValueEvaluator evaluator, string id)
    {
        // CpuMatchControllerのNormal設定と同じです。評価時のフォールバックは行いません。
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

    private static EvaluationSummary BuildSummary(
        SelfPlaySeriesResult series,
        IReadOnlyList<double> elapsedSeconds,
        double totalSeconds,
        string newModelId,
        string oldModelId,
        string newModelSha256,
        string oldModelSha256)
    {
        var summary = new EvaluationSummary
        {
            NewModelId = newModelId,
            OldModelId = oldModelId,
            NewModelSha256 = newModelSha256,
            OldModelSha256 = oldModelSha256,
            TotalGames = series.GameCount,
            CompletedGames = series.CompletedCount,
            AbnormalGames = series.FailureCount,
            TotalEvaluationSeconds = totalSeconds,
            AverageGameSeconds = elapsedSeconds.Average(),
            MinimumGameSeconds = elapsedSeconds.Min(),
            MaximumGameSeconds = elapsedSeconds.Max(),
        };

        foreach (SelfPlayMatchRecord match in series.Matches)
        {
            bool newIsPlayer1 = match.Player1AgentId == NewAgentId;
            SeatSummary seat = newIsPlayer1 ? summary.NewAsFirst : summary.NewAsSecond;
            seat.Games++;

            if (!match.IsValid)
            {
                seat.Abnormal++;
            }
            else if (!match.Winner.HasValue)
            {
                summary.Draws++;
                seat.Draws++;
            }
            else
            {
                string winnerId = match.Winner.Value ? match.Player2AgentId : match.Player1AgentId;
                if (winnerId == NewAgentId)
                {
                    summary.NewWins++;
                    seat.Wins++;
                }
                else if (winnerId == OldAgentId)
                {
                    summary.NewLosses++;
                    seat.Losses++;
                }
            }

            if (match.TerminationReason == SelfPlayTerminationReason.AgentReturnedIllegalMove
                || match.TerminationReason == SelfPlayTerminationReason.EngineRejectedLegalMove)
            {
                summary.IllegalMoveGames++;
            }

            bool searchFailure = match.TerminationReason == SelfPlayTerminationReason.AgentReturnedNoMove
                || match.TerminationReason == SelfPlayTerminationReason.Exception;
            foreach (SelfPlayMoveRecord move in match.Moves)
            {
                if (move.Search == null || move.Search.CompletedIterations != IterationCount)
                {
                    summary.SearchAnomalyMoves++;
                    searchFailure = true;
                }
            }

            if (searchFailure)
            {
                summary.SearchFailureGames++;
            }
        }

        int validGames = summary.NewWins + summary.NewLosses + summary.Draws;
        summary.NewWinRate = validGames == 0 ? 0d : (double)summary.NewWins / validGames;
        (summary.WilsonLow, summary.WilsonHigh) = WilsonInterval(summary.NewWins, validGames);
        summary.ImprovementConfirmed = summary.AbnormalGames == 0
            && validGames == GameCount
            && summary.NewWinRate >= ImprovementThreshold;
        return summary;
    }

    private static (double low, double high) WilsonInterval(int successes, int trials)
    {
        if (trials <= 0) return (0d, 1d);
        const double z = 1.959963984540054d;
        double p = (double)successes / trials;
        double denominator = 1d + (z * z / trials);
        double center = (p + (z * z / (2d * trials))) / denominator;
        double margin = z * Math.Sqrt((p * (1d - p) / trials) + (z * z / (4d * trials * trials)))
            / denominator;
        return (Math.Max(0d, center - margin), Math.Min(1d, center + margin));
    }

    private static Dictionary<string, string> CaptureHashes(string projectRoot)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string relativePath in ProtectedRelativePaths)
        {
            string fullPath = Path.Combine(projectRoot, relativePath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("保護対象ファイルが見つかりません。", fullPath);
            }

            hashes[relativePath] = ComputeSha256(fullPath);
        }

        return hashes;
    }

    private static string ComputeSha256(string path)
    {
        using (SHA256 sha256 = SHA256.Create())
        using (FileStream stream = File.OpenRead(path))
        {
            return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty);
        }
    }

    private static void WriteHashes(string path, IReadOnlyDictionary<string, string> hashes)
    {
        var builder = new StringBuilder();
        foreach (string relativePath in ProtectedRelativePaths)
        {
            builder.Append(hashes[relativePath]).Append("  ").AppendLine(relativePath);
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static void WriteSeeds(string path)
    {
        var builder = new StringBuilder();
        builder.AppendLine("pairIndex,seed,newModelFirstGame,newModelSecondGame");
        for (int pairIndex = 0; pairIndex < PairCount; pairIndex++)
        {
            int seed = unchecked(FirstSeed + pairIndex);
            builder.Append(pairIndex + 1).Append(',').Append(seed).Append(',')
                .Append((pairIndex * 2) + 1).Append(',').AppendLine(((pairIndex * 2) + 2).ToString());
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static void WriteTimingCsv(
        string path,
        IReadOnlyList<SelfPlayMatchRecord> matches,
        IReadOnlyList<double> elapsedSeconds)
    {
        var builder = new StringBuilder();
        builder.AppendLine("game,pair,seed,newModelSeat,elapsedSeconds,valid,winner,termination,moveCount,failure");
        for (int i = 0; i < matches.Count; i++)
        {
            SelfPlayMatchRecord match = matches[i];
            string newSeat = match.Player1AgentId == NewAgentId ? "first" : "second";
            string winner = !match.Winner.HasValue
                ? "draw"
                : (match.Winner.Value ? match.Player2AgentId : match.Player1AgentId);
            builder.Append(i + 1).Append(',').Append((i / 2) + 1).Append(',').Append(match.Seed).Append(',')
                .Append(newSeat).Append(',')
                .Append(elapsedSeconds[i].ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                .Append(match.IsValid ? "true" : "false").Append(',')
                .Append(EscapeCsv(winner)).Append(',')
                .Append(match.TerminationReason).Append(',')
                .Append(match.Moves.Count).Append(',')
                .AppendLine(EscapeCsv(match.FailureMessage ?? string.Empty));
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static string EscapeCsv(string value)
    {
        return '"' + value.Replace("\"", "\"\"") + '"';
    }

    private static void WriteSummaryJson(string path, EvaluationSummary summary)
    {
        var builder = new StringBuilder();
        builder.AppendLine("{");
        AppendJson(builder, "newModelId", summary.NewModelId, true);
        AppendJson(builder, "oldModelId", summary.OldModelId, true);
        AppendJson(builder, "newModelSha256", summary.NewModelSha256, true);
        AppendJson(builder, "oldModelSha256", summary.OldModelSha256, true);
        AppendJson(builder, "pairCount", PairCount, true);
        AppendJson(builder, "gameCount", summary.TotalGames, true);
        AppendJson(builder, "firstSeed", FirstSeed, true);
        AppendJson(builder, "lastSeed", FirstSeed + PairCount - 1, true);
        AppendJson(builder, "iterationCount", IterationCount, true);
        AppendJson(builder, "rolloutDepth", RolloutDepth, true);
        AppendJson(builder, "candidateLimit", CandidateLimit, true);
        AppendJson(builder, "arrivalEvaluation", true, true);
        AppendJson(builder, "arrivalInterference", true, true);
        AppendJson(builder, "allowVoluntaryPass", true, true);
        AppendJson(builder, "rootVisitSamplingMoveCount", 0, true);
        AppendJson(builder, "workerCount", WorkerCount, true);
        AppendJson(builder, "newWins", summary.NewWins, true);
        AppendJson(builder, "newLosses", summary.NewLosses, true);
        AppendJson(builder, "draws", summary.Draws, true);
        AppendJson(builder, "newWinRate", summary.NewWinRate, true);
        AppendJson(builder, "newFirstWins", summary.NewAsFirst.Wins, true);
        AppendJson(builder, "newFirstLosses", summary.NewAsFirst.Losses, true);
        AppendJson(builder, "newFirstDraws", summary.NewAsFirst.Draws, true);
        AppendJson(builder, "newFirstAbnormal", summary.NewAsFirst.Abnormal, true);
        AppendJson(builder, "newSecondWins", summary.NewAsSecond.Wins, true);
        AppendJson(builder, "newSecondLosses", summary.NewAsSecond.Losses, true);
        AppendJson(builder, "newSecondDraws", summary.NewAsSecond.Draws, true);
        AppendJson(builder, "newSecondAbnormal", summary.NewAsSecond.Abnormal, true);
        AppendJson(builder, "completedGames", summary.CompletedGames, true);
        AppendJson(builder, "abnormalGames", summary.AbnormalGames, true);
        AppendJson(builder, "illegalMoveGames", summary.IllegalMoveGames, true);
        AppendJson(builder, "searchFailureGames", summary.SearchFailureGames, true);
        AppendJson(builder, "searchAnomalyMoves", summary.SearchAnomalyMoves, true);
        AppendJson(builder, "averageGameSeconds", summary.AverageGameSeconds, true);
        AppendJson(builder, "minimumGameSeconds", summary.MinimumGameSeconds, true);
        AppendJson(builder, "maximumGameSeconds", summary.MaximumGameSeconds, true);
        AppendJson(builder, "totalEvaluationSeconds", summary.TotalEvaluationSeconds, true);
        AppendJson(builder, "wilson95Low", summary.WilsonLow, true);
        AppendJson(builder, "wilson95High", summary.WilsonHigh, true);
        AppendJson(builder, "improvementThreshold", ImprovementThreshold, true);
        AppendJson(builder, "improvementConfirmed", summary.ImprovementConfirmed, false);
        builder.AppendLine("}");
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static void AppendJson(StringBuilder builder, string name, object value, bool comma)
    {
        builder.Append("  \"").Append(name).Append("\": ");
        if (value is string text)
        {
            builder.Append('"').Append(text.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
        }
        else if (value is bool flag)
        {
            builder.Append(flag ? "true" : "false");
        }
        else if (value is double number)
        {
            builder.Append(number.ToString("R", CultureInfo.InvariantCulture));
        }
        else
        {
            builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        if (comma) builder.Append(',');
        builder.AppendLine();
    }

    private static void WriteReport(string path, EvaluationSummary summary)
    {
        string judgment = summary.ImprovementConfirmed
            ? "改善の暫定目安（勝率55%以上）を満たし、改善を確認した。"
            : "改善の暫定目安（勝率55%以上）を満たさない、または異常局があるため、改善確認には至らなかった。モデルは戻さず追加調査対象とする。";
        var builder = new StringBuilder();
        builder.AppendLine("# 五竜陣 第50回採用Normalモデル 実力評価報告書").AppendLine();
        builder.AppendLine("## 結論").AppendLine();
        builder.AppendLine(judgment).AppendLine();
        builder.AppendLine($"- 新モデル: `{summary.NewModelId}`");
        builder.AppendLine($"- 旧モデル: `{summary.OldModelId}`");
        builder.AppendLine($"- 新モデル成績: **{summary.NewWins}勝 {summary.NewLosses}敗 {summary.Draws}分**");
        builder.AppendLine($"- 新モデル勝率: **{summary.NewWinRate:P1}**（基準 {ImprovementThreshold:P0}）");
        builder.AppendLine($"- 95% Wilson信頼区間: {summary.WilsonLow:P1}～{summary.WilsonHigh:P1}").AppendLine();
        builder.AppendLine("## 先手・後手別").AppendLine();
        builder.AppendLine("| 新モデルの手番 | 勝 | 敗 | 分 | 異常 |");
        builder.AppendLine("|---|---:|---:|---:|---:|");
        builder.AppendLine($"| 先手 | {summary.NewAsFirst.Wins} | {summary.NewAsFirst.Losses} | {summary.NewAsFirst.Draws} | {summary.NewAsFirst.Abnormal} |");
        builder.AppendLine($"| 後手 | {summary.NewAsSecond.Wins} | {summary.NewAsSecond.Losses} | {summary.NewAsSecond.Draws} | {summary.NewAsSecond.Abnormal} |").AppendLine();
        builder.AppendLine("## 異常と探索").AppendLine();
        builder.AppendLine($"- 正常完了: {summary.CompletedGames}/{summary.TotalGames}局");
        builder.AppendLine($"- 異常終了: {summary.AbnormalGames}局");
        builder.AppendLine($"- 違法手: {summary.IllegalMoveGames}局");
        builder.AppendLine($"- 探索失敗: {summary.SearchFailureGames}局");
        builder.AppendLine($"- 探索記録の異常（64回未完了または記録なし）: {summary.SearchAnomalyMoves}手").AppendLine();
        builder.AppendLine("## 評価条件").AppendLine();
        builder.AppendLine($"- 40局（{PairCount}個のシードごとに先後交換）");
        builder.AppendLine($"- シード: {FirstSeed}～{FirstSeed + PairCount - 1}（各2局）");
        builder.AppendLine($"- 探索回数 {IterationCount}、ロールアウト深さ {RolloutDepth}、候補数 {CandidateLimit}");
        builder.AppendLine("- 到達度評価・干渉評価: 有効");
        builder.AppendLine("- 実運用Normalと同じく任意パス有効、序盤の訪問数サンプリングなし");
        builder.AppendLine($"- 並列実行数: {WorkerCount}（各対局の乱数と探索状態は独立）").AppendLine();
        builder.AppendLine("## 時間").AppendLine();
        builder.AppendLine($"- 平均対局時間: {TimeSpan.FromSeconds(summary.AverageGameSeconds)}");
        builder.AppendLine($"- 最短～最長: {TimeSpan.FromSeconds(summary.MinimumGameSeconds)} ～ {TimeSpan.FromSeconds(summary.MaximumGameSeconds)}");
        builder.AppendLine($"- 総評価時間（並列実行の実時間）: {TimeSpan.FromSeconds(summary.TotalEvaluationSeconds)}").AppendLine();
        builder.AppendLine("## 再現性と保護").AppendLine();
        builder.AppendLine("- `used_seeds.txt` に全シードと組を保存した。");
        builder.AppendLine("- `evaluation_games.jsonl` に全棋譜・各手の探索記録を保存した。");
        builder.AppendLine("- `game_timings.csv` と `summary.json` に時間・集計を保存した。");
        builder.AppendLine("- `rerun_command.txt` に再実行コマンドを保存した。");
        builder.AppendLine("- 評価前後の保護対象SHA-256は一致し、Normal/Hardモデル、正式ルール、学習状態を変更していない。").AppendLine();
        builder.AppendLine("## 結果の限界").AppendLine();
        builder.AppendLine("40局は暫定評価としては有用だが、統計的なばらつきが大きい。信頼区間が広いため、僅差の場合はシードを変えた追加対局で確認する必要がある。");
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static void WriteRerunCommand(string path, string projectRoot, string outputRelativePath)
    {
        string unityPath = @"C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe";
        string rerunOutput = outputRelativePath + "_rerun";
        string rerunOutputFullPath = Path.Combine(projectRoot, rerunOutput);
        string command = $"New-Item -ItemType Directory -LiteralPath \"{rerunOutputFullPath}\" -Force | Out-Null"
            + Environment.NewLine
            + $"& \"{unityPath}\" -batchmode -nographics -quit -projectPath \"{projectRoot}\" "
            + "-executeMethod NormalModelStrengthEvaluation.RunFromCommandLine "
            + $"-normalEvaluationOutput \"{rerunOutput}\" -logFile \"{Path.Combine(rerunOutputFullPath, "unity.log")}\"";
        File.WriteAllText(path, command + Environment.NewLine, new UTF8Encoding(false));
    }

    private static string GetCommandLineValue(string key)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private sealed class SeatSummary
    {
        public int Games;
        public int Wins;
        public int Losses;
        public int Draws;
        public int Abnormal;
    }

    private sealed class EvaluationSummary
    {
        public string NewModelId;
        public string OldModelId;
        public string NewModelSha256;
        public string OldModelSha256;
        public int TotalGames;
        public int CompletedGames;
        public int NewWins;
        public int NewLosses;
        public int Draws;
        public int AbnormalGames;
        public int IllegalMoveGames;
        public int SearchFailureGames;
        public int SearchAnomalyMoves;
        public double NewWinRate;
        public double AverageGameSeconds;
        public double MinimumGameSeconds;
        public double MaximumGameSeconds;
        public double TotalEvaluationSeconds;
        public double WilsonLow;
        public double WilsonHigh;
        public bool ImprovementConfirmed;
        public readonly SeatSummary NewAsFirst = new SeatSummary();
        public readonly SeatSummary NewAsSecond = new SeatSummary();
    }
}
