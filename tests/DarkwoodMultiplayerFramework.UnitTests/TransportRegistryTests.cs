using DarkwoodMultiplayerFramework.Network;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public sealed class TransportRegistryTests
{
    private sealed class Factory : ITransportFactory
    {
        internal Func<string, ITransport> Client = _ => new FakeTransport();
        internal Func<string, IServerTransport> Server = _ => throw new NotSupportedException();
        public ITransport CreateClient(string path) => Client(path);
        public IServerTransport CreateServer(string path) => Server(path);
    }

    private sealed class Server : IServerTransport
    {
        public bool Disposed { get; private set; }
        public bool IsActive => false;
        public TransportCapabilities Capabilities { get; set; } = TransportCapabilities.Reliable;
        public event Action<int>? Connected { add { } remove { } }
        public event Action<int, ArraySegment<byte>>? DataReceived { add { } remove { } }
        public event Action<int>? Disconnected { add { } remove { } }
        public void Start(ushort port) { }
        public void Send(int id, ArraySegment<byte> data, TransportChannel channel) { }
        public void Disconnect(int id) { }
        public void Tick(int limit) { }
        public void Stop() { }
        public void Dispose() => Disposed = true;
    }

    private readonly TransportRegistry registry = new();

    [Fact]
    public void RejectsIncompatibleAndNullProvidersBeforeRegistration()
    {
        Assert.Throws<NotSupportedException>(() => registry.Register(2, new Factory()));
        Assert.Throws<ArgumentNullException>(() => registry.Register(1, null!));
        using var lease = registry.Register(1, new Factory());
    }

    [Fact]
    public void ExclusiveRegistrationAndRepeatedDisposeCannotRemoveSuccessor()
    {
        var first = registry.Register(1, new Factory());
        Assert.Throws<InvalidOperationException>(() => registry.Register(1, new Factory()));
        using var live = registry.CreateClient("path");
        first.Dispose();
        var server = new Server();
        using var second = registry.Register(1, new Factory { Server = path =>
        {
            Assert.Equal("dll", path);
            return server;
        }});
        first.Dispose();
        Assert.Same(server, registry.CreateServer("dll"));
        Assert.True(live.IsConnected);
        Assert.False(server.Disposed);
        server.Dispose();
    }

    [Fact]
    public void FactoryFailureNeverFallsBackToTcp()
    {
        using var lease = registry.Register(1, new Factory { Client = _ => null! });
        Assert.Throws<InvalidOperationException>(() => registry.CreateClient(""));
        Assert.Throws<NotSupportedException>(() => registry.CreateServer(""));
    }

    [Fact]
    public void RejectsAndDisposesUnreliableOnlyEndpoint()
    {
        var endpoint = new Server { Capabilities = TransportCapabilities.Unreliable };
        using var lease = registry.Register(1, new Factory { Server = _ => endpoint });
        Assert.Throws<NotSupportedException>(() => registry.CreateServer(""));
        Assert.True(endpoint.Disposed);
    }

    [Fact]
    public void NewConnectionsUseIndependentEndpointsAndSessionOwnsDisposal()
    {
        using var lease = registry.Register(1, new Factory());
        var a = Assert.IsType<FakeTransport>(registry.CreateClient(""));
        using var b = registry.CreateClient("");
        Assert.NotSame(a, b);
        using (var session = new ClientHandshakeSession(a, new("test", "game")))
        {
            session.Connect("localhost", 17777);
            a.RaiseConnected();
            Assert.Single(a.Sent);
        }
        Assert.False(a.IsConnected);
        Assert.True(b.IsConnected);
    }
}
