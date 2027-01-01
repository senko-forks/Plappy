using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using Plappy.Game;
using Plappy.Library;

namespace Plappy.Testing;

/// <summary>
/// Test tools for XIV Bridge, a separate dev plugin that lets Claude Code look inside the running game. Registered over Dalamud IPC only when
/// Plappy runs as a dev plugin; without the bridge nothing happens. The bridge calls <c>Plappy.XivBridge.Invoke</c> on a worker thread, and
/// everything that touches the game or Plappy hops to the framework thread, the writing of the answer included. After Instant Pose's
/// <c>Testing/BridgeTools.cs</c>.
/// </summary>
internal sealed unsafe class BridgeTools : IDisposable
{
    private const string Owner = "Plappy";
    // How long play waits for the clips to be read, which the button does by staying disabled.
    private const long ReadLimit = 20_000;

    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly Configuration config;
    private readonly Director director;
    private readonly Cast cast;
    private readonly PresetBook presets;
    private readonly LibraryStore library;
    private readonly WireMaker wires;
    private readonly PictureJob job;
    private readonly ActorPlayer player;
    private readonly PenumbraLink penumbra;
    private readonly GlamourerLink glamourer;
    private readonly SizesLink sizes;
    private readonly IObjectTable objects;
    private readonly IClientState client;
    private readonly ICallGateProvider<string, string, string> invoke;
    private readonly ICallGateSubscriber<object> ready;
    private volatile bool disposed;

    public required UiPreview Preview { private get; init; }
    public required ModLibrary Mods { private get; init; }
    public required PlayQueue Queue { private get; init; }
    public required SlappyLink Slappy { private get; init; }
    public required SlappyPanel Panel { private get; init; }

    public BridgeTools(IDalamudPluginInterface pi, IFramework framework, IPluginLog log, Configuration config, Director director, Cast cast, PresetBook presets, LibraryStore library,
        WireMaker wires, PictureJob job, ActorPlayer player, PenumbraLink penumbra, GlamourerLink glamourer, SizesLink sizes, IObjectTable objects, IClientState client)
    {
        (this.pi, this.framework, this.log, this.config, this.director, this.cast, this.presets, this.library) = (pi, framework, log, config, director, cast, presets, library);
        (this.wires, this.job, this.player, this.penumbra, this.glamourer, this.sizes, this.objects, this.client) = (wires, job, player, penumbra, glamourer, sizes, objects, client);
        invoke = pi.GetIpcProvider<string, string, string>($"{Owner}.XivBridge.Invoke");
        invoke.RegisterFunc(Invoke);
        ready = pi.GetIpcSubscriber<object>("XivBridge.Ready");
        ready.Subscribe(Register);
        Register();
    }

    private const string Tools = """
        [
          { "name": "plappy_state",
            "description": "Plappy's state: version, GPose, your and the target's object index, what plays (active, started, title, status, speedOn: timeline while the animation's speed goes on the game's timelines, clips where that function wasn't found or the game hasn't called it yet, as in the first moment after loading; people with timeline, the speed the game has their timelines at, and props, the clips on their weapons and on what an emote gives them: weapon slot, length, time and speed, and body, null while they aren't there: timelineId, baseOverride, mode, and clips, every control of the animation's own clip with time, speed, length and ease), the partners Plappy added with their stage, problem and note, every character at 200-239 (body, drawn, Penumbra parent, collection and individual assignment, draw offset, position, rotation; parent -2147483648 means Penumbra couldn't say), the partner presets (own, Instant Edit's, and the Penumbra assignments Plappy still has to take back: name, home world, previous collection) and the recent MCDF files.",
            "inputSchema": { "type": "object", "properties": {} } },
          { "name": "plappy_ui",
            "description": "Plappy's own widgets and views with made-up data, safe for screenshots, in two windows of which one is open at a time. show opens the one of the scene in front. The panel of what plays, a small window as high as its content and without a title bar: folded, move, slappy (you and one other, a DPS runs), slappy-old (a Slappy that is too old), slappy-off (DPS switched off), slappy-three (three people), open (both sections), problem (everything refused), playlist (three entries, the first one's timer runs), playlist-loop (its timer is out, and it waits for the loop), playlist-folded (closed, with a line for what is next) and starting (between two of the playlist's). The preview window: widgets (role sliders, big buttons, a card, hearts and glows), dock (below a stand-in for the library, which has the row that queues an animation), dock-playlist (nothing plays, a playlist waits to be started), dock-entries (with the popup of its entries), saved-playlists (with the popup of the saved ones) and transition (from the library to the panel). A popup opens some frames after show and closes with a click elsewhere. hide closes both. burst lets hearts fly once in widgets. transition plays the change from the start, or holds it at a moment, in the scene transition. Every action returns open, scene, seats (the role each row sits on, from 0), speed, moved (what the pad, the lever and the dial added up to: right, away and up in seconds of a full push, radians clockwise), transition (seconds into it), position and size (screen pixels of the window that is open, when it was last drawn, so ask with state after show).",
            "writes": { "action": ["show", "hide", "burst", "transition"] },
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "show", "hide", "burst", "transition"], "description": "Default state." },
              "scene": { "type": "string", "enum": ["widgets", "folded", "move", "slappy", "slappy-old", "slappy-off", "slappy-three", "open", "problem", "dock", "transition", "playlist", "playlist-loop", "playlist-folded", "starting", "dock-playlist", "dock-entries", "saved-playlists"], "description": "show: left out, the scene stays." },
              "at": { "type": "number", "description": "transition: seconds in at which it is held. Left out, it plays." },
              "roles": { "type": "integer", "description": "show: 2 to 4 rows in widgets, everyone on their own again. Left out, the sliders stay as they are." } } } },
          { "name": "plappy_animations",
            "description": "Animations of Plappy's library by name: id, name, source mod, and each role's name, mod folder and timeline key. The library holds adult mods, so search narrowly.",
            "inputSchema": { "type": "object", "required": ["search"], "properties": {
              "search": { "type": "string", "description": "Part of the name; case doesn't matter." },
              "limit": { "type": "integer", "description": "The most to list. Default 20." } } } },
          { "name": "plappy_gpose",
            "description": "Plays animations and handles partners, in GPose or outside it with you and partners only this client has (actor picks are then Plappy's own partners only). bring puts a partner in front of you outside GPose and returns state. state (default) returns what plappy_state does. play plays an animation as the Play here button does, without DPS: returns problem (null when it began; partners are still added and may fail later, see state) and state. stop ends what plays and returns state. add adds a partner: returns problem and partner, who is Ready some frames later. remove removes one partner and remove_all every one: both return state. own gives a partner a collection only they have, without redrawing them: returns collection (null when that didn't work). move moves one person of the animation that plays as the position window's gizmo does, by x, y, z (metres, world axes) and turn (radians) from where they are drawn: returns problem (null when moved) and state; person 0 is the one the others stand by. Outside GPose, person counts the ready partners in the order of state's partners instead, then you when Simple Heels can move you. speed has the animation that plays go at speed times its own: returns problem (null when it was set) and state, whose playing has speed, slowest (the slowest it can go: 1 for an emote that plays once, together with others or while speedOn is clips), speedProblem, speedNote (what to know about the speeds there are), pacedElsewhere (another plugin sets a clip's speed), elapsed (seconds by the animation's own time) and loops (goes up each time the animation begins again; a loop is only watched while the playlist has an entry).",
            "writes": { "action": ["play", "stop", "add", "remove", "remove_all", "own", "bring", "move", "speed"] },
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "play", "stop", "add", "remove", "remove_all", "own", "bring", "move", "speed"], "description": "Default state." },
              "speed": { "type": "number", "description": "speed: 1 as the mod has it; held to slowest (0.25, or 1 for some emotes that play once) to 2." },
              "person": { "type": "integer", "description": "move: whom, counted from 0 in the order the animation's people are placed (state's playing.people)." },
              "x": { "type": "number" }, "y": { "type": "number" }, "z": { "type": "number" }, "turn": { "type": "number" },
              "id": { "type": ["string", "integer"], "description": "play: the animation's id from plappy_animations. remove, own, bring: the partner's id from state." },
              "picks": { "type": "array", "items": { "type": "string" }, "description": "play: who takes each role, in the roles' order: you, actor:<object index>, copy_you, preset:<guid> or mcdf:<full path>." },
              "source": { "type": "string", "description": "add: copy_you, preset:<guid> or mcdf:<full path>." } } } },
          { "name": "plappy_solo",
            "description": "Plays one role on you alone outside GPose, as Play only on me does, with real emotes if the user has them on. state (default) returns what plappy_state does; its playing.repeats says whether what plays begins again. play returns problem (null when it began) and state. stop ends what plays and returns state.",
            "writes": { "action": ["play", "stop"] },
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "play", "stop"], "description": "Default state." },
              "id": { "type": "string", "description": "play: the animation's id from plappy_animations." },
              "role": { "type": "integer", "description": "play: your role, counted from 0. Default 0." },
              "repeat": { "type": "boolean", "description": "play: whether an emote that plays once repeats, for this play only; the user's setting stays as it is. Left out, it goes by the setting." } } } },
          { "name": "plappy_playlist",
            "description": "The playlist: what plays after the running animation, each entry with a timer. When the first entry's timer is out, it starts as the running animation loops. Every action returns problem (null when it was done), items in order (id, title, wait in seconds, added in Unix seconds, owner, mine, here: belongs in GPose or outside as you are now, away: passed over while its owner is in GPose or after someone said no, waiting: what the head waits for besides its timer, which is over by itself; it is tried again at every loop, or every 3 s with nothing playing), head (the id of the one that is next: the first that is here and not away), starting (with nothing playing, the title of the one that starts as soon as it can, else null), switchIn (seconds until the head's timer is out, 0 while it waits for the loop, null without a head or with nothing playing), atLoop, loops, clip (the looping clip's time and length in seconds, null while there is none or the playlist is empty), playing (the running animation's id), status and notice (the last the playlist gave, with its time in Unix ms). add puts an animation at the end: in GPose on the picks, outside it on the picks too when there are any (you and partners only this client has), else on you alone in role. set_wait changes an entry's timer. remove takes one out, clear all of yours. skip has the head's timer out now, and tries one again that was refused. start plays the head while nothing plays.",
            "writes": { "action": ["add", "remove", "set_wait", "skip", "start", "clear"] },
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "add", "remove", "set_wait", "skip", "start", "clear"], "description": "Default state." },
              "id": { "type": "string", "description": "add: the animation's id from plappy_animations. remove, set_wait: the entry's id." },
              "wait": { "type": "integer", "description": "add, set_wait: seconds, 0 to 86400." },
              "picks": { "type": "array", "items": { "type": "string" }, "description": "add: who takes each role, as for plappy_gpose play. Needed in GPose." },
              "role": { "type": "integer", "description": "add outside GPose: your role, counted from 0. Default 0." } } } },
          { "name": "plappy_slappy",
            "description": "Slappy & Grabby as Plappy reaches it. Every action returns problem (null when it was done), done (press: whether Slappy did anything), calls (which of Slappy's later calls were found), canPace, canDrive, rate (the animation's own speed, which Slappy is told), people (of the running animation: name, index, named: Slappy is told the rate for them, paced: Slappy sets their clip's speed or time by its own account, shows: Plappy leaves the clip to someone else), and panel, what the panel's Slappy section shows: available, dpsOn, problem, posed (GPose: anyone with anyone), people (index, name, you), running (giver, receiver, spot, mine, note: what else ending it does), speed and hearts (bits: 1 climax, 2 cum or squirt, 4 clean up, 8 push out). Outside GPose hearts is 0 in the first answer after 3 s without one: ask twice. Spots: 0 pussy, 1 butthole, 2 mouth, 3 left hand, 4 right hand, 5 breasts. speed sets Slappy's DPS speed: PUT IT BACK TO 1 at the end of a test. toggle starts a DPS between two people of the animation, or ends it when it runs. press presses a button of the heart: NEVER press 0 or 1 in a test on the user's profile, it counts in Slappy's saved statistics and is sent to pairs.",
            "writes": { "action": ["speed", "toggle", "press"] },
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "speed", "toggle", "press"], "description": "Default state." },
              "speed": { "type": "number", "description": "speed: 0 to 4, 1 as 100 %." },
              "giver": { "type": "integer", "description": "toggle, and press in GPose: an object index from people." },
              "receiver": { "type": "integer", "description": "toggle, and press in GPose: an object index from people." },
              "spot": { "type": "integer", "description": "toggle: 0 to 5." },
              "button": { "type": "integer", "description": "press: 2 clean up (in GPose of both people) or 3 push out (in GPose of the receiver)." } } } },
          { "name": "plappy_presets",
            "description": "Partner presets. lists (default) returns Penumbra's collections, Glamourer's designs and Customize+'s profiles (id and name) to pick from. keep saves one of Plappy's own presets, whole: a link left out is none. It returns problem, or the saved preset. remove deletes one of Plappy's own and returns whether it was there. keep and remove also remove a partner made from that preset.",
            "writes": { "action": ["keep", "remove"] },
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["lists", "keep", "remove"], "description": "Default lists." },
              "id": { "type": "string", "description": "The preset's guid. keep: left out for a new one. remove: needed." },
              "name": { "type": "string", "description": "keep: a first and last name, like a player's." },
              "collection": { "type": "object", "properties": { "id": { "type": "string" }, "name": { "type": "string" } }, "description": "keep: the Penumbra collection." },
              "design": { "type": "object", "properties": { "id": { "type": "string" }, "name": { "type": "string" } }, "description": "keep: the Glamourer design." },
              "profile": { "type": "object", "properties": { "id": { "type": "string" }, "name": { "type": "string" } }, "description": "keep: the Customize+ profile." } } } },
          { "name": "plappy_pictures",
            "description": "The picture job as a trial run: each animation is played as the job plays it (your copy and new partners by the settings, moved to the pictured part, the game's UI hidden meanwhile), but no picture is taken and nothing is saved. trial starts one in GPose for these animations and returns problem (null when it began). state (default) returns running, done, total, made, message, skipped (name, why) and shots: for each animation that got as far as the picture, its id, the object indexes of who played, and of every partner of Plappy's standing then; one standing without playing would be in the picture; and clips, in the order of played, the time and length in seconds of the animation's clip on each at that moment, null for one it isn't on. stop ends it.",
            "writes": { "action": ["trial", "stop"] },
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "trial", "stop"], "description": "Default state." },
              "at": { "type": "number", "description": "trial: the part of the clip to picture, 0 to 1, for this trial only, in place of the user's setting." },
              "ids": { "type": "array", "items": { "type": ["string", "integer"] }, "description": "trial: animation ids from plappy_animations, in the order to play them." } } } }
        ]
        """;

    private void Register()
    {
        try
        {
            pi.GetIpcSubscriber<string, string, object>("XivBridge.RegisterTools").InvokeAction(Owner, Tools);
            log.Debug("Registered the XIV Bridge test tools.");
        }
        catch (IpcNotReadyError)
        {
            // The bridge isn't loaded; XivBridge.Ready calls this when it is.
        }
        catch (Exception e)
        {
            log.Warning(e, "Could not register the XIV Bridge test tools.");
        }
    }

    private string Invoke(string tool, string argumentsJson)
    {
        try
        {
            var arguments = (string.IsNullOrWhiteSpace(argumentsJson) ? null : JsonNode.Parse(argumentsJson)) as JsonObject ?? [];
            return tool switch
            {
                "plappy_state" => Answer(State),
                "plappy_ui" => Answer(() => Preview.Run(arguments)),
                "plappy_animations" => Answer(() => Animations(arguments)),
                "plappy_gpose" when Text(arguments, "action") == "play" => Play(arguments),
                "plappy_gpose" => Answer(() => GPose(arguments)),
                "plappy_solo" => Answer(() => Solo(arguments)),
                "plappy_playlist" => Answer(() => Playlist(arguments)),
                "plappy_slappy" => Answer(() => SlappyState(arguments)),
                "plappy_presets" => Answer(() => Presets(arguments)),
                "plappy_pictures" => Answer(() => PictureTrial(arguments)),
                _ => throw new ArgumentException($"Plappy has no test tool '{tool}'."),
            };
        }
        catch (Exception e)
        {
            // As the result: Dalamud's IPC would hide the message behind one of its own. Also as the problem, where a script looks for why nothing
            // was done: without one there it would take this for done.
            if (e is not ArgumentException)
                log.Warning(e, $"XIV Bridge: {tool} failed.");
            return JsonSerializer.Serialize(new { problem = e.Message, error = $"{e.GetType().Name}: {e.Message}" }, JsonOptions);
        }
    }

    private T OnFramework<T>(Func<T> run) => framework.RunOnFrameworkThread(() => disposed ? throw new InvalidOperationException("Plappy is unloading.") : run()).GetAwaiter().GetResult();

    private string Answer(Func<object> run) => OnFramework(() => JsonSerializer.Serialize(run(), JsonOptions));

    private object State() => new
    {
        version = pi.Manifest.AssemblyVersion.ToString(),
        inGPose = client.IsGPosing,
        you = director.YourIndex(),
        playing = new { director.Active, director.Started, director.Title, director.Status, director.StatusIsProblem, director.PlayingId, people = director.People.Select(person => new { person.Name, person.Index, timeline = player.TimelineRate(person.Index), body = Body(person),
                props = player.PropClips(person.Index).Select(prop => new { slot = prop.Slot, length = prop.Clip.Length, time = prop.Clip.Time, speed = prop.Clip.Speed }) }),
            speedOn = player.Timed ? "timeline" : "clips", speed = director.Speed, slowest = director.SlowestNow, speedProblem = director.SpeedProblem, speedNote = director.SpeedNote, pacedElsewhere = director.PacedElsewhere, elapsed = director.Elapsed,
            loops = director.Loops, repeats = director.Repeats },
        castProblem = cast.Problem,
        partners = cast.Actors.Select(Partner),
        scene = Enumerable.Range(200, 40).Select(Actor).OfType<object>(),
        presets = new { own = presets.Own, instantEdit = presets.Others, owned = presets.Store.Owned, problem = presets.Store.Problem },
        recentMcdf = config.RecentMcdf,
    };

    private object? Body(Participant person) => player.Body(person.Index, person.Files?.Main) is not { } body ? null : new
    {
        timelineId = body.Timeline,
        baseOverride = body.Base,
        mode = body.Mode,
        clips = body.Clips.Select(clip => new { time = clip.Time, speed = clip.Speed, length = clip.Length, ease = clip.Ease }),
    };

    private static object Partner(CastActor actor) => new
    {
        id = actor.Id,
        label = actor.Label,
        name = actor.Name,
        index = actor.Index,
        address = $"0x{actor.Address:X}",
        stage = actor.Stage.ToString(),
        problem = actor.Problem,
        note = actor.Note,
        source = new { kind = actor.Source.Kind.ToString(), preset = actor.Source.Kind == CastKind.Preset ? actor.Source.Preset : (Guid?)null, file = actor.Source.File },
    };

    private object? Actor(int index)
    {
        var character = player.At(index);
        if (character == null)
            return null;
        var body = ActorPlayer.Body(character);
        var (known, assigned) = penumbra.AssignedTo(index);
        Vector3 offset = character->GameObject.DrawOffset, at = character->GameObject.Position;
        var drawn = Stage.Place(character, out var yaw);
        return new
        {
            index,
            name = objects[index]?.Name.TextValue,
            address = $"0x{(nint)character:X}",
            partner = cast.Of(index)?.Id,
            drawn = ActorPlayer.Skeleton(character) != null,
            canTakePart = body != null && director.MayPlay(index),
            race = body == null ? null : $"{body.Code} {body.Words[0]} {(body.Female ? "female" : "male")}",
            parent = penumbra.ParentOf(index, int.MinValue),
            collection = penumbra.CollectionOf(index),
            assignment = new { known, collection = assigned },
            drawOffset = Numbers(offset),
            position = Numbers(at),
            rotation = character->GameObject.Rotation,
            drawnAt = drawn is { } place ? Numbers(place) : null,
            drawnYaw = drawn == null ? (float?)null : yaw,
        };
    }

    private static float[] Numbers(Vector3 vector) => [vector.X, vector.Y, vector.Z];

    private object Animations(JsonObject arguments)
    {
        var search = Needed(arguments, "search");
        var limit = Number(arguments, "limit") ?? 20;
        var found = library.All.Where(animation => animation.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        return new
        {
            found = found.Count,
            animations = found.Take(limit).Select(animation => new
            {
                id = animation.Id,
                name = animation.Name,
                source = animation.Source,
                roles = animation.Roles.Select(role => new { name = role.Name, mod = role.Mod, key = role.Key }),
            }),
        };
    }

    // ---- GPose ----

    private object GPose(JsonObject arguments)
    {
        switch (Text(arguments, "action") ?? "state")
        {
            case "state":
                break;
            case "stop":
                director.Stop();
                break;
            case "add":
                var (added, problem) = cast.Add(Source(Needed(arguments, "source")), director.YourIndex());
                return new { problem, partner = added == null ? null : Partner(added) };
            case "remove":
                cast.Remove(Added(arguments));
                break;
            case "remove_all":
                cast.Clear();
                break;
            case "own":
                return new { collection = cast.Own(Added(arguments)) };
            case "bring":
                cast.Bring(Added(arguments));
                break;
            case "move":
                var who = Number(arguments, "person") ?? throw new ArgumentException("person is missing.");
                if (director.DrawnInGroup(who) is not { } drawn)
                    return new { problem = director.MoveProblem ?? $"The animation has no person {who}.", state = State() };
                director.MoveInGroup(who, drawn.At + new Vector3(Part(arguments, "x"), Part(arguments, "y"), Part(arguments, "z")), drawn.Yaw + Part(arguments, "turn"));
                return new { problem = (string?)null, state = State() };
            case "speed":
                if (arguments["speed"] is not JsonValue asked || !asked.TryGetValue<double>(out var speed))
                    throw new ArgumentException("speed is missing: a number.");
                var why = director.SpeedProblem;
                director.SetSpeed((float)speed);
                return new { problem = why, state = State() };
            case var other:
                throw new ArgumentException($"plappy_gpose has no action '{other}'.");
        }
        return State();
    }

    /// <summary>The picture job without its pictures: who would have been in each.</summary>
    private object PictureTrial(JsonObject arguments)
    {
        string? problem = null;
        switch (Text(arguments, "action") ?? "state")
        {
            case "state":
                break;
            case "trial":
                if (arguments["ids"] is not JsonArray ids)
                    throw new ArgumentException("ids is missing.");
                problem = job.Start(ids.Select(id => id?.ToString() ?? string.Empty), true, arguments["at"] == null ? null : Part(arguments, "at"));
                break;
            case "stop":
                job.Stop();
                break;
            case var other:
                throw new ArgumentException($"plappy_pictures has no action '{other}'.");
        }
        return new
        {
            problem,
            running = job.Running,
            done = job.Done,
            total = job.Total,
            made = job.Made,
            message = job.Message,
            skipped = job.Skipped.Select(skip => new { name = skip.Name, why = skip.Why }),
            shots = job.Shots.Select(shot => new { id = shot.Id, played = shot.Played, standing = shot.Standing, clips = shot.Clips.Select(clip => clip is var (time, length) ? new { time, length } : null) }),
        };
    }

    /// <summary>What Play only on me does.</summary>
    private object Solo(JsonObject arguments)
    {
        switch (Text(arguments, "action") ?? "state")
        {
            case "state":
                break;
            case "play":
                var animation = Known(Needed(arguments, "id"));
                bool? repeat = arguments["repeat"] is JsonValue asked && asked.TryGetValue<bool>(out var on) ? on : null;
                var problem = client.IsGPosing ? "Leave GPose first."
                    : animation.Roles.Exists(role => role.Key.Length == 0 || role.Mod.Length == 0) ? "A role has no animation yet."
                    : director.StartSolo(animation, Number(arguments, "role") ?? 0, repeat)?.Why;
                return new { problem, state = State() };
            case "stop":
                director.Stop();
                break;
            case var other:
                throw new ArgumentException($"plappy_solo has no action '{other}'.");
        }
        return State();
    }

    /// <summary>What the Play here button does. Its clips are read over some frames, so this stays on the bridge's thread and asks again.</summary>
    private string Play(JsonObject arguments)
    {
        var id = Needed(arguments, "id");
        var picks = Picks(arguments);
        for (var until = Environment.TickCount64 + ReadLimit; ; Thread.Sleep(50))
        {
            var last = Environment.TickCount64 >= until;
            var answer = OnFramework(() => Begin(id, picks) is var (begun, problem) && (begun || last)
                ? JsonSerializer.Serialize(new { problem = begun ? problem : "Its clips are still being read.", state = State() }, JsonOptions) : null);
            if (answer != null)
                return answer;
        }
    }

    /// <summary>Whether it could be tried, and then why it doesn't play, or null.</summary>
    private (bool Tried, string? Problem) Begin(string id, List<string> picks)
    {
        var animation = Known(id);
        if (job.Running)
            return (true, "Plappy is taking pictures.");
        if (animation.Roles.Count == 0 || animation.Roles.Any(role => role.Key.Length == 0 || role.Mod.Length == 0))
            return (true, "A role has no animation yet.");
        wires.Recheck(animation);
        return wires.Placed(animation) is { } placed ? (true, director.PlayCast(placed, [.. picks.Select(Pick)], null)) : (false, null);
    }

    /// <summary>The library's animation of that id. For some seconds after a load there are only the user's own.</summary>
    private PairAnimation Known(string id) => library.Find(id) ??
        throw new ArgumentException(Mods.Settled ? $"The library has no animation '{id}'." : $"The mods are still being looked through, and '{id}' isn't found yet: try again in some seconds.");

    private static List<string> Picks(JsonObject arguments) => arguments["picks"] is JsonArray list
        ? [.. list.Select(pick => pick is JsonValue value && value.TryGetValue<string>(out var text) ? text : throw new ArgumentException("Every pick must be text."))]
        : throw new ArgumentException("picks is missing.");

    private CastPick Pick(string text)
    {
        if (text == "you")
            return new CastPick.You();
        if (!text.StartsWith("actor:", StringComparison.Ordinal))
            return new CastPick.New(Source(text));
        if (!int.TryParse(text["actor:".Length..], out var index) || player.At(index) is var character && character == null)
            throw new ArgumentException($"Nobody is at '{text}'.");
        return new CastPick.Actor(index, (nint)character, cast.Of(index)?.Id);
    }

    private static CastSource Source(string text) => text switch
    {
        "copy_you" => new CastSource(CastKind.You),
        _ when text.StartsWith("preset:", StringComparison.Ordinal) => new CastSource(CastKind.Preset, Id(text["preset:".Length..])),
        _ when text.StartsWith("mcdf:", StringComparison.Ordinal) && Path.IsPathFullyQualified(text["mcdf:".Length..]) => new CastSource(CastKind.Mcdf, File: text["mcdf:".Length..]),
        _ => throw new ArgumentException($"'{text}' is no source: copy_you, preset:<guid> or mcdf:<full path>."),
    };

    private CastActor Added(JsonObject arguments)
    {
        var id = Number(arguments, "id") ?? throw new ArgumentException("id is missing: the partner's number from state.");
        return cast.Actors.FirstOrDefault(actor => actor.Id == id) ?? throw new ArgumentException($"There is no partner {id}.");
    }

    // ---- Playlist ----

    private object Playlist(JsonObject arguments)
    {
        string? problem = null;
        switch (Text(arguments, "action") ?? "state")
        {
            case "state":
                break;
            case "add":
                var id = Needed(arguments, "id");
                var animation = Known(id);
                CastPick[]? picks = client.IsGPosing || arguments["picks"] != null ? [.. Picks(arguments).Select(Pick)] : null;
                var role = picks == null ? Number(arguments, "role") ?? 0 : Math.Max(0, Array.FindIndex(picks, pick => pick is CastPick.You));
                problem = Queue.Add(new PlayRequest(id, role, new string?[animation.Roles.Count], picks) { World = picks != null && !client.IsGPosing }, animation.Name, Wait());
                break;
            case "remove":
                Queue.Remove(Entry());
                break;
            case "set_wait":
                Queue.SetWait(Entry(), Wait());
                break;
            case "skip":
                Queue.Skip();
                break;
            case "start":
                problem = Queue.Start();
                break;
            case "clear":
                Queue.Clear();
                break;
            case var other:
                throw new ArgumentException($"plappy_playlist has no action '{other}'.");
        }
        return new
        {
            problem,
            items = Queue.Items.Select(item => new { id = item.Id, title = item.Title, wait = item.Wait, added = item.Added, owner = item.OwnerName, mine = item.Mine, here = item.Here, away = item.Away, waiting = item.Waiting, without = item.Without }),
            head = Queue.Head?.Id,
            starting = Queue.Starting,
            switchIn = Queue.SwitchIn,
            atLoop = Queue.AtLoop,
            loops = director.Loops,
            clip = director.Clip is var (time, length) ? new { time, length } : null,
            playing = director.PlayingId,
            status = director.Status,
            notice = Queue.LastNotice is var (at, text) ? new { at, text } : null,
        };

        int Wait() => Number(arguments, "wait") ?? throw new ArgumentException("wait is missing: seconds.");
        string Entry() => Queue.Items.FirstOrDefault(item => item.Mine && item.Id == Needed(arguments, "id"))?.Id ?? throw new ArgumentException("The playlist has no such entry of yours.");
    }

    // ---- Slappy ----

    private object SlappyState(JsonObject arguments)
    {
        string? problem = null;
        bool? done = null;
        switch (Text(arguments, "action") ?? "state")
        {
            case "state":
                break;
            case "speed":
                if (arguments["speed"] is not JsonValue asked || !asked.TryGetValue<double>(out var speed))
                    throw new ArgumentException("speed is missing: a number.");
                Panel.SetSpeed((float)speed);
                break;
            case "toggle":
                problem = Panel.Toggle(Whole("giver"), Whole("receiver"), Whole("spot"));
                break;
            case "press":
                done = Panel.Press(Whole("button"), Number(arguments, "giver") ?? -1, Number(arguments, "receiver") ?? -1);
                break;
            case var other:
                throw new ArgumentException($"plappy_slappy has no action '{other}'.");
        }
        Panel.Look();
        return new
        {
            problem,
            done,
            current = Slappy.Loaded,
            rate = director.Speed,
            people = director.People.Select(person => new { name = person.Name, index = person.Index, named = director.Named.Contains(person.Index), paced = Slappy.Paced(person.Index), shows = player.Paced(person.Index) }),
            panel = new
            {
                available = Panel.Available,
                dpsOn = Panel.DpsOn,
                problem = Panel.Problem,
                posed = Panel.Posed,
                people = Panel.People.Select(person => new { index = person.Index, name = person.Name, you = person.You }),
                running = Panel.Running.Select(dps => new { giver = dps.Giver, receiver = dps.Receiver, spot = dps.Spot, mine = dps.Mine, note = dps.Note }),
                speed = Panel.Speed,
                hearts = Panel.Hearts,
            },
        };

        int Whole(string name) => Number(arguments, name) ?? throw new ArgumentException($"{name} is missing: a whole number.");
    }

    // ---- Presets ----

    private object Presets(JsonObject arguments)
    {
        switch (Text(arguments, "action") ?? "lists")
        {
            case "lists":
                return new { collections = Listed(penumbra.Collections()), designs = Listed(glamourer.Designs()), profiles = Listed(sizes.Profiles()) };
            case "keep":
                var preset = new PartnerPreset(Text(arguments, "id") is { } old ? Id(old) : Guid.NewGuid(), Needed(arguments, "name").Trim(), Link(arguments, "collection"), Link(arguments, "design"),
                    Link(arguments, "profile"));
                if (PartnerPreset.Problem(preset.Name, presets.Own, preset.Id, objects.LocalPlayer?.Name.TextValue) is { } problem)
                    return new { problem, preset = (PartnerPreset?)null };
                presets.Store.Keep(preset);
                cast.RemoveMade(preset.Id);
                return new { problem = presets.Store.Problem, preset };
            case "remove":
                var id = Id(Needed(arguments, "id"));
                var removed = presets.Own.Any(own => own.Id == id);
                presets.Store.Remove(id);
                cast.RemoveMade(id);
                return new { removed, problem = presets.Store.Problem };
            case var other:
                throw new ArgumentException($"plappy_presets has no action '{other}'.");
        }

        static IEnumerable<object> Listed(List<(Guid Id, string Name)> all) => all.Select(each => new { id = each.Id, name = each.Name });
    }

    private static PartnerLink? Link(JsonObject arguments, string name) => arguments[name] switch
    {
        null => null,
        JsonObject link => new PartnerLink(Id(Needed(link, "id")), Needed(link, "name")),
        _ => throw new ArgumentException($"{name} must be an object with id and name."),
    };

    // ---- Arguments ----

    private static string? Text(JsonObject arguments, string name) => arguments[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string Needed(JsonObject arguments, string name) => Text(arguments, name) is { Length: > 0 } text ? text : throw new ArgumentException($"{name} is missing.");

    private static int? Number(JsonObject arguments, string name) => arguments[name] is not JsonValue value ? null
        : value.TryGetValue<int>(out var number) || value.TryGetValue<string>(out var text) && int.TryParse(text, out number) ? number : null;

    private static float Part(JsonObject arguments, string name) => arguments[name] is JsonValue value && value.TryGetValue<double>(out var number) ? (float)number : 0;

    private static Guid Id(string text) => Guid.TryParse(text, out var id) && id != Guid.Empty ? id : throw new ArgumentException($"'{text}' is no guid.");

    public void Dispose()
    {
        disposed = true;
        try { pi.GetIpcSubscriber<string, object>("XivBridge.UnregisterTools").InvokeAction(Owner); }
        catch (IpcNotReadyError) { }
        catch (Exception e) { log.Warning(e, "Could not unregister the XIV Bridge test tools."); }
        ready.Unsubscribe(Register);
        invoke.UnregisterFunc();
    }
}
