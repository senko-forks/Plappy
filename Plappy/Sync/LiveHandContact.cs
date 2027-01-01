using System.Numerics;
using Ape.Posing;

namespace Plappy.Sync;

/// <summary>World-space point and two directions on the same posed triangle. The tangent carries a hand around turns about the normal.</summary>
internal readonly record struct ContactFrame(Vector3 Point, Vector3 Normal, Vector3 Tangent)
{
    internal static bool Basis(Vector3 normal, Vector3 tangent, out Quaternion orientation)
    {
        orientation = Quaternion.Identity;
        if (!(normal.LengthSquared() is > 1e-12f and < float.PositiveInfinity))
            return false;
        var up = Vector3.Normalize(normal);
        var across = tangent - Vector3.Dot(tangent, up) * up;
        if (!(across.LengthSquared() is > 1e-12f and < float.PositiveInfinity))
            return false;
        across = Vector3.Normalize(across);
        var along = Vector3.Cross(across, up);
        orientation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            across.X, across.Y, across.Z, 0,
            up.X, up.Y, up.Z, 0,
            along.X, along.Y, along.Z, 0,
            0, 0, 0, 1)));
        return true;
    }

    public bool Orientations(Matrix4x4 world, out Matrix4x4 inverse, out Quaternion worldFrame, out Quaternion modelFrame)
    {
        worldFrame = modelFrame = Quaternion.Identity;
        // A tangent is a displacement. A normal follows the inverse transpose, including under nonuniform actor scale.
        return Matrix4x4.Invert(world, out inverse) && float.IsFinite(Point.LengthSquared()) &&
            Basis(Normal, Tangent, out worldFrame) && Basis(Vector3.TransformNormal(Normal, Matrix4x4.Transpose(world)),
                Vector3.TransformNormal(Tangent, inverse), out modelFrame);
    }
}

/// <summary>APE fits the palm and fingers to the mesh once. Each animation frame reaches for that fit in the moving triangle's frame.</summary>
internal sealed class LiveHandContact
{
    private readonly PoseRig rig;
    private readonly PalmRig palm;
    private readonly PinChain chain;
    private readonly LimbRest rest;
    private readonly Quaternion wristInSurface;
    private readonly Vector3 centreInSurface;
    private readonly (int Bone, Quaternion Local)[] fingers;
    private readonly Quaternion[] armTurns;
    private readonly MotionTransform[] model, local;

    private LiveHandContact(PoseRig rig, PalmRig palm, string hand, MotionTransform[] original, MotionTransform[] fitted, Quaternion wristInSurface, Vector3 centreInSurface)
    {
        (this.rig, this.palm, this.wristInSurface, this.centreInSurface) = (rig, palm, wristInSurface, centreInSurface);
        (chain, rest) = PinSolver.Limb(rig, hand);
        model = new MotionTransform[fitted.Length];
        local = MotionMath.LocalSpace(rig, fitted);
        var start = MotionMath.LocalSpace(rig, original);
        armTurns = [.. chain.Bones.Select(i => Quaternion.Normalize(Quaternion.Inverse(start[i].Rotation) * local[i].Rotation))];
        // Include intermediate metacarpals on custom rigs so an animated finger base retains the seated shape.
        var joints = new HashSet<int>();
        foreach (var finger in palm.Fingers.Chains)
        {
            var joint = finger.Bones[^1];
            while (joint >= 0 && joint != palm.Hand)
            {
                if (!joints.Add(joint))
                    break;
                joint = rig.Bones[joint].Parent;
            }
        }
        fingers = [.. joints.Select(i => (i, local[i].Rotation))];
    }

    /// <summary>A full Instant Pose hand-contact solve on a managed snapshot, suitable for a worker.</summary>
    public static LiveHandContact? Create(PoseRig rig, MotionTransform[] model, string hand, Matrix4x4 sourceWorld,
        BodySurface targetWorldSurface, ContactFrame pickedFrame)
    {
        if (hand is not (PinChains.HandL or PinChains.HandR) || model.Length != rig.Bones.Length ||
            !pickedFrame.Orientations(sourceWorld, out var inverse, out var worldFrame, out var modelFrame))
            return null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < model.Length; i++)
            if (rig.Bones[i].Parent < -1 || rig.Bones[i].Parent >= i || string.IsNullOrEmpty(rig.Bones[i].Name) ||
                !names.Add(rig.Bones[i].Name) || !LivePoseLimb.Valid(model[i]) || !LivePoseLimb.Valid(rig.Bones[i].Reference))
                return null;
        if (!names.Contains(hand) || ContactArm.Limb(rig, hand) is not { } arm || HandContactDrag.For(rig, hand, arm) is not { } contact)
            return null;
        foreach (var finger in contact.Palm.Fingers.Chains)
        {
            var joint = finger.Bones[^1];
            while (joint >= 0 && joint != contact.Palm.Hand)
                joint = rig.Bones[joint].Parent;
            if (joint < 0)
                return null;
        }
        contact.Fit = ContactFit.Natural;
        contact.Surface = new ContactSurface(targetWorldSurface, sourceWorld);
        contact.Placed = pickedFrame.Point;
        var palm = contact.Palm;
        var wrist = model[palm.Hand];
        var centre = Vector3.Transform(pickedFrame.Point + Vector3.Normalize(pickedFrame.Normal) * ContactFits.Gap(contact.Fit), inverse);
        var aim = wrist.Position + centre - palm.CentreOf(wrist);
        if (!float.IsFinite(aim.LengthSquared()))
            return null;
        var fitted = contact.Apply(model, arm.MoveTo(model, aim, 0), aim, 0, full: true);
        if (contact.Last is not { Snapped: true, OutOfReach: false } || !LivePoseLimb.Valid(fitted[palm.Hand]))
            return null;
        var placed = fitted[palm.Hand];
        var centreOffset = Vector3.Transform(palm.CentreOf(placed), sourceWorld) - pickedFrame.Point;
        return new LiveHandContact(rig, palm, hand, model, fitted, Quaternion.Normalize(Quaternion.Inverse(modelFrame) * placed.Rotation),
            Vector3.Transform(centreOffset, Quaternion.Inverse(worldFrame)));
    }

    /// <summary>Post-multiplied local rotations from this frame's animation. Null if the hand cannot reach the spot.</summary>
    public Dictionary<string, Quaternion>? Follow(MotionTransform[] baseModel, Matrix4x4 sourceWorld, ContactFrame frame)
    {
        if (baseModel.Length != model.Length || !frame.Orientations(sourceWorld, out var inverse, out var worldFrame, out var modelFrame))
            return null;
        for (var i = 0; i < model.Length; i++)
        {
            if (!LivePoseLimb.Valid(baseModel[i]))
                return null;
            model[i] = baseModel[i];
            var parent = rig.Bones[i].Parent;
            local[i] = parent < 0 ? model[i] : MotionMath.Relative(model[parent], model[i]);
        }
        var centre = Vector3.Transform(frame.Point + Vector3.Transform(centreInSurface, worldFrame), inverse);
        var wrist = Quaternion.Normalize(modelFrame * wristInSurface);
        var aim = centre - Vector3.Transform(palm.Centre, wrist);
        if (!float.IsFinite(aim.LengthSquared()))
            return null;
        // The fit may have swung the elbow clear of the body. Seed each new animation pose with the arm APE chose.
        for (var i = 0; i < armTurns.Length; i++)
        {
            var joint = chain.Bones[i];
            local[joint] = local[joint] with { Rotation = Quaternion.Normalize(local[joint].Rotation * armTurns[i]) };
        }
        PinSolver.Refresh(rig, local, model, chain.Bones[0]);
        if (Vector3.DistanceSquared(model[palm.Hand].Position, aim) > 1e-12f)
        {
            // A held point is exact up to the physical reach; a drag's near-extension softening would ease short of it again.
            var reach = Vector3.Distance(model[chain.Root].Position, model[chain.Mid].Position) +
                Vector3.Distance(model[chain.Mid].Position, model[chain.End].Position);
            PinSolver.Reach(rig, local, model, chain, aim, rest, soft: reach);
        }
        var miss = Vector3.TransformNormal(model[palm.Hand].Position - aim, sourceWorld).Length();
        if (!(miss <= HandContactDrag.ReachTolerance))
            return null;

        var before = local[palm.Hand].Rotation;
        var wanted = Quaternion.Normalize(Quaternion.Inverse(model[palm.Forearm].Rotation) * wrist);
        var turns = new Dictionary<string, Quaternion>(fingers.Length + chain.Bones.Length + 2, StringComparer.Ordinal);
        foreach (var joint in chain.Bones)
            Add(joint, local[joint].Rotation);
        Add(palm.Hand, wanted);
        if (palm.Helper >= 0)
            Add(palm.Helper, MotionMath.HelperTurn(rig, palm.Hand, before, wanted, local[palm.Helper].Rotation));
        foreach (var (bone, rotation) in fingers)
            Add(bone, rotation);
        return turns;

        void Add(int bone, Quaternion rotation)
        {
            var parent = rig.Bones[bone].Parent;
            var original = parent < 0 ? baseModel[bone].Rotation : Quaternion.Inverse(baseModel[parent].Rotation) * baseModel[bone].Rotation;
            var delta = Quaternion.Normalize(Quaternion.Inverse(original) * rotation);
            if (new Vector3(delta.X, delta.Y, delta.Z).LengthSquared() >= 2e-8f)
                turns[rig.Bones[bone].Name] = delta;
        }
    }
}
