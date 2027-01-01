using System.Numerics;
using Ape.Posing;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class LivePoseLimbScenarios
{
    public static void Reach()
    {
        foreach (var (upper, lower, end) in new[]
        {
            ("j_ude_a_l", "j_ude_b_l", PinChains.HandL), ("j_ude_a_r", "j_ude_b_r", PinChains.HandR),
            ("j_asi_a_l", "j_asi_b_l", PinChains.FootL), ("j_asi_a_r", "j_asi_b_r", PinChains.FootR),
        })
        {
            var rig = new PoseRig("test", [
                new RigBone("n_root", -1, MotionTransform.Identity),
                new RigBone(upper, 0, At(new Vector3(.1f, 1, 0))),
                new RigBone(lower, 1, At(new Vector3(.04f, -.3f, .05f))),
                new RigBone(end, 2, At(new Vector3(.02f, -.3f, -.05f))),
                new RigBone("other", 0, At(Vector3.UnitX)),
            ]);
            var current = rig.Bones.Select(b => b.Reference).ToArray();
            current[0] = current[0] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .8f) };
            current[1] = current[1] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f) };
            var model = MotionMath.ModelSpace(rig, current);
            var drag = LivePoseLimb.Create(rig, model, end)!;
            var target = Vector3.Lerp(model[3].Position, model[1].Position, .25f) + new Vector3(.02f, 0, .04f);
            var move = target - model[3].Position;
            var turns = drag.Solve(move)!;
            Check(turns.Count == 2 && turns.ContainsKey(upper) && turns.ContainsKey(lower), $"{end} turns only its two limb joints");

            var after = (MotionTransform[])current.Clone();
            for (var i = 0; i < after.Length; i++)
                if (turns.TryGetValue(rig.Bones[i].Name, out var turn))
                    after[i] = after[i] with { Rotation = Quaternion.Normalize(current[i].Rotation * turn) };
            var shown = MotionMath.ModelSpace(rig, after);
            Near(0, Vector3.Distance(shown[3].Position, target), .0005f, $"{end} reaches through propagated additive rotations");
            Same(model[4], shown[4], $"{end} leaves independent bones in place");
            Same(0, drag.Solve(Vector3.Zero)!.Count, "returning to the start removes the drag");
            var repeated = drag.Solve(move)!;
            Check(turns.All(pair => repeated[pair.Key] == pair.Value), "each update starts from mouse-down");
            var bent = drag.Solve(move, 45)!;
            Check(Math.Abs(Quaternion.Dot(bent[upper], turns[upper])) < .99f, "bend rolls the limb around the reach");
            Check(drag.Solve(new Vector3(float.NaN)) == null, "reject a nonfinite aim");
            Check(LivePoseLimb.Create(rig, model, "other") == null, "reject a non-limb");
            var incomplete = new PoseRig("missing joint", rig.Bones.SetItem(2, rig.Bones[2] with { Name = "unrelated" }));
            Check(LivePoseLimb.Create(incomplete, model, end) == null, "reject an endpoint missing a limb joint");
            model[2] = model[2] with { Rotation = default };
            Check(LivePoseLimb.Create(rig, model, end) == null, "reject an unreadable rotation");
        }
    }

    private static MotionTransform At(Vector3 position) => MotionTransform.Identity with { Position = position };
}
