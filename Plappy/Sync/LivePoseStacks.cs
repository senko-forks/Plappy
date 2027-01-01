using System.Numerics;
using Plappy.Library;

namespace Plappy.Sync;

/// <summary>Plappy's own rotations, independent of the player's authored Heels stacks. A drag replaces its
/// preview from a fixed starting pose. Completed edits stay in memory until the playback session ends.</summary>
internal sealed class LivePoseStacks
{
    private Dictionary<(int Partial, string Name), Quaternion> turns = [];
    private Dictionary<(int Partial, string Name), Quaternion>? start, undo;
    public bool Changed => turns.Count != 0;
    public bool CanUndo => start == null && undo != null;

    public bool TryGet(int partial, string name, out Quaternion value) => turns.TryGetValue((partial, name), out value);

    public List<SavedBoneTurn> Snapshot() => turns.Select(pair =>
        new SavedBoneTurn(pair.Key.Name, pair.Key.Partial, pair.Value.X, pair.Value.Y, pair.Value.Z, pair.Value.W)).ToList();

    public void Reset(IReadOnlyList<SavedBoneTurn>? saved = null)
    {
        start = undo = null;
        turns = [];
        if (saved == null)
            return;
        foreach (var item in saved)
        {
            if (item == null || item.Partial is < 0 or >= 64 || string.IsNullOrEmpty(item.Name))
                continue;
            var turn = new Quaternion(item.X, item.Y, item.Z, item.W);
            if (Valid(turn))
                turns[(item.Partial, item.Name)] = Quaternion.Normalize(turn);
        }
    }

    private static bool Valid(Quaternion turn) => turn.LengthSquared() is > .000001f and < float.PositiveInfinity;

    public void Begin() => start = turns;

    public bool Preview(int partial, IReadOnlyDictionary<string, Quaternion> deltas)
    {
        if (start == null)
            return false;
        var next = new Dictionary<(int, string), Quaternion>(start);
        var changed = false;
        foreach (var (name, value) in deltas)
        {
            if (!Valid(value))
                return false;
            var delta = Quaternion.Normalize(value);
            if (delta == Quaternion.Identity || delta == -Quaternion.Identity)
                continue;
            var key = (partial, name);
            var composed = Quaternion.Normalize(start.GetValueOrDefault(key, Quaternion.Identity) * delta);
            if (composed == Quaternion.Identity || composed == -Quaternion.Identity)
                next.Remove(key);
            else
                next[key] = composed;
            changed = true;
        }
        turns = changed ? next : start;
        return true;
    }

    public void End(bool cancel = false)
    {
        if (start == null)
            return;
        if (cancel)
            turns = start;
        else if (!ReferenceEquals(start, turns))
            undo = start;
        start = null;
    }

    public void Undo()
    {
        if (!CanUndo)
            return;
        turns = undo!;
        undo = null;
    }
}
