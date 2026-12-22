using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

// Both plugins bypass InvSlot transfer methods. Queue changes for DMF's normal
// transaction tick, including its cursor, revision and container checks.
internal static class InventoryModBridge
{
    private static FieldInfo? before;
    private static FieldInfo? original;
    private static ManualLogSource? logger;

    internal static void Install(Harmony harmony, ManualLogSource log)
    {
        logger = log;
        if (Chainloader.PluginInfos.ContainsKey("amione.InventoryResizer"))
        {
            try
            {
                // InventoryResizer adds slots in its prefix. Read the old count first.
                var start = Hook(nameof(BeforeShow));
                start.priority = Priority.First;
                start.before = new[] { "amione.InventoryResizer" };
                harmony.Patch(AccessTools.Method(typeof(Inventory), "show", new[] { typeof(string) }),
                    start, Hook(nameof(AfterShow)));
                log.LogInfo("[MOD-INV] InventoryResizer active");
            }
            catch (Exception e) { log.LogWarning("[MOD-INV] InventoryResizer: " + e.Message); }
        }

        if (!Chainloader.PluginInfos.TryGetValue("dw.forestorder.backpack", out var plugin)) return;
        try
        {
            var bag = plugin.Instance.GetType().Assembly.GetType("ForestOrder.Backpack", true);
            var move = AccessTools.Inner(bag, "Move");
            before = AccessTools.Field(move, "Before");
            original = AccessTools.Field(before.FieldType, "Original");
            if (original?.FieldType != typeof(InvSlot)) throw new MissingFieldException("Entry.Original");
            var apply = AccessTools.Method(bag, "Apply", new[] { typeof(List<>).MakeGenericType(move) });
            harmony.Patch(apply, Hook(nameof(BeforeSort)), Hook(nameof(AfterSort)));
            log.LogInfo("[MOD-INV] Forest Order active");
        }
        catch (Exception e) { log.LogWarning("[MOD-INV] Forest Order: " + e.Message); }
    }

    private static HarmonyMethod Hook(string method) => new HarmonyMethod(typeof(InventoryModBridge), method);
    private static DarkwoodAdapterRuntime? Client()
    {
        var r = DarkwoodAdapterRuntime.Instance;
        return r != null && r.CanReportModInventory ? r : null;
    }

    private static void BeforeShow(Inventory __instance, out int __state)
    {
        __state = Client() != null && Player.Instance != null && __instance == Player.Instance.Inventory
            ? __instance.slots?.Count ?? -1 : -1;
    }

    private static void AfterShow(Inventory __instance, int __state)
    {
        if (__state < 0 || __instance.slots == null || __instance.slots.Count == __state) return;
        Client()?.MarkContainerOrInventoryChangedEx(__instance);
    }

    private static void BeforeSort(object __0, out Dictionary<Inventory, DarkwoodInventorySlot[]>? __state)
    {
        __state = null;
        if (Client() == null || !(__0 is IEnumerable moves)) return;
        try
        {
            foreach (var move in moves)
            {
                var slot = original!.GetValue(before!.GetValue(move)) as InvSlot;
                var inv = slot?.inventory;
                if (inv == null) continue;
                __state ??= new Dictionary<Inventory, DarkwoodInventorySlot[]>();
                if (!__state.ContainsKey(inv)) __state.Add(inv, DarkwoodInventoryAdapter.Capture(inv));
            }
        }
        catch (Exception e) { __state = null; logger?.LogWarning("[MOD-INV] Capture: " + e.Message); }
    }

    private static void AfterSort(Dictionary<Inventory, DarkwoodInventorySlot[]>? __state)
    {
        if (__state == null) return;
        var runtime = Client();
        if (runtime == null) return;
        try
        {
            foreach (var pair in __state)
            {
                if (pair.Key == null || !Changed(pair.Value, DarkwoodInventoryAdapter.Capture(pair.Key))) continue;
                runtime.MarkContainerOrInventoryChangedEx(pair.Key);
            }
        }
        catch (Exception e) { logger?.LogWarning("[MOD-INV] Sort: " + e.Message); }
    }

    private static bool Changed(DarkwoodInventorySlot[] a, DarkwoodInventorySlot[] b)
    {
        if (a.Length != b.Length) return true;
        for (int i = 0; i < a.Length; i++)
            if (a[i].Type != b[i].Type || a[i].Amount != b[i].Amount || a[i].Durability != b[i].Durability ||
                a[i].Quality != b[i].Quality || a[i].Recipe != b[i].Recipe) return true;
        return false;
    }
}

public sealed partial class DarkwoodAdapterRuntime
{
    internal bool CanReportModInventory => IsLiveClient && !ApplyingAuthoritativeInventory;
}

