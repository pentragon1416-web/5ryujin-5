using System;
using System.Collections.Generic;

namespace Goryujin.GameCore
{
    /// <summary>
    /// 画面なしで1局を再開するために必要な状態を保持します。
    /// </summary>
    public sealed class GameState
    {
        public const int BoardWidth = 60;
        public const int BoardHeight = 30;
        public const int InitialStockPerPiece = 5;
        public const string RulesVersion = "goryujin-rules-v1";

        private const int EmptyOwner = -1;
        private readonly int[,] owners;
        private readonly int[,] dragonIds;
        private readonly int[,] remainingPieces;
        private readonly Dictionary<MagnetPoint, DragonConnection> magnets;
        private readonly Dictionary<DragonKey, List<GridPoint>> startingPieces;
        private readonly int[] nextDragonIds;

        public bool CurrentPlayer { get; internal set; }
        public int Player1ReachY { get; internal set; }
        public int Player2ReachY { get; internal set; }
        public int ConsecutivePasses { get; internal set; }
        public int MoveCount { get; internal set; }
        public GameStatus Status { get; internal set; }
        public GameTerminationReason TerminationReason { get; internal set; }
        public int OccupiedCellCount { get; internal set; }

        public int Player1Depth => Player1ReachY;
        public int Player2Depth => (BoardHeight - 1) - Player2ReachY;
        public bool IsFinished => Status != GameStatus.InProgress;

        public GameState()
        {
            owners = new int[BoardWidth, BoardHeight];
            dragonIds = new int[BoardWidth, BoardHeight];
            remainingPieces = new int[2, Enum.GetValues(typeof(PieceType)).Length];
            magnets = new Dictionary<MagnetPoint, DragonConnection>();
            startingPieces = new Dictionary<DragonKey, List<GridPoint>>();
            nextDragonIds = new int[2];

            for (int x = 0; x < BoardWidth; x++)
            {
                for (int y = 0; y < BoardHeight; y++)
                {
                    owners[x, y] = EmptyOwner;
                    dragonIds[x, y] = -1;
                }
            }

            foreach (PieceType type in PieceShapeCatalog.NormalPieceTypes)
            {
                remainingPieces[0, (int)type] = InitialStockPerPiece;
                remainingPieces[1, (int)type] = InitialStockPerPiece;
            }

            CurrentPlayer = false;
            Player1ReachY = 0;
            Player2ReachY = BoardHeight - 1;
            Status = GameStatus.InProgress;
            TerminationReason = GameTerminationReason.None;
        }

        private GameState(GameState source)
        {
            owners = (int[,])source.owners.Clone();
            dragonIds = (int[,])source.dragonIds.Clone();
            remainingPieces = (int[,])source.remainingPieces.Clone();
            magnets = new Dictionary<MagnetPoint, DragonConnection>(source.magnets);
            startingPieces = new Dictionary<DragonKey, List<GridPoint>>();
            foreach (KeyValuePair<DragonKey, List<GridPoint>> pair in source.startingPieces)
            {
                startingPieces.Add(pair.Key, new List<GridPoint>(pair.Value));
            }

            nextDragonIds = (int[])source.nextDragonIds.Clone();
            CurrentPlayer = source.CurrentPlayer;
            Player1ReachY = source.Player1ReachY;
            Player2ReachY = source.Player2ReachY;
            ConsecutivePasses = source.ConsecutivePasses;
            MoveCount = source.MoveCount;
            Status = source.Status;
            TerminationReason = source.TerminationReason;
            OccupiedCellCount = source.OccupiedCellCount;
        }

        public GameState Clone()
        {
            return new GameState(this);
        }

        public bool TryGetCell(int x, int y, out BoardCell cell)
        {
            if (!IsInsideBoard(x, y) || owners[x, y] == EmptyOwner)
            {
                cell = default;
                return false;
            }

            cell = new BoardCell(owners[x, y] == 1, dragonIds[x, y]);
            return true;
        }

        public int GetRemainingPieces(bool player, PieceType pieceType)
        {
            return pieceType == PieceType.td ? 0 : remainingPieces[PlayerIndex(player), (int)pieceType];
        }

        public IReadOnlyList<MagnetInfo> GetMagnets()
        {
            var result = new List<MagnetInfo>(magnets.Count);
            foreach (KeyValuePair<MagnetPoint, DragonConnection> pair in magnets)
            {
                result.Add(new MagnetInfo(pair.Key, pair.Value.Player, pair.Value.DragonId));
            }

            return result;
        }

        public bool HasMagnet(int x2, int y2, bool player)
        {
            return magnets.TryGetValue(new MagnetPoint(x2, y2), out DragonConnection connection)
                && connection.Player == player;
        }

        internal static bool IsInsideBoard(int x, int y)
        {
            return x >= 0 && x < BoardWidth && y >= 0 && y < BoardHeight;
        }

        internal bool IsOccupied(int x, int y)
        {
            return owners[x, y] != EmptyOwner;
        }

        internal bool IsOccupiedBy(int x, int y, bool player)
        {
            return owners[x, y] == PlayerIndex(player);
        }

        internal bool TryGetMagnet(MagnetPoint point, out DragonConnection connection)
        {
            return magnets.TryGetValue(point, out connection);
        }

        internal IEnumerable<KeyValuePair<MagnetPoint, DragonConnection>> EnumerateMagnets()
        {
            return magnets;
        }

        internal int CreateDragon(bool player, IReadOnlyList<GridPoint> startingCells)
        {
            int playerIndex = PlayerIndex(player);
            int dragonId = nextDragonIds[playerIndex]++;
            startingPieces.Add(new DragonKey(player, dragonId), new List<GridPoint>(startingCells));
            return dragonId;
        }

        internal void SetCell(GridPoint point, bool player, int dragonId)
        {
            owners[point.X, point.Y] = PlayerIndex(player);
            dragonIds[point.X, point.Y] = dragonId;
            OccupiedCellCount++;
        }

        internal void RemoveStartingPiece(bool player, int dragonId)
        {
            var key = new DragonKey(player, dragonId);
            if (!startingPieces.TryGetValue(key, out List<GridPoint> cells))
            {
                return;
            }

            foreach (GridPoint point in cells)
            {
                if (owners[point.X, point.Y] != EmptyOwner)
                {
                    owners[point.X, point.Y] = EmptyOwner;
                    dragonIds[point.X, point.Y] = -1;
                    OccupiedCellCount--;
                }
            }

            startingPieces.Remove(key);
        }

        internal void ReplaceDragonMagnets(bool player, int dragonId, IReadOnlyList<MagnetPoint> newMagnets)
        {
            var remove = new List<MagnetPoint>();
            foreach (KeyValuePair<MagnetPoint, DragonConnection> pair in magnets)
            {
                if (pair.Value.Player == player && pair.Value.DragonId == dragonId)
                {
                    remove.Add(pair.Key);
                }
            }

            foreach (MagnetPoint point in remove)
            {
                magnets.Remove(point);
            }

            foreach (MagnetPoint point in newMagnets)
            {
                if (!magnets.ContainsKey(point))
                {
                    magnets.Add(point, new DragonConnection(player, dragonId));
                }
            }
        }

        internal void DecrementStock(bool player, PieceType pieceType)
        {
            remainingPieces[PlayerIndex(player), (int)pieceType]--;
        }

        private static int PlayerIndex(bool player)
        {
            return player ? 1 : 0;
        }
    }
}
