namespace Goryujin.GameCore
{
    public enum GameStatus
    {
        InProgress,
        Player1Won,
        Player2Won,
    }

    public enum GameTerminationReason
    {
        None,
        Touchdown,
        FourConsecutivePasses,
    }

    public enum MoveRejectionReason
    {
        None,
        GameAlreadyFinished,
        InvalidPiece,
        InvalidOrientation,
        NoStock,
        OutsideBoard,
        Overlap,
        InvalidStartPosition,
        NotConnectedToOwnDragon,
        InvalidOwnContactCount,
    }

    /// <summary>
    /// 1手を適用した結果です。WinnerはPlayer 1=false、Player 2=trueを表します。
    /// </summary>
    public sealed class GameResult
    {
        public bool MoveApplied { get; }
        public GameStatus Status { get; }
        public GameTerminationReason TerminationReason { get; }
        public MoveRejectionReason RejectionReason { get; }
        public bool? Winner { get; }

        internal GameResult(
            bool moveApplied,
            GameStatus status,
            GameTerminationReason terminationReason,
            MoveRejectionReason rejectionReason)
        {
            MoveApplied = moveApplied;
            Status = status;
            TerminationReason = terminationReason;
            RejectionReason = rejectionReason;
            Winner = status == GameStatus.Player1Won
                ? (bool?)false
                : status == GameStatus.Player2Won ? true : (bool?)null;
        }
    }
}
