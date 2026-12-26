using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DarkwoodMultiplayerFramework.Network;

/// <summary>Steam P2P connection states mirrored from ESteamNetworkingConnectionState.</summary>
public enum SteamP2pConnectionState
{
    None = 0,
    Connecting = 1,
    FindingRoute = 2,
    Connected = 3,
    ClosedByPeer = 4,
    ProblemDetectedLocally = 5,
    FinWait = -1,
    Linger = -2,
    Dead = -3
}

public readonly struct SteamP2pEndpoint
{
    public SteamP2pEndpoint(ulong steamId, ushort virtualPort)
    {
        SteamId = steamId;
        VirtualPort = virtualPort;
    }

    public ulong SteamId { get; }
    public ushort VirtualPort { get; }

    public override string ToString() =>
        SteamId.ToString(CultureInfo.InvariantCulture) + ":" + VirtualPort.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Steam Rich Presence "connect" value. Steam expects a command-line fragment; when a friend
/// chooses "Join Game", Steam appends it to the launch command line or delivers it in
/// GameRichPresenceJoinRequested_t.m_rgchConnect.
/// </summary>
public static class SteamP2pConnectString
{
    public const string Token = "+connect_dmf_p2p";

    public static string Build(ulong steamId, ushort virtualPort)
    {
        if (steamId == 0) throw new ArgumentOutOfRangeException(nameof(steamId));
        if (virtualPort == 0) throw new ArgumentOutOfRangeException(nameof(virtualPort));
        return Token + " " + steamId.ToString(CultureInfo.InvariantCulture) + ":" + virtualPort.ToString(CultureInfo.InvariantCulture);
    }

    public static bool TryParse(string? value, out SteamP2pEndpoint endpoint)
    {
        endpoint = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!.Trim();
        if (text.StartsWith(Token + " ", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(Token.Length + 1).Trim();
        else if (text.StartsWith(Token + "=", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(Token.Length + 1).Trim();
        else
            return false;
        return TryParseEndpoint(text, out endpoint);
    }

    public static bool TryParseEndpoint(string? value, out SteamP2pEndpoint endpoint)
    {
        endpoint = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value!.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!TryParseSteamId(parts[0], out var steamId)) return false;
        if (!ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port == 0) return false;
        endpoint = new SteamP2pEndpoint(steamId, port);
        return true;
    }

    public static bool TryParseSteamId(string? value, out ulong steamId)
    {
        steamId = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!.Trim();
        if (text.Length < 17 || text.Length > 20) return false;
        return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out steamId) && steamId != 0;
    }
}

/// <summary>Manual DMF panel address forms for Steam P2P.</summary>
public static class SteamP2pAddress
{
    public static bool LooksLikeSteamAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!.Trim();
        return text.StartsWith("steam:", StringComparison.OrdinalIgnoreCase) ||
            SteamP2pConnectString.TryParseSteamId(text, out _);
    }

    public static bool TryParse(string? value, ushort defaultPort, out SteamP2pEndpoint endpoint)
    {
        endpoint = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!.Trim();
        if (text.StartsWith("steam:", StringComparison.OrdinalIgnoreCase))
        {
            text = text.Substring(6).Trim();
            var parts = text.Split(':');
            if (parts.Length < 1 || parts.Length > 2) return false;
            if (!SteamP2pConnectString.TryParseSteamId(parts[0], out var steamId)) return false;
            var port = defaultPort;
            if (parts.Length == 2 &&
                (!ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port == 0))
                return false;
            if (port == 0) return false;
            endpoint = new SteamP2pEndpoint(steamId, port);
            return true;
        }
        if (SteamP2pConnectString.TryParseSteamId(text, out var plainId))
        {
            if (defaultPort == 0) return false;
            endpoint = new SteamP2pEndpoint(plainId, defaultPort);
            return true;
        }
        return false;
    }
}

/// <summary>Validates Steam friend join callbacks and launch command lines.</summary>
public static class SteamP2pJoinRules
{
    public static bool TryResolve(ulong friendSteamId, string? connectString, out SteamP2pEndpoint endpoint, out string error)
    {
        endpoint = default;
        error = string.Empty;
        if (!SteamP2pConnectString.TryParse(connectString, out endpoint))
        {
            error = "INVALID_CONNECT_STRING";
            return false;
        }
        if (friendSteamId != 0 && endpoint.SteamId != friendSteamId)
        {
            endpoint = default;
            error = "FRIEND_STEAM_ID_MISMATCH";
            return false;
        }
        return true;
    }

    public static bool TryExtractConnectFromArgs(IEnumerable<string>? args, out string connectString, out SteamP2pEndpoint endpoint)
    {
        connectString = string.Empty;
        endpoint = default;
        if (args == null) return false;
        var tokens = new List<string>(args);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = (tokens[i] ?? string.Empty).Trim();
            if (token.Length == 0) continue;
            if (SteamP2pConnectString.TryParse(token, out endpoint))
            {
                connectString = SteamP2pConnectString.Build(endpoint.SteamId, endpoint.VirtualPort);
                return true;
            }
            if (string.Equals(token, SteamP2pConnectString.Token, StringComparison.OrdinalIgnoreCase) && i + 1 < tokens.Count)
            {
                var combined = SteamP2pConnectString.Token + " " + tokens[i + 1];
                if (SteamP2pConnectString.TryParse(combined, out endpoint))
                {
                    connectString = SteamP2pConnectString.Build(endpoint.SteamId, endpoint.VirtualPort);
                    return true;
                }
            }
        }
        return false;
    }

    public static bool TryExtractConnectFromCommandLine(string? commandLine, out string connectString, out SteamP2pEndpoint endpoint)
    {
        connectString = string.Empty;
        endpoint = default;
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        return TryExtractConnectFromArgs(Tokenize(commandLine!), out connectString, out endpoint);
    }

    internal static List<string> Tokenize(string commandLine)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var quote = '\0';
        foreach (var c in commandLine)
        {
            if (quoted)
            {
                if (c == quote) quoted = false;
                else current.Append(c);
            }
            else if (c == '"' || c == '\'')
            {
                quoted = true;
                quote = c;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }
}

public sealed class SteamP2pBackendEvent
{
    public ulong ListenSocket { get; set; }
    public ulong Connection { get; set; }
    public SteamP2pConnectionState State { get; set; }
    public SteamP2pConnectionState OldState { get; set; }
    public ulong RemoteSteamId { get; set; }
    public bool Incoming { get; set; }
    public string Debug { get; set; } = string.Empty;
}

public sealed class SteamP2pJoinRequest
{
    public ulong FriendSteamId { get; set; }
    public string ConnectString { get; set; } = string.Empty;
}

/// <summary>
/// Minimal Steamworks boundary. The DarkwoodAdapter implements this over SteamNetworkingSockets
/// and SteamFriends; tests use an in-memory implementation.
/// </summary>
public interface ISteamP2pBackend : IDisposable
{
    bool IsAvailable { get; }
    ulong LocalSteamId { get; }
    void InitRelayNetworkAccess();
    ulong CreateListenSocket(int virtualPort);
    void CloseListenSocket(ulong socket);
    ulong ConnectP2P(ulong remoteSteamId, int virtualPort);
    bool AcceptConnection(ulong connection);
    bool CloseConnection(ulong connection, int reason, string debug);
    bool SendReliable(ulong connection, byte[] data, int offset, int count);
    int ReceiveMessages(ulong connection, List<byte[]> output, int maxMessages);
    void PollEvents(List<SteamP2pBackendEvent> output);
    void PollJoinRequests(List<SteamP2pJoinRequest> output);
    bool SetRichPresence(string key, string value);
    void ClearRichPresence();
    string GetLaunchCommandLine();
}

public static class SteamP2pTransportLimits
{
    public const int MaxMessageBytes = 512 * 1024;
    public const int ReceiveBatchSize = 64;
}

public sealed class SteamP2pServerTransport : IServerTransport
{
    private readonly ISteamP2pBackend backend;
    private readonly Action<string>? log;
    private readonly Dictionary<ulong, int> idByHandle = new Dictionary<ulong, int>();
    private readonly Dictionary<int, ulong> handleById = new Dictionary<int, ulong>();
    private readonly List<SteamP2pBackendEvent> events = new List<SteamP2pBackendEvent>();
    private readonly List<byte[]> received = new List<byte[]>();
    private ulong listenSocket;
    private int nextConnectionId = 1;
    private bool active;

    public SteamP2pServerTransport(ISteamP2pBackend backend, Action<string>? log = null)
    {
        this.backend = backend ?? throw new ArgumentNullException(nameof(backend));
        this.log = log;
    }

    public bool IsActive => active && listenSocket != 0;
    public TransportCapabilities Capabilities => TransportCapabilities.Reliable;
    public event Action<int>? Connected;
    public event Action<int, ArraySegment<byte>>? DataReceived;
    public event Action<int>? Disconnected;

    public void Start(ushort port)
    {
        if (port == 0) throw new ArgumentOutOfRangeException(nameof(port));
        if (active) throw new InvalidOperationException("Steam P2P server is already active.");
        if (!backend.IsAvailable) throw new InvalidOperationException("Steam P2P is unavailable.");
        var socket = backend.CreateListenSocket(port);
        if (socket == 0) throw new InvalidOperationException("Steam P2P listen socket could not be created.");
        listenSocket = socket;
        active = true;
        nextConnectionId = 1;
        idByHandle.Clear();
        handleById.Clear();
        log?.Invoke($"[P2P] server listening virtualPort={port}");
    }

    public void Tick(int processLimit = 100)
    {
        if (!active || processLimit <= 0) return;
        events.Clear();
        try { backend.PollEvents(events); }
        catch { active = false; throw; }
        for (var i = 0; i < events.Count; i++)
        {
            if (!active) return;
            HandleEvent(events[i]);
        }
        if (!active || handleById.Count == 0) return;
        var budget = processLimit;
        var handles = new List<ulong>(idByHandle.Keys);
        for (var i = 0; i < handles.Count && budget > 0 && active; i++)
        {
            var handle = handles[i];
            if (!idByHandle.TryGetValue(handle, out var connectionId)) continue;
            received.Clear();
            var max = Math.Min(SteamP2pTransportLimits.ReceiveBatchSize, budget);
            int count;
            try { count = backend.ReceiveMessages(handle, received, max); }
            catch { active = false; throw; }
            if (count <= 0) continue;
            if (count > budget) count = budget;
            budget -= count;
            for (var j = 0; j < received.Count && active; j++)
            {
                var data = received[j];
                if (data == null || data.Length == 0) continue;
                DataReceived?.Invoke(connectionId, new ArraySegment<byte>(data));
            }
        }
    }

    private void HandleEvent(SteamP2pBackendEvent change)
    {
        if (change == null) return;
        switch (change.State)
        {
            case SteamP2pConnectionState.Connecting:
                if (change.Incoming && (change.ListenSocket == 0 || change.ListenSocket == listenSocket)) AcceptIncoming(change.Connection);
                break;
            case SteamP2pConnectionState.Connected:
                // Incoming sockets must first pass AcceptConnection in Connecting.
                break;
            case SteamP2pConnectionState.ClosedByPeer:
            case SteamP2pConnectionState.ProblemDetectedLocally:
            case SteamP2pConnectionState.Dead:
                if (!idByHandle.TryGetValue(change.Connection, out var lostId)) break;
                RemoveConnection(change.Connection, out lostId);
                if (change.State != SteamP2pConnectionState.Dead)
                    backend.CloseConnection(change.Connection, 0, "peer disconnected");
                log?.Invoke($"[P2P] peer disconnected connection={lostId} state={change.State} debug={change.Debug}");
                Disconnected?.Invoke(lostId);
                break;
        }
    }

    private void AcceptIncoming(ulong handle)
    {
        if (handle == 0 || idByHandle.ContainsKey(handle)) return;
        if (!backend.AcceptConnection(handle))
        {
            log?.Invoke($"[P2P] accept failed handle={handle}");
            backend.CloseConnection(handle, 0, "accept failed");
            return;
        }
        var connectionId = nextConnectionId++;
        idByHandle[handle] = connectionId;
        handleById[connectionId] = handle;
        log?.Invoke($"[P2P] peer connected connection={connectionId}");
        Connected?.Invoke(connectionId);
    }

    private bool RemoveConnection(ulong handle, out int connectionId)
    {
        connectionId = 0;
        if (!idByHandle.TryGetValue(handle, out connectionId)) return false;
        idByHandle.Remove(handle);
        handleById.Remove(connectionId);
        return true;
    }

    public void Send(int connectionId, ArraySegment<byte> payload, TransportChannel channel = TransportChannel.ReliableGameplay)
    {
        if (!active) throw new InvalidOperationException("Steam P2P server is not active.");
        if (!handleById.TryGetValue(connectionId, out var handle))
            throw new InvalidOperationException($"Steam P2P connection {connectionId} is not active.");
        if (payload.Array == null || payload.Offset < 0 || payload.Count < 0 || payload.Offset + payload.Count > payload.Array.Length)
            throw new ArgumentException("Invalid payload segment.", nameof(payload));
        if (payload.Count == 0) return;
        if (payload.Count > SteamP2pTransportLimits.MaxMessageBytes)
            throw new InvalidOperationException($"Steam P2P message size {payload.Count} exceeds {SteamP2pTransportLimits.MaxMessageBytes} bytes.");
        if (!backend.SendReliable(handle, payload.Array, payload.Offset, payload.Count))
            throw new InvalidOperationException($"Steam P2P send failed for connection {connectionId}.");
    }

    public void Disconnect(int connectionId)
    {
        if (!handleById.TryGetValue(connectionId, out var handle)) return;
        RemoveConnection(handle, out _);
        backend.CloseConnection(handle, 0, "local disconnect");
        log?.Invoke($"[P2P] local disconnect connection={connectionId}");
        Disconnected?.Invoke(connectionId);
    }

    public void Stop()
    {
        if (!active && listenSocket == 0 && handleById.Count == 0) return;
        active = false;
        if (listenSocket != 0)
        {
            backend.CloseListenSocket(listenSocket);
            listenSocket = 0;
        }
        var handles = new List<ulong>(idByHandle.Keys);
        idByHandle.Clear();
        handleById.Clear();
        foreach (var handle in handles) backend.CloseConnection(handle, 0, "server stop");
    }

    public void Dispose() => Stop();
}

public sealed class SteamP2pClientTransport : ITransport, IConnectErrorSource
{
    public string ConnectError => "STEAM_CONNECT_FAILED";
    private readonly ISteamP2pBackend backend;
    private readonly Action<string>? log;
    private readonly List<SteamP2pBackendEvent> events = new List<SteamP2pBackendEvent>();
    private readonly List<byte[]> received = new List<byte[]>();
    private ulong handle;
    private bool connected;
    private bool stopped;
    private bool disconnectRaised;

    public SteamP2pClientTransport(ISteamP2pBackend backend, Action<string>? log = null)
    {
        this.backend = backend ?? throw new ArgumentNullException(nameof(backend));
        this.log = log;
    }

    public bool IsConnected => handle != 0 && connected;
    public TransportCapabilities Capabilities => TransportCapabilities.Reliable;
    public event Action? Connected;
    public event Action<ArraySegment<byte>>? DataReceived;
    public event Action? Disconnected;

    public void Connect(string address, ushort port)
    {
        if (handle != 0 || connected) throw new InvalidOperationException("Steam P2P client is already active.");
        if (!backend.IsAvailable) throw new InvalidOperationException("Steam P2P is unavailable.");
        if (!SteamP2pAddress.TryParse(address, port, out var endpoint))
            throw new ArgumentException("Invalid Steam P2P address. Use a SteamID64 or steam:<SteamID64>[:port].", nameof(address));
        var next = backend.ConnectP2P(endpoint.SteamId, endpoint.VirtualPort);
        if (next == 0) throw new InvalidOperationException("Steam P2P connect could not be started.");
        handle = next;
        connected = false;
        stopped = false;
        disconnectRaised = false;
        log?.Invoke($"[P2P] client connecting virtualPort={endpoint.VirtualPort}");
    }

    public void Send(ArraySegment<byte> payload, TransportChannel channel = TransportChannel.ReliableGameplay)
    {
        if (payload.Array == null || payload.Offset < 0 || payload.Count < 0 || payload.Offset + payload.Count > payload.Array.Length)
            throw new ArgumentException("Invalid payload segment.", nameof(payload));
        if (payload.Count > SteamP2pTransportLimits.MaxMessageBytes)
            throw new InvalidOperationException($"Steam P2P message size {payload.Count} exceeds {SteamP2pTransportLimits.MaxMessageBytes} bytes.");
        if (payload.Count == 0) return;
        if (handle == 0 || !connected)
        {
            log?.Invoke("[P2P] client send skipped: not connected");
            return;
        }
        if (!backend.SendReliable(handle, payload.Array, payload.Offset, payload.Count))
            log?.Invoke("[P2P] client send failed");
    }

    public void Tick(int processLimit = 100)
    {
        if (handle == 0 || stopped) return;
        events.Clear();
        backend.PollEvents(events);
        for (var i = 0; i < events.Count; i++)
        {
            var change = events[i];
            if (change == null || change.Connection != handle) continue;
            if (change.State == SteamP2pConnectionState.Connected)
            {
                if (!connected)
                {
                    connected = true;
                    Connected?.Invoke();
                    if (handle == 0 || stopped) return;
                }
            }
            else if (change.State == SteamP2pConnectionState.ClosedByPeer ||
                change.State == SteamP2pConnectionState.ProblemDetectedLocally ||
                change.State == SteamP2pConnectionState.Dead)
            {
                if (disconnectRaised) return;
                disconnectRaised = true;
                connected = false;
                var lostHandle = handle;
                handle = 0;
                if (change.State != SteamP2pConnectionState.Dead)
                    backend.CloseConnection(lostHandle, 0, "client disconnected");
                log?.Invoke($"[P2P] client disconnected state={change.State} debug={change.Debug}");
                Disconnected?.Invoke();
                return;
            }
        }
        if (handle == 0 || !connected || stopped) return;
        var max = processLimit <= 0 ? 100 : Math.Min(processLimit, SteamP2pTransportLimits.ReceiveBatchSize);
        max = Math.Min(max, SteamP2pTransportLimits.ReceiveBatchSize);
        received.Clear();
        var count = backend.ReceiveMessages(handle, received, max);
        if (count <= 0) return;
        for (var i = 0; i < received.Count && handle != 0 && !stopped; i++)
        {
            var data = received[i];
            if (data == null || data.Length == 0) continue;
            DataReceived?.Invoke(new ArraySegment<byte>(data));
        }
    }

    public void Stop()
    {
        stopped = true;
        connected = false;
        var current = handle;
        handle = 0;
        if (current != 0) backend.CloseConnection(current, 0, "client stop");
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Combines a LAN/direct TCP transport with Steam P2P transport. Each child keeps its
/// local connection ids; the composite exposes globally unique ids to HostHandshakeSession.
/// </summary>
public sealed class CompositeServerTransport : IServerTransport
{
    private sealed class RouteEntry
    {
        public int ChildIndex;
        public int LocalId;
    }

    private IServerTransport[] children;
    private readonly Action<string>? log;
    private bool[] started;
    private readonly Dictionary<int, RouteEntry> route = new Dictionary<int, RouteEntry>();
    private readonly Dictionary<long, int> reverse = new Dictionary<long, int>();
    private int nextGlobalId = 1;
    private bool active;
    private bool stopping;

    public CompositeServerTransport(IEnumerable<IServerTransport> transports, Action<string>? log = null)
    {
        if (transports == null) throw new ArgumentNullException(nameof(transports));
        var list = new List<IServerTransport>(transports);
        if (list.Count == 0) throw new ArgumentException("At least one transport is required.", nameof(transports));
        children = list.ToArray();
        started = new bool[children.Length];
        this.log = log;
        for (var i = 0; i < children.Length; i++) Wire(i);
    }

    private ushort roomPort;
    private void Wire(int index)
    {
        children[index].Connected += id => OnChildConnected(index, id);
        children[index].DataReceived += (id, payload) => OnChildData(index, id, payload);
        children[index].Disconnected += id => OnChildDisconnected(index, id);
    }

    // Called on the session thread between ticks. Steam emits connections only during Tick.
    public bool TryStartSteam(SteamP2pServerTransport listener)
    {
        if (listener == null) throw new ArgumentNullException(nameof(listener));
        if (!IsActive || stopping) return false;
        var index = Array.IndexOf(children, listener);
        if (index < 0)
        {
            if (children.Length != 1 || children[0] is SteamP2pServerTransport || listener.IsActive) return false;
            index = children.Length;
            Array.Resize(ref children, index + 1);
            Array.Resize(ref started, index + 1);
            children[index] = listener;
            Wire(index);
        }
        if (started[index]) return listener.IsActive;
        try
        {
            listener.Start(roomPort);
            return started[index] = true;
        }
        catch (Exception error)
        {
            log?.Invoke("[P2P] Steam listen retry failed: " + error.Message);
            return false;
        }
    }

    public bool IsActive
    {
        get
        {
            if (!active) return false;
            for (var i = 0; i < started.Length; i++) if (started[i] && children[i].IsActive) return true;
            return false;
        }
    }

    public TransportCapabilities Capabilities => TransportCapabilities.Reliable;
    public event Action<int>? Connected;
    public event Action<int, ArraySegment<byte>>? DataReceived;
    public event Action<int>? Disconnected;

    public void Start(ushort port)
    {
        if (port == 0) throw new ArgumentOutOfRangeException(nameof(port));
        if (active) throw new InvalidOperationException("Composite transport is already active.");
        active = true;
        stopping = false;
        roomPort = port;
        nextGlobalId = 1;
        route.Clear();
        reverse.Clear();
        var errors = new List<string>();
        var startedCount = 0;
        for (var i = 0; i < children.Length; i++)
        {
            try
            {
                children[i].Start(port);
                started[i] = true;
                startedCount++;
            }
            catch (Exception error)
            {
                started[i] = false;
                errors.Add(children[i].GetType().Name + ": " + error.Message);
                log?.Invoke($"[P2P] transport child failed to start: {children[i].GetType().Name}: {error.Message}");
            }
        }
        if (startedCount == 0)
        {
            active = false;
            throw new InvalidOperationException("No transport could start: " + string.Join("; ", errors));
        }
    }

    public void Tick(int processLimit = 100)
    {
        if (!active) return;
        for (var i = 0; i < children.Length; i++)
        {
            if (!started[i]) continue;
            try { children[i].Tick(processLimit); }
            catch (Exception error) when (!children[i].IsActive)
            {
                started[i] = false;
                try { children[i].Stop(); }
                catch (Exception stopError) { log?.Invoke("[P2P] cleanup failed: " + stopError.Message); }
                var lost = new List<int>();
                foreach (var entry in route)
                    if (entry.Value.ChildIndex == i) lost.Add(entry.Key);
                foreach (var id in lost) { RemoveMapping(id); Disconnected?.Invoke(id); }
                if (!IsActive) throw;
                log?.Invoke("[P2P] 已停用故障通道，其他通道继续运行：" + error.Message);
            }
        }
    }

    public void Send(int connectionId, ArraySegment<byte> payload, TransportChannel channel = TransportChannel.ReliableGameplay)
    {
        if (!active) throw new InvalidOperationException("Composite transport is not active.");
        if (!route.TryGetValue(connectionId, out var entry))
            throw new InvalidOperationException($"Composite transport connection {connectionId} is not active.");
        children[entry.ChildIndex].Send(entry.LocalId, payload, channel);
    }

    public void Disconnect(int connectionId)
    {
        if (!route.TryGetValue(connectionId, out var entry)) return;
        RemoveMapping(connectionId);
        children[entry.ChildIndex].Disconnect(entry.LocalId);
        Disconnected?.Invoke(connectionId);
    }

    public void Stop()
    {
        stopping = true;
        active = false;
        for (var i = 0; i < children.Length; i++)
        {
            if (!started[i]) continue;
            started[i] = false;
            try { children[i].Stop(); }
            catch (Exception error) { log?.Invoke($"[P2P] transport child stop failed: {children[i].GetType().Name}: {error.Message}"); }
        }
        route.Clear();
        reverse.Clear();
    }

    public void Dispose() => Stop();

    private static long Key(int childIndex, int localId) => ((long)childIndex << 32) | (uint)localId;

    private void OnChildConnected(int childIndex, int localId)
    {
        if (!active || stopping) return;
        var key = Key(childIndex, localId);
        if (reverse.ContainsKey(key)) return;
        var globalId = nextGlobalId++;
        route[globalId] = new RouteEntry { ChildIndex = childIndex, LocalId = localId };
        reverse[key] = globalId;
        Connected?.Invoke(globalId);
    }

    private void OnChildData(int childIndex, int localId, ArraySegment<byte> payload)
    {
        if (!active || stopping) return;
        if (!reverse.TryGetValue(Key(childIndex, localId), out var globalId)) return;
        DataReceived?.Invoke(globalId, payload);
    }

    private void OnChildDisconnected(int childIndex, int localId)
    {
        if (!active || stopping) return;
        var key = Key(childIndex, localId);
        if (!reverse.TryGetValue(key, out var globalId)) return;
        reverse.Remove(key);
        route.Remove(globalId);
        Disconnected?.Invoke(globalId);
    }

    private void RemoveMapping(int globalId)
    {
        if (!route.TryGetValue(globalId, out var entry)) return;
        route.Remove(globalId);
        var key = Key(entry.ChildIndex, entry.LocalId);
        if (reverse.TryGetValue(key, out var mapped) && mapped == globalId) reverse.Remove(key);
    }
}

/// <summary>Publishes/clears the Steam Rich Presence "connect" key that enables Join Game.</summary>
public sealed class SteamP2pHostAdvertiser
{
    public const string StatusText = "Darkwood co-op: joinable";
    private readonly ISteamP2pBackend backend;

    public SteamP2pHostAdvertiser(ISteamP2pBackend backend)
    {
        this.backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public bool IsAdvertising { get; private set; }
    public string ConnectString { get; private set; } = string.Empty;

    public bool Advertise(ulong localSteamId, ushort virtualPort)
    {
        if (localSteamId == 0 || virtualPort == 0) { Clear(); return false; }
        var connect = SteamP2pConnectString.Build(localSteamId, virtualPort);
        if (IsAdvertising && connect != ConnectString) Clear();
        if (!backend.SetRichPresence("connect", connect)) { Clear(); return false; }
        backend.SetRichPresence("status", StatusText);
        ConnectString = connect;
        IsAdvertising = true;
        return true;
    }

    public void Clear()
    {
        if (!IsAdvertising) return;
        backend.ClearRichPresence();
        ConnectString = string.Empty;
        IsAdvertising = false;
    }
}


public enum SteamWriteResult { Sent, Busy, Failed }

// A storage burst can exceed Steam's per-connection send buffer. Queue only
// unaccepted messages and never allow newer gameplay packets to overtake them.
public sealed class SteamSendQueue
{
    private readonly Queue<byte[]> pending = new();
    private readonly Func<byte[],int,int,SteamWriteResult> write;
    private int bytes;
    public SteamSendQueue(Func<byte[],int,int,SteamWriteResult> write) => this.write = write;

    public bool Send(byte[] data, int offset, int count)
    {
        if (count <= 0 || count > SteamP2pTransportLimits.MaxMessageBytes || offset < 0 || offset > data.Length - count) return false;
        if (pending.Count == 0)
        {
            var result = write(data, offset, count);
            if (result != SteamWriteResult.Busy) return result == SteamWriteResult.Sent;
        }
        if (pending.Count >= 8192 || bytes + count > 32 * 1024 * 1024) return false;
        var copy = new byte[count];
        Buffer.BlockCopy(data, offset, copy, 0, count);
        pending.Enqueue(copy);
        bytes += count;
        return true;
    }

    public bool Flush()
    {
        for (var i = 0; i < 100 && pending.Count > 0; i++)
        {
            var data = pending.Peek();
            var result = write(data, 0, data.Length);
            if (result == SteamWriteResult.Busy) return true;
            if (result != SteamWriteResult.Sent) return false;
            bytes -= pending.Dequeue().Length;
        }
        return true;
    }
}


public sealed class SteamFriendJoinQueue
{
    private SteamP2pEndpoint? target;
    private float expires, nextCheck;
    public bool Pending => target.HasValue;

    public void Offer(SteamP2pEndpoint endpoint, float now)
    {
        target = endpoint;
        expires = now + 60f;
        nextCheck = now;
    }

    public void Clear() => target = null;

    public bool TryTake(float now, bool allowed, bool menuReady, Func<SteamP2pEndpoint, bool> canDial,
        out SteamP2pEndpoint endpoint)
    {
        endpoint = default;
        if (!allowed || now >= expires) Clear();
        if (!target.HasValue || !menuReady || now < nextCheck) return false;
        nextCheck = now + 0.5f;
        if (!canDial(target.Value)) return false;
        endpoint = target.Value;
        Clear();
        return true;
    }
}
