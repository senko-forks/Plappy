using System.Numerics;
using Ape.Game;
using Ape.Posing;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>Render the other participants' retained selections against this client's current animation and meshes.</summary>
internal sealed class SharedHandContact(CharacterCapture capture, Director director, LivePoseContact local,
    LivePoseSkeleton skeleton, HeelsPoseEditor heels, IPluginLog log)
{
    private sealed record Hand(HandSpot Spot, ContactActor Target, LiveContactBody Body)
    {
        public FittedHand? Fit;
        public CancellationTokenSource? Cancel;
        public long RetryAt;

        public void Release()
        {
            Cancel?.Cancel();
            Cancel?.Dispose();
            Cancel = null;
            Fit = null;
        }
    }

    private sealed class Owner(ContactActor actor, LivePoseSkeleton reader, HeelsPoseEditor editor)
    {
        public readonly ContactActor Actor = actor;
        public readonly LivePoseSkeleton Reader = reader;
        public readonly HeelsPoseEditor Editor = editor;
        public readonly Hand?[] Hands = new Hand?[2];
        public bool Applying;
        public long RetryLayerAt;
        public void Stop()
        {
            foreach (var hand in Hands)
                hand?.Release();
            Editor.StopContact();
            Applying = false;
        }
    }

    private sealed record Pending(Hand Hand, Task<FittedHand?> Result);
    private readonly Owner?[] owners = new Owner?[PairPacket.MaxRoles];
    private Pending? pending;
    private PairSession? current;

    public void Tick()
    {
        var session = director.ContactSession;
        if (session != current)
        {
            Stop();
            current = session;
        }
        FinishFit();
        if (session == null)
            return;

        session.SetHands(local.Share(PinChains.HandL), local.Share(PinChains.HandR));
        var now = Environment.TickCount64;
        for (var role = 0; role < session.Packet.Roles.Count; role++)
        {
            if (session.Packet.Roles[role].Uid == session.Self)
                continue;
            var hands = session.HandsFor(role);
            var actor = hands?.Left == null && hands?.Right == null ? null : director.ContactPlayer(role);
            var owner = owners[role];
            if (owner != null && !Matches(owner.Actor, actor))
            {
                owner.Stop();
                owners[role] = owner = null;
            }
            if (actor == null)
                continue;
            if (owner == null)
            {
                var identity = Actor(actor);
                owners[role] = owner = new Owner(identity, skeleton.For(identity), heels.For(identity));
            }
            UpdateHand(owner, 0, PinChains.HandL, hands!.Left, now);
            UpdateHand(owner, 1, PinChains.HandR, hands.Right, now);
            UpdateLayer(role, owner, now);
        }
    }

    private static ContactActor Actor(IPlayerCharacter player) =>
        new(player.ObjectIndex, player.Address, player.GameObjectId, player.Name.TextValue);

    private static bool Matches(ContactActor actor, IPlayerCharacter? player) =>
        player != null && player.Address == actor.Address && player.ObjectIndex == actor.Index && player.GameObjectId == actor.Id;

    private void UpdateHand(Owner owner, int side, string bone, HandSpot? desired, long now)
    {
        var target = desired is { } spot ? director.ContactPlayer(spot.Target) : null;
        var hand = owner.Hands[side];
        if (hand != null && (hand.Spot != desired || !Matches(hand.Target, target)))
        {
            hand.Release();
            owner.Hands[side] = hand = null;
        }
        if (desired is not { } selected || target == null)
            return;
        if (hand == null)
        {
            var other = owner.Hands[1 - side];
            var body = other != null && Matches(other.Target, target) ? other.Body : new LiveContactBody(capture);
            owner.Hands[side] = hand = new Hand(selected, Actor(target), body);
        }
        if (hand.Fit != null || pending != null || now < hand.RetryAt)
            return;
        if (!hand.Body.Update(hand.Target.Address) || hand.Body.Missing(selected.Spot) || owner.Reader.ReadPose() is not { } pose)
        {
            hand.RetryAt = now + 200;
            return;
        }
        // Only one mesh build/fit in flight across the session. A replaced selection cannot install a stale result.
        hand.Cancel = new CancellationTokenSource();
        var token = hand.Cancel.Token;
        var exclude = Matches(owner.Actor, target) ? LimbBones.Names(pose.Rig, bone) : null;
        var pick = hand.Body.Resolve(target.ObjectIndex, selected.Spot, exclude, token);
        pending = new Pending(hand, FittedHand.From(pick, pose, bone, token));
    }

    private void FinishFit()
    {
        if (pending is not { Result.IsCompleted: true } work)
            return;
        pending = null;
        if (work.Result.Exception is { } failure)
            log.Debug(failure, "Resolving a shared hand contact failed.");
        if (work.Hand.Cancel == null)
            return;
        work.Hand.Cancel.Dispose();
        work.Hand.Cancel = null;
        work.Hand.Fit = work.Result.IsCompletedSuccessfully ? work.Result.Result : null;
        // A redraw or an initially unreachable point can become usable later.
        work.Hand.RetryAt = Environment.TickCount64 + 2500;
    }

    private void UpdateLayer(int role, Owner owner, long now)
    {
        var editor = owner.Editor;
        if (owner.Applying && (editor.ContactProblem != null || now - editor.ContactFrameAt > 2500))
        {
            editor.StopContact();
            owner.Applying = false;
            owner.RetryLayerAt = now + 1000;
        }
        var fitted = owner.Hands[0]?.Fit != null || owner.Hands[1]?.Fit != null;
        if (!fitted && owner.Applying)
        {
            editor.StopContact();
            owner.Applying = false;
        }
        if (!fitted || owner.Applying || now < owner.RetryLayerAt)
            return;
        owner.Applying = editor.StartContact(() => Follow(role, owner)) == null;
        owner.RetryLayerAt = now + 1000;
    }

    private IReadOnlyDictionary<string, Quaternion>? Follow(int role, Owner owner)
    {
        if (current == null || director.ContactSession != current || !Matches(owner.Actor, director.ContactPlayer(role)))
            return null;
        var pose = owner.Reader.ReadPose();
        var desired = current.HandsFor(role);
        Dictionary<string, Quaternion>? combined = null;
        for (var side = 0; side < owner.Hands.Length; side++)
        {
            if (owner.Hands[side] is not { Fit: { } fit } hand || (side == 0 ? desired?.Left : desired?.Right) != hand.Spot)
                continue;
            if (pose is not { } source || source.Identity != fit.Owner || !Matches(hand.Target, director.ContactPlayer(hand.Spot.Target)) ||
                hand.Body.RefreshFrame(hand.Target.Address, fit.Anchor) is not { } frame)
            {
                hand.Fit = null;
                continue;
            }
            var turns = fit.Hand.Follow(source.Model, source.World, frame);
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

    public void Stop()
    {
        current?.SetHands(null, null);
        current = null;
        foreach (var owner in owners)
            owner?.Stop();
        Array.Clear(owners);
        if (pending != null)
            _ = pending.Result.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
