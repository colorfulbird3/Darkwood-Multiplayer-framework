using System;
using System.IO;
using System.Text;

namespace DarkwoodMultiplayerFramework.Protocol;

public enum InstanceOp : byte { Vote = 1, Waiting, Enter, Reset, Loaded, Restored }

/// <summary>The transport supplies voter identity. Only the host can release a round.</summary>
public readonly struct InstanceMessage
{
    public readonly InstanceOp Op;
    public readonly int Epoch, Round, Count, Total;
    public readonly string Entrance, Destination;
    public InstanceMessage(InstanceOp op, int epoch, int round, string entrance, string destination, int count = 0, int total = 0)
    {
        Op = op; Epoch = epoch; Round = round; Entrance = entrance; Destination = destination; Count = count; Total = total;
    }

    private static bool ValidName(string value)
    {
        if (value == null || value.Length > 128) return false;
        foreach (var c in value)
            if (c != '_' && c != '-' && c != ':' && !(c >= 'a' && c <= 'z') &&
                !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9')) return false;
        return true;
    }

    private void Validate()
    {
        if (Epoch <= 0 || Round <= 0 || !ValidName(Entrance) || !ValidName(Destination) ||
            Op < InstanceOp.Vote || Op > InstanceOp.Restored || Count < 0 || Total < Count || Total > 256 ||
            (Op == InstanceOp.Reset ? Entrance.Length != 0 || Destination.Length != 0 : Entrance.Length == 0) ||
            (Op == InstanceOp.Vote || Op == InstanceOp.Reset || Op == InstanceOp.Loaded || Op == InstanceOp.Restored ? Total != 0 : Count <= 0 || Total < 2) ||
            (Op == InstanceOp.Restored && (Entrance != "restored" || Destination.Length != 0)) ||
            (Op == InstanceOp.Loaded && (Entrance != "loaded" || Destination.Length == 0)) ||
            (Op == InstanceOp.Enter && (Count != Total || Destination.Length == 0)))
            throw new InvalidDataException("Invalid instance message");
    }

    public byte[] Encode()
    {
        Validate();
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream, Encoding.UTF8);
        w.Write((byte)Op); w.Write(Epoch); w.Write(Round); w.Write(Count); w.Write(Total);
        w.Write(Entrance); w.Write(Destination);
        return stream.ToArray();
    }

    public static InstanceMessage Decode(byte[] data)
    {
        if (data == null || data.Length < 19 || data.Length > 280) throw new InvalidDataException("Instance message size");
        using var stream = new MemoryStream(data);
        using var r = new BinaryReader(stream, Encoding.UTF8);
        var op = (InstanceOp)r.ReadByte();
        var epoch = r.ReadInt32(); var round = r.ReadInt32(); var count = r.ReadInt32(); var total = r.ReadInt32();
        var message = new InstanceMessage(op, epoch, round, r.ReadString(), r.ReadString(), count, total);
        if (stream.Position != stream.Length) throw new InvalidDataException("Instance trailing data");
        message.Validate();
        return message;
    }
}
