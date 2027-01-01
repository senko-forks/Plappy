using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class LibraryScenarios
{
    public static void Paths()
    {
        Same(new PapPath("c0801", "emote/s_pose01_loop"), AnimPaths.Parse("chara/human/c0801/animation/a0001/bt_common/emote/s_pose01_loop.pap"), "body PAP");
        Same(null, AnimPaths.Parse("chara/human/c0801/animation/f0001/bt_common/emote/smile.pap"), "a face's PAP");
        Same(null, AnimPaths.Parse("chara/human/c0801/animation/a0001/bt_common/resident/move_a.pap"), "movement");
        Same("emote/s_pose01", AnimPaths.Family("emote/s_pose01_start"), "a pose keeps its posture");
        Same("emote/clap", AnimPaths.Family("emote/s_clap"), "an emote's sitting version");
        Same("emote/loop_emot01", AnimPaths.Family("emote/loop_emot01"), "an emote with loop in front");
        Same((Posture.Chair, 2), AnimPaths.PoseOf("emote/s_pose02_loop"), "chair pose");
        Same((Posture.Ground, 0), AnimPaths.PoseOf("emote/jmn_loop"), "ground sit");
        Same((Posture.Stand, 3), AnimPaths.PoseOf("emote/pose03_loop"), "idle pose");
        Same((Posture.Doze, 1), AnimPaths.PoseOf("emote/l_pose01_loop"), "doze pose");
        Same((Posture.Emote, 0), AnimPaths.PoseOf("emote/dance01"), "an emote");
        Same("Ground sit 2", AnimPaths.Label("emote/j_pose02_loop"), "label");
    }

    public static void TwoPoses()
    {
        var found = RoleGuess.Find(Mod($$"""
            { "FileVersion": 4, "Name": "Bench Hug [Sit1, Sit2]", "Author": "M", "DefaultData": { "Files": {} }, "Groups": [
              { "Name": "Size", "Type": "Single", "Options": [
                { "Name": "Miqo F with Miqo M", "Files": { {{Pap("emote/s_pose01_loop", "a\\\\1.pap")}}, {{Pap("emote/s_pose02_loop", "a\\\\2.pap")}} } },
                { "Name": "Miqo F with Roe M", "Files": { {{Pap("emote/s_pose01_loop", "b\\\\1.pap")}}, {{Pap("emote/s_pose02_loop", "b\\\\2.pap")}} } } ] } ] }
            """));
        Same(1, found.Count, "sizes are one animation");
        Same(2, found[0].Roles.Count, "two roles");
        Check(found[0].Paired && found[0].Roles[1].Key == "emote/s_pose02" && found[0].Roles[0].Options.Count == 0, "each role its pose, the size left open");
    }

    public static void OnePose()
    {
        var mod = Mod($$"""
            { "FileVersion": 4, "Name": "Kitty Cuddles", "Groups": [
              { "Name": "I want to be:", "Type": "Single", "DefaultSettings": 1, "Options": [
                { "Name": "Off", "Files": {} },
                { "Name": "On Bottom", "Files": { {{Pap("emote/j_pose01_loop", "bottom.pap")}} } },
                { "Name": "On Top", "Files": { {{Pap("emote/j_pose01_loop", "top.pap")}} } } ] } ] }
            """);
        var found = RoleGuess.Find(mod);
        Same(1, found.Count, "one animation");
        Same("On Bottom|On Top", string.Join('|', found[0].Roles.Select(role => role.Name)), "a role per option");
        var files = OptionPick.Files(mod, @"C:\Mods\Kitty", found[0].Roles[1], Race.Of("c0801")!, null, null)!;
        Same(@"C:\Mods\Kitty\top.pap", files.Main, "the role's option wins over the default one");
        Same("emote/j_pose01_loop", files.Key, "its timeline");
    }

    public static void OnePoseByName()
    {
        string Roles(string group, params string[] options) => string.Join('|', RoleGuess.Find(Mod($$"""
            { "FileVersion": 4, "Name": "Doggy", "Groups": [ { "Name": "{{group}}", "Type": "Multi", "Options": [
              {{string.Join(", ", options.Select((name, i) => $$"""{ "Name": "{{name}}", "Files": { {{Pap("emote/j_pose01_loop", $"{i}.pap")}} } }"""))}} ] } ] }
            """)).Single().Roles.Select(role => $"{role.Name}={string.Join('+', role.Options[group])}"));
        Same("Partner F=F+F (no sounds) 2|Partner M=M+M (no sounds)", Roles("Actors", "F", "M", "M (no sounds)", "F (no sounds) 2"), "a group of actors, the same role without sounds a version of it");
        Same("Partner F=F+F (no sounds)|Partner M=M", Roles("Animations (Ground Sitting Idle 1)", "F", "M", "F (no sounds)"), "options that only name a sex");
        foreach (var marker in new[] { "[No Sound]", "no sfx", "- NoSFX", "silent", "(Muted)", "without sound", "w/o sounds", "(sound off)", "with sounds" })
            Same($"Partner F=F|Partner M=M+M {marker}", Roles("Actors", "F", "M", $"M {marker}"), $"a version marked {marker}");
        Same("Partner F=F|Partner M=M", Roles("Actors", "F", "M", "M (slow)"), "any other version is left out as before");
        Same("Partner F=F|Partner M=M|M 2=M 2+M (no sounds) 2", Roles("Actors", "F", "M", "M 2", "M (no sounds) 2"), "a number that another option has counts");
        Same("Taker=Taker|Giver=Giver", Roles("Actors", "Taker", "Giver"), "taker and giver");
        Same("Sitting on=Sitting on|Sat on=Sat on", Roles("Pose Toggle [Gsit1]", "Sitting on", "Sat on"), "sitting on and sat on");

        string Group(string name, string prefix) => $$"""
            { "Name": "{{name}}", "Type": "Multi", "Options": [
              { "Name": "M Midlander", "Files": { {{Pap("emote/sit_loop", prefix + "-mid.pap")}} } },
              { "Name": "F Miqote", "Files": { {{Pap("emote/sit_loop", prefix + "-miqo.pap", "c1801")}} } } ] }
            """;
        var mod = Mod($$"""
            { "FileVersion": 4, "Name": "Bench Sex", "Groups": [ {{Group("TOP Option [F Miqo Scale 1.0]", "top")}}, {{Group("TOP Option [Bulge]", "bulge")}},
              {{Group("Bottom Option [Laying on Back, M]", "bottom")}} ] }
            """);
        var found = RoleGuess.Find(mod).Single();
        Same("Top|Bottom", string.Join('|', found.Roles.Select(role => role.Name)), "a group or more per role on one emote");
        Same(@"C:\Mods\Bench\top-miqo.pap", OptionPick.Files(mod, @"C:\Mods\Bench", found.Roles[0], Race.Of("c1801")!, null, null)?.Main, "the top's own groups only");
        Same(@"C:\Mods\Bench\bottom-mid.pap", OptionPick.Files(mod, @"C:\Mods\Bench", found.Roles[1], Race.Of("c0101")!, null, null)?.Main, "the bottom's own group only");

        mod = Mod($$"""{ "FileVersion": 4, "Name": "In Bed Riding", "Groups": [ {{Group("Male Options", "m")}}, {{Group("F Option", "f")}} ] }""");
        Same("Partner M|Partner F", string.Join('|', RoleGuess.Find(mod).Single().Roles.Select(role => role.Name)), "groups named by sex");
    }

    public static void RoleGroups()
    {
        var found = RoleGuess.Find(Mod($$"""
            { "FileVersion": 4, "Name": "Duo", "Groups": [
              { "Name": "Toggle Top", "Type": "Multi", "Options": [
                { "Name": "Idle", "Files": { {{Pap("emote/pose01_loop", "t1.pap")}} } }, { "Name": "Sit", "Files": { {{Pap("emote/s_pose01_loop", "t2.pap")}} } } ] },
              { "Name": "Toggle Bottom", "Type": "Multi", "Options": [
                { "Name": "Idle", "Files": { {{Pap("emote/pose02_loop", "b1.pap")}} } }, { "Name": "Sit", "Files": { {{Pap("emote/s_pose02_loop", "b2.pap")}} } } ] } ] }
            """));
        Same(2, found.Count, "an animation per posture");
        Check(found.All(animation => animation.Roles.Count == 2 && animation.Roles[0].Name == "Top" && animation.Roles[1].Name == "Bottom"), "roles named after the groups");
    }

    private static ModData OneGroup(string mod, string group, string key, params string[] options) => Mod($$"""
        { "FileVersion": 4, "Name": "{{mod}}", "Groups": [ { "Name": "{{group}}", "Type": "Single", "Options": [
          {{string.Join(", ", options.Select((name, i) => $$"""{ "Name": "{{name}}", "Files": { {{Pap(key, $"{i}.pap")}} } }"""))}} ] } ] }
        """);

    private static string Roles(PairAnimation animation) => string.Join('|', animation.Roles.Select(role => $"{role.Name}={string.Join('+', role.Options.SelectMany(pick => pick.Value))}"));

    public static void RoleVersions()
    {
        List<PairAnimation> Find(string group, params string[] options) => RoleGuess.Find(OneGroup("Pinned Sex", group, "emote/j_pose02_loop", options));
        Same("Bottom=Bottom|Top=Top x1+Top x2", Roles(Find("Pose Select", "Bottom", "Top x1", "Top x2").Single()), "versions of a role are one person");
        Same("Bottom=Bottom|Top=Top [SOUND]+Top [NO SOUND]", Roles(Find("Pose Toggle", "Bottom", "Top [SOUND]", "Top [NO SOUND]").Single()), "also when only a bracket tells them apart");
        var speeds = Find("Speed Toggle", "Slow TOP", "Fast TOP", "Slow BOTTOM", "Fast BOTTOM");
        Same("Pinned Sex: Slow, Pinned Sex: Fast", string.Join(", ", speeds.Select(animation => animation.Name)), "a speed each");
        Same("Top=Fast TOP|Bottom=Fast BOTTOM", Roles(speeds[1]), "with its own two options");
        Check(speeds[0].Id != speeds[1].Id, "and an id each");
        Same("Pinned Sex: Normal: Top=Top+Top no sounds|Bottom=Bottom+Bottom no sounds, Pinned Sex: no sounds: Top=Top no sounds|Bottom=Bottom no sounds",
            string.Join(", ", Find("Toggle", "Top", "Bottom", "Top no sounds", "Bottom no sounds").Select(animation => $"{animation.Name}: {Roles(animation)}")), "one without sounds is a version, and stays an animation of its own");
        Same("Top=Miqo F Top+Roe M Top|Bottom=Miqo F Bottom+Roe M Bottom", Roles(Find("Pose", "Miqo F Top", "Roe M Top", "Miqo F Bottom", "Roe M Bottom").Single()), "bodies are no versions to tell apart");
        Same(4, Find("Position", "Sucker Left", "Sucker Middle", "Sucker Right", "Sucked").Single().Roles.Count, "four people stay four");
        Same("Lap Pillow=Lap Pillow|Laying on Lap=Laying on Lap", Roles(Find("Pose Toggle", "Lap Pillow", "Laying on Lap").Single()), "a pillow and a head");
        Same("Held person=Held person V1+Held person V2|Standing person=Standing person V1", Roles(Find("Which One?", "Off", "Held person V1", "Held person V2", "Standing person V1").Single()), "held and standing");
        Same(1, Find("Hands", "Throwing it back", "Throwing it back slow").Single().Roles.Count, "one word in every option is no role");
        Same(2, Find("Option", "Tall person", "Short person").Single().Roles.Count, "unless it only says that they are people");
        Same(1, Find("Head Position A", "Ears on", "Ears off").Single().Roles.Count, "a head's position is no role");

        var mod = OneGroup("Pinned Sex", "Pose", "emote/j_pose02_loop", "Miqo F Top", "Roe M Top", "Bottom");
        Same(@"C:\M\1.pap", OptionPick.Files(mod, @"C:\M", RoleGuess.Find(mod).Single().Roles[0], Race.Of("c0901")!, null, null)?.Main, "the body picks among a role's versions");

        var twice = RoleGuess.Find(Mod($$"""
            { "FileVersion": 4, "Name": "Bench Sex", "DefaultData": { "Files": { {{Pap("emote/loop_emot24", "1.pap")}}, {{Pap("emote/loop_emot26", "2.pap")}},
              {{Pap("emote/s_pose03_loop", "3.pap")}}, {{Pap("emote/s_pose04_loop", "4.pap")}} } } }
            """));
        Same("emote/loop_emot24+emote/loop_emot26, emote/s_pose03+emote/s_pose04", string.Join(", ", twice.Select(animation => string.Join('+', animation.Roles.Select(role => role.Key)))),
            "two emotes and two chair poses are the same two people twice");
    }

    public static void TwoMods()
    {
        PairAnimation Side(string name, string folder, string key) => new()
        {
            Id = $"{folder}|{key}", Name = name, Source = name, Paired = true, Roles = [new AnimRole { Name = "x", Mod = folder, Key = key }],
        };
        var found = new List<PairAnimation>
        {
            Side("[N] Doggy! Bed Bottom Female V1.1 VA [Gold Dance]", "BedB", "emote/dance04"), Side("[N] Doggy! Bed Top [Bomb Dance]", "BedT", "emote/dance01"),
            Side("[N] Doggy! Floor Top [Eastern Dance]", "FloorT", "emote/dance06"), Side("[Other] Doggy! Bed Top", "Other", "emote/dance01"), Side("Top", "T", "emote/hug"), Side("Bottom", "B", "emote/hug"),
        };
        RoleGuess.Match(found);
        var made = found.Skip(6).ToList();
        Same(1, made.Count, "only the two that belong together: not another place, author, or no name at all");
        Same("[N] Doggy! Bed", made[0].Name, "named after what both have");
        Same("Top=BedT/emote/dance01, Bottom=BedB/emote/dance04", string.Join(", ", made[0].Roles.Select(role => $"{role.Name}={role.Mod}/{role.Key}")), "each role from its mod");
        Check(made[0].Paired && !found[0].Paired && !found[1].Paired && found[2].Paired, "the sides go to the others, one without its partner stays");

        found = [Side("Hug Giver", "G", "emote/hug"), Side("Hug Receiver V1", "R1", "emote/hug"), Side("Hug Receiver V2", "R2", "emote/hug")];
        RoleGuess.Match(found);
        Same("Hug Giver + Hug Receiver V1, Hug Giver + Hug Receiver V2", string.Join(", ", found.Skip(3).Select(animation => animation.Source)), "a version each");
        Same(2, found.Skip(3).Select(animation => animation.Name).Distinct().Count(), "told apart by name");
    }

    /// <summary>The user renamed a mod's folder in Penumbra.</summary>
    public static void Moved()
    {
        var folder = Directory.CreateTempSubdirectory("plappy-tests").FullName;
        try
        {
            var path = Path.Combine(folder, "library.json");
            var store = new LibraryStore(path);
            store.Edit("Old|emote/hug", note => note.Favourite = true);
            store.Edit("Older|emote/hug", note => note.Favourite = true);
            store.Edit("Top|emote/a|Old|emote/b", note => note.Hidden = true);
            store.Keep(new PairAnimation { Id = "Old|emote/kiss", Name = "Kiss", Roles = [new AnimRole { Mod = "old" }, new AnimRole { Mod = "Top" }] });
            var made = new PairAnimation { Name = "Mine", Roles = [new AnimRole { Mod = "Old" }] };
            store.Keep(made);
            store.MoveMod("Old", "New");
            Check(store.Note("New|emote/hug")?.Favourite == true && store.Note("Old|emote/hug") == null && store.Note("Older|emote/hug") != null, "a star goes along with its mod's folder");
            Check(store.Note("Top|emote/a|New|emote/b")?.Hidden == true, "also for a partner's mod");
            Check(store.Find("New|emote/kiss") is { Id: "New|emote/kiss" } kiss && kiss.Roles[0].Mod == "New" && kiss.Roles[1].Mod == "Top", "an edit does, with its roles");
            Same("New", store.Find(made.Id)?.Roles[0].Mod, "and an animation of the user's own");
            Same(made.Id, LibraryStore.Moved(made.Id, "own", "New"), "renaming a mod called own leaves made ids alone");
            Same("New|emote/hug", LibraryStore.Moved("own|emote/hug", "own", "New"), "a scanned mod called own can move");
            Same("Duo|emote/a|Old", LibraryStore.Moved("Duo|emote/a|Old", "Old", "New"), "a version named like the folder stays put");
            Same("Duo|emote/a|Old|Fast", LibraryStore.Moved("Duo|emote/a|Old|Fast", "Old", "New"), "a group named like the folder stays put");
            Same("New|emote/a|Top|resident/idle", LibraryStore.Moved("Old|emote/a|Top|resident/idle", "Old", "New"), "the first of a matched pair moves");

            store.Edit(made.Id, note => (note.Custom, note.Favourite) = (null, true));
            store.Save();
            Same(null, store.Note(made.Id), "nothing is left of a deleted one");
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Edit("a", note => note.Favourite = true);
                store.Save();
                Check(store.Problem != null, "a save that fails is told, not thrown");
            }
            store.Save();
            var again = new LibraryStore(path);
            again.Load();
            Check(store.Problem == null && again.Note("a")?.Favourite == true, "and done with the next");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    public static void SavedPlaces()
    {
        var folder = Directory.CreateTempSubdirectory("plappy-tests").FullName;
        try
        {
            var path = Path.Combine(folder, "library.json");
            var store = new LibraryStore(path);
            var (first, third) = (new Placement(.1f, .2f, .3f, 40), new Placement(1, 0, 0, -90));
            store.Edit("Hug|a", note => (note.Offsets[0], note.Offsets[2], note.Spots[2]) = (first, third, first));
            store.Edit("Hug|b", note => note.Places[2] = third);
            var turn = new SavedBoneTurn("j_kao", 1, .1f, 0, 0, .995f);
            store.Edit("Hug|a", note =>
            {
                note.KeepPose(PosePlacement.Offset, 2, [turn]);
                note.KeepPose(PosePlacement.Joined, 2, [turn with { Partial = 0 }]);
            });
            store.Edit("Hug|b", note => note.KeepPose(PosePlacement.Cast, 0, [turn]));
            store.Save();
            var again = new LibraryStore(path);
            again.Load();
            Check(again.Note("Hug|a") is { } kept && kept.Offsets[0] == first && kept.Offsets[2] == third && kept.Spots[2] == first, "saved places come back");
            again.Edit("Hug|a", note => note.MoveRoles([0, 2, -1]));
            Check(again.Note("Hug|a")?.Poses is [{ Role: 1, Placement: PosePlacement.Offset } saved, { Role: 1, Placement: PosePlacement.Joined }] &&
                saved.Turns.Single() == turn, "saved bone turns survive serialization and role changes by placement type");
            again.Edit("Hug|a", note => note.KeepPose(PosePlacement.Joined, 1, []));
            Check(again.Note("Hug|a")?.Poses is [{ Placement: PosePlacement.Offset }], "clearing a joined pose preserves the host's");
            Check(again.Note("Hug|b")?.Poses is [{ Role: 0, Placement: PosePlacement.Cast }], "a cast anchor can save its pose without a personal offset");
            Check(again.Note("Hug|a") is { Offsets.Count: 2, Spots.Count: 1 } moved && moved.Offsets[1] == third && moved.Spots[1] == first, "they go along when a role before them is removed");
            Check(again.Note("Hug|b") is { Spots.Count: 0 } group && group.Places[2] == third, "those for GPose come back by themselves");
            again.Edit("Hug|b", note => note.MoveRoles([0, 2, -1]));
            Check(again.Note("Hug|b") is { Places.Count: 1 } shifted && shifted.Places[1] == third, "and go along too");
            again.Edit("Hug|a", note =>
            {
                note.KeepPose(PosePlacement.Cast, 1, [turn]);
                note.ForgetPersonalPlaces(1);
                Check(note.Poses is [{ Placement: PosePlacement.Cast }] && !note.Offsets.ContainsKey(1) && !note.Spots.ContainsKey(1),
                    "forgetting personal placements also forgets the pose but keeps cast settings");
            });
            again.Edit("Hug|a", note => note.MoveRoles([]));
            again.Edit("Hug|b", note => note.MoveRoles([]));
            again.Save();
            Same(null, again.Note("Hug|a"), "nothing is left without them");
            Same(null, again.Note("Hug|b"), "nor without those for GPose");
            File.WriteAllText(path, "{ \"Version\": 1, \"Animations\": { \"Hug|a\": { \"Favourite\": true } } }");
            again.Load();
            Check(again.Note("Hug|a") is { Favourite: true, Offsets.Count: 0, Spots.Count: 0, Places.Count: 0 }, "a file from before them is read");
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        PairAnimation Animation(string name, params (string Name, string Key)[] roles) =>
            new() { Id = name, Name = name, Source = "Hug mod", Roles = [.. roles.Select(role => new AnimRole { Name = role.Name, Key = role.Key })] };
        HostPacket Told(string name, params (string Name, string Key)[] roles) => new("0123abcd", name, "Hug mod", 0,
            [.. roles.Select((role, i) => new PacketRole($"uid{i}", role.Name, role.Key, "", 1, "", default, 0))]);
        var slow = Animation("Hug: Slow", ("Top", "emote/hug"), ("Bottom", "emote/dance"));
        var fast = Animation("Hug: Fast", ("Top", "emote/hug"), ("Bottom", "emote/dance"));
        var same = Animation("Bench", ("Left", "emote/s_pose01"), ("Right", "emote/s_pose01"));
        var library = new[] { slow, fast, same, Animation("Solo", ("Top", "emote/hug")) };
        Same(new PlayedAs(fast, 0, 1), PlayedAs.Find(library, Told("Hug: Fast", ("Bottom", "emote/dance_loop"), ("Top", "emote/hug")), "uid1"), "found by its name, whoever starts");
        Same(new PlayedAs(fast, 0, 1), PlayedAs.Find([.. library, Animation("Hug: Faster", ("Top", "emote/hug"), ("Bottom", "emote/dance"))],
            Told("Hug: Fast", ("Bottom", "emote/dance_loop"), ("Top", "emote/hug")), "uid1"), "not mistaken for a longer name");
        Same(null, PlayedAs.Find(library, Told("Renamed", ("Bottom", "emote/dance_loop"), ("Top", "emote/hug")), "uid1"), "not guessed between two");
        Same(new PlayedAs(slow, 0, 1), PlayedAs.Find([slow, same], Told("Renamed", ("Bottom", "emote/dance_loop"), ("Top", "emote/hug")), "uid1"), "the only one that fits, renamed");
        Same(new PlayedAs(same, 1, 0), PlayedAs.Find(library, Told("Bench", ("Left", "emote/s_pose01_loop"), ("Right", "emote/s_pose01_loop")), "uid1"), "two on one pose by their names");
        Same(null, PlayedAs.Find(library, Told("Bench", ("A", "emote/s_pose01_loop"), ("B", "emote/s_pose01_loop")), "uid1"), "not without");
        Same(null, PlayedAs.Find(library, Told("Hug: Fast", ("Bottom", "emote/dance_loop"), ("Top", "emote/hug")) with { Source = "Other mod" }, "uid1"), "nor from another mod");
    }

    public static void Solo()
    {
        var found = RoleGuess.Find(Mod($$"""{ "FileVersion": 4, "Name": "Cool Walk Idle", "DefaultData": { "Files": { {{Pap("emote/pose01_loop", "1.pap")}} } } }"""));
        Check(found is [{ Paired: false, Roles.Count: 1 }], "a solo idle isn't a partner animation");
        found = RoleGuess.Find(Mod($$"""{ "FileVersion": 4, "Name": "Front hug", "DefaultData": { "Files": { {{Pap("emote/pose01_loop", "1.pap")}} } } }"""));
        Check(found is [{ Paired: true, Roles.Count: 1 }], "one side of a hug still needs its partner");
        Same(0, RoleGuess.Find(Mod("""{ "FileVersion": 4, "Name": "Dress", "DefaultData": { "Files": { "chara/equipment/e0001/model/c0101e0001_top.mdl": "a.mdl" } } }""")).Count, "a gear mod");
        found = RoleGuess.Find(Mod($$"""
            { "FileVersion": 4, "Name": "Idle Pack", "DefaultData": { "Files": { {{string.Join(", ", Enumerable.Range(1, 40).Select(i => Pap($"emote/loop_emot{i:00}", $"{i}.pap")))}}, {{Pap("emote/j_pose01_start", "s.pap")}} } } }
            """));
        Check(found.Count == 40 && found.TrueForAll(animation => animation is { Paired: false, Roles.Count: 1 }), "every emote of a big pack, but not one it only has the start of");

        // Two by two up to a limit, and what is left over on its own.
        foreach (var (count, people) in new[] { (35, 0), (36, 2), (35, 2), (5, 0) })
        {
            var emotes = Enumerable.Range(1, count).Select(i => $"emote/loop_emot{i:00}").ToList();
            found = RoleGuess.Find(Mod($$"""{ "FileVersion": 4, "Name": "Couple Pack", "DefaultData": { "Files": { {{string.Join(", ", emotes.Select(key => Pap(key, key[^2..] + ".pap")))}} } } }"""), people == 0 ? null : new PeopleHint(true, people));
            var covered = found.SelectMany(animation => animation.Roles.SelectMany(role => role.Variants.Append(role.Key)).Distinct()).Order(StringComparer.Ordinal);
            Check(covered.SequenceEqual(emotes), $"{count} emotes for {people}: none is lost, and none is there twice");
            Check(found.Exists(animation => animation.Paired) && found.TrueForAll(animation => animation.Paired == animation.Roles.Count > 1), $"{count} emotes for {people}: the ones left over go to the others");
            Same(found.Count, found.Select(animation => animation.Id).Distinct().Count(), $"{count} emotes for {people}: an id each");
        }
        Same(null, ModData.Read("Old", System.Text.Json.JsonDocument.Parse("""{ "FileVersion": 3 }""").RootElement), "an older layout");
    }

    public static void Options()
    {
        var miqoF = Race.Of("c0801")!;
        var roeM = Race.Of("c0901")!;
        var elezenF = Race.Of("c0601")!;
        Check(OptionPick.Score("Miqo F with Big M", miqoF, roeM) > OptionPick.Score("Miqo F with Standard M", miqoF, roeM), "the partner's size decides between two that fit you");
        Check(OptionPick.Score("Tall F", elezenF, null) > OptionPick.Score("Standard F", elezenF, null), "your size");
        Check(OptionPick.Score("Roe M", miqoF, null) < 0, "another race");
        Check(OptionPick.Score("Slow", miqoF, null) == 0, "a speed says nothing about size");
        var lalaF = Race.Of("c1201")!;
        Check(OptionPick.Score("Small F", lalaF, null) > OptionPick.Score("Standard F", lalaF, null), "a Lalafell's size");
        Same(OptionPick.Score("Small F", lalaF, null), OptionPick.Score("Smalls F", lalaF, null), "and its plural");
        Check(OptionPick.Score("Lala F", lalaF, null) > 0 && OptionPick.Score("Lalafell F", lalaF, null) > 0, "or the race's names");

        var mod = Mod($$"""
            { "FileVersion": 4, "Name": "Hug", "DefaultData": { "Files": { "sound/hug.scd": "hug.scd", "chara/human/c0801/obj/body/b0001/model/x.mdl": "body.mdl" } }, "Groups": [
              { "Name": "Body", "Type": "Single", "Options": [
                { "Name": "Standard", "Files": { {{Pap("emote/hug", "s\\\\hug.pap")}}, {{Pap("emote/hug", "s\\\\hugf.pap", "c0201")}} } },
                { "Name": "Tall", "Files": { {{Pap("emote/hug", "t\\\\hug.pap")}} } } ] },
              { "Name": "Sound", "Type": "Multi", "DefaultSettings": 1, "Priority": 3, "Options": [ { "Name": "Loud", "Files": { "sound/hug.scd": "loud.scd" } } ] } ] }
            """);
        var role = new AnimRole { Mod = "Test Mod", Key = "emote/hug" };
        var files = OptionPick.Files(mod, @"C:\M", role, miqoF, null, null)!;
        Same(@"C:\M\s\hugf.pap", files.Main, "a female body takes the female file");
        Same(@"C:\M\loud.scd", files.Extra["sound/hug.scd"], "a default-on option's sound over the base one");
        Same(1, files.Extra.Count, "no bodies among the extras");
        Same(@"C:\M\t\hug.pap", OptionPick.Files(mod, @"C:\M", role, elezenF, null, null)!.Main, "a tall body takes the tall option");

        // A prop is a weapon the timeline brings along: its model and skeleton in a group of their own, its clip with the body's.
        const string Prop = "chara/weapon/w1920";
        var propped = Mod($$"""
            { "FileVersion": 4, "Name": "Seat", "DefaultData": { "Files": { "chara/human/c0801/skeleton/base/b0001/skl_c0801b0001.sklb": "body.sklb" } }, "Groups": [
              { "Name": "Core", "Type": "Multi", "DefaultSettings": 1, "Options": [ { "Name": "Prop", "Files": {
                "{{Prop}}/obj/body/b0001/model/w1920b0001.mdl": "p\\\\prop.mdl", "{{Prop}}/skeleton/base/b0001/skl_w1920b0001.sklb": "p\\\\prop.sklb",
                "chara/action/emote/sit.tmb": "p\\\\sit.tmb" } } ] },
              { "Name": "Body", "Type": "Single", "Options": [
                { "Name": "Standard", "Files": { {{Pap("emote/sit", "s\\\\sit.pap")}}, "{{Prop}}/animation/a0001/wp_common/resident/weapon.pap": "s\\\\weapon.pap" } } ] } ] }
            """);
        var seat = OptionPick.Files(propped, @"C:\M", new AnimRole { Mod = "Test Mod", Key = "emote/sit" }, miqoF, null, null)!;
        Same(@"C:\M\p\prop.sklb", seat.Extra.GetValueOrDefault($"{Prop}/skeleton/base/b0001/skl_w1920b0001.sklb"), "a prop's skeleton goes with its model");
        Same(@"C:\M\s\weapon.pap", seat.Extra.GetValueOrDefault($"{Prop}/animation/a0001/wp_common/resident/weapon.pap"), "and its own clip, from the option that has the body's");
        Same(4, seat.Extra.Count, "the prop's three files and the timeline, not a person's skeleton");
        var copied = OptionPick.Extras(propped, @"C:\M", @"C:\M\s\sit.pap");
        Same(4, copied.Count, "for a partner's copy of the clip: the prop from its own group too");
        Same(@"C:\M\p\prop.mdl", copied.GetValueOrDefault($"{Prop}/obj/body/b0001/model/w1920b0001.mdl"), "for a partner's copy: the prop's model");
        Same(@"C:\M\s\hug.pap", OptionPick.Files(mod, @"C:\M", role, Race.Of("c1701")!, null, new Dictionary<string, List<string>> { ["Body"] = ["Tall"] })!.Main, "a fitting name over what is on in the collection");
        role.Options["Body"] = ["Tall"];
        Same(@"C:\M\t\hug.pap", OptionPick.Files(mod, @"C:\M", role, miqoF, null, null)!.Main, "a fixed option wins");
        Same(null, OptionPick.Files(mod, @"C:\M", new AnimRole { Key = "emote/kiss" }, miqoF, null, null), "an emote the mod hasn't");
    }

    /// <summary>What is on in the user's collection against what the options are called.</summary>
    public static void InTheCollection()
    {
        const string Key = "emote/hug";
        string Option(string name, int priority = 0) => $$"""{ "Name": "{{name}}", "Priority": {{priority}}, "Files": { {{Pap(Key, name + ".pap")}} } }""";
        string Group(string name, string type, int priority, params string[] options) =>
            $$"""{ "Name": "{{name}}", "Type": "{{type}}", "Priority": {{priority}}, "Options": [ {{string.Join(", ", options)}} ] }""";
        ModData Of(string always, params string[] groups) => Mod($$"""{ "FileVersion": 4, "Name": "Hug", "DefaultData": { "Files": { {{always}} } }, "Groups": [ {{string.Join(", ", groups)}} ] }""");
        string Plays(ModData mod, string race, string? partner, AnimRole? role, params (string Group, string[] Options)[] on) =>
            Path.GetFileNameWithoutExtension(OptionPick.Files(mod, @"C:\M", role ?? new AnimRole { Key = Key }, Race.Of(race)!, partner == null ? null : Race.Of(partner),
                on.Length == 0 ? null : on.ToDictionary(pick => pick.Group, pick => pick.Options.ToList()))!.Main);

        const string MiqoF = "c0801", RoeM = "c0901", RoeF = "c1001", ElezenF = "c0601", HyurM = "c0101";
        var bodies = Of("", Group("Pose", "Single", 0, Option("Anyone"), Option("Miqo F"), Option("Roe M")));
        Same("Miqo F", Plays(bodies, MiqoF, null, null), "by name when the mod isn't on");
        Same("Anyone", Plays(bodies, MiqoF, null, null, ("Pose", ["Anyone"])), "the one that is on, over a name that fits");
        Same("Roe M", Plays(bodies, RoeM, null, null, ("Pose", ["Miqo F"])), "not one for another body: a partner gets their own");
        Same("Anyone", Plays(bodies, ElezenF, null, null, ("Pose", ["Roe M"])), "nor when none is for theirs");

        var pairs = Of("", Group("Pose", "Single", 0, Option("Miqo F with Standard M"), Option("Miqo F with Big M")));
        Same("Miqo F with Standard M", Plays(pairs, MiqoF, HyurM, null, ("Pose", ["Miqo F with Big M"])), "a name for another partner");
        Same("Miqo F with Big M", Plays(pairs, MiqoF, RoeM, null, ("Pose", ["Miqo F with Big M"])), "and for this one");

        var speeds = Of("", Group("Speed", "Single", 0, Option("Slow"), Option("Normal"), Option("Fast")));
        foreach (var race in (string[])[MiqoF, ElezenF, RoeF])
            foreach (var speed in (string[])["Slow", "Normal", "Fast"])
                Same(speed, Plays(speeds, race, null, null, ("Speed", [speed])), $"{race}: a speed is no size");

        Same("Disabled", Plays(Of("", Group("Sway", "Single", 0, Option("Full"), Option("Disabled"))), MiqoF, null, null, ("Sway", ["Disabled"])), "one called off that has the clip");
        var two = Of("", Group("A", "Single", 0, Option("One")), Group("B", "Single", 5, Option("Two")), Group("C", "Multi", 1, Option("Three"), Option("Four", 2)));
        Same("Two", Plays(two, MiqoF, null, null, ("A", ["One"]), ("B", ["Two"]), ("C", ["Three"])), "of several on, the one Penumbra plays");
        Same("Four", Plays(two, MiqoF, null, null, ("A", ["One"]), ("B", []), ("C", ["Three", "Four"])), "also in one group");

        var always = Of(Pap(Key, "always.pap"), Group("Variant", "Multi", 0, Option("Miqo F")));
        Same("always", Plays(always, MiqoF, null, null, ("Variant", [])), "an option that is off doesn't go before what is always on");
        Same("Miqo F", Plays(always, MiqoF, null, null, ("Variant", ["Miqo F"])), "and does when it is on");

        var role = new AnimRole { Key = Key };
        role.Options["Pose"] = ["Roe M"];
        Same("Roe M", Plays(bodies, MiqoF, null, role, ("Pose", ["Anyone"])), "a fixed one goes before all");
        role.Options["Pose"] = ["Anyone", "Roe M"];
        Same("Anyone", Plays(bodies, RoeM, null, role, ("Pose", ["Anyone"])), "of a role's versions, the one that is on");

        // A role's version without sounds is pinned with it; neither name fits a body of the other sex.
        role.Options["Pose"] = ["M", "M (no sounds)"];
        foreach (var type in (string[])["Single", "Multi"])
            foreach (var options in (string[][])[["M", "M (no sounds)", "F"], ["M (no sounds)", "M", "F"]])
                foreach (var race in (string[])[MiqoF, HyurM])
                    foreach (var on in role.Options["Pose"])
                        Same(on, Plays(Of("", Group("Pose", type, 0, [.. options.Select(name => Option(name))])), race, null, role, ("Pose", [on])), $"{type}, {options[0]} first, {race}: the twin that is on");
    }

    public static void Store()
    {
        var folder = Directory.CreateTempSubdirectory("plappy-tests").FullName;
        try
        {
            var path = Path.Combine(folder, "library.json");
            var store = new LibraryStore(path);
            store.Load();
            var hug = new PairAnimation { Id = "Hug|a", Name = "Hug", Source = "Hug", Paired = true, Roles = [new AnimRole { Name = "Top", Key = "emote/hug" }, new AnimRole { Key = "emote/hug2" }] };
            var idle = new PairAnimation { Id = "Idle|a", Name = "Idle", Source = "Idle", Roles = [new AnimRole { Key = "emote/pose01" }] };
            store.SetFound([hug, idle]);
            var category = store.AddCategory(" Cuddles ");
            store.Edit("Hug|a", note => { note.Favourite = true; note.Categories.Add(category.Id); });
            var made = new PairAnimation { Name = "Mine", Roles = [new AnimRole { Key = "emote/a" }, new AnimRole { Key = "emote/b" }] };
            made.Dps.Add(new DpsLink(1, 0, 2));
            store.Keep(made);
            store.Save();

            var again = new LibraryStore(path);
            again.Load();
            again.SetFound([idle]);
            Same("Cuddles", again.Categories.Single().Name, "category");
            Same(0, again.View(LibraryView.Favourites, null, "").Count, "a favourite whose mod is gone isn't shown");
            Check(again.Note("Hug|a")?.Favourite == true, "but it is kept");
            Same(made.Id, again.View(LibraryView.Pairs, null, "").Single().Id, "a made animation needs no scan");
            Same(new DpsLink(1, 0, 2), again.Find(made.Id)!.Dps.Single(), "its DPS is kept");
            again.SetFound([hug, idle]);
            Same("Hug|a", again.View(LibraryView.Category, category.Id, "").Single().Id, "category view");
            Same("Hug|a", again.View(LibraryView.Pairs, null, "hug TOP").Single().Id, "search over names and roles");
            Same("Idle|a", again.View(LibraryView.Others, null, "").Single().Id, "a solo idle under the others");
            Same("Hug, Idle, Mine", string.Join(", ", again.View(LibraryView.All, null, "").Select(animation => animation.Name)), "all of them in one view: partner, solo and made");
            again.Edit("Hug|a", note => note.Hidden = true);
            Same(1, again.View(LibraryView.Hidden, null, "").Count, "hidden");
            Same("Idle, Mine", string.Join(", ", again.View(LibraryView.All, null, "").Select(animation => animation.Name)), "all of them but the hidden ones");
            Same(0, again.View(LibraryView.Favourites, null, "").Count, "hidden everywhere else");
            again.RemoveCategory(category.Id);
            Same(0, again.Note("Hug|a")!.Categories.Count, "a removed category leaves its animations");

            const string old = "Pack|emote/s_pose01|emote/s_pose02";
            var split = new PairAnimation
            {
                Id = old + "|Big Size Difference (Default)", Name = "Large", Paired = true,
                Roles = [new AnimRole { Mod = "Pack", Key = "emote/s_pose01" }, new AnimRole { Mod = "Pack", Key = "emote/s_pose02" }],
            };
            again.Edit(old, note => note.Favourite = true);
            again.SetFound([split]);
            Same(old, again.View(LibraryView.Favourites, null, "").Single().Id, "a favourite follows the default after a size split");
            Check(split.Id != old, "the original scan stays intact");
            var ambiguous = split.Clone();
            ambiguous.Id = old + "|Small Size Difference (Default)";
            again.SetFound([split, ambiguous]);
            Check(again.Find(old) == null, "two default choices are ambiguous");
            again.Edit(split.Id, note => note.Favourite = true);
            again.SetFound([split]);
            Same(split.Id, again.View(LibraryView.Favourites, null, "").Single().Id, "the new id already has its own note");

            Pictures(Path.Combine(folder, "previews.json"));
            File.WriteAllText(path, "{ not json");
            var broken = new LibraryStore(path);
            broken.Load();
            Check(broken.Problem != null && Directory.GetFiles(folder, "*.unreadable-*").Length == 1, "an unreadable file is kept");
            foreach (var invalid in new[] { "null", """{"Categories":null}""", """{"Animations":{"a":null}}""",
                """{"Animations":{"a":{"Poses":[null]}}}""", """{"Animations":{"a":{"Custom":{"Roles":[null]}}}}""" })
            {
                File.WriteAllText(path, invalid);
                broken.Load();
                Check(broken.Problem != null && broken.All.Count == 0 && broken.Categories.Count == 0, "an incomplete library is set aside safely");
                broken.Save();
                Check(Directory.GetFiles(folder, "*.unreadable-*").Any(file => File.ReadAllText(file) == invalid), "the exact damaged file is recoverable");
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        Search();
    }

    private static void Pictures(string path)
    {
        var store = new LibraryStore(path);
        var deleted = new List<string>();
        var made = new PairAnimation { Name = "Mine" };
        store.Keep(made);
        store.SetPicture(made.Id, "first.png", deleted.Add);

        Directory.CreateDirectory(path + ".tmp");
        store.SetPicture(made.Id, "second.png", deleted.Add);
        var disk = new LibraryStore(path);
        disk.Load();
        Check(store.Problem != null && deleted.Count == 0 && disk.Note(made.Id)?.Picture == "first.png", "a failed replacement keeps the saved preview");
        Directory.Delete(path + ".tmp");
        store.Save();
        disk.Load();
        Check(deleted is ["first.png"] && disk.Note(made.Id)?.Picture == "second.png", "retry removes the old preview after saving");

        var absent = new PairAnimation { Id = "own|emote/hug", Name = "Edited", Roles = [new AnimRole()] };
        store.Keep(absent);
        store.Edit(absent.Id, note =>
        {
            note.Favourite = true;
            note.Offsets[0] = new Placement(.1f, 0, 0, 0);
            note.KeepPose(PosePlacement.Offset, 0, [new SavedBoneTurn("j_kubi", 0, 0, 0, 0, 1)]);
        });
        store.SetPicture(absent.Id, "SECOND.png", deleted.Add);
        store.Reset(absent, deleted.Add);
        store.Reset(made, deleted.Add);
        disk.Load();
        Check(disk.Note(absent.Id) is { Favourite: true, Picture: "SECOND.png", Custom: null }, "reset keeps the preview of a missing mod named own");
        Check(disk.Note(absent.Id) is { Offsets.Count: 1, Poses: [{ Role: 0 }] }, "reset while the scan is unavailable keeps saved placements and poses");
        Check(disk.Note(made.Id) == null && deleted is ["first.png"], "deleting a made animation keeps a shared preview");
        store.SetPicture(absent.Id, null, deleted.Add);
        Check(deleted is ["first.png", "SECOND.png"], "the last reference releases the preview");
        store.SetFound([new PairAnimation { Id = absent.Id, Roles = [new AnimRole(), new AnimRole()] }]);
        store.Keep(absent);
        store.Reset(absent, deleted.Add);
        disk.Load();
        Check(disk.Note(absent.Id) is { Offsets.Count: 0, Poses.Count: 0 }, "reset clears incompatible placements when the original has a different role count");
    }

    /// <summary>What a search finds, over the views and by more than the names.</summary>
    private static void Search()
    {
        var pack = Mod($$"""
            { "FileVersion": 4, "Name": "Pack", "DefaultData": { "Files": { {{Pap("emote/loop_emot03", "3.pap")}} } }, "Groups": [
              { "Name": "Mood", "Type": "Single", "Options": [
                { "Name": "Sleepy", "Files": { {{Pap("emote/loop_emot01", "1.pap")}} } }, { "Name": "Cheerful", "Files": { {{Pap("emote/loop_emot02", "2.pap")}} } } ] },
              { "Name": "Extras", "Type": "Combining", "Options": [ { "Name": "Blink" } ], "Containers": [ { "Files": {} }, { "Files": { {{Pap("emote/loop_emot03", "4.pap")}} } } ] } ] }
            """) with { Folder = "pack-folder-7" };
        var duo = OneGroup("Duo", "I want to be", "emote/j_pose01_loop", "Slow Top", "Slow Bottom", "Fast Top", "Fast Bottom") with { Folder = "Duo" };
        // Never saved.
        var store = new LibraryStore("unused.json");
        store.SetFound([.. RoleGuess.Find(pack), .. RoleGuess.Find(duo)], new Dictionary<string, ModWords>(StringComparer.OrdinalIgnoreCase)
        {
            [pack.Folder] = ModWords.Of(pack, "Animations/Solo Idles/Pack"), [duo.Folder] = ModWords.Of(duo, "Animations/Couples/Duo"),
        });
        string Found(string search, LibraryView view = LibraryView.All) => string.Join(", ", store.View(view, null, search).Select(animation => animation.Name));

        Same("Duo: Fast, Duo: Slow, Pack: Loop emot01, Pack: Loop emot02, Pack: Loop emot03", Found("animations"), "a search in all of them finds the partner ones and the others");
        Same("Duo: Fast, Duo: Slow", Found("animations", LibraryView.Pairs), "in another view only its own");
        Same("Pack: Loop emot01, Pack: Loop emot02, Pack: Loop emot03", Found("solo IDLES"), "by the folder in Penumbra's mod list");
        Same("Duo: Fast, Duo: Slow", Found("couples/duo"), "also as a path");
        Same(3, store.View(LibraryView.All, null, "pack-folder").Count, "by the mod's folder on disk");
        Same("Pack: Loop emot01", Found("sleepy"), "by an option, only the emotes in it");
        Same("Pack: Loop emot01, Pack: Loop emot02", Found("mood"), "by a group");
        Same("Pack: Loop emot03", Found("blink"), "by a combining group's option");
        Same("Duo: Slow", Found("slow"), "not by an option picked for another animation");
        Same("", Found("couples sleepy"), "every word has to fit");
    }

    public static void Links()
    {
        var animation = new PairAnimation
        {
            Roles = [new AnimRole { Name = "A" }, new AnimRole { Name = "B" }, new AnimRole { Name = "C" }],
            Dps = [new DpsLink(0, 1, 0), new DpsLink(2, 0, 2), new DpsLink(1, 2, 3)],
        };
        var copy = animation.Clone();
        copy.RemoveRole(1);
        Check(copy.Dps.SequenceEqual([new DpsLink(1, 0, 2)]), "a removed role takes its DPS along, and the others still point at the same people");
        Same(3, animation.Dps.Count, "an edit that isn't saved changes nothing");
        Check(new DpsLink(0, 1, 5).Fits(2) && !new DpsLink(0, 2, 0).Fits(2) && !new DpsLink(1, 1, 0).Fits(2) && !new DpsLink(-1, 1, 0).Fits(2) && !new DpsLink(0, 1, 6).Fits(2), "which ones can be");
    }

    public static void Locked()
    {
        var folder = Directory.CreateTempSubdirectory("plappy-tests").FullName;
        try
        {
            var path = Path.Combine(folder, "library.json");
            var first = new LibraryStore(path);
            first.Edit("a", note =>
            {
                note.Favourite = true;
                note.Picture = "old.png";
                note.Spots[1] = new Placement(0, 0, 1, 0);
            });
            first.AddCategory("Cuddles");
            first.Save();
            var saved = File.ReadAllText(path);

            var store = new LibraryStore(path);
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Load();
                Check(store.Problem != null, "a file another program has is reported");
                store.Edit("b", note => note.Favourite = true);
                store.Edit("a", note => note.Offsets[0] = new Placement(0, 1, 0, 0));
                store.Save();
            }
            Same(saved, File.ReadAllText(path), "nothing is written over a file that couldn't be read");
            store.Save();
            var again = new LibraryStore(path);
            again.Load();
            Check(store.Problem == null && again.Note("a")?.Favourite == true && again.Note("b")?.Favourite == true && again.Categories.Count == 1,
                "once it can be read, what was changed meanwhile goes over it");
            Check(again.Note("a") is { Picture: "old.png", Spots.Count: 1, Offsets.Count: 1 }, "a new offset preserves the same animation's old picture and spot");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    public static void Looks()
    {
        const string Top = "chara/equipment/e0001/model/c0201e0001_top.mdl", Dress = "chara/equipment/e0002/model/c0201e0002_top.mdl";
        var low = Mod($$$"""{"FileVersion":4,"Name":"Low","DefaultData":{"Files":{"{{{Top}}}":"low.mdl","{{{Dress}}}":"dress.mdl",{{{Pap("emote/hug", "hug.pap")}}},"ui/icon.tex":"icon.tex"} } }""");
        var high = Mod($$$"""
            {"FileVersion":4,"Name":"High","DefaultData":{"Files":{"{{{Top}}}":"base.mdl"}},"Groups":[{"Name":"Cut","Type":"Single","DefaultSettings":0,"Options":[
                {"Name":"Short","Files":{"{{{Top}}}":"short.mdl"}},{"Name":"Long","Files":{"{{{Top}}}":"long.mdl"}}]}]}
            """);
        var files = Wardrobe.Files([new WornMod(low, @"C:\low", 1, new Dictionary<string, List<string>>()), new WornMod(high, @"C:\high", 5, new Dictionary<string, List<string>> { ["Cut"] = ["Long"] })]);
        Same(@"C:\high\long.mdl", files[Top], "the picked option of the stronger mod");
        Same(@"C:\low\dress.mdl", files[Dress], "a weaker mod's own gear stays");
        Same(2, files.Count, "no animations, nothing that isn't on a character");
    }

    public static void Adults()
    {
        Check(Race.Adult(801, 4, 1), "an adult Miqo'te");
        Check(Race.Adult(1101, 3, 1) && Race.Adult(1201, 3, 1), "Lalafell are allowed");
        Check(Race.Adult(801, 4, 4) && Race.Adult(804, 4, 1), "every body type is allowed");
        Check(Race.Adult(801, 0, 1) && Race.Adult(1901, 8, 1), "unknown values are allowed too");
        Check(Race.All.All(race => Race.Adult(ushort.Parse(race.Code[1..]), 1, 1)), "every listed body is allowed");
        Check(Race.Of("c1101") is { Female: false, Size: BodySize.Small } && Race.Of("c1201") is { Female: true, Size: BodySize.Small }, "Lalafell are listed");
    }
}
