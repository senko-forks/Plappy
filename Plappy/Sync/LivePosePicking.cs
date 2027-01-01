using System.Numerics;

namespace Plappy.Sync;

internal enum LivePoseArea { Body, Face, Hair }

/// <summary>Instant Pose's dot projection and hit testing, with a second click to reach a joint hidden under another.</summary>
internal static class LivePosePicking
{
    public static bool Project(Vector3 point, Matrix4x4 toClip, Vector2 origin, Vector2 size, out Vector2 screen)
    {
        var clip = Vector4.Transform(new Vector4(point, 1), toClip);
        screen = default;
        if (!(clip.W > .0001f && MathF.Abs(clip.X) <= clip.W && MathF.Abs(clip.Y) <= clip.W))
            return false;
        screen = origin + new Vector2(1 + clip.X / clip.W, 1 - clip.Y / clip.W) * size * .5f;
        return true;
    }

    public static LivePoseArea Area(IReadOnlyList<LivePoseBone> bones, int[] parents, int index)
    {
        var face = bones[index].Partial == 1;
        for (int i = index, left = bones.Count; i >= 0 && left-- > 0; i = parents[i])
        {
            var bone = bones[i];
            if (bone.Partial == 2 || bone.Name.StartsWith("j_kami_", StringComparison.Ordinal) ||
                bone.Name.StartsWith("j_ex_h", StringComparison.Ordinal) || bone.Name.StartsWith("j_ex_met_va", StringComparison.Ordinal))
                return LivePoseArea.Hair;
            face |= i != index && bone.Name == "j_kao";
        }
        return face ? LivePoseArea.Face : LivePoseArea.Body;
    }

    public static bool Helper(string name) => name.StartsWith("n_", StringComparison.Ordinal) || name.StartsWith("nf_", StringComparison.Ordinal);

    public static int Nearest(Vector2[] at, bool[] shown, bool[] helper, Vector2 mouse, float reach, int selected)
    {
        var nearest = -1;
        var best = reach * reach;
        for (var i = 0; i < at.Length; i++)
        {
            if (!shown[i])
                continue;
            var distance = Vector2.DistanceSquared(at[i], mouse);
            if (distance >= reach * reach)
                continue;
            // Where a helper and a joint coincide, choose the joint first.
            if (nearest >= 0 && Vector2.DistanceSquared(at[i], at[nearest]) <= 1 && helper[i] != helper[nearest]
                ? helper[i] : distance >= best)
                continue;
            nearest = i;
            best = distance;
        }
        if (nearest < 0 || selected < 0 || !shown[selected] || Vector2.DistanceSquared(at[selected], at[nearest]) > 1)
            return nearest;
        for (var step = 1; step < at.Length; step++)
        {
            var i = (selected + step) % at.Length;
            if (shown[i] && Vector2.DistanceSquared(at[i], at[nearest]) <= 1)
                return i;
        }
        return nearest;
    }
}
