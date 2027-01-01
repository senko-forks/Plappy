using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;
using Plappy.Sync;

namespace Plappy.Game;

/// <summary>
/// Someone Slappy is connected to: whether its permissions let them be asked, whether they run Plappy, and the token of the animation they
/// take part in by their own account (0 for none).
/// </summary>
internal sealed record Peer(string Uid, string Name, int Index, string Policy, bool Ready, int Token)
{
    public bool Denied => Policy == "deny";
}

/// <summary>
/// Slappy's side of a shared animation: who is there, its permission for them, and the relay. Slappy checks who sends what, asks the user
/// where their permission says so, and hands on only what they allowed. Framework thread only.
/// </summary>
internal sealed class SlappyLink : IDisposable
{
    /// <summary>The oldest Slappy that Plappy works with, as told to the user. It goes by the calls that one has (<see cref="Loaded"/>).</summary>
    public const string Needs = "0.1.1934";

    private const int Version = 1;

    private readonly IPluginLog log;
    private readonly ICommandManager commands;
    private readonly ITargetManager targets;
    private readonly ICallGateSubscriber<int> version;
    private readonly ICallGateSubscriber<string> peers;
    private readonly ICallGateSubscriber<string[], int, string, string, string> send;
    private readonly ICallGateSubscriber<int[], object> holdPlace;
    private readonly ICallGateSubscriber<string, int, string, string, long, object> received;
    private readonly ICallGateSubscriber<bool> enabled;
    private readonly ICallGateSubscriber<bool> dpsOn;
    private readonly ICallGateSubscriber<int, int, bool, bool, string> dpsStart;
    private readonly ICallGateSubscriber<object> dpsStop;
    private readonly ICallGateSubscriber<List<(int, int, int)>> posed;
    private readonly ICallGateSubscriber<int, int, int, bool> pose;
    private readonly ICallGateSubscriber<int, int, int, bool> unpose;
    private readonly ICallGateSubscriber<int[], float, object> pace;
    private readonly ICallGateSubscriber<int, bool> paced;
    private readonly ICallGateSubscriber<float> speed;
    private readonly ICallGateSubscriber<float, bool> setSpeed;
    private readonly ICallGateSubscriber<List<(int, int, int, bool)>> live;
    private readonly ICallGateSubscriber<int, int, bool, bool> end;
    private readonly ICallGateSubscriber<int> heart;
    private readonly ICallGateSubscriber<float, float, object> splash;
    private (float Cum, float Squirt) pulse;
    private readonly ICallGateSubscriber<int, bool> press;
    private readonly ICallGateSubscriber<bool> groupClimax;
    private readonly ICallGateSubscriber<int, bool> climax, cleanUp, pushOut;
    private readonly ICallGateSubscriber<int[], object> guests;
    private readonly List<(int Giver, int Receiver, int Spot)> own = [];
    private bool startedDps, partnersTold;
    private long next;
    private bool warned;

    public SlappyLink(IDalamudPluginInterface pi, IPluginLog log, ICommandManager commands, ITargetManager targets)
    {
        this.log = log;
        this.commands = commands;
        this.targets = targets;
        version = pi.GetIpcSubscriber<int>("GrabbySlappy.Anim.Version");
        peers = pi.GetIpcSubscriber<string>("GrabbySlappy.Anim.Peers");
        send = pi.GetIpcSubscriber<string[], int, string, string, string>("GrabbySlappy.Anim.Send");
        holdPlace = pi.GetIpcSubscriber<int[], object>("GrabbySlappy.Anim.HoldPlace");
        enabled = pi.GetIpcSubscriber<bool>("GrabbySlappy.IsEnabled");
        dpsOn = pi.GetIpcSubscriber<bool>("GrabbySlappy.Dps.IsOn");
        dpsStart = pi.GetIpcSubscriber<int, int, bool, bool, string>("GrabbySlappy.Dps.Live.Start");
        dpsStop = pi.GetIpcSubscriber<object>("GrabbySlappy.Dps.Live.Stop");
        posed = pi.GetIpcSubscriber<List<(int, int, int)>>("GrabbySlappy.Dps.Pose.Pairs");
        pose = pi.GetIpcSubscriber<int, int, int, bool>("GrabbySlappy.Dps.Pose.Add");
        unpose = pi.GetIpcSubscriber<int, int, int, bool>("GrabbySlappy.Dps.Pose.Remove");
        pace = pi.GetIpcSubscriber<int[], float, object>("GrabbySlappy.Anim.Pace");
        paced = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Anim.Paced");
        speed = pi.GetIpcSubscriber<float>("GrabbySlappy.Dps.Speed");
        setSpeed = pi.GetIpcSubscriber<float, bool>("GrabbySlappy.Dps.SetSpeed");
        live = pi.GetIpcSubscriber<List<(int, int, int, bool)>>("GrabbySlappy.Dps.Live.Pairs");
        end = pi.GetIpcSubscriber<int, int, bool, bool>("GrabbySlappy.Dps.Live.End");
        heart = pi.GetIpcSubscriber<int>("GrabbySlappy.Heart.State");
        press = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Heart.Press");
        groupClimax = pi.GetIpcSubscriber<bool>("GrabbySlappy.Gpose.GroupClimax");
        climax = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Gpose.Actor.Climax");
        cleanUp = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Gpose.Actor.CleanUp");
        pushOut = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Gpose.Actor.PushOut");
        guests = pi.GetIpcSubscriber<int[], object>("GrabbySlappy.Actors.Guests");
        received = pi.GetIpcSubscriber<string, int, string, string, long, object>("GrabbySlappy.Anim.Received");
        received.Subscribe(OnReceived);
        // Optional. A Slappy without this event still has the same buttons.
        splash = pi.GetIpcSubscriber<float, float, object>("GrabbySlappy.Heart.Splash");
        splash.Subscribe(OnSplash);
    }

    /// <summary>Whether a Slappy that Plappy works with was loaded at the last <see cref="Tick"/>.</summary>
    public bool Ready { get; private set; }

    /// <summary>
    /// The same this very moment: one loaded anew has forgotten every animation. An older Slappy doesn't count; <c>Actors.Guests</c> came
    /// last of every call Plappy makes.
    /// </summary>
    public bool Loaded => version.HasFunction && guests.HasAction;

    /// <summary>Whether DPS is switched on in Slappy.</summary>
    public bool DpsOn { get; private set; }

    /// <summary>The user's own id at Slappy's relay; null while it isn't connected.</summary>
    public string? Self { get; private set; }

    public IReadOnlyList<Peer> Peers { get; private set; } = [];

    /// <summary>How often Slappy was asked for <see cref="Peers"/>: they are up to a second old.</summary>
    public int Asked { get; private set; }

    /// <summary>From whom, the token, what (<c>data</c>, <c>declined</c> or <c>gone</c>), the packet, and their clock when it was sent (Unix ms).</summary>
    public event Action<string, int, string, string, long>? Received;

    /// <summary>Asks Slappy again every second; it also tells Slappy that Plappy is here.</summary>
    public void Tick(long now)
    {
        if (now < next)
            return;
        next = now + 1000;
        Asked++;
        // Asked first: without Slappy each call would throw.
        Ready = Loaded && Call(version.InvokeFunc, 0) == Version;
        DpsOn = Ready && Call(dpsOn.InvokeFunc, false);
        Self = null;
        Peers = [];
        if (!Ready)
            return;
        try
        {
            using var document = JsonDocument.Parse(Call(peers.InvokeFunc, "{}"));
            Self = document.RootElement.TryGetProperty("self", out var self) && self.GetString() is { Length: > 0 } uid ? uid : null;
            if (document.RootElement.TryGetProperty("peers", out var list))
                Peers = [.. list.EnumerateArray().Select(peer => new Peer(peer.GetProperty("uid").GetString()!, peer.GetProperty("name").GetString()!, peer.GetProperty("index").GetInt32(),
                    peer.GetProperty("policy").GetString()!, peer.GetProperty("ready").GetBoolean(), peer.GetProperty("token").GetInt32()))];
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            log.Warning(e, "Slappy's list of people couldn't be read.");
        }
    }

    /// <summary>Tells <paramref name="uids"/> a packet until the next one under the same token; an empty one ends it. Why not, or null.</summary>
    public string? Send(string[] uids, int token, string title, string packet) =>
        Call(() => send.InvokeFunc(uids, token, title, packet), "Slappy & Grabby isn't running.") is { Length: > 0 } why ? why : null;

    /// <summary>The partners Plappy added outside GPose, told every tick while there are any: Slappy treats them as actors of its own then.</summary>
    public void Partners(int[] indexes)
    {
        if (indexes.Length == 0 && !partnersTold)
            return;
        partnersTold = indexes.Length > 0;
        if (Loaded)
            Call(() => { guests.InvokeAction(indexes); return true; }, false);
    }

    /// <summary>
    /// The actors Plappy times and places, so Slappy leaves them alone, but for its speed and its climax; asked again while it lasts. False
    /// without Slappy, and nothing is held.
    /// </summary>
    public bool Hold(int[] indexes)
    {
        // Asked every tick while something plays: without Slappy each call would throw.
        if (!Loaded)
            return false;
        return Call(() => { holdPlace.InvokeAction(indexes); return true; }, false);
    }

    /// <summary>
    /// How fast the animation has these actors go, out of those <see cref="Hold"/> holds; told again with each of those. Slappy's own speed
    /// goes on top of it, and it is what Slappy puts back. For one that isn't named, that is the speed Slappy found.
    /// </summary>
    public void Pace(int[] named, float rate)
    {
        if (Loaded)
            Call(() => { pace.InvokeAction(named, rate); return true; }, false);
    }

    /// <summary>Whether Slappy sets the speed or the time of an actor's clip now, by its own account; false also when it can't say.</summary>
    public bool Paced(int index) => Loaded && Call(() => paced.InvokeFunc(index), false);

    /// <summary>Gives every actor back to Slappy, and has it forget the animation's speed first.</summary>
    public void LetGo()
    {
        Pace([], 1);
        Hold([]);
    }

    /// <summary>
    /// Starts a DPS between you and <paramref name="partner"/>, theirs into you when you <paramref name="receive"/>. Their Slappy asks them by its
    /// own DPS permission; yours asks you as well when <paramref name="ask"/> says it wasn't your idea. Why not, or null.
    /// </summary>
    public string? StartDps(int partner, int spot, bool receive, bool ask)
    {
        startedDps = true;
        return Call(() => dpsStart.InvokeFunc(partner, spot, receive, ask), "Slappy & Grabby is missing or too old.") is { Length: > 0 } why ? why : null;
    }

    /// <summary>Poses a DPS between two GPose actors, or outside with <see cref="Partners"/>; why not, or null. One the user already posed stays theirs.</summary>
    public string? PoseDps(int giver, int receiver, int spot)
    {
        if (!Call(dpsOn.InvokeFunc, false))
            return "it's switched off in Slappy & Grabby.";
        if (Call(posed.InvokeFunc, []).Contains((giver, receiver, spot)))
            return null;
        if (!Call(() => pose.InvokeFunc(giver, receiver, spot), false))
            return "Slappy & Grabby didn't take it.";
        own.Add((giver, receiver, spot));
        var now = Call(posed.InvokeFunc, []);
        return own.RemoveAll(pair => !now.Contains(pair)) > 0 ? "one of them ended another. Unless both are players, Slappy & Grabby has whoever gives in one place at a time." : null;
    }

    /// <summary>The same because the user wants this very one: another that ends for it is no problem then.</summary>
    public string? PoseByHand(int giver, int receiver, int spot)
    {
        var why = PoseDps(giver, receiver, spot);
        return own.Contains((giver, receiver, spot)) ? null : why;
    }

    /// <summary>Ends a posed DPS, whoever posed it; why not, or null.</summary>
    public string? UnposeDps(int giver, int receiver, int spot)
    {
        own.Remove((giver, receiver, spot));
        return Call(() => unpose.InvokeFunc(giver, receiver, spot), false) ? null : Over;
    }

    /// <summary>
    /// Ends the DPS between you and <paramref name="partner"/> at a spot, theirs into you when you <paramref name="receive"/>, whoever began it;
    /// why not, or null.
    /// </summary>
    public string? EndDps(int partner, int spot, bool receive) => Call(() => end.InvokeFunc(partner, spot, receive), false) ? null : Over;

    /// <summary>The live Start gate takes paired players only. A hand command starts on yourself when there's no target.</summary>
    public string? StartSelfDps(int spot)
    {
        if (!Call(enabled.InvokeFunc, false))
            return "Slappy & Grabby is disabled.";
        if (!Call(dpsOn.InvokeFunc, false))
            return "DPS is off in Slappy & Grabby.";
        const string refused = "Slappy & Grabby couldn't start Self DPS.";
        return Call<string?>(() =>
        {
            var target = targets.Target;
            try
            {
                if (target != null)
                    targets.Target = null;
                return targets.Target == null && commands.ProcessCommand(spot == SlappyPanel.LeftHand ? "/slappy top lhand" : "/slappy top rhand") ? null : refused;
            }
            finally
            {
                if (target != null)
                    targets.Target = target;
            }
        }, refused);
    }

    public bool OpenDpsSettings() => Call(() => commands.ProcessCommand("/slappy dps"), false);

    private const string Over = "it isn't running any more.";

    /// <summary>The DPS posed in GPose or with partners, by object index.</summary>
    public List<(int Giver, int Receiver, int Spot)> PosedPairs() => Call(posed.InvokeFunc, []);

    /// <summary>The DPS that run with you in them, out of GPose, by object index, and whether they were begun here.</summary>
    public List<(int Giver, int Receiver, int Spot, bool Mine)> LivePairs() => Call(live.InvokeFunc, []);

    /// <summary>Slappy's DPS speed, 1 as 100 %.</summary>
    public float DpsSpeed() => Call(speed.InvokeFunc, 1);

    public bool SetDpsSpeed(float to) => Call(() => setSpeed.InvokeFunc(to), false);

    /// <summary>Which of the heart's buttons can be pressed outside GPose, one bit each. Slappy only works it out while it is asked for.</summary>
    public int HeartState() => Call(heart.InvokeFunc, 0);

    private void OnSplash(float cum, float squirt) => pulse = (Math.Max(cum, pulse.Cum), Math.Max(squirt, pulse.Squirt));

    public (float Cum, float Squirt) TakeSplash()
    {
        var result = pulse;
        pulse = default;
        return result;
    }

    public bool PressHeart(int button) => Call(() => press.InvokeFunc(button), false);

    /// <summary>In GPose, everyone in a DPS comes together.</summary>
    public bool GroupClimax() => Call(groupClimax.InvokeFunc, false);

    public bool Climax(int actor) => Call(() => climax.InvokeFunc(actor), false);

    public bool CleanUp(int actor) => Call(() => cleanUp.InvokeFunc(actor), false);

    public bool PushOut(int actor) => Call(() => pushOut.InvokeFunc(actor), false);

    /// <summary>Ends every DPS started from here.</summary>
    public void StopDps()
    {
        if (startedDps)
            Call(() => { dpsStop.InvokeAction(); return true; }, false);
        startedDps = false;
        foreach (var (giver, receiver, spot) in own)
            Call(() => unpose.InvokeFunc(giver, receiver, spot), false);
        own.Clear();
    }

    private void OnReceived(string uid, int token, string kind, string data, long sentAt) => Received?.Invoke(uid, token, kind, data, sentAt);

    private T Call<T>(Func<T> call, T without)
    {
        try { return call(); }
        catch (IpcNotReadyError) { return without; }
        catch (Exception e)
        {
            if (!warned)
                log.Warning(e, "A call to Slappy failed.");
            warned = true;
            return without;
        }
    }

    public void Dispose()
    {
        Partners([]);
        splash.Unsubscribe(OnSplash);
        received.Unsubscribe(OnReceived);
    }
}

/// <summary>Your own temporary offset in Simple Heels, which its sync carries to everyone who sees you.</summary>
internal sealed class HeelsLink(IDalamudPluginInterface pi, ICommandManager commands)
{
    private readonly ICallGateSubscriber<string> you = pi.GetIpcSubscriber<string>("SimpleHeels.GetLocalPlayer");

    private bool ready;
    private long nextLook;

    /// <summary>Whether Simple Heels is loaded, looked up once a second: Dalamud copies its list of plugins each time.</summary>
    public bool Ready
    {
        get
        {
            if (Environment.TickCount64 is var now && now >= nextLook)
                (ready, nextLook) = (pi.InstalledPlugins.Any(plugin => plugin is { InternalName: "SimpleHeels", IsLoaded: true }), now + 1000);
            return ready;
        }
    }

    /// <summary>Whether an offset of Plappy's is on.</summary>
    public bool Set { get; private set; }

    /// <summary>The height your shoes give you in an emote (its mode and pose), or standing; an offset takes the place of it.</summary>
    public float HeightIn((uint Mode, byte Pose)? emote)
    {
        try { return HeelsReport.Height(you.InvokeFunc(), emote); }
        catch (IpcError) { return 0; }
    }

    /// <summary>Puts an offset on, never farther than <see cref="LineUp.Clamp"/> lets it; the command, for the log.</summary>
    public string Put(Vector3 offset, float turn)
    {
        offset = LineUp.Clamp(offset);
        var command = string.Create(CultureInfo.InvariantCulture,
            $"/heels temp set height {offset.Y:0.#####} forward {offset.Z:0.#####} left {offset.X:0.#####} rotate {(float.IsFinite(turn) ? turn : 0):0.###} silent");
        Set = commands.ProcessCommand(command);
        return command;
    }

    /// <summary>Takes any temporary offset off, also one the user set there; the command, for the log.</summary>
    public string Clear()
    {
        const string command = "/heels temp reset";
        Set = false;
        commands.ProcessCommand(command);
        return command;
    }
}

/// <summary>Glamourer's designs and looks, for the partners Plappy adds in GPose.</summary>
internal sealed class GlamourerLink(IDalamudPluginInterface pi, IPluginLog log)
{
    private const int ApiMajor = 1, Success = 0, NothingDone = 1;
    // Glamourer.Api's ApplyFlag: equipment and customization, kept on through a redraw.
    private const ulong Flags = 2 | 4;
    private const ushort AnyWorld = ushort.MaxValue;

    private readonly ICallGateSubscriber<(int, int)> version = pi.GetIpcSubscriber<(int, int)>("Glamourer.ApiVersion.V2");
    private readonly ICallGateSubscriber<Dictionary<Guid, string>> designs = pi.GetIpcSubscriber<Dictionary<Guid, string>>("Glamourer.GetDesignList.V2");
    private readonly ICallGateSubscriber<Guid, int, uint, ulong, int> apply = pi.GetIpcSubscriber<Guid, int, uint, ulong, int>("Glamourer.ApplyDesign");
    private readonly ICallGateSubscriber<int, uint, (int, string?)> state = pi.GetIpcSubscriber<int, uint, (int, string?)>("Glamourer.GetStateBase64");
    private readonly ICallGateSubscriber<object, int, uint, ulong, int> put = pi.GetIpcSubscriber<object, int, uint, ulong, int>("Glamourer.ApplyState");
    private readonly ICallGateSubscriber<string, ushort, uint, int> forget = pi.GetIpcSubscriber<string, ushort, uint, int>("Glamourer.DeletePlayerState");
    private readonly ICallGateSubscriber<int, uint, (int, JObject?)> read = pi.GetIpcSubscriber<int, uint, (int, JObject?)>("Glamourer.GetState");

    public bool Ready
    {
        get
        {
            try { return version.HasFunction && version.InvokeFunc().Item1 == ApiMajor; }
            catch (IpcError) { return false; }
        }
    }

    public List<(Guid Id, string Name)> Designs()
    {
        try { return Ready ? [.. designs.InvokeFunc().Select(pair => (pair.Key, pair.Value)).OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)] : []; }
        catch (IpcError e)
        {
            log.Warning(e, "Could not list Glamourer's designs.");
            return [];
        }
    }

    public bool Apply(int index, Guid design) => Try(() => apply.InvokeFunc(design, index, 0, Flags), "apply a Glamourer design") is Success or NothingDone;

    /// <summary>What Glamourer has an actor look like; null when it doesn't know them.</summary>
    public string? State(int index)
    {
        string? found = null;
        Try(() =>
        {
            (var code, found) = state.InvokeFunc(index, 0);
            return code;
        }, "read a Glamourer state");
        return found is { Length: > 0 } ? found : null;
    }

    public bool Put(int index, string look) => Try(() => put.InvokeFunc(look, index, 0, Flags), "apply a Glamourer state") is Success or NothingDone;

    /// <summary>
    /// The race, sex and body type Glamourer has an actor drawn with; null when it doesn't know them, or they aren't human. The game's own record
    /// of the actor doesn't show these: Glamourer changes only what is drawn.
    /// </summary>
    public (byte Race, byte Sex, byte Body)? Body(int index)
    {
        JObject? found = null;
        var code = Try(() =>
        {
            (var answer, found) = read.InvokeFunc(index, 0);
            return answer;
        }, "read a Glamourer state");
        if (code != Success || found?["Customize"] is not JObject look)
            return null;
        return Part("Race") is { } race && Part("Gender") is { } sex && Part("BodyType") is { } body ? (race, sex, body) : null;

        byte? Part(string name) => look[name]?["Value"] is { Type: JTokenType.Integer } value ? (byte)(int)value : null;
    }

    /// <summary>Drops what Glamourer keeps for a name, which it would put on the next actor called that.</summary>
    public void Forget(string name) => Try(() => forget.InvokeFunc(name, AnyWorld, 0), "drop a Glamourer state");

    private int Try(Func<int> call, string what)
    {
        try { return Ready ? call() : -1; }
        catch (IpcError e)
        {
            log.Warning(e, $"Could not {what}.");
            return -1;
        }
    }
}

/// <summary>Customize+ tracks copies separately from Penumbra. Only presets and MCDF actors need temporary profiles.</summary>
internal sealed class SizesLink(IDalamudPluginInterface pi, IPluginLog log)
{
    private readonly ICallGateSubscriber<int, int, int> parent = pi.GetIpcSubscriber<int, int, int>("CustomizePlus.GameState.SetCutsceneParentIndex");
    private readonly ICallGateSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>> list =
        pi.GetIpcSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>>("CustomizePlus.Profile.GetList");
    private readonly ICallGateSubscriber<Guid, (int, string?)> read = pi.GetIpcSubscriber<Guid, (int, string?)>("CustomizePlus.Profile.GetByUniqueId");
    private readonly ICallGateSubscriber<ushort, string, (int, Guid?)> put = pi.GetIpcSubscriber<ushort, string, (int, Guid?)>("CustomizePlus.Profile.SetTemporaryProfileOnCharacter");
    private readonly ICallGateSubscriber<Guid, int> delete = pi.GetIpcSubscriber<Guid, int>("CustomizePlus.Profile.DeleteTemporaryProfileByUniqueId");

    /// <summary>The user's profiles, by name.</summary>
    public List<(Guid Id, string Name)> Profiles() =>
        Call(() => list.InvokeFunc().Select(profile => (profile.Item1, profile.Item2)).OrderBy(profile => profile.Item2, StringComparer.OrdinalIgnoreCase).ToList(), []);

    /// <summary>Index zero is the local player even when the source of the copy is their GPose actor.</summary>
    public bool FollowPlayer(int index) => !parent.HasFunction || Call(() => parent.InvokeFunc(index, 0) == 0, false);

    /// <summary>One of the user's profiles; null when it is gone.</summary>
    public string? Read(Guid profile) => Call(() => read.InvokeFunc(profile) is (0, { Length: > 0 } found) ? found : null, null);

    public Guid? Put(int index, string profile) => Call(() => put.InvokeFunc((ushort)index, profile) is (0, var id) ? id : null, null);

    public void Delete(Guid id) => Call(() => delete.InvokeFunc(id), 0);

    private T Call<T>(Func<T> call, T without)
    {
        try { return call(); }
        catch (IpcNotReadyError) { return without; }
        catch (IpcError e)
        {
            log.Warning(e, "A call to Customize+ failed.");
            return without;
        }
    }
}
