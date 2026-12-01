using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Goryujin.AI;
using UnityEditor;
using UnityEngine;

public static class SelfPlayDataInspectorMenu
{
    private static void InspectSelfPlayData()
    {
        string path = EditorUtility.OpenFilePanel("自己対戦データを選択", "", "jsonl");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        SelfPlayInspectionReport report = SelfPlayDataInspector.InspectFile(path);
        string title = report.IsValid ? "検査完了" : "検査エラー";
        var message = new StringBuilder(report.ToString());
        AppendMessages(message, "エラー", report.Errors);
        AppendMessages(message, "警告", report.Warnings);

        Debug.Log($"自己対戦データ検査: {path}\n{message}");
        EditorUtility.DisplayDialog(title, message.ToString(), "閉じる");
    }

    private static void AppendMessages(
        StringBuilder builder,
        string heading,
        IReadOnlyList<string> messages)
    {
        if (messages.Count == 0)
        {
            return;
        }

        builder.Append("\n\n").Append(heading).Append(':');
        int count = Mathf.Min(10, messages.Count);
        for (int i = 0; i < count; i++)
        {
            builder.Append("\n- ").Append(messages[i]);
        }

        if (messages.Count > count)
        {
            builder.Append("\n- ほか").Append(messages.Count - count).Append("件（Consoleを確認してください）");
        }
    }
}

public sealed class SelfPlayDataGeneratorWindow : EditorWindow
{
    private int gameCount = 10;
    private int firstSeed = 10000;
    private int iterationCount = 32;
    private int rolloutDepth = 3;
    private int candidateLimit = 8;
    private int workerCount = Math.Max(1, Environment.ProcessorCount - 1);

    private static void Open()
    {
        GetWindow<SelfPlayDataGeneratorWindow>("自己対戦データ生成");
    }

    private void OnGUI()
    {
        EditorGUILayout.LabelField("MCTS同士の自己対戦", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "対局ごとにCPUを分けて並列実行し、学習用JSON Linesを保存します。",
            MessageType.Info);

        gameCount = Mathf.Max(1, EditorGUILayout.IntField("対局数", gameCount));
        firstSeed = EditorGUILayout.IntField("最初の乱数シード", firstSeed);
        iterationCount = Mathf.Max(1, EditorGUILayout.IntField("1手の探索回数", iterationCount));
        rolloutDepth = Mathf.Max(0, EditorGUILayout.IntField("先読みの深さ", rolloutDepth));
        candidateLimit = Mathf.Max(1, EditorGUILayout.IntField("調べる候補手数", candidateLimit));
        workerCount = Mathf.Max(1, EditorGUILayout.IntField("同時実行数", workerCount));

        EditorGUILayout.Space();
        if (GUILayout.Button("生成して保存"))
        {
            Generate();
        }
    }

    private void Generate()
    {
        string defaultDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "TrainingArtifacts"));
        string defaultName = $"selfplay_{DateTime.Now:yyyyMMdd_HHmmss}.jsonl";
        string path = EditorUtility.SaveFilePanel(
            "自己対戦データの保存先",
            defaultDirectory,
            defaultName,
            "jsonl");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            EditorUtility.DisplayProgressBar("自己対戦データ生成", "CPU対局を実行しています...", 0.5f);
            var runner = new SelfPlayRunner();
            SelfPlaySeriesResult series = runner.RunSeriesParallel(
                CreateAgent,
                CreateAgent,
                gameCount,
                firstSeed,
                alternateSeats: true,
                maxDegreeOfParallelism: workerCount);
            SelfPlayInspectionReport report = SelfPlayDataInspector.Inspect(new SelfPlayDataset(series));
            if (!report.IsValid)
            {
                throw new InvalidDataException(string.Join("\n", report.Errors));
            }

            SelfPlayJsonlWriter.Save(path, series);
            Debug.Log($"自己対戦データを保存しました: {path}\n{report}");
            EditorUtility.DisplayDialog(
                "生成完了",
                $"{path}\n\n{report}",
                "閉じる");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorUtility.DisplayDialog("生成エラー", exception.Message, "閉じる");
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }
    }

    private MctsAgent CreateAgent()
    {
        return new MctsAgent(
            iterationCount,
            rolloutDepth,
            candidateLimit,
            id: $"mcts-training-i{iterationCount}-d{rolloutDepth}-c{candidateLimit}");
    }
}
