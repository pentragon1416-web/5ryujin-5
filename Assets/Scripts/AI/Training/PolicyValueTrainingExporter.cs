using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 自己対戦棋譜を、Pythonがルールを再実装せずに学習できる特徴量JSON Linesへ変換します。
    /// </summary>
    public static class PolicyValueTrainingExporter
    {
        public static int ExportFile(string selfPlayPath, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(selfPlayPath))
                throw new ArgumentException("自己対戦データを指定してください。", nameof(selfPlayPath));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("出力先を指定してください。", nameof(outputPath));

            SelfPlayDataset dataset = SelfPlayJsonlReader.Load(selfPlayPath);
            string fullPath = Path.GetFullPath(outputPath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            using (var writer = new StreamWriter(fullPath, false, new UTF8Encoding(false)))
            {
                return Write(writer, dataset);
            }
        }

        public static int Write(TextWriter writer, SelfPlayDataset dataset)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (dataset == null) throw new ArgumentNullException(nameof(dataset));

            writer.WriteLine(
                "{\"recordType\":\"metadata\",\"formatVersion\":1"
                + ",\"trainingDataVersion\":\"" + PolicyValueFeatureEncoder.TrainingDataVersion + "\""
                + ",\"rulesVersion\":\"" + GameState.RulesVersion + "\""
                + ",\"stateVersion\":\"" + PolicyValueFeatureEncoder.StateVersion + "\""
                + ",\"actionVersion\":\"" + PolicyValueFeatureEncoder.ActionVersion + "\""
                + ",\"stateFeatureCount\":" + PolicyValueFeatureEncoder.StateFeatureCount
                + ",\"moveFeatureCount\":" + PolicyValueFeatureEncoder.MoveFeatureCount
                + ",\"horizontalMirrorAugmentation\":true"
                + ",\"policyTargetMoves\":\"all-legal-v1\"}");

            int sampleCount = 0;
            var rules = new GameRules();
            foreach (SelfPlayMatchRecord match in dataset.Series.Matches)
            {
                if (!match.IsValid)
                {
                    continue;
                }

                var state = new GameState();
                foreach (SelfPlayMoveRecord record in match.Moves)
                {
                    if (state.CurrentPlayer != record.Player)
                    {
                        throw new InvalidDataException($"{match.Seed}局の{record.Ply}手目で手番が一致しません。");
                    }

                    // パスしか選べない局面からは、方策として学ぶ内容がありません。
                    // 勝敗確定に必要なパスは棋譜に残しつつ、学習サンプルからは除外します。
                    if (!record.Move.IsPass
                        && record.Outcome.HasValue
                        && record.Search != null
                        && record.Search.TotalVisits > 0)
                    {
                        IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
                        WriteSample(writer, state, record, rules.ShapeCatalog, legalMoves, false);
                        WriteSample(writer, state, record, rules.ShapeCatalog, legalMoves, true);
                        sampleCount += 2;
                    }

                    if (!rules.TryApplyMove(state, record.Move, out GameResult result))
                    {
                        throw new InvalidDataException(
                            $"{match.Seed}局の{record.Ply}手目を再現できません: {result.RejectionReason}");
                    }
                }
            }

            if (sampleCount == 0)
            {
                throw new InvalidDataException("探索回数と勝敗が入った学習可能な局面がありません。");
            }

            return sampleCount;
        }

        private static void WriteSample(
            TextWriter writer,
            GameState state,
            SelfPlayMoveRecord record,
            PieceShapeCatalog catalog,
            IReadOnlyList<GameMove> legalMoves,
            bool mirrorHorizontally)
        {
            var builder = new StringBuilder(8192);
            builder.Append("{\"recordType\":\"sample\",\"state\":");
            AppendArray(
                builder,
                mirrorHorizontally
                    ? PolicyValueFeatureEncoder.EncodeHorizontallyMirroredState(state)
                    : PolicyValueFeatureEncoder.EncodeState(state));
            builder.Append(",\"policy\":[");

            var visitsByMove = new Dictionary<GameMove, int>();
            foreach (SelfPlayPolicyEntry entry in record.Search.Policy)
                visitsByMove.Add(entry.Move, entry.Visits);

            bool first = true;
            // 推論と同じ全合法手で確率を正規化できるよう、訪問0回も残します。
            // 0は悪手の判定ではなく、今回の探索で割り当てた訪問確率です。
            foreach (GameMove move in legalMoves)
            {
                visitsByMove.TryGetValue(move, out int visits);

                if (!first) builder.Append(',');
                first = false;
                builder.Append("{\"move\":");
                AppendArray(
                    builder,
                    mirrorHorizontally
                        ? PolicyValueFeatureEncoder.EncodeHorizontallyMirroredMove(
                            state,
                            move,
                            catalog)
                        : PolicyValueFeatureEncoder.EncodeMove(state, move, catalog));
                builder.Append(",\"probability\":")
                    .Append((visits / (double)record.Search.TotalVisits)
                        .ToString("R", CultureInfo.InvariantCulture));
                builder.Append('}');
            }

            builder.Append("],\"value\":").Append(record.Outcome.Value).Append('}');
            writer.WriteLine(builder.ToString());
        }

        internal static void AppendArray(StringBuilder builder, double[] values)
        {
            builder.Append('[');
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append(values[i].ToString("R", CultureInfo.InvariantCulture));
            }
            builder.Append(']');
        }
    }
}
