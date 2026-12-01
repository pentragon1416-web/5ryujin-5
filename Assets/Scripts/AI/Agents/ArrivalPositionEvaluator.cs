using System;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>妨害込みの距離差と元の先着範囲を、指定プレイヤーから見た-1～+1の評価へ変換する。</summary>
    public sealed class ArrivalPositionEvaluator
    {
        private readonly ArrivalMapCalculator calculator;
        private readonly bool useInterference;

        public ArrivalPositionEvaluator(GameRules rules, bool useInterference = true)
        {
            calculator = new ArrivalMapCalculator(rules ?? throw new ArgumentNullException(nameof(rules)));
            this.useInterference = useInterference;
        }

        public double Evaluate(GameState state, bool player)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (state.IsFinished)
                return (state.Status == GameStatus.Player2Won) == player ? 1d : -1d;

            ArrivalMap map = calculator.Calculate(state);
            ArrivalMap distanceMap = useInterference
                ? calculator.CalculateWithInterference(state, map).WithInterference
                : map;
            int firstGoal = GoalDistance(distanceMap.Player1, GameState.BoardHeight - 1);
            int secondGoal = GoalDistance(distanceMap.Player2, 0);
            double race;
            if (firstGoal == PlayerArrivalMap.Unreachable && secondGoal == PlayerArrivalMap.Unreachable)
                race = (state.Player1Depth - state.Player2Depth) / (double)(GameState.BoardHeight - 1);
            else if (firstGoal == PlayerArrivalMap.Unreachable) race = -1d;
            else if (secondGoal == PlayerArrivalMap.Unreachable) race = 1d;
            else race = (secondGoal - firstGoal) / (double)Math.Max(1, secondGoal + firstGoal);

            double territory = 0d, totalWeight = 0d;
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (state.TryGetCell(x, y, out _)) continue;
                    ArrivalOwner owner = map.GetOwner(x, y);
                    if (owner == ArrivalOwner.Unreachable) continue;
                    int distance = Math.Min(map.Player1.GetDistance(x, y), map.Player2.GetDistance(x, y));
                    // 遠い将来の広い範囲より、先に押さえられる近い範囲を重く見る。
                    double weight = 1d / (1d + distance);
                    territory += owner == ArrivalOwner.Player1 ? weight : -weight;
                    totalWeight += weight;
                }
            double value = race * 0.7d + (totalWeight > 0d ? territory / totalWeight : 0d) * 0.3d;
            value = Math.Max(-0.95d, Math.Min(0.95d, value));
            return player ? -value : value;
        }

        // TDでの勝利そのものではなく、相手側の端を占有するまでの近似距離。
        private static int GoalDistance(PlayerArrivalMap map, int goalY)
        {
            int distance = PlayerArrivalMap.Unreachable;
            for (int x = 0; x < GameState.BoardWidth; x++)
                distance = Math.Min(distance, map.GetDistance(x, goalY));
            return distance;
        }
    }
}
