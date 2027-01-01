using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>
/// Timelines started, held and kept in time on actors, on this screen only. What an actor had before (its mode and base timeline) goes back
/// when it is let go. A clip that moves bones the actor hasn't crashes the game later, so <see cref="Problem"/> comes before every play and a
/// redraw takes the hold off until the new body is checked. Every call looks the actor up again. Framework thread only.
/// </summary>
internal sealed unsafe class ActorPlayer(IObjectTable objects, SlappyLink slappy, TimelineSpeed timelines, ISigScanner scanner, IPluginLog log)
{
    private const ushort Idle = 3;
    // The local emote cancellation routine clears the controller and tells the game to leave the loop.
    private const string CancelEmote = "40 53 48 83 EC 30 66 83 79 14 00 48 8B D9 75 ?? 33 C9 E8 ?? ?? ?? ?? 48 85 C0";
    private const float DurationTolerance = 1e-3f;
    private const int MaxControls = 64;
    // A draw object's load state once it is there with all it needs.
    private const byte Loaded = 3;
    private readonly delegate* unmanaged<EmoteController*, void> cancelEmote = FindCancelEmote(scanner, log);

    // Rest: what Plappy has the actor play once nothing else does.
    // NativePose is set when only the timeline is ours. Leave that mode to the game and Simple Heels.
    private sealed record Held(nint Address, CharacterModes Mode, byte ModeParam, byte? NativePose, ushort Base, ushort Before, (int, int) Size, ushort Rest);

    private readonly Dictionary<int, Held> held = [];
    // The holds of GPose actors whose body went, for HoldAgain.
    private readonly Dictionary<int, Held> lost = [];
    // Emotes that begin with the next frame.
    private readonly Dictionary<int, (nint Address, (int Bones, int Floats) Size, ushort Timeline, uint Frame)> starting = [];
    // By the actor and the clip's length.
    private readonly Dictionary<(int Index, float Length), ClipPace> paces = [];
    // The speeds that were written on clips no longer kept in time, on whom, and on which controls: for as long as one of those is there.
    private readonly Dictionary<(int Index, float Length), (nint Address, uint Entity, WrittenSpeeds Speeds, Dictionary<nint, SpeedBack> Controls)> written = [];
    // The controls of props that have another speed than 1 from Plappy, and on whom; only ever compared.
    private readonly Dictionary<nint, int> propped = [];
    private readonly Dictionary<(string Path, long Size, long Written), List<ClipFacts>> facts = [];
    private readonly Dictionary<string, (long At, List<ClipFacts> Clips)> recent = [];
    // GPose actors still to be put back on what they played before an animation.
    private readonly Dictionary<int, (nint Address, ushort Timeline, (int Bones, int Floats) Size, long Since, bool Gone, long Back, Func<ushort, bool> Loops, long Limit)> resuming = [];

    /// <summary>The first object index of the actors in GPose.</summary>
    public const int FirstGPose = 200;

    /// <summary>What <see cref="Problem"/> says of a body with fewer bones than a clip moves.</summary>
    public const string NoBones = "This animation moves bones the character doesn't have. It needs a skeleton mod such as IVCS.";
    private const string NoClips = "The animation file is empty.", Unreadable = "The animation file couldn't be read.";

    /// <summary>Whether what <see cref="Problem"/> says is about the file, or the file on this body, and not about what the actor does now.</summary>
    public static bool Lasts(string problem) => problem is NoBones or NoClips or Unreadable;

    // How long an actor that isn't drawn again is given before it is put back, how long one that is has its body back first, and when to give up:
    // the redraw may have an emote that plays once run out first, its clip or the game's own.
    private const long ResumeAfter = 700, ResumeSettle = 150, ResumeLimit = 6000, ResumeMargin = 3000, ResumeMost = 90_000;

    public Character* At(int index)
    {
        var address = objects.GetObjectAddress(index);
        return address == 0 || !((Character*)address)->GameObject.IsCharacter() ? null : (Character*)address;
    }

    /// <summary>The body skeleton's bones and float slots; null while the actor isn't drawn (a redraw takes it away for a few frames).</summary>
    public static (int Bones, int Floats)? Skeleton(Character* character)
    {
        var drawn = character == null || character->GameObject.DrawObject == null ? null : character->GetCharacterBase();
        if (drawn == null || drawn->Skeleton == null || drawn->Skeleton->PartialSkeletonCount < 1 || drawn->Skeleton->PartialSkeletons == null)
            return null;
        var animated = drawn->Skeleton->PartialSkeletons[0].GetHavokAnimatedSkeleton(0);
        return animated == null || animated->Skeleton == null || animated->AnimationControls.Length == 0 ? null : (animated->Skeleton->Bones.Length, animated->Skeleton->FloatSlots.Length);
    }

    /// <summary>The human body an actor is drawn with, when it is an adult's Plappy plays on; null for anyone else, or while they aren't drawn.</summary>
    public static Race? Body(Character* character)
    {
        var drawn = character == null || character->GameObject.DrawObject == null ? null : character->GetCharacterBase();
        if (drawn == null || drawn->GetModelType() != CharacterBase.ModelType.Human)
            return null;
        var human = (Human*)drawn;
        // The look it is drawn with, and the one it has: another may be about to be drawn. Byte 0 is the race, 2 the body type.
        var worn = human->Customize.Data;
        var own = character->DrawData.CustomizeData.Data;
        return Race.Adult(human->RaceSexId, worn[0], worn[2]) && Race.Adult(human->RaceSexId, own[0], own[2]) ? Race.Of(human->RaceSexId) : null;
    }

    /// <summary>
    /// Whether an actor is drawn, and with the body Glamourer has for it where that is known (<paramref name="wanted"/>): after a design another
    /// one may be about to be drawn. The game's own record of the actor keeps the body from before, so it doesn't tell.
    /// </summary>
    public static bool Settled(Character* character, (byte Race, byte Sex, byte Body)? wanted)
    {
        if (Skeleton(character) == null)
            return false;
        var drawn = character->GetCharacterBase();
        if (wanted is not { } body || drawn->GetModelType() != CharacterBase.ModelType.Human)
            return true;
        var worn = ((Human*)drawn)->Customize.Data;
        return worn[0] == body.Race && worn[1] == body.Sex && worn[2] == body.Body;
    }

    /// <summary>Why the actor can't play the clips of <paramref name="file"/> now, or null when they are safe on it.</summary>
    public string? Problem(int index, string file)
    {
        var character = At(index);
        if (Skeleton(character) is not { } size)
            return "They aren't drawn yet.";
        if (Body(character) == null)
            return "Only adult player characters can take part.";
        if (character->Mode is CharacterModes.Mounted or CharacterModes.RidingPillion)
            return "Get off the mount first.";
        try
        {
            var clips = Facts(file);
            return clips.Count == 0 ? NoClips
                : clips.All(clip => clip.Bones <= size.Bones && clip.Floats <= size.Floats) ? null
                : NoBones;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log.Warning(e, $"Could not check {file}.");
            return Unreadable;
        }
    }

    /// <summary>The clips of a PAP on disk, read again when it changes.</summary>
    public List<ClipFacts> Facts(string file)
    {
        var info = new FileInfo(file);
        var key = (file, info.Length, info.LastWriteTimeUtc.Ticks);
        if (facts.TryGetValue(key, out var known))
            return known;
        if (facts.Count > 256)
            facts.Clear();
        return facts[key] = Havok.Facts(AnimationFile.Read(file));
    }

    /// <summary>The same, as of up to a second ago: every tick is too often to ask the disk whether it changed.</summary>
    private List<ClipFacts> Recent(string file)
    {
        var now = Environment.TickCount64;
        if (recent.TryGetValue(file, out var known) && now - known.At < 1000)
            return known.Clips;
        if (recent.Count > 256)
            recent.Clear();
        var clips = Facts(file);
        recent[file] = (now, clips);
        return clips;
    }

    /// <summary>Seconds the longest clip of a PAP takes; 0 when it can't be read.</summary>
    public float Length(string file)
    {
        try { return Facts(file).Select(clip => clip.Duration).DefaultIfEmpty(0).Max(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return 0; }
    }

    /// <summary>The timeline the actor's body plays now.</summary>
    public ushort Playing(int index)
    {
        var character = At(index);
        return character == null ? (ushort)0 : character->Timeline.TimelineSequencer.TimelineIds[0];
    }

    /// <summary>Whether Plappy holds a timeline on the actor.</summary>
    public bool Holds(int index) => held.ContainsKey(index);

    /// <summary>
    /// Has the actor play an emote that plays once from its beginning, whatever it plays now, that emote itself included; the caller has checked
    /// <see cref="Problem"/>. The idle goes in between for a frame, which nobody sees: over itself, the game may go on with the clip that is
    /// there. It is also what the actor rests in afterwards. Held on the emote itself, the game would put that on again as soon as it is over.
    /// </summary>
    public void Restart(int index, ushort timeline)
    {
        starting.Remove(index);
        var character = At(index);
        if (Skeleton(character) is not { } size)
            return;
        Force(index, Idle, Idle);
        starting[index] = ((nint)character, size, timeline, Framework.Instance()->FrameCounter);
    }

    // On a body that has changed meanwhile nobody checked the clip: whoever wants it played asks again.
    private void Start()
    {
        foreach (var (index, start) in starting.ToArray())
        {
            if (start.Frame == Framework.Instance()->FrameCounter)
                continue;
            starting.Remove(index);
            if (At(index) is var character && (nint)character == start.Address && Skeleton(character) == start.Size)
                Force(index, start.Timeline, Idle);
        }
    }

    /// <summary>What an actor's body is on, for the test tool: its timeline, the base one, the mode, and the controls of the clips of a file.</summary>
    public (ushort Timeline, ushort Base, string Mode, List<(float Time, float Speed, float Length, string Ease)> Clips)? Body(int index, string? file)
    {
        var character = At(index);
        if (character == null)
            return null;
        return (Playing(index), character->Timeline.BaseOverride, character->Mode.ToString(), file == null ? [] : [.. Controls(character, file).Select(one =>
        {
            var control = (hkaDefaultAnimationControl*)one.Control;
            return (control->LocalTime, control->PlaybackSpeed, one.Length, control->EaseStatus.ToString());
        })]);
    }

    /// <summary>Plays a timeline that loops on the actor and holds it there; the caller has checked <see cref="Problem"/>.</summary>
    public void Force(int index, ushort timeline) => Force(index, timeline, timeline, localLoop: index == 0);

    private void Force(int index, ushort timeline, ushort rest, bool localLoop = false)
    {
        var character = At(index);
        if (Skeleton(character) is not { } size)
            return;
        var before = held.GetValueOrDefault(index) is { } known && known.Address == (nint)character
            ? known with { Size = size, Rest = rest }
            : new Held((nint)character, character->Mode, character->ModeParam,
                localLoop && character->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop ? character->EmoteController.CPoseState : null,
                character->Timeline.BaseOverride, Playing(index), size, rest);
        held[index] = before;
        lost.Remove(index);
        if (before.NativePose == null)
            character->SetMode(CharacterModes.AnimLock, 0);
        character->Timeline.BaseOverride = rest;
        character->Timeline.TimelineSequencer.PlayTimeline(timeline);
    }

    /// <summary>Whether the hold came off a GPose actor with its body, and is still off (<see cref="HoldAgain"/>).</summary>
    public bool Lost(int index) => lost.ContainsKey(index);

    /// <summary>
    /// Holds a GPose actor as before its redraw and starts nothing: the emote has come back by itself, from GPose or from a plugin that keeps poses
    /// over a redraw. GPose begins your own last emote over again while your mode is the normal one. The caller has checked <see cref="Problem"/>.
    /// </summary>
    public void HoldAgain(int index)
    {
        if (!lost.Remove(index, out var hold))
            return;
        var character = At(index);
        // With another mode or base than it was given back, it is someone else's by now.
        if ((nint)character != hold.Address || Skeleton(character) is not { } size || character->Mode != hold.Mode || character->Timeline.BaseOverride != hold.Base)
            return;
        held[index] = hold with { Size = size };
        character->SetMode(CharacterModes.AnimLock, 0);
        character->Timeline.BaseOverride = hold.Rest;
    }

    /// <summary>Whether another plugin has put a timeline of its own on an actor that is held.</summary>
    public bool Overruled(int index) =>
        held.TryGetValue(index, out var hold) && At(index) is var character && character != null && (nint)character == hold.Address &&
        character->Timeline.BaseOverride != 0 && character->Timeline.BaseOverride != hold.Rest;

    /// <summary>Takes the hold off an actor that plays something else by now, which goes on.</summary>
    public void Yield(int index)
    {
        starting.Remove(index);
        lost.Remove(index);
        if (!held.Remove(index, out var hold))
            return;
        var character = At(index);
        if (character == null || (nint)character != hold.Address)
            return;
        if (character->Timeline.BaseOverride == hold.Rest)
            character->Timeline.BaseOverride = hold.Base;
        if (hold.NativePose == null && character->Mode == CharacterModes.AnimLock)
            character->SetMode(hold.Mode, hold.ModeParam);
    }

    /// <summary>
    /// Plays an upper body timeline once over whatever the actor does, which stays as it is; the caller has checked <see cref="Problem"/>.
    /// </summary>
    public void PlayOver(int index, ushort timeline)
    {
        var character = At(index);
        if (Skeleton(character) != null)
            character->Timeline.TimelineSequencer.PlayTimeline(timeline);
    }

    /// <summary>
    /// Takes the hold off actors whose body went or changed, before the game plays the held timeline on a new body nobody checked. They are
    /// forced or held again by whoever holds them. Then begins what waited for this frame (<see cref="Restart"/>).
    /// </summary>
    public void Tick()
    {
        foreach (var (index, hold) in held.ToArray())
        {
            var character = At(index);
            if (character == null || (nint)character != hold.Address)
                held.Remove(index);
            else if (Skeleton(character) != hold.Size)
            {
                held.Remove(index);
                WriteBack(character, hold);
                if (index >= FirstGPose)
                    lost[index] = hold;
            }
        }
        Start();
    }

    /// <summary>Lets an actor go: its own mode and base timeline come back, and what it played before goes on.</summary>
    public void Release(int index)
    {
        starting.Remove(index);
        lost.Remove(index);
        if (!held.Remove(index, out var hold))
            return;
        var character = At(index);
        if (character == null || (nint)character != hold.Address)
            return;
        // The player can change pose or start another emote while only the timeline is held.
        var resume = hold.NativePose == null || character->Timeline.BaseOverride == hold.Rest && Playing(index) == hold.Rest &&
            character->Mode == hold.Mode && character->ModeParam == hold.ModeParam &&
            (hold.Mode != CharacterModes.InPositionLoop || character->EmoteController.CPoseState == hold.NativePose);
        WriteBack(character, hold);
        if (resume && Skeleton(character) == hold.Size)
            character->Timeline.TimelineSequencer.PlayTimeline(hold.Base != 0 ? hold.Base : hold.Before != 0 ? hold.Before : Idle);
    }

    /// <summary>End the emote for the local role after releasing Plappy's timeline and before removing the animation files.</summary>
    public void EndLocalLoop(OwnEmote emote, string key, bool preparing)
    {
        var character = At(0);
        if (cancelEmote != null && character != null && emote.MatchesLoop(character, key, Playing(0), preparing))
            cancelEmote(&character->EmoteController);
    }

    private static delegate* unmanaged<EmoteController*, void> FindCancelEmote(ISigScanner scanner, IPluginLog log)
    {
        if (scanner.TryScanText(CancelEmote, out var address))
            return (delegate* unmanaged<EmoteController*, void>)address;
        log.Warning("Plappy couldn't find the game's emote cancellation function.");
        return null;
    }

    /// <summary>
    /// Drops the hold at an index where someone else is by now, and writes nothing to them: they may have the same address as the one who was held.
    /// </summary>
    public void Forget(int index)
    {
        starting.Remove(index);
        lost.Remove(index);
        held.Remove(index);
        foreach (var (key, pace) in paces)
            if (key.Index == index)
                pace.Written.Clear();
    }

    /// <summary>
    /// Has a GPose actor play again what it played before an animation, mostly its idle pose, once it is drawn again and stands in the plain
    /// idle: a redraw leaves a copy there, and unlike a player in the world nothing puts it back (<see cref="Resume"/>).
    /// </summary>
    /// <param name="size">The skeleton it played that on: a body with less isn't put back on it, which nobody checked its clips for.</param>
    /// <param name="loops">Whether a timeline loops: one that doesn't is waited out.</param>
    /// <param name="length">How long the animation's clip takes, in seconds.</param>
    public void ResumeLater(int index, ushort timeline, (int Bones, int Floats) size, Func<ushort, bool> loops, float length)
    {
        var character = At(index);
        if (index >= FirstGPose && character != null && timeline is not (0 or Idle))
            resuming[index] = ((nint)character, timeline, size, Environment.TickCount64, false, 0, loops, Math.Clamp((long)(length * 1000) + ResumeMargin, ResumeLimit, ResumeMost));
    }

    /// <summary>What the actor is still to be put back on, which the next animation keeps for after itself; null for nothing.</summary>
    public (ushort Timeline, (int Bones, int Floats) Size)? Resuming(int index) =>
        resuming.Remove(index, out var waits) && (nint)At(index) == waits.Address ? (waits.Timeline, waits.Size) : null;

    /// <summary>Drops what an actor was to be put back on, before someone else gets its place: the game gives the address again with it.</summary>
    public void NoResume(int index) => resuming.Remove(index);

    /// <summary>Every tick: puts back those who are drawn again by now. Someone who plays something else by then is left alone.</summary>
    public void Resume()
    {
        OwnSpeed();
        if (resuming.Count == 0)
            return;
        var now = Environment.TickCount64;
        foreach (var (index, waits) in resuming.ToArray())
        {
            var character = At(index);
            if (character == null || (nint)character != waits.Address || now - waits.Since > waits.Limit || held.ContainsKey(index))
                resuming.Remove(index);
            else if (Skeleton(character) == null)
                resuming[index] = waits with { Gone = true, Back = 0 };
            else if (waits.Gone && waits.Back == 0)
                resuming[index] = waits with { Back = now };
            else if (waits.Gone ? now - waits.Back >= ResumeSettle : now - waits.Since >= ResumeAfter)
            {
                var (plain, playing) = (character->Mode == CharacterModes.Normal && character->Timeline.BaseOverride == 0, Playing(index));
                // Drawn again, it goes through an emote that plays once a last time.
                if (plain && playing is not (0 or Idle) && !waits.Loops(playing))
                    continue;
                resuming.Remove(index);
                if (plain && playing is 0 or Idle &&
                    Skeleton(character) is { } size && size.Bones >= waits.Size.Bones && size.Floats >= waits.Size.Floats)
                    character->Timeline.TimelineSequencer.PlayTimeline(waits.Timeline);
            }
        }
    }

    public void ReleaseAll()
    {
        foreach (var index in held.Keys.ToArray())
            Release(index);
        starting.Clear();
        lost.Clear();
        Time([], 1);
        StartOver();
        OwnSpeed();
    }

    /// <summary>Whether an animation's speed goes on the timelines, and not on the clips one by one.</summary>
    public bool Timed => timelines.Works;

    /// <summary>Every tick, before anything plays: whether the timelines' speed can be set. <paramref name="idle"/>: nothing plays.</summary>
    public void LookAtTimelines(bool idle, long now) => timelines.Look(idle, Skeleton(At(0)) != null, now);

    /// <summary>
    /// Has the timelines of these actors go at <paramref name="rate"/>, and those of everyone else, with their props, at their own speed. Told
    /// every tick.
    /// </summary>
    public void Time(int[] indexes, float rate)
    {
        timelines.Set([.. indexes.Select(index => (nint)At(index))], rate);
        if (propped.Count == 0)
            return;
        foreach (var index in propped.Values.Distinct().Except(indexes).ToArray())
        {
            foreach (var (_, pointer, _) in Props(At(index)))
                if (propped.ContainsKey(pointer))
                    ((hkaDefaultAnimationControl*)pointer)->PlaybackSpeed = 1;
            foreach (var pointer in propped.Where(one => one.Value == index).Select(one => one.Key).ToArray())
                propped.Remove(pointer);
        }
    }

    /// <summary>The speed the game has the actor's timelines go at; null without them.</summary>
    public float? TimelineRate(int index) => At(index) is var character && character != null ? character->Timeline.OverallSpeed : null;

    // Someone has stopped the timelines themselves: the clips stand, whatever speed they have. The game itself never sets 0.
    private bool Stopped(int index) => timelines.Works && TimelineRate(index) == 0;

    /// <summary>Has every clip go by the shared clock again, whatever its speed was before.</summary>
    public void StartOver()
    {
        foreach (var (key, pace) in paces)
            // Without a body its controls are gone too.
            if (pace.Written.Any && At(key.Index) is var character && Skeleton(character) != null)
                written[key] = ((nint)character, character->GameObject.EntityId, pace.Written,
                    Controls(character).Where(one => one.Length == key.Length).Select(one => one.Control).Distinct().ToDictionary(control => control, _ => new SpeedBack(pace.Written)));
        paces.Clear();
    }

    /// <summary>
    /// Has the clips that Plappy set to another speed and no longer keeps go at their own again: your own emote plays on after an animation.
    /// They are looked at for as long as they are there, also at 1: Slappy puts back the speed it had from Plappy only when it lets go.
    /// </summary>
    private void OwnSpeed()
    {
        if (written.Count == 0)
            return;
        foreach (var (key, was) in written.ToArray())
        {
            var character = At(key.Index);
            List<nint> there = Skeleton(character) != null && (nint)character == was.Address && character->GameObject.EntityId == was.Entity
                ? [.. Controls(character).Where(one => one.Length == key.Length && was.Controls.ContainsKey(one.Control)).Select(one => one.Control)] : [];
            foreach (var pointer in there)
            {
                var control = (hkaDefaultAnimationControl*)pointer;
                if (was.Controls[pointer].Due(control->PlaybackSpeed))
                    control->PlaybackSpeed = 1;
            }
            // The game gives an address again: one that is gone is never looked for again.
            foreach (var gone in was.Controls.Keys.Except(there).ToArray())
                was.Controls.Remove(gone);
            if (there.Count == 0)
                written.Remove(key);
        }
    }

    /// <summary>Whether a clip of the actor's still has to join in with another's (<see cref="Follow"/>).</summary>
    public bool Joins(int index) => paces.Any(pace => pace.Key.Index == index && pace.Value.Joins);

    /// <summary>Has the actor's clips go along with those of <paramref name="other"/> once they play again.</summary>
    public void Follow(int index, int other)
    {
        if (Clock(other) is not { } leads)
            return;
        foreach (var (key, pace) in paces)
            if (key.Index == index)
                pace.Join(leads);
    }

    /// <summary>Whether the actor's clips have been kept in time and go at their own speed now.</summary>
    public bool OwnPace(int index) => Clock(index) != null && !paces.Any(pace => pace.Key.Index == index && (pace.Value.Paced || pace.Value.Joins));

    // A longer loop tells the round as well.
    private ClipPace? Clock(int index) => paces.Where(pace => pace.Key.Index == index).OrderByDescending(pace => pace.Key.Length).Select(pace => pace.Value).FirstOrDefault();

    /// <summary>
    /// The loop an actor is in by the game's own account, which one that plays once never changes to: the mode, the emote or posture and, sitting
    /// or lying, the pose. What it was in before, while it is held.
    /// </summary>
    public (CharacterModes Mode, byte Param, byte Pose) Loop(int index)
    {
        var character = At(index);
        if (character == null)
            return default;
        var (mode, param) = held.TryGetValue(index, out var hold) && hold.NativePose == null ? (hold.Mode, hold.ModeParam) : (character->Mode, character->ModeParam);
        return (mode, param, mode == CharacterModes.InPositionLoop ? character->EmoteController.CPoseState : (byte)0);
    }

    /// <summary>Whether the actor's clip that plays once goes at a speed set elsewhere and hasn't reached its end yet.</summary>
    public bool Unfinished(int index) => paces.Any(pace => pace.Key.Index == index && pace.Value.Unfinished(pace.Key.Length));

    /// <summary>Whether another plugin sets the speed of the actor's clip.</summary>
    public bool Paced(int index) => paces.Any(pace => pace.Key.Index == index && pace.Value.Paced);

    /// <summary>Whether another plugin has stopped the actor's clip.</summary>
    public bool Frozen(int index) => paces.Any(pace => pace.Key.Index == index && pace.Value.Frozen);

    /// <summary>
    /// Moves the clips of <paramref name="file"/> on the actor to where they should be <paramref name="elapsed"/> seconds into the animation,
    /// when they drift. Slappy can keep setting their speed after a hold while Plappy restores their relative timing
    /// (<see cref="ClipPace"/>). Whether one of them was there. A clip is known by its length. <paramref name="clock"/>: an actor with a pace of
    /// its own (<see cref="OwnPace"/>), whose clock they go by once their speed is their own again; -1 for none.
    /// <para>
    /// With the speed on the timelines (<see cref="Time"/>) the game puts it on the clips by itself, so mostly it is there already. Written all
    /// the same: a clip that has just begun, or that someone puts back to a speed from before, has another.
    /// </para>
    /// </summary>
    public bool Keep(int index, string file, double elapsed, float rate, float lead, bool loops, int clock)
    {
        var playing = Controls(At(index), file);
        var theirs = playing.Count > 0 && slappy.Paced(index);
        var stopped = playing.Count > 0 && Stopped(index);
        foreach (var same in playing.GroupBy(one => one.Length, one => one.Control))
        {
            if (!paces.TryGetValue((index, same.Key), out var pace))
                paces[(index, same.Key)] = pace = written.Remove((index, same.Key), out var before) ? new ClipPace(before.Speeds) : new ClipPace();
            // One that has faded out doesn't tell whose the speed is. It is set along when it has Plappy's: it may show again, and would pass for
            // someone else's at the one from before. The same for one of an emote that plays once as soon as it fades: that is the round before.
            var shown = new List<(nint Control, float Time, float Speed)>();
            var ours = new List<nint>();
            foreach (var pointer in same)
            {
                var control = (hkaDefaultAnimationControl*)pointer;
                if (!Gone(control))
                    shown.Add((pointer, control->LocalTime, stopped ? 0 : control->PlaybackSpeed));
                else if (!pace.Written.Has(control->PlaybackSpeed))
                    continue;
                ours.Add(pointer);
            }
            var next = pace.Next(Framework.Instance()->FrameCounter, shown, elapsed, lead, same.Key, loops, Clock(clock), rate, theirs, paces.Values);
            if (pace.Speed is { } speed)
                foreach (var pointer in ours)
                    ((hkaDefaultAnimationControl*)pointer)->PlaybackSpeed = speed;
            if (next is not { } target)
                continue;
            foreach (var pointer in same)
            {
                var control = (hkaDefaultAnimationControl*)pointer;
                if ((loops || !Gone(control)) && Phase.Off(control->LocalTime, target, same.Key, loops))
                    control->LocalTime = target;
            }
        }
        return playing.Count > 0;

        bool Gone(hkaDefaultAnimationControl* control) => control->EaseStatus == hkaDefaultAnimationControl.EaseStatusEnum.EasedOut ||
            !loops && control->EaseStatus == hkaDefaultAnimationControl.EaseStatusEnum.EasingOut;
    }

    /// <summary>
    /// Has the actor's props that were made to go with the clip of <paramref name="file"/> stay with it (<see cref="PropPace"/>): one that comes
    /// back with a redraw begins from its start, and none has a speed that is set on the body's clip. After <see cref="Keep"/>.
    /// </summary>
    public void KeepProps(int index, string file, bool loops)
    {
        if (Stopped(index) || Clip(index, file) is not var (control, time, length))
            return;
        var body = new PlayingClip(time, ((hkaDefaultAnimationControl*)control)->PlaybackSpeed, length);
        foreach (var (_, pointer, _) in Props(At(index)))
        {
            var prop = (hkaDefaultAnimationControl*)pointer;
            var playing = Playing(pointer);
            if (PropPace.Speed(playing, body) is { } speed)
            {
                prop->PlaybackSpeed = speed;
                if (WrittenSpeeds.Same(speed, 1))
                    propped.Remove(pointer);
                else
                    propped[pointer] = index;
            }
            if (PropPace.Time(playing, body, loops) is { } target)
                prop->LocalTime = target;
        }
    }

    /// <summary>The clips on the props an actor has, by the weapon slot they are in.</summary>
    public List<(int Slot, PlayingClip Clip)> PropClips(int index) => [.. Props(At(index)).Select(one => (one.Slot, Playing(one.Control)))];

    /// <summary>
    /// Whether something an emote gives the actor is drawn and stands still, though one of the <paramref name="files"/> (game paths) has its
    /// motion.
    /// </summary>
    public bool PropStands(int index, IEnumerable<string> files)
    {
        var character = At(index);
        if (Skeleton(character) == null)
            return false;
        // The first two are the actor's own weapons.
        for (var slot = 2; slot < character->DrawData.WeaponData.Length; slot++)
            if (Prop(character, slot) is var drawn && drawn != null && drawn->LoadState == Loaded && Controls(drawn).Count == 0 &&
                $"chara/weapon/w{character->DrawData.WeaponData[slot].ModelId.Id:D4}/" is var its && files.Any(file => file.StartsWith(its, StringComparison.Ordinal) && file.EndsWith(".pap", StringComparison.Ordinal)))
                return true;
        return false;
    }

    // What is drawn in one of the actor's weapon slots, with its skeleton; null for nothing.
    private static CharacterBase* Prop(Character* character, int slot)
    {
        var drawn = character->DrawData.WeaponData[slot].DrawData.DrawObject;
        if (drawn == null || drawn->Object.GetObjectType() != ObjectType.CharacterBase)
            return null;
        var skeleton = ((CharacterBase*)drawn)->Skeleton;
        return skeleton == null || skeleton->PartialSkeletonCount < 1 || skeleton->PartialSkeletons == null ? null : (CharacterBase*)drawn;
    }

    private static PlayingClip Playing(nint pointer)
    {
        var control = (hkaDefaultAnimationControl*)pointer;
        return new(control->LocalTime, control->PlaybackSpeed, control->Binding.ptr->Animation.ptr->Duration);
    }

    /// <summary>The controls on the actor's weapons and on what an emote gives it, which the game puts in the same slots; not those that fade out.</summary>
    private static List<(int Slot, nint Control, float Length)> Props(Character* character)
    {
        var found = new List<(int Slot, nint Control, float Length)>();
        if (Skeleton(character) == null)
            return found;
        for (var slot = 0; slot < character->DrawData.WeaponData.Length; slot++)
        {
            var drawn = Prop(character, slot);
            if (drawn == null)
                continue;
            foreach (var (control, length) in Controls(drawn))
                if (((hkaDefaultAnimationControl*)control)->EaseStatus is not (hkaDefaultAnimationControl.EaseStatusEnum.EasingOut or hkaDefaultAnimationControl.EaseStatusEnum.EasedOut))
                    found.Add((slot, control, length));
        }
        return found;
    }

    /// <summary>Whether a clip of <paramref name="file"/> is on the actor, for <see cref="Keep"/> to have it go at the animation's speed.</summary>
    public bool Has(int index, string file) => Controls(At(index), file).Count > 0;

    /// <summary>
    /// The longest clip of <paramref name="file"/> that shows on the actor: its control, only to tell it from another, where it is and how long it
    /// takes, in seconds; null without one.
    /// </summary>
    public (nint Control, float Time, float Length)? Clip(int index, string file)
    {
        (nint Control, float Time, float Length)? found = null;
        var fades = false;
        foreach (var (pointer, length) in Controls(At(index), file))
        {
            var control = (hkaDefaultAnimationControl*)pointer;
            var status = control->EaseStatus;
            if (status == hkaDefaultAnimationControl.EaseStatusEnum.EasedOut || LoopWatch.Begins(control->LocalTime, control->PlaybackSpeed, length))
                continue;
            // Of two that fade into each other, the new one.
            if (found is not { } best || length > best.Length || length == best.Length && fades)
                (found, fades) = ((pointer, control->LocalTime, length), status == hkaDefaultAnimationControl.EaseStatusEnum.EasingOut);
        }
        return found;
    }

    /// <summary>The same with its speed, for an emote that plays once (<see cref="OnceRound"/>).</summary>
    public PlayingClip? Playing(int index, string file) =>
        Clip(index, file) is var (control, time, length) ? new PlayingClip(time, ((hkaDefaultAnimationControl*)control)->PlaybackSpeed, length) : null;

    /// <summary>The controls that play a clip of <paramref name="file"/>, by its length; none while the actor isn't drawn or the file can't be read.</summary>
    private List<(nint Control, float Length)> Controls(Character* character, string file)
    {
        if (Skeleton(character) == null)
            return [];
        List<ClipFacts> clips;
        try { clips = Recent(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return []; }
        return Controls(character).FindAll(one => clips.Any(clip => Math.Abs(clip.Duration - one.Length) < DurationTolerance));
    }

    /// <summary>The body's animation controls with the length of their clips; the caller has checked that it is drawn.</summary>
    private static List<(nint Control, float Length)> Controls(Character* character) => Controls(character->GetCharacterBase());

    /// <summary>The same of anything drawn, whose skeleton the caller has checked.</summary>
    private static List<(nint Control, float Length)> Controls(CharacterBase* drawn)
    {
        var found = new List<(nint Control, float Length)>();
        for (var buffer = 0; buffer < 2; buffer++)
        {
            var animated = drawn->Skeleton->PartialSkeletons[0].GetHavokAnimatedSkeleton(buffer);
            if (animated == null || animated->AnimationControls.Length is < 1 or > MaxControls || animated->AnimationControls.Data == null)
                continue;
            for (var i = 0; i < animated->AnimationControls.Length; i++)
            {
                var control = (hkaDefaultAnimationControl*)animated->AnimationControls[i].Value;
                if (control != null && control->Binding.ptr != null && control->Binding.ptr->Animation.ptr != null)
                    found.Add(((nint)control, control->Binding.ptr->Animation.ptr->Duration));
            }
        }
        return found;
    }

    // Through the game's own call: on you, the lock also sets a condition that blocks emotes and more until it is told of the change.
    private static void WriteBack(Character* character, Held hold)
    {
        if (hold.NativePose == null || character->Timeline.BaseOverride == hold.Rest)
            character->Timeline.BaseOverride = hold.Base;
        if (hold.NativePose == null)
            character->SetMode(hold.Mode, hold.ModeParam);
    }
}
