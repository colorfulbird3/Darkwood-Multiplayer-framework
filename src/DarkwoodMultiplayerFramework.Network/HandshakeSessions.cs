using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Net.Sockets;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;

namespace DarkwoodMultiplayerFramework.Network;

// v0.9.2 P0-BUILD-IDENTITY：把 build mismatch / dirty 详情打清楚（不依赖 logger 字段）。
internal static class HandshakeBuildIdentityLog
{
    public static void Log(string direction, string errorCode, ProtocolIdentity remote, ProtocolIdentity local)
    {
        try
        {
            System.Console.WriteLine($"[BUILD-MISMATCH] {direction} reject code={errorCode}");
            System.Console.WriteLine($"[BUILD] remote: commit={(remote.GitCommit?.Length >= 12 ? remote.GitCommit.Substring(0, 12) : remote.GitCommit)} dirty={remote.Dirty} source={remote.SourceFingerprint} hash={remote.SourceHash}");
            System.Console.WriteLine($"[BUILD] local : commit={(local.GitCommit?.Length >= 12 ? local.GitCommit.Substring(0, 12) : local.GitCommit)} dirty={local.Dirty} source={local.SourceFingerprint} hash={local.SourceHash}");
            if (remote.Dirty || local.Dirty)
                System.Console.WriteLine("[BUILD] local working tree contains uncommitted changes");
        }
        catch { }
    }
}

public sealed class ClientHandshakeSession : IDisposable
{
    private readonly ITransport transport;
    private uint sequence;
    private readonly Stopwatch phaseTimer = new Stopwatch();
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(20);
    public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public ClientHandshakeSession(ITransport transport, ProtocolIdentity identity)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        Session = new NetworkSession(identity);
        transport.Connected += OnConnected; transport.DataReceived += OnData; transport.Disconnected += OnDisconnected;
    }
    public NetworkSession Session { get; }
    public bool HandshakeComplete { get; private set; }
    public int PeerId { get; private set; } = -1;
    public Guid HostSessionId { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    /// <summary>Stable player identity sent in ClientHello; the host uses it for hot-join profile persistence. Set before Connect.</summary>
    public string GuestKey { get; set; } = "Player";
    public event Action? HandshakeSucceeded;
    public event Action<string>? HandshakeFailed;
    public event Action<ProtocolEnvelope>? MessageReceived;
    public void Connect(string address, ushort port)
    {
        if (Session.Lifecycle.State != ConnectionState.Disconnected && Session.Lifecycle.State != ConnectionState.Failed) throw new InvalidOperationException("Client session is already active.");
        if (Session.Lifecycle.State == ConnectionState.Failed) Session.Lifecycle.MoveTo(ConnectionState.Disconnected);
        if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("Server address is required.", nameof(address));
        if (port == 0) throw new ArgumentOutOfRangeException(nameof(port));
        LastError = string.Empty; HandshakeComplete = false; PeerId = -1; HostSessionId = Guid.Empty; sequence = 0;
        Session.Lifecycle.MoveTo(ConnectionState.Connecting);
        phaseTimer.Restart();
        try { transport.Connect(address.Trim(), port); }
        catch (Exception error)
        {
            var code = error.GetBaseException() is SocketException socket
                ? ConnectionErrors.SocketCode(socket.SocketErrorCode) : "TCP_CONNECT_FAILED";
            Fail((transport is SteamP2pClientTransport ? "STEAM_CONNECT_FAILED" : code) + ": " + error.GetBaseException().Message);
        }
    }
    public void Tick(int processLimit = 100)
    {
        // Drain received events first. A slow game frame must not discard a queued reply.
        transport.Tick(processLimit);
        var state = Session.Lifecycle.State;
        if (state == ConnectionState.Connecting && phaseTimer.Elapsed >= ConnectTimeout)
            Fail(transport is SteamP2pClientTransport ? "STEAM_CONNECT_TIMEOUT" : "TCP_CONNECT_TIMEOUT");
        else if (state == ConnectionState.VersionChecking && phaseTimer.Elapsed >= HandshakeTimeout)
            Fail(transport is SteamP2pClientTransport ? "STEAM_HANDSHAKE_TIMEOUT" : "HANDSHAKE_TIMEOUT");
    }
    public void Stop()
    {
        phaseTimer.Reset();
        if (Session.Lifecycle.State == ConnectionState.Disconnected) return;
        if (Session.Lifecycle.State == ConnectionState.Failed) { transport.Stop(); Session.Lifecycle.MoveTo(ConnectionState.Disconnected); }
        else { Session.Lifecycle.MoveTo(ConnectionState.Stopping); transport.Stop(); Session.Lifecycle.MoveTo(ConnectionState.Disconnected); }
        HandshakeComplete = false;
    }
    public void Dispose()
    {
        transport.Connected -= OnConnected; transport.DataReceived -= OnData; transport.Disconnected -= OnDisconnected;
        try { Stop(); } catch { transport.Stop(); }
        transport.Dispose();
    }
    private void OnConnected()
    {
        if (Session.Lifecycle.State != ConnectionState.Connecting) return;
        Session.Lifecycle.MoveTo(ConnectionState.VersionChecking);
        phaseTimer.Restart();
        Send(ProtocolMessageType.ClientHello, Session.SessionId, HandshakeProtocolCodec.Encode(new ClientHello(Session.Identity, GuestKey ?? string.Empty)), TransportChannel.Control);
    }
    private void OnData(ArraySegment<byte> packet)
    {
        if (Session.Lifecycle.State == ConnectionState.Failed || Session.Lifecycle.State == ConnectionState.Disconnected
            || Session.Lifecycle.State == ConnectionState.Stopping) return;
        try
        {
            var envelope = ProtocolEnvelopeCodec.Decode(packet);
            if (Session.Lifecycle.State != ConnectionState.VersionChecking)
            {
                if (!HandshakeComplete) throw new InvalidDataException("Protocol packet arrived before handshake completion.");
                if (envelope.SessionId != HostSessionId) throw new InvalidDataException("Protocol packet session id mismatch.");
                MessageReceived?.Invoke(envelope);
                return;
            }
            if (envelope.MessageType == ProtocolMessageType.HandshakeReject)
            {
                var rejection = HandshakeProtocolCodec.DecodeReject(envelope.Payload);
                RequireMatchingEnvelope(envelope, rejection.HostIdentity);
                Fail(rejection.HostIdentity.FrameworkVersion == Session.Identity.FrameworkVersion
                    ? rejection.ErrorCode : "INCOMPATIBLE_FRAMEWORK_VERSION");
                return;
            }
            if (envelope.MessageType != ProtocolMessageType.ServerHello) throw new InvalidDataException("Expected ServerHello.");
            if (HandshakeProtocolCodec.ReadHelloFramework(envelope.Payload) != Session.Identity.FrameworkVersion)
            {
                Fail("INCOMPATIBLE_FRAMEWORK_VERSION");
                return;
            }
            var hello = HandshakeProtocolCodec.DecodeServerHello(envelope.Payload);
            RequireMatchingEnvelope(envelope, hello.Identity);
            var validation = HandshakeValidator.Validate(hello.Identity, Session.Identity);
            if (!validation.Accepted)
            {
                HandshakeBuildIdentityLog.Log("client→server", validation.ErrorCode, hello.Identity, Session.Identity);
                Fail(string.IsNullOrEmpty(validation.ErrorDetail) ? validation.ErrorCode : $"{validation.ErrorCode} ({validation.ErrorDetail})");
                return;
            }
            phaseTimer.Reset();
            HostSessionId = envelope.SessionId; PeerId = hello.PeerId; HandshakeComplete = true;
            Session.Lifecycle.MoveTo(ConnectionState.SaveTransfer); HandshakeSucceeded?.Invoke();
        }
        catch (Exception error) { Fail((HandshakeComplete ? "CLIENT_PROTOCOL_FAILED: " : "INVALID_HANDSHAKE_PACKET: ") + error.Message); }
    }
    private void OnDisconnected()
    {
        var state = Session.Lifecycle.State;
        if (state == ConnectionState.Stopping || state == ConnectionState.Disconnected || state == ConnectionState.Failed) return;
        if (state == ConnectionState.Connecting)
            Fail((transport as IConnectErrorSource)?.ConnectError ?? "TCP_CONNECT_FAILED");
        else if (state == ConnectionState.VersionChecking) Fail(transport is SteamP2pClientTransport ? "STEAM_HANDSHAKE_DISCONNECTED" : "HANDSHAKE_DISCONNECTED");
        else Fail("TRANSPORT_DISCONNECTED");
    }
    private void Send(ProtocolMessageType type, Guid sessionId, byte[] payload, TransportChannel channel)
    {
        var envelope = new ProtocolEnvelope(ProtocolVersions.EnvelopeProtocol, type, ProtocolFlags.Reliable, ++sequence, sessionId, payload);
        transport.Send(new ArraySegment<byte>(ProtocolEnvelopeCodec.Encode(envelope)), channel);
    }
    public void Send(ProtocolMessageType type, byte[] payload, TransportChannel channel = TransportChannel.ReliableGameplay)
    {
        if (!HandshakeComplete || HostSessionId == Guid.Empty) throw new InvalidOperationException("Handshake is not complete.");
        Send(type, HostSessionId, payload, channel);
    }
    private static void RequireMatchingEnvelope(ProtocolEnvelope envelope, ProtocolIdentity identity)
    {
        if (envelope.ProtocolVersion != ProtocolVersions.EnvelopeProtocol) throw new InvalidDataException("Envelope protocol version differs from the framework constant.");
    }
    public void Fail(string error)
    {
        if (Session.Lifecycle.State == ConnectionState.Failed) return;
        phaseTimer.Reset();
        LastError = error; HandshakeComplete = false;
        if (Session.Lifecycle.State != ConnectionState.Disconnected && Session.Lifecycle.State != ConnectionState.Stopping) Session.Lifecycle.MoveTo(ConnectionState.Failed);
        transport.Stop();
        HandshakeFailed?.Invoke(error);
    }
}

public sealed class HostHandshakeSession : IDisposable
{
    private sealed class Peer { public bool Ready; public ProtocolIdentity Identity; public string GuestKey = string.Empty; public uint LastSequence; }
    private readonly IServerTransport transport;
    private readonly Dictionary<int, Peer> peers = new Dictionary<int, Peer>();
    private uint sequence;
    public HostHandshakeSession(IServerTransport transport, ProtocolIdentity identity)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport)); Identity = identity; Session = new NetworkSession(identity); SessionId = Session.SessionId;
        transport.Connected += OnConnected; transport.DataReceived += OnData; transport.Disconnected += OnDisconnected;
    }
    public ProtocolIdentity Identity { get; }
    public NetworkSession Session { get; }
    public Guid SessionId { get; }
    public bool IsActive => transport.IsActive;
    /// <summary>Maximum number of handshake-complete peers. A negative value means unlimited. New ClientHello beyond the limit is rejected with SESSION_FULL.</summary>
    public int MaxPeers { get; set; } = -1;
    public int ReadyPeerCount { get { var count=0; foreach(var peer in peers.Values) if(peer.Ready) count++; return count; } }
    public event Action<int>? PeerAccepted;
    public event Action<int,string>? PeerRejected;
    public event Action<int>? PeerDisconnected;
    public event Action<int,ProtocolEnvelope>? MessageReceived;
    public bool TryGetPeerGuestKey(int connectionId, out string guestKey) { if (peers.TryGetValue(connectionId, out var peer)) { guestKey = peer.GuestKey; return true; } guestKey = string.Empty; return false; }
    public void Start(ushort port)
    {
        if (port == 0) throw new ArgumentOutOfRangeException(nameof(port));
        peers.Clear(); sequence = 0; transport.Start(port);
    }
    public void Tick(int processLimit = 100) => transport.Tick(processLimit);
    public void Stop() { transport.Stop(); peers.Clear(); }
    public void Dispose()
    {
        transport.Connected -= OnConnected; transport.DataReceived -= OnData; transport.Disconnected -= OnDisconnected;
        Stop(); transport.Dispose();
    }
    private void OnConnected(int connectionId) => peers[connectionId] = new Peer();
    private void OnData(int connectionId, ArraySegment<byte> packet)
    {
        if (!peers.TryGetValue(connectionId, out var peer)) peers[connectionId] = peer = new Peer();
        try
        {
            var envelope = ProtocolEnvelopeCodec.Decode(packet);
            if (peer.Ready)
            {
                if (envelope.SessionId != SessionId) throw new InvalidDataException("Protocol packet session id mismatch.");
                if (envelope.Sequence <= peer.LastSequence) throw new InvalidDataException("Protocol sequence is stale.");
                peer.LastSequence = envelope.Sequence;
                MessageReceived?.Invoke(connectionId,envelope);
                return;
            }
            if (envelope.MessageType != ProtocolMessageType.ClientHello) throw new InvalidDataException("Expected ClientHello.");
            if (envelope.Sequence <= peer.LastSequence) throw new InvalidDataException("Handshake sequence is stale.");
            peer.LastSequence = envelope.Sequence;
            if (envelope.ProtocolVersion != ProtocolVersions.EnvelopeProtocol) throw new InvalidDataException("Envelope protocol version differs from the framework constant.");
            // Only the framework string is safe to parse before the schema gate.
            if (HandshakeProtocolCodec.ReadHelloFramework(envelope.Payload) != Identity.FrameworkVersion)
            {
                Reject(connectionId, "INCOMPATIBLE_FRAMEWORK_VERSION");
                return;
            }
            var hello = HandshakeProtocolCodec.DecodeClientHello(envelope.Payload);
            var result = HandshakeValidator.Validate(Identity, hello.Identity);
            if (!result.Accepted)
            {
                HandshakeBuildIdentityLog.Log("server→client", result.ErrorCode, Identity, hello.Identity);
                Reject(connectionId, string.IsNullOrEmpty(result.ErrorDetail) ? result.ErrorCode : $"{result.ErrorCode} ({result.ErrorDetail})");
                return;
            }
            if (!peer.Ready && MaxPeers >= 0 && ReadyPeerCount >= MaxPeers) { Reject(connectionId, "SESSION_FULL"); return; }
            peer.Identity = hello.Identity; peer.GuestKey = hello.GuestKey ?? string.Empty; peer.Ready = true;
            Send(connectionId, ProtocolMessageType.ServerHello, HandshakeProtocolCodec.Encode(new ServerHello(Identity, connectionId)));
            PeerAccepted?.Invoke(connectionId);
        }
        catch (Exception error) { Reject(connectionId, "INVALID_HANDSHAKE_PACKET: " + error.Message); }
    }
    private void Reject(int connectionId, string error)
    {
        try { Send(connectionId, ProtocolMessageType.HandshakeReject, HandshakeProtocolCodec.Encode(new HandshakeReject(error, Identity))); }
        finally { if (peers.TryGetValue(connectionId, out var peer)) peer.Ready=false; PeerRejected?.Invoke(connectionId,error); }
    }
    private void OnDisconnected(int connectionId) { peers.Remove(connectionId); PeerDisconnected?.Invoke(connectionId); }
    private void Send(int connectionId, ProtocolMessageType type, byte[] payload, TransportChannel channel = TransportChannel.Control)
    {
        var envelope = new ProtocolEnvelope(ProtocolVersions.EnvelopeProtocol, type, ProtocolFlags.Reliable, ++sequence, SessionId, payload);
        transport.Send(connectionId, new ArraySegment<byte>(ProtocolEnvelopeCodec.Encode(envelope)), channel);
    }
    public void SendMessage(int connectionId, ProtocolMessageType type, byte[] payload, TransportChannel channel = TransportChannel.ReliableGameplay)
    {
        if (!peers.TryGetValue(connectionId,out var peer) || !peer.Ready) throw new InvalidOperationException("Peer handshake is not complete.");
        Send(connectionId,type,payload,channel);
    }
}
