using System.Numerics;
using Dalamud.Bindings.ImGuizmo;
using Plappy.Game;

namespace Plappy.Windows;

internal sealed class PositionGizmo(Director director) : WorldGizmo(0x504C, "##plappy-gizmo", ImGuizmoOperation.Translate | ImGuizmoOperation.RotateY)
{
    // At the waist so the handles stay visible when the feet are underground.
    private static readonly Vector3 Raised = new(0, .6f, 0);

    public int Who { get; set; }

    protected override Matrix4x4? Target() => director.MoveProblem == null && director.DrawnFor(Who) is { } actor
        ? Matrix4x4.CreateRotationY(actor.Yaw) * Matrix4x4.CreateTranslation(actor.At + Raised)
        : null;

    protected override void Move(Matrix4x4 matrix) =>
        director.MoveSelected(Who, matrix.Translation - Raised, MathF.Atan2(matrix.M31, matrix.M33));

    protected override void Finish() => director.MoveDone();
}
