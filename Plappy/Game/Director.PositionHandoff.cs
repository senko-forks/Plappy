using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Plappy.Sync;

namespace Plappy.Game;

internal sealed unsafe partial class Director
{
    private PositionHandoff? previousPositions;
    private (uint Territory, bool Posed) positionScene;
    private bool picturePlayback, keptJoinPosition;
    private (PositionHandoff Positions, int Remaining, long Until)? joinMoves;

    public void ClearKeptPositions()
    {
        previousPositions = null;
        joinMoves = null;
    }

    private PositionHandoff? StoredPositions => config.KeepPositions &&
        previousPositions is { } kept && kept.InScene(client.TerritoryType, client.IsGPosing) ? kept : null;

    private PositionHandoff? KeptPositions => picturePlayback ? null : StoredPositions;

    private bool PositionSceneChanging => conditions.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51);

    private PositionActor PositionKey(Participant person) => person.You ? PositionActor.Self
        : person.Cast is { } partner ? PositionActor.Cast(partner.Id)
        : person.Uid.Length != 0 ? PositionActor.Peer(person.Uid) : PositionActor.Scene(person.Index, person.Address, objects[person.Index]?.GameObjectId ?? 0);

    private Standing? StandingOf(Participant person) => Stage.Place(player.At(person.Index), out var yaw) is { } at ? new Standing(at, yaw) : null;

    private bool StillPresent(Participant person) => person.Address != 0 && (nint)player.At(person.Index) == person.Address &&
        cast.Of(person.Index) == person.Cast;

    private PositionHandoff? CapturePositions()
    {
        if (!config.KeepPositions || picturePlayback || !startedOn || stage is not { } on ||
            positionScene != (client.TerritoryType, client.IsGPosing) || PositionSceneChanging ||
            YouPlay && (player.At(0) == null || Moved))
            return null;
        var actors = new Dictionary<PositionActor, Standing>();
        Placement? ownOffset = null;
        var anchor = on.People[0];
        var hostYaw = 0f;
        var hostAt = session == null ? null : Host(out hostYaw);
        foreach (var person in on.People)
        {
            if (person.Index < 0 || Casts && !StillPresent(person) ||
                person.Entity is { } entity && objects[person.Index]?.EntityId != entity)
                continue;
            if (StandingOf(person) is not { } standing)
                continue;
            if (person.You && moving)
                standing = new Standing(movedTo.At, movedTo.Yaw);
            else if (!person.You && person != anchor && hostAt is { } from)
            {
                // A shared partner can still be catching up to the last move the host accepted.
                var place = session!.Packet.Roles.First(role => role.Uid == person.Uid).Place;
                var (at, turn) = LineUp.Spot(from, hostYaw, place);
                standing = new Standing(at, turn);
            }
            actors[PositionKey(person)] = standing;
            if (person.You && YouPlay)
                ownOffset = OwnOffset(person, standing.Yaw, useDrag: moving);
        }
        return new PositionHandoff(positionScene.Territory, positionScene.Posed, actors, ownOffset);
    }

    private void KeepOwnPosition()
    {
        if (KeptPositions?.OwnOffset is { } offset)
            savedOffset = offset;
    }

    // Use the ordinary packet's placements so everyone starts with the same formation.
    private static Placement? CarryInvitePlace(PositionHandoff kept, string uid, Standing anchor, Vector3 drawn)
    {
        if (kept.From(PositionActor.Peer(uid), anchor, shared: true) is { } place &&
            LineUp.CanShift(drawn, LineUp.Spot(anchor.At, anchor.Yaw, place).At, anchor.At))
            return place;
        return null;
    }

    private void KeepJoinPosition(Participant you, long now)
    {
        // An emote can start before its host is drawn. Give our own spot the same retry window as the other roles.
        var kept = !startedOn ? KeptPositions : joinMoves is { } pending && now < pending.Until && lostSince == 0 &&
            !PositionSceneChanging && pending.Positions.InScene(client.TerritoryType, client.IsGPosing) ? pending.Positions : null;
        if (kept == null || StandingOf(you) is not { } here || Host(out var yaw) is not { } at)
            return;
        keptJoinPosition = true;
        if (kept.From(PositionActor.Self, new Standing(at, yaw), shared: true) is { } mine &&
            LineUp.CanShift(here.At, LineUp.Spot(at, yaw, mine).At, at))
            you.Place = (ownSpot = mine).Value;
    }

    private void BeginKeptPositions(Stage on, long now)
    {
        if (KeptPositions is not { } kept)
            return;
        previousPositions = null;
        if (session is { Host: false })
        {
            var remaining = 0;
            for (var i = 0; i < on.People.Count; i++)
                if (!on.People[i].You && kept.For(PositionKey(on.People[i])) != null)
                    remaining |= 1 << i;
            if (kept.Pending(remaining, keptJoinPosition))
                joinMoves = (kept, remaining, now + VisitWait);
            return;
        }
        if (!Casts || StandingOf(on.People[0]) is not { } anchor)
            return;
        var first = on.People[0];
        if (kept.For(PositionKey(first)) is { } oldAnchor)
        {
            // The former anchor may have changed roles, and a GPose actor was put back by the previous stage.
            if (!(first.You && YouPlay) && anchor.Off(oldAnchor))
            {
                var character = player.At(first.Index);
                if (first.Cast == null)
                    first.Before ??= ActorPlace.Of(character);
                MovePlacedActor(character, oldAnchor.At, oldAnchor.Yaw);
            }
            anchor = oldAnchor;
        }
        foreach (var person in on.People.Skip(1))
            if (kept.From(PositionKey(person), anchor) is { } place)
                person.Place = place;
    }

    private void SendKeptMoves(Stage on, long now)
    {
        if (joinMoves is not { } pending)
            return;
        if (now >= pending.Until || PositionSceneChanging || !pending.Positions.InScene(client.TerritoryType, client.IsGPosing) ||
            session is not { Host: false, Stage: SessionStage.Playing } shared)
        {
            joinMoves = null;
            return;
        }
        if (lostSince != 0 || Host(out var yaw) is not { } at)
            return;
        var canMove = shared.Packet.Movable & ~shared.Packet.Posing & pending.Remaining;
        for (var i = 0; i < on.People.Count; i++)
        {
            var bit = 1 << i;
            if ((canMove & bit) == 0 || StandingOf(on.People[i]) is not { } drawn)
                continue;
            pending.Remaining &= ~bit;
            var actor = PositionKey(on.People[i]);
            if (pending.Positions.For(actor) is not { } target || !LineUp.CanShift(drawn.At, target.At, at) ||
                pending.Positions.From(actor, new Standing(at, yaw), shared: true) is not { } place)
                continue;
            var (assignedAt, assignedYaw) = LineUp.Spot(at, yaw, shared.Packet.Roles[i].Place);
            var assigned = i == 0 ? drawn : new Standing(assignedAt, assignedYaw);
            if (assigned.Off(target))
                shared.MovePartner(i, place);
        }
        joinMoves = pending.Positions.Pending(pending.Remaining, keptJoinPosition) ? pending : null;
    }
}
