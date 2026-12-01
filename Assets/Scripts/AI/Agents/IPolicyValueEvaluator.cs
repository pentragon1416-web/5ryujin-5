using System.Collections.Generic;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// MCTSへ、手番側から見た局面価値と合法手の事前確率を渡します。
    /// </summary>
    public interface IPolicyValueEvaluator
    {
        string Id { get; }

        PolicyValuePrediction Predict(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            PieceShapeCatalog catalog);
    }

    public sealed class PolicyValuePrediction
    {
        private readonly double[] policy;

        public double Value { get; }
        public IReadOnlyList<double> Policy => policy;

        public PolicyValuePrediction(double value, double[] policy)
        {
            Value = value;
            this.policy = policy ?? throw new System.ArgumentNullException(nameof(policy));
        }
    }
}
