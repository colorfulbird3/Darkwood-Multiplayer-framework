using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Entities;
using DarkwoodMultiplayerFramework.Protocol;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// 所有权拆分：运行时实体服务——拥有全部"游戏运行过程中临时生成的对象"
/// （随机事件容器、掉落物、动态敌人）。外部只能调用公开方法，不直接接触内部字典。
/// 主机：扫描登记 + 范围门控单播 + 消失 Despawn；客户端：镜像实例化/销毁。
/// </summary>
public sealed class DarkwoodRuntimeEntityService
{
    private readonly DarkwoodAdapterRuntime runtime;
    private readonly RuntimeEntityRegistry registry = new RuntimeEntityRegistry();
    private readonly Dictionary<Inventory, ulong> hostInventories = new Dictionary<Inventory, ulong>();
    private readonly Dictionary<ulong, Transform> clientInventoryMirrors = new Dictionary<ulong, Transform>();
    private readonly Dictionary<Character, ulong> hostEnemies = new Dictionary<Character, ulong>();
    private readonly Dictionary<ulong, Character> clientEnemyMirrors = new Dictionary<ulong, Character>();
    private readonly Dictionary<ulong, RuntimeEntitySpawnMessage> pendingEvents = new Dictionary<ulong, RuntimeEntitySpawnMessage>();
    private readonly Dictionary<ulong, RuntimeEntitySpawnMessage> spawnOrigins = new();
    private readonly RuntimeEventDispatch dispatch = new RuntimeEventDispatch();
    private float nextScan;
    private float lastPoseWarnAt;
    /// <summary>随机事件动画触发范围（XZ 平面距离，米）。</summary>
    private const float TriggerRange = 35f;

    public DarkwoodRuntimeEntityService(DarkwoodAdapterRuntime runtime) => this.runtime = runtime;

    public RuntimeEntityRegistry Registry => registry;
    public int PendingEventCount => pendingEvents.Count;

    // ---------- 主机侧 ----------

    /// <summary>构建生成消息（分配 ID 并登记）。非主机返回 default。</summary>
    public RuntimeEntitySpawnMessage BuildSpawn(RuntimeEntityKind kind, string prototypeId, Vector3 position, Quaternion rotation, byte[]? initialState = null)
    {
        if (!runtime.Session.IsHost) return default;
        var id = registry.Allocate();
        var message = new RuntimeEntitySpawnMessage(id, kind, prototypeId, runtime.CurrentScene, position.x, position.y, position.z, rotation.x, rotation.y, rotation.z, rotation.w, initialState ?? Array.Empty<byte>(), runtime.serverTick);
        if (!registry.Register(new RuntimeEntityRecord(id, kind, prototypeId, runtime.CurrentScene, runtime.serverTick)))
            throw new InvalidOperationException("Duplicate runtime allocation");
        spawnOrigins.Add(id, message);
        if (runtime.HasCatchingUpPeers)
        {
            runtime.JoinRecordOrdered(JoinCatchUpBuffer.EntryKind.Spawn, ReplicationProtocolCodec.Encode(message));
            foreach (var peer in runtime.JoiningPeerIds) dispatch.TryMark(id, peer);
        }
        return message;
    }

    /// <summary>广播生成。返回分配的 ID；非主机返回 0。</summary>
    public ulong BroadcastSpawn(RuntimeEntityKind kind, string prototypeId, Vector3 position, Quaternion rotation, byte[]? initialState = null)
    {
        var message = BuildSpawn(kind, prototypeId, position, rotation, initialState);
        if (message.RuntimeEntityId == 0) return 0;
        // P0-6：BroadcastSpawn 必须登记 recipient bookkeeping（dispatch.TryMark），
        // 否则 BroadcastDespawn 只发 WasSent==true 的 peer 时，收到过 Spawn 的客户端永远收不到 Despawn（ghost）。
        foreach (var readyPeer in runtime.readyPeers.ToArray())
        {
            dispatch.TryMark(message.RuntimeEntityId, readyPeer);
            SendSpawnTo(readyPeer, message);
            runtime.log?.LogInfo($"[RUNTIME] spawn id={message.RuntimeEntityId} peer={readyPeer} kind={kind} proto={prototypeId}");
        }
        runtime.log?.LogInfo($"[RUNTIME] spawn 广播完成：ID {message.RuntimeEntityId}，类型 {kind}，tick {runtime.serverTick}。");
        return message.RuntimeEntityId;
    }

    /// <summary>广播移除。未登记的 ID 直接返回 false（不广播）。只发给触发过该事件的客户端（beta.5）。</summary>
    public bool BroadcastDespawn(ulong runtimeEntityId, RuntimeEntityDespawnReason reason)
    {
        if (!runtime.Session.IsHost || !registry.Remove(runtimeEntityId)) return false;
        spawnOrigins.Remove(runtimeEntityId);
        var payload = ReplicationProtocolCodec.Encode(new RuntimeEntityDespawnMessage(runtimeEntityId, runtime.serverTick, reason));
        runtime.JoinRecordOrdered(JoinCatchUpBuffer.EntryKind.Despawn, payload);
        foreach (var readyPeer in runtime.readyPeers.ToArray())
        {
            var wasSent = dispatch.WasSent(runtimeEntityId, readyPeer);
            if (wasSent) runtime.Queue(readyPeer, ProtocolMessageType.RuntimeEntityDespawn, payload);
            runtime.log?.LogInfo($"[RUNTIME] despawn id={runtimeEntityId} peer={readyPeer} 原因={reason} dispatchWasSent={wasSent}");
        }
        dispatch.ClearEvent(runtimeEntityId);
        return true;
    }

    private void SendSpawnTo(int peer, RuntimeEntitySpawnMessage message)
    {
        dispatch.TryMark(message.RuntimeEntityId, peer);
        runtime.Queue(peer, ProtocolMessageType.RuntimeEntitySpawn, ReplicationProtocolCodec.Encode(message));
    }

    /// <summary>P0-E/F：原子注册并广播一个由 Host 主动创建的掉落物——分配 ID → registry → replication binding → 生命周期监视(hostInventories) → recipient bookkeeping → spawn 发送。
    /// 绝不允许出现"客户端已收到 Spawn 而 Host binding/registry 尚未登记"（否则客户端永久保留 mirror、Host 却 ENTITY_NOT_FOUND）。</summary>
    public ulong RegisterAndBroadcastDroppedItem(Inventory dropped, Vector3 position, Quaternion rotation, byte[]? initialState = null, int originPeer = -1)
    {
        if (!runtime.Session.IsHost || dropped == null) return 0;
        var message = BuildSpawn(RuntimeEntityKind.DroppedItem, "Items/DroppedItem", position, rotation, initialState);
        if (message.RuntimeEntityId == 0) return 0;
        var id = message.RuntimeEntityId;
        // 1) registry      2) replication binding      3) 生命周期监视
        runtime.replication.RegisterBinding(new WorldEntityBinding { Id = new EntityId(id, false), Root = dropped.gameObject, Primary = dropped, Inventory = dropped, Item = dropped.GetComponentInChildren<Item>(), Kind = WorldEntityKind.DroppedItem });
        hostInventories[dropped] = id; // ★ 从此进入 TickHost 生命周期监视（stale → authoritative despawn）
        // 4) recipient bookkeeping  5) spawn 发送（登记完成后才可发）
        foreach (var readyPeer in runtime.readyPeers.ToArray())
        {
            dispatch.TryMark(id, readyPeer);
            if (readyPeer != originPeer) SendSpawnTo(readyPeer, message);
            runtime.log?.LogInfo($"[RUNTIME] spawn id={id} peer={readyPeer} kind=DroppedItem proto=Items/DroppedItem");
        }
        runtime.log?.LogInfo($"[RUNTIME] RegisterAndBroadcastDroppedItem 完成：ID {id}，registry+binding+生命周期监视+广播 一步到位。");
        return id;
    }

    /// <summary>RUNTIME-CHECK 诊断：Host 返回 ENTITY_NOT_FOUND（对 runtime 实体）之前调用，定位是"binding 丢失"还是"对象真死"。</summary>
    public void DumpRuntimeCheck(ulong runtimeId)
    {
        if (!runtime.Session.IsHost) return;
        var id = new EntityId(runtimeId, false);
        var bindingAlive = runtime.replication.TryGetBinding(id, out var binding);
        string rootAlive = "?" , invAlive = "?", itemAlive = "?";
        if (bindingAlive)
        {
            try { rootAlive = (binding.Root != null && (UnityEngine.Object)binding.Root != null) ? "True" : "False"; } catch (Exception) { rootAlive = "False"; }
            try { invAlive = (binding.Inventory != null && (UnityEngine.Object)binding.Inventory != null) ? "True" : "False"; } catch (Exception) { invAlive = "False"; }
            try { itemAlive = (binding.Item != null && (UnityEngine.Object)binding.Item != null) ? "True" : "False"; } catch (Exception) { itemAlive = "False"; }
        }
        bool tracked = false;
        foreach (var kv in hostInventories) if (kv.Value == runtimeId) { tracked = true; break; }
        runtime.log?.LogInfo($"[RUNTIME-CHECK] id={runtimeId} bindingAlive={(bindingAlive ? "True" : "False")} rootAlive={rootAlive} inventoryAlive={invAlive} itemAlive={itemAlive} trackedByLifecycle={tracked}");
    }

    /// <summary>主机周期：扫描新实体 + 销毁检测 + 范围门控单播（每 5 秒）。</summary>
    public void TickHost()
    {
        if (!runtime.Session.IsHost || (runtime.readyPeers.Count == 0 && !runtime.HasCatchingUpPeers) || Time.unscaledTime < nextScan) return;
        nextScan = Time.unscaledTime + 10f; // 审计器：10 秒一轮（原 5 秒，扫描约 100ms 会卡主线程）
        nextScan = Time.unscaledTime + 5f; // beta.4：2s→5s 降低全场景扫描开销
        var scanStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var seen = new HashSet<Inventory>();
        var seenEnemies = new HashSet<Character>();
        var seenDropped = new HashSet<Inventory>();
        foreach (var component in runtime.scanner.ScanScene())
        {
            // The game already creates both copies of a location's baked loot.
            // Wait for the location bindings instead of spawning a duplicate mirror.
            if ((component is Inventory || component is Character) && runtime.IsLocationObject(component)) continue;
            if (component is Inventory inventory && inventory.invType == Inventory.InvType.deathDrop)
            {
                // Disabled drop slots under a newly spawned NPC are not independent
                // prefabs. They become eligible when the game actually exposes them.
                if (!inventory.gameObject.activeInHierarchy || runtime.replication.TryGetId(inventory, out _)) continue;
                seen.Add(inventory);
                if (hostInventories.ContainsKey(inventory)) continue;
                byte[] initialState;
                try { initialState = ReplicationProtocolCodec.Encode(runtime.replication.CaptureInventoryState(inventory, 0)); }
                catch (Exception error) { runtime.log?.LogWarning($"捕获运行时容器初始状态失败（{inventory.name}）：{error.Message}"); initialState = Array.Empty<byte>(); }
                var message = BuildSpawn(RuntimeEntityKind.LootContainer, inventory.name, inventory.transform.position, inventory.transform.rotation, initialState);
                if (message.RuntimeEntityId == 0) continue;
                hostInventories[inventory] = message.RuntimeEntityId;
                runtime.replication.RegisterBinding(new WorldEntityBinding{Id=new EntityId(message.RuntimeEntityId,false),Root=inventory.gameObject,Primary=inventory,Inventory=inventory,Item=inventory.GetComponentInChildren<Item>(),Kind=WorldEntityKind.LootContainer});
                // 立即广播（v0.9.0 修：原"待客户端进范围"的 pendingEvents 延迟导致主机掉落物客户端看不见）。
                foreach (var rp in runtime.readyPeers.ToArray()) SendSpawnTo(rp, message);
                runtime.log?.LogInfo($"主机登记并即时广播随机事件容器：ID {message.RuntimeEntityId}，prefab {inventory.name}，位置 ({message.X:F0},{message.Y:F0},{message.Z:F0})。");
            }
            else if (component is Inventory dropped && dropped.invType == Inventory.InvType.itemInv
                && !runtime.replication.TryGetId(dropped, out _))
            {
                seenDropped.Add(dropped);
                if (hostInventories.ContainsKey(dropped)) continue;
                byte[] droppedInitialState;
                try { droppedInitialState = ReplicationProtocolCodec.Encode(runtime.replication.CaptureInventoryState(dropped, 0)); }
                catch (Exception error) { runtime.log?.LogWarning($"捕获掉落物初始状态失败（{dropped.name}）：{error.Message}"); droppedInitialState = Array.Empty<byte>(); }
                var droppedMessage = BuildSpawn(RuntimeEntityKind.DroppedItem, dropped.name, dropped.transform.position, dropped.transform.rotation, droppedInitialState);
                if (droppedMessage.RuntimeEntityId == 0) continue;
                hostInventories[dropped] = droppedMessage.RuntimeEntityId;
                runtime.replication.RegisterBinding(new WorldEntityBinding{Id=new EntityId(droppedMessage.RuntimeEntityId,false),Root=dropped.gameObject,Primary=dropped,Inventory=dropped,Item=dropped.GetComponentInChildren<Item>(),Kind=WorldEntityKind.DroppedItem});
                // 立即广播（v0.9.0 修：主机自己扔的掉落物必须让客户端立刻可见）。
                foreach (var rp in runtime.readyPeers.ToArray()) SendSpawnTo(rp, droppedMessage);
                runtime.log?.LogInfo($"主机登记并即时广播掉落物：ID {droppedMessage.RuntimeEntityId}，位置 ({droppedMessage.X:F0},{droppedMessage.Y:F0},{droppedMessage.Z:F0})。");
            }
            else if (component is Character character && !(character is Player))
            {
                if (runtime.replication.TryGetId(character, out var known) && known.IsPersistent) continue; // 运行时对象仍需进入 seenEnemies
                seenEnemies.Add(character); // 尸体也算"仍在场"（防误 Despawn）
                if (!character.alive) continue;
                if (hostEnemies.ContainsKey(character)) continue;
                var prefabName = character.name.Replace("(Clone)", "");
                var enemyMessage = BuildSpawn(RuntimeEntityKind.Enemy, prefabName, character.transform.position, character.transform.rotation);
                if (enemyMessage.RuntimeEntityId == 0) continue;
                hostEnemies[character] = enemyMessage.RuntimeEntityId;
                runtime.replication.RegisterBinding(new WorldEntityBinding{Id=new EntityId(enemyMessage.RuntimeEntityId,false),Root=character.gameObject,Primary=character,Character=character,Item=character.GetComponentInChildren<Item>(),Kind=WorldEntityKind.Enemy});
                // 立即广播（v0.9.0：运行时敌人即时可见，避免客户端缺实体）。
                foreach (var rp in runtime.readyPeers.ToArray()) SendSpawnTo(rp, enemyMessage);
                runtime.log?.LogInfo($"主机登记并即时广播运行时敌人：ID {enemyMessage.RuntimeEntityId}，prefab {prefabName}，位置 ({enemyMessage.X:F0},{enemyMessage.Y:F0},{enemyMessage.Z:F0})。");
            }
        }
        scanStopwatch.Stop();
        if (scanStopwatch.ElapsedMilliseconds > 150) runtime.log?.LogWarning($"运行时实体扫描耗时 {scanStopwatch.ElapsedMilliseconds} ms（每 10 秒一次，若持续偏高会导致主机卡顿）。");
        // beta.5：检测被游戏销毁的持久实体（夹子拆除等）→ Despawn 广播
        // P0-2：两阶段快照——绝不在遍历 replication.Entities()（惰性迭代器）时 ForceDespawn（会删字典 → Collection modified）。
        var despawnWires = new List<EntityStateWire>();
        foreach (var id in runtime.replication.EntitySnapshot().Where(pair => pair.Key.IsPersistent && pair.Value == null).Select(pair => pair.Key).ToArray())
            despawnWires.Add(runtime.replication.ForceDespawn(id));
        if (despawnWires.Count > 0)
        {
            var deltaPayload = ReplicationProtocolCodec.Encode(new EntityDeltaMessage(runtime.CurrentScene, runtime.serverTick, Array.Empty<EntityStateWire>(), despawnWires.ToArray()));
            runtime.JoinRecordOrdered(JoinCatchUpBuffer.EntryKind.EntityDelta, deltaPayload);
            foreach (var readyPeer in runtime.readyPeers.ToArray()) runtime.Queue(readyPeer, ProtocolMessageType.EntityDelta, deltaPayload);
            runtime.log?.LogInfo($"主机检测到 {despawnWires.Count} 个持久实体被销毁，已广播移除（夹子/物品等世界状态同步）。");
        }
        // P0-F：显式注册（原子 API / 扫描发现）的掉落物生命周期监视——只按"Unity 对象真消失"清理并广播 Despawn，
        // 绝不能因"本轮扫描没再遇到它"就误判销毁（主动 Drop 的实体已进 hostInventories，扫描 TryGetId 命中会 continue，天然不进 seenDropped）。
        foreach (var pair in hostInventories.ToArray())
        {
            var inv = pair.Key;
            bool dead = false;
            if (inv == null) dead = true;
            else try { dead = inv.gameObject == null || !inv.gameObject.activeInHierarchy; } catch (Exception) { dead = true; }
            if (dead)
            {
                hostInventories.Remove(pair.Key);
                pendingEvents.Remove(pair.Value);
                // ★ 先广播 Despawn（依赖 dispatch.WasSent 判断收件人），再清 dispatch，否则 Despawn 发不出去。
                BroadcastDespawn(pair.Value, RuntimeEntityDespawnReason.Collected);
                dispatch.ClearEvent(pair.Value);
                runtime.replication.UnregisterRuntimeEntity(new EntityId(pair.Value, false));
                runtime.log?.LogInfo($"[RUNTIME-CHECK] id={pair.Value} 生命周期：Host Unity 掉落物真消失 → 已广播 Despawn + unregister（Client 必须随之清理 mirror）。");
            }
        }
        foreach (var pair in hostEnemies.ToArray())
        {
            if (pair.Key == null || !seenEnemies.Contains(pair.Key))
            {
                hostEnemies.Remove(pair.Key);
                pendingEvents.Remove(pair.Value);
                BroadcastDespawn(pair.Value, RuntimeEntityDespawnReason.Died);
                runtime.replication.UnregisterRuntimeEntity(new EntityId(pair.Value, false));
            }
        }
        foreach (var pair in pendingEvents.ToArray())
        {
            var message = pair.Value;
            foreach (var readyPeer in runtime.readyPeers.ToArray())
            {
                if (!runtime.Players.TryGetRemotePosition(readyPeer, out var pose))
                {
                    // 诊断（限频 10 秒）：客户端位置缺失 = Spawn 广播静默跳过
                    if (Time.unscaledTime - lastPoseWarnAt > 10f)
                    {
                        lastPoseWarnAt = Time.unscaledTime;
                        runtime.log?.LogWarning($"玩家 {readyPeer} 位置未知（主机未收到其姿态），跳过运行时实体 Spawn 广播：ID {message.RuntimeEntityId}，类型 {message.Kind}。");
                    }
                    continue;
                }
                var dx = pose.x - message.X; var dz = pose.z - message.Z;
                if (dx * dx + dz * dz > TriggerRange * TriggerRange) continue;
                if (!dispatch.TryMark(message.RuntimeEntityId, readyPeer)) continue;
                SendSpawnTo(readyPeer, message);
                runtime.log?.LogInfo($"已向客户端 {readyPeer} 发送运行时实体：ID {message.RuntimeEntityId}，类型 {message.Kind}，prefab {message.PrototypeId}，距离 {(float)Math.Sqrt(dx*dx+dz*dz):F1} 米。");
            }
        }
    }

    public int PendingCount => pendingEvents.Count;

    /// <summary>场景切换：清空全部运行时实体状态（ID 计数器继续单调递增）。</summary>
    public void OnSceneChanged()
    {
        pendingEvents.Clear();
        spawnOrigins.Clear();
        clientInventoryMirrors.Clear();
        clientEnemyMirrors.Clear();
        hostInventories.Clear();
        hostEnemies.Clear();
        dispatch.Clear();
        registry.ClearAlive();
    }

    /// <summary>连接停止：完整复位。</summary>
    public void Reset() => OnSceneChanged();

    // ---------- 客户端侧 ----------

    internal void QueueDropFallback(int peer, ulong id)
    {
        if (spawnOrigins.TryGetValue(id, out var spawn)) SendSpawnTo(peer, spawn);
    }

    internal bool AdoptLocalDrop(EntityId id, Inventory inventory)
    {
        if (id.IsPersistent || id.Value == 0 || inventory == null || registry.TryGet(id.Value, out _)) return false;
        if (!registry.Register(new RuntimeEntityRecord(id.Value, RuntimeEntityKind.DroppedItem, "Items/DroppedItem",
            runtime.CurrentScene, runtime.serverTick, RuntimeEntityLifecycleState.Spawned, inventory))) return false;
        clientInventoryMirrors[id.Value] = inventory.transform;
        runtime.replication.RegisterBinding(new WorldEntityBinding
        {
            Id = id, Root = inventory.gameObject, Primary = inventory, Inventory = inventory,
            Item = inventory.GetComponentInChildren<Item>(true), Kind = WorldEntityKind.DroppedItem
        });
        return true;
    }

    internal void ReleasePeer(int peer) => dispatch.ClearPeer(peer);

    internal RuntimeEntitySpawnMessage[] CaptureSnapshotSpawns(EntityStateWire[] states)
    {
        var spawns = new List<RuntimeEntitySpawnMessage>();
        foreach (var state in states.Where(s => !s.Persistent).OrderBy(s => s.Value))
        {
            if (!registry.TryGet(state.Value, out var record) || !spawnOrigins.TryGetValue(state.Value, out var original)
                || record.Scene != runtime.CurrentScene || !runtime.replication.TryGetComponent(new EntityId(state.Value, false), out var target)
                || target == null) throw new InvalidOperationException("Missing live runtime origin");
            var initial = original.InitialState;
            if (target is Inventory inventory)
                initial = ReplicationProtocolCodec.Encode(runtime.replication.CaptureInventoryState(inventory, state.Value));
            spawns.Add(new RuntimeEntitySpawnMessage(state.Value, record.Kind, original.PrototypeId, record.Scene,
                state.X, state.Y, state.Z, state.Qx, state.Qy, state.Qz, state.Qw, initial, original.ServerTick));
        }
        return spawns.ToArray();
    }

    internal void MarkSnapshotRecipients(int peer, RuntimeEntitySpawnMessage[] spawns)
    {
        foreach (var spawn in spawns) dispatch.TryMark(spawn.RuntimeEntityId, peer);
    }

    internal bool TryApplySnapshotSpawn(RuntimeEntitySpawnMessage spawn)
    {
        if (registry.TryGet(spawn.RuntimeEntityId, out _) || spawn.Scene != runtime.CurrentScene) return false;
        // A serialized copy can already exist outside the persistent manifest. Only reuse a
        // unique matching prototype at the exact saved position. Never select a nearest candidate.
        var position = new Vector3(spawn.X, spawn.Y, spawn.Z);
        var candidates = runtime.scanner.ScanScene().Where(c => c != null &&
            !runtime.replication.TryGetId(c, out _) && (c.transform.position - position).sqrMagnitude <= 0.0001f &&
            ((spawn.Kind == RuntimeEntityKind.Enemy && c is Character && !(c is Player)) ||
             (spawn.Kind == RuntimeEntityKind.LootContainer && c is Inventory inv && inv.invType == Inventory.InvType.deathDrop) ||
             (spawn.Kind == RuntimeEntityKind.DroppedItem && c is Inventory drop && drop.invType == Inventory.InvType.itemInv)))
            .Take(2).ToArray();
        if (candidates.Length == 0)
        {
            HandleSpawn(spawn, true);
            return runtime.replication.TryGetComponent(new EntityId(spawn.RuntimeEntityId, false), out var mirror) && mirror != null;
        }
        if (candidates.Length != 1) return false;
        var target = candidates[0];
        if (target.name.Replace("(Clone)", "") != System.IO.Path.GetFileName(spawn.PrototypeId).Replace("(Clone)", "")) return false;
        if (target is Inventory container)
        {
            if (spawn.InitialState.Length == 0) return false;
            var expected = ReplicationProtocolCodec.DecodeInventoryState(spawn.InitialState);
            var local = runtime.replication.CaptureInventoryState(container, spawn.RuntimeEntityId);
            if (!DarkwoodEntityStateAdapter.SlotsEqual(expected.Slots, local.Slots)) return false;
            clientInventoryMirrors.Add(spawn.RuntimeEntityId, container.transform);
        }
        if (target is Character character)
        {
            World.CharacterProxyStateStore.Enter(character);
            clientEnemyMirrors.Add(spawn.RuntimeEntityId, character);
        }
        runtime.replication.RegisterRuntimeEntity(new EntityId(spawn.RuntimeEntityId, false), target);
        return registry.Register(new RuntimeEntityRecord(spawn.RuntimeEntityId, spawn.Kind, spawn.PrototypeId,
            spawn.Scene, spawn.ServerTick, RuntimeEntityLifecycleState.Spawned, target));
    }

    internal bool TryApplyCatchUpSpawn(RuntimeEntitySpawnMessage spawn)
    {
        if (registry.TryGet(spawn.RuntimeEntityId, out _)) return false;
        HandleSpawn(spawn);
        return runtime.replication.TryGetBinding(new EntityId(spawn.RuntimeEntityId, false), out var binding)
            && binding.Primary != null;
    }

    /// <summary>客户端处理 Spawn：登记 + 按类型实例化镜像。</summary>
    public void HandleSpawn(RuntimeEntitySpawnMessage spawn, bool snapshot = false)
    {
        if (spawn.Scene != runtime.CurrentScene || !registry.Register(new RuntimeEntityRecord(spawn.RuntimeEntityId, spawn.Kind,
            spawn.PrototypeId, spawn.Scene, spawn.ServerTick, RuntimeEntityLifecycleState.Spawned))) return;
        runtime.log?.LogInfo($"客户端已登记运行时实体：ID {spawn.RuntimeEntityId}，类型 {spawn.Kind}，原型 {spawn.PrototypeId}。");
        if (spawn.Kind == RuntimeEntityKind.LootContainer) SpawnLootContainerMirror(spawn);
        else if (spawn.Kind == RuntimeEntityKind.DroppedItem) SpawnDroppedItemMirror(spawn, snapshot);
        else if (spawn.Kind == RuntimeEntityKind.Enemy) SpawnEnemyMirror(spawn);
    }

    /// <summary>客户端处理 Despawn：移除登记 + 销毁镜像 + 从 replication 卸载（P0-A：dropped item 不能留 ghost EntityId）。未登记的 ID 静默忽略（beta.5）。</summary>
    public void HandleDespawn(RuntimeEntityDespawnMessage despawn)
    {
        if (!registry.Remove(despawn.RuntimeEntityId)) return;
        if (clientInventoryMirrors.TryGetValue(despawn.RuntimeEntityId, out var mirror))
        {
            clientInventoryMirrors.Remove(despawn.RuntimeEntityId);
            runtime.replication.UnregisterRuntimeEntity(new EntityId(despawn.RuntimeEntityId, false));
            if (mirror != null && !clientEnemyMirrors.Values.Any(c => c != null && c.transform == mirror))
                UnityEngine.Object.Destroy(mirror.gameObject);
        }
        if (clientEnemyMirrors.TryGetValue(despawn.RuntimeEntityId, out var enemy))
        {
            clientEnemyMirrors.Remove(despawn.RuntimeEntityId);
            runtime.replication.UnregisterRuntimeEntity(new EntityId(despawn.RuntimeEntityId, false));
            if (enemy != null && !clientInventoryMirrors.Values.Contains(enemy.transform))
                UnityEngine.Object.Destroy(enemy.gameObject);
        }
        runtime.log?.LogInfo($"[RUNTIME] despawn recv id={despawn.RuntimeEntityId} 原因={despawn.Reason} mirror 已销毁，replication 已卸载。");
        // P0-D：World pickup 镜像销毁后验证 cursor 完全独立于 runtime mirror（pickedSlotInventoryAlive 必须 True，UI 存活）。
        // 绝不出现 slotPresent=True / slotInventoryAlive=False 的 dangling。
        try
        {
            var c = Singleton<Controller>.Instance;
            if (c != null && !InvItemClass.isNull(c.pickedUpItem))
            {
                var it = c.pickedUpItem;
                bool slotAlive = false; string slotInv = "无";
                try { if (it.slot != null && it.slot.inventory != null) { slotAlive = it.slot.inventory.gameObject != null && it.slot.inventory.gameObject.activeInHierarchy; slotInv = it.slot.inventory.invType.ToString(); } } catch (Exception) { slotAlive = false; }
                bool uiAlive = false; string spr = "无";
                try { if (it.UIInvItem != null) { uiAlive = it.UIInvItem.gameObject != null && it.UIInvItem.gameObject.activeInHierarchy; if (it.UIInvItem.sprite != null) spr = it.UIInvItem.sprite.spriteId.ToString(); } } catch (Exception) { }
                runtime.log?.LogInfo($"[CURSOR-WORLD-AFTER-DESPAWN] type={it.type} amount={it.amount} pickedUpItem=有 slotInventoryAlive={slotAlive} slotInventoryType={slotInv} uiAlive={uiAlive} spriteId={spr}");
            }
        }
        catch (Exception) { }
    }

    /// <summary>P0-H：诊断用——该组件是否属于已知的 runtime dropped 镜像（Host 分配过 ID 的合法掉落物）。</summary>
    public bool IsKnownDroppedMirror(Component c)
    {
        if (c == null) return false;
        foreach (var kv in clientInventoryMirrors)
            if (kv.Value != null && ReferenceEquals(kv.Value, c)) return true;
        return false;
    }

    // A live character and its death-drop inventory have separate network IDs,
    // but share one prefab. Both announcements may arrive during the same scan.
    private GameObject? CreateRuntimeMirror(RuntimeEntitySpawnMessage spawn)
    {
        var position = new Vector3(spawn.X, spawn.Y, spawn.Z);
        var key = spawn.PrototypeId.Replace("(Clone)", "");
        bool enemy = spawn.Kind == RuntimeEntityKind.Enemy;
        var others = enemy
            ? clientInventoryMirrors.Values.AsEnumerable()
            : clientEnemyMirrors.Values.Where(c => c != null).Select(c => c.transform);
        var matches = others.Where(t => t != null && t.name == key &&
            (t.position - position).sqrMagnitude <= 0.0001f && t.GetComponent<Character>() != null &&
            t.GetComponent<Inventory>() != null &&
            (enemy ? !clientEnemyMirrors.Values.Contains(t.GetComponent<Character>()) :
                !clientInventoryMirrors.Values.Contains(t))).Take(2).ToArray();
        if (matches.Length == 1) return matches[0].gameObject;
        if (!enemy && (key == "DeathInventory" || key == "DeathInventoryChapter2"))
        {
            // NPC inventories are children of the character. They have no
            // standalone prefab and their local elevation may still be settling.
            var children = clientEnemyMirrors.Values.Where(c => c != null)
                .SelectMany(c => c.GetComponentsInChildren<Inventory>(true))
                .Where(i => i.name == key && i.invType == Inventory.InvType.deathDrop &&
                    SameHorizontalPosition(i.transform.position, position) &&
                    !runtime.replication.TryGetId(i, out _)).Take(2).ToArray();
            if (children.Length == 1) return children[0].gameObject;
        }
        // The morning trader belongs to a hideout, not the generic character
        // folder. Reuse the game's reference when both sides reach morning.
        bool trader = enemy && (key == "NightTrader" || key == "TheThree");
        if (trader)
        {
            var chapter = key == "NightTrader" ? 1 : 2;
            var locations = UnityEngine.Object.FindObjectsOfType<Location>()
                .Where(x => x.chapterId == chapter && x.traderPosition != null &&
                    SameHorizontalPosition(x.traderPosition.transform.position, position)).Take(2).ToArray();
            if (locations.Length == 1)
            {
                // NPC.name is the dialogue key and hides Unity's object name.
                // Once the hideout owns a trader, never create a second copy.
                var npc = locations[0].spawnTrader();
                if (npc != null) return npc.gameObject;
                if (locations[0].trader != null) return null;
            }
        }
        // Vanilla spawns characters from Prefabs/Characters, whereas the host
        // scanner reports just the instantiated name.
        var prefab = Resources.Load<GameObject>("Prefabs/" + key);
        if (prefab == null && key.IndexOf('/') < 0)
            prefab = Resources.Load<GameObject>("Prefabs/Characters/" + key);
        if (prefab == null && trader)
            prefab = Resources.Load<GameObject>("Prefabs/Characters/NPC/" + key);
        if (prefab == null || (enemy && prefab.GetComponent<Character>() == null) ||
            (!enemy && prefab.GetComponent<Inventory>() == null)) return null;
        var go = global::Core.AddPrefab(prefab, position, new Quaternion(spawn.Qx, spawn.Qy, spawn.Qz, spawn.Qw),
            global::Core.ItemContainer, worldSpace: true);
        if (!enemy && go != null && go.GetComponent<Character>() is Character character)
            World.CharacterProxyStateStore.Enter(character);
        return go;
    }

    // The game moves the NPC to the floor after spawning. Its marker keeps
    // the original elevation, so compare only the horizontal coordinates.
    private static bool SameHorizontalPosition(Vector3 marker, Vector3 position) =>
        Mathf.Abs(marker.x - position.x) < 0.1f && Mathf.Abs(marker.z - position.z) < 0.1f;

    private void SpawnLootContainerMirror(RuntimeEntitySpawnMessage spawn)
    {
        try
        {
            var go = CreateRuntimeMirror(spawn);
            if (go == null) { runtime.log?.LogWarning($"客户端无法实例化运行时容器：prefab {spawn.PrototypeId} 不存在或不可用。"); return; }
            var inventory = go.GetComponent<Inventory>();
            if (inventory == null) { UnityEngine.Object.Destroy(go); return; }
            if (spawn.InitialState.Length > 0)
            {
                var state = ReplicationProtocolCodec.DecodeInventoryState(spawn.InitialState);
                var slots = new DarkwoodInventorySlot[state.Slots.Length];
                for (var i = 0; i < slots.Length; i++) { var s = state.Slots[i]; slots[i] = new DarkwoodInventorySlot { Type = s.Type, Amount = s.Amount, Durability = s.Durability, Quality = s.Quality, Recipe = s.Recipe }; }
                DarkwoodInventoryAdapter.Apply(inventory, slots);
            }
            if (go.GetComponentInParent<Character>() == null)
                foreach (var col in go.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            runtime.replication.RegisterBinding(new WorldEntityBinding{Id=new EntityId(spawn.RuntimeEntityId,false),Root=go,Primary=inventory,Inventory=inventory,Item=go.GetComponentInChildren<Item>(),Kind=WorldEntityKind.LootContainer});
            clientInventoryMirrors[spawn.RuntimeEntityId] = go.transform;
            runtime.log?.LogInfo($"客户端已实例化运行时容器镜像：ID {spawn.RuntimeEntityId}，prefab {spawn.PrototypeId}，槽位 {(inventory != null ? inventory.slots.Count : 0)}。");
        }
        catch (Exception error) { runtime.log?.LogWarning($"实例化运行时容器失败（{spawn.PrototypeId}）：{error.Message}"); }
    }

    private void SpawnDroppedItemMirror(RuntimeEntitySpawnMessage spawn, bool snapshot)
    {
        try
        {
            // v0.9.0 Trusted Client：drop 发起者本地已用原版 spawnDroppedInvItem 生成了掉落物——
            // 若与本次 Host spawn 匹配（类型/位置），直接复用为 mirror（不重复 Instantiate，杜绝双份/ghost）。
            var pending = snapshot ? null : runtime.TakePendingLocalDrop(spawn);
            Inventory dropped = null!;
            GameObject go = null!;
            if (pending != null)
            {
                dropped = pending;
                go = dropped.gameObject;
                runtime.log?.LogInfo($"[TRUST] 复用本地原版掉落物为 mirror：ID {spawn.RuntimeEntityId}（Trusted Client 本地创建）");
            }
            else
            {
                // 借鉴 Coop DropSync.ApplyCreate：先找「本地已原生存在、同类型、2m 内、未入网」的掉落物 → 收养而非新建（杜绝双份）。
                var authoritativeType = "";
                if (spawn.InitialState.Length > 0)
                {
                    try
                    {
                        var st = ReplicationProtocolCodec.DecodeInventoryState(spawn.InitialState);
                        if (st.Slots.Length > 0) authoritativeType = st.Slots[0].Type ?? "";
                    }
                    catch (Exception) { }
                }
                var adopted = false;
                if (!snapshot && !string.IsNullOrEmpty(authoritativeType))
                {
                    try
                    {
                        foreach (var existing in UnityEngine.Object.FindObjectsOfType<Inventory>())
                        {
                            if (existing == null || existing.gameObject == null) continue;
                            if (existing.invType != Inventory.InvType.itemInv && existing.invType != Inventory.InvType.deathDrop) continue;
                            if (existing.slots == null || existing.slots.Count == 0 || InvItemClass.isNull(existing.slots[0].invItem)) continue;
                            if (existing.slots[0].invItem.type != authoritativeType) continue;
                            if (Vector3.Distance(existing.transform.position, new Vector3(spawn.X, spawn.Y, spawn.Z)) > 6f) continue;
                            if (runtime.replication.TryGetId(existing, out _)) continue;
                            // r21：跳过客户端自己「等 spawn 复用」的 pending 本地掉落物（它们只该被自己的 DropCommitAck 匹配）
                            if (runtime.IsLocalDropPending(existing)) continue;
                            if (adopted) throw new InvalidOperationException("Ambiguous drop mirror candidates");
                            dropped = existing; go = existing.gameObject; adopted = true;
                        }
                    }
                    catch (InvalidOperationException) { throw; }
                }
                if (adopted)
                {
                    runtime.log?.LogInfo($"[DROP-MIRROR] 收养本地原生掉落物（避免双份）：ID {spawn.RuntimeEntityId} type={authoritativeType}");
                }
                else
                {
                    // 优先用物品自身原型 prefab（ItemsDatabase.getItem(type).item）；原型若并非「可拾取地面掉落形态」
                    // （无 Inventory 或带 ThrownItem/FastProjectile——玻璃瓶等物品的 .item 世界原型是投掷瓶，vanilla
                    // 丢弃它们走的是通用 Items/DroppedItem）→ 回退通用 DroppedItem（与 vanilla spawnDroppedInvItem 一致）。
                    go = null;
                    var protoPrefab = (UnityEngine.Object)null;
                    try
                    {
                        if (!string.IsNullOrEmpty(authoritativeType) && Singleton<ItemsDatabase>.Instance != null)
                        {
                            var entry = Singleton<ItemsDatabase>.Instance.getItem(authoritativeType, false);
                            if (entry != null && entry.item != null) protoPrefab = entry.item;
                        }
                    }
                    catch (Exception) { }
                    var usedProto = false;
                    if (protoPrefab != null)
                    {
                        try
                        {
                            go = global::Core.AddPrefab((GameObject)protoPrefab, new Vector3(spawn.X, spawn.Y, spawn.Z), new Quaternion(spawn.Qx, spawn.Qy, spawn.Qz, spawn.Qw), global::Core.ItemContainer);
                            if (go != null)
                            {
                                var inv0 = go.GetComponent<Inventory>();
                                var thrown0 = go.GetComponentInChildren<ThrownItem>(true);
                                if (inv0 == null || thrown0 != null)
                                {
                                    // 原型是投掷物/非掉落形态 → 弃用，回退通用（玻璃瓶等）
                                    runtime.log?.LogInfo($"[DROP-MIRROR] runtimeId={spawn.RuntimeEntityId} 原型 {authoritativeType}.item 非掉落形态（inv={(inv0 != null ? "有" : "无")} thrown={(thrown0 != null ? "有" : "无")} name={go.name}）→ 回退通用 DroppedItem");
                                    UnityEngine.Object.Destroy(go);
                                    go = null;
                                }
                                else usedProto = true;
                            }
                        }
                        catch (Exception) { go = null; }
                    }
                    if (!usedProto)
                    {
                        try
                        {
                            go = global::Core.AddPrefab("Items/DroppedItem", new Vector3(spawn.X, spawn.Y, spawn.Z), new Quaternion(spawn.Qx, spawn.Qy, spawn.Qz, spawn.Qw), global::Core.ItemContainer);
                        }
                        catch (Exception) { go = null; }
                    }
                    if (go == null) { runtime.log?.LogWarning($"客户端无法实例化掉落物镜像：prefab {spawn.PrototypeId} 不存在或不可用。"); return; }
                    dropped = go.GetComponent<Inventory>();
                    if (dropped == null)
                    {
                        // r18 诊断：仍拿不到 Inventory 时打印 go 结构与子级 Inventory，决定下一步正确创建路径。
                        try
                        {
                            var sb = new System.Text.StringBuilder();
                            foreach (var c in go.GetComponentsInChildren<Component>(true)) { if (sb.Length > 1200) break; sb.Append(c.GetType().Name).Append(','); }
                            var invChild = go.GetComponentInChildren<Inventory>(true);
                            runtime.log?.LogWarning($"掉落物镜像根无 Inventory：{spawn.PrototypeId} name={go.name} active={go.activeSelf} parent={(go.transform.parent != null ? go.transform.parent.name : "null")} childInv={(invChild != null ? "有:" + invChild.name : "无")} comps=[{sb}]");
                        }
                        catch (Exception) { }
                        UnityEngine.Object.Destroy(go);
                        runtime.log?.LogWarning($"掉落物镜像无 Inventory 组件：{spawn.PrototypeId}。");
                        return;
                    }
                    if (spawn.InitialState.Length > 0)
                    {
                        var state = ReplicationProtocolCodec.DecodeInventoryState(spawn.InitialState);
                        if (state.Slots.Length > 0)
                        {
                            var s = state.Slots[0];
                            // r16 修（玻璃瓶等无世界原型物品）：通用 Items/DroppedItem prefab 实例默认无预置槽
                            // （vanilla 拖出时会 addSlot 填充），旧代码「slots 空即销毁」导致这类镜像永远不可见。
                            // 仿 vanilla + DarkwoodInventoryAdapter.Apply：按权威槽数 addSlot 补齐后再 createItem。
                            try { if (dropped.slots == null) { UnityEngine.Object.Destroy(go); runtime.log?.LogWarning($"掉落物镜像 slots 为 null：{spawn.PrototypeId}。"); return; } } catch (Exception) { }
                            try
                            {
                                while (dropped.slots.Count < state.Slots.Length) dropped.addSlot();
                            }
                            catch (Exception error) { runtime.log?.LogWarning($"掉落物镜像 addSlot 失败（{spawn.PrototypeId}）：{error.Message}"); }
                            if (dropped.slots.Count > 0)
                            {
                                var slot = dropped.slots[0];
                                slot.inventory = dropped;
                                // P0-1：镜像物品必须经原版按 type 创建链（createItem(string,...) → new InvItemClass(type,...) + initialize），
                                // 绝不复制 DroppedItem prefab 默认 InvItem/UI/baseClass/sprite；InitialState 仅作为权威数据。
                                if (!InvItemClass.isNull(slot.invItem)) slot.invItem.clear();
                                slot.createItem(DarkwoodInventoryAdapter.Restore(s.Type, s.Durability, s.Amount, (InvItem.ModifierQuality)s.Quality, s.Recipe));
                                try { dropped.refreshItems(); } catch (Exception) { }
                                runtime.log?.LogInfo($"[DROP-MIRROR] runtimeId={spawn.RuntimeEntityId} authoritativeType={s.Type} amount={s.Amount} prefab={(usedProto ? "prototype:" + s.Type : "generic")} slots={dropped.slots.Count}");
                            }
                        }
                    }
                    else if (dropped.slots == null || dropped.slots.Count == 0)
                    {
                        // 无权威初始状态且实例无槽 → 无内容可显示，销毁（原行为）
                        UnityEngine.Object.Destroy(go);
                        runtime.log?.LogWarning($"掉落物镜像无内容且无初始状态：{spawn.PrototypeId}。");
                        return;
                    }
                }
            }
            // 保留碰撞器：镜像可被点击拾取（Pickup Patch 拦截并转发 Host）
            var item = go.GetComponentInChildren<Item>();
            if (item != null) item.isDroppedItem = true;
            // r17：夹子 mirror（玩家放置的夹子）加入本地触发 watch（踩中 → 上报 Host → 权威广播合拢）
            try { if (item != null && DarkwoodMultiplayerFramework.DarkwoodAdapter.World.BearTrapStateAdapter.IsBearTrap(item)) runtime.WatchTrap(item); } catch (Exception) { }
            runtime.replication.RegisterBinding(new WorldEntityBinding{Id=new EntityId(spawn.RuntimeEntityId,false),Root=go,Primary=dropped,Inventory=dropped,Item=item,Kind=WorldEntityKind.DroppedItem});
            clientInventoryMirrors[spawn.RuntimeEntityId] = go.transform;
            runtime.log?.LogInfo($"客户端已实例化掉落物镜像：ID {spawn.RuntimeEntityId}，类型 {spawn.PrototypeId}，可交互。");
        }
        catch (Exception error) { runtime.log?.LogWarning($"实例化掉落物镜像失败（{spawn.PrototypeId}）：{error.Message}"); }
    }

    private void SpawnEnemyMirror(RuntimeEntitySpawnMessage spawn)
    {
        try
        {
            var go = CreateRuntimeMirror(spawn);
            if (go == null) { runtime.log?.LogWarning($"客户端无法实例化运行时敌人：prefab {spawn.PrototypeId} 不存在或不可用。"); return; }
            var character = go.GetComponent<Character>();
            if (character == null) { UnityEngine.Object.Destroy(go); runtime.log?.LogWarning($"运行时敌人实例无 Character 组件：{spawn.PrototypeId}。"); return; }
            World.CharacterProxyStateStore.Enter(character);
            runtime.replication.RegisterRuntimeEntity(new EntityId(spawn.RuntimeEntityId, false), character);
            clientEnemyMirrors[spawn.RuntimeEntityId] = character;
            runtime.log?.LogInfo($"客户端已实例化运行时敌人代理：ID {spawn.RuntimeEntityId}，prefab {spawn.PrototypeId}，血量 {character.health:F0}/{character.maxHealth:F0}。");
        }
        catch (Exception error) { runtime.log?.LogWarning($"实例化运行时敌人失败（{spawn.PrototypeId}）：{error.Message}"); }
    }

    // v0.9.2：PickupCommit 探测——RuntimeEntity 仍存在吗？
    public bool TryGetRuntimeEntity(EntityId id, out Component component) => runtime.replication.TryGetComponent(id, out component!);
    // v0.9.2 P0-7：DropCommit → Host 真实构造权威掉落物（调用 WorldAuthorityService.CreateDroppedItemFromState，
    // 真正创建 GameObject + Inventory + Item），然后 RegisterAndBroadcastDroppedItem 注册 + 广播 Spawn。
    // 同事务：Rebuild 玩家背包 shadow（含 BackpackAfter/HotbarAfter）+ 发送 DropCommitAck 给发起方（token→runtimeEntityId）。
    public EntityId CreateAndRegisterFromDropCommit(DropCommitMessage msg, int sourcePeer)
    {
        if (!runtime.Session.IsHost) return default;
        var pos = new Vector3(msg.X, msg.Y, msg.Z);
        var rot = new Quaternion(msg.Qx, msg.Qy, msg.Qz, msg.Qw);
        var dropped = runtime.World?.CreateDroppedItemFromState(msg.ItemType, msg.Amount, msg.Durability, msg.Quality, msg.Recipe, pos, rot);
        if (dropped == null)
        {
            runtime.log?.LogWarning($"[DROP-COMMIT] Host 构造掉落物失败：{msg.ItemType} x{msg.Amount}");
            return default;
        }
        // initial state 仍走原版采集（用真实原版数据，不是 Commit 字段——Host 自己有了真实 GameObject）
        var initialBytes = ReplicationProtocolCodec.Encode(DarkwoodEntityStateAdapter.CaptureInventory(default, dropped, runtime.replication.AllocateRevision()));
        var rid = RegisterAndBroadcastDroppedItem(dropped, pos, rot, initialBytes, sourcePeer);
        if (rid == 0)
        {
            runtime.log?.LogWarning($"[DROP-COMMIT] Host 注册 RuntimeEntity 失败：{msg.ItemType}");
            return default;
        }
        return new EntityId(rid, false);
    }
}
