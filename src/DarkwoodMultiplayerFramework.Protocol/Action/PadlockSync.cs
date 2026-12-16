using System;
using System.Text;

namespace DarkwoodMultiplayerFramework.Protocol;

/// <summary>Only the presence and locked state travel in Item/Door snapshots.
/// A solve request carries the submitted digits, never the host's solution.</summary>
public static class PadlockSync
{
    private const byte Present = 1 << 6;
    private const byte Locked = 1 << 7;
    private const int Digits = 4;

    public static byte WithLock(byte flags, bool locked) =>
        (byte)((flags & ~(Present | Locked)) | Present | (locked ? Locked : 0));

    public static bool TryRead(byte flags, out bool locked)
    {
        locked = (flags & Locked) != 0;
        return (flags & Present) != 0;
    }

    public static byte[] Encode(string entered)
    {
        if (entered == null || entered.Length != Digits) return Array.Empty<byte>();
        foreach (var digit in entered)
            if (digit < '0' || digit > '9') return Array.Empty<byte>();
        return Encoding.ASCII.GetBytes(entered);
    }

    public static bool Matches(string combination, byte[] submitted)
    {
        if (combination == null || combination.Length != Digits || submitted == null || submitted.Length != Digits)
            return false;
        for (var i = 0; i < Digits; i++)
            if (submitted[i] < '0' || submitted[i] > '9' || submitted[i] != combination[i]) return false;
        return true;
    }
}
