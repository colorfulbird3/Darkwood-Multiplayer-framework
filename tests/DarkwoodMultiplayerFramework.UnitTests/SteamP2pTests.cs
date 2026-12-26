using System.Collections.Concurrent;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public sealed class SteamP2pTests
{
    private const ulong HostId = 76561198000000001UL;
    private const ulong GuestId = 76561198000000002UL;
    private const ulong OtherId = 76561198000000003UL;

    [Fact]
    public void SteamBackendFaultDropsOnlySteamRoutesAndAllowsReconnect()
    {
        var tcp = new FakeChildServerTransport();
        var backend = new FakeSteamP2pBackend(HostId);
        var steam = new SteamP2pServerTransport(backend);
        using var room = new CompositeServerTransport(new IServerTransport[] { tcp, steam });
        var lost = new List<int>();
        var connected = new List<int>();
        room.Connected += connected.Add;
        room.Disconnected += lost.Add;
        room.Start(17777);
        tcp.RaiseConnected(1);
        for (int i = 0; i < 500; i++)
        {
            backend.Emit(new SteamP2pBackendEvent { Connection = (ulong)i + 7,
                State = SteamP2pConnectionState.Connecting, Incoming = true, RemoteSteamId = GuestId });
            room.Tick();
            Assert.Equal(i + 2, connected.Count);
            backend.FailPoll = true;
            room.Tick();
            Assert.Single(lost);
            Assert.Equal(i + 2, lost[0]);
            lost.Clear();
            Assert.True(room.IsActive);
            Assert.False(steam.IsActive);
            backend.FailPoll = false;
            Assert.True(room.TryStartSteam(steam));
        }
        room.Disconnect(1);
        Assert.Equal(new[] { 1 }, lost);
        Assert.Single(tcp.StartedPorts);
    }

    [Fact]
    public void LateSteamLoginKeepsTcpRouteAndRetriesSamePort()
    {
        var tcp = new FakeChildServerTransport();
        var backend = new FakeSteamP2pBackend(HostId) { ListenSocketResult = 0 };
        var listener = new SteamP2pServerTransport(backend);
        using var room = new CompositeServerTransport(new[] { tcp });
        var packets = 0;
        room.DataReceived += (id, bytes) => { Assert.Equal(1, id); packets++; };
        room.Start(17777);
        tcp.RaiseConnected(0);
        for (var i = 0; i < 100; i++)
        {
            Assert.False(room.TryStartSteam(listener));
            tcp.RaiseData(0, new byte[] { 1 });
        }
        backend.ListenSocketResult = 77;
        Assert.True(room.TryStartSteam(listener));
        Assert.True(room.TryStartSteam(listener));
        Assert.Equal(101, backend.CreatedListenPorts.Count);
        Assert.All(backend.CreatedListenPorts, port => Assert.Equal(17777, port));
        Assert.Single(tcp.StartedPorts);
        tcp.RaiseData(0, new byte[] { 2 });
        Assert.Equal(101, packets);
        room.Stop();
        Assert.False(room.TryStartSteam(listener));
        Assert.Single(backend.ClosedListenSockets);
    }

    [Fact]
    public void FriendJoinWaitsForRosterAndMenuAndConsumesOnlyOnce()
    {
        var q = new SteamFriendJoinQueue();
        var host = new SteamP2pEndpoint(HostId, 17777);
        q.Offer(host, 0);
        Assert.False(q.TryTake(1, true, false, _ => true, out _));
        Assert.False(q.TryTake(2, true, true, _ => false, out _));
        Assert.False(q.TryTake(2.1f, true, true, _ => true, out _));
        Assert.True(q.TryTake(3, true, true, e => e.SteamId == HostId, out var result));
        Assert.Equal(host, result);
        Assert.False(q.TryTake(4, true, true, _ => true, out _));
        q.Offer(host, 5);
        Assert.False(q.TryTake(65, true, true, _ => true, out _));
        q.Offer(host, 70);
        Assert.False(q.TryTake(71, false, true, _ => true, out _));
        Assert.False(q.TryTake(72, true, true, _ => true, out _));
    }

    [Fact]
    public void ConnectString_RoundTrips()
    {
        var text = SteamP2pConnectString.Build(HostId, 17777);
        Assert.Equal("+connect_dmf_p2p 76561198000000001:17777", text);
        Assert.True(SteamP2pConnectString.TryParse(text, out var endpoint));
        Assert.Equal(HostId, endpoint.SteamId);
        Assert.Equal((ushort)17777, endpoint.VirtualPort);
        Assert.True(SteamP2pConnectString.TryParse("+connect_dmf_p2p=76561198000000001:17777", out endpoint));
        Assert.Equal(HostId, endpoint.SteamId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("76561198000000001:17777")]
    [InlineData("+connect_dmf_p2p")]
    [InlineData("+connect_dmf_p2p ")]
    [InlineData("+connect_dmf_p2p 0:17777")]
    [InlineData("+connect_dmf_p2p abc:17777")]
    [InlineData("+connect_dmf_p2p 7656119800000000:17777")]
    [InlineData("+connect_dmf_p2p 76561198000000001:0")]
    [InlineData("+connect_dmf_p2p 76561198000000001:65536")]
    [InlineData("+connect_dmf_p2p 76561198000000001:17777:1")]
    [InlineData("+connect_dmf_p2p 76561198000000001:17777 extra")]
    public void ConnectString_RejectsInvalidInputs(string value)
    {
        Assert.False(SteamP2pConnectString.TryParse(value, out _));
    }

    [Fact]
    public void Address_ParsesPlainAndPrefixedSteamIds()
    {
        Assert.True(SteamP2pAddress.TryParse(HostId.ToString(), 17777, out var endpoint));
        Assert.Equal(new SteamP2pEndpoint(HostId, 17777), endpoint);
        Assert.True(SteamP2pAddress.TryParse("steam:" + HostId, 17777, out endpoint));
        Assert.Equal(new SteamP2pEndpoint(HostId, 17777), endpoint);
        Assert.True(SteamP2pAddress.TryParse("steam:" + HostId + ":18000", 17777, out endpoint));
        Assert.Equal(new SteamP2pEndpoint(HostId, 18000), endpoint);
        Assert.False(SteamP2pAddress.TryParse("127.0.0.1", 17777, out _));
        Assert.False(SteamP2pAddress.TryParse("steam:bad", 17777, out _));
        Assert.False(SteamP2pAddress.TryParse("steam:" + HostId + ":0", 17777, out _));
        Assert.True(SteamP2pAddress.LooksLikeSteamAddress("steam:bad"));
        Assert.False(SteamP2pAddress.LooksLikeSteamAddress("127.0.0.1"));
    }

    [Fact]
    public void JoinRules_RequireMatchingFriendAndValidConnectString()
    {
        var connect = SteamP2pConnectString.Build(HostId, 17777);
        Assert.True(SteamP2pJoinRules.TryResolve(HostId, connect, out var endpoint, out var error));
        Assert.Equal(HostId, endpoint.SteamId);
        Assert.Empty(error);
        Assert.True(SteamP2pJoinRules.TryResolve(0, connect, out endpoint, out _));
        Assert.False(SteamP2pJoinRules.TryResolve(OtherId, connect, out _, out error));
        Assert.Equal("FRIEND_STEAM_ID_MISMATCH", error);
        Assert.False(SteamP2pJoinRules.TryResolve(HostId, "not-a-connect-string", out _, out error));
        Assert.Equal("INVALID_CONNECT_STRING", error);
    }

    [Fact]
    public void LaunchArgs_ExtractConnectStringAndEndpoint()
    {
        Assert.True(SteamP2pJoinRules.TryExtractConnectFromArgs(
            new[] { "Darkwood.exe", "+connect_dmf_p2p", HostId + ":17777" }, out var raw, out var endpoint));
        Assert.Equal(SteamP2pConnectString.Build(HostId, 17777), raw);
        Assert.Equal(new SteamP2pEndpoint(HostId, 17777), endpoint);
        Assert.True(SteamP2pJoinRules.TryExtractConnectFromCommandLine(
            "Darkwood.exe +connect_dmf_p2p 76561198000000001:17777 -screen-fullscreen 0", out _, out endpoint));
        Assert.Equal(new SteamP2pEndpoint(HostId, 17777), endpoint);
        Assert.True(SteamP2pJoinRules.TryExtractConnectFromCommandLine(
            "\"Darkwood.exe\" \"+connect_dmf_p2p 76561198000000001:17777\"", out _, out endpoint));
        Assert.Equal(HostId, endpoint.SteamId);
        Assert.True(SteamP2pJoinRules.TryExtractConnectFromCommandLine(
            "+connect_dmf_p2p=76561198000000001:17777", out _, out endpoint));
        Assert.False(SteamP2pJoinRules.TryExtractConnectFromCommandLine("Darkwood.exe -screen-fullscreen 0", out _, out _));
        Assert.False(SteamP2pJoinRules.TryExtractConnectFromCommandLine("+connect_dmf_p2p bad", out _, out _));
    }

    [Fact]
    public void HostAdvertiser_SetsAndClearsRichPresence()
    {
        var backend = new FakeSteamP2pBackend(HostId);
        var advertiser = new SteamP2pHostAdvertiser(backend);
        Assert.False(advertiser.IsAdvertising);
        Assert.True(advertiser.Advertise(HostId, 17777));
        Assert.True(advertiser.IsAdvertising);
        Assert.Equal("+connect_dmf_p2p 76561198000000001:17777", advertiser.ConnectString);
        Assert.Equal(advertiser.ConnectString, backend.RichPresence["connect"]);
        Assert.Equal(SteamP2pHostAdvertiser.StatusText, backend.RichPresence["status"]);
        advertiser.Clear();
        Assert.False(advertiser.IsAdvertising);
        Assert.Empty(advertiser.ConnectString);
        Assert.Equal(1, backend.ClearRichPresenceCalls);
        Assert.Empty(backend.RichPresence);
        Assert.False(advertiser.Advertise(0, 17777));
        Assert.False(advertiser.Advertise(HostId, 0));
    }

    [Fact]
    public void HostAdvertiser_ReportsFailureWhenPresenceRejected()
    {
        var backend = new FakeSteamP2pBackend(HostId) { SetRichPresenceResult = false };
        var advertiser = new SteamP2pHostAdvertiser(backend);
        Assert.False(advertiser.Advertise(HostId, 17777));
        Assert.False(advertiser.IsAdvertising);
        Assert.Empty(advertiser.ConnectString);
    }

    [Fact]
    public void ServerTransport_AcceptsPeerAndRoutesData()
    {
        var backend = new FakeSteamP2pBackend(HostId) { ListenSocketResult = 42 };
        using var server = new SteamP2pServerTransport(backend);
        var connected = new List<int>();
        var data = new List<(int Id, byte[] Bytes)>();
        var disconnected = new List<int>();
        server.Connected += connected.Add;
        server.DataReceived += (id, payload) => data.Add((id, payload.ToArray()));
        server.Disconnected += disconnected.Add;
        Assert.Equal(TransportCapabilities.Reliable, server.Capabilities);
        server.Start(17777);
        Assert.True(server.IsActive);
        Assert.Equal(new[] { 17777 }, backend.CreatedListenPorts);
        backend.Emit(new SteamP2pBackendEvent { Connection = 7, State = SteamP2pConnectionState.Connecting, Incoming = true, RemoteSteamId = GuestId });
        server.Tick();
        Assert.Equal(new ulong[] { 7 }, backend.Accepted);
        Assert.Equal(new[] { 1 }, connected);
        backend.Deliver(7, new byte[] { 1, 2, 3 });
        server.Tick();
        Assert.Single(data);
        Assert.Equal(1, data[0].Id);
        Assert.Equal(new byte[] { 1, 2, 3 }, data[0].Bytes);
        server.Send(1, new ArraySegment<byte>(new byte[] { 9, 8 }));
        Assert.Single(backend.Sent);
        Assert.Equal(7UL, backend.Sent[0].Handle);
        Assert.Equal(new byte[] { 9, 8 }, backend.Sent[0].Data);
        server.Disconnect(1);
        Assert.Contains(7UL, backend.ClosedConnections);
        Assert.Equal(new[] { 1 }, disconnected);
        Assert.True(server.IsActive);
        server.Stop();
        Assert.False(server.IsActive);
        Assert.Contains(42UL, backend.ClosedListenSockets);
    }

    [Fact]
    public void ServerTransport_RejectsFailedAcceptAndIgnoresOutgoingEvents()
    {
        var backend = new FakeSteamP2pBackend(HostId) { ListenSocketResult = 5 };
        backend.AcceptResults[9] = false;
        using var server = new SteamP2pServerTransport(backend);
        var connected = new List<int>();
        server.Connected += connected.Add;
        server.Start(17777);
        backend.Emit(new SteamP2pBackendEvent { Connection = 3, State = SteamP2pConnectionState.Connecting, Incoming = false });
        backend.Emit(new SteamP2pBackendEvent { Connection = 9, State = SteamP2pConnectionState.Connecting, Incoming = true });
        server.Tick();
        Assert.Empty(connected);
        Assert.Contains(9UL, backend.ClosedConnections);
        Assert.Throws<InvalidOperationException>(() => server.Send(1, new ArraySegment<byte>(new byte[] { 1 })));
        Assert.Throws<InvalidOperationException>(() => server.Send(1, new ArraySegment<byte>(new byte[SteamP2pTransportLimits.MaxMessageBytes + 1])));
        Assert.Throws<InvalidOperationException>(() => server.Start(17777));
    }

    [Fact]
    public void ServerTransport_MultiplePeersGetDistinctIdsAndDisconnectCleansUp()
    {
        var backend = new FakeSteamP2pBackend(HostId) { ListenSocketResult = 77 };
        using var server = new SteamP2pServerTransport(backend);
        var connected = new List<int>();
        var disconnected = new List<int>();
        var data = new List<int>();
        server.Connected += connected.Add;
        server.Disconnected += disconnected.Add;
        server.DataReceived += (id, _) => data.Add(id);
        server.Start(17777);
        backend.Emit(new SteamP2pBackendEvent { Connection = 10, State = SteamP2pConnectionState.Connecting, Incoming = true });
        backend.Emit(new SteamP2pBackendEvent { Connection = 11, State = SteamP2pConnectionState.Connecting, Incoming = true });
        server.Tick();
        Assert.Equal(new[] { 1, 2 }, connected);
        backend.Deliver(11, new byte[] { 4 });
        backend.Deliver(10, new byte[] { 5 });
        server.Tick();
        Assert.Equal(new[] { 1, 2 }, data);
        server.Send(2, new ArraySegment<byte>(new byte[] { 6 }));
        Assert.Equal(11UL, backend.Sent[0].Handle);
        Assert.Equal(new byte[] { 6 }, backend.Sent[0].Data);
        backend.Emit(new SteamP2pBackendEvent { Connection = 10, State = SteamP2pConnectionState.ClosedByPeer, Incoming = true });
        server.Tick();
        Assert.Equal(new[] { 1 }, disconnected);
        backend.Emit(new SteamP2pBackendEvent { Connection = 10, State = SteamP2pConnectionState.ClosedByPeer, Incoming = true });
        server.Tick();
        Assert.Equal(new[] { 1 }, disconnected);
        backend.Emit(new SteamP2pBackendEvent { Connection = 12, State = SteamP2pConnectionState.Connecting, Incoming = true });
        server.Tick();
        Assert.Equal(new[] { 1, 2, 3 }, connected);
        Assert.Throws<InvalidOperationException>(() => server.Send(1, new ArraySegment<byte>(new byte[] { 1 })));
    }

    [Fact]
    public void ServerTransport_RequiresAvailableBackend()
    {
        var backend = new FakeSteamP2pBackend(HostId) { IsAvailable = false };
        using var server = new SteamP2pServerTransport(backend);
        Assert.Throws<InvalidOperationException>(() => server.Start(17777));
        backend.IsAvailable = true;
        backend.ListenSocketResult = 0;
        Assert.Throws<InvalidOperationException>(() => server.Start(17777));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.Start(0));
    }

    [Fact]
    public void ClientTransport_ConnectConnectedSendReceiveDisconnect()
    {
        var backend = new FakeSteamP2pBackend(GuestId) { ConnectResultHandle = 55 };
        using var client = new SteamP2pClientTransport(backend);
        var connected = 0;
        var disconnected = 0;
        var received = new List<byte[]>();
        client.Connected += () => connected++;
        client.Disconnected += () => disconnected++;
        client.DataReceived += payload => received.Add(payload.ToArray());
        client.Connect("steam:" + HostId + ":18000", 17777);
        Assert.Equal(HostId, backend.LastRemoteSteamId);
        Assert.Equal(18000, backend.LastVirtualPort);
        Assert.False(client.IsConnected);
        backend.Emit(new SteamP2pBackendEvent { Connection = 55, State = SteamP2pConnectionState.Connected });
        client.Tick();
        Assert.Equal(1, connected);
        Assert.True(client.IsConnected);
        client.Send(new ArraySegment<byte>(new byte[] { 1, 2, 3 }));
        Assert.Equal(55UL, backend.Sent[0].Handle);
        Assert.Equal(new byte[] { 1, 2, 3 }, backend.Sent[0].Data);
        backend.Deliver(55, new byte[] { 7, 8 });
        client.Tick();
        Assert.Single(received);
        Assert.Equal(new byte[] { 7, 8 }, received[0]);
        backend.Emit(new SteamP2pBackendEvent { Connection = 55, State = SteamP2pConnectionState.ClosedByPeer });
        client.Tick();
        Assert.Equal(1, disconnected);
        Assert.False(client.IsConnected);
        Assert.Contains(55UL, backend.ClosedConnections);
        client.Tick();
        Assert.Equal(1, disconnected);
    }

    [Fact]
    public void ClientTransport_PlainSteamIdUsesDefaultPortAndProblemRaisesDisconnect()
    {
        var backend = new FakeSteamP2pBackend(GuestId) { ConnectResultHandle = 8 };
        using var client = new SteamP2pClientTransport(backend);
        var disconnected = 0;
        client.Disconnected += () => disconnected++;
        client.Connect(HostId.ToString(), 19999);
        Assert.Equal(HostId, backend.LastRemoteSteamId);
        Assert.Equal(19999, backend.LastVirtualPort);
        backend.Emit(new SteamP2pBackendEvent { Connection = 8, State = SteamP2pConnectionState.ProblemDetectedLocally, Debug = "timeout" });
        client.Tick();
        Assert.Equal(1, disconnected);
        Assert.Contains(8UL, backend.ClosedConnections);
    }

    [Fact]
    public void ClientTransport_ValidatesAddressBackendAndStop()
    {
        var backend = new FakeSteamP2pBackend(GuestId);
        using var client = new SteamP2pClientTransport(backend);
        Assert.Throws<ArgumentException>(() => client.Connect("127.0.0.1", 17777));
        backend.IsAvailable = false;
        Assert.Throws<InvalidOperationException>(() => client.Connect(HostId.ToString(), 17777));
        backend.IsAvailable = true;
        backend.ConnectResultHandle = 0;
        Assert.Throws<InvalidOperationException>(() => client.Connect(HostId.ToString(), 17777));
        backend.ConnectResultHandle = 12;
        client.Connect(HostId.ToString(), 17777);
        var disconnected = 0;
        client.Disconnected += () => disconnected++;
        client.Stop();
        Assert.False(client.IsConnected);
        Assert.Contains(12UL, backend.ClosedConnections);
        Assert.Equal(0, disconnected);
        Assert.Throws<InvalidOperationException>(() => client.Send(new ArraySegment<byte>(new byte[SteamP2pTransportLimits.MaxMessageBytes + 1])));
        client.Send(new ArraySegment<byte>(new byte[] { 1 }));
        Assert.Empty(backend.Sent);
    }

    [Fact]
    public void CompositeTransport_RemapsCollidingChildIdsAndRoutesTraffic()
    {
        var first = new FakeChildServerTransport { Name = "tcp" };
        var second = new FakeChildServerTransport { Name = "steam" };
        using var composite = new CompositeServerTransport(new IServerTransport[] { first, second });
        var connected = new List<int>();
        var disconnected = new List<int>();
        var data = new List<(int Id, byte[] Bytes)>();
        composite.Connected += connected.Add;
        composite.Disconnected += disconnected.Add;
        composite.DataReceived += (id, payload) => data.Add((id, payload.ToArray()));
        composite.Start(17777);
        Assert.True(composite.IsActive);
        Assert.Equal(new ushort[] { 17777 }, first.StartedPorts);
        Assert.Equal(new ushort[] { 17777 }, second.StartedPorts);
        first.RaiseConnected(0);
        second.RaiseConnected(0);
        first.RaiseConnected(1);
        Assert.Equal(new[] { 1, 2, 3 }, connected);
        first.RaiseData(0, new byte[] { 1 });
        second.RaiseData(0, new byte[] { 2 });
        Assert.Equal(new[] { 1, 2 }, data.Select(x => x.Id).ToArray());
        composite.Send(2, new ArraySegment<byte>(new byte[] { 9 }), TransportChannel.Control);
        Assert.Equal(0, second.Sent[0].Id);
        Assert.Equal(new byte[] { 9 }, second.Sent[0].Bytes);
        Assert.Equal(TransportChannel.Control, second.Sent[0].Channel);
        composite.Disconnect(2);
        Assert.Equal(0, second.Disconnects[0].Id);
        Assert.True(second.Disconnects[0].Invoked);
        Assert.Equal(new[] { 2 }, disconnected);
        composite.Send(1, new ArraySegment<byte>(new byte[] { 4 }));
        Assert.Equal(0, first.Sent[0].Id);
        Assert.Equal(new byte[] { 4 }, first.Sent[0].Bytes);
        Assert.Equal(TransportChannel.ReliableGameplay, first.Sent[0].Channel);
        Assert.Throws<InvalidOperationException>(() => composite.Send(2, new ArraySegment<byte>(new byte[] { 1 })));
        first.RaiseDisconnected(0);
        Assert.Equal(new[] { 2, 1 }, disconnected);
        second.RaiseConnected(0);
        Assert.Equal(new[] { 1, 2, 3, 4 }, connected);
        composite.Stop();
        Assert.False(composite.IsActive);
        Assert.True(first.Stopped);
        Assert.True(second.Stopped);
    }

    [Fact]
    public void CompositeTransport_ToleratesOneChildFailureButNotAll()
    {
        var failing = new FakeChildServerTransport { Name = "steam", StartError = "no steam" };
        var working = new FakeChildServerTransport { Name = "tcp" };
        using var composite = new CompositeServerTransport(new IServerTransport[] { failing, working });
        composite.Start(17777);
        Assert.True(composite.IsActive);
        Assert.False(failing.Stopped);
        Assert.False(working.Stopped);
        composite.Stop();
        Assert.True(working.Stopped);
        var failingA = new FakeChildServerTransport { StartError = "a" };
        var failingB = new FakeChildServerTransport { StartError = "b" };
        using var allFail = new CompositeServerTransport(new IServerTransport[] { failingA, failingB });
        var error = Assert.Throws<InvalidOperationException>(() => allFail.Start(17777));
        Assert.Contains("No transport could start", error.Message);
        Assert.False(allFail.IsActive);
    }

    [Fact]
    public void Handshake_LoopbackOverSteamP2p()
    {
        var network = new FakeSteamNetwork();
        var hostBackend = new FakeSteamP2pBackend(HostId, network);
        var clientBackend = new FakeSteamP2pBackend(GuestId, network);
        var identity = Identity();
        using var host = new HostHandshakeSession(new SteamP2pServerTransport(hostBackend), identity);
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(clientBackend), identity);
        var peerId = -1;
        host.MaxPeers = 1;
        host.PeerAccepted += id => peerId = id;
        client.GuestKey = "guest-steam";
        host.Start(17777);
        client.Connect("steam:" + HostId, 17777);
        RunLoop(host, client, () => client.HandshakeComplete && peerId > 0);
        Assert.True(client.HandshakeComplete);
        Assert.True(peerId > 0);
        Assert.Equal(host.SessionId, client.HostSessionId);
        Assert.True(host.TryGetPeerGuestKey(peerId, out var key));
        Assert.Equal("guest-steam", key);
        client.Stop();
        var disconnectedPeer = -1;
        host.PeerDisconnected += id => disconnectedPeer = id;
        RunLoop(host, client, () => disconnectedPeer == peerId);
        Assert.Equal(peerId, disconnectedPeer);
    }

    [Fact]
    public void Handshake_LoopbackRejectsSessionFullAndBuildMismatch()
    {
        var network = new FakeSteamNetwork();
        var hostBackend = new FakeSteamP2pBackend(HostId, network);
        var clientBackend = new FakeSteamP2pBackend(GuestId, network);
        using var host = new HostHandshakeSession(new SteamP2pServerTransport(hostBackend), Identity());
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(clientBackend), Identity());
        host.MaxPeers = 0;
        host.Start(17777);
        client.Connect("steam:" + HostId, 17777);
        RunLoop(host, client, () => client.Session.Lifecycle.State == ConnectionState.Failed);
        Assert.Equal("SESSION_FULL", client.LastError);
        Assert.Equal(0, host.ReadyPeerCount);

        var network2 = new FakeSteamNetwork();
        var hostBackend2 = new FakeSteamP2pBackend(HostId, network2);
        var clientBackend2 = new FakeSteamP2pBackend(GuestId, network2);
        using var host2 = new HostHandshakeSession(new SteamP2pServerTransport(hostBackend2), Identity());
        using var client2 = new ClientHandshakeSession(new SteamP2pClientTransport(clientBackend2), new ProtocolIdentity(ProtocolVersions.Framework, "darkwood-build", "different", "fp", false));
        host2.Start(17777);
        client2.Connect("steam:" + HostId, 17777);
        RunLoop(host2, client2, () => client2.Session.Lifecycle.State == ConnectionState.Failed);
        Assert.StartsWith("BUILD_MISMATCH", client2.LastError);
    }

    [Fact]
    public void Handshake_LoopbackDelivers128KiBAnd400KiBPayloads()
    {
        var network = new FakeSteamNetwork();
        var hostBackend = new FakeSteamP2pBackend(HostId, network);
        var clientBackend = new FakeSteamP2pBackend(GuestId, network);
        var identity = Identity();
        using var host = new HostHandshakeSession(new SteamP2pServerTransport(hostBackend), identity);
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(clientBackend), identity);
        var peerId = -1;
        host.PeerAccepted += id => peerId = id;
        var received = new List<ProtocolEnvelope>();
        host.MessageReceived += (_, envelope) => received.Add(envelope);
        host.Start(17777);
        client.Connect("steam:" + HostId, 17777);
        RunLoop(host, client, () => client.HandshakeComplete && peerId > 0);
        var chunk = new byte[128 * 1024];
        var large = new byte[400 * 1024];
        for (var i = 0; i < chunk.Length; i++) chunk[i] = (byte)(i * 31);
        for (var i = 0; i < large.Length; i++) large[i] = (byte)(i * 17);
        client.Send(ProtocolMessageType.SaveTransferChunk, chunk);
        client.Send(ProtocolMessageType.PlayerPose, large);
        RunLoop(host, client, () => received.Count == 2);
        Assert.Equal(2, received.Count);
        Assert.Equal(ProtocolMessageType.SaveTransferChunk, received[0].MessageType);
        Assert.Equal(chunk, received[0].Payload);
        Assert.Equal(ProtocolMessageType.PlayerPose, received[1].MessageType);
        Assert.Equal(large, received[1].Payload);
    }

    private static ProtocolIdentity Identity() => new(ProtocolVersions.Framework, "darkwood-build");

    [Fact]
    public void BufferedSteamSendsPreserveSliceAndOrdering()
    {
        var busy = true;
        var sent = new List<byte[]>();
        var queue = new SteamSendQueue((data,offset,count) =>
        {
            if (busy) return SteamWriteResult.Busy;
            sent.Add(new ArraySegment<byte>(data,offset,count).ToArray());
            return SteamWriteResult.Sent;
        });
        var buffer = new byte[] { 0, 1, 2, 3 };
        Assert.True(queue.Send(buffer,1,2));
        buffer[1] = 4;
        Assert.True(queue.Send(buffer,1,1));
        Assert.True(queue.Flush());
        Assert.Empty(sent);
        busy = false;
        Assert.True(queue.Send(buffer,3,1));
        Assert.True(queue.Flush());
        Assert.True(queue.Flush());
        Assert.Equal(new byte[] {1,2,4,3},sent.SelectMany(x=>x).ToArray());
    }

    [Fact]
    public void CongestionIsBoundedAndPermanentErrorsAreNotBusy()
    {
        var queue = new SteamSendQueue((_,_,_) => SteamWriteResult.Busy);
        var bytes = new byte[1];
        for (int i = 0; i < 8192; i++) Assert.True(queue.Send(bytes,0,1));
        Assert.False(queue.Send(bytes,0,1));
        var failed = new SteamSendQueue((_,_,_) => SteamWriteResult.Failed);
        Assert.False(failed.Send(bytes,0,1));
    }

    [Fact]
    public void IgnorePreviousListenerAndDeferCallbacksDuringProbe()
    {
        var backend = new FakeSteamP2pBackend(HostId) { ListenSocketResult = 42 };
        using var server = new SteamP2pServerTransport(backend);
        server.Start(17777);
        foreach (ulong socket in new ulong[]{ 41, 42 })
            backend.Emit(new SteamP2pBackendEvent { Connection = socket + 10, State = SteamP2pConnectionState.Connecting,
                ListenSocket = socket, Incoming = true, RemoteSteamId = GuestId });
        server.Tick(0);
        Assert.Empty(backend.Accepted);
        server.Tick();
        Assert.Equal(new ulong[]{52},backend.Accepted);
    }

    [Fact]
    public void SteamConnectionFailureDoesNotSuggestTcpSettings()
    {
        var backend = new FakeSteamP2pBackend(GuestId) { ConnectResultHandle = 0 };
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(backend), Identity());
        client.Connect(HostId.ToString(),17777);
        Assert.Equal("STEAM_CONNECT_FAILED",ConnectionErrors.Code(client.LastError));
        Assert.DoesNotContain("TCP",ConnectionErrors.Describe(client.LastError,17777));
    }

    [Fact]
    public void RejoiningThroughSteamSharesTheTcpPlayerLimit()
    {
        var network = new FakeSteamNetwork();
        var steam = new SteamP2pServerTransport(new FakeSteamP2pBackend(HostId,network));
        var tcp = new FakeChildServerTransport();
        var identity = Identity();
        using var host = new HostHandshakeSession(new CompositeServerTransport(new IServerTransport[]{tcp,steam}), identity);
        host.MaxPeers = 1;
        host.Start(18100);
        tcp.RaiseConnected(1);
        var hello = new ProtocolEnvelope(ProtocolVersions.EnvelopeProtocol,ProtocolMessageType.ClientHello,
            ProtocolFlags.Reliable,1,Guid.NewGuid(),HandshakeProtocolCodec.Encode(new ClientHello(identity,"lan")));
        tcp.RaiseData(1, ProtocolEnvelopeCodec.Encode(hello));
        Assert.Equal(1,host.ReadyPeerCount);
        var backend = new FakeSteamP2pBackend(GuestId,network);
        using var client = new ClientHandshakeSession(new SteamP2pClientTransport(backend),identity);
        client.Connect("steam:" + HostId + ":18100",17777);
        RunLoop(host,client,()=>client.LastError.Length != 0);
        Assert.Equal("SESSION_FULL",client.LastError);
        tcp.Disconnect(1);
        host.Tick();
        client.Connect(HostId.ToString(),18100);
        RunLoop(host,client,()=>client.HandshakeComplete);
        Assert.Equal(1,host.ReadyPeerCount);
    }

    private static void RunLoop(HostHandshakeSession host, ClientHandshakeSession client, Func<bool> done)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            host.Tick();
            client.Tick();
            if (done()) return;
            Thread.Sleep(1);
        }
        throw new InvalidOperationException("condition not reached within timeout");
    }
}

internal sealed class FakeChildServerTransport : IServerTransport
{
    public string Name { get; set; } = string.Empty;
    public string? StartError { get; set; }
    public List<ushort> StartedPorts { get; } = new();
    public List<(int Id, byte[] Bytes, TransportChannel Channel)> Sent { get; } = new();
    public List<(int Id, bool Invoked)> Disconnects { get; } = new();
    public bool Stopped { get; private set; }
    public bool IsActive { get; private set; }
    public TransportCapabilities Capabilities => TransportCapabilities.Reliable;
    public event Action<int>? Connected;
    public event Action<int, ArraySegment<byte>>? DataReceived;
    public event Action<int>? Disconnected;

    public void Start(ushort port)
    {
        if (StartError != null) throw new InvalidOperationException(StartError);
        StartedPorts.Add(port);
        IsActive = true;
    }

    public void Send(int connectionId, ArraySegment<byte> payload, TransportChannel channel = TransportChannel.ReliableGameplay) =>
        Sent.Add((connectionId, payload.ToArray(), channel));

    public void Disconnect(int connectionId)
    {
        Disconnects.Add((connectionId, true));
        Disconnected?.Invoke(connectionId);
    }

    public void Tick(int processLimit = 100) { }

    public void Stop()
    {
        IsActive = false;
        if (!Stopped) Stopped = true;
    }

    public void Dispose() => Stop();
    public void RaiseConnected(int localId) => Connected?.Invoke(localId);
    public void RaiseData(int localId, byte[] data) => DataReceived?.Invoke(localId, new ArraySegment<byte>(data));
    public void RaiseDisconnected(int localId) => Disconnected?.Invoke(localId);
}

internal sealed class FakeSteamNetwork
{
    internal sealed class Connection
    {
        public required FakeSteamP2pBackend Host;
        public required FakeSteamP2pBackend Client;
        public required ulong HostHandle;
        public required ulong ClientHandle;
        public bool Accepted;
        public bool Closed;
        public Queue<byte[]> ToHost { get; } = new();
        public Queue<byte[]> ToClient { get; } = new();
    }

    private readonly Dictionary<ulong, FakeSteamP2pBackend> users = new();
    private readonly Dictionary<(ulong Host, int Port), (FakeSteamP2pBackend Backend, ulong ListenHandle)> listeners = new();
    private ulong nextHandle = 1;
    public List<Connection> Connections { get; } = new();

    public void Register(FakeSteamP2pBackend backend) => users[backend.LocalSteamId] = backend;

    public ulong RegisterListener(FakeSteamP2pBackend host, int port)
    {
        var key = (host.LocalSteamId, port);
        if (listeners.ContainsKey(key)) return 0;
        var handle = nextHandle++;
        listeners[key] = (host, handle);
        return handle;
    }

    public void RemoveListener(ulong hostId, ulong handle)
    {
        foreach (var pair in listeners.ToArray())
            if (pair.Key.Host == hostId && pair.Value.ListenHandle == handle) listeners.Remove(pair.Key);
    }

    public ulong Connect(FakeSteamP2pBackend client, ulong hostId, int port)
    {
        if (!listeners.TryGetValue((hostId, port), out var listener)) return 0;
        var host = listener.Backend;
        var connection = new Connection
        {
            Host = host,
            Client = client,
            HostHandle = nextHandle++,
            ClientHandle = nextHandle++
        };
        Connections.Add(connection);
        host.Emit(new SteamP2pBackendEvent
        {
            Connection = connection.HostHandle,
            State = SteamP2pConnectionState.Connecting,
            Incoming = true,
            RemoteSteamId = client.LocalSteamId
        });
        client.Emit(new SteamP2pBackendEvent
        {
            Connection = connection.ClientHandle,
            State = SteamP2pConnectionState.Connecting,
            Incoming = false,
            RemoteSteamId = hostId
        });
        return connection.ClientHandle;
    }

    public bool Accept(FakeSteamP2pBackend host, ulong handle)
    {
        var connection = Connections.FirstOrDefault(c => c.Host == host && c.HostHandle == handle);
        if (connection == null || connection.Accepted || connection.Closed) return false;
        connection.Accepted = true;
        host.Emit(new SteamP2pBackendEvent
        {
            Connection = connection.HostHandle,
            State = SteamP2pConnectionState.Connected,
            Incoming = true,
            RemoteSteamId = connection.Client.LocalSteamId
        });
        connection.Client.Emit(new SteamP2pBackendEvent
        {
            Connection = connection.ClientHandle,
            State = SteamP2pConnectionState.Connected,
            Incoming = false,
            RemoteSteamId = connection.Host.LocalSteamId
        });
        return true;
    }

    public bool Send(FakeSteamP2pBackend sender, ulong handle, byte[] data, int offset, int count)
    {
        var connection = Connections.FirstOrDefault(c =>
            (c.Host == sender && c.HostHandle == handle) || (c.Client == sender && c.ClientHandle == handle));
        if (connection == null || connection.Closed || !connection.Accepted) return false;
        var copy = new byte[count];
        Array.Copy(data, offset, copy, 0, count);
        if (connection.Host == sender) connection.ToClient.Enqueue(copy);
        else connection.ToHost.Enqueue(copy);
        return true;
    }

    public int Receive(FakeSteamP2pBackend receiver, ulong handle, List<byte[]> output, int max)
    {
        var connection = Connections.FirstOrDefault(c =>
            (c.Host == receiver && c.HostHandle == handle) || (c.Client == receiver && c.ClientHandle == handle));
        if (connection == null) return 0;
        var queue = connection.Host == receiver ? connection.ToHost : connection.ToClient;
        var count = 0;
        while (queue.Count > 0 && count < max)
        {
            output.Add(queue.Dequeue());
            count++;
        }
        return count;
    }

    public bool Close(FakeSteamP2pBackend sender, ulong handle)
    {
        var connection = Connections.FirstOrDefault(c =>
            (c.Host == sender && c.HostHandle == handle) || (c.Client == sender && c.ClientHandle == handle));
        if (connection == null) return false;
        if (connection.Closed) return true;
        connection.Closed = true;
        if (connection.Host == sender)
        {
            connection.Client.Emit(new SteamP2pBackendEvent
            {
                Connection = connection.ClientHandle,
                State = SteamP2pConnectionState.ClosedByPeer,
                Incoming = false,
                RemoteSteamId = connection.Host.LocalSteamId
            });
        }
        else
        {
            connection.Host.Emit(new SteamP2pBackendEvent
            {
                Connection = connection.HostHandle,
                State = SteamP2pConnectionState.ClosedByPeer,
                Incoming = true,
                RemoteSteamId = connection.Client.LocalSteamId
            });
        }
        return true;
    }
}

internal sealed class FakeSteamP2pBackend : ISteamP2pBackend
{
    private readonly FakeSteamNetwork? network;
    private readonly Queue<SteamP2pBackendEvent> events = new();
    private readonly Queue<SteamP2pJoinRequest> joinRequests = new();
    private readonly Dictionary<ulong, Queue<byte[]>> standaloneIncoming = new();
    private readonly Dictionary<ulong, List<byte[]>> standaloneReceived = new();

    public FakeSteamP2pBackend(ulong localSteamId, FakeSteamNetwork? network = null)
    {
        LocalSteamId = localSteamId;
        this.network = network;
        network?.Register(this);
    }

    public bool IsAvailable { get; set; } = true;
    public ulong LocalSteamId { get; set; }
    public ulong ListenSocketResult { get; set; } = 100;
    public ulong ConnectResultHandle { get; set; } = 200;
    public ulong LastRemoteSteamId { get; private set; }
    public int LastVirtualPort { get; private set; }
    public int ConnectCalls { get; private set; }
    public int InitRelayCalls { get; private set; }
    public bool SetRichPresenceResult { get; set; } = true;
    public Dictionary<string, string> RichPresence { get; } = new();
    public List<string> RichPresenceCalls { get; } = new();
    public int ClearRichPresenceCalls { get; private set; }
    public string LaunchCommandLine { get; set; } = string.Empty;
    public List<int> CreatedListenPorts { get; } = new();
    public List<ulong> ClosedListenSockets { get; } = new();
    public List<ulong> Accepted { get; } = new();
    public Dictionary<ulong, bool> AcceptResults { get; } = new();
    public List<(ulong Handle, byte[] Data)> Sent { get; } = new();
    public List<ulong> ClosedConnections { get; } = new();
    private readonly HashSet<ulong> sockets = new();

    public void InitRelayNetworkAccess() => InitRelayCalls++;

    public ulong CreateListenSocket(int virtualPort)
    {
        CreatedListenPorts.Add(virtualPort);
        if (ListenSocketResult == 0) return 0;
        if (network != null)
        {
            var handle = network.RegisterListener(this, virtualPort);
            if (handle != 0) sockets.Add(handle);
            return handle;
        }
        sockets.Add(ListenSocketResult);
        return ListenSocketResult;
    }

    public void CloseListenSocket(ulong socket)
    {
        ClosedListenSockets.Add(socket);
        sockets.Remove(socket);
        network?.RemoveListener(LocalSteamId, socket);
    }

    public ulong ConnectP2P(ulong remoteSteamId, int virtualPort)
    {
        ConnectCalls++;
        LastRemoteSteamId = remoteSteamId;
        LastVirtualPort = virtualPort;
        if (network != null) return network.Connect(this, remoteSteamId, virtualPort);
        return ConnectResultHandle;
    }

    public bool AcceptConnection(ulong connection)
    {
        Accepted.Add(connection);
        if (AcceptResults.TryGetValue(connection, out var allowed) && !allowed) return false;
        if (network != null) return network.Accept(this, connection);
        return true;
    }

    public bool CloseConnection(ulong connection, int reason, string debug)
    {
        ClosedConnections.Add(connection);
        if (network != null) return network.Close(this, connection);
        return true;
    }

    public bool SendReliable(ulong connection, byte[] data, int offset, int count)
    {
        if (network != null) return network.Send(this, connection, data, offset, count);
        var copy = new byte[count];
        Array.Copy(data, offset, copy, 0, count);
        Sent.Add((connection, copy));
        return true;
    }

    public int ReceiveMessages(ulong connection, List<byte[]> output, int maxMessages)
    {
        if (network != null) return network.Receive(this, connection, output, maxMessages);
        if (!standaloneIncoming.TryGetValue(connection, out var queue)) return 0;
        var count = 0;
        while (queue.Count > 0 && count < maxMessages)
        {
            output.Add(queue.Dequeue());
            count++;
        }
        return count;
    }

    public bool FailPoll { get; set; }
    public void PollEvents(List<SteamP2pBackendEvent> output)
    {
        if (FailPoll) throw new InvalidOperationException("simulated Steam failure");
        while (events.Count > 0) output.Add(events.Dequeue());
    }

    public void PollJoinRequests(List<SteamP2pJoinRequest> output)
    {
        while (joinRequests.Count > 0) output.Add(joinRequests.Dequeue());
    }

    public bool SetRichPresence(string key, string value)
    {
        RichPresenceCalls.Add(key + "=" + value);
        if (!SetRichPresenceResult) return false;
        RichPresence[key] = value;
        return true;
    }

    public void ClearRichPresence()
    {
        ClearRichPresenceCalls++;
        RichPresence.Clear();
    }

    public string GetLaunchCommandLine() => LaunchCommandLine;

    public void Dispose() { }
    public void Emit(SteamP2pBackendEvent change) => events.Enqueue(change);
    public void Deliver(ulong handle, byte[] data)
    {
        if (!standaloneIncoming.TryGetValue(handle, out var queue))
            standaloneIncoming[handle] = queue = new Queue<byte[]>();
        queue.Enqueue(data);
    }
    public void DeliverJoinRequest(ulong friendSteamId, string connectString) =>
        joinRequests.Enqueue(new SteamP2pJoinRequest { FriendSteamId = friendSteamId, ConnectString = connectString });
}
