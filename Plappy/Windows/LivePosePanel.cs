using System.Numerics;
using Ape.Posing;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using LinkUi;
using Plappy.Game;
using Plappy.Sync;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

internal sealed class LivePosePanel(HeelsPoseEditor editor, LivePoseSkeleton skeleton, LivePoseContact contact, Director director, Func<bool> inGPose)
    : WorldGizmo(0x504D, "##plappy-pose-gizmo", ImGuizmoOperation.Translate)
{
    private static readonly (string Label, string Bone)[] Limbs =
        [("Left hand", PinChains.HandL), ("Right hand", PinChains.HandR), ("Left foot", PinChains.FootL), ("Right foot", PinChains.FootR)];

    private readonly LivePoseOverlay overlay = new();
    private bool reach = true, rotate;
    private int selected;
    private LivePoseBone? bone, target;
    private bool Rotating => !reach || rotate;
    protected override ImGuizmoOperation Operation => Rotating ? ImGuizmoOperation.Rotate : ImGuizmoOperation.Translate;
    private LivePosePoint? point;
    private LivePosePoint? origin;
    private Matrix4x4 inverseRoot;
    private LivePoseLimb? gesture;
    private string? problem, feedback;
    private ContactActor? partner;
    private double lastScroll = double.NegativeInfinity;
    private double savedUntil;
    private int session;

    public void Controls()
    {
        if (session != director.PoseSession)
        {
            session = director.PoseSession;
            Switch(true, false);
            savedUntil = 0;
        }
        problem = inGPose() ? "Leave GPose to adjust your live character." : editor.Problem;
        if (problem != null)
        {
            Leave();
            point = null;
            Notice.Draw(Severity.Info, problem);
            return;
        }
        if (ImGui.RadioButton("Reach", reach) && !reach)
            Switch(true, rotate);
        ImGui.SameLine();
        if (ImGui.RadioButton("Bones", !reach) && reach)
            Switch(false, rotate);
        ImGui.Separator();
        point = null;
        target = null;
        if (reach)
            DrawReach();
        else
            DrawBones();

        ImGui.Separator();
        using (Ui.Disabled(!editor.CanUndo))
            if (ImGui.Button("Undo pose edit"))
                feedback = editor.Undo();
        ImGui.SameLine();
        using (Ui.Disabled(!editor.HasEdits))
            if (ImGui.Button("Clear pose"))
            {
                Leave();
                editor.Reset();
                feedback = null;
            }
        Ui.Tooltip("Clear the current bone edits. Saved placement stays unchanged.");
        if (director.CanSavePose)
        {
            using (Ui.Disabled(!editor.HasEdits && !director.HasSavedPose))
                if (ImGui.Button("Save pose with placement"))
                {
                    feedback = director.SavePose();
                    savedUntil = feedback == null ? ImGui.GetTime() + 2 : 0;
                }
            Ui.Tooltip("Keep these bone rotations for your role in this Plappy animation. Clear the pose and save again to remove them. Hand contacts remain temporary.");
            if (ImGui.GetTime() < savedUntil)
            {
                ImGui.SameLine();
                ImGui.TextUnformatted("Saved");
            }
        }
        if (feedback != null)
            Notice.Draw(Severity.Warning, feedback);
    }

    private void Switch(bool useReach, bool useRotation)
    {
        Leave();
        feedback = null;
        (reach, rotate) = (useReach, useRotation);
    }

    private void DrawBones()
    {
        overlay.Controls();
        if (bone is { } previous && !editor.Bones.Contains(previous))
        {
            Leave();
            bone = null;
        }
        if (bone is not { } picked)
        {
            Ui.HintWrapped(editor.Bones.Count == 0 ? "Waiting for your character's bones." : "Click a joint on your character, then drag a ring to rotate it.");
            return;
        }
        ImGui.TextUnformatted(picked.Label);
        Ui.Tooltip(picked.Name);
        if (picked.Partial == 0 && contact.HeldOn(picked.Name) != null)
        {
            DrawContact(picked.Name);
            return;
        }
        target = picked;
        point = skeleton.Read(picked.Name, picked.Partial);
        Ui.HintWrapped(point == null ? "Waiting for this bone." : "Drag a ring to rotate. Click again to cycle overlapping joints.");
    }

    private void DrawReach()
    {
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##pose-limb", Limbs[selected].Label))
        {
            for (var i = 0; i < Limbs.Length; i++)
                if (ImGui.Selectable(Limbs[i].Label, i == selected) && i != selected)
                {
                    Switch(true, rotate);
                    selected = i;
                }
            ImGui.EndCombo();
        }
        if (ImGui.RadioButton("Drag", !rotate) && rotate)
            Switch(true, false);
        ImGui.SameLine();
        if (ImGui.RadioButton("Rotate", rotate) && !rotate)
            Switch(true, true);
        var limb = Limbs[selected].Bone;
        point = skeleton.Read(limb);
        if (rotate)
            foreach (var item in editor.Bones)
                if (item.Partial == 0 && item.Name == limb)
                {
                    target = item;
                    break;
                }
        if (limb is PinChains.HandL or PinChains.HandR && (!rotate || contact.HeldOn(limb) != null))
        {
            DrawContact(limb);
            if (contact.Picking || contact.HeldOn(limb) != null)
                return;
        }
        Ui.HintWrapped(point == null || rotate && target == null ? "Waiting for this limb." :
            rotate ? "Drag a ring to turn the hand or foot." : "Drag an arrow to bend the arm or leg.");
    }

    private void DrawContact(string hand)
    {
        if (contact.Picking)
        {
            var name = contact.PickingName == "Your body" ? "your body" : contact.PickingName;
            Ui.HintWrapped(contact.Working ? "Fitting the palm and fingers to the surface." : contact.CanClick
                ? $"Click the spot on {name} where the palm should rest." : $"Reading the drawn surface of {name}.");
            if (ImGui.Button("Cancel placement"))
                contact.CancelPick();
        }
        else if (contact.HeldOn(hand) is { } heldOn)
        {
            Ui.HintWrapped(contact.OutOfReach(hand) ? $"{heldOn} is out of reach. The hand will follow again when it can." : $"Holding contact with {heldOn}.");
            if (contact.Sharing(hand) is { } sharing)
                Ui.HintWrapped(sharing);
            if (ImGui.Button("Release hand"))
                contact.Release(hand);
        }
        else
        {
            var self = contact.Self;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##contact-body", partner?.Name ?? "Your body"))
            {
                if (ImGui.Selectable("Your body", partner == null))
                    partner = null;
                foreach (var actor in contact.Partners())
                    if (ImGui.Selectable($"{actor.Name}##contact-{actor.Index}", partner == actor))
                        partner = actor;
                ImGui.EndCombo();
            }
            Ui.Tooltip("Choose yourself, a partner in Plappy, or the character you have targeted.");
            var target = partner ?? self;
            using (Ui.Disabled(point == null || target == null || !contact.Present(target)))
                if (ImGui.Button("Place hand on body") && target != null)
                {
                    End();
                    feedback = null;
                    contact.BeginPick(hand, target);
                }
        }
        if (contact.Notice(hand) is { } notice)
            Notice.Draw(Severity.Info, notice);
    }

    public void Overlay()
    {
        if (!contact.Picking)
        {
            Draw();
            if (!reach && problem == null && overlay.Draw(editor.Bones, skeleton, bone, !OwnsMouse) is { } picked)
            {
                Switch(false, rotate);
                bone = picked;
            }
            return;
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            contact.CancelPick();
            return;
        }
        if (!contact.CanClick || ImGui.IsAnyItemActive() || ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) ||
            ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
            return;
        var viewport = ImGui.GetMainViewport();
        var mouse = ImGui.GetMousePos();
        if (!ImGui.IsMouseHoveringRect(viewport.Pos, viewport.Pos + viewport.Size, false))
            return;
        if (ImGui.GetIO().MouseWheel != 0)
            lastScroll = ImGui.GetTime();
        if (ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle) ||
            ImGui.GetTime() - lastScroll < .2)
            return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        ImGui.SetNextFrameWantCaptureMouse(true);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && GameCamera.Ray(mouse, viewport.Pos, viewport.Size) is { } ray)
            contact.Click(ray.Origin, ray.Direction);
    }

    public void Leave()
    {
        End();
        contact.CancelPick();
    }

    protected override Matrix4x4? Target()
    {
        if (problem != null || contact.Picking || reach && contact.HeldOn(Limbs[selected].Bone) != null || point is not { } current)
            return null;
        if (origin is { } start && current.Identity != start.Identity)
        {
            feedback = "Your character was redrawn. Start a new drag.";
            return null;
        }
        return Rotating
            ? target == null ? null : Matrix4x4.CreateFromQuaternion(current.Rotation) * Matrix4x4.CreateTranslation(current.Position)
            : Matrix4x4.CreateTranslation(current.Position);
    }

    protected override bool Begin()
    {
        if (point is not { } current)
            return false;
        if (Rotating)
        {
            if (target is not { } picked)
                return false;
            feedback = editor.Begin(picked, current);
        }
        else
        {
            if (!Matrix4x4.Invert(current.World, out inverseRoot))
                return false;
            gesture = skeleton.Capture(Limbs[selected].Bone, current.Identity);
            if (gesture == null)
            {
                feedback = "This skeleton has no usable IK chain for that limb.";
                return false;
            }
            feedback = editor.Begin();
        }
        if (feedback != null)
            return false;
        origin = current;
        return true;
    }

    protected override void Move(Matrix4x4 matrix)
    {
        if (origin is not { } start)
            return;
        if (Rotating)
            feedback = LivePoseRotation.Delta(start.Rotation, matrix) is { } turn
                ? editor.Rotate(turn) : "This rotation is unavailable.";
        else
        {
            var displacement = Vector3.TransformNormal(matrix.Translation - start.Position, inverseRoot);
            feedback = gesture?.Solve(displacement, 0) is { } turns ? editor.Apply(turns) : "APE could not solve this movement.";
        }
        if (feedback != null)
            End();
    }

    protected override void Finish()
    {
        if (origin == null)
            return;
        origin = null;
        gesture = null;
        if (editor.End() is { } failure)
            feedback = failure;
    }
}
