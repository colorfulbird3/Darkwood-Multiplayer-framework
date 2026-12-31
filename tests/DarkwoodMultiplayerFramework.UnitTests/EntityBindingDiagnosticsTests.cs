using System;
using DarkwoodMultiplayerFramework.Protocol;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

/// <summary>Phase 4A：EntityBindingDiagnostics 统计（先数据后改规则）。</summary>
public class EntityBindingDiagnosticsTests
{
    private static EntityBindingEntryWire Entry(byte kind, long uid, string type, string path, string name, float x = 0, float y = 0, float z = 0)
        => new EntityBindingEntryWire(1UL, kind, type, uid, path, name, x, y, z);

    private static LocalEntityCandidate Candidate(byte kind, long uid, string type, string path, string name, float x = 0, float y = 0, float z = 0)
        => new LocalEntityCandidate(kind, type, uid, path, name, x, y, z);

    [Fact]
    public void SiblingContainersDoNotShareAFallback()
    {
        const string name = "desc_sub_baba_shed_roof";
        var a = Entry(EntityKindWire.Inventory, 25121, "Inventory", ".|inventory:0", name);
        var b = Entry(EntityKindWire.Inventory, 25121, "Inventory", ".|inventory:1", name);
        var x = Candidate(EntityKindWire.Inventory, 25121, "Inventory", ".|inventory:0", name);
        var y = Candidate(EntityKindWire.Inventory, 25121, "Inventory", ".|inventory:1", name);
        var matcher = new EntityBindingMatcher();
        Assert.Equal(2, matcher.Match(new[]{a,b}, new[]{y,x}).Bound);
        Assert.Equal(0, matcher.Match(new[]{a}, new[]{y}).Bound);
        Assert.Equal(0, matcher.Match(new[]{b}, new[]{x}).Bound);
    }

    [Fact]
    public void DuplicateUidTypeGroups_Detected()
    {
        var entries = new[]
        {
            Entry(EntityKindWire.Item, 688, "Item", ".", "Deadbody_1"),
            Entry(EntityKindWire.Item, 688, "Item", ".", "Deadbody_1"),
        };
        var candidates = new[]
        {
            Candidate(EntityKindWire.Item, 688, "Item", ".", "Deadbody_1"),
            Candidate(EntityKindWire.Item, 688, "Item", ".", "Deadbody_1"),
        };
        var outcome = new EntityBindingMatcher().Match(entries, candidates);

        Assert.Equal(2, outcome.Diagnostics.Entries);
        Assert.Equal(2, outcome.Diagnostics.Candidates);
        Assert.Equal(2, outcome.Diagnostics.EntriesWithUid);
        Assert.Equal(2, outcome.Diagnostics.CandidatesWithUid);
        Assert.Single(outcome.Diagnostics.DuplicateUidTypeGroups);
        Assert.Equal(2, outcome.Diagnostics.DuplicateUidTypeGroups["4|688|Item"]);
        // 两条目在 A 阶段各看到两个同 uid/type/path 候选 → 全部 ambiguous（现状，诊断会暴露它）
        Assert.Equal(2, outcome.Ambiguous.Count);
        Assert.Equal(2, outcome.Diagnostics.AmbiguousByKind[EntityKindWire.Item]);
        Assert.Equal(0, outcome.Bound);
    }

    [Fact]
    public void UniqueUid_MatchesPhaseA()
    {
        var entries = new[] { Entry(EntityKindWire.Door, 42, "Door", "Door_1", "Door_1") };
        var candidates = new[] { Candidate(EntityKindWire.Door, 42, "Door", "Door_1", "Door_1") };
        var outcome = new EntityBindingMatcher().Match(entries, candidates);

        Assert.Equal(1, outcome.Bound);
        Assert.Equal(1, outcome.Diagnostics.BoundA);
        Assert.Equal(0, outcome.Diagnostics.BoundB);
        Assert.Equal(0, outcome.Diagnostics.BoundC);
        Assert.Empty(outcome.Ambiguous);
        Assert.Empty(outcome.Missing);
    }

    [Fact]
    public void PhaseB_UidWithDifferentPathAndNearPosition()
    {
        var entries = new[] { Entry(EntityKindWire.Item, 7, "Item", "old/path", "bottle") };
        var candidates = new[] { Candidate(EntityKindWire.Item, 7, "Item", "new/path", "bottle", 0.5f, 0, 0) };
        var outcome = new EntityBindingMatcher().Match(entries, candidates);

        Assert.Equal(1, outcome.Bound);
        Assert.Equal(1, outcome.Diagnostics.BoundB);
    }

    [Fact]
    public void PhaseC_NoUidMatchedByTypeNamePosition()
    {
        var entries = new[] { Entry(EntityKindWire.Item, 0, "Item", "", "bottle") };
        var candidates = new[] { Candidate(EntityKindWire.Item, 0, "Item", "", "bottle", 0.5f, 0, 0) };
        var outcome = new EntityBindingMatcher().Match(entries, candidates);

        Assert.Equal(1, outcome.Bound);
        Assert.Equal(1, outcome.Diagnostics.BoundC);
        Assert.Equal(1, outcome.Diagnostics.EntriesWithoutUid);
    }

    [Fact]
    public void SameNameNoUid_MultipleCandidates_AreAmbiguous_NotRandomBound()
    {
        var entries = new[] { Entry(EntityKindWire.Character, 0, "Character", "", "Rabbit") };
        var candidates = new[]
        {
            Candidate(EntityKindWire.Character, 0, "Character", "", "Rabbit"),
            Candidate(EntityKindWire.Character, 0, "Character", "", "Rabbit", 0.3f, 0, 0),
        };
        var outcome = new EntityBindingMatcher().Match(entries, candidates);

        Assert.Equal(0, outcome.Bound);
        Assert.Single(outcome.Ambiguous);
        Assert.Equal(1, outcome.Diagnostics.AmbiguousByKind[EntityKindWire.Character]);
        Assert.Single(outcome.Diagnostics.DuplicateNameTypeGroups);
    }

    [Fact]
    public void Unbound_RecordedByKind()
    {
        var entries = new[] { Entry(EntityKindWire.Character, 99, "Character", "", "Zombie") };
        var candidates = Array.Empty<LocalEntityCandidate>();
        var outcome = new EntityBindingMatcher().Match(entries, candidates);

        Assert.Single(outcome.Missing);
        Assert.Equal(1, outcome.Diagnostics.UnboundByKind[EntityKindWire.Character]);
    }

    [Fact]
    public void OldCandidateConstructor_KindIsZero()
    {
        var legacy = new LocalEntityCandidate("Item", 0, "", "x", 0, 0, 0);
        Assert.Equal(0, legacy.Kind);
    }
}
