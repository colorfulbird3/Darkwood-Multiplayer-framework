using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DarkwoodMultiplayerFramework.Core;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed class DarkwoodEntityScanner
{
    public IEnumerable<Component> ScanScene()
    {
        var seen = new HashSet<int>();
        // Cold restoration can put the host inside a dream before the joining
        // peer has received its initial WorldFlow. Bind these via InstanceId.
        var dreams = Singleton<Dreams>.Instance;
        var storyRoot = dreams != null && dreams.preset != null && dreams.dreamLocation != null &&
            InstanceEntry.StoryStart(dreams.preset.name).Length > 0 ? dreams.dreamLocation.transform : null;
        foreach (var root in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
        {
            // Loot preparation yields between batches. A chapter or dream transition
            // may have destroyed entries from the original scene snapshot.
            if (root == null) continue;
            if (root.name.StartsWith("RemotePlayer_", System.StringComparison.Ordinal) ||
                root.name.StartsWith("DarkwoodMultiplayer", System.StringComparison.Ordinal))
                continue;

            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null) continue;
                var isTarget = component is Character || component is Door || component is Window || component is Item || component is Inventory;
                // P3 灯同步：独立 ItemLight（所在 GO 无任何 Item 祖先）也作为实体入网（Light typed schema 8 同步 on/亮度/断电）。
                // 已是某个 Item 实体 owner 复合对象（同 GO/祖先有 Item）的 ItemLight 不再单开实体（防双注册）。
                if (!isTarget && component is ItemLight && component.GetComponentInParent<Item>() == null)
                    isTarget = true;
                if (!isTarget) continue;
                if (storyRoot != null && component.transform.IsChildOf(storyRoot)) continue;
                if (component is Character && component.GetComponentInParent<Player>() != null)
                    continue;
                if (component is Inventory && component.GetComponentInParent<Player>() != null)
                    continue;
                if (seen.Add(component.GetInstanceID()))
                    yield return component;
            }
        }
    }
    /// <summary>客户端本地候选描述符（无网络身份）。匹配由 EntityBindingMatcher 完成。
    /// components 与返回数组按同一顺序对齐（供绑定使用）。</summary>
    public DarkwoodMultiplayerFramework.Protocol.LocalEntityCandidate[] BuildLocalCandidates(out Component[] components)
    {
        var list = new System.Collections.Generic.List<DarkwoodMultiplayerFramework.Protocol.LocalEntityCandidate>();
        var comps = new System.Collections.Generic.List<Component>();
        foreach (var c in ScanScene())
        {
            var saveable = c.GetComponent<SaveableObject>() ?? c.GetComponentInParent<SaveableObject>();
            var uid = saveable != null && saveable.uniqueId > 0 ? saveable.uniqueId : 0L;
            var path = BindingPath(saveable, c);
            var p = c.transform.position;
            list.Add(new DarkwoodMultiplayerFramework.Protocol.LocalEntityCandidate(DarkwoodEntityStateAdapter.Kind(c), c.GetType().Name, uid, path, c.name, p.x, p.y, p.z));
            comps.Add(c);
        }
        components = comps.ToArray();
        return list.ToArray();
    }

    /// <summary>主机权威描述符（构建 BindingManifest 用）。</summary>
    public DarkwoodMultiplayerFramework.Protocol.EntityBindingEntryWire[] BuildAuthoritativeDescriptors(System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<DarkwoodMultiplayerFramework.Core.EntityId, Component>> entities)
    {
        var list = new System.Collections.Generic.List<DarkwoodMultiplayerFramework.Protocol.EntityBindingEntryWire>();
        foreach (var pair in entities)
        {
            var component = pair.Value;
            if (component == null || component.gameObject == null) continue;
            var saveable = component.GetComponent<SaveableObject>() ?? component.GetComponentInParent<SaveableObject>();
            var uid = saveable != null && saveable.uniqueId > 0 ? saveable.uniqueId : 0L;
            var path = BindingPath(saveable, component);
            var p = component.transform.position;
            list.Add(new DarkwoodMultiplayerFramework.Protocol.EntityBindingEntryWire(pair.Key.Value, DarkwoodEntityStateAdapter.Kind(component), component.GetType().Name, uid, path, component.name, p.x, p.y, p.z));
        }
        return list.ToArray();
    }

    private static string BindingPath(SaveableObject? owner, Component c)
    {
        var path = owner != null ? RelativePath(owner.transform, c.transform) : string.Empty;
        if (c is not Inventory || c.GetComponents<Inventory>().Length < 2) return path;
        return path + "|inventory:" + ComponentOrdinal(c).ToString(CultureInfo.InvariantCulture);
    }

    public EntityId ToPersistentId(Component component)
    {
        var saveable = component.GetComponent<SaveableObject>() ?? component.GetComponentInParent<SaveableObject>();
        var componentOrdinal = ComponentOrdinal(component);
        string signature;
        if (!global::Core.mainMenu && global::Core.currentProfile != null && saveable != null && saveable.uniqueId > 0)
            signature = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name + "|" + component.GetType().FullName + "|uid:" + saveable.uniqueId.ToString(CultureInfo.InvariantCulture) + "|" + RelativePath(saveable.transform, component.transform) + "|component:" + componentOrdinal.ToString(CultureInfo.InvariantCulture);
        else
        {
            var p = component.transform.position;
            var enemy = component as Character;
            if (enemy != null && enemy.spawnPoint.sqrMagnitude > 0.001f) p = enemy.spawnPoint;
            signature = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name + "|" + component.GetType().FullName + "|" + HierarchyPath(component.transform) + "|component:" + componentOrdinal.ToString(CultureInfo.InvariantCulture) + "|" + Q(p.x) + "," + Q(p.y) + "," + Q(p.z);
        }
        return new EntityId(Fnv1a(signature), true);
    }
    // A location generated after the join snapshot has no shared save UID yet.
    // Scope each component to the prefab hierarchy, independent of Unity instance ids.
    internal static EntityId InstanceId(string name, Transform location, Component c)
    {
        var key = "instance|" + name + "|" + RelativePath(location, c.transform) +
            "|" + c.GetType().Name + "|" + ComponentOrdinal(c).ToString(CultureInfo.InvariantCulture);
        return new EntityId(Fnv1a(key), true);
    }

    private static string RelativePath(Transform root, Transform target) { var parts = new List<string>(); for (Transform? t = target; t != null && t != root; t = t.parent) parts.Add(IndexedName(t)); parts.Reverse(); return parts.Count == 0 ? "." : string.Join("/", parts.ToArray()); }
    private static string HierarchyPath(Transform target) { var parts = new List<string>(); for (Transform? t = target; t != null; t = t.parent) parts.Add(IndexedName(t)); parts.Reverse(); return string.Join("/", parts.ToArray()); }
    private static string IndexedName(Transform target)
    {
        var ordinal=0;var parent=target.parent;
        if(parent!=null)for(var i=0;i<target.GetSiblingIndex();i++)if(parent.GetChild(i).name==target.name)ordinal++;
        else foreach(var root in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects()){if(root.transform==target)break;if(root.name==target.name)ordinal++;}
        return target.name+"#"+ordinal.ToString(CultureInfo.InvariantCulture);
    }
    private static int ComponentOrdinal(Component component)
    {
        var ordinal=0;foreach(var candidate in component.gameObject.GetComponents(component.GetType())){if(ReferenceEquals(candidate,component))return ordinal;ordinal++;}return ordinal;
    }
    private static string Q(float value) => Mathf.RoundToInt(value * 10f).ToString(CultureInfo.InvariantCulture);
    private static ulong Fnv1a(string value) { ulong hash = 14695981039346656037UL; foreach (var b in Encoding.UTF8.GetBytes(value)) { hash ^= b; hash *= 1099511628211UL; } return hash == 0 ? 1UL : hash; }
}
