using System.Text.Json.Nodes;
using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class ContactPacketScenarios
{
    private static HostPacket Invite(int roles) => new("abc01234", "Dance", "Duet", 0,
        [.. Enumerable.Range(0, roles).Select(i => new PacketRole("uid" + i, "Role " + i, "emote/hug", new string('A', 40), 2000, "", default, 0))]);

    private static JoinPacket Reply(PairSession one) =>
        (JoinPacket)PairPacket.Read(PairPacket.Write(one.Answer(JoinStage.Ready, "", null, default)))!;

    private static HostPacket Told(HostPacket host) => (HostPacket)PairPacket.Read(PairPacket.Write(host))!;

    public static void Run()
    {
        var host = PairSession.Invite(Invite(3), 0);
        var guest = PairSession.Join(host.Packet, host.Self, "uid1", 0)!;
        var third = PairSession.Join(host.Packet, host.Self, "uid2", 0)!;
        var spot = new HandSpot(1, new SurfaceSpot(1_234_567, ulong.MaxValue, 31_000, 34_535));
        host.Receive(guest.Self, Reply(guest), 0, 0);
        host.Receive(third.Self, Reply(third), 0, 0);
        host.Tick(true, 0);
        Check(host.Packet.Can.HasFlag(Can.HandContact), "everyone has agreed to hand contact");
        guest.Receive(host.Self, Told(host.Packet), 0, 1);
        third.Receive(host.Self, Told(host.Packet), 0, 1);
        guest.SetHands(spot, spot with { Target = 2 });
        var placed = Reply(guest);
        host.Receive("stranger", placed, 0, 2);
        host.Receive(guest.Self, placed with { Session = "00000000" }, 0, 2);
        host.Receive(guest.Self, placed with { Hands = placed.Hands! with { Left = spot with { Target = 5 } } }, 0, 2);
        Same(null, host.HandsFor(1), "session checks the uid, token's session and actual roster bounds");
        host.Receive(guest.Self, placed, 0, 2);
        Same(placed.Hands, host.HandsFor(1), "a guest places two hands");
        Same(null, host.HandsFor(2), "a join carries only its author's hands");
        host.SetHands(null, spot);
        var both = Told(host.Packet);
        third.Receive(host.Self, both, 0, 3);
        Same(spot, third.HandsFor(0)?.Right, "host right hand reaches the guest");
        Same(placed.Hands, third.HandsFor(1), "third participant sees the exact guest anchors");
        var late = PairSession.Join(both, host.Self, "uid2", 3)!;
        late.Receive(host.Self, both, 0, 3);
        Same(placed.Hands, late.HandsFor(1), "one retained packet gives a late reader the full hold");

        guest.SetHands(spot, spot with { Target = 2 });
        Same(placed.Hands, Reply(guest).Hands, "repeated publication reuses the revision");
        guest.SetHands(null, null);
        var released = Reply(guest);
        host.Receive(guest.Self, released, 0, 4);
        host.Receive(guest.Self, placed, 0, 5);
        Check(host.HandsFor(1) is { Released: true, Revision: 2 }, "a delayed guest packet cannot restore a released hold");
        third.Receive(host.Self, Told(host.Packet), 0, 5);
        third.Receive(host.Self, both, 0, 6);
        Same(released.Hands, third.HandsFor(1), "out-of-order host snapshots preserve releases");
        var older = third.Answer(JoinStage.Ready, "", null, default) with { Can = Can.Speed | Can.Queue };
        host.Receive(third.Self, older, 0, 7);
        Check(!PairPacket.Write(host.Packet).Contains("\"f\":") && host.HandsFor(0) == null, "an older participant keeps ordinary playback");

        var wrong = JsonNode.Parse(PairPacket.Write(placed))!.AsObject();
        foreach (var corrupt in new[] { "!", "", Convert.ToBase64String(new byte[4]), ContactPacket.Write([null, placed.Hands]),
            ContactPacket.Write([new HandSpots(-1, null, null)]), ContactPacket.Write([new HandSpots(2, spot with { Spot = spot.Spot with { B = ushort.MaxValue } }, null)]) })
        {
            wrong["f"] = corrupt;
            Same(null, PairPacket.Read(wrong.ToJsonString()), "reject invalid or foreign-owned contact data");
        }

        var all = Enumerable.Repeat<HandSpots?>(new HandSpots(int.MaxValue, spot, spot), PairPacket.MaxRoles).ToArray();
        var roomy = Told(Invite(PairPacket.MaxRoles) with { Hands = all, Can = Can.All });
        Check(all.SequenceEqual(roomy.Hands!), "all twelve anchors fit an ordinary six-role packet");
        var label = string.Concat(Enumerable.Repeat("🐈", 55));
        var busy = roomy with { Name = label, Source = label, Movable = 63, Posing = 63, Round = 600_000, Muted = true, Height = .1234f,
            Dps = [.. Enumerable.Repeat(new DpsLink(0, 1, 2), DpsLink.Most)], Pace = new Pace(123456.7891, 1.2345f, 1_800_000_000_123),
            Roles = [.. roomy.Roles.Select((r, i) => r with { Uid = new string((char)('a' + i), 36), Name = label, Key = "emote/some_long_emote_name_loop",
                Carrier = "chara/human/c1801/animation/a0001/bt_common/emote/some_long_emote_name.pap", Move = 100_000,
                Size = PairPacket.MaxFile, Place = new Placement(1.2345f, 1.2345f, 1.2345f, 123.4567f), Lead = 1.2345f })] };
        var text = PairPacket.Write(busy);
        var packed = PairPacket.Read(text) as HostPacket;
        Check(text.Length <= PairPacket.MaxLength && packed?.Roles.Count == 6 && packed.Movable == 63 && packed.Dps.Count == busy.Dps.Count,
            "a packed six-role packet keeps its playback state");
        Check(packed?.Hands is { } entries && entries.Any(entry => entry is { Released: true, Omitted: true }) && entries.All(entry => entry?.Revision == int.MaxValue),
            "size pressure marks omitted hands with the revision of each affected hold");
        var viewer = PairSession.Join(busy, busy.Roles[0].Uid, busy.Roles[1].Uid, 10)!;
        viewer.Receive(viewer.HostUid, packed! with { Start = 1500 }, 0, 10);
        viewer.Receive(viewer.HostUid, busy with { Start = 1500 }, 2, 11);
        Check(packed?.Hands?.Index().Where(h => h.Item is { Released: true } && h.Index != 1)
            .All(h => viewer.HandsFor(h.Index) is { Omitted: true }) == true, "delayed full snapshots cannot revive a fit omitted by a newer snapshot");
        viewer.Receive(viewer.HostUid, busy with { Start = 1500 }, 0, 12);
        Check(packed?.Hands?.Index().Where(h => h.Item is { Released: true } && h.Index != 1)
            .All(h => viewer.HandsFor(h.Index) == all[h.Index]) == true, "a newer full snapshot restores the fit at the original owner revision");
    }
}
