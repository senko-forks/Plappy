using System.Numerics;
using Ape;
using Ape.Posing;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class ContactTriangleScenarios
{
    public static void Run()
    {
        var rest = new[] { Matrix4x4.Identity, Matrix4x4.CreateTranslation(.07f, .02f, 0), Matrix4x4.Identity };
        Vector3[] vertices = [new(0, .18f, 0), new(1, 0, 0), new(1, .1f, 0), new(0, 0, .01f),
            new(.18f, 0, 0), new(0, .1f, .01f), Vector3.Zero, new(.1f, 0, .01f)];
        var skin = new ContactSkin(["body", "bend", "hand"], rest, vertices, [.. vertices.Select(_ => Vector3.UnitZ)], 2,
            [1, 0, 0, 0, 0, 0, 2, 0, 0, 1, 2, 0, 0, 0, 2, 0],
            [255, 0, 255, 0, 255, 0, 255, 0, 127, 128, 255, 0, 0, 0, 255, 0],
            [3, 7, 5, 6, 1, 2, 6, 4, 0], [false, false, false]);
        var subject = new ContactBody(17, skin, rest, Matrix4x4.Identity, new HashSet<string> { "hand" });
        var surface = SurfaceBuilder.Build(subject);
        Same(1, surface.TriangleCount, "the reaching hand and a stretched face were dropped");
        var hit = surface.Raycast(new(.054f, .09f, 1), -Vector3.UnitZ, 2)!.Value;
        BodyMesh Mesh(int first, int count) => new("", null, "", Cover.Skin, 0, vertices.Length, first, count);
        BodyMesh[] meshes = [Mesh(0, 6), Mesh(6, 3)];
        var triangle = ContactTriangle.Bind(subject, surface, hit, meshes, b => rest[b])!;
        Same(0, triangle.Spot.Triangle, "the wire ordinal starts at the picked mesh");
        Check(triangle.DependsOn(new HashSet<string> { "body" }), "a secondary weight on one corner makes the surface depend on that bone");
        Check(!triangle.DependsOn(subject.Exclude!), "influences on other triangles do not affect the picked spot");
        var start = triangle.At(rest, subject.World)!.Value;
        Near(0, Vector3.Distance(start.Point, hit.Point), .00001f, "the compact hit maps back to the clicked barycentric point");

        var turn = Matrix4x4.CreateRotationZ(1.3f) * Matrix4x4.CreateTranslation(-2, .5f, 3);
        var rolled = triangle.At(rest, turn)!.Value;
        Near(0, Vector3.Distance(rolled.Tangent, Vector3.TransformNormal(start.Tangent, turn)), .00001f, "a turn about the normal carries the hand's roll");

        var moved = (Matrix4x4[])rest.Clone();
        moved[1] *= Matrix4x4.CreateTranslation(0, 0, .09f);
        var bent = triangle.At(moved, turn)!.Value;
        var q = new Vector3(.18f, 0, .09f * 128 / 255);
        var r = new Vector3(0, .18f, .09f);
        var expected = Vector3.Transform(q * .3f + r * .5f, turn);
        Near(0, Vector3.Distance(bent.Point, expected), .00001f, "each corner follows its own skin weights");
        Near(1, Vector3.Dot(bent.Normal, Vector3.TransformNormal(Vector3.Normalize(Vector3.Cross(q, r)), turn)), .00001f,
            "the outward patch direction tilts with the deformed triangle");
        Near(0, Vector3.Dot(bent.Normal, bent.Tangent), .00001f, "the carried tangent stays in the contact plane");

        // The partner has a different object index, pose, world transform, mesh order and bone table.
        Matrix4x4[] peerRest = [rest[1], rest[2], rest[0]];
        Matrix4x4[] peerPose = [moved[1], moved[2], moved[0]];
        ushort[] peerBones = [.. skin.SkinBones.Select(b => (ushort)((b + 2) % 3))];
        int[] reordered = [.. skin.Triangles[6..], .. skin.Triangles[..6]];
        BodyMesh[] peerMeshes = [Mesh(0, 3), Mesh(3, 6)];
        ContactTriangle? Resolve(SurfaceSpot spot, Vector3[] points, byte[] weights, Matrix4x4[] bind)
        {
            var otherSkin = new ContactSkin(["bend", "hand", "body"], bind, points, skin.Normals, 2, peerBones, weights, reordered, skin.Hair);
            var other = new ContactBody(91, otherSkin, peerPose, turn, subject.Exclude);
            var source = ContactTriangle.FindSource(otherSkin, spot, peerMeshes, b => bind[b]);
            return ContactTriangle.Resolve(other, SurfaceBuilder.Build(other), spot, source, b => bind[b]);
        }
        var spot = triangle.Spot;
        var received = Resolve(spot, vertices, skin.SkinWeights, peerRest)!;
        Same(spot, received.Spot, "the peer resolves the same surface descriptor on its own rig");
        Near(0, Vector3.Distance(bent.Point, received.At(peerPose, turn)!.Value.Point), .00001f,
            "both clients evaluate the same clicked spot as their target bends");
        var changed = (Vector3[])vertices.Clone();
        changed[0] += Vector3.UnitZ * .001f;
        Check(Resolve(spot, changed, skin.SkinWeights, peerRest) == null, "different rest geometry at the same ordinal cannot take the hand");
        var otherWeights = (byte[])skin.SkinWeights.Clone();
        otherWeights[8]--;
        otherWeights[9]++;
        Check(Resolve(spot, vertices, otherWeights, peerRest) == null, "different skin weights do not bind");
        var otherBind = (Matrix4x4[])peerRest.Clone();
        otherBind[0].M41 += .01f;
        Check(Resolve(spot, vertices, skin.SkinWeights, otherBind) == null, "different bone bindings do not bind");
        Check(Resolve(spot with { B = ushort.MaxValue, C = 1 }, vertices, skin.SkinWeights, peerRest) == null, "an off-triangle point cannot bind");
        Check(Resolve(spot with { Triangle = int.MaxValue }, vertices, skin.SkinWeights, peerRest) == null, "an unknown mesh ordinal cannot bind");
        Check(triangle.At(moved, Matrix4x4.CreateScale(0)) == null, "collapsed triangle releases the contact frame");
        moved[1] = default;
        Check(triangle.At(moved, turn) == null, "missing main bone releases the contact frame");
        var hidden = subject with { Pose = moved };
        var match = ContactTriangle.FindSource(skin, spot, meshes, b => rest[b]);
        Same(2, match, "a temporarily missing pose bone still has a matching mesh triangle");
        Check(ContactTriangle.Resolve(hidden, SurfaceBuilder.Build(hidden), spot, match, b => rest[b]) == null,
            "a triangle absent from the current pose cannot start a fit");
    }
}
