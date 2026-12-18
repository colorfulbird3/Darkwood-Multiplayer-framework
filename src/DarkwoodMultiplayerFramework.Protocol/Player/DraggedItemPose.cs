using System;
using System.IO;

namespace DarkwoodMultiplayerFramework.Protocol;

/// <summary>Result of native furniture physics. Only the horizontal plane is writable by a guest.</summary>
public readonly struct DraggedItemPose
{
    public ulong Entity { get; }
    public bool Persistent { get; }
    public float X { get; }
    public float Z { get; }
    public float Yaw { get; }
    public bool Released { get; }

    public DraggedItemPose(ulong entity, bool persistent, float x, float z, float yaw, bool released)
    {
        Entity = entity;
        Persistent = persistent;
        X = x;
        Z = z;
        Yaw = yaw;
        Released = released;
    }

    // The native reach check is 50 units to the surface. Allow for a furniture
    // pivot outside that radius, but never pull a distant item across the map.
    public bool InReach(float playerX, float playerZ, float previousX, float previousZ)
        => Near(X - playerX, Z - playerZ) && Near(X - previousX, Z - previousZ);

    private static bool Near(float dx, float dz) => dx * dx + dz * dz <= 160f * 160f;

    private void Validate()
    {
        if (Entity == 0 || !(Math.Abs(X) <= 1000000f && Math.Abs(Z) <= 1000000f && Yaw >= 0 && Yaw <= 360))
            throw new InvalidDataException("Invalid dragged item pose");
    }

    internal static void Write(BinaryWriter w, DraggedItemPose? drag)
    {
        if (!drag.HasValue) { w.Write((byte)0); return; }
        var value = drag.Value;
        value.Validate();
        w.Write(value.Released ? (byte)2 : (byte)1);
        w.Write(value.Entity);
        w.Write(value.Persistent);
        w.Write(value.X);
        w.Write(value.Z);
        w.Write(value.Yaw);
    }

    internal static DraggedItemPose? Read(BinaryReader r)
    {
        var phase = r.ReadByte();
        if (phase == 0) return null;
        if (phase > 2) throw new InvalidDataException("Unknown drag phase");
        var id = r.ReadUInt64();
        var persistent = r.ReadByte();
        if (persistent > 1) throw new InvalidDataException("Invalid drag identity");
        var pose = new DraggedItemPose(id, persistent == 1, r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), phase == 2);
        pose.Validate();
        return pose;
    }
}
