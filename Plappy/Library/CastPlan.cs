namespace Plappy.Library;

/// <summary>What a new partner is made from. Never someone else who is there: nobody is copied but you.</summary>
internal enum CastKind
{
    You,
    Preset,
    Mcdf,
}

/// <summary>A new partner's source: a preset by its id, an MCDF by its file. Two are equal when their files are the same one, however written.</summary>
internal sealed record CastSource(CastKind Kind, Guid Preset = default, string File = "")
{
    private string FullPath => File.Length == 0 ? string.Empty : Path.GetFullPath(File);

    public bool Equals(CastSource? other) =>
        other != null && Kind == other.Kind && Preset == other.Preset && string.Equals(FullPath, other.FullPath, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() => HashCode.Combine(Kind, Preset, StringComparer.OrdinalIgnoreCase.GetHashCode(FullPath));
}

/// <summary>Who plays a role in GPose.</summary>
internal abstract record CastPick
{
    private CastPick() { }

    /// <summary>Your copy there.</summary>
    internal sealed record You : CastPick;

    /// <summary>The game can reuse both the slot and the address when a Plappy partner is replaced.</summary>
    internal sealed record Actor(int Index, nint Address, int? CastId = null) : CastPick
    {
        public bool Matches(nint address, int? castId) => Address != 0 && Address == address && CastId == castId;
    }

    /// <summary>A partner Plappy adds.</summary>
    internal sealed record New(CastSource Source) : CastPick;
}

/// <summary>
/// Where a role's body comes from: the id of a partner of the cast's that stands there already, or -1 with the source to spawn one from. -1 and
/// no source is you or a scene actor.
/// </summary>
internal readonly record struct CastSeat(int Standing, CastSource? Spawn);

/// <summary>Client-only actors reuse slot addresses and object IDs. Compare the name and home world we actually assigned too.</summary>
internal sealed class SpawnIdentity(ReadOnlySpan<byte> name, ushort world)
{
    private readonly byte[] assigned = UntilZero(name).ToArray();

    public bool Matches(ReadOnlySpan<byte> current, ushort homeWorld) => homeWorld == world && UntilZero(current).SequenceEqual(assigned);

    private static ReadOnlySpan<byte> UntilZero(ReadOnlySpan<byte> bytes) => bytes.IndexOf((byte)0) is >= 0 and var end ? bytes[..end] : bytes;
}

/// <summary>Who takes which role of an animation in GPose. No game access: the offline tests compile this file.</summary>
internal static class CastPlan
{
    /// <summary>The most partners Plappy adds.</summary>
    public const int MostNew = 5;

    /// <summary>Why these picks, one per role, can't play together, or null.</summary>
    public static string? Problem(IReadOnlyList<CastPick> picks)
    {
        if (picks.Count == 0)
            return "This animation has no roles.";
        if (picks.OfType<CastPick.You>().Count() > 1)
            return "You can take one role only.";
        var actors = picks.OfType<CastPick.Actor>().Select(actor => actor.Index).ToList();
        if (actors.Distinct().Count() < actors.Count)
            return "Everyone can take one role only.";
        return picks.OfType<CastPick.New>().Count() > MostNew ? $"Plappy can add {MostNew} partners at most." : null;
    }

    /// <summary>
    /// A seat per pick. In the order of the roles, each new partner is the first of <paramref name="standing"/> with its source that no role
    /// before it took, else a new one is spawned.
    /// </summary>
    public static IReadOnlyList<CastSeat> Assign(IReadOnlyList<CastPick> picks, IReadOnlyList<(int Id, CastSource Source)> standing)
    {
        var free = standing.ToList();
        var seats = new List<CastSeat>(picks.Count);
        foreach (var pick in picks)
        {
            if (pick is not CastPick.New { Source: var source })
                seats.Add(new CastSeat(-1, null));
            else if (free.FindIndex(actor => actor.Source == source) is >= 0 and var at)
            {
                seats.Add(new CastSeat(free[at].Id, null));
                free.RemoveAt(at);
            }
            else
                seats.Add(new CastSeat(-1, source));
        }
        return seats;
    }

    /// <summary>The role the others are placed from: yours when you take one, else the first scene actor's, else the first; -1 without roles.</summary>
    public static int Anchor(IReadOnlyList<CastPick> picks)
    {
        var all = picks.ToList();
        var you = all.FindIndex(pick => pick is CastPick.You);
        var actor = all.FindIndex(pick => pick is CastPick.Actor);
        return you >= 0 ? you : actor >= 0 ? actor : all.Count > 0 ? 0 : -1;
    }
}
