using System;
using System.Collections.Generic;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    public enum ArrivalOwner { Unreachable, Player1, Player2 }
    public enum ConnectionDirection { Left, Right, Down, Up }

    /// <summary>通常は着手回数、妨害込みでは追加コストを含む距離。既存の自駒は0。</summary>
    public sealed class PlayerArrivalMap
    {
        public const int Unreachable = int.MaxValue;
        private readonly int[,,] connections = new int[GameState.BoardWidth, GameState.BoardHeight, 4];
        private readonly int[,] cells = new int[GameState.BoardWidth, GameState.BoardHeight];

        internal PlayerArrivalMap()
        {
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    cells[x, y] = Unreachable;
                    for (int d = 0; d < 4; d++) connections[x, y, d] = Unreachable;
                }
        }

        public int GetDistance(int x, int y)
        {
            CheckCell(x, y);
            return cells[x, y];
        }

        /// <summary>接続端を用意するまでの距離。通常は手数、妨害込みでは追加コストを含む。</summary>
        public int GetConnectionDistance(int x, int y, ConnectionDirection direction)
        {
            CheckCell(x, y);
            if ((int)direction < 0 || (int)direction >= 4) throw new ArgumentOutOfRangeException(nameof(direction));
            return connections[x, y, (int)direction];
        }

        internal void ReachCell(int x, int y, int distance) => cells[x, y] = Math.Min(cells[x, y], distance);

        internal bool ReachConnection(int x, int y, int direction, int distance)
        {
            if (connections[x, y, direction] <= distance) return false;
            connections[x, y, direction] = distance;
            return true;
        }

        internal static void CheckCell(int x, int y)
        {
            if (x < 0 || x >= GameState.BoardWidth) throw new ArgumentOutOfRangeException(nameof(x));
            if (y < 0 || y >= GameState.BoardHeight) throw new ArgumentOutOfRangeException(nameof(y));
        }
    }

    public sealed class ArrivalMap
    {
        public PlayerArrivalMap Player1 { get; }
        public PlayerArrivalMap Player2 { get; }
        public bool CurrentPlayer { get; }

        internal ArrivalMap(PlayerArrivalMap player1, PlayerArrivalMap player2, bool currentPlayer)
        {
            Player1 = player1;
            Player2 = player2;
            CurrentPlayer = currentPlayer;
        }

        public ArrivalOwner GetOwner(int x, int y)
        {
            int first = Player1.GetDistance(x, y);
            int second = Player2.GetDistance(x, y);
            if (first == PlayerArrivalMap.Unreachable && second == PlayerArrivalMap.Unreachable)
                return ArrivalOwner.Unreachable;
            if (first == second) return CurrentPlayer ? ArrivalOwner.Player2 : ArrivalOwner.Player1;
            return first < second ? ArrivalOwner.Player1 : ArrivalOwner.Player2;
        }
    }

    /// <summary>先着判定の元になる距離と、その先着範囲を固定して再計算した距離。</summary>
    public sealed class InterferenceArrivalMap
    {
        public ArrivalMap FirstArrival { get; }
        public ArrivalMap WithInterference { get; }

        internal InterferenceArrivalMap(ArrivalMap firstArrival, ArrivalMap withInterference)
        {
            FirstArrival = firstArrival;
            WithInterference = withInterference;
        }
    }

    /// <summary>
    /// 1手目は正式な合法手。以降はマス＋接続端の向きによる距離順探索。
    /// 妨害込みでは評価上の距離と実配置数を分けて追跡する。
    /// 現盤面は固定し、仮想経路の過去の駒との接触・重なりと種類別消費を省略する近似。
    /// Pは合法な開始配置だけ、TDは終端だけに用いる。入力局面を変更しない。
    /// </summary>
    public sealed class ArrivalMapCalculator
    {
        public const int InterferencePlacementPenalty = 1;
        private static readonly int[] Dx = { -1, 1, 0, 0 };
        private static readonly int[] Dy = { 0, 0, -1, 1 };
        private readonly GameRules rules;
        private readonly List<Continuation>[] continuations;

        public ArrivalMapCalculator(GameRules rules = null)
        {
            this.rules = rules ?? new GameRules();
            continuations = BuildContinuations(this.rules.ShapeCatalog);
        }

        public ArrivalMap Calculate(GameState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            return new ArrivalMap(Calculate(state, false), Calculate(state, true), state.CurrentPlayer);
        }

        public PlayerArrivalMap Calculate(GameState state, bool player)
        {
            return Calculate(state, player, null);
        }

        public InterferenceArrivalMap CalculateWithInterference(GameState state)
        {
            return CalculateWithInterference(state, Calculate(state));
        }

        /// <summary>
        /// 相手の先着マスを含む配置に追加コストを与え、双方を1回ずつ再計算する。
        /// 先着範囲は①②から固定する。実際の盤面や合法性は変更しない。
        /// </summary>
        public InterferenceArrivalMap CalculateWithInterference(GameState state, ArrivalMap firstArrival)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (firstArrival == null) throw new ArgumentNullException(nameof(firstArrival));
            if (firstArrival.CurrentPlayer != state.CurrentPlayer)
                throw new ArgumentException("先着判定には同じ局面の計算結果を指定してください。", nameof(firstArrival));
            var riskForFirst = new bool[GameState.BoardWidth, GameState.BoardHeight];
            var riskForSecond = new bool[GameState.BoardWidth, GameState.BoardHeight];
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    ArrivalOwner owner = firstArrival.GetOwner(x, y);
                    riskForFirst[x, y] = owner == ArrivalOwner.Player2;
                    riskForSecond[x, y] = owner == ArrivalOwner.Player1;
                }
            var recalculated = new ArrivalMap(
                Calculate(state, false, riskForFirst), Calculate(state, true, riskForSecond), state.CurrentPlayer);
            return new InterferenceArrivalMap(firstArrival, recalculated);
        }

        private PlayerArrivalMap Calculate(GameState state, bool player, bool[,] risk)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var map = new PlayerArrivalMap();
            var available = new HashSet<PieceType> { PieceType.td };
            int budget = 1; // 残り通常駒＋最後のTD。種類別の使い切りは追跡しない。
            foreach (PieceType type in PieceShapeCatalog.NormalPieceTypes)
            {
                int stock = state.GetRemainingPieces(player, type);
                budget += stock;
                if (type != PieceType.P && stock > 0) available.Add(type);
            }
            var frontier = new EndpointFrontier(map, budget, risk != null);
            var allowed = new bool[GameState.BoardWidth, GameState.BoardHeight];
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    bool valid = !state.TryGetCell(x, y, out _);
                    for (int d = 0; d < 4 && valid; d++)
                        if (state.TryGetCell(x + Dx[d], y + Dy[d], out BoardCell neighbor) && neighbor.Player == player)
                            valid = false;
                    allowed[x, y] = valid;
                }
            var active = new List<Continuation>[4];
            for (int d = 0; d < 4; d++)
                active[d] = continuations[d].FindAll(item => available.Contains(item.PieceType));

            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                    if (state.TryGetCell(x, y, out BoardCell cell) && cell.Player == player)
                        map.ReachCell(x, y, 0);

            foreach (MagnetInfo magnet in state.GetMagnets())
            {
                if (magnet.Player != player) continue;
                for (int d = 0; d < 4; d++)
                {
                    int x2 = magnet.Position.X2 - Dx[d];
                    int y2 = magnet.Position.Y2 - Dy[d];
                    if ((x2 & 1) != 0 || (y2 & 1) != 0) continue;
                    int x = x2 / 2, y = y2 / 2;
                    if (state.TryGetCell(x, y, out BoardCell cell) && cell.Player == player)
                        map.ReachConnection(x, y, d, 0);
                }
            }

            // 既存の先端・P発生源とも、最初の配置は既存ルールで検証する。
            foreach (GameMove move in rules.GetLegalMoves(state, player))
            {
                if (move.IsPass) continue;
                rules.ShapeCatalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation shape);
                // P・通常駒・TDとも、1枚に危険マスが複数あっても追加は1回。
                int cost = 1;
                if (risk != null)
                    foreach (GridPoint tile in shape.Tiles)
                        if (risk[tile.X + move.X, tile.Y + move.Y]) { cost += InterferencePlacementPenalty; break; }
                AddPlacement(state, map, frontier, shape, move.X, move.Y, cost);
            }

            while (frontier.TryDequeue(out Endpoint source))
            {
                if (source.Steps >= budget) continue;
                foreach (Continuation next in active[source.Direction])
                {
                    bool valid = true;
                    bool contested = false;
                    foreach (GridPoint tile in next.Tiles)
                    {
                        int x = source.X + tile.X, y = source.Y + tile.Y;
                        if (!Inside(x, y) || !allowed[x, y]) { valid = false; break; }
                        contested |= risk != null && risk[x, y];
                    }
                    if (!valid) continue;
                    int distance = source.Distance + 1 + (contested ? InterferencePlacementPenalty : 0);
                    foreach (GridPoint tile in next.Tiles)
                        map.ReachCell(source.X + tile.X, source.Y + tile.Y, distance);
                    foreach (Endpoint output in next.Outputs)
                    {
                        int x = source.X + output.X, y = source.Y + output.Y;
                        int nx = x + Dx[output.Direction], ny = y + Dy[output.Direction];
                        if (!Inside(nx, ny) || state.TryGetCell(nx, ny, out _)) continue;
                        frontier.Add(new Endpoint(x, y, output.Direction, distance, source.Steps + 1));
                    }
                }
            }
            return map;
        }

        // 盤面に依存しない接続形状は、探索前に方向別に計算して使い回す。
        private static List<Continuation>[] BuildContinuations(PieceShapeCatalog catalog)
        {
            var result = new List<Continuation>[4];
            var types = new List<PieceType>(PieceShapeCatalog.NormalPieceTypes) { PieceType.td };
            for (int d = 0; d < 4; d++)
            {
                result[d] = new List<Continuation>();
                foreach (PieceType type in types)
                {
                    if (type == PieceType.P) continue;
                    foreach (PieceOrientation shape in catalog.GetOrientations(type))
                        foreach (MagnetPoint input in shape.Magnets)
                        {
                            int ox2 = Dx[d] - input.X2, oy2 = Dy[d] - input.Y2;
                            if ((ox2 & 1) != 0 || (oy2 & 1) != 0) continue;
                            int ox = ox2 / 2, oy = oy2 / 2;
                            var tiles = new GridPoint[shape.Tiles.Count];
                            int contacts = 0;
                            bool overlaps = false, reachesNext = false;
                            for (int i = 0; i < tiles.Length; i++)
                            {
                                int x = shape.Tiles[i].X + ox, y = shape.Tiles[i].Y + oy;
                                tiles[i] = new GridPoint(x, y);
                                overlaps |= x == 0 && y == 0;
                                reachesNext |= x == Dx[d] && y == Dy[d];
                                if (Math.Abs(x) + Math.Abs(y) == 1) contacts++;
                            }
                            if (overlaps || !reachesNext || contacts != 1) continue;
                            var outputs = new List<Endpoint>();
                            if (type != PieceType.td)
                                foreach (MagnetPoint magnet in shape.Magnets)
                                {
                                    if (magnet.Equals(input)) continue;
                                    int mx2 = magnet.X2 + ox * 2, my2 = magnet.Y2 + oy * 2;
                                    foreach (GridPoint tile in tiles)
                                        for (int direction = 0; direction < 4; direction++)
                                        {
                                            if (tile.X * 2 + Dx[direction] != mx2 || tile.Y * 2 + Dy[direction] != my2) continue;
                                            var neighbor = new GridPoint(tile.X + Dx[direction], tile.Y + Dy[direction]);
                                            if (Array.IndexOf(tiles, neighbor) < 0)
                                                outputs.Add(new Endpoint(tile.X, tile.Y, direction, 0));
                                        }
                                }
                            result[d].Add(new Continuation(type, tiles, outputs.ToArray()));
                        }
                }
            }
            return result;
        }

        private static void AddPlacement(GameState state, PlayerArrivalMap map, EndpointFrontier frontier,
            PieceOrientation shape, int ox, int oy, int distance)
        {
            foreach (GridPoint tile in shape.Tiles) map.ReachCell(tile.X + ox, tile.Y + oy, distance);
            if (shape.PieceType == PieceType.td) return;
            foreach (MagnetPoint magnet in shape.Magnets)
                foreach (GridPoint tile in shape.Tiles)
                    for (int d = 0; d < 4; d++)
                    {
                        if (tile.X * 2 + Dx[d] != magnet.X2 || tile.Y * 2 + Dy[d] != magnet.Y2) continue;
                        int x = tile.X + ox, y = tile.Y + oy;
                        int nx = x + Dx[d], ny = y + Dy[d];
                        if (!Inside(nx, ny) || state.TryGetCell(nx, ny, out _)) continue;
                        // 既存盤面にある接続元、および駒自身に塞がれた端からは伸ばさない。
                        bool blocked = false;
                        foreach (GridPoint other in shape.Tiles)
                            if (other.X + ox == nx && other.Y + oy == ny) { blocked = true; break; }
                        if (!blocked) frontier.Add(new Endpoint(x, y, d, distance, 1));
                    }
        }

        private static bool Inside(int x, int y) => x >= 0 && x < GameState.BoardWidth && y >= 0 && y < GameState.BoardHeight;

        private sealed class Continuation
        {
            public readonly PieceType PieceType;
            public readonly GridPoint[] Tiles;
            public readonly Endpoint[] Outputs;
            public Continuation(PieceType pieceType, GridPoint[] tiles, Endpoint[] outputs)
            { PieceType = pieceType; Tiles = tiles; Outputs = outputs; }
        }

        private readonly struct Endpoint
        {
            public readonly int X, Y, Direction, Distance, Steps;
            public Endpoint(int x, int y, int direction, int distance, int steps = 0)
            { X = x; Y = y; Direction = direction; Distance = distance; Steps = steps; }
        }

        // 辺のコストが1または2のため、距離順のバケットでダイクストラ探索する。
        // 距離と実配置数を分離し、安価でも残り駒を使い切る経路が短い経路を消さないようにする。
        private sealed class EndpointFrontier
        {
            private readonly PlayerArrivalMap map;
            private readonly int budget;
            private readonly Queue<Endpoint>[] buckets;
            private readonly int[,,,] costs;
            private int current;

            public EndpointFrontier(PlayerArrivalMap map, int budget, bool weighted)
            {
                this.map = map;
                this.budget = budget;
                buckets = new Queue<Endpoint>[budget * (1 + InterferencePlacementPenalty) + 1];
                if (weighted) costs = new int[GameState.BoardWidth, GameState.BoardHeight, 4, budget + 1];
            }

            public void Add(Endpoint item)
            {
                if (costs == null)
                {
                    if (!map.ReachConnection(item.X, item.Y, item.Direction, item.Distance)) return;
                }
                else
                {
                    // 0は未到達。保存値をcost+1とし、指定手数以下での最安値を保持する。
                    int cost = item.Distance + 1;
                    int previous = costs[item.X, item.Y, item.Direction, item.Steps];
                    if (previous != 0 && previous <= cost) return;
                    for (int s = item.Steps; s <= budget; s++)
                    {
                        previous = costs[item.X, item.Y, item.Direction, s];
                        if (previous != 0 && previous <= cost) break;
                        costs[item.X, item.Y, item.Direction, s] = cost;
                    }
                    map.ReachConnection(item.X, item.Y, item.Direction, item.Distance);
                }
                if (buckets[item.Distance] == null) buckets[item.Distance] = new Queue<Endpoint>();
                buckets[item.Distance].Enqueue(item);
            }

            public bool TryDequeue(out Endpoint item)
            {
                while (current < buckets.Length)
                {
                    if (buckets[current] == null || buckets[current].Count == 0) { current++; continue; }
                    item = buckets[current].Dequeue();
                    if (costs != null && (costs[item.X, item.Y, item.Direction, item.Steps] < item.Distance + 1
                        || (item.Steps > 1 && costs[item.X, item.Y, item.Direction, item.Steps - 1] != 0
                            && costs[item.X, item.Y, item.Direction, item.Steps - 1] <= item.Distance + 1))) continue;
                    return true;
                }
                item = default;
                return false;
            }
        }
    }
}
