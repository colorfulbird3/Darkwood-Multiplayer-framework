using System;
using System.Linq;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using DarkwoodMultiplayerFramework.Core;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    internal RoomLobby? Lobby { get; private set; }
    private bool lobbyDirty;
    internal bool InLobby => Lobby != null && State != ConnectionState.Failed && (IsHost ? !Lobby.Started : IsClient);
    internal bool CanLaunch => IsHost && hostSession?.IsActive == true && Lobby?.CanStart == true;

    internal void LaunchRoom()
    {
        if (!CanLaunch || !Lobby!.Start()) return;
        lobbyDirty = true;
        log?.LogInfo("[Lobby] Host confirmed. Waiting for the selected world.");
    }

    internal void SetLobbyReady(bool ready)
    {
        if (!IsClient || !InLobby) return;
        try { clientSession?.Send(ProtocolMessageType.LobbyReady, new byte[] { ready ? (byte)1 : (byte)0 }); }
        catch (Exception e) { FailClient("TRANSPORT_TICK_FAILED", e); }
    }

    private void TickLobby()
    {
        var room = Lobby;
        if (room == null || hostSession == null) return;
        if (lobbyDirty)
        {
            lobbyDirty = false;
            var data = room.Encode();
            foreach (var m in room.Members.ToArray())
                if (m.Id != 0 && !room.Admitted(m.Id)) Queue(m.Id, ProtocolMessageType.LobbyRoster, data);
        }
        if (!room.Started || !HostWorldLoaded) return;
        if (!hostRegistryStable || registryDirty)
        {
            if (hostRegistryStabilizer == null) hostRegistryStabilizer = StartCoroutine(StabilizeHostRegistry());
            return;
        }
        foreach (var m in room.Members)
            if (room.Enter(m.Id, true)) Queue(m.Id, ProtocolMessageType.LobbyEnter, Array.Empty<byte>());
    }
}
