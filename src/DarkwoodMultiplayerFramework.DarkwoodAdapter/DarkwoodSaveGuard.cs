using System;
using System.IO;
using BepInEx;
using HarmonyLib;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// 存档保护（远程真机坏档事故的机制性防线）。背景：多端反复用同一存档联机时，Darkwood 的常驻单例
/// （SaveManager 路径字段 / Core.currentProfile / 世界对象）在进程内无法干净换档，一旦在"客机残留状态"
/// 下写档，就会把主机世界的数据写进本地存档 → 两份存档互相污染并损坏（真机已复现）。
/// 防线 ①：客机联机期间 / 断开后未重启 → 拦截一切 SaveManager.Save 调用（客机只读主机档，不需要写本地档）。
/// </summary>
[HarmonyPatch(typeof(SaveManager), "Save", new[] { typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool) })]
internal static class DarkwoodSaveGuardPatch
{
    private static bool Prefix(SaveManager __instance)
    {
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null) return true;
        if (!DarkwoodMultiplayerFramework.Core.SaveIsolationPlan.ShouldBlockClientSave(runtime.IsClient, runtime.SaveGuardActive)) return true;
        DarkwoodAdapterRuntime.LogMessage("[SAVE-GUARD] 已拦截本地存档写入（客机联机会话期间，或曾加载过主机存档且未重启）。" +
            "在残留状态下写档会把他人世界写入你的存档，请重启游戏后再进行单机游玩或开主机。");
        // Daytime exits wait for their own save callback to unlock input. Complete
        // just that transition, without saving or notifying other save listeners.
        if (runtime.IsClient && __instance.onSaved != null)
        {
            foreach (var callback in __instance.onSaved.GetInvocationList())
            {
                if (callback.Target is OutsideLocations room && room != null && room.returningToWorld &&
                    callback.Equals(new saveDelegate(room.returningOnSaved)))
                {
                    __instance.onSaved -= room.returningOnSaved;
                    room.returningOnSaved();
                    DarkwoodAdapterRuntime.LogMessage("[INSTANCE] guest return completed without writing a save");
                    break;
                }
            }
        }
        return false;
    }
}

/// <summary>防线 ②：主机把存档发给客机之前，先备份本机玩家原档（出问题可一键恢复）。</summary>
internal static class DarkwoodSaveBackup
{
    private static readonly string[] RootFiles = { "profs.dat", "profs.dat_bak", "playerState.dat" };

    public static void BackupActiveProfile(string baseDirectory, int profileId, string reason)
    {
        try
        {
            if (string.IsNullOrEmpty(baseDirectory) || !Directory.Exists(baseDirectory)) return;
            var root = Path.Combine(Paths.BepInExRootPath, "DarkwoodMPBackups", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(root);
            foreach (var name in RootFiles)
            {
                var source = Path.Combine(baseDirectory, name);
                if (File.Exists(source)) File.Copy(source, Path.Combine(root, name), true);
            }
            var profileDirectory = Path.Combine(baseDirectory, "prof" + profileId);
            if (Directory.Exists(profileDirectory))
            {
                var destination = Path.Combine(root, "prof" + profileId);
                Directory.CreateDirectory(destination);
                foreach (var source in Directory.GetFiles(profileDirectory))
                    File.Copy(source, Path.Combine(destination, Path.GetFileName(source)), true);
            }
            DarkwoodAdapterRuntime.LogMessage($"[SAVE-BACKUP] 已备份当前存档（{reason}）→ {root}");
        }
        catch (Exception error) { DarkwoodAdapterRuntime.LogMessage("[SAVE-BACKUP] 备份失败（不影响联机）：" + error.Message); }
    }
}
