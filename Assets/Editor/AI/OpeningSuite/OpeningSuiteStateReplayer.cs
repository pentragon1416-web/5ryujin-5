using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Goryujin.GameCore;

namespace Goryujin.AI.OpeningSuite
{
    public static class OpeningSuiteStateReplayer
    {
        public static GameState Replay(OpeningSuiteEntry entry, GameRules rules = null)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            rules = rules ?? new GameRules();
            var state = new GameState();
            if (entry.moves == null || entry.moves.Length != entry.plyCount)
            {
                throw new InvalidDataException(entry.openingId + ": 手数と手列件数が一致しません。");
            }

            for (int i = 0; i < entry.moves.Length; i++)
            {
                OpeningMoveData record = entry.moves[i]
                    ?? throw new InvalidDataException(entry.openingId + ": 空の着手があります。");
                if (record.ply != i + 1 || record.player != state.CurrentPlayer)
                {
                    throw new InvalidDataException(entry.openingId + ": 手番号または手番が不正です。");
                }

                GameMove move = record.ToGameMove();
                if (move.PieceType == PieceType.td)
                {
                    throw new InvalidDataException(entry.openingId + ": 序盤手列にtdは使用できません。");
                }

                if (!rules.TryApplyMove(state, move, out GameResult result))
                {
                    throw new InvalidDataException(
                        entry.openingId + ": " + record.ply + "手目を再生できません: "
                        + result.RejectionReason);
                }

                if (state.IsFinished)
                {
                    throw new InvalidDataException(entry.openingId + ": 序盤中に勝敗が確定しました。");
                }
            }

            if (state.CurrentPlayer != entry.expectedCurrentPlayer)
            {
                throw new InvalidDataException(entry.openingId + ": 再開手番が一致しません。");
            }

            string actualHash = ComputeStateSha256(state);
            if (!string.IsNullOrEmpty(entry.stateSha256)
                && !string.Equals(actualHash, entry.stateSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(entry.openingId + ": 局面SHA-256が一致しません。");
            }

            return state;
        }

        public static string ComputeStateSha256(GameState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var builder = new StringBuilder(24000);
            builder.Append(GameState.RulesVersion).Append('|')
                .Append(state.CurrentPlayer ? '1' : '0').Append('|')
                .Append(state.Player1ReachY).Append('|')
                .Append(state.Player2ReachY).Append('|')
                .Append(state.ConsecutivePasses).Append('|')
                .Append(state.MoveCount).Append('|')
                .Append((int)state.Status).Append('|')
                .Append((int)state.TerminationReason).Append('|')
                .Append(state.OccupiedCellCount).Append('\n');

            for (int y = 0; y < GameState.BoardHeight; y++)
            {
                for (int x = 0; x < GameState.BoardWidth; x++)
                {
                    if (state.TryGetCell(x, y, out BoardCell cell))
                    {
                        builder.Append(cell.Player ? '1' : '0').Append(':').Append(cell.DragonId);
                    }
                    else
                    {
                        builder.Append('.');
                    }
                    builder.Append(';');
                }
                builder.Append('\n');
            }

            foreach (bool player in new[] { false, true })
            {
                foreach (PieceType piece in PieceShapeCatalog.NormalPieceTypes)
                {
                    builder.Append(player ? '1' : '0').Append(':').Append((int)piece).Append(':')
                        .Append(state.GetRemainingPieces(player, piece)).Append(';');
                }
                builder.Append('\n');
            }

            foreach (MagnetInfo magnet in state.GetMagnets()
                         .OrderBy(item => item.Player)
                         .ThenBy(item => item.DragonId)
                         .ThenBy(item => item.Position.Y2)
                         .ThenBy(item => item.Position.X2))
            {
                builder.Append(magnet.Player ? '1' : '0').Append(':')
                    .Append(magnet.DragonId).Append(':')
                    .Append(magnet.Position.X2).Append(':')
                    .Append(magnet.Position.Y2).Append(';');
            }

            return OpeningSuiteStorage.ComputeTextSha256(builder.ToString());
        }

        public static string ComputeLegalMoveSha256(GameState state, GameRules rules)
        {
            var builder = new StringBuilder();
            foreach (GameMove move in rules.GetLegalMoves(state))
            {
                builder.Append(MoveKey(move)).Append('\n');
            }
            return OpeningSuiteStorage.ComputeTextSha256(builder.ToString());
        }

        public static string ComputeCanonicalMirrorSha256(
            IReadOnlyList<OpeningMoveData> moves,
            PieceShapeCatalog catalog,
            GameRules rules)
        {
            GameState original = ReplayMoves(moves, rules, false, catalog);
            GameState mirrored = ReplayMoves(moves, rules, true, catalog);
            string originalHash = ComputeStateSha256(original);
            string mirroredHash = ComputeStateSha256(mirrored);
            return string.CompareOrdinal(originalHash, mirroredHash) <= 0 ? originalHash : mirroredHash;
        }

        public static void ValidateManifest(OpeningSuiteManifest manifest, GameRules rules = null)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            rules = rules ?? new GameRules();
            if (manifest.formatVersion != OpeningSuiteDefinition.FormatVersion
                || manifest.suiteId != OpeningSuiteDefinition.SuiteId
                || manifest.rulesVersion != GameState.RulesVersion
                || manifest.randomVersion != DeterministicRandom.Version
                || manifest.generatorVersion != OpeningSuiteDefinition.GeneratorVersion
                || manifest.masterSeed != OpeningSuiteDefinition.MasterSeed
                || manifest.candidateCountPerPly != OpeningSuiteDefinition.CandidateCountPerPly)
            {
                throw new InvalidDataException("スイートの版または生成条件が一致しません。");
            }

            if (manifest.openings == null
                || manifest.openings.Length != OpeningSuiteDefinition.OpeningCount)
            {
                throw new InvalidDataException("固定局面数が24ではありません。");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var stateHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var canonicalHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<int, int>();
            int player1ToMove = 0;
            int player2ToMove = 0;
            foreach (OpeningSuiteEntry entry in manifest.openings)
            {
                if (entry == null || !ids.Add(entry.openingId))
                {
                    throw new InvalidDataException("局面IDが空または重複しています。");
                }

                if (entry.plyCount < OpeningSuiteDefinition.FirstPlyCount
                    || entry.plyCount > OpeningSuiteDefinition.LastPlyCount)
                {
                    throw new InvalidDataException(entry.openingId + ": 序盤手数が範囲外です。");
                }

                counts.TryGetValue(entry.plyCount, out int count);
                counts[entry.plyCount] = count + 1;
                if (entry.expectedCurrentPlayer) player2ToMove++; else player1ToMove++;
                GameState state = Replay(entry, rules);
                if (state.IsFinished || HasImmediateWin(state, false, rules) || HasImmediateWin(state, true, rules))
                {
                    throw new InvalidDataException(entry.openingId + ": 終局または即時勝敗局面です。");
                }

                if (CountNormalPlacements(state, false, rules) == 0
                    || CountNormalPlacements(state, true, rules) == 0)
                {
                    throw new InvalidDataException(entry.openingId + ": 通常の合法手がない陣営があります。");
                }

                string canonical = ComputeCanonicalMirrorSha256(entry.moves, rules.ShapeCatalog, rules);
                if (!string.Equals(canonical, entry.canonicalMirrorSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(entry.openingId + ": 対称正規化SHA-256が一致しません。");
                }

                if (!stateHashes.Add(entry.stateSha256) || !canonicalHashes.Add(canonical))
                {
                    throw new InvalidDataException(entry.openingId + ": 重複または左右鏡像重複です。");
                }
            }

            for (int ply = OpeningSuiteDefinition.FirstPlyCount;
                 ply <= OpeningSuiteDefinition.LastPlyCount;
                 ply++)
            {
                if (!counts.TryGetValue(ply, out int count)
                    || count != OpeningSuiteDefinition.OpeningsPerPly)
                {
                    throw new InvalidDataException(ply + "手局面が4種類ではありません。");
                }
            }

            if (player1ToMove != 12 || player2ToMove != 12)
            {
                throw new InvalidDataException("再開手番が12対12ではありません。");
            }
        }

        public static bool HasImmediateWin(GameState state, bool player, GameRules rules)
        {
            foreach (GameMove move in rules.GetLegalTouchdownMoves(state, player))
            {
                if (rules.TryApplyMoveForPlayer(state, player, move, out _, out GameResult result)
                    && result.Winner == player)
                {
                    return true;
                }
            }
            return false;
        }

        public static int CountNormalPlacements(GameState state, bool player, GameRules rules)
        {
            return rules.GetLegalMoves(state, player).Count(move =>
                !move.IsPass && move.PieceType != PieceType.td);
        }

        public static string MoveKey(GameMove move)
        {
            return move.IsPass
                ? "Pass"
                : ((int)move.PieceType).ToString(CultureInfo.InvariantCulture) + ":"
                  + move.Orientation.ToString(CultureInfo.InvariantCulture) + ":"
                  + move.X.ToString(CultureInfo.InvariantCulture) + ":"
                  + move.Y.ToString(CultureInfo.InvariantCulture);
        }

        private static GameState ReplayMoves(
            IReadOnlyList<OpeningMoveData> moves,
            GameRules rules,
            bool mirror,
            PieceShapeCatalog catalog)
        {
            var state = new GameState();
            for (int i = 0; i < moves.Count; i++)
            {
                OpeningMoveData record = moves[i];
                if (record.player != state.CurrentPlayer)
                {
                    throw new InvalidDataException("対称検査中の手番が一致しません。");
                }
                GameMove move = record.ToGameMove();
                if (mirror) move = PolicyValueFeatureEncoder.MirrorMoveHorizontally(move, catalog);
                if (!rules.TryApplyMove(state, move, out GameResult result))
                {
                    throw new InvalidDataException("左右反転手列を再生できません: " + result.RejectionReason);
                }
            }
            return state;
        }
    }
}
