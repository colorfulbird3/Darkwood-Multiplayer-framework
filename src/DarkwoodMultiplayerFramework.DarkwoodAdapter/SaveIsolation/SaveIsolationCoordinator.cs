using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using DarkwoodMultiplayerFramework.Core;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>
/// P0 存档隔离协调器（Adapter 侧）：把 <see cref="SaveIsolationPlan"/> 的纯逻辑落到磁盘。
/// 客机每次联机创建唯一 Session（Sessions/&lt;id&gt;/profile），只重定向到该目录；
/// 退出/失败时写状态标记并保留目录（异常退出不删除，便于恢复），绝不把会话档合并回玩家原档。
/// </summary>
internal static class SaveIsolationCoordinator
{
    private static readonly object Gate = new object();
    private static string _sessionId = string.Empty;
    private static string _sessionRoot = string.Empty;
    private static bool _ready;

    public static string CurrentSessionId { get { lock (Gate) return _sessionId; } }
    public static string CurrentSessionRoot { get { lock (Gate) return _sessionRoot; } }
    public static string CurrentProfileDirectory
    {
        get
        {
            lock (Gate) return string.IsNullOrEmpty(_sessionRoot) ? string.Empty : Path.Combine(_sessionRoot, "profile");
        }
    }
    public static bool SessionActive { get { lock (Gate) return !string.IsNullOrEmpty(_sessionId); } }

    private static string BepInExRoot => Paths.BepInExRootPath;

    /// <summary>创建新会话目录（profile/journal/recovery + metadata state=open），返回 sessionId。</summary>
    public static string BeginSession(string hostKey)
    {
        lock (Gate)
        {
            _sessionId = SaveIsolationPlan.NewSessionId();
            _sessionRoot = SaveIsolationPlan.SessionDirectory(BepInExRoot, _sessionId);
            Directory.CreateDirectory(Path.Combine(_sessionRoot, "profile"));
            Directory.CreateDirectory(Path.Combine(_sessionRoot, "journal"));
            Directory.CreateDirectory(Path.Combine(_sessionRoot, "recovery"));
            WriteMetadata("open", hostKey, null);
            _ready = false;
            SaveDiagnostics.Log($"[SAVE-ISOLATION] 新会话 {_sessionId}：{_sessionRoot}（host={hostKey}）");
            return _sessionId;
        }
    }

    /// <summary>会话工作档案就绪（安装成功 / 提供给 SaveManager 之前调用）。</summary>
    public static void MarkReady(string? note = null)
    {
        lock (Gate)
        {
            if (string.IsNullOrEmpty(_sessionId)) return;
            _ready = true;
            WriteMetadata("ready", string.Empty, note);
        }
    }

    /// <summary>结束会话：写 closed/abandoned/failed 标记，保留目录（不删除、不合并回原档）。返回会话目录。</summary>
    public static string EndSession(string state, string? note = null)
    {
        lock (Gate)
        {
            var root = _sessionRoot;
            if (!string.IsNullOrEmpty(_sessionId)) WriteMetadata(state, string.Empty, note);
            SaveDiagnostics.Log($"[SAVE-ISOLATION] 会话 {_sessionId} 结束（state={state}，目录保留）");
            _sessionId = string.Empty;
            _sessionRoot = string.Empty;
            _ready = false;
            PruneClosedSessions(keep: 3);
            return root;
        }
    }

    /// <summary>启动时扫描：state=open 的会话视为异常退出，标记 abandoned（保留目录，不合并）。</summary>
    public static void RecoverIncompleteSessions()
    {
        try
        {
            var root = SaveIsolationPlan.SessionsRoot(BepInExRoot);
            if (!Directory.Exists(root)) return;
            foreach (var directory in Directory.GetDirectories(root))
            {
                var metadataPath = Path.Combine(directory, "metadata.json");
                if (!File.Exists(metadataPath)) continue;
                var metadata = File.ReadAllText(metadataPath);
                if (metadata.IndexOf("\"state\":\"open\"", StringComparison.Ordinal) < 0) continue;
                var hostKey = ExtractField(metadata, "hostKey") ?? "unknown";
                File.WriteAllText(metadataPath, SaveIsolationPlan.BuildSessionMetadata("abandoned", hostKey, Path.GetFileName(directory), DateTime.UtcNow, "异常退出（启动时恢复扫描）"));
                SaveDiagnostics.Log($"[SAVE-ISOLATION] 发现异常退出会话 {Path.GetFileName(directory)}，已标记 abandoned（保留目录）");
            }
        }
        catch (Exception error) { SaveDiagnostics.Log("[SAVE-ISOLATION] 恢复扫描失败：" + error.Message); }
    }

    private static void WriteMetadata(string state, string hostKey, string? note)
    {
        try
        {
            if (string.IsNullOrEmpty(_sessionId) || string.IsNullOrEmpty(_sessionRoot)) return;
            var path = Path.Combine(_sessionRoot, "metadata.json");
            File.WriteAllText(path, SaveIsolationPlan.BuildSessionMetadata(state, hostKey, _sessionId, DateTime.UtcNow, note));
        }
        catch (Exception error) { SaveDiagnostics.Log("[SAVE-ISOLATION] 写 metadata 失败：" + error.Message); }
    }

    /// <summary>只清理已结束（非 open/ready）的旧会话，保留最近 keep 个；从不删除当前会话。</summary>
    private static void PruneClosedSessions(int keep)
    {
        try
        {
            var root = SaveIsolationPlan.SessionsRoot(BepInExRoot);
            if (!Directory.Exists(root)) return;
            var candidates = new List<(string Path, DateTime Created)>();
            foreach (var directory in Directory.GetDirectories(root))
            {
                var metadataPath = Path.Combine(directory, "metadata.json");
                if (!File.Exists(metadataPath)) continue;
                var metadata = File.ReadAllText(metadataPath);
                if (metadata.IndexOf("\"state\":\"open\"", StringComparison.Ordinal) >= 0) continue;
                if (metadata.IndexOf("\"state\":\"ready\"", StringComparison.Ordinal) >= 0) continue;
                candidates.Add((directory, Directory.GetLastWriteTimeUtc(directory)));
            }
            foreach (var stale in candidates.OrderByDescending(x => x.Created).Skip(keep))
            {
                try { Directory.Delete(stale.Path, true); SaveDiagnostics.Log("[SAVE-ISOLATION] 清理旧会话目录：" + stale.Path); }
                catch (Exception error) { SaveDiagnostics.Log("[SAVE-ISOLATION] 清理失败（保留）：" + error.Message); }
            }
        }
        catch (Exception error) { SaveDiagnostics.Log("[SAVE-ISOLATION] 清理会话失败：" + error.Message); }
    }

    private static string? ExtractField(string json, string field)
    {
        var marker = "\"" + field + "\":\"";
        var start = json.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += marker.Length;
        var end = json.IndexOf('"', start);
        return end > start ? json.Substring(start, end - start) : null;
    }
}
