using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

/// <summary>The playlist between people: its order, its timer, the loop it switches at, and what is told of it.</summary>
internal static class QueueScenarios
{
    private const string Hash = "0123456789ABCDEF0123456789ABCDEF01234567";
    // Unix seconds.
    private const long Day = 1_800_000_000;

    private static HostPacket Packet(int people = 2) => new(PairPacket.NewSession(), "Hug", "Hug mod", 0,
        [.. Enumerable.Range(0, people).Select(i => new PacketRole($"uid{i}", $"Role {i}", "emote/hug", Hash, 1000 + i, string.Empty, new Placement(0, 0, i, 0), 0))]) { Can = Can.All };

    private static QueueEntry Entry(string id, long added, int wait = 60, int role = 0) => new(id, $"Title {id}", wait, Day + added, role);

    private static string Ids(IEnumerable<QueueEntry> entries) => string.Join(' ', entries.Select(entry => entry.Id));

    public static void Order()
    {
        QueueEntry[] mine = [Entry("0001", 10), Entry("0002", 30), Entry("0003", 30)];
        QueueOf[] others = [new("uid2", 2, [Entry("0021", 20), Entry("0022", 30)], 5000), new("uid0", 1, [Entry("0011", 30)], -99_000)];
        var merged = QueueOrder.Merge("uid1", mine, others);
        Same("0001 0021 0011 0002 0003 0022", Ids(merged.Select(queued => queued.Entry)), "by when they were added, then by whose they are; one's own stay in their order");
        Same("uid1 uid2 uid0 uid1 uid1 uid2", string.Join(' ', merged.Select(queued => queued.Uid)), "each with its owner");
        var there = QueueOrder.Merge("uid2", others[0].Entries, [new QueueOf("uid1", 3, mine, 1), others[1] with { Offset = 7 }]);
        Same(Ids(merged.Select(queued => queued.Entry)), Ids(there.Select(queued => queued.Entry)), "the same on another client, whatever its clock");
        Same(0, QueueOrder.Merge("", [], []).Count, "nothing in it");

        Same("0002 0001 0003", Ids(QueueOrder.Move(mine, "0001", 1)), "one place back");
        Same("0003 0001 0002", Ids(QueueOrder.Move(mine, "0003", -9)), "to the front, and no farther");
        Same("0002 0003 0001", Ids(QueueOrder.Move(mine, "0001", int.MaxValue)), "nor past the end");
        Check(QueueOrder.Move(mine, "ffff", 1).SequenceEqual(mine), "one that isn't there");
        var moved = QueueOrder.Move(mine, "0003", -2);
        Check(moved.Select(entry => entry.Added).SequenceEqual(mine.Select(entry => entry.Added)), "the times stay where they are");
        Same("0003 0021 0011 0001 0002 0022", Ids(QueueOrder.Merge("uid1", moved, others).Select(queued => queued.Entry)), "so the others' keep their places between them");
    }

    public static void Timer()
    {
        var head = new Queued("uid1", Entry("0001", 100, 30), 0);
        Same((Day + 230) * 1000, QueueOrder.Due((Day + 200) * 1000, head), "from the start of the animation");
        Same((Day + 130) * 1000, QueueOrder.Due((Day + 50) * 1000, head), "from when it was added, if that was later");
        Same((Day + 130) * 1000 + 7000, QueueOrder.Due((Day + 50) * 1000, head with { Offset = 7000 }), "by this clock, when it was added by another");
        Same((Day + 200) * 1000, QueueOrder.Due((Day + 200) * 1000, head with { Entry = head.Entry with { Wait = 0 } }), "at once without a timer");

        // Whatever the speed: the timer goes by when it began, which a change of speed leaves alone.
        var packet = Packet();
        var host = PairSession.Invite(packet, 0);
        host.Receive("uid1", new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = Can.All }, 0, Day * 1000);
        host.Tick(true, Day * 1000);
        var before = QueueOrder.Due(host.StartAt, head);
        host.Turn(.25f, Day * 1000 + 60_000);
        Check(host.Pace.Rate == .25f && QueueOrder.Due(host.StartAt, head) == before, "in real seconds at any speed");
    }

    /// <summary>How often the clip was seen to begin again, a 4 s loop from <paramref name="time"/> at 60 frames a second.</summary>
    private static int Watch(LoopWatch watch, ref float time, int frames, Func<int, float> speed, Func<int, float>? shift = null)
    {
        var seen = 0;
        for (var frame = 0; frame < frames; frame++)
        {
            time = ((time + speed(frame) / 60 + (shift?.Invoke(frame) ?? 0)) % 4 + 4) % 4;
            if (watch.Next(0, 1, time, 4))
                seen++;
        }
        return seen;
    }

    public static void Loops()
    {
        var (watch, time) = (new LoopWatch(), 1f);
        Same(3, Watch(watch, ref time, 720, _ => 1), "three times in twelve seconds");
        Same(0, Watch(watch, ref time, 600, _ => 0), "held still it never does");
        Same(1, Watch(watch, ref time, 240, _ => 1), "and goes on from there");
        foreach (var (rate, times) in new[] { (.25f, 1), (.5f, 2), (2f, 8), (4f, 16) })
            Same(times, Watch(watch, ref time, 960, _ => rate), $"once a loop at {rate}x");
        Same(5, Watch(watch, ref time, 960, frame => frame < 480 ? .5f : 2), "with a change of speed between");

        (watch, time) = (new LoopWatch(), 2f);
        Same(0, Watch(watch, ref time, 60, _ => 1, frame => frame % 10 == 0 ? -.08f : 0), "moved back by a few frames it hasn't begun again");
        (watch, time) = (new LoopWatch(), 3.9f);
        Same(1, Watch(watch, ref time, 60, _ => 1, frame => frame == 8 ? -.08f : 0), "nor twice, when that takes it back across the beginning");
        Same(1, Watch(watch, ref time, 240, _ => 1), "the next one counts again");
        (watch, time) = (new LoopWatch(), 3.9f);
        Same(1, Watch(watch, ref time, 60, _ => 1, frame => frame == 3 ? .08f : 0), "moved on across it, it has");

        watch = new LoopWatch();
        Check(!watch.Next(0, 1, 3.9f, 4) && !watch.Next(1, 1, .1f, 4) && !watch.Next(1, 1, .2f, 4), "another one's clip is no loop of this one's");
        Check(!watch.Next(1, 1, 2.9f, 3) && watch.Next(1, 1, .05f, 3), "nor is another clip, which is then watched");
        watch.Next(1, 1, 2.9f, 3);
        watch.Lose();
        Check(!watch.Next(1, 1, .1f, 3) && !watch.Next(1, 1, .2f, 3), "out of sight, where it comes back says nothing");
        Check(new LoopWatch().Next(0, 1, 0, 0) && new LoopWatch().Next(0, 1, .01f, .033f), "a pose that is one picture can go at any time");

        watch = new LoopWatch(true);
        Check(!watch.Next(0, 1, 2.5f, 4) && !watch.Next(0, 2, .01f, 4), "a clip put on again in the middle is no loop");
        Check(!watch.Next(0, 2, 2, 4) && !watch.Next(0, 2, 3.9f, 4) && watch.Next(0, 2, .05f, 4), "and is watched from there");
        watch = new LoopWatch(false);
        Check(!watch.Next(0, 1, 3.9f, 4) && watch.Next(0, 2, .01f, 4), "unless the game makes a new control for every loop");
        Check(LoopWatch.Begins(0, 0, 4) == LoopWatch.InPlace && !LoopWatch.Begins(0, 1, 4) && !LoopWatch.Begins(.5f, 0, 4), "one that has only just been put on isn't looked at");
        Check(!LoopWatch.Begins(0, 0, .033f) && !LoopWatch.Begins(0, 0, 0), "but a still picture is, which never moves");

        // An emote that plays once and is repeated: its rounds are what is counted, at the speed they go.
        foreach (var (rate, rounds) in new[] { (1f, 4), (2f, 9) })
        {
            var (clock, round, begun) = (new Pace(0, rate, 0), 0, 0);
            for (var now = 0; now < 20_000; now += 35)
                if (Phase.Round(clock.Seconds(now), 4.2).Round is var next && next != round)
                    (round, begun) = (next, begun + 1);
            Same(rounds, begun, $"a 4.2 s emote begins anew every round at {rate}x");
        }
    }

    public static void Packets()
    {
        QueueEntry[] three = [Entry("00a1", 1, 0), Entry("ffff", 2, ToldQueue.MaxWait, 2), Entry("0b0b", 3, 90, 1) with { Away = true }];
        var host = Packet(3) with { Queue = new ToldQueue(12, three), Posing = 0b101 };
        Same(host.Queue, (PairPacket.Read(PairPacket.Write(host)) as HostPacket)?.Queue, "the host's comes back whole");
        var join = new JoinPacket(host.Session, JoinStage.Ready, "") { Can = Can.All, Queue = new ToldQueue(3, [.. three.Select(entry => entry with { Role = 0 })]), Posing = true };
        Check(PairPacket.Read(PairPacket.Write(host)) is HostPacket { Posing: 0b101 }, "and who is in GPose");
        Same(join, PairPacket.Read(PairPacket.Write(join)) as JoinPacket, "and an answer's");
        Check(!PairPacket.Write(host with { Queue = null }).Contains("\"q\"") && PairPacket.Read(PairPacket.Write(host with { Queue = null })) is HostPacket { Queue: null }, "a packet without one reads as before");
        Check(!PairPacket.Write(join with { Queue = null }).Contains("\"q\"") && PairPacket.Read(PairPacket.Write(join with { Queue = null })) is JoinPacket { Queue: null }, "an answer too");
        Check(PairPacket.Read(PairPacket.Write(host with { Queue = new ToldQueue(2, []) })) is HostPacket { Queue: { Count: 2, Entries.Count: 0 } }, "only how many there are");
        ToldQueue One(string title) => new(1, [three[0] with { Title = title }]);
        Same("ab# #c", (PairPacket.Read(PairPacket.Write(join with { Queue = One("a\nb##c") })) as JoinPacket)?.Queue?.Entries[0].Title, "titles are made safe to show");
        Same(new string('x', 20), (PairPacket.Read(PairPacket.Write(join with { Queue = One(new string('x', 50)) })) as JoinPacket)?.Queue?.Entries[0].Title, "and short");

        // Whom the entries leave out goes beside them, for a Plappy that knows of no more than five things in one.
        QueueEntry[] without = [three[0] with { Out = 0b100 }, three[1], three[2] with { Out = 0b101 }];
        var (some, answer) = (PairPacket.Write(host with { Queue = new ToldQueue(12, without) }), PairPacket.Write(join with { Queue = new ToldQueue(3, [.. without.Select(entry => entry with { Role = 0 })]) }));
        Check(some.Contains(",\"x\":[4,0,5]") && some.Replace(",\"x\":[4,0,5]", "") == PairPacket.Write(host), "nothing else about them changes");
        Check(!PairPacket.Write(host).Contains("\"x\""), "nor is it told when they leave out nobody");
        Same(new ToldQueue(12, without), (PairPacket.Read(some) as HostPacket)?.Queue, "it comes back from the host");
        Same("4 0 5", string.Join(' ', (PairPacket.Read(answer) as JoinPacket)?.Queue?.Entries.Select(entry => entry.Out) ?? []), "and from an answer");
        foreach (var bad in new[] { "[4,0]", "[4,0,5,0]", "[4,0,-1]", "[4,0,64]", "[4,0,\"x\"]", "7" })
            Check(PairPacket.Read(some.Replace("[4,0,5]", bad)) == null && PairPacket.Read(answer.Replace("[4,0,5]", bad)) == null, $"refused: {bad} left out");

        const string entry = "[\"00a1\",\"Title 00a1\",0,1800000001";
        var (hosts, answers) = (PairPacket.Write(host), PairPacket.Write(join));
        Check(hosts.Contains($"\"q\":[12,{entry},0],[") && answers.Contains($"\"q\":[3,{entry},0],["), "they are told as agreed");
        foreach (var (good, mark) in new[] { (hosts, "the host"), (answers, "an answer") })
            foreach (var (bad, name) in new[]
            {
                (good.Replace("00a1\",\"", "00A1\",\""), "an id in capitals"), (good.Replace("00a1\",\"", "00a1\\n\",\""), "a line break after it"), (good.Replace("00a1\",\"", "00a12\",\""), "a long one"),
                (good.Replace("86400", "86401"), "more than a day"), (good.Replace(",90,", ",-1,"), "a timer before now"), (good.Replace(",90,", ",\"x\","), "a word for a timer"),
                (good.Replace("1800000001", "1e30"), "added at no time"), (good.Replace("1800000001", "-1"), "before there was one"), (good.Replace("1800000001", "9000000000000000000"), "or long after"),
                (good.Replace(entry, entry + ",0,0"), "too much in an entry"), (good.Replace(entry, "[\"00a1\""), "too little"), (good.Replace(entry + ",0]", "7"), "no entry at all"), (good.Replace(entry + ",0]", entry + "]"), "nobody's"),
                (good.Replace("\"g\":", "\"g\":1"), "someone in GPose who isn't in it"), (good.Replace("\"g\":", "\"g\":-"), "less than nobody there"),
                (good.Replace("\"q\":[12,", "\"q\":[1000,").Replace("\"q\":[3,", "\"q\":[-1,"), "a count that can't be"), (good.Replace("\"q\":[12,", "\"q\":[0,").Replace("\"q\":[3,", "\"q\":[2,"), "fewer than it tells"),
                (good.Replace("\"q\":[12,", "\"q\":[12,[\"0c0c\",\"\",1,1,0],").Replace("\"q\":[3,", "\"q\":[4,[\"0c0c\",\"\",1,1,0],"), "four entries"), (good[..good.IndexOf("\"q\"", StringComparison.Ordinal)] + "\"q\":7}", "no list"),
                (good[..good.IndexOf("\"q\"", StringComparison.Ordinal)] + "\"q\":[]}", "an empty one"),
            })
                Check(bad != good && PairPacket.Read(bad) == null, $"refused from {mark}: {name}");
        foreach (var away in new[] { false, true })
        {
            Check(PairPacket.Read(PairPacket.Write(host with { Queue = new ToldQueue(3, [three[0] with { Role = 3, Away = away }]) })) == null, "refused: the entry of nobody in it");
            Check(PairPacket.Read(PairPacket.Write(join with { Queue = new ToldQueue(3, [three[0] with { Role = 1, Away = away }]) })) == null, "refused: someone else's in an answer");
        }
    }

    /// <summary>The fullest packet there can be, as <see cref="SyncScenarios.Packets"/> has it.</summary>
    private static HostPacket Fullest(string letter, int people, ToldQueue? queue)
    {
        string Long(int length) => string.Concat(Enumerable.Repeat(letter, length));
        return new HostPacket(PairPacket.NewSession(), Long(200), Long(200), Day * 1000, [.. Enumerable.Range(0, people).Select(i =>
            new PacketRole(new string((char)('a' + i), 36), "x" + Long(60), "emote/some_long_emote_name_loop", Hash, PairPacket.MaxFile,
                "chara/human/c1801/animation/a0001/bt_common/emote/some_long_emote_name.pap", new Placement(1.2345f, 1.2345f, 1.2345f, 123.4567f), 1.2345f))])
            {
                Dps = [.. Enumerable.Repeat(new DpsLink(0, 1, 2), DpsLink.Most)], Round = PairPacket.MaxRound, Height = -.1234f, Can = Can.All, Pace = new Pace(123456.7891, 1.2345f, Day * 1000), Queue = queue, Posing = (1 << people) - 1,
            };
    }

    public static void Room()
    {
        var steps = new HashSet<string>();
        foreach (var letter in new[] { "n", "愛", "é", "🐈" })
            for (var people = 2; people <= PairPacket.MaxRoles; people++)
                for (var count = 1; count <= ToldQueue.Most; count++)
                    for (var title = 0; title <= ToldQueue.TitleLength; title++)
                    {
                        List<QueueEntry> entries = [.. Enumerable.Range(0, count).Select(i => new QueueEntry($"000{i}", string.Concat(Enumerable.Repeat(letter, title)), ToldQueue.MaxWait, Day + i, people - 1, true, (1 << people - 1) - 1))];
                        var text = PairPacket.Write(Fullest(letter, people, new ToldQueue(ToldQueue.MaxCount, entries)));
                        var read = PairPacket.Read(text) as HostPacket;
                        var told = read?.Queue;
                        Check(text.Length <= PairPacket.MaxLength && told?.Count == ToldQueue.MaxCount, $"{letter}, {people} people, {count} entries of {title}: fits and tells how many ({text.Length})");
                        Check(told!.Entries.Count >= 1 && told.Entries.Index().All(entry => entry.Item.Id == entries[entry.Index].Id && entry.Item.Added == entries[entry.Index].Added),
                            $"{letter}, {people} people, {count} entries of {title}: the first is always there, and they go from the back");
                        // Whole in what is told: long names go before any entry does.
                        if (told.Entries.Count < count)
                            Check(read!.Name.Length <= 12, "no entry goes before the long names");
                        steps.Add(told.Entries.Count == count && read!.Name.Length > 12 ? "whole" : told.Entries.Count == count && told.Entries[0].Title.Length > 0 ? "short names"
                            : told.Entries[0].Title.Length > 0 || title == 0 ? "fewer entries" : "no title");
                    }
        Check(steps.Contains("whole") && steps.Contains("short names") && steps.Contains("fewer entries") && steps.Contains("no title"), $"every step was needed somewhere: {string.Join(", ", steps)}");
        var moving = Fullest("🐈", PairPacket.MaxRoles, new ToldQueue(4, [new QueueEntry("0001", "Title", 60, Day)]));
        var moved = PairPacket.Write(moving with
        {
            Movable = (1 << PairPacket.MaxRoles) - 1, Muted = true,
            Roles = [.. moving.Roles.Select(role => role with { Move = int.MaxValue, Place = new Placement(-1.2345f, -1.2345f, -1.2345f, -123.4567f) })],
        });
        Check(moved.Length <= PairPacket.MaxLength && PairPacket.Read(moved) is HostPacket { Queue.Entries.Count: 1 } full &&
            full.Roles.All(role => role.Move == int.MaxValue), $"the first entry fits even after everyone moves ({moved.Length})");
        // With no room for a single one, as a longer packet of a later Plappy could leave it.
        var crowded = Fullest("n", PairPacket.MaxRoles, new ToldQueue(4, [new QueueEntry("0001", "Title", 60, Day)]));
        crowded = crowded with { Roles = [.. crowded.Roles.Select(role => role with { Uid = role.Uid + new string('u', 42) })] };
        var last = PairPacket.Write(crowded);
        Check(last.Length <= PairPacket.MaxLength && PairPacket.Read(last) is HostPacket { Queue: { Count: 4, Entries.Count: 0 } }, $"the count stays when nothing else fits ({last.Length})");
    }

    public static void Between()
    {
        var packet = Packet(3);
        var host = PairSession.Invite(packet, 0);
        PairSession[] joined = [PairSession.Join(host.Packet, "uid0", "uid1", 0)!, PairSession.Join(host.Packet, "uid0", "uid2", 0)!];
        // uid1's clock is 50 s ahead of the host's, uid2's 20 s behind; every packet takes 100 ms.
        long[] ahead = [50_000, -20_000];
        void Answer(int who, long now, Can can = Can.All) => host.Receive($"uid{who + 1}",
            PairPacket.Read(PairPacket.Write(new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = can, Queue = joined[who].OwnQueue, Posing = joined[who].Posing }))!, 100 - ahead[who], now);
        void Tell(long now)
        {
            for (var i = 0; i < 2; i++)
                joined[i].Receive("uid0", PairPacket.Read(PairPacket.Write(host.Packet))!, 100 + ahead[i], now + ahead[i] + 100);
        }
        static string Seen(PairSession session) => string.Join(' ', session.Others.Select(other => $"{other.Uid}:{other.Count}:{string.Join(',', other.Entries.Select(entry => entry.Id))}"));

        host.Queue([Entry("0001", 10), Entry("0002", 20)]);
        joined[0].Queue([Entry("0011", 5)]);
        Check(host.Packet.Queue == null && joined[0].OwnQueue == null, "nobody has said yet that they know of a playlist, so nothing is told");
        Answer(0, 10);
        Answer(1, 10, Can.Speed);
        Tell(20);
        Check(host.Packet.Queue == null && joined[0].OwnQueue == null && Seen(joined[0]) == "" && host.Without(Can.Speed) == null, "nor while the third's Plappy is too old for it");
        Answer(1, 30);
        Tell(40);
        Answer(0, 50);
        Tell(60);
        Same("uid1:1:0011", Seen(host), "then the host hears of the others'");
        Same("uid0:2:0001,0002", Seen(joined[0]), "each of the host's");
        Same("uid0:2:0001,0002 uid1:1:0011", Seen(joined[1]), "and by the host of the third's");
        foreach (var one in joined.Prepend(host))
            Same("0011 0001 0002", Ids(QueueOrder.Merge(one.Self, one == host ? [Entry("0001", 10), Entry("0002", 20)] : one == joined[0] ? [Entry("0011", 5)] : [], one.Others).Select(queued => queued.Entry)),
                $"one order for all: {one.Self}");
        Check(Math.Abs(host.Others[0].Offset + 49_900) < 1 && Math.Abs(joined[0].Others[0].Offset - 50_100) < 1, "with how far the clocks are apart");

        host.Tick(true, 100);
        Tell(110);
        var (changes, before) = (joined[1].QueueChanges, host.Packet);
        host.Queue([Entry("0001", 10), Entry("0002", 20)]);
        Answer(0, 150);
        Check(ReferenceEquals(before, host.Packet), "the same isn't told again");
        host.Queue([.. Enumerable.Range(1, 5).Select(i => Entry($"000{i}", 10 + i))]);
        Tell(200);
        Check(Seen(joined[1]) == "uid0:5:0001,0002 uid1:1:0011" && joined[1].QueueChanges > changes, "also while it plays; the first three of all, and how many the host has");
        host.Queue([.. Enumerable.Range(1, 5).Select(i => Entry($"000{i}", 10 + i) with { Away = i < 4 })]);
        Tell(250);
        Same("uid0:5:0004,0005 uid1:1:0011", Seen(joined[1]), "those that are passed over leave the room to the others");
        host.Queue([.. Enumerable.Range(1, 5).Select(i => Entry($"000{i}", 10 + i))]);

        Check(!host.Poses("uid2") && !joined[0].Poses("uid2"), "nobody is in GPose");
        joined[1].Pose(true);
        Answer(1, 260);
        Tell(270);
        Check(host.Poses("uid2") && joined[0].Poses("uid2") && !joined[0].Poses("uid1") && !joined[0].Poses("uid0"), "someone who goes there tells the host, who tells the third");
        joined[1].Pose(false);
        Answer(1, 280);
        host.Pose(true);
        Tell(290);
        Check(!joined[0].Poses("uid2") && joined[0].Poses("uid0") && joined[1].Poses("uid0") && !joined[0].Poses("uid9"), "they come back, and the host goes");
        host.Pose(false);

        void Mute(int who, bool mute, long now) => host.Receive($"uid{who + 1}",
            PairPacket.Read(PairPacket.Write(new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = Can.All, Queue = joined[who].OwnQueue, Mute = mute }))!, 100 - ahead[who], now);
        Check(!host.Muted && !joined[0].Muted, "nobody has the sounds muted");
        Mute(1, true, 291);
        Tell(292);
        Check(host.Muted && joined[0].Muted && joined[1].Muted, "one who has mutes it for all");
        Mute(1, false, 293);
        host.Mute(true);
        Tell(294);
        Check(joined[0].Muted && joined[1].Muted, "the host's too");
        host.Mute(false);
        Tell(295);
        Check(!host.Muted && !joined[0].Muted && !joined[1].Muted, "and back once nobody has");

        joined[0].Queue([Entry("0011", 5) with { Out = QueueOrder.LeftOut(joined[0].Uids, "uid1", ["uid0", null]) }]);
        Answer(0, 296);
        Tell(297);
        Check(host.Others[0].Entries[0] is var heard && !host.LeavesOut(heard), "the host is in an entry of two");
        Check(joined[1].Others.Single(other => other.Uid == "uid1").Entries[0] is var passed && joined[1].LeavesOut(passed), "the third hears by the host that they aren't");
        Same(0b110, QueueOrder.LeftOut(host.Uids, "uid0", []), "one for its owner alone leaves out the rest");
        Same(0, QueueOrder.LeftOut(host.Uids, "uid0", ["uid2", null, "uid1", "uid9"]), "and one for all of them nobody, whoever else is in it");

        joined[0].Queue([]);
        Answer(0, 300);
        Tell(400);
        Check(Seen(host) == "" && Seen(joined[1]) == "uid0:5:0001,0002,0003" && Seen(joined[0]) == "uid0:5:0001,0002,0003", "one that is gone is gone everywhere");
        host.Queue([]);
        Tell(500);
        Check(host.Packet.Queue == null && Seen(joined[0]) == "", "and the last one");
        Check(!joined[0].QueueHidden, "nothing is hidden then");
        joined[0].Receive("uid0", host.Packet with { Queue = new ToldQueue(2, []) }, 50_200, 50_600);
        Check(!joined[0].QueueHidden, "a delayed playlist cannot replace a newer empty one");
        joined[0].Receive("uid0", host.Packet with { Queue = new ToldQueue(2, []) }, 50_100, 50_700);
        Check(joined[0].QueueHidden, "but there may be some nobody could be told of");

        // Of two people, the host needn't say what the other one knows.
        packet = Packet();
        host = PairSession.Invite(packet, 0);
        host.Receive("uid1", new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = Can.All, Queue = new ToldQueue(1, [Entry("0011", 5)]) }, 0, 10);
        Check(host.Packet.Queue == null && Seen(host) == "uid1:1:0011", "among two the host tells only their own");
    }

    public static void Leaving()
    {
        const long start = Day * 1000;
        PairSession Playing(bool host, int people = 2)
        {
            var packet = Packet(people);
            var session = PairSession.Invite(packet, start);
            for (var i = 1; i < people; i++)
                session.Receive($"uid{i}", new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = Can.All }, 0, start);
            session.Tick(true, start - PairSession.StartDelay);
            if (host)
                return session;
            var joined = PairSession.Join(session.Packet, "uid0", "uid1", start)!;
            joined.Receive("uid0", session.Packet, 0, start);
            return joined;
        }
        void Has(PairSession session, int role, params QueueEntry[] entries)
        {
            var told = new ToldQueue(entries.Length, entries);
            if (session.Host)
                session.Receive($"uid{role}", new JoinPacket(session.Id, JoinStage.Ready, "") { Can = Can.All, Queue = told }, 0, start);
            else
                session.Receive("uid0", session.Packet with { Queue = told with { Count = role == 0 ? entries.Length : 0, Entries = [.. entries.Select(entry => entry with { Role = role })] } }, 0, start);
        }

        foreach (var hosting in new[] { true, false })
        {
            var name = hosting ? "someone who joined" : "the host";
            var (session, them) = (Playing(hosting), hosting ? 1 : 0);
            Same(start, session.StartAt, "it plays");
            Check(session.Next($"uid{them}", false, start + 999_000) == null, $"{name} leaves without an entry: they just left");
            Has(session, them, Entry("0001", -50));
            Same("Title 0001", session.Next($"uid{them}", false, start + 60_000)?.Title, $"{name} leaves when theirs is due: they start it");
            Same("Title 0001", session.Next($"uid{them}", false, start + 59_000)?.Title, "also a little early, by this clock");
            Check(session.Next($"uid{them}", false, start + 40_000) == null, "long before, they left");
            Same("Title 0001", session.Next($"uid{them}", true, start + 40_000)?.Title, "unless the animation was over");
            session.Queue([Entry("0002", -60)]);
            Check(session.Next($"uid{them}", false, start + 90_000) == null, "nor when it was your turn");
            session.Queue([Entry("0002", -40)]);
            Same("Title 0001", session.Next($"uid{them}", false, start + 90_000)?.Title, "one of yours after it changes nothing");
            Check(PairSession.Invite(Packet(), 0).Next("uid1", true, start) == null, "before the start nothing is due");
            session.Queue([Entry("0002", -60) with { Away = true }]);
            Same("Title 0001", session.Next($"uid{them}", false, start + 90_000)?.Title, "one of yours that is passed over isn't in the way");
            Has(session, them, Entry("0001", -50) with { Away = true });
            Check(session.Next($"uid{them}", false, start + 90_000) == null, "nor do they start one that is passed over");
        }

        var third = Playing(true, 3);
        Has(third, 2, Entry("0001", -50));
        Check(third.Next("uid1", false, start + 90_000) == null && third.Next("uid2", false, start + 90_000) != null, "of three, the host knows who it was");
        third = Playing(false, 3);
        Has(third, 2, Entry("0001", -50));
        Same("Title 0001", third.Next("uid0", false, start + 90_000)?.Title, "someone who joined loses the host when the third starts theirs");
    }
}
