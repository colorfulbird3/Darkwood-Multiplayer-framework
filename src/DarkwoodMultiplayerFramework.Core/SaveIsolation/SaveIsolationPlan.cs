using System;
using System.IO;
using System.Text;

namespace DarkwoodMultiplayerFramework.Core;

/// <summary>
/// P0 存档隔离（纯逻辑，可在无 Unity 的测试项目中验证）。
/// 目录约定：
///   BepInEx/DarkwoodMPClientSaves/
///     Hosts/&lt;HostKey&gt;/snapshot/          主机快照缓存（保留，不在会话间共享可写目录）
///     Sessions/&lt;SessionGuid&gt;/profile/     本次联机实际使用的工作档案
///                          /metadata.json   会话状态（open/ready/closed/abandoned）
///                          /journal/        写入日志（预留）
///                          /recovery/       异常退出恢复信息（预留）
/// 客机只会被重定向到 Sessions/&lt;id&gt;/profile；Host 永远使用原版目录。
/// </summary>
public static class SaveIsolationPlan
{
    public const string RootFolderName = "DarkwoodMPClientSaves";

    public static string ClientSavesRoot(string bepinRoot)
    {
        if (string.IsNullOrWhiteSpace(bepinRoot)) throw new ArgumentException("bepinRoot is required", nameof(bepinRoot));
        return Path.Combine(bepinRoot, RootFolderName);
    }

    public static string HostsRoot(string bepinRoot) => Path.Combine(ClientSavesRoot(bepinRoot), "Hosts");

    public static string SessionsRoot(string bepinRoot) => Path.Combine(ClientSavesRoot(bepinRoot), "Sessions");

    public static string HostSnapshotDirectory(string bepinRoot, string hostKey)
        => Path.Combine(HostsRoot(bepinRoot), SanitizeComponent(hostKey), "snapshot");

    public static string SessionDirectory(string bepinRoot, string sessionId)
        => Path.Combine(SessionsRoot(bepinRoot), SanitizeComponent(sessionId));

    public static string SessionProfileDirectory(string bepinRoot, string sessionId)
        => Path.Combine(SessionDirectory(bepinRoot, sessionId), "profile");

    public static string SessionJournalDirectory(string bepinRoot, string sessionId)
        => Path.Combine(SessionDirectory(bepinRoot, sessionId), "journal");

    public static string SessionRecoveryDirectory(string bepinRoot, string sessionId)
        => Path.Combine(SessionDirectory(bepinRoot, sessionId), "recovery");

    public static string SessionMetadataPath(string bepinRoot, string sessionId)
        => Path.Combine(SessionDirectory(bepinRoot, sessionId), "metadata.json");

    /// <summary>生成新的会话 ID（时间戳 + 随机后缀，天然按时间排序）。</summary>
    public static string NewSessionId() => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    /// <summary>把任意字符串变成安全的单级目录名：只保留 [A-Za-z0-9._-]，拒绝空/穿越/分隔符，限制 64 字符。</summary>
    public static string SanitizeComponent(string? raw, string fallback = "unknown")
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var text = raw.Trim();
        var builder = new StringBuilder(Math.Min(text.Length, 64));
        foreach (var ch in text)
        {
            if (builder.Length >= 64) break;
            var safe = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '.' || ch == '_' || ch == '-';
            if (safe) builder.Append(ch);
            else builder.Append('_');
        }
        var result = builder.ToString().Trim('.', '_', '-');
        if (result.Length == 0 || result == "." || result == "..") return fallback;
        return result;
    }

    /// <summary>candidate 是否位于 root 之内（规范化后按目录前缀比较，大小写不敏感；防路径穿越）。</summary>
    public static bool IsWithin(string root, string candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate)) return false;
        string fullRoot, fullCandidate;
        try
        {
            fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            fullCandidate = Path.GetFullPath(candidate);
        }
        catch (Exception) { return false; }
        return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// P0 写档判定：客机（任何阶段）一律禁止写本地存档；Host 仅在"曾作为客机、未重启"的
    /// 保护态（SaveGuardActive）下禁止。返回值 true = 必须拦截本次 Save。
    /// </summary>
    public static bool ShouldBlockClientSave(bool isClient, bool saveGuardActive) => isClient || saveGuardActive;

    /// <summary>客机是否应把 baseSaveDirectory 重定向到会话目录（会话目录非空即重定向；未就绪不重定向，由写档守卫拦截）。</summary>
    public static bool ShouldRedirectClientSaveDirectory(bool isClient, string? sessionProfileDirectory)
        => isClient && !string.IsNullOrWhiteSpace(sessionProfileDirectory);

    /// <summary>会话元数据（手写 JSON，避免引入额外依赖）。</summary>
    public static string BuildSessionMetadata(string state, string hostKey, string sessionId, DateTime createdAtUtc, string? note = null)
    {
        var escapedNote = (note ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        return "{\"state\":\"" + state + "\",\"hostKey\":\"" + SanitizeComponent(hostKey) +
               "\",\"sessionId\":\"" + SanitizeComponent(sessionId) +
               "\",\"createdUtc\":\"" + createdAtUtc.ToString("o") + "\",\"note\":\"" + escapedNote + "\"}";
    }
}
