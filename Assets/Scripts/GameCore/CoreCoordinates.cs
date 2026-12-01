using System;

namespace Goryujin.GameCore
{
    public readonly struct GridPoint : IEquatable<GridPoint>
    {
        public int X { get; }
        public int Y { get; }

        public GridPoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public bool Equals(GridPoint other) => X == other.X && Y == other.Y;
        public override bool Equals(object obj) => obj is GridPoint other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (X * 397) ^ Y;
            }
        }

        public override string ToString() => $"({X}, {Y})";
    }

    /// <summary>
    /// 0.5刻みの座標を、値を2倍した整数で保持します。
    /// </summary>
    public readonly struct MagnetPoint : IEquatable<MagnetPoint>
    {
        public int X2 { get; }
        public int Y2 { get; }

        public MagnetPoint(int x2, int y2)
        {
            X2 = x2;
            Y2 = y2;
        }

        public bool Equals(MagnetPoint other) => X2 == other.X2 && Y2 == other.Y2;
        public override bool Equals(object obj) => obj is MagnetPoint other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (X2 * 397) ^ Y2;
            }
        }

        public override string ToString() => $"({X2}/2, {Y2}/2)";
    }

    public readonly struct BoardCell
    {
        public bool Player { get; }
        public int DragonId { get; }

        public BoardCell(bool player, int dragonId)
        {
            Player = player;
            DragonId = dragonId;
        }
    }

    public readonly struct MagnetInfo
    {
        public MagnetPoint Position { get; }
        public bool Player { get; }
        public int DragonId { get; }

        public MagnetInfo(MagnetPoint position, bool player, int dragonId)
        {
            Position = position;
            Player = player;
            DragonId = dragonId;
        }
    }

    internal readonly struct DragonKey : IEquatable<DragonKey>
    {
        public bool Player { get; }
        public int DragonId { get; }

        public DragonKey(bool player, int dragonId)
        {
            Player = player;
            DragonId = dragonId;
        }

        public bool Equals(DragonKey other) => Player == other.Player && DragonId == other.DragonId;
        public override bool Equals(object obj) => obj is DragonKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((Player ? 1 : 0) * 397) ^ DragonId;
            }
        }
    }

    internal readonly struct DragonConnection
    {
        public bool Player { get; }
        public int DragonId { get; }

        public DragonConnection(bool player, int dragonId)
        {
            Player = player;
            DragonId = dragonId;
        }
    }
}
