using System;
using System.Collections.Generic;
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
    internal enum JoinPhase { None, Snapshotting, CatchingUp, CatchUpAcknowledged, Live }

    internal sealed class PeerJoinState
    {
        public int PeerId;
        public Guid SnapshotId;
        public Guid SessionId;
        public int WorldEpoch;
        public int RegistryGeneration;
        public long BaseWorldRevision;
        public long SnapshotWorldRevision;
        public long LastAppliedRevision;
        public JoinPhase Phase;
        public int BatchCount;
        public int ResyncCount;
        public double StartedAt;
    }

    private readonly Dictionary<int, PeerJoinState> joinStates = new Dictionary<int, PeerJoinState>();
    internal readonly WorldRevisionManager WorldRevisions = new WorldRevisionManager();
    internal readonly JoinCatchUpBuffer JoinCatchUp = new JoinCatchUpBuffer();
    private int worldEpoch = 1;
    private long clientAppliedWorldRevision;
    private int clientCatchUpEpoch;
    private bool clientCatchUpSeen;

    public long CurrentWorldRevision => WorldRevisions.Current;
    public int CurrentWorldEpoch => worldEpoch;

    internal bool HasCatchingUpPeers
    {
        get
        {
            foreach (var state in joinStates.Values)
                if (state.Phase != JoinPhase.Live) return true;
            return false;
        }
    }

    internal void ResetJoinEpoch(int epoch)
    {
        worldEpoch = epoch;
        WorldRevisions.Reset(epoch);
        joinStates.Clear();
    }

    internal void JoinBeginSnapshot(int peer, Guid snapshotId, Guid sessionId, int registryGeneration, long serverTick)
    {
        var revision = WorldRevisions.Next(worldEpoch);
        JoinCatchUp.BeginJoin(peer, snapshotId, sessionId, worldEpoch, registryGeneration, serverTick, revision, Time.unscaledTime);
        joinStates[peer] = new PeerJoinState
        {
            PeerId = peer, SnapshotId = snapshotId, SessionId = sessionId, WorldEpoch = worldEpoch,
            RegistryGeneration = registryGeneration, BaseWorldRevision = revision, Phase = JoinPhase.Snapshotting,
            StartedAt = Time.unscaledTime,
        };
        log?.LogInfo($"[JOIN] peer={peer} snapshot={snapshotId} session={sessionId} epoch={worldEpoch} gen={registryGeneration} tick={serverTick} phase=Snapshotting");
    }

    internal void JoinCommitSnapshot(int peer)
    {
        if (!joinStates.TryGetValue(peer, out var state)) return;
        var revision = WorldRevisions.Next(worldEpoch);
        // 快照已包含的变化不重放：重置 buffer，使基线 = 快照捕获完成时的 revision。
        JoinCatchUp.BeginJoin(peer, state.SnapshotId, state.SessionId, state.WorldEpoch, state.RegistryGeneration, 0, revision, Time.unscaledTime);
        state.BaseWorldRevision = revision;
        state.SnapshotWorldRevision = revision;
        log?.LogInfo($"[WATERMARK] peer={peer} snapshot={state.SnapshotId} snapshotRev={revision} currentRev={WorldRevisions.Current} phase=Snapshotting");
    }

    internal void JoinRecordOrdered(JoinCatchUpBuffer.EntryKind kind, byte[] payload, long eventId = 0)
    {
        if (!HasCatchingUpPeers) return;
        var revision = WorldRevisions.Next(worldEpoch);
        foreach (var state in joinStates.Values)
        {
            if (state.Phase != JoinPhase.Snapshotting && state.Phase != JoinPhase.CatchingUp) continue;
            JoinCatchUp.RecordOrdered(state.PeerId, kind, revision, eventId, payload, Time.unscaledTime);
        }
    }

    internal void JoinRecordState(string entityKey, JoinCatchUpBuffer.EntryKind kind, byte[] payload)
    {
        if (!HasCatchingUpPeers) return;
        var revision = WorldRevisions.Next(worldEpoch);
        foreach (var state in joinStates.Values)
        {
            if (state.Phase != JoinPhase.Snapshotting && state.Phase != JoinPhase.CatchingUp) continue;
            JoinCatchUp.RecordState(state.PeerId, entityKey, kind, revision, payload, Time.unscaledTime);
        }
    }

    /// <summary>Host：构建下一个 CatchUp 批次（无数据时返回空批次，让客户端 ACK 并切换到 Live）。</summary>
    internal bool TryBuildNextCatchUpBatch(int peer, out SnapshotCatchUpBatch batch)
    {
        batch = default;
        if (!joinStates.TryGetValue(peer, out var state) || state.Phase == JoinPhase.Live) return false;
        state.Phase = JoinPhase.CatchingUp;
        var entries = new List<CatchUpEntryWire>();
        if (JoinCatchUp.TryBuildBatchDetailed(peer, CatchUpLimits.MaxEntriesPerBatch, out var detailed, out var toRevision) && detailed.Count > 0)
        {
            foreach (var entry in detailed) entries.Add(new CatchUpEntryWire((byte)entry.Kind, entry.Revision, entry.EventId, entry.Payload));
            state.BatchCount++;
            batch = new SnapshotCatchUpBatch(state.SnapshotId, state.WorldEpoch, state.SnapshotWorldRevision, toRevision, entries.ToArray());
            log?.LogInfo($"[CATCHUP] peer={peer} snapshot={state.SnapshotId} batch={state.BatchCount} entries={entries.Count} toRev={toRevision} buffered={JoinCatchUp.Describe(peer)}");
            return true;
        }
        state.BatchCount++;
        batch = new SnapshotCatchUpBatch(state.SnapshotId, state.WorldEpoch, state.SnapshotWorldRevision, state.SnapshotWorldRevision, Array.Empty<CatchUpEntryWire>());
        log?.LogInfo($"[CATCHUP] peer={peer} snapshot={state.SnapshotId} batch={state.BatchCount} entries=0 (empty) toRev={state.SnapshotWorldRevision}");
        return true;
    }

    /// <summary>Host：处理客户端 CatchUp Applied。返回 true 且 allowReady=true 表示原子切换到 Live 并允许加入 readyPeers；
    /// 返回 true 且 allowReady=false 表示还有未发送数据（调用方应继续发送下一批）。</summary>
    internal bool HandleCatchUpApplied(int peer, SnapshotCatchUpApplied applied, out bool allowReady, out string error)
    {
        allowReady = false;
        error = string.Empty;
        if (!joinStates.TryGetValue(peer, out var state)) { error = "no join state"; return false; }
        if (applied.SnapshotId != state.SnapshotId) { error = "snapshot mismatch"; return false; }
        if (applied.WorldEpoch != state.WorldEpoch) { error = "epoch mismatch"; return false; }
        if (applied.AppliedWorldRevision > WorldRevisions.Current) { error = "applied revision ahead of host"; return false; }
        state.LastAppliedRevision = Math.Max(state.LastAppliedRevision, applied.AppliedWorldRevision);
        state.Phase = JoinPhase.CatchUpAcknowledged;
        if (JoinCatchUp.HasPendingAbove(peer, applied.AppliedWorldRevision))
        {
            log?.LogInfo($"[CATCHUP] peer={peer} ackRev={applied.AppliedWorldRevision} currentRev={WorldRevisions.Current} → 仍有未发送变化，继续发送下一批。");
            return true;
        }
        state.Phase = JoinPhase.Live;
        JoinCatchUp.Ack(peer, applied.AppliedWorldRevision);
        JoinCatchUp.Release(peer);
        allowReady = true;
        log?.LogInfo($"[CATCHUP] peer={peer} snapshot={state.SnapshotId} finalRev={applied.AppliedWorldRevision} currentRev={WorldRevisions.Current} phase=Live joinDuration={(Time.unscaledTime - state.StartedAt):F1}s");
        return true;
    }

    internal void ReleaseJoin(int peer)
    {
        joinStates.Remove(peer);
        JoinCatchUp.Release(peer);
        if (joinStates.Count == 0) { recordedSpawns.Clear(); recordedDespawns.Clear(); }
    }

    private readonly HashSet<ulong> recordedSpawns = new HashSet<ulong>();
    private readonly HashSet<ulong> recordedDespawns = new HashSet<ulong>();

    /// <summary>Host：记录一次 runtime spawn（同一实体只记录一次，避免多个 ready peer 循环重复记录）。</summary>
    internal void JoinRecordSpawnOnce(RuntimeEntitySpawnMessage message)
    {
        if (!HasCatchingUpPeers) return;
        if (!recordedSpawns.Add(message.RuntimeEntityId)) return;
        JoinRecordOrdered(JoinCatchUpBuffer.EntryKind.Spawn, ReplicationProtocolCodec.Encode(message));
    }

    internal void JoinRecordDespawnOnce(RuntimeEntityDespawnMessage message)
    {
        if (!HasCatchingUpPeers) return;
        if (!recordedDespawns.Add(message.RuntimeEntityId)) return;
        JoinRecordOrdered(JoinCatchUpBuffer.EntryKind.Despawn, ReplicationProtocolCodec.Encode(message));
    }

    /// <summary>Client：应用一个 CatchUp 批次（幂等、按 Revision、缺口检测）。成功（含重复批次）返回 true。</summary>
    internal bool TryApplyCatchUpBatch(SnapshotCatchUpBatch batch)
    {
        if (batch.Entries == null) return false;
        if (!clientCatchUpSeen)
        {
            clientCatchUpSeen = true;
            clientCatchUpEpoch = batch.WorldEpoch;
            log?.LogInfo($"[JOIN] client catch-up 开始：snapshot={batch.SnapshotId} epoch={batch.WorldEpoch} baseRev={batch.BaseWorldRevision} toRev={batch.ToWorldRevision}");
        }
        if (batch.WorldEpoch != clientCatchUpEpoch)
        {
            log?.LogWarning($"[CATCHUP] 忽略 WorldEpoch 不符的批次（local={clientCatchUpEpoch}, batch={batch.WorldEpoch}）");
            SendStrategyResync(batch.SnapshotId, clientAppliedWorldRevision, "epoch mismatch");
            return false;
        }
        if (batch.ToWorldRevision <= clientAppliedWorldRevision && clientAppliedWorldRevision > 0)
        {
            // 重复批次：应用幂等（不重复应用），但仍回 ACK 让 Host 推进。
            log?.LogInfo($"[CATCHUP] 重复批次（toRev={batch.ToWorldRevision} <= applied={clientAppliedWorldRevision}），回 ACK。");
            SendCatchUpApplied(batch);
            return true;
        }
        if (clientAppliedWorldRevision > 0 && batch.BaseWorldRevision > clientAppliedWorldRevision + 1)
        {
            log?.LogWarning($"[RESYNC] revision 缺口：applied={clientAppliedWorldRevision} batchBase={batch.BaseWorldRevision}");
            SendStrategyResync(batch.SnapshotId, clientAppliedWorldRevision, "revision gap");
            return false;
        }
        var ordered = new List<CatchUpEntryWire>(batch.Entries);
        ordered.Sort((a, b) => a.Revision.CompareTo(b.Revision));
        foreach (var entry in ordered)
        {
            try { ApplyCatchUpEntry(entry.Kind, entry.Payload); }
            catch (Exception error) { log?.LogWarning($"[CATCHUP] 应用条目失败 kind={entry.Kind} rev={entry.Revision}：{error.Message}"); }
            if (entry.Revision > clientAppliedWorldRevision) clientAppliedWorldRevision = entry.Revision;
        }
        log?.LogInfo($"[CATCHUP] client applied batch toRev={batch.ToWorldRevision} entries={batch.Entries.Length} appliedRev={clientAppliedWorldRevision}");
        // 空批次也推进水位（快照基线），否则客户端 applied=0 会让缺口判断/ACK 语义失真。
        if (batch.ToWorldRevision > clientAppliedWorldRevision) clientAppliedWorldRevision = batch.ToWorldRevision;
        SendCatchUpApplied(batch);
        return true;
    }

    private void ApplyCatchUpEntry(byte kind, byte[] payload)
    {
        switch (kind)
        {
            case CatchUpEntryKind.EntityDelta:
            {
                var delta = ReplicationProtocolCodec.DecodeEntityDelta(payload);
                replication.Apply(delta.Entities, false);
                replication.ApplyDespawns(delta.Despawns);
                break;
            }
            case CatchUpEntryKind.InventoryDelta:
            {
                var inventory = ReplicationProtocolCodec.DecodeInventoryState(payload);
                replication.Apply(inventory);
                break;
            }
            case CatchUpEntryKind.Spawn:
                RuntimeEntities.HandleSpawn(ReplicationProtocolCodec.DecodeRuntimeEntitySpawn(payload));
                break;
            case CatchUpEntryKind.Despawn:
                RuntimeEntities.HandleDespawn(ReplicationProtocolCodec.DecodeRuntimeEntityDespawn(payload));
                break;
            case CatchUpEntryKind.WorldEvent:
                ClientApplyWorldEventFired(ReplicationProtocolCodec.DecodeWorldEventFired(payload));
                break;
            case CatchUpEntryKind.Flag:
                // Flag payload 为 FlagBoolChanged 的 wire（FlagInt 走事件通道，后续补齐）。
                ClientApplyFlag(ReplicationProtocolCodec.DecodeFlagBoolChanged(payload));
                break;
        }
    }

    private void SendCatchUpApplied(SnapshotCatchUpBatch batch)
    {
        if (clientSession == null) return;
        var applied = new SnapshotCatchUpApplied(batch.SnapshotId, batch.WorldEpoch, clientAppliedWorldRevision, 0, 1);
        clientSession.Send(ProtocolMessageType.SnapshotCatchUpApplied, SnapshotCatchUpCodec.EncodeApplied(applied));
        log?.LogInfo($"[CATCHUP] client ACK snapshot={batch.SnapshotId} appliedRev={clientAppliedWorldRevision}");
    }

    private void SendStrategyResync(Guid snapshotId, long expectedRevision, string reason)
    {
        if (clientSession == null) return;
        var request = new SnapshotResyncRequest(snapshotId, clientCatchUpEpoch, expectedRevision, reason);
        clientSession.Send(ProtocolMessageType.SnapshotResyncRequest, SnapshotCatchUpCodec.EncodeResync(request));
        log?.LogWarning($"[RESYNC] 请求重新快照：snapshot={snapshotId} expectedRev={expectedRevision} reason={reason}（客户端将失败并需要重连）");
        FailClient("RESYNC_REQUIRED", new InvalidOperationException("catch-up resync: " + reason));
    }
}
