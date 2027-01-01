using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

// What PlayQueue and SlappyPanel see of the classes they drive, without the game: a scenario says what plays and what a start answers.

internal sealed class Participant
{
    public string Uid { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int Index { get; init; } = -1;
    public int Role { get; init; }
    public bool You { get; init; }
}

/// <summary>Slappy with its lists: what is asked for happens at once, and is written down in <see cref="Asked"/>.</summary>
internal sealed class SlappyLink
{
    public bool Loaded { get; set; } = true;
    public bool DpsOn { get; set; } = true;
    public List<(int Giver, int Receiver, int Spot)> Poses { get; } = [];
    public List<(int Giver, int Receiver, int Spot, bool Mine)> Lives { get; } = [];
    public List<string> Asked { get; } = [];
    public float Pace { get; set; } = 1;
    public int Heart { get; set; }
    public (float Cum, float Squirt) Splash { get; set; }

    public (float Cum, float Squirt) TakeSplash()
    {
        var pulse = Splash;
        Splash = default;
        return pulse;
    }
    public int Reads { get; private set; }
    /// <summary>What a start answers.</summary>
    public string? Answer { get; set; }

    public List<(int Giver, int Receiver, int Spot)> PosedPairs() => [.. Poses];

    public List<(int Giver, int Receiver, int Spot, bool Mine)> LivePairs() => [.. Lives];

    public float DpsSpeed()
    {
        Reads++;
        return Pace;
    }

    public bool SetDpsSpeed(float to)
    {
        Pace = to;
        return true;
    }

    public int HeartState() => Heart;

    public string? StartDps(int partner, int spot, bool receive, bool ask)
    {
        Asked.Add($"start {partner} {spot} {receive} {ask}");
        if (Answer == null)
            Lives.Add(receive ? (partner, 0, spot, true) : (0, partner, spot, true));
        return Answer;
    }

    public string? EndDps(int partner, int spot, bool receive)
    {
        Asked.Add($"end {partner} {spot} {receive}");
        return Lives.RemoveAll(one => one.Spot == spot && (receive ? one.Giver : one.Receiver) == partner) > 0 ? null : "it isn't running any more.";
    }

    public string? StartSelfDps(int spot)
    {
        Asked.Add($"self {spot}");
        if (Answer == null)
            Lives.Add((0, 0, spot, true));
        return Answer;
    }

    public bool OpenDpsSettings() => Did("settings");

    public string? PoseByHand(int giver, int receiver, int spot)
    {
        Asked.Add($"pose {giver} {receiver} {spot}");
        // Whoever gives is in one place at a time.
        Poses.RemoveAll(one => one.Giver == giver);
        Poses.Add((giver, receiver, spot));
        return null;
    }

    public string? UnposeDps(int giver, int receiver, int spot)
    {
        Asked.Add($"unpose {giver} {receiver} {spot}");
        return Poses.Remove((giver, receiver, spot)) ? null : "it isn't running any more.";
    }

    public bool PressHeart(int button) => Did($"heart {button}");

    public bool GroupClimax() => Did("group");

    public bool Climax(int actor) => Did($"climax {actor}");

    public bool CleanUp(int actor) => Did($"clean {actor}");

    public bool PushOut(int actor) => Did($"push {actor}");

    /// <summary>The presses that do nothing.</summary>
    public HashSet<string> Idle { get; } = [];

    private bool Did(string what)
    {
        Asked.Add(what);
        return !Idle.Contains(what);
    }
}

internal sealed class Director
{
    public bool Active { get; private set; }
    public bool Started { get; private set; }
    public long StartedAt { get; private set; }
    public int Loops { get; set; }
    public int Endings { get; private set; }
    public (int Run, Ended How, Cause Cause, string Why) LastEnding { get; private set; }
    public int Run { get; private set; }
    public int Quiet { get; set; }
    public int Stops { get; private set; }
    public bool Watching { get; set; }
    public bool InGPose { get; set; }
    public bool Aside { get; set; }
    public bool OnlyHere { get; set; }
    public bool QueueHidden { get; set; }
    public string Self { get; set; } = string.Empty;
    public (string Session, int Changes) QueueStamp { get; set; }
    public IReadOnlyList<QueueOf> OthersQueues { get; set; } = [];
    public IReadOnlyList<Participant> People { get; set; } = [];
    public IReadOnlyList<QueueEntry> Told { get; private set; } = [];

    public IReadOnlyList<string> Uids { get; set; } = [];

    public void TellQueue(IReadOnlyList<(QueueEntry Entry, string?[] Partners)> own) => Told = [.. own.Select(one => one.Entry)];

    /// <summary>Someone who has left.</summary>
    public CastPick.Actor? LeftActor { get; set; }

    public bool StillThere(PlayRequest request) => LeftActor == null || request.Picks?.Contains(LeftActor) != true;

    /// <summary>The DPS the user took into their own hands.</summary>
    public List<(int, int, int)> Left { get; } = [];

    public void LeaveDps(int giver, int receiver, int spot) => Left.Add((giver, receiver, spot));

    /// <summary>Another is made ready, and what played ends for it.</summary>
    public void Make()
    {
        End(Ended.Stopped);
        Active = true;
        Run++;
    }

    public void Play()
    {
        (Active, Started, StartedAt) = (true, true, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60_000);
    }

    public void End(Ended how, string why = "", Cause cause = Cause.User)
    {
        if (!Active)
            return;
        (Active, Started, LastEnding) = (false, false, (Run, how, cause, why));
        Endings++;
    }

    public void Stop()
    {
        Stops++;
        End(Ended.Stopped);
    }
}

internal sealed class PictureJob
{
    public bool Running { get; set; }
}

internal sealed class Starter(Director director)
{
    /// <summary>What was tried, by the animations' ids.</summary>
    public List<PlayRequest> Tried { get; } = [];
    public Func<PlayRequest, Refusal?> Answer { get; set; } = _ => null;
    public Func<PlayRequest, bool> Reading { get; set; } = _ => true;
    public bool IsReady { get; set; } = true;

    public bool Here(PlayRequest request) => request.Posed == director.InGPose;

    public string? Waits(PlayRequest request) => Here(request) ? null : director.InGPose ? "Leave GPose first." : "Enter GPose first.";

    public bool Ready(PlayRequest request) => IsReady;

    public bool Read(PlayRequest request) => Reading(request);

    public void Refresh(PlayRequest request) { }

    public Refusal? Start(PlayRequest request)
    {
        Tried.Add(request);
        if (Answer(request) is { } refusal)
            return refusal;
        director.Make();
        return null;
    }
}
