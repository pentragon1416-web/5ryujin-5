using System;
using System.Collections.Generic;
using System.IO;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    public sealed class SelfPlayInspectionReport
    {
        private readonly List<string> errors = new List<string>();
        private readonly List<string> warnings = new List<string>();

        public IReadOnlyList<string> Errors => errors;
        public IReadOnlyList<string> Warnings => warnings;
        public bool IsValid => errors.Count == 0;
        public int MatchCount { get; internal set; }
        public int PositionCount { get; internal set; }
        public int SearchRecordCount { get; internal set; }

        internal void AddError(string message)
        {
            errors.Add(message);
        }

        internal void AddWarning(string message)
        {
            warnings.Add(message);
        }

        public override string ToString()
        {
            return $"対局={MatchCount}, 局面={PositionCount}, 探索={SearchRecordCount}, "
                + $"エラー={errors.Count}, 警告={warnings.Count}";
        }
    }

    /// <summary>
    /// 保存データを全手再生し、合法手・探索分布・勝敗の整合性を検査します。
    /// </summary>
    public static class SelfPlayDataInspector
    {
        public static SelfPlayInspectionReport InspectFile(string path)
        {
            try
            {
                return Inspect(SelfPlayJsonlReader.Load(path));
            }
            catch (Exception exception) when (!(exception is OutOfMemoryException))
            {
                var report = new SelfPlayInspectionReport();
                report.AddError($"ファイルを読み込めません: {exception.Message}");
                return report;
            }
        }

        public static SelfPlayInspectionReport Inspect(SelfPlayDataset dataset, GameRules rules = null)
        {
            if (dataset == null)
            {
                throw new ArgumentNullException(nameof(dataset));
            }

            rules = rules ?? new GameRules();
            var report = new SelfPlayInspectionReport
            {
                MatchCount = dataset.Series.Matches.Count,
            };

            for (int matchIndex = 0; matchIndex < dataset.Series.Matches.Count; matchIndex++)
            {
                InspectMatch(dataset.Series.Matches[matchIndex], matchIndex, rules, report);
            }

            return report;
        }

        private static void InspectMatch(
            SelfPlayMatchRecord match,
            int matchIndex,
            GameRules rules,
            SelfPlayInspectionReport report)
        {
            var state = new GameState();
            int passCount = 0;
            bool? winner = match.Winner;
            for (int moveIndex = 0; moveIndex < match.Moves.Count; moveIndex++)
            {
                SelfPlayMoveRecord record = match.Moves[moveIndex];
                string location = $"対局{matchIndex + 1}・{moveIndex + 1}手目";
                report.PositionCount++;

                if (record.Ply != moveIndex + 1)
                {
                    report.AddError($"{location}: plyが連番ではありません。");
                }

                if (record.Player != state.CurrentPlayer)
                {
                    report.AddError($"{location}: 手番が一致しません。");
                }

                IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
                if (!Contains(legalMoves, record.Move))
                {
                    report.AddError($"{location}: 保存された手が合法手ではありません: {record.Move}");
                    break;
                }

                if (record.Search != null)
                {
                    report.SearchRecordCount++;
                    InspectSearch(record.Search, record.Move, legalMoves, location, report);
                }

                int? expectedOutcome = winner.HasValue
                    ? (winner.Value == record.Player ? 1 : -1)
                    : (int?)null;
                if (match.FormatVersion >= 2 && record.Outcome != expectedOutcome)
                {
                    report.AddError($"{location}: 最終勝敗ラベルが一致しません。");
                }

                if (!rules.TryApplyMove(state, record.Move, out GameResult result))
                {
                    report.AddError($"{location}: 再生に失敗しました: {result.RejectionReason}");
                    break;
                }

                if (record.Move.IsPass) passCount++;
            }

            if (state.Status != match.Status)
            {
                report.AddError($"対局{matchIndex + 1}: 最終状態が一致しません。");
            }

            if (state.Player1Depth != match.Player1Depth || state.Player2Depth != match.Player2Depth)
            {
                report.AddError($"対局{matchIndex + 1}: 到達深度が一致しません。");
            }

            if (passCount != match.PassCount)
            {
                report.AddError($"対局{matchIndex + 1}: パス回数が一致しません。");
            }

            if (match.IsValid && !state.IsFinished)
            {
                report.AddError($"対局{matchIndex + 1}: 正常終了扱いですが、再生後の対局が終了していません。");
            }
        }

        private static void InspectSearch(
            SelfPlaySearchRecord search,
            GameMove selectedMove,
            IReadOnlyList<GameMove> legalMoves,
            string location,
            SelfPlayInspectionReport report)
        {
            if (search.TotalVisits != search.CompletedIterations)
            {
                report.AddError($"{location}: 探索回数と訪問回数の合計が一致しません。");
            }

            var uniqueMoves = new HashSet<GameMove>();
            bool containsSelected = false;
            foreach (SelfPlayPolicyEntry entry in search.Policy)
            {
                if (!uniqueMoves.Add(entry.Move))
                {
                    report.AddError($"{location}: 探索分布に同じ手が重複しています: {entry.Move}");
                }

                if (!Contains(legalMoves, entry.Move))
                {
                    report.AddError($"{location}: 探索分布に不正な手があります: {entry.Move}");
                }

                if (entry.Move.Equals(selectedMove)) containsSelected = true;
                if (entry.MeanValue < -1d || entry.MeanValue > 1d)
                {
                    report.AddError($"{location}: 平均評価が-1～+1の範囲外です。");
                }
            }

            if (!containsSelected)
            {
                report.AddError($"{location}: 実際に選んだ手が探索分布にありません。");
            }

            if (uniqueMoves.Count != legalMoves.Count)
            {
                report.AddWarning($"{location}: 探索分布に含まれない合法手があります。");
            }
        }

        private static bool Contains(IReadOnlyList<GameMove> moves, GameMove target)
        {
            foreach (GameMove move in moves)
            {
                if (move.Equals(target)) return true;
            }

            return false;
        }
    }
}
