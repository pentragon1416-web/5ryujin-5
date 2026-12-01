using System;

namespace Goryujin.GameCore
{
    public enum GameMoveType
    {
        Place,
        Pass,
    }

    /// <summary>
    /// 画面や通信に依存しない1手です。プレイヤーはGameStateの現在手番から決まります。
    /// </summary>
    public sealed class GameMove : IEquatable<GameMove>
    {
        public GameMoveType MoveType { get; }
        public PieceType PieceType { get; }
        public int Orientation { get; }
        public int X { get; }
        public int Y { get; }

        public bool IsPass => MoveType == GameMoveType.Pass;

        private GameMove(GameMoveType moveType, PieceType pieceType, int orientation, int x, int y)
        {
            MoveType = moveType;
            PieceType = pieceType;
            Orientation = orientation;
            X = x;
            Y = y;
        }

        public static GameMove Place(PieceType pieceType, int orientation, int x, int y)
        {
            return new GameMove(GameMoveType.Place, pieceType, orientation, x, y);
        }

        public static GameMove Pass()
        {
            return new GameMove(GameMoveType.Pass, PieceType.F, 0, 0, 0);
        }

        public bool Equals(GameMove other)
        {
            return other != null
                && MoveType == other.MoveType
                && PieceType == other.PieceType
                && Orientation == other.Orientation
                && X == other.X
                && Y == other.Y;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as GameMove);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)MoveType;
                hash = (hash * 397) ^ (int)PieceType;
                hash = (hash * 397) ^ Orientation;
                hash = (hash * 397) ^ X;
                hash = (hash * 397) ^ Y;
                return hash;
            }
        }

        public override string ToString()
        {
            return IsPass ? "Pass" : $"{PieceType} orientation={Orientation} at ({X}, {Y})";
        }
    }
}
