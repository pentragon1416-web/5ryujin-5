using System.Collections;
using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(fileName = "PieceData", menuName = "Ryujin/PieceData")]
public class PieceData : ScriptableObject
{
    public PieceType pieceType;
    public List<Vector2Int> tiles = new();
    public List<Vector2> magnets = new();
}
