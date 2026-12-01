using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Goryujin.GameCore;

namespace Goryujin.AI.OpeningSuite
{
    public sealed class OpeningSuiteGenerationResult
    {
        public OpeningSuiteManifest Manifest { get; }
        public IReadOnlyList<OpeningCandidateAudit> Audit { get; }

        public OpeningSuiteGenerationResult(
            OpeningSuiteManifest manifest,
            IReadOnlyList<OpeningCandidateAudit> audit)
        {
            Manifest = manifest;
            Audit = audit;
        }
    }

    public sealed class OpeningCandidateAudit
    {
        public int PlyCount { get; set; }
        public int CandidateIndex { get; set; }
        public int Seed { get; set; }
        public bool Accepted { get; set; }
        public bool Selected { get; set; }
        public string Reason { get; set; }
        public string StateSha256 { get; set; }
        public string CanonicalSha256 { get; set; }
        public OpeningMetricsData Metrics { get; set; }
    }

    public static class OpeningSuiteGenerator
    {
        private const int MaximumForwardDepthDifference = 6;
        private const double MaximumLegalMoveRatio = 6d;
        private const int MaximumMagnetDifference = 6;

        public static OpeningSuiteGenerationResult Generate()
        {
            var rules = new GameRules();
            var selectedEntries = new List<OpeningSuiteEntry>(OpeningSuiteDefinition.OpeningCount);
            var audits = new List<OpeningCandidateAudit>();
            var selectedCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int globalOpeningIndex = 0;

            for (int plyCount = OpeningSuiteDefinition.FirstPlyCount;
                 plyCount <= OpeningSuiteDefinition.LastPlyCount;
                 plyCount++)
            {
                var candidates = new List<Candidate>();
                for (int index = 0; index < OpeningSuiteDefinition.CandidateCountPerPly; index++)
                {
                    int seed = unchecked(
                        OpeningSuiteDefinition.MasterSeed + (plyCount * 1000) + (index * 7919));
                    Candidate candidate = TryGenerateCandidate(plyCount, index, seed, rules);
                    candidates.Add(candidate);
                    audits.Add(candidate.Audit);
                }

                List<Candidate> eligible = candidates.Where(candidate => candidate.Eligible).ToList();
                List<Candidate> chosen = SelectDiverseCandidates(
                    eligible,
                    OpeningSuiteDefinition.OpeningsPerPly,
                    selectedCanonical);
                if (chosen.Count != OpeningSuiteDefinition.OpeningsPerPly)
                {
                    throw new InvalidOperationException(
                        plyCount + "手局面を4種類選定できませんでした。候補=" + eligible.Count);
                }

                chosen.Sort((left, right) => left.CandidateIndex.CompareTo(right.CandidateIndex));
                for (int localIndex = 0; localIndex < chosen.Count; localIndex++)
                {
                    Candidate candidate = chosen[localIndex];
                    candidate.Audit.Selected = true;
                    candidate.Audit.Reason = "selected";
                    globalOpeningIndex++;
                    selectedEntries.Add(new OpeningSuiteEntry
                    {
                        openingId = "opening-" + globalOpeningIndex.ToString("D2", CultureInfo.InvariantCulture)
                            + "-ply-" + plyCount.ToString(CultureInfo.InvariantCulture),
                        generationSeed = candidate.Seed,
                        matchSeed = unchecked(2030000000 + globalOpeningIndex),
                        plyCount = plyCount,
                        expectedCurrentPlayer = candidate.State.CurrentPlayer,
                        stateSha256 = candidate.StateHash,
                        canonicalMirrorSha256 = candidate.CanonicalHash,
                        metrics = candidate.Metrics,
                        moves = candidate.Moves.ToArray(),
                    });
                }
            }

            var manifest = new OpeningSuiteManifest
            {
                formatVersion = OpeningSuiteDefinition.FormatVersion,
                suiteId = OpeningSuiteDefinition.SuiteId,
                rulesVersion = GameState.RulesVersion,
                randomVersion = DeterministicRandom.Version,
                generatorVersion = OpeningSuiteDefinition.GeneratorVersion,
                masterSeed = OpeningSuiteDefinition.MasterSeed,
                candidateCountPerPly = OpeningSuiteDefinition.CandidateCountPerPly,
                selectionPolicy = OpeningSuiteDefinition.SelectionPolicy,
                openings = selectedEntries.ToArray(),
            };
            OpeningSuiteStateReplayer.ValidateManifest(manifest, rules);
            return new OpeningSuiteGenerationResult(manifest, audits);
        }

        public static string SaveArtifacts(string suitePath, OpeningSuiteGenerationResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            string fullSuitePath = Path.GetFullPath(suitePath);
            string directory = Path.GetDirectoryName(fullSuitePath);
            string hash = OpeningSuiteStorage.Save(fullSuitePath, result.Manifest);
            OpeningSuiteStorage.WriteUtf8(
                Path.Combine(directory, "opening_suite.sha256"),
                hash + "  opening_suite.json\n");
            OpeningSuiteStorage.WriteUtf8(
                Path.Combine(directory, "candidate_audit.csv"),
                BuildAuditCsv(result.Audit));
            OpeningSuiteStorage.WriteUtf8(
                Path.Combine(directory, "generation_manifest.txt"),
                "suiteId=" + result.Manifest.suiteId + "\n"
                + "rulesVersion=" + result.Manifest.rulesVersion + "\n"
                + "randomVersion=" + result.Manifest.randomVersion + "\n"
                + "generatorVersion=" + result.Manifest.generatorVersion + "\n"
                + "masterSeed=" + result.Manifest.masterSeed + "\n"
                + "candidateCountPerPly=" + result.Manifest.candidateCountPerPly + "\n"
                + "selectionPolicy=" + result.Manifest.selectionPolicy + "\n"
                + "suiteSha256=" + hash + "\n");
            return hash;
        }

        private static Candidate TryGenerateCandidate(
            int plyCount,
            int candidateIndex,
            int seed,
            GameRules rules)
        {
            var audit = new OpeningCandidateAudit
            {
                PlyCount = plyCount,
                CandidateIndex = candidateIndex,
                Seed = seed,
                Reason = "generated",
            };
            try
            {
                var state = new GameState();
                var random = new DeterministicRandom(seed);
                var moves = new List<OpeningMoveData>(plyCount);
                for (int ply = 1; ply <= plyCount; ply++)
                {
                    List<GameMove> legal = rules.GetLegalMoves(state)
                        .Where(move => !move.IsPass && move.PieceType != PieceType.td)
                        .OrderBy(move => (int)move.PieceType)
                        .ThenBy(move => move.Orientation)
                        .ThenBy(move => move.Y)
                        .ThenBy(move => move.X)
                        .ToList();
                    if (legal.Count == 0)
                    {
                        return Reject(audit, "no-normal-placement");
                    }

                    List<IGrouping<PieceType, GameMove>> buckets = legal
                        .GroupBy(move => move.PieceType)
                        .OrderBy(group => (int)group.Key)
                        .ToList();
                    IGrouping<PieceType, GameMove> bucket = buckets[random.Next(buckets.Count)];
                    List<GameMove> bucketMoves = bucket.ToList();
                    GameMove selected = bucketMoves[random.Next(bucketMoves.Count)];
                    bool movingPlayer = state.CurrentPlayer;
                    if (!rules.TryApplyMove(state, selected, out GameResult result))
                    {
                        return Reject(audit, "engine-rejected-legal-" + result.RejectionReason);
                    }
                    moves.Add(OpeningMoveData.FromMove(ply, movingPlayer, selected));
                    if (state.IsFinished)
                    {
                        return Reject(audit, "finished-during-opening");
                    }
                }

                OpeningMetricsData metrics = Measure(state, rules);
                string stateHash = OpeningSuiteStateReplayer.ComputeStateSha256(state);
                string canonical = OpeningSuiteStateReplayer.ComputeCanonicalMirrorSha256(
                    moves,
                    rules.ShapeCatalog,
                    rules);
                audit.StateSha256 = stateHash;
                audit.CanonicalSha256 = canonical;
                audit.Metrics = metrics;

                string rejection = GetQualityRejection(state, metrics, rules);
                if (rejection != null)
                {
                    return Reject(audit, rejection);
                }

                audit.Accepted = true;
                audit.Reason = "eligible";
                return new Candidate(
                    candidateIndex,
                    seed,
                    state,
                    moves,
                    stateHash,
                    canonical,
                    metrics,
                    audit,
                    true);
            }
            catch (Exception exception) when (!(exception is OutOfMemoryException))
            {
                return Reject(audit, "exception-" + exception.GetType().Name + "-" + exception.Message);
            }
        }

        private static string GetQualityRejection(
            GameState state,
            OpeningMetricsData metrics,
            GameRules rules)
        {
            if (state.IsFinished) return "finished";
            if (OpeningSuiteStateReplayer.HasImmediateWin(state, false, rules))
                return "player1-immediate-win";
            if (OpeningSuiteStateReplayer.HasImmediateWin(state, true, rules))
                return "player2-immediate-win";
            if (metrics.player1LegalPlacements == 0 || metrics.player2LegalPlacements == 0)
                return "no-normal-placement";
            if (metrics.forwardDepthDifference > MaximumForwardDepthDifference)
                return "extreme-forward-depth";
            if (metrics.legalMoveRatio > MaximumLegalMoveRatio)
                return "extreme-legal-move-ratio";
            if (metrics.magnetDifference > MaximumMagnetDifference)
                return "extreme-magnet-difference";
            return null;
        }

        private static OpeningMetricsData Measure(GameState state, GameRules rules)
        {
            int p1Depth = 0;
            int p2Depth = 0;
            int p1Cells = 0;
            int p2Cells = 0;
            long p1X = 0;
            long p2X = 0;
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (!state.TryGetCell(x, y, out BoardCell cell)) continue;
                    if (cell.Player)
                    {
                        p2Cells++;
                        p2X += x;
                        p2Depth = Math.Max(p2Depth, (GameState.BoardHeight - 1) - y);
                    }
                    else
                    {
                        p1Cells++;
                        p1X += x;
                        p1Depth = Math.Max(p1Depth, y);
                    }
                }
            }

            int p1Magnets = state.GetMagnets().Count(item => !item.Player);
            int p2Magnets = state.GetMagnets().Count(item => item.Player);
            int p1Legal = OpeningSuiteStateReplayer.CountNormalPlacements(state, false, rules);
            int p2Legal = OpeningSuiteStateReplayer.CountNormalPlacements(state, true, rules);
            double ratio = Math.Max(p1Legal, p2Legal) / (double)Math.Max(1, Math.Min(p1Legal, p2Legal));
            int depthDifference = Math.Abs(p1Depth - p2Depth);
            int magnetDifference = Math.Abs(p1Magnets - p2Magnets);
            double balance = (depthDifference * 100d)
                + (Math.Abs(Math.Log(Math.Max(1d, ratio))) * 20d)
                + (magnetDifference * 5d);
            return new OpeningMetricsData
            {
                occupiedCells = state.OccupiedCellCount,
                player1ForwardDepth = p1Depth,
                player2ForwardDepth = p2Depth,
                forwardDepthDifference = depthDifference,
                player1LegalPlacements = p1Legal,
                player2LegalPlacements = p2Legal,
                legalMoveRatio = ratio,
                player1Magnets = p1Magnets,
                player2Magnets = p2Magnets,
                magnetDifference = magnetDifference,
                player1StartingPieces = GameState.InitialStockPerPiece
                    - state.GetRemainingPieces(false, PieceType.P),
                player2StartingPieces = GameState.InitialStockPerPiece
                    - state.GetRemainingPieces(true, PieceType.P),
                player1MeanX = p1Cells == 0 ? 0d : p1X / (double)p1Cells,
                player2MeanX = p2Cells == 0 ? 0d : p2X / (double)p2Cells,
                balanceScore = balance,
            };
        }

        private static List<Candidate> SelectDiverseCandidates(
            List<Candidate> candidates,
            int count,
            ISet<string> globalCanonical)
        {
            var unique = new List<Candidate>();
            var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var canonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Candidate candidate in candidates
                         .OrderBy(item => item.Metrics.balanceScore)
                         .ThenBy(item => item.Seed))
            {
                if (!exact.Add(candidate.StateHash))
                {
                    candidate.Audit.Accepted = false;
                    candidate.Audit.Reason = "duplicate-exact";
                    continue;
                }
                if (!canonical.Add(candidate.CanonicalHash)
                    || globalCanonical.Contains(candidate.CanonicalHash))
                {
                    candidate.Audit.Accepted = false;
                    candidate.Audit.Reason = "duplicate-horizontal-mirror";
                    continue;
                }
                unique.Add(candidate);
            }

            var selected = new List<Candidate>();
            if (unique.Count == 0) return selected;
            selected.Add(unique[0]);
            while (selected.Count < count)
            {
                Candidate best = null;
                double bestScore = double.NegativeInfinity;
                foreach (Candidate candidate in unique)
                {
                    if (selected.Contains(candidate)) continue;
                    int minimumDistance = selected.Min(other => MoveDistance(candidate, other));
                    double score = (minimumDistance * 1000d) - candidate.Metrics.balanceScore;
                    if (score > bestScore
                        || (score == bestScore && (best == null || candidate.Seed < best.Seed)))
                    {
                        best = candidate;
                        bestScore = score;
                    }
                }
                if (best == null) break;
                selected.Add(best);
            }

            foreach (Candidate candidate in selected)
            {
                globalCanonical.Add(candidate.CanonicalHash);
            }
            return selected;
        }

        private static int MoveDistance(Candidate left, Candidate right)
        {
            int distance = 0;
            int length = Math.Min(left.Moves.Count, right.Moves.Count);
            for (int i = 0; i < length; i++)
            {
                OpeningMoveData a = left.Moves[i];
                OpeningMoveData b = right.Moves[i];
                if (a.piece != b.piece) distance += 4;
                if (a.orientation != b.orientation) distance += 2;
                distance += Math.Min(6, Math.Abs(a.x - b.x));
                distance += Math.Min(4, Math.Abs(a.y - b.y));
            }
            return distance;
        }

        private static Candidate Reject(OpeningCandidateAudit audit, string reason)
        {
            audit.Accepted = false;
            audit.Selected = false;
            audit.Reason = reason;
            return new Candidate(audit);
        }

        private static string BuildAuditCsv(IReadOnlyList<OpeningCandidateAudit> audits)
        {
            var builder = new StringBuilder();
            builder.AppendLine("plyCount,candidateIndex,seed,accepted,selected,reason,stateSha256,canonicalSha256,p1Depth,p2Depth,depthDifference,p1Legal,p2Legal,legalRatio,p1Magnets,p2Magnets,magnetDifference,balanceScore");
            foreach (OpeningCandidateAudit audit in audits)
            {
                OpeningMetricsData metrics = audit.Metrics;
                builder.Append(audit.PlyCount).Append(',')
                    .Append(audit.CandidateIndex).Append(',')
                    .Append(audit.Seed).Append(',')
                    .Append(audit.Accepted ? "true" : "false").Append(',')
                    .Append(audit.Selected ? "true" : "false").Append(',')
                    .Append(OpeningSuiteStorage.EscapeCsv(audit.Reason)).Append(',')
                    .Append(audit.StateSha256).Append(',')
                    .Append(audit.CanonicalSha256).Append(',');
                if (metrics != null)
                {
                    builder.Append(metrics.player1ForwardDepth).Append(',')
                        .Append(metrics.player2ForwardDepth).Append(',')
                        .Append(metrics.forwardDepthDifference).Append(',')
                        .Append(metrics.player1LegalPlacements).Append(',')
                        .Append(metrics.player2LegalPlacements).Append(',')
                        .Append(OpeningSuiteStorage.Invariant(metrics.legalMoveRatio)).Append(',')
                        .Append(metrics.player1Magnets).Append(',')
                        .Append(metrics.player2Magnets).Append(',')
                        .Append(metrics.magnetDifference).Append(',')
                        .Append(OpeningSuiteStorage.Invariant(metrics.balanceScore));
                }
                else
                {
                    builder.Append(",,,,,,,,,,");
                }
                builder.AppendLine();
            }
            return builder.ToString();
        }

        private sealed class Candidate
        {
            public int CandidateIndex { get; }
            public int Seed { get; }
            public GameState State { get; }
            public List<OpeningMoveData> Moves { get; }
            public string StateHash { get; }
            public string CanonicalHash { get; }
            public OpeningMetricsData Metrics { get; }
            public OpeningCandidateAudit Audit { get; }
            public bool Eligible { get; }

            public Candidate(OpeningCandidateAudit audit)
            {
                Audit = audit;
                Moves = new List<OpeningMoveData>();
            }

            public Candidate(
                int candidateIndex,
                int seed,
                GameState state,
                List<OpeningMoveData> moves,
                string stateHash,
                string canonicalHash,
                OpeningMetricsData metrics,
                OpeningCandidateAudit audit,
                bool eligible)
            {
                CandidateIndex = candidateIndex;
                Seed = seed;
                State = state;
                Moves = moves;
                StateHash = stateHash;
                CanonicalHash = canonicalHash;
                Metrics = metrics;
                Audit = audit;
                Eligible = eligible;
            }
        }
    }
}
