using Plappy.Library;

namespace Plappy.Sync;

internal enum StandStep { Ready, Wait, UseGround }

/// <summary>Leave the previous seat before choosing how to play a standing loop.</summary>
internal sealed class StandUp
{
    private long next;
    private int attempts;
    private Posture? leaving;

    public bool LeavingSeat(long now) => leaving is Posture.Chair or Posture.Doze && now < next + ChairSit.StepTime;

    public StandStep Next(Posture current, long now, Func<Posture, bool> rise)
    {
        if (attempts > 0 && now < next)
            return StandStep.Wait;
        if (current is not (Posture.Ground or Posture.Chair or Posture.Doze))
        {
            leaving = null;
            return StandStep.Ready;
        }
        // A refused emote can be on cooldown. Never send an accepted toggle twice.
        if (leaving != null || attempts == 2)
            return StandStep.UseGround;
        if (rise(current))
            leaving = current;
        attempts++;
        next = now + ChairSit.StepTime;
        return StandStep.Wait;
    }
}
