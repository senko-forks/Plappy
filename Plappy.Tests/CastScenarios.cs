using Plappy.Library;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class CastScenarios
{
    private static readonly CastPick You = new CastPick.You();
    private static readonly CastSource Copy = new(CastKind.You), Preset = new(CastKind.Preset, Guid.NewGuid());

    private static CastPick Actor(int index) => new CastPick.Actor(index, 0x1000 + index);

    private static CastPick New(CastSource source) => new CastPick.New(source);

    public static void Problems()
    {
        Same(null, CastPlan.Problem([You, Actor(201), New(Copy), New(Copy)]), "you, an actor and two copies");
        Same(null, CastPlan.Problem([New(Copy), New(Preset)]), "you needn't take a role");
        Same("This animation has no roles.", CastPlan.Problem([]), "nobody");
        Same("You can take one role only.", CastPlan.Problem([You, New(Copy), You]), "you twice");
        Same("Everyone can take one role only.", CastPlan.Problem([Actor(201), You, Actor(201)]), "an actor twice");
        Same(null, CastPlan.Problem([Actor(201), Actor(202)]), "two actors");
        var picked = new CastPick.Actor(201, 0x1234, 7);
        Check(picked.Matches(0x1234, 7) && !picked.Matches(0x4321, 7), "a cast pick needs its original actor");
        Check(!picked.Matches(0x1234, null) && !picked.Matches(0x1234, 8), "a removed cast pick cannot select a replacement at the same address");
        Check(!new CastPick.Actor(201, 0x1234).Matches(0x1234, 8), "a scene pick cannot become a spawned partner");
        var buffer = "Partner\0old"u8.ToArray();
        var identity = new SpawnIdentity(buffer, 17);
        buffer[0] = (byte)'X';
        Check(identity.Matches("Partner\0new"u8, 17), "bytes after the name terminator do not identify a partner");
        Check(!identity.Matches(buffer, 17) && !identity.Matches("Partner"u8, 18), "a reused slot cannot inherit cleanup by address alone");
        Check(!identity.Matches("Partner Two"u8, 17), "require the entire name");
        Same(null, CastPlan.Problem([You, .. Enumerable.Repeat(New(Copy), CastPlan.MostNew)]), "the most new partners");
        Same("Plappy can add 5 partners at most.", CastPlan.Problem([You, .. Enumerable.Repeat(New(Copy), CastPlan.MostNew + 1)]), "one more");
    }

    public static void Recent()
    {
        var files = RecentFiles.With(RecentFiles.With([], @"C:\Looks\One.mcdf"), @"C:\Looks\Two.mcdf");
        Check(files.SequenceEqual([@"C:\Looks\Two.mcdf", @"C:\Looks\One.mcdf"]), "the newest first");
        files = RecentFiles.With(files, "c:/looks/other/../ONE.mcdf");
        Check(files.Count == 2 && files[1] == @"C:\Looks\Two.mcdf", "picked again, it moves up and isn't there twice");
        for (var i = 0; i < 20; i++)
            files = RecentFiles.With(files, $@"C:\Looks\{i}.mcdf");
        Check(files.Count == RecentFiles.Most && files[0] == @"C:\Looks\19.mcdf" && files[^1] == @"C:\Looks\12.mcdf", "the oldest go");

        var existing = typeof(CastScenarios).Assembly.Location;
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.mcdf");
        files = [missing, existing, missing + ".old"];
        Check(RecentFiles.RemoveMissing(files) && files.SequenceEqual([existing]), "only existing files remain");
        Check(!RecentFiles.RemoveMissing(files), "opening again needs no save");
    }

    public static void Seats()
    {
        var (one, two) = (new CastSource(CastKind.Preset, Guid.NewGuid()), new CastSource(CastKind.Preset, Guid.NewGuid()));
        Seat("0:-1, 1:-1", [You, Actor(201)], [(7, Copy)], "you and a scene actor take none of the cast");
        Seat("0:-1, 1:spawn You", [You, New(Copy)], [], "a new one is spawned");
        Seat("0:-1, 1:7", [You, New(Copy)], [(7, Copy)], "one that stands is used again");
        Seat("0:7, 1:spawn You", [New(Copy), New(Copy)], [(7, Copy)], "for one role only");
        Seat("0:7, 1:8, 2:spawn You", [New(Copy), New(Copy), New(Copy)], [(7, Copy), (8, Copy)], "the first ones first");
        Seat("0:9, 1:7, 2:spawn Preset", [New(two), New(one), New(Preset)], [(7, one), (8, Copy), (9, two)], "each by its source, in any order");
        Check(CastPlan.Assign([New(one)], [(7, two)])[0] == new CastSeat(-1, one), "another preset is another partner");

        var file = new CastSource(CastKind.Mcdf, File: @"C:\Looks\Miqo.mcdf");
        Seat("0:4", [New(new CastSource(CastKind.Mcdf, File: "c:/looks/other/../MIQO.mcdf"))], [(4, file)], "the same file written otherwise");
        Same(file.GetHashCode(), new CastSource(CastKind.Mcdf, File: "c:/looks/MIQO.mcdf").GetHashCode(), "with the same hash");
        Seat("0:spawn Mcdf", [New(new CastSource(CastKind.Mcdf, File: @"C:\Looks\Roe.mcdf"))], [(4, file)], "another file");

        static void Seat(string expected, IReadOnlyList<CastPick> picks, IReadOnlyList<(int Id, CastSource Source)> standing, string name) => Same(expected,
            string.Join(", ", CastPlan.Assign(picks, standing).Select((seat, role) => $"{role}:{(seat.Spawn is { } source ? $"spawn {source.Kind}" : seat.Standing)}")), name);
    }

    public static void Anchors()
    {
        Same(2, CastPlan.Anchor([New(Copy), Actor(201), You]), "you, wherever you are");
        Same(1, CastPlan.Anchor([New(Copy), Actor(201), Actor(202)]), "else the first scene actor");
        Same(0, CastPlan.Anchor([New(Copy), New(Preset)]), "else the first new partner");
        Same(-1, CastPlan.Anchor([]), "nobody");
    }
}
