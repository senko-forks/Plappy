using System.Numerics;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class LivePoseStackScenarios
{
    private sealed class Joint(string name, bool connected = false)
    {
        public string Name = name;
        public bool IsPartialRoot = connected;
        public bool IsSkeletonRoot = false;
        public object? Parent = connected ? new() : null;
        public string FriendlyName => "Local " + Name;
    }

    public static void DirectEdits()
    {
        var skeleton = new
        {
            Partials = new[]
            {
                new { Poses = new nint[] { 10 }, Bones = new Dictionary<int, Joint> { [0] = new("jaw") } },
                new { Poses = new nint[] { 20 }, Bones = new Dictionary<int, Joint> { [0] = new("head", true), [1] = new("jaw") } },
                new { Poses = Array.Empty<nint>(), Bones = new Dictionary<int, Joint> { [0] = new("missing") } },
            },
        };
        Check(LivePoseCatalog.List(skeleton).SequenceEqual([new LivePoseBone("jaw", 0, "Local jaw"), new("jaw", 1, "Local jaw")]),
            "duplicate names retain their own partial, skipping connected roots and unloaded skeletons");
        Check(LivePoseCatalog.SamePose(skeleton, 1, 20) && !LivePoseCatalog.SamePose(skeleton, 1, 10) &&
            !LivePoseCatalog.SamePose(skeleton, 3, 20), "a stale or missing partial cannot receive the edit");
        var start = Quaternion.CreateFromYawPitchRoll(.72f, -.3f, .52f);
        var local = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.2f);
        var dragged = Matrix4x4.CreateFromQuaternion(start * local) * Matrix4x4.CreateTranslation(2, 4, 8);
        Check(LivePoseRotation.Delta(start, dragged) is { } turn && Math.Abs(Quaternion.Dot(turn, local)) > .99999f,
            "a ring drag returns a local turn even on a rotated character");
        Check(LivePoseRotation.Delta(default, dragged) == null, "an invalid starting orientation cannot enter a pose");
    }
}
