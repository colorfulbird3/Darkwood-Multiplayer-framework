using System;
using System.Collections.Generic;

namespace DarkwoodMultiplayerFramework.Core;

/// <summary>One vote per live player at a single entrance. The host must also interact.</summary>
public sealed class InstanceEntry
{
    private readonly HashSet<int> votes = new();
    public string Entrance { get; private set; } = "";
    public string Destination { get; private set; } = "";
    public int Round { get; private set; } = 1;
    public int Count => votes.Count;
    public bool Waiting => Count != 0;
    public bool HasVote(int player) => votes.Contains(player);

    public static string StoryStart(string preset) => preset switch
    {
        "dream_doctor_01" or "dream_doctor_02" => "dream_doctor_01",
        "dream_oneChance_01_2" => preset,
        _ => ""
    };

    public static bool IsStoryDream(string entrance, string destination) =>
        StoryStart(destination).Length != 0 &&
        (entrance == "movie:" + destination || entrance == "dream:" + destination);

    public bool Vote(int round, int player, string entrance, string destination)
    {
        if (round != Round || player < 0 || string.IsNullOrWhiteSpace(entrance)) return false;
        // One-shot events can reach the same preset through either vanilla callback.
        if (Waiting && Destination == destination && IsStoryDream(Entrance, destination) &&
            IsStoryDream(entrance, destination)) entrance = Entrance;
        if (Waiting && Entrance != entrance)
        {
            // An oven may have been opened for cooking only. Never carry its
            // confirmations into a different, actionable entrance.
            if (Destination.Length != 0 || destination.Length == 0 ||
                !Entrance.StartsWith("stove:", StringComparison.Ordinal)) return false;
            votes.Clear();
        }
        if (destination.Length != 0 && Destination.Length != 0 && Destination != destination) return false;
        Entrance = entrance;
        bool added = votes.Add(player);
        // Cooking alone never consumes a level or starts a random dream.
        if (Destination.Length == 0 && destination.Length != 0)
        {
            Destination = destination;
            return true;
        }
        return added;
    }

    public bool CanEnter(ICollection<int> guests) => CanEnter(guests, guests.Count);

    // A completed handshake counts even while that guest is loading the save.
    // Only peers that have finished catch-up may actually submit votes.
    public bool CanEnter(ICollection<int> guests, int connectedGuests)
    {
        if (guests.Count != connectedGuests) return false;
        if (guests.Count == 0 || !votes.Contains(0) || Destination.Length == 0 || Count != guests.Count + 1) return false;
        foreach (var guest in guests)
            if (guest <= 0 || !votes.Contains(guest)) return false;
        return true;
    }

    public void Clear()
    {
        votes.Clear();
        Entrance = Destination = "";
        Round = Round == int.MaxValue ? 1 : Round + 1;
    }
}

/// <summary>An earned level is spent by the game before party confirmation.
/// Keep its destination across a cancelled vote for the current session.</summary>
public sealed class PendingStoveDream
{
    private string stove = "";
    private string target = "";

    public void Remember(string entrance, string destination)
    {
        if (!entrance.StartsWith("stove:", StringComparison.Ordinal) || destination.Length == 0) return;
        stove = entrance;
        target = destination;
    }

    public string Retry(string entrance) => entrance == stove ? target : "";

    public void Entered(string entrance, string destination)
    {
        if (entrance == stove && (target == "random" || target == destination)) Clear();
    }

    public void Clear() => stove = target = "";
}

public sealed class StoryAttempt
{
    private readonly HashSet<int> passed = new();
    public bool Failed { get; private set; }
    public bool Active => Failed || passed.Count != 0;
    public void Report(int peer, bool failed)
    {
        if (failed) Failed = true;
        else passed.Add(peer);
    }
    public void Remove(int peer) => passed.Remove(peer);
    public bool CanResolve(IEnumerable<int> guests)
    {
        if (Failed) return true;
        if (!passed.Contains(0)) return false;
        foreach (var id in guests) if (!passed.Contains(id)) return false;
        return true;
    }
    public void Reset() { Failed = false; passed.Clear(); }
}
