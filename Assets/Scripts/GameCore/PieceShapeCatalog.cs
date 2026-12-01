using System;
using System.Collections.Generic;
using System.Linq;

namespace Goryujin.GameCore
{
    public sealed class PieceOrientation
    {
        private readonly GridPoint[] tiles;
        private readonly MagnetPoint[] magnets;

        public PieceType PieceType { get; }
        public int Index { get; }
        public int Rotation { get; }
        public bool Flipped { get; }
        public IReadOnlyList<GridPoint> Tiles => tiles;
        public IReadOnlyList<MagnetPoint> Magnets => magnets;
        public MagnetPoint Pointer { get; }

        internal GridPoint[] TileArray => tiles;
        internal MagnetPoint[] MagnetArray => magnets;

        internal PieceOrientation(
            PieceType pieceType,
            int index,
            int rotation,
            bool flipped,
            GridPoint[] tiles,
            MagnetPoint[] magnets,
            MagnetPoint pointer)
        {
            PieceType = pieceType;
            Index = index;
            Rotation = rotation;
            Flipped = flipped;
            this.tiles = tiles;
            this.magnets = magnets;
            Pointer = pointer;
        }
    }

    /// <summary>
    /// 全駒の回転・反転後の形を事前計算します。同じ形になる向きは統合します。
    /// </summary>
    public sealed class PieceShapeCatalog
    {
        private static readonly PieceType[] normalPieceTypes =
        {
            PieceType.F,
            PieceType.I,
            PieceType.L,
            PieceType.N,
            PieceType.P,
            PieceType.T,
            PieceType.U,
            PieceType.V,
            PieceType.W,
            PieceType.X,
            PieceType.Y,
            PieceType.Z,
        };

        public static IReadOnlyList<PieceType> NormalPieceTypes => normalPieceTypes;

        private readonly Dictionary<PieceType, List<PieceOrientation>> orientations;
        private readonly Dictionary<OrientationKey, int> sourceToOrientation;

        public PieceShapeCatalog()
        {
            orientations = new Dictionary<PieceType, List<PieceOrientation>>();
            sourceToOrientation = new Dictionary<OrientationKey, int>();

            foreach (KeyValuePair<PieceType, RawShape> pair in CreateRawShapes())
            {
                BuildOrientations(pair.Key, pair.Value);
            }
        }

        public IReadOnlyList<PieceOrientation> GetOrientations(PieceType pieceType)
        {
            return orientations.TryGetValue(pieceType, out List<PieceOrientation> result)
                ? result
                : Array.Empty<PieceOrientation>();
        }

        public bool TryGetOrientation(PieceType pieceType, int orientation, out PieceOrientation result)
        {
            result = null;
            if (!orientations.TryGetValue(pieceType, out List<PieceOrientation> list)
                || orientation < 0
                || orientation >= list.Count)
            {
                return false;
            }

            result = list[orientation];
            return true;
        }

        public int GetOrientationIndex(PieceType pieceType, int rotation, bool flipped)
        {
            rotation = NormalizeRotation(rotation);
            if (!sourceToOrientation.TryGetValue(
                    new OrientationKey(pieceType, rotation, flipped),
                    out int orientation))
            {
                throw new ArgumentOutOfRangeException(nameof(pieceType), "登録されていない駒または向きです。");
            }

            return orientation;
        }

        private void BuildOrientations(PieceType pieceType, RawShape raw)
        {
            var list = new List<PieceOrientation>();
            var signatures = new Dictionary<string, int>();

            foreach (bool flipped in new[] { false, true })
            {
                foreach (int rotation in new[] { 0, 90, 180, 270 })
                {
                    GridPoint[] tiles = raw.Tiles
                        .Select(point => Transform(point, rotation, flipped))
                        .ToArray();
                    MagnetPoint[] magnets = raw.Magnets
                        .Select(point => Transform(point, rotation, flipped))
                        .ToArray();
                    MagnetPoint pointer = Transform(new MagnetPoint(1, 1), rotation, flipped);
                    string signature = CreateSignature(tiles, magnets, pieceType == PieceType.P ? pointer : default);

                    if (!signatures.TryGetValue(signature, out int index))
                    {
                        index = list.Count;
                        signatures.Add(signature, index);
                        list.Add(new PieceOrientation(
                            pieceType,
                            index,
                            rotation,
                            flipped,
                            tiles,
                            magnets,
                            pointer));
                    }

                    sourceToOrientation.Add(new OrientationKey(pieceType, rotation, flipped), index);
                }
            }

            orientations.Add(pieceType, list);
        }

        private static string CreateSignature(
            IEnumerable<GridPoint> tiles,
            IEnumerable<MagnetPoint> magnets,
            MagnetPoint pointer)
        {
            string tilePart = string.Join(";", tiles.OrderBy(p => p.X).ThenBy(p => p.Y).Select(p => $"{p.X},{p.Y}"));
            string magnetPart = string.Join(";", magnets.OrderBy(p => p.X2).ThenBy(p => p.Y2).Select(p => $"{p.X2},{p.Y2}"));
            return $"{tilePart}|{magnetPart}|{pointer.X2},{pointer.Y2}";
        }

        private static int NormalizeRotation(int rotation)
        {
            int normalized = rotation % 360;
            if (normalized < 0)
            {
                normalized += 360;
            }

            if (normalized % 90 != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rotation), "回転角度は90度単位で指定してください。");
            }

            return normalized;
        }

        private static GridPoint Transform(GridPoint point, int rotation, bool flipped)
        {
            (int x, int y) = Rotate(point.X, point.Y, rotation);
            if (flipped)
            {
                x = -x;
            }

            return new GridPoint(x, y);
        }

        private static MagnetPoint Transform(MagnetPoint point, int rotation, bool flipped)
        {
            (int x, int y) = Rotate(point.X2, point.Y2, rotation);
            if (flipped)
            {
                x = -x;
            }

            return new MagnetPoint(x, y);
        }

        private static (int x, int y) Rotate(int x, int y, int rotation)
        {
            switch (rotation)
            {
                case 0:
                    return (x, y);
                case 90:
                    return (-y, x);
                case 180:
                    return (-x, -y);
                case 270:
                    return (y, -x);
                default:
                    throw new ArgumentOutOfRangeException(nameof(rotation));
            }
        }

        private static Dictionary<PieceType, RawShape> CreateRawShapes()
        {
            return new Dictionary<PieceType, RawShape>
            {
                [PieceType.F] = Shape(
                    Tiles((-1, 1), (0, 1), (0, 0), (1, 0), (0, -1)),
                    Magnets((-3, 2), (3, 0), (0, -3))),
                [PieceType.I] = Shape(
                    Tiles((0, 0), (0, 1), (0, 2), (0, -1), (0, -2)),
                    Magnets((0, -5), (0, 5))),
                [PieceType.L] = Shape(
                    Tiles((0, 0), (0, -1), (1, -1), (0, 1), (0, 2)),
                    Magnets((0, 5), (3, -2))),
                [PieceType.N] = Shape(
                    Tiles((0, 0), (0, 1), (0, 2), (-1, 0), (-1, -1)),
                    Magnets((-2, -3), (0, 5))),
                [PieceType.P] = Shape(
                    Tiles((0, -1), (0, 0), (0, 1), (1, 1), (1, 0)),
                    Magnets((0, -3))),
                [PieceType.T] = Shape(
                    Tiles((-1, 1), (0, 1), (1, 1), (0, 0), (0, -1)),
                    Magnets((-3, 2), (3, 2), (0, -3))),
                [PieceType.td] = Shape(
                    Tiles((0, 0), (0, 1), (1, 1), (1, 0), (0, -1)),
                    Magnets((0, -3))),
                [PieceType.U] = Shape(
                    Tiles((-1, 0), (-1, -1), (0, -1), (1, -1), (1, 0)),
                    Magnets((-2, 1), (2, 1))),
                [PieceType.V] = Shape(
                    Tiles((-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)),
                    Magnets((3, -2), (-2, 3))),
                [PieceType.W] = Shape(
                    Tiles((-1, 1), (-1, 0), (0, 0), (0, -1), (1, -1)),
                    Magnets((-2, 3), (3, -2))),
                [PieceType.X] = Shape(
                    Tiles((-1, 0), (0, 0), (1, 0), (0, -1), (0, 1)),
                    Magnets((0, 3), (-3, 0), (3, 0), (0, -3))),
                [PieceType.Y] = Shape(
                    Tiles((0, 0), (0, 1), (-1, 0), (0, -1), (0, -2)),
                    Magnets((0, 3), (-3, 0), (0, -5))),
                [PieceType.Z] = Shape(
                    Tiles((0, 1), (0, 0), (0, -1), (1, -1), (-1, 1)),
                    Magnets((-3, 2), (3, -2))),
            };
        }

        private static RawShape Shape(GridPoint[] tiles, MagnetPoint[] magnets)
        {
            return new RawShape(tiles, magnets);
        }

        private static GridPoint[] Tiles(params (int x, int y)[] points)
        {
            return points.Select(point => new GridPoint(point.x, point.y)).ToArray();
        }

        private static MagnetPoint[] Magnets(params (int x2, int y2)[] points)
        {
            return points.Select(point => new MagnetPoint(point.x2, point.y2)).ToArray();
        }

        private sealed class RawShape
        {
            public GridPoint[] Tiles { get; }
            public MagnetPoint[] Magnets { get; }

            public RawShape(GridPoint[] tiles, MagnetPoint[] magnets)
            {
                Tiles = tiles;
                Magnets = magnets;
            }
        }

        private readonly struct OrientationKey : IEquatable<OrientationKey>
        {
            private readonly PieceType pieceType;
            private readonly int rotation;
            private readonly bool flipped;

            public OrientationKey(PieceType pieceType, int rotation, bool flipped)
            {
                this.pieceType = pieceType;
                this.rotation = rotation;
                this.flipped = flipped;
            }

            public bool Equals(OrientationKey other)
            {
                return pieceType == other.pieceType && rotation == other.rotation && flipped == other.flipped;
            }

            public override bool Equals(object obj)
            {
                return obj is OrientationKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)pieceType;
                    hash = (hash * 397) ^ rotation;
                    hash = (hash * 397) ^ (flipped ? 1 : 0);
                    return hash;
                }
            }
        }
    }
}
