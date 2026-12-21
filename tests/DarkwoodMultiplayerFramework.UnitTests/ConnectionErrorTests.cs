using System.Net.Sockets;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public sealed class ConnectionErrorTests
{
    [Theory]
    [InlineData("TCP_CONNECT_FAILED", "24444")]
    [InlineData("HANDSHAKE_TIMEOUT", "Handshake")]
    [InlineData("SESSION_FULL", "full")]
    [InlineData("BUILD_MISMATCH", "builds")]
    public void EnglishErrorsPreserveCodesAndHideRawDetails(string code, string expected)
    {
        var raw = code + ": private path";
        var message = ConnectionErrors.Describe(raw, 24444, true);
        Assert.Contains(expected, message);
        Assert.EndsWith("[" + code + "]", message);
        Assert.DoesNotContain("private path", message);
        Assert.Equal(ConnectionErrors.Describe(raw, 24444), ConnectionErrors.Describe(raw, 24444, false));
    }

    private static ProtocolIdentity Identity => new(ProtocolVersions.Framework, "test");
    private static byte[] ServerHello(Guid sessionId) => ProtocolEnvelopeCodec.Encode(
        new ProtocolEnvelope(ProtocolVersions.EnvelopeProtocol, ProtocolMessageType.ServerHello,
            ProtocolFlags.Reliable, 1, sessionId, HandshakeProtocolCodec.Encode(new ServerHello(Identity, 2))));

    [Theory]
    [InlineData(0, "TCP_CONNECT_FAILED")]
    [InlineData(1, "HANDSHAKE_DISCONNECTED")]
    [InlineData(2, "TRANSPORT_DISCONNECTED")]
    public void FailureTracksConnectionPhaseAndSurvivesLateEvents(int phase, string reason)
    {
        var transport = new FakeTransport();
        using var client = new ClientHandshakeSession(transport, Identity);
        var errors = new List<string>();
        client.HandshakeFailed += errors.Add;
        client.Connect("localhost", 17777);
        if (phase > 0) transport.RaiseConnected();
        if (phase == 2) transport.RaiseData(ServerHello(Guid.NewGuid()));
        Assert.Equal(phase == 2, client.HandshakeComplete);
        transport.RaiseDisconnected();
        transport.RaiseDisconnected();
        transport.RaiseData(ServerHello(Guid.NewGuid()));
        Assert.Equal(reason, Assert.Single(errors));
        Assert.Equal(reason, client.LastError);
        Assert.Equal(ConnectionState.Failed, client.Session.Lifecycle.State);
        Assert.False(client.HandshakeComplete);
        client.Connect("localhost", 17777);
        transport.RaiseConnected();
        transport.RaiseData(ServerHello(Guid.NewGuid()));
        Assert.True(client.HandshakeComplete);
        Assert.Empty(client.LastError);
    }

    [Theory]
    [InlineData(false, "TCP_CONNECT_TIMEOUT")]
    [InlineData(true, "HANDSHAKE_TIMEOUT")]
    public void TimeoutAppliesOnlyToTheCurrentStage(bool connected, string expected)
    {
        var transport = new FakeTransport();
        using var client = new ClientHandshakeSession(transport, Identity)
            { ConnectTimeout = TimeSpan.Zero, HandshakeTimeout = TimeSpan.Zero };
        client.Connect("localhost", 17777);
        if (connected) transport.RaiseConnected();
        client.Tick();
        transport.RaiseDisconnected();
        Assert.Equal(expected, client.LastError);
        Assert.False(transport.IsConnected);
    }

    [Fact]
    public void HandshakeDeadlineDoesNotLimitSaveTransferOrReportAnIntentionalStop()
    {
        var transport = new FakeTransport();
        using var client = new ClientHandshakeSession(transport, Identity)
            { ConnectTimeout = TimeSpan.Zero, HandshakeTimeout = TimeSpan.Zero };
        client.Connect("localhost", 17777);
        transport.RaiseConnected();
        transport.RaiseData(ServerHello(Guid.NewGuid()));
        client.Tick();
        Assert.True(client.HandshakeComplete);
        Assert.Equal(ConnectionState.SaveTransfer, client.Session.Lifecycle.State);
        client.Stop();
        transport.RaiseDisconnected();
        Assert.Empty(client.LastError);
        Assert.Equal(ConnectionState.Disconnected, client.Session.Lifecycle.State);
    }

    [Fact]
    public void MalformedDataAfterHelloIsNotReportedAsHandshakeFailure()
    {
        var transport = new FakeTransport();
        using var client = new ClientHandshakeSession(transport, Identity);
        client.Connect("localhost", 17777);
        transport.RaiseConnected();
        transport.RaiseData(ServerHello(Guid.NewGuid()));
        transport.RaiseData(new byte[] { 42 });
        Assert.Equal("CLIENT_PROTOCOL_FAILED", ConnectionErrors.Code(client.LastError));
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused, "TCP_CONNECTION_REFUSED", "拒绝")]
    [InlineData(SocketError.TimedOut, "TCP_CONNECT_TIMEOUT", "超时")]
    [InlineData(SocketError.AddressAlreadyInUse, "TCP_PORT_IN_USE", "占用")]
    [InlineData(SocketError.AccessDenied, "TCP_ACCESS_DENIED", "限制")]
    [InlineData(SocketError.NetworkUnreachable, "TCP_UNREACHABLE", "网络")]
    [InlineData(SocketError.HostNotFound, "TCP_ADDRESS_UNKNOWN", "地址")]
    public void SocketFailureHasActionableChineseText(SocketError socket, string code, string text)
    {
        Assert.Equal(code, ConnectionErrors.SocketCode(socket));
        var message = ConnectionErrors.Describe(code + ": private path", 24444);
        Assert.Contains(text, message);
        Assert.Contains("[" + code + "]", message);
        Assert.DoesNotContain("private path", message);
        if (socket == SocketError.ConnectionRefused) Assert.Contains("24444", message);
    }

    [Theory]
    [InlineData("INCOMPATIBLE_FRAMEWORK_VERSION (host=x; client=y)", "协议版本")]
    [InlineData("INCOMPATIBLE_GAME_BUILD (host=x; client=y)", "游戏版本")]
    [InlineData("BUILD_MISMATCH (host=x; client=y)", "构建不同")]
    [InlineData("BUILD_SOURCE_FINGERPRINT_MISMATCH (host=x; client=y)", "构建不同")]
    [InlineData("BUILD_DIRTY (host.dirty=True)", "未提交")]
    [InlineData("SESSION_FULL", "房间已满")]
    [InlineData("HANDSHAKE_TIMEOUT", "TCP 已接通")]
    [InlineData("HANDSHAKE_DISCONNECTED", "握手完成前")]
    [InlineData("TRANSPORT_DISCONNECTED", "连接已断开")]
    [InlineData("RESTART_REQUIRED", "保护本地存档")]
    [InlineData("RESYNC_REQUIRED: rollback failed", "世界同步")]
    [InlineData("<color=red>text</color>", "查看")]
    [InlineData("", "查看")]
    public void MenuSuppressesRemoteDetailsAndMarkup(string raw, string text)
    {
        var message = ConnectionErrors.Describe(raw, 17777);
        Assert.Contains(text, message);
        Assert.DoesNotContain("<color", message);
        Assert.DoesNotContain("host=", message);
        Assert.DoesNotContain("rollback", message);
    }
}
