using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Plugin.Services;
using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>
/// The figures of one animation, with how they are framed, the DPS their clips look like and the turns and spacing found for it (none when
/// a figure is missing); or why there are none.
/// </summary>
internal sealed record Wire(IReadOnlyList<WireActor> Actors, (Vector2 Centre, float Side) Fit, IReadOnlyList<DpsLink> Dps, IReadOnlyList<float> Turns, Vector2 Shift, string Problem);

/// <summary>
/// Turns animation files into stick figures: reads them on a task, samples one per tick with the game's Havok on the framework thread, and
/// keeps the result by the file's content, so each file is sampled once ever. Only for tiles on screen. Framework thread only.
/// </summary>
internal sealed class WireMaker(string folder, Director director, PenumbraLink penumbra, ModLibrary mods, IDataManager data, ActorPlayer player, IPluginLog log) : IDisposable
{
    /// <summary>The figures are seen from this side: a little to the right of the front.</summary>
    public const float Yaw = -.7f;
    private const int Reading = 3;

    private sealed class Clip
    {
        public Task? Read;
        public WireClip? Made;
        public string Problem = string.Empty;
        public string Cache = string.Empty;
        public bool Done;
    }

    private readonly Dictionary<string, Clip> clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (PairAnimation Of, Wire Wire)> made = [];
    private readonly Dictionary<string, (PairAnimation Of, List<(RoleFiles? Files, string Problem)> Roles, string By)> looked = [];
    private bool lookedNow;
    private Race? body;
    private readonly ConcurrentQueue<(Clip Clip, byte[] Pap)> waiting = new();
    private readonly Dictionary<ushort, Task<Rig?>> skeletons = [];
    private long nextCheck;

    /// <summary>A race's skeleton. <paramref name="Shaft"/> says whether it has the bones a DPS is seen by, <paramref name="Own"/> is yours when it is another mod's.</summary>
    private sealed record Rig(byte[] Data, bool Shaft, byte[]? Own);

    /// <summary>The animation's figures; null while they are being made.</summary>
    public Wire? Get(PairAnimation animation)
    {
        if (made.TryGetValue(animation.Id, out var known) && ReferenceEquals(known.Of, animation))
            return known.Wire;
        if (!looked.TryGetValue(animation.Id, out var found) || !ReferenceEquals(found.Of, animation))
        {
            // Reads the mod and asks Penumbra: one a frame, however many tiles just came into view.
            if (lookedNow)
                return null;
            lookedNow = true;
            looked[animation.Id] = found = (animation, Look(animation), By(animation));
        }
        var actors = new List<WireActor>();
        var problem = string.Empty;
        foreach (var (role, (files, why)) in animation.Roles.Zip(found.Roles))
        {
            if (files == null)
            {
                problem = why;
                continue;
            }
            if (Load(files.Main) is not { } clip)
                return null;
            if (clip.Made is { } figure)
                actors.Add(new WireActor(figure, Placement.Of(role), role.Lead));
            else
                problem = clip.Problem;
        }
        IReadOnlyList<float> turns = [];
        Vector2 shift = default;
        IReadOnlyList<DpsLink> dps = [];
        // With a figure missing, the others aren't the roles in order.
        if (actors.Count == animation.Roles.Count)
        {
            (turns, shift) = FacingGuess.Align(animation, actors);
            actors = [.. actors.Zip(FacingGuess.Put(animation, turns, shift).Roles, (actor, role) => actor with { Place = Placement.Of(role) })];
            dps = DpsGuess.Find(actors, animation, found.Roles.Select(role => role.Files!));
        }
        var wire = new Wire(actors, WireView.Fit(actors, Yaw), dps, turns, shift, actors.Count > 0 ? string.Empty : problem);
        made[animation.Id] = (animation, wire);
        return wire;
    }

    /// <summary>The animation as it is played, with the roles turned round that face the wrong way; null while its figures are being made.</summary>
    public PairAnimation? Placed(PairAnimation animation) => Get(animation) is { } wire ? FacingGuess.Put(animation, wire.Turns, wire.Shift) : null;

    /// <summary>
    /// Looks once a second whether the animation still has the files it was made from: an option switched in Penumbra changes them, and with them
    /// the DPS it starts with. For the one that is picked.
    /// </summary>
    public void Recheck(PairAnimation animation)
    {
        var now = Environment.TickCount64;
        if (now < nextCheck || !looked.TryGetValue(animation.Id, out var found))
            return;
        nextCheck = now + 1000;
        // Looking takes long in a big mod, so only when something it goes by has changed. A role without files may get them any time.
        var by = By(animation);
        if (by == found.By && found.Roles.TrueForAll(role => role.Files is { } files && File.Exists(files.Main)))
            return;
        if (Look(animation).Select(Main).SequenceEqual(found.Roles.Select(Main)))
            looked[animation.Id] = found with { By = by };
        else
            Forget(animation.Id);

        static (string?, string?) Main((RoleFiles? Files, string) role) => (role.Files?.Main, role.Files?.Picked);
    }

    /// <summary>Every role's files. Your own body picks the options, as it would when you play it.</summary>
    private List<(RoleFiles? Files, string Problem)> Look(PairAnimation animation)
    {
        var race = Picks();
        return [.. animation.Roles.Select(role => director.FilesFor(role, race, null))];
    }

    /// <summary>What <see cref="Look"/> goes by that can change without a new scan: your body, your collection and what is on there in the roles' mods.</summary>
    private string By(PairAnimation animation)
    {
        var collection = director.YourCollection;
        return string.Join('\n', animation.Roles.Select(role => role.Mod).Distinct()
            .Select(mod => collection is { } yours && penumbra.Options(yours, mod) is { } on ? string.Join('\t', on.Select(group => $"{group.Key}\r{string.Join('\r', group.Value)}")) : "off")
            .Prepend($"{Picks().Code} {collection}"));
    }

    private Race Picks() => YourBody() ?? Race.Of("c0101")!;

    private unsafe Race? YourBody() => ActorPlayer.Body(player.At(0));

    /// <summary>The mods or a role changed: everything is looked up again (from the kept clips).</summary>
    public void Forget()
    {
        made.Clear();
        looked.Clear();
        clips.Clear();
        skeletons.Clear();
    }

    public void Forget(string id)
    {
        made.Remove(id);
        looked.Remove(id);
    }

    private Clip? Load(string file)
    {
        if (clips.TryGetValue(file, out var clip))
            return clip.Done ? clip : null;
        if (clips.Values.Count(each => each.Read is { IsCompleted: false }) >= Reading)
            return null;
        clips[file] = clip = new Clip();
        clip.Read = Task.Run(() =>
        {
            try
            {
                if (ModLibrary.Hash(file) is not { } hash)
                    throw new IOException("The animation file couldn't be read.");
                clip.Cache = Path.Combine(folder, hash + ".plw");
                clip.Made = WireClip.Cached(clip.Cache);
                // One sampled without a shaft is sampled again once there is a skeleton with it.
                if (clip.Made is { Rigged: true })
                    clip.Done = true;
                else
                    waiting.Enqueue((clip, AnimationFile.Read(file)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                clip.Problem = e.Message;
                clip.Done = true;
            }
        });
        return null;
    }

    public void Tick()
    {
        lookedNow = false;
        // Another character, or another race: the options that fit are others.
        if (YourBody() is { } now && now != body)
        {
            if (body != null || looked.Count > 0)
            {
                made.Clear();
                looked.Clear();
            }
            body = now;
        }
        if (!waiting.TryDequeue(out var next))
            return;
        var (clip, pap) = next;
        try
        {
            var reading = Skeleton(Havok.PapRace(pap));
            if (!reading.IsCompleted)
            {
                waiting.Enqueue(next);
                return;
            }
            var rig = reading.GetAwaiter().GetResult() ?? throw new InvalidDataException("The animation is for a body the game doesn't have.");
            if (clip.Made != null && !rig.Shaft)
            {
                clip.Done = true;
                return;
            }
            try { clip.Made = Havok.Sample(pap, rig.Data); }
            catch (InvalidDataException) when (rig.Own != null) { clip.Made = Havok.Sample(pap, rig.Own); }
            _ = Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    clip.Made.Save(clip.Cache);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.Debug($"A wireframe couldn't be kept: {e.Message}");
                }
            });
        }
        catch (InvalidDataException e)
        {
            clip.Problem = e.Message;
        }
        catch (Exception e)
        {
            log.Warning(e, "An animation couldn't be sampled.");
            clip.Problem = "The animation couldn't be read.";
        }
        clip.Done = true;
    }

    /// <summary>
    /// The skeleton of a race as your mods have it, since animations may move bones only a skeleton mod adds. When yours has no shaft, as when you
    /// only use the mod for your own body, another mod's that has one: the clips can't say what goes where without it. Read on a task.
    /// </summary>
    private Task<Rig?> Skeleton(ushort race)
    {
        if (skeletons.TryGetValue(race, out var known))
            return known;
        var path = AnimPaths.Skeleton($"c{race:D4}");
        var (file, others) = (penumbra.ResolvePlayer(path), mods.Skeletons(path));
        return skeletons[race] = Task.Run(() =>
        {
            var yours = (Path.IsPathRooted(file) ? Read(file) : null) ?? data.GetFile(path)?.Data;
            if (yours == null || HasShaft(yours))
                return yours == null ? null : new Rig(yours, true, null);
            return others.Select(Read).FirstOrDefault(other => other != null && HasShaft(other)) is { } theirs ? new Rig(theirs, true, yours) : new Rig(yours, false, null);
        });

        static bool HasShaft(byte[] sklb) => sklb.AsSpan().IndexOf("iv_ochinko_a"u8) >= 0;

        byte[]? Read(string from)
        {
            try { return File.ReadAllBytes(from); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Warning(e, $"Could not read {from}.");
                return null;
            }
        }
    }

    public void Dispose() => waiting.Clear();
}
