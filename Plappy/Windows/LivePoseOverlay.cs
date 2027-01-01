using System.Numerics;
using Dalamud.Bindings.ImGui;
using LinkUi;
using Plappy.Game;
using Plappy.Sync;

namespace Plappy.Windows;

/// <summary>Instant Pose's joint dots and links, on the player's animated skeleton.</summary>
internal sealed class LivePoseOverlay
{
    private bool body = true, face = true, hair = true;
    private double lastScroll = double.NegativeInfinity;
    private IReadOnlyList<LivePoseBone>? catalog;
    private Vector3[] world = [];
    private int[] parents = [];
    private Vector2[] at = [];
    private bool[] shown = [], helper = [];

    public void Controls()
    {
        Ui.ToggleButton("Body##pose-body", ref body);
        ImGui.SameLine();
        Ui.ToggleButton("Face##pose-face", ref face);
        ImGui.SameLine();
        Ui.ToggleButton("Hair##pose-hair", ref hair);
    }

    public LivePoseBone? Draw(IReadOnlyList<LivePoseBone> bones, LivePoseSkeleton skeleton, LivePoseBone? selected, bool canPick)
    {
        if (bones.Count == 0 || GameCamera.Read() is not { } camera)
            return null;
        if (!ReferenceEquals(catalog, bones))
        {
            catalog = bones;
            world = new Vector3[bones.Count];
            parents = new int[bones.Count];
            at = new Vector2[bones.Count];
            shown = new bool[bones.Count];
            helper = new bool[bones.Count];
            for (var i = 0; i < bones.Count; i++)
                helper[i] = LivePosePicking.Helper(bones[i].Name);
        }

        skeleton.Sample(bones, world, parents);
        var viewport = ImGui.GetMainViewport();
        var toClip = camera.View * camera.Projection;
        var primary = -1;
        for (var i = 0; i < bones.Count; i++)
        {
            if (bones[i] == selected)
                primary = i;
            var visible = body && face && hair || i == primary || (LivePosePicking.Area(bones, parents, i) switch
            {
                LivePoseArea.Face => face,
                LivePoseArea.Hair => hair,
                _ => body,
            });
            shown[i] = visible && LivePosePicking.Project(world[i], toClip, viewport.Pos, viewport.Size, out at[i]);
        }

        var scale = Theme.Current.Metrics.Scale;
        var mouse = ImGui.GetMousePos();
        if (ImGui.GetIO().MouseWheel != 0)
            lastScroll = ImGui.GetTime();
        var hover = -1;
        if (canPick && ImGui.GetTime() - lastScroll >= .2 && ImGui.IsMouseHoveringRect(viewport.Pos, viewport.Pos + viewport.Size, false) &&
            !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && !ImGui.IsAnyItemActive() &&
            !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel) &&
            (!ImGui.IsAnyMouseDown() || ImGui.IsMouseClicked(ImGuiMouseButton.Left) &&
                !ImGui.IsMouseDown(ImGuiMouseButton.Right) && !ImGui.IsMouseDown(ImGuiMouseButton.Middle)))
            hover = LivePosePicking.Nearest(at, shown, helper, mouse, 10 * scale, primary);
        DrawDots(primary, hover, scale);
        if (hover < 0)
            return null;
        ImGui.SetNextFrameWantCaptureMouse(true);
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var hit = bones[hover];
        ImGui.SetTooltip(hit.Label == hit.Name ? hit.Name : $"{hit.Label}\n{hit.Name}");
        return ImGui.IsMouseClicked(ImGuiMouseButton.Left) ? hit : null;
    }

    private void DrawDots(int primary, int hover, float scale)
    {
        var draw = ImGui.GetBackgroundDrawList();
        var palette = Theme.Current.Palette;
        var shadow = ImGui.GetColorU32(new Vector4(0, 0, 0, .5f));
        var muted = ImGui.GetColorU32(palette.Muted with { W = .7f });
        var accent = ImGui.GetColorU32(palette.Accent with { W = .9f });
        var fill = ImGui.GetColorU32(palette.Panel with { W = .75f });
        var edge = ImGui.GetColorU32(palette.Text with { W = .8f });
        var radius = 5 * scale;
        for (var i = 0; i < at.Length; i++)
        {
            if (!shown[i])
                continue;
            // Span hidden joints, and light the links that turn with the selected bone.
            var above = -1;
            var lit = false;
            for (int p = parents[i], left = parents.Length; p >= 0 && left-- > 0; p = parents[p])
            {
                if (above < 0 && shown[p])
                    above = p;
                lit |= p == primary;
                if (above >= 0 && (primary < 0 || lit))
                    break;
            }
            if (above < 0 || Vector2.DistanceSquared(at[i], at[above]) <= 4 * radius * radius)
                continue;
            var step = Vector2.Normalize(at[above] - at[i]) * radius;
            var width = (lit ? 2 : 1.5f) * scale;
            draw.AddLine(at[i] + step, at[above] - step, shadow, 2 * width);
            draw.AddLine(at[i] + step, at[above] - step, lit ? accent : muted, width);
        }
        for (var i = 0; i < at.Length; i++)
        {
            if (!shown[i])
                continue;
            draw.AddCircleFilled(at[i], radius + 1.5f * scale, shadow);
            draw.AddCircleFilled(at[i], radius, i == primary ? accent : fill);
            draw.AddCircle(at[i], radius, edge, 0, 1.5f * scale);
        }
        if (primary >= 0 && shown[primary])
            draw.AddCircle(at[primary], radius + 3 * scale, accent, 0, 1.5f * scale);
        if (hover >= 0)
            draw.AddCircle(at[hover], radius + scale, ImGui.GetColorU32(palette.Text), 0, 1.5f * scale);
    }
}
