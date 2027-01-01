using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

/// <summary>An animation at another speed than its own: the clock, the clips, and what two clients tell each other of it.</summary>
internal static class SpeedScenarios
{
    private const string Hash = "0123456789ABCDEF0123456789ABCDEF01234567";

    private static HostPacket Packet(int people = 2) => new(PairPacket.NewSession(), "Hug", "Hug mod", 0,
        [.. Enumerable.Range(0, people).Select(i => new PacketRole($"uid{i}", $"Role {i}", "emote/hug", Hash, 1000 + i, string.Empty, new Placement(0, 0, i, 0), 0))]) { Can = Can.Speed };

    private static WrittenSpeeds Wrote(float speed)
    {
        var speeds = new WrittenSpeeds();
        speeds.Write(speed, true);
        return speeds;
    }

    public static void Clock()
    {
        const long start = 1_800_000_000_000;
        var pace = Pace.From(start);
        Same(2.5, pace.Seconds(start + 2500), "at its own speed it is the time since the start");
        Same(-1.5, pace.Seconds(start - 1500), "and before it, less than nothing");
        var half = pace.Turn(.5f, start + 4000);
        Same(4.0, half.Seconds(start + 4000), "a change of speed doesn't jump");
        Same(5.0, half.Seconds(start + 6000), "and goes on slower");
        var fast = half.Turn(2, start + 6000);
        Same(5.0, fast.Seconds(start + 6000), "nor does the next");
        Same(11.0, fast.Seconds(start + 9000), "which goes on faster");
        Same(17.0, fast.Turn(1, start + 9000).Seconds(start + 15_000), "back at its own speed, from where it is");
        var skipped = fast.SkipTo(1.25, start + 9000);
        Same((1.25, 3.25), (skipped.Seconds(start + 9000), skipped.Seconds(start + 10_000)), "moved to a time, at the speed it had");
        Same(-1.0, pace.SkipTo(-2, start).Seconds(start + 1000), "also to one before the start");

        // A slider dragged from one end to the other, a step a frame.
        var (dragged, last, sum) = (pace, 0.0, 0.0);
        for (var frame = 1; frame <= 600; frame++)
        {
            var now = start + frame * 16;
            sum += dragged.Rate * .016;
            dragged = dragged.Turn(Pace.Fit(.25f + frame * 1.75f / 600), now);
            Check(dragged.Seconds(now) > last, $"always onwards, at step {frame}");
            last = dragged.Seconds(now);
        }
        Check(Math.Abs(sum - last) < 1e-6, $"many changes in a row add up: {last} and {sum}");
        Same((.25f, 2f, 1.2346f), (Pace.Fit(0), Pace.Fit(9), Pace.Fit(1.234567f)), "held to the limits, in the digits that are told");
        Check(Math.Abs(pace.Turn(.3333f, start).Seconds(start + 40_000_000) - .3333 * 40_000) < .01, "exact also after hours");
    }

    /// <summary>
    /// A 4 s loop as the game plays it: <paramref name="Plappy"/>'s part each frame, then someone who captures the clip's speed, plays it a
    /// factor faster and puts it back, as Slappy does.
    /// </summary>
    private sealed class Clip
    {
        public readonly ClipPace Pace = new();
        public float Time, Speed = 1;
        private float? own;

        /// <summary>One frame; whether Plappy left it alone.</summary>
        public bool Frame(double elapsed, float rate, float factor = 1, ClipPace? clock = null, float lead = 0)
        {
            Time = (Time + Speed / 60) % 4;
            var target = Pace.Next([(Time, Speed)], elapsed, lead, 4, true, clock, rate);
            if (Pace.Speed is { } speed)
                Speed = speed;
            if (target is { } to)
                Time = to;
            if (factor != 1)
                Speed = (own ??= Speed) * factor;
            else if (own is { } before)
                (Speed, own) = (before, null);
            return target == null && Pace.Speed == null;
        }
    }

    public static void Rates()
    {
        foreach (var rate in new[] { .25f, .5f, 1.5f, 2f })
        {
            var pace = new ClipPace();
            Near(1.5f, pace.Next([(1, 1)], 1.5, 0, 4, true, null, rate) ?? -1, 1e-5f, $"{rate}x: one the game has just made is Plappy's");
            Check(pace is { Paced: false } && pace.Speed == rate && pace.Written.Last == rate, $"{rate}x: and gets the speed");
            Near(2.5f, pace.Next([(2.4f, rate)], 2.5, 0, 4, true, null, rate) ?? -1, 1e-5f, $"{rate}x: at the speed it goes by the clock");
            Near(2.5f, new ClipPace().Next([(2.4f, rate)], 2.5, 0, 4, true, null, rate) ?? -1, 1e-5f, $"{rate}x: also one that is there already");
            Near(2.6f, pace.Next([(2.5f, rate), (0, 1)], 2.6, 0, 4, true, null, rate) ?? -1, 1e-5f, $"{rate}x: and one that fades into a new one");
            Near(2.7f, pace.Next([(2.6f, rate)], 2.7, 0, 4, true, null, 1.25f) ?? -1, 1e-5f, $"{rate}x: the speed written last is still Plappy's after a change");
            Check(pace.Speed == 1.25f, $"{rate}x: which it then gets");
            Check(pace.Next([(2.7f, 3)], 2.8, 0, 4, true, null, 1.25f) == null && pace is { Paced: true, Frozen: false, Speed: null, Written.Last: 1.25f }, $"{rate}x: any other is left alone, time and speed");
            Check(pace.Next([(3, 0)], 3, 0, 4, true, null, 1.25f) == null && pace is { Paced: true, Frozen: true, Speed: null }, $"{rate}x: and one that is held");
            Near(3.4f, pace.Next([(3.4f, 1.25f)], 3.1, 0, 4, true, null, 1.25f) ?? -1, 1e-5f, $"{rate}x: afterwards it goes on from where it is");
            Check(pace is { Paced: false, Speed: 1.25f }, $"{rate}x: at the animation's speed");
        }

        var late = new ClipPace();
        Check(late.Next([(0, 0)], 3, 0, 4, true, null, .5f) == null && late is { Paced: false, Frozen: false, Speed: null }, "one without a speed yet isn't taken for a hold, nor touched");
        Check(new ClipPace(Wrote(.5f)).Next([(1, .5f)], 1, 0, 4, true, null, 2) != null, "a speed known from before is Plappy's");
        var forgotten = new ClipPace(Wrote(.5f));
        forgotten.Written.Clear();
        Check(forgotten.Next([(1, .5f)], 1, 0, 4, true, null, 2) == null, "but not once someone else has the place");
        Check(new ClipPace().Next([(1, float.NaN)], 1, 0, 4, true, null, 2) == null, "no number is nobody's");

        // Joining in with one that goes at Slappy's speed.
        var (stayed, back) = (new ClipPace(), new ClipPace());
        stayed.Next([(1, 1)], 1, 0, 4, true, null, .5f);
        back.Join(stayed);
        Check(back.Next([(0, 1.5f)], 1.5, 0, 4, true, null, .5f) != null && back.Speed == null, "whoever joins in is moved, but keeps a speed that is someone else's");
        back.Join(stayed);
        Check(back.Next([(0, 1)], 1.6, 0, 4, true, null, .5f) != null && back.Speed == .5f, "and gets the animation's when it isn't");
    }

    /// <summary>The game puts a clip on anew in the middle of the animation: from its beginning, without a speed for a frame.</summary>
    public static void Anew()
    {
        foreach (var rate in new[] { 1f, 1.5f, 2f, .5f })
            foreach (var loops in new[] { true, false })
                foreach (var fades in new[] { true, false })
                {
                    var name = $"{rate}x, {(loops ? "a loop" : "played once")}{(fades ? ", fading over" : "")}";
                    var pace = new ClipPace();
                    var (time, speed) = (0f, 1f);
                    for (var frame = 1; frame <= 90; frame++)
                    {
                        var elapsed = frame / 60.0 * rate;
                        time += speed / 60;
                        List<(float Time, float Speed)> playing = [(time, speed)];
                        if (frame == 60)
                        {
                            playing = fades ? [(time, speed), (0, 0)] : [(0, 0)];
                            (time, speed) = (0, 1);
                        }
                        var target = pace.Next(playing, elapsed, 0, 4, loops, null, rate);
                        Check(pace is { Paced: false, Frozen: false }, $"{name}: nobody's hold, at frame {frame}");
                        time = target ?? time;
                        speed = pace.Speed ?? speed;
                        if (frame != 60)
                            Near((float)elapsed, time, Phase.Tolerance, $"{name}: by the clock at frame {frame}");
                    }
                    Same(rate, speed, $"{name}: at the animation's speed");
                }
        var held = new ClipPace();
        held.Next([(1, 1)], 1, 0, 4, true);
        held.Next([(2, 0)], 2, 0, 4, true);
        Check(held.Next([(0, 0)], 3, 0, 4, true) == null && held.Frozen, "drawn again while someone holds it, it is still held");
    }

    /// <summary>An emote that plays once can't go slower than the game does: that is through with it after its own time.</summary>
    public static void PlaysOnce()
    {
        var packet = Packet();
        var host = PairSession.Invite(packet, 0);
        host.Slowest = 1;
        var answer = new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = Can.All };
        host.Receive("uid1", answer, 0, 10);
        host.Tick(true, 1000);
        host.Turn(.5f, 5000);
        Check(host.Pace == Pace.From(host.StartAt) && host.Packet.Pace == null, "the host can't slow it down");
        host.Turn(1.5f, 6000);
        host.Turn(.5f, 7000);
        Check(host.Pace.Rate == 1 && host.Pace.Since == 7000, "only back to its own speed");
        host.Turn(1.5f, 8000);
        host.Receive("uid1", answer with { Ask = (.25f, 1) }, 0, 9000);
        Check(host.Pace == host.Packet.Pace && host.Pace is { Rate: 1, Since: 9000 }, "nor can someone who joined, who is told what it goes at");
        host.Receive("uid1", answer with { Ask = (1.25f, 2) }, 0, 10_000);
        Same(1.25f, host.Pace.Rate, "faster is fine");
        var joiner = PairSession.Join(packet, "uid0", "uid1", 0)!;
        joiner.Slowest = 1;
        joiner.Receive("uid0", packet with { Start = 1000 }, 0, 10);
        joiner.Turn(.5f, 2000);
        Check(joiner.Ask == null, "and nobody asks for less");
    }

    public static void Together()
    {
        // Two clips half a second apart at changing speeds, on a clock that changes with them. From 6 to 10 s someone else has them.
        foreach (var factor in new[] { 1f, 1.5f, 3f })
        {
            Clip[] clips = [new(), new() { Time = .5f }];
            var pace = Pace.From(0);
            var jump = 0f;
            for (var frame = 1; frame <= 960; frame++)
            {
                var now = frame * 1000L / 60;
                var rate = now switch { <= 2000 => 1, <= 4000 => .5f, <= 8000 => 1.75f, <= 12_000 => .8f, _ => 1 };
                if (rate != pace.Rate)
                    pace = pace.Turn(rate, now);
                var theirs = now is > 6000 and <= 10_000 ? factor : 1;
                for (var i = 0; i < 2; i++)
                {
                    var before = clips[i].Time + clips[i].Speed / 60;
                    var other = clips[1 - i].Pace;
                    var left = clips[i].Frame(pace.Seconds(now), rate, theirs, other.Paced ? null : other, i * .5f);
                    jump = Math.Max(jump, Math.Abs(Phase.Error(before % 4, clips[i].Time, 4, true)));
                    // A frame each to notice, before and after.
                    if (now is > 6050 and <= 10_000 && factor != 1)
                        Check(left && clips[i].Pace.Paced, $"{factor}x on top: left alone at {now} ms");
                    else if (now is <= 6000 or > 10_100)
                        Check(!left && clips[i].Speed == rate, $"{factor}x on top: at {rate} at {now} ms, got {clips[i].Speed}");
                }
                Near(.5f, Phase.Error(clips[0].Time, clips[1].Time, 4, true), .03f, $"{factor}x on top: in step at {now} ms");
            }
            Check(jump < .04f, $"{factor}x on top: no jump at any change ({jump} s)");
        }

        // The slider goes past the speed someone else plays it at (0.8 x 1.5): they still put back 0.8, and that is Plappy's.
        var clip = new Clip();
        for (var frame = 1; frame <= 10; frame++)
            clip.Frame(clip.Time, .8f);
        for (var step = 80; step <= 160; step++)
        {
            clip.Frame(clip.Time, step / 100f, 1.5f);
            Check(step < 82 || clip.Pace.Paced && Math.Abs(clip.Speed - 1.2f) < 1e-4f, $"still theirs with the slider at {step}%");
        }
        clip.Frame(clip.Time, 1.6f);
        clip.Frame(clip.Time, 1.6f);
        Check(clip is { Speed: 1.6f, Pace.Paced: false }, $"let go, it gets the speed that was set meanwhile, got {clip.Speed}");

        // Faded out while someone else has it: they may still put the speed from before back.
        var hidden = new ClipPace(Wrote(.5f));
        hidden.Next([(1, 1.5f)], 1, 0, 4, true, null, .5f);
        hidden.Next([], 1.1, 0, 4, true, null, 2);
        Check(hidden is { Speed: null, Written.Last: .5f } && hidden.Next([(1.2f, .5f)], 1.2, 0, 4, true, null, 2) != null, "out of sight nothing is forgotten");
    }

    /// <summary>Plappy's speed times someone else's comes to 1 or to another speed of Plappy's, and the user changes Plappy's meanwhile.</summary>
    public static void Coincidences()
    {
        // Each step: until which frame, Plappy's rate, and someone else's factor from the frame.
        static (Clip Clip, Func<int, bool> Goes) Play(params (int Until, Func<int, float> Rate, Func<int, float> Factor)[] steps)
        {
            var (clip, pace, frame) = (new Clip(), Pace.From(0), 0);
            foreach (var (until, rate, factor) in steps)
                while (frame < until)
                    One(rate(frame), factor(frame));
            // Whether it is Plappy's a few frames later, at this speed (in percent), and stays in time for two seconds.
            return (clip, percent =>
            {
                var rate = percent / 100f;
                for (var i = 0; i < 3; i++)
                    One(rate, 1);
                var from = Ahead();
                for (var i = 0; i < 120; i++)
                    if (One(rate, 1) || clip.Speed != rate || clip.Pace.Paced || Math.Abs(Phase.Error(from, Ahead(), 4, true)) > Phase.Tolerance)
                        return false;
                return true;
            });

            float Ahead() => (float)((clip.Time - pace.Seconds(Now()) % 4 + 4) % 4);
            long Now() => frame * 1000L / 60;
            bool One(float rate, float factor)
            {
                frame++;
                if (rate != pace.Rate)
                    pace = pace.Turn(rate, Now());
                return clip.Frame(pace.Seconds(Now()), rate, factor);
            }
        }

        static Func<int, float> At(float value) => _ => value;
        // From one value to another between two frames, in whole hundredths as a slider goes.
        static Func<int, float> Slide(float from, float to, int first, int last) => frame => MathF.Round(from + (to - from) * Math.Clamp((frame - first) / (float)(last - first), 0, 1), 2);

        Check(Play((60, At(.5f), At(1)), (120, At(.5f), At(2)), (180, At(.8f), At(2))).Goes(80), "0.5 at 200%, then 0.8, then back to 100%");
        Check(Play((60, At(.5f), At(1)), (120, At(.5f), At(2)), (180, At(1), At(2)), (240, At(.8f), At(2))).Goes(80), "the same by way of 1");
        Check(Play((60, At(.5f), At(1)), (120, At(.5f), At(2)), (180, At(1), At(2))).Goes(100), "or to stay at 1");
        Check(Play((60, At(.5f), At(1)), (120, At(.5f), At(2)), (240, Slide(.5f, 1.6f, 120, 240), At(2))).Goes(160), "with the slider dragged there");
        Check(Play((60, At(.5f), At(1)), (120, At(.5f), At(1.5f)), (180, At(.8f), At(1.5f)), (380, At(.8f), Slide(1.5f, 2.5f, 180, 380))).Goes(80), "past 1 while theirs is dragged");
        Check(Play((60, At(.7f), At(1)), (160, At(.7f), Slide(1, 1.85f, 60, 160)), (260, At(.7f), Slide(1.85f, 1, 160, 260))).Goes(70), "a ramp up and down");
        Check(Play((60, At(.7f), At(1)), (110, At(.7f), Slide(1, 1.85f, 60, 160)), (160, At(.9f), Slide(1, 1.85f, 60, 160)), (260, At(.9f), Slide(1.85f, 1, 160, 260))).Goes(90),
            "with another speed set before it passes 1");
        Check(Play((60, At(.7f), At(1)), (160, At(.7f), Slide(1, 1.85f, 60, 160)), (260, At(1.2f), Slide(1.85f, 1, 160, 260))).Goes(120), "or on the way down");

        // Speeds that were set and left before anyone else came hide nothing.
        var (left, goes) = Play((60, At(.5f), At(1)), (120, At(.75f), At(1)), (180, At(.5f), At(1)), (240, At(.5f), At(1.5f)));
        Check(left.Pace.Paced && Math.Abs(left.Speed - .75f) < 1e-4f, "0.5 at 150% is theirs, though 0.75 was Plappy's once");
        Check(goes(50), "and Plappy's again afterwards");
    }

    /// <summary>A clip that plays on after Plappy: a speed of Plappy's that comes back is taken off, someone else's isn't.</summary>
    public static void PutBack()
    {
        // At 0.5 with 200% on top, so at 1, and then set to 0.8: 0.5 is the one that comes back.
        var speeds = Wrote(.5f);
        speeds.Write(.5f, true);
        speeds.Write(.8f, false);
        var back = new SpeedBack(speeds);
        Check(speeds.Any && !back.Due(1) && !back.Due(1), "at 1 there is nothing to do");
        Check(back.Due(.5f), "but it is still looked at, and 0.5 comes back");
        Check(!back.Due(1) && back.Due(.5f), "as often as it does");
        Check(new SpeedBack(speeds).Due(.8f), "the one written last too");
        var theirs = new SpeedBack(speeds);
        Check(!theirs.Due(1.5f) && !theirs.Due(0) && theirs.Due(.5f), "someone else's is left alone until they let go");
        theirs = new SpeedBack(speeds);
        Check(theirs.Due(.8f) && !theirs.Due(.8f) && !theirs.Due(.8f), "one that is written every frame is theirs");
        Check(theirs.Due(.5f) && !theirs.Due(1), "until another comes back");
        speeds.Clear();
        Check(!speeds.Any && !new SpeedBack(speeds).Due(.5f), "nothing once it is cleared");
        Check(!new WrittenSpeeds().Any && !Wrote(1).Any, "nothing to take off at 1");

        // Four besides the last.
        speeds = new WrittenSpeeds();
        foreach (var speed in new[] { .3f, .4f, .5f, .6f, .7f, .8f })
        {
            speeds.Write(speed, false);
            speeds.Write(speed, true);
        }
        Check(!speeds.Has(.3f) && new[] { .4f, .5f, .6f, .7f, .8f }.All(speeds.Has), "the last few are known");
    }

    /// <summary>
    /// The same loop with a Slappy that is told the animation's speed: it writes that times its own, puts it back as it lets go, and says while
    /// it has the clip, as of its last frame. Its part comes after Plappy's, and goes by what it was told in that frame.
    /// </summary>
    private sealed class ToldClip
    {
        public readonly ClipPace Pace = new();
        public float Time, Speed = 1;
        public bool Paced { get; private set; }
        // Drawn again: at its very beginning and without a speed for a frame.
        private bool anew;

        public void Redraw() => (Time, Speed, anew) = (0, 0, true);

        /// <summary>One frame; whether Plappy left it alone. A <paramref name="factor"/> of null: Slappy has no part in it, at 100 %. 0: it holds the clip and moves it.</summary>
        public bool Frame(double elapsed, float rate, float? factor = null, ClipPace? clock = null, float lead = 0)
        {
            Time = (Time + Speed / 60) % 4;
            var target = Pace.Next([(Time, Speed)], elapsed, lead, 4, true, clock, rate, Paced);
            var left = target == null && Pace.Speed == null;
            Time = target ?? Time;
            Speed = Pace.Speed ?? Speed;
            if (anew)
                (Speed, anew) = (1, false);
            if (factor is { } theirs)
                (Speed, Paced) = (rate * theirs, true);
            else if (Paced)
                (Speed, Paced) = (rate, false);
            if (factor == 0)
                Time = (Time + .5f / 60) % 4;
            return left;
        }
    }

    /// <summary>Two of them, half a second apart, at the speeds of each step; at the end both are Plappy's, at the speed they should have and in step.</summary>
    private static void PlayTold(string name, params (int Until, float Rate, Func<int, float?> Factor)[] steps) => PlayTold(name, 0, steps);

    private static void PlayTold(string name, int redraw, params (int Until, float Rate, Func<int, float?> Factor)[] steps)
    {
        ToldClip[] clips = [new(), new() { Time = .5f }];
        var (pace, frame) = (Pace.From(0), 0);
        foreach (var (until, rate, factor) in steps)
            while (frame < until)
            {
                var asked = factor(frame);
                One(rate, asked);
                for (var i = 0; i < 2; i++)
                    if (clips[i].Paced)
                        Near(rate * asked!.Value, clips[i].Speed, 1e-5f, $"{name}: Slappy's on top of {rate} at frame {frame}");
            }
        var last = steps[^1].Rate;
        for (var i = 0; i < 3; i++)
            One(last, null);
        for (var i = 0; i < 120; i++)
        {
            One(last, null);
            Check(clips.All(clip => clip.Speed == last && !clip.Pace.Paced), $"{name}: Plappy's again, at {last}, got {clips[0].Speed} and {clips[1].Speed}");
            Near(.5f, Phase.Error(clips[0].Time, clips[1].Time, 4, true), .03f, $"{name}: in step");
        }

        void One(float rate, float? factor)
        {
            var now = ++frame * 1000L / 60;
            if (rate != pace.Rate)
                pace = pace.Turn(rate, now);
            if (frame == redraw)
            {
                clips[1].Redraw();
                clips[1].Pace.Join(clips[0].Pace);
            }
            for (var i = 0; i < 2; i++)
            {
                var (had, other) = (clips[i].Paced, clips[1 - i].Pace);
                var left = clips[i].Frame(pace.Seconds(now), rate, factor, other.Paced || other.Joins ? null : other, i * .5f);
                // But for joining in after a redraw.
                if (had && (redraw == 0 || frame < redraw || frame > redraw + 1))
                    Check(left && clips[i].Pace.Paced, $"{name}: left alone while it is Slappy's, at frame {frame}");
            }
        }
    }

    private static Func<int, float?> None => _ => null;

    private static Func<int, float?> By(float factor) => _ => factor;

    public static void Told()
    {
        PlayTold("0.5 at 100, 200 and 100 %", (60, .5f, None), (180, .5f, By(2)), (240, .5f, None));
        PlayTold("0.5 to 0.8 at 200 %", (60, .5f, None), (120, .5f, By(2)), (180, .8f, By(2)), (240, .8f, None));
        PlayTold("0.5 to 0.8 in the frame it lets go", (60, .5f, None), (120, .5f, By(2)), (121, .5f, None), (240, .8f, None));
        PlayTold("0.5 to 0.8 a frame before", (60, .5f, None), (120, .5f, By(2)), (121, .8f, By(2)), (240, .8f, None));
        PlayTold("2 at 50 %", (60, 2, None), (180, 2, By(.5f)), (240, 2, None));
        PlayTold("at 200 % from the first frame", (60, 1, By(2)), (120, .5f, By(2)), (180, .5f, None));
        PlayTold("1 all along", (60, 1, None), (180, 1, By(3)), (240, 1, None));
        // Dragged while Slappy has it, and let go at any point of that.
        foreach (var end in new[] { 130, 157, 200 })
            PlayTold($"a slider dragged, let go at frame {end}",
                [(60, .5f, None), (120, .5f, By(2)), .. Enumerable.Range(121, 80).Select(frame => (frame, MathF.Round(.5f + (frame - 120) / 100f, 2), frame <= end ? By(2) : None)), (260, 1.3f, None)]);

        // Without its word, a speed that happens to be Plappy's passes for Plappy's; with it, not.
        var pace = new ClipPace();
        pace.Next([(1, 1)], 1, 0, 4, true, null, .5f);
        Check(pace.Next([(1.5f, 1)], 1.5, 0, 4, true, null, .5f, true) == null && pace is { Paced: true, Speed: null }, "0.5 at 200 % comes to 1, and is Slappy's");
        Check(pace.Next([(2, 1.5f)], 2, 0, 4, true, null, .5f) == null && pace.Paced, "when it says no, another speed is still someone else's");
        Check(pace.Next([(2, .5f)], 2, 0, 4, true, null, .5f) != null && pace is { Paced: false, Speed: .5f }, "until it is Plappy's");
        var hidden = new ClipPace();
        hidden.Next([(1, 1)], 1, 0, 4, true, null, .5f);
        Check(hidden.Next([], 1.1, 0, 4, true, null, .5f, true) != null && hidden.Speed == null, "out of sight it gets no speed either");
    }

    public static void ToldRedrawn()
    {
        foreach (var rate in new[] { .5f, 1f, 1.5f })
        {
            PlayTold($"drawn again with {rate} at 200 %", 120, (60, rate, None), (180, rate, By(2)), (240, rate, None));
            PlayTold($"drawn again with {rate} at 200 %, then 0.8", 120, (60, rate, None), (180, rate, By(2)), (210, .8f, By(2)), (270, .8f, None));
            PlayTold($"drawn again with {rate} at 100 %", 120, (180, rate, None));
        }
    }

    /// <summary>Slappy's climax: faster and faster, held, and back, with the speed changed in each part of it.</summary>
    public static void ToldClimax()
    {
        static float? Ramp(int frame) => frame <= 60 ? null : frame <= 180 ? 1 + .85f * (frame - 60) / 120 : frame <= 260 ? 0 : frame <= 320 ? .75f + .25f * (frame - 260) / 60 : null;
        foreach (var change in new[] { 100, 180, 181, 220, 260, 290, 319, 320, 321 })
            PlayTold($"a climax with 0.5 to 0.8 at frame {change}", (change, .5f, Ramp), (380, .8f, Ramp));
        PlayTold("a climax at one speed", (380, 1.5f, Ramp));

        // Slappy holds both at the same time, then writes speed alone. With a custom DPS speed, Paced never goes false.
        foreach (var lead in new[] { 0f, .5f, -.5f })
        {
            ClipPace[] group = [new(), new(), new()];
            float? Step(int role, uint frame, float time, float speed, bool theirs = true, ClipPace? clock = null) =>
                group[role].Next(frame, [(role + 1, time, speed)], frame / 60.0, role == 1 ? lead : 0, 4, true, clock, 1, theirs, group);

            foreach (var i in new[] { 0, 1 })
            {
                Check(Step(i, 1, 2, 1.5f) == null, "DPS speed alone leaves the clip alone");
                Check(Step(i, 2, 3.8f, 0) == null && group[i].Frozen, "Slappy has the frame");
                Check(Step(i, 3, 3.85f, 0) == null, "Slappy can move both to the same time");
            }
            Check(Step(0, 4, 3.9f, .75f) == null, "the first keeps playing from where Slappy left it");
            Check(Step(2, 4, 1, 1.5f) == null, "a third clip at DPS speed outside the hold stays independent");
            var expected = Phase.Target(3.9, lead, 4, true);
            Near(expected, Step(1, 4, lead == 0 ? 3.5f : 3.9f, .75f) ?? -1, 1e-5f, "the other recovers its lead across the loop");
            Check(group.Take(2).All(one => one is { Paced: true, Frozen: false, Speed: null }), "Slappy still sets both speeds");

            // Another hold, one comes back a frame later. A stale clock must never move either clip.
            Check(Step(0, 5, 1, 0) == null && Step(1, 5, 1, 0) == null, "the next hold is untouched");
            Check(Step(1, 6, 1.1f, 1.5f) == null && Step(0, 6, 1.1f, 0) == null, "one is still held");
            Check(Step(1, 7, 1.2f, 1.5f) == null, "the other can lead this time");
            Near(1.2f - lead, Step(0, 7, 1.1f, 1.5f) ?? -1, 1e-5f, "follows this frame with the other role first");
            Near(1.3f, Step(1, 8, 1.3f, 1, false) ?? -1, 1e-5f, "no jump when Slappy gives up speed");
            Near(1.3f - lead, Step(0, 8, 1, 1, false, group[1]) ?? -1, 1e-5f, "still in step on Plappy's clock");
            Check(Step(0, 9, 2, 1.5f) == null && Step(1, 9, 2, 1.5f) == null, "a later DPS has no hold to recover from");

            group[1].Join(group[0]);
            Check(Step(1, 10, 2, 0) == null && group[1].Frozen, "a redraw waits for the hold to end");
            Step(0, 11, 2.2f, .75f);
            Near(2.2f + lead, Step(1, 11, 0, .75f) ?? -1, 1e-5f, "rejoins after the hold");
            Check(group[1] is { Frozen: false, Paced: true, Joins: false, Speed: null }, "moving again at Slappy's speed");
        }
    }

    public static void Packets()
    {
        var plain = Packet() with { Can = Can.None };
        var text = PairPacket.Write(plain);
        Check(!text.Contains("\"c\"") && !text.Contains("\"p\"") && PairPacket.Read(text) is HostPacket { Can: Can.None, Pace: null }, "a host packet without them reads as before");
        var sent = Packet() with { Start = 1_800_000_000_123, Pace = new Pace(12.3456, .8333f, 1_800_000_012_345) };
        Check(PairPacket.Read(PairPacket.Write(sent)) is HostPacket { Can: Can.Speed } read && read.Pace == sent.Pace, "the host's clock comes back whole");
        Same(Pace.Fit(1.23456f), (PairPacket.Read(PairPacket.Write(sent with { Pace = new Pace(0, Pace.Fit(1.23456f), 1) })) as HostPacket)?.Pace?.Rate, "a speed is the very same on both sides");
        Check(PairPacket.Read(PairPacket.Write(sent with { Can = (Can)5 })) is HostPacket newer && newer.Can.HasFlag(Can.Speed), "a newer one can do more");
        Check(PairPacket.Read(PairPacket.Write(sent with { Can = (Can)4 })) is HostPacket other && !other.Can.HasFlag(Can.Speed), "which needn't be this");

        var join = new JoinPacket(sent.Session, JoinStage.Ready, "");
        Check(PairPacket.Read(PairPacket.Write(join)) is JoinPacket { Can: Can.None, Ask: null }, "an answer without them reads as before");
        var asks = join with { Can = Can.Speed, Ask = (1.25f, 3) };
        Same(asks, PairPacket.Read(PairPacket.Write(asks)) as JoinPacket, "one that asks for a speed comes back whole");

        foreach (var (rate, name) in new[] { (.2f, "too slow"), (2.1f, "too fast"), (0f, "none"), (-1f, "backwards") })
        {
            Check(PairPacket.Read(PairPacket.Write(sent with { Pace = new Pace(1, rate, 1) })) == null, $"refused from the host: {name}");
            Check(PairPacket.Read(PairPacket.Write(join with { Ask = (rate, 1) })) == null, $"refused as a wish: {name}");
        }
        var (hosts, wishes) = (PairPacket.Write(sent), PairPacket.Write(asks));
        const string clock = "\"p\":[0.8333,1800000012345,12.3456]", wish = "\"p\":[1.25,3]";
        Check(hosts.Contains(clock) && wishes.Contains(wish), "they are told as agreed");
        foreach (var (bad, name) in new[]
        {
            (hosts.Replace(clock, "\"p\":[1e999,1,1]"), "a speed without end"), (hosts.Replace(clock, "\"p\":[1,1,1e999]"), "a time without end"), (hosts.Replace(clock, "\"p\":[1,1,2e7]"), "months in"),
            (hosts.Replace(clock, "\"p\":[1,1]"), "half a clock"), (hosts.Replace(clock, "\"p\":[\"x\",1,1]"), "a word"), (hosts.Replace(clock, "\"p\":[1,1.5,1]"), "half a millisecond"),
            (hosts.Replace(clock, "\"p\":7"), "no list"), (hosts.Replace("\"c\":1", "\"c\":\"x\""), "a word for what it can do"),
            (wishes.Replace(wish, "\"p\":[1e999,1]"), "a wish without end"), (wishes.Replace(wish, "\"p\":[1]"), "one without a number"), (wishes.Replace(wish, "\"p\":[1,1,1]"), "one with too much"),
        })
            Check(PairPacket.Read(bad) == null, $"refused: {name}");
    }

    public static void Named()
    {
        HeldActor[] people = [new(0, true, false, true), new(12, true, true, false), new(14, true, true, true), new(16, true, false, false), new(18, false, false, true), new(-1, true, false, true), new(20, true, false, true)];
        var kept = HeldActor.Kept(people, []);
        Same("0, 20", string.Join(", ", kept), "nobody in another emote, on the way back from one, in the lead-in, without their files yet, or not here");
        Check(ReferenceEquals(kept, HeldActor.Kept(people, kept)), "the same list while they are the same");
        Same("0", string.Join(", ", HeldActor.Kept(people[..^1], kept)), "another as soon as one is gone");
        Same(0, HeldActor.Kept([], kept).Length, "nobody at all");
    }

    /// <summary>Slappy's DPS speed as its frames have it, after Plappy's tick in each: back to 1 when the first DPS begins and the last one ends.</summary>
    private sealed class Carrying
    {
        private bool was;
        public readonly SpeedCarry Carry = new();
        public long Now = 1000;
        public float Speed = 1;
        public bool Running;
        public int Sets;

        public void Run(long time)
        {
            for (var end = Now + time; Now < end; Now += 16)
            {
                if (Carry.Asks(Now) && Carry.Next(Running, Speed, Now) is { } speed)
                {
                    Speed = speed;
                    Sets++;
                }
                if (Running != was)
                    (was, Speed) = (Running, 1);
            }
        }

        /// <summary>One plays with a DPS, whose speed the user sets.</summary>
        public static Carrying Play(float speed)
        {
            var on = new Carrying { Running = true };
            on.Run(3000);
            Same(0, on.Sets, "nothing to take along");
            on.Speed = speed;
            on.Run(3000);
            return on;
        }

        public void End(bool follows)
        {
            Carry.End(Speed, follows, Now);
            Running = false;
        }

        /// <summary>The next one begins, and its DPS after a while; null for none.</summary>
        public void Begin(long? dps)
        {
            Carry.Begin(Now);
            Run(dps ?? 3000);
            Running = dps != null;
            Run(5000);
        }
    }

    public static void Carried()
    {
        var on = Carrying.Play(2);
        on.End(true);
        on.Begin(700);
        Same((2f, 1), (on.Speed, on.Sets), "taken along, once, and Slappy leaves it");
        on.End(true);
        on.Begin(16);
        Same((2f, 2), (on.Speed, on.Sets), "and on to the one after it, also right away");
        on.Speed = 1;
        on.Run(20_000);
        Same((1f, 2), (on.Speed, on.Sets), "the user's 100 % after that stays");
        on.End(true);
        on.Begin(700);
        Same((1f, 2), (on.Speed, on.Sets), "and is nothing to take along");

        on = Carrying.Play(.5f);
        on.End(true);
        on.Run(2000);
        on.Carry.Begin(on.Now);
        on.End(true);
        on.Begin(700);
        Same((.5f, 1), (on.Speed, on.Sets), "past one that was replaced before it played");

        on = Carrying.Play(2);
        on.End(true);
        on.Begin(null);
        on.End(true);
        on.Begin(700);
        Same((2f, 1), (on.Speed, on.Sets), "or that had no DPS");

        // Ended and begun again on the way, as when a partner's yes is lost for a moment.
        on = Carrying.Play(2);
        on.End(true);
        on.Carry.Begin(on.Now);
        for (var i = 0; i < 3; i++)
        {
            on.Running = true;
            on.Run(300);
            on.Running = false;
            on.Run(300);
        }
        Same(0, on.Sets, "not before one has run for a moment");
        on.Running = true;
        on.Run(5000);
        Same((2f, 1), (on.Speed, on.Sets), "then once");
    }

    public static void NotCarried()
    {
        var on = Carrying.Play(2);
        on.End(false);
        on.Begin(700);
        Same((1f, 0), (on.Speed, on.Sets), "stopped, or with nothing after it");

        on = Carrying.Play(2);
        on.End(true);
        on.Run(500);
        on.Carry.Forget();
        on.Begin(700);
        Same((1f, 0), (on.Speed, on.Sets), "stopped between the two");

        on = Carrying.Play(2);
        on.End(true);
        on.Run(40_000);
        on.Begin(700);
        Same((1f, 0), (on.Speed, on.Sets), "nothing followed: one the user starts much later is another matter");

        // The partner's, or the user's own hand.
        on = Carrying.Play(2);
        on.End(true);
        on.Carry.Begin(on.Now);
        on.Run(700);
        on.Running = true;
        on.Run(200);
        on.Speed = 1.5f;
        on.Run(5000);
        on.Speed = 1;
        on.Run(5000);
        Same((1f, 0), (on.Speed, on.Sets), "set by someone else first, it is theirs from then on");

        // A DPS the user posed goes on over the switch, and its speed with it.
        on = Carrying.Play(2);
        on.Carry.End(on.Speed, true, on.Now);
        on.Carry.Begin(on.Now);
        on.Run(5000);
        Same((2f, 0), (on.Speed, on.Sets), "nothing to set when it never went back");
    }

    public static void Between()
    {
        var packet = Packet(3);
        var host = PairSession.Invite(packet, 0);
        var joiner = PairSession.Join(host.Packet, "uid0", "uid1", 0)!;
        JoinPacket Answer(JoinStage stage = JoinStage.Ready) => new(packet.Session, stage, "") { Can = Can.Speed, Ask = joiner.Ask };
        Same("uid1", host.Without(Can.Speed), "nobody has said yet what they can do");
        Same("uid0", joiner.Without(Can.Speed), "so the host tells nobody that everyone can");

        joiner.Turn(.5f, 5);
        Check(joiner.Ask == null, "nothing to ask before it plays");
        host.Receive("uid1", Answer(), 0, 10);
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Ready, ""), 0, 10);
        Same("uid2", host.Without(Can.Speed), "the third is too old");
        Same(Can.None, host.Packet.Can, "which the host tells");
        host.Tick(true, 1000);
        // The joiner's clock is 50 s ahead, and a packet takes 100 ms.
        long There(long now) => now + 50_100;
        void Tell(long now) => joiner.Receive("uid0", (HostPacket)PairPacket.Read(PairPacket.Write(host.Packet))!, 50_100, There(now));
        Tell(1000);
        var start = host.StartAt;
        Check(host.Pace == Pace.From(start) && joiner.Pace == Pace.From(joiner.StartAt) && host.Packet.Pace == null, "it begins at its own speed, and nothing is told of it");

        Same("uid0", joiner.Without(Can.Speed), "someone who joined hears of it");
        joiner.Turn(.5f, There(5000));
        Same((.5f, 1), joiner.Ask, "someone who joined asks");
        Same(1f, joiner.Pace.Rate, "and goes on as before until the answer");
        host.Receive("uid1", Answer(), 0, 5200);
        Same(1f, host.Pace.Rate, "with someone too old in it, the host doesn't take it on");
        host.Receive("uid2", new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = Can.Speed }, 0, 5300);
        host.Receive("uid1", Answer(), 0, 5400);
        Same(1f, host.Pace.Rate, "nor later, when it comes again");
        Tell(5400);
        Check(host.Without(Can.Speed) == null && joiner.Without(Can.Speed) == null, "once everyone can, everyone knows, also while it plays");
        joiner.Turn(.5f, There(5500));
        Same(1, joiner.Ask?.Seq, "the same wish isn't a new one while it waits");
        joiner.Turn(.75f, There(5600));
        Same((.75f, 2), joiner.Ask, "another is");
        host.Receive("uid1", Answer(), 0, 6000);
        Check(host.Pace.Rate == .75f && host.Packet.Pace == host.Pace && host.Pace.Since == 6000, "now the host takes it on, and tells everyone");
        var taken = host.Packet;
        host.Receive("uid1", Answer(), 0, 7000);
        Check(ReferenceEquals(taken, host.Packet), "once");
        host.Receive("uid1", Answer() with { Ask = (.5f, 1) }, 0, 7000);
        Same(taken.Pace, host.Packet.Pace, "an older request cannot undo the second one");

        Tell(6100);
        // Told by the fastest packet's difference, so 100 ms behind the host, as the start is.
        Check(joiner.Pace.Rate == .75f && Math.Abs(joiner.Pace.Seconds(There(9000)) - host.Pace.Seconds(9000)) < 1e-3, "the one who asked follows on the same clock");
        host.Turn(2, 10_000);
        Tell(10_050);
        joiner.Receive("uid0", taken, 54_100, There(10_100));
        Check(joiner.Pace.Rate == 2 && Math.Abs(joiner.Pace.Seconds(There(20_000)) - host.Pace.Seconds(20_000)) < 1e-3, "and when the host sets it");
        joiner.Turn(.75f, There(21_000));
        Same((.75f, 3), joiner.Ask, "a speed from before can be asked for again");
        joiner.Turn(2, There(21_010));
        Same((2f, 4), joiner.Ask, "and taken back before the answer");
        host.Receive("uid1", Answer(), 0, 21_100);
        Check(host.Pace.Rate == 2 && host.Packet.Pace?.Since == 21_100, "the speed it has is an answer too");
        Tell(21_200);
        joiner.Turn(2, There(21_300));
        Same(4, joiner.Ask?.Seq, "nothing to ask for at that speed");

        var paced = joiner.Pace;
        host.Stands(.05f);
        joiner.Receive("uid0", host.Packet, 40_000, There(22_000));
        Same(paced, joiner.Pace, "the same clock isn't read anew by a faster packet");
        host.Turn(1, 23_000);
        joiner.Receive("uid0", host.Packet with { Pace = host.Pace with { Since = long.MaxValue } }, 40_000, There(23_000));
        Same(paced, joiner.Pace, "a timestamp far beyond the host's clock is ignored");
        joiner.Receive("uid0", host.Packet, 40_000, There(23_100));
        Same(1f, joiner.Pace.Rate, "a valid change still reaches the player after an invalid timestamp");
        host.End("");
        host.Turn(2, 24_000);
        Same(1f, host.Pace.Rate, "nothing changes after the end");

        // Someone asks in the moment between everyone being ready and the start.
        packet = Packet();
        host = PairSession.Invite(packet, 0);
        var early = new JoinPacket(packet.Session, JoinStage.Ready, "") { Can = Can.Speed };
        host.Receive("uid1", early, 0, 10);
        host.Tick(true, 1000);
        host.Receive("uid1", early with { Ask = (.5f, 1) }, 0, host.StartAt - 1);
        Check(host.Stage == SessionStage.Playing && host.Pace == Pace.From(host.StartAt) && host.Packet.Pace == null, "a wish before the start changes nothing");
        host.Receive("uid1", early with { Ask = (.5f, 2) }, 0, host.StartAt);
        Check(host.Pace == new Pace(0, .5f, host.StartAt), "one from the start on does");
    }
}
