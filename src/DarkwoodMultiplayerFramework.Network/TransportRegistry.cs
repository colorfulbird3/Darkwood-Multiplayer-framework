using System;

namespace DarkwoodMultiplayerFramework.Network;

/// <summary>
/// Creates a fresh, stopped endpoint per session. The session owns its lifetime.
/// 每次返回全新且未启动的端点，所有权交给会话。详见 docs/TRANSPORT.md。
/// </summary>
public interface ITransportFactory
{
    ITransport CreateClient(string telepathyPath);
    IServerTransport CreateServer(string telepathyPath);
}

/// <summary>API v1. One optional provider per registry. 注册仅影响新会话。</summary>
public sealed class TransportRegistry
{
    public const int ApiVersion = 1;
    public static TransportRegistry Shared { get; } = new TransportRegistry();

    private readonly object gate = new object();
    private Registration? active;

    /// <summary>Pass ApiVersion from the extension at compile time. Dispose the lease on unload.</summary>
    public IDisposable Register(int apiVersion, ITransportFactory factory)
    {
        if (apiVersion != ApiVersion)
            throw new NotSupportedException($"Transport API {apiVersion} requested, expected {ApiVersion}.");
        if (factory == null) throw new ArgumentNullException(nameof(factory));
        lock (gate)
        {
            if (active != null)
                throw new InvalidOperationException("A DMF transport provider is already registered.");
            return active = new Registration(this, factory);
        }
    }

    // Snapshot before calling extension code. Never run a provider under the registry lock.
    private ITransportFactory? Current
    {
        get { lock (gate) return active?.Factory; }
    }

    public ITransport CreateClient(string telepathyPath)
    {
        var provider = Current;
        return provider == null ? new TelepathyClientTransport(telepathyPath)
            : Validate(provider.CreateClient(telepathyPath), endpoint => endpoint.Capabilities);
    }

    public IServerTransport CreateServer(string telepathyPath)
    {
        var provider = Current;
        return provider == null ? new TelepathyServerTransport(telepathyPath)
            : Validate(provider.CreateServer(telepathyPath), endpoint => endpoint.Capabilities);
    }

    private static T Validate<T>(T endpoint, Func<T, TransportCapabilities> capabilities)
        where T : class, IDisposable
    {
        if (endpoint == null) throw new InvalidOperationException("Transport factory returned null.");
        try
        {
            if ((capabilities(endpoint) & TransportCapabilities.Reliable) == 0)
                throw new NotSupportedException("DMF requires reliable delivery.");
            return endpoint;
        }
        catch
        {
            endpoint.Dispose();
            throw;
        }
    }

    private sealed class Registration : IDisposable
    {
        private readonly TransportRegistry owner;
        internal readonly ITransportFactory Factory;

        internal Registration(TransportRegistry owner, ITransportFactory factory)
        {
            this.owner = owner;
            Factory = factory;
        }

        public void Dispose()
        {
            lock (owner.gate)
            {
                if (ReferenceEquals(owner.active, this)) owner.active = null;
            }
        }
    }
}
