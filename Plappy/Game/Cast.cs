using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Plappy.Library;

namespace Plappy.Game;

internal enum CastStage
{
    /// <summary>Their MCDF is being read; there is no actor yet.</summary>
    Reading,

    /// <summary>Made, and not drawn yet.</summary>
    Waiting,

    /// <summary>Being drawn; their look goes on next.</summary>
    Drawn,

    /// <summary>Their look is on, and they may be drawn again with it.</summary>
    Look,
    Ready,
    Failed,
}

/// <summary>A partner Plappy added, in GPose or outside it.</summary>
internal class CastActor(int id, CastSource source, string name, string label)
{
    public int Id { get; } = id;

    public CastSource Source { get; } = source;

    /// <summary>The name the actor has in the game, by which the other plugins know it.</summary>
    public string Name { get; } = name;

    /// <summary>What the user reads.</summary>
    public string Label { get; } = label;

    /// <summary>The object index; -1 while there is no actor yet.</summary>
    public int Index { get; set; } = -1;

    public nint Address { get; set; }

    public CastStage Stage { get; set; }

    /// <summary>Why they failed, or null.</summary>
    public string? Problem { get; set; }

    /// <summary>Whether they failed for the file they are made from, and always would.</summary>
    public bool Broken { get; set; }

    /// <summary>What of their look didn't go on, which is no failure; null when all of it did.</summary>
    public string? Note { get; set; }

    /// <summary>Whether Plappy took them out because it was asked to; false for one that failed or went by itself.</summary>
    public bool Removed { get; set; }
}

/// <summary>
/// The partners Plappy added: copies of you, your presets, and MCDF files. They are for where they were added, in GPose or outside
/// it, and go as that changes. Each is made, drawn and dressed a few steps a tick, and what was put on it is remembered for it alone, to be taken
/// back as it goes. A copy stays tied to you: Penumbra, Glamourer and Customize+ take it for you, so it looks the same at no
/// cost, until it needs something of its own. The preset part is Instant Edit's <c>PartnerService</c>, the MCDF part Instant Pose's
/// <c>ActorSpawns</c>. Framework thread only.
/// </summary>
internal sealed unsafe class Cast(Configuration config, PresetBook presets, PartnerSpawner spawner, PenumbraLink penumbra, ModLibrary mods, GlamourerLink glamourer, SizesLink sizes,
    ActorPlayer player, IObjectTable objects, IClientState client, IPluginLog log) : IDisposable
{
    private sealed class Member(int id, CastSource source, string name, string label) : CastActor(id, source, name, label)
    {
        // You, as it was made: what it is a copy of, or a preset or an MCDF is put on.
        public (int Index, nint Address) Original;
        // Whether it was added in GPose.
        public bool Posed;
        // For a copy: a design to wear, or none.
        public Guid Design;
        public Task<Dictionary<string, string>>? Wardrobe;
        public PartnerPreset? Preset;
        // When the MCDF was last saved.
        public DateTime Saved;
        public CancellationTokenSource? Reading;
        public Task<(McdfLoad? Load, string? Problem)>? File;
        public McdfHeader? Header;

        // What was put where, to be taken off again.
        public Guid? Collection;
        public bool Assigned;
        // The home world it was assigned under.
        public ushort World;
        public Guid? Profile;
        public bool Looked;

        // Since the stage began, by the first tick that saw it.
        public long Since;
        public int Frames;
        public bool Redraws, Redrawn, Gone, Grounded;
        public readonly List<string> Missing = [];

        public bool Copies => Source.Kind == CastKind.You;
    }

    // Penumbra lists the files of a collection it just began to use in its next update; an actor drawn before that shows the game's own.
    private const int CollectionFrames = 2;
    // Glamourer and Customize+ need a moment before a redraw they ask for shows.
    private const int LookFrames = 6;
    // A redraw takes the body away within this; a body still there after it wasn't redrawn.
    private const long RedrawTime = 700;
    /// <summary>How long a body other than the one Glamourer names is waited out.</summary>
    public const long BodyWait = 3000;
    private const long DrawWait = 1000, DrawLimit = 10_000, LookLimit = 15_000, WardrobeLimit = 30_000, ReadLimit = 180_000;
    private const int FirstGPose = 200, GPoseActors = 40;
    // Outside GPose, how far from you a partner is put, and how far up and down the ground is looked for there.
    private const float Beside = 1, Step = 1.5f;

    // Names the game would allow a player (two letters at least in each): Glamourer knows nobody by another.
    private static readonly string[] Names = ["Plappy One", "Plappy Two", "Plappy Three", "Plappy Four", "Plappy Five"];
    private static readonly McdfFolders Folders = McdfProcessFolders.Own(McdfProcessFolders.Parent);

    private readonly List<Member> members = [];
    private readonly AssignmentBook assignments = new(presets.Store);
    // Penumbra's start that everything here was made in.
    private int starts = penumbra.Starts;
    // What earlier runs left goes first, off this thread; no file is read before.
    private readonly Task cleaning = Task.Run(() =>
    {
        foreach (var problem in McdfProcessFolders.ClearLeft(McdfProcessFolders.Parent, Folders, McdfProcessFolders.Running))
            log.Debug($"An old MCDF folder couldn't be deleted: {problem}");
    });
    private Task dropping = Task.CompletedTask;
    private int lastId;
    private string? news;

    /// <summary>What became of partners without anyone asking for it, to be told once; null for nothing.</summary>
    public string? News()
    {
        var told = news;
        news = null;
        return told;
    }

    /// <summary>Why no partner can be added now, or null.</summary>
    public string? Problem => spawner.Problem;

    /// <summary>In the order they were added, the failed ones too until they are removed.</summary>
    public IReadOnlyList<CastActor> Actors => members;

    public int ReadyRevision { get; private set; }

    /// <summary>The partner at an object index; null for any other actor.</summary>
    public CastActor? Of(int index) => At(index);

    private Member? At(int index) => index < 0 ? null : members.Find(member => member.Index == index && spawner.At(index) is var actor && actor != null && (nint)actor == member.Address);

    /// <summary>
    /// Whether a partner is what its source gives now. A copy with a design the settings don't name any more isn't, nor is one from a preset or
    /// an MCDF that was changed since.
    /// </summary>
    public bool Fits(CastActor actor, int you) => actor is Member member && member.Source.Kind switch
    {
        CastKind.Preset => member.Preset == presets.Find(member.Source.Preset),
        CastKind.Mcdf => File.Exists(member.Source.File) && member.Saved == Saved(member.Source.File),
        _ => member.Design == config.Design && member.Original.Address == objects.GetObjectAddress(you),
    };

    private static DateTime Saved(string file)
    {
        try { return File.GetLastWriteTimeUtc(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return default; }
    }

    /// <summary>
    /// Why partners from these sources couldn't be added once <paramref name="leaving"/> are gone, as far as that is known before; null when they
    /// can. Whether the scene has room for another actor only shows as one is made. The index is as for <see cref="Add"/>.
    /// </summary>
    public Refusal? Refuses(IReadOnlyList<CastSource> added, IReadOnlyCollection<CastActor> leaving, int you)
    {
        if (added.Count == 0)
            return null;
        if (Problem is { } closed)
            return new Refusal(closed, Cause.User);
        bool Goes(CastActor? actor) => actor is { Stage: CastStage.Failed } || actor != null && leaving.Contains(actor);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in added)
        {
            if (Gone(source) is { } gone)
                return new Refusal(gone, Cause.Flaw);
            if (source.Kind == CastKind.You && ActorPlayer.Body(player.At(you)) == null)
                return ActorPlayer.Skeleton(player.At(you)) == null ? new Refusal("Your character isn't here yet.", Cause.Passing) : new Refusal(OnlyAdults, Cause.User);
            if (source.Kind != CastKind.Preset || presets.Find(source.Preset) is not { } preset)
                continue;
            if (Unfit(preset) is { } unfit)
                return new Refusal(unfit, Cause.Flaw);
            if (!names.Add(preset.Name))
                return new Refusal($"{preset.Name} can take one role only.", Cause.Flaw);
            if (members.Exists(member => !Goes(member) && Same(member.Name)) || Around.Any(index => !Goes(At(index)) && Same(objects[index]?.Name.TextValue)))
                return new Refusal(Taken(preset), Cause.User);

            bool Same(string? name) => string.Equals(name, preset.Name, StringComparison.OrdinalIgnoreCase);
        }
        if (ActorPlayer.Skeleton(player.At(you)) == null)
            return new Refusal("Your character isn't here yet.", Cause.Passing);
        if (PartnerSpawner.Crowded(player.At(you)))
            return new Refusal(Crowded, Cause.Passing);
        return members.Count(member => !Goes(member)) + added.Count > CastPlan.MostNew ? new Refusal(TooMany, Cause.User) : null;
    }

    private static readonly string TooMany = $"Plappy can add {CastPlan.MostNew} partners at most.";
    private const string Crowded = "It is too crowded here for another partner.";
    private const string OnlyAdults = "The partner can only be copied from an adult player character.";

    private string Taken(PartnerPreset preset) => $"{preset.Name} is already {(client.IsGPosing ? "in GPose" : "here")}. Pick them from the list.";

    // Who may have a partner's name. Outside GPose also the players around: an assignment for the name would go on them too.
    private IEnumerable<int> Around => (client.IsGPosing ? Enumerable.Range(FirstGPose, GPoseActors) : Enumerable.Range(0, FirstGPose + GPoseActors))
        .Where(index => !spawner.Goes(index));

    /// <summary>Why nobody can be called what a preset is, or null.</summary>
    private string? Unfit(PartnerPreset preset) => PartnerPreset.Problem(preset.Name, [], preset.Id, objects.LocalPlayer?.Name.TextValue) is { } unfit ? $"{preset.Name}: {unfit}" : null;

    /// <summary>Why nobody can be made from a source any more, or null.</summary>
    private string? Gone(CastSource source) => source.Kind == CastKind.Preset && presets.Find(source.Preset) == null ? "This preset is gone."
        : source.Kind == CastKind.Mcdf && !File.Exists(source.File) ? "The MCDF file isn't there any more." : null;

    /// <summary>
    /// Adds a partner, who is ready some frames later. <paramref name="you"/>: your index, in GPose your copy's. The partner, or why there is
    /// none.
    /// </summary>
    public (CastActor? Actor, string? Problem) Add(CastSource source, int you)
    {
        if (Problem is { } closed)
            return (null, closed);
        // They would keep a place and a name.
        foreach (var failed in members.Where(member => member.Stage == CastStage.Failed).ToArray())
            Undo(failed);
        if (!penumbra.Ready)
            return (null, "Penumbra isn't running.");
        if (ActorPlayer.Skeleton(player.At(you)) == null)
            return (null, "Your character isn't here yet.");
        if (PartnerSpawner.Crowded(player.At(you)))
            return (null, Crowded);
        var name = Names.FirstOrDefault(name => !Here(name));
        if (members.Count >= CastPlan.MostNew || name == null)
            return (null, TooMany);
        if (Gone(source) is { } gone)
            return (null, gone);
        PartnerPreset? preset = null;
        string label;
        switch (source.Kind)
        {
            case CastKind.Preset:
                preset = presets.Find(source.Preset)!;
                if (Unfit(preset) is { } unfit)
                    return (null, unfit);
                if (Here(preset.Name))
                    return (null, Taken(preset));
                name = label = preset.Name;
                break;
            case CastKind.Mcdf:
                label = Path.GetFileNameWithoutExtension(source.File);
                break;
            default:
                if (ActorPlayer.Body(player.At(you)) == null)
                    return (null, OnlyAdults);
                label = "Copy of you";
                break;
        }
        var made = new Member(++lastId, source, name, Unlike(label)) { Preset = preset, Original = (you, objects.GetObjectAddress(you)), Posed = client.IsGPosing };
        members.Add(made);
        if (source.Kind == CastKind.Mcdf)
        {
            made.Saved = Saved(source.File);
            var (file, token) = (source.File, (made.Reading = new CancellationTokenSource()).Token);
            made.File = cleaning.ContinueWith(_ => (McdfFiles.Load(file, Folders, token, out var problem), problem), TaskScheduler.Default);
            return (made, null);
        }
        if (made.Copies && config.Design != Guid.Empty)
        {
            made.Design = config.Design;
            // Reads every mod that is on, so several added at once share it.
            made.Wardrobe = members.Find(member => member is { Wardrobe: not null, Stage: CastStage.Waiting })?.Wardrobe ??
                (penumbra.CollectionOf(0) is { } yours ? mods.Wardrobe(penumbra.Enabled(yours)) : null);
        }
        try
        {
            if (Spawn(made) is not { } problem)
                return (made, null);
            Undo(made);
            return (null, problem);
        }
        catch
        {
            Undo(made);
            throw;
        }
    }

    /// <summary>Whether someone in the scene but the actor at <paramref name="except"/> has the name, whoever added them, or a partner still to come.</summary>
    private bool Here(string name, int except = -1) => members.Exists(member => string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase)) ||
        Around.Any(index => index != except && string.Equals(objects[index]?.Name.TextValue, name, StringComparison.OrdinalIgnoreCase));

    private string Unlike(string label)
    {
        var unlike = label;
        for (var number = 2; members.Exists(member => member.Label == unlike); number++)
            unlike = $"{label} ({number})";
        return unlike;
    }

    private bool Holds((int Index, nint Address) actor) => actor.Address != 0 && objects.GetObjectAddress(actor.Index) == actor.Address;

    /// <summary>Makes the actor, with the collection it is to be drawn with; why not, or null.</summary>
    private string? Spawn(Member member)
    {
        // The game gives a slot and its address again: one that went since the last tick would pass for the new one.
        foreach (var gone in members.Where(other => other.Index >= 0 && At(other.Index) != other).ToArray())
            Undo(gone);
        var from = member.Original.Index;
        var index = spawner.Make(player.At(from), member.Name);
        if (index < 0)
            return "A partner couldn't be spawned: there is no room for another actor.";
        (member.Index, member.Address) = (index, (nint)spawner.At(index));
        if (!member.Posed)
            Bring(member);
        Begin(member, CastStage.Waiting);
        if (member.Copies)
        {
            penumbra.SetParent(index, penumbra.ParentOf(from) is >= 0 and var parent ? parent : from);
            // The spawner's second copy made this actor its own parent in Customize+ too.
            if (!sizes.FollowPlayer(index))
                Missed(member, "your body sizes (Customize+)");
            return null;
        }
        // Whatever is assigned to it would be assigned to that one.
        if (!Itself(index))
            return "Penumbra would treat this partner as you.";
        if (member.Header is { } header)
        {
            member.Collection = penumbra.CollectionWith(index, member.Name, member.File!.Result.Load!.Redirects, header.Manipulations);
            return member.Collection == null ? "Penumbra couldn't take the MCDF's files." : null;
        }
        if (member.Preset?.Collection is { } link && !Assign(member, link.Id))
            Missed(member, $"the collection \"{link.Name}\"");
        return null;
    }

    /// <summary>
    /// Outside GPose, puts a partner in front of you, facing you, on the ground there; the next ones a little further round. There is nobody to
    /// put next to you in GPose: there they begin on the spot of who they are made from.
    /// </summary>
    public void Bring(CastActor actor)
    {
        var you = player.At(0);
        var partner = player.At(actor.Index);
        if (you == null || partner == null || client.IsGPosing || At(actor.Index) != actor)
            return;
        var place = Math.Max(0, members.FindIndex(member => member == actor));
        // Ahead, then by turns 45 degrees to the one side and the other.
        var yaw = you->GameObject.Rotation + (place + 1) / 2 * (place % 2 == 0 ? -1 : 1) * MathF.PI / 4;
        var at = (Vector3)you->GameObject.Position + new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)) * Beside;
        if (BGCollisionModule.RaycastMaterialFilter(at + Vector3.UnitY * Step, -Vector3.UnitY, out var ground, 2 * Step))
            at.Y = ground.Point.Y;
        PartnerSpawner.Move(partner, at, MathF.IEEERemainder(yaw + MathF.PI, MathF.Tau));
    }

    /// <summary>Whether an actor is drawn with the body Glamourer has for them: one from a look put on just now may still be on its way.</summary>
    public bool Settled(int index) => ActorPlayer.Skeleton(player.At(index)) != null && ActorPlayer.Settled(player.At(index), glamourer.Body(index));

    /// <summary>Whether Penumbra takes the actor for itself, and not for another one.</summary>
    private bool Itself(int index) => penumbra.ParentOf(index, int.MinValue) is var parent && (parent == index || parent == -1);

    /// <summary>Gives a preset's collection to its name, which Penumbra saves; whether it did.</summary>
    private bool Assign(Member member, Guid collection)
    {
        member.World = spawner.At(member.Index)->HomeWorld;
        return member.Assigned = assignments.Assign(member.Name, member.World, collection, () => penumbra.AssignedTo(member.Index),
            () => penumbra.Assign(member.Index, collection) == AssignAnswer.Done);
    }

    /// <summary>
    /// Every framework tick, also while nothing plays: moves each partner a step on, and removes them all once GPose begins or is over, and
    /// outside it as you leave the zone.
    /// </summary>
    public void Tick(long now)
    {
        if (starts != penumbra.Starts)
        {
            starts = penumbra.Starts;
            // Without the collection it was given, or whom it is a copy of, a partner would wear nothing of theirs.
            var all = members.Where(member => member.Index >= 0 && (member.Copies || member.Collection != null)).ToArray();
            foreach (var lost in all)
            {
                Fail(lost, $"{lost.Label} was removed: Penumbra was reloaded.");
                log.Information(lost.Problem!);
                Undo(lost);
            }
            if (all.Length > 0)
                news = $"{string.Join(" and ", all.Select(lost => lost.Label))} {(all.Length > 1 ? "were" : "was")} removed: Penumbra was reloaded.";
        }
        spawner.Tick();
        if (members.Count == 0)
            return;
        if (members.Exists(member => member.Posed != client.IsGPosing) || !client.IsGPosing && spawner.Leaving)
        {
            Clear();
            return;
        }
        foreach (var member in members.ToArray())
        {
            // Making one may have found another gone.
            if (!members.Contains(member))
                continue;
            try { Advance(member, now); }
            catch (Exception e)
            {
                log.Error(e, $"{member.Label} couldn't be added.");
                Fail(member, "Something went wrong; see the log.");
            }
        }
    }

    private void Advance(Member member, long now)
    {
        if (member.Since == 0)
            member.Since = now;
        member.Frames++;
        var waited = now - member.Since;
        if (member.Stage == CastStage.Reading)
        {
            Read(member, waited);
            return;
        }
        if (member.Index < 0)
            return;
        if (At(member.Index) != member)
        {
            Undo(member);
            return;
        }
        // Penumbra would take them for nobody, or for whoever gets that place next.
        if (member is { Copies: true, Collection: null } && !Holds(member.Original))
        {
            Fail(member, $"{member.Label} left with the one they were copied from.");
            Undo(member);
            return;
        }
        var character = player.At(member.Index);
        switch (member.Stage)
        {
            case CastStage.Waiting:
                if ((member.Assigned || member.Collection != null) && member.Frames <= CollectionFrames)
                    return;
                if (spawner.Draw(member.Index, waited > DrawWait))
                    Begin(member, CastStage.Drawn);
                else if (waited > DrawLimit)
                    Fail(member, $"{member.Label} never appeared.");
                return;
            case CastStage.Drawn:
                if (member.Wardrobe is { IsCompleted: false })
                {
                    if (waited > WardrobeLimit)
                        Fail(member, "Your mods took too long to read.");
                    return;
                }
                if (ActorPlayer.Skeleton(character) != null)
                    Dress(member);
                else if (waited > DrawLimit)
                    Fail(member, $"{member.Label} never appeared.");
                return;
            case CastStage.Look:
                if (member.Redraws)
                {
                    if (member.Frames <= CollectionFrames)
                        return;
                    Begin(member, CastStage.Look);
                    (member.Redraws, member.Redrawn) = (false, true);
                    penumbra.Redraw(member.Index);
                    return;
                }
                var drawn = ActorPlayer.Skeleton(character) != null;
                member.Gone |= !member.Redrawn || !drawn || waited > RedrawTime;
                // Drawn for this long with another body than Glamourer names, that is the one they have.
                if (member.Gone && member.Frames >= LookFrames && (Settled(member.Index) || drawn && waited > BodyWait))
                {
                    Begin(member, CastStage.Ready);
                    ReadyRevision++;
                }
                else if (waited > LookLimit)
                    Fail(member, $"{member.Label} never appeared again with their look.");
                return;
            case CastStage.Ready when !member.Grounded:
                member.Grounded = spawner.Ground(member.Index);
                return;
        }
    }

    /// <summary>Waits for the MCDF, then makes the actor.</summary>
    private void Read(Member member, long waited)
    {
        if (!member.File!.IsCompleted)
        {
            if (waited > ReadLimit)
                Fail(member, "The MCDF file took too long to read.");
            return;
        }
        if (member.File.Result is not (Load: { } load, _))
        {
            member.Broken = true;
            Fail(member, member.File.Result.Problem ?? "The MCDF file couldn't be read.");
            return;
        }
        // The source can be redrawn and the area can fill up while the file is unpacking.
        if (!Holds(member.Original))
        {
            Fail(member, "Your character isn't here any more.");
            return;
        }
        if (ActorPlayer.Skeleton(player.At(member.Original.Index)) == null)
        {
            if (waited > ReadLimit)
                Fail(member, "Your character isn't drawn.");
            return;
        }
        if (PartnerSpawner.Crowded(player.At(member.Original.Index)))
        {
            Fail(member, Crowded);
            return;
        }
        member.Header = load.Header;
        if (Spawn(member) is { } problem)
            Fail(member, problem);
    }

    /// <summary>Puts on what goes on a drawn actor.</summary>
    private void Dress(Member member)
    {
        Begin(member, CastStage.Look);
        if (member.Header is { } header)
        {
            if (header.Glamourer.Length > 0 && !(member.Looked = glamourer.Put(member.Index, header.Glamourer)))
                Missed(member, "its look (Glamourer)");
            if (header.CustomizePlus is { } body && (member.Profile = sizes.Put(member.Index, body)) == null)
                Missed(member, "its body sizes (Customize+)");
            member.Redraws = true;
        }
        else if (member.Preset is { } preset)
        {
            if (preset.Design is { } design && !(member.Looked = glamourer.Apply(member.Index, design.Id)))
                Missed(member, $"the design \"{design.Name}\"");
            if (preset.Profile is { } profile && (member.Profile = sizes.Read(profile.Id) is { } found ? sizes.Put(member.Index, found) : null) == null)
                Missed(member, $"the profile \"{profile.Name}\"");
        }
        else if (member.Design != Guid.Empty)
        {
            if (Untie(member) == null)
            {
                Fail(member, "Penumbra couldn't give the partner a collection of their own.");
                return;
            }
            if (!glamourer.Apply(member.Index, member.Design))
                Missed(member, "the design from the settings");
            member.Wardrobe = null;
            member.Redraws = true;
        }
    }

    /// <summary>
    /// Makes a copy someone of their own: files or a design for the partner alone would otherwise go on who it was copied from as well. By the
    /// name it was spawned with it gets their files and Glamourer state back. Keep the separate Customize+ link to the player.
    /// A temporary profile on a linked actor would replace the player's own. The caller draws it again.
    /// </summary>
    private Guid? Untie(Member member)
    {
        var state = glamourer.State(member.Index);
        if (penumbra.CopyOf(member.Index, member.Name, true, member.Wardrobe is { IsCompletedSuccessfully: true } read ? read.Result : null) is not { } collection)
            return null;
        (member.Collection, member.Looked) = (collection, true);
        if (state != null)
            glamourer.Put(member.Index, state);
        return collection;
    }

    /// <summary>
    /// A collection only this partner has, with the look they have now, for files that can't go on the one they share. It stays theirs until they
    /// go; the caller draws them again. Null when that didn't work.
    /// </summary>
    public Guid? Own(CastActor actor)
    {
        if (At(actor.Index) is not { } member || member != actor)
            return null;
        // A preset's collection may be on the user's own characters too. One in memory goes before the assignment.
        return member.Collection ?? (member.Copies ? Untie(member) : member.Collection = penumbra.CopyOf(member.Index, member.Name, true));
    }

    /// <summary>
    /// The collection only this partner has, null for none. For a name with an assignment Penumbra names the assigned one, though one in memory
    /// goes before it.
    /// </summary>
    public Guid? CollectionOf(CastActor actor) => At(actor.Index) is { } member && member == actor ? member.Collection : null;

    private static void Begin(Member member, CastStage stage) => (member.Stage, member.Since, member.Frames, member.Gone) = (stage, 0, 0, false);

    private void Fail(Member member, string why)
    {
        if (member.Stage == CastStage.Ready)
            ReadyRevision++;
        (member.Stage, member.Problem) = (CastStage.Failed, why);
        // A failed manual addition can stay in the list. No actor needs the extracted files yet.
        if (member.Index < 0)
            Drop(member);
    }

    private static void Missed(Member member, string what)
    {
        member.Missing.Add(what);
        member.Note = $"Couldn't put on {string.Join(" and ", member.Missing)}.";
    }

    public void Remove(CastActor actor)
    {
        if (actor is Member member && members.Contains(member))
            Leave(member);
    }

    /// <summary>Removes the partner made from a preset that was changed or deleted: the next one is made anew.</summary>
    public void RemoveMade(Guid preset)
    {
        foreach (var member in members.Where(member => member.Source.Kind == CastKind.Preset && member.Source.Preset == preset).ToArray())
            Leave(member);
    }

    public void Clear()
    {
        while (members.Count > 0)
            Leave(members[^1]);
    }

    /// <summary>Removes a partner because that was asked for, which is no problem to tell anyone about.</summary>
    private void Leave(Member member)
    {
        member.Removed = true;
        Undo(member);
    }

    /// <summary>
    /// Takes back what was put on a partner, then deletes the actor. Each step that fails is logged and the next runs. For an actor that went by
    /// itself only what doesn't need the object is taken back, since its index may hold another by now: an assignment stays recorded for the next
    /// partner to go (<see cref="ClearLeftovers"/>), as does one that someone else of that name still has.
    /// </summary>
    private void Undo(Member member)
    {
        var here = At(member.Index) == member;
        members.Remove(member);
        // Another plugin's actor of that name, as of the same preset in Instant Edit, has the assignment and the look by it too: both stay.
        var shared = Here(member.Name, here ? member.Index : -1);
        if (member.Stage != CastStage.Failed)
            Fail(member, $"{member.Label} left the scene.");
        if (member.Profile is { } profile)
            Guarded("the profile", () => sizes.Delete(profile));
        if (member.Looked && !shared)
            Guarded("the look", () => glamourer.Forget(member.Name));
        if (here && member.Assigned && !shared)
            Guarded("the assignment", () => Unassign(member));
        if (here)
            Guarded("earlier assignments", () => ClearLeftovers(member));
        if (member.Collection is { } collection)
            Guarded("the collection", () => penumbra.Delete(collection));
        if (member.Index >= 0)
        {
            // The next partner may get this place and address in the same tick.
            if (here)
                player.NoResume(member.Index);
            spawner.Remove(member.Index);
        }
        Drop(member);

        void Guarded(string what, Action action)
        {
            try { action(); }
            catch (Exception e) { log.Warning(e, $"{member.Label}: {what} couldn't be taken back."); }
        }
    }

    private void Unassign(Member member)
    {
        if (!Itself(member.Index) || !GiveBack(member.Index, member.Name, member.World))
            log.Warning($"Penumbra couldn't take back the collection assigned to {member.Name}. It is tried again as another partner goes.");
    }

    /// <summary>Has Penumbra give a name what it had before Plappy's collection, through an actor that passes for it.</summary>
    private bool GiveBack(int index, string name, ushort world) =>
        spawner.Rename(index, name, world) && assignments.TakeBack(name, world, () => penumbra.AssignedTo(index), previous => penumbra.Assign(index, previous));

    /// <summary>
    /// Undoes the assignments that other partners left: gone by themselves, or while Penumbra was away, also in an earlier session. Not for a name
    /// someone in the scene has now: that may be another partner, or one of Instant Edit's with an assignment of its own. Penumbra finds a name
    /// only by an object called that, so <paramref name="leaving"/>, about to be deleted, takes each name and home world for it.
    /// </summary>
    private void ClearLeftovers(Member leaving)
    {
        // The one leaving is still in the scene, so its own name isn't among them either.
        var left = assignments.Left(name => Here(name));
        if (left.Count == 0 || !penumbra.Ready || spawner.At(leaving.Index) == null)
            return;
        // A copy still counts as who it was copied from, whose own assignment this would take away.
        if (leaving.Copies)
            penumbra.SetParent(leaving.Index, leaving.Index);
        if (!Itself(leaving.Index))
            return;
        foreach (var record in left)
            GiveBack(leaving.Index, record.Name, record.World);
    }

    /// <summary>Stops reading a partner's MCDF, and deletes the files it brought once that is over.</summary>
    private void Drop(Member member)
    {
        if (member.File is not { } file)
            return;
        member.File = null;
        var reading = member.Reading!;
        member.Reading = null;
        reading.Cancel();
        dropping = Task.WhenAll(dropping, file.ContinueWith(done =>
        {
            reading.Dispose();
            if (done is { IsCompletedSuccessfully: true, Result: ({ } load, _) } && Folders.Drop(load.Folder) is { } problem)
                log.Debug($"An MCDF's files couldn't be deleted: {problem}");
        }, TaskScheduler.Default));
    }

    public void Dispose()
    {
        Clear();
        spawner.Dispose();
        try { Task.WaitAll([cleaning, dropping], 2000); }
        catch (AggregateException e) { log.Debug(e, "An MCDF's files couldn't be deleted."); }
        if (McdfProcessFolders.Clear(Folders) is { } problem)
            log.Debug($"The MCDF folder couldn't be deleted: {problem}");
    }
}
