using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>
/// Moving yourself by hand, and the places kept with an animation. Alone or as the one who started it, you are moved from where you stand; the
/// others are lined up with that spot, so they stay where they are. Someone who joined stands on a spot of the host's, so theirs is another
/// spot, which the host is told: its screen would put them back otherwise.
/// </summary>
internal sealed unsafe partial class Director
{
    // The library's animation that plays, your role in it, and the spot of the host's role when you joined.
    private (string Id, int Role, Placement Host)? entry;
    // Waits for the emote it goes on.
    private Placement? savedOffset;
    // What is on you, and whether it has to go on again: Simple Heels took it off with the emote you come back from.
    private (Vector3 Offset, float Turn)? lastOffset;
    private bool offsetAgain;
    private Placement? ownSpot;
    private Placement givenSpot;
    private bool moving;
    private (Vector3 At, float Yaw, Vector3 Offset, float Turn) movedTo;
    // With a cast: the animation as it plays, the role of each of its people, and the spot of the first one's, whom the others are placed from.
    private (PairAnimation Animation, List<int> Order, Placement Anchor)? group;
    // Until when the others stay where they are rather than go along with the first, who was moved on their own. A while, not a frame: Simple
    // Heels draws you where you were moved only later.
    private long othersStayUntil;

    /// <summary>Whether the current animation was joined from a partner's invitation.</summary>
    public bool Joined => session is { Host: false } && stage != null;

    public MoveLoop LocalLoop { get; } = new();
    private Vector3? localSeat;
    private (ushort Body, ushort Upper, bool GPose) lastPose;
    public int PoseSession { get; private set; }

    private void EndPose()
    {
        PoseSession++;
        poseEditor.Reset();
    }

    /// <summary>Watch even with the UI hidden. The game's own loop survives a missing draw object during a redraw.</summary>
    public void ObserveMoveLoop()
    {
        var (mode, param, pose) = player.Loop(0);
        var seated = mode == CharacterModes.InPositionLoop;
        var changed = LocalLoop.Observe(seated || mode == CharacterModes.EmoteLoop ? (seated, param, pose) : null,
            Active && YouPlay && stage?.You?.Detour == null);
        if (changed)
            localSeat = null;
        // A standalone LivePose edit can also belong to a one-shot emote outside Plappy.
        var actor = player.At(0);
        var now = actor == null ? default : (actor->Timeline.TimelineSequencer.GetSlotTimeline(0u),
            actor->Timeline.TimelineSequencer.GetSlotTimeline(1u), client.IsGPosing);
        if (!Active && (changed || lastPose != now))
            EndPose();
        lastPose = now;
    }

    public bool CanMoveSelf => !client.IsGPosing && objects.LocalPlayer != null && OwnMoveProblem == null;

    /// <summary>Why nobody can be moved now, or null.</summary>
    public string? MoveProblem => Grouped || SharedMovement ? null : client.IsGPosing ? "Play an animation in GPose first. Then everyone in it can be moved here." : OwnMoveProblem;

    /// <summary>Why you can't be moved outside GPose now, or null.</summary>
    private string? OwnMoveProblem => !heels.Ready ? "Moving yourself needs Simple Heels."
        : Blocked() ?? (Movable(player.At(0)) ? null : "Simple Heels can only move you in a looping emote, or while you sit or lie down.");

    // An animation with a cast that plays where you are.
    private bool GroupPlays => Casts && client.IsGPosing == (kind == Kind.GPose) && startedOn && stage != null && group != null;

    /// <summary>
    /// Whether people are moved one by one instead of only you with Simple Heels: those of the animation that plays in GPose, or outside it the
    /// partners standing there, also while nothing plays.
    /// </summary>
    public bool Grouped => client.IsGPosing ? GroupPlays : (!Active || kind == Kind.World) && cast.Actors.Any(Placeable);

    private static bool Placeable(CastActor partner) => partner.Stage == CastStage.Ready;

    public int ReadyRevision => cast.ReadyRevision;

    /// <summary>Those of the animation that plays with a cast, each with their role; the first is the one the others stand by.</summary>
    public IReadOnlyList<string> GroupNames => GroupPlays && group is { } playing
        ? [.. stage!.People.Zip(playing.Order, (person, role) => $"{playing.Animation.Roles[role].Name}: {person.Name}")] : [];

    /// <summary>
    /// Whom the handles can be put on, including groups. Shared picks stay in the list while unavailable.
    /// </summary>
    public IReadOnlyList<string> MoveNames => SharedMovement ? [.. Targets.Select(target => target.Name)]
        : [.. Singles(), .. Together ? [stage!.People.Count == 2 ? "Both" : "Everyone"] : Array.Empty<string>()];

    private IEnumerable<string> Singles() => client.IsGPosing ? GroupNames
        : [.. cast.Actors.Where(Placeable).Select(partner => partner.Label), .. OwnMoveProblem == null ? ["You"] : Array.Empty<string>()];

    // Whether the animation's people can be moved together: by the first, whom the others go with.
    private bool Together => GroupPlays && stage!.People.Count > 1 && (client.IsGPosing || stage.People[0].Index != 0 || OwnMoveProblem == null);

    /// <summary>Whether places are kept for the animation that plays with a cast.</summary>
    public bool HasSavedLineUp => group is { } playing && library.Note(playing.Animation.Id) is { Places.Count: > 0 };

    /// <summary>Where one of <see cref="MoveNames"/> is drawn; for all together, where the first is.</summary>
    public (Vector3 At, float Yaw)? DrawnInGroup(int who) => Grouped && Moves(who) is >= 0 and var index && Stage.Place(player.At(index), out var yaw) is { } at ? (at, yaw) : null;

    /// <summary>The object index of one of <see cref="MoveNames"/>; -1 for none.</summary>
    private int Moves(int who)
    {
        if (who < 0)
            return -1;
        if (Together && who == MoveNames.Count - 1)
            return stage!.People[0].Index;
        if (client.IsGPosing)
            return who < stage!.People.Count ? stage.People[who].Index : -1;
        var partners = cast.Actors.Where(Placeable).ToList();
        return who < partners.Count ? partners[who].Index : who == partners.Count && OwnMoveProblem == null ? 0 : -1;
    }

    /// <summary>
    /// What stays the same of one of <see cref="MoveNames"/> while others come and go before them: outside GPose a partner's id, 0 for you, or -1 for all
    /// together; in GPose, where the people don't change while it plays, below 0.
    /// </summary>
    public int KeyOf(int who) => client.IsGPosing ? -1 - who : Together && who == MoveNames.Count - 1 ? -1 : cast.Actors.Where(Placeable).ElementAtOrDefault(who)?.Id ?? 0;

    /// <summary>Which of <see cref="MoveNames"/> a <see cref="KeyOf"/> is; -1 for none any more.</summary>
    public int WhoIs(int key)
    {
        if (client.IsGPosing)
            return key < 0 && -1 - key < MoveNames.Count ? -1 - key : -1;
        if (key < 0)
            return Together ? MoveNames.Count - 1 : -1;
        var partners = cast.Actors.Where(Placeable).ToList();
        return key > 0 ? partners.FindIndex(partner => partner.Id == key) : partners.Count == 0 || OwnMoveProblem == null ? partners.Count : -1;
    }

    /// <summary>Whether one of <see cref="MoveNames"/> is you, moved with Simple Heels.</summary>
    public bool IsYou(int who) => !client.IsGPosing && KeyOf(who) == 0;

    /// <summary>
    /// Has one of them drawn there, as a posing plugin would (you with Simple Heels); for all together, the first. <see cref="Position"/> does
    /// the rest: it is their spot from now on, and only all together takes the others along.
    /// </summary>
    public void MoveInGroup(int who, Vector3 at, float yaw)
    {
        if (DrawnInGroup(who) == null)
            return;
        var index = Moves(who);
        var alone = GroupPlays && stage!.People.Count > 1 && index == stage.People[0].Index && !(Together && who == MoveNames.Count - 1);
        othersStayUntil = alone ? Environment.TickCount64 + 500 : 0;
        // Your own character is the server's to place.
        if (index == 0)
        {
            MoveTo(at, yaw);
            return;
        }
        var character = player.At(index);
        // The anchor, or a scene actor who was already aligned, may never have been moved automatically.
        if (client.IsGPosing && stage?.People.FirstOrDefault(person => person.Index == index) is { Cast: null } scene)
            scene.Before ??= ActorPlace.Of(character);
        MovePlacedActor(character, at, yaw);
    }

    private static void MovePlacedActor(Character* character, Vector3 at, float yaw)
    {
        var actor = &character->GameObject;
        // What lifts them where they are drawn, the height of their shoes as a rule, stays on: taken off for a frame, they would hop while
        // they are dragged, and the others with them.
        var stands = at - ((Vector3)actor->DrawObject->Object.Position - (Vector3)actor->Position);
        (actor->Position, actor->DefaultPosition) = (stands, stands);
        (actor->Rotation, actor->DefaultRotation) = (yaw, yaw);
        actor->DrawObject->Object.Position = at;
        actor->DrawObject->Object.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
    }

    /// <summary>Whether the animation that plays is one of your library's, so a place can be kept with it.</summary>
    public bool CanSave => startedOn && entry != null;

    /// <summary>Whether a place is kept for the way you play the animation now.</summary>
    public bool HasSaved => entry is { } playing && library.Note(playing.Id) is { } note && (Joined ? note.Spots : note.Offsets).ContainsKey(playing.Role);

    /// <summary>Where you are drawn.</summary>
    public (Vector3 At, float Yaw)? Drawn() => Stage.Place(player.At(0), out var yaw) is { } at ? (at, yaw) : null;

    private static bool Movable(Character* character) =>
        character != null && character->GameObject.DrawObject != null && character->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop;

    /// <summary>Has you drawn there from now on; <see cref="MoveDone"/> once you stay.</summary>
    public void MoveTo(Vector3 at, float yaw)
    {
        if (OwnMoveProblem != null || client.IsGPosing)
            return;
        var you = player.At(0);
        if (stage?.You == null)
            localSeat = Participant.MeasureSeat(you, localSeat);
        Vector3 stands = stage?.You?.Origin(you, yaw) ?? ChairSit.Origin(you->GameObject.Position, localSeat ?? default, yaw);
        var from = Joined && Host(out _) is { } host ? host : stands;
        if (Vector3.Distance(at, from) is > LineUp.Reach and var far)
            at = from + (at - from) * LineUp.Reach / far;
        var (offset, turn) = LineUp.Shift(stands, you->GameObject.Rotation, at, yaw);
        savedOffset = null;
        moving = true;
        movedTo = (at, yaw, offset, turn);
        PutOffset(offset, turn);
    }

    public void MoveDone()
    {
        drag = null;
        FinishOwnMove();
    }

    private void FinishOwnMove()
    {
        if (!moving)
            return;
        moving = false;
        if (Joined && Host(out var hostYaw) is { } host)
            Stand(Placement.Between(host, hostYaw, movedTo.At, movedTo.Yaw), movedTo.Offset, movedTo.Turn);
    }

    /// <summary>Takes it back: to where you stand, or to the spot the host gave you.</summary>
    public void MoveBack()
    {
        moving = false;
        savedOffset = null;
        if (!Joined || !config.LineUp)
            TakeOffset(true);
        if (Joined && Stage.Place(player.At(0), out var yaw) is { } at)
        {
            var (offset, turn) = config.LineUp ? LineUp.Shift(stage!.You!.Origin(player.At(0), yaw), player.At(0)->GameObject.Rotation, at, yaw) : default;
            Stand(givenSpot, offset, turn);
        }
    }

    /// <summary>Another spot from the host's for someone who joined. The line-up goes on from the offset that is on you.</summary>
    private void Stand(Placement spot, Vector3 offset, float turn)
    {
        keptJoinPosition = true;
        stage!.You!.Place = spot;
        ownSpot = spot;
        lineUp = new LineUp(offset, turn);
        (linedUp, lineUpFailed) = (false, false);
    }

    /// <summary>The spot everyone who joined is placed from.</summary>
    private Vector3? Host(out float yaw) => stage!.Anchor(stage.People[0], session!.Packet.Height, out yaw);

    /// <summary>The height your shoes give you in what you play now, which the others are told.</summary>
    private float ShoeHeight()
    {
        var you = player.At(0);
        return heels.HeightIn(you != null && you->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop ? (you->ModeParam, you->EmoteController.CPoseState) : null);
    }

    /// <summary>Keeps where you are now with the animation, for your role.</summary>
    public void SavePosition() => SavePosition(null);

    private bool SavePosition(List<SavedBoneTurn>? turns)
    {
        if (!CanSave || entry is not { } playing || Stage.Place(player.At(0), out var yaw) == null)
            return false;
        Placement place;
        if (Joined)
            place = stage!.You!.Place.On(playing.Host);
        else
            place = OwnOffset(stage!.You!, yaw);
        library.Edit(playing.Id, note =>
        {
            (Joined ? note.Spots : note.Offsets)[playing.Role] = place;
            if (turns != null)
                note.KeepPose(OwnPlacement, playing.Role, turns);
        });
        library.Save();
        return true;
    }

    // As the game draws you, including anything set in Simple Heels' own window.
    private Placement OwnOffset(Participant person, float yaw, bool useDrag = false)
    {
        var you = player.At(0);
        var shoes = new Vector3(0, ShoeHeight(), 0);
        var offset = LineUp.Clamp(useDrag ? movedTo.Offset - shoes : (Vector3)you->GameObject.DrawOffset - person.SeatOffset - shoes);
        var turn = useDrag ? movedTo.Turn : LineUp.Wrap(yaw - you->GameObject.Rotation) * 180 / MathF.PI;
        return new Placement(offset.X, offset.Y, offset.Z, turn);
    }

    public void ForgetPosition()
    {
        if (entry is not { } playing)
            return;
        library.Edit(playing.Id, note =>
        {
            (Joined ? note.Spots : note.Offsets).Remove(playing.Role);
            note.KeepPose(OwnPlacement, playing.Role, []);
        });
        library.Save();
    }

    /// <summary>Whether everyone's places can be kept now: it plays with a cast of several, and the library still has it with these roles.</summary>
    public bool CanSaveLineUp => startedOn && group is { Order.Count: > 1 } playing && library.Find(playing.Animation.Id)?.Roles.Count == playing.Order.Count;

    /// <summary>Keeps where everyone of the cast stands now with the animation. The anchor's own place stays as it is: the others go by it.</summary>
    public void SaveLineUp() => SaveLineUp(null);

    private bool SaveLineUp(List<SavedBoneTurn>? turns)
    {
        if (!CanSaveLineUp || group is not { } playing)
            return false;
        var kept = GroupSpots.Kept(playing.Anchor, stage!.People.Zip(playing.Order, (person, role) => (role, person.Place)).Skip(1));
        library.Edit(playing.Animation.Id, note =>
        {
            foreach (var (role, place) in kept)
                note.Places[role] = place;
            if (turns != null && stage.You is { } you)
                note.KeepPose(PosePlacement.Cast, you.Role, turns);
        });
        library.Save();
        return true;
    }

    /// <summary>Forgets everyone's places. While it plays with a cast, they go back to where the animation has them.</summary>
    public void ForgetLineUp(string animation)
    {
        library.Edit(animation, note =>
        {
            note.Places.Clear();
            note.Poses.RemoveAll(p => p.Placement == PosePlacement.Cast);
        });
        library.Save();
        if (group is not { } playing || playing.Animation.Id != animation)
            return;
        var spots = GroupSpots.Of(playing.Animation, null);
        var anchor = spots[playing.Order[0]];
        foreach (var (person, role) in stage!.People.Zip(playing.Order))
            person.Place = spots[role].From(anchor);
        group = playing with { Anchor = anchor };
    }

    private PosePlacement OwnPlacement => Joined ? PosePlacement.Joined : PosePlacement.Offset;

    public bool CanSavePose => !client.IsGPosing && !picturePlayback && YouPlay &&
        (group != null ? CanSaveLineUp && stage?.You != null : CanSave);

    public bool HasSavedPose => SavedTurns() is { Count: > 0 };

    private List<SavedBoneTurn>? SavedTurns()
    {
        if (!startedOn || client.IsGPosing || picturePlayback || !YouPlay)
            return null;
        if (group is { } castRun && stage?.You is { } you)
            return library.Note(castRun.Animation.Id)?.Poses.Find(p => p.Placement == PosePlacement.Cast && p.Role == you.Role)?.Turns;
        return entry is { } own
            ? library.Note(own.Id)?.Poses.Find(p => p.Placement == OwnPlacement && p.Role == own.Role)?.Turns : null;
    }

    public string? SavePose()
    {
        if (!CanSavePose || !(group != null ? SaveLineUp(poseEditor.Snapshot()) : SavePosition(poseEditor.Snapshot())))
            return "Wait for playback and placement to be ready.";
        return library.Problem;
    }

    private void ForgetEntry()
    {
        entry = null;
        group = null;
        targets = null;
        drag = null;
        savedOffset = ownSpot = null;
        givenSpot = default;
        lastOffset = null;
        moving = offsetAgain = false;
    }

    /// <summary>An animation of the library begins, alone or with you as the one who starts it.</summary>
    private void Enter(PairAnimation animation, int role)
    {
        entry = (animation.Id, role, default);
        if (library.Note(animation.Id) is { } note && note.Offsets.TryGetValue(role, out var place))
            savedOffset = place;
    }

    /// <summary>One someone else started begins, which may be in your library too.</summary>
    private void Enter(HostPacket packet, Participant you)
    {
        givenSpot = you.Place;
        if (PlayedAs.Find(library.All, packet, you.Uid) is not { } played)
            return;
        var host = played.HostPlace(packet);
        entry = (played.Animation.Id, played.Mine, host);
        // One saved with someone else starting it may be out of reach from this host, where nobody can be placed and the answer isn't read.
        if (library.Note(played.Animation.Id) is { } note && note.Spots.TryGetValue(played.Mine, out var spot) && spot.From(host) is var mine &&
            new Vector3(mine.Left, mine.Up, mine.Forward).Length() <= LineUp.Reach + .01f)
            you.Place = (ownSpot = mine).Value;
    }

    /// <summary>Puts the saved offset on once you are in the emote: Simple Heels takes it off with another one.</summary>
    private void PutSaved(Participant you)
    {
        if (savedOffset == null && !offsetAgain || you.State != Readiness.Ready || !heels.Ready || !Wanted(you) || !Movable(player.At(0)))
            return;
        offsetAgain = false;
        if (savedOffset is not { } place)
        {
            if (lastOffset is { } last)
                PutOffset(last.Offset, last.Turn);
            return;
        }
        savedOffset = null;
        PutOffset(LineUp.Clamp(new Vector3(place.Left, place.Up, place.Forward)) + new Vector3(0, ShoeHeight(), 0), place.Turn);
    }

    private void PutOffset(Vector3 offset, float turn)
    {
        lastOffset = (offset, turn);
        log.Debug($"To Simple Heels: {heels.Put(offset, turn)}");
    }

    /// <summary>Takes Plappy's offset off you, or <paramref name="any"/> there is.</summary>
    private void TakeOffset(bool any = false)
    {
        lastOffset = null;
        if (any || heels.Set)
            log.Debug($"To Simple Heels: {heels.Clear()}");
    }
}
