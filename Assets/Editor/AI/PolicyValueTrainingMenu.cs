using System;
using System.IO;
using Goryujin.AI;
using Goryujin.GameCore;
using UnityEditor;
using UnityEngine;

public static class PolicyValueTrainingMenu
{
    private static void ExportTrainingFeatures()
    {
        string inputPath = EditorUtility.OpenFilePanel("自己対戦データを選択", "", "jsonl");
        if (string.IsNullOrEmpty(inputPath)) return;

        string defaultDirectory = Path.GetDirectoryName(inputPath);
        string defaultName = Path.GetFileNameWithoutExtension(inputPath) + "_training.jsonl";
        string outputPath = EditorUtility.SaveFilePanel(
            "学習用特徴量の保存先",
            defaultDirectory,
            defaultName,
            "jsonl");
        if (string.IsNullOrEmpty(outputPath)) return;

        try
        {
            int sampleCount = PolicyValueTrainingExporter.ExportFile(inputPath, outputPath);
            Debug.Log($"学習用特徴量を保存しました: {outputPath} ({sampleCount}局面)");
            EditorUtility.DisplayDialog(
                "書き出し完了",
                $"{sampleCount}局面を書き出しました。\n\n{outputPath}",
                "閉じる");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorUtility.DisplayDialog("書き出しエラー", exception.Message, "閉じる");
        }
    }

    [MenuItem("Tools/五竜陣/学習済みモデルを検査...")]
    private static void InspectModel()
    {
        string path = EditorUtility.OpenFilePanel("学習済みモデルを選択", "", "json");
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            PolicyValueModel model = PolicyValueModel.Load(path);
            if (!model.VerifyEmbeddedPrediction(1e-9, out string verificationMessage))
            {
                throw new InvalidDataException(verificationMessage);
            }

            var rules = new GameRules();
            var state = new GameState();
            var agent = new MctsAgent(
                iterationCount: 4,
                rolloutDepth: 0,
                candidateLimit: 4,
                evaluator: model);
            GameMove move = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(1));

            string message = $"モデル: {model.Id}\n{verificationMessage}\n初期局面の探索手: {move}";
            Debug.Log($"学習済みモデル検査: {path}\n{message}");
            EditorUtility.DisplayDialog("モデル検査完了", message, "閉じる");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorUtility.DisplayDialog("モデル検査エラー", exception.Message, "閉じる");
        }
    }
}
