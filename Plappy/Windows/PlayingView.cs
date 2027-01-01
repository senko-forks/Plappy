using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>
/// What is in the panel that is there while an animation plays, small enough to stay open next to the game. A line with what plays, the speed,
/// and chips that open the rest below. It knows nothing of the game: a <see cref="PlayingState"/> goes in, <see cref="PlayingActions"/> come out.
/// </summary>
internal sealed class PlayingView
{
    // At 100 %: how far the lines come up as the view appears, and the pad's height.
    private const float Rise = 14, Pad = 88;
    // How many seconds into an animation what its start had to say gives way to the playlist's next.
    private const double News = 12;
    private const int Move = 0, Slappy = 1, Playlist = 2;
    private const string Paced = $"Slappy & Grabby sets the pace right now.\n{SpeedSlider.Animation}";

    private static readonly (string Name, FontAwesomeIcon Icon)[] Sections = [("Move", FontAwesomeIcon.ArrowsAlt), ("Slappy", FontAwesomeIcon.Heart), ("Playlist", FontAwesomeIcon.List)];

    private readonly HeartParticles drift = new(), pops = new();
    private readonly SpeedSlider speed = new("##speed", SpeedSlider.Animation);
    private readonly SlappySection slappy = new();
    private readonly QueueSection queue = new();
    // The chips' names, the playlist's with the number of entries.
    private readonly string[] names = [.. Sections.Select(section => section.Name)];
    private int counted;
    private int clock = -1;
    private string clockText = string.Empty, tip = string.Empty;
    private (string? Title, string? Cast) tipFor;
    // How far below its place the line that is being drawn is.
    private float below;
    // Whether the header has a line for the playlist.
    private bool told;

    /// <summary>Which sections are open: moving, Slappy's, and the playlist.</summary>
    public bool[] Open { get; } = new bool[Sections.Length];

    /// <summary>Whether Slappy's section is open, and its state has to be filled in.</summary>
    public bool ShowsSlappy => Open[Slappy];

    public PanelDrops Drops { get; } = new();

    /// <summary>In all of the window. The cursor is below the last line afterwards, however high the window is.</summary>
    public void Draw(PlayingState state, ref PlayingActions did, Curtain curtain)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var draw = ImGui.GetWindowDrawList();
        var (min, max) = (ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize());
        // Over the padding too, inside the border.
        draw.PushClipRect(min + Vector2.One, max - Vector2.One, false);
        Paint.GradientRect(draw, min, max, Paint.Fade(Paint.Violet, .10f), Paint.Fade(Paint.Pink, .07f), ImGui.GetStyle().WindowRounding, down: true);
        // About three at a time, faint and behind everything.
        drift.Drift(min, max, 3 * 20 * scale / Math.Max(1, max.Y - min.Y), 20, .18f);
        drift.Draw(draw, min, max);
        draw.PopClipRect();

        Begin(0, curtain);
        DrawHeader(state, ref did);
        End();
        Begin(1, curtain);
        DrawSpeed(state, ref did);
        End();
        Begin(2, curtain);
        // Slappy's opens and closes a frame after the click: what it shows is only filled in while it is open.
        var asked = ShowsSlappy;
        DrawChips(state.Queue.Items.Count);
        for (var i = 0; i < Sections.Length; i++)
        {
            if (!(i == Slappy ? asked : Open[i]))
                continue;
            var at = ImGui.GetCursorScreenPos();
            Paint.GradientRect(draw, at, at + new Vector2(ImGui.GetContentRegionAvail().X, Math.Max(1, scale)), Paint.Fade(Paint.Pink, .35f), Paint.Fade(Paint.Violet, .35f), 0);
            ImGui.Dummy(new Vector2(1, 1));
            ImGui.PushID(i);
            if (i == Move)
                DrawMove(state, ref did);
            else if (i == Playlist)
                queue.Draw(state.Queue, ref did, true, !told);
            else
                slappy.Draw(state.Slappy, ref did, pops, state.Elapsed == null);
            ImGui.PopID();
        }
        End();
        // The way the lines come up mustn't bring a scrollbar.
        ImGuiP.GetCurrentWindow().DC.CursorMaxPos.Y = ImGui.GetCursorScreenPos().Y - ImGui.GetStyle().ItemSpacing.Y;
        pops.Draw(draw, min, max);
        DropPaint.Draw(draw, Drops, min, max, scale);
    }

    private void Begin(int line, Curtain curtain)
    {
        var entered = curtain.Entered(line);
        below = MathF.Round((1 - entered) * Rise * Theme.Current.Metrics.Scale);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + below);
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * Math.Max(.001f, entered));
    }

    private void End()
    {
        ImGui.PopStyleVar();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - below);
    }

    private void DrawHeader(PlayingState state, ref PlayingActions did)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var draw = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var end = start.X + ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        var y = start.Y + height / 2;

        var beat = Motion.Beat(ImGui.GetID("beat"), 1.1f * state.Speed);
        var centre = new Vector2(start.X + 11 * scale, y);
        Hearts.Glow(draw, centre, 18 * scale, Paint.Fade(Paint.Pink, .3f + .3f * beat));
        Hearts.Draw(draw, centre, (18 + 3 * beat) * scale, Paint.Mix(Paint.Pink, Vector4.One, .12f * beat));

        var close = new Vector2(MathF.Round(16 * scale), height);
        ImGui.SetCursorScreenPos(new Vector2(end - close.X, start.Y));
        if (ImGui.InvisibleButton("##hide", close))
            did.Hide = true;
        var cross = new Vector2(MathF.Round(end - close.X / 2) + .5f, MathF.Round(y) + .5f);
        var (arm, ink) = (3.5f * scale, ImGui.GetColorU32(ImGui.IsItemHovered() ? palette.Text : palette.Hint));
        draw.AddLine(cross - new Vector2(arm), cross + new Vector2(arm), ink, 1.5f * scale);
        draw.AddLine(cross + new Vector2(-arm, arm), cross + new Vector2(arm, -arm), ink, 1.5f * scale);
        Ui.Tooltip("Hides this; the animation goes on. /plappy shows it again.");

        var button = new Vector2(MathF.Round(28 * scale), height);
        var x = end - close.X - 2 * scale - button.X;
        ImGui.SetCursorScreenPos(new Vector2(x, start.Y));
        if (Chip.Draw("##stop", string.Empty, true, size: button, from: Paint.Rose, to: Paint.DeepRose, icon: FontAwesomeIcon.Stop))
            did.Stop = true;
        Ui.Tooltip("Stop");
        x -= button.X + 4 * scale;
        ImGui.SetCursorScreenPos(new Vector2(x, start.Y));
        if (Chip.Draw("##library", string.Empty, false, size: button, icon: FontAwesomeIcon.List))
            did.Library = true;
        Ui.Tooltip("To the library. The animation goes on.");
        if (state.Elapsed is { } elapsed)
        {
            var text = Clock(elapsed);
            x -= ImGui.CalcTextSize(text).X + 8 * scale;
            draw.AddText(new Vector2(MathF.Round(x), MathF.Round(y - ImGui.GetTextLineHeight() / 2)), ImGui.GetColorU32(palette.Muted), text);
        }

        var left = start.X + 26 * scale;
        var room = Math.Max(1, x - 8 * scale - left);
        using (Fonts.Title())
            Paint.CutText(draw, new Vector2(left, MathF.Round(y - ImGui.GetTextLineHeight() / 2)), room, state.Title, Paint.Mix(Paint.Pink, Vector4.One, .15f), Paint.Mix(Paint.Violet, Vector4.One, .15f));
        ImGui.SetCursorScreenPos(start with { X = left });
        ImGui.Dummy(new Vector2(room, height));
        if (tipFor != (state.Title, state.Cast))
            (tipFor, tip) = ((state.Title, state.Cast), state.Cast.Length > 0 ? $"{state.Title}\n{state.Cast}" : state.Title);
        Ui.Tooltip(tip);

        ImGui.SetCursorScreenPos(start with { Y = start.Y + height + ImGui.GetStyle().ItemSpacing.Y });
        DrawSecondLine(state, end);
    }

    /// <summary>What is worth knowing now, if anything: a problem, news of the playlist's, how the start goes, or what is next.</summary>
    private void DrawSecondLine(PlayingState state, float end)
    {
        var palette = Theme.Current.Palette;
        // It isn't taken away by a click on what is below it: not as the playlist's section opens or closes, nor as the last entry is taken out.
        told = state.Queue.Items.Count > 0 || told && (Open[Playlist] ||
            ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByPopup | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem));
        var status = state.Status.Length > 0;
        if (status && state.StatusIsProblem)
        {
            Wrapped(state.Status, palette.Warning);
            return;
        }
        var line = state.Status;
        if (state.Queue.Notice is var (text, problem))
        {
            if (problem || !told)
            {
                Wrapped(text, problem ? palette.Warning : palette.Muted);
                return;
            }
            // What a click on Save says, for one, only takes the place of the line.
            line = text;
        }
        var next = told && state.Queue.Notice == null && !(status && state.Elapsed is not >= News);
        if (line.Length == 0 && !next)
            return;
        var at = ImGui.GetCursorScreenPos();
        var cut = next ? QueueSection.DrawNext(state.Queue, at, end - at.X) : Paint.CutText(ImGui.GetWindowDrawList(), at, end - at.X, line, palette.Muted, palette.Muted);
        ImGui.Dummy(new Vector2(end - at.X, ImGui.GetTextLineHeight()));
        if (cut)
            Ui.Tooltip(next ? state.Queue.Head!.Waiting ?? state.Queue.Head.Title : line);

        static void Wrapped(string line, Vector4 colour)
        {
            using var _ = Style.Override().Colour(ImGuiCol.Text, colour);
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(line);
            ImGui.PopTextWrapPos();
        }
    }

    private void DrawSpeed(PlayingState state, ref PlayingActions did)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var draw = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var available = ImGui.GetContentRegionAvail().X;
        var widest = ImGui.CalcTextSize("200 %").X;
        // A line for it would come and go as a DPS begins and ends, and take the slider away from the mouse.
        var paced = state is { BySlappy: false, PacedElsewhere: true, SpeedProblem: null };
        var note = state.BySlappy ? SpeedSlider.BySlappy : paced ? Paced : null;
        ImGui.SetNextItemWidth(available - widest - 14 * scale);
        did.Speed = speed.Draw(state.Speed, state.MinSpeed, state.MaxSpeed, state.SpeedProblem == null, state.SpeedProblem, note) ?? did.Speed;
        // From the right, so it stays there with fewer digits.
        var percent = FancySlider.Percent(speed.Shown(state.Speed));
        var (top, bottom) = (ImGui.GetItemRectMin().Y, ImGui.GetItemRectMax().Y);
        draw.AddText(new Vector2(MathF.Round(start.X + available - ImGui.CalcTextSize(percent).X), MathF.Round((top + bottom - ImGui.GetTextLineHeight()) / 2)),
            ImGui.GetColorU32(state.SpeedProblem != null ? palette.Disabled : paced ? palette.Muted : palette.Text), percent);
        if (note != null)
        {
            Hearts.Draw(draw, new Vector2(start.X + available - widest - 9 * scale, (top + bottom) / 2), 11 * scale, SlappySection.Pink);
            ImGui.SetCursorScreenPos(new Vector2(start.X + available - widest - 14 * scale, top));
            ImGui.Dummy(new Vector2(widest + 14 * scale, bottom - top));
            Ui.Tooltip(note);
        }
        // That it hasn't started yet is only in the slider's tooltip: a line for a moment at every start would have the panel jump.
        if (state.Elapsed == null)
            return;
        if (state.SpeedProblem is { } problem)
            Ui.HintWrapped(problem);
        else if (state.SpeedNote is { } limits)
            Ui.HintWrapped(limits);
    }

    private void DrawChips(int queued)
    {
        if (counted != queued)
            (counted, names[Playlist]) = (queued, queued > 0 ? $"{Sections[Playlist].Name} {queued}" : Sections[Playlist].Name);
        var gap = 6 * Theme.Current.Metrics.Scale;
        // Each as wide as its name needs, and the same part of what is left.
        var rest = ImGui.GetContentRegionAvail().X - gap * (Sections.Length - 1);
        for (var i = 0; i < Sections.Length; i++)
            rest -= Chip.Width(names[i], Sections[i].Icon);
        for (var i = 0; i < Sections.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine(0, gap);
            if (Chip.Draw(Sections[i].Name, names[i], Open[i], size: new Vector2(MathF.Floor(Chip.Width(names[i], Sections[i].Icon) + rest / Sections.Length), 0), icon: Sections[i].Icon))
                Open[i] = !Open[i];
        }
    }

    private static void DrawMove(PlayingState state, ref PlayingActions did)
    {
        if (Chip.Draw("##live-pose", "LivePose", state.LivePose))
            did.LivePose = true;
        Ui.Tooltip("Pose your own hands and feet with Simple Heels.");
        ImGui.SameLine();
        var canLock = state.MovementLockProblem == null;
        did.LockMovement = Chip.Draw("##lock-movement", "Lock movement", canLock && state.LockMovement, canLock, icon: FontAwesomeIcon.Lock);
        Ui.Tooltip(state.MovementLockProblem ?? "Block your character's movement during playback. You can still reposition with Plappy's Move controls.");
        if (state.MoveProblem is { } problem)
        {
            Ui.HintWrapped(problem);
            did.KeepPositions = DrawKeepPositions(state);
            return;
        }
        var scale = Theme.Current.Metrics.Scale;
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        for (var i = 0; state.Movable.Count > 1 && i < state.Movable.Count; i++)
        {
            var wide = Math.Min(Chip.Width(state.Movable[i]), ImGui.GetContentRegionAvail().X);
            if (i > 0 && ImGui.GetItemRectMax().X + 4 * scale + wide <= right)
                ImGui.SameLine(0, 4 * scale);
            ImGui.PushID(i);
            var why = state.PickProblems.ElementAtOrDefault(i);
            if (Chip.Draw("##who", state.Movable[i], i == state.Who, why == null, new Vector2(wide, 0)))
                did.Who = i;
            if (why != null)
                Ui.Tooltip(why);
            else if (ImGui.IsItemHovered())
                Ui.Tooltip(state.Movable[i] switch
                {
                    "Self" => "Moves only you.",
                    "Partners" => "Moves all your partners together. You stay in place.",
                    "All" => "Moves everyone together. Turn the group around you.",
                    "Both" or "Everyone" => "Moves everyone together.",
                    var name => $"Moves only {name[(name.LastIndexOf(": ", StringComparison.Ordinal) is >= 0 and var role ? role + 2 : 0)..]}.",
                });
            ImGui.PopID();
        }
        if (state.PickProblems.ElementAtOrDefault(state.Who) is { } unavailable)
        {
            Ui.HintWrapped(unavailable);
            did.KeepPositions = DrawKeepPositions(state);
            return;
        }

        var (pad, icon) = (MathF.Round(Pad * scale), MathF.Round(30 * scale));
        var at = ImGui.GetCursorScreenPos();
        DrawPad(pad, icon, state.Facing, ref did);

        // The narrow column can extend below the pad at larger font sizes.
        var personal = state.PickProblems.Length == 0 || state.Who == 0;
        var (count, between) = (personal ? PlaceButtons.Icons(state.Places) + 2 : 2, 3 * scale);
        var height = Math.Max(pad, count * ImGui.GetTextLineHeight() + between * (count - 1));
        var button = new Vector2(icon, Math.Min(icon, MathF.Floor((height - between * (count - 1)) / count)));
        ImGui.SetCursorScreenPos(new Vector2(right - icon, at.Y));
        // A partner's saved places belong to them. Only offer personal actions with Self picked.
        if (personal)
            did.Place = PlaceButtons.DrawIcons(state.Places, button, between);
        ImGui.SetCursorScreenPos(new Vector2(right - icon, at.Y + height - 2 * button.Y - between));
        if (Chip.Draw("##handles", string.Empty, state.Handles, size: button, icon: FontAwesomeIcon.Cube))
            did.Handles = true;
        Ui.Tooltip("Handles in the world: arrows and a ring on whoever is picked here, to drag with the mouse.");
        ImGui.SetCursorScreenPos(new Vector2(right - icon, at.Y + height - button.Y));
        did.KeepPositions = DrawKeepPositions(state, button);
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new Vector2(1, height));
        DrawSensitivity(state.Sensitivity, ref did);
    }

    private static bool DrawKeepPositions(PlayingState state, Vector2 size = default)
    {
        var label = size == default ? "Keep positions" : string.Empty;
        var clicked = Chip.Draw("##keepPositions", label, state.KeepPositions, state.Elapsed != null, size, icon: FontAwesomeIcon.Forward);
        Ui.Tooltip("Keep everyone's current position and facing when switching animations. Stays on until you turn it off.");
        return clicked;
    }

    public static void DrawPad(float pad, float icon, float facing, ref PlayingActions did)
    {
        var lever = MathF.Round(28 * Theme.Current.Metrics.Scale);
        var at = ImGui.GetCursorScreenPos();
        var gap = MathF.Floor((ImGui.GetContentRegionAvail().X - 2 * pad - lever - icon) / 3);
        did.Held = JogPad.Draw("##pad", pad, out did.Push);
        Tip("Drag to move across the ground as the camera sees it. Drag farther to move faster. Shift is slower.");
        ImGui.SetCursorScreenPos(at + new Vector2(pad + gap, 0));
        did.Held |= Lever.Draw("##lever", new Vector2(lever, pad), out did.Lift);
        Tip("Drag to lift or lower. Shift is slower.");
        ImGui.SetCursorScreenPos(at + new Vector2(pad + lever + 2 * gap, 0));
        did.Held |= Dial.Draw("##dial", pad, facing, out did.Turn);
        Tip("Drag round to turn. Up is away from the camera.");

        static void Tip(string text)
        {
            if (!ImGui.IsItemActive())
                Ui.Tooltip(text);
        }
    }

    /// <summary>Under the pad, the lever and the dial: how far they go.</summary>
    public static void DrawSensitivity(float value, ref PlayingActions did)
    {
        var start = ImGui.GetCursorScreenPos();
        var available = ImGui.GetContentRegionAvail().X;
        var widest = ImGui.CalcTextSize(FancySlider.Percent(Configuration.MaxMoveSensitivity)).X;
        ImGui.SetNextItemWidth(available - widest - 6 * Theme.Current.Metrics.Scale);
        if (FancySlider.Draw("##sensitivity", ref value, Configuration.MinMoveSensitivity, Configuration.MaxMoveSensitivity,
                small: true, reset: Configuration.DefaultMoveSensitivity))
            did.Sensitivity = value;
        // A right-click sets it too, and is never a release.
        did.SensitivitySet = ImGui.IsItemDeactivated() || did.Sensitivity != null && !ImGui.IsItemActive();
        if (!ImGui.IsItemActive())
            Ui.Tooltip("How far the pad, the lever and the dial move and turn. Right-click for 30 %.");
        var percent = FancySlider.Percent(value);
        var middle = (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) / 2;
        ImGui.GetWindowDrawList().AddText(new Vector2(MathF.Round(start.X + available - ImGui.CalcTextSize(percent).X), MathF.Round(middle - ImGui.GetTextLineHeight() / 2)),
            ImGui.GetColorU32(Theme.Current.Palette.Muted), percent);
    }

    /// <summary>Minutes and seconds, made anew once a second.</summary>
    private string Clock(double seconds)
    {
        var whole = (int)Math.Max(0, seconds);
        if (whole != clock)
            (clock, clockText) = (whole, $"{whole / 60}:{whole % 60:00}");
        return clockText;
    }
}
