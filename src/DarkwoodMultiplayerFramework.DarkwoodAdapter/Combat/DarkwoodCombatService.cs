using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// 所有权拆分：战斗服务——拥有血量 / 倒地 / 怪物伤害 / 攻击锚点 / 无敌时间 / 营救会话。
/// 所有 Combat/Rescue 状态从 Runtime 迁入；外部只能通过公开方法交互。
/// </summary>
public sealed class DarkwoodCombatService
{
    private readonly IMultiplayerRuntimeHost runtime;

    // ── 血量 / 倒地 ──
    private readonly Dictionary<int, float> peerHealths = new Dictionary<int, float>();
    private readonly Dictionary<int, float> peerMaxHealths = new Dictionary<int, float>();
    private readonly Dictionary<int, bool> peerDowned = new Dictionary<int, bool>();
    private readonly Dictionary<int, float> nextGuestHitAllowed = new Dictionary<int, float>();
    private bool hostDownedLocal;
    private bool allDownedHandled;
    private float nextMonsterDamageScan;
    private float nextHealthHeartbeat;
    private float lastBroadcastHostHealth = float.MaxValue;

    // ── 攻击 ──
    private readonly Dictionary<int, float> nextAttackAllowed = new Dictionary<int, float>();
    private readonly Dictionary<int, GameObject> remoteAttackAnchors = new Dictionary<int, GameObject>();
    private float localInvulUntil;
    private Player? protectedPlayer;
    private bool localDownConfirmed;

    // ── 营救 ──
    private RescueHold? activeRescue;
    private readonly HashSet<int> waitingForUprightPose = new();
    private bool localHold;
    private float nextPulse;
    private float lastProgressAt;
    private float nextRescueBroadcast;
    private RescueProgressMessage lastRescueProgress;

    // ── 常量 ──
    private const float MonsterDamageScanInterval = 0.25f;
    private const float MonsterHitCooldown = 0.5f;
    private const float MonsterReach = 1.6f;
    private const float ReviveInvulnerableSeconds = 3f;
    private const float PostDownedEndingDelay = 2f;
    private const float MeleeReach = 1.6f;
    private const float MeleeConeDot = 0.3f;

    internal DarkwoodCombatService(IMultiplayerRuntimeHost runtime) => this.runtime = runtime;

    public bool HostDownedLocal => hostDownedLocal;
    public RescueProgressMessage LastRescueProgress => lastRescueProgress;

    // 主机侧对外（peer 就绪初始化 / 存档点）
    public void RegisterPeer(int peer, float maxHealth)
    {
        peerHealths[peer] = maxHealth;
        peerMaxHealths[peer] = maxHealth;
        peerDowned[peer] = false;
    }

    // A guest can die locally (e.g. poison). Downed is a one-way report. A standing pose
    // cannot revive a guest, and pre-revive poses may still be in flight after success.
    internal byte AcceptPeerPose(int peer, float maxHealth, byte flags)
    {
        if (maxHealth > 0f && !float.IsInfinity(maxHealth)) peerMaxHealths[peer] = maxHealth;
        var down = IsDown(peer);
        if ((flags & PlayerPoseFlags.Downed) == 0) waitingForUprightPose.Remove(peer);
        else if (!down && !waitingForUprightPose.Contains(peer))
        {
            DownGuest(peer);
            down = true;
        }
        return down ? PlayerPoseFlags.Downed : (byte)(flags & ~PlayerPoseFlags.Downed);
    }

    internal bool IsDown(int id) => id == 0 ? hostDownedLocal : peerDowned.TryGetValue(id, out var down) && down;

    private void DownGuest(int peer)
    {
        peerDowned[peer] = true;
        peerHealths[peer] = 0f;
        BroadcastHealth(peer, 0f, PeerMaxHealth(peer), true);
        runtime.LogInfo($"[RESCUE] downed peer={peer}");
        CheckAllDowned();
    }

    public bool TryGetPeerHealth(int peer, out float health) => peerHealths.TryGetValue(peer, out health);
    public void SetPeerHealth(int peer, float health) => peerHealths[peer] = health;
    public float PeerMaxHealth(int peer) => peerMaxHealths.TryGetValue(peer, out var mh) && mh > 0f ? mh : 100f;

    /// <summary>攻击冷却检查+登记（信任模式限速）。返回 true 表示允许本次攻击。</summary>
    public bool TryConsumeAttack(int peer, float cooldownSeconds)
    {
        if (nextAttackAllowed.TryGetValue(peer, out var allowedAt) && Time.unscaledTime < allowedAt) return false;
        nextAttackAllowed[peer] = Time.unscaledTime + cooldownSeconds;
        return true;
    }

    /// <summary>玩家断线：清理其血量/倒地/攻击/营救状态，并复查全员倒地。</summary>
    public void OnPeerDisconnected(int peer)
    {
        if (activeRescue != null && (activeRescue.TargetId == peer || activeRescue.RescuerId == peer)) CancelRescue();
        waitingForUprightPose.Remove(peer);
        nextAttackAllowed.Remove(peer);
        peerHealths.Remove(peer);
        peerMaxHealths.Remove(peer);
        peerDowned.Remove(peer);
        nextGuestHitAllowed.Remove(peer);
        if (remoteAttackAnchors.TryGetValue(peer, out var anchor))
        {
            if (anchor != null) UnityEngine.Object.Destroy(anchor);
            remoteAttackAnchors.Remove(peer);
        }
        CheckAllDowned();
    }

    // ── 周期 ──
    public void TickHost()
    {
        if (RescueSuspended)
        {
            CancelRescue();
            return;
        }
        ScanGuestPerception();
        ScanMonsterDamage();
        SyncHostHealth();
        TickRescue();
        ExpireLocalInvulnerability();
    }

    public void TickClient() => ExpireLocalInvulnerability();

    private void ExpireLocalInvulnerability()
    {
        if (localInvulUntil > 0f && Time.unscaledTime >= localInvulUntil) EndRescueProtection();
    }

    private void EndRescueProtection()
    {
        if (protectedPlayer != null) protectedPlayer.invulnerable = false;
        protectedPlayer = null;
        localInvulUntil = 0f;
    }

    // ── 血量心跳 / 怪物伤害 ──
    private float nextObservation;
    private static bool HostileToPlayer(Character c)
    {
        if (c == null || !c.alive || c.dying || !c.isActiveAndEnabled || c.dummy || c.fakeCharacter ||
            c.enemyTypes == null || c.aggressiveness == Aggressiveness.neutral) return false;
        foreach (var faction in c.enemyTypes)
            if (faction != null && faction.faction == Faction.player && faction.attacks) return true;
        return false;
    }

    // Investigate a position only. The render-only avatar is not a vanilla CharBase:
    // passing its Transform to beAlerted would break native target checks.
    private void ScanGuestPerception()
    {
        if (runtime.ReadyPeers.Count == 0 || Time.time < nextObservation) return;
        nextObservation = Time.time + .4f;
        var peers = runtime.ReadyPeers.ToArray();
        foreach (var entry in runtime.Replication.AllEntities)
        {
            if (!(entry.Value is Character c) || !HostileToPlayer(c) || c.target != null || c.superTarget != null ||
                c.immobile || c.attacking || c.inBearTrap || c.eating || c.AIpath == null || !c.AIpath.enabled ||
                c.behaviour == Character.Behaviour.escaping || c.behaviour == Character.Behaviour.following) continue;
            var best = GuestObservation.None;
            var distance = float.PositiveInfinity;
            var selected = -1;
            var position = Vector3.zero;
            var vision = c.farViewDistance * c.aniSightRangeModifier;
            var hearing = c.deaf ? 0 : c.nearViewDistance;
            foreach (var peer in peers)
            {
                if (!runtime.Players.RemotePlayers.TryObserve(peer, out var avatar, out var flags, out var age)) continue;
                var sq = (avatar.position - c.transform.position).sqrMagnitude;
                var seen = !c.sleeping && sq <= vision * vision && c.isEnemyInSight(avatar.position)
                    && global::Core.canSee(c.transform, avatar);
                var observed = GuestPerception.Evaluate(sq, vision, hearing, seen, (flags & PlayerPoseFlags.Running) != 0,
                    peerDowned.TryGetValue(peer, out var down) && down, age);
                if (!GuestPerception.Prefer(observed, sq, peer, best, distance, selected)) continue;
                selected = peer; best = observed; position = avatar.position; distance = sq;
            }
            if (best == GuestObservation.Footsteps) c.heardSound(position, hearing, false, 1f);
            if (best != GuestObservation.Visible || c.aggressiveness != Aggressiveness.attackOnSight) continue;
            c.lastKnownTargetPosition = position;
            c.AIpath.setTarget(position);
            if (distance > MonsterReach * MonsterReach && c.behaviour != Character.Behaviour.running)
                c.setBehaviour(Character.Behaviour.running);
        }
    }

    private void ScanMonsterDamage()
    {
        if (!runtime.Session.IsHost || runtime.ReadyPeers.Count == 0 || Time.unscaledTime < nextMonsterDamageScan) return;
        nextMonsterDamageScan = Time.unscaledTime + MonsterDamageScanInterval;
        foreach (var pair in runtime.Replication.AllEntities)
        {
            var monster = pair.Value as Character;
            if (monster == null || !HostileToPlayer(monster) || monster.sleeping || monster.inBearTrap) continue;
            var monsterPosition = monster.transform.position;
            foreach (var peer in runtime.ReadyPeers.ToArray())
            {
                if (peerDowned.TryGetValue(peer, out var downed) && downed) continue;
                if (!runtime.Players.TryGetRemotePosition(peer, out var guestPosition)) continue;
                if (SqrDistance(monsterPosition, guestPosition) > MonsterReach * MonsterReach) continue;
                if (!runtime.Players.RemotePlayers.TryObserve(peer, out var avatar, out _, out _) ||
                    !global::Core.canSee(monster.transform, avatar)) continue;
                if (Time.unscaledTime < (nextGuestHitAllowed.TryGetValue(peer, out var allowed) ? allowed : 0f)) continue;
                nextGuestHitAllowed[peer] = Time.unscaledTime + MonsterHitCooldown;
                var monsterDamage = monster.sensorTypes != null && monster.sensorTypes.Count > 0 ? Mathf.Max(1, monster.sensorTypes[0].damage) : 5;
                var health = Mathf.Max(0f, peerHealths.TryGetValue(peer, out var current) ? current : 100f) - monsterDamage;
                peerHealths[peer] = health;
                var maxHealth = PeerMaxHealth(peer);
                if (health <= 0f) DownGuest(peer);
                else BroadcastHealth(peer, health, maxHealth, false);
            }
        }
    }

    private void SyncHostHealth()
    {
        if (!runtime.Session.IsHost || runtime.ReadyPeers.Count == 0) return;
        var player = Player.Instance;
        if (player == null) return;
        if (Mathf.Abs(lastBroadcastHostHealth - player.health) > 0.01f || Time.unscaledTime >= nextHealthHeartbeat)
        {
            lastBroadcastHostHealth = player.health;
            nextHealthHeartbeat = Time.unscaledTime + 1f;
            BroadcastHealth(0, player.health, player.maxHealth, hostDownedLocal);
        }
    }

    private void BroadcastHealth(int playerId, float health, float maxHealth, bool downed)
    {
        if (!runtime.Session.IsHost) return;
        var payload = ReplicationProtocolCodec.Encode(new PlayerHealthMessage(playerId, health, maxHealth, downed));
        foreach (var readyPeer in runtime.ReadyPeers.ToArray()) runtime.Queue(readyPeer, ProtocolMessageType.PlayerHealth, payload);
    }

    // ── 倒地 / 复活 ──
    public void OnLocalPlayerDowned()
    {
        if (DarkwoodDownedPatch.LocalDowned || DarkwoodDownedPatch.AllDowned) return;
        localDownConfirmed = false;
        DarkwoodDownedPatch.EnterLocalDowned();
        runtime.LogWarning("本地玩家倒地！等待队友营救……");
        if (runtime.Session.IsHost)
        {
            hostDownedLocal = true;
            var player = Player.Instance;
            BroadcastHealth(0, player != null ? player.health : 0f, player != null ? player.maxHealth : 100f, true);
            CheckAllDowned();
        }
    }

    public void ApplyIncomingPlayerHealth(PlayerHealthMessage health)
    {
        var myId = runtime.LocalPeerId;
        if (health.PlayerId != myId || runtime.Session.State != ConnectionState.Ready) return;
        var player = Player.Instance;
        if (player == null) return;
        if (health.Downed || health.Health <= 0f)
        {
            OnLocalPlayerDowned();
            localDownConfirmed = true;
        }
        else if (DarkwoodDownedPatch.LocalDowned)
        {
            // An older, non-lethal hit can still be in transit when we die locally.
            // TCP orders the host's down confirmation before its eventual revival.
            if (localDownConfirmed) ReviveLocal(health.Health);
        }
        else player.setHealth(health.Health);
    }

    private void ReviveLocal(float health)
    {
        var player = Player.Instance;
        if (player == null) return;
        // Both values use max HEALTH. Do not scale stamina by the stamina cap.
        var stamina = Mathf.Min(health, player.maxStamina);
        DarkwoodDownedPatch.ReviveLocalPlayer(health, stamina);
        localDownConfirmed = false;
        if (!player.invulnerable)
        {
            protectedPlayer = player;
            player.invulnerable = true;
        }
        if (protectedPlayer == player) localInvulUntil = Time.unscaledTime + ReviveInvulnerableSeconds;
        if (runtime.Session.IsHost) hostDownedLocal = false;
        runtime.LogInfo($"[RESCUE] revived local={runtime.LocalPeerId} health={player.health:F2} stamina={player.stamina:F2} maxHealth={player.maxHealth:F2}");
    }

    private void CheckAllDowned()
    {
        if (!runtime.Session.IsHost || allDownedHandled) return;
        if (!hostDownedLocal) return;
        foreach (var peer in runtime.ReadyPeers.ToArray())
        {
            if (!peerDowned.TryGetValue(peer, out var downed) || !downed) return;
        }
        CancelRescue();
        allDownedHandled = true;
        DarkwoodDownedPatch.AllDowned = true;
        runtime.LogWarning("全员倒地——触发原版结局并结束联机会话。");
        var payload = ReplicationProtocolCodec.Encode(new AllDownedMessage());
        foreach (var readyPeer in runtime.ReadyPeers.ToArray()) runtime.Queue(readyPeer, ProtocolMessageType.AllDowned, payload);
        RunLocalVanillaEnding();
        runtime.ScheduleStop(PostDownedEndingDelay);
    }

    public void HandleAllDowned()
    {
        if (DarkwoodDownedPatch.AllDowned) return;
        DarkwoodDownedPatch.AllDowned = true;
        runtime.LogWarning("全员倒地——触发原版结局并结束联机会话。");
        RunLocalVanillaEnding();
        runtime.ScheduleStop(PostDownedEndingDelay);
    }

    private void RunLocalVanillaEnding()
    {
        var player = Player.Instance;
        if (player == null) return;
        DarkwoodDownedPatch.PrepareVanillaDeath();
        try
        {
            player.die();
            var method = AccessTools.Method(typeof(Player), "onDeath");
            if (method != null)
            {
                var enumerator = method.Invoke(player, null) as System.Collections.IEnumerator;
                if (enumerator != null) player.StartCoroutine(enumerator);
            }
        }
        catch (Exception error) { runtime.LogWarning("原版结局触发失败：" + error.Message); }
    }

    // ── 营救 ──
    private bool RescueSuspended => runtime.Session.State != ConnectionState.Ready ||
        DarkwoodDownedPatch.AllDowned || global::Core.Paused || global::Core.loadingGame || Time.timeScale <= 0f;

    internal int NearbyDowned { get; private set; } = -1;
    private DarkwoodMultiplayerPanel? panel;

    public void PollRescueHotkey()
    {
        var now = Time.unscaledTime;
        if (lastRescueProgress.Active && now - lastProgressAt > 1.5f) lastRescueProgress = default;
        NearbyDowned = -1;
        if (!runtime.Session.IsActive || runtime.Session.State != ConnectionState.Ready)
        {
            localHold = false;
            return;
        }

        var player = Player.Instance;
        if (!RescueSuspended && player != null && player.alive && !player.dying &&
            !DarkwoodDownedPatch.LocalDowned && !global::Core.forbidInputs && player.Inventory != null && !player.Inventory.open)
        {
            if (panel == null) panel = DarkwoodAdapterRuntime.Instance?.GetComponent<DarkwoodMultiplayerPanel>();
            if ((panel == null || !panel.IsVisible) && !player.inMenu())
                NearbyDowned = runtime.Session.IsHost
                    ? NearestDowned(0, player.transform.position)
                    : runtime.Players.RemotePlayers.NearestDowned(player.transform.position);
        }

        var held = NearbyDowned >= 0 && Application.isFocused && Input.GetKey(KeyCode.F);
        UpdateLocalHold(held, now);
    }

    private void UpdateLocalHold(bool held, float now)
    {
        if (!held && !localHold) return;
        if (held && localHold && now < nextPulse) return;
        localHold = held;
        nextPulse = now + RescueHold.PulseInterval;
        if (runtime.Session.IsHost) HandleRescueIntent(0, !held);
        else runtime.SendToHost(ProtocolMessageType.RescueRequest,
            ReplicationProtocolCodec.Encode(new RescueRequestMessage(runtime.LocalPeerId, !held)));
    }

    private bool TryRescuePosition(int id, out Vector3 position)
    {
        position = default;
        if (id == 0)
        {
            var player = Player.Instance;
            if (player == null) return false;
            position = player.transform.position;
            return true;
        }
        return runtime.ReadyPeers.Contains(id) &&
            runtime.Players.RemotePlayers.TryObserve(id, out _, out _, out _) &&
            runtime.Players.TryGetRemotePosition(id, out position);
    }

    private int NearestDowned(int rescuer, Vector3 origin)
    {
        var nearest = -1;
        var best = RescueHold.Range * RescueHold.Range;
        void Consider(int id)
        {
            if (id == rescuer || !IsDown(id) || !TryRescuePosition(id, out var p)) return;
            var dx = p.x - origin.x;
            var dz = p.z - origin.z;
            var distance = dx * dx + dz * dz;
            if (distance < best || (distance == best && (nearest < 0 || id < nearest)))
            {
                nearest = id;
                best = distance;
            }
        }
        Consider(0);
        foreach (var peer in runtime.ReadyPeers) Consider(peer);
        return nearest;
    }

    public void HandleRescueIntent(int rescuerId, bool cancel)
    {
        if (!runtime.Session.IsHost) return;
        if (cancel || RescueSuspended || IsDown(rescuerId))
        {
            if (activeRescue?.RescuerId == rescuerId) CancelRescue();
            return;
        }
        var now = Time.unscaledTime;
        if (activeRescue != null)
        {
            if (activeRescue.RescuerId != rescuerId) return;
            if (activeRescue.Pulse(rescuerId, now)) return;
            CancelRescue();
        }
        if (!TryRescuePosition(rescuerId, out var origin)) return;
        var target = NearestDowned(rescuerId, origin);
        if (target < 0) return;
        activeRescue = new RescueHold(rescuerId, target, now);
        nextRescueBroadcast = now + 0.1f;
        BroadcastRescueProgress(target, rescuerId, 0f, true);
        runtime.LogInfo($"[RESCUE] start rescuer={rescuerId} target={target} duration={RescueHold.Duration}s");
    }

    private void TickRescue()
    {
        var hold = activeRescue;
        if (hold == null) return;
        var now = Time.unscaledTime;
        if (!hold.IsHeld(now) || IsDown(hold.RescuerId) || !IsDown(hold.TargetId) ||
            !TryRescuePosition(hold.RescuerId, out var from) || !TryRescuePosition(hold.TargetId, out var to) ||
            !RescueHold.InRange(from.x - to.x, from.z - to.z))
        {
            CancelRescue();
            return;
        }
        var progress = hold.Progress(now);
        if (progress >= 1f) { CompleteRescue(hold); return; }
        if (now < nextRescueBroadcast) return;
        nextRescueBroadcast = now + 0.1f;
        BroadcastRescueProgress(hold.TargetId, hold.RescuerId, progress, true);
    }

    private void CancelRescue()
    {
        if (activeRescue == null) return;
        var hold = activeRescue;
        activeRescue = null;
        BroadcastRescueProgress(hold.TargetId, hold.RescuerId, 0f, false);
        runtime.LogInfo($"[RESCUE] cancel rescuer={hold.RescuerId} target={hold.TargetId}");
    }

    private void CompleteRescue(RescueHold hold)
    {
        var target = hold.TargetId;
        var maxHealth = target == 0 ? Player.Instance.maxHealth : PeerMaxHealth(target);
        var health = RescueHold.RevivedValue(maxHealth);
        activeRescue = null;
        if (target == 0) ReviveLocal(health);
        else
        {
            peerHealths[target] = health;
            peerDowned[target] = false;
            waitingForUprightPose.Add(target);
            nextGuestHitAllowed[target] = Time.unscaledTime + ReviveInvulnerableSeconds;
        }
        BroadcastHealth(target, health, maxHealth, false);
        BroadcastRescueProgress(target, hold.RescuerId, 1f, false);
        runtime.LogInfo($"[RESCUE] complete rescuer={hold.RescuerId} target={target} health={health:F2}");
    }

    public void HandleRescueProgress(RescueProgressMessage progress)
    {
        lastRescueProgress = progress;
        lastProgressAt = Time.unscaledTime;
    }

    private void BroadcastRescueProgress(int targetId, int rescuerId, float progress, bool active)
    {
        var message = new RescueProgressMessage(targetId, rescuerId, progress, active);
        HandleRescueProgress(message);
        var payload = ReplicationProtocolCodec.Encode(message);
        foreach (var readyPeer in runtime.ReadyPeers.ToArray()) runtime.Queue(readyPeer, ProtocolMessageType.RescueProgress, payload);
    }

    // ── 攻击锚点 / 近战 ──
    public GameObject GetAttackAnchor(int peer, Vector3 pose)
    {
        if (!remoteAttackAnchors.TryGetValue(peer, out var anchor) || anchor == null)
        {
            anchor = new GameObject("RemoteAttackAnchor_" + peer);
            UnityEngine.Object.DontDestroyOnLoad(anchor);
            remoteAttackAnchors[peer] = anchor;
        }
        anchor.transform.position = pose;
        return anchor;
    }

    /// <summary>Approximates the game's MeleeSensor arc: nearest registered live entity within reach and in the facing half-cone.</summary>
    public Component? ResolveMeleeTarget(Vector3 pose, Vector3 dir)
    {
        Component? best = null; var bestScore = float.MaxValue; var reachSq = MeleeReach * MeleeReach;
        foreach (var pair in runtime.Replication.AllEntities)
        {
            var c = pair.Value; if (c == null) continue;
            var p = c.transform.position;
            var dx = p.x - pose.x; var dy = p.y - pose.y; var dz = p.z - pose.z;
            var distSq = dx * dx + dy * dy + dz * dz;
            if (distSq > reachSq) continue;
            var flatLength = Mathf.Sqrt(dx * dx + dz * dz);
            var dot = flatLength > 0.001f ? (dir.x * dx + dir.z * dz) / flatLength : 1f;
            if (dot < MeleeConeDot) continue;
            if (c is Character ch) { if (!ch.alive || !ch.gameObject.activeSelf) continue; }
            else if (c is Item item) { if (item.destroyed || !item.gameObject.activeSelf) continue; }
            else if (c is Door door) { if (door.destroyed || !door.gameObject.activeSelf) continue; }
            else if (c is Window window) { if (!window.gameObject.activeSelf) continue; }
            else continue;
            var score = distSq - dot * 0.5f;
            if (score < bestScore) { bestScore = score; best = c; }
        }
        return best;
    }

    public void ApplyMeleeDamage(Component target, Transform attacker, int damage, int barricadeDamage, bool canCutInHalf)
    {
        try
        {
            if (target is Character character) character.getHit(damage, attacker, canCutInHalf, true, true);
            else if (target is Door door) door.getHit(barricadeDamage, attacker);
            else if (target is Window window) window.getHit(barricadeDamage, attacker);
            else if (target is Item item) item.getHit(barricadeDamage, attacker);
        }
        catch (Exception error) { runtime.LogWarning($"Authoritative melee damage application failed for {target.GetType().Name}: {error.Message}"); }
    }

    // ── 工具 ──
    private static float SqrDistance(Vector3 a, Vector3 b) { var dx = a.x - b.x; var dy = a.y - b.y; var dz = a.z - b.z; return dx * dx + dy * dy + dz * dz; }

    public void Reset()
    {
        nextObservation = 0;
        peerHealths.Clear(); peerMaxHealths.Clear(); peerDowned.Clear(); nextGuestHitAllowed.Clear(); nextAttackAllowed.Clear();
        foreach (var anchor in remoteAttackAnchors.Values) if (anchor != null) UnityEngine.Object.Destroy(anchor);
        remoteAttackAnchors.Clear();
        EndRescueProtection();
        localDownConfirmed = false;
        activeRescue = null; hostDownedLocal = false; allDownedHandled = false;
        nextMonsterDamageScan = 0f; nextHealthHeartbeat = 0f; lastBroadcastHostHealth = float.MaxValue;
        waitingForUprightPose.Clear();
        nextRescueBroadcast = nextPulse = lastProgressAt = 0f;
        localHold = false;
        NearbyDowned = -1;
        lastRescueProgress = default;
        DarkwoodDownedPatch.Reset();
    }
}
