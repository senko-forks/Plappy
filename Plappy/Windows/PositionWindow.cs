using System.Numerics;
using Dalamud.Bindings.ImGui;
using LinkUi;
using Plappy.Game;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>
/// While it is open, a gizmo on your character moves and turns them; what it did can be kept with the animation that plays. In GPose the gizmo
/// is on whoever of the animation is picked here or in the playing view, and outside it on a partner Plappy added while there is one.
/// </summary>
internal sealed class PositionWindow : ToolWindow
{
    private readonly Director director;
    private readonly PositionGizmo gizmo;
    private readonly LivePosePanel pose;
    private bool editPose;
    // Who it is on, whatever their place in the list is by now.
    private int key = int.MinValue;
    private (int Run, bool Grouped, bool Shared) selection;

    public PositionWindow(Director director, LivePosePanel pose) : base("Position###plappy-position")
    {
        (this.director, gizmo, this.pose) = (director, new PositionGizmo(director), pose);
        Size = new Vector2(330, 250);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Whom of <see cref="Director.MoveNames"/> the gizmo is on.</summary>
    public int Who
    {
        get
        {
            var current = (director.Run, director.Grouped, director.SharedMovement);
            if (current != selection)
            {
                gizmo.End();
                if (current.SharedMovement || selection.Shared)
                    key = current.SharedMovement ? 0 : int.MinValue;
                selection = current;
            }
            if (selection.Shared)
                return key;
            if (!selection.Grouped)
                return 0;
            if (director.WhoIs(key) < 0)
                Who = 0;
            return Math.Max(0, director.WhoIs(key));
        }
        set
        {
            var other = director.SharedMovement ? value : director.KeyOf(value);
            if (other == key)
                return;
            // A drag doesn't go on with someone else.
            gizmo.End();
            key = other;
        }
    }

    /// <summary>What can be done with the places of what plays now.</summary>
    public PlaceState Places => director.Grouped ? new PlaceState(true, director.CanSaveLineUp, director is { HasSavedLineUp: true, PlayingId: not null }, director.Active) { MovesBack = director.IsYou(Who) }
        : new PlaceState(false, director.CanSave, director.HasSaved, director.Active) { MovesBack = true };

    public void Do(PlaceAction action)
    {
        switch (action)
        {
            case PlaceAction.Save when director.Grouped: director.SaveLineUp(); break;
            case PlaceAction.Save: director.SavePosition(); break;
            case PlaceAction.MoveBack: director.MoveBack(); break;
            case PlaceAction.Forget when director is { Grouped: true, PlayingId: { } playing }: director.ForgetLineUp(playing); break;
            case PlaceAction.Forget: director.ForgetPosition(); break;
        }
    }

    public bool Posing => IsOpen && editPose;

    public void ToggleMode(bool livePose)
    {
        if (IsOpen && livePose == editPose)
            IsOpen = false;
        else
        {
            SetMode(livePose);
            IsOpen = true;
        }
    }

    private void SetMode(bool livePose)
    {
        if (editPose == livePose)
            return;
        gizmo.End();
        pose.Leave();
        editPose = livePose;
    }

    public override void OnClose()
    {
        gizmo.End();
        pose.Leave();
        editPose = false;
    }

    protected override void OnPostDraw()
    {
        if (editPose)
        {
            if (IsCollapsed)
                pose.Leave();
            else
                pose.Overlay();
            return;
        }
        gizmo.Who = Who;
        gizmo.Draw();
    }

    protected override void DrawContent()
    {
        if (ImGui.RadioButton("Placement", !editPose))
            SetMode(false);
        ImGui.SameLine();
        if (ImGui.RadioButton("LivePose", editPose))
            SetMode(true);
        ImGui.Separator();
        if (editPose)
        {
            pose.Controls();
            return;
        }
        if (director.MoveProblem is { } problem)
        {
            Notice.Draw(Severity.Info, problem);
            return;
        }
        if (director.Grouped || director.SharedMovement)
            DrawGroup();
        else
        {
            Ui.HintWrapped("Drag the arrows on your character to move, the ring to turn. Everyone sees it through Simple Heels.");
            ImGui.Spacing();
        }
        if (director.PickProblem(Who) is { } why)
            Ui.HintWrapped(why);
        else if (!director.SharedMovement || Who == 0)
            Do(PlaceButtons.Draw(Places));
    }

    /// <summary>With several to move: who the gizmo is on.</summary>
    private void DrawGroup()
    {
        var names = director.MoveNames;
        if (Who >= names.Count)
            Who = 0;
        Ui.HintWrapped(director.SharedMovement ? "Drag the arrows to move or the ring to turn. Each partner moves through their own Simple Heels. All turns the group around you."
            : director.InGPose ? "Drag the arrows on a character to move, the ring to turn. Both or Everyone in the list moves them together."
            : "Drag the arrows on a partner to move, the ring to turn. In an animation you can move yourself too, and Both or Everyone moves you together.");
        ImGui.Spacing();
        ImGui.SetNextItemWidth(-1);
        if (names.Count == 0 || !ImGui.BeginCombo("##who", names[Who]))
            return;
        for (var i = 0; i < names.Count; i++)
        {
            var why = director.PickProblem(i);
            using var disabled = Ui.Disabled(why != null);
            if (ImGui.Selectable($"{names[i]}##{i}", i == Who))
                Who = i;
            if (why != null)
                Ui.Tooltip(why);
        }
        ImGui.EndCombo();
    }
}
