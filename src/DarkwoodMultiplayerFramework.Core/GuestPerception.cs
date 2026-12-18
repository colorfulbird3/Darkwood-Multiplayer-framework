namespace DarkwoodMultiplayerFramework.Core;

public enum GuestObservation { None, Footsteps, Visible }

public static class GuestPerception
{
    public static GuestObservation Evaluate(float squaredDistance, float viewRange, float hearingRange,
        bool visible, bool running, bool downed, float age)
    {
        // Only positive comparisons pass, including for malformed floating-point input.
        if (downed || !(age >= 0 && age <= 1.5f) || !(squaredDistance >= 0) || float.IsInfinity(squaredDistance))
            return GuestObservation.None;
        if (visible && viewRange > 0 && squaredDistance <= viewRange * viewRange) return GuestObservation.Visible;
        if (running && hearingRange > 0 && squaredDistance < hearingRange * hearingRange) return GuestObservation.Footsteps;
        return GuestObservation.None;
    }

    // A defensive animal warns at a distance. Preserve the game's near/far
    // distinction and avoid oscillating when two players are equally close.
    public static bool PreferGuest(float guestSquared, float currentSquared, bool currentVisible, bool currentDown)
        => guestSquared >= 0 && guestSquared < float.PositiveInfinity &&
           (currentDown || !currentVisible || guestSquared < currentSquared);

    public static bool CanMeleeHit(bool overlapped, bool lineOfSight, bool downed, bool protectedNow,
        bool alreadyHit, float age) => overlapped && lineOfSight && !downed && !protectedNow &&
        !alreadyHit && age >= 0 && age <= 1.5f;

    public static bool Prefer(GuestObservation candidate, float distance, int peer, GuestObservation current,
        float bestDistance, int currentPeer) => candidate != GuestObservation.None &&
        (candidate > current || (candidate == current && (distance < bestDistance ||
            (distance == bestDistance && peer < currentPeer))));
}
