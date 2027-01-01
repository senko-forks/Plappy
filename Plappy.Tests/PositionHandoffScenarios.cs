using System.Numerics;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class PositionHandoffScenarios
{
    public static void Actors()
    {
        var (self, partner, other) = (PositionActor.Self, PositionActor.Cast(4), PositionActor.Scene(201, 1400, 17));
        var (mine, theirs, third) = (new Standing(new Vector3(1, 2, 3), MathF.PI), new Standing(new Vector3(2, 2, 4), -MathF.PI / 2),
            new Standing(new Vector3(4, 3, 5), 1));
        var snapshot = new PositionHandoff(12, true, new Dictionary<PositionActor, Standing> { [self] = mine, [partner] = theirs, [other] = third }, null);
        Check(snapshot.InScene(12, true) && !snapshot.InScene(12, false) && !snapshot.InScene(13, true), "keep a snapshot within its scene");
        Same(null, snapshot.For(PositionActor.Scene(201, 1401, 17)), "the same slot holding another actor");
        Same(null, snapshot.For(PositionActor.Scene(201, 1400, 18)), "a reused allocation with a different object identity");
        Same(null, snapshot.For(PositionActor.Cast(5)), "a new copy has its own identity");
        Same(null, snapshot.For(PositionActor.Peer("4")), "guest IDs and shared player IDs do not mix");

        // The partner takes the anchor role next. Each actor keeps their own position and yaw.
        var anchor = snapshot.For(partner)!.Value;
        foreach (var actor in new[] { self, partner, other })
        {
            var (at, yaw) = LineUp.Spot(anchor.At, anchor.Yaw, snapshot.From(actor, anchor)!.Value);
            Check(!new Standing(at, yaw).Off(snapshot.For(actor)!.Value), "rebasing keeps the actor's position and facing");
        }
        var moved = mine with { At = mine.At + Vector3.UnitZ };
        var next = snapshot with { Actors = new Dictionary<PositionActor, Standing> { [self] = moved, [partner] = theirs } };
        Check(next.For(self) == moved && next.For(other) == null, "the following transition carries the latest cast and moves");
    }

    public static void SharedReach()
    {
        var peer = PositionActor.Peer("peer");
        var anchor = new Standing(new Vector3(10, 0, 0), MathF.PI / 2);
        var spot = new Standing(new Vector3(10, .25f, 2), 0);
        var ownOffset = new Placement(.25f, 0, .1f, 45);
        var kept = new PositionHandoff(12, false, new Dictionary<PositionActor, Standing> { [peer] = spot }, ownOffset);
        var self = kept with { Actors = new Dictionary<PositionActor, Standing> { [PositionActor.Self] = spot } };
        Check(self.Pending(0, false) && !self.Pending(0, true), "retain our own position until the host appears or a new drag takes over");
        Check(!kept.Pending(0, false) && kept.Pending(2, true), "only partners still awaiting a move keep a peer-only snapshot alive");
        var place = kept.From(peer, anchor, shared: true)!.Value;
        var (at, turn) = LineUp.Spot(anchor.At, anchor.Yaw, place);
        Check(!spot.Off(new Standing(at, turn)), "the placement resolves in the new host's frame");
        var farther = anchor with { At = anchor.At + 5 * Vector3.UnitX };
        Same(null, kept.From(peer, farther, shared: true), "outside the existing shared movement reach");
        Check(kept.From(peer, farther) != null, "local casts have no shared reach limit");
        Same(null, kept.From(PositionActor.Peer("new"), anchor, shared: true), "a new partner uses the next animation's place");
        Same(ownOffset, kept.OwnOffset, "the player's Simple Heels offset is independent of the shared anchor");
    }
}
