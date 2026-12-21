#if NET472
using System;
using BepInEx;
using DarkwoodMultiplayerFramework.Network;

namespace Dmf.Examples;

[BepInPlugin("dmf.example.transportprobe", "DMF Transport Probe", "1.0.0")]
[BepInDependency("com.darkwood.multiplayer.framework.rebuilt.adapter")]
public sealed class Plugin : BaseUnityPlugin
{
    private IDisposable? registration;

    private void Awake()
    {
        try
        {
            registration = TransportRegistry.Shared.Register(TransportRegistry.ApiVersion,
                new ProbeFactory(message => Logger.LogInfo(message)));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
            enabled = false;
        }
    }

    private void OnDestroy() => registration?.Dispose();
}
#endif
