using UnityEngine;

public class LocalCursorTracker : MonoBehaviour
{
    private MoveData md;
    private bool hasCursorData;

    private void OnEnable()
    {
        ClearCursor();
    }

    public void UpdateCursor(MoveData md)
    {
        this.md = md;
        hasCursorData = md != null;
    }

    public MoveData GetCursorData()
    {
        return md;
    }

    public bool TryGetCursorData(out MoveData cursorData)
    {
        cursorData = md;
        return hasCursorData && cursorData != null;
    }

    public void ClearCursor()
    {
        md = null;
        hasCursorData = false;
    }
}
