using System.Numerics;
using Ape.Posing;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class LiveHandContactScenarios
{
    public static void Follow()
    {
        var rig = Rig();
        var palm = PalmRig.For(rig, PinChains.HandL)!;
        var rest = rig.RestModel();
        var world = Matrix4x4.CreateScale(1.15f) * Matrix4x4.CreateRotationY(.35f) * Matrix4x4.CreateTranslation(3, 0, -2);
        var normal = Vector3.Normalize(Vector3.TransformNormal(-palm.NormalOf(rest[palm.Hand].Rotation), world));
        var tangent = Vector3.Normalize(Vector3.TransformNormal(palm.Forward, world));
        var point = Vector3.Transform(palm.CentreOf(rest[palm.Hand]), world) - normal * ContactFits.Gap(ContactFit.Natural);
        var picked = new ContactFrame(point, normal, tangent);
        foreach (var actor in new[] { 0, 7 })
        {
            var contact = LiveHandContact.Create(rig, rest, PinChains.HandL, world, Surface(picked, actor), picked);
            Check(contact != null, "APE accepts a reachable palm on the picked actor");
            var fitted = Show(rig, rest, contact!.Follow(rest, world, picked)!);
            var firstCentre = Vector3.Transform(palm.CentreOf(fitted[palm.Hand]), world);
            Near(0, Vector3.Distance(firstCentre, picked.Point + normal * ContactFits.Gap(ContactFit.Natural)), .003f, "palm seats at the Natural gap");

            var animation = rig.Bones.Select(b => b.Reference).ToArray();
            animation[palm.Upper] = animation[palm.Upper] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .12f) };
            foreach (var finger in palm.Fingers.Chains)
                foreach (var joint in finger.Bones)
                    animation[joint] = animation[joint] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .4f) };
            var current = MotionMath.ModelSpace(rig, animation);
            var untouched = current.ToArray();
            // Both actors travel. For self contact the target travels with the source. A partner turns separately around the contact.
            var travel = Matrix4x4.CreateRotationY(.2f) * Matrix4x4.CreateTranslation(-.5f, .1f, 1);
            var nextWorld = world * travel;
            var turn = Quaternion.CreateFromAxisAngle(normal, actor == 0 ? 0 : .16f);
            var offset = actor == 0 ? Vector3.Zero : -tangent * .015f;
            var moved = new ContactFrame(Vector3.Transform(picked.Point + offset, travel),
                Vector3.TransformNormal(Vector3.Transform(normal, turn), travel),
                Vector3.TransformNormal(Vector3.Transform(tangent, turn), travel));
            var turns = contact.Follow(current, nextWorld, moved)!;
            var shown = Show(rig, current, turns);
            var centre = Vector3.Transform(palm.CentreOf(shown[palm.Hand]), nextWorld);
            var expected = Vector3.Transform(picked.Point + offset + Vector3.Transform(firstCentre - picked.Point, turn), travel);
            Near(0, Vector3.Distance(centre, expected), .0005f, "animated palm stays at the same spot");
            var firstAlong = Vector3.TransformNormal(Vector3.Transform(palm.Forward, fitted[palm.Hand].Rotation), world);
            var nextAlong = Vector3.TransformNormal(Vector3.Transform(palm.Forward, shown[palm.Hand].Rotation), nextWorld);
            Near(0, Vector3.Distance(nextAlong, Vector3.TransformNormal(Vector3.Transform(firstAlong, turn), travel)), .0005f,
                "rotation about the surface normal carries the hand");
            var before = MotionMath.LocalSpace(rig, fitted);
            var after = MotionMath.LocalSpace(rig, shown);
            foreach (var chain in palm.Fingers.Chains)
                foreach (var joint in chain.Bones)
                    Near(1, Math.Abs(Quaternion.Dot(before[joint].Rotation, after[joint].Rotation)), .00001f, "fitted finger holds against animation");
            var repeated = contact.Follow(current, nextWorld, moved)!;
            Check(turns.Count == repeated.Count && turns.All(pair => repeated[pair.Key] == pair.Value), "repeated animation sample stays still");
            Check(!turns.ContainsKey("untouched") && current.SequenceEqual(untouched), "contact leaves animation inputs and independent bones alone");
            var resizedWorld = Matrix4x4.CreateScale(1.02f) * nextWorld;
            var resized = Show(rig, current, contact.Follow(current, resizedWorld, moved)!);
            Near(0, Vector3.Distance(Vector3.Transform(palm.CentreOf(resized[palm.Hand]), resizedWorld), expected), .0005f,
                "changing source scale holds the partner's world-space location and gap");
            Check(contact.Follow(current, nextWorld, moved with { Point = moved.Point + new Vector3(3) }) == null, "release an unreachable hold");
            Check(contact.Follow(current, nextWorld, moved with { Tangent = Vector3.Zero }) == null, "release a degenerate triangle");
        }
        Check(LiveHandContact.Create(rig, rest, PinChains.HandR, world, Surface(picked, 0), picked) == null, "a missing hand cannot start contact");
        var far = picked with { Point = picked.Point + tangent * 3 };
        Check(LiveHandContact.Create(rig, rest, PinChains.HandL, world, Surface(far, 7), far) == null, "reject a picked surface outside the arm's reach");
    }

    private static MotionTransform[] Show(PoseRig rig, MotionTransform[] model, Dictionary<string, Quaternion> turns)
    {
        var local = MotionMath.LocalSpace(rig, model);
        for (var i = 0; i < local.Length; i++)
            if (turns.TryGetValue(rig.Bones[i].Name, out var turn))
                local[i] = local[i] with { Rotation = Quaternion.Normalize(local[i].Rotation * turn) };
        return MotionMath.ModelSpace(rig, local);
    }

    private static PoseRig Rig()
    {
        var bones = new List<RigBone>();
        short Add(string name, short parent, Vector3 offset)
        {
            bones.Add(new RigBone(name, parent, MotionTransform.Identity with { Position = offset }));
            return (short)(bones.Count - 1);
        }
        Add("n_root", -1, Vector3.Zero);
        Add("j_ude_a_l", 0, new(.15f, 1.3f, 0));
        Add("j_ude_b_l", 1, new(.21f, -.13f, -.04f));
        Add(PinChains.HandL, 2, new(.14f, -.16f, .06f));
        var across = -.03f;
        foreach (var name in new[] { "hito", "naka", "kusu", "ko" })
        {
            var root = Add($"j_{name}_a_l", 3, new(.065f, 0, across));
            Add($"j_{name}_b_l", root, new(.035f, 0, 0));
            across += .02f;
        }
        Add("untouched", 0, Vector3.UnitZ);
        return new PoseRig("hand", [.. bones]);
    }

    private static BodySurface Surface(ContactFrame frame, int actor)
    {
        var x = frame.Tangent * .2f;
        var y = Vector3.Cross(frame.Normal, x);
        return new([frame.Point - x - y, frame.Point + x - y, frame.Point + x + y, frame.Point - x + y],
            [frame.Normal, frame.Normal, frame.Normal, frame.Normal], [0, 1, 2, 0, 2, 3], [0, 0], [false, false], [0, 0, 0, 0], ["body"], [actor]);
    }
}
