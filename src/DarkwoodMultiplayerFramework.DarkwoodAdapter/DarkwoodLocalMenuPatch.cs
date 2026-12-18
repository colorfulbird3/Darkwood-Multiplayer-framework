using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

// Most screens already gate the reader via Player.inMenu. Keep the world
// running for peers without intercepting Core.pause or story transitions.
[HarmonyPatch]
internal static class DarkwoodLocalMenuPatch
{
    private static readonly (Type Type, string Open, string Close)[] Screens =
    {
        (typeof(DialogueWindow), "SetDialogue", "onTweenClose"),
        (typeof(InteractiveItem), "open", "close"),
        (typeof(Journal), "open", "close"),
        (typeof(Journal), "showNote", "hideNote"),
        (typeof(Padlock), "activate", "deactivate")
    };

    private static Player? owner;
    private static int localScreens;
    private static readonly int Inspection = 1 << Array.FindIndex(Screens, s => s.Type == typeof(InteractiveItem));
    internal static bool Inspecting => LocalMenuOpen && (localScreens & Inspection) != 0 &&
        Singleton<UI>.Instance?.currentInteractiveItem != null;
    internal static bool LocalMenuOpen => localScreens != 0 && owner != null && owner == Player.Instance;

    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var screen in Screens)
        {
            yield return AccessTools.Method(screen.Type, screen.Open);
            yield return AccessTools.Method(screen.Type, screen.Close);
        }
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var index = Array.FindIndex(Screens, s => s.Type == original.DeclaringType &&
            (s.Open == original.Name || s.Close == original.Name));
        if (index < 0) throw new InvalidOperationException(original.Name);
        var opening = Screens[index].Open == original.Name;
        var target = opening
            ? AccessTools.Method(typeof(global::Core), nameof(global::Core.pause), new[] { typeof(bool), typeof(float) })
            : AccessTools.Method(typeof(global::Core), nameof(global::Core.unpause), new[] { typeof(float), typeof(bool) });
        var replacement = AccessTools.Method(typeof(DarkwoodLocalMenuPatch), opening ? nameof(Pause) : nameof(Resume));
        var count = 0;
        foreach (var instruction in instructions)
        {
            if (!instruction.Calls(target)) { yield return instruction; continue; }
            // Preserve any branch labels on the first instruction of the replacement.
            instruction.opcode = OpCodes.Ldc_I4;
            instruction.operand = 1 << index;
            yield return instruction;
            yield return new CodeInstruction(OpCodes.Call, replacement);
            count++;
        }
        if (count != 1) throw new InvalidOperationException("Unexpected pause calls in " + original);
    }

    private static void Pause(bool keepMusic, float fade, int screen)
    {
        var player = Player.Instance;
        if (owner != player) { owner = player; localScreens = 0; }
        if (player != null && DarkwoodAdapterRuntime.Instance?.IsPartyLocation == true)
        {
            localScreens |= screen;
            return;
        }
        localScreens &= ~screen;
        global::Core.pause(keepMusic, fade);
    }

    private static void Resume(float fade, bool resumeMusic, int screen)
    {
        // Match the decision at open, even if the peer disconnected or a
        // cinematic started in the meantime. Notes can nest inside a journal.
        if (LocalMenuOpen && (localScreens & screen) != 0)
        {
            localScreens &= ~screen;
            return;
        }
        global::Core.unpause(fade, resumeMusic);
    }
}

// Unlike dialogue and journal, vanilla item inspection relies on timeScale
// alone. Block local movement and attacks without disabling the close button.
[HarmonyPatch(typeof(Player), nameof(Player.inMenu))]
internal static class DarkwoodInspectionPatch
{
    private static void Postfix(Player __instance, ref bool __result)
    {
        if (!__result && __instance == Player.Instance && DarkwoodLocalMenuPatch.Inspecting)
            __result = true;
    }
}
