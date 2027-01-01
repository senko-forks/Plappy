using System.Numerics;
using System.Runtime.InteropServices;
using Ape;
using Ape.Posing;

namespace Plappy.Sync;

/// <summary>Three original mesh vertices, their hit weights and the APE patch normal in the triangle's own frame.</summary>
internal sealed class ContactTriangle
{
    private readonly record struct Weight(int Bone, string Name, Matrix4x4 FromRest, float Share);

    private sealed record Corner(Vector3 Rest, Weight[] Weights, int Main)
    {
        public static Corner Bind(ContactSkin skin, int vertex, Func<int, Matrix4x4> reference)
        {
            var weights = new List<Weight>();
            var rest = skin.Positions[vertex];
            for (var k = vertex * skin.Slots; k < (vertex + 1) * skin.Slots; k++)
            {
                if (skin.SkinWeights[k] == 0)
                    continue;
                var bone = skin.SkinBones[k];
                var back = Matrix4x4.Invert(reference(bone), out var inverse) ? inverse : Matrix4x4.Identity;
                weights.Add(new(bone, skin.Bones[bone], back, skin.SkinWeights[k] / 255f));
            }
            return new(rest, [.. weights], skin.Main[vertex]);
        }

        public bool DependsOn(IReadOnlySet<string> bones)
        {
            foreach (ref readonly var weight in Weights.AsSpan())
                if (bones.Contains(weight.Name))
                    return true;
            return false;
        }

        public Vector3 At(Matrix4x4[] pose, Matrix4x4 world)
        {
            if (Main < 0)
                return Vector3.Transform(Rest, world);
            if (pose[Main].M44 == 0)
                return new(float.NaN);
            var joint = default(Matrix4x4);
            foreach (var weight in Weights)
            {
                // Like SurfaceBuilder, a missing secondary influence leaves its share at rest.
                ref readonly var bone = ref pose[weight.Bone];
                joint += (bone.M44 == 0 ? world : weight.FromRest * bone * world) * weight.Share;
            }
            return Vector3.Transform(Rest, joint);
        }
    }

    private readonly Corner a, b, c;
    private readonly Vector3 bary, patch;
    public SurfaceSpot Spot { get; }

    private ContactTriangle(Corner a, Corner b, Corner c, Vector3 bary, Vector3 patch, SurfaceSpot spot) =>
        (this.a, this.b, this.c, this.bary, this.patch, Spot) = (a, b, c, bary, patch, spot);

    public bool DependsOn(IReadOnlySet<string> bones) => a.DependsOn(bones) || b.DependsOn(bones) || c.DependsOn(bones);

    public static ContactTriangle? Bind(ContactBody subject, BodySurface surface, SurfacePoint hit, IReadOnlyList<BodyMesh> meshes,
        Func<int, Matrix4x4> reference)
    {
        var source = MapTriangle(subject, surface, compact: hit.Triangle);
        if (source < 0 || meshes.FirstOrDefault(mesh => source >= mesh.FirstCorner / 3 &&
                source < (mesh.FirstCorner + mesh.CornerCount) / 3) is not { } picked)
            return null;
        SkinMath.Closest(hit.Point, surface.Corner(hit.Triangle, 0), surface.Corner(hit.Triangle, 1), surface.Corner(hit.Triangle, 2), out var bary);
        var b = (ushort)Math.Clamp(MathF.Round(bary.Y * ushort.MaxValue), 0, ushort.MaxValue);
        var c = (ushort)Math.Clamp(MathF.Round(bary.Z * ushort.MaxValue), 0, ushort.MaxValue - b);
        var spot = new SurfaceSpot(source - picked.FirstCorner / 3, Signature(subject.Skin, source, reference), b, c);
        return Bind(subject, surface, source, hit.Triangle, spot, reference);
    }

    // The ordinal is within its own mesh. Other models can appear in a different order on the two clients.
    public static int FindSource(ContactSkin skin, SurfaceSpot spot, IReadOnlyList<BodyMesh> meshes,
        Func<int, Matrix4x4> reference)
    {
        if (spot.Triangle < 0)
            return -1;
        var source = -1;
        foreach (var mesh in meshes)
        {
            if (spot.Triangle >= mesh.CornerCount / 3)
                continue;
            var candidate = mesh.FirstCorner / 3 + spot.Triangle;
            if (Signature(skin, candidate, reference) != spot.Signature)
                continue;
            if (source >= 0)
                return -1;
            source = candidate;
        }
        return source;
    }

    public static ContactTriangle? Resolve(ContactBody subject, BodySurface surface, SurfaceSpot spot, int source,
        Func<int, Matrix4x4> reference)
    {
        if (source < 0 || spot.B + spot.C > ushort.MaxValue)
            return null;
        var compact = MapTriangle(subject, surface, source: source);
        return compact < 0 || !surface.IsOuter(compact) ? null : Bind(subject, surface, source, compact, spot, reference);
    }

    private static ContactTriangle? Bind(ContactBody subject, BodySurface surface, int source, int compact, SurfaceSpot spot,
        Func<int, Matrix4x4> reference)
    {
        var p = surface.Corner(compact, 0);
        var q = surface.Corner(compact, 1);
        var r = surface.Corner(compact, 2);
        if (!Basis(p, q, r, out var along, out var across, out var face))
            return null;
        var bary = new Vector3(ushort.MaxValue - spot.B - spot.C, spot.B, spot.C) / ushort.MaxValue;
        var at = bary.X * p + bary.Y * q + bary.Z * r;
        Vector3 Normal(int corner) => surface.VertexNormal(surface.CornerVertex(compact, corner));
        var smooth = bary.X * Normal(0) + bary.Y * Normal(1) + bary.Z * Normal(2);
        var hit = new SurfacePoint(at, smooth.LengthSquared() > 1e-12f ? Vector3.Normalize(smooth) : face, compact, string.Empty, subject.Actor, 0);
        var normal = surface.PatchNormal(hit, ContactSurface.PatchRadius);
        var patch = new Vector3(Vector3.Dot(normal, along), Vector3.Dot(normal, across), Vector3.Dot(normal, face));
        Corner BindCorner(int corner) => Corner.Bind(subject.Skin, subject.Skin.Triangles[source * 3 + corner], reference);
        var anchor = new ContactTriangle(BindCorner(0), BindCorner(1), BindCorner(2), bary, patch, spot);
        // Keep this mapping checked against the actual APE build before retaining an anchor.
        bool Same(Corner bound, Vector3 expected) => Vector3.DistanceSquared(bound.At(subject.Pose, subject.World), expected) <= 1e-8f;
        return Same(anchor.a, p) && Same(anchor.b, q) && Same(anchor.c, r) ? anchor : null;
    }

    // SurfaceBuilder numbers vertices as first encountered on triangles whose main bones are present and included.
    // Long edges can drop triangles after this numbering, so the picked triangle index itself isn't a source index.
    private static int MapTriangle(ContactBody subject, BodySurface surface, int source = -1, int compact = -1)
    {
        var skin = subject.Skin;
        var included = new bool[skin.Bones.Length];
        for (var i = 0; i < included.Length; i++)
            included[i] = subject.Pose[i].M44 != 0 && subject.Exclude?.Contains(skin.Bones[i]) != true;
        bool Includes(int v) => skin.Main[v] < 0 || included[skin.Main[v]];
        var map = new int[skin.Positions.Length];
        Array.Fill(map, -1);
        var next = 0;
        var kept = 0;
        for (var i = 0; i < skin.Triangles.Length && kept < surface.TriangleCount; i += 3)
        {
            var a = skin.Triangles[i];
            var b = skin.Triangles[i + 1];
            var c = skin.Triangles[i + 2];
            if (!Includes(a) || !Includes(b) || !Includes(c))
                continue;
            for (var k = i; k < i + 3; k++)
            {
                ref var index = ref map[skin.Triangles[k]];
                if (index < 0)
                    index = next++;
            }
            if (map[a] != surface.CornerVertex(kept, 0) || map[b] != surface.CornerVertex(kept, 1) || map[c] != surface.CornerVertex(kept, 2))
                continue;
            if (compact == kept)
                return i / 3;
            if (source == i / 3)
                return kept;
            kept++;
        }
        return -1;
    }

    // Only the three rest corners and their skin bindings travel by fingerprint. Bone indices and file paths are local.
    private static ulong Signature(ContactSkin skin, int source, Func<int, Matrix4x4> reference)
    {
        ulong hash = 14695981039346656037;
        void Add(uint value) => hash = unchecked((hash ^ value) * 1099511628211);
        void Number(float value) => Add(value == 0 ? 0u : BitConverter.SingleToUInt32Bits(value));
        void Vector(Vector3 v) { Number(v.X); Number(v.Y); Number(v.Z); }
        Add(skin.Hair[source] ? 1u : 0u);
        for (var i = 0; i < 3; i++)
        {
            var v = skin.Triangles[source * 3 + i];
            Vector(skin.Positions[v]);
            Vector(skin.Normals[v]);
            for (var k = v * skin.Slots; k < (v + 1) * skin.Slots; k++)
            {
                var weight = skin.SkinWeights[k];
                if (weight == 0)
                    continue;
                var bone = skin.SkinBones[k];
                var name = skin.Bones[bone];
                Add(weight);
                Add((uint)name.Length);
                foreach (var ch in name)
                    Add(ch);
                var matrix = reference(bone);
                foreach (var field in MemoryMarshal.Cast<Matrix4x4, float>(new ReadOnlySpan<Matrix4x4>(in matrix)))
                    Number(field);
            }
            Add(0);
        }
        return hash;
    }

    private static bool Basis(Vector3 p, Vector3 q, Vector3 r, out Vector3 along, out Vector3 across, out Vector3 face)
    {
        along = q - p;
        face = Vector3.Cross(along, r - p);
        across = default;
        if (!(along.LengthSquared() is > 1e-14f and < float.PositiveInfinity) ||
            !(face.LengthSquared() is > 1e-24f and < float.PositiveInfinity))
            return false;
        along = Vector3.Normalize(along);
        face = Vector3.Normalize(face);
        across = Vector3.Cross(face, along);
        return true;
    }

    public ContactFrame? At(Matrix4x4[] pose, Matrix4x4 world)
    {
        var p = a.At(pose, world);
        var q = b.At(pose, world);
        var r = c.At(pose, world);
        if (!Basis(p, q, r, out var along, out var across, out var face))
            return null;
        var normal = Vector3.Normalize(along * patch.X + across * patch.Y + face * patch.Z);
        var axis = MathF.Abs(patch.X) < 0.8f ? along : across;
        var tangent = Vector3.Normalize(axis - Vector3.Dot(axis, normal) * normal);
        var point = p * bary.X + q * bary.Y + r * bary.Z;
        return float.IsFinite(point.LengthSquared()) && float.IsFinite(tangent.LengthSquared()) ? new ContactFrame(point, normal, tangent) : null;
    }
}
