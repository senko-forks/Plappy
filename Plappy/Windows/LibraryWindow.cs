using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using LinkUi;
using Plappy.Game;
using Plappy.Library;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>
/// The library: categories on the left, the animations as tiles, and the picked one's roles, partners and play buttons on the right.
/// </summary>
internal sealed partial class LibraryWindow : ToolWindow
{
    /// <summary>The window's name.</summary>
    public const string Id = "Plappy###plappy-library";

    private const string KofiUrl = "https://ko-fi.com/luci_xiv", DiscordUrl = "https://discord.gg/w5vzsPXsE7";

    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly LibraryStore library;
    private readonly ModLibrary mods;
    private readonly Director director;
    private readonly Cast cast;
    private readonly PresetBook presets;
    private readonly SlappyLink slappy;
    private readonly PenumbraLink penumbra;
    private readonly WireMaker wires;
    private readonly Pictures pictures;
    private readonly PictureJob job;
    private readonly Func<bool> inGPose;
    private readonly PositionWindow position;
    private readonly PlayingControl playing;
    private readonly PlayingDock dock = new();
    private readonly Starter starter;
    private readonly QueueControl queue;
    private readonly PlaylistBook playlists;
    private readonly PlaylistsPopup playlistsPopup = new();
    private readonly Func<string, Guid, string?> nameProblem;
    // Those that fly as an animation goes into the playlist, and the timer the next one gets.
    private readonly HeartParticles pops = new();
    private int queueWait = 120;
    private readonly Action openSettings;
    private readonly FileDialogManager dialogs = new();

    private LibraryView view = LibraryView.Pairs;
    private string? category;
    private string search = string.Empty;
    // Where the user was when they began to search, unless they picked another view since.
    private (LibraryView View, string? Category)? beforeSearch;
    // How many animations a search looks through, and what the field says of it.
    private int searched;
    private string searchHint = string.Empty;
    private int people;
    private List<PairAnimation> shown = [];
    // The emotes of each one shown, put together when its tile is first drawn.
    private string?[] shownKeys = [];
    private (int, LibraryView, string?, string, int) shownFor = (-1, default, null, string.Empty, 0);
    // What the list of categories goes by: whether any animation is hidden, and the categories with their ids for ImGui.
    private (int Revision, bool Any) hidden = (-1, false);
    private List<(Category Of, string Id, string Menu)> folders = [];
    private readonly Dictionary<string, string> names = [];
    private string? picked;
    private string newCategory = string.Empty;
    private string? renaming;
    private string renameTo = string.Empty;
    private string note = string.Empty;

    public LibraryWindow(Configuration config, Action saveConfig, SettingsWindow settings, PositionWindow position, ChangelogWindow changelog, LibraryStore library, ModLibrary mods, Director director, Cast cast, PresetBook presets,
        SlappyLink slappy, PenumbraLink penumbra, WireMaker wires, Pictures pictures, PictureJob job, PlayingControl playing, Starter starter, QueueControl queue, PlaylistBook playlists,
        Func<bool> inGPose, IPluginLog log) : base(Id)
    {
        (this.config, this.saveConfig, this.library, this.mods, this.director, this.slappy, this.penumbra) = (config, saveConfig, library, mods, director, slappy, penumbra);
        (this.wires, this.pictures, this.job, this.inGPose, this.position) = (wires, pictures, job, inGPose, position);
        (this.cast, this.presets, this.starter, this.queue, this.playlists, nameProblem) = (cast, presets, starter, queue, playlists, playlists.NameProblem);
        openSettings = () =>
        {
            settings.IsOpen = true;
            settings.BringToFront();
        };
        Size = new Vector2(980, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
        this.playing = playing;
        playing.Attach(this);
        // The same four in the same order as in the author's other plugins.
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Heart, "♥ Support me on Ko-fi", () => OpenPage(KofiUrl)));
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Comments, "Join the Discord", () => OpenPage(DiscordUrl)));
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.BookBookmark, "View changelog", changelog.Toggle, () => changelog.IsOpen));
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Cog, "Settings", settings.Toggle, () => settings.IsOpen));

        void OpenPage(string url)
        {
            try { Util.OpenLink(url); }
            catch (Exception e) { log.Error(e, $"Could not open {url}."); }
        }
    }

    public override void OnOpen() => mods.Recheck();

    /// <summary>Every frame, also while closed: the picks are for one visit to GPose, and what plays decides which window is open.</summary>
    public override void PreOpenCheck()
    {
        playing.Frame();
        DropPicks();
    }

    protected override void DrawContent()
    {
        dialogs.Draw();
        // ImGui's own fields and lists as round as the rest.
        using var _ = Style.Override().Var(ImGuiStyleVar.FrameRounding, 6 * Theme.Current.Metrics.Scale);
        if (library.Problem is { } broken)
            Notice.Draw(Severity.Warning, broken);
        if (!penumbra.Ready)
        {
            Empty.Draw("Penumbra isn't running", "Plappy finds and plays the animations of your Penumbra mods.");
            return;
        }
        DrawPlaying();
        var height = ImGui.GetContentRegionAvail().Y;
        if (playing.Docked)
        {
            DrawPanes(height - PlayingDock.Height - ImGui.GetStyle().ItemSpacing.Y);
            var did = new PlayingActions();
            dock.Draw(playing.State, ref did);
            playing.Act(did);
        }
        else
            DrawPanes(height);
        playing.Curtain.Cover();
    }

    /// <summary>After one of the play buttons: what was wrong, or on to the panel.</summary>
    private void Began(string? problem)
    {
        note = problem ?? string.Empty;
        if (problem == null)
            playing.Began();
    }

    /// <summary>The library: the sidebar, the tiles, and the picked animation.</summary>
    private void DrawPanes(float height)
    {
        var scale = Theme.Current.Metrics.Scale;
        var sidebar = config.Sidebar * scale;
        if (Pane("##plappy-sidebar", new Vector2(sidebar, height), new Vector2(5, 8) * scale))
            DrawSidebar();
        ImGui.EndChild();
        ImGui.SameLine(0, 0);
        if (Ui.Splitter("##plappy-split", ref sidebar, 130 * scale, 320 * scale, height))
        {
            config.Sidebar = sidebar / scale;
            saveConfig();
        }
        else
            config.Sidebar = sidebar / scale;
        ImGui.SameLine(0, 0);

        var animation = draft ?? (picked == null ? null : library.Find(picked));
        var wide = config.Details * scale;
        var panel = animation == null ? 0 : wide + Theme.Current.Metrics.SplitterHit;
        if (Pane("##plappy-middle", new Vector2(Math.Max(120 * scale, ImGui.GetContentRegionAvail().X - panel), height), new Vector2(4) * scale))
            DrawMiddle();
        ImGui.EndChild();
        if (animation == null)
            return;
        ImGui.SameLine(0, 0);
        var resized = Ui.Splitter("##plappy-details-split", ref wide, 240 * scale, 520 * scale, height, invert: true);
        config.Details = wide / scale;
        if (resized)
            saveConfig();
        ImGui.SameLine(0, 0);
        if (Pane("##plappy-details", new Vector2(0, height), new Vector2(4) * scale))
        {
            DrawDetails(animation);
            pops.Draw(ImGui.GetWindowDrawList(), ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize());
        }
        ImGui.EndChild();
    }

    /// <summary>A part of the window with some room inside, so the glow of what is at its edge isn't cut off. The caller ends the child.</summary>
    private static bool Pane(string id, Vector2 size, Vector2 room)
    {
        using var _ = Style.Override().Var(ImGuiStyleVar.WindowPadding, room);
        return ImGui.BeginChild(id, size, false, ImGuiWindowFlags.AlwaysUseWindowPadding);
    }

    /// <summary>The picture job at work, or how the last animation ended.</summary>
    private void DrawPlaying()
    {
        if (job.Running)
        {
            Ui.Spinner();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"Taking pictures: {job.Done} of {job.Total}");
            ImGui.SameLine();
            if (Chip.Draw("Stop##job", "Stop", true, from: Paint.Rose, to: Paint.DeepRose))
                job.Stop();
            Heading.Rule();
            return;
        }
        if (director is { Active: false, Status.Length: > 0, StatusIsProblem: true })
            Notice.Draw(Severity.Warning, director.Status);
        // With the dock it is there.
        if (!playing.Docked && queue.State.Notice is var (news, problem))
            Notice.Draw(problem ? Severity.Warning : Severity.Info, news);
    }

    private void DrawSidebar()
    {
        var (corner, palette) = (ImGui.GetWindowPos(), Theme.Current.Palette);
        Paint.GradientRect(ImGui.GetWindowDrawList(), corner, corner + ImGui.GetWindowSize(), Paint.Mix(palette.Panel, Paint.Violet, .14f), Paint.Mix(palette.Panel, Paint.Pink, .03f),
            Tile.Rounding, down: true);
        Entry("##All animations", FontAwesomeIcon.List, LibraryView.All);
        Entry("##Partner animations", FontAwesomeIcon.UserFriends, LibraryView.Pairs);
        Entry("##Favorites", FontAwesomeIcon.Star, LibraryView.Favourites);
        Entry("##No category", FontAwesomeIcon.Inbox, LibraryView.Uncategorized);
        Entry("##Other animations", FontAwesomeIcon.User, LibraryView.Others);
        Ui.Tooltip("Idles and emotes that don't look like partner animations. Pair two of them yourself with New.");
        if (hidden.Revision != library.Revision)
        {
            hidden = (library.Revision, library.View(LibraryView.Hidden, null, string.Empty).Count > 0);
            folders = [.. library.Categories.Select(each => (each, $"##{each.Name}##{each.Id}", $"##category-{each.Id}"))];
        }
        if (view == LibraryView.Hidden || hidden.Any)
            Entry("##Hidden", FontAwesomeIcon.EyeSlash, LibraryView.Hidden);
        ImGui.Spacing();
        Heading.Draw("Categories");
        foreach (var (each, id, menu) in folders)
        {
            if (renaming == each.Id)
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##rename", ref renameTo, 60, ImGuiInputTextFlags.EnterReturnsTrue) || ImGui.IsItemDeactivated())
                {
                    if (renameTo.Trim().Length > 0)
                        library.RenameCategory(each.Id, renameTo);
                    library.Save();
                    renaming = null;
                }
                continue;
            }
            if (ListPill.Draw(id, each.Name, FontAwesomeIcon.Folder, view == LibraryView.Category && category == each.Id))
                Go(LibraryView.Category, each.Id);
            if (!ImGui.BeginPopupContextItem(menu))
                continue;
            DrawCategoryMenu(each);
            ImGui.EndPopup();
        }
        ImGui.Spacing();
        ImGui.SetNextItemWidth(-1);
        using var _ = Style.Override().Var(ImGuiStyleVar.FrameRounding, ImGui.GetFrameHeight() / 2).Var(ImGuiStyleVar.FramePadding, ImGui.GetStyle().FramePadding with { X = 12 * Theme.Current.Metrics.Scale });
        if (ImGui.InputTextWithHint("##new-category", "New category", ref newCategory, 60, ImGuiInputTextFlags.EnterReturnsTrue) && newCategory.Trim().Length > 0)
        {
            Save(() => library.AddCategory(newCategory));
            newCategory = string.Empty;
        }
    }

    private void DrawCategoryMenu(Category each)
    {
        if (ImGui.MenuItem("Rename"))
            (renaming, renameTo) = (each.Id, each.Name);
        if (ImGui.MenuItem("Move up"))
            Save(() => library.MoveCategory(each.Id, -1));
        if (ImGui.MenuItem("Move down"))
            Save(() => library.MoveCategory(each.Id, 1));
        if (ImGui.MenuItem("Delete"))
        {
            Save(() => library.RemoveCategory(each.Id));
            if (category == each.Id)
                (view, category) = (LibraryView.Pairs, null);
            if (beforeSearch?.Category == each.Id)
                beforeSearch = null;
        }
        Ui.Tooltip("Its animations stay in the library.");
    }

    /// <summary>One of the lists that are always there; its name is what follows the ## of its id.</summary>
    private void Entry(string id, FontAwesomeIcon icon, LibraryView to)
    {
        if (!names.TryGetValue(id, out var name))
            names[id] = name = id[2..];
        if (ListPill.Draw(id, name, icon, view == to))
            Go(to, null);
    }

    private void Go(LibraryView to, string? of) => (view, category, beforeSearch) = (to, of, null);

    private void DrawMiddle()
    {
        var scale = Theme.Current.Metrics.Scale;
        if (shownFor != (library.Revision, view, category, search, people))
        {
            shown = library.View(view, category, search, people);
            shownKeys = new string?[shown.Count];
            searched = library.View(view == LibraryView.Hidden ? view : LibraryView.All, null, string.Empty).Count;
            searchHint = $"Search {searched} animations";
            shownFor = (library.Revision, view, category, search, people);
        }
        for (var count = 2; count <= 4; count++)
        {
            var (id, label, tip) = People[count - 2];
            if (Chip.Draw(id, label, people == count))
                people = people == count ? 0 : count;
            Ui.Tooltip(tip);
            ImGui.SameLine(0, 4 * scale);
        }
        ImGui.SameLine(0, 8 * scale);
        if (Tool("new", FontAwesomeIcon.Plus, "New: put together an animation from any two mods"))
            StartNew();
        if (Tool("pictures", FontAwesomeIcon.Camera, inGPose()
                ? "Take a picture of every animation shown that has none"
                : "Take preview pictures: enter GPose first and point the camera at your character", inGPose() && !job.Running && !director.Active))
            note = job.Start(shown.Where(each => each.Roles.Count > 1 && library.Note(each.Id)?.Picture == null).Select(each => each.Id)) ?? string.Empty;
        if (Tool("move", FontAwesomeIcon.ArrowsAlt, "Open character placement and Heels LivePose"))
            position.ToggleMode(false);
        if (Tool("partners", FontAwesomeIcon.UserPlus, inGPose() ? "In GPose, partners are added with the animation you play" : "Partners on your screen: add someone only you see", !inGPose()))
            ImGui.OpenPopup("##partners");
        if (Tool("playlists", FontAwesomeIcon.List, "Playlists"))
        {
            queue.Take();
            ImGui.OpenPopup("##playlists");
        }
        if (Tool("refresh", FontAwesomeIcon.Sync, "Look through your mods again"))
            mods.Changed();
        ImGui.SameLine(0, 8 * scale);
        var before = search;
        SearchPill.Draw("##plappy-search", ref search, searchHint);
        SwitchForSearch(before);
        DrawPlaylists();
        DrawPartnersPopup();
        if (note.Length > 0)
            Notice.Draw(Severity.Warning, note);
        else if (!job.Running && job.Message.Length > 0)
        {
            Notice.Draw(Severity.Info, job.Message);
            if (job.Skipped.Count > 0 && ImGui.IsItemHovered())
                Ui.Tooltip(string.Join('\n', job.Skipped.Take(20).Select(skip => $"{skip.Name}: {skip.Why}")));
        }

        if (ImGui.BeginChild("##plappy-grid", Vector2.Zero))
        {
            if (shown.Count == 0)
                DrawEmpty();
            else
                DrawGrid();
        }
        ImGui.EndChild();
    }

    private static readonly (string Id, string Label, string Tip)[] People =
    [
        ("2##people", "2", "Only animations for 2 people"),
        ("3##people", "3", "Only animations for 3 people"),
        ("4+##people", "4+", "Only animations for four or more"),
    ];

    /// <summary>One of the round buttons above the tiles, with the next one beside it.</summary>
    private static bool Tool(string id, FontAwesomeIcon icon, string tip, bool enabled = true)
    {
        var clicked = Chip.Draw(id, string.Empty, false, enabled, new Vector2(MathF.Round(1.3f * ImGui.GetFrameHeight()), 0), icon: icon);
        Ui.Tooltip(tip);
        ImGui.SameLine(0, 4 * Theme.Current.Metrics.Scale);
        return clicked;
    }

    /// <summary>
    /// A search begins in all animations and ends where the user was. Picking a view meanwhile narrows it to that one. The hidden ones are
    /// searched by themselves.
    /// </summary>
    private void SwitchForSearch(string before)
    {
        var (was, now) = (!string.IsNullOrWhiteSpace(before), !string.IsNullOrWhiteSpace(search));
        if (!was && now && view != LibraryView.Hidden)
        {
            beforeSearch = (view, category);
            (view, category) = (LibraryView.All, null);
        }
        else if (was && !now && beforeSearch is { } back)
        {
            (view, category) = back;
            beforeSearch = null;
        }
    }

    private void DrawEmpty()
    {
        if (mods.Scanning)
            Empty.Draw("Looking through your mods");
        else if (search.Length > 0 || people > 0)
            Empty.Draw("Nothing matches");
        else
            switch (view)
            {
                case LibraryView.Favourites:
                    Empty.Draw("No favorites yet", "Click the star on a tile.");
                    break;
                case LibraryView.Category:
                    Empty.Draw("Nothing in this category yet", "Right-click a tile to add it here.");
                    break;
                default:
                    Empty.Draw("No partner animations found", mods.Problem ?? "Install an animation mod in Penumbra, then look again with the button at the top.");
                    break;
            }
    }

    private void Save(Action change)
    {
        change();
        library.Save();
    }
}
