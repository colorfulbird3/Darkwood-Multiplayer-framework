using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public sealed class NightmareCompatibilityTests
{
    [Theory]
    [InlineData("1.4", "1.4", true)]
    [InlineData("1.4|RN-1.1g", "1.4|RN-1.1g", true)]
    [InlineData("1.4", "1.4|RN-1.1g", false)]
    [InlineData("1.4|RN-1.1g", "1.4", false)]
    public void ContentMustMatchBeforeSaveTransfer(string host, string guest, bool accepted)
    {
        var result = HandshakeValidator.Validate(new ProtocolIdentity(ProtocolVersions.Framework, host),
            new ProtocolIdentity(ProtocolVersions.Framework, guest));
        Assert.Equal(accepted, result.Accepted);
        if (!accepted) Assert.Equal("INCOMPATIBLE_GAME_BUILD", result.ErrorCode);
    }

    [Theory]
    [InlineData("GAME_CONTENT_INCOMPLETE")]
    [InlineData("INCOMPATIBLE_GAME_BUILD")]
    public void ExplainBothLanguages(string code)
    {
        Assert.Contains("重现的噩梦", ConnectionErrors.Describe(code, 27846, false));
        Assert.Contains("Reoccurring Nightmare", ConnectionErrors.Describe(code, 27846, true));
    }
}

