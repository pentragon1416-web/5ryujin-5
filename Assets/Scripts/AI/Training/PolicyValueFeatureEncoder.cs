using System;
using System.Collections.Generic;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 局面と合法手を、PythonとUnityで共有する固定長の特徴量へ変換します。
    /// Player 2の手番では上下を反転し、常に手番側が下から上へ進む表現にそろえます。
    /// </summary>
    public static class PolicyValueFeatureEncoder
    {
        public const string TrainingDataVersion = "goryujin-training-data-v1";
        public const string StateVersion = "goryujin-state-v1";
        public const string ActionVersion = "goryujin-action-v1";
        public const string ModelVersion = "goryujin-policy-value-v1";

        public const int StateFeatureCount = 393;
        public const int MoveFeatureCount = 21;

        private const int RowFeatureOffset = 0;
        private const int ColumnFeatureOffset = 120;
        private const int StockFeatureOffset = 360;
        private const int ScalarFeatureOffset = 384;

        public static double[] EncodeState(GameState state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            bool perspective = state.CurrentPlayer;
            var features = new double[StateFeatureCount];
            var ownDragons = new HashSet<int>();
            var opponentDragons = new HashSet<int>();

            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (!state.TryGetCell(x, y, out BoardCell cell))
                    {
                        continue;
                    }

                    int relativeY = ToRelativeY(y, perspective);
                    bool own = cell.Player == perspective;
                    int channel = own ? 0 : 1;
                    features[RowFeatureOffset + (channel * GameState.BoardHeight) + relativeY]
                        += 1d / GameState.BoardWidth;
                    features[ColumnFeatureOffset + (channel * GameState.BoardWidth) + x]
                        += 1d / GameState.BoardHeight;
                    (own ? ownDragons : opponentDragons).Add(cell.DragonId);
                }
            }

            int ownMagnetCount = 0;
            int opponentMagnetCount = 0;
            foreach (MagnetInfo magnet in state.GetMagnets())
            {
                bool own = magnet.Player == perspective;
                int channel = own ? 2 : 3;
                int x = Clamp(magnet.Position.X2 / 2, 0, GameState.BoardWidth - 1);
                int y = Clamp(magnet.Position.Y2 / 2, 0, GameState.BoardHeight - 1);
                int relativeY = ToRelativeY(y, perspective);
                features[RowFeatureOffset + (channel * GameState.BoardHeight) + relativeY]
                    += 1d / GameState.BoardWidth;
                features[ColumnFeatureOffset + (channel * GameState.BoardWidth) + x]
                    += 1d / GameState.BoardHeight;

                if (own)
                {
                    ownMagnetCount++;
                }
                else
                {
                    opponentMagnetCount++;
                }
            }

            for (int i = 0; i < PieceShapeCatalog.NormalPieceTypes.Count; i++)
            {
                PieceType pieceType = PieceShapeCatalog.NormalPieceTypes[i];
                features[StockFeatureOffset + i]
                    = state.GetRemainingPieces(perspective, pieceType) / (double)GameState.InitialStockPerPiece;
                features[StockFeatureOffset + PieceShapeCatalog.NormalPieceTypes.Count + i]
                    = state.GetRemainingPieces(!perspective, pieceType) / (double)GameState.InitialStockPerPiece;
            }

            int ownDepth = perspective ? state.Player2Depth : state.Player1Depth;
            int opponentDepth = perspective ? state.Player1Depth : state.Player2Depth;
            features[ScalarFeatureOffset] = ownDepth / (double)(GameState.BoardHeight - 1);
            features[ScalarFeatureOffset + 1] = opponentDepth / (double)(GameState.BoardHeight - 1);
            features[ScalarFeatureOffset + 2] = Math.Min(4, state.ConsecutivePasses) / 4d;
            features[ScalarFeatureOffset + 3] = Math.Min(240, state.MoveCount) / 240d;
            features[ScalarFeatureOffset + 4]
                = state.OccupiedCellCount / (double)(GameState.BoardWidth * GameState.BoardHeight);
            features[ScalarFeatureOffset + 5] = Math.Min(20, ownDragons.Count) / 20d;
            features[ScalarFeatureOffset + 6] = Math.Min(20, opponentDragons.Count) / 20d;
            features[ScalarFeatureOffset + 7] = Math.Min(60, ownMagnetCount) / 60d;
            features[ScalarFeatureOffset + 8] = Math.Min(60, opponentMagnetCount) / 60d;
            return features;
        }

        public static double[] EncodeHorizontallyMirroredState(GameState state)
        {
            double[] features = EncodeState(state);
            for (int channel = 0; channel < 4; channel++)
            {
                int channelOffset = ColumnFeatureOffset + (channel * GameState.BoardWidth);
                for (int x = 0; x < GameState.BoardWidth / 2; x++)
                {
                    int mirroredX = GameState.BoardWidth - 1 - x;
                    double temporary = features[channelOffset + x];
                    features[channelOffset + x] = features[channelOffset + mirroredX];
                    features[channelOffset + mirroredX] = temporary;
                }
            }

            return features;
        }

        public static double[] EncodeMove(GameState state, GameMove move, PieceShapeCatalog catalog)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (move == null) throw new ArgumentNullException(nameof(move));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var features = new double[MoveFeatureCount];
            if (move.IsPass)
            {
                features[0] = 1d;
                return features;
            }

            features[1 + (int)move.PieceType] = 1d;
            features[14] = move.Orientation / 7d;
            features[15] = move.X / (double)(GameState.BoardWidth - 1);
            features[16] = ToRelativeY(move.Y, state.CurrentPlayer) / (double)(GameState.BoardHeight - 1);

            if (!catalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation orientation))
            {
                throw new ArgumentException($"駒の向きが不正です: {move}", nameof(move));
            }

            int minimumDepth = GameState.BoardHeight - 1;
            int maximumDepth = 0;
            foreach (GridPoint tile in orientation.Tiles)
            {
                int y = tile.Y + move.Y;
                int depth = state.CurrentPlayer ? (GameState.BoardHeight - 1) - y : y;
                minimumDepth = Math.Min(minimumDepth, depth);
                maximumDepth = Math.Max(maximumDepth, depth);
            }

            features[17] = minimumDepth / (double)(GameState.BoardHeight - 1);
            features[18] = maximumDepth / (double)(GameState.BoardHeight - 1);
            features[19] = move.PieceType == PieceType.td
                ? 0d
                : state.GetRemainingPieces(state.CurrentPlayer, move.PieceType)
                    / (double)GameState.InitialStockPerPiece;
            features[20] = move.PieceType == PieceType.td ? 1d : 0d;
            return features;
        }

        public static double[] EncodeHorizontallyMirroredMove(
            GameState state,
            GameMove move,
            PieceShapeCatalog catalog)
        {
            return EncodeMove(state, MirrorMoveHorizontally(move, catalog), catalog);
        }

        public static GameMove MirrorMoveHorizontally(GameMove move, PieceShapeCatalog catalog)
        {
            if (move == null) throw new ArgumentNullException(nameof(move));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (move.IsPass) return GameMove.Pass();

            if (!catalog.TryGetOrientation(
                    move.PieceType,
                    move.Orientation,
                    out PieceOrientation orientation))
            {
                throw new ArgumentException($"駒の向きが不正です: {move}", nameof(move));
            }

            int mirroredOrientation = catalog.GetOrientationIndex(
                move.PieceType,
                orientation.Rotation,
                !orientation.Flipped);
            return GameMove.Place(
                move.PieceType,
                mirroredOrientation,
                GameState.BoardWidth - 1 - move.X,
                move.Y);
        }

        private static int ToRelativeY(int y, bool player)
        {
            return player ? (GameState.BoardHeight - 1) - y : y;
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }
    }
}
