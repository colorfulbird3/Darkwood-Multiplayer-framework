using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DarkwoodMultiplayerFramework.Network;

public sealed class RoomLobby
{
    public sealed class Member
    {
        public readonly int Id;
        public readonly string Name;
        public bool Ready { get; internal set; }
        internal bool Entered;
        internal Member(int id, string name, bool ready)
        {
            Id = id;
            Name = name;
            Ready = ready;
        }
    }

    private readonly List<Member> members = new();
    public IReadOnlyList<Member> Members => members;
    public int Capacity { get; }
    public bool Started { get; private set; }
    public bool CanStart => !Started && members.All(m => m.Ready);

    // Friends may join before a save exists. During world transitions wait for a stable registry.
    public bool CanAcceptSteamJoin(bool worldReady) =>
        members.Count < Capacity && (!Started || worldReady);

    public RoomLobby(int capacity, string host)
    {
        if (capacity < 1 || capacity > 8) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        members.Add(new Member(0, Display(host), true));
    }

    private static string Display(string name)
    {
        var value = new string((name ?? "").Where(c => !char.IsControl(c) && c != '<' && c != '>').Take(32).ToArray()).Trim();
        if (value.Length > 0 && char.IsHighSurrogate(value[value.Length - 1])) value = value.Substring(0, value.Length - 1);
        return value.Length == 0 ? "Player" : value;
    }

    public bool Join(int id, string name)
    {
        if (id <= 0 || members.Count >= Capacity || members.Any(m => m.Id == id)) return false;
        members.Add(new Member(id, Display(name), false));
        return true;
    }
    public bool Leave(int id) => id > 0 && members.RemoveAll(m => m.Id == id) != 0;
    public bool SetReady(int id, byte[] payload)
    {
        if (id <= 0 || payload.Length != 1 || payload[0] > 1) return false;
        var m = members.Find(x => x.Id == id);
        if (m == null || m.Entered || m.Ready == (payload[0] == 1) || (Started && m.Ready)) return false;
        m.Ready = payload[0] == 1;
        return true;
    }
    public bool Start()
    {
        if (!CanStart) return false;
        return Started = true;
    }
    public bool Admitted(int id) => members.Exists(m => m.Id == id && m.Entered);
    public bool Enter(int id, bool worldReady)
    {
        if (!Started || !worldReady || id <= 0) return false;
        var m = members.Find(x => x.Id == id);
        if (m == null || !m.Ready || m.Entered) return false;
        return m.Entered = true;
    }

    public byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write((byte)Capacity);
        w.Write(Started);
        w.Write((byte)members.Count);
        foreach (var m in members) { w.Write(m.Id); w.Write(m.Name); w.Write(m.Ready); }
        return stream.ToArray();
    }

    public static RoomLobby Decode(byte[] payload, int localId)
    {
        if (payload.Length > 1200 || localId <= 0) throw new InvalidDataException();
        using var stream = new MemoryStream(payload);
        using var r = new BinaryReader(stream, new UTF8Encoding(false, true));
        var cap = r.ReadByte();
        var state = r.ReadByte();
        var count = r.ReadByte();
        if (state > 1 || count < 2 || count > cap || cap > 8 || r.ReadInt32() != 0) throw new InvalidDataException();
        var room = new RoomLobby(cap, r.ReadString()) { Started = state == 1 };
        if (r.ReadByte() != 1) throw new InvalidDataException();
        for (int i = 1; i < count; i++)
        {
            if (!room.Join(r.ReadInt32(), r.ReadString())) throw new InvalidDataException();
            var ready = r.ReadByte();
            if (ready > 1) throw new InvalidDataException();
            room.members[i].Ready = ready == 1;
        }
        if (stream.Position != stream.Length || !room.members.Exists(m => m.Id == localId)) throw new InvalidDataException();
        return room;
    }
}
