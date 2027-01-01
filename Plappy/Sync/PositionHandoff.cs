namespace Plappy.Sync;

/// <summary>Who keeps a position even if they take another role. A recycled scene slot or a newly added cast actor has a different key.</summary>
internal readonly record struct PositionActor(int CastId, int Index, nint Address, ulong ObjectId, string? Uid)
{
    public static PositionActor Self => default;
    public static PositionActor Cast(int id) => new(id, 0, 0, 0, null);
    public static PositionActor Scene(int index, nint address, ulong id) => new(0, index, address, id, null);
    public static PositionActor Peer(string uid) => new(0, 0, 0, 0, uid);
}

/// <summary>Where the last cast stood and the local player's offset, without their chair or shoe height.</summary>
internal sealed record PositionHandoff(uint Territory, bool Posed, IReadOnlyDictionary<PositionActor, Standing> Actors, Placement? OwnOffset)
{
    public bool InScene(uint territory, bool posed) => Territory == territory && Posed == posed;

    /// <summary>A late host draw can still be needed for our own position, even when no partner needs moving.</summary>
    public bool Pending(int partners, bool keptSelf) => partners != 0 || !keptSelf && For(PositionActor.Self) != null;

    public Standing? For(PositionActor actor) => Actors.TryGetValue(actor, out var standing) &&
        float.IsFinite(standing.At.X + standing.At.Y + standing.At.Z + standing.Yaw) ? standing : null;

    /// <summary>The same standing position expressed from the next animation's anchor.</summary>
    public Placement? From(PositionActor actor, Standing anchor, bool shared = false)
    {
        if (For(actor) is not { } spot)
            return null;
        var place = Placement.Between(anchor.At, anchor.Yaw, spot.At, spot.Yaw);
        return !shared || SharedMove.InReach(place) ? place : null;
    }
}
