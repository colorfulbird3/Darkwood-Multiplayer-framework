#if NET7_0
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;

string path = Environment.GetEnvironmentVariable("DMF_TELEPATHY_PATH") ?? "";
if (!File.Exists(path)) throw new FileNotFoundException("Set DMF_TELEPATHY_PATH to Telepathy.dll.");
// In this standalone process Telepathy logs to Console by default. Server.Stop
// interrupts its listener thread, which can be waiting for the console lock.
// Queue worker messages instead. Never change the game's global logger.
var messages = new ConcurrentQueue<string>();
var logger = Assembly.LoadFrom(path).GetType("Telepathy.Logger", throwOnError: true)!;
foreach (string name in new[] { "Log", "LogWarning", "LogError" })
{
    var field = logger.GetField(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new MissingFieldException(logger.FullName, name);
    field.SetValue(null, new Action<string>(messages.Enqueue));
}

int rounds = args.Length == 0 ? 1 : int.Parse(args[0]);
if (rounds < 1 || rounds > 100) throw new ArgumentOutOfRangeException(nameof(rounds));
var registry = TransportRegistry.Shared;
int created = 0;
var factory = new Dmf.Examples.ProbeFactory(message => { created++; Console.WriteLine(message); });
for (int i = 0; i < rounds; i++)
{
    Exchange();
    using (registry.Register(TransportRegistry.ApiVersion, factory))
        Exchange();
    Exchange();
    while (messages.TryDequeue(out var message)) Console.WriteLine(message);
    if (created != (i + 1) * 2) throw new Exception("Unexpected factory lifetime");
}
Console.WriteLine($"PASS: {3 * rounds} TCP sessions, {created} custom endpoints");

void Exchange()
{
    var probe = new TcpListener(IPAddress.Loopback, 0);
    probe.Start();
    ushort port = (ushort)((IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();

    // Isolated test identities. No game, save file or production session is involved.
    var identity = new ProtocolIdentity(ProtocolVersions.Framework, "transport-probe");
    using var host = new HostHandshakeSession(registry.CreateServer(path), identity);
    using var client = new ClientHandshakeSession(registry.CreateClient(path), identity);
    byte[] data = new byte[128 * 1024 + 256];
    new Random(42).NextBytes(data);
    bool echoed = false;
    host.MessageReceived += (peer, packet) =>
    {
        if (packet.MessageType != ProtocolMessageType.SaveTransferChunk || !packet.Payload.SequenceEqual(data))
            throw new InvalidDataException("Client payload mismatch");
        host.SendMessage(peer, packet.MessageType, data, TransportChannel.Bulk);
    };
    client.MessageReceived += packet =>
        echoed = packet.MessageType == ProtocolMessageType.SaveTransferChunk && packet.Payload.SequenceEqual(data);

    host.Start(port);
    // Telepathy starts a worker before its socket is listening.
    Pump(() => host.IsActive, "listen");
    client.Connect("127.0.0.1", port);
    Pump(() => client.HandshakeComplete && host.ReadyPeerCount == 1, "handshake");
    client.Send(ProtocolMessageType.SaveTransferChunk, data, TransportChannel.Bulk);
    Pump(() => echoed, "echo");
    client.Stop();
    Pump(() => host.ReadyPeerCount == 0, "disconnect");

    void Pump(Func<bool> finished, string stage)
    {
        var timer = Stopwatch.StartNew();
        while (!finished())
        {
            host.Tick();
            client.Tick();
            if (timer.Elapsed > TimeSpan.FromSeconds(8))
                throw new TimeoutException($"TCP {stage} timed out: {client.LastError}");
            Thread.Sleep(1);
        }
    }
}
#endif
