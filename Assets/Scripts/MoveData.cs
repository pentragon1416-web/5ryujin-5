using System;

[Serializable]
public class MoveData
{
    public int turn;
    public bool player;
    public PieceType pieceType;
    public int rotation;
    public bool flipped;
    public int x;
    public int y;
    public bool touchdown;
    // 駒を置かずに手番だけを進める手です。古い棋譜では既定値falseになります。
    [NonSerialized]
    public bool pass;
}
