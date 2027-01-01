using System.Numerics;
using Ape.Posing;

namespace Plappy.Sync;

/// <summary>One hand or foot drag. Every target is solved from the drawn pose captured on mouse-down.</summary>
internal sealed class LivePoseLimb
{
    private readonly PoseRig rig;
    private readonly MotionTransform[] start, startLocal, model, local;
    private readonly PinChain chain;
    private readonly LimbRest rest;

    private LivePoseLimb(PoseRig rig, MotionTransform[] start, PinChain chain, LimbRest rest)
    {
        (this.rig, this.start, this.chain, this.rest) = (rig, start, chain, rest);
        startLocal = MotionMath.LocalSpace(rig, start);
        model = new MotionTransform[start.Length];
        local = new MotionTransform[start.Length];
    }

    /// <summary>The reference pose belongs to the rig. The model pose already includes the drawn character's bone scales.</summary>
    public static LivePoseLimb? Create(PoseRig rig, MotionTransform[] start, string bone)
    {
        if (start.Length != rig.Bones.Length || bone is not (PinChains.HandL or PinChains.HandR or PinChains.FootL or PinChains.FootR))
            return null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < start.Length; i++)
        {
            var joint = rig.Bones[i];
            if (joint.Parent < -1 || joint.Parent >= i || string.IsNullOrEmpty(joint.Name) || !names.Add(joint.Name) ||
                !Valid(start[i]) || !Valid(joint.Reference))
                return null;
        }
        if (!names.Contains(bone))
            return null;
        var (chain, rest) = PinSolver.Limb(rig, bone);
        if (chain.Shape != PinChainShape.Limb ||
            Vector3.DistanceSquared(start[chain.Root].Position, start[chain.Mid].Position) < 1e-12f ||
            Vector3.DistanceSquared(start[chain.Mid].Position, start[chain.End].Position) < 1e-12f)
            return null;
        return new LivePoseLimb(rig, start, chain, rest);
    }

    internal static bool Valid(MotionTransform transform) =>
        float.IsFinite(transform.Position.LengthSquared()) && float.IsFinite(transform.Scale.LengthSquared()) &&
        transform.Rotation.LengthSquared() is > 1e-12f and < float.PositiveInfinity;

    /// <summary>Post-multiplied turns to append to the existing LivePose stacks. Each parent's turn carries its children.</summary>
    public Dictionary<string, Quaternion>? Solve(Vector3 modelDisplacement, float bendDegrees = 0)
    {
        if (modelDisplacement == Vector3.Zero && bendDegrees == 0)
            return [];
        var aim = start[chain.End].Position + modelDisplacement;
        if (!float.IsFinite(aim.LengthSquared()) || !float.IsFinite(bendDegrees))
            return null;
        start.CopyTo(model, 0);
        startLocal.CopyTo(local, 0);
        PinSolver.Reach(rig, local, model, chain, PinSolver.DragAim(start, chain, aim), rest, bend: bendDegrees);
        var turns = new Dictionary<string, Quaternion>(chain.Bones.Length, StringComparer.Ordinal);
        foreach (var i in chain.Bones)
        {
            var delta = Quaternion.Normalize(Quaternion.Inverse(startLocal[i].Rotation) * local[i].Rotation);
            if (!float.IsFinite(delta.LengthSquared()))
                return null;
            // Same angular noise threshold as InstantPose uses when reading back an IK edit.
            if (new Vector3(delta.X, delta.Y, delta.Z).LengthSquared() >= 2e-8f)
                turns.Add(rig.Bones[i].Name, delta);
        }
        return turns;
    }
}
