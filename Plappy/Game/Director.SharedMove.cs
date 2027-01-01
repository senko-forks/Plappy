using System.Numerics;
using Plappy.Sync;

namespace Plappy.Game;

internal sealed unsafe partial class Director
{
    private MoveTarget[]? targets;
    private SharedDrag? drag;

    /// <summary>A shared animation has fixed roles, in packet order on every client. Its picks start with you on either side.</summary>
    public bool SharedMovement => session != null && startedOn && !client.IsGPosing;

    private MoveTarget[] Targets => targets ??= MoveTarget.Choices([.. People.Select(person => person.Name)], People.Index().First(p => p.Item.You).Index);

    /// <summary>Why a shared pick can't be moved. Self stays available independently of a partner's version and settings.</summary>
    public string? PickProblem(int who)
    {
        if (!SharedMovement)
            return null;
        if (who == 0)
            return OwnMoveProblem;
        if (who < 0 || who >= Targets.Length || lostSince != 0 || People[0].Index < 0)
            return "Waiting for the connection to your partner.";
        var target = Targets[who];
        var packet = session!.Packet;
        for (var i = 0; i < People.Count; i++)
        {
            if (!target.Includes(i))
                continue;
            var person = People[i];
            if (person.You)
            {
                if (OwnMoveProblem is { } problem)
                    return problem;
                continue;
            }
            if ((packet.Posing & 1 << i) != 0)
                return "A partner is in GPose.";
            if ((packet.Movable & 1 << i) == 0)
                return "Your partner needs a compatible Plappy, Line up with Simple Heels and a looping emote or seated pose.";
            if (person.Index < 0 || person.MissingSince != 0 || Stage.Place(player.At(person.Index), out _) == null)
                return "Waiting for your partner to appear.";
        }
        return null;
    }

    /// <summary>The pivot for the playing panel and the in-world handles.</summary>
    public (Vector3 At, float Yaw)? DrawnFor(int who)
    {
        if (!SharedMovement)
            return Grouped ? DrawnInGroup(who) : Drawn();
        if (PickProblem(who) != null)
            return null;
        var pivot = People[Targets[who].Pivot];
        return Stage.Place(player.At(pivot.Index), out var yaw) is { } at ? (at, yaw) : null;
    }

    /// <summary>Shared moves never go through the cast's actor writer. Every participant moves their own body with Simple Heels.</summary>
    public void MoveSelected(int who, Vector3 at, float yaw)
    {
        joinMoves = null;
        if (Grouped)
        {
            MoveInGroup(who, at, yaw);
            return;
        }
        if (who == 0)
        {
            MoveTo(at, yaw);
            return;
        }
        if (!SharedMovement || PickProblem(who) != null || Host(out var facing) is not { } host)
            return;
        var target = Targets[who];
        if (drag == null || drag.Target != target)
        {
            var start = new Standing[People.Count];
            for (var i = 0; i < People.Count; i++)
            {
                if (!target.Includes(i))
                    continue;
                if (Stage.Place(player.At(People[i].Index), out var turn) is not { } here)
                    return;
                start[i] = new Standing(here, turn);
            }
            drag = new SharedDrag(target, start);
        }
        Span<Placement> places = stackalloc Placement[People.Count];
        if (!drag.TryPlace(Placement.Between(host, facing, at, yaw), places))
            return;
        for (var i = 0; i < People.Count; i++)
        {
            if (!target.Includes(i))
                continue;
            if (!People[i].You)
                session!.MovePartner(i, places[i]);
            else
            {
                MoveTo(at, yaw);
                if (Joined)
                    ownSpot = places[i];
            }
        }
    }

    /// <summary>Only accept a new place while this client can apply it. An ongoing drag of your own character comes first.</summary>
    private void FollowMove(PairSession shared, bool ready)
    {
        var available = startedOn && ready && config.LineUp && !moving && !lineUpFailed && lostSince == 0 &&
            OwnMoveProblem == null && stage!.You!.Detour == null && stage.People[0].Index >= 0;
        var yaw = 0f;
        var anchor = available ? Host(out yaw) : null;
        if (shared.TakeMove(available, anchor.HasValue) is not { } place || anchor is not { } host)
            return;
        var (at, turn) = LineUp.Spot(host, yaw, place);
        MoveTo(at, turn);
        FinishOwnMove();
    }
}
