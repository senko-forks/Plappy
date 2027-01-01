using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

/// <summary>An animation's speed on the game's own timelines, and the props that go with the body.</summary>
internal static class TimelineScenarios
{
    /// <summary>
    /// The game's function as it was read: it writes the speed it computes when the field has another, and leaves the field alone while its own
    /// clock stands still.
    /// </summary>
    private static float Compute(TimedActor? actor, float field, float game)
    {
        field = actor?.Before(field) ?? field;
        if (game > 0)
            field = game;
        return actor?.After(field) ?? field;
    }

    public static void Rates()
    {
        var timed = new TimedActors();
        Check(timed.Of(16) == null, "nobody has a speed before one is set");
        timed.Set([16, 32, 0], .5f);
        Same((.5f, .5f), (Compute(timed.Of(16), 1, 1), Compute(timed.Of(32), 1, 1)), "whoever is named goes at the rate");
        Same((true, true), (timed.Of(48) == null, timed.Of(0) == null), "and nobody else, nor someone who isn't there");
        var first = timed.Of(16);
        timed.Set([16, 32], .8f);
        Check(ReferenceEquals(first, timed.Of(16)), "another rate is for the same ones");
        Near(.8f, Compute(timed.Of(16), .5f, 1), 1e-6f, "and goes on what the game has, not on the last one");
        Near(.64f, Compute(timed.Of(16), .8f, .8f), 1e-6f, "the game's own speed counts");
        timed.Set([32], .8f);
        Same((true, false), (timed.Of(16) == null, timed.Of(32) == null), "one who isn't named any more has none, so the next at that address doesn't get it");
        timed.Set([32], 1);
        Check(timed.Of(32) == null, "at 1 nobody is touched");
        timed.Set([32], .25f);
        timed.Set([], .25f);
        Check(timed.Of(32) == null, "nor without anyone");
    }

    public static void Standing()
    {
        var timed = new TimedActors();
        timed.Set([16], .5f);
        var field = 1f;
        for (var frame = 0; frame < 5; frame++)
            field = Compute(timed.Of(16), field, 1);
        Same(.5f, field, "frame after frame the rate is there once");
        for (var frame = 0; frame < 5; frame++)
            field = Compute(timed.Of(16), field, 0);
        Same(.5f, field, "also while the game leaves the field alone");
        timed.Set([16], .25f);
        Same(.25f, Compute(timed.Of(16), field, 0), "another rate then goes on the game's own speed");
        // Another plugin's freeze, inside this one or written into the field.
        Same(0f, timed.Of(16)!.After(0), "a 0 stays one");
        Same(0f, Compute(timed.Of(16), 0, 0), "for as long as it is there");
        Same(.25f, Compute(timed.Of(16), 0, 1), "and the rate is back after it");
        timed.Set([], 1);
        Same(1f, Compute(timed.Of(16), .25f, 1), "the game's own comes back by itself");
    }

    /// <summary>A pattern that is found says nothing yet: the function has to be called.</summary>
    public static void Uncalled()
    {
        const long late = HookWatch.Patience;
        var watch = new HookWatch();
        Same((false, false), (watch.Look(false, true, true, 100), watch.Works), "before it has run the clips get the speed");
        Same((false, true), (watch.Look(true, true, true, 116), watch.Works), "from its first run on the timelines do");
        Same((false, true), (watch.Look(true, false, true, 100_000), watch.Works), "also while something plays");

        watch = new HookWatch();
        Check(!watch.Look(false, true, false, 0) && !watch.Look(false, true, false, late * 9), "without a character there is nothing to run for");
        Check(!watch.Look(false, true, true, late * 10) && !watch.Look(false, true, true, late * 11 - 1), "with one it is given some time");
        Check(!watch.Look(false, true, false, late * 11) && !watch.Look(false, true, true, late * 12) && !watch.Look(false, true, true, late * 13 - 1), "which begins again after a loading screen");
        Same((true, false), (watch.Look(false, true, true, late * 13), watch.Works), "then it is said, and the clips keep the speed");
        Check(!watch.Look(false, true, true, late * 30), "only once");
        Same((false, false), (watch.Look(true, false, true, late * 31), watch.Works), "if it runs after all, not in the middle of an animation");
        Same((false, true), (watch.Look(true, true, true, late * 32), watch.Works), "but from the next one on");
    }

    /// <summary>The clips' side of it: the game puts the timeline's speed on them a frame after they begin at 1. Neither is someone else's.</summary>
    public static void OnTheClip()
    {
        var pace = new ClipPace();
        var elapsed = 0f;
        for (var frame = 0; frame < 20; frame++, elapsed += .008f)
        {
            pace.Next([(elapsed, frame == 0 ? 1 : .5f)], elapsed, 0, 4, true, rate: .5f);
            Same((false, false), (pace.Paced, pace.Frozen), $"a clip is Plappy's in frame {frame}");
        }
        Near(1, pace.Next([(3, .5f)], 1, 0, 4, true, rate: .5f)!.Value, 1e-6f, "it goes by the clock");
        pace.Next([(1, 1)], 1, 0, 4, true, rate: .5f, theirs: true);
        Check(pace.Paced, "Slappy's speed on top of it is Slappy's");
        pace.Next([(1.5f, .5f)], 1.25, 0, 4, true, rate: .5f);
        Check(!pace.Paced, "it is Plappy's again when Slappy lets go");
        // What Keep hands on when the timelines themselves are stopped.
        Check(pace.Next([(1.5f, 0)], 1.4, 0, 4, true, rate: .5f) == null && pace.Frozen, "a stopped timeline isn't moved on");
    }

    public static void PropTimes()
    {
        static float? At(float prop, float body, float length = 65, bool loops = true, float speed = 1) => PropPace.Time(new(prop, speed, length), new(body, 1, 65), loops);

        Same(18.7f, At(0.1f, 18.7f), "one that begins anew after a redraw goes to where the body is");
        Same((null, null), (At(18.65f, 18.7f), At(18.78f, 18.7f)), "a few frames apart it is left alone");
        Same((20f, 20f), (At(20.2f, 20), At(19.8f, 20)), "farther, it is moved, ahead or behind");
        Same((null, 20f), (At(3, 20, 5.733f), At(3, 20, 65.04f)), "only a clip as long as the body's was made to go with it");
        Same((null, null), (At(.2f, 64.967f), At(.75f, .3f)), "around a restart, where the prop begins first, both are left to the game");
        Check(At(64.97f, 20, speed: 0) == null, "one that is over stays at its end");
        Check(PropPace.Time(new(3, 1, 65), new(20, 0, 65), true) == null, "and beside a body that is held it goes its own way");
        Same(2f, PropPace.Time(new(1, 1, 4.2f), new(2, 1, 4.2f), false), "the same for one that plays once");
        Same((null, 1f), (PropPace.Time(new(0, 1, 1.2f), new(.2f, 1, 1.2f), true), PropPace.Time(new(.3f, 1, 2), new(1, 1, 2), true)), "a short one has less of a restart");
        Check(PropPace.Time(new(0, 1, 0), new(0, 1, 0), true) == null, "nothing for a clip without a length");
    }

    public static void PropSpeeds()
    {
        static float? Of(float prop, float body, float length = 65) => PropPace.Speed(new(3, prop, length), new(3, body, 65));

        Same((.5f, 2f), (Of(1, .5f), Of(1, 2)), "a prop gets the speed of the body's clip");
        Same((null, null), (Of(1, 1), Of(.5f, .5f)), "which it mostly has");
        Same(1f, Of(.5f, 1), "and gives it back with the body");
        Same((null, null, null), (Of(1, .5f, 5.733f), Of(0, .5f), Of(1, 0)), "not one of another length, one that is over, nor beside a body that is held");
    }

    /// <summary>A prop that wasn't there yet when its motion was to begin.</summary>
    public static void PropLate()
    {
        const long wait = LateProp.Patience;
        var prop = new LateProp();
        Check(!prop.Due(false, 0) && !prop.Due(false, wait * 5), "without a prop, or with one that moves, there is nothing to do");
        Check(!prop.Due(true, wait * 5) && !prop.Due(true, wait * 6 - 1), "one that stands gets a moment");
        Check(prop.Due(true, wait * 6), "then the animation is played again");
        Check(!prop.Due(true, wait * 6 + 16) && !prop.Due(false, wait * 7) && !prop.Due(true, wait * 8) && !prop.Due(true, wait * 20), "only once, also when it stands again");
        prop.Reset();
        Check(!prop.Due(true, wait * 21) && prop.Due(true, wait * 22), "but anew for the next body");
        prop.Reset();
        Check(!prop.Due(true, wait * 30) && !prop.Due(false, wait * 31 - 1) && !prop.Due(true, wait * 31) && prop.Due(true, wait * 32), "the moment counts from when it stood last");
    }

    public static void RealEmote()
    {
        const long settle = ChairSit.StepTime;
        var fromCandy = new StandUp();
        var toggles = new List<Posture>();
        bool Rise(Posture seat) { toggles.Add(seat); return true; }
        Same(StandStep.Wait, fromCandy.Next(Posture.Ground, 0, Rise), "leave Candy's ground pose before starting Hum");
        Same(StandStep.Wait, fromCandy.Next(Posture.Stand, settle - 1, Rise), "the mode can change before the game accepts the dance");
        Same(StandStep.Ready, fromCandy.Next(Posture.Stand, settle, Rise), "choose the standing timeline after the toggle settles");
        Same(StandStep.Ready, new StandUp().Next(Posture.Emote, 0, Rise), "a restart as the other dancing role needs no seat toggle");
        Same(1, toggles.Count, "only toggle the original seat");
        Same(Posture.Ground, toggles[0], "use the ground-sit toggle");

        var missed = new StandUp();
        Same(StandStep.Wait, missed.Next(Posture.Chair, 0, _ => false), "wait out a refused toggle");
        Same(StandStep.Wait, missed.Next(Posture.Chair, settle, Rise), "retry after the cooldown");
        Check(missed.LeavingSeat(settle + 1) && !fromCandy.LeavingSeat(1), "only a furniture exit can move the player's starting spot");
        Check(!missed.LeavingSeat(3 * settle), "a seat exit cannot mask later movement");
        Same(StandStep.UseGround, missed.Next(Posture.Chair, 2 * settle, Rise), "if still seated use the ground copy");
        Same(2, toggles.Count, "never repeat an accepted toggle");
        var refused = new StandUp();
        foreach (var now in new[] { 0L, settle })
            Same(StandStep.Wait, refused.Next(Posture.Doze, now, _ => false), "give a refused request a bounded wait");
        Same(StandStep.UseGround, refused.Next(Posture.Doze, 2 * settle, Rise), "a refused toggle cannot stall the start");

        const long wait = OnceRound.OwnTime;
        var dance = new EmoteStart();
        Check(dance.Due(true, false, 0), "ask for the dance at the start");
        Check(!dance.Due(true, false, wait), "let the real emote arrive");
        Check(dance.Due(true, false, wait + 1), "retry a missing dance before forcing it under AnimLock");
        Check(!dance.Due(true, false, 3 * wait), "fall back if both attempts failed");
        Check(dance.Due(true, false, 10 * wait, redrawn: true), "a redraw of an exhausted chair-backed fallback gets a fresh native request");
        Check(!dance.Due(true, false, 11 * wait) && dance.Due(true, false, 11 * wait + 1), "time undrawn does not consume the next attempt");
        var arrived = new EmoteStart();
        Check(arrived.Due(true, false, 0) && !arrived.Due(true, true, 50) && !arrived.Due(true, false, 2 * wait), "a lead-in counts through a gap between timelines");
        var playing = new EmoteStart();
        Check(!playing.Due(true, true, 0) && !playing.Due(true, false, wait + 1), "leave an existing dance alone");
        var once = new EmoteStart();
        Check(once.Due(false, false, 0) && !once.Due(false, false, wait + 1), "never restart a one-shot");
        Check(!once.Due(false, false, 2 * wait, redrawn: true), "a redraw does not restart a one-shot");
        var redrawn = new EmoteStart();
        Check(!redrawn.Due(true, true, 0, nativeLoop: true), "the game is playing a movable loop");
        Check(!redrawn.Due(true, true, wait, nativeLoop: true, redrawn: true), "a redraw that keeps the loop needs no request");
        Check(redrawn.Due(true, true, 2 * wait, redrawn: true), "recover native movement even when the new body still shows the timeline");
        Check(!redrawn.Due(true, true, 3 * wait) && redrawn.Due(true, false, 3 * wait + 1), "give the recovered body the usual retry");
        Check(!redrawn.Due(true, false, 5 * wait), "fall back after the new body's retry");
    }

    /// <summary>An emote that plays once and stays on at its end, from one round to the next.</summary>
    public static void OnceMore()
    {
        var pace = new ClipPace();
        for (var frame = 1; frame <= 252; frame++)
            pace.Next([(frame / 60f, 1)], frame / 60.0, 0, 4.2f, false);
        Check(pace.Next([(4.2f, 0)], 4.21, 0, 4.2f, false) == null && pace is { Paced: false, Frozen: false, Speed: null }, "at its end it isn't held by anyone");
        Near(.1f, pace.Next([(4.2f, 0), (.3f, 1)], .1, 0, 4.2f, false) ?? -1, 1e-6f, "put on again, it goes by the clock from the first frame, whatever fades out beside it");
        Check(!pace.Paced, "which is Plappy's");
        Check(pace.Next([(2, 0)], 2, 0, 4.2f, false) == null && pace.Frozen, "a stop in the middle is still a hold");

        var climax = new ClipPace();
        climax.Next([(1, 1)], 1, 0, 4.2f, false);
        climax.Next([(4.2f, 0)], 2, 0, 4.2f, false, theirs: true);
        Check(climax.Frozen, "and so is one at the end by Slappy's own word");
    }
}
