using System.Numerics;
using Dalamud.Bindings.ImGui;
using LinkUi;
using Plappy.Game;
using Plappy.Sync;
using Plappy.Windows.Fancy;

namespace Plappy.Windows;

/// <summary>Between what plays and the windows that show it: fills their state from the director each frame, and does what the user asks for in them.</summary>
internal sealed class PlayingControl
{
    // Metres a second with the pad or the lever pushed all the way, and what Shift leaves of it.
    private const float Pace = .5f, Slowly = .25f;
    // How far someone's place may be ahead of where they are drawn: it is stopped at the end of what Simple Heels reaches, or a frame late.
    private const float Ahead = .3f;
    // How long it is shown why a DPS didn't start or end, in milliseconds.
    private const long RefusedFor = 7000;

    private readonly Director director;
    private readonly SlappyPanel slappy;
    private readonly PictureJob job;
    private readonly PositionWindow position;
    private readonly QueueControl queue;
    private ViewSwitch? views;
    // What of the playlist's starts, and what the panel is headed meanwhile.
    private (string? Of, string Title) starting = (null, string.Empty);

    // For whom the names were made, and when they are looked at again.
    private (int Run, int People, bool Group, bool Shared, int Ready, bool Self, bool Started) castFor;
    private long nextCast;
    // When it is looked at again whether the speed can be set and who sets the pace, which goes through everyone each time.
    private long nextPace;
    private (bool Started, bool BySlappy) paced;
    // When a DPS didn't start or end.
    private long refused;
    // Keep the drag with the same person in the same run, also when the next animation has the same title or no library id.
    private (int Who, Vector3 At, float Yaw, int Run, bool Shared, int? CastKey)? held;
    // Whether what is held was for the animation before, and has to be let go first.
    private bool spent;

    private readonly Configuration config;
    private readonly Action save;

    public PlayingControl(Configuration config, Action save, Director director, SlappyPanel slappy, PictureJob job, PositionWindow position, QueueControl queue)
    {
        (this.config, this.save) = (config, save);
        (this.director, this.slappy, this.job, this.position, this.queue) = (director, slappy, job, position, queue);
        State = new PlayingState { MinSpeed = Director.MinSpeed, MaxSpeed = Director.MaxSpeed, Queue = queue.State };
        Panel = new PlayingWindow("Plappy: now playing###plappy-playing", LibraryWindow.Id, State, Curtain, Act);
    }

    public PlayingState State { get; }

    public Curtain Curtain { get; } = new();

    public PlayingWindow Panel { get; }

    /// <summary>
    /// Whether an animation plays that isn't one of the picture job's, which plays them all in turn. From one of the playlist's to the next
    /// it goes on, also while nothing does for a moment.
    /// </summary>
    public bool Plays => views is { Plays: true };

    /// <summary>Whether the library has the dock: for what plays, or for a playlist that waits to be started.</summary>
    public bool Docked => Plays || State.Queue.Items.Count > 0 && !job.Running;

    /// <summary>Whether a window is open that shows how it goes, also how it ended.</summary>
    public bool Seen => views is { Seen: true } || Panel.IsOpen && (director.Active || Coming != null);

    /// <summary>What starts next with nothing playing, of the user's playlist or a partner's, or null.</summary>
    private string? Coming => queue.Starting ?? director.SwitchingTo;

    /// <summary>The window that <see cref="Panel"/> takes turns with.</summary>
    public void Attach(ToolWindow library) => views = new ViewSwitch(new ViewPair(library, Panel, Curtain));

    public void Toggle() => views?.Toggle();

    /// <summary>After the user started an animation in the library: on to the panel, also when another one played before.</summary>
    public void Began()
    {
        if (Plays && director.Active)
            views!.Begin();
    }

    /// <summary>Every frame before the windows are drawn, also while they are closed.</summary>
    public void Frame()
    {
        views?.Frame((director.Active || Coming != null) && !job.Running, director.Joined ? director.Run : null);
        if (held is { } it && (it.Run != director.Run || it.Shared != director.SharedMovement || it.Who != position.Who || it.CastKey != CastKey(it.Who)))
        {
            LetGo();
            spent = true;
        }
        queue.Fill();
        State.Plays = Plays;
        if (Plays)
            Fill();
        Panel.View.Drops.Receive(director.Run, Plays && Panel.IsOpen && slappy.CanSplash, slappy.TakeSplash());
        if (Plays && Panel.IsOpen && Panel.View.ShowsSlappy)
            FillSlappy();
    }

    public void Act(in PlayingActions did)
    {
        if (!did.Held)
        {
            LetGo();
            spent = false;
        }
        queue.Act(did.Queue);
        // A window can still be there for the rest of a frame after the end.
        if (!Plays)
            return;
        if (did.Stop)
        {
            LetGo();
            director.Stop();
            return;
        }
        did.Switch(views!);
        // Slappy's goes on top of the animation's.
        if (did.Speed is { } speed && State.BySlappy)
            slappy.SetSpeed(speed / director.Speed);
        else if (did.Speed is { } own)
            director.SetSpeed(own);
        if (did.Who is { } who)
            position.Who = who;
        if (did.Handles)
            position.ToggleMode(false);
        if (did.LockMovement && director.MovementLockProblem == null)
        {
            config.LockMovement = !config.LockMovement;
            save();
        }
        if (did.KeepPositions)
        {
            config.KeepPositions = !config.KeepPositions;
            if (!config.KeepPositions)
                director.ClearKeptPositions();
            save();
        }
        if (did.LivePose)
            position.ToggleMode(true);
        position.Do(did.Place);
        SetSensitivity(did);
        if (did.Dps is var (giver, receiver, spot))
            (State.Slappy.Refused, refused) = (slappy.Toggle(giver, receiver, spot), Environment.TickCount64);
        if (did.DpsSettings)
            (State.Slappy.Refused, refused) = (slappy.OpenDpsSettings() ? null : "Slappy & Grabby couldn't open its DPS settings.", Environment.TickCount64);
        if (did.Heart is var (button, gives, receives))
        {
            var pressed = slappy.Press(button, gives, receives);
            if (pressed && button == 2)
                Panel.View.Drops.Clear();
        }
        if (did.Held && !spent)
            Move(did);
    }

    /// <summary>Slappy's section, only while it is there to be seen.</summary>
    private void FillSlappy()
    {
        var state = State.Slappy;
        (state.Available, state.DpsOn, state.Problem, state.Posed) = (slappy.Available, slappy.DpsOn, slappy.Problem, slappy.Posed);
        // The lists are made anew with every answer and not changed after.
        (state.People, state.Running, state.Hearts) = (slappy.People, slappy.Running, slappy.Hearts);
        if (state.Refused != null && Environment.TickCount64 - refused >= RefusedFor)
            state.Refused = null;
    }

    private void Fill()
    {
        var group = director.Grouped;
        var shared = director.SharedMovement;
        var current = (director.Run, director.People.Count, group, shared, director.ReadyRevision, group && director.CanMoveSelf, director.Started);
        if (castFor != current || Environment.TickCount64 >= nextCast)
        {
            castFor = current;
            nextCast = Environment.TickCount64 + 1000;
            State.Movable = group || shared ? director.MoveNames : ["You"];
            State.PickProblems = shared ? new string?[State.Movable.Count] : [];
            State.Cast = string.Join(", ", group ? director.GroupNames : director.People.Select(person => person.Name));
        }
        for (var i = 0; i < State.PickProblems.Length; i++)
            State.PickProblems[i] = director.PickProblem(i);
        if (position.Who >= State.Movable.Count)
            position.Who = 0;
        State.Title = director.Title ?? string.Empty;
        State.Elapsed = director.Started ? director.Elapsed : null;
        (State.Status, State.StatusIsProblem) = (director.Status, director.StatusIsProblem);
        // Nothing plays between two of the playlist's, and what the director last said was about the one before.
        if (!director.Active && Coming is { } next)
        {
            if (starting.Of != next)
                starting = (next, $"Starting {next}");
            (State.Title, State.Cast, State.Status, State.StatusIsProblem) = (starting.Title, string.Empty, string.Empty, false);
        }
        State.Who = group || shared ? position.Who : 0;
        State.Sensitivity = config.MoveSensitivity;
        State.MoveProblem = director.MoveProblem;
        State.Places = position.Places;
        State.Handles = position.IsOpen && !position.Posing;
        State.KeepPositions = config.KeepPositions;
        State.LockMovement = config.LockMovement;
        State.MovementLockProblem = director.MovementLockProblem;
        State.LivePose = position.Posing;
        // For the speed, also with Slappy's section closed. Not with every window closed: Slappy has to work it out each time it is asked.
        if (Seen)
            slappy.Look();
        State.BySlappy = slappy.Paces;
        State.Speed = director.Speed * (State.BySlappy ? slappy.Speed : 1);
        if (Environment.TickCount64 >= nextPace || paced != (director.Started, State.BySlappy))
        {
            (nextPace, paced) = (Environment.TickCount64 + 200, (director.Started, State.BySlappy));
            (State.SpeedProblem, State.PacedElsewhere) = (director.Active ? director.SpeedProblem : "The animation hasn't started yet.", director.PacedElsewhere);
            (State.MinSpeed, State.MaxSpeed, State.SpeedNote) = (director.SlowestNow, Director.MaxSpeed, director.SpeedNote);
            // What the animation's own speed can't be set for doesn't matter to Slappy's. On top of a very slow one it doesn't get as far.
            if (State.BySlappy)
                (State.MinSpeed, State.MaxSpeed, State.SpeedProblem, State.SpeedNote) = (0, Math.Min(Director.MaxSpeed, SlappyPanel.Fastest * director.Speed), null, null);
        }
        if ((held is { } now ? now.Yaw : director.DrawnFor(State.Who)?.Yaw) is { } yaw)
            State.Facing = Facing(yaw);
    }

    public void SetSensitivity(in PlayingActions did)
    {
        if (did.Sensitivity is { } sensitivity)
            config.MoveSensitivity = sensitivity;
        if (did.SensitivitySet)
            save();
    }

    public static float Facing(float yaw)
    {
        if (Ground() is not var (right, away))
            return 0;
        var looks = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
        return MathF.Atan2(Vector3.Dot(looks, right), Vector3.Dot(looks, away));
    }

    private int? CastKey(int who) => director.Grouped ? director.KeyOf(who) : null;

    /// <summary>Has whoever is picked go where the pad, the lever and the dial say, as far as this frame takes them.</summary>
    private void Move(in PlayingActions did)
    {
        if (director.MoveProblem != null || director.DrawnFor(State.Who) is not { } drawn)
        {
            LetGo();
            return;
        }
        var target = held is { } before && before.Who == State.Who ? (before.At, before.Yaw) : drawn;
        if (Step(did, drawn.At, ref target))
            director.MoveSelected(State.Who, target.At, target.Yaw);
        held = (State.Who, target.At, target.Yaw, director.Run, director.SharedMovement, CastKey(State.Who));
    }

    /// <summary>One frame of the same camera-relative drag in the panel and the small overlay.</summary>
    public bool Step(in PlayingActions did, Vector3 drawn, ref (Vector3 At, float Yaw) target)
    {
        if ((did.Push == Vector2.Zero && did.Lift == 0 && did.Turn == 0) || Ground() is not var (right, away))
            return false;
        var step = Pace * config.MoveSensitivity * (ImGui.GetIO().KeyShift ? Slowly : 1) * Math.Min(ImGui.GetIO().DeltaTime, .1f);
        var (across, up) = (did.Push * did.Push.Length(), did.Lift * MathF.Abs(did.Lift));
        target.At += (right * across.X + away * across.Y + Vector3.UnitY * up) * step;
        if (Vector3.Distance(target.At, drawn) is > Ahead and var far)
            target.At = drawn + (target.At - drawn) * Ahead / far;
        // From above, clockwise is the other way than the game counts.
        target.Yaw = LineUp.Wrap(target.Yaw - did.Turn * config.MoveSensitivity);
        return true;
    }

    private void LetGo()
    {
        if (held == null)
            return;
        held = null;
        director.MoveDone();
    }

    /// <summary>On the ground, to the right of the camera and away from it.</summary>
    private static (Vector3 Right, Vector3 Away)? Ground()
    {
        if (GameCamera.Read() is not { View: var view })
            return null;
        var right = new Vector3(view.M11, 0, view.M31);
        if (right.LengthSquared() < 1e-6f)
            return null;
        right = Vector3.Normalize(right);
        // Not from the way it looks, which has no direction on the ground when it is right above.
        return (right, new Vector3(right.Z, 0, -right.X));
    }
}
