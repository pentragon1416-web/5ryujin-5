using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Goryujin.GameCore;
using UnityEngine;

namespace Goryujin.AI.OpeningSuite
{
    [Serializable]
    public sealed class OpeningSuiteManifest
    {
        public int formatVersion;
        public string suiteId;
        public string rulesVersion;
        public string randomVersion;
        public string generatorVersion;
        public int masterSeed;
        public int candidateCountPerPly;
        public string selectionPolicy;
        public OpeningSuiteEntry[] openings;
    }

    [Serializable]
    public sealed class OpeningSuiteEntry
    {
        public string openingId;
        public int generationSeed;
        public int matchSeed;
        public int plyCount;
        public bool expectedCurrentPlayer;
        public string stateSha256;
        public string canonicalMirrorSha256;
        public OpeningMetricsData metrics;
        public OpeningMoveData[] moves;
    }

    [Serializable]
    public sealed class OpeningMoveData
    {
        public int ply;
        public bool player;
        public string piece;
        public int orientation;
        public int x;
        public int y;

        public static OpeningMoveData FromMove(int plyNumber, bool movingPlayer, GameMove move)
        {
            if (move == null || move.IsPass)
            {
                throw new ArgumentException("オープニングには配置手だけを保存できます。", nameof(move));
            }

            return new OpeningMoveData
            {
                ply = plyNumber,
                player = movingPlayer,
                piece = move.PieceType.ToString(),
                orientation = move.Orientation,
                x = move.X,
                y = move.Y,
            };
        }

        public GameMove ToGameMove()
        {
            if (!Enum.TryParse(piece, false, out PieceType pieceType))
            {
                throw new InvalidDataException("不明な駒種です: " + piece);
            }

            return GameMove.Place(pieceType, orientation, x, y);
        }
    }

    [Serializable]
    public sealed class OpeningMetricsData
    {
        public int occupiedCells;
        public int player1ForwardDepth;
        public int player2ForwardDepth;
        public int forwardDepthDifference;
        public int player1LegalPlacements;
        public int player2LegalPlacements;
        public double legalMoveRatio;
        public int player1Magnets;
        public int player2Magnets;
        public int magnetDifference;
        public int player1StartingPieces;
        public int player2StartingPieces;
        public double player1MeanX;
        public double player2MeanX;
        public double balanceScore;
    }

    public static class OpeningSuiteDefinition
    {
        public const int FormatVersion = 1;
        public const string SuiteId = "normal-opening-suite-v1-20261125";
        public const string GeneratorVersion = "model-independent-stratified-v1";
        public const int MasterSeed = 2026112501;
        public const int CandidateCountPerPly = 40;
        public const int OpeningsPerPly = 4;
        public const int FirstPlyCount = 8;
        public const int LastPlyCount = 13;
        public const int OpeningCount = 24;
        public const string ExpectedSuiteSha256 =
            "C8FAD8DD46D0A6F5E3F0E4C06443E4AA0EF366D21C89504CF50793423E48DE26";
        public const string DefaultSuiteRelativePath =
            "TrainingArtifacts/NormalModelOpeningSuite/suite_v1/opening_suite.json";
        public const string SelectionPolicy =
            "No model or MCTS; official legal moves only; no pass/td; "
            + "reject finished/immediate-touchdown/extreme candidates; "
            + "deduplicate exact and horizontal-mirror states; "
            + "select four per ply by balance then move-sequence diversity.";

        public static int ExpectedPlayerForPlyCount(int plyCount)
        {
            return (plyCount & 1) == 0 ? 0 : 1;
        }
    }

    public static class OpeningSuiteStorage
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string Serialize(OpeningSuiteManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            return JsonUtility.ToJson(manifest, true) + "\n";
        }

        public static OpeningSuiteManifest Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidDataException("オープニングスイートが空です。");
            }

            OpeningSuiteManifest manifest = JsonUtility.FromJson<OpeningSuiteManifest>(json);
            if (manifest == null)
            {
                throw new InvalidDataException("オープニングスイートを解析できません。");
            }

            return manifest;
        }

        public static OpeningSuiteManifest Load(string path, bool requireFixedHash = true)
        {
            string fullPath = Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("オープニングスイートが見つかりません。", fullPath);
            }

            string hash = ComputeFileSha256(fullPath);
            if (requireFixedHash
                && !string.Equals(
                    hash,
                    OpeningSuiteDefinition.ExpectedSuiteSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "オープニングスイートSHA-256が固定値と一致しません: " + hash);
            }

            return Deserialize(File.ReadAllText(fullPath, Encoding.UTF8));
        }

        public static string Save(string path, OpeningSuiteManifest manifest)
        {
            string fullPath = Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(fullPath, Serialize(manifest), Utf8NoBom);
            return ComputeFileSha256(fullPath);
        }

        public static string ComputeFileSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        public static string ComputeTextSha256(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(Utf8NoBom.GetBytes(text ?? string.Empty)));
            }
        }

        public static void WriteUtf8(string path, string text)
        {
            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(fullPath, text ?? string.Empty, Utf8NoBom);
        }

        public static string EscapeCsv(string value)
        {
            string text = value ?? string.Empty;
            return '"' + text.Replace("\"", "\"\"") + '"';
        }

        public static string Invariant(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string ToHex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", string.Empty);
        }
    }
}
