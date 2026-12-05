using System;

namespace DarkwoodMultiplayerFramework.Core;

/// <summary>
/// Phase 4B：主机权威世界修订号（WorldRevision）。
/// 与 ServerTick 严格区分：ServerTick 是广播节拍（高频、单调），WorldRevision 只对
/// “需要参与世界一致性追赶的权威状态变化”递增（低频、语义化）。客户端永远不能自行分配它。
/// </summary>
public sealed class WorldRevisionManager
{
    public long Current { get; private set; }
    public int WorldEpoch { get; private set; }

    public void Reset(int worldEpoch)
    {
        WorldEpoch = worldEpoch;
        Current = 0;
    }

    /// <summary>在同一 WorldEpoch 内分配下一个权威修订号。</summary>
    public long Next(int worldEpoch)
    {
        if (worldEpoch != WorldEpoch)
        {
            // 场景/章节切换：新 epoch 从 1 开始（不允许跨 epoch 复用旧 revision 语义）。
            WorldEpoch = worldEpoch;
            Current = 1;
            return Current;
        }
        Current++;
        return Current;
    }

    /// <summary>校验客户端上报的修订号是否可接受（不得高于主机当前值，不得为负）。</summary>
    public bool IsPlausible(long revision, int worldEpoch, out string error)
    {
        if (revision < 0) { error = "revision<0"; return false; }
        if (worldEpoch != WorldEpoch) { error = $"epoch mismatch (host={WorldEpoch}, client={worldEpoch})"; return false; }
        if (revision > Current) { error = $"revision ahead (host={Current}, client={revision})"; return false; }
        error = string.Empty;
        return true;
    }
}
