using System;

namespace DarkwoodMultiplayerFramework.Core;

/// <summary>A single host-timed rescue. A start packet alone cannot revive a player.</summary>
public sealed class RescueHold
{
    public const float Duration = 7f;
    public const float PulseInterval = 0.15f;
    public const float PulseTimeout = 0.8f;
    // Player.selectableMaxDistance in the game. World height represents render layers.
    public const float Range = 120f;
    public int RescuerId { get; }
    public int TargetId { get; }
    private readonly float started;
    private float lastPulse;

    public RescueHold(int rescuer, int target, float now)
    {
        if (rescuer < 0 || target < 0 || rescuer == target) throw new ArgumentException("Invalid rescue pair");
        RescuerId = rescuer;
        TargetId = target;
        started = lastPulse = now;
    }

    public static bool InRange(float dx, float dz) => dx * dx + dz * dz <= Range * Range;
    public static float RevivedValue(float maximumHealth) => maximumHealth * 0.1f;

    public bool IsHeld(float now) => now >= lastPulse && now - lastPulse <= PulseTimeout;
    public bool Pulse(int rescuer, float now)
    {
        if (rescuer != RescuerId || !IsHeld(now)) return false;
        lastPulse = now;
        return true;
    }

    public float Progress(float now) => IsHeld(now) ? Math.Min(1f, (now - started) / Duration) : 0f;
}
