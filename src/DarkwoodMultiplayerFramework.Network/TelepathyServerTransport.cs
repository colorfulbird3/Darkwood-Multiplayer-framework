using System;
using System.Reflection;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace DarkwoodMultiplayerFramework.Network;

public sealed class TelepathyServerTransport : IServerTransport
{
    private readonly object server;
    private readonly Type serverType;
    private readonly Type messageType;
    private readonly MethodInfo getNextMessage;
    private readonly FieldInfo? listenerField;
    private readonly Stopwatch startup = new Stopwatch();
    private bool listening;
    public TelepathyServerTransport(string assemblyPath)
    {
        var assembly = Assembly.LoadFrom(assemblyPath);
        serverType = assembly.GetType("Telepathy.Server", true)!;
        messageType = assembly.GetType("Telepathy.Message", true)!;
        server = Activator.CreateInstance(serverType)!;
        listenerField = serverType.GetField("listener", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        TelepathyConfiguration.Apply(server, serverType);
        getNextMessage = serverType.GetMethod("GetNextMessage")!;
    }
    public TransportCapabilities Capabilities => TransportCapabilities.Reliable;
    private bool ThreadActive => (bool)(serverType.GetProperty("Active")?.GetValue(server) ?? false);
    public bool IsActive => listening && ThreadActive;
    public event Action<int>? Connected;
    public event Action<int, ArraySegment<byte>>? DataReceived;
    public event Action<int>? Disconnected;
    public void Start(ushort port)
    {
        if (ThreadActive) throw new InvalidOperationException("Telepathy server is already active.");
        // A Windows dual-stack listener can start alongside a single-family listener
        // that receives those clients instead. Check each address family separately.
        if (Socket.OSSupportsIPv4) CheckPort(IPAddress.Any, port);
        if (Socket.OSSupportsIPv6) CheckPort(IPAddress.IPv6Any, port);
        var result = serverType.GetMethod("Start")!.Invoke(server, new object[] { (int)port });
        if (result is bool started && !started) throw new InvalidOperationException("Telepathy server is already active.");
        listening = false;
        startup.Restart();
    }
    private static void CheckPort(IPAddress address, ushort port)
    {
        using var check = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        if (address.AddressFamily == AddressFamily.InterNetworkV6) check.DualMode = false;
        check.ExclusiveAddressUse = true;
        check.Bind(new IPEndPoint(address, port));
    }
    public void Send(int connectionId, ArraySegment<byte> payload, TransportChannel channel = TransportChannel.ReliableGameplay)
    {
        var bytes = new byte[payload.Count]; Array.Copy(payload.Array!, payload.Offset, bytes, 0, payload.Count);
        serverType.GetMethod("Send")!.Invoke(server, new object[] { connectionId, bytes });
    }
    public void Tick(int processLimit = 100)
    {
        if (startup.IsRunning)
        {
            // Telepathy.Start returns as soon as the worker starts, before Bind/Listen.
            var ready = SocketIsListening();
            if (!ThreadActive || !ready && startup.Elapsed > TimeSpan.FromSeconds(5))
                throw new InvalidOperationException("Telepathy TCP listener failed to start.");
            if (!ready) return;
            startup.Reset();
            listening = true;
        }
        if (listening && !ThreadActive) throw new InvalidOperationException("Telepathy TCP listener stopped.");
        for (var i = 0; i < processLimit; i++)
        {
            object? message = Activator.CreateInstance(messageType); var args = new[] { message };
            if (!(bool)getNextMessage.Invoke(server, args)!) break;
            message = args[0];
            var id = (int)messageType.GetField("connectionId")!.GetValue(message)!;
            var eventName = messageType.GetField("eventType")!.GetValue(message)!.ToString();
            if (eventName == "Connected") Connected?.Invoke(id);
            else if (eventName == "Disconnected") Disconnected?.Invoke(id);
            else if (eventName == "Data") DataReceived?.Invoke(id, new ArraySegment<byte>((byte[])messageType.GetField("data")!.GetValue(message)!));
        }
    }
    private bool SocketIsListening()
    {
        if (listenerField == null) return ThreadActive;
        if (!(listenerField.GetValue(server) is TcpListener listener)) return false;
        var socket = listener.Server;
        if (socket == null || !socket.IsBound) return false;
        try { return (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.AcceptConnection) != 0; }
        catch (SocketException) { return socket.IsBound && ThreadActive; }
        catch (NotSupportedException) { return socket.IsBound && ThreadActive; }
    }
    public void Stop()
    {
        startup.Reset();
        listening = false;
        serverType.GetMethod("Stop")!.Invoke(server, Array.Empty<object>());
    }
    public void Disconnect(int connectionId) => serverType.GetMethod("Disconnect")!.Invoke(server, new object[] { connectionId });
    public void Dispose() => Stop();
}
