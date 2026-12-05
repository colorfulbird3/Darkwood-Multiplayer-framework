using System;
using System.Collections.Generic;

namespace DarkwoodMultiplayerFramework.Core;

/// <summary>
/// Phase 4B：加入追赶缓冲区（纯逻辑，可单测）。每个正在加入的 Peer 一个独立 Context：
/// - Ordered：必须保持顺序的权威变化（Spawn/Despawn/剧情事件/Flag）——按 Revision 单调记录，不合并；
/// - Coalesced：可合并状态（同一 EntityId 的 EntityDelta / InventoryDelta / 共享状态对象）——按 EntityKey 合并到最新，
///   但保留覆盖水位线（Revision），证明已覆盖。
/// 容量/字节/超时任一超限 → 标记 NeedsResnapshot（禁止静默丢弃）；ACK 后由 Release 清理；
/// 断线/重连必须创建新 Context（不得复用旧 SnapshotId）。
/// </summary>
public sealed class JoinCatchUpBuffer
{
    public const int DefaultMaxOrderedEntries = 4096;
    public const int DefaultMaxCoalescedEntries = 2048;
    public const long DefaultMaxBytes = 8L * 1024 * 1024;
    public const double DefaultTimeoutSeconds = 300;

    public enum EntryKind : byte
    {
        EntityDelta = 1,
        InventoryDelta = 2,
        Spawn = 3,
        Despawn = 4,
        WorldEvent = 5,
        Flag = 6,
    }

    public sealed class OrderedRecord
    {
        public EntryKind Kind;
        public long Revision;
        public long EventId;
        public byte[] Payload = Array.Empty<byte>();
    }

    public sealed class StateRecord
    {
        public EntryKind Kind;
        public long Revision;
        public byte[] Payload = Array.Empty<byte>();
    }

    public sealed class Context
    {
        public int PeerId;
        public Guid SnapshotId;
        public Guid SessionId;
        public int WorldEpoch;
        public int RegistryGeneration;
        public long BaseServerTick;
        public long BaseWorldRevision;
        public double CreatedAt;
        public double LastRecordAt;
        public bool Released;
        public bool NeedsResnapshot;
        public string ResnapshotReason = string.Empty;
        public readonly List<OrderedRecord> Ordered = new List<OrderedRecord>();
        public readonly Dictionary<string, StateRecord> Coalesced = new Dictionary<string, StateRecord>(StringComparer.Ordinal);
        public readonly List<string> LastEventIds = new List<string>();
        public long TotalOrdered;
        public long TotalCoalesced;
        public long CoalescedOverwrites;
        public long BufferedBytes;
        public int SentBatches;
        public long LastSentRevision;
        public long LastAckedRevision;
    }

    private readonly Dictionary<int, Context> contexts = new Dictionary<int, Context>();
    private readonly int maxOrderedEntries;
    private readonly int maxCoalescedEntries;
    private readonly long maxBytes;
    private readonly double timeoutSeconds;

    public JoinCatchUpBuffer()
        : this(DefaultMaxOrderedEntries, DefaultMaxCoalescedEntries, DefaultMaxBytes, DefaultTimeoutSeconds) { }

    public JoinCatchUpBuffer(double timeoutSeconds)
        : this(DefaultMaxOrderedEntries, DefaultMaxCoalescedEntries, DefaultMaxBytes, timeoutSeconds) { }

    public JoinCatchUpBuffer(int maxOrderedEntries, int maxCoalescedEntries, long maxBytes, double timeoutSeconds)
    {
        this.maxOrderedEntries = Math.Max(16, maxOrderedEntries);
        this.maxCoalescedEntries = Math.Max(16, maxCoalescedEntries);
        this.maxBytes = Math.Max(64 * 1024, maxBytes);
        this.timeoutSeconds = Math.Max(10, timeoutSeconds);
    }

    public int Count => contexts.Count;
    public bool TryGet(int peerId, out Context context) => contexts.TryGetValue(peerId, out context!);

    /// <summary>开始一次加入会话（快照屏障建立后调用）。同一 peer 重复调用会替换旧 Context（重连不得复用）。</summary>
    public Context BeginJoin(int peerId, Guid snapshotId, Guid sessionId, int worldEpoch, int registryGeneration, long baseServerTick, long baseWorldRevision, double now)
    {
        var context = new Context
        {
            PeerId = peerId,
            SnapshotId = snapshotId,
            SessionId = sessionId,
            WorldEpoch = worldEpoch,
            RegistryGeneration = registryGeneration,
            BaseServerTick = baseServerTick,
            BaseWorldRevision = baseWorldRevision,
            CreatedAt = now,
            LastRecordAt = now,
        };
        contexts[peerId] = context;
        return context;
    }

    /// <summary>记录有序权威变化（Spawn/Despawn/事件/Flag）。超出容量 → NeedsResnapshot。</summary>
    public bool RecordOrdered(int peerId, EntryKind kind, long revision, long eventId, byte[] payload, double now)
    {
        if (!contexts.TryGetValue(peerId, out var context) || context.Released) return false;
        if (context.NeedsResnapshot) return false;
        if (context.Ordered.Count >= maxOrderedEntries || context.BufferedBytes + (payload?.Length ?? 0) > maxBytes)
        {
            MarkOverflow(context, "ordered buffer over capacity", kind);
            return false;
        }
        if (revision <= context.BaseWorldRevision)
        {
            // 早于快照基线的有序事件不应进入追赶（已被快照覆盖）。
            return false;
        }
        context.Ordered.Add(new OrderedRecord { Kind = kind, Revision = revision, EventId = eventId, Payload = payload ?? Array.Empty<byte>() });
        context.TotalOrdered++;
        context.BufferedBytes += payload?.Length ?? 0;
        context.LastRecordAt = now;
        if (eventId > 0) context.LastEventIds.Add(revision.ToString("X16") + ":" + eventId.ToString("X16"));
        return true;
    }

    /// <summary>记录可合并状态（同一 EntityKey 只保留最新 Revision；旧修订直接丢弃）。</summary>
    public bool RecordState(int peerId, string entityKey, EntryKind kind, long revision, byte[] payload, double now)
    {
        if (!contexts.TryGetValue(peerId, out var context) || context.Released) return false;
        if (context.NeedsResnapshot) return false;
        if (entityKey == null) entityKey = string.Empty;
        if (context.Coalesced.TryGetValue(entityKey, out var existing))
        {
            if (revision <= existing.Revision) return false; // 过期状态不得覆盖新状态
            context.BufferedBytes -= existing.Payload.Length;
            context.CoalescedOverwrites++;
        }
        else if (context.Coalesced.Count >= maxCoalescedEntries || context.BufferedBytes + (payload?.Length ?? 0) > maxBytes)
        {
            MarkOverflow(context, "coalesced buffer over capacity", kind);
            return false;
        }
        context.Coalesced[entityKey] = new StateRecord { Kind = kind, Revision = revision, Payload = payload ?? Array.Empty<byte>() };
        context.TotalCoalesced++;
        context.BufferedBytes += payload?.Length ?? 0;
        context.LastRecordAt = now;
        return true;
    }

    /// <summary>可发送的追赶条目（含 Revision/EventId，供协议层写 Watermark）。</summary>
    public readonly struct Outgoing
    {
        public Outgoing(EntryKind kind, long revision, long eventId, byte[] payload) { Kind = kind; Revision = revision; EventId = eventId; Payload = payload ?? Array.Empty<byte>(); }
        public EntryKind Kind { get; }
        public long Revision { get; }
        public long EventId { get; }
        public byte[] Payload { get; }
    }

    /// <summary>构建待发送的追赶批次（有序按 Revision 升序 + 可合并按最新）。内容在 Release 前保持不变，可安全重发。</summary>
    public bool TryBuildBatchDetailed(int peerId, int maxEntries, out List<Outgoing> entries, out long toRevision)
    {
        entries = new List<Outgoing>();
        toRevision = 0;
        if (!contexts.TryGetValue(peerId, out var context) || context.Released || context.NeedsResnapshot) return false;
        if (context.Ordered.Count == 0 && context.Coalesced.Count == 0) return false;
        var ordered = new List<OrderedRecord>(context.Ordered);
        ordered.Sort((a, b) => a.Revision.CompareTo(b.Revision));
        foreach (var record in ordered)
        {
            if (entries.Count >= Math.Max(1, maxEntries)) break;
            entries.Add(new Outgoing(record.Kind, record.Revision, record.EventId, record.Payload));
            toRevision = Math.Max(toRevision, record.Revision);
        }
        foreach (var pair in context.Coalesced)
        {
            if (entries.Count >= Math.Max(1, maxEntries)) break;
            entries.Add(new Outgoing(pair.Value.Kind, pair.Value.Revision, 0, pair.Value.Payload));
            toRevision = Math.Max(toRevision, pair.Value.Revision);
        }
        context.SentBatches++;
        context.LastSentRevision = Math.Max(context.LastSentRevision, toRevision);
        return entries.Count > 0;
    }

    /// <summary>兼容旧签名（不含 Revision）——内部转发到 Detailed。</summary>
    public bool TryBuildBatch(int peerId, int maxEntries, out List<KeyValuePair<EntryKind, byte[]>> entries, out long toRevision)
    {
        entries = new List<KeyValuePair<EntryKind, byte[]>>();
        if (!TryBuildBatchDetailed(peerId, maxEntries, out var detailed, out toRevision)) return false;
        foreach (var entry in detailed) entries.Add(new KeyValuePair<EntryKind, byte[]>(entry.Kind, entry.Payload));
        return entries.Count > 0;
    }

    /// <summary>客户端 ACK 后记录已应用修订并释放 Context（释放后不得再记录/重发）。</summary>
    public bool Ack(int peerId, long appliedRevision)
    {
        if (!contexts.TryGetValue(peerId, out var context) || context.Released) return false;
        context.LastAckedRevision = appliedRevision;
        return true;
    }

    public void Release(int peerId)
    {
        if (contexts.TryGetValue(peerId, out var context)) context.Released = true;
        contexts.Remove(peerId);
    }

    /// <summary>清理超时/已释放 Context；超时标记 NeedsResnapshot（供协调器触发重新快照）。</summary>
    public List<int> Prune(double now)
    {
        var expired = new List<int>();
        foreach (var pair in contexts)
        {
            if (pair.Value.Released || now - pair.Value.CreatedAt > timeoutSeconds)
            {
                pair.Value.NeedsResnapshot = true;
                pair.Value.ResnapshotReason = pair.Value.Released ? "released" : "timeout";
                expired.Add(pair.Key);
            }
        }
        return expired;
    }

    private void MarkOverflow(Context context, string reason, EntryKind kind)
    {
        context.NeedsResnapshot = true;
        context.ResnapshotReason = reason + " (kind=" + (byte)kind + ")";
    }

    /// <summary>是否还有 Revision 高于给定值的待发送记录（用于 ACK 后判断是否继续追赶）。</summary>
    public bool HasPendingAbove(int peerId, long revision)
    {
        if (!contexts.TryGetValue(peerId, out var context) || context.Released) return false;
        foreach (var record in context.Ordered) if (record.Revision > revision) return true;
        foreach (var pair in context.Coalesced) if (pair.Value.Revision > revision) return true;
        return false;
    }

    public string Describe(int peerId)
    {
        if (!contexts.TryGetValue(peerId, out var c)) return "no-context";
        return $"peer={c.PeerId} snapshot={c.SnapshotId} epoch={c.WorldEpoch} gen={c.RegistryGeneration} baseRev={c.BaseWorldRevision} ordered={c.Ordered.Count}/{c.TotalOrdered} coalesced={c.Coalesced.Count}/{c.TotalCoalesced} bytes={c.BufferedBytes} overwrites={c.CoalescedOverwrites} batches={c.SentBatches} needsResnapshot={c.NeedsResnapshot}";
    }
}
