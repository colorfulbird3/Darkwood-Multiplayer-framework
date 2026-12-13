using System.Collections.Generic;
using System.IO;
using DarkwoodMultiplayerFramework.Protocol;

namespace DarkwoodMultiplayerFramework.Network;

/// <summary>Per-peer reliable stream. Pause can change while waiting for a dream coroutine.</summary>
public sealed class WorldFlowQueue
{
    private readonly Queue<WorldFlow> dreams = new();
    public bool Paused { get; private set; }
    public long Sequence { get; private set; }
    public int Count => dreams.Count;
    public bool Accept(WorldFlow m, int generation, string scene)
    {
        if (m.Epoch != generation || m.Scene != scene) throw new InvalidDataException("Stale world flow");
        if (m.Sequence <= Sequence) return false;
        if (m.Sequence != Sequence + 1) throw new InvalidDataException("World flow gap");
        if (m.Command != DreamCommand.None)
        {
            if (dreams.Count >= 32) throw new InvalidDataException("Dream queue overflow");
            dreams.Enqueue(m);
        }
        Paused = m.Paused;
        Sequence = m.Sequence;
        return true;
    }
    public WorldFlow Peek() => dreams.Peek();
    public void Complete(long sequence)
    {
        if (dreams.Count == 0 || dreams.Peek().Sequence != sequence) throw new InvalidDataException("Dream completion out of order");
        dreams.Dequeue();
    }
    public void Reset() { dreams.Clear(); Paused = false; Sequence = 0; }
}
