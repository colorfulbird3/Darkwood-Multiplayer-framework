using System;
using System.Collections.Generic;
using System.IO;

namespace DarkwoodMultiplayerFramework.Protocol;

/// <summary>Phase 4B：快照水位线（随快照 manifest / catch-up 批次传递）。</summary>
public readonly struct SnapshotWatermark
{
    public SnapshotWatermark(Guid snapshotId, Guid sessionId, int worldEpoch, int registryGeneration, long serverTick, long worldRevision, long lastWorldEventId)
    {
        SnapshotId = snapshotId; SessionId = sessionId; WorldEpoch = worldEpoch; RegistryGeneration = registryGeneration;
        ServerTick = serverTick; WorldRevision = worldRevision; LastWorldEventId = lastWorldEventId;
    }
    public Guid SnapshotId { get; }
    public Guid SessionId { get; }
    public int WorldEpoch { get; }
    public int RegistryGeneration { get; }
    public long ServerTick { get; }
    public long WorldRevision { get; }
    public long LastWorldEventId { get; }
    public string Describe() => $"snapshot={SnapshotId} session={SessionId} epoch={WorldEpoch} gen={RegistryGeneration} tick={ServerTick} rev={WorldRevision} lastEvent={LastWorldEventId}";
}

public static class CatchUpEntryKind
{
    public const byte EntityDelta = 1;
    public const byte InventoryDelta = 2;
    public const byte Spawn = 3;
    public const byte Despawn = 4;
    public const byte WorldEvent = 5;
    public const byte Flag = 6;
}

/// <summary>单条 CatchUp 入口（payload 是对应现有消息的 codec 字节；不携带 Unity 引用/InstanceID）。</summary>
public readonly struct CatchUpEntryWire
{
    public CatchUpEntryWire(byte kind, long revision, long eventId, byte[] payload)
    { Kind = kind; Revision = revision; EventId = eventId; Payload = payload ?? Array.Empty<byte>(); }
    public byte Kind { get; }
    public long Revision { get; }
    public long EventId { get; }
    public byte[] Payload { get; }
}

/// <summary>主机 → 客机：一次追赶批次（有序 + 合并状态混合；按 Revision 升序处理）。</summary>
public readonly struct SnapshotCatchUpBatch
{
    public SnapshotCatchUpBatch(Guid snapshotId, int worldEpoch, long baseWorldRevision, long toWorldRevision, CatchUpEntryWire[] entries)
    { SnapshotId = snapshotId; WorldEpoch = worldEpoch; BaseWorldRevision = baseWorldRevision; ToWorldRevision = toWorldRevision; Entries = entries ?? Array.Empty<CatchUpEntryWire>(); }
    public Guid SnapshotId { get; }
    public int WorldEpoch { get; }
    public long BaseWorldRevision { get; }
    public long ToWorldRevision { get; }
    public CatchUpEntryWire[] Entries { get; }
}

/// <summary>客机 → 主机：追赶紧批次应用完成，携带最终水位。</summary>
public readonly struct SnapshotCatchUpApplied
{
    public SnapshotCatchUpApplied(Guid snapshotId, int worldEpoch, long appliedWorldRevision, long lastWorldEventId, int batchCount)
    { SnapshotId = snapshotId; WorldEpoch = worldEpoch; AppliedWorldRevision = appliedWorldRevision; LastWorldEventId = lastWorldEventId; BatchCount = batchCount; }
    public Guid SnapshotId { get; }
    public int WorldEpoch { get; }
    public long AppliedWorldRevision { get; }
    public long LastWorldEventId { get; }
    public int BatchCount { get; }
}

/// <summary>客机 → 主机：请求重新快照/补发（revision 缺口、批次丢失、epoch 不符）。</summary>
public readonly struct SnapshotResyncRequest
{
    public SnapshotResyncRequest(Guid snapshotId, int worldEpoch, long expectedWorldRevision, string reason)
    { SnapshotId = snapshotId; WorldEpoch = worldEpoch; ExpectedWorldRevision = expectedWorldRevision; Reason = reason ?? string.Empty; }
    public Guid SnapshotId { get; }
    public int WorldEpoch { get; }
    public long ExpectedWorldRevision { get; }
    public string Reason { get; }
}

/// <summary>CatchUp 协议限制（网络与内存边界）。</summary>
public static class CatchUpLimits
{
    public const int MaxEntriesPerBatch = 512;
    public const int MaxPayloadBytes = 64 * 1024;
    public const int MaxBatchBytes = 1024 * 1024;
    public const int MaxBatchCount = 1024;
    public const int MaxReasonLength = 256;
}

/// <summary>Snapshot CatchUp 消息编解码（与现有 ReplicationProtocol 的 Read/Write 风格一致）。</summary>
public static class SnapshotCatchUpCodec
{
    public static byte[] EncodeWatermark(SnapshotWatermark watermark)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(watermark.SnapshotId.ToByteArray());
        writer.Write(watermark.SessionId.ToByteArray());
        writer.Write(watermark.WorldEpoch);
        writer.Write(watermark.RegistryGeneration);
        writer.Write(watermark.ServerTick);
        writer.Write(watermark.WorldRevision);
        writer.Write(watermark.LastWorldEventId);
        return stream.ToArray();
    }

    public static SnapshotWatermark DecodeWatermark(byte[] payload)
    {
        using var reader = new BinaryReader(new MemoryStream(payload ?? Array.Empty<byte>()));
        return new SnapshotWatermark(new Guid(ReadExact(reader, 16)), new Guid(ReadExact(reader, 16)), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
    }

    public static byte[] EncodeBatch(SnapshotCatchUpBatch batch)
    {
        if (batch.Entries.Length > CatchUpLimits.MaxEntriesPerBatch) throw new InvalidDataException("catch-up batch too many entries");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(batch.SnapshotId.ToByteArray());
        writer.Write(batch.WorldEpoch);
        writer.Write(batch.BaseWorldRevision);
        writer.Write(batch.ToWorldRevision);
        writer.Write(batch.Entries.Length);
        foreach (var entry in batch.Entries)
        {
            if (entry.Payload.Length > CatchUpLimits.MaxPayloadBytes) throw new InvalidDataException("catch-up entry payload too large");
            writer.Write(entry.Kind);
            writer.Write(entry.Revision);
            writer.Write(entry.EventId);
            writer.Write(entry.Payload.Length);
            writer.Write(entry.Payload);
        }
        if (stream.Length > CatchUpLimits.MaxBatchBytes) throw new InvalidDataException("catch-up batch too large");
        return stream.ToArray();
    }

    public static SnapshotCatchUpBatch DecodeBatch(byte[] payload)
    {
        using var reader = new BinaryReader(new MemoryStream(payload ?? Array.Empty<byte>()));
        var snapshotId = new Guid(ReadExact(reader, 16));
        var worldEpoch = reader.ReadInt32();
        var baseRevision = reader.ReadInt64();
        var toRevision = reader.ReadInt64();
        var count = reader.ReadInt32();
        if (count < 0 || count > CatchUpLimits.MaxEntriesPerBatch) throw new InvalidDataException("invalid catch-up entry count");
        var entries = new CatchUpEntryWire[count];
        for (var i = 0; i < count; i++)
        {
            var kind = reader.ReadByte();
            var revision = reader.ReadInt64();
            var eventId = reader.ReadInt64();
            var length = reader.ReadInt32();
            if (length < 0 || length > CatchUpLimits.MaxPayloadBytes) throw new InvalidDataException("invalid catch-up entry length");
            entries[i] = new CatchUpEntryWire(kind, revision, eventId, reader.ReadBytes(length));
        }
        return new SnapshotCatchUpBatch(snapshotId, worldEpoch, baseRevision, toRevision, entries);
    }

    public static byte[] EncodeApplied(SnapshotCatchUpApplied applied)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(applied.SnapshotId.ToByteArray());
        writer.Write(applied.WorldEpoch);
        writer.Write(applied.AppliedWorldRevision);
        writer.Write(applied.LastWorldEventId);
        writer.Write(applied.BatchCount);
        return stream.ToArray();
    }

    public static SnapshotCatchUpApplied DecodeApplied(byte[] payload)
    {
        using var reader = new BinaryReader(new MemoryStream(payload ?? Array.Empty<byte>()));
        return new SnapshotCatchUpApplied(new Guid(ReadExact(reader, 16)), reader.ReadInt32(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32());
    }

    public static byte[] EncodeResync(SnapshotResyncRequest request)
    {
        var reason = request.Reason ?? string.Empty;
        if (reason.Length > CatchUpLimits.MaxReasonLength) reason = reason.Substring(0, CatchUpLimits.MaxReasonLength);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(request.SnapshotId.ToByteArray());
        writer.Write(request.WorldEpoch);
        writer.Write(request.ExpectedWorldRevision);
        writer.Write(reason);
        return stream.ToArray();
    }

    public static SnapshotResyncRequest DecodeResync(byte[] payload)
    {
        using var reader = new BinaryReader(new MemoryStream(payload ?? Array.Empty<byte>()));
        return new SnapshotResyncRequest(new Guid(ReadExact(reader, 16)), reader.ReadInt32(), reader.ReadInt64(), reader.ReadString());
    }

    private static byte[] ReadExact(BinaryReader reader, int count)
    {
        var bytes = reader.ReadBytes(count);
        if (bytes.Length != count) throw new EndOfStreamException();
        return bytes;
    }
}
