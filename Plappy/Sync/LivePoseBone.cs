using System.Collections;
using System.Numerics;

namespace Plappy.Sync;

internal readonly record struct LivePoseBone(string Name, int Partial, string Label);

internal static class LivePoseCatalog
{
    private static IList Partials(object skeleton) => (IList)skeleton.GetType().GetProperty("Partials")!.GetValue(skeleton)!;

    public static bool SamePose(object skeleton, int partial, nint pose)
    {
        var parts = Partials(skeleton);
        if ((uint)partial >= parts.Count || parts[partial] is not { } part)
            return false;
        var poses = (IList)part.GetType().GetProperty("Poses")!.GetValue(part)!;
        return pose != 0 && poses.Count != 0 && Equals(poses[0], pose);
    }

    public static IReadOnlyList<LivePoseBone> List(object skeleton)
    {
        var result = new List<LivePoseBone>();
        var parts = Partials(skeleton);
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i] is not { } part)
                continue;
            var poses = (IList)part.GetType().GetProperty("Poses")!.GetValue(part)!;
            if (poses.Count == 0 || Equals(poses[0], nint.Zero))
                continue;
            var bones = (IDictionary)part.GetType().GetProperty("Bones")!.GetValue(part)!;
            foreach (var bone in bones.Values)
            {
                if (bone == null)
                    continue;
                var type = bone.GetType();
                // Heels copies the parent transform over connected partial roots after applying stacks.
                if (type.GetField("IsPartialRoot")!.GetValue(bone) is true &&
                    type.GetField("IsSkeletonRoot")!.GetValue(bone) is false && type.GetField("Parent")!.GetValue(bone) != null)
                    continue;
                if (type.GetField("Name")!.GetValue(bone) is string { Length: > 0 } name)
                    result.Add(new(name, i, type.GetProperty("FriendlyName")?.GetValue(bone) as string ?? name));
            }
        }
        return result;
    }
}

internal static class LivePoseRotation
{
    // Heels post-multiplies the joint. Compare with mouse-down so the moving clip is never baked in.
    public static Quaternion? Delta(Quaternion start, Matrix4x4 dragged)
    {
        if (!Matrix4x4.Decompose(dragged, out _, out var current, out _))
            return null;
        var turn = Quaternion.Conjugate(start) * current;
        return turn.LengthSquared() is > .000001f and < float.PositiveInfinity ? Quaternion.Normalize(turn) : null;
    }
}
