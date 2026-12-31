using System.Numerics;
using System.Text.Json;
using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.DpsScenarios;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

/// <summary>Which roles are turned round, over the same made-up bodies as the DPS.</summary>
internal static class FacingScenarios
{
    // A folder with kept wireframes of real mods, for the one scenario that needs them.
    private const string Wireframes = "PLAPPY_WIREFRAMES";

    // On all fours, the crotch to the back.
    private static readonly Quaternion Kneeling = Facing(-Vector3.UnitZ, Vector3.UnitY);

    private static readonly Vector3 Deep = new(0, 0, .05f), Long = new(0, 0, .1f);

    // On their back with the crotch to the front, as an author has it who makes them facing each other.
    private static readonly WireActor Away = Body(new Vector3(0, 0, .1f), Lying);

    /// <summary>Someone kneeling behind, facing the front, whose shaft goes through a place.</summary>
    private static WireActor Into(Vector3 at) => Body(new Vector3(0, .1f, -.4f), Upright, shaft: Line(at - Long, at + Deep), travel: .02f);

    /// <summary>Where a mark is once its actor is turned round about the shared spot.</summary>
    private static Vector3 Round(WireActor actor, Mark mark) => Of(actor, mark) * new Vector3(-1, 1, -1);

    // What a user may nudge a role by: each is enough to put a shaft beside the spot.
    private static readonly Placement[] Nudges = [new(0, -.04f, 0, 0), new(-.05f, 0, 0, 0), new(.07f, 0, 0, 0), new(0, 0, -.07f, 0), new(.1f, .1f, .1f, 0)];

    private static string Guess(params WireActor[] actors) => string.Join(' ', FacingGuess.Find(actors, _ => false));

    public static void Pairs()
    {
        var giver = Into(Round(Away, Mark.Pussy));
        Same("0 180", Guess(giver, Away), "made facing each other");
        Same("0 180", Guess(Away, giver), "whichever role gives");
        Same("0 180", Guess(Body(new Vector3(0, 0, -.35f), Upright, travel: .02f), Body(new Vector3(0, -.119f, .062f), Lying)), "also with no shaft posed");

        var kneeling = Body(new Vector3(0, 0, .1f), Kneeling);
        Same("0 0", Guess(Into(Of(kneeling, Mark.Pussy)), kneeling), "from behind, both face the same way");
        Same("0 0", Guess(kneeling, Into(Of(kneeling, Mark.Butthole))), "whichever role gives");
        var under = Body(new Vector3(0, -.1f, 0), Lying, shaft: Line(default, new Vector3(0, .15f, 0)));
        Same("0 0", Guess(under, Body(new Vector3(0, .238f, .033f), Upright, travel: .02f)), "sitting on it, facing the same way");
        Same("0 0", Guess(Body(new Vector3(0, 0, -.1f), Upright), Body(new Vector3(0, 0, .103f), Upright)), "spooning, no shaft posed");

        Same("0 0", Guess(Body(new Vector3(0, 0, -.2f), Upright), Body(new Vector3(0, 0, .2f), Facing(-Vector3.UnitY, Vector3.UnitZ))), "a hug");
        Same("0 0", Guess(Body(new Vector3(.4f, 0, 0), Upright), Body(new Vector3(-.4f, 0, 0), Upright)), "a dance side by side");
        Same("0 0", Guess(Into(new Vector3(0, 1, 0)), Away), "a shaft that goes nowhere either way");

        // The spot is 7 cm beside the shaft as made, and 5 once turned.
        var beside = Body(new Vector3(0, -.1f, 0), Lying, shaft: Line(new Vector3(0, 0, .06f), new Vector3(0, .15f, .06f)));
        Same("0 0", Guess(beside, Body(new Vector3(0, .238f, .023f), Upright)), "about as near both ways");
        Same("0", Guess(giver), "alone");
        Same("0 0", Guess(giver, Body(new Vector3(0, 0, .1f), Lying, race: 1901)), "never for a clip made for a body Plappy doesn't play on");
    }

    public static void Several()
    {
        var spot = Round(Away, Mark.Pussy);
        var (first, second) = (Into(spot), Into(spot + new Vector3(0, .015f, 0)));
        Same("0 0 180", Guess(first, second, Away), "only the one who is wrong");
        Same("0 180 0", Guess(first, Away, second), "in any order");
        Same("0 180 180", Guess(Away, first, second), "both, when the first is the odd one");
        Same("0 180 0", Guess(first, Away, Body(new Vector3(1.5f, 0, 0), Upright)), "someone who watches stays");

        var third = Body(new Vector3(3, 0, 0), Upright);
        var moving = Into(spot);
        string Turn() => string.Join(' ', FacingGuess.Find([Away, third, moving], i => i == 1));
        foreach (var joint in new[] { 0, 3, WireClip.Head })
        {
            moving.Clip.Frames[0][joint] = new Vector3(0, joint * .12f, -.5f);
            third.Clip.Frames[0][joint] = new Vector3(0, joint * .12f, .5f);
        }
        Same("0 0 0", Turn(), "turning towards one partner would put both givers in the same place");
        third.Clip.Frames[0][WireClip.Head].Z += .4f;
        Same("0 0 180", Turn(), "one partner leaning away leaves room for the turn");
    }

    public static void Places()
    {
        var giver = Into(Round(Away, Mark.Pussy));
        var kneeling = Body(new Vector3(0, 0, .1f), Kneeling);
        var behind = Into(Of(kneeling, Mark.Pussy));
        foreach (var nudge in Nudges)
        {
            Same("0 180", Guess(giver, Away with { Place = nudge }), $"nudged by {nudge} it is still turned");
            Same("0 180", Guess(giver with { Place = nudge }, Away), $"also with the first role nudged by {nudge}");
            Same("0 0", Guess(behind, kneeling with { Place = nudge }), $"nudged by {nudge} it still isn't");
        }

        var animation = new PairAnimation { Roles = [new AnimRole { Up = .2f }, new AnimRole { Left = .05f, Up = -.04f, Forward = .1f, Lead = .5f }] };
        var placed = FacingGuess.Put(animation, [0, 180]);
        Check(placed.Roles[1] is { Left: .05f, Up: -.04f, Forward: .1f, Turn: 180, Lead: .5f }, "it is played turned, and nudged the way the user said");
        Check(animation.Roles[1] is { Left: .05f, Turn: 0, FacingByHand: false }, "the library's own stays as it is");
        Check(Placement.Of(placed.Roles[0]) == new Placement(0, .2f, 0, 0), "and so does the first role");
        var (still, moved) = (Away with { Place = new Placement(0, 0, 0, 180) }, Away with { Place = Placement.Of(placed.Roles[1]) });
        Check(Vector3.Distance(Of(moved, Mark.Pussy) - Of(still, Mark.Pussy), new Vector3(.05f, -.04f, .1f)) < 1e-5f, "so the body goes that way too");
    }

    /// <summary>A joiner's saved spot, when whoever starts it has a role that was turned round.</summary>
    public static void Hosted()
    {
        var library = Three();
        var saved = new Placement(.05f, 0, .1f, 10);
        // They start it as the third role, which is turned and nudged there.
        var theirs = Three();
        theirs.Roles[2].Left = .2f;
        var placed = FacingGuess.Put(theirs, [0, 0, 180]);
        foreach (var hosting in new[] { 0, 2 })
        {
            var (packet, host) = (Told(placed, hosting), Placement.Of(placed.Roles[hosting]));
            var played = PlayedAs.Find([library], packet, "uid1")!;
            Close(host, played.HostPlace(packet), $"where the host is, as role {hosting}");
            // From the host, then seen from the first role's spot in what really plays.
            Close(saved, saved.From(played.HostPlace(packet)).On(host), $"the saved spot is the same one, with role {hosting} hosting");
        }

        var pair = new PairAnimation { Name = "Pair", Source = "Mod", Roles = [.. Three().Roles.Take(2)] };
        var told = Told(FacingGuess.Put(pair, [0, 180]), 1);
        Close(default, PlayedAs.Find([pair], told, "uid0")!.HostPlace(told), "between two a spot is from the host, as those saved before");

        static PairAnimation Three() => new()
        {
            Name = "Three", Source = "Mod",
            Roles = [new AnimRole { Name = "A", Key = "emote/hug" }, new AnimRole { Name = "B", Key = "emote/dance" }, new AnimRole { Name = "C", Key = "emote/kiss" }],
        };

        // As the host sends it: themselves first, and everyone from their own spot.
        static HostPacket Told(PairAnimation placed, int host) => new("0123abcd", placed.Name, placed.Source, 0,
        [
            .. Enumerable.Range(0, placed.Roles.Count).OrderBy(role => role != host).Select(role => new PacketRole($"uid{role}", placed.Roles[role].Name, placed.Roles[role].Key, "", 1, "",
                Placement.Of(placed.Roles[role]).From(Placement.Of(placed.Roles[host])), 0)),
        ]);

        static void Close(Placement expected, Placement actual, string name) =>
            Check(Vector3.Distance(expected.Put(default), actual.Put(default)) < 1e-5f && Math.Abs(LineUp.Wrap((expected.Turn - actual.Turn) * MathF.PI / 180)) < 1e-5f,
                $"{name}: expected {expected}, got {actual}");
    }

    public static void ByHand()
    {
        AnimRole Saved(string json) => JsonSerializer.Deserialize<AnimRole>(json)!;
        string Held(AnimRole first, AnimRole second) => string.Join(' ', FacingGuess.Find([Into(Round(Away, Mark.Pussy)), Away with { Place = Placement.Of(second) }],
            new PairAnimation { Roles = [first, second] }.FacingHeld));

        Same("0 180", Held(new AnimRole(), Saved("{\"Turn\":0}")), "one saved before without a turn is looked at");
        var before = Saved("{\"Turn\":180}");
        Check(before.FacingByHand, "one saved turned is by hand");
        Same("0 0", Held(new AnimRole(), before), "and isn't turned again");
        Same("0 0", Held(new AnimRole(), Saved("{\"Turn\":15}")), "whatever the turn");
        Same("0 0", Held(new AnimRole(), new AnimRole { FacingByHand = true }), "as authored, by hand");
        Same("0 0", Held(new AnimRole { Turn = 180 }, new AnimRole()), "the first one turned holds the others");
        Same("0 180", Held(new AnimRole { FacingByHand = true }, new AnimRole()), "but only turned");
        Check(Saved(JsonSerializer.Serialize(new AnimRole { FacingByHand = true })) is { FacingByHand: true, Turn: 0 }, "as authored is kept");
        Check(!Saved(JsonSerializer.Serialize(new AnimRole())).FacingByHand, "automatic too");
        Check(new AnimRole { FacingByHand = true }.Clone().FacingByHand, "and copied");
    }

    public static void After()
    {
        WireActor[] made = [Into(Round(Away, Mark.Pussy)), Figure(Away, new Vector3(0, 0, 2))];
        Same(0, DpsGuess.Find(made, "Test").Count, "no DPS as made");
        var placed = FacingGuess.Put(new PairAnimation { Roles = [new AnimRole(), new AnimRole()] }, FacingGuess.Find(made, _ => false));
        var turned = made.Zip(placed.Roles, (actor, role) => actor with { Place = Placement.Of(role) }).ToList();
        Check(DpsGuess.Find(turned, "Test").SequenceEqual([new DpsLink(0, 1, 0)]), "one is seen once turned");

        const float yaw = -.7f;
        var fit = WireView.Fit(turned, yaw);
        Check(Inside(WireView.Point(turned[1], 0, 0, yaw, fit)), "the picture is framed around the turned figure");
        Check(!Inside(WireView.Point(turned[1], 0, 0, yaw, WireView.Fit(made, yaw))), "which the one as made would miss");

        static bool Inside(Vector2 at) => at is { X: >= 0 and <= 1, Y: >= 0 and <= 1 };
        // With its joints at one place, to see where the picture has them.
        static WireActor Figure(WireActor of, Vector3 joints) => of with
        {
            Clip = new WireClip
            {
                Duration = of.Clip.Duration, Race = of.Clip.Race, Posed = of.Clip.Posed, Rigged = of.Clip.Rigged, Marks = of.Clip.Marks,
                Frames = [[.. WireClip.Joints.Select(_ => joints)]],
            },
        };
    }

    public static void Spacing()
    {
        WireActor Standing(float reach, float duration = 1, ushort race = 801)
        {
            var pose = Body(Vector3.UnitY, Upright, head: new Vector3(-.062f, 1.5f, reach),
                left: new Vector3(-.12f, 1.4f, .4f), right: new Vector3(.12f, 1.4f, .4f));
            var frame = pose.Clip.Frames[0];
            frame[0] = Vector3.UnitY;
            frame[3] = new Vector3(0, 1.4f, 0);
            frame[WireClip.Head] = new Vector3(0, 1.55f, reach);
            return new WireActor(new WireClip { Race = race, Duration = duration, Frames = [frame], Marks = pose.Clip.Marks, Posed = false, Rigged = true }, default, 0);
        }
        var pair = new PairAnimation { Name = "Standing kiss", Roles = [new AnimRole(), new AnimRole()] };
        var first = Standing(.12f);
        var second = Standing(.16f);
        var (turn, shift) = FacingGuess.Align(pair, [first, second]);
        Check(turn is [0, 180], "turn the second role of an overlapping upright kiss");
        Near(.28f, shift.Y, .0001f, "the lips meet");
        var placed = FacingGuess.Put(pair, turn, shift);
        Same(default, Placement.Of(pair.Roles[1]), "automatic spacing isn't saved");
        Same(default, Placement.Of(placed.Roles[0]), "the first role is anchored");
        Near(.28f, placed.Roles[1].Forward, .0001f, "the shift is used for play");
        Same(shift, FacingGuess.Align(pair, [second, first]).Shift, "either role can be the anchor");
        pair.Name = "Standing hug";
        Near(.4f, FacingGuess.Align(pair, [first, second]).Shift.Y, .0001f, "arms meet the opposite upper body");
        Same(default, FacingGuess.Align(pair, [first, Standing(.12f)]).Shift, "two exports of the same motion");
        Same(default, FacingGuess.Align(pair, [first, Standing(.16f, 2)]).Shift, "unrelated loop lengths");
        Same(default, FacingGuess.Align(pair, [first, Standing(.16f, race: 1901)]).Shift, "unsupported body");
        Same(default, FacingGuess.Align(pair, [first, second with { Place = Nudges[0] }]).Shift, "a hand placement");
        pair.Name = "Hug from behind";
        Same(default, FacingGuess.Align(pair, [first, second]).Shift, "a same-facing hug");
        pair.Name = "Standing hug";
        pair.Roles[1].FacingByHand = true;
        Check(FacingGuess.Align(pair, [first, second]) is ([0, 0], { X: 0, Y: 0 }), "as authored keeps facing and spacing");
        Check(first.SamePose(Standing(.12f)) && !first.SamePose(second), "the entire pose, including the head, counts");
    }

    /// <summary>Real mods, by their files' hashes; left out without the folder.</summary>
    public static void Real()
    {
        if (Environment.GetEnvironmentVariable(Wireframes) is not { Length: > 0 } folder)
        {
            Console.WriteLine($"Real wireframes left out: {Wireframes} isn't set.");
            return;
        }
        Pair("0 180", "7058CCD0A4A7EF2DDD7765EA07848F3E510E53AA", "E72E55D9BD7A9DFAECF9A81EA0013072FE46A1AB", "Archback Missionary");
        Pair("0 180", "546872165E101FDC50D56ECEBA949189F62992B2", "EBE88AEA2EBB30D327B099054098387B6E5DF4C9", "Global Mating Press");
        Pair("0 0", "EA9DC4581A3C9626608A6DBB2CA22520BE19E9F2", "E9D7ED95FFE559AA2AF3119426858C8DA9BE070A", "Bent and Upright Doggy");
        if (Read("D56E42F389F2AF1991784A2FC81C23972F7565B1") is { } f && Read("A2B0CC66E33393943C199E94D90BD96D42F898BF") is { } m)
        {
            Same("0 0", Guess(f, m), "Held Close is already lined up");
            Check(DpsGuess.Find([f, m], "") is [{ Giver: 1, Receiver: 0, Spot: 0 }], "Held Close, vaginal despite the other mark being nearer");
        }
        if (Read("C833692F72708DCB6C1C50AB1325BABC832FE6B5") is { } a && Read("1062EE90CE60776F7DEA988703CD4C52836D6C33") is { } b)
        {
            var pair = new PairAnimation { Name = "Kissing While Standing", Roles = [new AnimRole(), new AnimRole()] };
            var (turn, shift) = FacingGuess.Align(pair, [a, b]);
            Near(.28f, shift.Length(), .02f, "standing kiss spacing");
            var second = b with { Place = Placement.Of(FacingGuess.Put(pair, turn, shift).Roles[1]) };
            Check(Enumerable.Range(0, 24).Count(i => Vector3.Distance(a.At(Mark.Mouth, i * a.Clip.Duration / 24),
                second.At(Mark.Mouth, i * b.Clip.Duration / 24)) < .06f) >= 18, "standing kiss contact through a loop");
        }

        void Pair(string expected, string one, string other, string name)
        {
            if (Read(one) is not { } first || Read(other) is not { } second)
            {
                Console.WriteLine($"{name} left out: no wireframes of it.");
                return;
            }
            Same(expected, Guess(first, second), name);
            Same(expected, Guess(second, first), $"{name}, the other way round");
            foreach (var nudge in Nudges)
                Same(expected, Guess(first, second with { Place = nudge }), $"{name}, nudged by {nudge}");
        }

        WireActor? Read(string hash)
        {
            var path = Path.Combine(folder, hash + ".plw");
            if (!File.Exists(path))
                return null;
            using var stream = File.OpenRead(path);
            return WireClip.Read(stream) is { } clip ? new WireActor(clip, default, 0) : null;
        }
    }
}
