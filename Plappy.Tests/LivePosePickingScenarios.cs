using System.Numerics;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class LivePosePickingScenarios
{
    public static void Run()
    {
        var camera = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, .1f, 100);
        bool Visible(Vector3 point, out Vector2 at) =>
            LivePosePicking.Project(point, camera, new(13, 17), new(200, 200), out at);
        Check(Visible(new(.5f, .5f, -1), out var spot) && Vector2.Distance(spot, new(163, 67)) < .001f,
            "projected dots include viewport offset and invert camera Y");
        Check(!Visible(Vector3.UnitZ, out _) && !Visible(new(3, 0, -1), out _) && !Visible(new(float.NaN), out _),
            "behind-camera, offscreen and missing joints cannot be picked");

        Vector2[] dots = [new(10, 10), new(10.5f, 10), new(10, 10), new(18, 10)];
        bool[] shown = [true, true, true, true];
        bool[] helper = [LivePosePicking.Helper("n_hand"), LivePosePicking.Helper("j_hand"), LivePosePicking.Helper("nf_other"), false];
        int Pick(int selected = -1) => LivePosePicking.Nearest(dots, shown, helper, dots[0], 10, selected);
        Check(Pick() == 1, "an overlapping helper yields to the real joint");
        Check(Pick(1) == 2 && Pick(2) == 0 && Pick(0) == 1, "repeated clicks cycle coincident bones only");
        shown[0] = shown[2] = false;
        Check(Pick(1) == 1, "cycling never picks a hidden bone");
        shown[1] = false;
        Check(Pick() == 3 && LivePosePicking.Nearest(dots, shown, helper, Vector2.Zero, 10, -1) == -1,
            "pick the nearest visible bone inside the hit radius");

        LivePoseBone[] bones = [new("j_kao", 0, ""), new("ear", 0, ""), new("j_kami_a", 0, ""), new("tip", 0, ""),
            new("brow", 1, ""), new("extra", 2, "")];
        int[] parents = [-1, 0, 0, 2, -1, -1];
        LivePoseArea Area(int i) => LivePosePicking.Area(bones, parents, i);
        Check(Area(0) == LivePoseArea.Body && Area(1) == LivePoseArea.Face && Area(4) == LivePoseArea.Face,
            "the head belongs to Body and its ears and facial partial to Face");
        Check(Area(2) == LivePoseArea.Hair && Area(3) == LivePoseArea.Hair && Area(5) == LivePoseArea.Hair,
            "hair prefixes, their descendants and hair partials belong to Hair");
    }
}
