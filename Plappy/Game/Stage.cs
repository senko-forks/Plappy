using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

internal enum Readiness
{
    /// <summary>Their file isn't here yet.</summary>
    NoFile,

    /// <summary>Their files are going on, or they are being drawn again with them.</summary>
    Drawing,
    Ready,
    Failed,
}

/// <summary>One person of the animation as this screen shows them.</summary>
internal sealed class Participant
{
    /// <summary>Slappy's id, or empty for you alone and for GPose actors.</summary>
    public string Uid { get; init; } = string.Empty;

    public required string Name { get; init; }

    /// <summary>The role's clip that plays on, with its part.</summary>
    public required string Key { get; init; }

    private bool? chair;
    public bool Chair => chair ??= AnimPaths.PoseOf(Key).Posture == Posture.Chair;

    public Placement Place { get; set; }

    public float Lead { get; init; }

    /// <summary>Which of the animation's roles they take; for someone who joined, in the order the host tells them.</summary>
    public int Role { get; init; }

    /// <summary>Whether this is you, rather than someone this screen only shows.</summary>
    public bool You { get; init; }

    /// <summary>The partner Plappy added who takes the role; null for anyone else.</summary>
    public CastActor? Cast { get; init; }

    /// <summary>In GPose, where they were last seen or put by the animation (<see cref="GroupPlace"/>); null before.</summary>
    public Standing? Written { get; set; }

    /// <summary>In GPose, where they were before the animation moved them; null for those it needn't put back.</summary>
    public ActorPlace? Before { get; set; }

    private int index = -1;

    /// <summary>The object index now; -1 while they aren't here.</summary>
    public int Index
    {
        get => index;
        set
        {
            index = value;
            if (value >= 0)
                Last = value;
        }
    }

    /// <summary>The index they had when last here: what was put on them comes off there.</summary>
    public int Last { get; private set; } = -1;

    /// <summary>Shared, whom the game had at <see cref="Index"/> when Slappy named it: someone else may get that place.</summary>
    public uint? Entity { get; set; }

    /// <summary>Since when Slappy hasn't named them any more; 0 while it does.</summary>
    public long MissingSince { get; set; }

    public RoleFiles? Files { get; set; }

    /// <summary>Their clip as a ground pose, for when they sit on the ground instead (<see cref="GroundSit"/>); null when they don't.</summary>
    public string? Ground { get; set; }

    private Vector3? seat;
    public Vector3 SeatOffset => seat ?? default;

    /// <summary>
    /// The chair's part of DrawOffset, in the actor's facing. Simple Heels adds its own part inside SetDrawOffset.
    /// As in Instant Edit, measure that with a zero base once and restore the game's base in the same frame.
    /// </summary>
    public unsafe void NoteSeat(Character* character) => seat = MeasureSeat(character, seat);

    public static unsafe Vector3? MeasureSeat(Character* character, Vector3? known)
    {
        if (character == null || OwnEmote.Current(character) != Posture.Chair)
            return null;
        Vector3 drawn = character->GameObject.DrawOffset;
        if (known != null || drawn == default || character->GameObject.DrawObject == null)
            return known;
        character->GameObject.SetDrawOffset(0, 0, 0);
        var offset = drawn - (Vector3)character->GameObject.DrawOffset;
        character->GameObject.SetDrawOffset(offset.X, offset.Y, offset.Z);
        return offset;
    }

    public unsafe Vector3 Origin(Character* character, float yaw) => ChairSit.Origin(character->GameObject.Position, SeatOffset, yaw);

    public Readiness State { get; set; }

    public string Problem { get; set; } = string.Empty;

    /// <summary>Whether the user was told that they can't be shown.</summary>
    public bool Told { get; set; }

    // What was put where, to be taken off again.
    public nint Address { get; set; }
    public Guid? Collection { get; set; }
    public bool OwnCollection { get; set; }

    /// <summary>The collection they had before one of their own.</summary>
    public Guid? SharedCollection { get; set; }
    public long DrawnAt { get; set; }
    public bool Gone { get; set; }
    public bool Changed { get; set; }

    /// <summary>
    /// In GPose, the looping timeline they played before the animation and the skeleton they played it on, to go back to after it; null for
    /// none. <see cref="Noted"/>: whether that was looked at.
    /// </summary>
    public (ushort Timeline, (int Bones, int Floats) Size)? Was { get; set; }
    public bool Noted { get; set; }

    /// <summary>When they were drawn again for the skeleton their mods give (<see cref="Stage.Refresh"/>); 0 when they weren't.</summary>
    public long Fresh { get; set; }

    /// <summary>The files they were last found to need and where, for while their body is away; null before.</summary>
    public Dictionary<string, string>? Wants { get; set; }

    /// <summary>The files last put on them, null while none are.</summary>
    public Dictionary<string, string>? PutOn { get; set; }

    /// <summary>The game paths of those that Penumbra doesn't load all the same, as for a file that isn't on disk; null before any were put on.</summary>
    public HashSet<string>? Refused { get; set; }

    /// <summary>Whether their body was gone in the last frame, as during a redraw.</summary>
    public bool Undrawn { get; set; }

    /// <summary>When the timeline was last seen on them (their own emote arriving, or Plappy's).</summary>
    public long OffSince { get; set; }

    /// <summary>Since when they have been seen playing it without a break; 0 before, and once it was played for them again.</summary>
    public long ShownSince { get; set; }

    /// <summary>For while the animation is played for them here: whether its prop missed its start.</summary>
    public LateProp Prop { get; } = new();

    /// <summary>For an emote that plays once: where they are with it in this round.</summary>
    public OnceRound Once { get; } = new();

    /// <summary>What their body really played when it was last played for them here instead (0 for nothing).</summary>
    public ushort Instead { get; set; }

    /// <summary>The loop they were in while they played it, by the game's own account.</summary>
    public (CharacterModes Mode, byte Param, byte Pose) Loop { get; set; }

    /// <summary>What they went on to on purpose: they are left alone until that is over, or until they play it again by themselves.</summary>
    public Detour? Detour { get; set; }

    public long MisplacedSince { get; set; }

    /// <summary>The way they faced before this screen turned them, and the way it did.</summary>
    public (float Before, float Now)? Turned { get; set; }

    /// <summary>When to look again for their file among what the sync plugins brought.</summary>
    public long NextFind { get; set; }
}

/// <summary>
/// The people of one animation on this screen: their files put on, drawn again and checked, then the clip kept playing, in time and in place
/// on each. It takes everything back at the end. Every client runs its own, so each screen is right whatever the network does.
/// Framework thread only.
/// </summary>
internal sealed unsafe class Stage(EmoteBook book, PenumbraLink penumbra, OwedRedraws redraws, Cast cast, ActorPlayer player, IObjectTable objects, IPluginLog log)
{
    // A redraw takes the body away within this; a body still there after it wasn't redrawn.
    private const long RedrawTime = 700, DrawLimit = 15_000;
    /// <summary>How long someone's own emote has to arrive before it is played for them here.</summary>
    public const long OwnTime = OnceRound.OwnTime;
    // Simple Heels needs a moment to reach the other screens before their place is corrected here.
    private const long PlaceTime = 3000;
    // Seen this long, an animation has settled: before, the game itself goes from one pose to another on the way.
    private const long SettleTime = 3000;
    // A posture's own idle, on the way back to its numbered pose.
    private static readonly string[] Sitting = ["emote/sit", "emote/jmn", "emote/bed_liedown_loop"];

    private readonly List<Participant> people = [];
    private long nextLook;

    public IReadOnlyList<Participant> People => people;

    /// <summary>Whether someone taking part has the sounds muted, which goes for everyone (<see cref="SilentSound"/>).</summary>
    public bool Muted { get; set; }

    public Participant? You => people.Find(person => person.You);

    public bool Ready => people.TrueForAll(person => person.State == Readiness.Ready);

    /// <summary>Whether everyone who takes part is through with an emote that plays once.</summary>
    public bool RoundOver => people.Exists(person => person.Once.Over) &&
        people.TrueForAll(person => person.Once.Over || person.Index < 0 || person.State != Readiness.Ready || person.Detour != null);

    public void Add(Participant person) => people.Add(person);

    public static Vector3? Place(Character* character, out float yaw)
    {
        yaw = 0;
        if (character == null || character->GameObject.DrawObject == null)
            return null;
        yaw = Yaw(character->GameObject.DrawObject->Object.Rotation);
        return character->GameObject.DrawObject->Object.Position;
    }

    /// <summary>
    /// The spot the others are placed from: where the host stands or sits, at the height their shoes give them. Where Simple Heels has them drawn
    /// doesn't count, so moving themselves moves nobody else. <paramref name="height"/> is what the host tells; an older Plappy tells none, and
    /// goes by where the host is drawn.
    /// </summary>
    public Vector3? Anchor(Participant first, float? height, out float yaw)
    {
        var host = player.At(first.Index);
        var drawn = Place(host, out yaw);
        // The invitation's distance check comes before the first measurement of an existing seat.
        if (drawn == null || height is not { } shoes || first.State == Readiness.NoFile && OwnEmote.Current(host) == Posture.Chair)
            return drawn;
        yaw = host->GameObject.Rotation;
        // No offset beyond the seat: Simple Heels isn't raising them here.
        Vector3 offset = host->GameObject.DrawOffset;
        return first.Origin(host, yaw) + new Vector3(0, offset == first.SeatOffset ? 0 : shoes, 0);
    }

    private static float Yaw(Quaternion rotation) => MathF.Atan2(2 * (rotation.W * rotation.Y + rotation.X * rotation.Z), 1 - 2 * (rotation.Y * rotation.Y + rotation.X * rotation.X));

    /// <summary>Gets everyone's files on, one step a tick. No ground copies in GPose, no real Sit with real emotes off.</summary>
    public void Prepare(long now, GroundSit? ground, OwnEmote? emote)
    {
        if (Refresh(now) || Unfit())
            return;
        foreach (var person in people)
        {
            // Your native chair offset also applies while a standing role's timeline is held over that seat.
            if (ground != null && person.Cast == null && (person.You || person == people[0]) &&
                person.Index >= 0 && person.State is Readiness.Drawing or Readiness.Ready)
                person.NoteSeat(player.At(person.Index));
            if (person.Index < 0 || person.Files == null || person.State is Readiness.Ready or Readiness.Failed)
                continue;
            if (person.State == Readiness.NoFile)
            {
                if (!Drawn(person))
                    continue;
                Remember(person);
                // Before the files go on: drawn again, the game goes on with what they were doing, and that may be one of these.
                if (Problem(person) is { } unsafeNow)
                {
                    (person.State, person.Problem) = (Readiness.Failed, unsafeNow);
                    continue;
                }
                // Choose files after the native sit or stand has settled. Only the player can change their own posture.
                if (ground != null && person.Cast == null && (!person.You || emote != null))
                {
                    var character = player.At(person.Index);
                    var step = person.You ? emote!.Prepare(character, person.Key, now) : StandStep.Ready;
                    if (step == StandStep.Wait)
                        continue;
                    if (step == StandStep.UseGround || ground.Needed(character, person.Key, person.You))
                        person.Ground = ground.Copy(person.Files.Main);
                }
                if (Put(person) is not { } changed)
                {
                    (person.State, person.Problem) = (Readiness.Failed, $"Penumbra couldn't put the animation on {person.Name}.");
                    continue;
                }
                // With the files right where they were, they still have those of the animation before loaded.
                changed |= redraws.Owes(person.Index);
                person.State = Readiness.Drawing;
                person.DrawnAt = now;
                person.Changed = changed;
                person.Gone = !changed;
                if (changed)
                {
                    person.Address = objects.GetObjectAddress(person.Index);
                    player.Release(person.Index);
                    Redraw(person);
                }
                continue;
            }
            var drawn = ActorPlayer.Skeleton(player.At(person.Index)) != null;
            person.Gone |= !drawn || now - person.DrawnAt > RedrawTime;
            if (person.Gone && drawn)
            {
                person.Problem = Problem(person) ?? string.Empty;
                person.State = person.Problem.Length == 0 ? Readiness.Ready : Readiness.Failed;
                // A design may have given them another body, which loads its clips from other places.
                if (person is { State: Readiness.Ready, Collection: { } own } && (person.OwnCollection || person.Cast != null) && Wanted(person, person.Files) is { } wanted)
                {
                    person.Wants = wanted;
                    PutOn(person, own, wanted);
                }
            }
            else if (now - person.DrawnAt > DrawLimit)
                (person.State, person.Problem) = (Readiness.Failed, $"{person.Name} never appeared again after the redraw.");
        }
    }

    /// <summary>
    /// In GPose a body may be from before Penumbra was reloaded, without the skeleton its mods give it. Or it still has the files of the animation
    /// before loaded, and a collection of its own would be made with them. Such a one is drawn again once, before anyone has files on that it
    /// could load meanwhile. Whether that is still going on: until it is back.
    /// </summary>
    private bool Refresh(long now)
    {
        var waits = false;
        var early = people.TrueForAll(person => person.State == Readiness.NoFile);
        var parting = early && people.Exists(person => redraws.Owes(person.Index)) ? Parting() : [];
        foreach (var person in people)
        {
            if (person.Index < ActorPlayer.FirstGPose || person.Files == null || person.State != Readiness.NoFile)
                continue;
            if (person.Fresh == 0)
            {
                if (!early)
                    continue;
                var owes = redraws.Owes(person.Index);
                if (!Drawn(person))
                {
                    waits |= owes;
                    continue;
                }
                if (!(owes && parting.Contains(person)) && Problem(person) != ActorPlayer.NoBones)
                    continue;
                Remember(person);
                person.Fresh = now;
                Redraw(person);
            }
            else
            {
                var drawn = Drawn(person);
                person.Gone |= !drawn || now - person.Fresh > RedrawTime;
                if (person.Gone && drawn)
                    continue;
                if (now - person.Fresh > DrawLimit)
                {
                    (person.State, person.Problem) = (Readiness.Failed, $"{person.Name} never appeared again after the redraw.");
                    continue;
                }
            }
            waits = true;
        }
        return waits;
    }

    /// <summary>
    /// Whether someone can't play their files, which is looked for before anyone has any on: nobody is drawn again for a start that is
    /// refused for another's sake.
    /// </summary>
    private bool Unfit()
    {
        if (people.Any(person => person.State != Readiness.NoFile))
            return false;
        var found = false;
        foreach (var person in people)
            if (person.Index >= 0 && person.Files != null && Drawn(person) && Problem(person) is { } why)
            {
                (person.State, person.Problem) = (Readiness.Failed, why);
                found = true;
            }
        return found;
    }

    private bool Drawn(Participant person) => ActorPlayer.Body(player.At(person.Index)) != null && ActorPlayer.Skeleton(player.At(person.Index)) != null;

    private void Redraw(Participant person)
    {
        penumbra.Redraw(person.Index);
        redraws.Settled(person.Index);
    }

    /// <summary>
    /// Notes what a GPose actor plays, before the first redraw: that leaves a copy in the plain idle. What is still due from the animation before
    /// this one counts. Only a loop is kept: an emote that plays once would play again.
    /// </summary>
    private void Remember(Participant person)
    {
        if (person.Noted || person.Index < ActorPlayer.FirstGPose)
            return;
        person.Noted = true;
        if (player.Resuming(person.Index) is { } due)
            person.Was = due;
        else if (player.Playing(person.Index) is var id && ActorPlayer.Skeleton(player.At(person.Index)) is { } size && book.KeyOf(id) is { } key && book.Timeline(key) is { Loops: true })
            person.Was = (id, size);
    }

    /// <summary>Whether someone's body plays their clip, or the one leading into it: as itself, or on the ground sit.</summary>
    public bool Shows(Participant person) => player.Playing(person.Index) is var id && (book.Plays(id, person.Key) || person.Ground != null && book.Plays(id, GroundSit.Key));

    /// <summary>Whose clip goes at the animation's speed by <see cref="Play"/>; <paramref name="last"/> itself while they are the same.</summary>
    public int[] Kept(int[] last) => HeldActor.Kept(people.Where(person => person.Index >= 0).Select(person => new HeldActor(person.Index, person.State == Readiness.Ready, person.Detour != null,
        Shows(person) && person.Files is { } files && player.Has(person.Index, files.Main))), last);

    /// <summary>
    /// Looks who has gone on to something else on purpose, before anything is done about it. The game resets an animation to the standing idle or
    /// to nothing, and a new body plays what they were in before Plappy took over. Anything else, after the animation had settled, is another
    /// emote or pose, or another plugin's doing. After an emote that plays once they come back (<see cref="Detour"/>); whether you do now.
    /// </summary>
    public bool Watch(long now)
    {
        var back = false;
        foreach (var person in people)
        {
            if (person.Index < 0 || person.State != Readiness.Ready)
                continue;
            if (Shows(person))
            {
                // Back by themselves, as after a clap while sitting, it is as settled as before: they may clap again at once.
                if (person.ShownSince == 0 || person.OffSince != 0 && person.Detour == null)
                    person.ShownSince = now;
                // Not later: the game may change it a moment before the timeline.
                if (now - person.ShownSince < SettleTime)
                    person.Loop = player.Loop(person.Index);
                // Played again by themselves: as back as after the detour is over.
                back |= person.You && person.Detour != null;
                person.Detour = null;
                continue;
            }
            if (person.Detour == null && (person.ShownSince == 0 || (person.OffSince == 0 ? now : person.OffSince) - person.ShownSince < SettleTime))
                continue;
            var playing = player.Playing(person.Index);
            var loop = player.Loop(person.Index);
            var idle = playing == 0 || playing == person.Instead || Detour.Rests(book.KeyOf(playing), loop.Mode == CharacterModes.Normal) ||
                book.Plays(playing, AnimPaths.BaseKey(person.Key) + "_end") ||
                loop == person.Loop && Sitting.Any(key => book.Plays(playing, key));
            if (person.Detour == null)
            {
                var overruled = player.Overruled(person.Index);
                if (idle && !overruled)
                    continue;
                log.Debug($"{person.Name} went on to timeline {playing}; the animation leaves them alone.");
                person.Detour = new Detour(overruled);
                player.Yield(person.Index);
            }
            else if (person.Detour.Over(loop.Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop && loop != person.Loop, idle, now))
            {
                log.Debug($"{person.Name} is done with it; the animation goes on for them.");
                person.Detour = null;
                // As at the start: their own emote gets its time to arrive.
                (person.ShownSince, person.OffSince) = (0, now);
                back |= person.You;
            }
        }
        return back;
    }

    /// <summary>
    /// A new round begins, before anyone's clip goes by the shared clock again. One that Slappy still plays goes on: it takes its own time.
    /// </summary>
    public void NextRound(long now)
    {
        // One that is over isn't looked at any more, and may have been at Slappy's speed until then.
        foreach (var person in people)
            if (person.Once.Over || !player.Unfinished(person.Index))
                person.Once.Next(now);
    }

    /// <summary>Why one of the person's clips isn't safe on their body as it is now, or null.</summary>
    private string? Problem(Participant person) => person.Files!.Paps.Values.Select(file => player.Problem(person.Index, file)).FirstOrDefault(why => why != null);

    /// <summary>
    /// Keeps the animation going on everyone, <paramref name="elapsed"/> seconds into it and <paramref name="rate"/> times as fast as it was
    /// made. Whoever's own emote isn't playing it after a moment gets it from here, on this screen, unless they went on to something else
    /// (<see cref="Watch"/>).
    /// </summary>
    public void Play(double elapsed, float rate, long now, bool force, OwnEmote? emote)
    {
        player.Tick();
        // Whoever joins in goes last, by where the others are in this frame.
        foreach (var person in people.OrderBy(person => player.Joins(person.Index)))
        {
            // A partner of the cast's has no emote of their own on the way, in GPose nobody has.
            var forced = force || person.Cast != null;
            if (!forced && (person.Index < 0 || person.State != Readiness.Ready || person.Detour != null))
                person.Once.Away(now);
            if (person.Index < 0 || person.State != Readiness.Ready || person.Files is not { } files || book.Timeline(person.Key) is not { } timeline)
                continue;
            var character = player.At(person.Index);
            var drawn = ActorPlayer.Skeleton(character) != null;
            var redrawn = drawn && person.Undrawn;
            person.Undrawn = !drawn;
            var on = Shows(person);
            // Wait for the new body before asking again. Its time spent undrawn doesn't count against the request.
            if (drawn && person.You && emote != null && person.Detour == null && person.Ground == null && !player.Holds(person.Index) &&
                AnimPaths.PoseOf(person.Key).Posture == Posture.Emote && emote.Ask(timeline, on, now, character->Mode, redrawn))
            {
                person.OffSince = now;
                on = Shows(person);
            }
            if (on)
                person.OffSince = 0;
            else if (person.OffSince == 0)
                person.OffSince = now;
            // Drawn again, the clip starts over though it still shows, at a speed Slappy may set: it joins in too.
            if (redrawn)
                person.Prop.Reset();
            var late = on && drawn && person.Detour == null && player.Holds(person.Index) && person.Prop.Due(player.PropStands(person.Index, files.Extra.Keys), now);
            // Whoever comes back joins in where the others are by then, also when their speed has changed meanwhile.
            if ((!on || redrawn || late) && people.Find(other => other != person && other is { Index: >= 0, Detour: null, OffSince: 0 }) is { } leads)
                player.Follow(person.Index, leads.Index);
            if (person.Detour != null)
                continue;
            // Held from here already, there is no emote of their own to wait for.
            var ours = forced || player.Holds(person.Index);
            var (begin, keep) = (!on && (ours || now - person.OffSince > OwnTime), on);
            if (!timeline.Loops)
            {
                // A start would come to nothing, and be used up for this round.
                if (!drawn)
                {
                    if (on)
                        person.Once.Away(now);
                    continue;
                }
                var clip = player.Playing(person.Index, files.Main);
                var step = person.Once.Step(on, clip, ours, elapsed + person.Lead, now);
                (begin, keep) = (step == OnceStep.Start, step == OnceStep.Keep);
                // Drawn again in the middle of it, it has come back without a start from here.
                if (keep && clip != null && player.Lost(person.Index) && Problem(person) == null)
                    player.HoldAgain(person.Index);
            }
            if (begin || late)
            {
                // Checked again: they may have been redrawn into another body since.
                if (Problem(person) == null)
                {
                    if (!player.Holds(person.Index))
                        person.Instead = player.Playing(person.Index);
                    if (!late)
                        person.Prop.Reset();
                    if (timeline.Loops)
                        player.Force(person.Index, timeline.Id);
                    else
                        player.Restart(person.Index, timeline.Id);
                    person.OffSince = now;
                    person.ShownSince = 0;
                }
                continue;
            }
            if (!keep)
                continue;
            player.Keep(person.Index, files.Main, elapsed, rate, person.Lead, timeline.Loops,
                people.Find(other => other != person && other is { Index: >= 0, Detour: null, OffSince: 0 } && player.OwnPace(other.Index))?.Index ?? -1);
            player.KeepProps(person.Index, files.Main, timeline.Loops);
        }
        if (now < nextLook)
            return;
        nextLook = now + 2000;
        foreach (var person in people)
        {
            if (person is not { State: Readiness.Ready, Files: { } files } || person.Index < 0 || Wanted(person, files) is not { } wanted)
                continue;
            person.Wants = wanted;
            // Not what was refused: that is never there, so they would be drawn again at every look.
            bool Missing(KeyValuePair<string, string> pair) => person.Refused?.Contains(pair.Key) != true && !PenumbraLink.SameFile(penumbra.Resolve(pair.Key, person.Index), pair.Value);
            // A sync plugin that got new data for someone may have made their collection anew, and a mod that had the files on by itself may have
            // been switched off or to another option: put the files back. What plays stays what was started. A sound is no reason to draw
            // them again, so muting now doesn't count here.
            var lost = !person.OwnCollection && wanted.Any(pair => !IsSound(pair.Key) && Missing(pair));
            // The mute setting changed: other sounds go on, or the silent one comes off. The game loads a sound as it plays, so no redraw.
            var sounds = person.PutOn is { } put ? !Same(Sounds(wanted), Sounds(put)) : Sounds(wanted).Any(Missing);
            if (!lost && !sounds)
                continue;
            if ((person.OwnCollection ? person.Collection : From(person)) is not { } collection)
                continue;
            var moved = false;
            // Without the collection a sync plugin gave them, they may be on someone else's now.
            if (!person.OwnCollection && Clash(person, collection, wanted))
            {
                // Checked first: one made for them now would look settled the next time, with no files on it.
                if (Problem(person) != null || Alone(person) is not { } copy)
                    continue;
                (moved, collection) = (copy != person.Collection, copy);
                // They are drawn again with it, and at the end without it.
                (person.Changed, person.Address) = (true, objects.GetObjectAddress(person.Index));
            }
            // Someone whose files were there by themselves until now is drawn again at the end, like anyone Plappy put files on.
            if (lost && !person.Changed)
                (person.Changed, person.Address) = (true, objects.GetObjectAddress(person.Index));
            log.Information($"Putting the files back on {person.Name}{(lost ? $", who lost {wanted.First(pair => !IsSound(pair.Key) && Missing(pair)).Key}" : string.Empty)}.");
            if (person.Collection is { } before && before != collection)
                penumbra.Take(before, Tag(person));
            person.Collection = collection;
            var redraw = lost || moved || person.PutOn is { } was && !Same(wanted.Where(pair => !IsSound(pair.Key)), was.Where(pair => !IsSound(pair.Key)));
            if (Problem(person) == null && PutOn(person, collection, wanted) && redraw)
                penumbra.Redraw(person.Index);
        }

        static bool IsSound(string path) => path.EndsWith(".scd", StringComparison.Ordinal);
        static IEnumerable<KeyValuePair<string, string>> Sounds(IEnumerable<KeyValuePair<string, string>> files) => files.Where(pair => IsSound(pair.Key));
        static bool Same(IEnumerable<KeyValuePair<string, string>> one, IEnumerable<KeyValuePair<string, string>> other) =>
            one.OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(other.OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }

    private bool PutOn(Participant person, Guid collection, Dictionary<string, string> files)
    {
        if (!penumbra.Put(collection, Tag(person), files))
            return false;
        person.PutOn = files;
        person.Refused = [.. files.Where(pair => !PenumbraLink.SameFile(penumbra.Resolve(pair.Key, person.Index), pair.Value)).Select(pair => pair.Key)];
        if (person.Refused.Count > 0)
            log.Information($"Penumbra doesn't load {person.Refused.Count} of the animation's files on {person.Name}, such as {files[person.Refused.First()]}.");
        return true;
    }

    /// <summary>
    /// Draws everyone but the host at their spot from the host's (<see cref="Anchor"/>). <paramref name="heels"/>: you are placed by Simple Heels, and the
    /// others usually are by their own, so theirs are only corrected when that hasn't happened after a while. <paramref name="turnYou"/>: you may
    /// be turned too, which everyone sees.
    /// </summary>
    public void PlaceAll(Participant host, float? height, bool heels, bool turnYou, long now)
    {
        if (Anchor(host, height, out var hostYaw) is not { } at)
            return;
        foreach (var person in people)
        {
            if (person == host || person.Index < 0 || person.You && heels || Place(player.At(person.Index), out var yaw) is not { } here)
                continue;
            var (spot, turn) = LineUp.Spot(at, hostYaw, person.Place);
            var off = Vector3.Distance(here, spot);
            if (off < .01f && Math.Abs(LineUp.Wrap(turn - yaw)) < .01f || !LineUp.CanShift(here, spot, at))
            {
                // Written every frame once it began: the game puts them back as it moves them.
                if (person.MisplacedSince != long.MinValue)
                    person.MisplacedSince = 0;
                continue;
            }
            if (person.MisplacedSince == 0)
                person.MisplacedSince = now;
            if (heels && person.MisplacedSince != long.MinValue && now - person.MisplacedSince < PlaceTime)
                continue;
            person.MisplacedSince = long.MinValue;
            var character = player.At(person.Index);
            // The game draws them the way they face, every frame, so a turn has to be a real one to last.
            if ((!person.You || turnYou) && Math.Abs(LineUp.Wrap(turn - yaw)) > .002f)
            {
                var faced = character->GameObject.Rotation;
                var facing = LineUp.Wrap(faced + turn - yaw);
                character->GameObject.SetRotation(facing);
                // Turned by themselves since: that is the way to give back.
                person.Turned = (person.Turned is { } turned && Math.Abs(LineUp.Wrap(faced - turned.Now)) < .01f ? turned.Before : faced, facing);
            }
            character->GameObject.DrawObject->Object.Position = spot;
            character->GameObject.DrawObject->Object.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn);
        }
    }

    /// <summary>Has someone face the way they did before, unless they have turned since.</summary>
    private void TurnBack(Participant person)
    {
        if (person.Turned is { } turned && player.At(person.Last) is var character && character != null && Math.Abs(LineUp.Wrap(character->GameObject.Rotation - turned.Now)) < .01f)
            character->GameObject.SetRotation(turned.Before);
        person.Turned = null;
    }

    /// <summary>Puts a role's own file where the person's body loads it; whether anything had to change, or null when that didn't work.</summary>
    private bool? Put(Participant person)
    {
        if (Wanted(person, person.Files!) is not { } wanted)
            return null;
        person.Wants = wanted;
        var missing = wanted.Where(pair => !PenumbraLink.SameFile(penumbra.Resolve(pair.Key, person.Index), pair.Value)).Select(pair => pair.Value).ToList();
        var shared = From(person);
        var clash = shared is { } here && Clash(person, here, wanted);
        if (missing.Count == 0 && (person.Cast == null || !clash))
            return false;
        if (shared is not { } collection)
            return null;
        // Penumbra's empty collection takes no files.
        var alone = clash || collection == Guid.Empty;
        if (alone)
        {
            if (Alone(person) is not { } copy)
                return null;
            collection = copy;
        }
        person.Collection = collection;
        if (!PutOn(person, collection, wanted))
            return null;
        // The ground pose is loaded as they sit down, so it alone is no reason to draw them again, unless they sit there already.
        return alone || missing.Any(file => file != person.Ground) || book.Plays(player.Playing(person.Index), GroundSit.Key);
    }

    /// <summary>Whom <see cref="Put"/> will have to give a collection of their own, before anyone has files on: it goes through them in this order.</summary>
    private HashSet<Participant> Parting()
    {
        var parting = new HashSet<Participant>();
        var on = new Dictionary<Participant, Guid?>();
        foreach (var person in people)
        {
            if (person.Index < 0 || person.Files is not { } files || Wanted(person, files) is not { } wanted || From(person) is not { } shared)
                continue;
            var parts = shared == Guid.Empty || Clash(person, shared, wanted, on);
            if (parts)
                parting.Add(person);
            on[person] = parts ? null : shared;
        }
        return parting;
    }

    /// <summary>
    /// Whether someone else on a collection needs another file where the person needs one of <paramref name="wanted"/>. Then the later one gets a
    /// collection of their own (<see cref="Alone"/>). That goes for someone whose files were there already, too. A partner of the cast's gets it
    /// also before the other has any files on: one made for the other would come to both, since Penumbra may take the partner for them.
    /// <paramref name="on"/>: the collection some of the others will have by then, null for one of their own.
    /// </summary>
    private bool Clash(Participant person, Guid shared, Dictionary<string, string> wanted, Dictionary<Participant, Guid?>? on = null) => people.Any(other => other != person &&
        (on != null && on.TryGetValue(other, out var there) ? there : other.Collection ?? (person.Cast != null || other.State != Readiness.NoFile ? From(other) : null)) == shared &&
        // Their body is away while they are drawn again, but their files stay on.
        other.Files is { } files && (Wanted(other, files) ?? other.Wants) is { } theirs &&
        theirs.Any(pair => wanted.TryGetValue(pair.Key, out var mine) && !PenumbraLink.SameFile(mine, pair.Value)));

    /// <summary>
    /// The collection a person's files come from. A partner who got one of their own in an earlier animation still has it: Penumbra would name
    /// the one assigned to their name instead, where files put on wouldn't reach them.
    /// </summary>
    private Guid? From(Participant person) => person.Cast is { } partner && cast.CollectionOf(partner) is { } own ? own : penumbra.CollectionOf(person.Index);

    /// <summary>A collection of the person's own, with what they wear now, in place of the one they share; null when that didn't work.</summary>
    private Guid? Alone(Participant person)
    {
        if (!person.OwnCollection)
            person.SharedCollection = From(person);
        // One the cast gives stays theirs after the animation.
        if ((person.Cast is { } partner ? cast.Own(partner) : penumbra.CopyOf(person.Index, $"Plappy {person.Name}", false)) is not { } copy)
            return null;
        person.OwnCollection = person.Cast == null;
        return copy;
    }

    /// <summary>Which files the person needs where; null while they aren't drawn as someone who can take part.</summary>
    private Dictionary<string, string>? Wanted(Participant person, RoleFiles files)
    {
        if (ActorPlayer.Body(player.At(person.Index)) is not { } race)
            return null;
        var wanted = new Dictionary<string, string>(files.Extra, StringComparer.Ordinal);
        foreach (var (key, file) in files.Paps)
            wanted[book.PapPath(race, key)] = file;
        if (person.Ground is { } ground)
            wanted[book.PapPath(race, GroundSit.Key)] = ground;
        if (!SilentSound.Mute(wanted, files, Muted))
            log.Debug("Could not write the silent sound to Penumbra's folder.");
        return wanted;
    }

    private string Tag(Participant person) => $"role {people.IndexOf(person)}";

    /// <summary>Everything back as it was: the timelines let go, the files off, and everyone who had some drawn again.</summary>
    /// <param name="owe">Whether another begins at once, which may draw them again itself (<see cref="OwedRedraws"/>).</param>
    public void End(bool owe, Action<Participant> endLocalLoop)
    {
        // Those last whose place someone else has by now: that may be another of these, whose hold isn't to be forgotten.
        foreach (var person in people.OrderBy(Replaced))
        {
            var replaced = Replaced(person);
            if (replaced)
                player.Forget(person.Last);
            else
            {
                player.Release(person.Last);
                if (person is { You: true, Last: 0, Detour: null })
                    endLocalLoop(person);
                TurnBack(person);
            }
            if (person.Collection is { } collection)
            {
                if (person.OwnCollection)
                    penumbra.Delete(collection);
                else
                    penumbra.Take(collection, Tag(person));
            }
            if (!replaced && person.Changed && person.Address != 0 && objects.GetObjectAddress(person.Last) == person.Address)
            {
                // Whoever loses a collection of their own gets another look with it, not only other files.
                if (owe && !person.OwnCollection)
                    redraws.Owe(person.Last, person.Address, () => Resume(person));
                else
                {
                    penumbra.Redraw(person.Last);
                    redraws.Settled(person.Last);
                }
            }
            if (!replaced)
                Resume(person);
        }
        people.Clear();

        void Resume(Participant person)
        {
            if (person.Was is { } was)
                player.ResumeLater(person.Last, was.Timeline, was.Size, id => book.KeyOf(id) is { } key && book.Timeline(key) is { Loops: true }, person.Files is { } files ? player.Length(files.Main) : 0);
        }

        // The address doesn't tell: the game gives it again with the place.
        bool Replaced(Participant person) => person.Last >= ActorPlayer.FirstGPose &&
            (cast.Of(person.Last) != person.Cast || objects.GetObjectAddress(person.Last) != person.Address) ||
            person.Entity is { } entity && objects[person.Last]?.EntityId != entity;
    }
}
