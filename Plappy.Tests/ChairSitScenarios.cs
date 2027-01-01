using System.Numerics;
using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class ChairSitScenarios
{
    private const long Wait = ChairSit.StepTime;

    public static void Sitting()
    {
        var asks = 0;
        bool Sit() { asks++; return true; }
        var chair = new ChairSit();
        Check(!chair.Snapped(Posture.Chair, false), "no move allowed before Sit");
        Check(!chair.Settled(Posture.Stand, 0, Sit), "ask for the nearest seat");
        Check(!chair.Settled(Posture.Stand, 16, Sit), "wait for the mode before choosing the ground copy");
        Check(chair.Snapped(Posture.Chair, false), "the game's move onto the chair is allowed");
        Check(!chair.Snapped(Posture.Stand, false) && !chair.Snapped(Posture.Chair, true), "walking still stops playback");
        Check(!chair.Settled(Posture.Chair, Wait - 1, Sit) && chair.Settled(Posture.Chair, Wait, Sit), "let the seat settle before changing pose");
        Check(!chair.Snapped(Posture.Chair, false), "the new start stays put");
        Check(new ChairSit().Settled(Posture.Chair, 0, Sit), "keep a chair between animations");
        Same(1, asks, "never toggle a chair off");
        Check(ChairSit.Carry(Posture.Chair, "emote/s_pose02_loop", true), "another chair role keeps the current seat");
        Check(!ChairSit.Carry(Posture.Chair, null, true) && !ChairSit.Carry(Posture.Chair, "resident/idle", true),
            "a stop, unknown successor or standing role releases the seat");
        Check(!ChairSit.Carry(Posture.Ground, "emote/sit", true) && !ChairSit.Carry(Posture.Chair, "emote/sit", false),
            "no handoff for a ground fallback or with real emotes off");

        var ground = new ChairSit();
        Check(!ground.Settled(Posture.Ground, 0, Sit) && !ground.Settled(Posture.Stand, Wait, Sit), "Sit stood us up, ask from standing");
        Check(ground.Settled(Posture.Chair, 2 * Wait, Sit), "seated on the second request");
        Same(3, asks, "one request from the ground, one standing");
    }

    public static void Fallback()
    {
        var refused = new ChairSit();
        Check(refused.Settled(Posture.Stand, 0, () => false) && !refused.Pending, "a refused Sit leaves the fallback available");
        foreach (var posture in new[] { Posture.Ground, Posture.Stand, Posture.Emote })
        {
            var chair = new ChairSit();
            var asks = 0;
            bool Sit() { asks++; return true; }
            Check(!chair.Settled(Posture.Stand, 0, Sit) && chair.Settled(posture, Wait, Sit), $"fall back from {posture}");
            Check(!chair.Snapped(posture, false) && chair.Settled(Posture.Stand, 3 * Wait, Sit), "no later snap or retry");
            Same(1, asks, "never toggle a ground result off");
        }
    }

    public static void Places()
    {
        var seat = new Vector3(0, -.5f, .42f);
        var host = new Vector3(5, 2, 1);
        var anchor = ChairSit.Origin(host, seat, MathF.PI / 2);
        Check(Vector3.Distance(anchor, new Vector3(5.42f, 1.5f, 1)) < .0001f, "the chair lowers the body and turns forward with it");
        Same(host, ChairSit.Origin(host, default, .7f), "no chair offset on the ground");
        var (spot, turn) = LineUp.Spot(anchor, MathF.PI / 2, new Placement(.15f, .04f, 0, 180));
        var partner = host + new Vector3(.3f, .1f, .2f);
        var line = new LineUp();
        var step = LineUpStep.Wait;
        for (long now = 0; now < 3000 && step != LineUpStep.Done; now += 16)
        {
            var yaw = .7f + line.Turn * MathF.PI / 180;
            var origin = ChairSit.Origin(partner, seat, yaw);
            var drawn = partner + Vector3.Transform(seat + line.Offset, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
            step = line.Next(origin, drawn, yaw, .7f, spot, turn, now);
        }
        Same(LineUpStep.Done, step, "different chairs and facing, lined up before playback");
        Near(-.06f, line.Offset.Y, .0001f, "only the difference in chair heights and the role's own lift");
        var (offset, _) = LineUp.Shift(ChairSit.Origin(partner, seat, turn), .7f, spot, turn);
        Check(Vector3.Distance(offset, line.Offset) < .002f, "moving there by hand gives the same temporary offset");
    }
}
