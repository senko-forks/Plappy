using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Plappy.Game;

namespace Plappy.Windows;

/// <summary>A world handle that keeps its matrix from mouse-down to release, even while the actor animates.</summary>
internal abstract class WorldGizmo(int id, string window, ImGuizmoOperation operation)
{
    private const int NoId = -1;
    private const ImGuiWindowFlags Still = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoInputs |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav;

    // Where the drag has it: ImGuizmo goes on from its own last matrix, not from the character, who follows a frame later.
    private Matrix4x4? held;

    private bool waitForRelease;
    private int lastFrame;

    protected virtual ImGuizmoOperation Operation => operation;
    protected bool OwnsMouse { get; private set; }

    protected abstract Matrix4x4? Target();
    protected virtual bool Begin() => true;
    protected abstract void Move(Matrix4x4 matrix);
    protected abstract void Finish();

    public void Draw()
    {
        OwnsMouse = false;
        var frame = ImGui.GetFrameCount();
        if (held != null && frame != lastFrame + 1)
            End();
        lastFrame = frame;
        if (waitForRelease)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                return;
            waitForRelease = false;
        }
        if (Target() is not { } target || GameCamera.Read() is not { } camera)
        {
            End();
            return;
        }
        var matrix = held ?? target;
        if (held == null && Vector4.Transform(new Vector4(target.Translation, 1), camera.View * camera.Projection).W < .01f)
            return;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos);
        ImGui.SetNextWindowSize(viewport.Size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        // While it is dragged the window takes the mouse, so the game's camera stays put.
        if (ImGui.Begin(window, held != null ? Still & ~ImGuiWindowFlags.NoInputs : Still))
        {
            ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
            Manipulate(viewport, camera.View, camera.Projection, matrix);
        }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private void Manipulate(ImGuiViewportPtr viewport, Matrix4x4 view, Matrix4x4 projection, Matrix4x4 matrix)
    {
        // A window over it gets the click.
        var free = held != null || !ImGui.IsAnyItemActive() && !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow);
        ImGuizmo.SetID(id);
        ImGuizmo.BeginFrame();
        ImGuizmo.SetDrawlist();
        ImGuizmo.SetRect(viewport.Pos.X, viewport.Pos.Y, viewport.Size.X, viewport.Size.Y);
        ImGuizmo.SetOrthographic(false);
        ImGuizmo.AllowAxisFlip(false);
        ImGuizmo.Enable(free);
        var moved = ImGuizmo.Manipulate(ref view, ref projection, Operation, ImGuizmoMode.Local, ref matrix);
        var (dragging, over) = (ImGuizmo.IsUsing(), ImGuizmo.IsOver());
        ImGuizmo.Enable(true);
        ImGuizmo.AllowAxisFlip(true);
        ImGuizmo.SetID(NoId);
        OwnsMouse = dragging || over && free;
        if (OwnsMouse)
            ImGui.SetNextFrameWantCaptureMouse(true);
        if (!dragging)
        {
            // Only after a drag of its own: the playing view may be moving them.
            if (held != null)
                Finish();
            held = null;
            return;
        }
        var starting = held == null;
        held = matrix;
        if (starting && !Begin())
        {
            End();
            return;
        }
        if (moved)
            Move(matrix);
    }

    /// <summary>Lets go when it is no longer drawn, also in the middle of a drag.</summary>
    public void End()
    {
        if (held == null)
            return;
        held = null;
        waitForRelease = true;
        ImGuizmo.SetID(id);
        ImGuizmo.Enable(false);
        ImGuizmo.Enable(true);
        ImGuizmo.SetID(NoId);
        Finish();
    }
}
