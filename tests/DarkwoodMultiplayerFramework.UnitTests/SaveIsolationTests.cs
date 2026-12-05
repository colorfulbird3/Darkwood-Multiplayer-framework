using System;
using DarkwoodMultiplayerFramework.Core;
using Xunit;

namespace DarkwoodMultiplayerFramework.UnitTests;

/// <summary>
/// P0 存档隔离（SaveIsolationPlan）纯逻辑测试：
/// 路径规范化/防穿越、客机写档判定、会话目录隔离、元数据格式。
/// </summary>
public class SaveIsolationTests
{
    [Fact]
    public void SanitizeComponent_RejectsPathTraversalAndSeparators()
    {
        Assert.Equal("unknown", SaveIsolationPlan.SanitizeComponent(".."));
        Assert.Equal("unknown", SaveIsolationPlan.SanitizeComponent("."));
        Assert.Equal("unknown", SaveIsolationPlan.SanitizeComponent(""));
        Assert.Equal("unknown", SaveIsolationPlan.SanitizeComponent(null));
        var slash = SaveIsolationPlan.SanitizeComponent("a/b\\c");
        Assert.DoesNotContain("/", slash);
        Assert.DoesNotContain("\\", slash);
    }

    [Fact]
    public void SanitizeComponent_TrimsDangerousEdgesAndCapsLength()
    {
        Assert.Equal("abc", SaveIsolationPlan.SanitizeComponent("--abc--"));
        var longName = new string('x', 200);
        Assert.Equal(64, SaveIsolationPlan.SanitizeComponent(longName).Length);
    }

    [Fact]
    public void IsWithin_AcceptsChildrenAndRejectsEscapes()
    {
        var root = @"C:\bep\DarkwoodMPClientSaves\Sessions\s1";
        Assert.True(SaveIsolationPlan.IsWithin(root, @"C:\bep\DarkwoodMPClientSaves\Sessions\s1\profile"));
        Assert.False(SaveIsolationPlan.IsWithin(root, @"C:\bep\DarkwoodMPClientSaves\Sessions\s1\..\s2\profile"));
        Assert.False(SaveIsolationPlan.IsWithin(root, @"C:\other\profile"));
        Assert.False(SaveIsolationPlan.IsWithin(root, @"C:\bep\DarkwoodMPClientSaves\Sessions\s10"));
    }

    [Fact]
    public void ShouldBlockClientSave_ClientAlwaysBlocked_HostOnlyInGuardState()
    {
        Assert.True(SaveIsolationPlan.ShouldBlockClientSave(isClient: true, saveGuardActive: false));
        Assert.True(SaveIsolationPlan.ShouldBlockClientSave(isClient: true, saveGuardActive: true));
        Assert.True(SaveIsolationPlan.ShouldBlockClientSave(isClient: false, saveGuardActive: true));
        Assert.False(SaveIsolationPlan.ShouldBlockClientSave(isClient: false, saveGuardActive: false));
    }

    [Fact]
    public void ShouldRedirectClientSaveDirectory_OnlyWhenClientAndSessionReady()
    {
        Assert.True(SaveIsolationPlan.ShouldRedirectClientSaveDirectory(true, @"C:\sessions\s1\profile"));
        Assert.False(SaveIsolationPlan.ShouldRedirectClientSaveDirectory(true, ""));
        Assert.False(SaveIsolationPlan.ShouldRedirectClientSaveDirectory(true, null));
        Assert.False(SaveIsolationPlan.ShouldRedirectClientSaveDirectory(false, @"C:\sessions\s1\profile"));
    }

    [Fact]
    public void SessionAndHostPaths_AreIsolatedPerHostAndSession()
    {
        var bepin = @"C:\bep";
        var hostA = SaveIsolationPlan.HostSnapshotDirectory(bepin, "HOST-A");
        var hostB = SaveIsolationPlan.HostSnapshotDirectory(bepin, "HOST-B");
        Assert.NotEqual(hostA, hostB);

        var s1 = SaveIsolationPlan.SessionProfileDirectory(bepin, "session-1");
        var s2 = SaveIsolationPlan.SessionProfileDirectory(bepin, "session-2");
        Assert.NotEqual(s1, s2);
        Assert.True(SaveIsolationPlan.IsWithin(SaveIsolationPlan.SessionsRoot(bepin), s1));
        Assert.True(SaveIsolationPlan.IsWithin(SaveIsolationPlan.SessionsRoot(bepin), s2));
        Assert.True(SaveIsolationPlan.IsWithin(SaveIsolationPlan.HostsRoot(bepin), hostA));
        Assert.Equal(SaveIsolationPlan.SessionProfileDirectory(bepin, "s"), SaveIsolationPlan.SessionProfileDirectory(bepin, "s"));
    }

    [Fact]
    public void SessionId_IsUniqueAndSortable()
    {
        var first = SaveIsolationPlan.NewSessionId();
        var second = SaveIsolationPlan.NewSessionId();
        Assert.NotEqual(first, second);
        Assert.StartsWith("20", first);
        Assert.Equal(SaveIsolationPlan.SanitizeComponent(first), first);
    }

    [Fact]
    public void SessionMetadata_ContainsStateHostAndSession()
    {
        var json = SaveIsolationPlan.BuildSessionMetadata("closed", "HOST-A", "session-1", new DateTime(2026, 12, 5, 1, 2, 3, DateTimeKind.Utc), "test");
        Assert.Contains("\"state\":\"closed\"", json);
        Assert.Contains("\"hostKey\":\"HOST-A\"", json);
        Assert.Contains("\"sessionId\":\"session-1\"", json);
        Assert.Contains("\"note\":\"test\"", json);
    }
}
