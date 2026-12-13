using System;
using System.Collections.Generic;

namespace DarkwoodMultiplayerFramework.Core;

public static class ContainerCommitBatch
{
    // Check every base before the first mutation. Include the throwing operation in rollback,
    // because Unity may throw after updating only part of its slots.
    public static bool TryApply(IReadOnlyList<(EntityId id, uint expected, uint current)> bases,
        Action<int> apply, Action<int> restore, Action commitOwner)
    {
        var seen = new HashSet<EntityId>();
        if (bases.Count == 0) return false;
        foreach (var entry in bases)
            if (!seen.Add(entry.id) || entry.current == 0 || entry.current == uint.MaxValue ||
                !ContainerRevisionGate.TryAdvance((ulong)entry.expected + 1, entry.current, out _)) return false;
        var index = 0;
        try
        {
            for (; index < bases.Count; index++) apply(index);
            commitOwner();
            return true;
        }
        catch (Exception error)
        {
            var failures = new List<Exception> { error };
            for (var i = Math.Min(index,bases.Count-1); i >= 0; i--)
            {
                try { restore(i); }
                catch (Exception rollback) { failures.Add(rollback); }
            }
            throw new AggregateException("Container commit aborted",failures);
        }
    }
}
