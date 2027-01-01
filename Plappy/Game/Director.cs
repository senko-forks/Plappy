using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>
/// Runs one animation at a time: on you alone, in GPose on your party, friends and partners Plappy adds, outside it on you and such partners, or shared
/// with people Slappy is connected to. Shared, it invites them, waits until everyone has their files, starts everybody at once and stops with the
/// first who moves. Framework thread only.
/// </summary>
internal sealed unsafe partial class Director(Configuration config, LibraryStore library, EmoteBook book, PenumbraLink penumbra, ModLibrary mods, SlappyLink slappy, HeelsLink heels, Cast cast,
    ActorPlayer player, GroundSit ground, MoveKeys keys, HeelsPoseEditor poseEditor, IObjectTable objects, IClientState client, ICondition conditions, IPluginLog log)
{
    private enum Kind
    {
        Solo,
        GPose,

        /// <summary>
        /// Outside GPose with partners of the cast's, whom only this screen shows. You, when you are in it, play as in <see cref="Solo"/>, and are
        /// never written to a place: only the partners are.
        /// </summary>
        World,
        Shared,
    }

    /// <summary>
    /// An animation with a cast that waits until everyone is there: a partner's body, which their files depend on, is only known once they are drawn.
    /// </summary>
    /// <param name="Partners">The cast's partner for each role; null for you and for the others in the scene.</param>
    /// <param name="Added">Those of them that came for this animation.</param>
    private sealed record Casting(PairAnimation Animation, IReadOnlyList<CastPick> Picks, DpsPlan? Plan, string[] Names, CastActor?[] Partners, List<CastActor> Added);

    // Moving farther than this from where it began ends it. Sit can move the starting spot onto a chair.
    private const float MovedAway = .1f;
    private const long FailureShown = 4000, CarrierRepeat = 9000, FindRepeat = 1500, SendRetry = 6000, HeightRepeat = 500, HoldTime = 5000, DrawLimit = 10_000;
    // Slappy is back at its relay within 2 to 4 seconds, and names everyone again a little later.
    private const long Patience = 8000;
    private const string Lost = "Slappy & Grabby lost its connection.";
    // Emotes hardly anyone plays, whose files stand in for a partner's while the sync plugins carry them. Upper body ones: they play over a
    // pose without ending it.
    private static readonly string[] Carriers = ["emote/u_make_act", "emote/u_act_emot04", "emote/u_act_emot07", "emote/u_act_emot14", "emote/u_act_emot19"];

    private Stage? stage;
    private Casting? casting;
    private Kind kind;
    private PairSession? session;
    private OwnEmote? own;
    private string? inheritedChair;
    private bool ownFailed, realEmotesInRun;
    private Vector3 began;
    private bool startedOn;
    // When everyone of a casting was there, but for a redraw.
    private long gatheredAt;
    private long startAt;
    private Pace pace;
    // Seconds until an emote that plays once is over (0 for a loop), and whether it then starts over.
    private double length;
    private bool repeats;
    private int round;
    private LineUp? lineUp;
    private bool linedUp;
    private bool lineUpFailed;
    private string sent = string.Empty;
    private (int Token, string[] Uids)? relay;
    private long relayUntil;
    private long unsentSince;
    // Since when Slappy has had no connection; 0 while it has one.
    private long lostSince;
    // The list of people that was last gone through, by Slappy's count.
    private int askedLast;
    // The GPose copies of the people held, which Slappy would start over.
    private int[] copies = [];
    private long nextCopies;
    // The partners the picture job had added.
    private readonly List<CastActor> pictured = [];
    // Outside GPose: partners an animation brought, who go with it, and when. Those the user added stay.
    private readonly List<CastActor> visiting = [];
    private long visitOver;
    // How long they wait for the next of the playlist's, which may use them again.
    private const long VisitWait = 3000;
    // In GPose, your copy there and who else is: the window asks for them several times a frame, and Penumbra is asked each time.
    private int? yourCopy;
    private List<(CastPick.Actor Pick, string Name)>? inScene;
    private readonly Invitations invitations = new();
    private long nextCarrier;
    private long nextHeight;
    private readonly Dictionary<string, Task<(string, IReadOnlyDictionary<string, string>)?>> finding = [];
    // By the places in the stage's people; each leaves the list as it starts.
    private readonly List<DpsLink> dps = [];
    private bool dpsGuessed;
    private (Guid Collection, string Tag)? carrierMod;
    private readonly OwedRedraws redraws = new(penumbra, objects);
    private readonly SpeedCarry carry = new();

    /// <summary>What plays, or is about to.</summary>
    public string? Title { get; private set; }

    /// <summary>The library's entry, when it was started from here.</summary>
    public string? PlayingId { get; private set; }

    public bool Active => stage != null || casting != null;

    // What the partner who left goes on to, and until when their invitation is waited for: as long as SpeedCarry waits for it.
    private const long SwitchWait = 30_000;
    private (string Title, long Until)? switching;

    /// <summary>What a partner who left is switching to, while nothing plays and their invitation is still to come; else null.</summary>
    public string? SwitchingTo => !Active && switching is { } next && Now < next.Until ? next.Title : null;

    public bool Started => startedOn;

    public bool Shared => session != null;

    /// <summary>Whether it plays outside GPose with partners whom only this screen shows.</summary>
    public bool OnlyHere => Active && kind == Kind.World;

    // Whether everyone in it was picked, as in GPose.
    private bool Casts => kind is Kind.GPose or Kind.World;

    // Whether your own character takes part, as itself.
    private bool YouPlay => kind switch
    {
        Kind.GPose => false,
        Kind.World => stage != null ? stage.You != null : casting?.Picks.Any(pick => pick is CastPick.You) == true,
        _ => true,
    };

    public string? MovementLockProblem => !keys.CanLock ? "Movement lock is unavailable in this game version."
        : !Active || !YouPlay || client.IsGPosing ? "Movement lock is available when your character takes part outside GPose." : null;

    private void RefreshMovementLock() =>
        keys.SetLock(config.LockMovement && MovementLockProblem == null && !picturePlayback && player.At(0) != null && Blocked() == null);

    /// <summary>What it is waiting for, or how the last one ended.</summary>
    public string Status { get; private set; } = string.Empty;

    public bool StatusIsProblem { get; private set; }

    /// <summary>Something about a shared animation to know also with the window closed, and whether it is a problem.</summary>
    public event Action<string, bool>? Notice;

    public IReadOnlyList<Participant> People => stage?.People ?? [];

    /// <summary>Seconds into the animation, by its own time: at half the speed, half as many pass.</summary>
    public double Elapsed => startedOn ? pace.Seconds(Now) : 0;

    /// <summary>Whether it is an emote that plays once for everyone: the game takes it off before its clips' end.</summary>
    public bool PlaysOnce => stage is { } on && on.People.All(person => book.Timeline(person.Key) is { Loops: false });

    /// <summary>Moves everyone to <paramref name="seconds"/> into the animation; for the picture job.</summary>
    public void SkipTo(double seconds)
    {
        if (startedOn && session == null)
            pace = pace.SkipTo(seconds, Now);
    }

    public const float MinSpeed = Pace.Slowest, MaxSpeed = Pace.Fastest;

    /// <summary>
    /// The slowest the animation can go. An emote that plays once ends with its timeline: with only its clip slowed down it would be cut off in the
    /// middle. Together with others it stays that way, since everyone's Plappy would have to set the timelines' speed, which nobody tells.
    /// </summary>
    public float SlowestNow => !(player.Timed && session == null) &&
        stage?.People.Any(person => AnimPaths.PoseOf(person.Key).Posture == Posture.Emote && book.Timeline(person.Key) is { Loops: false }) == true ? 1 : MinSpeed;

    /// <summary>What to know about the speeds there are, for the user; null for nothing. Unlike a <see cref="SpeedProblem"/> it can still be set.</summary>
    public string? SpeedNote => SlowestNow > MinSpeed ? "This emote plays once, so it can only go faster." : null;

    /// <summary>How fast the animation goes; 1 as the mod has it. Everyone in it goes at the same speed.</summary>
    public float Speed => startedOn ? pace.Rate : 1;

    /// <summary>Why the speed can't be set now, for the user; null when it can.</summary>
    public string? SpeedProblem => !Active ? "Play an animation first."
        : !startedOn ? "The animation hasn't started yet."
        : kind != Kind.GPose && client.IsGPosing ? "Leave GPose first. The animation goes on outside it."
        : session?.Without(Can.Speed) is { } uid ? $"{(!session.Host ? "Someone" : NameOf(uid) is not "your partner" and var name ? name : "Your partner")}'s Plappy is too old for this."
        : null;

    /// <summary>
    /// Has it go on at another speed from where it is, unless there is a <see cref="SpeedProblem"/>. Someone who joined asks the host, and
    /// <see cref="Speed"/> follows once the host has told everyone.
    /// </summary>
    public void SetSpeed(float speed)
    {
        if (SpeedProblem != null || float.IsNaN(speed))
            return;
        speed = Math.Max(Pace.Fit(speed), SlowestNow);
        if (session != null)
        {
            session.Turn(speed, Now);
            pace = session.Pace;
        }
        else if (speed != pace.Rate)
            pace = pace.Turn(speed, Now);
    }

    /// <summary>Whether another plugin sets the speed of a clip in it right now: Slappy's DPS speed, or its climax.</summary>
    public bool PacedElsewhere => startedOn && stage is { } on && on.People.Any(person => person.Index >= 0 && on.Shows(person) && player.Paced(person.Index));

    /// <summary>Whom Slappy was last told the animation's speed for, by object index; nobody where its calls don't take one.</summary>
    public int[] Named { get; private set; } = [];

    // Whose clips go at the animation's speed.
    private int[] kept = [];

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Has who is in GPose looked up again: they are the same only until the game's next update.</summary>
    public void LookAgain() => (yourCopy, inScene) = (null, null);

    /// <summary>Your own object index: in GPose, your copy there.</summary>
    public int YourIndex() => client.IsGPosing ? yourCopy ??= YourCopy() : objects.LocalPlayer == null ? -1 : 0;

    private int YourCopy()
    {
        var name = objects.LocalPlayer?.Name.TextValue;
        var byName = -1;
        for (var index = 200; index < 240; index++)
        {
            if (player.At(index) == null || cast.Of(index) != null)
                continue;
            if (penumbra.ParentOf(index) == 0)
                return index;
            if (byName < 0 && name != null && objects[index]?.Name.TextValue == name)
                byName = index;
        }
        return byName;
    }

    /// <summary>Your collection in Penumbra, also while an animation has you on one made for it, which knows none of your options.</summary>
    public Guid? YourCollection => stage?.You is { OwnCollection: true, SharedCollection: { } yours } ? yours : penumbra.CollectionOf(0);

    /// <summary>The files a role needs on someone's body, or why there are none.</summary>
    public (RoleFiles? Files, string Problem) FilesFor(AnimRole role, Race race, Race? partner)
    {
        if (mods.Root is not { } root || mods.Mod(role.Mod) is not { } mod)
            return (null, $"The mod for {role.Name} isn't installed any more.");
        var current = YourCollection is { } collection ? penumbra.Options(collection, role.Mod) : null;
        try
        {
            var folder = Path.Combine(root, role.Mod);
            var files = OptionPick.Files(mod, folder, role, race, partner, current);
            if (files != null && files.Paps.Values.Any(file => !File.Exists(file)))
            {
                files = OptionPick.Files(mod, folder, role, race, partner, current, File.Exists);
                if (files == null)
                    return (null, $"{mod.Name} is missing a file.");
            }
            return files == null ? (null, $"{mod.Name} has no animation for {role.Name}.")
                : book.Timeline(files.Key) == null ? (null, $"The game has no animation called {files.Key}.")
                : (files, string.Empty);
        }
        catch (ArgumentException e)
        {
            log.Warning(e, $"A path of {role.Mod} isn't one.");
            return (null, $"{mod.Name} has a broken file path.");
        }
    }

    /// <summary>Plays one role on you alone; why not, or null.</summary>
    public string? PlaySolo(PairAnimation animation, int role) => StartSolo(animation, role)?.Why;

    /// <summary><see cref="PlaySolo"/>, with what would help when it is refused.</summary>
    /// <param name="repeat">For the test tool: whether an emote that plays once repeats, this time, in place of the setting.</param>
    public Refusal? StartSolo(PairAnimation animation, int role, bool? repeat = null)
    {
        var refused = Begin(animation, Kind.Solo, role, [], null);
        if (refused == null && repeat is { } again)
            repeats = again && length > 0;
        return refused;
    }

    /// <summary>Whether what plays begins again after its length.</summary>
    public bool Repeats => stage != null && repeats;

    /// <summary>
    /// For the picture job: plays it on your GPose copy and copies of you; why not, or null. Partners this animation has no
    /// role for leave first, or they would be in the picture too: those added for earlier pictures, and any that stood there before, whom the
    /// next animation that names them adds again.
    /// </summary>
    public string? PlayForPicture(PairAnimation animation, int role, DpsPlan? plan)
    {
        List<CastPick> picks = [.. animation.Roles.Select((_, i) => i == role ? new CastPick.You() : (CastPick)new CastPick.New(new CastSource(CastKind.You)))];
        var seats = Seats(picks, YourIndex());
        foreach (var idle in cast.Actors.Where(actor => !seats.Any(seat => seat.Standing == actor.Id)).ToList())
        {
            cast.Remove(idle);
            pictured.Remove(idle);
        }
        if (PlayCast(animation, picks, plan) is { } why)
            return why;
        picturePlayback = true;
        pictured.AddRange(casting!.Added);
        return null;
    }

    /// <summary>The object indexes of Plappy's partners that stand in GPose now, for the picture job's trial run.</summary>
    public int[] Standing() => [.. cast.Actors.Where(actor => actor.Index >= 0).Select(actor => actor.Index)];

    /// <summary>Removes the partners that were added for pictures.</summary>
    public void RemovePictured()
    {
        pictured.ForEach(cast.Remove);
        pictured.Clear();
    }

    /// <summary>
    /// Plays it on whoever is picked for each role, with these DPS or without; why not, or null. In GPose that is whoever <see cref="MayPlay"/>,
    /// outside it you and partners of Plappy's, without DPS. Partners that aren't there yet are added first, and stay after it.
    /// </summary>
    public string? PlayCast(PairAnimation animation, IReadOnlyList<CastPick> picks, DpsPlan? plan) => StartCast(animation, picks, plan)?.Why;

    /// <summary><see cref="PlayCast"/>, with what would help when it is refused.</summary>
    public Refusal? StartCast(PairAnimation animation, IReadOnlyList<CastPick> picks, DpsPlan? plan)
    {
        // What can be known is looked at before anything is stopped: refused, this leaves what plays alone. Whether partners can be added is the
        // cast's to say: you and others in the scene need none.
        var world = !client.IsGPosing;
        if (world && Blocked() is { } busy)
            return new Refusal(busy, Cause.Passing);
        if (CastPlan.Problem(picks) is { } problem)
            return new Refusal(problem, Cause.Flaw);
        if (picks.Count != animation.Roles.Count)
            return new Refusal("Pick someone for every role.", Cause.Flaw);
        if (!penumbra.Ready)
            return new Refusal("Penumbra isn't running.", Cause.Passing);
        if (animation.Roles.Find(role => mods.Mod(role.Mod) == null) is { } lost)
            return Lacks($"The mod for {lost.Name} isn't installed any more.");
        // Whoever takes their place in the scene is someone else.
        if (!picks.OfType<CastPick.Actor>().All(Holds))
            return new Refusal("Someone you picked has left the scene.", Cause.Flaw);
        if (world && picks.OfType<CastPick.Actor>().Any(pick => cast.Of(pick.Index) == null))
            return new Refusal("Outside GPose, only you and partners Plappy added can take part.", Cause.Flaw);
        if (Ineligible(picks) is { } ineligible)
            return ineligible;
        var you = YourIndex();
        if (picks.Any(pick => pick is CastPick.You) && ActorPlayer.Body(player.At(you)) == null)
            return NoBody(you);
        // A partner from a preset, a file or a design as it was before makes room for the one asked for now, unless it is picked itself.
        var leaving = cast.Actors.Where(actor => !cast.Fits(actor, you) &&
            picks.OfType<CastPick.New>().Any(pick => pick.Source == actor.Source) && !picks.OfType<CastPick.Actor>().Any(pick => pick.Index == actor.Index)).ToList();
        // Those still on the way for what is stopped now go with it.
        leaving.AddRange((casting?.Added ?? []).Where(OnTheWay).Except(leaving));
        if (cast.Refuses([.. Seats(picks, you, leaving).Select(seat => seat.Spawn).OfType<CastSource>()], leaving, you) is { } refusal)
            return refusal;
        // The exact timeline isn't known until the cast is drawn. A mixed set of variants cannot promise a chair.
        var nextRole = world ? animation.Roles.Where((_, i) => picks[i] is CastPick.You).FirstOrDefault() : null;
        var nextKey = nextRole != null && nextRole.Keys().All(key => AnimPaths.PoseOf(key).Posture == Posture.Chair) ? nextRole.Key : null;
        Finish(string.Empty, owe: true, follows: true, nextKey: nextKey);
        foreach (var partner in leaving)
        {
            // Whoever comes next may get their place, and their address with it.
            redraws.Settled(partner.Index);
            cast.Remove(partner);
        }
        var seats = Seats(picks, you);
        var added = new List<CastActor>();
        var partners = new CastActor?[picks.Count];
        for (var i = 0; i < seats.Count; i++)
        {
            if (seats[i].Spawn is not { } source)
            {
                partners[i] = picks[i] is CastPick.Actor picked ? cast.Of(picked.Index) : cast.Actors.FirstOrDefault(actor => actor.Id == seats[i].Standing);
                continue;
            }
            (partners[i], var why) = cast.Add(source, you);
            if (partners[i] is not { } partner)
            {
                added.ForEach(cast.Remove);
                EndLocalLoop(null, null);
                return new Refusal(why!, ActorPlayer.Skeleton(player.At(you)) == null ? Cause.Passing : Cause.User);
            }
            added.Add(partner);
        }
        if (world)
            visiting.AddRange(added);
        casting = new Casting(animation, picks, plan, [.. picks.Select((pick, i) => pick is CastPick.You ? "You" : partners[i]?.Label ?? NameOf((CastPick.Actor)pick))], partners, added);
        // Its files go on within a few frames, unless someone is still to be added: that can take long.
        redraws.Pay(partners.Any(partner => partner is { Stage: not CastStage.Ready }) ? null : [.. picks.Select((pick, i) => pick is CastPick.Actor actor ? actor.Index : partners[i]?.Index ?? you)]);
        Start(world ? Kind.World : Kind.GPose, animation.Name);
        PlayingId = animation.Id;
        return null;
    }

    private static bool OnTheWay(CastActor partner) => partner.Stage is CastStage.Reading or CastStage.Waiting;

    /// <summary>Which roles the partners who are there already take. Someone picked from the scene isn't free for another role.</summary>
    /// <param name="leaving">Partners who don't count any more.</param>
    private IReadOnlyList<CastSeat> Seats(IReadOnlyList<CastPick> picks, int you, IReadOnlyCollection<CastActor>? leaving = null) =>
        CastPlan.Assign(picks, [.. cast.Actors.Where(actor => actor.Stage != CastStage.Failed && cast.Fits(actor, you) && leaving?.Contains(actor) != true &&
            !picks.OfType<CastPick.Actor>().Any(pick => pick.Index == actor.Index)).Select(actor => (actor.Id, actor.Source))]);

    /// <summary>Whether someone picked from the scene is still there.</summary>
    public bool Holds(CastPick.Actor pick) => pick.Index >= 0 && pick.Matches((nint)player.At(pick.Index), cast.Of(pick.Index)?.Id);

    private Refusal? Ineligible(IReadOnlyList<CastPick> picks) => picks.OfType<CastPick.Actor>().Any(pick => !MayPlay(pick.Index))
        ? new Refusal("Of the people around you, only your party and friends can take part.", Cause.Flaw) : null;

    /// <summary>
    /// Whether someone in the scene may be animated: not another player who is neither in your party nor a friend, nor a copy of one that another
    /// plugin made. Whose copy an actor is, Penumbra knows. Who can't be told for sure may not.
    /// </summary>
    public bool MayPlay(int index)
    {
        if (cast.Of(index) != null || index == YourIndex())
            return true;
        var actor = player.At(index);
        var root = Root(index);
        if (actor == null || player.At(root) is var original && original == null)
            return false;
        if (root == 0)
            return true;
        var name = actor->GameObject.NameString;
        // Copied from nobody, as a character another plugin made up, or Penumbra has lost whom: then it goes by the name.
        if (root is >= 200 and < 240)
            return !Enumerable.Range(1, 199).Any(at => Acquaintances.Stranger(player.At(at)) && player.At(at)->GameObject.NameString == name);
        // Another name: whoever it was copied from left, and someone else has their place in the game.
        return original->GameObject.NameString == name && !Acquaintances.Stranger(original);
    }

    /// <summary>
    /// The adults in GPose who can take part (<see cref="MayPlay"/>), but for you and Plappy's own partners, by name; those of one name are
    /// numbered. Nobody outside GPose, where the others are people of their own.
    /// </summary>
    public List<(CastPick.Actor Pick, string Name)> InScene() => inScene ??= client.IsGPosing ? Scene() : [];

    private List<(CastPick.Actor Pick, string Name)> Scene()
    {
        var you = YourIndex();
        var found = new List<(CastPick.Actor, string)>();
        var named = new Dictionary<string, int>();
        for (var index = 200; index < 240; index++)
        {
            var character = player.At(index);
            if (character == null || index == you || cast.Of(index) != null)
                continue;
            var name = NameAt(index);
            // Counted also while they aren't drawn, so nobody's number changes for that.
            if ((named[name] = named.GetValueOrDefault(name) + 1) is > 1 and var number)
                name = $"{name} ({number})";
            if (ActorPlayer.Body(character) != null && MayPlay(index))
                found.Add((new CastPick.Actor(index, (nint)character), name));
        }
        return found;
    }

    public string NameOf(CastPick.Actor pick) => cast.Of(pick.Index)?.Label ?? InScene().Find(actor => actor.Pick == pick).Name ?? NameAt(pick.Index);

    private string NameAt(int index) => objects[index]?.Name.TextValue is { Length: > 0 } name ? name : "Someone";

    /// <summary>Invites people to it: <paramref name="partners"/> holds who takes each role, null for yours.</summary>
    public string? Invite(PairAnimation animation, int role, IReadOnlyList<Peer?> partners, DpsPlan? plan) => StartShared(animation, role, partners, plan)?.Why;

    /// <summary><see cref="Invite"/>, with what would help when it is refused.</summary>
    public Refusal? StartShared(PairAnimation animation, int role, IReadOnlyList<Peer?> partners, DpsPlan? plan)
    {
        if (client.IsGPosing)
            return new Refusal("Leave GPose first, then invite your partner.", Cause.Passing);
        if (slappy.Self == null)
            return new Refusal("Slappy & Grabby isn't connected.", Cause.Passing);
        if (partners.Count != animation.Roles.Count || partners.Where((peer, i) => i != role).Any(peer => peer == null))
            return new Refusal("Pick someone for every role.", Cause.Flaw);
        if (partners.Where((_, i) => i != role).Select(peer => peer!.Uid).Distinct().Count() != partners.Count - 1)
            return new Refusal("Everyone can take one role only.", Cause.Flaw);
        // Known of those in the animation that plays now.
        if (partners.FirstOrDefault(peer => peer != null && session?.Poses(peer.Uid) == true) is { } posing)
            return new Refusal($"{posing.Name} is in GPose.", Cause.Passing);
        return Begin(animation, Kind.Shared, role, partners, plan);
    }

    /// <summary>A mod or a file isn't there, which may pass while the mods are looked through.</summary>
    private Refusal Lacks(string why) => new(why, mods.Settled ? Cause.Flaw : Cause.Passing);

    /// <summary>Why you can't take part, being nobody Plappy plays on now. Not drawn, as for a moment after an animation ends, is not the wrong body.</summary>
    private Refusal NoBody(int you) => you < 0 || ActorPlayer.Skeleton(player.At(you)) == null ? new Refusal("Your character isn't here yet.", Cause.Passing)
        : new Refusal("Only adult player characters can take part.", Cause.User);

    private Refusal? Begin(PairAnimation animation, Kind how, int role, IReadOnlyList<Peer?> partners, DpsPlan? plan)
    {
        if (!penumbra.Ready)
            return new Refusal("Penumbra isn't running.", Cause.Passing);
        if (animation.Roles.Count == 0 || role < 0 || role >= animation.Roles.Count)
            return new Refusal("This animation has no roles.", Cause.Flaw);
        if (Blocked() is { } busy)
            return new Refusal(busy, Cause.Passing);
        // What plays is only stopped once nothing speaks against this one.
        var you = YourIndex();
        if (ActorPlayer.Body(player.At(you)) is not { } race)
            return NoBody(you);
        var mine = Placement.Of(animation.Roles[role]);
        // You first: whoever starts is the one the others line up with.
        var order = Enumerable.Range(0, animation.Roles.Count).OrderBy(i => i != role).ToList();
        if (how == Kind.Solo)
            order.RemoveRange(1, order.Count - 1);
        var races = order.Select(i => i == role ? race : how == Kind.Shared ? ActorPlayer.Body(player.At(partners[i]!.Index)) : null).ToList();
        if (how == Kind.Shared && races.IndexOf(null) is >= 0 and var missing)
            return new Refusal($"{partners[order[missing]]!.Name} isn't near you, or can't take part (adult player characters only).", Cause.Passing);

        var making = new Stage(book, penumbra, redraws, cast, player, objects, log);
        var packets = new List<PacketRole>();
        var kept = how == Kind.Shared ? CapturePositions() ?? StoredPositions : null;
        for (var i = 0; i < order.Count; i++)
        {
            var part = animation.Roles[order[i]];
            var (files, problem) = FilesFor(part, races[i]!, order.Count > 1 ? races[i == 0 ? 1 : 0] : null);
            if (files == null)
                return Lacks(problem);
            var peer = how == Kind.Shared && i > 0 ? partners[order[i]] : null;
            var person = new Participant
            {
                Uid = how != Kind.Shared ? string.Empty : i == 0 ? slappy.Self! : peer!.Uid,
                Name = i == 0 ? "You" : peer?.Name ?? part.Name,
                Key = files.Key,
                Place = Placement.Of(part).From(mine),
                Lead = part.Lead - animation.Roles[role].Lead,
                Role = order[i],
                You = i == 0,
                Index = i == 0 ? you : peer?.Index ?? -1,
                Files = files,
            };
            making.Add(person);
            if (how != Kind.Shared)
                continue;
            if (peer != null && making.Anchor(making.People[0], 0, out var yaw) is { } at && Stage.Place(player.At(peer.Index), out _) is { } there)
            {
                var placedFrom = at;
                if (kept != null && making.Anchor(making.People[0], ShoeHeight(), out _) is { } raised &&
                    CarryInvitePlace(kept, peer.Uid, new Standing(raised, yaw), there) is { } carryPlace)
                    (person.Place, placedFrom) = (carryPlace, raised);
                if (!LineUp.CanShift(there, LineUp.Spot(placedFrom, yaw, person.Place).At, placedFrom))
                    return new Refusal($"{peer.Name} is too far away. Stand closer together first.", Cause.Passing);
            }
            if (FileStamp.Of(files.Main) is not { Length: > 0 and <= PairPacket.MaxFile } stamp || ModLibrary.Hash(files.Main) is not { } hash)
                return Lacks("An animation file couldn't be read.");
            packets.Add(new PacketRole(person.Uid, part.Name, files.Key, hash, stamp.Length, string.Empty, person.Place, person.Lead));
        }

        // Shared, the files only go on once everyone has said yes, which may take long, or never come.
        Finish(string.Empty, owe: how == Kind.Solo, follows: true, nextKey: how == Kind.GPose ? null : making.You?.Key);
        stage = making;
        redraws.Pay([you]);
        Start(how, animation.Name);
        PlayingId = animation.Id;
        Enter(animation, role);
        KeepOwnPosition();
        Set(making, plan, order, races);
        if (how != Kind.Shared)
            return null;
        session = PairSession.Invite(new HostPacket(PairPacket.NewSession(), animation.Name, animation.Source, 0, packets) { Dps = [.. dps], Round = repeats ? (int)Math.Round(length * 1000) : 0, Height = ShoeHeight() }, Now);
        session.Slowest = SlowestNow;
        TellQueue();
        return Tell() is { } why ? Fail(new Refusal(why, Cause.User)) : null;
    }

    /// <summary>Waits until everyone who is picked is there and drawn, then begins.</summary>
    private void Gather(Casting on, long now)
    {
        if (client.IsGPosing != (kind == Kind.GPose) || kind == Kind.World && player.At(0) == null)
        {
            Finish(string.Empty);
            return;
        }
        if (kind == Kind.World && Blocked() is { } busy)
        {
            Finish(busy, true);
            return;
        }
        if (YouPlay && Moved)
        {
            Finish("Stopped: you moved.");
            return;
        }
        if (on.Partners.FirstOrDefault(partner => partner is { Stage: CastStage.Failed }) is { } failed)
        {
            // Removed by the user meanwhile, it just ends.
            if (failed.Removed)
            {
                Finish(string.Empty);
                return;
            }
            cast.Remove(failed);
            Fail(new Refusal(failed.Problem ?? $"{failed.Label} couldn't be added.", failed.Broken ? Cause.Flaw : Cause.User));
            return;
        }
        if (on.Partners.Any(partner => partner is { Stage: not CastStage.Ready }))
        {
            Say(on.Added.Count > 1 ? "Adding the partners…" : "Adding the partner…");
            gatheredAt = now;
            return;
        }
        var indexes = new int[on.Picks.Count];
        for (var i = 0; i < indexes.Length; i++)
        {
            indexes[i] = on.Picks[i] switch
            {
                CastPick.Actor actor => Holds(actor) ? actor.Index : -1,
                CastPick.New => on.Partners[i]!.Index,
                _ => YourIndex(),
            };
            if (player.At(indexes[i]) == null)
            {
                Fail(on.Picks[i] is CastPick.You ? new Refusal("Your character isn't here any more.", Cause.User)
                    : new Refusal($"{on.Names[i]} has left the scene.", on.Picks[i] is CastPick.Actor ? Cause.Flaw : Cause.User));
                return;
            }
        }
        // Someone may be drawn again just now, as after the animation before this one, or get another body from a Glamourer design.
        var patient = now - gatheredAt <= Cast.BodyWait;
        if (Array.FindIndex(indexes, index => patient ? !cast.Settled(index) : ActorPlayer.Skeleton(player.At(index)) == null) is >= 0 and var undrawn)
        {
            if (now - gatheredAt > DrawLimit)
                Fail(new Refusal(on.Picks[undrawn] is CastPick.You ? "Your character isn't drawn." : $"{on.Names[undrawn]} isn't drawn.", Cause.User));
            return;
        }
        var began = Stopwatch.GetTimestamp();
        var problem = Begin(on, indexes);
        Slow("Reading the animation's files", began);
        if (problem != null)
            Fail(problem);
    }

    /// <summary>Notes a step of a start that took long enough to be seen as a stutter, to tell which one it was.</summary>
    private void Slow(string what, long since)
    {
        if (Stopwatch.GetElapsedTime(since).TotalMilliseconds is > 50 and var took)
            log.Information($"{what} took {took:0} ms.");
    }

    // Away from where it began, regardless of where Simple Heels draws you.
    private bool Moved => Vector3.Distance(player.At(0)->GameObject.Position, began) > MovedAway;

    /// <summary>Begins with a cast, with everyone there; why not, or null.</summary>
    private Refusal? Begin(Casting on, int[] indexes)
    {
        // Party membership may have changed while waiting for a partner to load.
        if (Ineligible(on.Picks) is { } ineligible)
            return ineligible;
        if (indexes.Distinct().Count() < indexes.Length)
            return new Refusal("Everyone can take one role only.", Cause.User);
        // The others are placed from the anchor.
        var anchor = CastPlan.Anchor(on.Picks);
        var first = on.Animation.Roles[anchor];
        var order = Enumerable.Range(0, indexes.Length).OrderBy(i => i != anchor).ToList();
        var races = order.Select(i => ActorPlayer.Body(player.At(indexes[i]))).ToList();
        if (races.IndexOf(null) is >= 0 and var unfit)
            return new Refusal(on.Picks[order[unfit]] is CastPick.You ? "Only adult player characters can take part." : $"{on.Names[order[unfit]]} can't take part: only adult player characters.", Cause.User);
        // Files put on one of them would come to the other, and another plugin's actor isn't Plappy's to make someone of their own.
        if (order.Where(i => on.Partners[i] == null).GroupBy(i => Root(indexes[i])).Select(same => same.ToList()).FirstOrDefault(same => same.Count > 1) is [var one, var other, ..])
            return new Refusal($"{on.Names[one]} and {on.Names[other]} are one character to Penumbra, so only one of them can take a role. Add a copy as a partner instead.", Cause.Flaw);
        var spots = GroupSpots.Of(on.Animation, library.Note(on.Animation.Id)?.Places);
        var making = new Stage(book, penumbra, redraws, cast, player, objects, log);
        for (var i = 0; i < order.Count; i++)
        {
            var role = order[i];
            var part = on.Animation.Roles[role];
            var (files, problem) = FilesFor(part, races[i]!, order.Count > 1 ? races[i == 0 ? 1 : 0] : null);
            if (files == null)
                return Lacks(problem);
            making.Add(new Participant
            {
                Name = on.Names[role],
                Key = files.Key,
                Place = spots[role].From(spots[anchor]),
                Lead = part.Lead - first.Lead,
                Role = role,
                You = on.Picks[role] is CastPick.You,
                Cast = on.Partners[role],
                Index = indexes[role],
                Address = (nint)player.At(indexes[role]),
                Files = files,
            });
        }
        // Only now: until then there is still this to end when it can't begin.
        (stage, casting) = (making, null);
        group = (on.Animation, order, spots[anchor]);
        if (YouPlay)
            KeepOwnPosition();
        Say("Getting ready…");
        Set(making, on.Plan, order, races);
        return null;
    }

    /// <summary>The actor Penumbra takes a GPose actor for, by whom it was copied from.</summary>
    private int Root(int index)
    {
        for (var steps = 0; steps < 40 && penumbra.ParentOf(index) is >= 0 and var parent && parent != index; steps++)
            index = parent;
        return index;
    }

    /// <summary>How long an animation takes, and the DPS that go with it; <paramref name="order"/> has the role of each of its people.</summary>
    private void Set(Stage making, DpsPlan? plan, List<int> order, List<Race?> races)
    {
        length = Length(making);
        repeats = length > 0 && (kind == Kind.GPose || config.Repeat);
        if (plan is { Guessed: false } || plan != null && making.People.All(person => ForAdults(person.Files!.Main)))
        {
            var links = plan.Links.Where(link => link.Fits(order.Count)).Take(DpsLink.Most)
                .Select(link => link with { Giver = order.IndexOf(link.Giver), Receiver = order.IndexOf(link.Receiver) });
            dps.AddRange(plan.Guessed ? DpsGuess.OnBodies(links, person => races[person]!.Female) : links);
            dpsGuessed = plan.Guessed;
        }
    }

    /// <summary>
    /// Whether a clip was made on a body Plappy plays on. The guess has seen the clips for your body; someone else's may get another version.
    /// </summary>
    private static bool ForAdults(string pap)
    {
        try { return Race.Of(Havok.PapRace(AnimationFile.Read(pap))) != null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    /// <summary>The body that will play a role, when it is known: yours or your partner's.</summary>
    public Race? BodyFor(bool you, Peer? partner) => ActorPlayer.Body(player.At(you ? YourIndex() : partner?.Index ?? -1));

    /// <summary>The same with a cast, by who is picked for it. What a preset or an MCDF looks like is only known once such a partner is there.</summary>
    public Race? BodyFor(CastPick pick) => ActorPlayer.Body(player.At(pick switch
    {
        CastPick.Actor actor => Holds(actor) ? actor.Index : -1,
        CastPick.New { Source: { Kind: not CastKind.You } source } => cast.Actors.FirstOrDefault(actor => actor.Source == source)?.Index ?? -1,
        _ => YourIndex(),
    }));

    private void Start(Kind how, string title)
    {
        EndPose();
        Run++;
        switching = null;
        carry.Begin(Now);
        kind = how;
        positionScene = (client.TerritoryType, client.IsGPosing);
        picturePlayback = keptJoinPosition = false;
        joinMoves = null;
        Title = title;
        PlayingId = null;
        ForgetEntry();
        realEmotesInRun = false;
        BeginOwn();
        (length, repeats, round) = (0, false, 0);
        startedOn = false;
        gatheredAt = Now;
        lineUp = null;
        linedUp = false;
        lineUpFailed = false;
        (unsentSince, lostSince, askedLast) = (0, 0, -1);
        // Someone who joins is lined up from no offset, not from one they moved themselves by before.
        if (Joined)
            TakeOffset();
        began = player.At(0) is var character && character != null ? character->GameObject.Position : default;
        RefreshMovementLock();
        Say("Getting ready…");
    }

    private void BeginOwn()
    {
        (own, ownFailed) = (new OwnEmote(book), !config.RealEmotes || !YouPlay);
        realEmotesInRun |= !ownFailed;
    }

    /// <summary>Why your character can't take part now, or null. Not for GPose, where only copies play.</summary>
    private string? Blocked() => client.IsPvPExcludingDen ? "Animations don't play in PvP."
        : conditions[ConditionFlag.InCombat] ? "Animations don't play in combat."
        : conditions.Any(ConditionFlag.Unconscious, ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51, ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene,
            ConditionFlag.WatchingCutscene78, ConditionFlag.Crafting, ConditionFlag.PreparingToCraft, ConditionFlag.Gathering, ConditionFlag.Fishing, ConditionFlag.Performing)
            ? "Your character is busy." : null;

    /// <summary>Seconds until everyone's emote is over; 0 when one of them loops, is a still, or isn't known here.</summary>
    private double Length(Stage on)
    {
        var longest = 0.0;
        foreach (var person in on.People)
        {
            if (person.Files is not { } files || AnimPaths.PoseOf(person.Key).Posture != Posture.Emote || book.Timeline(person.Key) is not { Loops: false } || player.Length(files.Main) is not (> 0 and var clip))
                return 0;
            longest = Math.Max(longest, clip - person.Lead);
        }
        // In whole milliseconds, as the others are told.
        return (int)Math.Round(longest * 1000) is >= PairPacket.MinRound and <= PairPacket.MaxRound and var whole ? whole / 1000.0 : 0;
    }

    public void Tick()
    {
        RefreshMovementLock();
        var now = Now;
        if (previousPositions is { } kept && (!kept.InScene(client.TerritoryType, client.IsGPosing) || PositionSceneChanging))
            ClearKeptPositions();
        player.LookAtTimelines(stage == null, now);
        slappy.Tick(now);
        if (slappy.Peers.Any(peer => peer.Ready))
            mods.Index();
        if (relayUntil != 0 && now > relayUntil && session == null)
            EndRelay();
        cast.Tick(now);
        // Also with nothing playing: what a DPS left on them stays theirs.
        slappy.Partners(client.IsGPosing ? [] : [.. cast.Actors.Where(partner => partner.Index >= 0).Select(partner => partner.Index)]);
        // After what plays, which ends with its own word when it had them in it.
        if (!Active && cast.News() is { } news)
        {
            Say(news, true);
            Notice?.Invoke(news, true);
        }
        // What was to follow the last one couldn't even begin.
        if (!Active)
            redraws.Pay();
        player.Resume();
        try
        {
            if (casting != null)
                Gather(casting, now);
            // Not in the tick that made it, which has read everyone's files.
            else if (stage != null)
                Advance(stage, now);
        }
        catch (Exception e)
        {
            log.Error(e, "The animation stopped.");
            Fail(new Refusal("Something went wrong; see the log.", Cause.Flaw));
        }
        EndVisits();
    }

    /// <summary>Removes the partners an animation brought once it is over, or as one plays that they aren't in.</summary>
    private void EndVisits()
    {
        if (visiting.Count == 0 || !Active && Now < visitOver)
            return;
        foreach (var partner in visiting.ToArray())
        {
            if (casting?.Partners.Contains(partner) == true || stage?.People.Any(person => person.Cast == partner) == true)
                continue;
            visiting.Remove(partner);
            // Whoever comes next may get their place.
            if (cast.Actors.Contains(partner))
                redraws.Settled(partner.Index);
            cast.Remove(partner);
        }
    }

    private void Advance(Stage on, long now)
    {
        if (kind == Kind.GPose ? !client.IsGPosing : player.At(0) == null)
        {
            Finish(string.Empty);
            return;
        }
        if (kind == Kind.World && client.IsGPosing && on.People.Any(person => person.Cast != null))
        {
            Finish("Stopped: you opened GPose, and partners stay outside it.", true);
            return;
        }
        if (Casts && on.People.FirstOrDefault(person => !StillPresent(person)) is { } gone)
        {
            // Removed by the user, it just ends.
            if (gone.Cast is { Removed: true })
                Finish(string.Empty);
            else
                Finish(gone.Cast is { Stage: CastStage.Failed, Problem: { } why } ? why : $"{gone.Name} left the scene.", true, cause: gone is { Cast: null, You: false } ? Cause.Flaw : Cause.User);
            return;
        }
        session?.Pose(client.IsGPosing);
        session?.Mute(config.MuteSounds);
        on.Muted = session?.Muted == true;
        // It goes on by itself while GPose is open: its copies there are the player's to pose. Nothing can begin there, though.
        if (kind != Kind.GPose && client.IsGPosing)
        {
            if (startedOn)
            {
                Recheck(on);
                Hold(on, now);
                NoLoop();
                session?.TakeMove(false);
                // A speed someone asks for meanwhile is for everyone else's screen too, and so is the playlist, also from someone who joined.
                Tell();
                Answer(JoinStage.Ready, string.Empty);
            }
            else
                Finish("Stopped: you opened GPose.", true, "Your partner is in GPose.");
            return;
        }
        if (kind != Kind.GPose && Blocked() is { } busy)
        {
            Finish(busy, true, "Your partner is busy.");
            return;
        }
        if (YouPlay && own!.SeatPending(now) && own.Snapped(OwnEmote.Current(player.At(0)), keys.Pressed, now))
            began = player.At(0)->GameObject.Position;
        if (YouPlay && (Moved || player.Holds(0) && keys.Pressed))
        {
            Finish("Stopped: you moved.", tell: "Your partner moved.");
            return;
        }
        if (kind == Kind.Shared && !Follow(on, now))
            return;
        // From here on Slappy leaves these alone; while an invitation is open, nothing is Plappy's yet.
        if (session is not { Host: true } || session.Invited.All(person => person.Answer != null))
            Hold(on, now);
        // Shared, nothing goes on anyone before everyone said yes and looked in their own mods: what they find decides whether the host has
        // to carry a file.
        var go = session == null || (session.Host ? session.Settled : LookedUp(on));
        if (go)
        {
            var began = Stopwatch.GetTimestamp();
            on.Prepare(now, kind == Kind.GPose ? null : ground, ownFailed || !config.RealEmotes ? null : own);
            Slow("Putting the animation's files on", began);
        }
        if (on.People.FirstOrDefault(person => person.State == Readiness.Failed && (person.You || kind != Kind.Shared)) is { } failed)
        {
            Fail(new Refusal(failed.You ? failed.Problem : $"{failed.Name}: {failed.Problem}", ActorPlayer.Lasts(failed.Problem) ? Cause.Flaw : Cause.User));
            return;
        }
        // With a cast you needn't be one of them: then it is the one the others are placed from.
        var you = on.You ?? on.People[0];
        if (startedOn && on.Watch(now))
        {
            // Back from another emote: into the animation's own again, where you had moved to. The line-up sees to it for someone who joined.
            BeginOwn();
            offsetAgain = !Joined;
        }
        if (go && YouPlay)
            PutSaved(you);
        // Once started, the line-up goes on in Position: the host needn't hear of it.
        var ready = go && you.State == Readiness.Ready && Posed(you, now) && (startedOn || Placed(on, now));
        if (session != null)
        {
            Carry(you, now);
            FollowMove(session, ready);
            if (!session.Host)
                Answer(ready ? JoinStage.Ready : !go ? JoinStage.Looking : you.Files == null ? JoinStage.Missing : JoinStage.Preparing, string.Empty);
            session.Tick(ready, now);
            if (session.Host && now >= nextHeight)
            {
                nextHeight = now + HeightRepeat;
                session.Stands(ShoeHeight());
            }
            // A sync plugin putting someone on anew has Slappy lose them for a moment, and without a connection nothing is sent at all.
            if (Tell() is not { } unsent || lostSince != 0)
                unsentSince = 0;
            else if (unsentSince == 0)
                unsentSince = now;
            else if (now - unsentSince > SendRetry)
            {
                Fail(new Refusal(unsent, Cause.User));
                return;
            }
            if (session.Stage == SessionStage.Ended)
            {
                Finish(session.Ending, session.Ending.Length > 0);
                return;
            }
            if (session.Stage == SessionStage.Preparing)
            {
                Say(session.Host
                    ? session.Invited.FirstOrDefault(person => person.Answer != JoinStage.Ready) is { } waiting
                        ? waiting.Answer switch
                        {
                            null => $"Waiting for {NameOf(waiting.Uid)} to accept…",
                            JoinStage.Looking => $"{NameOf(waiting.Uid)} is looking for the animation in their mods…",
                            JoinStage.Missing => $"{NameOf(waiting.Uid)} is getting the animation from you…",
                            _ => $"{NameOf(waiting.Uid)} is getting ready…",
                        }
                        : "Getting ready…"
                    : !go ? "Looking for the animation in your mods…"
                    : you.Files == null ? "Getting the animation from your partner…" : "Waiting for everyone…");
                return;
            }
            (startAt, pace) = (session.StartAt, session.Pace);
        }
        else if (!startedOn)
        {
            if (!ready || !on.Ready)
                return;
            (startAt, pace) = (now, Pace.From(now));
        }
        var seconds = pace.Seconds(now);
        if (seconds < 0)
        {
            // The picture job goes back to before the start, right after an emote was to begin with the next frame.
            player.Tick();
            return;
        }
        var beginning = !startedOn;
        if (beginning)
        {
            if (!ownFailed)
                inheritedChair = null;
            startedOn = true;
            poseEditor.Reset(SavedTurns());
            Say(string.Empty);
        }
        // It goes on without them here. Not before the start, whose own messages would go over it.
        var hidden = on.People.Where(person => person is { State: Readiness.Failed, Told: false }).ToList();
        if (hidden.Count > 0)
        {
            hidden.ForEach(person => person.Told = true);
            Say(string.Join(" ", hidden.Select(person => $"{person.Name} can't be shown here: {person.Problem}")));
        }
        // Played once, it ends with its clips: one slowed down by Slappy, or held at its climax, takes longer than its length.
        if (!repeats && length > 0 && seconds >= length && !on.People.Any(person => person.Index >= 0 && on.Shows(person) && player.Unfinished(person.Index)))
        {
            Finish(string.Empty, over: true, follows: Watching);
            return;
        }
        // The game blends out of an emote before its clip's end. Nobody else goes by this clock, so the next round begins right then.
        if (repeats && session == null && on.RoundOver && Phase.Round(seconds, length).Round == round)
        {
            pace = pace.SkipTo(Phase.Next(seconds, length), now);
            seconds = pace.Seconds(now);
        }
        var (rounds, elapsed) = repeats ? Phase.Round(seconds, length) : (0, seconds);
        if (rounds != round)
        {
            round = rounds;
            Loops++;
            BeginOwn();
            on.NextRound(now);
            player.StartOver();
        }
        on.Play(elapsed, pace.Rate, now, kind == Kind.GPose, ownFailed ? null : own);
        WatchLoop(on);
        if (beginning)
            BeginKeptPositions(on, now);
        var placed = Position(on, now);
        SendKeptMoves(on, now);
        StartDps(on);
        if (carry.Asks(now) && carry.Next(DpsRuns(on), slappy.DpsSpeed(), now) is { } speed)
            slappy.SetDpsSpeed(speed);
    }

    private void Hold(Stage on, long now)
    {
        int[] indexes = [.. on.People.Where(person => person.Index >= 0).Select(person => person.Index)];
        if (kind != Kind.GPose && client.IsGPosing)
        {
            if (now >= nextCopies)
            {
                nextCopies = now + 1000;
                copies = [.. Enumerable.Range(200, 40).Where(index => player.At(index) != null && indexes.Contains(penumbra.ParentOf(index)))];
            }
            indexes = [.. indexes, .. copies];
        }
        else
            (copies, nextCopies) = ([], 0);
        var held = slappy.Hold(indexes);
        // Not whoever is held but goes at their own speed: in another emote, from its first tick on, or a copy in GPose, whose clip nobody here sets.
        kept = startedOn ? on.Kept(kept) : [];
        // By the session, whose speed may have changed since the last tick: the clips get that one in this.
        var rate = (session?.Pace ?? pace).Rate;
        player.Time(kept, rate);
        // Also with it on the timelines: the game puts it on the clips from there, where Slappy would take it for their own speed.
        Named = held ? kept : [];
        if (held)
            slappy.Pace(Named, rate);
    }

    /// <summary>Whether a DPS runs between two people of the animation.</summary>
    private bool DpsRuns(Stage on)
    {
        return Casts ? slappy.PosedPairs().Exists(dps => Here(dps.Giver) && Here(dps.Receiver)) : slappy.LivePairs().Exists(dps => Here(dps.Giver) && Here(dps.Receiver));

        bool Here(int index) => on.People.Any(person => person.Index == index);
    }

    /// <summary>
    /// Has Slappy start the DPS that goes with the animation, one a tick, once the two are drawn. Between live players one of them starts it and
    /// their Slappy asks the other: the host when they are in it, else the one giving, who is asked first since it was the host's idea.
    /// </summary>
    private void StartDps(Stage on)
    {
        if (dps.Find(link => Drawn(on.People[link.Giver]) && Drawn(on.People[link.Receiver])) is not { } link)
            return;
        dps.Remove(link);
        var (giver, receiver) = (on.People[link.Giver], on.People[link.Receiver]);
        string? why = null;
        if (Casts)
            why = slappy.PoseDps(giver.Index, receiver.Index, link.Spot);
        else if ((link.Receiver == 0 ? receiver : giver).You)
            why = slappy.StartDps((giver.You ? receiver : giver).Index, link.Spot, receiver.You, !session!.Host);
        if (why != null)
        {
            // One nobody asked for is no problem of theirs when it doesn't start: said, but no warning.
            Say($"DPS: {why}", !dpsGuessed);
            if (kind == Kind.Shared && !dpsGuessed)
                Notice?.Invoke(Status, true);
        }

        bool Drawn(Participant person) => person.Index >= 0 && ActorPlayer.Skeleton(player.At(person.Index)) != null;
    }

    /// <summary>
    /// The user starts or ends a DPS themselves, by object index: the animation doesn't start that one any more, nor, where it is posed, another
    /// for who gives, which would end theirs.
    /// </summary>
    public void LeaveDps(int giver, int receiver, int spot)
    {
        if (stage is { } on)
            dps.RemoveAll(link => on.People[link.Giver].Index == giver && (Casts || on.People[link.Receiver].Index == receiver && link.Spot == spot));
    }

    /// <summary>Whether your body plays the role's clip, or the one leading into it.</summary>
    private bool Wanted(Participant you) => stage!.Shows(you);

    /// <summary>What you really do for the role: its own emote or pose, or the ground sit that stands in for it.</summary>
    private static string OwnKey(Participant you) => you.Ground != null ? GroundSit.Key : you.Key;

    /// <summary>A numbered pose takes a moment to reach, so it is done before the start; whether you are in it, or never will be.</summary>
    private bool Posed(Participant you, long now)
    {
        if (ownFailed || you.Detour != null)
            return true;
        var key = OwnKey(you);
        var posture = AnimPaths.PoseOf(key).Posture;
        var character = player.At(0);
        if (posture == Posture.Emote || (startedOn ? Wanted(you) : OwnEmote.Current(character) == posture && book.Plays(player.Playing(0), key)))
            return true;
        ownFailed = !own!.Step(character, key, now);
        return ownFailed;
    }

    /// <summary>
    /// Someone who joined moves onto their spot with Simple Heels; whether that is done, or can't be. It moves nobody who only stands, and
    /// forgets the offset with another emote, so a pose is lined up before the start and an emote once it plays: there everyone also turns to
    /// their target as it begins, so this goes on watching.
    /// </summary>
    private bool Placed(Stage on, long now)
    {
        if (moving || lineUpFailed || session is not { Host: false } || !config.LineUp || lineUp == null && !heels.Ready)
            return true;
        var you = on.You!;
        if (!keptJoinPosition)
            KeepJoinPosition(you, now);
        // A chair can move the host after we first lined up. Follow it through the countdown too.
        if (!startedOn && (linedUp && !on.People[0].Chair || AnimPaths.PoseOf(OwnKey(you)).Posture == Posture.Emote))
            return true;
        if (startedOn && !Wanted(you) && you.Detour == null)
            return false;
        // Slappy holds the clip still at the height of its climax; afterwards this goes on.
        if (startedOn && player.Frozen(you.Index))
            return true;
        var character = player.At(you.Index);
        if (character->Mode is not (CharacterModes.EmoteLoop or CharacterModes.InPositionLoop))
            return true;
        if (Stage.Place(character, out var yaw) is not { } at || Host(out var hostYaw) is not { } hostAt)
            return false;
        lineUp ??= new LineUp();
        var (spot, turn) = LineUp.Spot(hostAt, hostYaw, you.Place);
        switch (lineUp.Next(you.Origin(character, yaw), at, yaw, character->GameObject.Rotation, spot, turn, now, hostAt))
        {
            case LineUpStep.Send:
                PutOffset(lineUp.Offset, lineUp.Turn);
                return linedUp = false;
            case LineUpStep.Wait:
                return linedUp = false;
            case LineUpStep.Failed:
                log.Information("The line-up with Simple Heels didn't work out; you are only placed on the screens of those taking part.");
                lineUpFailed = true;
                TakeOffset();
                return true;
        }
        return linedUp = true;
    }

    /// <summary>Keeps everyone on their spots; whether you are on yours, or can't be.</summary>
    private bool Position(Stage on, long now)
    {
        if (kind == Kind.Solo)
            return true;
        var host = Casts ? on.People[0] : on.People.First(person => person.Uid == session!.HostUid);
        if (kind == Kind.Shared)
        {
            var placed = Placed(on, now);
            on.PlaceAll(host, session!.Packet.Height, !placed || heels.Set || config.LineUp && session.Host, config.LineUp, now);
            return placed;
        }
        if (Stage.Place(player.At(host.Index), out var yaw) is not { } at)
            return true;
        var anchor = new Standing(at, yaw);
        var moved = host.Written is { } last && anchor.Off(last);
        host.Written = anchor;
        foreach (var person in on.People.Skip(1))
        {
            var character = player.At(person.Index);
            if (Stage.Place(character, out var theirs) is not { } here)
                continue;
            // Their spot is counted from the first, so it is made anew from where they were last put.
            if (Environment.TickCount64 < othersStayUntil && person.Written is { } put)
            {
                person.Place = Placement.Between(anchor.At, anchor.Yaw, put.At, put.Yaw);
                moved = true;
            }
            var next = GroupPlace.Next(anchor, moved, new Standing(here, theirs), character->GameObject.DrawOffset, person.Written, person.Place);
            (person.Place, person.Written) = (next.Place, next.Written);
            if (!next.Moves)
                continue;
            // The cast's own stay where they end up.
            if (person.Cast == null)
                person.Before ??= ActorPlace.Of(character);
            PartnerSpawner.Move(character, next.Written.At, next.Written.Yaw);
        }
        return true;
    }

    /// <summary>Puts those in GPose who aren't Plappy's back where they were.</summary>
    private void PutBack(Stage on)
    {
        foreach (var person in on.People)
            if (person.Before is { } before && StillPresent(person))
                before.PutBack(player.At(person.Index));
    }

    /// <summary>Keeps up with who is where, and looks for the files that aren't here; false once it ended.</summary>
    private bool Follow(Stage on, long now)
    {
        if (slappy.Self != null)
            lostSince = 0;
        else if (lostSince == 0)
            lostSince = now;
        // Only a lost connection is waited out. A Slappy that was unloaded knows nothing of the animation when it is back, and the partner's has
        // ended it by then.
        if (!slappy.Loaded || lostSince != 0 && (!startedOn || now - lostSince > Patience))
        {
            Finish(Lost, true);
            return false;
        }
        if (lostSince == 0 && slappy.Asked != askedLast)
        {
            askedLast = slappy.Asked;
            foreach (var person in on.People.Where(person => !person.You))
                Seek(person, now);
        }
        Recheck(on);
        foreach (var person in on.People)
        {
            if (person.MissingSince != 0 && now - person.MissingSince > Patience)
                person.Index = -1;
            // They may have moved themselves; where you stand is yours to say.
            if (!person.You && session != null)
                person.Place = session.Packet.Roles.First(role => role.Uid == person.Uid).Place;
            if (person.Files != null || session == null)
                continue;
            var role = session.Packet.Roles.First(role => role.Uid == person.Uid);
            if (!finding.TryGetValue(person.Uid, out var search))
                finding[person.Uid] = search = mods.Find(role.Hash, role.Size);
            if (!search.IsCompleted)
                continue;
            if (search is { IsCompletedSuccessfully: true, Result: var (file, extra) })
                person.Files = new RoleFiles(role.Key, new Dictionary<string, string> { [role.Key] = file }, extra, string.Empty);
            else if (now >= person.NextFind && on.People.First(other => other.Uid == session.HostUid).Index is >= 0 and var host && ActorPlayer.Body(player.At(host)) is { } race &&
                (person.Uid == session.HostUid ? book.PapPath(race, role.Key) : role.Carrier) is { Length: > 0 } path)
            {
                // What the sync plugins gave the host's character on this screen: their own file where it belongs, a partner's under its carrier.
                person.NextFind = now + FindRepeat;
                var arrived = penumbra.Resolve(path, host);
                if (Path.IsPathRooted(arrived) && File.Exists(arrived) && new FileInfo(arrived).Length == role.Size && ModLibrary.Hash(arrived) == role.Hash)
                    person.Files = new RoleFiles(role.Key, new Dictionary<string, string> { [role.Key] = arrived }, new Dictionary<string, string>(), string.Empty);
            }
        }
        return true;
    }

    /// <summary>
    /// Takes over where Slappy says someone is. Once started, one it doesn't name stays where they were for a while: they may only have lost their
    /// connection.
    /// </summary>
    private void Seek(Participant person, long now)
    {
        // Only once they said yes themselves: the host's word isn't enough to change how they look here.
        if (slappy.Peers.FirstOrDefault(peer => peer.Uid == person.Uid && session != null && peer.Token == Invitations.Token(session.Id)) is { } peer)
            (person.Index, person.Entity, person.MissingSince) = (peer.Index, objects[peer.Index]?.EntityId, 0);
        else if (!startedOn)
            person.Index = -1;
        else if (person.MissingSince == 0)
            person.MissingSince = now;
    }

    /// <summary>Lets go of those whose place someone else has by now, until Slappy names them again.</summary>
    private void Recheck(Stage on)
    {
        if (kind != Kind.Shared)
            return;
        foreach (var person in on.People)
            if (!person.You && person.Index >= 0 && objects[person.Index]?.EntityId != person.Entity)
            {
                player.Forget(person.Index);
                person.Index = -1;
            }
    }

    /// <summary>Whether this client has looked for every role's file in its own mods, found or not.</summary>
    private bool LookedUp(Stage on) => on.People.All(person => person.Files != null || finding.GetValueOrDefault(person.Uid) is { IsCompleted: true });

    /// <summary>
    /// While a partner is without their file: it goes on your own character in place of an emote nobody uses, and is loaded there over your pose.
    /// The sync plugins send every file your character loads, so theirs gets it like any other of your mods.
    /// </summary>
    private void Carry(Participant you, long now)
    {
        if (session is not { SomeoneMissing: true } || you.State != Readiness.Ready || now < nextCarrier || ActorPlayer.Body(player.At(you.Index)) is not { } race)
            return;
        var files = new Dictionary<string, string>();
        var paths = new Dictionary<string, (string Path, ushort Timeline)>();
        var free = Carriers.Where(key => key != AnimPaths.BaseKey(you.Key) && book.Timeline(key) != null).ToList();
        foreach (var (person, i) in stage!.People.Where(person => !person.You).Select((person, i) => (person, i)))
        {
            if (i >= free.Count)
                break;
            var path = book.PapPath(race, free[i]);
            files[path] = person.Files!.Main;
            paths[person.Uid] = (path, book.Timeline(free[i])!.Id);
        }
        if (penumbra.CollectionOf(you.Index) is not { } collection)
            return;
        if (carrierMod is { } old && old.Collection != collection)
            penumbra.Take(old.Collection, old.Tag);
        if (!penumbra.Put(collection, "carrier", files))
            return;
        carrierMod = (collection, "carrier");
        nextCarrier = now + CarrierRepeat;
        // One a round, whoever hasn't had a turn first: the game loads a file when its timeline starts.
        var next = session.NextCarrier(paths.ContainsKey);
        if (next == null)
            return;
        if (session.Invited.Count(person => person.Answer == JoinStage.Missing) > 1)
            nextCarrier = now + 1000;
        if (player.Problem(you.Index, stage.People.First(person => person.Uid == next).Files!.Main) == null)
            player.PlayOver(you.Index, paths[next].Timeline);
        session.Update(packet => packet with { Roles = [.. packet.Roles.Select(role => paths.TryGetValue(role.Uid, out var carrier) ? role with { Carrier = carrier.Path } : role)] });
    }

    private void EndCarrier()
    {
        if (carrierMod is { } mod)
            penumbra.Take(mod.Collection, mod.Tag);
        carrierMod = null;
        nextCarrier = 0;
    }

    /// <summary>Something from someone Slappy let through.</summary>
    public void Receive(string uid, int token, string what, string data, long sentAt)
    {
        var now = Now;
        if (what != "data")
        {
            if (session == null || Invitations.Token(session.Id) != token)
                return;
            if (what == "declined")
                session.Declined(uid);
            else
                session.Gone(uid);
            if (session.Stage != SessionStage.Ended)
                return;
            // Slappy gives everyone up a few seconds into a lost connection, sooner than Plappy would: that is why it ends then.
            if (session.Ending.Length == 0 && lostSince != 0)
                Finish(Lost, true);
            else if (session.Ending.Length > 0)
                Finish(session.Ending, true);
            else
            {
                var over = AsGoodAsOver(now);
                var next = session.Next(uid, over, now);
                var title = next != null ? PlayQueue.Named(next.Title) : string.Empty;
                // No invitation comes for one that is without you.
                var along = next != null && !session.LeavesOut(next);
                Finish(along ? $"Switching to {title}." : next != null ? $"The others go on to {title} without you." : string.Empty, over: over, follows: along || over && Watching);
                switching = along ? (title, now + SwitchWait) : null;
            }
            return;
        }
        var packet = PairPacket.Read(data);
        if (session != null && packet != null && Invitations.Token(session.Id) == token)
            session.Receive(uid, packet, now - sentAt, now);
        if (packet is not HostPacket host || !invitations.Takes(host, uid, token, session) || slappy.Self is not { } self || PairSession.Join(host, uid, self, now) is not { } joined)
            return;
        if (Refusal() is var (here, there))
        {
            invitations.Over(host.Session);
            switching = null;
            // Said only while nothing else is: Slappy tells one thing at a time.
            if (session == null && Send(PairPacket.Write(new JoinPacket(host.Session, JoinStage.Failed, there) { Can = Can.All }), [uid], host.Session, host.Name) == null)
                relayUntil = now + FailureShown;
            Notice?.Invoke($"\"{host.Name}\" didn't start: {here}", true);
            return;
        }
        // A new invitation while something plays: the user said yes to it at Slappy's prompt, so it takes over.
        Finish(string.Empty, follows: true, nextKey: joined.MyRole.Key);
        var making = new Stage(book, penumbra, redraws, cast, player, objects, log);
        foreach (var (role, i) in host.Roles.Select((role, i) => (role, i)))
            making.Add(new Participant
            {
                Uid = role.Uid, Name = role.Uid == self ? "You" : NameOf(role.Uid), Key = role.Key, Place = role.Place, Lead = role.Lead, Role = i, You = role.Uid == self,
                Index = role.Uid == self ? 0 : -1,
            });
        stage = making;
        session = joined;
        session.Slowest = SlowestNow;
        TellQueue();
        session.Receive(uid, host, now - sentAt, now);
        Start(Kind.Shared, host.Name);
        (length, repeats) = (host.Round / 1000.0, host.Round > 0);
        Enter(host, making.You!);
        dps.AddRange(host.Dps);
        Notice?.Invoke($"\"{host.Name}\" is getting ready." + (keys.Locked ? " Movement is locked." : " Moving ends it."), false);
        if (book.Timeline(joined.MyRole.Key) == null)
            Fail(new Refusal("Your game has no such animation.", Cause.Flaw), "Their game doesn't know this animation.");
    }

    /// <summary>Why an animation someone invites you to can't begin, for you and for them; null when it can.</summary>
    private (string Here, string There)? Refusal() => client.IsGPosing ? ("you are in GPose.", "Your partner is in GPose.")
        : !penumbra.Ready ? ("Penumbra isn't running.", "Your partner's Penumbra isn't running.")
        : Blocked() is { } busy ? (busy, "Your partner is busy.") : null;

    private string NameOf(string uid) => slappy.Peers.FirstOrDefault(peer => peer.Uid == uid)?.Name ?? "your partner";

    /// <summary>The host's packet goes out when it changed; why it couldn't, or null.</summary>
    private string? Tell() => session is { Host: true } ? Send(PairPacket.Write(session.Packet), [.. session.Invited.Select(person => person.Uid)], session.Id, Title) : null;

    private void Answer(JoinStage at, string why)
    {
        if (session is { Host: false })
            Send(PairPacket.Write(session.Answer(at, why, ownSpot, stage!.You!.Place)), [session.HostUid], session.Id, Title);
    }

    private string? Send(string packet, string[] uids, string id, string? title)
    {
        if (packet == sent)
            return null;
        if (slappy.Send(uids, Invitations.Token(id), title ?? string.Empty, packet) is { } why)
            return why;
        sent = packet;
        relay = (Invitations.Token(id), uids);
        return null;
    }

    private void EndRelay()
    {
        relayUntil = 0;
        if (relay is { } last)
            slappy.Send(last.Uids, last.Token, string.Empty, string.Empty);
        relay = null;
        sent = string.Empty;
    }

    private void Say(string status, bool problem = false) => (Status, StatusIsProblem) = (status, problem);

    /// <param name="tell">What the host reads instead, when that is about someone else than here.</param>
    private Refusal Fail(Refusal why, string? tell = null)
    {
        Finish(why.Why, true, tell, cause: why.Cause);
        return why;
    }

    /// <summary>The user stops what plays, or is about to; the others stop too.</summary>
    public void Stop()
    {
        Stops++;
        // Also between two, with nothing left to end.
        carry.Forget();
        switching = null;
        Finish(string.Empty);
    }

    // Called after the forced timeline is released. If a replacement never took over the seat, its previous pose can still be ours.
    private void EndLocalLoop(Participant? you, string? nextKey)
    {
        var key = inheritedChair;
        inheritedChair = null;
        var character = player.At(0);
        if (own == null || character == null || client.IsGPosing || PositionSceneChanging)
            return;
        var preparing = you?.ShownSince == 0;
        if (you != null && own.MatchesLoop(character, OwnKey(you), player.Playing(0), preparing))
            key = OwnKey(you);
        else if (key == null || !own.MatchesLoop(character, key, player.Playing(0), false))
            return;
        if (ChairSit.Carry(OwnEmote.Current(character), nextKey, config.RealEmotes) && AnimPaths.PoseOf(key).Posture == Posture.Chair)
            inheritedChair = key;
        else
            player.EndLocalLoop(own, key, preparing);
    }

    /// <param name="over">Whether it came to its own end.</param>
    /// <param name="cause">For a problem.</param>
    /// <param name="owe">Whether another begins at once: the caller then sees to the <see cref="redraws"/> of those who aren't in it.</param>
    /// <param name="follows">Whether it ends for another, or another is to come right after it.</param>
    /// <param name="nextKey">The next local role when switching directly.</param>
    private void Finish(string status, bool problem = false, string? tell = null, bool over = false, Cause cause = Cause.User, bool owe = false,
        bool follows = false, string? nextKey = null)
    {
        keys.SetLock(false);
        EndPose();
        if (stage == null && casting == null)
        {
            if (!owe)
                redraws.Pay();
            return;
        }
        (LastEnding, Endings) = ((Run, problem ? Ended.Problem : over ? Ended.Over : Ended.Stopped, cause, status), Endings + 1);
        var positions = problem ? null : CapturePositions();
        if (positions != null)
            previousPositions = positions;
        visitOver = follows || positions != null ? Now + VisitWait : 0;
        // Before its DPS end, and Slappy's speed with them.
        carry.End(slappy.Loaded ? slappy.DpsSpeed() : 1, follows, Now);
        NoLoop();
        var ending = stage;
        // A declined invitation must leave an already matching loop alone. Sitting or changing pose can precede playback.
        var endLoop = realEmotesInRun && (startedOn || own is { RequestedPose: true });
        if (ending?.You?.Detour != null)
            inheritedChair = null;
        // One still on the way was wanted for this only. Those who stand already stay in GPose; outside it, see EndVisits.
        foreach (var partner in casting?.Added ?? [])
            if (OnTheWay(partner))
                cast.Remove(partner);
        casting = null;
        var shared = session != null;
        // Someone who joined and leaves before the start says why, or the host would wait for them; that must still reach the host. Everyone
        // else hears at once that it is over.
        var leaves = session is { Host: false, Stage: SessionStage.Preparing };
        if (leaves)
            Answer(JoinStage.Failed, tell ?? (problem ? status : "Your partner stopped it."));
        if (session != null)
            invitations.Over(session.Id);
        stage = null;
        session = null;
        startedOn = false;
        Title = null;
        PlayingId = null;
        ForgetEntry();
        finding.Clear();
        dps.Clear();
        dpsGuessed = false;
        slappy.StopDps();
        EndCarrier();
        TakeOffset();
        if (ending != null)
        {
            PutBack(ending);
            ending.End(owe, you => EndLocalLoop(endLoop ? you : null, nextKey));
        }
        else if (inheritedChair != null)
            EndLocalLoop(null, nextKey);
        if (!owe)
            redraws.Pay();
        // Slappy first: with the animation's speed still told, it could put that back over their own.
        slappy.LetGo();
        Named = kept = [];
        player.ReleaseAll();
        if (leaves)
            relayUntil = Now + FailureShown;
        else
            EndRelay();
        Say(status, problem);
        if (shared && problem && status.Length > 0 && Run != Quiet)
            Notice?.Invoke(status, true);
    }
}
