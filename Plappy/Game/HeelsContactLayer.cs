using System.Collections;
using System.Numerics;
using System.Reflection;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace Plappy.Game;

internal sealed partial class HeelsPoseEditor
{
    private ContactLayer? contact;
    public string? ContactProblem { get; private set; }
    public long ContactFrameAt { get; private set; }

    /// <summary>On each fresh animation pose, solve after Heels has applied this body's ordinary adjustments.</summary>
    public string? StartContact(Func<IReadOnlyDictionary<string, Quaternion>?> turns)
    {
        StopContact();
        ContactFrameAt = Environment.TickCount64;
        return ContactProblem = Try(() =>
        {
            if (CombatProblem is { } problem)
                throw new Unavailable(problem);
            var layer = new ContactLayer(this, Current(editingTimeline: false, attachIfMissing: true), turns);
            layer.Subscribe();
            contact = layer;
        });
    }

    public void StopContact()
    {
        var old = contact;
        contact = null;
        old?.Unsubscribe();
    }

    /// <summary>
    /// Heels calls its transitive actions once per bone, after ordinary pose stacks on that bone. On the final bone of
    /// the body partial the solver sees the complete adjusted limb. Use the same ApplySnapshot Heels uses on the
    /// current draw, in parent order, before its cache and attachments update. No contact data enters its saved pose.
    /// </summary>
    private sealed unsafe class ContactLayer
    {
        private readonly HeelsPoseEditor owner;
        private readonly Scope source;
        private readonly Func<IReadOnlyDictionary<string, Quaternion>?> solve;
        private readonly object service, lastBone;
        private readonly EventInfo update;
        private readonly MethodInfo register;
        private readonly MethodInvoker apply;
        private readonly Delegate start, visit;
        private readonly Dictionary<string, (int Index, object Bone)> joints = new(StringComparer.Ordinal);
        private readonly List<(int Index, object Bone, object Stack)> ordered = [];
        private readonly nint poseId, rigId;
        private bool waiting;

        public ContactLayer(HeelsPoseEditor owner, Scope source, Func<IReadOnlyDictionary<string, Quaternion>?> solve)
        {
            (this.owner, this.source, this.solve) = (owner, source, solve);
            var assembly = source.Skeleton.GetType().Assembly;
            var serviceType = assembly.GetType("LivePose.Game.Posing.SkeletonService", true)!;
            service = source.Api.FindService(serviceType) ?? throw new Unavailable("The Heels skeleton service is unavailable.");
            var boneType = assembly.GetType("LivePose.Game.Posing.Skeletons.Bone", true)!;
            var stackType = assembly.GetType("LivePose.Game.Posing.BonePoseTransformInfo", true)!;
            var snapshot = serviceType.GetMethod("ApplySnapshot", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(hkaPose*), boneType, stackType]);
            if (snapshot?.ReturnType != typeof(void))
                throw new Unavailable("This version of Heels does not support hand contact.");
            apply = MethodInvoker.Create(snapshot);
            register = source.Capability.GetType().GetMethod("RegisterTransitiveAction")!;
            var visiting = register.GetParameters().Single().ParameterType;
            visit = Delegate.CreateDelegate(visiting, this, GetType().GetMethod(nameof(Visit), BindingFlags.Instance | BindingFlags.NonPublic)!);
            update = serviceType.GetEvent("SkeletonUpdateStart")!;
            start = Delegate.CreateDelegate(update.EventHandlerType!, this, GetType().GetMethod(nameof(Start), BindingFlags.Instance | BindingFlags.NonPublic)!);

            var partials = (IList)source.Skeleton.GetType().GetProperty("Partials")!.GetValue(source.Skeleton)!;
            var body = partials[0]!;
            var bones = (IDictionary)body.GetType().GetProperty("Bones")!.GetValue(body)!;
            var poses = (IList)body.GetType().GetProperty("Poses")!.GetValue(body)!;
            var pose = owner.DrawnPose(source, 0);
            if (pose == null || poses.Count == 0 || !Equals(poses[0], (nint)pose))
                throw new Unavailable("The drawn character and Heels are using different skeletons.");
            (poseId, rigId) = ((nint)pose, (nint)pose->Skeleton);
            object? last = null;
            var boneIndex = boneType.GetField("Index")!;
            // ApplyBrioTransforms makes the same walk, skipping missing entries.
            for (var i = 0; i < pose->Skeleton->Bones.Length; ++i)
                if (bones[i] is { } bone)
                {
                    if ((int)boneIndex.GetValue(bone)! != i)
                        throw new Unavailable("Heels has a different bone order on this draw.");
                    last = bone;
                    if (pose->Skeleton->Bones[i].Name.String is { Length: > 0 } name)
                        joints.TryAdd(name, (i, bone));
                }
            lastBone = last ?? throw new Unavailable("Heels has no body bones for hand contact.");
        }

        public void Subscribe() => update.AddEventHandler(service, start);
        public void Unsubscribe()
        {
            waiting = false;
            update.RemoveEventHandler(service, start);
            // Heels itself clears any already-registered Visit at SkeletonUpdateEnd. It becomes inert immediately.
        }

        private void Start()
        {
            if (owner.contact != this)
                return;
            try
            {
                if (owner.CombatProblem is { } problem)
                    throw new Unavailable(problem);
                var now = owner.Current(editingTimeline: false);
                if (now.Api != source.Api || now.Actor != source.Actor || now.Id != source.Id || now.Draw != source.Draw ||
                    !ReferenceEquals(now.Skeleton, source.Skeleton) || !ReferenceEquals(now.Capability, source.Capability))
                    throw new Unavailable("The character was redrawn. Place the hand again.");
                waiting = true;
                register.Invoke(now.Capability, [visit]);
            }
            catch (Exception ex) { Failed(ex); }
        }

        private void Visit(object bone, object _)
        {
            if (!waiting || !ReferenceEquals(bone, lastBone))
                return;
            waiting = false;
            try
            {
                var pose = owner.DrawnPose(source, 0);
                if (pose == null || (nint)pose != poseId || (nint)pose->Skeleton != rigId)
                    throw new Unavailable("The body skeleton changed. Place the hand again.");
                owner.ContactFrameAt = Environment.TickCount64;
                var turns = solve();
                if (turns == null || owner.contact != this)
                    return;
                ordered.Clear();
                foreach (var (name, turn) in turns)
                {
                    if (!joints.TryGetValue(name, out var joint) || turn.LengthSquared() is not (> .000001f and < float.PositiveInfinity))
                        throw new Unavailable("The contact solve no longer fits this hand.");
                    ordered.Add((joint.Index, joint.Bone, source.Api.Stack(Quaternion.Normalize(turn))));
                }
                ordered.Sort(static (a, b) => a.Index.CompareTo(b.Index));
                var pointer = Pointer.Box(pose, typeof(hkaPose*));
                foreach (var change in ordered)
                    apply.Invoke(service, pointer, change.Bone, change.Stack);
            }
            catch (Exception ex) { Failed(ex); }
        }

        private void Failed(Exception ex)
        {
            owner.ContactProblem = ex is Unavailable ? ex.Message : "Heels could not update the hand contact.";
            if (ex is not Unavailable)
                owner.pluginLog.Warning(ex, "Applying the Heels hand contact failed.");
            owner.StopContact();
        }
    }
}
