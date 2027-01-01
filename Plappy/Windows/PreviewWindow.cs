using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;
using Plappy.Game;
using Plappy.Library;
using Plappy.Sync;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>
/// For development only: Plappy's own widgets and views with made-up data, so their look can be checked on a screenshot. The library lists the
/// user's mods and must never be on one. The scene is picked in the options of the window's header.
/// </summary>
internal sealed class PreviewWindow : ToolWindow
{
    public const int Fewest = 2, Most = 4;

    private const string Id = "Plappy preview###plappy-preview";

    /// <summary>
    /// What it can show: the widgets, the panel with nothing, one and both of its sections open and with everything refused, the dock below a
    /// stand-in for the library, and the change from that to the panel. Slappy's section is there with a DPS that runs, with a Slappy that is too
    /// old, with DPS switched off, and with three people. The playlist's is there with a timer that runs and with one that is out; the panel also
    /// folded with what is next, and between two animations. The dock is there with a playlist and nothing playing, with that one's popup, and
    /// with the saved playlists.
    /// </summary>
    public static readonly string[] Scenes =
    [
        "widgets", "folded", "move", "slappy", "slappy-old", "slappy-off", "slappy-three", "open", "problem", "dock", "transition",
        "playlist", "playlist-loop", "playlist-folded", "starting", "dock-playlist", "dock-entries", "saved-playlists",
    ];

    private static readonly string[] Counts = ["2 roles", "3 roles", "4 roles"];
    private static readonly string[] Roles = ["Role A", "Role B", "Role C", "Role D"];
    private static readonly string[] Emotes = ["Sample emote A", "Sample emote B", "Sample emote C", "Sample emote D"];
    private static readonly string[] People = ["You", "Sample One", "Sample Two", "Sample Three"];

    private readonly HeartParticles hearts = new();
    private readonly int[] who = [0, 1, 2, 3];
    private RoleSeats seats = new(3);
    private bool burst, drift;

    private readonly PlayingDock dock = new();
    private readonly Curtain curtain = new();
    private readonly PlayingState state = new();
    private readonly List<PanelDps> running = [];
    // Seconds until the made-up climax can be pressed again.
    private float rests;
    private readonly List<QueueItem> queued = [];
    private List<Playlist> saved = [];
    private readonly PlaylistsPopup playlists = new();
    private int wait = 120;
    // Frames until the scene's popup opens: the window has to be in front first, or that would close it.
    private int opens;
    private readonly ViewSwitch views;

    public PreviewWindow() : base(Id)
    {
        Size = new Vector2(980, 740);
        SizeCondition = ImGuiCond.FirstUseEver;
        Panel = new PlayingWindow("Plappy preview panel###plappy-preview-panel", Id, state, curtain, Act);
        views = new ViewSwitch(new ViewPair(this, Panel, curtain));
        Fill(false);
    }

    /// <summary>The panel as the real one is, with the made-up data.</summary>
    public PlayingWindow Panel { get; }

    /// <summary>Whether the made-up animation plays.</summary>
    public bool Playing { get; set; }

    public string Scene { get; private set; } = Scenes[0];

    /// <summary>What the pad, the lever and the dial added up to: right, away and up in seconds of a full push, and radians clockwise.</summary>
    public Vector4 Moved { get; private set; }

    public float Speed => state.Speed;

    /// <summary>Seconds into the transition.</summary>
    public float Transition => curtain.At;

    /// <summary>Goes to a scene: the panel by itself, or this window.</summary>
    public void Show(string scene)
    {
        Scene = scene;
        (Panel.View.Open[0], Panel.View.Open[1], Panel.View.Open[2]) = (scene is "move" or "open" or "problem", scene.StartsWith("slappy") || scene is "open" or "problem", scene is "playlist" or "playlist-loop");
        Fill(scene == "problem");
        Panel.View.Drops.Clear();
        FillSlappy(scene);
        FillQueue(scene);
        Playing = scene != "widgets";
        // First, or an animation that begins would play the transition.
        views.Frame(Playing);
        views.Show(scene is not ("widgets" or "dock" or "transition" or "dock-playlist" or "dock-entries" or "saved-playlists"));
    }

    public void Hide()
    {
        Playing = false;
        views.Frame(false);
        IsOpen = Panel.IsOpen = false;
    }

    /// <summary>Plays the transition from the start, or holds it so many seconds in.</summary>
    public void Play(float? hold)
    {
        views.Show(false);
        if (hold is not { } at)
            curtain.Start();
        else if (curtain.Hold(at))
        {
            // By the switch, which would take a library closed in another way for one the user closed. It ends what is held.
            views.Show(true);
            curtain.Hold(at);
        }
    }

    private void Fill(bool refused)
    {
        (state.Title, state.Cast, state.Elapsed) = ("Sample animation", "Role A: You, Role B: Sample One", 83);
        state.Movable = ["Role A: You", "Role B: Sample One", "Both"];
        state.Places = new PlaceState(true, true, true, true);
        (state.Status, state.StatusIsProblem) = (refused ? "Sample One left." : string.Empty, refused);
        state.SpeedProblem = refused ? "Your partner's Plappy is too old for this." : null;
        state.MoveProblem = refused ? "Moving yourself needs Simple Heels." : null;
    }

    private void FillSlappy(string scene)
    {
        var slappy = state.Slappy;
        (slappy.Available, slappy.DpsOn) = (scene != "slappy-old", scene != "slappy-off");
        slappy.Problem = scene == "problem" ? "Leave GPose first. The animation goes on outside it." : null;
        slappy.Refused = scene == "problem" ? "Sample One doesn't allow that." : null;
        slappy.People = [.. People.Take(scene == "slappy-three" ? 3 : 2).Select((name, i) => new PanelPerson(i, name, i == 0))];
        slappy.Running = running;
        rests = 0;
        running.Clear();
        if (scene is not ("slappy-old" or "slappy-off"))
            running.Add(new PanelDps(0, 1, 0, true));
        if (scene == "slappy-three")
            running.Add(new PanelDps(1, 2, 2, false));
    }

    /// <summary>Slappy's part, as the real one would answer.</summary>
    private void ActSlappy(in PlayingActions did)
    {
        if (did.Dps is var (giver, receiver, spot))
        {
            var dps = new PanelDps(giver, receiver, spot, giver == 0 || receiver == 0);
            if (!running.Remove(dps))
                running.Add(dps);
        }
        state.BySlappy = state.SpeedProblem == null && state.Slappy.Available && running.Exists(dps => dps.Mine);
        state.MinSpeed = state.BySlappy ? 0 : Director.MinSpeed;
        // Sample both looks without pressing a real heart or changing anyone's stats.
        if (did.Heart?.Button is 0 or 1)
            Panel.View.Drops.Receive(0, true, did.Heart.Value.Button == 0 ? (1, 0) : (0, 1));
        else if (did.Heart?.Button == 2)
            Panel.View.Drops.Clear();
        rests = did.Heart?.Button == 0 ? 15 : Math.Max(0, rests - ImGui.GetIO().DeltaTime);
        state.Slappy.Hearts = running.Count == 0 ? 0 : rests > 0 ? 14 : 15;
    }

    private void FillQueue(string scene)
    {
        var queue = state.Queue;
        queued.Clear();
        saved = [new(Guid.NewGuid(), "Sample evening", [new("a", 120, [0, 1]), new("b", 60, [1, 0])]), new(Guid.NewGuid(), "A sample playlist with a rather long name", [new("a", 30, [0, 1])])];
        opens = scene is "dock-entries" or "saved-playlists" ? 3 : 0;
        if (scene is "playlist" or "playlist-loop" or "playlist-folded" or "starting" or "dock-playlist" or "dock-entries" or "saved-playlists")
            queued.AddRange(
            [
                new("1", "Sample animation B", 120, 1, "me", People[0], true, true, false, null),
                new("2", "A sample animation with a rather long name", 90, 2, "one", People[1], false, true, false, null, "you"),
                new("3", "Sample animation C", 300, 3, "me", People[0], true, true, false, null),
            ]);
        state.Plays = scene is not ("dock-playlist" or "dock-entries" or "saved-playlists");
        queue.Starting = scene == "starting";
        queue.Playing = state.Plays && !queue.Starting;
        queue.SwitchIn = !queue.Playing || queued.Count == 0 ? null : scene == "playlist-loop" ? 0 : 83;
        queue.More = queued.Count > 0 && scene.StartsWith("playlist") ? ["+2 more from Sample One"] : [];
        queue.Notice = null;
        queue.NameProblem = name => NameProblem(name, default);
        if (queue.Starting)
            (state.Title, state.Cast, state.Elapsed, state.SpeedProblem) = ("Starting Sample animation B", string.Empty, null, "The animation hasn't started yet.");
        Requeue();
    }

    private string? NameProblem(string name, Guid self) => name.Trim().Length == 0 ? "Give the playlist a name."
        : saved.Exists(list => list.Id != self && string.Equals(list.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) ? "Another playlist has this name." : null;

    /// <summary>What the state tells of the made-up entries, after they changed.</summary>
    private void Requeue()
    {
        var queue = state.Queue;
        (queue.Items, queue.Head, queue.Mine) = ([.. queued], queued.FirstOrDefault(), queued.Count(item => item.Mine));
        if (queue.Head == null)
            queue.SwitchIn = null;
        queue.AtLoop = queue.SwitchIn is 0;
    }

    /// <summary>The playlist's part, but for a next one that starts.</summary>
    private void ActQueue(in QueueActions did)
    {
        var queue = state.Queue;
        var before = queued.Count;
        if (queue.SwitchIn is > 0 and var left)
            (queue.SwitchIn, queue.AtLoop) = (Math.Max(0, left - ImGui.GetIO().DeltaTime), left <= ImGui.GetIO().DeltaTime);
        if (did.Start)
            state.Plays = queue.Playing = true;
        if (did.Clear)
            queued.RemoveAll(item => item.Mine);
        if (did.Remove is { } gone)
            Remove(gone);
        if (did.Wait is var (id, seconds))
            Change(id, seconds);
        if (did.Move is var (moved, by))
            Move(moved, by);
        if (did.Save is { } name)
            saved.Add(new Playlist(Guid.NewGuid(), name.Trim(), []));
        if (did.Skip)
            queue.SwitchIn = 0;
        if (queued.Count != before || did.Wait != null || did.Move != null || did.Skip)
            Requeue();

        // By themselves: what a lambda needs would be made in every frame.
        void Remove(string entry) => queued.RemoveAll(item => item.Id == entry);

        void Change(string entry, int timer)
        {
            var at = queued.FindIndex(item => item.Id == entry);
            queued[at] = queued[at] with { Wait = timer };
        }

        void Move(string entry, int places)
        {
            var from = queued.FindIndex(item => item.Id == entry);
            for (var to = from + places; to >= 0 && to < queued.Count; to += places)
                if (queued[to].Mine)
                {
                    (queued[from], queued[to]) = (queued[to], queued[from]);
                    return;
                }
        }
    }

    /// <summary>The window of the scene when it was last drawn; empty before.</summary>
    public (Vector2 At, Vector2 Size) Place => Panel.IsOpen ? Panel.Place : place;

    private (Vector2 At, Vector2 Size) place;

    /// <summary>The role each row sits on.</summary>
    public int[] Seats => seats.ToArray();

    /// <summary>Begins again with so many roles, everyone on their own.</summary>
    public void Show(int roles) => seats = new RoleSeats(roles);

    /// <summary>A burst of hearts in the next frame.</summary>
    public void Burst() => burst = true;

    public override void PreOpenCheck() => views.Frame(Playing);

    protected override void DrawExtraOptions()
    {
        foreach (var scene in Scenes)
            if (ImGui.MenuItem(scene, string.Empty, scene == Scene))
                Show(scene);
        if (Scene != "transition")
            return;
        if (ImGui.Button("Play"))
            Play(null);
        var at = curtain.At;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        if (Ui.Slider("##at", ref at, 0, Curtain.Length, "0.00 s"))
            Play(at);
    }

    protected override void DrawContent()
    {
        var root = ImGuiP.GetCurrentWindow().RootWindow;
        place = (root.Pos, root.Size);
        if (Scene == "widgets")
        {
            if (ImGui.BeginChild("##widgets", new Vector2(500 * Theme.Current.Metrics.Scale, 0)))
                DrawWidgets();
            ImGui.EndChild();
            return;
        }
        var did = new PlayingActions();
        DrawPanes(ref did);
        curtain.Cover();
        Act(did);
    }

    /// <summary>As it is really done, on the made-up state.</summary>
    private void Act(in PlayingActions did)
    {
        if (did.Stop)
            Playing = false;
        did.Switch(views);
        state.Elapsed += ImGui.GetIO().DeltaTime * state.Speed;
        state.Speed = did.Speed ?? state.Speed;
        state.Who = did.Who ?? state.Who;
        state.Sensitivity = did.Sensitivity ?? state.Sensitivity;
        state.Handles ^= did.Handles;
        state.KeepPositions ^= did.KeepPositions;
        state.Facing += did.Turn;
        ActSlappy(did);
        ActQueue(did.Queue);
        Moved += new Vector4(new Vector3(did.Push, did.Lift) * ImGui.GetIO().DeltaTime, did.Turn);
    }

    /// <summary>
    /// Something in the place of the library's three panes, without an animation or a picture, but with the row that queues one, and the dock.
    /// </summary>
    private void DrawPanes(ref PlayingActions did)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail() - new Vector2(0, PlayingDock.Height + ImGui.GetStyle().ItemSpacing.Y);
        ImGui.Dummy(size);
        var (side, details, gap) = (170 * scale, 270 * scale, 6 * scale);
        var (panel, tile) = (ImGui.GetColorU32(palette.Panel), ImGui.GetColorU32(palette.Control));
        var rounding = Theme.Current.Metrics.ChildRounding;
        draw.AddRectFilled(min, min + size with { X = side }, panel, rounding);
        for (var i = 0; i < 5; i++)
            draw.AddRectFilled(min + new Vector2(8, 10 + i * 24) * scale, min + new Vector2(120 - i * 12, 22 + i * 24) * scale, tile, rounding);
        var middle = min + new Vector2(side + gap, 0);
        var wide = size.X - side - details - 2 * gap;
        draw.AddRectFilled(middle, middle + new Vector2(wide, size.Y), panel, rounding);
        var edge = 120 * scale;
        for (var y = 8 * scale; y + edge < size.Y; y += edge + 8 * scale)
            for (var x = 8 * scale; x + edge < wide; x += edge + 8 * scale)
                draw.AddRectFilled(middle + new Vector2(x, y), middle + new Vector2(x + edge, y + edge), tile, rounding);
        draw.AddRectFilled(min + new Vector2(size.X - details, 0), min + size, panel, rounding);
        draw.AddText(min + new Vector2(size.X - details + 10 * scale, 10 * scale), ImGui.GetColorU32(palette.Muted), "Sample pane");
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(min + new Vector2(size.X - details + 8 * scale, 40 * scale));
        if (ImGui.BeginChild("##pane", new Vector2(details - 16 * scale, 120 * scale), false, ImGuiWindowFlags.NoBackground))
        {
            BigButton.Draw("##shared", "Play with partner", FontAwesomeIcon.UserFriends, true, -1);
            if (QueueRow.Draw(ref wait, true, "Adds a sample to the playlist.", hearts))
            {
                queued.Add(new QueueItem($"{Environment.TickCount64}", "Sample animation D", wait, 9, "me", People[0], true, true, false, null));
                Requeue();
            }
            hearts.Draw(ImGui.GetWindowDrawList(), ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize());
        }
        ImGui.EndChild();
        ImGui.SetCursorScreenPos(min + new Vector2(side + gap, 0) + new Vector2(8 * scale));
        DrawPlaylists();
        ImGui.SetCursorScreenPos(after);
        dock.Draw(state, ref did);
    }

    /// <summary>The saved ones' popup, which opens with its scene, and the entries' in the dock.</summary>
    private void DrawPlaylists()
    {
        if (opens > 0 && --opens == 0)
            if (Scene == "saved-playlists")
                ImGui.OpenPopup("##playlists");
            else
                dock.Open();
        if (!ImGui.IsPopupOpen("##playlists"))
            return;
        ImGui.SetNextWindowPos(ImGui.GetCursorScreenPos(), ImGuiCond.Appearing);
        var did = new PlaylistActions();
        playlists.Draw("##playlists", saved, state.Queue.Mine, null, NameProblem, ref did);
        if (did.Queue != null)
            state.Queue.Notice = ("1 of 2 couldn't be queued: not in your library any more.", true);
        if (did.Rename is var (id, name))
            Rename(id, name);
        if (did.Delete is { } gone)
            Delete(gone);
        if (did.Save is { } added)
            saved.Add(new Playlist(Guid.NewGuid(), added.Trim(), []));

        void Rename(Guid which, string to) => saved = saved.ConvertAll(list => list.Id == which ? list with { Name = to.Trim() } : list);

        void Delete(Guid which) => saved = saved.FindAll(list => list.Id != which);
    }

    private void DrawWidgets()
    {
        var scale = Theme.Current.Metrics.Scale;
        var draw = ImGui.GetWindowDrawList();
        var count = seats.Count - Fewest;
        ImGui.SetNextItemWidth(-1);
        if (Ui.Combo("##count", ref count, Counts))
            Show(count + Fewest);
        ImGui.Spacing();
        DrawRoles();

        BigButton.Draw("on", "Play with partners", FontAwesomeIcon.UserFriends, true, -1);
        BigButton.Draw("off", "Play here", FontAwesomeIcon.Play, false, -1);

        Card.Begin("card", "Sample card", FontAwesomeIcon.Heart);
        try
        {
            ImGui.TextWrapped("A card is as high as what is in it, and wrapped text ends at its padding.");
            Ui.Muted("Sample One plays Role A");
        }
        finally
        {
            Card.End();
        }
        ImGui.Spacing();

        if (Ui.IconTextButton(FontAwesomeIcon.Heart, "Burst"))
            Burst();
        ImGui.SameLine();
        Ui.ToggleButton("Drift", ref drift);
        ImGui.Spacing();
        DrawSamples(draw, scale);

        var (min, size) = (ImGui.GetWindowPos(), ImGui.GetWindowSize());
        if (burst)
            hearts.Burst(min + size / 2, 40);
        burst = false;
        if (drift)
            hearts.Drift(min, min + size, 5, 60);
        hearts.Draw(draw, min, min + size);
    }

    private void DrawRoles()
    {
        var widest = 0f;
        for (var role = 0; role < seats.Count; role++)
            widest = Math.Max(widest, ImGui.CalcTextSize(Roles[role]).X);
        var room = RoleSliders.NameRoom(widest);
        for (var row = 0; row < seats.Count; row++)
        {
            ImGui.PushID(row);
            ImGui.SetNextItemWidth(-room);
            Ui.Combo("##who", ref who[row], People);
            RoleSliders.Name(Roles[seats[row]], LibraryWindow.RoleColours[seats[row]], room);
            if (RoleSliders.Draw("##role", seats, row, LibraryWindow.RoleColours, who[row] == 0, out var to))
                seats.Move(row, to);
            Ui.Muted(Emotes[seats[row]]);
            ImGui.Spacing();
            ImGui.PopID();
        }
    }

    /// <summary>Gradient text, a glowing heart that beats, and a glow round a rectangle and a circle.</summary>
    private static void DrawSamples(ImDrawListPtr draw, float scale)
    {
        const string text = "Gradient text";
        using (Fonts.Heading())
        {
            Paint.GradientText(draw, ImGui.GetCursorScreenPos(), text, Paint.Pink, Paint.Violet);
            ImGui.Dummy(ImGui.CalcTextSize(text));
        }
        var at = ImGui.GetCursorScreenPos();
        var height = 76 * scale;
        ImGui.Dummy(new Vector2(1, height));
        var y = at.Y + height / 2;

        var heart = new Vector2(at.X + 44 * scale, y);
        var beat = Motion.Beat(ImGui.GetID("heart"), 1.1f);
        Hearts.Glow(draw, heart, 40 * scale, Paint.Fade(Paint.Pink, .5f + .3f * beat));
        Hearts.Draw(draw, heart, (40 + 6 * beat) * scale, Paint.Pink);

        var (min, max) = (new Vector2(at.X + 116 * scale, y - 18 * scale), new Vector2(at.X + 216 * scale, y + 18 * scale));
        Paint.Glow(draw, min, max, Paint.Fade(Paint.Violet, .5f), 10 * scale, 14 * scale);
        Paint.GradientRect(draw, min, max, Paint.Pink, Paint.Violet, 10 * scale);

        var circle = new Vector2(at.X + 266 * scale, y);
        Paint.Glow(draw, circle, 16 * scale, Paint.Fade(Paint.Pink, .5f), 14 * scale);
        Paint.GradientCircle(draw, circle, 16 * scale, Paint.Pink, Paint.Violet);
    }
}
