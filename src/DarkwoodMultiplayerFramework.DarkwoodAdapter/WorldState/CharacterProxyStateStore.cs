using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter.World;

/// <summary>
/// P0 阶段 2：人物代理状态仓库。进入代理前记录原始状态（组件 Enabled / AIpath / Rigidbody /
/// Rigidbody2D），退出时按记录**精确恢复**——只恢复本次实际修改过的组件，绝不把原本 Disabled 的
/// 组件强制启用；多次 Enter/Exit 幂等；对象销毁后安全清理引用。
/// 视觉组件白名单内的组件永不禁用（动画/渲染/碰撞/音效）。
/// </summary>
public static class CharacterProxyStateStore
{
    private static readonly HashSet<string> VisualComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Renderer", "SpriteRenderer", "tk2dSprite", "tk2dSpriteAnimator", "Transform", "Collider2D",
        "BoxCollider2D", "CircleCollider2D", "PolygonCollider2D", "CapsuleCollider2D",
        "Rigidbody2D", "Animator", "Character", "CharBase", "Light", "AudioSource", "ParticleSystem",
    };

    private sealed class BehaviourRecord
    {
        public MonoBehaviour Component = null!;
        public bool OriginalEnabled;
    }

    private sealed class RigidbodyRecord
    {
        public Rigidbody Body = null!;
        public bool OriginalIsKinematic;
        public Vector3 OriginalVelocity;
        public Vector3 OriginalAngularVelocity;
    }

    private sealed class Rigidbody2DRecord
    {
        public Rigidbody2D Body = null!;
        public bool OriginalIsKinematic;
        public Vector2 OriginalVelocity;
        public float OriginalAngularVelocity;
    }

    private sealed class Snapshot
    {
        public Character Character = null!;
        public bool CharacterEnabled;
        public MonoBehaviour? Aipath;
        public bool AipathEnabled;
        public readonly List<BehaviourRecord> Behaviours = new List<BehaviourRecord>();
        public readonly List<RigidbodyRecord> Rigidbodies = new List<RigidbodyRecord>();
        public readonly List<Rigidbody2DRecord> Rigidbodies2D = new List<Rigidbody2DRecord>();
    }

    private static readonly Dictionary<Character, Snapshot> Snapshots = new Dictionary<Character, Snapshot>();

    public static int Count => Snapshots.Count;
    public static bool Has(Character character) => character != null && Snapshots.ContainsKey(character);
    public static bool IsVisualComponent(MonoBehaviour behaviour) => behaviour != null && VisualComponents.Contains(behaviour.GetType().Name);

    /// <summary>进入代理：记录原始状态并禁用模拟组件。已记录过的对象不会重复覆盖原始状态（幂等）。</summary>
    public static void Enter(Character ch)
    {
        if (ch == null || Snapshots.ContainsKey(ch)) return;
        var snapshot = new Snapshot { Character = ch, CharacterEnabled = ch.enabled };
        snapshot.Aipath = ch.AIpath;
        if (ch.AIpath != null) snapshot.AipathEnabled = ch.AIpath.enabled;

        try { ch.enabled = false; } catch (Exception) { }
        if (ch.AIpath != null) { try { ch.AIpath.enabled = false; } catch (Exception) { } }

        foreach (var mb in ch.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb == null || mb is Character) continue;
            if (VisualComponents.Contains(mb.GetType().Name)) continue;
            bool wasEnabled;
            try { wasEnabled = mb.enabled; } catch (Exception) { continue; }
            if (!wasEnabled) continue; // 原本 Disabled 的组件不记录、不修改
            snapshot.Behaviours.Add(new BehaviourRecord { Component = mb, OriginalEnabled = true });
            try { mb.enabled = false; } catch (Exception) { }
        }

        foreach (var rb in ch.GetComponentsInChildren<Rigidbody>(true))
        {
            if (rb == null) continue;
            snapshot.Rigidbodies.Add(new RigidbodyRecord
            {
                Body = rb,
                OriginalIsKinematic = rb.isKinematic,
                OriginalVelocity = rb.velocity,
                OriginalAngularVelocity = rb.angularVelocity,
            });
            try { rb.isKinematic = true; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; } catch (Exception) { }
        }

        foreach (var rb2 in ch.GetComponentsInChildren<Rigidbody2D>(true))
        {
            if (rb2 == null) continue;
            snapshot.Rigidbodies2D.Add(new Rigidbody2DRecord
            {
                Body = rb2,
                OriginalIsKinematic = rb2.isKinematic,
                OriginalVelocity = rb2.velocity,
                OriginalAngularVelocity = rb2.angularVelocity,
            });
            try { rb2.isKinematic = true; rb2.velocity = Vector2.zero; rb2.angularVelocity = 0f; } catch (Exception) { }
        }

        Snapshots[ch] = snapshot;
        DarkwoodAdapterRuntime.LogMessage($"[PROXY] 进入代理：{ch.name} 记录组件 {snapshot.Behaviours.Count} 个、Rigidbody {snapshot.Rigidbodies.Count} 个、Rigidbody2D {snapshot.Rigidbodies2D.Count} 个。");
    }

    /// <summary>退出代理：按原始记录恢复（未进入过则安全返回）。幂等。</summary>
    public static void Exit(Character ch)
    {
        if (ch == null || !Snapshots.TryGetValue(ch, out var snapshot)) return;
        Snapshots.Remove(ch);
        Restore(snapshot);
    }

    /// <summary>恢复全部代理对象（场景切换/退出联机/RestoreSimulation 统一入口）。</summary>
    public static void RestoreAll()
    {
        if (Snapshots.Count == 0) return;
        var snapshots = new List<Snapshot>(Snapshots.Values);
        Snapshots.Clear();
        foreach (var snapshot in snapshots) Restore(snapshot);
        DarkwoodAdapterRuntime.LogMessage($"[PROXY] 已恢复全部代理对象（{snapshots.Count} 个）。");
    }

    internal static int DiscardOnApplicationQuit()
    {
        var count = Snapshots.Count;
        Snapshots.Clear();
        return count;
    }

    /// <summary>清理已销毁对象对应的记录（不恢复、只释放引用）。</summary>
    public static void PruneDestroyed()
    {
        if (Snapshots.Count == 0) return;
        var dead = new List<Character>();
        foreach (var pair in Snapshots) { if (pair.Key == null) dead.Add(pair.Key); }
        foreach (var key in dead) Snapshots.Remove(key);
    }

    private static void Restore(Snapshot snapshot)
    {
        try
        {
            if (snapshot.Character != null) snapshot.Character.enabled = snapshot.CharacterEnabled;
            if (snapshot.Aipath != null) snapshot.Aipath.enabled = snapshot.AipathEnabled;
            foreach (var record in snapshot.Behaviours)
            {
                if (record.Component == null) continue;
                try { record.Component.enabled = record.OriginalEnabled; } catch (Exception) { }
            }
            foreach (var record in snapshot.Rigidbodies)
            {
                if (record.Body == null) continue;
                try
                {
                    record.Body.isKinematic = record.OriginalIsKinematic;
                    record.Body.velocity = record.OriginalVelocity;
                    record.Body.angularVelocity = record.OriginalAngularVelocity;
                }
                catch (Exception) { }
            }
            foreach (var record in snapshot.Rigidbodies2D)
            {
                if (record.Body == null) continue;
                try
                {
                    record.Body.isKinematic = record.OriginalIsKinematic;
                    record.Body.velocity = record.OriginalVelocity;
                    record.Body.angularVelocity = record.OriginalAngularVelocity;
                }
                catch (Exception) { }
            }
        }
        catch (Exception error) { DarkwoodAdapterRuntime.LogMessage("[PROXY] 恢复异常：" + error.Message); }
    }
}
