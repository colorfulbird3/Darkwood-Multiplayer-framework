using System;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class PadlockSyncTests
{
    [Fact]
    public void SnapshotsPreserveOtherItemAndDoorBitsAndSupportRelocking()
    {
        for (byte flags = 0; flags < 64; flags++)
        {
            Assert.False(PadlockSync.TryRead(flags, out _));
            var current = flags;
            foreach (var locked in new[] { true, false, false, true })
            {
                current = PadlockSync.WithLock(current, locked);
                Assert.Equal(flags, current & 63);
                Assert.True(PadlockSync.TryRead(current, out var actual));
                Assert.Equal(locked, actual);
            }
        }
    }

    [Fact]
    public void LeadingZeroSurvivesRequestCodec()
    {
        var request = new ActionRequestMessage(Guid.NewGuid(), 3, ActionKindWire.PadlockUnlock,
            139, true, 4, PadlockSync.Encode("0027"));
        var decoded = ReplicationProtocolCodec.DecodeActionRequest(ReplicationProtocolCodec.Encode(request));
        Assert.Equal(ActionKindWire.PadlockUnlock, decoded.Kind);
        Assert.Equal(request.TargetValue, decoded.TargetValue);
        Assert.True(PadlockSync.Matches("0027", decoded.Payload));
        Assert.False(PadlockSync.Matches("0028", decoded.Payload));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("01234")]
    [InlineData("A234")]
    [InlineData("１２３４")]
    public void MalformedOrTruncatedInputCannotUnlock(string entered)
    {
        Assert.Empty(PadlockSync.Encode(entered));
        Assert.False(PadlockSync.Matches(entered, System.Text.Encoding.UTF8.GetBytes(entered)));
        Assert.False(PadlockSync.Matches("0123", new byte[] {48,49,50,51,0}));
    }
}
