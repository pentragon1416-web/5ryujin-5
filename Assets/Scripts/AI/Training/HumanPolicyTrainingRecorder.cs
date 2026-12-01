using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 人間が選んだ手と、その時点の全合法手を教師データとして記録します。
    /// 対局結果が決まるまでは局面を保持し、終了後に学習用JSON Linesへ書き出します。
    /// </summary>
    public sealed class HumanPolicyTrainingRecorder
    {
        private readonly List<RecordedChoice> choices = new List<RecordedChoice>();

        public int SampleCount => choices.Count;

        public void RecordChoice(GameState state, GameMove selectedMove, GameRules rules)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (selectedMove == null) throw new ArgumentNullException(nameof(selectedMove));
            if (rules == null) throw new ArgumentNullException(nameof(rules));

            // タイムアウトや任意パスを、経験者の戦略として学習しないよう除外します。
            if (selectedMove.IsPass)
            {
                return;
            }

            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            if (!legalMoves.Contains(selectedMove))
            {
                throw new ArgumentException("選ばれた手が局面の合法手に含まれていません。", nameof(selectedMove));
            }

            choices.Add(new RecordedChoice(state.Clone(), selectedMove));
        }

        public int Save(
            string path,
            bool winner,
            bool humanPlayer,
            string opponentAgentId)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("保存先を指定してください。", nameof(path));
            }

            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temporaryPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                int sampleCount;
                using (var writer = new StreamWriter(
                    temporaryPath,
                    false,
                    new UTF8Encoding(false)))
                {
                    sampleCount = Write(writer, winner, humanPlayer, opponentAgentId);
                }

                if (File.Exists(fullPath))
                {
                    throw new IOException("同名の人間学習データがすでにあります: " + fullPath);
                }
                File.Move(temporaryPath, fullPath);
                return sampleCount;
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        public int Write(
            TextWriter writer,
            bool winner,
            bool humanPlayer,
            string opponentAgentId)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (choices.Count == 0)
            {
                throw new InvalidOperationException("学習可能な人間の手が記録されていません。");
            }

            WriteMetadata(writer, winner == humanPlayer, opponentAgentId);

            var rules = new GameRules();
            int value = winner == humanPlayer ? 1 : -1;
            foreach (RecordedChoice choice in choices)
            {
                if (choice.State.CurrentPlayer != humanPlayer)
                {
                    throw new InvalidDataException("記録した局面の手番が人間プレイヤーと一致しません。");
                }

                WriteSample(writer, choice, rules, value, false);
                WriteSample(writer, choice, rules, value, true);
            }

            return choices.Count * 2;
        }

        private static void WriteMetadata(
            TextWriter writer,
            bool humanWon,
            string opponentAgentId)
        {
            var builder = new StringBuilder(512);
            builder.Append("{\"recordType\":\"metadata\",\"formatVersion\":1");
            builder.Append(",\"trainingDataVersion\":\"")
                .Append(PolicyValueFeatureEncoder.TrainingDataVersion).Append('"');
            builder.Append(",\"rulesVersion\":\"").Append(GameState.RulesVersion).Append('"');
            builder.Append(",\"stateVersion\":\"")
                .Append(PolicyValueFeatureEncoder.StateVersion).Append('"');
            builder.Append(",\"actionVersion\":\"")
                .Append(PolicyValueFeatureEncoder.ActionVersion).Append('"');
            builder.Append(",\"stateFeatureCount\":")
                .Append(PolicyValueFeatureEncoder.StateFeatureCount);
            builder.Append(",\"moveFeatureCount\":")
                .Append(PolicyValueFeatureEncoder.MoveFeatureCount);
            builder.Append(",\"horizontalMirrorAugmentation\":true");
            builder.Append(",\"source\":\"human-vs-cpu\",\"humanWon\":")
                .Append(humanWon ? "true" : "false");
            builder.Append(",\"opponentAgentId\":");
            AppendJsonString(builder, opponentAgentId ?? string.Empty);
            builder.Append('}');
            writer.WriteLine(builder.ToString());
        }

        private static void WriteSample(
            TextWriter writer,
            RecordedChoice choice,
            GameRules rules,
            int value,
            bool mirrorHorizontally)
        {
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(choice.State);
            if (!legalMoves.Contains(choice.SelectedMove))
            {
                throw new InvalidDataException("保存時に、人間が選んだ手を合法手から復元できませんでした。");
            }

            var builder = new StringBuilder(16384);
            builder.Append("{\"recordType\":\"sample\",\"state\":");
            PolicyValueTrainingExporter.AppendArray(
                builder,
                mirrorHorizontally
                    ? PolicyValueFeatureEncoder.EncodeHorizontallyMirroredState(choice.State)
                    : PolicyValueFeatureEncoder.EncodeState(choice.State));
            builder.Append(",\"policy\":[");

            for (int i = 0; i < legalMoves.Count; i++)
            {
                if (i > 0) builder.Append(',');
                GameMove move = legalMoves[i];
                builder.Append("{\"move\":");
                PolicyValueTrainingExporter.AppendArray(
                    builder,
                    mirrorHorizontally
                        ? PolicyValueFeatureEncoder.EncodeHorizontallyMirroredMove(
                            choice.State,
                            move,
                            rules.ShapeCatalog)
                        : PolicyValueFeatureEncoder.EncodeMove(
                            choice.State,
                            move,
                            rules.ShapeCatalog));
                builder.Append(",\"probability\":")
                    .Append(move.Equals(choice.SelectedMove) ? '1' : '0')
                    .Append('}');
            }

            builder.Append("],\"value\":")
                .Append(value.ToString(CultureInfo.InvariantCulture))
                .Append(",\"source\":\"human\"}");
            writer.WriteLine(builder.ToString());
        }

        private static void AppendJsonString(StringBuilder builder, string value)
        {
            builder.Append('"');
            foreach (char character in value)
            {
                switch (character)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (character < 0x20)
                        {
                            builder.Append("\\u")
                                .Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(character);
                        }
                        break;
                }
            }
            builder.Append('"');
        }

        private sealed class RecordedChoice
        {
            public GameState State { get; }
            public GameMove SelectedMove { get; }

            public RecordedChoice(GameState state, GameMove selectedMove)
            {
                State = state;
                SelectedMove = selectedMove;
            }
        }
    }
}
