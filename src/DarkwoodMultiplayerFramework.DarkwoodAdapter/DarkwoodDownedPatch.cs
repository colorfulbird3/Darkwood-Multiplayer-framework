using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// Multiplayer downed state: intercepts the vanilla player death sequence.
/// While any player is still alive, die()/onDeath() are skipped and the local
/// player enters the DOWNED state instead (locked in place, waiting for rescue).
/// When every player is downed, the vanilla flow runs (the original ending).
/// </summary>
[HarmonyPatch]
public static class DarkwoodDownedPatch
{
    public static bool LocalDowned { get; private set; }
    public static bool AllDowned { get; set; }
    private static RigidbodyConstraints previousConstraints;
    private static Player? pinned;
    private static Rigidbody? pinnedBody;
    private static Vector3 downedPosition;
    private static bool previousInputLock;

    public static void Reset()
    {
        // Leaving a session must not keep the local player frozen in the next world.
        if (LocalDowned && !AllDowned && pinned != null && pinned == Player.Instance &&
            DarkwoodAdapterRuntime.Instance?.IsQuitting != true)
        {
            var value = DarkwoodMultiplayerFramework.Core.RescueHold.RevivedValue(pinned.maxHealth);
            ReviveLocalPlayer(value, Mathf.Min(value, pinned.maxStamina));
        }
        pinned = null;
        pinnedBody = null;
        LocalDowned = false;
        AllDowned = false;
    }

    private static bool InterceptActive()
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        return runtime != null && runtime.IsMultiplayerActive &&
            runtime.State == DarkwoodMultiplayerFramework.Core.ConnectionState.Ready &&
            (!runtime.IsHost || runtime.ReadyPeerCount > 0 || LocalDowned) && !AllDowned;
    }

    [HarmonyPatch(typeof(Player), nameof(Player.die))]
    [HarmonyPrefix]
    public static bool DiePrefix(Player __instance)
    {
        if (__instance != Player.Instance) return true;
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || !InterceptActive()) return true;
        runtime.Combat.OnLocalPlayerDowned(); // 倒地状态归战斗服务
        return false; // skip the vanilla death sequence
    }

    [HarmonyPatch(typeof(Player), "onDeath")]
    [HarmonyPrefix]
    public static bool OnDeathPrefix(Player __instance)
    {
        if (__instance != Player.Instance) return true;
        if (!InterceptActive()) return true;
        // The downed state was already entered through die(); never run the
        // vanilla black-screen/respawn game-over while others can rescue us.
        return false;
    }

    /// <summary>Enters the downed state for the LOCAL player: locked in place, input forbidden, attackers dismissed.</summary>
    public static void EnterLocalDowned()
    {
        if (LocalDowned) return;
        var player = Player.Instance;
        if (player == null) return;
        pinned = player;
        downedPosition = player.transform.position;
        pinnedBody = player.GetComponent<Rigidbody>();
        previousInputLock = global::Core.forbidInputs;
        LocalDowned = true;
        if (pinnedBody != null)
        {
            previousConstraints = pinnedBody.constraints;
            if (!pinnedBody.isKinematic) pinnedBody.velocity = Vector3.zero;
            pinnedBody.constraints = RigidbodyConstraints.FreezeAll;
        }
        player.alive = false;
        global::Core.forbidInputs = true;
        player.halt();
        try { player.interruptAllActions(); } catch { }
        if (player.charactersAttackingMe != null)
        {
            for (var i = player.charactersAttackingMe.Count - 1; i >= 0; i--)
            {
                var attacker = player.charactersAttackingMe[i];
                if (attacker == null) continue;
                try
                {
                    // 倒地时让攻击者逃离（escaping）而不是 idle——此前 idle 让怪物定在原地（用户反馈）。
                    attacker.setBehaviour(Character.Behaviour.escaping, true);
                    attacker.aggressiveness = Aggressiveness.neutral;
                    attacker.removeFromPlayerAttackers();
                }
                catch { }
            }
        }
        player.health = 0f;
        player.lieDown();
        // Player.Update exits early while dead. Display the lying pose without
        // firing the vanilla end-of-sleep callback before the rescue finishes.
        var torso = player.torsoAnimator;
        if (torso != null && torso.Library != null && torso.Library.GetClipByName("Sleep") != null)
        {
            torso.PlayFromFrame("Sleep", 0);
            torso.SetFrame(0, false);
            torso.Pause();
        }
    }

    internal static void KeepStill()
    {
        if (!LocalDowned || AllDowned || pinned == null || pinned != Player.Instance) return;
        global::Core.forbidInputs = true;
        if (pinnedBody != null) pinnedBody.constraints = RigidbodyConstraints.FreezeAll;
        if (pinned.transform.position != downedPosition) pinned.transform.position = downedPosition;
    }

    private static Player? ReleasePlayer()
    {
        var player = pinned;
        if (pinnedBody != null) pinnedBody.constraints = previousConstraints;
        pinned = null;
        pinnedBody = null;
        LocalDowned = false;
        if (player == null || player != Player.Instance) return null;
        player.alive = true;
        global::Core.forbidInputs = previousInputLock;
        if (player.torsoAnimator != null) player.torsoAnimator.Stop();
        player.onEndSleep();
        return player;
    }

    internal static void PrepareVanillaDeath()
    {
        AllDowned = true;
        if (LocalDowned) ReleasePlayer();
    }

    public static void ReviveLocalPlayer(float health, float stamina)
    {
        var player = ReleasePlayer();
        if (player == null) return;
        player.setHealth(health);
        player.stamina = stamina;
        // Drain zero to refresh the vanilla HUD and restart the normal regen delay.
        // Failure to refresh a missing HUD must not interrupt the host's revive broadcast.
        try
        {
            if (global::Core.noStaminaDrain)
                AccessTools.Method(typeof(Player), "updateStaminaBar")?.Invoke(player, null);
            else
                AccessTools.Method(typeof(Player), "drainStamina")?.Invoke(player, new object[] { 0f });
        }
        catch (System.Exception error)
        {
            (DarkwoodAdapterRuntime.Instance as IMultiplayerRuntimeHost)?.LogWarning("救援后刷新体力条失败 " + error.Message);
        }
    }
}
