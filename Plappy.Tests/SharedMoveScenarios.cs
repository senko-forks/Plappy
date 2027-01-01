using System.Numerics;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class SharedMoveScenarios
{
    private static readonly Placement Spot = new(.25f, -.1f, 1, 15);

    private static HostPacket Invite(int count) => new(PairPacket.NewSession(), "Hug", "Hug mod", 0,
        [.. Enumerable.Range(0, count).Select(i => new PacketRole($"uid{i}", $"Role {i}", "emote/hug", new string('A', 40), 1000, "", default, 0))]) { Height = .1f };

    private static JoinPacket Reply(PairSession one, Placement? own = null, Placement? current = null) =>
        (JoinPacket)PairPacket.Read(PairPacket.Write(one.Answer(JoinStage.Ready, "", own, current ?? one.MyRole.Place)))!;

    private static void Tell(PairSession host, PairSession one) =>
        one.Receive(host.Self, PairPacket.Read(PairPacket.Write(host.Packet))!, 0, host.StartAt);

    private static PairSession[] Playing(int count)
    {
        var host = PairSession.Invite(Invite(count), 0);
        var others = host.Invited.Select(person => PairSession.Join(host.Packet, host.Self, person.Uid, 0)!).ToList();
        foreach (var one in others)
            host.Receive(one.Self, Reply(one), 0, 0);
        host.Tick(true, 0);
        host.TakeMove(true);
        foreach (var one in others)
        {
            Tell(host, one);
            one.TakeMove(true);
            host.Receive(one.Self, Reply(one), 0, host.StartAt);
        }
        foreach (var one in others)
            Tell(host, one);
        return [host, .. others];
    }

    public static void Partners()
    {
        var clients = Playing(2);
        var (host, one) = (clients[0], clients[1]);
        Same(3, one.Packet.Movable, "both clients can move");
        var old = Reply(one, default(Placement));
        host.MovePartner(1, Spot);
        var first = host.Packet;
        host.Receive(one.Self, old, 0, host.StartAt);
        Same(Spot, host.Packet.Roles[1].Place, "a spot sent before the drag cannot pull them back");
        Tell(host, one);
        Same(null, one.TakeMove(true, anchorReady: false), "a host redraw delays the move");
        var waiting = Reply(one, default(Placement));
        Same(0, waiting.SeenMove, "the move is still unacknowledged");
        host.Receive(one.Self, waiting, 0, host.StartAt);
        Same(Spot, host.Packet.Roles[1].Place, "a redraw does not undo the drag");
        Tell(host, one);
        Same(Spot, one.TakeMove(true), "host moves partner");
        Tell(host, one);
        Same(null, one.TakeMove(true), "only once");
        var own = Spot with { Left = -.3f };
        host.Receive(one.Self, Reply(one, own), 0, host.StartAt);
        Same(own, host.Packet.Roles[1].Place, "they can still move themselves");
        Tell(host, one);
        Same(null, one.TakeMove(true), "their own spot doesn't come back as a command");
        host.MovePartner(1, default);
        Tell(host, one);
        one.Receive(host.Self, first, 0, host.StartAt);
        Same(default(Placement), one.TakeMove(true), "the latest request wins, including the origin");
        one.MovePartner(0, Spot);
        var request = Reply(one);
        host.Receive("stranger", request, 0, host.StartAt);
        host.Receive(one.Self, request with { Session = "00000000" + host.Id }, 0, host.StartAt);
        Same(null, host.TakeMove(true), "only the accepted partner in this session");
        host.Receive(one.Self, request, 0, host.StartAt);
        Same(Spot, host.TakeMove(true), "partner moves host");
        host.Receive(one.Self, request, 0, host.StartAt);
        Same(null, host.TakeMove(true), "a repeated reply doesn't repeat the move");
    }

    public static void Several()
    {
        var clients = Playing(3);
        var (host, one, two) = (clients[0], clients[1], clients[2]);
        one.MovePartner(0, default);
        one.MovePartner(2, Spot);
        var before = Reply(one);
        one.MovePartner(0, Spot);
        host.Receive(one.Self, Reply(one), 0, host.StartAt);
        host.Receive(one.Self, before, 0, host.StartAt);
        Tell(host, two);
        Tell(host, one);
        Same(Spot, host.TakeMove(true), "latest request for the host");
        Same(Spot, two.TakeMove(true), "the other partner moves too, even with a skipped packet");
        Same(null, one.TakeMove(true), "the person moving their partners stays put");
        two.Pose(true);
        two.TakeMove(true);
        host.Receive(two.Self, Reply(two), 0, host.StartAt);
        Same(3, host.Packet.Movable, "a partner in GPose is unavailable");
        one.MovePartner(2, default);
        var late = Reply(one);
        host.Receive(one.Self, late, 0, host.StartAt);
        two.Pose(false);
        two.TakeMove(true);
        host.Receive(two.Self, Reply(two), 0, host.StartAt);
        host.Receive(one.Self, late, 0, host.StartAt);
        Tell(host, two);
        Same(null, two.TakeMove(true), "no delayed moves out of GPose");
        host.MovePartner(2, Spot);
        Tell(host, two);
        Same(null, two.TakeMove(true, anchorReady: false), "host is redrawing again");
        Same(null, two.TakeMove(false, anchorReady: false), "turning off line-up still declines a move during a redraw");
        host.Receive(two.Self, Reply(two, current: default(Placement)), 0, host.StartAt);
        Same(default, host.Packet.Roles[2].Place, "a declined move doesn't leave the host correcting their position");
        Same(null, two.TakeMove(true), "turning it back on applies nothing");
        host.Receive(two.Self, Reply(two, current: default(Placement)), 0, host.StartAt);
        host.Receive(one.Self, new JoinPacket(host.Id, JoinStage.Ready, "") { Place = Spot }, 0, host.StartAt);
        host.MovePartner(1, default);
        Same(Spot, host.Packet.Roles[1].Place, "an older partner can only move themselves");
        host.End("");
        host.MovePartner(2, Spot);
        Same(default, host.Packet.Roles[2].Place, "stop ends movement");
    }

    public static void Packets()
    {
        var host = Invite(2);
        var answer = new JoinPacket(host.Session, JoinStage.Ready, "") { Movable = true, Moves = [new SharedMove(0, 1, Spot)] };
        foreach (var bad in new SharedMove[][] {
            [new(-1, 1, Spot)], [new(PairPacket.MaxRoles, 1, Spot)], [new(1, 0, Spot)], [new(0, 1, Spot), new(0, 2, Spot)],
            [new(0, 1, new Placement(3, 0, 3, 0))], [new(0, 1, Spot with { Turn = 361 })],
        })
            Same(null, PairPacket.Read(PairPacket.Write(answer with { Moves = bad })), "refuse bad requests");
        Same(null, PairPacket.Read(PairPacket.Write(answer with { SeenMove = -1 })), "no negative acknowledgement");
        Same(null, PairPacket.Read(PairPacket.Write(host with { Movable = 4 })), "no absent role");
        var text = PairPacket.Write(host with { Roles = [host.Roles[0] with { Move = 1 }, host.Roles[1]] });
        foreach (var wrong in new[] { "[1]", "[1,-1]", "[1,0,1]", "false" })
            Same(null, PairPacket.Read(text.Replace("[1,0]", wrong)), "one valid number per role");
    }

    public static void Together()
    {
        var picks = MoveTarget.Choices(["Host", "You", "Bee"], 1);
        Check(picks is [{ Name: "Self", Mask: 2 }, { Name: "Host", Mask: 1 }, { Name: "Bee", Mask: 4 },
            { Name: "Partners", Mask: 5, Pivot: 0 }, { Name: "All", Mask: 7, Pivot: 1 }], "the same picks on either side of an invitation");
        Check(MoveTarget.Choices(["You", "Bee"], 0) is [{ Mask: 1 }, { Mask: 2 }, { Mask: 3 }], "no duplicate group for one partner");
        var drag = new SharedDrag(picks[^1], [new(Vector3.UnitX, 0), new(Vector3.Zero, 0), new(Vector3.UnitZ, MathF.PI)]);
        var places = new Placement[3];
        Check(drag.TryPlace(new Placement(0, 1, 0, 90), places), "all turn and rise together");
        Near(-1, places[0].Forward, .0001f, "host rotates about you");
        Near(1, places[2].Left, .0001f, "partner rotates about you");
        Check(places.All(p => p.Up == 1), "same lift");
        Near(0, LineUp.Wrap((places[2].Turn - 270) * MathF.PI / 180), .0001f, "facing turns too");
        Check(!drag.TryPlace(new Placement(3.1f, 0, 0, 0), places), "stop the whole group if one is out of reach");
        Check(drag.TryPlace(default, places) && places[0].Left == 1 && places[2].Forward == 1, "a drag always goes from its beginning");
    }
}
