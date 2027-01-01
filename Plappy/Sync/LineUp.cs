using System.Numerics;

namespace Plappy.Sync;

internal enum LineUpStep
{
    /// <summary>Send <see cref="LineUp.Offset"/> and <see cref="LineUp.Turn"/>.</summary>
    Send,

    /// <summary>Someone still moves, or what was sent doesn't show yet.</summary>
    Wait,
    Done,
    Failed,
}

/// <summary>
/// Finds the Simple Heels offset that puts your drawn body on a spot. What an offset does depends on which way you face and what you play, so
/// it measures: turned first, then moved, learning from each move where forward really goes (the way Slappy's own line-up does it). It only
/// goes by what stands still and shows what was sent before: the same turn added twice would leave you facing the wrong way. Ask it every
/// frame, also once it is done: it goes on when someone turns later. It begins at the offset that is on you already. No game access: the
/// offline tests compile this file.
/// </summary>
internal sealed class LineUp(Vector3 offset = default, float turnedBy = 0)
{
    /// <summary>The reach around the host, in metres.</summary>
    public const float Reach = 4;

    public const float Tolerance = .002f, TurnTolerance = .15f;
    // Once done, only more than this starts it again.
    private const float LooseTolerance = .01f, LooseTurnTolerance = 1;
    // Less than this is standing still.
    private const float StillMove = .0005f, StillTurn = .05f;
    private const long Settle = 80, AnswerTime = 700;
    private const int MaxPasses = 12, MaxSilent = 3;

    private readonly record struct Reading(Vector3 At, float Yaw, float Rotation, Vector3 Target, float TargetYaw)
    {
        /// <summary>What Simple Heels adds to the way the game has you facing.</summary>
        public float Added => Yaw - Rotation;

        public bool SameFacing(Reading other) => Degrees(Rotation - other.Rotation) < StillTurn && Degrees(TargetYaw - other.TargetYaw) < StillTurn;

        public bool Same(Reading other) => SameFacing(other) && Shows(other) && Vector3.Distance(Target, other.Target) < StillMove;

        /// <summary>Whether you are drawn the same way, whichever way you turned yourself.</summary>
        public bool Shows(Reading other) => Vector3.Distance(At, other.At) < StillMove && Degrees(Added - other.Added) < StillTurn;
    }

    private float gain = 1;
    // Where forward goes, from the way you face.
    private float forward;
    private (float Turn, float Error, Reading At)? turned;
    private (Vector3 Move, Reading At)? moved;
    private (Reading At, long When)? asked;
    private Reading? seen;
    private long stillSince;
    private int passes, silent;
    private bool done;

    /// <summary>Metres to the left, up and forward.</summary>
    public Vector3 Offset { get; private set; } = offset;

    /// <summary>Degrees.</summary>
    public float Turn { get; private set; } = turnedBy;

    /// <summary>
    /// The offset (metres left, up and forward, and degrees) that has someone who stands at <paramref name="from"/>, turned
    /// <paramref name="rotation"/>, drawn at <paramref name="at"/> facing <paramref name="yaw"/>: it goes along with the way they are drawn.
    /// </summary>
    public static (Vector3 Offset, float Turn) Shift(Vector3 from, float rotation, Vector3 at, float yaw) =>
        (Vector3.Transform(at - from, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw)), Wrap(yaw - rotation) * 180 / MathF.PI);

    /// <summary>The spot a role stands on and the way it faces (radians), from the host's.</summary>
    public static (Vector3 At, float Yaw) Spot(Vector3 host, float hostYaw, Placement place) =>
        (host + Vector3.Transform(new Vector3(place.Left, place.Up, place.Forward), Quaternion.CreateFromAxisAngle(Vector3.UnitY, hostYaw)), hostYaw + place.Turn * MathF.PI / 180);

    /// <summary>A longer shift can cross the host if both spots are in reach. The vertical offset still has its own limit.</summary>
    public static bool CanShift(Vector3 from, Vector3 to, Vector3? anchor) =>
        Vector3.Distance(from, to) <= Reach || anchor is { } host && Math.Abs(from.Y - to.Y) <= Reach &&
        Vector3.Distance(from, host) <= Reach + .0001f && Vector3.Distance(to, host) <= Reach + .0001f;

    /// <summary>
    /// An offset within what anyone is moved by: the reach up and down, and twice that to the side, since someone who joined may stand as far
    /// from their spot as the spot is from the host. A number that is none counts as 0.
    /// </summary>
    public static Vector3 Clamp(Vector3 offset)
    {
        var side = new Vector2(Finite(offset.X), Finite(offset.Z));
        if (side.Length() is > 2 * Reach and var far)
            side *= 2 * Reach / far;
        return new Vector3(side.X, Math.Clamp(Finite(offset.Y), -Reach, Reach), side.Y);

        static float Finite(float value) => float.IsFinite(value) ? value : 0;
    }

    /// <summary>
    /// The next step from where you are drawn now. <paramref name="stands"/> and <paramref name="rotation"/> are where the game has you and the way
    /// it has you facing, without the offset.
    /// </summary>
    public LineUpStep Next(Vector3 stands, Vector3 at, float yaw, float rotation, Vector3 target, float targetYaw, long now, Vector3? anchor = null)
    {
        var away = target - at;
        // The first step can go sideways until we learn how the emote turns the offset.
        var drawn = at - stands;
        var calibrating = asked != null && Math.Abs(drawn.Y) <= Reach && new Vector2(drawn.X, drawn.Z).Length() <= 2 * Reach + Tolerance;
        if (!float.IsFinite(yaw + rotation + targetYaw) || !CanShift(stands, target, anchor) || !calibrating && !CanShift(at, target, anchor))
            return LineUpStep.Failed;
        var turnError = Wrap(targetYaw - yaw) * 180 / MathF.PI;
        if (done && away.Length() < LooseTolerance && Math.Abs(turnError) < LooseTurnTolerance)
            return LineUpStep.Done;
        done = false;
        var reading = new Reading(at, yaw, rotation, target, targetYaw);
        if (seen is not { } before || !reading.Same(before))
            (seen, stillSince) = (reading, now);
        if (now - stillSince < Settle)
            return LineUpStep.Wait;
        if (asked is { } last && reading.Shows(last.At))
        {
            if (now - last.When < AnswerTime)
                return LineUpStep.Wait;
            asked = (reading, now);
            // The same again, not on top of it.
            return ++silent < MaxSilent ? LineUpStep.Send : LineUpStep.Failed;
        }
        if (asked != null && ++passes > MaxPasses)
            return LineUpStep.Failed;
        asked = null;
        silent = 0;
        if (Gone(stands, reading))
        {
            (Offset, Turn) = (default, 0);
            (gain, forward, turned, moved) = (1, 0, null, null);
        }
        // Up is known without measuring. Added up from what is seen, it would grow each time Simple Heels takes the offset off.
        Offset = Offset with { Y = target.Y - stands.Y };
        if (turned is { } turn && reading.SameFacing(turn.At) && WrapDegrees(Turn - turn.Turn) is var by && Math.Abs(by) > .05f)
        {
            var learned = (turn.Error - turnError) / by;
            if (float.IsFinite(learned) && Math.Abs(learned) is > .2f and < 5)
                gain = learned;
        }
        if (Math.Abs(turnError) > TurnTolerance)
        {
            turned = (Turn, turnError, reading);
            Turn = WrapDegrees(Turn + turnError / gain);
            moved = null;
            asked = (reading, now);
            return LineUpStep.Send;
        }
        turned = null;
        if (moved is { } move && reading.SameFacing(move.At))
        {
            var went = at - move.At.At;
            if (new Vector2(went.X, went.Z).Length() > .005f && new Vector2(move.Move.X, move.Move.Z).Length() > .005f)
                forward = MathF.Atan2(went.X, went.Z) - MathF.Atan2(move.Move.X, move.Move.Z) - rotation;
        }
        moved = null;
        if (away.Length() <= Tolerance)
        {
            done = true;
            passes = 0;
            return LineUpStep.Done;
        }
        var step = Vector3.Transform(away, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -(rotation + forward)));
        moved = (step, reading);
        Offset += step with { Y = 0 };
        asked = (reading, now);
        return LineUpStep.Send;
    }

    /// <summary>Whether the offset isn't on you any more: Simple Heels takes it off with another emote, and what is added to it would count twice.</summary>
    private bool Gone(Vector3 stands, Reading reading) =>
        (new Vector2(Offset.X, Offset.Z).Length() > LooseTolerance || Math.Abs(Turn) > LooseTurnTolerance) &&
        new Vector2(reading.At.X - stands.X, reading.At.Z - stands.Z).Length() < Tolerance && Degrees(reading.Added) < TurnTolerance;

    public static float Wrap(float angle)
    {
        angle %= MathF.Tau;
        return angle > MathF.PI ? angle - MathF.Tau : angle < -MathF.PI ? angle + MathF.Tau : angle;
    }

    private static float Degrees(float angle) => Math.Abs(Wrap(angle)) * 180 / MathF.PI;

    private static float WrapDegrees(float angle) => Wrap(angle * MathF.PI / 180) * 180 / MathF.PI;
}
