using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;
using Plappy.Game;
using Plappy.Library;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>
/// In GPose, and outside it for partners on this screen only: who takes each role of the picked animation, and the partners Plappy added.
/// </summary>
internal sealed partial class LibraryWindow
{
    // One for each role, only while Casting.
    private CastPick[] picks = [];
    // Outside GPose: whether the roles go to partners Plappy adds, rather than to people connected in Slappy.
    private bool onScreen;
    // Whether the picks are from GPose.
    private bool pickedPosed;

    private static CastPick DefaultPartner => new CastPick.New(new CastSource(CastKind.You));

    /// <summary>Whether every role is given to someone who is here, by a pick.</summary>
    private bool Casting => inGPose() || onScreen;

    /// <summary>The picks are for one visit to GPose, or for the time until the next one.</summary>
    private void DropPicks()
    {
        if (!Casting || pickedPosed != inGPose())
            picks = [];
        pickedPosed = inGPose();
    }

    /// <summary>
    /// Keeps a pick for each role with a cast: at first you and new partners, and a new partner in place of someone who left. The cast stays as
    /// another animation is picked: who is in the scene is who plays.
    /// </summary>
    private void CheckPicks(PairAnimation animation)
    {
        if (!Casting)
        {
            picks = [];
            return;
        }
        if (picks.Length != animation.Roles.Count)
        {
            var (before, had) = (picks, picks.Any(pick => pick is CastPick.You));
            picks = [.. animation.Roles.Select((_, i) => i < before.Length ? before[i] : before.Length == 0 && i == myRole ? new CastPick.You() : DefaultPartner)];
            // With fewer roles than before, you stay in it.
            if (had && picks.Length > 0 && !picks.Any(pick => pick is CastPick.You))
                picks[^1] = new CastPick.You();
        }
        // The rest of the window goes by the role you have.
        if (Array.FindIndex(picks, pick => pick is CastPick.You) is >= 0 and var mine)
            TakeMyRole(mine);
        for (var i = 0; i < picks.Length; i++)
            if (picks[i] is CastPick.Actor actor && (!director.Holds(actor) || !director.MayPlay(actor.Index)))
                picks[i] = DefaultPartner;
    }

    /// <summary>Gives a role to someone. You and those in the scene have one role only: the one they leave gets a new partner.</summary>
    private void Take(int role, CastPick pick)
    {
        for (var i = 0; i < picks.Length; i++)
            if (i != role && pick is not CastPick.New && picks[i] == pick)
                picks[i] = DefaultPartner;
        picks[role] = pick;
        if (pick is CastPick.You)
            TakeMyRole(role);
    }

    private string PickName(CastPick pick) => pick switch
    {
        CastPick.Actor actor => director.NameOf(actor),
        CastPick.New { Source: var source } => source.Kind switch
        {
            CastKind.Preset => presets.Find(source.Preset)?.Name ?? "A preset that is gone",
            CastKind.Mcdf => Path.GetFileName(source.File),
            _ => "Copy of you",
        },
        _ => "You",
    };

    /// <summary>How far a partner is, or why they failed; null once they are there.</summary>
    private static string? State(CastActor actor) => actor.Stage switch
    {
        CastStage.Ready => null,
        CastStage.Reading => "reading the file…",
        CastStage.Failed => actor.Problem ?? "couldn't be added",
        _ => "appearing…",
    };

    private void DrawPick(int role)
    {
        if (!ImGui.BeginCombo("##who", PickName(picks[role]), ImGuiComboFlags.HeightLarge))
            return;
        if (ImGui.Selectable("You", picks[role] is CastPick.You))
            Take(role, new CastPick.You());

        var scene = director.InScene();
        if (scene.Count + cast.Actors.Count > 0)
            Ui.SectionHeader("In the scene");
        foreach (var actor in cast.Actors)
        {
            var pick = new CastPick.Actor(actor.Index, actor.Address, actor.Id);
            using (Ui.Disabled(actor.Stage == CastStage.Failed || !director.Holds(pick)))
                if (ImGui.Selectable($"{actor.Label}{(State(actor) is { } state ? $" ({state})" : string.Empty)}##cast{actor.Id}", picks[role] == pick))
                    Take(role, pick);
        }
        foreach (var (pick, name) in scene)
            if (ImGui.Selectable($"{name}##{pick.Index}", picks[role] == pick))
                Take(role, pick);

        Ui.SectionHeader("Add a partner");
        // The file is for this row, wherever its slider is by then.
        var (animation, row) = (picked, seats.RowAt(role));
        DrawSources(source => picks[role] is CastPick.New { Source: var now } && now == source, source => Take(role, new CastPick.New(source)), source =>
        {
            // Another animation may be picked by now, or GPose over.
            if (picked == animation && row < seats.Count && seats[row] < picks.Length)
                Take(seats[row], new CastPick.New(source));
        });
        ImGui.EndCombo();
    }

    /// <summary>What a new partner can be made from, as the entries of an open list.</summary>
    /// <param name="later">For a file picked in a dialog, which closes some time after the list.</param>
    private void DrawSources(Func<CastSource, bool> on, Action<CastSource> take, Action<CastSource> later)
    {
        Add("Copy of you", new CastSource(CastKind.You));
        foreach (var preset in presets.Own)
            Add(preset.Name, new CastSource(CastKind.Preset, preset.Id));
        foreach (var preset in presets.Others)
            Add($"{preset.Name} (Instant Edit)", new CastSource(CastKind.Preset, preset.Id));
        if (ImGui.IsWindowAppearing() && RecentFiles.RemoveMissing(config.RecentMcdf))
            saveConfig();
        foreach (var file in config.RecentMcdf)
            if (Add(Path.GetFileName(file), new CastSource(CastKind.Mcdf, File: file), file))
                Remember(file);
        if (ImGui.Selectable("MCDF file…"))
            dialogs.OpenFileDialog("Pick an MCDF file", "MCDF files{.mcdf}", (ok, file) =>
            {
                if (!ok)
                    return;
                Remember(file);
                later(new CastSource(CastKind.Mcdf, File: file));
            });
        Ui.Tooltip("A character saved to a file by a sync plugin or a posing plugin.");
        if (ImGui.Selectable("Edit presets…"))
            openSettings();

        bool Add(string label, CastSource source, string? help = null)
        {
            var clicked = ImGui.Selectable($"{label}##{source.Kind}{source.Preset}{source.File}", on(source));
            if (clicked)
                take(source);
            if (help != null)
                Ui.Tooltip(help);
            return clicked;
        }
    }

    private void Remember(string file)
    {
        config.RecentMcdf = RecentFiles.With(config.RecentMcdf, file);
        saveConfig();
    }

    /// <summary>That everyone's places are saved, and the button that saves them while it plays.</summary>
    private void DrawPlaces(PairAnimation animation)
    {
        var kept = library.Note(animation.Id) is { Places.Count: > 0 };
        // The picture job plays them too, but nobody poses there.
        var playing = director.CanSaveLineUp && director.PlayingId == animation.Id && !job.Running;
        if (kept || playing)
            ImGui.Spacing();
        if (kept)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Places are saved");
            Ui.Tooltip("Where everyone stands when you play it in GPose.");
            ImGui.SameLine();
            if (Ui.GhostIconButton("forget-places", FontAwesomeIcon.Trash, "Forget them"))
                director.ForgetLineUp(animation.Id);
        }
        if (!playing)
            return;
        if (Chip.Draw("Save places", "Save places", false, icon: FontAwesomeIcon.Save))
            director.SaveLineUp();
        Ui.Tooltip("Keeps where everyone stands now with this animation. Move them first, with the Move button or a posing plugin.");
    }

    /// <summary>The partners Plappy added, below the play buttons.</summary>
    private void DrawCast()
    {
        if (cast.Actors.Count == 0)
            return;
        ImGui.Spacing();
        using var _ = Card.Open("Partners here", FontAwesomeIcon.UserFriends);
        DrawPartners();
    }

    /// <summary>Outside GPose, also with no animation picked: adds partners, and has those who are there.</summary>
    private void DrawPartnersPopup()
    {
        if (!ImGui.BeginPopup("##partners"))
            return;
        Heading.Draw("Partners on your screen");
        Ui.Hint("Only you see them. Those you add here stay until you change zones or open GPose.");
        ImGui.SetNextItemWidth(240 * Theme.Current.Metrics.Scale);
        using (Ui.Disabled(cast.Problem != null || director.Unable != null))
            if (ImGui.BeginCombo("##add", "Add a partner", ImGuiComboFlags.HeightLarge))
            {
                DrawSources(_ => false, AddPartner, AddPartner);
                ImGui.EndCombo();
            }
        if ((cast.Problem ?? director.Unable) is { } problem)
            Notice.Draw(Severity.Info, problem);
        DrawPartners();
        ImGui.EndPopup();
    }

    private void AddPartner(CastSource source)
    {
        // The dialog for a file may close in GPose.
        if (inGPose())
            return;
        note = cast.Add(source, director.YourIndex()).Problem ?? string.Empty;
        if (note.Length == 0)
            onScreen = true;
    }

    /// <summary>Those who are there. Removing one that plays ends the animation.</summary>
    private void DrawPartners()
    {
        foreach (var actor in cast.Actors.ToList())
        {
            ImGui.PushID(actor.Id);
            var removed = Ui.GhostIconButton("remove", FontAwesomeIcon.Trash, "Remove them");
            if (!inGPose())
            {
                ImGui.SameLine();
                using (Ui.Disabled(actor.Stage == CastStage.Failed || director.People.Any(person => person.Cast == actor)))
                    if (Ui.GhostIconButton("bring", FontAwesomeIcon.MapMarkerAlt, "Bring them in front of you"))
                        cast.Bring(actor);
            }
            ImGui.PopID();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(actor.Label);
            if (actor.Stage == CastStage.Failed)
                Notice.Draw(Severity.Warning, State(actor)!);
            else if (State(actor) is { } state)
            {
                ImGui.SameLine();
                Ui.Muted(state);
            }
            if (actor.Note is { } missing)
                Notice.Draw(Severity.Info, missing);
            if (removed)
                cast.Remove(actor);
        }
        if (cast.Actors.Count > 1 && Chip.Draw("Remove all", "Remove all", false, icon: FontAwesomeIcon.Trash))
            cast.Clear();
    }
}
