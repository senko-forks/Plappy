using System.Numerics;
using Plappy.Library;
using Plappy.Sync;
using static Plappy.Tests.Support;

namespace Plappy.Tests;

internal static class LivePoseTransientScenarios
{
    public static void Run()
    {
        var edits = new LivePoseStacks();
        var x = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .5f);
        var y = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .8f);
        bool At(int partial, string name, Quaternion expected) =>
            edits.TryGet(partial, name, out var actual) && Math.Abs(Quaternion.Dot(actual, expected)) > .99999f;

        edits.Begin();
        Check(edits.Preview(0, new Dictionary<string, Quaternion> { ["arm"] = x, ["hand"] = y }), "reach adds both rotations");
        edits.Preview(0, new Dictionary<string, Quaternion> { ["arm"] = y });
        Check(At(0, "arm", y) && !edits.TryGet(0, "hand", out _), "each preview starts from mouse-down");
        edits.End();
        edits.Begin();
        edits.Preview(0, new Dictionary<string, Quaternion> { ["arm"] = x });
        Check(At(0, "arm", y * x), "a new edit post-multiplies the previous local rotation");
        Check(!edits.Preview(0, new Dictionary<string, Quaternion> { ["arm"] = x, ["hand"] = default }) && At(0, "arm", y * x),
            "an invalid joint leaves the whole preview unchanged");
        edits.End();
        edits.Undo();
        Check(At(0, "arm", y) && !edits.CanUndo, "undo recovers the prior pose");
        edits.Begin();
        edits.Preview(1, new Dictionary<string, Quaternion> { ["arm"] = x });
        edits.End();
        var saved = edits.Snapshot();
        edits.Begin();
        edits.Preview(0, new Dictionary<string, Quaternion> { ["arm"] = x });
        edits.Reset();
        edits.End();
        Check(!edits.Changed && !edits.CanUndo && edits.Snapshot().Count == 0, "stopping mid-drag drops all edits and undo");
        edits.Reset(saved);
        Check(At(0, "arm", y) && At(1, "arm", x) && !edits.CanUndo, "explicit save restores independent partials without prior undo");
        edits.Begin();
        edits.Preview(1, new Dictionary<string, Quaternion> { ["arm"] = y });
        edits.End(cancel: true);
        Check(At(1, "arm", x), "a redraw mid-drag cancels only the preview");
        edits.Reset([new SavedBoneTurn("bad", 0, 0, float.NaN, 0, 1), new SavedBoneTurn("bad", -1, 0, 0, 0, 1)]);
        Check(!edits.Changed, "invalid saved rotations do not reach the skeleton");
    }
}
