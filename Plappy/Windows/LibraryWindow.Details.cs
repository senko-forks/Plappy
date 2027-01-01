using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;
using Plappy.Game;
using Plappy.Library;
using Plappy.Sync;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>The picked animation: who takes which role, the play buttons, and the editor for what the scan got wrong.</summary>
internal sealed partial class LibraryWindow
{
    private int myRole;
    private string?[] partners = [];
    // Which role each row of the role sliders sits on. Who plays what stays by role, above and in picks: a drag moves those along.
    private RoleSeats seats = new(0);
    private PairAnimation? edited;
    // A new animation, in the library only once it is saved.
    private PairAnimation? draft;
    // Where each role of the edited one was before.
    private List<int> rolesFrom = [];
    private string modSearch = string.Empty;
    // By role, the emotes its mod has and the groups that choose its clip: both go through every path of the mod, which takes long in a big one.
    private readonly Dictionary<int, (ModData Of, List<string> Keys)> roleKeys = [];
    private readonly Dictionary<int, (ModData Of, string Key, List<ModGroup> Groups)> roleGroups = [];

    private void Pick(PairAnimation? animation)
    {
        picked = animation?.Id;
        edited = null;
        draft = null;
        note = string.Empty;
        myRole = 0;
        partners = new string?[animation?.Roles.Count ?? 0];
        seats = new RoleSeats(partners.Length);
        roleKeys.Clear();
        roleGroups.Clear();
    }

    private void StartNew()
    {
        Pick(null);
        rolesFrom = [-1, -1];
        edited = draft = new PairAnimation { Name = "New animation", Paired = true, Roles = [new AnimRole { Name = "Role 1" }, new AnimRole { Name = "Role 2" }] };
    }

    private void DrawDetails(PairAnimation animation)
    {
        if (edited != null)
            DrawEditor(animation);
        else
            DrawPlayer(animation);
    }

    private void DrawPlayer(PairAnimation animation)
    {
        var wide = ImGui.GetContentRegionAvail().X;
        var side = MathF.Floor(Math.Min(wide, 260 * Theme.Current.Metrics.Scale));
        var at = ImGui.GetCursorScreenPos() + new Vector2(MathF.Floor((wide - side) / 2), 0);
        DrawPreview(animation, at, side, true, ImDrawFlags.RoundCornersAll);
        Paint.GradientFrame(ImGui.GetWindowDrawList(), at, at + new Vector2(side), Paint.Fade(Paint.Pink, .55f), Paint.Fade(Paint.Violet, .55f), Tile.Rounding, 1.4f * Theme.Current.Metrics.Scale);
        ImGui.Dummy(new Vector2(side));
        using (Fonts.Title())
            ImGui.TextWrapped(animation.Name);
        if (animation.Author.Length > 0)
            Ui.Muted($"by {animation.Author}");
        ImGui.Spacing();

        if (animation.Roles.Count != partners.Length)
        {
            partners = new string?[animation.Roles.Count];
            seats.Resize(partners.Length);
        }
        myRole = Math.Clamp(myRole, 0, Math.Max(0, animation.Roles.Count - 1));
        // With one person who can take part there is nothing to choose, also when they come after the animation was picked.
        if (partners.Length == 2 && partners[1 - myRole] == null && slappy.Peers.Where(CanPlay).Take(2).ToList() is [var only])
            partners[1 - myRole] = only.Uid;
        CheckPicks(animation);
        PlayRequest request;
        DpsPlan? plan;
        using (Card.Open("Roles", FontAwesomeIcon.Heart))
        {
            if (!inGPose())
                DrawWith(animation);
            var widest = 0f;
            for (var i = 0; i < animation.Roles.Count; i++)
                widest = Math.Max(widest, ImGui.CalcTextSize(RoleName(animation.Roles[i], i)).X);
            var room = RoleSliders.NameRoom(widest);
            for (var row = 0; row < seats.Count; row++)
                DrawRow(animation, row, room);
            wires.Recheck(animation);
            // The rows may have changed who it is for. The plan is null for a moment, the first time an animation is looked at.
            request = Request(animation);
            plan = starter.Plan(animation, request);
            DrawFacing(animation);
            DrawDps(animation, plan);
            DrawSaved(animation);
            if (Casting)
                DrawPlaces(animation);
        }
        ImGui.Spacing();
        DrawPlayButtons(animation, request, plan);

        ImGui.Spacing();
        using var _ = Card.Open("More", FontAwesomeIcon.EllipsisH);
        if (Chip.Draw("Edit roles", "Edit roles", false, icon: FontAwesomeIcon.Pen))
            (edited, rolesFrom) = (animation.Clone(), [.. Enumerable.Range(0, animation.Roles.Count)]);
        ImGui.SameLine();
        if (Chip.Draw("Picture", "Picture", false, icon: FontAwesomeIcon.Image))
            ImGui.OpenPopup("##picture-menu");
        if (ImGui.BeginPopup("##picture-menu"))
        {
            DrawPictureMenu(animation, library.Note(animation.Id));
            ImGui.EndPopup();
        }
    }

    /// <summary>Outside GPose: whether you play it with people, or with partners only you see.</summary>
    private void DrawWith(PairAnimation animation)
    {
        if (Chip.Draw("With people", "With people", !onScreen, icon: FontAwesomeIcon.UserFriends))
            onScreen = false;
        Ui.Tooltip("Someone connected in Slappy & Grabby takes each other role. Everyone in it sees it.");
        ImGui.SameLine(0, 4 * Theme.Current.Metrics.Scale);
        if (Chip.Draw("On my screen", "On my screen", onScreen, icon: FontAwesomeIcon.UserPlus))
            onScreen = true;
        Ui.Tooltip("Plappy adds the partners, and only you see them. You play your role for real.");
        ImGui.Spacing();
        // The rows below go by it already.
        CheckPicks(animation);
    }

    /// <summary>One person: who they are, the slider that gives them their role, and the emote of that role.</summary>
    private void DrawRow(PairAnimation animation, int row, float room)
    {
        ImGui.PushID(row);
        var role = seats[row];
        ImGui.SetNextItemWidth(-room);
        if (Casting)
            DrawPick(role);
        else
            DrawPartner(role);
        RoleSliders.Name(RoleName(animation.Roles[role], role), RoleColours[role % RoleColours.Length], room);
        if (RoleSliders.Draw("##role", seats, row, RoleColours, Casting ? picks[role] is CastPick.You : role == myRole, out var to))
            Seat(row, to);
        role = seats[row];
        if (animation.Roles[role].Variants.Count > 1)
            DrawVariant(animation, role);
        else
            Ui.Muted(AnimPaths.Label(animation.Roles[role].Key));
        ImGui.Spacing();
        ImGui.PopID();
    }

    /// <summary>Gives a row another role. Those it passes move over, and everyone's pick goes with them.</summary>
    private void Seat(int row, int role)
    {
        var before = seats.ToArray();
        if (!seats.Move(row, role))
            return;
        myRole = seats[Array.IndexOf(before, myRole)];
        partners = seats.Carry(before, partners);
        // Only there with a cast.
        if (picks.Length > 0)
            picks = seats.Carry(before, picks);
    }

    // Keep the live partner picks together when switching back from the local cast.
    private void TakeMyRole(int role)
    {
        if (role == myRole)
            return;
        partners[myRole] = partners[role];
        partners[role] = null;
        myRole = role;
    }

    /// <summary>Out of GPose: who takes a role, you or someone connected in Slappy &amp; Grabby.</summary>
    private void DrawPartner(int index)
    {
        var partner = index == myRole ? null : slappy.Peers.FirstOrDefault(peer => peer.Uid == partners[index]);
        if (ImGui.BeginCombo("##who", index == myRole ? "You" : partner?.Name ?? "Pick a partner"))
        {
            if (ImGui.Selectable("You", index == myRole))
                TakeMyRole(index);
            // Slappy can be connected to everyone in a full room: whoever can take part comes first, then whoever is nearest to it.
            foreach (var peer in slappy.Peers.OrderBy(peer => CanPlay(peer) ? 0 : peer.Ready ? 1 : peer.Index >= 0 ? 2 : 3).ThenBy(peer => peer.Name, StringComparer.OrdinalIgnoreCase))
            {
                var (why, fix) = peer.Denied ? ("not allowed", "Animation Sync is set to Deny for them in Slappy & Grabby.")
                    : !peer.Ready ? ("no Plappy", $"They need Plappy, and Slappy & Grabby {SlappyLink.Needs} or newer.")
                    : peer.Index < 0 ? ("too far away", "Stand next to them.") : (null, null);
                using (Ui.Disabled(why != null || index == myRole))
                    if (ImGui.Selectable(why == null ? $"{peer.Name}##{peer.Uid}" : $"{peer.Name} ({why})##{peer.Uid}", partners[index] == peer.Uid))
                        partners[index] = peer.Uid;
                if (fix != null)
                    Ui.Tooltip(fix);
            }
            if (slappy.Peers.Count == 0)
                Ui.Hint(!slappy.Ready ? $"Playing with others needs Slappy & Grabby {SlappyLink.Needs} or newer."
                    : slappy.Self == null ? "Slappy & Grabby isn't connected." : "Nobody is connected in Slappy & Grabby.");
            ImGui.EndCombo();
        }
    }

    /// <summary>Which of the emotes a role can play on it takes.</summary>
    private void DrawVariant(PairAnimation animation, int index)
    {
        var role = animation.Roles[index];
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##variant", role.KeyByHand ? AnimPaths.Label(role.Key) : "Automatic"))
        {
            // Where nobody knows whose emotes they are, automatic would give everyone the same one.
            if (!animation.Roles.Where((_, i) => i != index).Any(other => other.Variants.SequenceEqual(role.Variants)) && ImGui.Selectable("Automatic", !role.KeyByHand))
                Set(role.Variants[0], false);
            foreach (var key in role.Variants)
                if (ImGui.Selectable($"{AnimPaths.Label(key)}##{key}", role.KeyByHand && key == role.Key))
                    Set(key, true);
            ImGui.EndCombo();
        }
        Ui.Tooltip("The mod has this role on several emotes. Automatic takes the one that fits whoever plays it, else the one on in your collection.");

        void Set(string key, bool byHand)
        {
            var changed = animation.Clone();
            (changed.Roles[index].Key, changed.Roles[index].KeyByHand) = (key, byHand);
            Save(() => library.Keep(changed));
            wires.Forget(animation.Id);
        }
    }

    private static bool CanPlay(Peer? peer) => peer is { Denied: false, Ready: true, Index: >= 0 };

    private static string RoleName(AnimRole role, int index) => role.Name.Length > 0 ? role.Name : $"Role {index + 1}";

    /// <summary>What the big play button asks for: with a cast everyone who is picked, else you with those picked for the other roles.</summary>
    private PlayRequest Request(PairAnimation animation) => new(animation.Id, myRole, partners, Casting ? picks : null) { World = Casting && !inGPose() };

    /// <summary>The same for you alone.</summary>
    private PlayRequest Alone(PairAnimation animation) => new(animation.Id, myRole, new string?[partners.Length], null);

    /// <summary>Who Plappy turned round, so nobody wonders why they face another way than the mod's own page shows.</summary>
    private void DrawFacing(PairAnimation animation)
    {
        if (wires.Get(animation) is not { } wire || wire.Turns.All(turn => turn == 0))
            return;
        ImGui.Spacing();
        foreach (var (role, turn) in wire.Turns.Index())
        {
            if (turn == 0)
                continue;
            var spacing = wire.Shift == default ? "" : $" and moved {wire.Shift.Length() * 100:0} cm";
            Notice.Draw(Paint.Violet, FontAwesomeIcon.Undo, $"Facing: {RoleName(animation.Roles[role], role)} is turned around{spacing}, automatic");
            Ui.Tooltip(wire.Shift == default ? "As the mod has it, they would face away from each other. Change it with Edit roles."
                : "The two upright poses overlap. Plappy lines them up horizontally. Choose As authored in Edit roles to keep the original positions.");
        }
    }

    /// <summary>The DPS that will start with the animation, so nobody plays one without knowing.</summary>
    private void DrawDps(PairAnimation animation, DpsPlan? plan)
    {
        if (plan == null)
            return;
        var links = plan.Links.Where(link => link.Fits(animation.Roles.Count)).ToList();
        if (links.Count == 0)
            return;
        ImGui.Spacing();
        foreach (var link in links)
        {
            Notice.Draw(Paint.Pink, FontAwesomeIcon.Heart, $"DPS: {RoleName(animation.Roles[link.Giver], link.Giver)} gives, {RoleName(animation.Roles[link.Receiver], link.Receiver)} receives ({DpsLink.Spots[link.Spot].ToLowerInvariant()}){(plan.Guessed ? ", automatic" : string.Empty)}");
            Ui.Tooltip("Starts and ends with the animation. Slappy & Grabby asks your partner by its own DPS permission. Change it with Edit roles." +
                (plan.Guessed ? "\n\nPlappy saw this in the animation. The settings turn this off." : string.Empty));
        }
        if (!slappy.DpsOn)
            Notice.Draw(Severity.Info, $"It plays without: DPS is off in Slappy & Grabby, or it is older than {SlappyLink.Needs}.");
    }

    /// <summary>That your role has a saved position, so nobody wonders why they are moved.</summary>
    private void DrawSaved(PairAnimation animation)
    {
        if (library.Note(animation.Id) is not { } kept || !kept.Offsets.ContainsKey(myRole) && !kept.Spots.ContainsKey(myRole))
            return;
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(kept.Poses.Any(p => p.Role == myRole && p.Placement != PosePlacement.Cast)
            ? "Position and pose saved" : "Your position is saved");
        Ui.Tooltip(kept.Offsets.ContainsKey(myRole)
            ? kept.Spots.ContainsKey(myRole) ? "For when you start it, and for when you join someone." : "For when you play it alone or start it."
            : "For when you join someone who starts it.");
        ImGui.SameLine();
        if (Ui.GhostIconButton("forget-position", FontAwesomeIcon.Trash, "Forget it"))
            Save(() => library.Edit(animation.Id, note => note.ForgetPersonalPlaces(myRole)));
    }

    private void DrawPlayButtons(PairAnimation animation, PlayRequest request, DpsPlan? plan)
    {
        var busy = job.Running;
        var complete = animation.Roles.Count > 0 && animation.Roles.All(role => role.Key.Length > 0 && role.Mod.Length > 0);
        // Both are null for a moment, while the clips are being read.
        var known = plan != null && wires.Placed(animation) != null;
        if (Casting)
        {
            var problem = CastPlan.Problem(picks);
            if (BigButton.Draw("##gpose", "Play here", FontAwesomeIcon.Play, complete && !busy && known && problem == null, -1))
                Began(starter.Play(request with { Picks = [.. picks] }));
            Ui.Tooltip(problem ?? (inGPose() ? "Plays on whoever is picked for each role. Partners Plappy adds stay until you remove them or leave GPose."
                : "Plays on you and partners only you see. Partners it adds leave when it ends."));
            DrawQueueRow(animation, request, complete && problem == null, problem ?? "Adds it for everyone who is picked, after what is queued.");
            DrawCast();
        }
        else
        {
            var chosen = animation.Roles.Select((_, i) => i == myRole ? null : slappy.Peers.FirstOrDefault(peer => peer.Uid == partners[i])).ToList();
            var together = animation.Roles.Count > 1 && chosen.Where((_, i) => i != myRole).All(CanQueue);
            var twice = together && chosen.OfType<Peer>().DistinctBy(peer => peer.Uid).Count() < chosen.Count - 1;
            var ready = complete && together && !twice && chosen.Where((_, i) => i != myRole).All(CanPlay);
            if (BigButton.Draw("##shared", animation.Roles.Count > 2 ? "Play with partners" : "Play with partner", FontAwesomeIcon.UserFriends, ready && !busy && known, -1))
                Began(starter.Play(request));
            if (!ready)
                Ui.Tooltip(!slappy.Ready ? $"Playing with others needs Slappy & Grabby {SlappyLink.Needs} or newer."
                    : animation.Roles.Count < 2 ? "Only one side was found. Add the partner's with Edit roles."
                    : twice ? "Everyone can take one role only."
                    : "Pick a partner for every role: someone connected in Slappy & Grabby who is near you and has Plappy.");
            if (Chip.Draw("Play only on me", "Play only on me", false, complete && !busy, new Vector2(ImGui.GetContentRegionAvail().X, 0), icon: FontAwesomeIcon.User))
                Began(starter.Play(Alone(animation)));
            // Someone who is only too far away can have come back by then.
            DrawQueueRow(animation, together ? request : Alone(animation), complete && !twice, twice ? "Everyone can take one role only." : together ? "Adds it for you and your partner, after what is queued."
                : "Adds it to play only on you, after what is queued. With a partner picked for every role it is added for all of you.");
        }
        if (!complete)
            Notice.Draw(Severity.Warning, "A role has no animation yet. Set it with Edit roles.");
    }

    // ---- Playlist ----

    private static bool CanQueue(Peer? peer) => peer is { Denied: false, Ready: true };

    /// <summary>Adds the animation to the playlist, also while another plays.</summary>
    private void DrawQueueRow(PairAnimation animation, PlayRequest request, bool enabled, string tip)
    {
        if (QueueRow.Draw(ref queueWait, enabled, tip, pops))
            note = queue.Add(request, animation.Name, queueWait) ?? string.Empty;
        if (enabled && queue.Without(request) is { Length: > 0 } left)
            Ui.HintWrapped($"From the playlist it plays without {left}. What plays now still ends for everyone.");
    }

    /// <summary>The role of each person in the order of the rows, you first: the order a saved playlist is loaded for.</summary>
    private int[] SeatsYouFirst() => [.. Enumerable.Range(0, seats.Count).Select(row => seats[row]).OrderBy(role => (Casting && picks.Length == seats.Count ? picks[role] is CastPick.You : role == myRole) ? 0 : 1)];

    /// <summary>Queues a saved playlist for whoever is picked now.</summary>
    private void Queue(Playlist list)
    {
        // Until then nobody knows which of its animations are gone.
        if (!mods.Settled)
        {
            note = mods.Problem ?? "Your mods are still being looked through.";
            return;
        }
        if (Casting)
        {
            // Without a picked animation nobody is picked either.
            note = queue.Load(list, [], picks.Length > 0 && picks.Length == seats.Count ? [.. SeatsYouFirst().Select(role => picks[role])] : [new CastPick.You()], !inGPose()) ?? string.Empty;
            return;
        }
        List<string> others = [.. SeatsYouFirst().Skip(1).Select(role => slappy.Peers.FirstOrDefault(peer => peer.Uid == partners[role])).Where(CanQueue).Select(peer => peer!.Uid)];
        // As in the details: with one person who can take part there is nothing to choose.
        if (others.Count == 0 && slappy.Peers.Where(CanPlay).Take(2).ToList() is [var only])
            others.Add(only.Uid);
        note = queue.Load(list, others, null) ?? string.Empty;
    }

    private void DrawPlaylists()
    {
        var did = new PlaylistActions();
        playlistsPopup.Draw("##playlists", playlists.All, queue.State.Taken, playlists.Problem, nameProblem, ref did);
        if (did.Queue is { } list)
        {
            Queue(list);
            queue.Take();
        }
        if (did.Rename is var (id, name))
            playlists.Rename(id, name);
        if (did.Delete is { } gone)
            playlists.Delete(gone);
        if (did.Save is { } saved)
            queue.Save(saved);
    }

    // ---- Editor ----

    private void DrawEditor(PairAnimation animation)
    {
        var edit = edited!;
        using (Card.Open("Edit", FontAwesomeIcon.Pen))
        {
            var name = edit.Name;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##name", ref name, 100))
                edit.Name = name;
            for (var i = 0; i < edit.Roles.Count; i++)
            {
                ImGui.PushID(i);
                if (!DrawRoleEditor(edit, i))
                {
                    rolesFrom.RemoveAt(i);
                    edit.RemoveRole(i--);
                    ImGui.PopID();
                    continue;
                }
                ImGui.PopID();
            }
            if (edit.Roles.Count < RoleGuess.MaxRoles && Chip.Draw("Add a role", "Add a role", false, icon: FontAwesomeIcon.UserPlus))
            {
                edit.Roles.Add(new AnimRole { Name = $"Role {edit.Roles.Count + 1}", Mod = edit.Roles.LastOrDefault()?.Mod ?? string.Empty });
                rolesFrom.Add(-1);
            }
        }
        ImGui.Spacing();
        if (edit.Roles.Count > 1)
            using (Card.Open("DPS", FontAwesomeIcon.Heart))
                DrawDpsEditor(animation, edit);
        ImGui.Spacing();
        if (Chip.Draw("Save##edit", "Save", true, edit.Name.Trim().Length > 0 && edit.Roles.Count > 0, icon: FontAwesomeIcon.Check))
        {
            Save(() =>
            {
                library.Keep(edit);
                library.Edit(edit.Id, note => note.MoveRoles(rolesFrom));
            });
            wires.Forget(edit.Id);
            Pick(library.Find(edit.Id));
            return;
        }
        ImGui.SameLine();
        if (Chip.Draw("Cancel", "Cancel", false))
        {
            if (draft != null)
                Pick(null);
            edited = null;
            return;
        }
        if (library.Note(animation.Id)?.Custom == null)
            return;
        ImGui.SameLine();
        var undo = LibraryStore.IsOwn(animation.Id) ? "Delete" : "Reset";
        if (!Chip.Draw(undo, undo, true, from: Paint.Rose, to: Paint.DeepRose))
            return;
        library.Reset(animation, pictures.Delete);
        wires.Forget(animation.Id);
        Pick(library.Find(animation.Id));
    }

    /// <summary>Whether Plappy picks the DPS that goes with it, or who gives and who receives.</summary>
    private void DrawDpsEditor(PairAnimation animation, PairAnimation edit)
    {
        var how = edit.DpsByHand ? 1 : 0;
        if (Ui.LabeledCombo("Picked", "##dps-how", ref how, ["Automatically", "By hand"], "Automatically, Plappy sees in the animation who gives, who receives and where. By hand with none added, no DPS starts."))
        {
            // By hand begins with what was picked, unless the roles aren't the same any more.
            var same = rolesFrom.Count == animation.Roles.Count && rolesFrom.Index().All(role => role.Item == role.Index);
            edit.Dps = how == 1 && same ? starter.Guess(animation, Request(animation)) ?? [] : [];
            edit.DpsByHand = how == 1;
        }
        if (!edit.DpsByHand)
        {
            if (!config.AutoDps)
                Notice.Draw(Severity.Info, "Picking it automatically is off in the settings, so none starts.");
            return;
        }
        var names = edit.Roles.Select(RoleName).ToArray();
        for (var i = 0; i < edit.Dps.Count; i++)
        {
            ImGui.PushID($"dps{i}");
            var (giver, receiver, spot) = edit.Dps[i];
            var (gave, received) = (giver, receiver);
            // Picking the other side's role swaps the two.
            if (Ui.LabeledCombo("Gives", "##giver", ref giver, names) && giver == receiver)
                receiver = gave;
            if (Ui.LabeledCombo("Receives", "##receiver", ref receiver, names) && receiver == giver)
                giver = received;
            Ui.LabeledCombo("Spot", "##spot", ref spot, DpsLink.Spots);
            edit.Dps[i] = new DpsLink(giver, receiver, spot);
            var removed = Chip.Draw("Remove", "Remove", false, icon: FontAwesomeIcon.Trash);
            ImGui.PopID();
            ImGui.Spacing();
            if (removed)
                edit.Dps.RemoveAt(i--);
        }
        if (edit.Dps.Count < DpsLink.Most && Chip.Draw("Add a DPS", "Add a DPS", false, icon: FontAwesomeIcon.Plus))
            edit.Dps.Add(new DpsLink(0, 1, 0));
        Ui.Tooltip("Slappy & Grabby's DPS starts and ends with this animation. It asks your partner by its own DPS permission.");
    }

    /// <summary>One role's fields; false when it was removed.</summary>
    private bool DrawRoleEditor(PairAnimation edit, int index)
    {
        var role = edit.Roles[index];
        Heading.Rule();
        var name = role.Name;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeightWithSpacing());
        if (ImGui.InputTextWithHint("##role", "Role name", ref name, 40))
            role.Name = name;
        ImGui.SameLine();
        if (Ui.GhostIconButton("remove", FontAwesomeIcon.Trash, "Remove this role"))
            return false;

        ImGui.SetNextItemWidth(-1);
        var mod = mods.Mod(role.Mod);
        if (ImGui.BeginCombo("##mod", mod?.Name ?? (role.Mod.Length > 0 ? role.Mod : "Pick a mod"), ImGuiComboFlags.HeightLarge))
        {
            Ui.SearchBox("##mod-search", ref modSearch, "Search mods");
            foreach (var each in library.All.SelectMany(each => each.Roles).Select(part => part.Mod).Distinct().Select(mods.Mod).OfType<ModData>()
                         .Where(each => each.Name.Contains(modSearch, StringComparison.CurrentCultureIgnoreCase)).OrderBy(each => each.Name, StringComparer.CurrentCultureIgnoreCase).Take(60))
                if (ImGui.Selectable($"{each.Name}##{each.Folder}", each.Folder == role.Mod) && each.Folder != role.Mod)
                {
                    mod = each;
                    (role.Mod, role.Key) = (each.Folder, string.Empty);
                    (role.Variants, role.KeyByHand, role.Female, role.ClipRaces) = ([], false, null, []);
                    role.Options.Clear();
                }
            ImGui.EndCombo();
        }
        if (mod == null)
            return true;

        if (!roleKeys.TryGetValue(index, out var emotes) || !ReferenceEquals(emotes.Of, mod))
            roleKeys[index] = emotes = (mod, mod.Groups.SelectMany(group => group.Kind == GroupKind.Combining ? group.Containers : group.Options).Append(mod.Default).SelectMany(option => option.Files.Keys)
                .Select(AnimPaths.Parse).OfType<PapPath>().Select(pap => AnimPaths.Family(pap.Key)).Distinct().OrderBy(AnimPaths.Label).ToList());
        var keys = emotes.Keys;
        if (role.Key.Length == 0 && keys.Count > 0)
            role.Key = keys.Count > index ? keys[index] : keys[0];
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##key", AnimPaths.Label(role.Key)))
        {
            foreach (var key in keys)
                if (ImGui.Selectable($"{AnimPaths.Label(key)}##{key}", key == role.Key) && key != role.Key)
                {
                    // One of the role's own is a pick among them; any other emote is another role.
                    (role.Key, role.KeyByHand) = (key, role.Variants.Contains(key));
                    if (!role.KeyByHand)
                        (role.Variants, role.Female, role.ClipRaces) = ([], null, []);
                }
            ImGui.EndCombo();
        }
        if (!roleGroups.TryGetValue(index, out var choosing) || !ReferenceEquals(choosing.Of, mod) || choosing.Key != role.Key)
            roleGroups[index] = choosing = (mod, role.Key, OptionPick.GroupsOf(mod, role.Key));
        foreach (var group in choosing.Groups.Where(group => group.Kind != GroupKind.Combining))
        {
            var picks = role.Options.GetValueOrDefault(group.Name);
            // Several are versions of one role: the one whose name fits the body is taken.
            var fixedTo = picks is { Count: > 1 } ? $"{picks[0]} (+{picks.Count - 1})" : picks?.FirstOrDefault();
            ImGui.SetNextItemWidth(-1);
            if (!ImGui.BeginCombo($"##{group.Name}", $"{group.Name}: {(picks == null ? "Automatic" : fixedTo ?? "None")}"))
                continue;
            if (ImGui.Selectable("Automatic", picks == null))
                role.Options.Remove(group.Name);
            Ui.Tooltip("The option whose name fits whoever plays this role, else the one on in your collection.");
            if (ImGui.Selectable("None", picks is []))
                role.Options[group.Name] = [];
            Ui.Tooltip("Nothing from this group: it belongs to another role.");
            foreach (var option in group.Options)
                if (ImGui.Selectable(option.Name, picks?.Contains(option.Name) == true))
                    role.Options[group.Name] = [option.Name];
            ImGui.EndCombo();
        }

        var place = new Vector3(role.Left, role.Up, role.Forward);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##place", ref place, .005f, -3, 3, "%.3f"))
            (role.Left, role.Up, role.Forward) = (place.X, place.Y, place.Z);
        Ui.Tooltip("Metres to the left, up and forward of the first role's spot. Most animations need none.");
        if (index > 0)
            DrawFacingEditor(role, edit.Roles[0].Turn != 0);
        var turn = role.Turn;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X / 2);
        using (Ui.Disabled(index > 0 && !role.FacingByHand))
            if (ImGui.DragFloat("##turn", ref turn, .5f, -180, 180, "Turn %.1f"))
                (role.Turn, role.FacingByHand) = (turn, index > 0);
        ImGui.SameLine();
        var lead = role.Lead;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat("##lead", ref lead, .005f, -10, 10, "Ahead %.3f s"))
            role.Lead = lead;
        Ui.Tooltip("How far this role plays ahead of the first one.");
        return true;
    }

    /// <summary>Whether Plappy finds out which way a role faces, or the user says.</summary>
    private static void DrawFacingEditor(AnimRole role, bool firstTurned)
    {
        var how = !role.FacingByHand ? 0 : role.Turn == 0 ? 1 : 2;
        if (Ui.LabeledCombo("Facing", "##facing", ref how, ["Automatic", "As authored", "Turned"],
                "Automatic turns the role when the bodies only meet that way. For an overlapping standing hug or kiss it also adjusts the spacing. The other choices keep your own placement and let you set the turn below."))
            (role.Turn, role.FacingByHand) = (how != 2 ? 0 : role.Turn == 0 ? 180 : role.Turn, how != 0);
        if (how == 0 && firstTurned)
            Notice.Draw(Severity.Info, "The first role is turned by hand, so this one stays as authored.");
    }
}
