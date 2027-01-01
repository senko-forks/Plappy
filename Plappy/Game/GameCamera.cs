using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace Plappy.Game;

/// <summary>
/// The game's active camera, for a gizmo in the world: its view, and its projection with an ordinary depth range, since the game's runs
/// reversed toward an endless far plane. From Instant Pose, whose projection follows Brio's.
/// </summary>
internal static class GameCamera
{
    /// <summary>Unproject a viewport click through the game's perspective camera.</summary>
    public static (Vector3 Origin, Vector3 Direction)? Ray(Vector2 mouse, Vector2 origin, Vector2 size)
    {
        if (size.X <= 0 || size.Y <= 0 || Read() is not { } camera ||
            !Matrix4x4.Invert(camera.View, out var world) || !Matrix4x4.Invert(camera.Projection, out var eye))
            return null;
        var uv = (mouse - origin) / size;
        var clip = Vector4.Transform(new Vector4(2 * uv.X - 1, 1 - 2 * uv.Y, .5f, 1), eye);
        var direction = Vector3.TransformNormal(new Vector3(clip.X, clip.Y, clip.Z) / clip.W, world);
        return direction.LengthSquared() is > 0 and < float.PositiveInfinity ? (world.Translation, Vector3.Normalize(direction)) : null;
    }

    /// <summary>The view and the projection; null without a camera.</summary>
    public static unsafe (Matrix4x4 View, Matrix4x4 Projection)? Read()
    {
        var manager = CameraManager.Instance();
        var camera = manager == null ? null : manager->GetActiveCamera();
        var render = camera == null ? null : camera->CameraBase.SceneCamera.RenderCamera;
        if (render == null)
            return null;
        Matrix4x4 view = camera->CameraBase.SceneCamera.ViewMatrix;
        // The game keeps something else in the last element.
        view.M44 = 1;
        var (near, far) = (render->NearPlane, render->FarPlane);
        if (!float.IsFinite(near) || near <= 0)
            return null;
        if (!float.IsFinite(far) || far <= near)
            far = near * 100000;
        Matrix4x4 projection = render->ProjectionMatrix;
        projection.M33 = -(far + near) / (far - near);
        projection.M43 = -(2 * far * near) / (far - near);
        return (view, projection);
    }
}
