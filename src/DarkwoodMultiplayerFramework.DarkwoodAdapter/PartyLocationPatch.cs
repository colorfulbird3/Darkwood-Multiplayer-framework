using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

// Some vanilla chapter-two preset keys and their additive Unity scenes differ.
// Only the scene-loading step needs the asset name. The grid, saves and network
// continue to use the game's unmodified preset key.
[HarmonyPatch(typeof(LocationMarker), nameof(LocationMarker.spawnLocation))]
internal static class PartyLocationPatch
{
    internal static string SceneName(string name)
    {
        if (Application.CanStreamedLevelBeLoaded(name)) return name;
        if (name == "dream_undergroundCh2_01") return "dream_underground_Ch2_01";
        if (name == "outside_undergroundCh2_01") return "outside_underground_Ch2_01";
        return name;
    }

    private static void Postfix(LocationMarker __instance, ref IEnumerator __result)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || !runtime.IsPartyLocation || __instance == null ||
            Singleton<OutsideLocations>.Instance?.loading != true) return;
        __result = Load(__instance, __result);
    }

    private static IEnumerator Load(LocationMarker marker, IEnumerator original)
    {
        string name = marker.locationName;
        string scene = SceneName(name);
        int step = 0;
        try
        {
            while (true)
            {
                if (step == 1 && name != scene && GameObject.Find(name) == null)
                {
                    var root = GameObject.Find(scene);
                    if (root != null && root.GetComponent<Location>() != null) root.name = name;
                }
                // Scope the shared random stream to the prefab activation only.
                // Never keep Unity's global RNG replaced while the coroutine yields.
                var state = UnityEngine.Random.state;
                var preset = step == 1 ? LocationPreset.getPreset(name) : null;
                string? align = preset?.getRotationFromLocation;
                bool moved;
                try
                {
                    marker.locationName = step == 0 ? scene : name;
                    if (step == 1)
                    {
                        UnityEngine.Random.InitState(Seed(name));
                        // A location may reference a landmark from a different chapter.
                        // Fall back to the shared rotation only when that landmark is absent.
                        if (preset != null && !string.IsNullOrEmpty(align) && Singleton<Controller>.Instance.getLocation(align) == null)
                            preset.getRotationFromLocation = "";
                    }
                    moved = original.MoveNext();
                }
                finally
                {
                    if (preset != null) preset.getRotationFromLocation = align;
                    if (step == 1) UnityEngine.Random.state = state;
                    marker.locationName = name;
                }
                if (!moved) break;
                step++;
                yield return original.Current;
            }
        }
        finally { (original as System.IDisposable)?.Dispose(); }
    }

    private static int Seed(string name)
    {
        int h = 17;
        foreach (var c in name) h = unchecked(h * 31 + c);
        return h;
    }
}

// A dream can leave the player in an outfit with no animation for the
// next preset's starting item. Restore a valid library before switchToItem.
[HarmonyPatch(typeof(Player), nameof(Player.switchAniLibrary))]
internal static class PartyDreamAnimationPatch
{
    private static void Postfix(Player __instance, string aniName)
    {
        if (__instance != Player.Instance || __instance.torsoAnimator == null ||
            __instance.torsoAnimator.Library != null || DarkwoodAdapterRuntime.Instance?.IsPartyLocation != true ||
            Singleton<Dreams>.Instance?.dreamPrepared != true) return;
        var library = !string.IsNullOrEmpty(aniName) ? Resources.Load<tk2dSpriteAnimation>(aniName) : null;
        __instance.torsoAnimator.Library = library != null ? library : Resources.Load<tk2dSpriteAnimation>("PlayerNoneAnims");
    }
}

// A fading light in a room that has just been unloaded cannot address
// pathfinding nodes in the main world.
[HarmonyPatch(typeof(Light2D), nameof(Light2D.lightGraphNodes), new System.Type[] { })]
internal static class PartyLocationLightPatch
{
    private static bool Prefix(Light2D __instance)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || !runtime.IsPartyLocation || !runtime.IsLocationObject(__instance)) return true;
        return Singleton<OutsideLocations>.Instance?.playerInOutsideLocation == true ||
            Singleton<Dreams>.Instance?.dreaming == true;
    }
}

// Clients display the local dialogue but do not issue AI orders to the
// host's actors. The vanilla location selector expects a live AI list, which
// is empty for proxy characters in the village cellar.
[HarmonyPatch(typeof(GameEvent), "fire", new[] { typeof(GameObject) })]
internal static class PartyLocationAiPatch
{
    private static bool Prefix(GameEvent __instance, GameObject thisGO, ref IEnumerator __result)
    {
        if (__instance.type != GameEvent.Type.modifyCharacter ||
            (__instance.characterModifyType != GameEvent.CharacterModify.behaviour &&
             __instance.characterModifyType != GameEvent.CharacterModify.addActivity) ||
            __instance.locationObjects == null || __instance.locationObjects.Count == 0 ||
            __instance.targetGameObjects.Count != 0 || __instance.targetUniqueObjects.Count != 0 ||
            thisGO == null) return true;
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || !runtime.IsClient || !runtime.IsPartyLocation ||
            !runtime.IsLocationObject(thisGO.transform)) return true;
        __result = HostControlsActors();
        return false;
    }

    private static IEnumerator HostControlsActors() { yield break; }
}

// A multiplayer outcome can arrive while the prologue camera still points at
// this room. The fade destroys it BEFORE destroyDream runs. Release the camera
// while the manager is still alive, before the outcome starts its transition.
[HarmonyPatch(typeof(Dreams), nameof(Dreams.initiateEndDreaming))]
internal static class PartyPrologueCameraPatch
{
    private static void Prefix(Dreams __instance)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || !runtime.IsPartyLocation || !runtime.AllowDreamExit ||
            __instance.preset == null || __instance.preset.name != "dream_tutorial_01") return;
        var controller = Singleton<Controller>.Instance;
        if (controller == null || !controller.playingCutscene || controller.currentCutsceneManager == null) return;
        controller.currentCutsceneManager.debugEndCutscene();
        DarkwoodAdapterRuntime.LogMessage("[INSTANCE] released prologue cutscene before unloading tutorial");
    }
}

// The vanilla timer can outlive its scene. A delayed fade must still run for
// the next chapter, but it must not advance a destroyed cutscene manager.
[HarmonyPatch(typeof(DreamTransition), "onFadedIn")]
internal static class PartyCutsceneCallbackPatch
{
    private static void Prefix(DreamTransition __instance)
    {
        if (__instance.onFadedInDelegate == null || DarkwoodAdapterRuntime.Instance?.IsPartyLocation != true) return;
        foreach (TransitionDelegate callback in __instance.onFadedInDelegate.GetInvocationList())
        {
            if (callback.Target is CutsceneManager owner && (owner == null || owner.disabled))
            {
                __instance.onFadedInDelegate -= callback;
                DarkwoodAdapterRuntime.LogMessage("[INSTANCE] detached expired cutscene callback");
            }
        }
    }
}


// The vanilla counter is persisted and never decremented by destroyDream.
// Once exhausted, borrow an unoccupied anchor for this spawn only. Keep the
// high-water mark so a later spawn cannot overwrite a higher occupied slot.
[HarmonyPatch(typeof(OutsideLocations), nameof(OutsideLocations.spawnLocation))]
internal static class PartyLocationCapacityPatch
{
    private static void Postfix(OutsideLocations __instance, string locationName, ref IEnumerator __result,
        System.Collections.Generic.List<Vector3> ___locationPositions)
    {
        if (__instance.actualSpawnedLocationsCount < ___locationPositions.Count) return;
        // The host can restore a saved dream before its first peer is ready.
        if (DarkwoodAdapterRuntime.Instance?.IsPartyLocation != true &&
            DarkwoodMultiplayerFramework.Core.InstanceEntry.StoryStart(locationName).Length == 0) return;
        __result = Borrow(__instance, ___locationPositions, __result);
    }

    private static IEnumerator Borrow(OutsideLocations outside,
        System.Collections.Generic.List<Vector3> anchors, IEnumerator original)
    {
        var high = outside.actualSpawnedLocationsCount;
        int slot = -1;
        for (var i = 0; i < anchors.Count; i++)
        {
            bool busy = false;
            foreach (var loc in outside.spawnedLocations.Values)
            {
                if (loc == null) continue;
                var delta = loc.transform.position - anchors[i];
                if (Mathf.Abs(delta.x) < 12500f && Mathf.Abs(delta.z) < 12500f) { busy = true; break; }
            }
            if (!busy) { slot = i; break; }
        }
        if (slot < 0) throw new System.InvalidOperationException("No free multiplayer location anchor");
        DarkwoodAdapterRuntime.LogMessage($"[INSTANCE] reuse anchor={slot} count={high}");
        // Never leave a borrowed index visible across frames or save operations.
        var cursor = slot;
        while (true)
        {
            bool more;
            outside.actualSpawnedLocationsCount = cursor;
            try { more = original.MoveNext(); }
            finally
            {
                cursor = outside.actualSpawnedLocationsCount;
                outside.actualSpawnedLocationsCount = high;
            }
            if (!more) yield break;
            yield return original.Current;
        }
    }
}
