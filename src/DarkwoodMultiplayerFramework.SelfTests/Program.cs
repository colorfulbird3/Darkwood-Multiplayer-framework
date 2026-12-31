using System;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Actions;
using DarkwoodMultiplayerFramework.Entities;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Protocol;
using DarkwoodMultiplayerFramework.Snapshots;

var tests = new (string Name, Action Run)[]
{
    ("steam p2p connect string", SteamP2pSelfTests.ConnectString),
    ("steam p2p host advertise", SteamP2pSelfTests.HostAdvertise),
    ("steam p2p composite mapping", SteamP2pSelfTests.CompositeMapping),
    ("steam p2p shared lobby", SteamP2pSelfTests.SharedLobby),
    ("steam p2p loopback handshake", SteamP2pSelfTests.LoopbackHandshake),
    ("steam p2p loopback large payload", SteamP2pSelfTests.LoopbackLargePayload),
    ("compatible handshake", CompatibleHandshake),
    ("game version mismatch", GameVersionMismatch),
    ("protocol envelope roundtrip", EnvelopeRoundtrip),
    ("protocol envelope bad magic", EnvelopeBadMagic),
    ("protocol envelope truncated", EnvelopeTruncated),
    ("client hello roundtrip", ClientHelloRoundtrip),
    ("save protocol roundtrip", SaveProtocolRoundtrip),
    ("chunk transfer reorder", ChunkTransferReorder),
    ("chunk transfer corrupt", ChunkTransferCorrupt),
    ("entity delta roundtrip", EntityDeltaRoundtrip),
    ("entity state multi payload roundtrip", EntityStateMultiPayloadRoundtrip),
    ("entity state payload bounds", EntityStatePayloadBounds),
    ("world event fired roundtrip", WorldEventFiredRoundtrip),
    ("flag bool roundtrip", FlagBoolRoundtrip),
    ("flag int roundtrip", FlagIntRoundtrip),
    ("clock state roundtrip", ClockStateRoundtrip),
    ("rain state roundtrip", RainStateRoundtrip),
    ("world event name bounds", WorldEventNameBounds),
    ("action executed roundtrip", ActionExecutedRoundtrip),
    ("action executed param bounds", ActionExecutedParamBounds),
    ("remove world item roundtrip", RemoveWorldItemRoundtrip),
    ("inventory state roundtrip", InventoryStateRoundtrip),
    ("player pose roundtrip", PlayerPoseRoundtrip),
    ("action request roundtrip", ActionRequestRoundtrip),
    ("action result roundtrip", ActionResultRoundtrip),
    ("action rejected roundtrip", ActionRejectedRoundtrip),
    ("pickup result roundtrip", PickupResultRoundtrip),
    ("container take roundtrip", ContainerTakeRoundtrip),
    ("container put roundtrip", ContainerPutRoundtrip),
    ("drop payload roundtrip", DropPayloadRoundtrip),
    ("drop container origin roundtrip", DropContainerOriginRoundtrip),
    ("binding manifest codec roundtrip", BindingManifestCodecRoundtrip),
    ("binding entries codec roundtrip", BindingEntriesCodecRoundtrip),
    ("player inventory state roundtrip", PlayerInventoryStateRoundtrip),
    ("action empty request id", ActionEmptyRequestId),
    ("action unknown kind", ActionUnknownKind),
    ("action idempotency", ActionIdempotency),
    ("action stale revision", ActionStaleRevision),
    ("action distance boundary", ActionDistanceBoundary),
    ("save applied roundtrip", SaveAppliedRoundtrip),
    ("snapshot applied roundtrip", SnapshotAppliedRoundtrip),
    ("world snapshot wire roundtrip", WorldSnapshotWireRoundtrip),
    ("world snapshot wire corruption", WorldSnapshotWireCorruption),
    ("TCP lobby eight seats", TcpLobby),
    ("telepathy loopback handshake", TelepathyLoopbackHandshake),
    ("telepathy closed TCP port", TelepathyClosedPort),
    ("telepathy occupied IPv4 port", () => TelepathyOccupiedPort(IPAddress.Any)),
    ("telepathy occupied IPv6 port", () => TelepathyOccupiedPort(IPAddress.IPv6Any)),
    ("telepathy silent TCP listener", TelepathySilentListener),
    ("telepathy 128 KiB payload", TelepathyLargePayload),
    ("telepathy loopback rejection", TelepathyLoopbackRejection),
    ("registry digest", RegistryDigest),
    ("snapshot reorder", SnapshotReorder),
    ("snapshot phase mismatch", SnapshotPhaseMismatch),
    ("snapshot hash mismatch", SnapshotHashMismatch),
    ("attack payload roundtrip", AttackPayloadRoundtrip),
    ("attack kind invalid", AttackKindInvalid),
    ("attack slot index invalid", AttackSlotInvalid),
    ("interact payload roundtrip", InteractPayloadRoundtrip),
    ("attack action roundtrip", AttackActionRoundtrip),
    ("door interact action roundtrip", DoorInteractActionRoundtrip),
    ("item activate action roundtrip", ItemActivateActionRoundtrip),
    ("framework version mismatch", FrameworkVersionMismatch),
    ("client hello guest key", ClientHelloGuestKey),
    ("guest profile message roundtrip", GuestProfileMessageRoundtrip),
    ("guest profile record roundtrip", GuestProfileRecordRoundtrip),
    ("guest profile record version", GuestProfileRecordVersion),
    ("runtime entity spawn roundtrip", RuntimeEntitySpawnRoundtrip),
    ("runtime entity despawn roundtrip", RuntimeEntityDespawnRoundtrip),
    ("runtime entity spawn empty state", RuntimeEntitySpawnEmptyState),
    ("runtime entity unknown kind", RuntimeEntityUnknownKind),
    ("runtime entity despawn unknown reason", RuntimeEntityDespawnUnknownReason),
    ("runtime entity zero id", RuntimeEntityZeroId),
    ("runtime id monotonic", RuntimeIdMonotonic),
    ("runtime id never reused", RuntimeIdNeverReused),
    ("runtime duplicate spawn rejected", RuntimeDuplicateSpawnRejected),
    ("runtime despawn unknown id", RuntimeDespawnUnknownId),
    ("runtime lifecycle sequence", RuntimeLifecycleSequence),
    ("runtime clear keeps counter", RuntimeClearKeepsCounter),
    ("runtime event first trigger per peer", RuntimeEventFirstTrigger),
    ("runtime event no retrigger same peer", RuntimeEventNoRetrigger),
    ("runtime event independent per peer", RuntimeEventPerPeerIndependent),
    ("runtime event clear on despawn", RuntimeEventClearOnDespawn),
    ("scene change roundtrip", SceneChangeRoundtrip),
    ("container revision match advances", ContainerRevisionMatch),
    ("container revision stale rejected", ContainerRevisionStale),
    ("container revision concurrent ab", ContainerRevisionConcurrent),
    ("session full rejection", SessionFullRejection),
    ("session capacity", SessionCapacity),
    ("guest key loopback", GuestKeyLoopback),
    ("player health roundtrip", PlayerHealthRoundtrip),
    ("rescue request roundtrip", RescueRequestRoundtrip),
    ("rescue progress roundtrip", RescueProgressRoundtrip),
    ("all downed roundtrip", AllDownedRoundtrip),
    ("save graph strip single field", SaveGraphStripSingle),
    ("save graph strip duplicate field", SaveGraphStripDuplicate),
    ("save graph strip missing field", SaveGraphStripMissing),
    ("save graph strip escaped quotes", SaveGraphStripEscaped),
    ("snapshot tolerance runtime spawns", SnapshotToleranceRuntimeSpawns),
    ("snapshot tolerance registry disaster", SnapshotToleranceRegistryDisaster),
    ("snapshot tolerance boundary", SnapshotToleranceBoundary)
};
var failed = 0;
foreach (var test in tests)
{
    try { test.Run(); Console.WriteLine("PASS " + test.Name); }
    catch (Exception error) { failed++; Console.WriteLine("FAIL " + test.Name + ": " + error.Message); }
}
return failed == 0 ? 0 : 1;

static ProtocolIdentity Identity() => new(ProtocolVersions.Framework, "darkwood-build");
static void CompatibleHandshake() => Require(HandshakeValidator.Validate(Identity(), Identity()).Accepted);
static void GameVersionMismatch() { var result=HandshakeValidator.Validate(Identity(), new ProtocolIdentity(ProtocolVersions.Framework, "other-build")); Require(!result.Accepted && result.ErrorCode=="INCOMPATIBLE_GAME_BUILD"); }
static void EnvelopeRoundtrip()
{
    var sessionId=Guid.NewGuid(); var payload=Encoding.UTF8.GetBytes("hello");
    var decoded=ProtocolEnvelopeCodec.Decode(new ArraySegment<byte>(ProtocolEnvelopeCodec.Encode(new ProtocolEnvelope(1,ProtocolMessageType.ClientHello,ProtocolFlags.Reliable,7,sessionId,payload))));
    Require(decoded.ProtocolVersion==1 && decoded.MessageType==ProtocolMessageType.ClientHello && decoded.Flags==ProtocolFlags.Reliable && decoded.Sequence==7 && decoded.SessionId==sessionId && Encoding.UTF8.GetString(decoded.Payload)=="hello");
}
static void EnvelopeBadMagic()
{
    var packet=ProtocolEnvelopeCodec.Encode(new ProtocolEnvelope(1,ProtocolMessageType.ClientHello,ProtocolFlags.Reliable,1,Guid.NewGuid(),Array.Empty<byte>())); packet[0]^=0xff;
    ExpectFailure(()=>ProtocolEnvelopeCodec.Decode(new ArraySegment<byte>(packet)));
}
static void EnvelopeTruncated()
{
    var packet=ProtocolEnvelopeCodec.Encode(new ProtocolEnvelope(1,ProtocolMessageType.ClientHello,ProtocolFlags.Reliable,1,Guid.NewGuid(),new byte[]{1,2,3}));
    ExpectFailure(()=>ProtocolEnvelopeCodec.Decode(new ArraySegment<byte>(packet,0,ProtocolEnvelope.HeaderSize-1)));
}
static void ClientHelloRoundtrip()
{
    var decoded=HandshakeProtocolCodec.DecodeClientHello(HandshakeProtocolCodec.Encode(new ClientHello(Identity(),"夜色猎人")));
    Require(decoded.Identity.FrameworkVersion==ProtocolVersions.Framework && decoded.Identity.GameVersion=="darkwood-build" && decoded.GuestKey=="夜色猎人");
}
static void ClientHelloGuestKey()
{
    var decoded=HandshakeProtocolCodec.DecodeClientHello(HandshakeProtocolCodec.Encode(new ClientHello(Identity(),string.Empty)));
    Require(decoded.GuestKey.Length==0);
    ExpectFailure(()=>HandshakeProtocolCodec.Encode(new ClientHello(Identity(),new string('汉',40))));
}
static void SaveProtocolRoundtrip()
{
    var id=Guid.NewGuid();var hash=new byte[32];hash[0]=9;var manifest=ReplicationProtocolCodec.DecodeSaveTransferManifest(ReplicationProtocolCodec.Encode(new SaveTransferManifest(id,2,1234,3,hash,"day 4")));Require(manifest.TransferId==id&&manifest.ProfileId==2&&manifest.TotalBytes==1234&&manifest.ChunkCount==3&&manifest.Sha256[0]==9&&manifest.Description=="day 4");var data=new byte[]{3,4,5};var chunk=ReplicationProtocolCodec.DecodeSaveTransferChunk(ReplicationProtocolCodec.Encode(new SaveTransferChunk(id,1,3,data,ChunkTransferAssembler.Hash(data))));Require(chunk.Index==1&&chunk.Total==3&&chunk.Data[0]==3&&chunk.Hash.Length==32);
}
static void ChunkTransferReorder()
{
    var data=Encoding.UTF8.GetBytes(new string('x',300000)+"done");var chunks=ChunkTransferAssembler.Split(data);var id=Guid.NewGuid();var assembler=new ChunkTransferAssembler(id,data.Length,chunks.Length,ChunkTransferAssembler.Hash(data));for(var i=chunks.Length-1;i>=0;i--)assembler.Add(id,i,chunks.Length,chunks[i],ChunkTransferAssembler.Hash(chunks[i]));Require(Encoding.UTF8.GetString(assembler.Build()).EndsWith("done"));
}
static void ChunkTransferCorrupt()
{
    var data=Encoding.UTF8.GetBytes("save");var id=Guid.NewGuid();var assembler=new ChunkTransferAssembler(id,data.Length,1,ChunkTransferAssembler.Hash(data));ExpectFailure(()=>assembler.Add(id,0,1,data,new byte[32]));
}
static void EntityDeltaRoundtrip()
{
    var entity=new EntityStateWire(77,true,2,1,2,3,0,0,0,1,50,4,5,3,"open",7,9);var decoded=ReplicationProtocolCodec.DecodeEntityDelta(ReplicationProtocolCodec.Encode(new EntityDeltaMessage("scene",42,new[]{entity},Array.Empty<EntityStateWire>())));Require(decoded.Scene=="scene"&&decoded.ServerTick==42&&decoded.Entities.Length==1&&decoded.Entities[0].Value==77&&decoded.Entities[0].Revision==9);
}
static void EntityStateMultiPayloadRoundtrip()
{
    var p1=new EntityStatePayload(7,new byte[]{1,2,3});var p2=new EntityStatePayload(8,new byte[]{4,5});
    var entity=new EntityStateWire(9,true,4,0,0,0,0,0,0,1,50,0,0,1,"",0,11,new[]{p1,p2});
    var d=ReplicationProtocolCodec.DecodeEntityDelta(ReplicationProtocolCodec.Encode(new EntityDeltaMessage("scene",42,new[]{entity},Array.Empty<EntityStateWire>())));
    Require(d.Entities.Length==1&&d.Entities[0].Payloads.Length==2&&d.Entities[0].Payloads[0].Schema==7&&d.Entities[0].Payloads[0].Data[0]==1&&d.Entities[0].Payloads[0].Data[2]==3&&d.Entities[0].Payloads[1].Schema==8&&d.Entities[0].Payloads[1].Data[1]==5);
    // 便捷派生 = 首个 payload（历史读取点零改动）
    Require(d.Entities[0].StateSchema==7&&d.Entities[0].ExtraState.Length==3);
    // 零 payload 历史路径：派生值应为 0 / 空
    var legacy=new EntityStateWire(77,true,2,1,2,3,0,0,0,1,50,4,5,3,"open",7,9);
    var dl=ReplicationProtocolCodec.DecodeEntityDelta(ReplicationProtocolCodec.Encode(new EntityDeltaMessage("s",1,new[]{legacy},Array.Empty<EntityStateWire>())));
    Require(dl.Entities[0].Payloads.Length==0&&dl.Entities[0].StateSchema==0&&dl.Entities[0].ExtraState.Length==0);
}
static void EntityStatePayloadBounds()
{
    var many=new System.Collections.Generic.List<EntityStatePayload>();for(var i=0;i<9;i++)many.Add(new EntityStatePayload((ushort)(i+1),new byte[]{1}));
    ExpectFailure(()=>ReplicationProtocolCodec.Encode(new EntityDeltaMessage("s",1,new[]{new EntityStateWire(1,true,1,0,0,0,0,0,0,1,1,0,0,0,"",0,1,many.ToArray())},Array.Empty<EntityStateWire>())));
    ExpectFailure(()=>ReplicationProtocolCodec.Encode(new EntityDeltaMessage("s",1,new[]{new EntityStateWire(2,true,1,0,0,0,0,0,0,1,1,0,0,0,"",0,1,new[]{new EntityStatePayload(7,new byte[4097])})},Array.Empty<EntityStateWire>())));
}
static void WorldEventFiredRoundtrip()
{
    var m = new WorldEventFiredMessage("night_scenario:forest_hunt", "{\"kind\":1}", 4242);
    var d = ReplicationProtocolCodec.DecodeWorldEventFired(ReplicationProtocolCodec.Encode(m));
    Require(d.EventName == "night_scenario:forest_hunt" && d.Payload == "{\"kind\":1}" && d.ServerTick == 4242);
}
static void FlagBoolRoundtrip()
{
    var d = ReplicationProtocolCodec.DecodeFlagBoolChanged(ReplicationProtocolCodec.Encode(new FlagBoolChangedMessage("quest:knight_door", true)));
    Require(d.Flag == "quest:knight_door" && d.Value);
}
static void FlagIntRoundtrip()
{
    var d = ReplicationProtocolCodec.DecodeFlagIntChanged(ReplicationProtocolCodec.Encode(new FlagIntChangedMessage("wolf_den_kills", 7)));
    Require(d.Flag == "wolf_den_kills" && d.Value == 7);
}
static void ClockStateRoundtrip()
{
    var d = ReplicationProtocolCodec.DecodeClockState(ReplicationProtocolCodec.Encode(new ClockStateMessage(21.5f, 3, false)));
    Require(Math.Abs(d.HourOfDay - 21.5f) < .001f && d.Day == 3 && !d.Paused);
}
static void RainStateRoundtrip()
{
    var d = ReplicationProtocolCodec.DecodeRainState(ReplicationProtocolCodec.Encode(new RainStateMessage(true, 0.8f)));
    Require(d.Active && Math.Abs(d.Intensity - 0.8f) < .001f);
}
static void WorldEventNameBounds()
{
    ExpectFailure(() => ReplicationProtocolCodec.Encode(new WorldEventFiredMessage(new string('x', 65), "p", 1)));
    ExpectFailure(() => ReplicationProtocolCodec.Encode(new FlagBoolChangedMessage(new string('y', 65), false)));
}
static void ActionExecutedRoundtrip()
{
    var m = new ActionExecutedMessage(0x1234ABCD, true, 7, new byte[] { 1, 2, 3 }, 424242, 1);
    var d = ReplicationProtocolCodec.DecodeActionExecuted(ReplicationProtocolCodec.Encode(m));
    Require(d.EntityValue == 0x1234ABCD && d.Persistent && d.ActionKey == 7 && d.Param[2] == 3 && d.Tick == 424242 && d.ActorId == 1);
    var zero = ReplicationProtocolCodec.DecodeActionExecuted(ReplicationProtocolCodec.Encode(new ActionExecutedMessage(9, false, 0, null, 1, 0)));
    Require(zero.Param.Length == 0 && !zero.Persistent);
}
static void ActionExecutedParamBounds()
{
    ExpectFailure(() => ReplicationProtocolCodec.Encode(new ActionExecutedMessage(1, true, 1, new byte[2049], 1, 0)));
}
static void RemoveWorldItemRoundtrip()
{
    var d = ReplicationProtocolCodec.DecodeRemoveWorldItem(ReplicationProtocolCodec.Encode(new RemoveWorldItemMessage(0x9876, true)));
    Require(d.EntityValue == 0x9876 && d.Persistent);
}
static void InventoryStateRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeInventoryState(ReplicationProtocolCodec.Encode(new InventoryStateMessage(8,true,4,"Wardrobe",1.5f,2.5f,3.5f,7,new[]{new InventorySlotWire("Wood",3,.5f,2,false)})));Require(decoded.Value==8&&decoded.Persistent&&decoded.Revision==4&&decoded.Name=="Wardrobe"&&Math.Abs(decoded.X-1.5f)<.001f&&Math.Abs(decoded.Y-2.5f)<.001f&&Math.Abs(decoded.Z-3.5f)<.001f&&decoded.InventoryType==7&&decoded.Slots.Length==1&&decoded.Slots[0].Type=="Wood"&&decoded.Slots[0].Amount==3&&Math.Abs(decoded.Slots[0].Durability-.5f)<.001f);
}
static void PlayerPoseRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodePlayerPose(ReplicationProtocolCodec.Encode(new PlayerPoseMessage(3,9,"forest",1,2,3,0,0,0,1,125f,21,"walk",4,"legs",2)));Require(decoded.PlayerId==3&&decoded.Sequence==9&&decoded.Scene=="forest"&&decoded.X==1&&Math.Abs(decoded.MaxHealth-125f)<.001f&&decoded.Flags==21&&(decoded.Flags&PlayerPoseFlags.Downed)!=0&&decoded.TorsoClip=="walk"&&decoded.LegsFrame==2);
}
static void ActionRequestRoundtrip()
{
    var id=Guid.NewGuid();var decoded=ReplicationProtocolCodec.DecodeActionRequest(ReplicationProtocolCodec.Encode(new ActionRequestMessage(id,3,ActionKindWire.Pickup,77,true,9,new byte[]{1,2,3})));Require(decoded.RequestId==id&&decoded.PlayerId==3&&decoded.Kind==ActionKindWire.Pickup&&decoded.TargetValue==77&&decoded.TargetPersistent&&decoded.ExpectedRevision==9&&decoded.Payload.Length==3);
}
static void ActionResultRoundtrip()
{
    var id=Guid.NewGuid();var decoded=ReplicationProtocolCodec.DecodeActionResult(ReplicationProtocolCodec.Encode(new ActionResultMessage(id,ActionKindWire.Pickup,88,false,10,new byte[]{4,5})));Require(decoded.RequestId==id&&decoded.Kind==ActionKindWire.Pickup&&decoded.TargetValue==88&&!decoded.TargetPersistent&&decoded.Revision==10&&decoded.Payload[1]==5);
}
static void ActionRejectedRoundtrip()
{
    var id=Guid.NewGuid();var decoded=ReplicationProtocolCodec.DecodeActionRejected(ReplicationProtocolCodec.Encode(new ActionRejectedMessage(id,ActionKindWire.Pickup,9,true,11,"STALE_REVISION")));Require(decoded.RequestId==id&&decoded.CurrentRevision==11&&decoded.ErrorCode=="STALE_REVISION");
}
static void PickupResultRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodePickupResult(ReplicationProtocolCodec.Encode(new PickupResultPayload("Wood",2,.75f,3,true)));Require(decoded.ItemType=="Wood"&&decoded.Amount==2&&Math.Abs(decoded.Durability-.75f)<.001f&&decoded.Quality==3&&decoded.Recipe);
}
static void ContainerTakeRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeContainerTake(ReplicationProtocolCodec.Encode(new ContainerTakePayload(7,-1)));Require(decoded.SlotIndex==7&&decoded.Amount==-1);
    var request=ReplicationProtocolCodec.DecodeActionRequest(ReplicationProtocolCodec.Encode(new ActionRequestMessage(Guid.NewGuid(),2,ActionKindWire.ContainerTake,99,true,4,ReplicationProtocolCodec.Encode(new ContainerTakePayload(3,1)))));Require(request.Kind==ActionKindWire.ContainerTake&&ReplicationProtocolCodec.DecodeContainerTake(request.Payload).SlotIndex==3);
}
static void ContainerPutRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeContainerPut(ReplicationProtocolCodec.Encode(new ContainerPutPayload(true,4,9,-1)));Require(decoded.Hotbar&&decoded.SlotIndex==4&&decoded.DestinationSlotIndex==9&&decoded.Amount==-1);
    var request=ReplicationProtocolCodec.DecodeActionRequest(ReplicationProtocolCodec.Encode(new ActionRequestMessage(Guid.NewGuid(),2,ActionKindWire.ContainerPut,101,true,6,ReplicationProtocolCodec.Encode(new ContainerPutPayload(false,2,5,1)))));var put=ReplicationProtocolCodec.DecodeContainerPut(request.Payload);Require(request.Kind==ActionKindWire.ContainerPut&&!put.Hotbar&&put.SlotIndex==2&&put.DestinationSlotIndex==5&&put.Amount==1);
}
static void DropPayloadRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeDropItem(ReplicationProtocolCodec.Encode(new DropItemPayload(true,3,2,1f,2f,3f,0f,0f,0f,1f)));Require(decoded.FromHotbar&&decoded.SlotIndex==3&&decoded.Amount==2&&decoded.Origin==DropOriginWire.PlayerSlot&&decoded.ContainerValue==0&&!decoded.ContainerPersistent);
}
static void DropContainerOriginRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeDropItem(ReplicationProtocolCodec.Encode(new DropItemPayload(false,7,1,0f,0f,0f,0f,0f,0f,1f,DropOriginWire.SharedContainer,12345,true)));Require(!decoded.FromHotbar&&decoded.SlotIndex==7&&decoded.Origin==DropOriginWire.SharedContainer&&decoded.ContainerValue==12345&&decoded.ContainerPersistent);
}
static void BindingManifestCodecRoundtrip()
{
    var m=new EntityBindingManifest(Guid.NewGuid(),9999,5,new byte[]{9,8,7},"Darkwood",3,77);
    var d=ReplicationProtocolCodec.DecodeEntityBindingManifest(ReplicationProtocolCodec.Encode(m));Require(d.TotalBytes==9999&&d.ChunkCount==5&&d.Generation==3&&d.EntityCount==77&&d.Scene=="Darkwood");
}
static void BindingEntriesCodecRoundtrip()
{
    var entries=new[]{new EntityBindingEntryWire(100,EntityKindWire.Character,"Character",42,"Root/A#0","Wolf",1f,2f,3f),new EntityBindingEntryWire(101,EntityKindWire.Inventory,"Inventory",0,"","Chest",4f,0f,4f)};
    var d=ReplicationProtocolCodec.DecodeEntityBindingEntries(ReplicationProtocolCodec.Encode(entries));Require(d.Length==2&&d[0].SaveableUid==42&&d[0].ComponentType=="Character"&&d[0].RelativePath=="Root/A#0"&&d[0].ObjectName=="Wolf"&&d[0].X==1f&&d[1].SaveableUid==0&&d[1].ObjectName=="Chest");
}
static void PlayerInventoryStateRoundtrip()
{
    var payload=new PlayerInventoryStatePayload(new[]{new InventorySlotWire("Wood",2,.8f,1,false)},new[]{new InventorySlotWire("Knife",1,.4f,2,false)});
    var decoded=ReplicationProtocolCodec.DecodePlayerInventoryState(ReplicationProtocolCodec.Encode(payload));Require(decoded.Backpack.Length==1&&decoded.Backpack[0].Type=="Wood"&&decoded.Backpack[0].Amount==2&&decoded.Hotbar.Length==1&&decoded.Hotbar[0].Type=="Knife"&&Math.Abs(decoded.Hotbar[0].Durability-.4f)<.001f);
}
static void ActionEmptyRequestId()=>ExpectFailure(()=>ReplicationProtocolCodec.Encode(new ActionRequestMessage(Guid.Empty,1,ActionKindWire.Pickup,1,true,0,Array.Empty<byte>())));
static void ActionUnknownKind()
{
    var bytes=ReplicationProtocolCodec.Encode(new ActionRequestMessage(Guid.NewGuid(),1,ActionKindWire.Pickup,1,true,0,Array.Empty<byte>()));bytes[20]=255;ExpectFailure(()=>ReplicationProtocolCodec.DecodeActionRequest(bytes));
}
static void ActionIdempotency()
{
    var cache=new ActionIdempotencyCache(2);var id=Guid.NewGuid();var applies=0;if(!cache.TryGet(id,out _)){applies++;cache.Store(new NetworkActionResult(id,true,new StateVersion(4),string.Empty));}if(!cache.TryGet(id,out _)){applies++;cache.Store(new NetworkActionResult(id,true,new StateVersion(5),string.Empty));}Require(applies==1&&cache.TryGet(id,out var cached)&&cached.Version.Value==4);var id2=Guid.NewGuid();var id3=Guid.NewGuid();cache.Store(new NetworkActionResult(id2,false,new StateVersion(1),"NO"));Require(cache.Store(new NetworkActionResult(id3,true,new StateVersion(2),string.Empty))==id&&!cache.TryGet(id,out _));
}
static void ActionStaleRevision(){Require(ActionValidation.RevisionMatches(8,8)&&!ActionValidation.RevisionMatches(8,7));}
static void ActionDistanceBoundary(){Require(ActionValidation.WithinDistance(0,0,0,3,4,0,5)&&!ActionValidation.WithinDistance(0,0,0,3.01f,4,0,5));}
static void SaveAppliedRoundtrip()
{
    var id=Guid.NewGuid();var decoded=ReplicationProtocolCodec.DecodeSaveTransferApplied(ReplicationProtocolCodec.Encode(new SaveTransferApplied(id,2,"isolated")));Require(decoded.TransferId==id&&decoded.ProfileId==2&&decoded.SaveDirectory=="isolated");
}
static void SnapshotAppliedRoundtrip()
{
    var id=Guid.NewGuid();var decoded=ReplicationProtocolCodec.DecodeWorldSnapshotApplied(ReplicationProtocolCodec.Encode(new WorldSnapshotApplied(id,"forest","ABC",55,123)));Require(decoded.SnapshotId==id&&decoded.Scene=="forest"&&decoded.RegistryDigest=="ABC"&&decoded.ServerTick==55&&decoded.EntityCount==123);
}
static void WorldSnapshotWireRoundtrip()
{
    var bytes=WorldSnapshotWireCodec.Encode(new WorldSnapshotWire("forest","DIGEST",42,new[]{new byte[]{1,2}},new[]{new byte[]{3,4,5}},new[]{new byte[]{6,7,8}}));
    var decoded=WorldSnapshotWireCodec.Decode(bytes);
    Require(decoded.Scene=="forest"&&decoded.RegistryDigest=="DIGEST"&&decoded.ServerTick==42&&decoded.EntityRecords.Length==1&&decoded.EntityRecords[0][1]==2&&decoded.InventoryRecords.Length==1&&decoded.InventoryRecords[0][2]==5);
    Require(decoded.RuntimeRecords.Length == 1 && decoded.RuntimeRecords[0][2] == 8);
    var truncated = new byte[bytes.Length-1];
    Array.Copy(bytes,truncated,truncated.Length);
    ExpectFailure(() => WorldSnapshotWireCodec.Decode(truncated));
    bytes[0] = 2;
    ExpectFailure(() => WorldSnapshotWireCodec.Decode(bytes));
    ExpectFailure(() => WorldSnapshotWireCodec.Encode(new WorldSnapshotWire("forest","DIGEST",42,null!,null!,new byte[4097][])));
}
static void WorldSnapshotWireCorruption()
{
    var bytes=WorldSnapshotWireCodec.Encode(new WorldSnapshotWire("forest","DIGEST",1,Array.Empty<byte[]>(),Array.Empty<byte[]>()));bytes[0]^=0xff;ExpectFailure(()=>WorldSnapshotWireCodec.Decode(bytes));
}
static void TelepathyClosedPort()
{
    using var client = new ClientHandshakeSession(new TelepathyClientTransport(FindTelepathy()), Identity());
    client.Connect("127.0.0.1", FindFreePort());
    var timeout = Stopwatch.StartNew();
    while (client.LastError.Length == 0 && timeout.Elapsed < TimeSpan.FromSeconds(8)) { client.Tick(); Thread.Sleep(2); }
    Require(!client.HandshakeComplete && client.Session.Lifecycle.State == ConnectionState.Failed);
    // Telepathy versions without socket details must still report a TCP failure.
    Require(client.LastError == "TCP_CONNECTION_REFUSED" || client.LastError == "TCP_CONNECT_FAILED");
}
static void TelepathyOccupiedPort(IPAddress address)
{
    var ipv6 = address.AddressFamily == AddressFamily.InterNetworkV6;
    if (ipv6 && !Socket.OSSupportsIPv6) return;
    var occupied = new TcpListener(address, 0) { ExclusiveAddressUse = true };
    if (ipv6) occupied.Server.DualMode = false;
    occupied.Start();
    try
    {
        var port = (ushort)((IPEndPoint)occupied.LocalEndpoint).Port;
        using var host = new HostHandshakeSession(new TelepathyServerTransport(FindTelepathy()), Identity());
        bool rejected = false;
        try { host.Start(port); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse || e.SocketErrorCode == SocketError.AccessDenied)
        { rejected = true; }
        Require(rejected && !host.IsActive);
    }
    finally { occupied.Stop(); }
}
static void TelepathySilentListener()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    try
    {
        using var client = new ClientHandshakeSession(new TelepathyClientTransport(FindTelepathy()), Identity())
            { HandshakeTimeout = TimeSpan.FromMilliseconds(150) };
        client.Connect("127.0.0.1", (ushort)((IPEndPoint)listener.LocalEndpoint).Port);
        var timeout = Stopwatch.StartNew();
        while (client.LastError.Length == 0 && timeout.Elapsed < TimeSpan.FromSeconds(5)) { client.Tick(); Thread.Sleep(2); }
        Require(listener.Pending() && client.LastError == "HANDSHAKE_TIMEOUT" && !client.HandshakeComplete);
    }
    finally { listener.Stop(); }
}
static void TcpLobby()
{
    var room = new RoomLobby(8, "房主");
    var dll = FindTelepathy();
    using var host = new HostHandshakeSession(new TelepathyServerTransport(dll), Identity()) { MaxPeers = 7 };
    var port = FindFreePort();
    var clients = Enumerable.Range(1,8).Select(i => new ClientHandshakeSession(new TelepathyClientTransport(dll), Identity())
        { GuestKey = "访客" + i }).ToArray();
    int rosters = 0, admitted = 0;
    host.PeerAccepted += id =>
    {
        Require(host.TryGetPeerGuestKey(id, out var name));
        Require(room.Join(id, name));
    };
    host.PeerDisconnected += id => room.Leave(id);
    host.MessageReceived += (id, msg) =>
    {
        if (msg.MessageType == ProtocolMessageType.LobbyReady) room.SetReady(id, msg.Payload);
    };
    void WaitUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed.TotalSeconds < 8)
        {
            host.Tick();
            foreach (var c in clients) c.Tick();
            Thread.Sleep(2);
        }
        Require(condition());
    }
    try
    {
        host.Start(port);
        foreach (var client in clients)
        {
            client.MessageReceived += msg =>
            {
                if (msg.MessageType == ProtocolMessageType.LobbyRoster)
                {
                    var view = RoomLobby.Decode(msg.Payload, client.PeerId);
                    Require(view.Members.Count == 8 && view.Members[0].Name == "房主");
                    rosters++;
                }
                if (msg.MessageType == ProtocolMessageType.LobbyEnter) admitted++;
            };
        }
        foreach (var c in clients.Take(7)) c.Connect("127.0.0.1",port);
        WaitUntil(() => clients.Take(7).All(c => c.HandshakeComplete));
        Require(!room.Start() && room.Members.Count == 8);
        clients[7].Connect("127.0.0.1",port);
        WaitUntil(() => clients[7].LastError == "SESSION_FULL");
        foreach (var c in clients.Take(7))
        {
            host.SendMessage(c.PeerId, ProtocolMessageType.LobbyRoster, room.Encode());
            c.Send(ProtocolMessageType.LobbyReady, new byte[] { 1 });
        }
        WaitUntil(() => rosters == 7 && room.CanStart);
        clients[0].Send(ProtocolMessageType.LobbyReady, new byte[] { 0 });
        WaitUntil(() => !room.CanStart);
        Require(!room.Start());
        clients[0].Send(ProtocolMessageType.LobbyReady, new byte[] { 1 });
        WaitUntil(() => room.CanStart);
        var oldId = clients[0].PeerId;
        clients[0].Stop();
        WaitUntil(() => room.Members.Count == 7);
        clients[0].Connect("127.0.0.1", port);
        WaitUntil(() => clients[0].HandshakeComplete && room.Members.Count == 8);
        Require(clients[0].PeerId != oldId && !room.CanStart && !room.Admitted(oldId));
        clients[0].Send(ProtocolMessageType.LobbyReady, new byte[] { 1 });
        WaitUntil(() => room.CanStart);
        Require(room.Start());
        foreach (var c in clients.Take(7))
        {
            Require(!room.Enter(c.PeerId, false));
            Require(room.Enter(c.PeerId, true));
            Require(!room.Enter(c.PeerId, true));
            host.SendMessage(c.PeerId, ProtocolMessageType.LobbyEnter, Array.Empty<byte>());
        }
        WaitUntil(() => admitted == 7);
    }
    finally { foreach (var c in clients) c.Dispose(); }
}

static void TelepathyLoopbackHandshake() => RunTelepathyLoopback(true);
static void TelepathyLargePayload()
{
    var telepathy=FindTelepathy();var port=FindFreePort();var peer=-1;var received=0;
    using var host=new HostHandshakeSession(new TelepathyServerTransport(telepathy),Identity());
    using var client=new ClientHandshakeSession(new TelepathyClientTransport(telepathy),Identity());
    host.PeerAccepted += id => peer=id;
    host.MessageReceived += (_,message) => received=message.Payload.Length;
    host.Start(port);client.Connect("127.0.0.1",port);
    var timeout=Stopwatch.StartNew();
    while(timeout.Elapsed<TimeSpan.FromSeconds(5)&&(!client.HandshakeComplete||peer<0)){host.Tick();client.Tick();Thread.Sleep(1);}
    Require(client.HandshakeComplete&&peer>=0);
    client.Send(ProtocolMessageType.SaveTransferChunk,new byte[128*1024+256]);
    timeout.Restart();
    while(timeout.Elapsed<TimeSpan.FromSeconds(5)&&received==0){host.Tick();client.Tick();Thread.Sleep(1);}
    Require(received==128*1024+256);
}
static void TelepathyLoopbackRejection() => RunTelepathyLoopback(false);
static void RunTelepathyLoopback(bool compatible)
{
    var telepathy=FindTelepathy(); var port=FindFreePort(); var accepted=false; var rejected=string.Empty;
    using var host=new HostHandshakeSession(new TelepathyServerTransport(telepathy),Identity());
    using var client=new ClientHandshakeSession(new TelepathyClientTransport(telepathy),compatible ? Identity() : new ProtocolIdentity("0.8.7-alpha.9","darkwood-build"));
    host.PeerAccepted += _ => accepted=true; host.PeerRejected += (_,error) => rejected=error;
    host.Start(port); client.Connect("127.0.0.1",port);
    var timeout=Stopwatch.StartNew();
    while(timeout.Elapsed < TimeSpan.FromSeconds(5))
    {
        host.Tick(); client.Tick();
        if(compatible && client.HandshakeComplete && host.ReadyPeerCount==1) break;
        if(!compatible && client.Session.Lifecycle.State==ConnectionState.Failed && rejected.Length>0) break;
        Thread.Sleep(1);
    }
    if(compatible) Require(accepted && client.HandshakeComplete && client.PeerId>=0 && client.HostSessionId==host.SessionId && client.Session.Lifecycle.State==ConnectionState.SaveTransfer && host.ReadyPeerCount==1);
    else Require(!accepted && rejected!.StartsWith("INCOMPATIBLE_FRAMEWORK_VERSION", StringComparison.Ordinal) && client.LastError!.StartsWith("INCOMPATIBLE_FRAMEWORK_VERSION", StringComparison.Ordinal) && client.Session.Lifecycle.State==ConnectionState.Failed && host.ReadyPeerCount==0);
}
static string FindTelepathy()
{
    var configured=Environment.GetEnvironmentVariable("DMF_TELEPATHY_PATH"); if(!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return Path.GetFullPath(configured);
    var local=Path.Combine(AppContext.BaseDirectory,"Telepathy.dll"); if(File.Exists(local)) return local;
    var directory=new DirectoryInfo(Directory.GetCurrentDirectory());
    while(directory!=null)
    {
        var candidates=new[]{Path.Combine(directory.FullName,"Payload","BepInEx","plugins","Telepathy.dll"),Path.Combine(directory.FullName,"Darkwood Multiplayer framework","Payload","BepInEx","plugins","Telepathy.dll")};
        foreach(var candidate in candidates) if(File.Exists(candidate)) return candidate;
        directory=directory.Parent;
    }
    throw new FileNotFoundException("Set DMF_TELEPATHY_PATH to run TCP loopback tests.");
}
static ushort FindFreePort()
{
    var listener=new TcpListener(IPAddress.Loopback,0); listener.Start(); var port=(ushort)((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port;
}
static void RegistryDigest() { var a=new EntityRegistry<object>(); var b=new EntityRegistry<object>(); a.Register(new EntityId(7,true),new object()); b.Register(new EntityId(7,true),new object()); Require(a.ComputeDigest()==b.ComputeDigest()); }
static void SnapshotReorder() { var id=Guid.NewGuid(); var a=Encoding.UTF8.GetBytes("hello "); var b=Encoding.UTF8.GetBytes("world"); var x=new SnapshotAssembler(); x.Add(new SnapshotChunk(id,SnapshotPhase.World,1,2,b)); x.Add(new SnapshotChunk(id,SnapshotPhase.World,0,2,a)); Require(Encoding.UTF8.GetString(x.Build())=="hello world"); }
static void SnapshotPhaseMismatch() { var id=Guid.NewGuid(); var x=new SnapshotAssembler(); x.Add(new SnapshotChunk(id,SnapshotPhase.World,0,2,new byte[]{1})); ExpectFailure(()=>x.Add(new SnapshotChunk(id,SnapshotPhase.Entities,1,2,new byte[]{2}))); }
static void SnapshotHashMismatch() { var x=new SnapshotAssembler(); ExpectFailure(()=>x.Add(new SnapshotChunk(Guid.NewGuid(),SnapshotPhase.World,0,1,new byte[]{1},new byte[32]))); }
static void AttackPayloadRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeAttack(ReplicationProtocolCodec.Encode(new AttackPayload(2,true,4,0.6f,-0.8f,12.5f,3.25f)));
    Require(decoded.AttackKind==2&&decoded.FromHotbar&&decoded.SlotIndex==4&&Math.Abs(decoded.DirX-0.6f)<.001f&&Math.Abs(decoded.DirZ+0.8f)<.001f&&Math.Abs(decoded.PosX-12.5f)<.001f&&Math.Abs(decoded.PosZ-3.25f)<.001f);
}
static void AttackKindInvalid()
{
    var bytes=ReplicationProtocolCodec.Encode(new AttackPayload(1,false,0,0,1,0,0));bytes[0]=9;ExpectFailure(()=>ReplicationProtocolCodec.DecodeAttack(bytes));
}
static void AttackSlotInvalid()
{
    var patched=ReplicationProtocolCodec.Encode(new AttackPayload(1,false,0,0,1,0,0));
    // Payload layout: kind(1) + fromHotbar(1) + slotIndex(4, little-endian). Overwrite the slot index with 256.
    patched[2]=0; patched[3]=1; patched[4]=0; patched[5]=0;
    ExpectFailure(()=>ReplicationProtocolCodec.DecodeAttack(patched));
}
static void InteractPayloadRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeInteract(ReplicationProtocolCodec.Encode(new InteractPayload(250)));
    Require(decoded.ValueA==250);
}
static void AttackActionRoundtrip()
{
    var id=Guid.NewGuid();
    var decoded=ReplicationProtocolCodec.DecodeActionRequest(ReplicationProtocolCodec.Encode(new ActionRequestMessage(id,3,ActionKindWire.Attack,0,false,0,ReplicationProtocolCodec.Encode(new AttackPayload(1,true,2,0,1,4,5)))));
    Require(decoded.Kind==ActionKindWire.Attack&&decoded.RequestId==id&&decoded.PlayerId==3&&decoded.TargetValue==0&&!decoded.TargetPersistent&&decoded.ExpectedRevision==0);
    var attack=ReplicationProtocolCodec.DecodeAttack(decoded.Payload);Require(attack.AttackKind==1&&attack.FromHotbar&&attack.SlotIndex==2);
}
static void DoorInteractActionRoundtrip()
{
    var id=Guid.NewGuid();
    var decoded=ReplicationProtocolCodec.DecodeActionRequest(ReplicationProtocolCodec.Encode(new ActionRequestMessage(id,2,ActionKindWire.DoorInteract,77,true,9,ReplicationProtocolCodec.Encode(new InteractPayload(0)))));
    Require(decoded.Kind==ActionKindWire.DoorInteract&&decoded.TargetValue==77&&decoded.TargetPersistent&&decoded.ExpectedRevision==9);
}
static void ItemActivateActionRoundtrip()
{
    var id=Guid.NewGuid();
    var decoded=ReplicationProtocolCodec.DecodeActionRequest(ReplicationProtocolCodec.Encode(new ActionRequestMessage(id,1,ActionKindWire.ItemActivate,55,true,0,Array.Empty<byte>())));
    Require(decoded.Kind==ActionKindWire.ItemActivate&&decoded.TargetValue==55&&decoded.TargetPersistent);
}
static void FrameworkVersionMismatch()
{
    var host=Identity();
    var client=new ProtocolIdentity("0.8.7-alpha.9","darkwood-build");
    var result=HandshakeValidator.Validate(host,client);
    Require(!result.Accepted && result.ErrorCode=="INCOMPATIBLE_FRAMEWORK_VERSION");
}
static void GuestProfileMessageRoundtrip()
{
    var inventory=new PlayerInventoryStatePayload(new[]{new InventorySlotWire("Wood",2,.8f,1,false)},new[]{new InventorySlotWire("Knife",1,.4f,2,false)});
    var decoded=ReplicationProtocolCodec.DecodeGuestProfile(ReplicationProtocolCodec.Encode(new GuestProfileMessage(inventory,12.5f,3.25f,-8.5f,4,2,80f,100f,false)));
    Require(decoded.Inventory.Backpack.Length==1&&decoded.Inventory.Backpack[0].Type=="Wood"&&decoded.Inventory.Hotbar[0].Type=="Knife"&&Math.Abs(decoded.X-12.5f)<.001f&&Math.Abs(decoded.Y-3.25f)<.001f&&Math.Abs(decoded.Z+8.5f)<.001f&&decoded.Day==4&&decoded.JoinCount==2&&Math.Abs(decoded.Health-80f)<.001f&&Math.Abs(decoded.MaxHealth-100f)<.001f&&!decoded.Downed);
}
static void PlayerHealthRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodePlayerHealth(ReplicationProtocolCodec.Encode(new PlayerHealthMessage(7,42.5f,125f,false)));
    Require(decoded.PlayerId==7&&Math.Abs(decoded.Health-42.5f)<.001f&&Math.Abs(decoded.MaxHealth-125f)<.001f&&!decoded.Downed);
    var downed=ReplicationProtocolCodec.DecodePlayerHealth(ReplicationProtocolCodec.Encode(new PlayerHealthMessage(7,0f,125f,true)));
    Require(downed.Health==0f&&downed.Downed);
}
static void RescueRequestRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeRescueRequest(ReplicationProtocolCodec.Encode(new RescueRequestMessage(3,true)));
    Require(decoded.PlayerId==3&&decoded.Cancel);
    var start=ReplicationProtocolCodec.DecodeRescueRequest(ReplicationProtocolCodec.Encode(new RescueRequestMessage(4,false)));
    Require(start.PlayerId==4&&!start.Cancel);
}
static void RescueProgressRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeRescueProgress(ReplicationProtocolCodec.Encode(new RescueProgressMessage(5,2,0.66f,true)));
    Require(decoded.TargetId==5&&decoded.RescuerId==2&&Math.Abs(decoded.Progress-0.66f)<.001f&&decoded.Active);
    var done=ReplicationProtocolCodec.DecodeRescueProgress(ReplicationProtocolCodec.Encode(new RescueProgressMessage(5,2,1f,false)));
    Require(Math.Abs(done.Progress-1f)<.001f&&!done.Active);
}
static void AllDownedRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeAllDowned(ReplicationProtocolCodec.Encode(new AllDownedMessage()));
    Require(decoded.GetType()==typeof(AllDownedMessage));
}
static void GuestProfileRecordRoundtrip()
{
    var record=new GuestProfileRecord("夜色猎人",5,3,1.5f,2.5f,3.5f,new[]{new InventorySlotWire("Wood",2,.8f,1,false)},new[]{new InventorySlotWire("Knife",1,.4f,2,false)},638273511234567890);
    var decoded=ReplicationProtocolCodec.DecodeGuestProfileRecord(ReplicationProtocolCodec.Encode(record));
    Require(decoded.GuestKey=="夜色猎人"&&decoded.Day==5&&decoded.JoinCount==3&&Math.Abs(decoded.X-1.5f)<.001f&&decoded.Backpack.Length==1&&decoded.Backpack[0].Amount==2&&decoded.Hotbar[0].Type=="Knife"&&decoded.LastSeenUtcTicks==638273511234567890&&decoded.HasPosition);
}
static void GuestProfileRecordVersion()
{
    var bytes=ReplicationProtocolCodec.Encode(new GuestProfileRecord("guest",1,1,0,0,0,Array.Empty<InventorySlotWire>(),Array.Empty<InventorySlotWire>(),0));
    bytes[0]=9;ExpectFailure(()=>ReplicationProtocolCodec.DecodeGuestProfileRecord(bytes));
}
static void RuntimeEntitySpawnRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(ReplicationProtocolCodec.Encode(new RuntimeEntitySpawnMessage(1001,RuntimeEntityKind.DroppedItem,"wood","chapter1",-11997.6f,16f,-5902.7f,0f,0f,0f,1f,new byte[]{1,2,3},42)));
    Require(decoded.RuntimeEntityId==1001&&decoded.Kind==RuntimeEntityKind.DroppedItem&&decoded.PrototypeId=="wood"&&decoded.Scene=="chapter1"&&Math.Abs(decoded.X+11997.6f)<.01f&&Math.Abs(decoded.Y-16f)<.01f&&Math.Abs(decoded.Z+5902.7f)<.01f&&Math.Abs(decoded.Qw-1f)<.001f&&decoded.InitialState.Length==3&&decoded.InitialState[2]==3&&decoded.ServerTick==42);
}
static void RuntimeEntityDespawnRoundtrip()
{
    var decoded=ReplicationProtocolCodec.DecodeRuntimeEntityDespawn(ReplicationProtocolCodec.Encode(new RuntimeEntityDespawnMessage(1001,43,RuntimeEntityDespawnReason.Collected)));
    Require(decoded.RuntimeEntityId==1001&&decoded.ServerTick==43&&decoded.Reason==RuntimeEntityDespawnReason.Collected);
}
static void RuntimeEntitySpawnEmptyState()
{
    var decoded=ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(ReplicationProtocolCodec.Encode(new RuntimeEntitySpawnMessage(2,RuntimeEntityKind.Enemy,"banshee","chapter1",0,0,0,0,0,0,1,Array.Empty<byte>(),0)));
    Require(decoded.RuntimeEntityId==2&&decoded.Kind==RuntimeEntityKind.Enemy&&decoded.InitialState.Length==0);
}
static void RuntimeEntityUnknownKind()
{
    var bytes=ReplicationProtocolCodec.Encode(new RuntimeEntitySpawnMessage(3,RuntimeEntityKind.Corpse,"x","chapter1",0,0,0,0,0,0,1,Array.Empty<byte>(),0));
    bytes[8]=200;ExpectFailure(()=>ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(bytes));
}
static void RuntimeEntityDespawnUnknownReason()
{
    var bytes=ReplicationProtocolCodec.Encode(new RuntimeEntityDespawnMessage(4,0,RuntimeEntityDespawnReason.Died));
    bytes[16]=200;ExpectFailure(()=>ReplicationProtocolCodec.DecodeRuntimeEntityDespawn(bytes));
}
static void RuntimeEntityZeroId()
{
    ExpectFailure(()=>ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(ReplicationProtocolCodec.Encode(new RuntimeEntitySpawnMessage(0,RuntimeEntityKind.Corpse,"x","chapter1",0,0,0,0,0,0,1,Array.Empty<byte>(),0))));
    ExpectFailure(()=>ReplicationProtocolCodec.DecodeRuntimeEntityDespawn(ReplicationProtocolCodec.Encode(new RuntimeEntityDespawnMessage(0,0,RuntimeEntityDespawnReason.Other))));
}
static void RuntimeIdMonotonic()
{
    var r=new RuntimeEntityRegistry();var a=r.Allocate();var b=r.Allocate();var c=r.Allocate();
    Require(a==1&&b==2&&c==3&&r.NextId==4);
}
static void RuntimeIdNeverReused()
{
    var r=new RuntimeEntityRegistry();var id=r.Allocate();r.Register(new RuntimeEntityRecord(id,RuntimeEntityKind.DroppedItem,"wood","s",0));
    Require(r.Remove(id)&&r.Count==0);var next=r.Allocate();Require(next==id+1);
}
static void RuntimeDuplicateSpawnRejected()
{
    var r=new RuntimeEntityRegistry();var id=r.Allocate();
    Require(r.Register(new RuntimeEntityRecord(id,RuntimeEntityKind.Enemy,"e","s",1)));
    Require(!r.Register(new RuntimeEntityRecord(id,RuntimeEntityKind.Enemy,"e","s",1))&&r.Count==1);
}
static void RuntimeDespawnUnknownId()
{
    var r=new RuntimeEntityRegistry();Require(!r.Remove(999));
}
static void RuntimeLifecycleSequence()
{
    var r=new RuntimeEntityRegistry();var id=r.Allocate();
    Require(r.Register(new RuntimeEntityRecord(id,RuntimeEntityKind.Corpse,"c","chapter1",7)));
    Require(r.TryGet(id,out var rec)&&rec.Kind==RuntimeEntityKind.Corpse&&rec.Scene=="chapter1"&&rec.ServerTick==7);
    Require(r.Remove(id)&&!r.TryGet(id,out _)&&r.Count==0);
}
static void RuntimeClearKeepsCounter()
{
    var r=new RuntimeEntityRegistry();
    r.Register(new RuntimeEntityRecord(r.Allocate(),RuntimeEntityKind.DroppedItem,"x","s",0));
    r.Register(new RuntimeEntityRecord(r.Allocate(),RuntimeEntityKind.DroppedItem,"x","s",0));
    r.ClearAlive();Require(r.Count==0&&r.Allocate()==3);
}
static void RuntimeEventFirstTrigger()
{
    var d=new RuntimeEventDispatch();
    Require(d.TryMark(1,1));
    Require(d.WasSent(1,1));
}
static void RuntimeEventNoRetrigger()
{
    var d=new RuntimeEventDispatch();
    d.TryMark(2,1);
    Require(!d.TryMark(2,1));
}
static void RuntimeEventPerPeerIndependent()
{
    var d=new RuntimeEventDispatch();
    Require(d.TryMark(3,1)&&d.TryMark(3,2));
    Require(d.WasSent(3,1)&&d.WasSent(3,2));
}
static void RuntimeEventClearOnDespawn()
{
    var d=new RuntimeEventDispatch();
    d.TryMark(4,1);
    d.ClearEvent(4);
    Require(!d.WasSent(4,1)&&d.TryMark(4,1));
}
static void SceneChangeRoundtrip()
{
    var message = new SceneChangeMessage("chapter2");
    Require(ReplicationProtocolCodec.DecodeSceneChange(ReplicationProtocolCodec.Encode(message)).Scene == "chapter2");
}
static void ContainerRevisionMatch()
{
    Require(ContainerRevisionGate.TryAdvance(6, 5, out var next) && next == 6);
}
static void ContainerRevisionStale()
{
    Require(!ContainerRevisionGate.TryAdvance(6, 6, out _));   // A 已推进，B 仍基于旧版本
    Require(!ContainerRevisionGate.TryAdvance(5, 6, out _));   // 更旧
}
static void ContainerRevisionConcurrent()
{
    ulong current = 5;
    Require(ContainerRevisionGate.TryAdvance(6, current, out var nextA) && nextA == 6); current = nextA; // A 先到，接受
    Require(!ContainerRevisionGate.TryAdvance(6, current, out _)); // B 后到，基于 5 的上报被拒
    Require(ContainerRevisionGate.TryAdvance(7, current, out var nextB) && nextB == 7); // B 重试（基于 6）被接受
}
static void SessionFullRejection()
{
    var telepathy=FindTelepathy();var port=FindFreePort();var accepted=0;var rejected=string.Empty;
    using var host=new HostHandshakeSession(new TelepathyServerTransport(telepathy),Identity());
    using var client=new ClientHandshakeSession(new TelepathyClientTransport(telepathy),Identity());
    host.MaxPeers=0;
    host.PeerAccepted+=_=>accepted++;
    host.PeerRejected+=(_,error)=>rejected=error;
    host.Start(port);client.Connect("127.0.0.1",port);
    var timeout=Stopwatch.StartNew();
    while(timeout.Elapsed<TimeSpan.FromSeconds(5)){host.Tick();client.Tick();if(client.Session.Lifecycle.State==ConnectionState.Failed&&rejected.Length>0)break;Thread.Sleep(1);}
    Require(accepted==0&&rejected=="SESSION_FULL"&&client.LastError=="SESSION_FULL"&&client.Session.Lifecycle.State==ConnectionState.Failed&&host.ReadyPeerCount==0);
}
static void SessionCapacity()
{
    var telepathy=FindTelepathy();var port=FindFreePort();var accepted=0;var rejected=string.Empty;
    using var host=new HostHandshakeSession(new TelepathyServerTransport(telepathy),Identity());
    host.MaxPeers=1;
    host.PeerAccepted+=_=>accepted++;
    host.PeerRejected+=(_,error)=>rejected=error;
    host.Start(port);
    using var first=new ClientHandshakeSession(new TelepathyClientTransport(telepathy),Identity());
    using var second=new ClientHandshakeSession(new TelepathyClientTransport(telepathy),Identity());
    // 顺序连接避免并发 Hello 竞态：第一个先完成握手占满容量。
    first.Connect("127.0.0.1",port);
    var timeout=Stopwatch.StartNew();
    while(timeout.Elapsed<TimeSpan.FromSeconds(5)&&!first.HandshakeComplete){host.Tick();first.Tick();Thread.Sleep(1);}
    Require(first.HandshakeComplete&&host.ReadyPeerCount==1);
    second.Connect("127.0.0.1",port);
    timeout.Restart();
    while(timeout.Elapsed<TimeSpan.FromSeconds(5)&&second.Session.Lifecycle.State!=ConnectionState.Failed){host.Tick();second.Tick();Thread.Sleep(1);}
    Require(accepted==1&&rejected=="SESSION_FULL"&&second.LastError=="SESSION_FULL"&&second.Session.Lifecycle.State==ConnectionState.Failed&&host.ReadyPeerCount==1);
}
static void GuestKeyLoopback()
{
    var telepathy=FindTelepathy();var port=FindFreePort();var peerId=-1;
    using var host=new HostHandshakeSession(new TelepathyServerTransport(telepathy),Identity());
    using var client=new ClientHandshakeSession(new TelepathyClientTransport(telepathy),Identity());
    host.PeerAccepted+=id=>peerId=id;
    client.GuestKey="夜色猎人";
    host.Start(port);client.Connect("127.0.0.1",port);
    var timeout=Stopwatch.StartNew();
    while(timeout.Elapsed<TimeSpan.FromSeconds(5)&&(!client.HandshakeComplete||peerId<0)){host.Tick();client.Tick();Thread.Sleep(1);}
    Require(client.HandshakeComplete&&peerId>=0&&host.TryGetPeerGuestKey(peerId,out var key)&&key=="夜色猎人");
}
static void SaveGraphStripSingle()
{
    var json="{\"graph\":\"UEsDBBQAAAAIAAAA\",\"savedObjs\":[{\"Name\":\"wolf\"}]}";
    var stripped=DarkwoodSaveStrip.TryStrip(json);
    Require(stripped!=null);
    Require(stripped!.Contains("\"graph\":null",StringComparison.Ordinal)&&stripped.Contains("\"savedObjs\":[{\"Name\":\"wolf\"}]",StringComparison.Ordinal));
}
static void SaveGraphStripDuplicate()
{
    // graph 字段出现两次：未来存档 schema 变化时可能发生，必须回退而不是误伤。
    Require(DarkwoodSaveStrip.TryStrip("{\"graph\":\"AAAA\",\"other\":{\"graph\":\"BBBB\"}}")==null);
}
static void SaveGraphStripMissing()
{
    Require(DarkwoodSaveStrip.TryStrip("{\"savedObjs\":[]}")==null);
}
static void SaveGraphStripEscaped()
{
    // 值内含转义引号/反斜杠：正则必须完整吞掉整个字符串值，只把值替换为空。
    var json="{\"graph\":\"a\\\"b\\\\c\"}";
    var stripped=DarkwoodSaveStrip.TryStrip(json);
    Require(stripped!=null);
    Require(stripped=="{\"graph\":null}");
}
static void SnapshotToleranceRuntimeSpawns()
{
    // FIX-007 实机数据：739 个容器中 2 个缺失（主机运行时生成的乌鸦/动物尸体）→ 容忍
    Require(SnapshotTolerance.Tolerate(2,739));
}
static void SnapshotToleranceRegistryDisaster()
{
    // alpha.14 灾难数据：741 个容器中 738 个绑定失败（注册表不完整）→ 必须阻断
    Require(!SnapshotTolerance.Tolerate(738,741));
}
static void SnapshotToleranceBoundary()
{
    // 阈值边界：总数 200 时 5% = 10，10 可容忍，11 阻断；小总数按固定 10 计
    Require(SnapshotTolerance.Tolerate(10,200)&&!SnapshotTolerance.Tolerate(11,200));
    Require(SnapshotTolerance.Tolerate(10,100)&&!SnapshotTolerance.Tolerate(11,100));
    Require(SnapshotTolerance.Tolerate(0,0));
}
static void Require(bool value) { if(!value) throw new InvalidOperationException("assertion failed"); }
static void ExpectFailure(Action action) { try { action(); } catch(Exception error) when(error is InvalidOperationException || error is InvalidDataException || error is EndOfStreamException) { return; } throw new InvalidOperationException("expected failure"); }
