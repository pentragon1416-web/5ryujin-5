using System;
using System.Collections.Generic;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    public enum SelfPlayTerminationReason
    {
        Touchdown,
        FourConsecutivePasses,
        MoveLimitReached,
        AgentReturnedNoMove,
        AgentReturnedIllegalMove,
        EngineRejectedLegalMove,
        Exception,
    }

    /// <summary>
    /// 自動対戦で実際に適用された1手です。
    /// </summary>
    public sealed class SelfPlayMoveRecord
    {
        public int Ply { get; }
        public bool Player { get; }
        public GameMove Move { get; }
        public SelfPlaySearchRecord Search { get; }
        public int? Outcome { get; }

        public SelfPlayMoveRecord(
            int ply,
            bool player,
            GameMove move,
            SelfPlaySearchRecord search = null,
            int? outcome = null)
        {
            if (ply <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ply));
            }

            if (outcome.HasValue && outcome.Value != -1 && outcome.Value != 1)
            {
                throw new ArgumentOutOfRangeException(nameof(outcome), "勝敗は-1または+1で指定します。");
            }

            Ply = ply;
            Player = player;
            Move = move ?? throw new ArgumentNullException(nameof(move));
            Search = search;
            Outcome = outcome;
        }
    }

    /// <summary>
    /// MCTSが候補手を調べた回数と、その候補から見た平均評価です。
    /// </summary>
    public sealed class SelfPlayPolicyEntry
    {
        public GameMove Move { get; }
        public int Visits { get; }
        public double MeanValue { get; }

        public SelfPlayPolicyEntry(GameMove move, int visits, double meanValue)
        {
            if (visits < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(visits));
            }

            if (double.IsNaN(meanValue) || double.IsInfinity(meanValue))
            {
                throw new ArgumentOutOfRangeException(nameof(meanValue));
            }

            Move = move ?? throw new ArgumentNullException(nameof(move));
            Visits = visits;
            MeanValue = meanValue;
        }
    }

    /// <summary>
    /// 1手を選ぶ直前に行った探索の教師データです。
    /// </summary>
    public sealed class SelfPlaySearchRecord
    {
        private readonly List<SelfPlayPolicyEntry> policy;

        public int CompletedIterations { get; }
        public IReadOnlyList<SelfPlayPolicyEntry> Policy => policy;
        public int TotalVisits { get; }

        public SelfPlaySearchRecord(int completedIterations, IEnumerable<SelfPlayPolicyEntry> policy)
        {
            if (completedIterations < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(completedIterations));
            }

            CompletedIterations = completedIterations;
            this.policy = new List<SelfPlayPolicyEntry>(policy ?? throw new ArgumentNullException(nameof(policy)));
            int totalVisits = 0;
            foreach (SelfPlayPolicyEntry entry in this.policy)
            {
                totalVisits = checked(totalVisits + entry.Visits);
            }

            TotalVisits = totalVisits;
        }

        internal static SelfPlaySearchRecord FromStatistics(MctsSearchStatistics statistics)
        {
            if (statistics == null)
            {
                return null;
            }

            var policy = new List<SelfPlayPolicyEntry>(statistics.Moves.Count);
            foreach (MctsMoveStatistics move in statistics.Moves)
            {
                policy.Add(new SelfPlayPolicyEntry(move.Move, move.Visits, move.MeanValue));
            }

            return new SelfPlaySearchRecord(statistics.CompletedIterations, policy);
        }
    }

    /// <summary>
    /// 1局分の棋譜と結果です。
    /// </summary>
    public sealed class SelfPlayMatchRecord
    {
        private readonly List<SelfPlayMoveRecord> moves;

        public int FormatVersion { get; }
        public string RulesVersion => GameState.RulesVersion;
        public string RandomVersion => DeterministicRandom.Version;
        public int Seed { get; }
        public string Player1AgentId { get; }
        public string Player2AgentId { get; }
        public IReadOnlyList<SelfPlayMoveRecord> Moves => moves;
        public GameStatus Status { get; }
        public bool? Winner { get; }
        public SelfPlayTerminationReason TerminationReason { get; }
        public string FailureMessage { get; }
        public int PassCount { get; }
        public int Player1Depth { get; }
        public int Player2Depth { get; }
        public bool IsCompleted => Status != GameStatus.InProgress;
        public bool IsValid => IsCompleted && string.IsNullOrEmpty(FailureMessage);

        public SelfPlayMatchRecord(
            int seed,
            string player1AgentId,
            string player2AgentId,
            IEnumerable<SelfPlayMoveRecord> moves,
            GameStatus status,
            SelfPlayTerminationReason terminationReason,
            string failureMessage,
            int passCount,
            int player1Depth,
            int player2Depth,
            int formatVersion = 2)
        {
            if (formatVersion <= 0 || formatVersion > 2)
            {
                throw new ArgumentOutOfRangeException(nameof(formatVersion));
            }

            FormatVersion = formatVersion;
            Seed = seed;
            Player1AgentId = player1AgentId ?? string.Empty;
            Player2AgentId = player2AgentId ?? string.Empty;
            this.moves = new List<SelfPlayMoveRecord>(moves ?? throw new ArgumentNullException(nameof(moves)));
            Status = status;
            Winner = status == GameStatus.Player1Won
                ? (bool?)false
                : status == GameStatus.Player2Won ? true : (bool?)null;
            TerminationReason = terminationReason;
            FailureMessage = failureMessage;
            PassCount = passCount;
            Player1Depth = player1Depth;
            Player2Depth = player2Depth;
        }
    }

    /// <summary>
    /// 複数局の結果と勝率集計です。
    /// </summary>
    public sealed class SelfPlaySeriesResult
    {
        private readonly List<SelfPlayMatchRecord> matches;
        private readonly Dictionary<string, int> agentWins = new Dictionary<string, int>();
        private readonly Dictionary<string, int> agentGames = new Dictionary<string, int>();
        private readonly Dictionary<SelfPlayTerminationReason, int> terminationCounts =
            new Dictionary<SelfPlayTerminationReason, int>();

        public IReadOnlyList<SelfPlayMatchRecord> Matches => matches;
        public int GameCount => matches.Count;
        public int CompletedCount { get; }
        public int FailureCount => GameCount - CompletedCount;
        public int Player1Wins { get; }
        public int Player2Wins { get; }
        public int TotalMoveCount { get; }
        public int TotalPassCount { get; }
        public double PassMoveRate => TotalMoveCount == 0
            ? 1d
            : (double)TotalPassCount / TotalMoveCount;

        public SelfPlaySeriesResult(IEnumerable<SelfPlayMatchRecord> matches)
        {
            this.matches = new List<SelfPlayMatchRecord>(matches ?? throw new ArgumentNullException(nameof(matches)));

            int completedCount = 0;
            int player1Wins = 0;
            int player2Wins = 0;
            int totalMoveCount = 0;
            int totalPassCount = 0;
            foreach (SelfPlayMatchRecord match in this.matches)
            {
                totalMoveCount = checked(totalMoveCount + match.Moves.Count);
                totalPassCount = checked(totalPassCount + match.PassCount);
                if (match.IsValid)
                {
                    completedCount++;
                }

                Increment(terminationCounts, match.TerminationReason);
                IncrementAgentGame(match.Player1AgentId);
                if (match.Player2AgentId != match.Player1AgentId)
                {
                    IncrementAgentGame(match.Player2AgentId);
                }

                if (!match.Winner.HasValue)
                {
                    continue;
                }

                if (match.Winner.Value)
                {
                    player2Wins++;
                    Increment(agentWins, match.Player2AgentId);
                }
                else
                {
                    player1Wins++;
                    Increment(agentWins, match.Player1AgentId);
                }
            }

            CompletedCount = completedCount;
            Player1Wins = player1Wins;
            Player2Wins = player2Wins;
            TotalMoveCount = totalMoveCount;
            TotalPassCount = totalPassCount;
        }

        public int GetAgentWins(string agentId)
        {
            return TryGet(agentWins, agentId);
        }

        public int GetTerminationCount(SelfPlayTerminationReason reason)
        {
            return terminationCounts.TryGetValue(reason, out int count) ? count : 0;
        }

        public double GetAgentWinRate(string agentId)
        {
            int games = TryGet(agentGames, agentId);
            return games == 0 ? 0d : (double)GetAgentWins(agentId) / games;
        }

        private void IncrementAgentGame(string agentId)
        {
            Increment(agentGames, agentId);
        }

        private static int TryGet(Dictionary<string, int> values, string key)
        {
            return key != null && values.TryGetValue(key, out int value) ? value : 0;
        }

        private static void Increment<TKey>(Dictionary<TKey, int> values, TKey key)
        {
            values[key] = values.TryGetValue(key, out int count) ? count + 1 : 1;
        }
    }
}
