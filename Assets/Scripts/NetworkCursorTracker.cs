using Fusion;
using UnityEngine;

public class NetworkCursorTracker : NetworkBehaviour
{
    public NetworkCursorViewer cursorViewer;
    [Networked] public NetworkMoveData nmd { get; set; }
    [Networked] public CursorTrackerType TrackerType { get; set; }

    [Rpc(RpcSources.All, RpcTargets.All)]
    public void RpcUpdateCursor(NetworkMoveData nmd)
    {
        this.nmd = nmd;
    }

    [Rpc(RpcSources.All, RpcTargets.All)]
    public void RpcClearCursor()
    {
        nmd = default;
    }
    [Rpc(RpcSources.All, RpcTargets.All)]
    public void RpcSetCursorTrackerType(CursorTrackerType type)
    {
        TrackerType = type;
    }
    [Rpc(RpcSources.All, RpcTargets.All)]
    public void RpcSetForPlayer(bool forPlayer)
    {
        SetForPlayerLocally(forPlayer);
    }
    public void SetForPlayerLocally(bool forPlayer)
    {
        if (cursorViewer == null)
        {
            Debug.LogWarning(
                "★ CursorViewerが設定されていません"
            );
            return;
        }

        cursorViewer.SetForPlayer(forPlayer);
    }
    public MoveData GetCursorData()
    {
        if (!nmd.valid)
        {
            return null;
        }

        return nmd.ToMoveData();
    }
}


public enum CursorTrackerType
{
    Upper = 0,
    Lower = 1
}
