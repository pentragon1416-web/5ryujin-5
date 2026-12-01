using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 保存した自己対戦データと、任意の手数まで再現するための入口です。
    /// </summary>
    public sealed class SelfPlayDataset
    {
        public SelfPlaySeriesResult Series { get; }

        public SelfPlayDataset(SelfPlaySeriesResult series)
        {
            Series = series ?? throw new ArgumentNullException(nameof(series));
        }

        public SelfPlayMatchRecord GetMatch(int matchIndex)
        {
            if (matchIndex < 0 || matchIndex >= Series.Matches.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(matchIndex));
            }

            return Series.Matches[matchIndex];
        }

        /// <summary>
        /// 指定した対局を先頭からplyCount手だけ進めた局面を作ります。0なら初期局面です。
        /// </summary>
        public GameState RecreateState(int matchIndex, int plyCount, GameRules rules = null)
        {
            SelfPlayMatchRecord match = GetMatch(matchIndex);
            if (plyCount < 0 || plyCount > match.Moves.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(plyCount));
            }

            rules = rules ?? new GameRules();
            var state = new GameState();
            for (int i = 0; i < plyCount; i++)
            {
                SelfPlayMoveRecord record = match.Moves[i];
                if (state.CurrentPlayer != record.Player)
                {
                    throw new InvalidDataException($"対局{matchIndex}の{record.Ply}手目で手番が一致しません。");
                }

                if (!rules.TryApplyMove(state, record.Move, out GameResult result))
                {
                    throw new InvalidDataException($"対局{matchIndex}の{record.Ply}手目を再現できません: {result.RejectionReason}");
                }
            }

            return state;
        }
    }

    /// <summary>
    /// SelfPlayJsonlWriterが保存したJSON Linesを読み込みます。
    /// </summary>
    public static class SelfPlayJsonlReader
    {
        public static SelfPlayDataset Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("読込元を指定してください。", nameof(path));
            }

            using (var reader = new StreamReader(Path.GetFullPath(path), Encoding.UTF8, true))
            {
                return Read(reader);
            }
        }

        public static SelfPlayDataset Read(TextReader reader)
        {
            if (reader == null)
            {
                throw new ArgumentNullException(nameof(reader));
            }

            var matches = new List<SelfPlayMatchRecord>();
            string line;
            int lineNumber = 0;
            while ((line = reader.ReadLine()) != null)
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    Dictionary<string, object> value = JsonLineParser.ParseObject(line);
                    string recordType = GetString(value, "recordType");
                    if (recordType == "series")
                    {
                        continue;
                    }

                    if (recordType != "match")
                    {
                        throw new FormatException($"不明なrecordTypeです: {recordType}");
                    }

                    matches.Add(ParseMatch(value));
                }
                catch (Exception exception) when (!(exception is OutOfMemoryException))
                {
                    throw new FormatException($"{lineNumber}行目を読み込めません。", exception);
                }
            }

            return new SelfPlayDataset(new SelfPlaySeriesResult(matches));
        }

        private static SelfPlayMatchRecord ParseMatch(Dictionary<string, object> value)
        {
            int formatVersion = GetInt(value, "formatVersion");
            if (formatVersion < 1 || formatVersion > 2)
            {
                throw new FormatException($"未対応のformatVersionです: {formatVersion}");
            }

            string rulesVersion = GetString(value, "rulesVersion");
            if (rulesVersion != GameState.RulesVersion)
            {
                throw new FormatException($"ルール版が一致しません: {rulesVersion}");
            }

            string randomVersion = GetString(value, "randomVersion");
            if (randomVersion != DeterministicRandom.Version)
            {
                throw new FormatException($"乱数生成器の版が一致しません: {randomVersion}");
            }

            var moves = new List<SelfPlayMoveRecord>();
            foreach (object item in GetArray(value, "moves"))
            {
                Dictionary<string, object> moveValue = AsObject(item, "moves");
                GameMove move = ParseMove(moveValue);
                SelfPlaySearchRecord search = null;
                int? outcome = null;
                if (formatVersion >= 2)
                {
                    outcome = GetNullableInt(moveValue, "outcome");
                    if (moveValue.TryGetValue("search", out object searchValue) && searchValue != null)
                    {
                        search = ParseSearch(AsObject(searchValue, "search"));
                    }
                }

                moves.Add(new SelfPlayMoveRecord(
                    GetInt(moveValue, "ply"),
                    GetBool(moveValue, "player"),
                    move,
                    search,
                    outcome));
            }

            if (GetInt(value, "moveCount") != moves.Count)
            {
                throw new FormatException("moveCountとmovesの件数が一致しません。");
            }

            GameStatus status = ParseEnum<GameStatus>(GetString(value, "status"));
            var match = new SelfPlayMatchRecord(
                GetInt(value, "seed"),
                GetString(value, "player1Agent"),
                GetString(value, "player2Agent"),
                moves,
                status,
                ParseEnum<SelfPlayTerminationReason>(GetString(value, "terminationReason")),
                GetNullableString(value, "failure"),
                GetInt(value, "passCount"),
                GetInt(value, "player1Depth"),
                GetInt(value, "player2Depth"),
                formatVersion);

            if (GetBool(value, "completed") != match.IsCompleted
                || GetBool(value, "valid") != match.IsValid
                || GetNullableBool(value, "winner") != match.Winner)
            {
                throw new FormatException("対局の結果情報が最終状態と一致しません。");
            }

            return match;
        }

        private static SelfPlaySearchRecord ParseSearch(Dictionary<string, object> value)
        {
            var policy = new List<SelfPlayPolicyEntry>();
            foreach (object item in GetArray(value, "policy"))
            {
                Dictionary<string, object> entry = AsObject(item, "policy");
                policy.Add(new SelfPlayPolicyEntry(
                    ParseMove(entry),
                    GetInt(entry, "visits"),
                    GetDouble(entry, "meanValue")));
            }

            var search = new SelfPlaySearchRecord(GetInt(value, "completedIterations"), policy);
            if (value.TryGetValue("totalVisits", out object totalVisits)
                && ToInt(totalVisits, "totalVisits") != search.TotalVisits)
            {
                throw new FormatException("totalVisitsとpolicy内の訪問回数合計が一致しません。");
            }

            return search;
        }

        private static GameMove ParseMove(Dictionary<string, object> value)
        {
            GameMoveType type = ParseEnum<GameMoveType>(GetString(value, "type"));
            if (type == GameMoveType.Pass)
            {
                return GameMove.Pass();
            }

            return GameMove.Place(
                ParseEnum<PieceType>(GetString(value, "piece")),
                GetInt(value, "orientation"),
                GetInt(value, "x"),
                GetInt(value, "y"));
        }

        private static T ParseEnum<T>(string value) where T : struct
        {
            if (!Enum.TryParse(value, false, out T result) || !Enum.IsDefined(typeof(T), result))
            {
                throw new FormatException($"{typeof(T).Name}の値が不正です: {value}");
            }

            return result;
        }

        private static Dictionary<string, object> AsObject(object value, string name)
        {
            if (value is Dictionary<string, object> result)
            {
                return result;
            }

            throw new FormatException($"{name}はJSONオブジェクトである必要があります。");
        }

        private static List<object> GetArray(Dictionary<string, object> value, string name)
        {
            if (value.TryGetValue(name, out object item) && item is List<object> result)
            {
                return result;
            }

            throw new FormatException($"{name}がありません。もしくは配列ではありません。");
        }

        private static string GetString(Dictionary<string, object> value, string name)
        {
            if (value.TryGetValue(name, out object item) && item is string result)
            {
                return result;
            }

            throw new FormatException($"{name}がありません。もしくは文字列ではありません。");
        }

        private static string GetNullableString(Dictionary<string, object> value, string name)
        {
            return value.TryGetValue(name, out object item) && item != null
                ? item as string ?? throw new FormatException($"{name}は文字列である必要があります。")
                : null;
        }

        private static int GetInt(Dictionary<string, object> value, string name)
        {
            if (!value.TryGetValue(name, out object item))
            {
                throw new FormatException($"{name}がありません。");
            }

            return ToInt(item, name);
        }

        private static int? GetNullableInt(Dictionary<string, object> value, string name)
        {
            return value.TryGetValue(name, out object item) && item != null ? ToInt(item, name) : (int?)null;
        }

        private static int ToInt(object item, string name)
        {
            if (item is long integer && integer >= int.MinValue && integer <= int.MaxValue)
            {
                return (int)integer;
            }

            throw new FormatException($"{name}は整数である必要があります。");
        }

        private static double GetDouble(Dictionary<string, object> value, string name)
        {
            if (!value.TryGetValue(name, out object item))
            {
                throw new FormatException($"{name}がありません。");
            }

            if (item is double number)
            {
                return number;
            }

            if (item is long integer)
            {
                return integer;
            }

            throw new FormatException($"{name}は数値である必要があります。");
        }

        private static bool GetBool(Dictionary<string, object> value, string name)
        {
            if (value.TryGetValue(name, out object item) && item is bool result)
            {
                return result;
            }

            throw new FormatException($"{name}がありません。もしくは真偽値ではありません。");
        }

        private static bool? GetNullableBool(Dictionary<string, object> value, string name)
        {
            if (!value.TryGetValue(name, out object item) || item == null)
            {
                return null;
            }

            if (item is bool result)
            {
                return result;
            }

            throw new FormatException($"{name}は真偽値である必要があります。");
        }
    }

    /// <summary>
    /// 1行分のJSONだけを扱う小さなパーサーです。外部パッケージを増やさないために使用します。
    /// </summary>
    internal sealed class JsonLineParser
    {
        private readonly string text;
        private int index;

        private JsonLineParser(string text)
        {
            this.text = text ?? throw new ArgumentNullException(nameof(text));
        }

        public static Dictionary<string, object> ParseObject(string text)
        {
            var parser = new JsonLineParser(text);
            object value = parser.ParseValue();
            parser.SkipWhiteSpace();
            if (parser.index != text.Length || !(value is Dictionary<string, object> result))
            {
                throw new FormatException("JSONオブジェクトではありません。");
            }

            return result;
        }

        private object ParseValue()
        {
            SkipWhiteSpace();
            if (index >= text.Length)
            {
                throw new FormatException("JSONが途中で終わっています。");
            }

            switch (text[index])
            {
                case '{': return ParseObjectValue();
                case '[': return ParseArray();
                case '"': return ParseString();
                case 't': ReadLiteral("true"); return true;
                case 'f': ReadLiteral("false"); return false;
                case 'n': ReadLiteral("null"); return null;
                default: return ParseNumber();
            }
        }

        private Dictionary<string, object> ParseObjectValue()
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            index++;
            SkipWhiteSpace();
            if (TryRead('}')) return result;
            while (true)
            {
                SkipWhiteSpace();
                string name = ParseString();
                SkipWhiteSpace();
                Require(':');
                result.Add(name, ParseValue());
                SkipWhiteSpace();
                if (TryRead('}')) return result;
                Require(',');
            }
        }

        private List<object> ParseArray()
        {
            var result = new List<object>();
            index++;
            SkipWhiteSpace();
            if (TryRead(']')) return result;
            while (true)
            {
                result.Add(ParseValue());
                SkipWhiteSpace();
                if (TryRead(']')) return result;
                Require(',');
            }
        }

        private string ParseString()
        {
            Require('"');
            var builder = new StringBuilder();
            while (index < text.Length)
            {
                char character = text[index++];
                if (character == '"') return builder.ToString();
                if (character != '\\')
                {
                    if (character < 0x20) throw new FormatException("文字列に制御文字があります。");
                    builder.Append(character);
                    continue;
                }

                if (index >= text.Length) throw new FormatException("エスケープ文字が途中で終わっています。");
                char escaped = text[index++];
                switch (escaped)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u': builder.Append(ParseUnicode()); break;
                    default: throw new FormatException($"不正なエスケープ文字です: {escaped}");
                }
            }

            throw new FormatException("文字列が途中で終わっています。");
        }

        private char ParseUnicode()
        {
            if (index + 4 > text.Length) throw new FormatException("Unicodeエスケープが途中で終わっています。");
            string digits = text.Substring(index, 4);
            index += 4;
            return (char)int.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        private object ParseNumber()
        {
            int start = index;
            if (index < text.Length && text[index] == '-') index++;
            while (index < text.Length && char.IsDigit(text[index])) index++;
            bool floatingPoint = false;
            if (index < text.Length && text[index] == '.')
            {
                floatingPoint = true;
                index++;
                while (index < text.Length && char.IsDigit(text[index])) index++;
            }

            if (index < text.Length && (text[index] == 'e' || text[index] == 'E'))
            {
                floatingPoint = true;
                index++;
                if (index < text.Length && (text[index] == '+' || text[index] == '-')) index++;
                while (index < text.Length && char.IsDigit(text[index])) index++;
            }

            string number = text.Substring(start, index - start);
            if (!floatingPoint && long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
            {
                return integer;
            }

            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                && !double.IsNaN(value)
                && !double.IsInfinity(value))
            {
                return value;
            }

            throw new FormatException($"数値が不正です: {number}");
        }

        private void ReadLiteral(string literal)
        {
            if (index + literal.Length > text.Length
                || string.CompareOrdinal(text, index, literal, 0, literal.Length) != 0)
            {
                throw new FormatException($"JSON値が不正です: {literal}");
            }

            index += literal.Length;
        }

        private bool TryRead(char expected)
        {
            if (index >= text.Length || text[index] != expected) return false;
            index++;
            return true;
        }

        private void Require(char expected)
        {
            if (!TryRead(expected)) throw new FormatException($"'{expected}'が必要です。");
        }

        private void SkipWhiteSpace()
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
        }
    }
}
