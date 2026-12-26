using System;
using System.IO;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public sealed class RoomLobbyTests
{
    [Fact]
    public void ThousandsOfRejoinsDoNotInheritAdmission()
    {
        var room = new RoomLobby(2, "Host");
        Assert.True(room.Join(1, "客机"));
        Assert.False(room.Start());
        Assert.False(room.Join(2, "Extra"));
        Assert.False(room.SetReady(0, new byte[] { 0 }));
        Assert.False(room.SetReady(1, new byte[] { 2 }));
        Assert.False(room.SetReady(1, new byte[] { 1, 2 }));
        Assert.True(room.SetReady(1, new byte[] { 1 }));
        Assert.True(room.Start());
        Assert.False(room.Start());
        for (int i = 2; i <= 5001; i++)
        {
            Assert.True(room.Leave(i - 1));
            Assert.True(room.Join(i, "客机"));
            Assert.False(room.Enter(i, true));
            Assert.False(room.SetReady(i - 1, new byte[] { 1 }));
            Assert.True(room.SetReady(i, new byte[] { 1 }));
            Assert.False(room.Enter(i, false));
            Assert.True(room.Enter(i, true));
            Assert.True(room.Admitted(i));
            Assert.False(room.Enter(i, true));
        }
    }

    [Fact]
    public void RejectInvalidRosterAndMissingLocalMember()
    {
        var room = new RoomLobby(8, "Host");
        Assert.True(room.Join(3, "Guest"));
        var data = room.Encode();
        Assert.Throws<InvalidDataException>(() => RoomLobby.Decode(data, 4));
        Assert.Throws<InvalidDataException>(() => RoomLobby.Decode(new byte[1201], 3));
        data[0] = 9;
        Assert.Throws<InvalidDataException>(() => RoomLobby.Decode(data, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RoomLobby(9, "Host"));
    }

    [Fact]
    public void OldPre7CannotSkipLobby()
    {
        var result = HandshakeValidator.Validate(new ProtocolIdentity(ProtocolVersions.Framework, "game"),
            new ProtocolIdentity("0.8.9.18-pre.5", "game"));
        Assert.False(result.Accepted);
        Assert.Equal("INCOMPATIBLE_FRAMEWORK_VERSION", result.ErrorCode);
    }
}
