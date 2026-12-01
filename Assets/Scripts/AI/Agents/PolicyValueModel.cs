using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// Pythonで学習した1層ニューラルネットワークを、追加パッケージなしで実行します。
    /// </summary>
    public sealed class PolicyValueModel : IPolicyValueEvaluator
    {
        private readonly Network valueNetwork;
        private readonly Network policyNetwork;
        private readonly VerificationData verification;

        public string Id { get; }
        public int HiddenSize => valueNetwork.HiddenSize;

        private PolicyValueModel(
            string id,
            Network valueNetwork,
            Network policyNetwork,
            VerificationData verification)
        {
            Id = id;
            this.valueNetwork = valueNetwork;
            this.policyNetwork = policyNetwork;
            this.verification = verification;
        }

        public static PolicyValueModel Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("モデルファイルを指定してください。", nameof(path));
            using (var reader = new StreamReader(Path.GetFullPath(path), Encoding.UTF8, true))
            {
                return Read(reader);
            }
        }

        public static PolicyValueModel Read(TextReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            Dictionary<string, object> root = JsonLineParser.ParseObject(reader.ReadToEnd());

            RequireInt(root, "formatVersion", 1);
            RequireString(root, "modelVersion", PolicyValueFeatureEncoder.ModelVersion);
            RequireString(root, "rulesVersion", GameState.RulesVersion);
            RequireString(root, "stateVersion", PolicyValueFeatureEncoder.StateVersion);
            RequireString(root, "actionVersion", PolicyValueFeatureEncoder.ActionVersion);
            RequireInt(root, "stateFeatureCount", PolicyValueFeatureEncoder.StateFeatureCount);
            RequireInt(root, "moveFeatureCount", PolicyValueFeatureEncoder.MoveFeatureCount);

            int hiddenSize = GetInt(root, "hiddenSize");
            if (hiddenSize <= 0) throw new FormatException("hiddenSizeは1以上で指定してください。");

            Network value = ParseNetwork(
                GetObject(root, "value"),
                PolicyValueFeatureEncoder.StateFeatureCount,
                hiddenSize,
                "value");
            Network policy = ParseNetwork(
                GetObject(root, "policy"),
                PolicyValueFeatureEncoder.StateFeatureCount + PolicyValueFeatureEncoder.MoveFeatureCount,
                hiddenSize,
                "policy");

            VerificationData verification = root.TryGetValue("verification", out object verificationObject)
                && verificationObject != null
                ? ParseVerification(AsObject(verificationObject, "verification"))
                : null;
            return new PolicyValueModel(GetString(root, "id"), value, policy, verification);
        }

        public PolicyValuePrediction Predict(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            PieceShapeCatalog catalog)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (legalMoves == null) throw new ArgumentNullException(nameof(legalMoves));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            double[] stateFeatures = PolicyValueFeatureEncoder.EncodeState(state);
            var moves = new List<double[]>(legalMoves.Count);
            foreach (GameMove move in legalMoves)
            {
                moves.Add(PolicyValueFeatureEncoder.EncodeMove(state, move, catalog));
            }
            return PredictFeatures(stateFeatures, moves);
        }

        public PolicyValuePrediction PredictFeatures(
            double[] stateFeatures,
            IReadOnlyList<double[]> moveFeatures)
        {
            ValidateFeatures(stateFeatures, PolicyValueFeatureEncoder.StateFeatureCount, "局面");
            if (moveFeatures == null) throw new ArgumentNullException(nameof(moveFeatures));

            double value = Math.Tanh(valueNetwork.Forward(stateFeatures));
            var logits = new double[moveFeatures.Count];
            var combined = new double[
                PolicyValueFeatureEncoder.StateFeatureCount + PolicyValueFeatureEncoder.MoveFeatureCount];
            Array.Copy(stateFeatures, combined, stateFeatures.Length);
            for (int i = 0; i < moveFeatures.Count; i++)
            {
                double[] move = moveFeatures[i];
                ValidateFeatures(move, PolicyValueFeatureEncoder.MoveFeatureCount, $"{i}番目の手");
                Array.Copy(move, 0, combined, stateFeatures.Length, move.Length);
                logits[i] = policyNetwork.Forward(combined);
            }

            return new PolicyValuePrediction(value, Softmax(logits));
        }

        /// <summary>
        /// Pythonがモデルへ埋め込んだ照合値とUnity側の計算結果を比較します。
        /// </summary>
        public bool VerifyEmbeddedPrediction(double tolerance, out string message)
        {
            if (double.IsNaN(tolerance) || double.IsInfinity(tolerance) || tolerance < 0d)
                throw new ArgumentOutOfRangeException(nameof(tolerance));
            if (verification == null)
            {
                message = "モデルに照合用データがありません。";
                return false;
            }

            PolicyValuePrediction actual = PredictFeatures(verification.State, verification.Moves);
            double maximumDifference = Math.Abs(actual.Value - verification.Value);
            if (actual.Policy.Count != verification.Policy.Length)
            {
                message = "方策の件数が一致しません。";
                return false;
            }

            for (int i = 0; i < actual.Policy.Count; i++)
            {
                maximumDifference = Math.Max(
                    maximumDifference,
                    Math.Abs(actual.Policy[i] - verification.Policy[i]));
            }

            message = $"Pythonとの最大予測差: {maximumDifference.ToString("R", CultureInfo.InvariantCulture)}";
            return maximumDifference <= tolerance;
        }

        private static Network ParseNetwork(
            Dictionary<string, object> value,
            int inputSize,
            int hiddenSize,
            string name)
        {
            return new Network(
                inputSize,
                hiddenSize,
                GetDoubleArray(value, "inputWeights", inputSize * hiddenSize),
                GetDoubleArray(value, "hiddenBias", hiddenSize),
                GetDoubleArray(value, "outputWeights", hiddenSize),
                GetDouble(value, "outputBias"),
                name);
        }

        private static VerificationData ParseVerification(Dictionary<string, object> value)
        {
            double[] state = GetDoubleArray(
                value,
                "state",
                PolicyValueFeatureEncoder.StateFeatureCount);
            var moves = new List<double[]>();
            foreach (object item in GetArray(value, "moves"))
            {
                moves.Add(ToDoubleArray(
                    AsArray(item, "verification.moves"),
                    PolicyValueFeatureEncoder.MoveFeatureCount,
                    "verification.moves"));
            }

            double[] policy = GetDoubleArray(value, "policy", moves.Count);
            return new VerificationData(state, moves, GetDouble(value, "value"), policy);
        }

        private static double[] Softmax(double[] logits)
        {
            if (logits.Length == 0) return logits;
            double maximum = logits[0];
            for (int i = 1; i < logits.Length; i++) maximum = Math.Max(maximum, logits[i]);

            double total = 0d;
            var result = new double[logits.Length];
            for (int i = 0; i < logits.Length; i++)
            {
                result[i] = Math.Exp(logits[i] - maximum);
                total += result[i];
            }
            for (int i = 0; i < result.Length; i++) result[i] /= total;
            return result;
        }

        private static void ValidateFeatures(double[] features, int expectedCount, string name)
        {
            if (features == null) throw new ArgumentNullException(nameof(features));
            if (features.Length != expectedCount)
                throw new ArgumentException($"{name}特徴量は{expectedCount}個必要です。", nameof(features));
            foreach (double value in features)
            {
                if (double.IsNaN(value) || double.IsInfinity(value))
                    throw new ArgumentException($"{name}特徴量に有限でない値があります。", nameof(features));
            }
        }

        private static void RequireString(Dictionary<string, object> value, string name, string expected)
        {
            string actual = GetString(value, name);
            if (actual != expected) throw new FormatException($"{name}が未対応です: {actual}");
        }

        private static void RequireInt(Dictionary<string, object> value, string name, int expected)
        {
            int actual = GetInt(value, name);
            if (actual != expected) throw new FormatException($"{name}が未対応です: {actual}");
        }

        private static Dictionary<string, object> GetObject(Dictionary<string, object> value, string name)
        {
            return value.TryGetValue(name, out object item) ? AsObject(item, name) : throw Missing(name);
        }

        private static Dictionary<string, object> AsObject(object value, string name)
        {
            if (value is Dictionary<string, object> result) return result;
            throw new FormatException($"{name}はJSONオブジェクトである必要があります。");
        }

        private static List<object> GetArray(Dictionary<string, object> value, string name)
        {
            return value.TryGetValue(name, out object item) ? AsArray(item, name) : throw Missing(name);
        }

        private static List<object> AsArray(object value, string name)
        {
            if (value is List<object> result) return result;
            throw new FormatException($"{name}は配列である必要があります。");
        }

        private static string GetString(Dictionary<string, object> value, string name)
        {
            if (value.TryGetValue(name, out object item) && item is string result) return result;
            throw Missing(name);
        }

        private static int GetInt(Dictionary<string, object> value, string name)
        {
            double number = GetDouble(value, name);
            if (number < int.MinValue || number > int.MaxValue || number != Math.Truncate(number))
                throw new FormatException($"{name}は整数である必要があります。");
            return (int)number;
        }

        private static double GetDouble(Dictionary<string, object> value, string name)
        {
            if (!value.TryGetValue(name, out object item)) throw Missing(name);
            return ToDouble(item, name);
        }

        private static double[] GetDoubleArray(Dictionary<string, object> value, string name, int expectedCount)
        {
            return ToDoubleArray(GetArray(value, name), expectedCount, name);
        }

        private static double[] ToDoubleArray(List<object> values, int expectedCount, string name)
        {
            if (values.Count != expectedCount)
                throw new FormatException($"{name}は{expectedCount}個必要ですが、{values.Count}個です。");
            var result = new double[values.Count];
            for (int i = 0; i < result.Length; i++) result[i] = ToDouble(values[i], name);
            return result;
        }

        private static double ToDouble(object value, string name)
        {
            double result;
            if (value is double floatingPoint)
            {
                result = floatingPoint;
            }
            else if (value is long integer)
            {
                result = integer;
            }
            else
            {
                throw new FormatException($"{name}は有限の数値である必要があります。");
            }

            if (double.IsNaN(result) || double.IsInfinity(result))
                throw new FormatException($"{name}は有限の数値である必要があります。");
            return result;
        }

        private static FormatException Missing(string name)
        {
            return new FormatException($"{name}がありません。");
        }

        private sealed class Network
        {
            private readonly int inputSize;
            private readonly int hiddenSize;
            private readonly double[] inputWeights;
            private readonly double[] hiddenBias;
            private readonly double[] outputWeights;
            private readonly double outputBias;
            private readonly string name;
            public int HiddenSize => hiddenSize;

            public Network(
                int inputSize,
                int hiddenSize,
                double[] inputWeights,
                double[] hiddenBias,
                double[] outputWeights,
                double outputBias,
                string name)
            {
                this.inputSize = inputSize;
                this.hiddenSize = hiddenSize;
                this.inputWeights = inputWeights;
                this.hiddenBias = hiddenBias;
                this.outputWeights = outputWeights;
                this.outputBias = outputBias;
                this.name = name;
            }

            public double Forward(double[] input)
            {
                var hidden = new double[hiddenSize];
                for (int h = 0; h < hiddenSize; h++)
                {
                    double sum = hiddenBias[h];
                    int offset = h * inputSize;
                    for (int i = 0; i < inputSize; i++) sum += inputWeights[offset + i] * input[i];
                    hidden[h] = Math.Tanh(sum);
                }

                double output = outputBias;
                for (int h = 0; h < hiddenSize; h++) output += outputWeights[h] * hidden[h];
                if (double.IsNaN(output) || double.IsInfinity(output))
                    throw new InvalidDataException($"{name}モデルの出力が有限値ではありません。");
                return output;
            }
        }

        private sealed class VerificationData
        {
            public double[] State { get; }
            public IReadOnlyList<double[]> Moves { get; }
            public double Value { get; }
            public double[] Policy { get; }

            public VerificationData(double[] state, IReadOnlyList<double[]> moves, double value, double[] policy)
            {
                State = state;
                Moves = moves;
                Value = value;
                Policy = policy;
            }
        }
    }
}
