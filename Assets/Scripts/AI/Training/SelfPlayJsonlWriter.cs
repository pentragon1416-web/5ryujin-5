using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 自動対戦の集計と棋譜を、1行1JSONの形式で保存します。
    /// </summary>
    public static class SelfPlayJsonlWriter
    {
        public static void Save(string path, SelfPlaySeriesResult series)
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

            using (var writer = new StreamWriter(fullPath, false, new UTF8Encoding(false)))
            {
                Write(writer, series);
            }
        }

        public static void Write(TextWriter writer, SelfPlaySeriesResult series)
        {
            if (writer == null)
            {
                throw new ArgumentNullException(nameof(writer));
            }

            if (series == null)
            {
                throw new ArgumentNullException(nameof(series));
            }

            writer.WriteLine(BuildSummaryJson(series));
            foreach (SelfPlayMatchRecord match in series.Matches)
            {
                writer.WriteLine(BuildMatchJson(match));
            }
        }

        private static string BuildSummaryJson(SelfPlaySeriesResult series)
        {
            var builder = new StringBuilder(512);
            builder.Append("{\"recordType\":\"series\",\"formatVersion\":2");
            AppendNumber(builder, "gameCount", series.GameCount);
            AppendNumber(builder, "completedCount", series.CompletedCount);
            AppendNumber(builder, "failureCount", series.FailureCount);
            AppendNumber(builder, "player1Wins", series.Player1Wins);
            AppendNumber(builder, "player2Wins", series.Player2Wins);

            builder.Append(",\"agents\":[");
            bool first = true;
            foreach (string agentId in GetAgentIds(series))
            {
                if (!first) builder.Append(',');
                first = false;
                builder.Append("{\"id\":");
                AppendString(builder, agentId);
                builder.Append(",\"wins\":").Append(series.GetAgentWins(agentId));
                builder.Append(",\"winRate\":")
                    .Append(series.GetAgentWinRate(agentId).ToString("0.################", CultureInfo.InvariantCulture));
                builder.Append('}');
            }

            builder.Append("],\"terminations\":{");
            first = true;
            foreach (SelfPlayTerminationReason reason in Enum.GetValues(typeof(SelfPlayTerminationReason)))
            {
                if (!first) builder.Append(',');
                first = false;
                AppendString(builder, reason.ToString());
                builder.Append(':').Append(series.GetTerminationCount(reason));
            }

            builder.Append("}}");
            return builder.ToString();
        }

        private static string BuildMatchJson(SelfPlayMatchRecord match)
        {
            var builder = new StringBuilder(1024 + (match.Moves.Count * 80));
            builder.Append("{\"recordType\":\"match\"");
            AppendNumber(builder, "formatVersion", match.FormatVersion);
            AppendStringProperty(builder, "rulesVersion", match.RulesVersion);
            AppendStringProperty(builder, "randomVersion", match.RandomVersion);
            AppendNumber(builder, "seed", match.Seed);
            AppendStringProperty(builder, "player1Agent", match.Player1AgentId);
            AppendStringProperty(builder, "player2Agent", match.Player2AgentId);
            AppendStringProperty(builder, "status", match.Status.ToString());
            builder.Append(",\"winner\":");
            if (match.Winner.HasValue)
            {
                builder.Append(match.Winner.Value ? "true" : "false");
            }
            else
            {
                builder.Append("null");
            }

            AppendStringProperty(builder, "terminationReason", match.TerminationReason.ToString());
            AppendBoolean(builder, "completed", match.IsCompleted);
            AppendBoolean(builder, "valid", match.IsValid);
            AppendNumber(builder, "moveCount", match.Moves.Count);
            AppendNumber(builder, "passCount", match.PassCount);
            AppendNumber(builder, "player1Depth", match.Player1Depth);
            AppendNumber(builder, "player2Depth", match.Player2Depth);
            builder.Append(",\"failure\":");
            if (string.IsNullOrEmpty(match.FailureMessage))
            {
                builder.Append("null");
            }
            else
            {
                AppendString(builder, match.FailureMessage);
            }

            builder.Append(",\"moves\":[");
            for (int i = 0; i < match.Moves.Count; i++)
            {
                if (i > 0) builder.Append(',');
                AppendMove(builder, match.Moves[i], match.FormatVersion);
            }

            builder.Append("]}");
            return builder.ToString();
        }

        private static void AppendMove(StringBuilder builder, SelfPlayMoveRecord record, int formatVersion)
        {
            GameMove move = record.Move;
            builder.Append("{\"ply\":").Append(record.Ply);
            builder.Append(",\"player\":").Append(record.Player ? "true" : "false");
            builder.Append(",\"type\":");
            AppendString(builder, move.MoveType.ToString());

            if (!move.IsPass)
            {
                AppendPlacement(builder, move);
            }

            if (formatVersion >= 2)
            {
                builder.Append(",\"outcome\":");
                if (record.Outcome.HasValue)
                {
                    builder.Append(record.Outcome.Value);
                }
                else
                {
                    builder.Append("null");
                }

                builder.Append(",\"search\":");
                if (record.Search == null)
                {
                    builder.Append("null");
                }
                else
                {
                    AppendSearch(builder, record.Search);
                }
            }

            builder.Append('}');
        }

        private static void AppendSearch(StringBuilder builder, SelfPlaySearchRecord search)
        {
            builder.Append("{\"completedIterations\":").Append(search.CompletedIterations);
            builder.Append(",\"totalVisits\":").Append(search.TotalVisits);
            builder.Append(",\"policy\":[");
            for (int i = 0; i < search.Policy.Count; i++)
            {
                if (i > 0) builder.Append(',');
                SelfPlayPolicyEntry entry = search.Policy[i];
                builder.Append("{\"type\":");
                AppendString(builder, entry.Move.MoveType.ToString());
                if (!entry.Move.IsPass)
                {
                    AppendPlacement(builder, entry.Move);
                }

                builder.Append(",\"visits\":").Append(entry.Visits);
                builder.Append(",\"meanValue\":")
                    .Append(entry.MeanValue.ToString("R", CultureInfo.InvariantCulture));
                builder.Append('}');
            }

            builder.Append("]}");
        }

        private static void AppendPlacement(StringBuilder builder, GameMove move)
        {
            builder.Append(",\"piece\":");
            AppendString(builder, move.PieceType.ToString());
            builder.Append(",\"orientation\":").Append(move.Orientation);
            builder.Append(",\"x\":").Append(move.X);
            builder.Append(",\"y\":").Append(move.Y);
        }

        private static IEnumerable<string> GetAgentIds(SelfPlaySeriesResult series)
        {
            var ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (SelfPlayMatchRecord match in series.Matches)
            {
                ids.Add(match.Player1AgentId);
                ids.Add(match.Player2AgentId);
            }

            return ids;
        }

        private static void AppendNumber(StringBuilder builder, string name, int value)
        {
            builder.Append(",\"").Append(name).Append("\":").Append(value);
        }

        private static void AppendBoolean(StringBuilder builder, string name, bool value)
        {
            builder.Append(",\"").Append(name).Append("\":").Append(value ? "true" : "false");
        }

        private static void AppendStringProperty(StringBuilder builder, string name, string value)
        {
            builder.Append(",\"").Append(name).Append("\":");
            AppendString(builder, value);
        }

        private static void AppendString(StringBuilder builder, string value)
        {
            if (value == null)
            {
                builder.Append("null");
                return;
            }

            builder.Append('"');
            foreach (char character in value)
            {
                switch (character)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default:
                        if (character < 0x20)
                        {
                            builder.Append("\\u").Append(((int)character).ToString("x4"));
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
    }
}
