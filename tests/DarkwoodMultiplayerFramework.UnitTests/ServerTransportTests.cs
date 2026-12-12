using System;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class ServerTransportTests
{
    private sealed class TestServer : IServerTransport
    {
        public bool IsActive { get; private set; }
        public TransportCapabilities Capabilities => TransportCapabilities.Reliable;
        public event Action<int>? Connected;
        public event Action<int, ArraySegment<byte>>? DataReceived;
        public event Action<int>? Disconnected;
        public int Recipient, Budget;
        public ProtocolEnvelope Last;
        public TransportChannel Channel;
        public void Start(ushort port) => IsActive = true;
        public void Stop() => IsActive = false;
        public void Dispose() => Stop();
        public void Disconnect(int id) => Disconnected?.Invoke(id);
        public void Tick(int processLimit = 100) => Budget = processLimit;
        public void Send(int id, ArraySegment<byte> payload, TransportChannel channel = TransportChannel.ReliableGameplay)
        {
            Recipient = id;
            Channel = channel;
            Last = ProtocolEnvelopeCodec.Decode(payload);
        }
        public void Hello(int id, ProtocolIdentity identity)
        {
            Connected?.Invoke(id);
            var packet = new ProtocolEnvelope(ProtocolVersions.EnvelopeProtocol, ProtocolMessageType.ClientHello,
                ProtocolFlags.Reliable, 1, Guid.NewGuid(), HandshakeProtocolCodec.Encode(new ClientHello(identity,"guest")));
            DataReceived?.Invoke(id,new ArraySegment<byte>(ProtocolEnvelopeCodec.Encode(packet)));
        }
    }

    [Fact]
    public void HandshakeAndChannelsUseInjectedServer()
    {
        var identity = new ProtocolIdentity(ProtocolVersions.Framework,"game","commit","hash");
        var endpoint = new TestServer();
        using var host = new HostHandshakeSession(endpoint,identity);
        host.Start(17777);
        host.Tick(32);
        Assert.True(endpoint.IsActive);
        Assert.Equal(32, endpoint.Budget);
        endpoint.Hello(9,identity);
        Assert.Equal(1,host.ReadyPeerCount);
        Assert.Equal(9,endpoint.Recipient);
        Assert.Equal(ProtocolMessageType.ServerHello, endpoint.Last.MessageType);
        Assert.Equal(TransportChannel.Control,endpoint.Channel);
        host.SendMessage(9,ProtocolMessageType.WorldSnapshotChunk,new byte[]{1},TransportChannel.Bulk);
        Assert.Equal(host.SessionId,endpoint.Last.SessionId);
        Assert.Equal(TransportChannel.Bulk,endpoint.Channel);
        endpoint.Disconnect(9);
        Assert.Equal(0,host.ReadyPeerCount);
        Assert.Throws<InvalidOperationException>(() => host.SendMessage(9,ProtocolMessageType.WorldSnapshotChunk,new byte[]{1}));
        host.Stop();
        Assert.False(endpoint.IsActive);
    }

    [Fact]
    public void RejectDoesNotGrantSession()
    {
        var endpoint = new TestServer();
        using var host = new HostHandshakeSession(endpoint,new ProtocolIdentity(ProtocolVersions.Framework,"game"));
        host.Start(17777);
        endpoint.Hello(3,new ProtocolIdentity("old","game"));
        Assert.Equal(ProtocolMessageType.HandshakeReject,endpoint.Last.MessageType);
        Assert.Equal(0,host.ReadyPeerCount);
    }
}
