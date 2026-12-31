using System;
using System.Collections.Generic;
using DarkwoodMultiplayerFramework.Core;
using DarkwoodMultiplayerFramework.Protocol;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// 所有权拆分：Darkwood 游戏对象 ↔ 网络状态 的转换适配器。
/// 只回答"Darkwood Character/Door/Window/Item/Inventory 有哪些字段、怎么读写"；
/// 何时 Capture、哪些变化、Revision、Target、插值 由 DarkwoodEntityReplication 负责。
/// </summary>
public static class DarkwoodEntityStateAdapter
{
    public static EntityStateWire Capture(EntityId id, Component c, ulong rev)
    {
        var p = c.transform.position; var q = c.transform.rotation;
        float h = 0; int a = 0, b = 0; byte f = 0; string anim = ""; int frame = 0; byte kind = Kind(c);
        if (c is Character ch)
        {
            h = ch.health; f = Flags(ch.alive, ch.gameObject.activeSelf, ch.attacking, ch.walking, ch.running, ch.inBearTrap);
            if (ch.animator != null && ch.animator.CurrentClip != null) { anim = ch.animator.CurrentClip.name; frame = ch.animator.CurrentFrame; }
        }
        else if (c is Door d)
        {
            h = d.health; a = d.barricadeHealth; b = d.barricadeState; f = Flags(d.opened, d.barricaded, d.destroyed, d.blocked, d.gameObject.activeSelf);
            if (d.body != null) { p = d.body.position; q = d.body.rotation; }
        }
        else if (c is Window w)
        {
            h = w.barricadeHealth; a = w.barricadeState; f = Flags(w.barricaded, w.blocked, w.gameObject.activeSelf, false);
        }
        else if (c is Item item)
        {
            if (item.draggable) b = DarkwoodAdapterRuntime.Instance?.DragHolder(item) ?? 0;
            else if (item.TryGetComponent<Feeder>(out var well) && well.isEnabled)
                b = well.Active ? 2 : 1;
            h = item.health; a = item.invItemAmount; f = Flags(item.destroyed, item.isOn, item.hasPower, item.searched, item.gameObject.activeSelf);
        }
        if ((c is Item || c is Door) && c.TryGetComponent<Padlock>(out var padlock))
            f = PadlockSync.WithLock(f, padlock.locked);
        return new EntityStateWire(id.Value, id.IsPersistent, kind, p.x, p.y, p.z, q.x, q.y, q.z, q.w, h, a, b, f, anim, frame, rev);
    }

    /// <summary>应用远端状态到本地组件。frozen/deadCharacters 由调用方（复制管理器）维护。</summary>
    public static void Apply(Component c, EntityStateWire s, bool immediate, HashSet<Character> frozen, HashSet<Character> deadCharacters)
    {
        var p = new Vector3(s.X, s.Y, s.Z); var q = new Quaternion(s.Qx, s.Qy, s.Qz, s.Qw);
        if ((c is Item || c is Door) && PadlockSync.TryRead(s.Flags, out var locked) &&
            c.TryGetComponent<Padlock>(out var padlock))
            DarkwoodAdapterRuntime.ApplyPadlockState(padlock, locked);
        if (c is Character ch)
        {
            // Authoritative death mirror: when the host reports alive 1→0, let the game
            // turn the local copy into a corpse (die2, not die(): no onDeath story trigger
            // on the client). The corpse inventory is then corrected by the host's
            // authoritative InventoryState broadcast.
            if (ch.alive && !Flag(s.Flags, 0) && !deadCharacters.Contains(ch)) { deadCharacters.Add(ch); frozen.Remove(ch); ch.enabled = true; try { ch.die2(); } catch (Exception) { ch.gameObject.SetActive(false); } if (ch.gameObject.activeSelf) ch.enabled = false; }
            // A dream trigger may reactivate a proxy after the first snapshot.
            // Animation comes from the host. Do not run local AI against a
            // replicated attack flag without a vanilla attack descriptor.
            if (!deadCharacters.Contains(ch))
            {
                frozen.Add(ch);
                if (ch.enabled) ch.enabled = false;
                if (ch.AIpath != null && ch.AIpath.enabled) ch.AIpath.enabled = false;
            }
            ch.health = s.Health; ch.Health = s.Health; ch.alive = Flag(s.Flags, 0); ch.walking = Flag(s.Flags, 3); ch.running = Flag(s.Flags, 4); ch.attacking = ch.currentAttack != null && Flag(s.Flags, 2); ch.inBearTrap = Flag(s.Flags, 5); ch.gameObject.SetActive(Flag(s.Flags, 1)); if (immediate) { ch.transform.position = p; ch.transform.rotation = q; }
            // P1-b：Host 权威驱动动画。动画名变化才 Play（避免每 tick 重启动画）；帧用反射尽力对齐（缺 API 不崩）。
            ApplyHostAnimation(ch, s);
        }
        else if (c is Door d)
        {
            d.opened = Flag(s.Flags, 0); d.barricaded = Flag(s.Flags, 1); d.destroyed = Flag(s.Flags, 2); d.blocked = Flag(s.Flags, 3); d.health = Mathf.RoundToInt(s.Health); d.barricadeHealth = s.StateA; d.barricadeState = s.StateB; if (d.body != null) { d.body.position = p; d.body.rotation = q; } d.gameObject.SetActive(Flag(s.Flags, 4));
        }
        else if (c is Window w)
        {
            w.barricaded = Flag(s.Flags, 0); w.blocked = Flag(s.Flags, 1); w.barricadeHealth = Mathf.RoundToInt(s.Health); w.barricadeState = s.StateA; w.gameObject.SetActive(Flag(s.Flags, 2));
        }
        else if (c is Item item)
        {
            var oldPower = item.hasPower; var oldOn = item.isOn; var oldDestroyed = item.destroyed;
            item.destroyed = Flag(s.Flags, 0); item.health = Mathf.RoundToInt(s.Health); item.invItemAmount = s.StateA; item.hasPower = Flag(s.Flags, 2); item.searched = Flag(s.Flags, 3);
            // P0（World State Adapter）：幂等 isOn——禁止 switchMe()（toggle 语义会在重复包间反复翻转视觉）。
            // 直接赋值 + 原版 Item.Update 读状态驱动视觉；typed adapter（BearTrap 等）负责补充真实字段。
            item.isOn = Flag(s.Flags, 1);
            if (item.draggable)
            {
                // Losing a simultaneous grab must release the local hinge before
                // moving the body. An echo must never fight our own physics.
                if (item.beingDragged && (item.destroyed || !Flag(s.Flags, 4) ||
                    (s.StateB != 0 && s.StateB != DarkwoodAdapterRuntime.Instance?.LocalPeerId + 1)))
                    item.stopDragging(force: true);
                if (!item.beingDragged) MoveFurniture(item, p, q);
            }
            else if (immediate) item.transform.SetPositionAndRotation(p, q);
            // A guest joining after the construction event also needs the
            // usable well. Never replay the builder's ingredient consumption.
            if (!item.draggable && s.StateB > 0 && item.TryGetComponent<Feeder>(out var well))
            {
                if (!well.isEnabled) well.enable();
                if (s.StateB == 1 && well.Active) well.makeInactive();
                else if (s.StateB == 2 && !well.Active) well.makeActive();
            }
            item.gameObject.SetActive(Flag(s.Flags, 4));
            // 灯链路详查：受电灯 hasPower/isOn 变化与 ItemLight 实际点亮状态（客户端灯问题定位）。
            if ((item.hasPower != oldPower || item.isOn != oldOn) && IsLikelyLamp(item.name))
            {
                bool lightEnabled = false;
                try { var il = item.GetComponentInChildren<ItemLight>(true); lightEnabled = il != null && il.light != null && il.light.enabled; } catch (Exception) { }
                DarkwoodAdapterRuntime.LogMessage($"[LAMP-APPLY] {item.name} hasPower {oldPower}→{item.hasPower} isOn {oldOn}→{item.isOn} destroyed {oldDestroyed}→{item.destroyed} itemLightEnabled={lightEnabled}");
            }
        }
    }

    public static InventoryStateMessage CaptureInventory(EntityId id, Inventory inventory, ulong rev)
    {
        var slots = DarkwoodInventoryAdapter.Capture(inventory);
        var wire = new InventorySlotWire[slots.Length];
        for (var i = 0; i < slots.Length; i++) wire[i] = new InventorySlotWire(slots[i].Type, slots[i].Amount, slots[i].Durability, slots[i].Quality, slots[i].Recipe);
        var p = inventory.transform.position;
        return new InventoryStateMessage(id.Value, id.IsPersistent, rev, inventory.name, p.x, p.y, p.z, (int)inventory.invType, wire);
    }

    public static DarkwoodInventorySlot[] ToDarkwoodSlots(InventorySlotWire[] slots)
    {
        var result = new DarkwoodInventorySlot[slots.Length];
        for (var i = 0; i < slots.Length; i++) { var s = slots[i]; result[i] = new DarkwoodInventorySlot { Type = s.Type, Amount = s.Amount, Durability = s.Durability, Quality = s.Quality, Recipe = s.Recipe }; }
        return result;
    }

    public static bool IsShared(Inventory inventory) => inventory.invType == Inventory.InvType.itemInv || inventory.invType == Inventory.InvType.deathDrop;

    public static bool SlotsEqual(InventorySlotWire[] a, InventorySlotWire[] b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++) if (a[i].Type != b[i].Type || a[i].Amount != b[i].Amount || Math.Abs(a[i].Durability - b[i].Durability) > .001f || a[i].Quality != b[i].Quality || a[i].Recipe != b[i].Recipe) return false;
        return true;
    }

    /// <summary>P1-b：Host 权威驱动客户端角色动画。动画名变化才 Play（tk2dSpriteAnimator 标准 API），
    /// 帧尽力对齐（反射，缺 API 静默——绝不因动画驱动让整个 Apply 抛异常）。</summary>
    private static void ApplyHostAnimation(Character ch, EntityStateWire s)
    {
        if (ch.animator == null || string.IsNullOrEmpty(s.Animation)) return;
        try
        {
            var clipName = ch.animator.CurrentClip?.name;
            if (!string.Equals(s.Animation, clipName, StringComparison.Ordinal))
            {
                var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
                var play = ch.animator.GetType().GetMethod("Play", flags, null, new[] { typeof(string) }, null);
                if (play != null) play.Invoke(ch.animator, new object[] { s.Animation });
                else
                {
                    var playAny = ch.animator.GetType().GetMethod("Play", flags);
                    if (playAny != null) playAny.Invoke(ch.animator, new object[] { s.Animation });
                }
            }
            if (s.Frame >= 0)
            {
                var frameProp = ch.animator.GetType().GetProperty("CurrentFrame");
                if (frameProp != null)
                {
                    var current = (int)frameProp.GetValue(ch.animator);
                    if (current != s.Frame) frameProp.SetValue(ch.animator, s.Frame);
                }
            }
        }
        catch (Exception) { /* tk2d API 差异/动画资源缺失：保持字段状态，不额外干预 */ }
    }

    public static byte Kind(Component c) => c is Character ? (byte)1 : c is Door ? (byte)2 : c is Window ? (byte)3 : c is Item ? (byte)4 : c is Inventory ? (byte)5 : (byte)0;
    internal static void MoveFurniture(Item item, Vector3 position, Quaternion rotation)
    {
        if (item.TryGetComponent<Rigidbody>(out var body))
        {
            if (!body.isKinematic)
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.position = position;
            body.rotation = rotation;
        }
        item.transform.SetPositionAndRotation(position, rotation);
    }

    private static bool IsLikelyLamp(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        name = name.ToLowerInvariant();
        return name.Contains("lamp") || name.Contains("bulb") || name.Contains("light") || name.Contains("lantern");
    }
    public static byte Flags(bool a, bool b, bool c, bool d, bool e = false, bool f = false) => (byte)((a ? 1 : 0) | (b ? 2 : 0) | (c ? 4 : 0) | (d ? 8 : 0) | (e ? 16 : 0) | (f ? 32 : 0));
    public static bool Flag(byte f, int bit) => (f & (1 << bit)) != 0;
}
