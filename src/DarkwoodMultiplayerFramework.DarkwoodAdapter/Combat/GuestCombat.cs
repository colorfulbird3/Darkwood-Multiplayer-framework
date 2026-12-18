using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

// The host's render-only avatar has no collider. Supply the identity that
// vanilla Character.attackCharacter requires, without creating a second
// Player singleton or a physics trigger that could open doors or start quests.
internal sealed class GuestTarget : CharBase
{
    internal int Peer;
}

[HarmonyPatch]
internal static class GuestCombatPatches
{
    [HarmonyPostfix, HarmonyPatch(typeof(Character), "canSeeEnemy")]
    private static void See(Character __instance)
        => DarkwoodAdapterRuntime.Instance?.Combat?.ObserveGuests(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(Character), "canAttackTarget")]
    private static void Attack(Character __instance, ref bool __result)
    {
        if (!__result && __instance.target != null && __instance.target.TryGetComponent<GuestTarget>(out var guest))
            __result = DarkwoodAdapterRuntime.Instance?.Combat?.CanAttackGuest(__instance, guest) == true;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(MeleeSensor), "FixedUpdate")]
    private static void Swing(MeleeSensor __instance, float ___timeSpawned)
        => DarkwoodAdapterRuntime.Instance?.Combat?.CheckGuestHits(__instance, ___timeSpawned);
}

public sealed partial class DarkwoodCombatService
{
    private sealed class Swing
    {
        public float Spawned;
        public readonly HashSet<int> Hits = new();
    }

    private readonly ConditionalWeakTable<MeleeSensor, Swing> swings = new();

    private bool GuestsActive => runtime.Session.IsHost && runtime.ReadyPeers.Count != 0 && !RescueSuspended;

    private static bool HostileToPlayer(Character c) =>
        c != null && c.alive && !c.dying && c.isActiveAndEnabled && c.isActive && !c.dummy && !c.fakeCharacter &&
        c.enemyTypes != null && c.attacksFaction(Faction.player) &&
        (c.aggressiveness == Aggressiveness.attackOnSight || c.aggressiveness == Aggressiveness.defensive);

    private bool IsAvailable(GuestTarget target)
        => !IsDown(target.Peer) && runtime.Players.RemotePlayers.TryObserve(target.Peer, out var avatar,
            out var flags, out _) && avatar == target.transform && (flags & PlayerPoseFlags.Downed) == 0;

    internal void ObserveGuests(Character c)
    {
        if (!GuestsActive || !HostileToPlayer(c) || c.blind || c.inBearTrap || c.eating ||
            c.behaviour == Character.Behaviour.escaping || c.behaviour == Character.Behaviour.following) return;

        var host = Player.Instance;
        if (host == null) return;
        var current = c.target;
        var previousGuest = current != null ? current.GetComponent<GuestTarget>() : null;
        if (previousGuest != null && !IsAvailable(previousGuest))
        {
            c.stopAttacking(current);
            current = null;
        }
        // Leave scripted actors, other factions and attacks on barricades alone.
        if (current != null && current != host.transform && previousGuest == null) return;

        var best = GuestObservation.None;
        var distance = float.PositiveInfinity;
        var selected = -1;
        Transform? chosen = null;
        var vision = c.farViewDistance * c.aniSightRangeModifier;
        var hearing = c.deaf ? 0 : c.nearViewDistance;
        foreach (var peer in runtime.ReadyPeers)
        {
            if (!runtime.Players.RemotePlayers.TryObserve(peer, out var avatar, out var flags, out var age)) continue;
            var sq = (avatar.position - c.transform.position).sqrMagnitude;
            var seen = !c.sleeping && sq <= vision * vision && c.isEnemyInSight(avatar.position)
                && global::Core.canSee(c.transform, avatar);
            var observation = GuestPerception.Evaluate(sq, vision, hearing, seen, (flags & PlayerPoseFlags.Running) != 0,
                IsDown(peer) || (flags & PlayerPoseFlags.Downed) != 0, age);
            if (!GuestPerception.Prefer(observation, sq, peer, best, distance, selected)) continue;
            selected = peer;
            best = observation;
            chosen = avatar;
            distance = sq;
        }
        if (chosen == null) return;
        if (best == GuestObservation.Footsteps)
        {
            if (current == null && !c.attacking) c.heardSound(chosen.position, hearing, false, 1f);
            return;
        }
        var hostVisible = c.charactersInSight.Contains(host);
        if (!GuestPerception.PreferGuest(distance, (c.transform.position - host.transform.position).sqrMagnitude,
                hostVisible, IsDown(0))) return;
        if (c.attacking && current != chosen) return;

        if (!chosen.TryGetComponent<GuestTarget>(out var guest))
        {
            guest = chosen.gameObject.AddComponent<GuestTarget>();
            guest.enabled = false;
            guest.Peer = selected;
            guest.faction = Faction.player;
            guest.alive = guest.isActive = true;
        }
        if (!c.charactersInSight.Contains(guest)) c.charactersInSight.Add(guest);
        var near = c.nearViewDistance * c.aniSightRangeModifier;
        c.canSeeEnemyFar = true;
        c.canSeeEnemyNear = distance < near * near;
        c.lastKnownTargetPosition = chosen.position;
        c.target = chosen;
        if (c.attacking || c.sleeping) return;
        if (c.canSeeEnemyNear || c.aggressiveness == Aggressiveness.attackOnSight ||
            c.behaviour == Character.Behaviour.chasingTarget)
        {
            if (c.superTarget != chosen || c.behaviour != Character.Behaviour.chasingTarget)
                c.attackCharacter(chosen);
            else if (c.AIpath != null) c.AIpath.setTarget(chosen);
        }
    }

    // The native raycast insists on hitting the target's collider. For a
    // collider-free guest, keep the same range, facing and occlusion gates.
    internal bool CanAttackGuest(Character c, GuestTarget guest)
    {
        if (!GuestsActive || !HostileToPlayer(c) || !IsAvailable(guest) || c.sleeping || c.inBearTrap ||
            (c.underwater != null && (c.underwater.isUnderwater || c.underwater.preparingToEmerge))) return false;
        var range = c.hasRangedAttack ? c.wantToRangedAttackDistance : c.wantToAttackDistance;
        return global::Core.trueDistance(c.transform, guest.transform) < range &&
            c.isEnemyInSight(guest.transform.position) && global::Core.canSee(c.transform, guest.transform);
    }

    // Use the actual strike volume on the active frames of the native
    // animation. Test a copy of the player's shape at each guest pose, with
    // no collider registered in the world and no periodic proximity damage.
    internal void CheckGuestHits(MeleeSensor sensor, float spawned)
    {
        if (!GuestsActive || sensor.type != MeleeSensor.MeleeSensorType.character || sensor.damage <= 0 ||
            sensor.attackerTransform == null || !sensor.attackerTransform.TryGetComponent<Character>(out var monster) ||
            !HostileToPlayer(monster) || monster.sleeping || monster.inBearTrap ||
            !sensor.TryGetComponent<Collider>(out var volume) || !volume.enabled) return;
        var player = Player.Instance;
        if (player == null || !player.TryGetComponent<Collider>(out var shape)) return;
        var swing = swings.GetOrCreateValue(sensor);
        if (swing.Spawned != spawned)
        {
            swing.Hits.Clear();
            swing.Spawned = spawned;
        }
        var damage = (int)(sensor.damage * monster.strengthModifier);
        if (damage <= 0) return;
        foreach (var peer in runtime.ReadyPeers)
        {
            if (!runtime.Players.RemotePlayers.TryObserve(peer, out var avatar, out var flags, out var age)) continue;
            var overlapped = Physics.ComputePenetration(volume, volume.transform.position, volume.transform.rotation,
                shape, avatar.position, avatar.rotation, out _, out _);
            var clear = overlapped && global::Core.canSee(monster.transform, avatar);
            var protectedNow = nextGuestHitAllowed.TryGetValue(peer, out var until) && Time.unscaledTime < until;
            if (!GuestPerception.CanMeleeHit(overlapped, clear, IsDown(peer) || (flags & PlayerPoseFlags.Downed) != 0,
                    protectedNow, swing.Hits.Contains(peer), age)) continue;
            swing.Hits.Add(peer);
            nextGuestHitAllowed[peer] = Time.unscaledTime + MonsterHitCooldown;
            var hp = peerHealths.TryGetValue(peer, out var current) ? current : PeerMaxHealth(peer);
            var health = Mathf.Max(0f, hp - damage);
            peerHealths[peer] = health;
            if (health <= 0f) DownGuest(peer);
            else BroadcastHealth(peer, health, PeerMaxHealth(peer), false);
            runtime.LogInfo($"[COMBAT] melee={monster.name} peer={peer} damage={damage} hp={health}");
        }
    }
}
