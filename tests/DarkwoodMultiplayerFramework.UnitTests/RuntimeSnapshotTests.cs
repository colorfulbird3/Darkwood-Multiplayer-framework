using System;
using System.IO;
using DarkwoodMultiplayerFramework.Protocol;
using DarkwoodMultiplayerFramework.Core;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

public class RuntimeSnapshotTests
{
    private static EntityStateWire State(bool persistent = false) =>
        new(5,persistent,1,1,2,3,0,0,0,1,100,0,0,0,"",0,9);
    private static RuntimeEntitySpawnMessage Spawn(string scene = "forest", long tick = 8, RuntimeEntityKind kind = RuntimeEntityKind.Enemy)
        => new(5,kind,"enemy",scene,1,2,3,0,0,0,1,Array.Empty<byte>(),tick);

    [Fact]
    public void RuntimeAndPersistentNamespaceRemainIndependent()
    {
        var spawn = ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(ReplicationProtocolCodec.Encode(Spawn()));
        RuntimeSnapshotIndex.Validate("forest",10,new[]{State(),State(true)},new[]{spawn});
        Assert.Equal(5UL,spawn.RuntimeEntityId);
        Assert.Equal("enemy",spawn.PrototypeId);
        var recipients = new RuntimeEventDispatch();
        recipients.TryMark(5,1); recipients.TryMark(5,2);
        recipients.ClearPeer(1);
        Assert.False(recipients.WasSent(5,1));
        Assert.True(recipients.WasSent(5,2));
    }

    [Fact]
    public void OriginsMustBeCompleteUniqueAndFromThisScene()
    {
        void Reject(params RuntimeEntitySpawnMessage[] spawns) =>
            Assert.Throws<InvalidDataException>(() => RuntimeSnapshotIndex.Validate("forest",10,new[]{State()},spawns));
        Reject();
        Reject(Spawn(),Spawn());
        Reject(Spawn("swamp"));
        Reject(Spawn(tick:11));
        Reject(Spawn(kind:RuntimeEntityKind.DroppedItem));
        Assert.Throws<InvalidDataException>(() => RuntimeSnapshotIndex.Validate("forest",10,new[]{State(),State()},new[]{Spawn()}));
        Assert.False(HandshakeValidator.Validate(new ProtocolIdentity(ProtocolVersions.Framework,"game"),
            new ProtocolIdentity("0.8.9.11-pre.1","game")).Accepted);
    }
}
