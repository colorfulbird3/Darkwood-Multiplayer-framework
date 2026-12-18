using System;
using System.Collections.Generic;
using HarmonyLib;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

// Intercept the call site, not Core.pause itself. Map.open still sets opened,
// which keeps vanilla Player.ProcessMovement gated for the reader alone.
[HarmonyPatch]
internal static class DarkwoodMapPatch
{
    private static Map? localMap;

    [HarmonyTranspiler, HarmonyPatch(typeof(Map), nameof(Map.open))]
    private static IEnumerable<CodeInstruction> Open(IEnumerable<CodeInstruction> instructions)
    {
        var pause = AccessTools.Method(typeof(global::Core), nameof(global::Core.pause), new[] { typeof(bool), typeof(float) });
        var replacement = AccessTools.Method(typeof(DarkwoodMapPatch), nameof(PauseForMap));
        var count = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(pause))
            {
                instruction.operand = replacement;
                count++;
            }
            yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException("Unexpected Map.open pause call count");
    }

    private static void PauseForMap(bool keepMusic, float fade)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime != null && runtime.IsPartyLocation && !global::Core.Paused)
        {
            localMap = Singleton<Map>.Instance;
            return;
        }
        localMap = null;
        global::Core.pause(keepMusic, fade);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Map), nameof(Map.close))]
    private static void Close(Map __instance, ref bool doUnpause)
    {
        if (__instance != localMap) return;
        // A cutscene or a real pause may have begun while this map was open.
        localMap = null;
        doUnpause = false;
    }

    internal static bool LocalMapOpen => localMap != null && localMap.opened;
}
