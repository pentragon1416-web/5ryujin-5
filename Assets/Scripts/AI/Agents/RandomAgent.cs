using System;
using System.Collections.Generic;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 合法手から等確率で1手を選ぶ、動作確認用の基準CPUです。
    /// </summary>
    public sealed class RandomAgent : IRyujinAgent
    {
        public string Id { get; }

        public RandomAgent(string id = "random-v1")
        {
            Id = string.IsNullOrWhiteSpace(id) ? "random-v1" : id;
        }

        public GameMove SelectMove(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            GameRules rules,
            DeterministicRandom random)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (legalMoves == null || legalMoves.Count == 0)
            {
                throw new ArgumentException("合法手がありません。", nameof(legalMoves));
            }

            if (rules == null)
            {
                throw new ArgumentNullException(nameof(rules));
            }

            if (random == null)
            {
                throw new ArgumentNullException(nameof(random));
            }

            return legalMoves[random.Next(legalMoves.Count)];
        }
    }
}
