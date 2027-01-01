using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Plappy.Library;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>Applies Plappy's temporary rotations over the local player's live animation.</summary>
internal sealed partial class HeelsPoseEditor(IDalamudPluginInterface pi, IObjectTable objects, IPluginLog log)
{
    private sealed class Unavailable(string message) : Exception(message);

    private sealed record Scope(Binding Api, nint Actor, ulong Id, nint Draw, object Skeleton, object Capability, object Pose,
        (ushort, ushort) Timelines, ushort FaceTimeline, bool Global);
    private sealed record Gesture(Scope Scope, LivePoseBone? Target, LivePosePoint Origin);

    private readonly ICallGateSubscriber<(int, int)> version = pi.GetIpcSubscriber<(int, int)>("LivePose.ApiVersion");
    private readonly IDalamudPluginInterface plugin = pi;
    private readonly IObjectTable players = objects;
    private readonly IPluginLog pluginLog = log;
    private Binding? binding;
    private Gesture? moving;
    private readonly LivePoseStacks edits = new();
    private RotationLayer? layer;
    private long nextBind;
    private ulong? actorId;
    private object? listedSkeleton;
    public IReadOnlyList<LivePoseBone> Bones { get; private set; } = [];
    private long nextLook;
    private string? unavailable;
    private bool warned;
    private ContactActor? Remote { get; init; }
    private IPlayerCharacter? Player => LivePoseSkeleton.Player(players, Remote);
    private string? CombatProblem => players.LocalPlayer?.StatusFlags.HasFlag(StatusFlags.InCombat) == true
        ? "Finish combat to adjust your LivePose." : Remote != null && Player?.StatusFlags.HasFlag(StatusFlags.InCombat) == true
        ? "Waiting for your partner to finish combat." : null;

    /// <summary>A separate transient contact layer for this participant.</summary>
    public HeelsPoseEditor For(ContactActor actor) => new(plugin, players, pluginLog) { Remote = actor };

    public string? Problem
    {
        get
        {
            if (CombatProblem is { } combat)
                return combat;
            if (Environment.TickCount64 >= nextLook)
            {
                nextLook = Environment.TickCount64 + 500;
                unavailable = Try(() =>
                {
                    var scope = Current();
                    if (!ReferenceEquals(listedSkeleton, scope.Skeleton))
                    {
                        Bones = LivePoseCatalog.List(scope.Skeleton);
                        listedSkeleton = scope.Skeleton;
                    }
                });
            }
            return unavailable;
        }
    }

    public bool CanUndo => edits.CanUndo;
    public bool HasEdits => edits.Changed;
    public List<SavedBoneTurn> Snapshot() => edits.Snapshot();

    public void Reset(IReadOnlyList<SavedBoneTurn>? saved = null)
    {
        moving = null;
        edits.Reset(saved);
        StopLayer();
        actorId = null;
        nextBind = nextLook = 0;
    }

    /// <summary>Rebind the preview after a redraw, even while the panel is closed.</summary>
    public void Tick()
    {
        if (!edits.Changed || CombatProblem != null)
        {
            StopLayer();
            return;
        }
        if (actorId != null && Player?.GameObjectId != actorId)
        {
            Reset();
            return;
        }
        if (Environment.TickCount64 < nextBind)
            return;
        nextBind = Environment.TickCount64 + 500;
        var problem = Try(() => Bind(Current(editingTimeline: false)));
        if (problem != null)
            StopLayer();
    }

    private void Bind(Scope scope)
    {
        if (layer?.Matches(scope) == true)
            return;
        StopLayer();
        if (actorId != null && scope.Id != actorId)
            throw new Unavailable("Your character changed.");
        var preview = new RotationLayer(this, scope);
        preview.Subscribe();
        layer = preview;
        actorId = scope.Id;
    }

    private void StopLayer()
    {
        var old = layer;
        layer = null;
        if (old != null)
            Try(old.Unsubscribe);
    }

    public string? Begin(LivePoseBone? bone = null, LivePosePoint origin = default) => Try(() =>
    {
        if (moving != null)
            throw new Unavailable("Release the current handle first.");
        if (CombatProblem is { } combat)
            throw new Unavailable(combat);
        var scope = Current();
        if (bone is { } target && (!ReferenceEquals(scope.Skeleton, listedSkeleton) || !Bones.Contains(target) ||
            !LivePoseCatalog.SamePose(scope.Skeleton, target.Partial, origin.Identity.Pose)))
            throw new Unavailable("Your skeleton changed. Select the bone again.");
        moving = new Gesture(scope, bone, origin);
        edits.Begin();
    });

    public string? Rotate(Quaternion localDelta) => moving?.Target is { } bone
        ? Apply(new Dictionary<string, Quaternion> { [bone.Name] = localDelta })
        : "Select a bone first.";

    public string? Apply(IReadOnlyDictionary<string, Quaternion> rotations) => Try(() =>
    {
        var gesture = moving ?? throw new Unavailable("Pick up the handle again.");
        Match(gesture);
        Bind(gesture.Scope);
        if (!edits.Preview(gesture.Target?.Partial ?? 0, rotations))
            throw new Unavailable("The bone has no usable rotation in this pose.");
    });

    public string? End()
    {
        var done = moving;
        moving = null;
        if (done == null)
            return null;
        var problem = Try(() => Match(done));
        edits.End(cancel: problem != null);
        return problem;
    }

    public string? Undo()
    {
        if (!CanUndo)
            return "There is no drag to undo.";
        edits.Undo();
        return null;
    }

    private void Match(Gesture gesture)
    {
        if (CombatProblem is { } combat)
            throw new Unavailable(combat);
        if (gesture.Scope != Current() || gesture.Target is { } bone &&
            !LivePoseCatalog.SamePose(gesture.Scope.Skeleton, bone.Partial, gesture.Origin.Identity.Pose))
            throw new Unavailable("The character or animation changed. Pick up the handle again.");
    }

    private unsafe Scope Current(bool editingTimeline = true, bool attachIfMissing = false)
    {
        if (Remote != null && editingTimeline)
            throw new Unavailable("Pose edits are available on your own character.");
        if (Player is not { } player)
            throw new Unavailable(Remote == null ? "Sign in on a character to use LivePose." : "Waiting for your partner to appear.");
        if (!version.HasFunction)
        {
            binding = null;
            throw new Unavailable("Enable LivePose in Simple Heels to pose your character.");
        }
        if (version.InvokeFunc().Item1 != 1)
            throw new Unavailable("This version of Heels LivePose is unsupported.");
        var character = (Character*)player.Address;
        var draw = (nint)character->DrawObject;
        if (draw == 0)
            throw new Unavailable("Waiting for your character to be drawn.");
        var manager = binding?.Manager();
        if (manager == null)
        {
            binding = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "LivePose"))
            {
                var candidate = new Binding(assembly);
                if (candidate.Manager() is not { } service)
                    continue;
                if (binding != null)
                {
                    binding = null;
                    throw new Unavailable("More than one LivePose module is active.");
                }
                (binding, manager) = (candidate, service);
            }
            if (binding == null)
                throw new Unavailable("Waiting for Heels LivePose.");
        }
        var cap = binding!.Capability(manager!, player.Address);
        if (cap == null && Remote != null && attachIfMissing)
        {
            binding.Attach(player);
            cap = binding.Capability(manager!, player.Address);
        }
        if (cap == null || binding.Ready.GetValue(cap) is not true || binding.Skeleton.GetValue(cap) is not { } skeleton)
            throw new Unavailable("Heels LivePose is waiting for your character.");
        var global = (bool)binding.Cursed.GetValue(cap)!;
        var timelines = (character->Timeline.TimelineSequencer.GetSlotTimeline(0u), character->Timeline.TimelineSequencer.GetSlotTimeline(1u));
        var face = editingTimeline && !global ? character->Timeline.TimelineSequencer.GetSlotTimeline(2u) : (ushort)0;
        if (editingTimeline && !global && (timelines == default || timelines != ((ushort, ushort))binding.Timelines.GetValue(cap)! ||
            face != (ushort)binding.FaceTimeline.GetValue(cap)!))
            throw new Unavailable("Waiting for LivePose to read this animation.");
        return new Scope(binding, player.Address, player.GameObjectId, draw, skeleton, cap, binding.Pose.GetValue(cap)!, global ? default : timelines, face, global);
    }

    private string? Try(Action action)
    {
        try { action(); return null; }
        catch (Unavailable ex) { return ex.Message; }
        catch (Exception ex)
        {
            if (!warned)
                pluginLog.Warning(ex, "Heels LivePose could not edit the local pose.");
            warned = true;
            return "Plappy could not access this version of Heels LivePose.";
        }
    }

    // Bind once to the installed module. Only the current drawn skeleton receives the rotations.
    private sealed class Binding
    {
        private readonly MethodInfo manager, capability;
        private readonly ConstructorInfo entityId, makeStack;
        private readonly Type transform;
        private readonly FieldInfo rotation;
        private readonly object propagation, disabled;
        public readonly PropertyInfo Ready, Skeleton, Pose, Timelines, FaceTimeline, Cursed;

        public Binding(Assembly assembly)
        {
            Type TypeOf(string name) => assembly.GetType("LivePose." + name, throwOnError: true)!;
            var lookup = TypeOf("LivePose").GetMethod("TryGetService", BindingFlags.Static | BindingFlags.Public)!;
            var entities = TypeOf("Entities.EntityManager");
            var id = TypeOf("Entities.Core.EntityId");
            entityId = id.GetConstructor([typeof(string)])!;
            var cap = TypeOf("Capabilities.Posing.SkeletonPosingCapability");
            manager = lookup.MakeGenericMethod(entities);
            capability = entities.GetMethod("TryGetCapabilityFromEntity")!.MakeGenericMethod(cap);
            Ready = cap.GetProperty("IsReady")!;
            Skeleton = cap.GetProperty("CharacterSkeleton")!;
            Cursed = cap.GetProperty("CursedMode")!;
            Timelines = cap.GetProperty("ActiveBodyTimelines")!;
            FaceTimeline = cap.GetProperty("ActiveFaceTimeline")!;
            Pose = cap.GetProperty("PoseInfo")!;
            var entry = TypeOf("Game.Posing.BonePoseTransformInfo");
            var components = TypeOf("Core.TransformComponents");
            propagation = Enum.Parse(components, "Position, Rotation");
            var ik = TypeOf("Game.Posing.BoneIKInfo");
            disabled = ik.GetField("Disabled")!.GetValue(null)!;
            transform = TypeOf("Core.Transform");
            rotation = transform.GetField("Rotation")!;
            makeStack = entry.GetConstructor([components, ik, transform])!;
            if (rotation.FieldType != typeof(Quaternion) || makeStack == null
                || ik.GetField("Enabled")!.GetValue(disabled) is not false)
                throw new NotSupportedException("Unrecognized LivePose stack.");
        }

        private static object? Service(MethodInfo lookup)
        {
            object?[] args = [null];
            return lookup.Invoke(null, args) is true ? args[0] : null;
        }

        public object? Manager() => Service(manager);
        public object? FindService(Type type) => Service(manager.GetGenericMethodDefinition().MakeGenericMethod(type));

        public void Attach(IPlayerCharacter player)
        {
            // The registration part of Heels' IPC SetPose. Attachment builds the actor's capabilities; Heels detaches
            // them when the character is destroyed. Its timeline, authored poses and playback stay under Heels' control.
            var assembly = manager.DeclaringType!.Assembly;
            var posed = assembly.GetType("LivePose.FakePoseService", true)!;
            var actors = assembly.GetType("LivePose.Entities.EntityActorManager", true)!;
            var fake = FindService(posed) ?? throw new Unavailable("Waiting for the Heels pose service.");
            var entities = FindService(actors) ?? throw new Unavailable("Waiting for the Heels actor service.");
            var attach = actors.GetMethod("AttachActor", [typeof(IGameObject)])!;
            var set = posed.GetMethod("SetPosed", [typeof(IGameObject), typeof(bool)])!;
            var wasPosed = (bool)posed.GetMethod("IsPosed", [typeof(IGameObject)])!.Invoke(fake, [player])!;
            try
            {
                if (!wasPosed)
                    set.Invoke(fake, [player, true]);
                attach.Invoke(entities, [player]);
            }
            finally
            {
                if (!wasPosed)
                    set.Invoke(fake, [player, false]);
            }
        }

        public object? Capability(object service, nint address)
        {
            object?[] args = [entityId.Invoke([$"actor_{address}"]), null, false, false];
            return capability.Invoke(service, args) is true ? args[1] : null;
        }

        public object Stack(Quaternion turn)
        {
            // LivePose positions and scales are additive deltas, with zero for both.
            var value = Activator.CreateInstance(transform)!;
            rotation.SetValue(value, turn);
            return makeStack.Invoke([propagation, disabled, value]);
        }
    }
}
