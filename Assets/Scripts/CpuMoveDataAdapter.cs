using System;
using Goryujin.GameCore;

/// <summary>
/// 画面・棋譜用のMoveDataと、CPU用のGameMoveを相互変換します。
/// </summary>
public static class CpuMoveDataAdapter
{
    public static GameMove ToGameMove(MoveData move, PieceShapeCatalog catalog)
    {
        if (move == null)
        {
            throw new ArgumentNullException(nameof(move));
        }

        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        if (move.pass)
        {
            return GameMove.Pass();
        }

        PieceType pieceType = move.touchdown ? PieceType.td : move.pieceType;
        int orientation = catalog.GetOrientationIndex(
            pieceType,
            move.rotation,
            move.flipped);
        return GameMove.Place(pieceType, orientation, move.x, move.y);
    }

    public static MoveData ToMoveData(
        GameMove move,
        bool player,
        int turn,
        PieceShapeCatalog catalog)
    {
        if (move == null)
        {
            throw new ArgumentNullException(nameof(move));
        }

        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        if (move.IsPass)
        {
            return new MoveData
            {
                turn = turn,
                player = player,
                pieceType = PieceType.F,
                pass = true
            };
        }

        if (!catalog.TryGetOrientation(
                move.PieceType,
                move.Orientation,
                out PieceOrientation orientation))
        {
            throw new ArgumentOutOfRangeException(
                nameof(move),
                "CPUが未登録の駒向きを選びました。");
        }

        return new MoveData
        {
            turn = turn,
            player = player,
            pieceType = move.PieceType,
            rotation = orientation.Rotation,
            flipped = orientation.Flipped,
            x = move.X,
            y = move.Y,
            touchdown = move.PieceType == PieceType.td,
            pass = false
        };
    }
}
