namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>存档隔离诊断输出（统一前缀，便于真机日志筛查）。</summary>
internal static class SaveDiagnostics
{
    public static void Log(string message) => DarkwoodAdapterRuntime.LogMessage(message);
    public static void Warn(string message) => DarkwoodAdapterRuntime.LogMessage("[SAVE-WARN] " + message);
}
