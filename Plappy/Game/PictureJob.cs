using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using Plappy.Library;
using Plappy.Sync;
using Plappy.Windows;

namespace Plappy.Game;

/// <summary>
/// Takes preview pictures in GPose, one animation after another: played on your copy and spawned partners, moved to the part of the clip the
/// settings name, left to settle, then a square of the screen around everyone's bones, taken before any plugin window draws. The game's own
/// UI is hidden meanwhile and the camera is left where the user put it. Framework thread only, but for saving the picture.
/// </summary>
internal sealed class PictureJob(Configuration config, Director director, WireMaker wires, ActorPlayer player, Pictures pictures, LibraryStore library, IGameGui gui, ITextureProvider textures,
    ITextureReadbackProvider readback, IClientState client, IPluginLog log) : IDisposable
{
    // PNG's WIC container (GUID_ContainerFormatPng).
    private static readonly Guid Png = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");
    private const long StartLimit = 25_000, ShotLimit = 6000;

    private List<string> queue = [];
    private int at;
    private bool playing, looked;
    private long since;
    private long shootAt;
    private Task<string>? shot;
    private CancellationTokenSource? cancel;
    private bool uiHidden;

    public bool Running { get; private set; }

    public int Total => queue.Count;

    public int Done => at;

    public int Made { get; private set; }

    /// <summary>How the last run went.</summary>
    public string Message { get; private set; } = string.Empty;

    /// <summary>The animations that got no picture, with why.</summary>
    public List<(string Name, string Why)> Skipped { get; } = [];

    /// <summary>
    /// What a trial run would have pictured: the animation, who played it, and every partner of Plappy's standing then, by object index. A
    /// partner that stands without playing would be in the picture. With where the clip of each who played was then; null for none on them.
    /// </summary>
    public List<(string Id, int[] Played, int[] Standing, (float Time, float Length)?[] Clips)> Shots { get; } = [];

    // For tests: everything but the picture itself, which would replace one of the user's.
    private bool trial;
    // The part of the clip for this run, in place of the setting's.
    private float? part;

    public string? Start(IEnumerable<string> animations, bool trial = false, float? part = null)
    {
        if (!client.IsGPosing)
            return "Enter GPose first, and point the camera at your character.";
        if (Running)
            return "Already taking pictures.";
        queue = [.. animations];
        if (queue.Count == 0)
            return "Nothing here needs a picture.";
        // Seen now, not after every animation was played and skipped: GPose opens with the camera too close.
        if (Crop([director.YourIndex()]) == null)
            return "Move the camera back first: your whole character has to be on the screen, with room around it.";
        (at, Made, playing, looked, since, Message) = (0, 0, false, false, Environment.TickCount64, string.Empty);
        (this.trial, this.part) = (trial, part);
        Shots.Clear();
        Skipped.Clear();
        Running = true;
        HideUi(true);
        return null;
    }

    public void Stop() => End("Stopped. ");

    public void Tick()
    {
        if (!Running)
            return;
        // Whatever goes wrong, the game's UI comes back.
        try { Step(); }
        catch (Exception e)
        {
            log.Error(e, "Taking preview pictures stopped.");
            End("Something went wrong; see the log. ");
        }
    }

    private void Step()
    {
        if (!client.IsGPosing)
        {
            End("GPose ended. ");
            return;
        }
        var now = Environment.TickCount64;
        if (shot is { } saving)
        {
            if (!saving.IsCompleted)
            {
                if (now - since > ShotLimit)
                    Skip("the picture couldn't be taken");
                return;
            }
            if (saving.IsCompletedSuccessfully)
            {
                library.SetPicture(queue[at], saving.Result, pictures.Delete);
                Made++;
                Next();
            }
            else
            {
                log.Warning(saving.Exception?.InnerException, "A preview picture couldn't be saved.");
                Skip("the picture couldn't be saved");
            }
            return;
        }
        if (at >= queue.Count)
        {
            End(string.Empty);
            return;
        }
        if (!playing)
        {
            if (library.Find(queue[at]) is not { } animation)
            {
                Skip("it is gone");
                return;
            }
            // Its files are read first, to see who has to be turned round; the ones it has now, in case an option was switched since.
            if (!looked)
                wires.Forget(animation.Id);
            looked = true;
            if (wires.Placed(animation) is not { } placed)
            {
                if (now - since > StartLimit)
                    Skip("its files couldn't be read");
                return;
            }
            // The animation before this one ended a moment ago, and you are drawn again for it: until you are back, nobody can be copied from
            // you, nor can you play.
            if (!YouAreDrawn())
            {
                if (now - since > StartLimit)
                    Skip("your character isn't drawn");
                return;
            }
            if (director.PlayForPicture(placed, 0, null) is { } why)
            {
                Skip(why);
                return;
            }
            (playing, since, shootAt) = (true, now, 0);
            return;
        }
        if (!director.Active)
        {
            Skip(director.Status);
            return;
        }
        if (!director.Started)
        {
            if (now - since > StartLimit)
                Skip("it never started");
            return;
        }
        if (shootAt == 0)
        {
            // It runs through the settling time and is at the wanted part when the picture is taken.
            var length = director.People.Where(person => person.Files != null).Select(person => player.Facts(person.Files!.Main).Max(clip => clip.Duration)).DefaultIfEmpty(0).Max();
            var target = length * Math.Clamp(part ?? config.PictureAt, 0, 1);
            director.SkipTo((director.PlaysOnce ? Math.Min(target, Math.Max(0, length - OnceRound.Blend)) : target) - config.PictureWait);
            shootAt = now + (long)(Math.Clamp(config.PictureWait, .2f, 5) * 1000);
            return;
        }
        if (now < shootAt)
            return;
        if (Crop() is not { } crop)
        {
            Skip("not everyone is in the picture; move the camera back");
            return;
        }
        if (trial)
        {
            Shots.Add((queue[at], [.. director.People.Select(person => person.Index)], director.Standing(),
                [.. director.People.Select(person => player.Clip(person.Index, person.Files!.Main) is var (_, time, length) ? (time, length) : ((float, float)?)null)]));
            Made++;
            Next();
            return;
        }
        cancel = new CancellationTokenSource();
        since = now;
        shot = Shoot(ImGui.GetMainViewport().ID, crop.From, crop.To, pictures.NewName(".png"), cancel.Token);
    }

    private unsafe bool YouAreDrawn() => ActorPlayer.Skeleton(player.At(director.YourIndex())) != null;

    /// <summary>The square of the screen around everybody who plays, as parts of it; null when somebody isn't on it whole.</summary>
    private (Vector2 From, Vector2 To)? Crop() => Crop(director.People.Select(person => person.Index));

    private unsafe (Vector2 From, Vector2 To)? Crop(IEnumerable<int> indexes)
    {
        var size = ImGui.GetMainViewport().Size;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var index in indexes)
        {
            var character = player.At(index);
            if (ActorPlayer.Skeleton(character) == null)
                return null;
            var drawn = character->GetCharacterBase();
            var pose = drawn->Skeleton->PartialSkeletons[0].GetHavokPose(0);
            if (pose == null || pose->Skeleton == null)
                return null;
            for (var i = 0; i < pose->ModelPose.Length && i < pose->Skeleton->Bones.Length; i++)
            {
                // The body's joints only: where a thrown weapon goes (n_throw) and other points things hang on can be metres away.
                if (pose->Skeleton->Bones[i].Name.String is not { } name || !name.StartsWith("j_", StringComparison.Ordinal) && !name.StartsWith("iv_", StringComparison.Ordinal))
                    continue;
                var bone = pose->ModelPose[i].Translation;
                Vector3 place = drawn->Skeleton->Transform.Position;
                Quaternion turn = drawn->Skeleton->Transform.Rotation;
                Vector3 scale = drawn->Skeleton->Transform.Scale;
                var world = place + Vector3.Transform(new Vector3(bone.X, bone.Y, bone.Z) * scale, turn);
                if (!gui.WorldToScreen(world, out var screen, out _))
                    return null;
                screen -= ImGui.GetMainViewport().Pos;
                min = Vector2.Min(min, screen);
                max = Vector2.Max(max, screen);
            }
        }
        return PictureFrame.Around(min, max, size) is var (corner, side) ? (corner / size, (corner + new Vector2(side)) / size) : null;
    }

    private async Task<string> Shoot(uint viewport, Vector2 from, Vector2 to, string name, CancellationToken token)
    {
        using var full = await textures.CreateFromImGuiViewportAsync(
            new ImGuiViewportTextureArgs { ViewportId = viewport, TakeBeforeImGuiRender = true, KeepTransparency = false, Uv0 = from, Uv1 = to }, "Plappy", token).ConfigureAwait(false);
        var scale = Math.Min(1f, (float)Pictures.Edge / Math.Max(full.Width, full.Height));
        using IDalamudTextureWrap? small = scale < 1
            ? await textures.CreateFromExistingTextureAsync(full, new TextureModificationArgs { NewWidth = Math.Max(1, (int)(full.Width * scale)), NewHeight = Math.Max(1, (int)(full.Height * scale)) },
                true, "Plappy", token).ConfigureAwait(false)
            : null;
        await readback.SaveToFileAsync(small ?? full, Png, pictures.PathOf(name), null, true, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return name;
    }

    private void Skip(string why)
    {
        Skipped.Add((library.Find(queue[at])?.Name ?? queue[at], why));
        Next();
    }

    private void Next()
    {
        cancel?.Cancel();
        cancel?.Dispose();
        (cancel, shot, playing, looked, since) = (null, null, false, false, Environment.TickCount64);
        director.Stop();
        at++;
    }

    private void End(string why)
    {
        if (!Running)
            return;
        cancel?.Cancel();
        cancel?.Dispose();
        (cancel, shot, playing) = (null, null, false);
        Running = false;
        director.Stop();
        director.RemovePictured();
        HideUi(false);
        Message = $"{why}{Made} of {Total} pictures taken.";
    }

    /// <summary>Hides the game's UI for the pictures, unless the user has already; only what this hid comes back.</summary>
    private unsafe void HideUi(bool hide)
    {
        var module = RaptureAtkModule.Instance();
        if (module == null || hide == uiHidden || hide && !module->IsUiVisible)
            return;
        module->IsUiVisible = !hide;
        uiHidden = hide;
    }

    public void Dispose() => End(string.Empty);
}
