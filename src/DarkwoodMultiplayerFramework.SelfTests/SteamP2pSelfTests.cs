using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;

public static class SteamP2pSelfTests
{
    private const ulong HostId = 76561198000000001UL;
    private const ulong GuestId = 76561198000000002UL;

    public static void ConnectString()
    {
        var text = SteamP2pConnectString.Build(HostId, 17777);
        Require(text == "+connect_dmf_p2p 76561198000000001:17777");
        Require(SteamP2pConnectString.TryParse(text, out var endpoint));
        Require(endpoint.SteamId == HostId && endpoint.VirtualPort == 17777);
        Require(!SteamP2pConnectString.TryParse("+connect_dmf_p2p 0:17777", out _));
        Require(!SteamP2pConnectString.TryParse("76561198000000001:17777", out _));
        Require(SteamP2pAddress.TryParse("steam:" + HostId, 17777, out endpoint));
        Require(endpoint.SteamId == HostId && endpoint.VirtualPort == 17777);
        Require(!SteamP2pJoinRules.TryResolve(GuestId, text, out _, out var error) && error == "FRIEND_STEAM_ID_MISMATCH");
        Require(SteamP2pJoinRules.TryResolve(HostId, text, out _, out _));
        Require(SteamP2pJoinRules.TryExtractConnectFromCommandLine(
            "Darkwood.exe +connect_dmf_p2p 76561198000000001:17777", out _, out endpoint));
        Require(endpoint.SteamId == HostId && endpoint.VirtualPort == 17777);
        Require(SteamP2pJoinRules.TryExtractConnectFromArgs(
            new[] { "Darkwood.exe", "+connect_dmf_p2p", "76561198000000001:17777" }, out _, out endpoint));
    }

    public static void HostAdvertise()
    {
        var backend = new FakeBackend(HostId);
        var advertiser = new SteamP2pHostAdvertiser(backend);
        Require(advertiser.Advertise(HostId, 17777));
        Require(advertiser.IsAdvertising);
        Require(backend.RichPresence["connect"] == "+connect_dmf_p2p 76561198000000001:17777");
        advertiser.Clear();
        Require(!advertiser.IsAdvertising && backend.RichPresence.Count == 0 && backend.ClearPresenceCalls == 1);
    }

    public static void CompositeMapping()
    {
        var first = new FakeChild();
        var second = new FakeChild();
        using var composite = new CompositeServerTransport(new IServerTransport[] { first, second });
        var connected = new List<int>();
        var disconnected = new List<int>();
        composite.Connected += connected.Add;
        composite.Disconnected += disconnected.Add;
        composite.Start(17777);
        first.RaiseConnected(0);
        second.RaiseConnected(0);
        Require(connected.Count == 2 && connected[0] == 1 && connected[1] == 2);
        composite.Send(2, new ArraySegment<byte>(new byte[] { 9 }));
        Require(second.LastSentId == 0 && second.LastSent != null && second.LastSent[0] == 9);
        first.RaiseDisconnected(0);
        Require(disconnected.Count == 1 && disconnected[0] == 1);
        composite.Send(2, new ArraySegment<byte>(new byte[] { 8 }));
        Require(second.LastSent != null && second.LastSent[0] == 8);
        composite.Stop();
        Require(first.Stopped && second.Stopped);
    }

    public static void LoopbackHandshake()
    {
        var net = new FakeNetwork();
        var hostBackend = new FakeBackend(HostId, net);
        var clientBackend = new FakeBackend(GuestId, net);
        using var host = new HostHandshakeSession(new SteamP2pServerTransport(hostBackend), Identity());
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(clientBackend), Identity());
        var peer = -1;
        host.PeerAccepted += id => peer = id;
        client.GuestKey = "self-test-guest";
        host.MaxPeers = 1;
        host.Start(17777);
        client.Connect("steam:" + HostId, 17777);
        Run(host, client, () => client.HandshakeComplete && peer > 0);
        Require(client.HandshakeComplete && peer > 0 && host.ReadyPeerCount == 1);
        Require(host.TryGetPeerGuestKey(peer, out var key) && key == "self-test-guest");
        Require(client.HostSessionId == host.SessionId);
        client.Stop();
        var left = -1;
        host.PeerDisconnected += id => left = id;
        Run(host, client, () => left == peer);
        Require(left == peer);
    }

    public static void SharedLobby()
    {
        var net = new FakeNetwork();
        using var host = new HostHandshakeSession(new SteamP2pServerTransport(new FakeBackend(HostId, net)), Identity());
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(new FakeBackend(GuestId, net)), Identity());
        var lobby = new RoomLobby(2, "Host");
        RoomLobby? roster = null;
        var entered = false;
        var peer = -1;
        host.MaxPeers = 1;
        host.PeerAccepted += id => { peer = id; Require(lobby.Join(id, "Steam guest")); };
        host.PeerDisconnected += id => lobby.Leave(id);
        host.MessageReceived += (id, e) =>
        {
            if (e.MessageType == ProtocolMessageType.LobbyReady) Require(lobby.SetReady(id, e.Payload));
        };
        client.MessageReceived += e =>
        {
            if (e.MessageType == ProtocolMessageType.LobbyRoster) roster = RoomLobby.Decode(e.Payload, client.PeerId);
            if (e.MessageType == ProtocolMessageType.LobbyEnter) entered = roster?.Started == true && roster.Members[1].Ready;
        };
        Require(lobby.CanAcceptSteamJoin(false));
        host.Start(17777);
        client.Connect("steam:" + HostId, 17777);
        Run(host, client, () => client.HandshakeComplete && peer > 0);
        Require(!lobby.CanAcceptSteamJoin(false) && !lobby.Start());
        host.SendMessage(peer, ProtocolMessageType.LobbyRoster, lobby.Encode());
        Run(host, client, () => roster != null);
        Require(roster != null && !roster.Started && !roster.Members[1].Ready);
        foreach (byte flag in new byte[] { 1, 0, 1 })
        {
            client.Send(ProtocolMessageType.LobbyReady, new byte[] { flag });
            Run(host, client, () => lobby.CanStart == (flag == 1));
            Require(lobby.CanStart == (flag == 1) && !entered);
        }
        Require(lobby.Start() && !lobby.Enter(peer, false));
        host.SendMessage(peer, ProtocolMessageType.LobbyRoster, lobby.Encode());
        Require(lobby.Enter(peer, true) && !lobby.Enter(peer, true));
        host.SendMessage(peer, ProtocolMessageType.LobbyEnter, Array.Empty<byte>());
        Run(host, client, () => entered);
        Require(entered);
        client.Stop();
        Run(host, client, () => lobby.Members.Count == 1);
        Require(!lobby.CanAcceptSteamJoin(false) && lobby.CanAcceptSteamJoin(true));
    }

    public static void LoopbackLargePayload()
    {
        var net = new FakeNetwork();
        var hostBackend = new FakeBackend(HostId, net);
        var clientBackend = new FakeBackend(GuestId, net);
        using var host = new HostHandshakeSession(new SteamP2pServerTransport(hostBackend), Identity());
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(clientBackend), Identity());
        var peer = -1;
        host.PeerAccepted += id => peer = id;
        var received = new List<ProtocolEnvelope>();
        host.MessageReceived += (_, envelope) => received.Add(envelope);
        host.Start(17777);
        client.Connect("steam:" + HostId, 17777);
        Run(host, client, () => client.HandshakeComplete && peer > 0);
        var payload = new byte[128 * 1024];
        for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 7);
        client.Send(ProtocolMessageType.SaveTransferChunk, payload);
        Run(host, client, () => received.Count == 1);
        Require(received.Count == 1 && received[0].Payload.SequenceEqual(payload));
    }

    private static ProtocolIdentity Identity() => new(ProtocolVersions.Framework, "darkwood-build");

    private static void Run(HostHandshakeSession host, ClientHandshakeSession client, Func<bool> done)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            host.Tick();
            client.Tick();
            if (done()) return;
            Thread.Sleep(1);
        }
        throw new InvalidOperationException("steam p2p self-test timeout");
    }

    private static void Require(bool value)
    {
        if (!value) throw new InvalidOperationException("steam p2p self-test assertion failed");
    }

    private sealed class FakeChild : IServerTransport
    {
        public bool IsActive { get; private set; }
        public TransportCapabilities Capabilities => TransportCapabilities.Reliable;
        public bool Stopped;
        public int LastSentId;
        public byte[]? LastSent;
        public event Action<int>? Connected;
        public event Action<int, ArraySegment<byte>>? DataReceived;
        public event Action<int>? Disconnected;
        public void Start(ushort port) => IsActive = true;
        public void Send(int connectionId, ArraySegment<byte> payload, TransportChannel channel = TransportChannel.ReliableGameplay)
        {
            LastSentId = connectionId;
            LastSent = payload.ToArray();
        }
        public void Disconnect(int connectionId) => Disconnected?.Invoke(connectionId);
        public void Tick(int processLimit = 100) { }
        public void Stop() { IsActive = false; Stopped = true; }
        public void Dispose() => Stop();
        public void RaiseConnected(int id) => Connected?.Invoke(id);
        public void RaiseDisconnected(int id) => Disconnected?.Invoke(id);
        public void RaiseData(int id, byte[] data) => DataReceived?.Invoke(id, new ArraySegment<byte>(data));
    }

    private sealed class FakeNetwork
    {
        internal sealed class Connection
        {
            public FakeBackend Host = null!, Client = null!;
            public ulong HostHandle, ClientHandle;
            public bool Accepted, Closed;
            public Queue<byte[]> ToHost = new(), ToClient = new();
        }
        private readonly List<Connection> connections = new();
        private ulong nextHandle = 1;
        public ulong Connect(FakeBackend client, ulong hostId, int port)
        {
            var host = clientsOrHosts.FirstOrDefault(b => b.LocalSteamId == hostId && b.ListenPort == port);
            if (host == null) return 0;
            var c = new Connection { Host = host, Client = client, HostHandle = nextHandle++, ClientHandle = nextHandle++ };
            connections.Add(c);
            host.Emit(new SteamP2pBackendEvent { Connection = c.HostHandle, State = SteamP2pConnectionState.Connecting, Incoming = true, RemoteSteamId = client.LocalSteamId });
            client.Emit(new SteamP2pBackendEvent { Connection = c.ClientHandle, State = SteamP2pConnectionState.Connecting, Incoming = false, RemoteSteamId = hostId });
            return c.ClientHandle;
        }
        public readonly List<FakeBackend> clientsOrHosts = new();
        public bool Accept(FakeBackend host, ulong handle)
        {
            var c = connections.FirstOrDefault(x => x.Host == host && x.HostHandle == handle);
            if (c == null || c.Accepted || c.Closed) return false;
            c.Accepted = true;
            host.Emit(new SteamP2pBackendEvent { Connection = c.HostHandle, State = SteamP2pConnectionState.Connected, Incoming = true, RemoteSteamId = c.Client.LocalSteamId });
            c.Client.Emit(new SteamP2pBackendEvent { Connection = c.ClientHandle, State = SteamP2pConnectionState.Connected, Incoming = false, RemoteSteamId = host.LocalSteamId });
            return true;
        }
        public bool Send(FakeBackend from, ulong handle, byte[] data, int offset, int count)
        {
            var c = connections.FirstOrDefault(x => (x.Host == from && x.HostHandle == handle) || (x.Client == from && x.ClientHandle == handle));
            if (c == null || !c.Accepted || c.Closed) return false;
            var copy = new byte[count];
            Array.Copy(data, offset, copy, 0, count);
            if (c.Host == from) c.ToClient.Enqueue(copy); else c.ToHost.Enqueue(copy);
            return true;
        }
        public int Receive(FakeBackend to, ulong handle, List<byte[]> output, int max)
        {
            var c = connections.FirstOrDefault(x => (x.Host == to && x.HostHandle == handle) || (x.Client == to && x.ClientHandle == handle));
            if (c == null) return 0;
            var q = c.Host == to ? c.ToHost : c.ToClient;
            var n = 0;
            while (q.Count > 0 && n < max) { output.Add(q.Dequeue()); n++; }
            return n;
        }
        public bool Close(FakeBackend from, ulong handle)
        {
            var c = connections.FirstOrDefault(x => (x.Host == from && x.HostHandle == handle) || (x.Client == from && x.ClientHandle == handle));
            if (c == null) return false;
            if (c.Closed) return true;
            c.Closed = true;
            if (c.Host == from)
                c.Client.Emit(new SteamP2pBackendEvent { Connection = c.ClientHandle, State = SteamP2pConnectionState.ClosedByPeer, Incoming = false, RemoteSteamId = c.Host.LocalSteamId });
            else
                c.Host.Emit(new SteamP2pBackendEvent { Connection = c.HostHandle, State = SteamP2pConnectionState.ClosedByPeer, Incoming = true, RemoteSteamId = c.Client.LocalSteamId });
            return true;
        }
    }

    private sealed class FakeBackend : ISteamP2pBackend
    {
        private readonly FakeNetwork? network;
        private readonly Queue<SteamP2pBackendEvent> events = new();
        private readonly Queue<SteamP2pJoinRequest> joins = new();
        private readonly Dictionary<ulong, Queue<byte[]>> incoming = new();
        public FakeBackend(ulong id, FakeNetwork? network = null)
        {
            LocalSteamId = id;
            this.network = network;
            network?.clientsOrHosts.Add(this);
        }
        public int ListenPort;
        public int ClearPresenceCalls;
        public Dictionary<string, string> RichPresence { get; } = new();
        public bool IsAvailable => true;
        public ulong LocalSteamId { get; }
        public void InitRelayNetworkAccess() { }
        public ulong CreateListenSocket(int virtualPort) { ListenPort = virtualPort; return 77; }
        public void CloseListenSocket(ulong socket) { }
        public ulong ConnectP2P(ulong remoteSteamId, int virtualPort) => network?.Connect(this, remoteSteamId, virtualPort) ?? 0;
        public bool AcceptConnection(ulong connection) => network?.Accept(this, connection) ?? true;
        public bool CloseConnection(ulong connection, int reason, string debug) => network?.Close(this, connection) ?? true;
        public bool SendReliable(ulong connection, byte[] data, int offset, int count) => network != null ? network.Send(this, connection, data, offset, count) : true;
        public int ReceiveMessages(ulong connection, List<byte[]> output, int maxMessages) => network != null ? network.Receive(this, connection, output, maxMessages) : 0;
        public void PollEvents(List<SteamP2pBackendEvent> output) { while (events.Count > 0) output.Add(events.Dequeue()); }
        public void PollJoinRequests(List<SteamP2pJoinRequest> output) { while (joins.Count > 0) output.Add(joins.Dequeue()); }
        public bool SetRichPresence(string key, string value) { RichPresence[key] = value; return true; }
        public void ClearRichPresence() { ClearPresenceCalls++; RichPresence.Clear(); }
        public string GetLaunchCommandLine() => string.Empty;
        public void Dispose() { }
        public void Emit(SteamP2pBackendEvent e) => events.Enqueue(e);
    }
}
