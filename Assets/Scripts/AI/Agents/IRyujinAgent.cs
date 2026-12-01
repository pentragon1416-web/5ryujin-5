using System.Collections.Generic;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 画面を使わず、合法手の中から1手を選ぶCPUの共通インターフェースです。
    /// </summary>
    public interface IRyujinAgent
    {
        string Id { get; }

        GameMove SelectMove(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            GameRules rules,
            DeterministicRandom random);
    }

    /// <summary>
    /// 手を選んだ直後の探索結果を自己対戦データへ渡せるCPUです。
    /// </summary>
    public interface ISearchStatisticsProvider
    {
        MctsSearchStatistics LastSearchStatistics { get; }
    }
}
