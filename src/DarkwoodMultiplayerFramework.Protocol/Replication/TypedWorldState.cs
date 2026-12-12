using System;
using System.Collections.Generic;
using System.IO;

namespace DarkwoodMultiplayerFramework.Protocol;

// Schema IDs are shared by the runtime registry and the snapshot validator.
public static class TypedWorldState
{
    public const ushort Character = 1, Door = 2, Window = 3, Item = 4, BearTrap = 5, Generator = 7, Light = 8;
    private static readonly int[] Sizes = { 0, 18, 17, 9, 13, 7, 0, 6, 7 };

    public static void ValidateBundle(EntityStatePayload[] payloads, IEnumerable<ushort> required)
    {
        var missing = new HashSet<ushort>(required);
        foreach (var payload in payloads)
        {
            if (!missing.Remove(payload.Schema)) throw new InvalidDataException($"Unexpected or duplicate schema {payload.Schema}");
            Validate(payload.Schema, payload.Data);
        }
        if (missing.Count != 0) throw new InvalidDataException("Missing typed state " + string.Join(",", missing));
    }

    public static void Validate(ushort schema, byte[] data)
    {
        if (schema >= Sizes.Length || Sizes[schema] == 0 || data == null || data.Length != Sizes[schema])
            throw new InvalidDataException($"Invalid typed state length or schema {schema}");
        bool invalid;
        switch (schema)
        {
            case Character:
                var mode = BitConverter.ToInt32(data, 0);
                invalid = mode < 0 || mode > 800 || mode % 100 != 0 || data[5] > 31 ||
                    BadFloat(data, 6) || BadFloat(data, 10) || BadFloat(data, 14);
                break;
            case Door: invalid = data[0] > 63 || BadFloat(data, 13); break;
            case Window: invalid = data[0] > 7; break;
            case Item: invalid = (data[0] | data[1] | data[2] | data[3] | data[12]) > 1; break;
            case BearTrap: invalid = (data[0] | data[1] | data[6]) > 1; break;
            default: invalid = (data[0] | data[5]) > 1 || (schema == Light && data[6] > 1) || BadFloat(data, 1); break;
        }
        if (invalid) throw new InvalidDataException($"Invalid typed state fields for schema {schema}");
    }

    private static bool BadFloat(byte[] data, int offset)
    {
        var value = BitConverter.ToSingle(data, offset);
        return float.IsNaN(value) || float.IsInfinity(value);
    }

    private static byte[] Write(ushort schema, Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream(Sizes[schema]);
        using var writer = new BinaryWriter(stream);
        write(writer);
        var data = stream.ToArray();
        Validate(schema, data);
        return data;
    }

    public static byte[] EncodeDoor(byte flags, int health, int barricadeHealth, int barricadeState, float rotation)
        => Write(Door, w => { w.Write(flags); w.Write(health); w.Write(barricadeHealth); w.Write(barricadeState); w.Write(rotation); });
    public static byte[] EncodeWindow(byte flags, int health, int state)
        => Write(Window, w => { w.Write(flags); w.Write(health); w.Write(state); });
    public static byte[] EncodeCharacter(int mode, ushort detection, float x, float y, float z)
        => Write(Character, w => { w.Write(mode); w.Write(detection); w.Write(x); w.Write(y); w.Write(z); });

    public static (int mode, ushort flags, float x, float y, float z) ReadCharacter(byte[] data)
    {
        Validate(Character, data);
        using var r = new BinaryReader(new MemoryStream(data));
        return (r.ReadInt32(), r.ReadUInt16(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }

    public static (byte flags, int health, int barricadeHealth, int state, float rotation) ReadDoor(byte[] data)
    {
        Validate(Door, data);
        using var r = new BinaryReader(new MemoryStream(data));
        return (r.ReadByte(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadSingle());
    }

    public static (byte flags, int health, int state) ReadWindow(byte[] data)
    {
        Validate(Window, data);
        using var r = new BinaryReader(new MemoryStream(data));
        return (r.ReadByte(), r.ReadInt32(), r.ReadInt32());
    }

    public static (bool destroyed, bool on, bool powered, bool searched, int health, int amount, bool enabled) ReadItem(byte[] data)
    {
        Validate(Item, data);
        using var r = new BinaryReader(new MemoryStream(data));
        return (r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean());
    }

    public static (bool armed, bool destroyed, int health, bool triggered) ReadTrap(byte[] data)
    {
        Validate(BearTrap, data);
        using var r = new BinaryReader(new MemoryStream(data));
        return (r.ReadBoolean(), r.ReadBoolean(), r.ReadInt32(), r.ReadBoolean());
    }
}
