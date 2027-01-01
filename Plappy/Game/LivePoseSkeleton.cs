using System.Numerics;
using Ape.Posing;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>Addresses are compared only. All native objects are looked up again on the current frame.</summary>
internal readonly record struct LivePoseIdentity(ushort Index, ulong ObjectId, nint Actor, nint Draw, nint Render, nint Pose, nint Rig, uint Resource, int Count);

internal readonly record struct LivePosePoint(LivePoseIdentity Identity, Vector3 Position, Matrix4x4 World, Quaternion Rotation);

/// <summary>Model is borrowed until the next ReadPose. Copy it before handing it to a worker.</summary>
internal readonly record struct LiveHandPose(LivePoseIdentity Identity, PoseRig Rig, MotionTransform[] Model, Matrix4x4 World);

/// <summary>Reads the drawn player for a LivePose edit or a shared contact. Framework thread only.</summary>
internal sealed unsafe class LivePoseSkeleton(IObjectTable objects)
{
    private ContactActor? Remote { get; init; }
    private LivePoseIdentity cached;
    private string? selected;
    private int index;
    private LivePoseIdentity rigIdentity;
    private PoseRig? poseRig;
    private MotionTransform[] sampled = [];

    public LivePoseSkeleton For(ContactActor actor) => new(objects) { Remote = actor };

    internal static IPlayerCharacter? Player(IObjectTable objects, ContactActor? actor)
    {
        if (actor == null)
            return objects.LocalPlayer is { ObjectIndex: 0, Address: not 0 } local ? local : null;
        if (actor.Index <= 0 || actor.Index >= objects.Length || actor.Address == 0 || objects[actor.Index] is not IPlayerCharacter player)
            return null;
        return player.ObjectIndex == actor.Index && player.Address == actor.Address && player.GameObjectId == actor.Id ? player : null;
    }

    public LivePosePoint? Read(string bone, int partial = 0)
    {
        var pose = Find(out var identity, out var world, partial);
        if (pose == null)
            return null;
        if (cached != identity || selected != bone)
        {
            (cached, selected, index) = (identity, bone, -1);
            for (var i = 0; i < identity.Count; i++)
                if (pose->Skeleton->Bones[i].Name.String == bone)
                {
                    index = i;
                    break;
                }
        }
        if (index < 0)
            return null;
        var model = Models(pose, identity.Count);
        if (model == null)
            return null;
        var translation = model[index].Translation;
        var at = Vector3.Transform(new Vector3(translation.X, translation.Y, translation.Z), world);
        var joint = Transform(model[index]);
        if (!float.IsFinite(at.LengthSquared()) || !LivePoseLimb.Valid(joint) ||
            !Matrix4x4.Decompose(world, out _, out var root, out _))
            return null;
        return new LivePosePoint(identity, at, world, Quaternion.Normalize(root * joint.Rotation));
    }

    private sealed class Section
    {
        public LivePoseIdentity Identity;
        public readonly List<(int Dot, int Joint, int Parent)> Links = [];
    }

    private IReadOnlyList<LivePoseBone>? catalog;
    private readonly Dictionary<int, Section> sections = [];
    private readonly Dictionary<(int Partial, string Name), int> dots = [];

    // Keep only indices across frames. Reacquire each partial once per frame, even after a redraw.
    public void Sample(IReadOnlyList<LivePoseBone> bones, Vector3[] positions, int[] parents)
    {
        if (!ReferenceEquals(bones, catalog))
        {
            sections.Clear();
            dots.Clear();
            for (var i = 0; i < bones.Count; i++)
            {
                var bone = bones[i];
                dots[(bone.Partial, bone.Name)] = i;
                if (!sections.ContainsKey(bone.Partial))
                    sections.Add(bone.Partial, new Section());
            }
            catalog = bones;
        }
        Array.Fill(positions, new Vector3(float.NaN));
        Array.Fill(parents, -1);
        foreach (var (partial, section) in sections)
        {
            var pose = Find(out var identity, out var world, partial);
            if (pose == null)
                continue;
            if (section.Identity != identity)
            {
                section.Links.Clear();
                var rig = pose->Skeleton;
                for (var i = 0; i < identity.Count; i++)
                {
                    if (rig->Bones[i].Name.String is not { } key || !dots.TryGetValue((partial, key), out var dot))
                        continue;
                    var parent = rig->ParentIndices[i];
                    var link = -1;
                    if (parent >= 0 && parent < i && rig->Bones[parent].Name.String is { } name)
                    {
                        link = dots.GetValueOrDefault((partial, name), dots.GetValueOrDefault((0, name), -1));
                    }
                    section.Links.Add((dot, i, link));
                }
                section.Identity = identity;
            }
            var model = Models(pose, identity.Count);
            if (model == null)
                continue;
            foreach (var (dot, joint, parent) in section.Links)
            {
                var p = model[joint].Translation;
                positions[dot] = Vector3.Transform(new Vector3(p.X, p.Y, p.Z), world);
                parents[dot] = parent;
            }
        }
    }

    public LivePoseLimb? Capture(string bone, LivePoseIdentity expected)
    {
        if (ReadPose() is not { } pose || pose.Identity != expected)
            return null;
        return LivePoseLimb.Create(pose.Rig, (MotionTransform[])pose.Model.Clone(), bone);
    }

    public LiveHandPose? ReadPose()
    {
        var pose = Find(out var identity, out var world);
        if (pose == null)
            return null;
        var model = Models(pose, identity.Count);
        if (model == null)
            return null;
        if (rigIdentity != identity)
        {
            rigIdentity = identity;
            poseRig = ReadRig(pose->Skeleton, identity.Count, Remote?.Name ?? "Local player");
            sampled = new MotionTransform[identity.Count];
        }
        if (poseRig == null)
            return null;
        for (var i = 0; i < sampled.Length; i++)
        {
            sampled[i] = Transform(model[i]);
            if (!LivePoseLimb.Valid(sampled[i]))
                return null;
        }
        return new LiveHandPose(identity, poseRig, sampled, world);
    }

    private static PoseRig? ReadRig(hkaSkeleton* rig, int count, string label)
    {
        var bones = new RigBone[count];
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var name = rig->Bones[i].Name.String;
            var parent = rig->ParentIndices[i];
            var rest = Transform(rig->ReferencePose[i]);
            if (string.IsNullOrEmpty(name) || !names.Add(name) || parent < -1 || parent >= i || !LivePoseLimb.Valid(rest))
                return null;
            bones[i] = new RigBone(name, parent, rest);
        }
        return new PoseRig(label, [.. bones]);
    }

    private hkaPose* Find(out LivePoseIdentity identity, out Matrix4x4 world, int partial = 0)
    {
        identity = default;
        world = default;
        var player = Player(objects, Remote);
        if (player == null || Remote != null && player.StatusFlags.HasFlag(StatusFlags.InCombat))
            return null;
        var character = (Character*)player.Address;
        var drawn = character->GameObject.DrawObject == null ? null : character->GetCharacterBase();
        if (drawn == null || drawn->GetModelType() != CharacterBase.ModelType.Human)
            return null;
        var render = drawn->Skeleton;
        if (render == null || render->PartialSkeletonCount is < 1 or > 64 || render->PartialSkeletons == null)
            return null;
        if ((uint)partial >= render->PartialSkeletonCount)
            return null;
        var section = &render->PartialSkeletons[partial];
        // LivePose's Poses[0] is the first populated slot in this partial.
        hkaPose* pose = null;
        for (var slot = 0; slot < 4 && pose == null; slot++)
            pose = section->GetHavokPose(slot);
        var rig = pose == null ? null : pose->Skeleton;
        if (rig == null || rig->Bones.Data == null || rig->Bones.Length is < 1 or > 4096 ||
            rig->ParentIndices.Data == null || rig->ParentIndices.Length != rig->Bones.Length ||
            rig->ReferencePose.Data == null || rig->ReferencePose.Length != rig->Bones.Length)
            return null;
        var root = new MotionTransform(render->Transform.Position, render->Transform.Rotation, render->Transform.Scale);
        if (!LivePoseLimb.Valid(root) || Math.Min(Math.Abs(root.Scale.X), Math.Min(Math.Abs(root.Scale.Y), Math.Abs(root.Scale.Z))) < 1e-6f)
            return null;
        world = Matrix4x4.CreateScale(root.Scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(root.Rotation)) * Matrix4x4.CreateTranslation(root.Position);
        var handle = section->SkeletonResourceHandle;
        identity = new LivePoseIdentity(character->GameObject.ObjectIndex, player.GameObjectId, (nint)character, (nint)drawn, (nint)render, (nint)pose,
            (nint)rig, handle == null ? 0 : handle->Id, rig->Bones.Length);
        return pose;
    }

    private static hkQsTransformf* Models(hkaPose* pose, int count)
    {
        var synced = pose->GetSyncedPoseModelSpace();
        return synced != null && synced->Length == count ? synced->Data : null;
    }

    private static MotionTransform Transform(in hkQsTransformf bone) => new(
        new Vector3(bone.Translation.X, bone.Translation.Y, bone.Translation.Z),
        new Quaternion(bone.Rotation.X, bone.Rotation.Y, bone.Rotation.Z, bone.Rotation.W),
        new Vector3(bone.Scale.X, bone.Scale.Y, bone.Scale.Z));
}
