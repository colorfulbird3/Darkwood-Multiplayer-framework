using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class ReleaseFingerprintTests
{
    private static ProtocolIdentity Local => new(ProtocolVersions.Framework, "1.4.2",
        BuildIdentity.GitCommit, BuildIdentity.SourceFingerprint, false, BuildIdentity.SourceHash);

    [Fact]
    public void ReleaseLabelAndComputedHashAreIndependent()
    {
        Assert.Equal(BuildIdentity.Version, Local.SourceFingerprint);
        Assert.Equal(BuildIdentity.ProtocolVersion, Local.FrameworkVersion);
        Assert.Matches("^[0-9A-F]{16}$", Local.SourceHash);
        Assert.NotEqual(Local.SourceHash, Local.SourceFingerprint);
    }

    [Fact]
    public void BothHelloMessagesPreserveFingerprintAndHash()
    {
        var request = HandshakeProtocolCodec.Encode(new ClientHello(Local, "Player"));
        var response = HandshakeProtocolCodec.Encode(new ServerHello(Local, 5));
        var client = HandshakeProtocolCodec.DecodeClientHello(request);
        var host = HandshakeProtocolCodec.DecodeServerHello(response);
        Assert.Equal(Local, client.Identity);
        Assert.Equal(Local, host.Identity);
        Assert.Equal("Player", client.GuestKey);
        Assert.Equal(5, host.PeerId);
        Assert.True(HandshakeValidator.Validate(host.Identity, client.Identity).Accepted);
        Assert.Throws<EndOfStreamException>(() => HandshakeProtocolCodec.DecodeClientHello(request[..^1]));
        Assert.Throws<EndOfStreamException>(() => HandshakeProtocolCodec.DecodeServerHello(response[..^1]));
    }

    [Theory]
    [InlineData("0.8.9.16-pre.2", null, null, "INCOMPATIBLE_FRAMEWORK_VERSION")]
    [InlineData(null, "0.8.9.4-pre.2", null, "BUILD_SOURCE_FINGERPRINT_MISMATCH")]
    [InlineData(null, null, "different", "BUILD_SOURCE_HASH_MISMATCH")]
    [InlineData(null, null, "", "BUILD_SOURCE_HASH_MISMATCH")]
    public void SameCommitDoesNotBypassValidation(string? framework, string? fingerprint, string? hash, string expected)
    {
        var remote = new ProtocolIdentity(framework ?? Local.FrameworkVersion, Local.GameVersion,
            Local.GitCommit, fingerprint ?? Local.SourceFingerprint, false, hash ?? Local.SourceHash);
        var validation = HandshakeValidator.Validate(Local, remote);
        Assert.False(validation.Accepted);
        Assert.Equal(expected, validation.ErrorCode);
        Assert.Contains("双方", ConnectionErrors.Describe(expected, 17777));
    }

    [Fact]
    public void RejectionCarriesVersionAndReleaseLabelWithoutAJoinCredential()
    {
        var msg = new HandshakeReject("INCOMPATIBLE_FRAMEWORK_VERSION", Local);
        var decoded = HandshakeProtocolCodec.DecodeReject(HandshakeProtocolCodec.Encode(msg));
        Assert.Equal(msg.ErrorCode, decoded.ErrorCode);
        Assert.Equal(Local.FrameworkVersion, decoded.HostIdentity.FrameworkVersion);
        Assert.Equal(Local.SourceFingerprint, decoded.HostIdentity.SourceFingerprint);
        Assert.Empty(decoded.HostIdentity.SourceHash);
    }
}
