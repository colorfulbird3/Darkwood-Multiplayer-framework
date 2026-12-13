using System;
using System.Collections.Generic;
using System.IO;

namespace DarkwoodMultiplayerFramework.Core;

/// <summary>Story changes after the save was serialized and before the first snapshot watermark.</summary>
public sealed class SaveJoinWindow
{
    private readonly Guid transfer;
    private readonly int epoch;
    private readonly double started;
    private readonly List<(JoinCatchUpBuffer.EntryKind kind, byte[] data)> records = new();
    private long bytes;
    private bool installed, consumed;

    public SaveJoinWindow(Guid transfer, int epoch, double now)
    {
        if (transfer == Guid.Empty || epoch <= 0) throw new ArgumentException("Invalid save join identity");
        this.transfer = transfer;
        this.epoch = epoch;
        started = now;
    }

    public bool Expired(double now) => now - started >= JoinCatchUpBuffer.DefaultTimeoutSeconds;
    public void Acknowledge(Guid id)
    {
        if (id != transfer || consumed) throw new InvalidDataException("Unexpected save acknowledgement");
        installed = true;
    }

    public static bool IsStory(JoinCatchUpBuffer.EntryKind kind)
        => kind == JoinCatchUpBuffer.EntryKind.WorldEvent || kind == JoinCatchUpBuffer.EntryKind.Flag ||
           kind == JoinCatchUpBuffer.EntryKind.FlagInt;

    public bool Append(JoinCatchUpBuffer.EntryKind kind, byte[] payload, double now)
    {
        if (!IsStory(kind)) throw new ArgumentException("Only story events belong to the save window");
        if (consumed || Expired(now) || payload.Length == 0 || payload.Length > 64 * 1024 ||
            records.Count >= JoinCatchUpBuffer.DefaultMaxOrderedEntries || bytes + payload.Length > JoinCatchUpBuffer.DefaultMaxBytes)
        {
            consumed = true;
            return false;
        }
        records.Add((kind, (byte[])payload.Clone()));
        bytes += payload.Length;
        return true;
    }

    public int Replay(int generation, double now, Action<JoinCatchUpBuffer.EntryKind, byte[]> emit)
    {
        if (consumed || !installed || Expired(now) || epoch != generation)
            throw new InvalidDataException("Save is incomplete, expired or belongs to another world");
        consumed = true;
        foreach (var record in records) emit(record.kind, record.data);
        return records.Count;
    }
}
