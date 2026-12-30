using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using DarkwoodMultiplayerFramework.DarkwoodAdapter.World;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed class DarkwoodEntityReplication
{
    private readonly Dictionary<EntityId,Component> entities=new Dictionary<EntityId,Component>(); private readonly Dictionary<EntityId,WorldEntityBinding> bindings=new Dictionary<EntityId,WorldEntityBinding>(); private readonly Dictionary<EntityId,EntityStateWire> last=new Dictionary<EntityId,EntityStateWire>(); private readonly Dictionary<EntityId,EntityStateWire> targets=new Dictionary<EntityId,EntityStateWire>(); private readonly Dictionary<EntityId,InventoryStateMessage> lastInventories=new Dictionary<EntityId,InventoryStateMessage>(); private readonly HashSet<Character> frozen=new HashSet<Character>(); private readonly HashSet<Character> deadCharacters=new HashSet<Character>(); public ulong revision;
    // v0.9.2 P0-2：独立 containerRevisions（容器自身乐观并发锁；周期 Capture 不增加；只在容器真正 content mutation 时 ++）
    private readonly Dictionary<EntityId,uint> containerRevisions = new Dictionary<EntityId,uint>();
 public ulong AllocateRevision() { return ++revision; } public bool ApplyingRemote {get;private set;}
    // 阶段二 Tick 分层：世界状态对象低频捕获（1Hz），事件即时广播（BroadcastStateNow）不受限。
    private static readonly HashSet<ushort> StateThrottledSchemas = new HashSet<ushort> { WorldStateSchemas.Generator, WorldStateSchemas.Light, WorldStateSchemas.BearTrap };
    private readonly Dictionary<EntityId,float> lastStateSync=new Dictionary<EntityId,float>(); private const float StateSyncIntervalSeconds=1f;
    // ── owner-binding（Phase 2）：绑定根上的复合 typed 组件（Generator/Light 等）发现缓存 + 多 payload 捕获/应用 ──
    private readonly Dictionary<EntityId, Component[]> ownerRefs = new Dictionary<EntityId, Component[]>();
    private void ForgetOwnerRefs(EntityId id) { ownerRefs.Remove(id); lastStateSync.Remove(id); containerRevisions.Remove(id); }
    private Component[] ResolveOwnerComponents(EntityId id, Component primary)
    {
        if (ownerRefs.TryGetValue(id, out var list) && !Array.Exists(list, c => c == null)) return list;
        var found = new List<Component>();
        foreach (var pair in Adapters.ComponentTypes)
        {
            var typed = primary.GetComponentInChildren(pair.Value, true);
            if (typed != null && !ReferenceEquals(typed, primary)) found.Add(typed);
        }
        return ownerRefs[id] = found.ToArray();
    }

    private IEnumerable<(IWorldStateAdapter adapter, Component target)> TypedTargets(EntityId id, Component primary)
    {
        var adapter = Adapters.Resolve(primary);
        if (adapter != null && adapter.SchemaId != 0) yield return (adapter, primary);
        foreach (var owner in ResolveOwnerComponents(id, primary))
        {
            var other = Adapters.Resolve(owner) ?? throw new InvalidDataException("Missing owner adapter");
            if (adapter?.SchemaId != other.SchemaId) yield return (other, owner);
        }
    }

    private EntityStatePayload[] CaptureStatePayloads(EntityId id, Component primary)
    {
        var result = new List<EntityStatePayload>();
        foreach (var pair in TypedTargets(id, primary))
        {
            var data = pair.adapter.Capture(pair.target);
            TypedWorldState.Validate(pair.adapter.SchemaId, data);
            result.Add(new EntityStatePayload(pair.adapter.SchemaId, data));
        }
        return result.ToArray();
    }

    private EntityStateWire CaptureState(EntityId id, Component component, ulong rev)
        => AttachPayloads(DarkwoodEntityStateAdapter.Capture(id, component, rev), CaptureStatePayloads(id, component));

    private ulong NextRevision(EntityId id)
    {
        if (last.TryGetValue(id, out var old) && old.Revision > revision) revision = old.Revision;
        return ++revision;
    }

    // Mandatory readback runs synchronously before SnapshotApplied. Never wait for a later delta.
    public ApplyStats ApplySnapshot(EntityStateWire[] states)
    {
        var seen = new HashSet<EntityId>();
        var optionalMissing = new HashSet<EntityId>();
        ownerRefs.Clear();
        foreach (var state in states)
        {
            var id = new EntityId(state.Value, state.Persistent);
            if (!seen.Add(id)) throw new InvalidDataException($"Duplicate snapshot entity {id}");
            if (!entities.TryGetValue(id, out var target) || target == null)
            {
                if (state.Payloads.Length > 0)
                {
                    if (entities.ContainsKey(id) || !descriptorByEntity.TryGetValue(id, out var entry) ||
                        !OptionalScenery.CanOmit(entry, state) || optionalMissing.Count >= 4)
                        throw new InvalidDataException($"Unbound typed entity {DescribeMissing(id, state)}");
                    optionalMissing.Add(id);
                    DarkwoodAdapterRuntime.Instance?.log?.LogWarning($"[SNAPSHOT] Missing optional scenery {entry.Describe()}");
                }
                continue;
            }
            if (state.Kind != DarkwoodEntityStateAdapter.Kind(target)) throw new InvalidDataException($"Wrong snapshot kind {id}");
            TypedWorldState.ValidateBundle(state.Payloads, TypedTargets(id, target).Select(t => t.adapter.SchemaId));
        }
        foreach (var pair in entities)
            if (pair.Value != null && Adapters.Resolve(pair.Value) != null && !seen.Contains(pair.Key))
                throw new InvalidDataException($"Snapshot omitted bound typed entity {pair.Key}");
        // Power propagation can change dependent lamps. Apply generators before their consumers.
        var stats = Apply(states.OrderByDescending(s => s.Payloads.Any(p => p.Schema == WorldStateSchemas.Generator)), true, out _, true);
        if (stats.Applied + stats.Missing != states.Length) throw new InvalidDataException("Incomplete snapshot application");
        foreach (var state in states)
        {
            if (state.Payloads.Length == 0) continue;
            var id = new EntityId(state.Value, state.Persistent);
            if (optionalMissing.Contains(id)) continue;
            var actual = CaptureStatePayloads(id, entities[id]);
            foreach (var p in state.Payloads)
                if (!actual.Any(a => a.Schema == p.Schema && BytesEqual(a.Data, p.Data)))
                    throw new InvalidDataException($"Typed snapshot readback failed entity={id} schema={p.Schema}");
        }
        LogTypedSnapshot(states, "verified");
        return stats;
    }

    private static void LogTypedSnapshot(EntityStateWire[] states, string stage)
    {
        var counts = new int[9];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var state in states)
        foreach (var p in state.Payloads)
        {
            counts[p.Schema]++;
            writer.Write(state.Value); writer.Write(state.Persistent); writer.Write(p.Schema); writer.Write(p.Data);
        }
        using var hash = System.Security.Cryptography.SHA256.Create();
        var digest = BitConverter.ToString(hash.ComputeHash(stream.ToArray())).Replace("-", "");
        DarkwoodAdapterRuntime.LogMessage($"[TYPED] {stage} Character={counts[1]} Door={counts[2]} Window={counts[3]} Item={counts[4]} BearTrap={counts[5]} Generator={counts[7]} Light={counts[8]} sha256={digest}");
    }
    private static bool IsStateThrottled(EntityStatePayload[] payloads) { foreach (var p in payloads) if (StateThrottledSchemas.Contains(p.Schema)) return true; return false; }
    private static EntityStateWire AttachPayloads(EntityStateWire baseWire, EntityStatePayload[] payloads)
    { return payloads == null || payloads.Length == 0 ? baseWire : new EntityStateWire(baseWire.Value, baseWire.Persistent, baseWire.Kind, baseWire.X, baseWire.Y, baseWire.Z, baseWire.Qx, baseWire.Qy, baseWire.Qz, baseWire.Qw, baseWire.Health, baseWire.StateA, baseWire.StateB, baseWire.Flags, baseWire.Animation, baseWire.Frame, baseWire.Revision, payloads); }
    // P0-I（决策：AuthorityReplayScope 进入时也置 ApplyingRemote，防止 Replay 内原版交互再发 Intent）。
    public void BeginRemoteApply()=>ApplyingRemote=true;
    public void EndRemoteApply()=>ApplyingRemote=false;
    // P0-2/P0-3：实体已销毁（Unity destroyed/missing）的限频诊断（每实体每 10s 打一次，避免刷屏）。
    private readonly Dictionary<EntityId,float> staleLoggedAt=new Dictionary<EntityId,float>();
    // P1：per-kind 同步统计（0=未知 1=Character 2=Door 3=Window 4=Item 5=Inventory）。Host 用 Changed/Sent；Client 用 Received/Applied/Missing。
    public readonly long[] KindChanged=new long[6], KindSent=new long[6], KindReceived=new long[6], KindApplied=new long[6], KindMissing=new long[6];
    public void ResetKindDiagnostics(){for(var i=0;i<6;i++){KindChanged[i]=0;KindSent[i]=0;KindReceived[i]=0;KindApplied[i]=0;KindMissing[i]=0;}}
    /// <summary>只读快照枚举，允许调用期间 unregister/ForceDespawn（P0-2：禁止在遍历中删除字典）。</summary>
    public KeyValuePair<EntityId,Component>[] EntitySnapshot()=>entities.ToArray();
    private bool IsStale(Component component)=>component==null||component.gameObject==null;
    /// <summary>限频 stale/异常诊断。componentName 可为 null（对象已无法解析）。</summary>
    private void LogStale(EntityId id,Component component,string context,Exception? error,string? componentName=null,string? componentType=null)
    {
        if(Time.realtimeSinceStartup < (staleLoggedAt.TryGetValue(id,out var at)?at:0f))return;
        staleLoggedAt[id]=Time.realtimeSinceStartup+10f;
        var name=componentName??(component!=null?component.name:"?");
        var type=componentType??(component!=null?component.GetType().Name:"?");
        var logger=DarkwoodAdapterRuntime.Instance?.log;
        if(error!=null)logger?.LogWarning($"[SYNC] {context} 异常（限频）：id={id} type={type} name={name} persistent={id.IsPersistent} {error.GetType().Name}: {error.Message}");
        else logger?.LogWarning($"[SYNC] stale capture：id={id} type={type} name={name} persistent={id.IsPersistent}");
    }
    private readonly HashSet<EntityId> stalePending=new HashSet<EntityId>();
    // P0-B：Host 权威实体被游戏 Destroy 后绝对不允许 silent purge（不然客户端永久保留幽灵对象）。
    // 改为排队 authoritative despawn，随 TickHost 的 EntityDelta.Despawns 广播后本地 unregister。
    private readonly List<EntityStateWire> pendingAuthoritativeDespawns=new List<EntityStateWire>();
    private void QueueAuthoritativeDespawn(EntityId id)
    {
        if(id.IsPersistent==false)return; // runtime 实体由 RuntimeEntityService.BroadcastDespawn 管（P0-A）
        if(!stalePending.Add(id))return;
        EntityStateWire wire;
        if(last.TryGetValue(id,out var known))wire=new EntityStateWire(known.Value,known.Persistent,known.Kind,known.X,known.Y,known.Z,known.Qx,known.Qy,known.Qz,known.Qw,known.Health,known.StateA,known.StateB,known.Flags,known.Animation,known.Frame,++revision,known.StateSchema,known.ExtraState);
        else wire=new EntityStateWire(id.Value,id.IsPersistent,0,0,0,0,0,0,0,1,0,0,0,0,string.Empty,0,++revision);
        pendingAuthoritativeDespawns.Add(wire);
        LogStale(id,null,"QueueAuthoritativeDespawn",null);
    }
    /// <summary>取出待广播的权威 Despawn（随 EntityDelta.Despawns 下发），并完成 Host 本地 unregister。调用方负责真正发送。</summary>
    public EntityStateWire[] TakePendingAuthoritativeDespawns()
    {
        if(pendingAuthoritativeDespawns.Count==0)return Array.Empty<EntityStateWire>();
        var a=pendingAuthoritativeDespawns.ToArray();
        pendingAuthoritativeDespawns.Clear();
        foreach(var wire in a){var id=new EntityId(wire.Value,wire.Persistent);entities.Remove(id);bindings.Remove(id);last.Remove(id);targets.Remove(id);lastInventories.Remove(id);ForgetOwnerRefs(id);}
        stalePending.Clear();
        return a;
    }
    /// <summary>只读枚举（Combat 等调用方用；遍历时不得修改集合——用 EntitySnapshot()）。</summary>
    public IEnumerable<KeyValuePair<EntityId,Component>> AllEntities=>entities;
    /// <summary>World State Adapter registry（typed 业务状态；Capture 时附加、Apply 时调用）。</summary>
    public WorldStateAdapterRegistry Adapters { get; } = new WorldStateAdapterRegistry();
    public void Rebuild(DarkwoodEntityScanner scanner){RestoreSimulation();entities.Clear();bindings.Clear();last.Clear();targets.Clear();lastInventories.Clear();containerRevisions.Clear();ownerRefs.Clear();lastStateSync.Clear();deadCharacters.Clear();foreach(var c in scanner.ScanScene()){var id=scanner.ToPersistentId(c);if(!entities.ContainsKey(id))entities[id]=c;}}
    /// <summary>用主机权威注册表同一份扫描结果构建复制状态（避免 registry 与 replication 各扫一次）。</summary>
    public void Rebuild(System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<EntityId, Component>> pairs){RestoreSimulation();entities.Clear();bindings.Clear();last.Clear();targets.Clear();lastInventories.Clear();containerRevisions.Clear();ownerRefs.Clear();lastStateSync.Clear();deadCharacters.Clear();foreach(var pair in pairs)if(!entities.ContainsKey(pair.Key))entities[pair.Key]=pair.Value;}
    public EntityStateWire[] CaptureAll(bool updateBaseline = true)
    {
        ownerRefs.Clear();
        var states = new List<EntityStateWire>();
        foreach (var pair in entities.ToArray())
        {
            var component = pair.Value;
            if (IsStale(component)) { QueueAuthoritativeDespawn(pair.Key); continue; }
            // 并发快照沿用该实体最后广播的版本，不抬高新客户端的 stale 门槛。
            var rev = !updateBaseline && last.TryGetValue(pair.Key, out var old) ? old.Revision : NextRevision(pair.Key);
            EntityStateWire state;
            try { state = CaptureState(pair.Key, component, rev); }
            catch (Exception error) { LogStale(pair.Key, component, "CaptureAll", error); throw; }
            states.Add(state);
        }
        var snapshot = states.ToArray();
        LogTypedSnapshot(snapshot, "captured");
        if (updateBaseline) foreach (var state in snapshot) last[new EntityId(state.Value, state.Persistent)] = state;
        return snapshot;
    }

    public EntityStateWire[] CaptureDeltas()
    {
        var result = new List<EntityStateWire>();
        foreach (var pair in entities.ToArray())
        {
            var id = pair.Key;
            if (IsStale(pair.Value)) { QueueAuthoritativeDespawn(id); continue; }
            if (lastStateSync.TryGetValue(id, out var at) && Time.unscaledTime - at < StateSyncIntervalSeconds) continue;
            try
            {
                var known = last.TryGetValue(id, out var old);
                var state = CaptureState(id, pair.Value, known ? old.Revision + 1 : NextRevision(id));
                if (!(pair.Value is Item item && item.draggable) && IsStateThrottled(state.Payloads)) lastStateSync[id] = Time.unscaledTime;
                if (known && !Changed(old, state)) continue;
                result.Add(state);
                last[id] = state;
                KindSent[state.Kind]++; KindChanged[state.Kind]++;
            }
            catch (Exception error) { LogStale(id, pair.Value, "CaptureDeltas", error); }
        }
        LastDeltaChangedCount = LastDeltaSentCount = result.Count;
        return result.ToArray();
    }
    public void Apply(IEnumerable<EntityStateWire> states,bool immediate){Apply(states,immediate,out _);}
    public ApplyStats Apply(IEnumerable<EntityStateWire> states,bool immediate,out ApplyStats stats, bool strictPayload = false)
    {
        stats=new ApplyStats();ApplyingRemote=true;
        try
        {
            foreach(var s in states)
            {
                stats.Received++;DeltaReceived++;KindReceived[s.Kind]++;
                var id=new EntityId(s.Value,s.Persistent);
                if(!entities.TryGetValue(id,out var component)||IsStale(component)){stats.RecordMissing(DescribeMissing(id,s),s.Kind);DeltaMissing++;KindMissing[s.Kind]++;continue;}
                if(last.TryGetValue(id,out var old)&&s.Revision<old.Revision){stats.Stale++;continue;}
                try
                {
                    DarkwoodEntityStateAdapter.Apply(component,s,immediate,frozen,deadCharacters);
                    if (s.Payloads != null && s.Payloads.Length > 0)
                    {
                        foreach (var payload in s.Payloads) ApplyStatePayload(id, component, payload, strictPayload);
                    }
                }
                catch(Exception error){LogStale(id,component,"Apply",error);if(strictPayload)throw;continue;}
                targets[id]=s;last[id]=s;stats.Applied++;DeltaApplied++;KindApplied[s.Kind]++;
            }
        }
        finally{ApplyingRemote=false;}
        return stats;
    }
    private void ApplyStatePayload(EntityId id, Component primary, EntityStatePayload payload, bool strict)
    {
        TypedWorldState.Validate(payload.Schema, payload.Data);
        Component target = primary;
        try
        {
            var adapter = Adapters.ResolveBySchema(payload.Schema);
            if (adapter == null) { if (strict) throw new InvalidOperationException("missing payload adapter"); return; }
            if (!adapter.CanHandle(primary))
            {
                // owner-binding：schema 对应注册型组件类型（Generator/Light 等）挂在绑定根上 → 定位后 apply。
                var ownerType = Adapters.ComponentTypeForSchema(payload.Schema);
                if (ownerType == null) { if (strict) throw new InvalidOperationException("unknown payload owner"); return; }
                var owner = primary.GetComponentInChildren(ownerType, true);
                if (owner == null) { if (strict) throw new InvalidOperationException("missing payload owner"); return; }
                target = owner;
            }
            adapter.Apply(target, payload.Data);
        }
        catch (Exception error) { LogStale(id, target, "ApplyStatePayload", error); if (strict) throw; }
    }
    private string DescribeMissing(EntityId id,EntityStateWire s)
    {
        if(descriptorByEntity.TryGetValue(id,out var entry))return $"{id} kind={s.Kind} name={entry.ObjectName} {entry.Describe()}";
        return $"{id} kind={s.Kind} (no binding descriptor)";
    }
    public long DeltaReceived {get;private set;}
    public long DeltaApplied {get;private set;}
    public long DeltaMissing {get;private set;}
    public int LastDeltaChangedCount {get;private set;}
    public int LastDeltaSentCount {get;private set;}
    public void ResetDeltaDiagnostics(){DeltaReceived=0;DeltaApplied=0;DeltaMissing=0;}
    private readonly Dictionary<EntityId,EntityBindingEntryWire> descriptorByEntity=new Dictionary<EntityId,EntityBindingEntryWire>();
    public void Interpolate(float factor){foreach(var pair in targets){if(!entities.TryGetValue(pair.Key,out var c)||c==null||!(c is Character))continue;var s=pair.Value;c.transform.position=Vector3.Lerp(c.transform.position,new Vector3(s.X,s.Y,s.Z),Mathf.Clamp01(factor));c.transform.rotation=Quaternion.Slerp(c.transform.rotation,new Quaternion(s.Qx,s.Qy,s.Qz,s.Qw),Mathf.Clamp01(factor));}}
    internal int DiscardSimulationOnQuit()
    {
        // Unity may have disposed AstarPath already. Re-enabling AIPath here starts
        // new searches from OnEnable while the scene is being torn down.
        frozen.Clear();
        deadCharacters.Clear();
        return World.CharacterProxyStateStore.DiscardOnApplicationQuit();
    }

    public void RestoreSimulation(){/* P0 阶段 2：统一由代理状态仓库恢复（按原始 Enabled/Rigidbody 状态、幂等），frozen 仅清空集合 */World.CharacterProxyStateStore.RestoreAll();frozen.Clear();foreach(var c in deadCharacters)if(c!=null)c.enabled=true;deadCharacters.Clear();}
    public EntityStateWire[] Snapshot(bool updateBaseline = true) => CaptureAll(updateBaseline);

    /// <summary>阶段二：事件即时广播用——对单个已绑定实体 Capture（更新 last 表）并返回 wire；未绑定/失效返回 null。</summary>
    public EntityStateWire? CaptureNow(EntityId id)
    {
        if (!entities.TryGetValue(id, out var component) || IsStale(component)) return null;
        EntityStateWire state;
        try { state = CaptureState(id, component, NextRevision(id)); }
        catch (Exception error) { LogStale(id, component, "CaptureNow", error); return null; }
        last[id] = state;
        return state;
    }
    public InventoryStateMessage[] CaptureInventorySnapshot(bool updateBaseline = true)
    {
        var list = new List<InventoryStateMessage>();
        foreach (var pair in entities.ToArray())
        {
            var component = pair.Value;
            if (IsStale(component)) { QueueAuthoritativeDespawn(pair.Key); continue; }
            if (!(component is Inventory inventory) || !DarkwoodEntityStateAdapter.IsShared(inventory)) continue;
            containerRevisions.TryGetValue(pair.Key, out var current);
            var rev = current == 0 ? 1u : current;
            InventoryStateMessage message;
            try { message = DarkwoodEntityStateAdapter.CaptureInventory(pair.Key, inventory, rev); }
            catch (Exception error) { LogStale(pair.Key, inventory, "CaptureInventorySnapshot", error); throw; }
            list.Add(message);
            if (updateBaseline) { lastInventories[pair.Key] = message; containerRevisions[pair.Key] = rev; }
        }
        return list.ToArray();
    }
    public InventoryStateMessage[] CaptureInventoryDeltas(){var list=new List<InventoryStateMessage>();foreach(var pair in entities.ToArray()){var component=pair.Value;if(IsStale(component)){QueueAuthoritativeDespawn(pair.Key);continue;}if(!(component is Inventory inventory)||!DarkwoodEntityStateAdapter.IsShared(inventory))continue;InventoryStateMessage previous=default!;bool hadPrevious=false;InventoryStateMessage next;try{hadPrevious=lastInventories.TryGetValue(pair.Key,out previous);uint current; containerRevisions.TryGetValue(pair.Key, out current); var rev = (uint)(current + 1); next=DarkwoodEntityStateAdapter.CaptureInventory(pair.Key,inventory,rev);}catch(Exception error){LogStale(pair.Key,inventory,"CaptureInventoryDeltas",error);continue;}if(!hadPrevious||!DarkwoodEntityStateAdapter.SlotsEqual(previous.Slots,next.Slots)){list.Add(next);lastInventories[pair.Key]=next;uint current; containerRevisions.TryGetValue(pair.Key, out current); containerRevisions[pair.Key]=(uint)(current+1);}}return list.ToArray();}
    public InventoryStateMessage[] CaptureInventories()=>CaptureInventorySnapshot();
    public bool Apply(InventoryStateMessage message){var id=new EntityId(message.Value,message.Persistent);if(!entities.TryGetValue(id,out var component)||!(component is Inventory inventory)||!DarkwoodEntityStateAdapter.IsShared(inventory))return false;if(lastInventories.TryGetValue(id,out var previous)&&message.Revision<previous.Revision)return true;var slots=new DarkwoodInventorySlot[message.Slots.Length];for(var i=0;i<slots.Length;i++){var s=message.Slots[i];slots[i]=new DarkwoodInventorySlot{Type=s.Type,Amount=s.Amount,Durability=s.Durability,Quality=s.Quality,Recipe=s.Recipe};}ApplyingRemote=true;try{DarkwoodInventoryAdapter.Apply(inventory,slots);lastInventories[id]=message;// v0.9.2 P0-2：让 containerRevisions 跟随 Apply 的 revision（不再从全局 revision 推）
        containerRevisions[id]=(uint)message.Revision;return true;}catch(Exception error){LogStale(id,inventory,"Apply(Inventory)",error);return false;}finally{ApplyingRemote=false;}}
    public bool TryGetInventoryState(EntityId id,out InventoryStateMessage state){if(entities.TryGetValue(id,out var component)&&component is Inventory inventory){state=DarkwoodEntityStateAdapter.CaptureInventory(id,inventory,GetContainerRevision(id));return true;}state=default;return false;}
    // v0.9.2 P0-2/P0-3：CaptureAuthoritativeInventory 写回 containerRevisions（不再写全局 revision）；新增重载 cid + newRevision 用于冲突 reconcile
    public InventoryStateMessage CaptureAuthoritativeInventory(EntityId id){
        if(!entities.TryGetValue(id,out var component)||!(component is Inventory inventory))throw new InvalidOperationException("Inventory entity does not exist.");
        uint current; containerRevisions.TryGetValue(id, out current); var nextRevision = (uint)(current + 1);
        var message=DarkwoodEntityStateAdapter.CaptureInventory(id,inventory,nextRevision);lastInventories[id]=message;containerRevisions[id]=nextRevision;return message;
    }
    public InventoryStateMessage CaptureAuthoritativeInventoryWithRevision(EntityId id, uint newRevision){
        if(!entities.TryGetValue(id,out var component)||!(component is Inventory inventory))throw new InvalidOperationException("Inventory entity does not exist.");
        var message=DarkwoodEntityStateAdapter.CaptureInventory(id,inventory,newRevision);lastInventories[id]=message;containerRevisions[id]=newRevision;return message;
    }
    public uint GetContainerRevision(EntityId id){uint v; return containerRevisions.TryGetValue(id, out v) ? v : 0;}
    public uint EnsureContainerRevision(EntityId id){uint v; if(containerRevisions.TryGetValue(id, out v)) return v; containerRevisions[id]=1; return 1;}
    public uint IncrementContainerRevision(EntityId id){uint v; if(!containerRevisions.TryGetValue(id, out v)) v=0; var nv=(uint)(v+1); containerRevisions[id]=nv; return nv;}
    // v0.9.2 P0-3：仅当实体存在时返回 true；不抛异常；用于 reconcile/广播
    public bool TryCaptureAuthoritativeInventory(EntityId id, out InventoryStateMessage message)
        => TryGetInventoryState(id, out message);
    public InventoryStateMessage CaptureAuthoritativeInventory(Inventory inventory){if(inventory==null)throw new ArgumentNullException(nameof(inventory));var tempId=new EntityId(0,false);var message=DarkwoodEntityStateAdapter.CaptureInventory(tempId,inventory,++revision);return message;}

    /// <summary>为运行时容器（不在 entities 注册表内）捕获库存状态，用于 RuntimeEntitySpawn 的 InitialState。</summary>
    public InventoryStateMessage CaptureInventoryState(Inventory inventory,ulong value){if(inventory==null)throw new ArgumentNullException(nameof(inventory));return DarkwoodEntityStateAdapter.CaptureInventory(new EntityId(value,false),inventory,++revision);}

    /// <summary>把运行时实体（敌人代理等）注册进 entities，使其自动纳入 15Hz delta 捕获/应用。</summary>
    public void RegisterRuntimeEntity(EntityId id,Component component){if(entities.ContainsKey(id))return;entities[id]=component;bindings[id]=WorldEntityBinding.FromComponent(id,component);}

    /// <summary>注册完整绑定（掉落物/容器/敌人等组件群）。</summary>
    public void RegisterBinding(WorldEntityBinding binding){if(entities.ContainsKey(binding.Id))return;entities[binding.Id]=binding.Primary;bindings[binding.Id]=binding;}

    /// <summary>统一实体查找：任意 EntityId 返回绑定（持久实体自动构造单组件绑定）。</summary>
    public bool TryGetBinding(EntityId id,out WorldEntityBinding binding){if(bindings.TryGetValue(id,out binding!))return true;if(entities.TryGetValue(id,out var component)){binding=WorldEntityBinding.FromComponent(id,component);return true;}binding=null;return false;}
    public bool TryGetItem(EntityId id,out Item item){if(TryGetBinding(id,out var binding)&&binding.Item!=null){item=binding.Item;return true;}item=null;return false;}
    public bool TryGetInventory(EntityId id,out Inventory inventory){if(TryGetBinding(id,out var binding)&&binding.Inventory!=null){inventory=binding.Inventory;return true;}inventory=null;return false;}
    public bool TryGetCharacter(EntityId id,out Character character){if(TryGetBinding(id,out var binding)&&binding.Character!=null){character=binding.Character;return true;}character=null;return false;}

    /// <summary>移除运行时实体的注册（Despawn 后不再参与 delta）。</summary>
    public void UnregisterRuntimeEntity(EntityId id){entities.Remove(id);bindings.Remove(id);last.Remove(id);targets.Remove(id);lastInventories.Remove(id);ForgetOwnerRefs(id);}
    /// <summary>枚举全部注册实体（持久销毁检测用；调用方不得在遍历时修改）。</summary>
    public IEnumerable<KeyValuePair<EntityId,Component>> Entities(){foreach(var pair in entities)yield return pair;}
    /// <summary>实体已被游戏销毁（夹子拆除/物品拾取等）——构造 Despawn 状态并移出注册表。</summary>
    public EntityStateWire ForceDespawn(EntityId id)
    {
        if(!entities.ContainsKey(id))throw new InvalidOperationException("Entity does not exist.");
        var nextRevision=last.TryGetValue(id,out var known)?known.Revision+1:++revision;
        var wire=new EntityStateWire(id.Value,id.IsPersistent,known.Kind,known.X,known.Y,known.Z,known.Qx,known.Qy,known.Qz,known.Qw,known.Health,known.StateA,known.StateB,(byte)(known.Flags&~16),known.Animation,known.Frame,nextRevision);
        entities.Remove(id);bindings.Remove(id);last.Remove(id);targets.Remove(id);lastInventories.Remove(id);ForgetOwnerRefs(id);
        return wire;
    }
    public void ApplyDespawns(IEnumerable<EntityStateWire> states)
    {
        foreach (var s in states)
        {
            var id = new EntityId(s.Value, s.Persistent);
            if (!entities.TryGetValue(id, out var component) && !bindings.TryGetValue(id, out _)) continue;
            if (component != null && component is Character character) frozen.Remove(character);
            // P0-E：先 100% 无条件收敛注册表（Unity 对象死了也必须清 EntityId），再 best-effort 视觉清理。
            var bindingRoot = (UnityEngine.Object)null;
            var bindingRootAlive = false;
            try { if (bindings.TryGetValue(id, out var binding2) && binding2.Root != null) { bindingRoot = binding2.Root; bindingRootAlive = true; } } catch (Exception) { }
            entities.Remove(id); bindings.Remove(id); targets.Remove(id); last.Remove(id); lastInventories.Remove(id); ForgetOwnerRefs(id);
            var componentAlive = component != null;
            var visualDisabled = false;
            var root = (UnityEngine.GameObject)null;
            try { if (bindingRootAlive && bindingRoot) root = (UnityEngine.GameObject)bindingRoot; } catch (Exception) { }
            try { if (root == null && component != null) root = component.gameObject; } catch (Exception) { }
            try { if (root != null) { root.SetActive(false); visualDisabled = true; } } catch (Exception error) { DarkwoodAdapterRuntime.Instance?.log?.LogWarning($"[WORLD-LIFE] despawn 视觉清理失败（已忽略）：id={id} {error.Message}"); }
            DarkwoodAdapterRuntime.Instance?.log?.LogInfo($"[WORLD-LIFE] despawn applied id={id} componentAlive={componentAlive} bindingRootAlive={bindingRootAlive} visualDisabled={visualDisabled}");
        }
    }
    public bool TryGetComponent(EntityId id,out Component component)=>entities.TryGetValue(id,out component!);
    /// <summary>Captures and commits fresh revisions for the given components (immediate authoritative broadcast helper).</summary>
    public EntityStateWire[] CaptureEntities(IEnumerable<Component> components)
    {
        var result=new List<EntityStateWire>();
        foreach(var component in components)
        {
            if(component==null||component.gameObject==null)continue;
            if(!TryGetId(component,out var id))continue;
            var state=CaptureState(id,entities[id],NextRevision(id));
            last[id]=state;targets[id]=state;
            result.Add(state);
        }
        return result.ToArray();
    }
    public bool TryGetId(Component component,out EntityId id)
    {
        foreach(var pair in bindings)
        {
            var b=pair.Value;
            if(ReferenceEquals(b.Primary,component)||ReferenceEquals(b.Item,component)||ReferenceEquals(b.Inventory,component)||ReferenceEquals(b.Character,component)){id=pair.Key;return true;}
        }
        foreach(var pair in entities)if(ReferenceEquals(pair.Value,component)){id=pair.Key;return true;}
        id=default;return false;
    }
    public bool TryGetState(EntityId id,out EntityStateWire state){if(entities.TryGetValue(id,out var component)){state=CaptureState(id,component,last.TryGetValue(id,out var known)?known.Revision:0);return true;}state=default;return false;}
    public EntityStateWire MarkDespawned(EntityId id){if(!entities.TryGetValue(id,out var component))throw new InvalidOperationException("Entity does not exist.");var nextRevision=last.TryGetValue(id,out var known)?known.Revision+1:++revision;var state=DarkwoodEntityStateAdapter.Capture(id,component,nextRevision);component.gameObject.SetActive(false);state=new EntityStateWire(state.Value,state.Persistent,state.Kind,state.X,state.Y,state.Z,state.Qx,state.Qy,state.Qz,state.Qw,state.Health,state.StateA,state.StateB,(byte)(state.Flags&~16),state.Animation,state.Frame,nextRevision);last[id]=state;targets.Remove(id);return state;}
    /// <summary>客户端：按主机权威描述符显式绑定本地组件（替代本地 hash 注册表）。
    /// 绑定后 entities/bindings 的键即主机权威 EntityId；ActionRequest 经 TryGetId 自然使用权威 ID。</summary>
    public void BindFromManifest(EntityBindingEntryWire[] entries, EntityBindingOutcome outcome, Component[] localCandidates)
    {
        RestoreSimulation();
        entities.Clear();bindings.Clear();last.Clear();targets.Clear();lastInventories.Clear();containerRevisions.Clear();ownerRefs.Clear();lastStateSync.Clear();deadCharacters.Clear();descriptorByEntity.Clear();
        foreach (var descriptor in entries)
            descriptorByEntity.Add(new EntityId(descriptor.EntityValue, true), descriptor);
        foreach(var pair in outcome.Pairs)
        {
            var entry=entries[pair.EntryIndex];
            var component=localCandidates[pair.LocalIndex];
            if(component==null||component.gameObject==null)continue;
            var id=new EntityId(entry.EntityValue,true);
            entities[id]=component;
            bindings[id]=WorldEntityBinding.FromComponent(id,component);
        }
    }
    /// <summary>客户端：绑定完成后冻结未匹配到任何权威 ID 的本地 Character（禁止静默本地模拟）。</summary>
    public void FreezeUnboundCharacters(Component[] localCandidates)
    {
        foreach(var component in localCandidates)
        {
            if(!(component is Character character)||character is Player)continue;
            if(!TryGetId(character,out _)&&frozen.Add(character)){character.enabled=false;if(character.AIpath!=null)character.AIpath.enabled=false;}
        }
    }
    public int RegistryGeneration {get;private set;}
    public int BoundEntityCount => entities.Count;
    /// <summary>注册表代际换代：清空全部绑定与状态（收到新 generation manifest / 场景切换时）。</summary>
    public void BeginNewGeneration(int generation){RegistryGeneration=generation;RestoreSimulation();entities.Clear();bindings.Clear();last.Clear();targets.Clear();lastInventories.Clear();containerRevisions.Clear();ownerRefs.Clear();lastStateSync.Clear();deadCharacters.Clear();descriptorByEntity.Clear();ResetDeltaDiagnostics();}
    public bool TryGetDescriptor(EntityId id,out EntityBindingEntryWire entry)=>descriptorByEntity.TryGetValue(id,out entry);
    /// <summary>枚举已绑定的权威描述符（主机快照缺失诊断用）。</summary>
    public IEnumerable<EntityBindingEntryWire> BoundDescriptors=>descriptorByEntity.Values;
    /// <summary>Diagnostic: describes the client's best matching candidates for a failed snapshot inventory binding.</summary>
    public string DescribeNearestInventory(InventoryStateMessage message)
    {
        var shared=0;var sameType=0;var sameName=0;var bestType=float.MaxValue;var bestName=float.MaxValue;string? bestTypeName=null;string? bestNameName=null;
        foreach(var pair in entities)
        {
            if(!(pair.Value is Inventory candidate)||!DarkwoodEntityStateAdapter.IsShared(candidate))continue;
            shared++;
            var p=candidate.transform.position;var dx=p.x-message.X;var dy=p.y-message.Y;var dz=p.z-message.Z;var distance=dx*dx+dy*dy+dz*dz;
            if((int)candidate.invType==message.InventoryType){sameType++;if(distance<bestType){bestType=distance;bestTypeName=candidate.name;}}
            if(message.Name.Length>0&&string.Equals(candidate.name,message.Name,StringComparison.Ordinal)){sameName++;if(distance<bestName){bestName=distance;bestNameName=candidate.name;}}
        }
        var typeInfo=sameType>0?$"（最近 {bestTypeName??"-"} {Mathf.Sqrt(bestType):F1}m）":"（无）";
        var nameInfo=sameName>0?$"（最近 {bestNameName??"-"} {Mathf.Sqrt(bestName):F1}m）":"（无）";
        return $"共享={shared}，同类型={sameType}{typeInfo}，同名={sameName}{nameInfo}";
    }
    public int SharedInventoryCount{get{var count=0;foreach(var pair in entities)if(pair.Value is Inventory inventory&&DarkwoodEntityStateAdapter.IsShared(inventory))count++;return count;}}
    private static bool Changed(EntityStateWire a, EntityStateWire b)=>Math.Abs(a.X-b.X)>.01f||Math.Abs(a.Y-b.Y)>.01f||Math.Abs(a.Z-b.Z)>.01f||Math.Abs(a.Qx-b.Qx)>.001f||Math.Abs(a.Qy-b.Qy)>.001f||Math.Abs(a.Qz-b.Qz)>.001f||Math.Abs(a.Qw-b.Qw)>.001f||Math.Abs(a.Health-b.Health)>.01f||a.StateA!=b.StateA||a.StateB!=b.StateB||a.Flags!=b.Flags||a.Frame!=b.Frame||a.Animation!=b.Animation||StatePayloadsChanged(a,b);
    /// <summary>owner-binding 多 payload：逐项比 schema+data（空 payload 视作无变化）。</summary>
    private static bool StatePayloadsChanged(EntityStateWire a, EntityStateWire b)
    {
        var pa = a.Payloads; var pb = b.Payloads;
        if (pa.Length != pb.Length) return true;
        for (var i = 0; i < pa.Length; i++) if (pa[i].Schema != pb[i].Schema || !BytesEqual(pa[i].Data, pb[i].Data)) return true;
        return false;
    }
    private static bool BytesEqual(byte[] a,byte[] b){if(a==null||b==null)return a==b;if(a.Length!=b.Length)return false;for(var i=0;i<a.Length;i++)if(a[i]!=b[i])return false;return true;}
}
