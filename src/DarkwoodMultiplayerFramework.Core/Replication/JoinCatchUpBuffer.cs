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
        FlagInt = 7,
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
        Release(peerId);
        var context = new Context
        {
            PeerId = peerId,
            SnapshotId = snapshotId,
            SessionId = sessionId,
            WorldEpoch = worldEpoch,
            RegistryGeneration = registryGeneration,
            BaseServerTick = baseServerTick,
            BaseWorldRevision = baseWorldRevision,
            LastAckedRevision = baseWorldRevision,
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
        if (revision <= context.LastAckedRevision) return false;
        if (context.Ordered.Count >= maxOrderedEntries || context.BufferedBytes + (payload?.Length ?? 0) > maxBytes)
        {
            MarkOverflow(context, "ordered buffer over capacity", kind);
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
        if (revision <= context.LastAckedRevision) return false;
        if (entityKey == null) entityKey = string.Empty;
        context.Coalesced.TryGetValue(entityKey, out var existing);
        if (existing != null && revision <= existing.Revision) return false;
        var oldSize = existing?.Payload.Length ?? 0;
        if ((existing == null && context.Coalesced.Count >= maxCoalescedEntries)
            || context.BufferedBytes - oldSize + (payload?.Length ?? 0) > maxBytes)
        {
            MarkOverflow(context, "coalesced buffer over capacity", kind);
            return false;
        }
        if (existing != null) context.CoalescedOverwrites++;
        context.BufferedBytes -= oldSize;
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

    /// <summary>先合并两条通道再分页，避免高水位 ACK 跳过另一通道尚未发送的记录。</summary>
    public bool TryBuildBatchDetailed(int peerId, int maxEntries, out List<Outgoing> entries, out long toRevision,
        int byteBudget = int.MaxValue, int entryOverhead = 0, int maxPayload = int.MaxValue)
    {
        entries = new List<Outgoing>();
        toRevision = 0;
        if (!contexts.TryGetValue(peerId, out var context) || context.Released || context.NeedsResnapshot) return false;
        var pending = new List<Outgoing>(context.Ordered.Count + context.Coalesced.Count);
        foreach (var r in context.Ordered) pending.Add(new Outgoing(r.Kind, r.Revision, r.EventId, r.Payload));
        foreach (var r in context.Coalesced.Values) pending.Add(new Outgoing(r.Kind, r.Revision, 0, r.Payload));
        pending.Sort((a, b) => a.Revision.CompareTo(b.Revision));
        foreach (var entry in pending)
        {
            if (entries.Count >= Math.Max(1, maxEntries)) break;
            if (entry.Payload.Length > maxPayload || entry.Payload.Length > byteBudget - entryOverhead)
            {
                if (entries.Count == 0) MarkOverflow(context, "entry exceeds batch capacity", entry.Kind);
                break;
            }
            entries.Add(entry);
            toRevision = entry.Revision;
            byteBudget -= entryOverhead + entry.Payload.Length;
        }
        if (entries.Count == 0) return false;
        context.SentBatches++;
        context.LastSentRevision = toRevision;
        return true;
    }

    /// <summary>兼容旧签名（不含 Revision）——内部转发到 Detailed。</summary>
    public bool TryBuildBatch(int peerId, int maxEntries, out List<KeyValuePair<EntryKind, byte[]>> entries, out long toRevision)
    {
        entries = new List<KeyValuePair<EntryKind, byte[]>>();
        if (!TryBuildBatchDetailed(peerId, maxEntries, out var detailed, out toRevision)) return false;
        foreach (var entry in detailed) entries.Add(new KeyValuePair<EntryKind, byte[]>(entry.Kind, entry.Payload));
        return entries.Count > 0;
    }

    /// <summary>只消费已确认前缀。在途期间新写入的同键高版本必须保留。</summary>
    public bool Ack(int peerId, long appliedRevision)
    {
        if (!contexts.TryGetValue(peerId, out var context) || context.Released || context.NeedsResnapshot
            || appliedRevision < context.LastAckedRevision || appliedRevision != context.LastSentRevision) return false;
        context.Ordered.RemoveAll(record =>
        {
            if (record.Revision > appliedRevision) return false;
            context.BufferedBytes -= record.Payload.Length;
            return true;
        });
        foreach (var key in new List<string>(context.Coalesced.Keys))
        {
            var record = context.Coalesced[key];
            if (record.Revision > appliedRevision) continue;
            context.BufferedBytes -= record.Payload.Length;
            context.Coalesced.Remove(key);
        }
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
            if (pair.Value.NeedsResnapshot) { expired.Add(pair.Key); continue; }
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
