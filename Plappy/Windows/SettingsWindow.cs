using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;
using Plappy.Game;
using Plappy.Library;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

internal sealed class SettingsWindow : ToolWindow
{
    private readonly Configuration config;
    private readonly Action save, rescan;
    private readonly Func<IReadOnlyList<string>> modFolders;
    private readonly GlamourerLink glamourer;
    private readonly SlappyLink slappy;
    private readonly HeelsLink heels;
    private readonly PresetEditor presets;
    private List<(Guid Id, string Name)> designs = [];
    private string search = string.Empty;

    public SettingsWindow(Configuration config, Action save, Action rescan, Func<IReadOnlyList<string>> modFolders, GlamourerLink glamourer, SlappyLink slappy, HeelsLink heels, PresetEditor presets)
        : base("Plappy settings###plappy-settings")
    {
        (this.config, this.save, this.rescan, this.modFolders) = (config, save, rescan, modFolders);
        (this.glamourer, this.slappy, this.heels, this.presets) = (glamourer, slappy, heels, presets);
        Size = new Vector2(440, 440);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnOpen()
    {
        designs = glamourer.Designs();
        presets.Refresh();
    }

    protected override void DrawContent()
    {
        using var _ = Style.Override().Var(ImGuiStyleVar.FrameRounding, 6 * Theme.Current.Metrics.Scale);
        using (Card.Open("Playing", FontAwesomeIcon.Play))
            DrawPlaying();
        ImGui.Spacing();
        using (Card.Open("Finding animations", FontAwesomeIcon.Search))
            DrawFinding();
        ImGui.Spacing();
        using (Card.Open("Previews", FontAwesomeIcon.Image))
            DrawPreviews();
        ImGui.Spacing();
        using (Card.Open("Partners Plappy adds", FontAwesomeIcon.UserPlus))
            DrawPartner();
        ImGui.Spacing();
        presets.Draw();
    }

    private void DrawPlaying()
    {
        Check("Use your real emotes and poses", config.RealEmotes, on => config.RealEmotes = on,
            "Your character does the emote or pose for real when you have it, so everyone around sees it. Off, it only plays for people with Plappy.");
        Check("Repeat emotes that play once", config.Repeat, on => config.Repeat = on,
            "An animation on an emote that doesn't loop ends with it. On, it starts over until somebody stops it. Whoever starts an animation decides for everyone. In GPose it always starts over.");
        Check("Line up with Simple Heels", config.LineUp, on => config.LineUp = on,
            "Use a temporary offset to line up when you join an animation. Partners in a shared animation can also move you with Move, even when you started it. Your sync plugin shows the offset to everyone. Turn this off to decline partner moves.");
        Check("Show Move for loops outside Plappy", config.MoveOverlay, on => config.MoveOverlay = on,
            "Show a small pad, lever and dial when you start a looping emote, sit or lie down outside Plappy. Move and turn yourself with Simple Heels. Close the overlay to hide it for that loop.");
        if ((config.LineUp || config.MoveOverlay) && !heels.Ready)
            Ui.Hint("Simple Heels isn't running.");
        Check("Pick the DPS automatically", config.AutoDps, on => config.AutoDps = on,
            "Plappy sees in an animation who gives, who receives and where, and has Slappy & Grabby start that DPS with it. Slappy asks your partner by its own DPS permission. Off, only what you set with Edit roles starts.");
        Check("Mute the animation's sounds", config.MuteSounds, on => config.MuteSounds = on,
            "Animations play without the sounds their mods bring, so you only hear Slappy & Grabby's. Sounds inside a visual effect may still play. It goes for everyone: if anyone taking part has this on, it's muted for all of them, and people watching through a sync plugin get the silence too. Switching it during an animation takes a moment to apply.");
        Ui.HintWrapped(slappy.Ready
            ? "Who may play animations with you is set in Slappy & Grabby: Animation sync, for everyone and for each pair."
            : $"Playing with others needs Slappy & Grabby {SlappyLink.Needs} or newer. Its permissions decide who may ask you.");
    }

    private void DrawFinding()
    {
        var folders = config.PartnerFolders;
        if (Ui.LabeledInput("Partner folders", "##partner-folders", ref folders, 200, "Go by the mods' names",
                "Mods in these folders of Penumbra's mod list are partner animations, whatever they are called. # is the number of people: #P is 2P, 3P and so on, and 1P is for one. Commas go between several. Mods anywhere else go by their names."))
            config.PartnerFolders = folders;
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            save();
            rescan();
        }
        DrawFolders();
    }

    private static readonly int[] FolderValues = [1, 0, 2, 3, 4, 5, 6];
    private static readonly string[] FolderNames = ["One person", "Partners", "2 people", "3 people", "4 people", "5 people", "6 people"];

    private void DrawFolders()
    {
        if (!ImGui.TreeNode("Each folder##folders"))
            return;
        // Also those that something was said about and that are gone, or aren't read yet.
        var shown = modFolders().Union(config.FolderPeople.Keys).OrderBy(path => path.Replace('/', '\u0001'), StringComparer.OrdinalIgnoreCase).ToList();
        if (shown.Count == 0)
            Ui.Hint("No folders with animations in Penumbra's mod list.");
        var scale = Theme.Current.Metrics.Scale;
        var width = 180 * scale;
        foreach (var path in shown)
        {
            var indent = path.Count(c => c == '/') * 14 * scale;
            if (indent > 0)
                ImGui.Indent(indent);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(path[(path.LastIndexOf('/') + 1)..]);
            Ui.Tooltip(path);
            if (indent > 0)
                ImGui.Unindent(indent);
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - width));
            ImGui.SetNextItemWidth(width);
            var said = config.FolderPeople.TryGetValue(path, out var people);
            var shownAs = said ? FolderNames[Math.Max(0, Array.IndexOf(FolderValues, people))] : Automatic(path);
            if (!ImGui.BeginCombo($"##folder-{path}", shownAs))
                continue;
            if (ImGui.Selectable(Automatic(path), !said) && config.FolderPeople.Remove(path))
                Changed();
            for (var i = 0; i < FolderValues.Length; i++)
                if (ImGui.Selectable(FolderNames[i], said && people == FolderValues[i]))
                {
                    config.FolderPeople[path] = FolderValues[i];
                    Changed();
                }
            ImGui.EndCombo();
        }
        ImGui.TreePop();

        void Changed()
        {
            save();
            rescan();
        }
    }

    /// <summary>What a folder holds when nothing is said about it itself: by its name, a folder it is in, or else each mod's own name.</summary>
    private string Automatic(string path)
    {
        var others = config.FolderPeople.Where(pair => pair.Key != path).ToDictionary();
        return PeopleHint.Of($"{path}/mod", config.PartnerFolders, others) switch
        {
            null => "Auto: by mod names",
            { Paired: false } => "Auto: one person",
            { People: 0 } => "Auto: partners",
            var hint => $"Auto: {hint.People} people",
        };
    }

    private void DrawPreviews()
    {
        Check("Always move the wireframes", config.MoveWires, on => config.MoveWires = on, "Off, a wireframe moves while the mouse is on it.");
        var at = config.PictureAt * 100;
        Ui.Label("Picture taken at", "How far into the animation a GPose picture is taken.");
        if (Ui.Slider("##picture-at", ref at, 0, 100, "0 '%'"))
            config.PictureAt = at / 100;
        SaveAfterEdit();
        var wait = config.PictureWait;
        Ui.Label("Settle time", "Seconds hair and clothes get to settle before a picture.");
        if (Ui.Slider("##picture-wait", ref wait, .2f, 5, "0.0 s"))
            config.PictureWait = wait;
        SaveAfterEdit();
    }

    private void DrawPartner()
    {
        Ui.Label("Design", "A Glamourer design a copy of you wears.");
        ImGui.SetNextItemWidth(-1);
        var design = designs.Find(each => each.Id == config.Design).Name;
        if (ImGui.BeginCombo("##design", config.Design == Guid.Empty ? "None" : design ?? "A design that is gone"))
        {
            Ui.SearchBox("##design-search", ref search, "Search designs");
            if (ImGui.Selectable("None", config.Design == Guid.Empty))
                SetDesign(Guid.Empty);
            foreach (var each in designs)
                if (each.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) && ImGui.Selectable($"{each.Name}##{each.Id}", each.Id == config.Design))
                    SetDesign(each.Id);
            ImGui.EndCombo();
        }
    }

    private void SetDesign(Guid design)
    {
        config.Design = design;
        save();
    }

    private void Check(string label, bool value, Action<bool> set, string help)
    {
        if (Ui.Checkbox(label, ref value))
        {
            set(value);
            save();
        }
        Ui.Tooltip(help);
    }

    private void SaveAfterEdit()
    {
        if (ImGui.IsItemDeactivated())
            save();
    }

    public override void OnClose() => save();
}
