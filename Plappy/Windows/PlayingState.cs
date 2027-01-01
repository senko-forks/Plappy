using System.Numerics;

namespace Plappy.Windows;

/// <summary>What plays, as the playing view and the dock show it. Plain data that the window fills each frame, so they can be drawn with made-up data too.</summary>
internal sealed class PlayingState
{
    /// <summary>Whether an animation plays, or one of the playlist's is about to. If not, the dock is there for the playlist alone.</summary>
    public bool Plays { get; set; } = true;

    public string Title { get; set; } = string.Empty;

    /// <summary>Who plays, in one line, with their roles where they are known.</summary>
    public string Cast { get; set; } = string.Empty;

    /// <summary>Seconds into the animation; null before it starts.</summary>
    public double? Elapsed { get; set; }

    public string Status { get; set; } = string.Empty;

    public bool StatusIsProblem { get; set; }

    /// <summary>How fast it goes in all, with Slappy's DPS speed when <see cref="BySlappy"/>.</summary>
    public float Speed { get; set; } = 1;

    /// <summary>Whether the speed is set by Slappy's DPS speed, as while a DPS of the user's runs.</summary>
    public bool BySlappy { get; set; }

    public float MinSpeed { get; set; } = .25f;

    public float MaxSpeed { get; set; } = 2;

    /// <summary>Why the speed can't be set, or null.</summary>
    public string? SpeedProblem { get; set; }

    /// <summary>What there is to know about the speeds it can have, or null.</summary>
    public string? SpeedNote { get; set; }

    /// <summary>Whether another plugin sets the pace right now.</summary>
    public bool PacedElsewhere { get; set; }

    /// <summary>The people who can be moved, and which of them is.</summary>
    public IReadOnlyList<string> Movable { get; set; } = [];

    /// <summary>In a shared animation, why each choice is unavailable, or null when it can be moved.</summary>
    public string?[] PickProblems { get; set; } = [];

    public int Who { get; set; }

    /// <summary>Where that one looks on the screen from above, in radians clockwise from away from the camera.</summary>
    public float Facing { get; set; }

    /// <summary>How far the pad, lever and dial move and turn, as a fraction of full travel.</summary>
    public float Sensitivity { get; set; } = Configuration.DefaultMoveSensitivity;

    /// <summary>Why nobody can be moved, or null.</summary>
    public string? MoveProblem { get; set; }

    public PlaceState Places { get; set; }

    /// <summary>Whether the handles in the world are shown.</summary>
    public bool Handles { get; set; }
    public bool KeepPositions { get; set; }
    public bool LockMovement { get; set; }
    public string? MovementLockProblem { get; set; }
    public bool LivePose { get; set; }

    public SlappyState Slappy { get; } = new();

    public QueueState Queue { get; init; } = new();
}

/// <summary>What the user did in the playing view or the dock in one frame.</summary>
internal struct PlayingActions
{
    public bool Stop, Library, Controls;

    /// <summary>Hides the panel; the animation goes on.</summary>
    public bool Hide;

    /// <summary>Opens or closes the handles in the world.</summary>
    public bool Handles;
    public bool KeepPositions;
    public bool LockMovement;
    public bool LivePose;

    /// <summary>A new speed.</summary>
    public float? Speed;

    /// <summary>Someone else to move.</summary>
    public int? Who;

    /// <summary>Whether the pad, the lever or the dial is held. Once none is, whoever was moved stays there.</summary>
    public bool Held;

    /// <summary>The pad's push to the right and away from the camera, at most 1 long, and the lever's upwards, -1 to 1.</summary>
    public Vector2 Push;
    public float Lift;

    /// <summary>How far the dial went in this frame, in radians clockwise from above.</summary>
    public float Turn;

    /// <summary>A new sensitivity, and whether it was let go or reset, to be kept.</summary>
    public float? Sensitivity;
    public bool SensitivitySet;

    public PlaceAction Place;

    /// <summary>Slappy's DPS from the giver to the receiver (object indices) at a spot, by Slappy's number: to end if it runs, otherwise to start.</summary>
    public (int Giver, int Receiver, int Spot)? Dps;

    public bool DpsSettings;

    /// <summary>
    /// One of Slappy's heart buttons was pressed: 0 climax, 1 cum or squirt, 2 clean up, 3 push out. With the two who are picked (object
    /// indices), whom it is for in GPose.
    /// </summary>
    public (int Button, int Giver, int Receiver)? Heart;

    public QueueActions Queue;

    /// <summary>Does what was asked about which window is shown.</summary>
    public readonly void Switch(ViewSwitch views)
    {
        if (Library)
            views.Show(false);
        if (Controls)
            views.Controls();
        if (Hide)
            views.Hide();
    }
}
