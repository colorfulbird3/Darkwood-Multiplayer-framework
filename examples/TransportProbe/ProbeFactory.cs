using System;
using DarkwoodMultiplayerFramework.Network;

namespace Dmf.Examples;

// Observe creation only. No packet, address or player data is logged.
// 仅记录端点创建，不读取数据包、地址或玩家信息。
public sealed class ProbeFactory : ITransportFactory
{
    private readonly Action<string> log;
    public ProbeFactory(Action<string> log) => this.log = log;

    public ITransport CreateClient(string telepathyPath)
    {
        log("DMF client / TCP");
        return new TelepathyClientTransport(telepathyPath);
    }

    public IServerTransport CreateServer(string telepathyPath)
    {
        log("DMF host / TCP");
        return new TelepathyServerTransport(telepathyPath);
    }
}
