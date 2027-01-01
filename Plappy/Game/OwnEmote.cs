using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>
/// Gets your own character into an emote or a numbered pose the way you would yourself, so everyone around sees it: the emote, or sitting down
/// and changing the pose to the right one. Sit lets the game pick the nearest chair. Framework thread only.
/// </summary>
internal sealed unsafe class OwnEmote(EmoteBook book)
{
    private const ushort Sit = 50, GroundSit = 52, Bed = 88, ChangePose = 90;
    private const byte OnGround = 1, OnChair = 2, InBed = 3;
    private const int MaxSteps = 12;

    private long next;
    private int steps;
    private Posture? seatStarted;
    public bool RequestedPose { get; private set; }

    private readonly EmoteStart start = new();
    private readonly StandUp stand = new();
    private readonly ChairSit chair = new();

    public bool SeatPending(long now) => chair.Pending || stand.LeavingSeat(now);

    public bool Snapped(Posture current, bool walking, long now) => chair.Snapped(current, walking) ||
        stand.LeavingSeat(now) && current == Posture.Stand && !walking;

    /// <summary>Ask for a chair the way /sit does, including its fallback to the ground.</summary>
    private bool TrySit()
    {
        if (!TryEmote(Sit))
            return false;
        seatStarted = Posture.Chair;
        RequestedPose = true;
        return true;
    }

    private static bool TryEmote(ushort id)
    {
        var agent = AgentEmote.Instance();
        if (agent == null || !agent->CanUseEmote(id))
            return false;
        agent->ExecuteEmote(id, null, false, false);
        return true;
    }

    public StandStep Prepare(Character* you, string key, long now)
    {
        var current = Current(you);
        if (AnimPaths.PoseOf(key).Posture == Posture.Chair)
            return chair.Settled(current, now, TrySit) ? StandStep.Ready : StandStep.Wait;
        if (!book.NeedsStanding(key))
            return StandStep.Ready;
        if (!UIState.Instance()->IsEmoteUnlocked(book.EmoteOf(key)))
            return StandStep.UseGround;
        return stand.Next(current, now, static seat => TryEmote(seat switch
        {
            Posture.Ground => GroundSit,
            Posture.Chair => Sit,
            Posture.Doze => Bed,
            _ => throw new ArgumentOutOfRangeException(nameof(seat))
        }));
    }

    /// <summary>Whether to give the native emote time before forcing the timeline.</summary>
    public bool Ask(TimelineInfo timeline, bool showing, long now, CharacterModes mode, bool redrawn)
    {
        if (!start.Due(timeline.Loops, showing, now, mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop, redrawn))
            return false;
        var agent = AgentEmote.Instance();
        var emote = book.EmoteOf(timeline.Key);
        if (emote == 0)
            return false;
        // A body can be visible before it accepts emotes. Give a looping request its full retry window.
        if (agent == null || !agent->CanUseEmote(emote))
            return timeline.Loops;
        agent->ExecuteEmote(emote, null, false, false);
        return true;
    }

    /// <summary>
    /// The next step towards pose <paramref name="key"/> when one is due. False once there is no way there: a chair you
    /// don't sit on, or a pose that never came up.
    /// </summary>
    public bool Step(Character* you, string key, long now)
    {
        if (now < next)
            return true;
        var agent = AgentEmote.Instance();
        if (agent == null || steps++ >= MaxSteps)
            return false;
        next = now + ChairSit.StepTime;
        var (posture, number) = AnimPaths.PoseOf(key);
        // The mode changes at once, and the pose can be changed while the character still sits down.
        if (Current(you) == posture)
            return Change(agent, you, key, number);
        if (posture != Posture.Ground)
            return false;
        if (agent->CanUseEmote(GroundSit))
        {
            agent->ExecuteEmote(GroundSit, null, false, false);
            seatStarted = Posture.Ground;
            RequestedPose = true;
        }
        return true;
    }

    public bool MatchesLoop(Character* you, string key, ushort timeline, bool preparing)
    {
        if (you->Mode == CharacterModes.EmoteLoop)
            return book.Timeline(key) is { Loops: true } && book.EmoteOf(key) is > 0 and var id && you->EmoteController.EmoteId == id;
        if (you->Mode != CharacterModes.InPositionLoop)
            return false;
        var current = Current(you);
        // /sit can settle into a ground sit before Stage picks the fallback clip.
        if (preparing && (current == seatStarted || seatStarted == Posture.Chair && current == Posture.Ground))
            return true;
        var (posture, number) = AnimPaths.PoseOf(key);
        return current == posture && (book.Plays(timeline, key) ||
            PoseIndex(you, key, number) == you->EmoteController.CPoseState);
    }

    /// <summary>The posture someone is in; an emote for anything that is none.</summary>
    public static Posture Current(Character* character) => (character->Mode, character->ModeParam) switch
    {
        (CharacterModes.Normal, _) => Posture.Stand,
        (CharacterModes.InPositionLoop, OnGround) => Posture.Ground,
        (CharacterModes.InPositionLoop, OnChair) => Posture.Chair,
        (CharacterModes.InPositionLoop, InBed) => Posture.Doze,
        _ => Posture.Emote,
    };

    /// <summary>
    /// Changes the pose to that of <paramref name="key"/>. The game's Change Pose takes the one after the pose it remembers for the posture, so
    /// with the one before remembered, a single change gets there.
    /// </summary>
    private bool Change(AgentEmote* agent, Character* you, string key, int number)
    {
        var kind = you->EmoteController.GetPoseKind();
        if (kind < 0)
            return true;
        var pose = PoseIndex(key, number, kind);
        // Another set of poses, such as those with the weapon drawn.
        if (pose < 0)
            return false;
        ref var remembered = ref PlayerState.Instance()->SelectedPoses[kind];
        if (you->EmoteController.CPoseState == pose)
        {
            // A second into a posture's first pose the game goes on to the one it remembers.
            remembered = (byte)pose;
            return true;
        }
        var before = remembered;
        var info = PoseTypeInfoList.Instance()->PoseTypeInfo[kind];
        if (!agent->CanUseEmote(ChangePose))
            return true;
        remembered = (byte)(pose == 0 ? info.PoseCount : pose - 1);
        agent->ExecuteEmote(ChangePose, null, false, false);
        RequestedPose = true;
        if (remembered != pose)
            remembered = before;
        return true;
    }

    private int PoseIndex(Character* you, string key, int number) => you->EmoteController.GetPoseKind() is >= 0 and var kind
        ? PoseIndex(key, number, kind) : -1;

    private int PoseIndex(string key, int number, int kind)
    {
        if (number == 0)
            return 0;
        // The game's own order: in bed the second pose comes first.
        var info = PoseTypeInfoList.Instance()->PoseTypeInfo[kind];
        var index = info.EmotesSpan.IndexOf(book.PoseEmote(key));
        return index < 0 ? -1 : index + 1;
    }
}
