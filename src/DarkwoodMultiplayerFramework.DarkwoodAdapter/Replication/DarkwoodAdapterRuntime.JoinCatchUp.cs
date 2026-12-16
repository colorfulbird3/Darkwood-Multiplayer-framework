using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodMultiplayerFramework.Network;
using DarkwoodMultiplayerFramework.Entities;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// Phase 4B：Join CatchUp 协调（Host + Client 共用 partial）。Host 侧对每个加入中的 Peer 维护
/// JoinContext（快照水位 + 有界缓冲），把快照生成到客机应用之间的权威变化按 WorldRevision 追赶；
/// 客户端按序应用批次并 ACK，Host 校验后才允许进入 readyPeers（原子切换）。
/// </summary>
public sealed partial class DarkwoodAdapterRuntime
{
    private readonly Dictionary<int, HostJoinCatchUp> joinStates = new Dictionary<int, HostJoinCatchUp>();
    internal readonly WorldRevisionManager WorldRevisions = new WorldRevisionManager();
    internal readonly JoinCatchUpBuffer JoinCatchUp = new JoinCatchUpBuffer();
    private int worldEpoch = 1;
    private ClientJoinCatchUp? clientCatchUp;
    private float nextJoinPrune;
    private readonly Dictionary<int, float> pendingSavePeers = new();
    private readonly Dictionary<int, (SaveJoinWindow Events, EntityBindingEntryWire[] Bindings)> saveWindows = new();

    public long CurrentWorldRevision => WorldRevisions.Current;
    public int CurrentWorldEpoch => worldEpoch;

    internal bool HasCatchingUpPeers => JoinCatchUp.Count != 0;
    internal IEnumerable<int> JoiningPeerIds => joinStates.Values.Where(s => s.Phase != JoinPhase.Live).Select(s => s.PeerId);

    private void ReleaseJoin(int peer)
    {
        pendingSavePeers.Remove(peer);
        saveWindows.Remove(peer);
        joinStates.Remove(peer);
        JoinCatchUp.Release(peer);
    }

    private void AbortJoin(int peer, string reason)
    {
        ReleaseJoin(peer);
        outgoing.Remove(peer);
        log?.LogWarning($"[RESYNC] peer={peer} reason={reason}，已终止本次加入，请重连。");
        Queue(peer, ProtocolMessageType.Error, ReplicationProtocolCodec.Encode(new ProtocolErrorMessage("RESYNC_REQUIRED", reason)));
    }

    private void PruneJoins()
    {
        if (Time.unscaledTime < nextJoinPrune) return;
        nextJoinPrune = Time.unscaledTime + 1f;
        foreach (var pair in saveWindows.ToArray())
            if (pair.Value.Events.Expired(Time.unscaledTime)) AbortJoin(pair.Key, "save window expired");
        foreach (var pair in pendingSavePeers.ToArray())
        {
            if (Time.unscaledTime - pair.Value >= JoinCatchUpBuffer.DefaultTimeoutSeconds)
                AbortJoin(pair.Key, "world load timeout");
            else if (hostRegistryStable && !registryDirty && HostWorldLoaded)
            {
                pendingSavePeers.Remove(pair.Key);
                try { PrepareSave(pair.Key); }
                catch (Exception error) { AbortJoin(pair.Key, error.Message); }
            }
        }
        foreach (var peer in JoinCatchUp.Prune(Time.unscaledTime))
            if (JoinCatchUp.TryGet(peer, out var context)) AbortJoin(peer, context.ResnapshotReason);
    }

    private void ClearJoins(bool notify)
    {
        foreach (var peer in saveWindows.Keys.ToArray())
            if (notify) AbortJoin(peer, "world changed after save"); else ReleaseJoin(peer);
        foreach (var state in joinStates.Values.ToArray())
        {
            if (notify && state.Phase != JoinPhase.Live) AbortJoin(state.PeerId, "world epoch changed");
            else ReleaseJoin(state.PeerId);
        }
        nextJoinPrune = 0;
        clientCatchUp = null;
    }

    internal void ResetJoinEpoch(int epoch)
    {
        ClearJoins(true);
        worldEpoch = epoch;
        WorldRevisions.Reset(epoch);
    }

    internal void JoinBeginSnapshot(int peer, Guid snapshotId, Guid sessionId, int registryGeneration, long serverTick)
    {
        var revision = WorldRevisions.Next(worldEpoch);
        var context = JoinCatchUp.BeginJoin(peer, snapshotId, sessionId, worldEpoch, registryGeneration, serverTick, revision, Time.unscaledTime);
        joinStates[peer] = new HostJoinCatchUp(JoinCatchUp, context);
        log?.LogInfo($"[JOIN] peer={peer} snapshot={snapshotId} session={sessionId} epoch={worldEpoch} gen={registryGeneration} tick={serverTick} phase=Snapshotting");
    }

    internal long JoinCommitSnapshot(int peer)
    {
        if (!JoinCatchUp.TryGet(peer, out var start)) throw new InvalidDataException("snapshot context lost");
        var revision = WorldRevisions.Next(worldEpoch);
        var context = JoinCatchUp.BeginJoin(peer, start.SnapshotId, start.SessionId, start.WorldEpoch, start.RegistryGeneration,
            start.BaseServerTick, revision, start.CreatedAt);
        joinStates[peer] = new HostJoinCatchUp(JoinCatchUp, context);
        if (!saveWindows.TryGetValue(peer, out var window)) throw new InvalidDataException("Missing save window");
        var replayed = window.Events.Replay(worldEpoch, Time.unscaledTime, (kind, payload) =>
        {
            var next = WorldRevisions.Next(worldEpoch);
            if (!JoinCatchUp.RecordOrdered(peer, kind, next, next, payload, Time.unscaledTime))
                throw new InvalidDataException("Story overflow transferring save window");
        });
        saveWindows.Remove(peer);
        log?.LogInfo($"[SAVE-JOIN] peer={peer} replayed={replayed} epoch={worldEpoch}");
        log?.LogInfo($"[WATERMARK] peer={peer} snapshot={start.SnapshotId} snapshotRev={revision} currentRev={WorldRevisions.Current} phase=Snapshotting");
        return revision;
    }

    internal void JoinRecordOrdered(JoinCatchUpBuffer.EntryKind kind, byte[] payload)
    {
        var isEvent = SaveJoinWindow.IsStory(kind);
        if (isEvent)
            foreach (var pair in saveWindows.ToArray())
                if (!pair.Value.Events.Append(kind, payload, Time.unscaledTime)) AbortJoin(pair.Key, "save window overflow");
        if (!HasCatchingUpPeers) return;
        var revision = WorldRevisions.Next(worldEpoch);
        foreach (var state in joinStates.Values)
        {
            if (state.Phase != JoinPhase.Snapshotting && state.Phase != JoinPhase.CatchingUp) continue;
            JoinCatchUp.RecordOrdered(state.PeerId, kind, revision, isEvent ? revision : 0, payload, Time.unscaledTime);
        }
        if (kind != JoinCatchUpBuffer.EntryKind.EntityDelta || revision % 128 == 0)
            log?.LogInfo($"[REVISION] epoch={worldEpoch} rev={revision} kind={kind} bytes={payload.Length} peers={JoinCatchUp.Count}");
    }

    internal void JoinRecordInventory(InventoryStateMessage inventory, byte[] payload)
    {
        if (!HasCatchingUpPeers) return;
        // 持久容器的完整槽位镜像可按 ID 合并。运行时实体要保留相对 Spawn/Despawn 的顺序。
        if (!inventory.Persistent) { JoinRecordOrdered(JoinCatchUpBuffer.EntryKind.InventoryDelta, payload); return; }
        var revision = WorldRevisions.Next(worldEpoch);
        var key = "inventory:" + inventory.Value.ToString("X16");
        foreach (var state in joinStates.Values)
            if (state.Phase == JoinPhase.Snapshotting || state.Phase == JoinPhase.CatchingUp)
                JoinCatchUp.RecordState(state.PeerId, key, JoinCatchUpBuffer.EntryKind.InventoryDelta, revision, payload, Time.unscaledTime);
        if (revision % 128 == 0) log?.LogInfo($"[REVISION] epoch={worldEpoch} rev={revision} kind=InventoryDelta coalesced=true");
    }

    private void QueueCatchUp(HostJoinCatchUp state)
    {
        var batch = state.Pending;
        Queue(state.PeerId, ProtocolMessageType.SnapshotCatchUpBatch, SnapshotCatchUpCodec.EncodeBatch(batch));
        log?.LogInfo($"[CATCHUP] peer={state.PeerId} snapshot={state.SnapshotId} batch={batch.BatchId} entries={batch.Entries.Length} baseRev={batch.BaseWorldRevision} toRev={batch.ToWorldRevision} {JoinCatchUp.Describe(state.PeerId)}");
    }

    private void ReceiveCatchUp(byte[] payload)
    {
        if (clientSession?.Session.Lifecycle.State == ConnectionState.Ready) return; // 已确认的延迟副本
        if (clientSession?.Session.Lifecycle.State != ConnectionState.ApplyingSnapshot || clientCatchUp == null)
            throw new InvalidDataException("catch-up before snapshot application");
        try
        {
            var batch = SnapshotCatchUpCodec.DecodeBatch(payload);
            var applied = clientCatchUp.Apply(batch, entry => ApplyCatchUpEntry(entry.Kind, entry.Payload));
            clientSession.Send(ProtocolMessageType.SnapshotCatchUpApplied, SnapshotCatchUpCodec.EncodeApplied(applied));
            log?.LogInfo($"[CATCHUP] client ACK snapshot={applied.SnapshotId} batch={applied.BatchCount} entries={batch.Entries.Length} appliedRev={applied.AppliedWorldRevision}");
        }
        catch (Exception error)
        {
            var request = new SnapshotResyncRequest(clientCatchUp.SnapshotId, clientCatchUp.WorldEpoch, clientCatchUp.AppliedRevision, error.Message);
            log?.LogWarning($"[RESYNC] snapshot={request.SnapshotId} expectedRev={request.ExpectedWorldRevision} reason={error.Message}");
            try { clientSession.Send(ProtocolMessageType.SnapshotResyncRequest, SnapshotCatchUpCodec.EncodeResync(request)); }
            finally { FailClient("RESYNC_REQUIRED", error); }
        }
    }

    private void ApplyCatchUpEntry(byte kind, byte[] payload)
    {
        switch (kind)
        {
            case CatchUpEntryKind.EntityDelta:
            {
                var delta = ReplicationProtocolCodec.DecodeEntityDelta(payload);
                if (delta.Scene != CurrentScene) throw new InvalidDataException("entity delta scene mismatch");
                var stats = replication.Apply(delta.Entities, false, out _, strictPayload: true);
                if (stats.Received != stats.Applied + stats.Stale)
                    throw new InvalidDataException("catch-up entity application incomplete: " + stats.Summary());
                replication.ApplyDespawns(delta.Despawns);
                break;
            }
            case CatchUpEntryKind.InventoryDelta:
            {
                var inventory = ReplicationProtocolCodec.DecodeInventoryState(payload);
                if (!replication.Apply(inventory)) throw new InvalidDataException("catch-up inventory application failed");
                var id = new EntityId(inventory.Value, inventory.Persistent);
                SeedClientContainerRevision(id, replication.GetContainerRevision(id));
                break;
            }
            case CatchUpEntryKind.Spawn:
                var spawn = ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(payload);
                if (spawn.Scene != CurrentScene || !RuntimeEntities.TryApplyCatchUpSpawn(spawn))
                    throw new InvalidDataException("catch-up spawn application failed");
                break;
            case CatchUpEntryKind.Despawn:
                RuntimeEntities.HandleDespawn(ReplicationProtocolCodec.DecodeRuntimeEntityDespawn(payload));
                break;
            case CatchUpEntryKind.WorldEvent:
                ClientApplyWorldEventFired(ReplicationProtocolCodec.DecodeWorldEventFired(payload), true);
                break;
            case CatchUpEntryKind.Flag:
                ClientApplyFlag(ReplicationProtocolCodec.DecodeFlagBoolChanged(payload), true);
                break;
            case CatchUpEntryKind.FlagInt:
                ClientApplyFlag(ReplicationProtocolCodec.DecodeFlagIntChanged(payload), true);
                break;
            default:
                throw new InvalidDataException("unknown catch-up entry");
        }
    }
}
