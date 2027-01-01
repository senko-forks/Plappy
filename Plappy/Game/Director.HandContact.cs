using Dalamud.Game.ClientState.Objects.SubKinds;
using Plappy.Sync;

namespace Plappy.Game;

internal sealed unsafe partial class Director
{
    public PairSession? ContactSession => startedOn && lostSince == 0 && !client.IsGPosing &&
        session is { Stage: SessionStage.Playing } playing && playing.Packet.Can.HasFlag(Can.HandContact) ? playing : null;

    // Packet roles and stage people have the same order, even when the host picked another animation part.
    // Seek ties a remote role's index and entity to the Slappy UID and invitation token it actually accepted.
    public IPlayerCharacter? ContactPlayer(int role)
    {
        if (ContactSession is not { } shared || (uint)role >= People.Count || role >= shared.Packet.Roles.Count)
            return null;
        var person = People[role];
        if (person.Uid != shared.Packet.Roles[role].Uid || person.MissingSince != 0 || person.State != Readiness.Ready ||
            (shared.Packet.Posing & (1 << role)) != 0 || (uint)person.Index >= objects.Length ||
            objects[person.Index] is not IPlayerCharacter actor || actor.Address == 0 ||
            (person.You ? person.Index != 0 || person.Uid != shared.Self : person.Index == 0 || actor.EntityId != person.Entity))
            return null;
        return actor;
    }

    public int? ContactRole(ContactActor target)
    {
        for (var i = 0; i < People.Count; i++)
            if (People[i].Index == target.Index && ContactPlayer(i) is { } actor && actor.Address == target.Address &&
                actor.GameObjectId == target.Id)
                return i;
        return null;
    }
}
