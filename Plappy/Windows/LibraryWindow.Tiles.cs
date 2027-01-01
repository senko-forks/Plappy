using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;
using Plappy.Game;
using Plappy.Library;
using Plappy.Sync;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>The tiles: a picture or a moving wireframe, the name, a star, and a menu on right-click.</summary>
internal sealed partial class LibraryWindow
{
    // One colour a role, in the wireframes and beside the roles.
    internal static readonly Vector4[] RoleColours =
        [new(.98f, .55f, .66f, 1), new(.48f, .74f, .99f, 1), new(.62f, .87f, .55f, 1), new(.98f, .80f, .45f, 1), new(.78f, .62f, .98f, 1), new(.50f, .88f, .84f, 1)];

    private void DrawGrid()
    {
        var scale = Theme.Current.Metrics.Scale;
        // Room for the glow, between the tiles and round them all. On whole pixels, like the tiles: the fade ends exactly where the picture does.
        var gap = MathF.Round(9 * scale);
        var room = MathF.Round(5 * scale);
        using var _ = Style.Override().Var(ImGuiStyleVar.ItemSpacing, new Vector2(gap));
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + room);
        ImGui.Indent(room);
        // What the wider gaps take, so as many fit beside each other as without them.
        var wanted = (config.Tile - 6) * scale;
        var width = ImGui.GetContentRegionAvail().X - room;
        var columns = Math.Max(1, (int)((width + gap) / (wanted + gap)));
        var side = MathF.Floor((width - gap * (columns - 1)) / columns);
        var size = new Vector2(side, side + MathF.Round(ImGui.GetTextLineHeight() * 2 + 4 * scale));
        // Ctrl and the wheel size the tiles, as in the pose library.
        if (ImGui.IsWindowHovered() && ImGui.GetIO().KeyCtrl && ImGui.GetIO().MouseWheel != 0)
        {
            config.Tile = Math.Clamp(config.Tile + ImGui.GetIO().MouseWheel * 15, Configuration.MinTile, Configuration.MaxTile);
            saveConfig();
        }
        var rows = (shown.Count + columns - 1) / columns;
        var step = size.Y + ImGui.GetStyle().ItemSpacing.Y;
        var first = Math.Max(0, (int)(ImGui.GetScrollY() / step));
        var last = Math.Min(rows, first + (int)(ImGui.GetWindowHeight() / step) + 2);
        // Only the rows on screen are drawn, so only their previews are made.
        if (first > 0)
            ImGui.Dummy(new Vector2(1, first * step - ImGui.GetStyle().ItemSpacing.Y));
        for (var row = first; row < last; row++)
            for (var column = 0; column < columns && row * columns + column < shown.Count; column++)
            {
                if (column > 0)
                    ImGui.SameLine();
                DrawTile(row * columns + column, size, side);
            }
        if (last < rows)
            ImGui.Dummy(new Vector2(1, (rows - last) * step - ImGui.GetStyle().ItemSpacing.Y));
        ImGui.Unindent(room);
    }

    private void DrawTile(int index, Vector2 size, float side)
    {
        var animation = shown[index];
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        ImGui.PushID(animation.Id);
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##tile", size);
        var item = ImGuiP.GetItemID();
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var mine = library.Note(animation.Id);
        var selected = picked == animation.Id;
        var plays = director.PlayingId == animation.Id;
        var lit = Motion.Lit(Motion.Id(item, 1), hovered, .06f);
        var on = Motion.Lit(Motion.Id(item, 2), selected, .06f);

        // It rises a little under the mouse; what the mouse is on stays where it is.
        var top = new Vector2(MathF.Round(min.X), MathF.Round(min.Y - 3 * scale * lit));
        Tile.Back(draw, top, top + size, lit, on);
        if (DrawPreview(animation, top, side, hovered, ImDrawFlags.RoundCornersTop))
            Tile.Fade(draw, top, side);
        var line = ImGui.GetTextLineHeight();
        var text = new Vector2(MathF.Round(top.X + 9 * scale), MathF.Round(top.Y + size.Y - 2 * line - 7 * scale));
        var wide = Math.Max(1, side - 18 * scale);
        Paint.CutText(draw, text, wide, animation.Name, palette.Text, palette.Text);
        Paint.CutText(draw, text + new Vector2(0, line), wide - (plays ? 20 * scale : 0), shownKeys[index] ??= Keys(animation), palette.Muted, palette.Muted);
        Tile.Frame(draw, top, top + size, lit, on);

        // The star answers clicks itself, so it doesn't also pick the tile.
        var badge = ImGui.GetFrameHeight();
        var pad = 4 * scale;
        var starMin = min + new Vector2(size.X - badge - pad, pad);
        var overStar = hovered && ImGui.IsMouseHoveringRect(starMin, starMin + new Vector2(badge));
        var middle = top + new Vector2(pad + badge / 2);
        if (hovered || mine?.Favourite == true)
            Tile.Badge(draw, FontAwesomeIcon.Star, middle with { X = starMin.X + badge / 2 }, mine?.Favourite == true ? palette.Warning : palette.Text with { W = overStar ? 1 : .6f });
        if (animation.Roles.Count < 2)
            Tile.Badge(draw, FontAwesomeIcon.UserPlus, middle, palette.Warning);
        if (plays)
        {
            var beat = Motion.Beat(Motion.Id(item, 3), 1.1f);
            var heart = new Vector2(top.X + side - 17 * scale, text.Y + 1.5f * line);
            Hearts.Glow(draw, heart, (17 + 5 * beat) * scale, Paint.Fade(Paint.Pink, .45f + .35f * beat));
            Hearts.Draw(draw, heart, (13 + 3.5f * beat) * scale, Paint.Mix(Paint.Pink, Vector4.One, .12f + .2f * beat));
        }

        if (clicked && overStar)
            ToggleFavourite(animation.Id);
        else if (clicked)
            Pick(selected ? null : animation);
        if (hovered && !overStar)
            ImGui.SetTooltip(animation.Roles.Count < 2 && animation.Paired ? $"{animation.Name}\nOnly one side was found. Add the partner's under Edit." : animation.Name);
        if (ImGui.BeginPopupContextItem("##tile-menu"))
        {
            using (Style.Override().Var(ImGuiStyleVar.ItemSpacing, Theme.Current.Metrics.ItemSpacing))
                DrawMenu(animation, mine);
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    // By itself: what its functions take along would be made anew for every tile in every frame.
    private void ToggleFavourite(string id) => Save(() => library.Edit(id, note => note.Favourite = !note.Favourite));

    private static string Keys(PairAnimation animation) => string.Join(" + ", animation.Roles.Select(role => AnimPaths.Label(role.Key)).Distinct());

    private void DrawMenu(PairAnimation animation, AnimationNote? mine)
    {
        if (ImGui.MenuItem(mine?.Favourite == true ? "Remove from favorites" : "Add to favorites"))
            ToggleFavourite(animation.Id);
        if (ImGui.BeginMenu("Categories", library.Categories.Count > 0))
        {
            foreach (var each in library.Categories)
            {
                var on = mine?.Categories.Contains(each.Id) == true;
                if (ImGui.MenuItem($"{each.Name}##{each.Id}", string.Empty, on))
                    Save(() => library.Edit(animation.Id, note =>
                    {
                        if (!note.Categories.Remove(each.Id))
                            note.Categories.Add(each.Id);
                    }));
            }
            ImGui.EndMenu();
        }
        ImGui.Separator();
        DrawPictureMenu(animation, mine);
        ImGui.Separator();
        if (ImGui.MenuItem(mine?.Hidden == true ? "Show again" : "Hide"))
            Save(() => library.Edit(animation.Id, note => note.Hidden = !note.Hidden));
    }

    private void DrawPictureMenu(PairAnimation animation, AnimationNote? mine)
    {
        if (ImGui.MenuItem("Use a picture file"))
            dialogs.OpenFileDialog("Pick a preview picture", "Pictures{.png,.jpg,.jpeg}", (ok, file) =>
            {
                if (!ok)
                    return;
                var (name, problem) = pictures.Import(file);
                note = problem ?? string.Empty;
                if (name != null)
                    library.SetPicture(animation.Id, name, pictures.Delete);
            });
        if (ImGui.MenuItem("Take a picture in GPose", string.Empty, false, inGPose() && !job.Running && !director.Active && animation.Roles.Count > 1))
            note = job.Start([animation.Id]) ?? string.Empty;
        if (mine?.Picture != null && ImGui.MenuItem("Back to the wireframe"))
            library.SetPicture(animation.Id, null, pictures.Delete);
    }

    /// <summary>The user's picture, else the animation's wireframe, else a stand-in. Whether it is a picture.</summary>
    private bool DrawPreview(PairAnimation animation, Vector2 at, float side, bool move, ImDrawFlags corners)
    {
        var draw = ImGui.GetWindowDrawList();
        if (library.Note(animation.Id)?.Picture is { } name)
        {
            if (pictures.Get(name) is not { } wrap)
            {
                Tile.Backdrop(draw, at, side, corners);
                Tile.StandIn(draw, at, side, FontAwesomeIcon.Image);
                return false;
            }
            var picture = new Vector2(wrap.Width, wrap.Height) * (side / Math.Max(wrap.Width, wrap.Height));
            var corner = at + (new Vector2(side) - picture) / 2;
            // One that isn't quite square still reaches the card's corners.
            var fills = Math.Abs(wrap.Width - wrap.Height) < .15f * Math.Max(wrap.Width, wrap.Height);
            if (!fills)
                Tile.Backdrop(draw, at, side, corners);
            draw.AddImageRounded(wrap.Handle, corner, corner + picture, Vector2.Zero, Vector2.One, uint.MaxValue, fills ? Tile.Rounding : 0, corners);
            return true;
        }
        Tile.Backdrop(draw, at, side, corners);
        if (wires.Get(animation) is not { } wire)
            Tile.StandIn(draw, at, side, FontAwesomeIcon.HourglassHalf);
        else if (wire.Problem.Length > 0)
            Tile.StandIn(draw, at, side, FontAwesomeIcon.QuestionCircle);
        else
            DrawWire(wire, at, side, move || config.MoveWires ? (float)ImGui.GetTime() : Longest(wire) * .35f);
        return false;
    }

    private static float Longest(Wire wire)
    {
        var longest = 0f;
        for (var i = 0; i < wire.Actors.Count; i++)
            longest = Math.Max(longest, wire.Actors[i].Clip.Duration);
        return longest;
    }

    private static void DrawWire(Wire wire, Vector2 at, float side, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        var thick = Math.Max(1.5f, side / 70);
        for (var i = 0; i < wire.Actors.Count; i++)
        {
            var actor = wire.Actors[i];
            var colour = ImGui.GetColorU32(RoleColours[i % RoleColours.Length]);
            foreach (var (from, to) in WireClip.Lines)
                draw.AddLine(at + WireView.Point(actor, from, time, WireMaker.Yaw, wire.Fit) * side, at + WireView.Point(actor, to, time, WireMaker.Yaw, wire.Fit) * side, colour, thick);
            var head = WireView.Point(actor, WireClip.Head, time, WireMaker.Yaw, wire.Fit) * side;
            draw.AddCircleFilled(at + head - new Vector2(0, .05f / wire.Fit.Side * side), .1f / wire.Fit.Side * side, colour);
        }
    }
}
