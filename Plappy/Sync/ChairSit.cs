using System.Numerics;
using Plappy.Library;

namespace Plappy.Sync;

/// <summary>One attempt at a real chair, before deciding which pose carries the animation.</summary>
internal sealed class ChairSit
{
    // The game refuses emotes that come faster, including a change of pose after sitting down.
    public const long StepTime = 900;
    private long? asked;
    private bool fromSeat;
    private bool done;

    public bool Pending => asked != null && !done;

    /// <summary>Only a known next role can take over a real seat. A possible future invitation isn't enough.</summary>
    public static bool Carry(Posture current, string? nextKey, bool realEmotes) =>
        realEmotes && current == Posture.Chair && nextKey != null && AnimPaths.PoseOf(nextKey).Posture == Posture.Chair;

    /// <summary>Once settled, the game's posture decides whether the ground copy is needed.</summary>
    public bool Settled(Posture current, long now, Func<bool> sit)
    {
        if (done)
            return true;
        if (asked is { } at)
        {
            if (now - at < StepTime)
                return false;
            // Sit may have stood us up from the previous pose. Only then ask again, now from standing.
            if (!fromSeat || current != Posture.Stand)
                return done = true;
        }
        if (current == Posture.Chair || !sit())
            return done = true;
        fromSeat = current is Posture.Ground or Posture.Doze;
        asked = now;
        return false;
    }

    /// <summary>Only the game's move onto the chair counts as a new starting spot.</summary>
    public bool Snapped(Posture current, bool walking) => Pending && current == Posture.Chair && !walking;

    /// <summary>The chair's draw offset turns with the body. Simple Heels adds its own offset on top.</summary>
    public static Vector3 Origin(Vector3 position, Vector3 seat, float yaw) =>
        position + Vector3.Transform(seat, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
}
