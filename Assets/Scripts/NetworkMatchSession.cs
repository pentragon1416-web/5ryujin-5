using System.Collections.Generic;
using Fusion;

// Keeps the two player slots authoritative. The remaining slots are spectators.
public class NetworkMatchSession : NetworkBehaviour
{
    [Networked] public PlayerRef Player1 { get; set; }
    [Networked] public PlayerRef Player2 { get; set; }
    [Networked] public NetworkBool MatchStarted { get; set; }

    // Object can be assigned shortly before Fusion finishes calling Spawned().
    // Networked properties and RPCs are only safe after this becomes true.
    public bool HasSpawned { get; private set; }

    public override void Spawned()
    {
        HasSpawned = true;
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        HasSpawned = false;
    }

    public bool IsParticipant(PlayerRef player)
    {
        return player == Player1 || player == Player2;
    }

    public MatchRole GetRole(PlayerRef player)
    {
        if (player == Player1) return MatchRole.Player1;
        if (player == Player2) return MatchRole.Player2;
        return MatchRole.Spectator;
    }

    public bool IsLocalRoleAssigned()
    {
        MatchRole requestedRole = SessionManager.Instance != null
            ? SessionManager.Instance.GetMatchRole()
            : MatchRole.None;

        return requestedRole == MatchRole.Spectator ||
               GetRole(Runner.LocalPlayer) == requestedRole;
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    public void RpcRequestRole(MatchRole requestedRole, RpcInfo info = default)
    {
        if (requestedRole == MatchRole.Player1 && Player1 == PlayerRef.None)
        {
            Player1 = info.Source;
        }
        else if (requestedRole == MatchRole.Player2 && Player2 == PlayerRef.None)
        {
            Player2 = info.Source;
        }

        UpdateMatchState();
    }

    public void RemovePlayer(PlayerRef player)
    {
        if (!Object.HasStateAuthority) return;

        if (Player1 == player) Player1 = PlayerRef.None;
        if (Player2 == player) Player2 = PlayerRef.None;
        UpdateMatchState();
    }

    private void UpdateMatchState()
    {
        bool started = Player1 != PlayerRef.None && Player2 != PlayerRef.None;
        if (MatchStarted == started) return;

        MatchStarted = started;
        Runner.SessionInfo.UpdateCustomProperties(
            new Dictionary<string, SessionProperty>
            {
                { "ms", started ? 1 : 0 }
            }
        );
    }
}
