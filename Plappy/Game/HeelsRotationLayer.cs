using System.Collections;
using System.Numerics;
using System.Reflection;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.Havok.Animation.Rig;
using Plappy.Sync;

namespace Plappy.Game;

internal sealed partial class HeelsPoseEditor
{
    // Both layers must match the first populated pose used by Heels for this draw.
    private unsafe hkaPose* DrawnPose(Scope source, int partial)
    {
        if (Player is not { } player || player.Address != source.Actor || player.GameObjectId != source.Id)
            return null;
        var actor = (Character*)player.Address;
        if ((nint)actor->DrawObject != source.Draw)
            return null;
        var draw = actor->GetCharacterBase();
        var skeleton = draw == null ? null : draw->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount is < 1 or > 64 || skeleton->PartialSkeletons == null ||
            (uint)partial >= skeleton->PartialSkeletonCount)
            return null;
        for (var slot = 0; slot < 4; slot++)
        {
            var pose = skeleton->PartialSkeletons[partial].GetHavokPose(slot);
            if (pose != null)
                return pose->Skeleton == null || pose->Skeleton->Bones.Data == null || pose->Skeleton->Bones.Length is < 1 or > 4096 ? null : pose;
        }
        return null;
    }

    /// <summary>Apply a transient delta when Heels visits the corresponding character bone, after its authored
    /// transforms. Never append to the actor's pose or ask Heels to save or publish these adjustments.</summary>
    private sealed unsafe class RotationLayer
    {
        private sealed class Joint(int partial, int index, string name, hkaPose* pose)
        {
            public readonly int Partial = partial, Index = index;
            public readonly string Name = name;
            public readonly nint Pose = (nint)pose, Rig = (nint)pose->Skeleton;
            public Quaternion Last;
            public object? Stack;
        }

        private readonly HeelsPoseEditor owner;
        private readonly Scope source;
        private readonly object service;
        private readonly EventInfo update;
        private readonly MethodInfo register;
        private readonly MethodInvoker apply;
        private readonly Delegate start, visit;
        private readonly Dictionary<object, Joint> joints = new(ReferenceEqualityComparer.Instance);

        public RotationLayer(HeelsPoseEditor owner, Scope source)
        {
            (this.owner, this.source) = (owner, source);
            var assembly = source.Skeleton.GetType().Assembly;
            var serviceType = assembly.GetType("LivePose.Game.Posing.SkeletonService", true)!;
            service = source.Api.FindService(serviceType) ?? throw new Unavailable("The Heels skeleton service is unavailable.");
            var boneType = assembly.GetType("LivePose.Game.Posing.Skeletons.Bone", true)!;
            var stackType = assembly.GetType("LivePose.Game.Posing.BonePoseTransformInfo", true)!;
            var snapshot = serviceType.GetMethod("ApplySnapshot", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(hkaPose*), boneType, stackType]);
            if (snapshot?.ReturnType != typeof(void))
                throw new Unavailable("This version of Heels does not support temporary rotations.");
            apply = MethodInvoker.Create(snapshot);
            register = source.Capability.GetType().GetMethod("RegisterTransitiveAction")!;
            visit = Delegate.CreateDelegate(register.GetParameters().Single().ParameterType, this,
                GetType().GetMethod(nameof(Visit), BindingFlags.Instance | BindingFlags.NonPublic)!);
            update = serviceType.GetEvent("SkeletonUpdateStart")!;
            start = Delegate.CreateDelegate(update.EventHandlerType!, this, GetType().GetMethod(nameof(Start), BindingFlags.Instance | BindingFlags.NonPublic)!);

            // Cache managed identities only. Each callback obtains and checks a fresh pose pointer before use.
            var parts = (IList)source.Skeleton.GetType().GetProperty("Partials")!.GetValue(source.Skeleton)!;
            var index = boneType.GetField("Index")!;
            var name = boneType.GetField("Name")!;
            for (var i = 0; i < parts.Count; i++)
            {
                if (parts[i] is not { } part)
                    continue;
                var pose = owner.DrawnPose(source, i);
                if (pose == null || !LivePoseCatalog.SamePose(source.Skeleton, i, (nint)pose))
                    continue;
                var bones = (IDictionary)part.GetType().GetProperty("Bones")!.GetValue(part)!;
                for (var j = 0; j < pose->Skeleton->Bones.Length; ++j)
                    if (bones[j] is { } bone && (int)index.GetValue(bone)! == j &&
                        name.GetValue(bone) is string { Length: > 0 } key && pose->Skeleton->Bones[j].Name.String == key)
                        joints[bone] = new Joint(i, j, key, pose);
            }
            if (joints.Count == 0)
                throw new Unavailable("Waiting for your LivePose skeleton.");
        }

        public bool Matches(Scope scope) => scope.Api == source.Api && scope.Actor == source.Actor && scope.Id == source.Id &&
            scope.Draw == source.Draw && ReferenceEquals(scope.Skeleton, source.Skeleton) && ReferenceEquals(scope.Capability, source.Capability);

        public void Subscribe() => update.AddEventHandler(service, start);
        public void Unsubscribe() => update.RemoveEventHandler(service, start);

        private void Start()
        {
            if (owner.layer != this || !owner.HasEdits)
                return;
            try
            {
                if (owner.CombatProblem != null || !Matches(owner.Current(editingTimeline: false)))
                {
                    owner.StopLayer();
                    return;
                }
                register.Invoke(source.Capability, [visit]);
            }
            catch (Exception ex) { Failed(ex); }
        }

        private void Visit(object bone, object _)
        {
            if (owner.layer != this || !joints.TryGetValue(bone, out var joint) ||
                !owner.edits.TryGet(joint.Partial, joint.Name, out var turn))
                return;
            try
            {
                var pose = owner.DrawnPose(source, joint.Partial);
                if (pose == null || (nint)pose != joint.Pose || (nint)pose->Skeleton != joint.Rig || joint.Index >= pose->Skeleton->Bones.Length)
                {
                    owner.StopLayer();
                    return;
                }
                if (joint.Stack == null || joint.Last != turn)
                {
                    joint.Stack = source.Api.Stack(turn);
                    joint.Last = turn;
                }
                apply.Invoke(service, Pointer.Box(pose, typeof(hkaPose*)), bone, joint.Stack);
            }
            catch (Exception ex) { Failed(ex); }
        }

        private void Failed(Exception ex)
        {
            if (ex is not Unavailable && !owner.warned)
            {
                owner.warned = true;
                owner.pluginLog.Warning(ex, "Heels could not update a temporary rotation.");
            }
            owner.StopLayer();
        }
    }
}
