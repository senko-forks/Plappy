using System.Numerics;
using Ape.Game;
using Ape.Posing;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>Object indices can be recycled. A click and every later frame belong to the same occupant.</summary>
internal sealed record ContactActor(int Index, nint Address, ulong Id, string Name);

internal sealed record FittedHand(LivePoseIdentity Owner, PoseRig Rig, LiveContactAnchor Anchor, LiveHandContact Hand)
{
    // Both clients fit a surface and a source pose sampled on the same frame. The rig is immutable;
    // the reader reuses its model buffer, so take a copy before yielding to the mesh worker.
    public static Task<FittedHand?> From(Task<LiveContactPick?> picking, LiveHandPose pose, string bone, CancellationToken token) =>
        Fit(picking, pose with { Model = (MotionTransform[])pose.Model.Clone() }, bone, token);

    private static async Task<FittedHand?> Fit(Task<LiveContactPick?> picking, LiveHandPose pose, string bone, CancellationToken token)
    {
        var pick = await picking.ConfigureAwait(false);
        if (pick == null || token.IsCancellationRequested)
            return null;
        return await Task.Run(() => LiveHandContact.Create(pose.Rig, pose.Model, bone, pose.World, pick.Surface, pick.Frame) is { } fit
            ? new FittedHand(pose.Identity, pose.Rig, pick.Anchor, fit) : null, token).ConfigureAwait(false);
    }
}

internal sealed class LivePoseContact(CharacterCapture capture, LivePoseSkeleton skeleton, HeelsPoseEditor editor,
    IObjectTable objects, ITargetManager targets, IClientState client, Director director, Cast cast, IPluginLog log)
{
    private sealed record Selection(string Hand, ContactActor Actor, LivePoseIdentity Owner, int Session, LiveContactBody Body);
    private sealed record Held(Selection Selection, LiveContactAnchor Anchor, LiveHandContact Fit)
    {
        public bool Reaching { get; set; }
        public string? Lost { get; set; }
    }

    private readonly Dictionary<string, Held> held = [];
    private readonly Dictionary<string, string> notices = [];
    private Selection? picking;
    private Task<FittedHand?>? fitting;
    private CancellationTokenSource? cancel;
    private long nextBodyCheck;
    private long pickStarted;
    private bool ready;

    public bool Picking => picking != null;
    public bool CanClick => picking != null && ready && fitting == null;
    public bool Working => fitting != null;
    public string? PickingHand => picking?.Hand;
    public string? PickingName => picking?.Actor.Name;
    public string? HeldOn(string hand) => held.GetValueOrDefault(hand)?.Selection.Actor.Name;
    public bool OutOfReach(string hand) => held.GetValueOrDefault(hand) is { Reaching: false };
    public string? Notice(string hand) => notices.GetValueOrDefault(hand);

    public HandSpot? Share(string hand) => held.TryGetValue(hand, out var item) && item.Lost == null &&
        director.ContactRole(item.Selection.Actor) is { } role ? new HandSpot(role, item.Anchor.Triangle.Spot) : null;

    public string? Sharing(string hand) => !director.Shared ? null : Share(hand) != null
        ? "Other participants can follow this spot with a matching body or outfit."
        : "Visible on your screen. Sharing needs compatible participants and a target in this animation.";

    public ContactActor? Self => Actor(objects.LocalPlayer, "Your body");

    public IEnumerable<ContactActor> Partners()
    {
        var seen = new HashSet<int> { 0 };
        foreach (var member in cast.Actors)
            if (member.Stage == CastStage.Ready && At(member.Index) is { } actor && actor.Address == member.Address &&
                seen.Add(member.Index))
                yield return actor with { Name = member.Label };
        foreach (var person in director.People)
            if (!person.You && At(person.Index) is { } actor && (person.Entity == null || objects[person.Index]?.EntityId == person.Entity) &&
                (person.Address == 0 || person.Address == actor.Address) && seen.Add(person.Index))
                yield return actor with { Name = person.Name };
        if (Actor(targets.Target) is { } target && seen.Add(target.Index))
            yield return target;
    }

    private static ContactActor? Actor(IGameObject? obj, string? name = null) => obj is ICharacter && obj.Address != 0
        ? new(obj.ObjectIndex, obj.Address, obj.GameObjectId, name ?? obj.Name.TextValue) : null;

    private ContactActor? At(int index) => index >= 0 && index < objects.Length ? Actor(objects[index]) : null;

    public bool Present(ContactActor actor) => actor.Index < objects.Length && objects[actor.Index] is ICharacter current &&
        current.Address == actor.Address && current.GameObjectId == actor.Id;

    public void BeginPick(string hand, ContactActor actor)
    {
        CancelPick();
        notices.Remove(hand);
        if (hand is not (PinChains.HandL or PinChains.HandR) || client.IsGPosing || !Present(actor) || skeleton.Read(hand) is not { } point)
        {
            notices[hand] = "The hand or target body is unavailable.";
            return;
        }
        var body = held.Values.FirstOrDefault(h => h.Selection.Actor == actor)?.Selection.Body ?? new LiveContactBody(capture);
        picking = new Selection(hand, actor, point.Identity, director.PoseSession, body);
        pickStarted = Environment.TickCount64;
        cancel = new CancellationTokenSource();
    }

    public void CancelPick()
    {
        cancel?.Cancel();
        if (fitting != null)
            _ = fitting.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        cancel?.Dispose();
        (picking, fitting, cancel, ready) = (null, null, null, false);
    }

    public void Click(Vector3 origin, Vector3 direction)
    {
        if (!CanClick || picking is not { } pick)
            return;
        if (!Valid(pick) || skeleton.ReadPose() is not { } owner || owner.Identity != pick.Owner ||
            !pick.Body.Update(pick.Actor.Address))
        {
            FailPick("The hand or target changed. Pick the body again.");
            return;
        }
        var exclude = pick.Actor.Index == 0 ? LimbBones.Names(owner.Rig, pick.Hand) : null;
        var token = cancel!.Token;
        var hit = pick.Body.Pick(pick.Actor.Index, origin, direction, exclude, token);
        fitting = FittedHand.From(hit, owner, pick.Hand, token);
    }

    // Framework update, including while the window is closed. File/mesh refreshes stay outside the skeleton callback.
    public void Tick()
    {
        if (held.Count == 0 && picking == null)
            return;
        var now = Environment.TickCount64;
        var checkBody = now >= nextBodyCheck;
        if (checkBody)
            nextBodyCheck = now + 500;
        foreach (var hand in Hands)
            if (held.TryGetValue(hand, out var item))
            {
                var reason = item.Lost ?? editor.ContactProblem;
                if (!Valid(item.Selection))
                    reason = "The character or playback session changed.";
                else if (now - editor.ContactFrameAt > 2500)
                    reason = "Heels stopped updating the character.";
                else if (checkBody && !item.Selection.Body.Update(item.Selection.Actor.Address))
                    reason = "The target body changed.";
                if (reason != null)
                {
                    Release(hand);
                    notices[hand] = reason;
                }
            }
        if (picking is not { } p)
            return;
        if (!Valid(p) || skeleton.Read(p.Hand)?.Identity != p.Owner)
        {
            FailPick("The character or playback session changed.");
            return;
        }
        ready = p.Body.Update(p.Actor.Address);
        if (!ready && (p.Body.Failure != null || now - pickStarted > 15000))
        {
            FailPick(p.Body.Failure ?? "Could not read the target's body mesh. Choose a drawn humanoid character and try again.");
            return;
        }
        if (fitting is not { IsCompleted: true } task)
            return;
        fitting = null;
        if (task.IsFaulted)
        {
            log.Warning(task.Exception!, "Could not fit a LivePose hand to the selected body.");
            FailPick("The surface could not be read.");
            return;
        }
        if (task.IsCanceled || task.Result is not { } result)
        {
            notices[p.Hand] = "No reachable surface at that point. Click another spot.";
            return;
        }
        if (!ready || p.Body.Frame(result.Anchor) == null)
        {
            FailPick("The selected surface changed. Pick the body again.");
            return;
        }
        foreach (var other in held.Values)
        {
            if (other.Selection.Actor.Index == 0 && other.Anchor.Triangle.DependsOn(LimbBones.Names(result.Rig, p.Hand)))
            {
                FailPick("Your other hand is resting on this arm. Release that hand first.");
                return;
            }
            if (p.Actor.Index == 0 && result.Anchor.Triangle.DependsOn(LimbBones.Names(result.Rig, other.Selection.Hand)))
            {
                notices[p.Hand] = "Your other arm is holding a spot. Click a surface outside that arm.";
                return;
            }
        }
        if (held.Count == 0 && editor.StartContact(Follow) is { } problem)
        {
            FailPick(problem);
            return;
        }
        held[p.Hand] = new Held(p, result.Anchor, result.Hand) { Reaching = true };
        notices.Remove(p.Hand);
        CancelPick();
    }

    private bool Valid(Selection item) => !client.IsGPosing && Present(item.Actor) &&
        item.Session == director.PoseSession;

    private static readonly string[] Hands = [PinChains.HandL, PinChains.HandR];

    // Heels calls this after applying the character's ordinary changes and before caching its drawn pose.
    private IReadOnlyDictionary<string, Quaternion>? Follow()
    {
        var pose = skeleton.ReadPose();
        Dictionary<string, Quaternion>? combined = null;
        foreach (var item in held.Values)
        {
            if (item.Lost != null)
                continue;
            var selection = item.Selection;
            if (pose is not { } owner || owner.Identity != selection.Owner || !Valid(selection) ||
                selection.Body.RefreshFrame(selection.Actor.Address, item.Anchor) is not { } frame)
            {
                item.Lost = "The character or selected surface changed.";
                continue;
            }
            var turns = item.Fit.Follow(owner.Model, owner.World, frame);
            item.Reaching = turns != null;
            if (turns == null)
                continue;
            if (combined == null)
                combined = turns;
            else
                foreach (var (bone, turn) in turns)
                    combined[bone] = turn;
        }
        return combined;
    }

    private void FailPick(string message)
    {
        if (picking != null)
            notices[picking.Hand] = message;
        CancelPick();
    }

    public void Release(string hand)
    {
        if (picking?.Hand == hand)
            CancelPick();
        notices.Remove(hand);
        if (held.Remove(hand) && held.Count == 0)
            editor.StopContact();
    }

    public void Stop()
    {
        CancelPick();
        held.Clear();
        editor.StopContact();
    }
}
