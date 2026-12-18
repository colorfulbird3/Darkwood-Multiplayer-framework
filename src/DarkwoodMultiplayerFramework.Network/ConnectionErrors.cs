using System;
using System.Net.Sockets;

namespace DarkwoodMultiplayerFramework.Network;

internal interface IConnectErrorSource
{
    string? ConnectError { get; }
}

/// <summary>Local failure categories. Protocol rejection codes stay unchanged on the wire.</summary>
public static class ConnectionErrors
{
    public static string SocketCode(SocketError error) => error switch
    {
        SocketError.ConnectionRefused => "TCP_CONNECTION_REFUSED",
        SocketError.TimedOut => "TCP_CONNECT_TIMEOUT",
        SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown => "TCP_UNREACHABLE",
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "TCP_ADDRESS_UNKNOWN",
        SocketError.AddressAlreadyInUse => "TCP_PORT_IN_USE",
        SocketError.AccessDenied => "TCP_ACCESS_DENIED",
        _ => "TCP_CONNECT_FAILED"
    };

    // Only show a bounded code. A remote reject may include untrusted text, paths or markup.
    public static string Code(string? error)
    {
        if (string.IsNullOrEmpty(error)) return "UNKNOWN";
        int count = 0;
        foreach (var c in error!)
        {
            if (c == ' ' || c == ':' || c == '(') break;
            if (++count > 48 || !(c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '_')) return "UNKNOWN";
        }
        return count == 0 ? "UNKNOWN" : error!.Substring(0, count);
    }

    public static string Describe(string? error, int port)
    {
        var code = Code(error);
        var message = code switch
        {
            "STEAM_HANDSHAKE_TIMEOUT" => "Steam 已连接，但等待主机握手超时。请确认主机游戏仍在响应。",
            "STEAM_HANDSHAKE_DISCONNECTED" => "Steam 连接在握手期间中断。请确认房间仍有空位，双方安装包一致。",
            "STEAM_CONNECT_FAILED" => "Steam 好友连接失败。请确认双方在线、主机已就绪、允许好友加入且有空位。",
            "STEAM_CONNECT_TIMEOUT" => "Steam P2P 连接超时。请检查 Steam 网络状态，再从好友列表重试。",
            "TCP_CONNECTION_REFUSED" => $"对方拒绝了 TCP 连接（端口 {port}）。请让主机确认已创建房间并正在监听这个端口，再核对主机地址。",
            "TCP_CONNECT_FAILED" or "TRANSPORT_CONNECT_FAILED" => $"无法连接主机的 TCP 端口 {port}。请核对地址和端口，确认主机已开始监听。使用 Radmin 时请加入同一网络。",
            "TCP_CONNECT_TIMEOUT" => $"连接主机超时（TCP {port}）。请检查网络是否互通，以及主机防火墙是否允许该端口入站。",
            "TCP_UNREACHABLE" => "无法到达主机。请检查网络连接。使用 Radmin 时，请确认双方在同一网络且主机在线。",
            "TCP_ADDRESS_UNKNOWN" => "无法解析主机地址。请填写主机的 IP 或主机名，端口请单独填写。",
            "TCP_PORT_IN_USE" => $"本机 TCP 端口 {port} 已被占用。请关闭占用端口的程序，或换一个端口并告诉队友。",
            "TCP_ACCESS_DENIED" => $"系统不允许使用 TCP 端口 {port}。请检查端口是否被占用或受系统限制。",
            "HOST_LISTEN_FAILED" => $"主机未能监听 TCP 端口 {port}。请检查端口占用和网络设置，再重新创建房间。",
            "HOST_LISTENER_STOPPED" => $"主机已停止监听 TCP 端口 {port}。请重新创建房间。",
            "HANDSHAKE_TIMEOUT" => "TCP 已接通，但主机未及时回复联机握手。请确认端口对应 DMF，且主机游戏仍在响应。",
            "HANDSHAKE_DISCONNECTED" => "TCP 已接通，但握手完成前连接中断。请核对端口，并查看主机的联机日志。",
            "INCOMPATIBLE_FRAMEWORK_VERSION" => "双方的 DMF 协议版本不同。请使用同一份联机安装包。",
            "INCOMPATIBLE_GAME_BUILD" => "双方的 Darkwood 游戏版本不同。请将游戏更新到相同版本。",
            "BUILD_MISMATCH" or "BUILD_SOURCE_FINGERPRINT_MISMATCH" or "BUILD_SOURCE_HASH_MISMATCH" => "双方的 DMF 构建不同。即使显示的版本号相同，也请用同一份安装包重新安装。",
            "BUILD_DIRTY" => "有一端使用了含未提交改动的开发构建。请双方使用同一份干净构建。",
            "SESSION_FULL" => "房间已满。请让主机检查联机人数设置，人数包含主机本人。",
            "INVALID_HANDSHAKE_PACKET" => "握手数据无效。请核对端口，并确认双方使用同一份联机安装包。",
            "TRANSPORT_DISCONNECTED" or "CLIENT_DISCONNECTED" => "与主机的连接已断开。请确认主机仍在运行，并检查网络连接。",
            "CLIENT_PROTOCOL_FAILED" or "TRANSPORT_TICK_FAILED" => "联机数据处理失败。请停止联机，核对双方安装包后重试。",
            "HOST_HANDLER_FAILED" => "主机处理联机请求失败。请查看主机日志。",
            "SAVE_LOAD_FAILED" => "无法加载主机存档。请重启游戏，从主菜单重新加入。",
            "SAVE_LOAD_TIMEOUT" or "LOAD_TIMEOUT" => "等待游戏加载超时。请检查主机进度，重启游戏后再加入。",
            "RESTART_REQUIRED" or "CLEAN_START_REQUIRED" => "为保护本地存档，请完全退出游戏并重启，再进行联机。",
            "SCENE_MISMATCH" or "BINDING_SCENE_MISMATCH" => "双方所在场景不同。请等待主机切换完成后重新加入。",
            "REGISTRY_BUILD_FAILED" or "REGISTRY_REQUEST_FAILED" or "BINDING_COUNT_MISMATCH" or "ENTITY_BINDING_INCOMPLETE" or "RESYNC_REQUIRED" or "WORLD_FLOW_FAILED"
                => "世界同步失败。请停止联机，等待主机加载完成后重新加入。",
            _ => "联机遇到错误。请查看 BepInEx 日志了解详情。"
        };
        return message + " [" + code + "]";
    }
}
