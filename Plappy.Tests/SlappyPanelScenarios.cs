using Plappy.Game;
using Plappy.Windows.Fancy;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

/// <summary>What the panel shows of Slappy's DPS among the people in the animation, and what a click asks Slappy for.</summary>
internal static class SlappyPanelScenarios
{
    private static (Director Director, SlappyLink Slappy, SlappyPanel Panel) Play(bool posed, params Participant[] people)
    {
        var (director, slappy) = (new Director { InGPose = posed, People = people }, new SlappyLink());
        director.Play();
        var panel = new SlappyPanel(director, slappy);
        panel.Look();
        return (director, slappy, panel);
    }

    private static Participant You(int index = 0, int role = 0) => new() { Name = "You", Index = index, Role = role, You = true };

    private static Participant Other(string name, int index, int role) => new() { Name = name, Index = index, Role = role };

    public static void Outside()
    {
        // The one the others are placed from comes first, whatever their role.
        var (director, slappy, panel) = Play(false, You(0, 1), Other("Ann", 12, 0), Other("Bea", 14, 2), Other("Away", -1, 3));
        Check(panel is { Available: true, DpsOn: true, Problem: null, Posed: false }, "it can be used");
        Same("Ann 12, You 0, Bea 14", string.Join(", ", panel.People.Select(person => $"{person.Name} {person.Index}")), "who is here, by their roles");

        Check(!panel.Paces, "without a DPS its speed does nothing");
        Same(null, panel.Toggle(12, 0, 0), "theirs into you");
        Check(panel.Paces, "with one of yours it does");
        Same("start 12 0 True False", slappy.Asked[^1], "you receive, and aren't asked: it was your click");
        Same(new PanelDps(12, 0, 0, true), panel.Running.Single(), "seen at once");
        Same(null, panel.Toggle(0, 14, 2), "yours into theirs");
        Same("start 14 2 False False", slappy.Asked[^1], "you give");
        Same(null, panel.Toggle(12, 0, 0), "clicked again");
        Same("end 12 0 True", slappy.Asked[^1], "it ends");
        Same(new PanelDps(0, 14, 2, true), panel.Running.Single(), "the other goes on");
        Check(director.Left.SequenceEqual([(12, 0, 0), (0, 14, 2), (12, 0, 0)]), "the animation leaves each of them to the user");

        // Begun by the partner, or with someone else.
        slappy.Lives.Add((14, 0, 1, false));
        slappy.Lives.Add((0, 30, 0, true));
        panel.Toggle(12, 14, 0);
        Check(panel.Running.Count == 2 && panel.Running.All(dps => dps.Mine), "one a partner began is yours too, one with someone outside the animation isn't shown");
        Same("Bea started this one. Ending it ends every DPS they started with you, and they can't start another for a few seconds.", panel.Running.Single(dps => dps.Giver == 14).Note, "what ending it does");
        Same(null, panel.Running.Single(dps => dps.Giver == 0).Note, "one of yours just ends");
        Same(null, panel.Toggle(14, 0, 1), "and it can be ended");

        // Each into the other at the same spot.
        slappy.Lives.AddRange([(12, 0, 0, true), (0, 12, 0, true)]);
        Same(null, panel.Toggle(0, 12, 0), "one of the two");
        Same("end 12 0 False", slappy.Asked[^1], "yours into theirs");
        Check(panel.Running.Contains(new PanelDps(12, 0, 0, true)) && !panel.Running.Contains(new PanelDps(0, 12, 0, true)), "theirs into yours goes on");
        panel.Toggle(12, 0, 0);

        slappy.Answer = "only with your pairs.";
        Same("Only with your pairs.", panel.Toggle(12, 0, 3), "Slappy's own reason, as a sentence");

        slappy.Heart = 5;
        panel.Press(9, 0, 12);
        Same(5, panel.Hearts, "the heart as Slappy has it");
        slappy.Asked.Clear();
        Check(panel.Press(2, 14, 12) && slappy.Asked is ["heart 2"], "and pressed there, for whomever it goes on");
        slappy.Idle.Add("heart 0");
        Check(!panel.Press(0, 0, 12), "nothing done is told");
        Splashes(director, slappy, panel);
        panel.SetSpeed(2.5f);
        Check(slappy.Pace == 2.5f && panel.Speed == 2.5f, "the speed shows at once");

        slappy.Answer = null;
        Same(null, panel.Toggle(0, 0, 4), "Self also works during a shared animation");
        Check(slappy.Asked[^1] == "self 4" && panel.Running.Contains(new PanelDps(0, 0, 4, true)), "the link is between you and yourself");
    }

    private static void Splashes(Director director, SlappyLink slappy, SlappyPanel panel)
    {
        var drops = new PanelDrops();
        void Frame(bool open = true) => drops.Receive(director.Run, open && panel.CanSplash, panel.TakeSplash());
        Frame();
        Check(drops.Active.IsEmpty, "no splash from a refused press or an older Slappy");
        slappy.Splash = (1, .9f);
        Frame();
        Frame();
        Check(drops.Active is [{ Clear: false, Since: < 0 }, { Clear: true, Since: < 0 }], "each kind lands once");
        drops.Step(.6f);
        Check(drops.Active is [{ Spread: > 0, Flow: 0 }, { Spread: > 0, Flow: 0 }], "pool before spilling");
        drops.Step(.65f);
        Check(drops.Active[0].Flow > 0 && drops.Active[1].Flow > drops.Active[0].Flow, "clear runs down faster");
        drops.Step(.8f);
        Check(drops.Active is [{ Clear: false }], "white lasts longer");
        drops.Step(1);
        Check(drops.Active.IsEmpty, "all gone");
        for (var i = 0; i < 30; i++)
            drops.Receive(director.Run, true, (1, 1));
        Check(drops.Active.Length == 10, "even simultaneous repeats stay bounded");
        slappy.Splash = (1, 0);
        Frame(false);
        Frame();
        Check(drops.Active.IsEmpty, "no backlog while hidden");
        slappy.Splash = (1, 0);
        director.Aside = true;
        Frame();
        director.Aside = false;
        Frame();
        Check(drops.Active.IsEmpty, "no spill from outside GPose");
        slappy.Splash = (1, 0);
        slappy.Loaded = false;
        Frame();
        slappy.Loaded = true;
        Frame();
        Check(drops.Active.IsEmpty, "no spill on reconnect");
        drops.Receive(director.Run, true, (.6f, 0));
        drops.Receive(director.Run + 1, true, default);
        Check(drops.Active.IsEmpty, "another animation starts clean");
    }

    public static void Posed()
    {
        var (director, slappy, panel) = Play(true, Other("Ann", 201, 0), You(200, 1), Other("Bea", 202, 2));
        Check(panel is { Posed: true, Problem: null, Hearts: 14 }, "without a DPS there is no climax for all");
        slappy.Poses.AddRange([(205, 200, 0), (205, 206, 1)]);
        Same(null, panel.Toggle(201, 202, 0), "two others can");
        Check(slappy.Asked is ["pose 201 202 0"] && panel is { Hearts: 15, Running: [(201, 202, 0, true)] }, "only what is among the people of the animation shows");
        Check(panel.Paces, "and its speed is for theirs too");
        director.Aside = true;
        Check(!panel.Paces, "but not for an animation outside");
        director.Aside = false;
        Same(null, panel.Toggle(201, 200, 1), "the same one into another");
        Check(panel.Running is [(201, 200, 1, true)], "which ended the first");
        Same(null, panel.Toggle(201, 200, 1), "ended");
        Check(slappy.Asked[^1] == "unpose 201 200 1" && panel is { Running.Count: 0, Paces: false }, "it is gone");

        slappy.Asked.Clear();
        slappy.Idle.UnionWith(["climax 201", "clean 202"]);
        Check(panel.Press(0, 201, 202) && panel.Press(1, 201, 202) && panel.Press(2, 201, 202) && panel.Press(3, 201, 202), "one of the two is enough");
        Check(slappy.Asked.SequenceEqual(["group", "climax 201", "climax 202", "clean 201", "clean 202", "push 202"]), "both are asked, and the one who receives");
        slappy.Asked.Clear();
        Check(!panel.Press(1, 205, -1) && !panel.Press(3, 201, 205) && !panel.Press(7, 201, 202) && slappy.Asked.Count == 0, "nobody outside the animation, and no other button");
        Check(!panel.Press(2, 205, 202) && panel.Press(1, 205, 202) && panel.Press(2, -1, 200) && panel.Press(2, 200, 205), "the one of the two who is in it is enough");
        Check(slappy.Asked.SequenceEqual(["clean 202", "climax 202", "clean 200", "clean 200"]), "and only they are asked");

        (_, slappy, panel) = Play(true, You(200));
        Check(panel is { Hearts: 14, Problem: null }, "solo GPose has Self and the rest of the heart");
        Check(panel.Press(1, 200, 200) && panel.Press(2, 200, 200) && panel.Press(3, 200, 200), "for one who is both");
        Check(slappy.Asked.SequenceEqual(["climax 200", "clean 200", "push 200"]), "who is asked once each time");
        Same(null, panel.Toggle(200, 200, 3), "start Self for the posed actor");
        Check(slappy.Asked[^1] == "pose 200 200 3" && panel is { Hearts: 15, Paces: true, Running: [(200, 200, 3, true)] }, "it enables climax and speed");
        Same(null, panel.Toggle(200, 200, 3), "end Self for the posed actor");
        Check(slappy.Asked[^1] == "unpose 200 200 3" && !panel.Paces, "unpose exactly that hand");
    }

    /// <summary>Outside GPose, with partners only this screen shows.</summary>
    public static void WithPartners()
    {
        var (director, slappy, panel) = Play(false, You(0, 0), Other("Ann", 210, 1), Other("Bea", 211, 2));
        director.OnlyHere = true;
        Same(null, panel.Toggle(210, 211, 0), "two partners can");
        Check(slappy.Asked is ["pose 210 211 0"] && panel is { Posed: true, Problem: null, Hearts: 15 }, "posed, with nobody to ask");
        slappy.Asked.Clear();
        Check(panel.Press(0, 0, 210) && slappy.Asked is ["climax 210", "climax 211"], "each by themselves, without you in it");

        Same(null, panel.Toggle(0, 211, 1), "yours into theirs");
        Same("pose 0 211 1", slappy.Asked[^1], "posed as well");
        Same(14, panel.Hearts, "with you in one it is your heart, which waits after a climax");
        slappy.Heart = 1;
        slappy.Asked.Clear();
        Check(panel.Press(0, 0, 210) && panel.Hearts == 15 && slappy.Asked is ["heart 0"], "and it brings them along");
        slappy.Asked.Clear();
        Check(panel.Press(1, 0, 210) && panel.Press(2, 211, 0) && panel.Press(3, 210, 0), "the others");
        Check(slappy.Asked.SequenceEqual(["heart 1", "climax 210", "clean 211", "heart 2", "heart 3"]), "you by your heart, they by theirs");

        Same(null, panel.Toggle(0, 0, 3), "a world cast still uses live Self for the player");
        Same("self 3", slappy.Asked[^1], "the player is not a guest actor");
        Same(null, panel.Toggle(210, 210, 4), "a guest can use posed Self");
        Same("pose 210 210 4", slappy.Asked[^1], "by the guest's index");
        Check(panel.Running.Contains(new PanelDps(0, 0, 3, true)) && panel.Running.Contains(new PanelDps(210, 210, 4, true)), "both kinds of Self show in the same cast");
        Same(null, panel.Toggle(0, 0, 3), "the live Self toggle ends it here too");
        Check(!panel.Running.Contains(new PanelDps(0, 0, 3, true)) && panel.Running.Contains(new PanelDps(210, 210, 4, true)), "the guest keeps their hand");
    }

    public static void Refused()
    {
        var (director, slappy, panel) = Play(false, You(), Other("Ann", 12, 1), Other("Bea", 14, 2));
        Same("Outside GPose, one of the two has to be you.", panel.Toggle(12, 14, 0), "not between two others");
        Same("Pick two people of this animation.", panel.Toggle(0, 30, 0), "nor with someone else");
        Same("Self DPS is only available for your own character here.", panel.Toggle(12, 12, 3), "live Self cannot affect the partner");
        Same("Self DPS uses the left or right hand.", panel.Toggle(0, 0, 2), "other spots cannot be used for Self");
        Check(director.Left.Count == 0 && slappy.Asked.Count == 0, "and nothing was asked");

        (director.InGPose, director.Aside) = (true, true);
        Same("Leave GPose first. The animation goes on outside it.", panel.Toggle(0, 12, 0), "in GPose while it plays outside");
        slappy.Heart = 15;
        Check(!panel.Press(2, 0, 12) && panel is { Posed: false, Hearts: 0 }, "nor the heart");
        (director.InGPose, director.Aside) = (false, false);

        slappy.DpsOn = false;
        Same("DPS is off in Slappy & Grabby.", panel.Toggle(0, 12, 0), "switched off");
        Same("DPS is off in Slappy & Grabby.", panel.Toggle(0, 0, 3), "it also blocks Self");
        Check(panel is { Available: true, DpsOn: false, Problem: null }, "which the switch itself says");
        Check(panel.OpenDpsSettings() && slappy.Asked is ["settings"], "DPS settings open even with DPS off");
        slappy.Asked.Clear();
        slappy.Loaded = false;
        slappy.Lives.Add((0, 12, 0, true));
        Same("Slappy & Grabby is missing or too old.", panel.Toggle(0, 12, 0), "an older Slappy");
        Check(panel is { Available: false, Problem: null, Running.Count: 0, Speed: 1, Hearts: 0 } && !panel.Press(2, 0, 12), "shows nothing");
        panel.SetSpeed(3);
        Same(1f, slappy.Pace, "and isn't told anything");
        (slappy.DpsOn, slappy.Loaded) = (true, true);

        director.Stop();
        Same("Play an animation first.", panel.Toggle(0, 12, 0), "after the end");
        director.Make();
        Same("The animation hasn't started yet.", panel.Toggle(0, 12, 0), "and before the next");
        Check(!panel.Press(2, 0, 12) && slappy.Asked.Count == 0, "nothing was asked in all of that");

        (_, slappy, panel) = Play(false, You());
        Same(null, panel.Problem, "Self can be used while playing alone");
        Same(null, panel.Toggle(0, 0, 3), "start Self on the left hand");
        Check(panel is { Paces: true, Running: [(0, 0, 3, true)] } && slappy.Asked is ["self 3"], "the speed and running state include the solo link");
        Same(null, panel.Toggle(0, 0, 3), "toggle the hand off");
        Check(panel is { Paces: false, Running.Count: 0 } && slappy.Asked[^1] == "end 0 3 False", "only that link ends");
    }

    public static void Seldom()
    {
        var (director, slappy) = (new Director { People = [You(), Other("Ann", 12, 1)] }, new SlappyLink());
        director.Play();
        var now = 1000L;
        var panel = new SlappyPanel(director, slappy, () => now);
        for (var frame = 0; frame < 120; frame++, now += 16)
            panel.Look();
        Check(slappy.Reads is > 5 and <= 8, $"asked four times a second, not every frame: {slappy.Reads} in two seconds");
        slappy.Pace = 3;
        now += 250;
        panel.Look();
        Same(3f, panel.Speed, "what changes there shows soon");
    }
}
