using System;
using DarkwoodMultiplayerFramework.Core;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed partial class DarkwoodAdapterRuntime
{
    private bool clientSaveLoadKicked;
    private float nextWorldGenProbeAt;

    /// <summary>
    /// 客户端加载主机存档的兜底（远程真机事故修复）。
    /// vanilla 的存档加载由 `WorldGenerator.Start` 触发：`if (Core.loadingGame) → SaveManager.Load()`（Invoke 1.6s）。
    /// 但 WorldGenerator 是 Core 的常驻子对象、Start 只在首次激活时执行一次；其 Singleton 也只在 Core.Awake 里
    /// `transform.Find("WorldGenerator").registerMe()` 注册一次。DMF 客户端直接 LoadScene 时该 Start 不会重跑
    /// （Instance 也可能从未注册）→ SaveManager.Load 永不触发 → 客户端卡在 LoadingSave 直到超时断开。
    /// 本方法：① WorldGenerator 未注册时定位（含 inactive）并 registerMe —— 必须，因为 SaveManager.Load 末尾
    /// `Singleton<WorldGenerator>.Instance.hideLoadingScreen()` 会 NRE；② 3 秒内 vanilla 路径仍未进入 Load 时
    /// 主动启动一次 SaveManager.Load（幂等）。
    /// </summary>
    internal void TickClientSaveLoadAssist()
    {
        if (!IsClient || !SaveState.ClientSaveLoadPending) return;
        if (clientSession == null || clientSession.Session.Lifecycle.State != ConnectionState.LoadingSave) return;
        var elapsed = SaveState.LoadStartedAt > 0f ? Time.unscaledTime - SaveState.LoadStartedAt : 0f;

        // ① 保证 WorldGenerator 已注册（Load 流程末尾依赖 Singleton<WorldGenerator>.Instance）
        try
        {
            if (Singleton<WorldGenerator>.Instance == null)
            {
                var wg = UnityEngine.Object.FindObjectOfType<WorldGenerator>(true);
                if (wg != null)
                {
                    if (!wg.gameObject.activeSelf) wg.gameObject.SetActive(true);
                    wg.registerMe();
                    LogMessage($"[LOAD-FIX] WorldGenerator 未注册 → 已定位并 registerMe（name={wg.name} active={wg.gameObject.activeSelf}）");
                }
                else if (Time.unscaledTime >= nextWorldGenProbeAt)
                {
                    nextWorldGenProbeAt = Time.unscaledTime + 5f;
                    LogMessage($"[LOAD-FIX] 场景中暂无 WorldGenerator（含 inactive），已等待 {elapsed:F0} 秒。");
                }
            }
        }
        catch (Exception error) { log?.LogWarning($"[LOAD-FIX] WorldGenerator 注册尝试失败：{error.Message}"); }

        // ② vanilla 路径未启动 Load 时兜底主动触发（只一次；WorldGenerator 未注册前不启动，避免 Load 末尾 NRE）
        if (clientSaveLoadKicked) return;
        if (DarkwoodLoadFinishedPatch.EntryRealtime > 0f) return; // vanilla 已进入 Load
        if (elapsed < 3f) return;                                  // 给 WorldGenerator.Start 的 1.6s Invoke 留时间
        try
        {
            var sm = Singleton<SaveManager>.Instance;
            if (sm == null) return;
            if (Singleton<WorldGenerator>.Instance == null) return;
            clientSaveLoadKicked = true;
            LogMessage($"[LOAD-FIX] vanilla 未触发存档加载（WorldGenerator.Start 未重跑）→ 主动启动 SaveManager.Load（已等待 {elapsed:F0} 秒）。");
            sm.StartCoroutine(sm.Load());
        }
        catch (Exception error) { log?.LogWarning($"[LOAD-FIX] 主动启动存档加载失败：{error.Message}"); }
    }
}
