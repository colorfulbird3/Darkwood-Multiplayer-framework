using System;
using System.IO;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class TypedWorldStateTests
{
    [Fact]
    public void SnapshotAndDeltaShareTypedBundle()
    {
        var bundles = new[] {
            new EntityStatePayload(1, TypedWorldState.EncodeCharacter(500, 0x1fff, 23, -2, 0.5f)),
            new EntityStatePayload(2, TypedWorldState.EncodeDoor(63, 78, 41, 2, 90.5f)),
            new EntityStatePayload(3, TypedWorldState.EncodeWindow(7, 27, 3)),
            new EntityStatePayload(4, new byte[] {0,1,0,1,44,1,0,0,2,0,0,0,1}),
            new EntityStatePayload(5, new byte[] {1,0,44,1,0,0,1}),
            new EntityStatePayload(7, new byte[] {1,0,0,128,63,0}),
            new EntityStatePayload(8, new byte[] {1,0,0,0,63,0,1})
        };
        var wire = new EntityStateWire(5,true,1,0,0,0,0,0,0,1,1,0,0,0,"",0,41,bundles);
        var bytes = ReplicationProtocolCodec.Encode(new EntityDeltaMessage("map",1,new[]{wire},Array.Empty<EntityStateWire>()));
        var data = ReplicationProtocolCodec.DecodeEntityDelta(bytes).Entities[0].Payloads;
        TypedWorldState.ValidateBundle(data, new ushort[]{1,2,3,4,5,7,8});
        Assert.Equal((500,(ushort)0x1fff,23f,-2f,0.5f), TypedWorldState.ReadCharacter(data[0].Data));
        Assert.Equal(((byte)63,78,41,2,90.5f),TypedWorldState.ReadDoor(data[1].Data));
        Assert.Equal(((byte)7,27,3), TypedWorldState.ReadWindow(data[2].Data));
        Assert.Equal((false,true,false,true,300,2,true),TypedWorldState.ReadItem(data[3].Data));
        Assert.Equal((true,false,300,true),TypedWorldState.ReadTrap(data[4].Data));
        Assert.Equal(1f,BitConverter.ToSingle(data[5].Data,1));
        Assert.Equal(0.5f,BitConverter.ToSingle(data[6].Data,1));
        foreach (var p in data)
        {
            Assert.Throws<InvalidDataException>(() => TypedWorldState.Validate(p.Schema,new byte[p.Data.Length-1]));
            Assert.Throws<InvalidDataException>(() => TypedWorldState.Validate(p.Schema,new byte[p.Data.Length+1]));
        }
    }

    [Fact]
    public void BundleMustExactlyMatchOwners()
    {
        var g = new EntityStatePayload(7,new byte[6]);
        Assert.Throws<InvalidDataException>(() => TypedWorldState.ValidateBundle(new[]{g,g},new ushort[]{7}));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.ValidateBundle(new[]{g},new ushort[]{7,8}));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.ValidateBundle(new[]{g},new ushort[]{8}));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.Validate(6,new byte[0]));
    }

    [Fact]
    public void RejectMalformedFlagsAndNonFiniteFields()
    {
        Assert.Throws<InvalidDataException>(() => TypedWorldState.EncodeDoor(64,1,2,3,0));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.EncodeWindow(8,1,0));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.EncodeCharacter(401,0,0,0,0));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.EncodeCharacter(100,0,float.NaN,0,0));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.Validate(7,new byte[]{1,0,0,128,127,0}));
        Assert.Throws<InvalidDataException>(() => TypedWorldState.Validate(8,new byte[]{0,0,0,0,0,0,2}));
    }

    [Fact]
    public void RejectBeforeTypedSnapshot()
        => Assert.False(HandshakeValidator.Validate(new ProtocolIdentity(ProtocolVersions.Framework,"game"),
            new ProtocolIdentity("0.8.9.10-pre.1","game")).Accepted);
}
