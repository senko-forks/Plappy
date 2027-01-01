using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Plappy.Library;
using ObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;

namespace Plappy.Game;

/// <summary>
/// Partners made up in GPose or outside it: copies of you that only this client has, for the <see cref="Cast"/> to dress and delete. Lifted
/// from Instant Pose's spawner (after Brio's <c>ActorSpawnService</c>, GPL-3.0), with Brio's guard over the game's height update, which would
/// otherwise crash on such a copy in water. Framework thread only, but for the guard.
/// </summary>
internal sealed unsafe class PartnerSpawner : IDisposable
{
    // Brio's signature (GPoseService).
    private const string HeightUpdate = "48 89 74 24 10 57 48 83 EC 60 48 8B F9 0F 29 74 24 50 48 8B 49 08";
    private const uint NoSlot = 0xFFFFFFFF;
    // Only there Penumbra keeps whose copy an actor is.
    private const int FirstIndex = 200, LastIndex = 239;
    // GPose makes its own actors in the first free slots, and other plugins take the one at 201 for you: outside it, those stay free (as Slappy
    // has it).
    private const int FirstSlot = 10, Slots = 40;
    // An effect on the gear may still be drawn on another thread: outside GPose a spawn is hidden first, and deleted this much later.
    private const long Hidden = 300;
    // The game has a list of 2048 skeletons and crashes past it (seen by Slappy). What the zone brings comes first.
    private const int Crowd = 1900;

    private delegate void HeightUpdateDelegate(nint effects, float target);

    private sealed record Spawn(ushort Slot, int Index, nint Address, bool Posed)
    {
        // Absent only while Make can still roll back the freshly allocated slot.
        public SpawnIdentity? Identity;
        // When it was let go of; 0 while it is somebody's.
        public long Since;
    }

    private readonly IClientState client;
    private readonly ICondition conditions;
    private readonly IPluginLog log;
    private readonly Hook<HeightUpdateDelegate>? guard;
    private readonly List<Spawn> spawns = [];
    // For the guard, which the game may call from another thread: replaced, never changed.
    private volatile nint[] live = [];

    public PartnerSpawner(IClientState client, ICondition conditions, IGameInteropProvider interop, IPluginLog log)
    {
        (this.client, this.conditions) = (client, conditions);
        this.log = log;
        try
        {
            guard = interop.HookFromSignature<HeightUpdateDelegate>(HeightUpdate, Guarded);
            guard.Enable();
        }
        catch (Exception e)
        {
            guard?.Dispose();
            guard = null;
            log.Warning(e, "This game version doesn't have the function a spawned partner needs guarded, so none are spawned.");
        }
    }

    public string? Problem => guard == null ? "Plappy can't spawn partners in this game version yet." : client.IsGPosing || !Leaving ? null
        : client.IsPvPExcludingDen ? "Partners can't be added in PvP." : "Partners can't be added right now.";

    /// <summary>Whether partners outside GPose have to go: the game is about to clear the zone, or shows something they don't belong in.</summary>
    public bool Leaving => client.IsPvPExcludingDen || Control.GetLocalPlayer() == null || conditions.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51,
        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78);

    /// <summary>A copy of the character at <paramref name="source"/>, not drawn yet; its object index, or -1.</summary>
    public int Make(Character* source, string name)
    {
        if (Problem != null || source == null)
            return -1;
        var manager = ClientObjectManager.Instance();
        var free = NoSlot;
        for (var at = FirstSlot; !client.IsGPosing && at < Slots && free == NoSlot; at++)
            if (manager->BattleCharas[at].ObjectKind == ObjectKind.None)
                free = (uint)at;
        if (free == NoSlot && !client.IsGPosing)
            return -1;
        var slot = manager->CreateBattleCharacter(free, 0);
        if (slot == NoSlot || manager->GetObjectByIndex((ushort)slot) is var made && made == null)
            return -1;
        var spawn = new Spawn((ushort)slot, made->ObjectIndex, (nint)made, client.IsGPosing);
        // One that went by itself may have left its slot to this one.
        spawns.RemoveAll(gone => gone.Slot == spawn.Slot);
        spawns.Add(spawn);
        Changed();
        if (spawn.Index is < FirstIndex or > LastIndex)
        {
            Remove(spawn);
            return -1;
        }
        try
        {
            var character = (Character*)made;
            // The copy onto itself makes Penumbra take the actor for one of its own.
            character->CharacterSetup.CopyFromCharacter(source, CharacterSetupContainer.CopyFlags.WeaponHiding);
            character->CharacterSetup.CopyFromCharacter(character, CharacterSetupContainer.CopyFlags.None);
            character->GameObject.SetName(name);
            // The copy has no home world, and Glamourer knows nobody without one.
            if (Control.GetLocalPlayer() is var you && you != null)
                character->HomeWorld = you->HomeWorld;
            spawn.Identity = new SpawnIdentity(character->GameObject.Name, character->HomeWorld);
            Move(character, source->GameObject.Position, source->GameObject.Rotation);
            if (spawn.Posed)
                EventFramework.Instance()->EventSceneModule.EventGPoseController.AddCharacterToGPose(character);
            return spawn.Index;
        }
        catch (Exception e)
        {
            log.Warning(e, "A partner couldn't be spawned.");
            Remove(spawn);
            return -1;
        }
    }

    /// <summary>Draws a spawn once the game has it ready, or in any case when it is <paramref name="late"/>; whether it is drawn.</summary>
    public bool Draw(int index, bool late)
    {
        var character = At(index);
        if (character == null)
            return false;
        if (character->GameObject.DrawObject != null)
            return true;
        if (late || character->GameObject.IsReadyToDraw())
            character->GameObject.EnableDraw();
        return false;
    }

    /// <summary>
    /// Puts a client-side actor on a spot. Its default spot too, where the game puts it back to, and no draw offset, which Simple Heels may have
    /// copied onto it.
    /// </summary>
    public static void Move(Character* character, Vector3 at, float yaw)
    {
        character->GameObject.DrawOffset = default;
        character->GameObject.Position = at;
        character->GameObject.DefaultPosition = at;
        character->GameObject.Rotation = yaw;
        character->GameObject.DefaultRotation = yaw;
        if (character->GameObject.DrawObject == null)
            return;
        character->GameObject.DrawObject->Object.Position = at;
        character->GameObject.DrawObject->Object.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
    }

    /// <summary>
    /// Takes off the draw offset that Simple Heels copies onto a spawn in the frame after it was made, and draws it where it stands; whether it is
    /// drawn. Written directly: through the game's own call Simple Heels would keep it as the actor's.
    /// </summary>
    public bool Ground(int index)
    {
        var character = At(index);
        if (character == null || character->GameObject.DrawObject == null)
            return false;
        character->GameObject.DrawOffset = default;
        character->GameObject.DrawObject->Object.Position = character->GameObject.Position;
        // The copying may have left it out.
        character->GameObject.TargetableStatus |= ObjectTargetableFlags.IsTargetable;
        return true;
    }

    /// <summary>Makes a spawn pass for someone else: Penumbra knows a character by its name and home world.</summary>
    public bool Rename(int index, string name, ushort world)
    {
        if (spawns.Find(spawn => spawn.Index == index && spawn.Since == 0) is not { } spawn)
            return false;
        var character = Held(spawn);
        if (character == null)
            return false;
        character->GameObject.SetName(name);
        character->HomeWorld = world;
        spawn.Identity = new SpawnIdentity(character->GameObject.Name, character->HomeWorld);
        return character->GameObject.NameString == name && character->HomeWorld == world;
    }

    public Character* At(int index) => spawns.Find(spawn => spawn.Index == index && spawn.Since == 0) is { } spawn ? Held(spawn) : null;

    /// <summary>Whether a spawn is hidden already and only waits to be deleted.</summary>
    public bool Goes(int index) => spawns.Exists(spawn => spawn.Index == index && spawn.Since != 0);

    /// <summary>Whether so much is around <paramref name="you"/> that the game may have no room for another body.</summary>
    public static bool Crowded(Character* you)
    {
        var mine = ActorPlayer.Skeleton(you) == null ? null : ((CharacterBase*)you->GameObject.DrawObject)->Skeleton;
        if (mine == null)
            return false;
        // The list has an end or goes round; anything that isn't a skeleton is its end too.
        var kind = (nint)mine->VirtualTable;
        var count = 1;
        var next = mine->LinkedListNext;
        for (; next != null && next != mine && (nint)next->VirtualTable == kind && count < Crowd; next = next->LinkedListNext)
            count++;
        if (next == mine)
            return count >= Crowd;
        for (next = mine->LinkedListPrevious; next != null && next != mine && (nint)next->VirtualTable == kind && count < Crowd; next = next->LinkedListPrevious)
            count++;
        return count >= Crowd;
    }

    /// <summary>Takes a spawn away; one that went by itself is only forgotten.</summary>
    public void Remove(int index)
    {
        if (spawns.Find(spawn => spawn.Index == index && spawn.Since == 0) is not { } spawn)
            return;
        if (spawn.Posed || Leaving || Held(spawn) is var character && character == null)
        {
            Remove(spawn);
            return;
        }
        character->GameObject.DisableDraw();
        spawn.Since = Environment.TickCount64;
    }

    /// <summary>Every framework tick: deletes those that were hidden long enough, and all of them before the game clears the zone.</summary>
    public void Tick()
    {
        if (spawns.Count == 0)
            return;
        for (var i = spawns.Count - 1; i >= 0; i--)
        {
            var spawn = spawns[i];
            // Forget a vacated slot immediately, even during the delay for the renderer.
            if (spawn.Since != 0 && (Held(spawn) == null || Environment.TickCount64 - spawn.Since >= Hidden || Leaving))
                Remove(spawn);
        }
    }

    private void Clear()
    {
        foreach (var spawn in spawns.ToArray())
            Remove(spawn);
    }

    private void Remove(Spawn spawn)
    {
        spawns.Remove(spawn);
        try
        {
            var character = Held(spawn);
            if (character == null)
                return;
            if (spawn.Posed && EventFramework.Instance() is var events && events != null)
                events->EventSceneModule.EventGPoseController.RemoveCharacterFromGPose(character);
            ClientObjectManager.Instance()->DeleteObjectByIndex(spawn.Slot, 0);
        }
        catch (Exception e)
        {
            log.Warning(e, "A spawned partner couldn't be deleted.");
        }
        finally
        {
            // Only now: the guard still counts while the game deletes it.
            Changed();
        }
    }

    private void Changed() => live = [.. spawns.Select(spawn => spawn.Address)];

    // Only while its slot still holds the same actor.
    private static Character* Held(Spawn spawn)
    {
        var manager = ClientObjectManager.Instance();
        if (manager == null)
            return null;
        var character = (Character*)manager->GetObjectByIndex(spawn.Slot);
        if (character == null || (nint)character != spawn.Address || character->GameObject.ObjectIndex != spawn.Index ||
            character->GameObject.ObjectKind == ObjectKind.None)
            return null;
        return spawn.Identity == null || spawn.Identity.Matches(character->GameObject.Name, character->HomeWorld) ? character : null;
    }

    private void Guarded(nint effects, float target)
    {
        if (!client.IsGPosing && !live.Contains((nint)((EffectContainer*)effects)->OwnerObject))
            guard!.OriginalDisposeSafe(effects, target);
    }

    public void Dispose()
    {
        Clear();
        guard?.Dispose();
    }
}
