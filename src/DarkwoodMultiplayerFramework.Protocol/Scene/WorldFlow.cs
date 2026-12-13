using System;
using System.IO;
using System.Text;

namespace DarkwoodMultiplayerFramework.Protocol;

public enum DreamCommand : byte { None, Enter, Exit }

public readonly struct WorldFlow
{
    public WorldFlow(int epoch, long sequence, string scene, bool paused, DreamCommand command, string preset, string outcome)
    {
        Epoch = epoch; Sequence = sequence; Scene = scene; Paused = paused;
        Command = command; Preset = preset ?? ""; Outcome = outcome ?? "";
    }
    public int Epoch { get; }
    public long Sequence { get; }
    public string Scene { get; }
    public bool Paused { get; }
    public DreamCommand Command { get; }
    public string Preset { get; }
    public string Outcome { get; }
}

public static class WorldFlowCodec
{
    private static readonly UTF8Encoding Encoding = new UTF8Encoding(false,true);
    public static bool IsChapter(string scene) => scene == "chapter1" || scene == "chapter2";

    private static void Validate(WorldFlow m)
    {
        if (!IsChapter(m.Scene) || m.Epoch <= 0 || m.Sequence <= 0 || m.Command > DreamCommand.Exit ||
            (m.Command == DreamCommand.None ? m.Preset.Length != 0 : string.IsNullOrWhiteSpace(m.Preset)) ||
            (m.Command != DreamCommand.Exit && m.Outcome.Length != 0) || m.Preset.IndexOf('\0') >= 0 || m.Outcome.IndexOf('\0') >= 0)
            throw new InvalidDataException("Invalid world flow");
    }

    private static void Write(BinaryWriter writer, string value)
    {
        var bytes = Encoding.GetBytes(value);
        if (bytes.Length > 255) throw new InvalidDataException("Dream identifier too long");
        writer.Write((byte)bytes.Length);
        writer.Write(bytes);
    }
    private static string Read(BinaryReader reader)
    {
        var size = reader.ReadByte();
        var bytes = reader.ReadBytes(size);
        if (bytes.Length != size) throw new EndOfStreamException();
        return Encoding.GetString(bytes);
    }
    public static byte[] Encode(WorldFlow m)
    {
        Validate(m);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(m.Epoch); writer.Write(m.Sequence); Write(writer,m.Scene);
        writer.Write(m.Paused); writer.Write((byte)m.Command); Write(writer,m.Preset); Write(writer,m.Outcome);
        return stream.ToArray();
    }
    public static WorldFlow Decode(byte[] data)
    {
        using var stream = new MemoryStream(data,false);
        using var r = new BinaryReader(stream);
        var epoch = r.ReadInt32(); var sequence = r.ReadInt64(); var scene = Read(r);
        var pause = r.ReadByte();
        var m = new WorldFlow(epoch,sequence,scene,pause == 1,(DreamCommand)r.ReadByte(),Read(r),Read(r));
        if (pause > 1 || stream.Position != stream.Length) throw new InvalidDataException("Malformed world flow");
        Validate(m);
        return m;
    }
}
