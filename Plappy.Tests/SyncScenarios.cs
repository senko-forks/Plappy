using System.Numerics;
using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class SyncScenarios
{
    private const string Hash = "0123456789ABCDEF0123456789ABCDEF01234567";

    private static HostPacket Packet(int people = 2) => new(PairPacket.NewSession(), "Hug", "Hug mod", 0,
        [.. Enumerable.Range(0, people).Select(i => new PacketRole($"uid{i}", $"Role {i}", "emote/hug", Hash, 1000 + i, string.Empty, new Placement(0, 0, i, 0), 0))]);

    public static void Packets()
    {
        var sent = Packet(3) with { Start = 1_800_000_000_123, Dps = [new DpsLink(1, 0, 2), new DpsLink(2, 1, 4)] };
        var read = PairPacket.Read(PairPacket.Write(sent)) as HostPacket;
        Check(read != null && read with { Roles = sent.Roles, Dps = sent.Dps } == sent && read.Roles.SequenceEqual(sent.Roles) && read.Dps.SequenceEqual(sent.Dps), "a host packet comes back whole");
        Check(PairPacket.Read(PairPacket.Write(sent with { Dps = [] })) is HostPacket { Dps.Count: 0, Round: 0 }, "one without a DPS");
        Check(PairPacket.Read(PairPacket.Write(sent with { Round = 4200 })) is HostPacket { Round: 4200 }, "one that repeats");
        Check(read is { Height: null } && PairPacket.Read(PairPacket.Write(sent with { Height = .0954f })) is HostPacket { Height: .0954f }, "the height of the host's shoes, when it is told");
        foreach (var stage in Enum.GetValues<JoinStage>())
        {
            var join = new JoinPacket(sent.Session, stage, "No file");
            Same(join, PairPacket.Read(PairPacket.Write(join)) as JoinPacket, $"an answer comes back whole: {stage}");
        }
        foreach (var letter in new[] { "n", "愛", "é", "🐈" })
        {
            string Long(int length) => string.Concat(Enumerable.Repeat(letter, length));
            var longest = PairPacket.Write(new HostPacket(sent.Session, Long(200), Long(200), sent.Start, [.. Enumerable.Range(0, PairPacket.MaxRoles).Select(i =>
                new PacketRole(new string((char)('a' + i), 36), "x" + Long(60), "emote/some_long_emote_name_loop", Hash, PairPacket.MaxFile,
                    "chara/human/c1801/animation/a0001/bt_common/emote/some_long_emote_name.pap", new Placement(1.2345f, 1.2345f, 1.2345f, 123.4567f), 1.2345f))])
                { Dps = [.. Enumerable.Repeat(new DpsLink(0, 1, 2), DpsLink.Most)], Round = PairPacket.MaxRound, Height = -.1234f,
                    Can = Can.Speed, Pace = new Pace(123456.7891, 1.2345f, sent.Start) });
            Check(longest.Length <= PairPacket.MaxLength && PairPacket.Read(longest) is HostPacket { Roles.Count: PairPacket.MaxRoles }, $"the longest packet fits and is read, named {letter}: {longest.Length}");
        }

        var good = PairPacket.Write(sent);
        foreach (var (bad, name) in new[]
        {
            ("", "nothing"), ("[]", "an array"), ("{}", "an empty object"), ("{\"v\":1", "half a packet"), (new string('x', PairPacket.MaxLength + 1), "too long"),
            (good.Replace("\"v\":2", "\"v\":1"), "an older version"), (good.Replace("emote/hug", "../../x"), "a path for a key"), (good.Replace(Hash, "zz"), "no hash"),
            (good.Replace("uid1", "uid0"), "the same person twice"), (good.Replace("1000", "-5"), "a negative size"), (good.Replace(",2,0,0]", ",9000,0,0]"), "a partner 9 km away"),
            (PairPacket.Write(sent with { Roles = [.. sent.Roles.Take(1)], Dps = [] }), "one person"),
            (PairPacket.Write(sent with { Dps = [new DpsLink(0, 3, 0)] }), "a DPS with nobody"), (PairPacket.Write(sent with { Dps = [new DpsLink(1, 1, 3)] }), "a DPS with oneself"),
            (PairPacket.Write(sent with { Dps = [new DpsLink(0, 1, 6)] }), "a DPS nowhere"), (good.Replace("[2,1,4]", "[2,1]"), "half a DPS"), (good.Replace("[2,1,4]", "7"), "no DPS at all"),
            (PairPacket.Write(sent with { Dps = [.. Enumerable.Repeat(new DpsLink(0, 1, 0), DpsLink.Most + 1)] }), "too many of them"),
            (PairPacket.Write(sent with { Round = 5 }), "a round of nothing"), (PairPacket.Write(sent with { Round = PairPacket.MaxRound + 1 }), "one without end"),
            (PairPacket.Write(sent with { Height = 9 }), "shoes 9 m high"),
            (PairPacket.Write(sent with { Session = sent.Session + "\n" }), "a session with a line break after it"),
            (PairPacket.Write(new JoinPacket(sent.Session + "\n", JoinStage.Ready, "")), "an answer to one"),
            (PairPacket.Write(sent with { Roles = [sent.Roles[0] with { Key = sent.Roles[0].Key + "\n" }, .. sent.Roles.Skip(1)] }), "a key with a line break after it"),
            (PairPacket.Write(sent with { Roles = [sent.Roles[0] with { Hash = sent.Roles[0].Hash + "\n" }, .. sent.Roles.Skip(1)] }), "a hash with a line break after it"),
        })
            Check(PairPacket.Read(bad) == null, $"refused: {name}");
        Check(PairPacket.Read(PairPacket.Write(sent with { Name = "a\nb##c" })) is HostPacket { Name: "ab# #c" }, "names are made safe to show");
    }

    public static void Session()
    {
        var packet = Packet(3);
        var host = PairSession.Invite(packet, 1000);
        var second = PairSession.Join(packet, "uid0", "uid1", 50_000)!;
        Check(PairSession.Join(packet, "uid2", "uid1", 0) == null, "only the host invites");
        Check(PairSession.Join(packet, "uid0", "stranger", 0) == null, "not without a role");

        host.Receive("uid1", new JoinPacket(packet.Session, JoinStage.Ready, ""), 0, 2000);
        host.Tick(true, 2000);
        Same(SessionStage.Preparing, host.Stage, "waits for the third");
        Check(!host.Settled, "nothing goes on before everyone said yes");
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Looking, ""), 0, 2100);
        Check(!host.Settled && !host.SomeoneMissing, "nor while someone still looks in their mods");
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Preparing, ""), 0, 2100);
        Check(host.Settled && !host.SomeoneMissing, "someone who has the file only gets ready: nothing to carry");
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Missing, ""), 0, 2100);
        Check(host.Settled && host.SomeoneMissing, "someone needs the file");
        host.Receive("stranger", new JoinPacket(packet.Session, JoinStage.Failed, ""), 0, 2100);
        host.Receive("uid2", new JoinPacket("ffffffff", JoinStage.Failed, ""), 0, 2100);
        Same(SessionStage.Preparing, host.Stage, "strangers and other sessions change nothing");
        host.Tick(true, 100_000);
        Same(SessionStage.Preparing, host.Stage, "a file has longer than an answer");
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Ready, ""), 0, 100_000);
        host.Tick(false, 100_000);
        Same(SessionStage.Preparing, host.Stage, "waits for the host's own files");
        host.Tick(true, 100_000);
        Same(100_000L + PairSession.StartDelay, host.StartAt, "starts a moment later");

        // The partner's clock is 49 s ahead; the first packet took 200 ms and the one with the start 900.
        second.Receive("uid0", packet, 49_200, 50_200);
        second.Receive("uid0", host.Packet, 49_900, 149_900);
        Same(SessionStage.Playing, second.Stage, "the partner plays");
        Same(host.StartAt + 49_200, second.StartAt, "from the same moment, by the fastest packet");
        second.Gone("uid0");
        Same(SessionStage.Ended, second.Stage, "ends with the host");

        host = PairSession.Invite(packet, 0);
        foreach (var uid in new[] { "uid1", "uid2" })
            host.Receive(uid, new JoinPacket(packet.Session, JoinStage.Missing, ""), 0, 10);
        Same("uid1 uid2 uid1 uid2 uid1 uid2", string.Join(' ', Enumerable.Range(0, 6).Select(_ => host.NextCarrier(_ => true))),
            "both missing partners get repeated attempts");
        Same("uid2", host.NextCarrier(uid => uid == "uid2"), "skip a partner without a carrier path");
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Ready, ""), 0, 30);
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Missing, ""), 20, 40);
        Same(null, host.NextCarrier(uid => uid == "uid2"), "a delayed answer cannot restart a completed transfer");
        Same("uid1", host.NextCarrier(_ => true), "keep trying for the remaining partner");
    }

    public static void Refusals()
    {
        var packet = Packet();
        var host = PairSession.Invite(packet, 0);
        host.Declined("uid1");
        Check(host is { Stage: SessionStage.Ended, Ending.Length: > 0 }, "declined");
        host = PairSession.Invite(packet, 0);
        host.Tick(true, PairSession.AnswerTime + 1);
        Same(SessionStage.Ended, host.Stage, "no answer");
        host = PairSession.Invite(packet, 0);
        host.Receive("uid1", new JoinPacket(packet.Session, JoinStage.Looking, ""), 0, 40_000);
        host.Receive("uid1", new JoinPacket(packet.Session, JoinStage.Missing, ""), 0, 41_000);
        host.Tick(true, 40_000 + PairSession.FileTime + 1);
        Same(SessionStage.Ended, host.Stage, "the file never came");
        host = PairSession.Invite(packet, 0);
        host.Gone("uid1");
        Same(SessionStage.Preparing, host.Stage, "someone who hasn't answered can't leave");
        var joiner = PairSession.Join(packet, "uid0", "uid1", 0)!;
        var role = packet.Roles[1];
        foreach (var changed in new[] { role with { Hash = new string('A', 40) }, role with { Size = 42 }, role with { Uid = "uid2" }, role with { Key = "emote/dance" } })
        {
            joiner.Receive("uid0", packet with { Start = 5, Roles = [packet.Roles[0], changed], Pace = new Pace(0, 2, 5) }, 0, 1000);
            Check(joiner.Stage == SessionStage.Preparing && joiner.MyRole == role, "changed roles cannot start the agreed animation");
        }
        joiner.Receive("uid0", packet with { Start = 500, Dps = [new DpsLink(0, 1, 0)] }, 100, 1050);
        Check(joiner is { Stage: SessionStage.Playing, StartAt: 600, Packet.Dps.Count: 0 }, "only the agreed packet sets the clock, without adding a DPS");
    }

    public static void Consent()
    {
        var hug = Packet() with { Session = "00000010" };
        var other = Packet() with { Session = "00000020" };
        var invitations = new Invitations();
        Check(invitations.Takes(hug, "uid0", 0x10, null), "the animation that was agreed to");
        Check(!invitations.Takes(other, "uid0", 0x10, null), "no other one under the same yes");
        var running = PairSession.Join(hug, "uid0", "uid1", 0);
        Check(!invitations.Takes(hug, "uid0", 0x10, running), "not twice");
        invitations.Over(hug.Session);
        Check(!invitations.Takes(hug, "uid0", 0x10, null) && !invitations.Takes(hug with { Start = 5 }, "uid0", 0x10, null), "not again once it was stopped");

        // uid0 and uid1 invited each other; "uid1" sent the second one.
        HostPacket From(string host, string guest, string id) => new(id, "Hug", "", 0, [hug.Roles[0] with { Uid = host }, hug.Roles[1] with { Uid = guest }]);
        var (mine, theirs) = (From("uid0", "uid1", "00000030"), From("uid1", "uid0", "00000040"));
        Check(!new Invitations().Takes(theirs, "uid1", 0x40, PairSession.Invite(mine, 0)) && new Invitations().Takes(mine, "uid0", 0x30, PairSession.Invite(theirs, 0)),
            "two invitations at once: both sides keep the same one");
        Check(new Invitations().Takes(theirs, "uid1", 0x40, PairSession.Invite(From("uid0", "uid2", "00000030"), 0)), "someone else's takes over");
    }

    public static void Phases()
    {
        Near(.5f, Phase.Target(2.5, 0, 2, true), 1e-5f, "round the loop");
        Near(1.5f, Phase.Target(-.5, 0, 2, true), 1e-5f, "before the start");
        Near(2, Phase.Target(9, 0, 2, false), 1e-5f, "a one-shot stays on its end");
        Near(.75f, Phase.Target(2.5, .25f, 2, true), 1e-5f, "a role's lead");
        Near(.1f, Phase.Error(1.95f, .05f, 2, true), 1e-5f, "the short way round");
        Near(-.1f, Phase.Error(.05f, 1.95f, 2, true), 1e-5f, "and back");
        Check(!Phase.Off(1.99f, .005f, 2, true) && Phase.Off(1, .9f, 2, true), "tolerance");
        Same(0f, Phase.Target(1, 0, 0, true), "no clip");
        Same((0, 1.5), Phase.Round(1.5, 2), "the first round");
        Same((3, .5), Phase.Round(6.5, 2), "a later one");
        Same((0, -1.0), Phase.Round(-1, 2), "before the start there is none");
        Same((0, 9.0), Phase.Round(9, 0), "a loop has none");
    }

    public static void Speeds()
    {
        // 60 fps on a 4 s loop, two actors on one screen; from 2 s to 5 s it goes at another speed.
        foreach (var during in new[] { 2f, .5f, 4f, 0f })
        {
            ClipPace[] paces = [new(), new()];
            var times = new[] { 0f, 1f };
            float[] leads = [0, 1];
            var jump = 0f;
            for (var frame = 1; frame <= 600; frame++)
            {
                var elapsed = frame / 60.0;
                var speed = elapsed is > 2 and <= 5 ? during : 1;
                for (var i = 0; i < 2; i++)
                {
                    times[i] = (times[i] + speed / 60) % 4;
                    if (paces[i].Next([(times[i], speed)], elapsed, leads[i], 4, true) is { } target)
                        jump = Math.Max(jump, Math.Abs(Phase.Error(times[i], target, 4, true)));
                }
            }
            Check(jump < 1e-3f, $"at {during}x: left alone, and no jump once it is over ({jump} s)");
            Near(1, Phase.Error(times[0], times[1], 4, true), 1e-3f, $"at {during}x: the two are still in step");
        }

        var pace = new ClipPace();
        Near(2.5f, pace.Next([(1, 1)], 2.5, 0, 4, true) ?? -1, 1e-5f, "at its own speed it goes by the clock");
        Check(pace.Next([(1, 0)], 3, 0, 4, true) == null && pace.Frozen, "stopped by another plugin: left there");
        Check(pace.Next([(1, 1)], 7.5, 0, 4, true) == 1 && !pace.Frozen, "it goes on from where it stood");
        Near(2, pace.Next([(0, 1)], 8.5, 0, 4, true) ?? -1, 1e-5f, "started over after that, it goes back into step");
        Check(pace.Next([(3, 1), (2, 1.5f)], 9, 0, 4, true) == null, "one of two that fade into each other is enough");
        Near(2, pace.Next([(3, 1), (2, 1)], 9, 0, 4, true) ?? -1, 1e-5f, "and that one is followed");
        Near(3, pace.Next([], 10, 0, 4, true) ?? -1, 1e-5f, "one that has faded out is no reason to stop");
        var once = new ClipPace();
        once.Next([(1.5f, 2)], 1, 0, 2, false);
        once.Next([(1.6f, 1)], 1.1, 0, 2, false);
        Near(2, once.Next([(2, 1)], 5, 0, 2, false) ?? -1, 1e-5f, "one that plays once stays on its end");
    }

    public static void Climax()
    {
        // Slappy's sequence on a 4 s loop, the second one half a second ahead: faster, then stopped and moved by hand to one time for both, then slow,
        // then as before. Whichever is asked first.
        foreach (var first in new[] { 0, 1 })
        {
            ClipPace[] paces = [new(), new()];
            float[] leads = [0, .5f], times = [0, .5f];
            var touched = false;
            for (var frame = 1; frame <= 1200; frame++)
            {
                var elapsed = frame / 60.0;
                var speed = elapsed switch { <= 3 => 1, <= 6 => 1.7f, <= 12 => 0, <= 15 => .75f, _ => 1 };
                var before = times[first];
                for (var i = 0; i < 2; i++)
                    times[i] = speed == 0 ? 3.2f + .1f * MathF.Sin(frame * .1f) : (times[i] + speed / 60) % 4;
                foreach (var i in new[] { first, 1 - first })
                {
                    var other = paces[1 - i];
                    var target = paces[i].Next([(times[i], speed)], elapsed, leads[i], 4, true, other.Paced ? null : other);
                    touched |= target != null && speed != 1;
                    if (speed == 0)
                        Check(target == null && paces[i] is { Paced: true, Frozen: true }, $"left alone while it is held, at {elapsed:0.00} s");
                    if (target is not { } to)
                        continue;
                    if (elapsed > 15 && i == first)
                        Check(Math.Abs(Phase.Error(times[i], to, 4, true)) < 1e-3f, $"the first goes on from where it is, at {elapsed:0.00} s");
                    times[i] = to;
                }
                if (elapsed is <= 6 or > 15)
                    Near(.5f, Phase.Error(times[0], times[1], 4, true), 1e-3f, $"the lead is there at {elapsed:0.00} s, {first} first");
            }
            Check(!touched, "nothing moves a clip that isn't at its own speed");
        }

        // One alone at another speed: the other one kept the time.
        var (kept, went) = (new ClipPace(), new ClipPace());
        went.Next([(3, 2)], 2, 0, 4, true, kept);
        Near(2.5f, went.Next([(3.5f, 1)], 2.5, 0, 4, true, kept) ?? -1, 1e-5f, "back to the one who stayed in time");

        // Back from another emote while it is held.
        went.Join(kept);
        Check(went.Next([(3.2f, 0)], 3, .5f, 4, true) == null && went is { Joins: true, Frozen: true }, "nobody joins in while it is held");
        Near(0, went.Next([(3.2f, 1)], 3.5, .5f, 4, true) ?? -1, 1e-5f, "but right after, with their lead");
    }

    public static void Returns()
    {
        // The other one plays an 8 s loop, from 2 s on at another speed; whoever left at 1 s comes back at 6 s with a 4 s loop, from its first frame.
        foreach (var during in new[] { 1f, 2f, .5f, 3f })
        {
            var (stayed, left) = (new ClipPace(), new ClipPace());
            var (theirs, own) = (0f, 0f);
            for (var frame = 1; frame <= 720; frame++)
            {
                var elapsed = frame / 60.0;
                var speed = elapsed is > 2 and <= 9 ? during : 1;
                theirs = (theirs + speed / 60) % 8;
                theirs = stayed.Next([(theirs, speed)], elapsed, 0, 8, true) ?? theirs;
                if (elapsed is > 1 and <= 6)
                {
                    left.Join(stayed);
                    own = 0;
                    continue;
                }
                own = (own + speed / 60) % 4;
                own = left.Next([(own, speed)], elapsed, 0, 4, true) ?? own;
                if (elapsed > 6)
                    Check(Math.Abs(Phase.Error(own, theirs, 4, true)) < Phase.Tolerance, $"back at {during}x: in step after {elapsed:0.00} s, {own} and {theirs}");
            }
        }
    }

    public static void Detours()
    {
        // What they are in, for how long: a loop of their own, nothing, or an emote that plays once. When they come back, or -1.
        static long Back(bool stay, params (char In, int For)[] parts)
        {
            var detour = new Detour(stay);
            long now = 0;
            foreach (var (what, length) in parts)
                for (var end = now + length; now < end; now += 10)
                    if (detour.Over(what == 'l', what == 'i', now))
                        return now;
            return -1;
        }
        Same(3500L, Back(false, ('o', 3000), ('i', 5000)), "after an emote that plays once, a moment later");
        Same(3500L, Back(false, ('l', 200), ('o', 2800), ('i', 5000)), "also when the loop before it is told for a moment");
        Same(5800L, Back(false, ('o', 3000), ('i', 300), ('o', 2000), ('i', 5000)), "after the second of two");
        Same(-1L, Back(false, ('o', 1000), ('l', 8000), ('i', 9000)), "never after another loop or pose");
        Same(-1L, Back(false, ('o', 60_000)), "nor while it plays");
        Same(-1L, Back(true, ('i', 9000)), "nor out of what another plugin plays on them");

        // What the game goes back to after an emote that plays once, keys from its ActionTimeline sheet.
        foreach (var key in (string[])["normal/idle", "battle/idle", "emote/pose03_loop", "ornament/idle", "ornament_sp/m6001/onm_pose02_loop", "battle/idle_rrp", "battle/style1/idle"])
        {
            Check(Detour.Rests(key, false), $"{key} is where the game goes back to");
            var detour = new Detour(false);
            long now = 0, back = -1;
            for (; now < 8000 && back < 0; now += 10)
                if (detour.Over(false, now >= 3000 && Detour.Rests(key, true), now))
                    back = now;
            Same(3500L, back, $"back after an emote that plays once, out of {key}");
        }
        Check(Detour.Rests("normal/idle_inactive2", true) && Detour.Rests("ornament/o_idle", true) && Detour.Rests("gather/idle_sub", true), "any idle in the normal mode");
        Check(!Detour.Rests("normal/idle_inactive2", false), "but not in another");
        foreach (var key in (string?[])["emote/clap", "emote/sit", "emote/pose03_start", "ornament/walk", "ornament_sp/m6001/onm_pose01_start", "ornament_sp/m6001/onm_sp01", "emote/kiss_idle_lp", null])
            Check(!Detour.Rests(key, true), $"{key ?? "nothing known"} is no idle");
    }

    public static void Starts()
    {
        // A clip just put on has no speed for a frame, three seconds late.
        var late = new ClipPace();
        Check(late.Next([(0, 0)], 3, 0, 4, true) == null && late is { Paced: false, Frozen: false }, "a clip just put on isn't taken for a hold");
        Near(3 + 1 / 60f, late.Next([(1 / 60f, 1)], 3 + 1 / 60.0, 0, 4, true) ?? -1, 1e-4f, "and it goes by the clock, not late");
        Check(late.Next([(3.1f, 0)], 3.1, 0, 4, true) == null && late.Frozen, "once it ran, a stop is a hold");
    }

    public static void Redraws()
    {
        // Two actors at 150% on a 4 s loop, one second apart; the second is drawn again at 5 s and its clip starts over, at no speed for a frame.
        foreach (var joins in new[] { true, false })
        {
            ClipPace[] paces = [new(), new()];
            float[] leads = [0, 1], times = [0, 1];
            for (var frame = 1; frame <= 600; frame++)
            {
                var elapsed = frame / 60.0;
                var speed = elapsed > 2 ? 1.5f : 1;
                for (var i = 0; i < 2; i++)
                {
                    var now = speed;
                    if (i == 1 && frame == 300)
                    {
                        (times[1], now) = (0, 0);
                        // As the stage does when the body is back.
                        if (joins)
                            paces[1].Join(paces[0]);
                    }
                    else
                        times[i] = (times[i] + speed / 60) % 4;
                    if (paces[i].Next([(times[i], now)], elapsed, leads[i], 4, true) is { } target)
                        times[i] = target;
                }
            }
            var error = Math.Abs(Phase.Error(times[0] + 1, times[1], 4, true));
            Check(joins ? error < 1e-3f : error > Phase.Tolerance, joins ? $"back in step after the redraw ({error} s off)" : $"without joining in, out of step ({error} s off)");
        }
    }

    public static void SlowOnce()
    {
        var once = new ClipPace();
        Check(once.Next([(.5f, 1)], .5, 0, 2, false) != null && !once.Unfinished(2), "at its own speed it ends with the clock");
        once.Next([(1, .5f)], 1.5, 0, 2, false);
        Check(once.Unfinished(2), "slowed down, it isn't over when its length has passed");
        once.Next([(1.8f, .5f)], 3, 0, 2, false);
        Check(once.Unfinished(2), "nor near its end");
        once.Next([(2, .5f)], 3.5, 0, 2, false);
        Check(!once.Unfinished(2), "but once it is there");
    }

    /// <summary>
    /// A game that draws you turned by a part of the asked degrees and moves you along a forward of its own, <paramref name="late"/> ms after it was
    /// asked. For the first half second you both turn, by <paramref name="turning"/> and <paramref name="hostTurning"/>, as an emote does it. Run
    /// for six seconds, or until it fails.
    /// </summary>
    private static (int Sent, float Off, float TurnOff, LineUpStep End) Simulate(float gain, float forward, Vector3 start, float yaw, Vector3 target, float targetYaw, int late = 0,
        float turning = 0, float hostTurning = 0, bool takes = true, Vector3? anchor = null)
    {
        var solver = new LineUp();
        var asked = new List<(long When, float Turn, Vector3 Offset)> { (long.MinValue, 0, Vector3.Zero) };
        for (long now = 0; ; now += 16)
        {
            var turned = Math.Min(now / 500f, 1);
            var (faces, hostFaces) = (yaw + turning * turned, targetYaw + hostTurning * turned);
            var shown = asked.Last(ask => ask.When == long.MinValue || takes && ask.When + late <= now);
            var drawnYaw = faces + shown.Turn * gain * MathF.PI / 180;
            var at = start + Vector3.Transform(shown.Offset, Quaternion.CreateFromAxisAngle(Vector3.UnitY, forward + faces - yaw));
            var step = solver.Next(start, at, drawnYaw, faces, target, hostFaces, now, anchor);
            if (step == LineUpStep.Send)
                asked.Add((now, solver.Turn, solver.Offset));
            if (step == LineUpStep.Failed || now > 6000)
                return (asked.Count - 1, Vector3.Distance(at, target), Math.Abs(LineUp.Wrap(hostFaces - drawnYaw)) * 180 / MathF.PI, step);
        }
    }

    public static void LinesUp()
    {
        foreach (var (gain, forward, name) in new[] { (1f, .7f, "as documented"), (-1f, .7f, "turning the other way"), (1f, 2.9f, "another forward") })
        {
            var (passes, off, turnOff, end) = Simulate(gain, forward, new Vector3(3, 0, 1), .7f, new Vector3(1.5f, .2f, 2), -2.8f);
            Check(end == LineUpStep.Done && off <= LineUp.Tolerance && turnOff <= LineUp.TurnTolerance, $"{name}: {end} after {passes}, {off} m and {turnOff} degrees off");
        }
        // Face to face, so half a turn is needed: sent twice, it would cancel out.
        foreach (var late in new[] { 0, 50, 120, 200, 300, 500 })
            foreach (var (turning, hostTurning) in new[] { (0f, 0f), (.5f, 0f), (0f, .7f), (-.6f, .7f) })
            {
                var (sent, off, turnOff, end) = Simulate(1, .7f, new Vector3(.6f, 0, .6f), .7f, Vector3.Zero, .7f + MathF.PI, late, turning, hostTurning);
                Check(end == LineUpStep.Done && off <= .01f && turnOff <= 1, $"{late} ms late, turning {turning} and {hostTurning}: {end} after {sent}, {off} m and {turnOff} degrees off");
            }
        Check(Simulate(1, .7f, new Vector3(.6f, 0, .6f), .7f, Vector3.Zero, .7f + MathF.PI, takes: false) is (<= 3, _, _, LineUpStep.Failed), "nothing it sends does anything");
        Same(LineUpStep.Failed, Simulate(1, 0, new Vector3(10, 0, 0), 0, Vector3.Zero, 0).End, "too far to move");
        var side = new Vector3(0, 0, 2.5f);
        var cross = Simulate(1, 0, side, 0, -side, 0, late: 200, anchor: Vector3.Zero);
        Check(cross.End == LineUpStep.Done && cross.Off <= LineUp.Tolerance, "five metres across the host, both spots within reach");
        var sideways = Simulate(1, MathF.PI / 2, side, 0, -side, 0, anchor: Vector3.Zero);
        Check(sideways.End == LineUpStep.Done && sideways.Off <= LineUp.Tolerance, "a sideways calibration step can temporarily leave the circle");
        Check(LineUp.CanShift(4 * Vector3.UnitX, -4 * Vector3.UnitX, Vector3.Zero), "opposite edges of the circle");
        Check(!LineUp.CanShift(side, -side, side) && !LineUp.CanShift(side, -side, -side), "a longer shift requires both ends within reach");
        Check(!LineUp.CanShift(3 * Vector3.UnitY, -3 * Vector3.UnitY, Vector3.Zero), "the vertical offset still has a four metre limit");
        Same(LineUpStep.Failed, new LineUp().Next(side * 4, side, 0, 0, side, 0, 0, Vector3.Zero), "a draw offset cannot hide an unreachable origin");
        var (at, yaw) = LineUp.Spot(new Vector3(1, 0, 1), MathF.PI / 2, new Placement(0, 0, 1, 180));
        Check(Vector3.Distance(at, new Vector3(2, 0, 1)) < 1e-5f && Math.Abs(LineUp.Wrap(yaw + MathF.PI / 2)) < 1e-5f, "a role in front of the host, facing back");
        var (first, second) = (new Placement(.3f, .1f, -.5f, 40), new Placement(-1, 0, .7f, 170));
        var spot = LineUp.Spot(new Vector3(4, 1, -2), .6f, first);
        var other = LineUp.Spot(spot.At, spot.Yaw, second.From(first));
        var direct = LineUp.Spot(new Vector3(4, 1, -2), .6f, second);
        Check(Vector3.Distance(other.At, direct.At) < 1e-4f && Math.Abs(LineUp.Wrap(other.Yaw - direct.Yaw)) < 1e-4f, "the same spots whoever starts");
    }

    /// <summary>
    /// Simple Heels as measured (the offset goes along with the way you are drawn), taking the offset off every <paramref name="every"/> ms, as
    /// with another emote.
    /// </summary>
    private static (Vector3 Offset, float Highest, float Farthest, float Off, LineUpStep End) Dropped(LineUp solver, Vector3 stands, float rotation, Vector3 target, float targetYaw,
        int every, int drops)
    {
        var (on, turn) = (solver.Offset, solver.Turn);
        var (highest, farthest) = (0f, 0f);
        for (long now = 0; ; now += 16)
        {
            if (now > 0 && now % every == 0 && now / every <= drops)
                (on, turn) = (Vector3.Zero, 0);
            var yaw = rotation + turn * MathF.PI / 180;
            var at = stands + Vector3.Transform(on, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
            var step = solver.Next(stands, at, yaw, rotation, target, targetYaw, now);
            if (step == LineUpStep.Send)
                (on, turn) = (solver.Offset, solver.Turn);
            highest = Math.Max(highest, Math.Abs(solver.Offset.Y));
            farthest = Math.Max(farthest, new Vector2(solver.Offset.X, solver.Offset.Z).Length());
            if (step == LineUpStep.Failed || now > every * (drops + 3))
                return (solver.Offset, highest, farthest, Vector3.Distance(at, target), step);
        }
    }

    public static void Heights()
    {
        var (stands, target) = (new Vector3(3, 10, 1), new Vector3(3.6f, 10.4f, 1.8f));
        var (offset, highest, farthest, off, end) = Dropped(new LineUp(), stands, .7f, target, .7f, 800, 10);
        Check(end == LineUpStep.Done && off <= LineUp.Tolerance, $"taken off ten times: {end}, {off} m off");
        Near(.4f, offset.Y, 1e-4f, "up is where the spot is from where you stand");
        Check(highest < .4001f && farthest < 1.01f, $"nothing adds up: {highest} m up and {farthest} m aside at most");
        foreach (var every in new[] { 112, 208, 400 })
        {
            (_, highest, _, off, end) = Dropped(new LineUp(), stands, .7f, target, .7f + MathF.PI, every, 8);
            Check(highest < .4001f, $"turned as well, taken off every {every} ms: {highest} m up at most ({end}, {off} m off)");
        }
        (offset, _, _, off, end) = Dropped(new LineUp(new Vector3(.2f, 3, .1f), 20), stands, .7f, target, .7f, 800, 0);
        Check(end == LineUpStep.Done && off <= LineUp.Tolerance && Math.Abs(offset.Y - .4f) < 1e-4f, $"from a wrong height it comes back down: {end}, {off} m off");
    }

    public static void Clamps()
    {
        Same(new Vector3(.3f, -.1f, 1.5f), LineUp.Clamp(new Vector3(.3f, -.1f, 1.5f)), "a sane offset stays as it is");
        Same(new Vector3(0, LineUp.Reach, 0), LineUp.Clamp(new Vector3(0, 3000, 0)), "3000 m up");
        Same(new Vector3(0, -LineUp.Reach, 0), LineUp.Clamp(new Vector3(0, -3000, 0)), "and down");
        var side = LineUp.Clamp(new Vector3(30, 0, -40));
        Check(Vector3.Distance(side, new Vector3(.6f, 0, -.8f) * 2 * LineUp.Reach) < 1e-4f, $"far aside, the same way: {side}");
        Same(Vector3.Zero, LineUp.Clamp(new Vector3(float.NaN, float.PositiveInfinity, float.NegativeInfinity)), "no numbers at all");
    }

    public static void Places()
    {
        var (host, hostYaw) = (new Vector3(4, 1, -2), 2.6f);
        var place = new Placement(.3f, .1f, -.5f, -140);
        var (at, yaw) = LineUp.Spot(host, hostYaw, place);
        Close(place, Placement.Between(host, hostYaw, at, yaw), "a spot in the world and back");
        var role = new Placement(-1, .2f, .7f, 170);
        Close(place, place.On(role).From(role), "from the host's role and back");

        // As Simple Heels draws it: the offset goes along with the way the body is drawn.
        var (offset, turn) = LineUp.Shift(host, .4f, at, yaw);
        var drawn = .4f + turn * MathF.PI / 180;
        Check(Vector3.Distance(at, host + Vector3.Transform(offset, Quaternion.CreateFromAxisAngle(Vector3.UnitY, drawn))) < 1e-4f && Math.Abs(LineUp.Wrap(drawn - yaw)) < 1e-4f, "an offset that puts you there");

        var packet = Packet(3);
        var join = new JoinPacket(packet.Session, JoinStage.Ready, "") { Place = place };
        Close(place, (PairPacket.Read(PairPacket.Write(join)) as JoinPacket)?.Place ?? default, "someone who joined tells where they stand");
        Check(!PairPacket.Write(join with { Place = null }).Contains("\"o\""), "and nothing while it is the host's spot");
        var told = PairPacket.Write(join);
        foreach (var (bad, name) in new[]
        {
            (PairPacket.Write(join with { Place = new Placement(9, 0, 0, 0) }), "9 m away"), (PairPacket.Write(join with { Place = new Placement(0, 0, 0, 999) }), "turned too far"),
            (told.Replace("-140]", "-140,1]"), "five numbers"), (told.Replace("[0.3,", "[\"x\","), "a word"), (told[..told.IndexOf("\"o\"", StringComparison.Ordinal)] + "\"o\":7}", "no list"),
        })
            Check(PairPacket.Read(bad) == null, $"refused: {name}");

        var hosting = PairSession.Invite(packet, 0);
        var other = PairSession.Join(packet, "uid0", "uid2", 0)!;
        hosting.Receive("uid1", join, 0, 10);
        hosting.Receive("uid2", join with { Place = null }, 0, 10);
        Same(place, hosting.Packet.Roles[1].Place, "the host takes it");
        hosting.Tick(true, 20);
        other.Receive("uid0", hosting.Packet, 0, 30);
        Same(place, other.Packet.Roles[1].Place, "and tells the third");
        var later = place with { Up = .4f };
        hosting.Receive("uid1", join with { Place = later }, 0, 5000);
        var start = other.StartAt;
        other.Receive("uid0", hosting.Packet, 0, 5010);
        Check(other.Packet.Roles[1].Place == later && other.StartAt == start && other.Stage == SessionStage.Playing, "also while it plays, and nothing else changes");
        hosting.Stands(.0954f);
        other.Receive("uid0", hosting.Packet, 0, 5020);
        Check(other.Packet.Height == .0954f && other.StartAt == start, "the host's shoes too");
        var told2 = hosting.Packet;
        hosting.Stands(.0955f);
        Check(ReferenceEquals(told2, hosting.Packet), "the same height isn't told again");
        other.Stands(1);
        Same(.0954f, other.Packet.Height, "only the host says how high");

        void Close(Placement expected, Placement actual, string name) =>
            Check(Vector3.Distance(new Vector3(expected.Left, expected.Up, expected.Forward), new Vector3(actual.Left, actual.Up, actual.Forward)) < 2e-4f &&
                Math.Abs(LineUp.Wrap((expected.Turn - actual.Turn) * MathF.PI / 180)) < 1e-3f, $"{name}: expected {expected}, got {actual}");
    }

    public static void Shoes()
    {
        // As Simple Heels 0.11.1.14 tells it: moved by hand 30 cm up and a metre aside.
        const string report = """
            {"TempOffset":{"X":1.0,"Y":0.3,"Z":0.0,"R":0.5},"DefaultOffset":0.0954,"EmoteConfigs":[
            {"Emote":{"e":1,"c":0},"LinkedEmotes":[{"e":1,"c":1},{"e":1,"c":2}],"Offset":{"X":0.0,"Y":0.02,"Z":0.0},"Rotation":0.0,"RelativeOffset":false},
            {"Emote":{"e":7,"c":0},"Offset":{"X":0.0,"Y":0.02,"Z":0.0},"Rotation":0.0,"RelativeOffset":true}]}
            """;
        Same(.0954f, HeelsReport.Height(report, null), "standing: the shoes, not the offset set by hand");
        Same(.0954f, HeelsReport.Height(report, (9, 0)), "in an emote without an offset of its own");
        Same(0f, HeelsReport.Height(report, (1, 0)), "in a pose with one, which takes the shoes' place");
        Same(0f, HeelsReport.Height(report, (1, 2)), "and one linked to it");
        Same(.0954f, HeelsReport.Height(report, (1, 3)), "but not another pose");
        Same(.0954f, HeelsReport.Height(report, (7, 0)), "one that goes on top of the shoes'");
        foreach (var bad in new[] { "", "[]", "{}", "{\"DefaultOffset\":\"x\"}" })
            Same(0f, HeelsReport.Height(bad, (1, 0)), $"nothing to read: {bad}");
    }

    public static void Wires()
    {
        var clip = new WireClip
        {
            Duration = 2, Race = 1401, Posed = true, Rigged = true,
            Marks = [.. Enumerable.Range(0, 4).Select(frame => Enumerable.Range(0, (int)Mark.Count).Select(mark => new Vector3(mark * .1f, frame, 0)).ToArray())],
            Frames = [.. Enumerable.Range(0, 4).Select(frame => Enumerable.Range(0, WireClip.Joints.Length).Select(joint => new Vector3(frame, joint * .1f, 0)).ToArray())],
        };
        Near(.5f, clip.At(0, .25f).X, 1e-4f, "between two frames");
        Near(1.5f, clip.At(0, 1.75f).X, 1e-4f, "from the last back to the first");
        var stream = new MemoryStream();
        clip.Write(stream);
        stream.Position = 0;
        var read = WireClip.Read(stream)!;
        Near(clip.At(5, .6f).Y, read.At(5, .6f).Y, 1e-3f, "saved and read");
        Check(read is { Race: 1401, Posed: true, Rigged: true } && Vector3.Distance(clip.At(Mark.Mouth, .6f), read.At(Mark.Mouth, .6f)) < 1e-3f, "with its marks");
        var older = stream.ToArray();
        older[3] = (byte)'1';
        Check(WireClip.Read(new MemoryStream(older)) == null, "one kept by an older version is made again");
        var damaged = stream.ToArray();
        BitConverter.GetBytes(Half.NaN).CopyTo(damaged, damaged.Length - 2);
        Check(WireClip.Read(new MemoryStream(damaged)) == null, "an older sample with a nonfinite mark is made again");
        var bones = new (Vector3, Quaternion)?[ClipMarks.Bones.Length];
        bones[Array.IndexOf(ClipMarks.Bones, "j_kosi")] = (Vector3.UnitY, Quaternion.Identity);
        var inferred = ClipMarks.From(bones, false);
        bones[Array.IndexOf(ClipMarks.Bones, "iv_omanko")] = (new Vector3(float.NaN), Quaternion.Identity);
        Check(ClipMarks.From(bones, false).SequenceEqual(inferred), "an invalid optional marker uses the same estimate as a missing one");
        Check(WireClip.Read(new MemoryStream([1, 2, 3])) == null && WireClip.Read(new MemoryStream(stream.ToArray()[..^4])) == null, "a damaged file");
        Check(WireClip.Lines.All(line => line.From < WireClip.Joints.Length && line.To < WireClip.Joints.Length), "every line has its joints");

        WireActor[] actors = [new(clip, default, 0), new(clip, new Placement(1, 0, .5f, 180), 0)];
        var fit = WireView.Fit(actors, .8f);
        var inside = actors.All(actor => Enumerable.Range(0, WireClip.Joints.Length).All(joint => Enumerable.Range(0, 20).All(step =>
        {
            var point = WireView.Point(actor, joint, step * .1f, .8f, fit);
            return point is { X: >= 0 and <= 1, Y: >= 0 and <= 1 };
        })));
        Check(inside, "both figures stay in the picture");
    }
}
